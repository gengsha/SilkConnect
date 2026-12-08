#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HutongGames.PlayMaker;
using Newtonsoft.Json.Linq;
using SilkConnect.Room;
using UnityEngine;
using UnityEngine.SceneManagement;
namespace SilkConnect.Combat;

// Fallback for native actors outside the checked BattleScene/dedicated adapters.
// Identity is fixed at binding, rather than recomputed after sibling destruction.
internal sealed class WorldCombat
{
    private readonly RoomClient room;
    private readonly NativeHitSettlement settlement;
    private readonly Func<HealthManager, bool> reserved;
    private readonly Action<string> log;
    private readonly Harmony harmony;
    private readonly EncounterRuntime encounters;
    private readonly ushort scopeId;
    private readonly Dictionary<ushort, WorldCombat> scopes = new();
    private ulong attempt;
    private bool scopeBaseline;
    private readonly Dictionary<ulong, Actor> actors = new();
    private readonly Dictionary<GameObject, Actor> objects = new();
    private readonly Dictionary<ulong, CombatPacket> pending = new(), authoredTombstones = new();
    private readonly Queue<ulong> snapshotWork = new();
    private readonly Dictionary<ulong, CombatPacket> poseWork = new(), visualWork = new(), checkpointWork = new();
    private readonly List<Actor> sampling = new();
    private int sampleCursor, scanCursor;
    private readonly List<(HealthManager Health, string? SpawnPath)> scannedHealth = new();
    private IEnumerator<GameObject>? scanRoots;
    private readonly List<HealthManager> rootHealth = new();
    private readonly HashSet<int> scannedScenes = new();
    private bool pendingReady;
    private readonly Queue<(CombatPacket Packet, long QueuedAt)> audioWork = new();
    private readonly List<ulong> eligibleUpdates = new(UpdatesPerFrame);
    private int nextAudioScope;
    private readonly List<WorldCombat> activeAudioScopes = new();
    private readonly Dictionary<ulong, Queue<CombatPacket>> presentationWork = new();
    private const int SamplesPerFrame = 16, SnapshotsPerFrame = 2, UpdatesPerFrame = 16;
    private const float SampleInterval = .05f;
    private static readonly long PoseApplyBudgetTicks = Math.Max(1, Stopwatch.Frequency / 1000);
    private static readonly long AudioLifetime = Stopwatch.Frequency / 4;
    private readonly Dictionary<string, GameObject?> replicaPrefabs = new(StringComparer.Ordinal);
    private bool replicaPrefabIndexBuilt;
    private sealed class DispatchCacheEntry
    {
        internal int Version;
        internal Actor? Actor;
        internal WorldCombat? Runtime;
        internal bool CombatSource;
    }
    private static readonly ConditionalWeakTable<Fsm, DispatchCacheEntry> dispatchCache = new();
    private static int dispatchCacheVersion = 1;
    internal static void InvalidateDispatchCache() { unchecked { dispatchCacheVersion++; } }
    internal bool IsBossOrBellContext => scopeId != 0 || scene == BellBeastPresentation.Scene;
    private readonly WorldReferenceLifetimes referenceLifetimes = new();
    private readonly Dictionary<(ulong, int), AttackSequenceWindow> attacks = new();
    private readonly Queue<(CombatPacket Packet, long Arrived)> deferredHits = new();
    private readonly Queue<(CombatPacket Packet, Actor Target, long Arrived)> entryHits = new();
    private const int MaxDeferredHits = 64;
    private static readonly long DeferredHitLifetime = Stopwatch.Frequency * 2;
    // Only the root schedules observation. A visit may bind actors before anyone
    // else arrives so HP, tombstones and encounter state reach the room ledger.
    private readonly Queue<GameObject> nativeObservationRoots = new();
    private readonly HashSet<GameObject> nativeObservedRoots = new();
    private readonly HashSet<Type> nativeObservedTypes = new();
    private readonly List<MonoBehaviour> nativeBehaviours = new();
    private readonly Queue<(MethodBase Method, string Prefix, bool Dispatch)> nativePatches = new();
    private readonly HashSet<MethodBase> patched = new();
    private static readonly Dictionary<Type, FieldInfo> iteratorOwners = new();
    private static WorldCombat? active;
    private static Actor? dispatchOwner;
    private static bool dispatchCombatSource;
    private static WorldCombat? dispatchRuntime;
    private GameObject? hitSource;
    private bool applying, replaying, owns, ready;
    private int visit;
    private ulong epoch;
    private ulong spawnSequence;
    private float nextScan;
    private int nativeRestoreFrame = -1, nativeRestores;
    private long nativeRestoreTicks;
    private float nextReplicaPrefabs;
    private string scene = "";
    private bool CanApplyScopeState
    {
        get
        {
            if (scopeId == 0) return true;
            var controller = encounters.StateFor(scopeId);
            return scopeBaseline && controller is { } state &&
                (state.Entered || EncounterViewRules.CanObserve(scopeBaseline, state.Attempt, state.Phase));
        }
    }
    private bool CanReceiveRemotePresentation => scopeId == 0 ? ready : CanApplyScopeState;
    private sealed class Actor
    {
        internal GameObject Object;
        internal readonly WorldCombat Owner;
        internal HealthManager? Health;
        internal Rigidbody2D? Body;
        internal bool Frozen, Spawned, AdmissionDriver, LocalAftermath;
        internal readonly bool AuthoredBell, BossActor;
        internal BoneReplica? BoneReplica;
        internal CompactVisualReplica? CompactVisual;
        internal BoneRecoveryState? SentBoneRecovery, StagedBoneRecovery;
        internal string CapturedNativeState = "", RestoreError = "";
        internal CombatPacket? NativeCheckpoint;
        internal float NextNativeSample, NextNativeRestore, NextSuspend, NextSample, NextVisualSample;
        internal bool RestoredNative, ResumePresentation, HadSceneAudience;
        internal readonly ulong Id;
        internal readonly string Path, Prefab;
        internal uint Lifecycle = 1, Revision, Pose, Visual, Audio, Checkpoint;
        internal Vector2 ResumeVelocity;
        internal (float X, float Y, float Vx, float Vy, float Facing) SentPose;
        internal float PoseRepairAt;
        internal ulong SnapshotEpoch;
        internal int Hp;
        internal EnemyLife Life = EnemyLife.Alive;
        internal Actor(WorldCombat owner, GameObject item, ulong id, string path, string prefab, bool spawned)
        {
            Owner = owner; Object = item; Id = id; Path = path; Prefab = prefab; Spawned = spawned;
            AuthoredBell = BellBeastPresentation.IsBell(item);
            Health = item.GetComponent<HealthManager>();
            Body = item.GetComponent<Rigidbody2D>();
            Hp = Health != null ? Math.Max(0, Health.hp) : 1;
            BossActor = !AuthoredBell && Health != null &&
                (Health.hasSpecialDeath || (Hp >= 100 && BossOutcomeSync.IsBossScene(owner.scene)));
        }
    }
    internal WorldCombat(Harmony harmony, RoomClient room, NativeHitSettlement settlement, Func<HealthManager, bool> reserved, Action<string> log, EncounterRuntime encounters)
    {
        this.encounters = encounters;
        this.harmony = harmony; this.room = room; this.settlement = settlement; this.reserved = reserved; this.log = log; active = this;
        foreach (string method in new[] { "Update", "FixedUpdate", "LateUpdate", "Event", "ProcessEvent", "SetState" })
            harmony.Patch(AccessTools.Method(typeof(Fsm), method, method switch
            {
                "Event" => new[] { typeof(FsmEvent) },
                "ProcessEvent" => new[] { typeof(FsmEvent), typeof(FsmEventData) },
                "SetState" => new[] { typeof(string) },
                _ => Type.EmptyTypes
            }),
                prefix: new HarmonyMethod(typeof(WorldCombat), nameof(BeginDispatch)), finalizer: new HarmonyMethod(typeof(WorldCombat), nameof(EndDispatch)));
        harmony.Patch(AccessTools.Method(typeof(ObjectPool), nameof(ObjectPool.Spawn), new[] { typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion), typeof(bool) }),
            postfix: new HarmonyMethod(typeof(WorldCombat), nameof(AfterSpawn)));
        NativeCombatActions.Install(harmony);
        harmony.Patch(AccessTools.Method(typeof(ObjectPool), "RemoveSpawnedObject", new[] { typeof(GameObject) }),
            prefix: new HarmonyMethod(typeof(WorldCombat), nameof(BeforeRecycle)));
        foreach (var type in new[] { typeof(HealthManager), typeof(PlayMakerFSM) })
            foreach (string name in new[] { "OnEnable", "OnDisable" })
                if (AccessTools.Method(type, name, Type.EmptyTypes) is { } method)
                {
                    patched.Add(method);
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(WorldCombat), nameof(BeforeVisualLifecycle)));
                }
    }
    private WorldCombat(WorldCombat root, ushort id)
    {
        harmony = root.harmony; room = root.room; settlement = root.settlement;
        reserved = root.reserved; log = root.log; encounters = root.encounters;
        patched = root.patched;
        scopeId = id; visit = root.visit; scene = root.scene;
    }
    private WorldCombat Scope(ushort id)
    {
        if (!scopes.TryGetValue(id, out var scope)) scopes.Add(id, scope = new WorldCombat(this, id));
        return scope;
    }
    internal void ReceiveEncounter(CombatPacket packet)
    {
        if (packet.Kind != CombatKind.EncounterBaseline || packet.Visit != visit) return;
        // EncounterRuntime processes the controller first. An obsolete baseline
        // rejected there must never reset the independent object pool here.
        if (encounters.StateFor(packet.EncounterId) is not { } controller ||
            controller.Epoch != packet.Epoch || controller.Attempt != packet.Attempt) return;
        var scope = Scope(packet.EncounterId);
        if (scope.attempt != packet.Attempt)
        {
            scope.Reset(); scope.visit = visit; scope.scene = scene;
            scope.attempt = packet.Attempt;
        }
        if (scope.epoch != packet.Epoch) { scope.BeginEpoch(packet.Epoch); scope.scopeBaseline = false; }
        scope.SynchronizeScope();
    }
    private void SynchronizeScope()
    {
        if (scopeId == 0) return;
        var controller = encounters.StateFor(scopeId);
        owns = scopeBaseline && controller?.Simulating == true;
        ready = scopeBaseline && controller?.Entered == true;
        foreach (var actor in actors.Values) Freeze(actor, !actor.LocalAftermath && (!owns || !ready) && !(actor.AdmissionDriver && encounters.AwaitingBossEntry(scopeId)));
    }
    internal void Sample(int currentVisit, string currentScene)
    {
        using var measurement = CombatTiming.Measure("WorldCombat.Sample");
        if (!room.IsConnected) { Reset(); return; }
        if (visit != currentVisit || scene != currentScene)
        {
            Reset(); visit = currentVisit; scene = currentScene;
        }
        if (scanRoots == null && Time.unscaledTime >= nextScan && scanCursor == scannedHealth.Count)
        {
            scannedHealth.Clear();
            scanCursor = 0;
            scanRoots = CombatSceneObjects.Roots().GetEnumerator();
        }
    }

    private void BindScannedHealth()
    {
        using var measurement = CombatTiming.Measure("WorldCombat.BindScannedHealth");
        ScanSceneRoots();
        int budget = SamplesPerFrame;
        while (budget-- > 0 && scanCursor < scannedHealth.Count)
        {
            var (health, spawnPath) = scannedHealth[scanCursor++];
            if (health == null || Contains(health) || !IsWorldCandidate(health)) continue;
            if (health.hp <= 0 || health.isDead)
            {
                // The native save can remember a kill across visits even after
                // the room has created a fresh instance. Only a live snapshot
                // with this exact authored identity may rebind the local object.
                if (spawnPath != null || !pending.TryGetValue(StableId(CombatSceneObjects.PathOf(health.transform)), out var snapshot) ||
                    snapshot.Life != EnemyLife.Alive) continue;
            }
            BindHealth(health, spawnPath);
        }
    }

    private bool IsWorldCandidate(HealthManager health)
    {
        var activeScene = SceneManager.GetActiveScene();
        var actorScene = health.gameObject.scene;
        return room.IsConnected && visit > 0 && scene.Length != 0 && scene == activeScene.name &&
            (actorScene == activeScene || scannedScenes.Contains(actorScene.handle)) &&
            !reserved(health) && !encounters.IsLocalBossNode(health.transform) &&
            health.GetComponentInParent<BattleWave>(true) == null;
    }

    private Actor? BindHealth(HealthManager health, string? spawnPath)
    {
        bool spawned = spawnPath != null;
        var target = Owner(health.transform)?.Owner ?? this;
        target.SynchronizeScope();
        if (spawned && !target.owns) return null;
        string objectPath = spawnPath ?? CombatSceneObjects.PathOf(health.transform);
        return target.Bind(health.gameObject, spawned ? target.NextSpawnId() : StableId(objectPath),
            objectPath, PrefabName(health.name), spawned);
    }

    private Actor? FindDamageActor(HealthManager health, out bool bindingPending)
    {
        bindingPending = false;
        if (objects.TryGetValue(health.gameObject, out var actor)) return actor;
        var owner = Owner(health.transform);
        if (owner?.Owner.objects.TryGetValue(health.gameObject, out actor) == true) return actor;
        if (!IsWorldCandidate(health)) return owner;
        if (health.hp > 0 && !health.isDead)
        {
            bool spawned = health.name.EndsWith("(Clone)", StringComparison.Ordinal);
            actor = BindHealth(health, spawned ? CombatSceneObjects.PathOf(health.transform) : null);
            if (actor != null) return actor;
        }
        bindingPending = owner == null;
        return owner;
    }

    private void ScanSceneRoots()
    {
        if (scanRoots == null) return;
        using var measurement = CombatTiming.Measure("WorldCombat.ScanSceneRoots");
        var roots = new List<GameObject>(SamplesPerFrame);
        for (int remaining = SamplesPerFrame; remaining > 0; remaining--)
        {
            if (!scanRoots.MoveNext())
            {
                scanRoots.Dispose();
                scanRoots = null;
                nextScan = Time.unscaledTime + (room.HasSceneAudience ? .35f : 1f);
                break;
            }
            if (scanRoots.Current != null) roots.Add(scanRoots.Current);
        }
        foreach (var root in roots) scannedScenes.Add(root.scene.handle);
        using var paths = TransformPath.ReadSnapshot();
        foreach (var driver in encounters.SimulationRoots(roots))
        {
            var target = Scope(driver.Id);
            if (target.objects.ContainsKey(driver.Object)) continue;
            string path = CombatSceneObjects.PathOf(driver.Object.transform);
            if (target.Bind(driver.Object, StableId(path), path, driver.Object.name, false) is { } actor)
            {
                actor.AdmissionDriver = true;
                target.SynchronizeScope();
            }
        }
        if (scene == "Bone_05")
            foreach (var bell in roots.SelectMany(BellBeastPresentation.Bells))
            {
                if (objects.ContainsKey(bell)) continue;
                string path = BellBeastPresentation.Identity(bell);
                Bind(bell, StableId(path), path, bell.name, false);
            }
        foreach (var root in roots)
        {
            root.GetComponentsInChildren(true, rootHealth);
            foreach (var health in rootHealth)
            {
                if (health == null || Contains(health)) continue;
                string? spawnPath = health.name.EndsWith("(Clone)", StringComparison.Ordinal)
                    ? CombatSceneObjects.PathOf(health.transform) : null;
                scannedHealth.Add((health, spawnPath));
            }
        }
        rootHealth.Clear();
    }
    internal static ulong StableId(string path)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char value in path) { hash ^= value; hash = unchecked(hash * 1099511628211UL); }
        return (hash & 0x3fffffffffffffffUL) | (1UL << 63);
    }
    private ulong NextSpawnId() => 0xc000000000000000UL | checked(++spawnSequence);
    private static string PrefabName(string value) => value.EndsWith("(Clone)", StringComparison.Ordinal) ? value.Substring(0, value.Length - 7) : value;
    private Actor? Bind(GameObject item, ulong id, string objectPath, string prefab, bool spawned)
    {
        if (actors.TryGetValue(id, out var prior)) return prior.Object == item ? prior : null;
        var actor = new Actor(this, item, id, objectPath, prefab, spawned)
        {
            NextSample = Time.unscaledTime + SampleInterval * (id % 17) / 17f
        };
        actors.Add(id, actor); objects.Add(item, actor); sampling.Add(actor);
        InvalidateDispatchCache();
        NativeChildOwnership.ObserveTree(item.transform);
        if (scopeId == 0 && !spawned)
        {
            actor.BoneReplica = BoneReplica.Bind(scene, actor.Health, actor.Body);
            if (actor.BoneReplica == null) actor.CompactVisual = CompactVisualReplica.TryBind(actor.Health, actor.Body);
        }
        if (actor.BoneReplica == null) ObserveNative(item);
        BossOutcomeSync.CacheLocalCorpseSource(scene, objectPath, item);
        Freeze(actor, !ready || !owns);
        if (authoredTombstones.Remove(id, out var terminal) && !pending.ContainsKey(id))
        {
            pending.Add(id, terminal);
            snapshotWork.Enqueue(id);
        }
        log($"[world-combat] bind visit={visit} encounter={scopeId} attempt={attempt} entity={id} path={objectPath} prefab={prefab} dynamic={spawned} special={actor.Health?.hasSpecialDeath}");
        return actor;
    }
    internal static void ObserveNative(GameObject item)
    {
        using var measurement = CombatTiming.Measure("WorldCombat.ObserveNative");
        if (active is { } root && root.nativeObservedRoots.Add(item)) root.nativeObservationRoots.Enqueue(item);
    }

    private void TickNativeObservations()
    {
        // Members and the combat baseline can arrive in either order. A replica
        // also starts the queue as soon as it knows it has a remote authority.
        if (!room.HasSceneAudience && (owns || epoch == 0)) return;
        using var measurement = CombatTiming.Measure("WorldCombat.NativeObservationFrame");
        if (nativeObservationRoots.TryDequeue(out var item) && item != null)
        {
            using var discovery = CombatTiming.Measure("WorldCombat.DiscoverNative");
            item.GetComponentsInChildren(true, nativeBehaviours);
            foreach (var behaviour in nativeBehaviours)
            {
                if (behaviour == null || behaviour is HealthManager || behaviour is DamageHero) continue;
                for (var type = behaviour.GetType(); type != null && type.Assembly == typeof(HealthManager).Assembly &&
                     nativeObservedTypes.Add(type); type = type.BaseType)
                    QueueNativeType(type);
            }
            nativeBehaviours.Clear();
        }
        // Harmony.Patch itself is synchronous. Bound the work to one install per
        // frame, including when an entry hit or a native wave adds several roots.
        if (!nativePatches.TryDequeue(out var patch)) return;
        using var installation = CombatTiming.Measure("WorldCombat.InstallNativePatch");
        harmony.Patch(patch.Method, prefix: new HarmonyMethod(typeof(WorldCombat), patch.Prefix),
            finalizer: patch.Dispatch ? new HarmonyMethod(typeof(WorldCombat), nameof(EndDispatch)) : null);
    }

    private void QueueNativeType(Type type)
    {
        const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (string name in new[] { "OnEnable", "OnDisable" })
        {
            var method = type.GetMethod(name, declared, null, Type.EmptyTypes, null);
            if (method?.ReturnType == typeof(void) && patched.Add(method))
                nativePatches.Enqueue((method, nameof(BeforeVisualLifecycle), false));
        }
        if (type.Name.Contains("Sprite") || type.Name.Contains("Particle") || type.Name.Contains("Anim")) return;
        foreach (string name in new[] { "Update", "FixedUpdate", "LateUpdate" })
        {
            // This native Update only resets the effect receiver's per-frame gate.
            if (type == typeof(EnemyHitEffectsRegular) && name == "Update") continue;
            var method = type.GetMethod(name, declared, null, Type.EmptyTypes, null);
            if (method?.ReturnType == typeof(void) && patched.Add(method))
                nativePatches.Enqueue((method, nameof(BeginNativeDispatch), true));
        }
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var iterator in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
        {
            var owner = iterator.GetFields(instance)
                .FirstOrDefault(field => field.Name is "<>4__this" or "$this" && typeof(Component).IsAssignableFrom(field.FieldType));
            var method = iterator.GetMethod("MoveNext", instance, null, Type.EmptyTypes, null);
            if (owner == null || method?.ReturnType != typeof(bool) || !patched.Add(method)) continue;
            iteratorOwners[iterator] = owner;
            foreach (var current in iterator.GetMethods(instance))
                if (current.Name.EndsWith("get_Current", StringComparison.Ordinal) && current.ReturnType == typeof(object) &&
                    current.GetParameters().Length == 0 && patched.Add(current))
                    nativePatches.Enqueue((current, nameof(BeforeCoroutineCurrent), false));
            // Install Current first so a suspended MoveNext can always yield a frame.
            nativePatches.Enqueue((method, nameof(BeginCoroutineDispatch), true));
        }
    }
    private static bool BeforeVisualLifecycle(Component __instance)
    {
        if (!ReplicaPresentation.IsApplying || active is not { } root) return true;
        return root.Owner(__instance.transform) == null &&
            (NativeChildOwnership.HealthOf(__instance.transform) is not { } health || root.encounters.ForEnemy(health) == null);
    }
    internal static bool IsLocalBossNode(Transform transform) => active?.encounters.IsLocalBossNode(transform) == true;
    internal static bool IsLocalBossMachine(PlayMakerFSM machine) => active?.encounters.ForBossMachine(machine.Fsm) is { KeepsControllerInCheckpoint: false };
    private Actor? Owner(Transform transform)
    {
        if (encounters.IsLocalBossNode(transform)) return null;
        var detachedOwner = NativeChildOwnership.DetachedOwner(transform);
        if (detachedOwner == null && NativeChildOwnership.TryDetachedIdentity(transform, out var detachedRuntime,
            out var detachedId, out var detachedLifecycle, out _, out _) &&
            detachedRuntime.actors.TryGetValue(detachedId, out var detachedActor) && detachedActor.Lifecycle == detachedLifecycle)
            return detachedActor;
        for (var current = detachedOwner ?? transform; current != null; current = current.parent)
        {
            if (objects.TryGetValue(current.gameObject, out var actor)) return actor;
            foreach (var scope in scopes.Values)
                if (scope.objects.TryGetValue(current.gameObject, out actor)) return actor;
        }
        return null;
    }
    private static string CheckpointKey(Actor actor) => $"$entity:{actor.Owner.scopeId}:{actor.Owner.attempt}:{actor.Id}:{actor.Lifecycle}";
    internal static string? CheckpointPath(Transform transform)
    {
        if (active?.Owner(transform) is not { } actor || actor.Object == null) return null;
        string relative = NativeChildOwnership.Relative(actor.Object.transform, transform);
        return CheckpointKey(actor) + (relative.Length == 0 ? "" : "/" + relative);
    }
    internal static void AddCheckpointAliases(Dictionary<string, GameObject> objects)
    {
        if (active is not { } root) return;
        foreach (var runtime in new[] { root }.Concat(root.scopes.Values))
        foreach (var actor in runtime.actors.Values)
        {
            if (actor.Object == null || actor.Life != EnemyLife.Alive) continue;
            string origin = TransformPath.PathOf(actor.Object.transform);
            foreach (var child in NativeChildOwnership.Nodes(actor.Object.transform))
            {
                string relative = NativeChildOwnership.Relative(actor.Object.transform, child);
                string suffix = relative.Length == 0 ? "" : "/" + relative;
                objects[CheckpointKey(actor) + suffix] = child.gameObject;
                // Historical packets use the original native spawn path. Never
                // require the receiver's clone to share its DDOL parent or index.
                objects[actor.Path + suffix] = child.gameObject;
            }
        }
    }
    internal static bool TryGetBoundIdentity(GameObject item, out WorldCombat runtime, out ulong id, out uint lifecycle)
    {
        if (active?.Owner(item.transform) is { } actor)
        { runtime = actor.Owner; id = actor.Id; lifecycle = actor.Lifecycle; return true; }
        runtime = null!; id = 0; lifecycle = 0; return false;
    }
    internal static bool IsBoundRoot(Transform transform) => active is { } root &&
        (root.objects.ContainsKey(transform.gameObject) || root.scopes.Values.Any(scope => scope.objects.ContainsKey(transform.gameObject)));
    internal static bool IsOwnedByBoundActor(Transform transform) => active?.Owner(transform) != null;
    internal static bool IsManagedBossGate(Fsm machine) => active?.encounters.ForBossGate(machine) != null;
    internal static JArray ProbeInventory()
    {
        var result = new JArray();
        if (!TestRuntime.IsRoomTest || active is not { } root) return result;
        foreach (var runtime in new[] { root }.Concat(root.scopes.Values))
            foreach (var actor in runtime.actors.Values)
                result.Add(new JObject
                {
                    ["encounter"] = runtime.scopeId, ["attempt"] = runtime.attempt, ["epoch"] = runtime.epoch,
                    ["authority"] = runtime.owns, ["ready"] = runtime.ready,
                    ["entity"] = actor.Id.ToString(), ["lifecycle"] = actor.Lifecycle, ["life"] = actor.Life.ToString(), ["hp"] = actor.Hp, ["frozen"] = actor.Frozen,
                    ["prefab"] = actor.Prefab, ["active"] = actor.Object != null && actor.Object.activeInHierarchy,
                    ["instance"] = actor.Object != null ? actor.Object.GetInstanceID() : 0,
                    ["x"] = actor.Object != null ? actor.Object.transform.position.x : 0,
                    ["y"] = actor.Object != null ? actor.Object.transform.position.y : 0,
                    ["samples"] = actor.Object != null ? actor.Object.GetComponent<ReplicaMotion>()?.Samples ?? 0 : 0,
                    ["presentationCaptures"] = actor.Object != null ? actor.Object.GetComponent<ReplicaPresentation>()?.Captures ?? 0 : 0,
                    ["presentationSerializations"] = actor.Object != null ? actor.Object.GetComponent<ReplicaPresentation>()?.Serializations ?? 0 : 0,
                    ["compactRecovery"] = actor.BoneReplica != null,
                    ["nativeCheckpoint"] = actor.NativeCheckpoint?.NativeBytes ?? 0, ["nativeRestored"] = actor.RestoredNative, ["restoreError"] = actor.RestoreError
                });
        return result;
    }
    internal bool OwnsAuthority(HealthManager health) => Owner(health.transform) is { } actor && actor.Owner.owns && actor.Owner.ready;
    internal bool Contains(HealthManager health) => objects.ContainsKey(health.gameObject) || scopes.Values.Any(scope => scope.objects.ContainsKey(health.gameObject));
    internal bool BeforeHit(HealthManager health, HitInstance hit, out CombatPacket? request)
    {
        request = null;
        if (applying || replaying) return true;
        var actor = FindDamageActor(health, out bool bindingPending);
        if (actor == null) return !bindingPending;
        var owner = actor.Owner;
        if (owner.applying || owner.replaying || actor.LocalAftermath) return true;
        // A joiner can contact an enemy on the same frame its reliable world
        // baseline is delivered. Apply that queued barrier before deciding
        // whether the native hit can become an authoritative request.
        if (!owner.ready && room.IsConnected) owner.room.DrainIncoming();
        if (!owner.ready || LocalAttackOwnership.IsRemote(hit.Source) && NativeHitSettlement.RemoteAttacker == null) return false;
        if (owner.owns)
        {
            owner.PublishInitialDamageTarget(actor);
            return true;
        }
        if (actor.Health != health || actor.Life != EnemyLife.Alive || !LocalAttackOwnership.IsLocal(hit.Source)) return false;
        int damage = Mathf.RoundToInt(hit.DamageDealt * hit.Multiplier);
        if (damage is < 0 or > 100000) return false;
        bool confirmed = actor.SnapshotEpoch == owner.epoch && actor.Revision != 0;
        // The scene baseline can arrive before a newly bound authored actor's snapshot.
        // Keep the native contact locally until the exact incarnation is confirmed.
        if (!confirmed && (owner.scopeId != 0 || owner.epoch == 0 || actor.Spawned || actor.Revision != 0 ||
            owner.entryHits.Count >= MaxDeferredHits)) return false;
        var attack = new CombatPacket { Kind = CombatKind.WorldHitRequest, Visit = owner.visit, Epoch = owner.epoch, EncounterId = owner.scopeId, Attempt = owner.attempt, Entity = actor.Id,
            Lifecycle = actor.Lifecycle, AttackSequence = settlement.NextSequence(), Damage = damage, Direction = hit.Direction };
        if (confirmed) request = attack;
        else if (settlement.Remember(attack, hit, health))
            owner.entryHits.Enqueue((attack, actor, Stopwatch.GetTimestamp()));
        return false;
    }

    private void DrainEntryHits()
    {
        using var measurement = CombatTiming.Measure("WorldCombat.DrainEntryHits");
        long now = Stopwatch.GetTimestamp();
        for (int remaining = Math.Min(entryHits.Count, 8); remaining > 0; remaining--)
        {
            var (packet, target, arrived) = entryHits.Dequeue();
            if (owns || !room.HasLocalGameplay || now - arrived > DeferredHitLifetime || packet.Visit != visit ||
                packet.Epoch != epoch || !room.TryGetLocalParticipant(out _, out var connection) ||
                packet.AttackerConnection != connection || target.Object == null || target.Health == null ||
                !target.Object.activeInHierarchy || target.Life != EnemyLife.Alive || target.Lifecycle != packet.Lifecycle)
                settlement.ForgetUnsent(packet);
            else if (ready && target.SnapshotEpoch == epoch && target.Revision != 0)
                room.SendCombat(packet);
            else
                entryHits.Enqueue((packet, target, arrived));
        }
    }
    internal bool BeforeDamage(HealthManager health)
    {
        if (applying || replaying) return true;
        var actor = FindDamageActor(health, out bool bindingPending);
        if (actor == null) return !bindingPending;
        var owner = actor.Owner;
        if (owner.applying || actor.LocalAftermath) return true;
        if (!owner.owns || !owner.ready) return false;
        owner.PublishInitialDamageTarget(actor);
        return true;
    }

    private void PublishInitialDamageTarget(Actor actor)
    {
        if (actor.Revision == 0 && actor.Health != null && actor.Health.hp > 0 && !actor.Health.isDead &&
            actor.Object.activeInHierarchy) Publish(actor);
    }

    internal bool IsReplica(HealthManager health) => Owner(health.transform) is { } actor && !actor.Owner.owns;
    internal bool IsInNativeBossScope(HealthManager health) => Owner(health.transform) is { } actor && actor.Owner.scopeId != 0 && encounters.IsBossScope(actor.Owner.scopeId);
    internal bool SendPresentation(HealthManager health, HitInstance? hit, bool skipKillFreeze)
    {
        if (Owner(health.transform) is not { } actor || actor.Health != health) return false;
        var owner = actor.Owner;
        // The admitted replica plays the full authored death, including the gate-releasing corpse.
        if (!hit.HasValue && encounters.CompletesThroughActorDeath(owner.scopeId, actor.Path)) return true;
        if (owner.owns && owner.ready && !owner.applying && actor.Revision != 0 && actor.Life == EnemyLife.Alive)
        {
            var packet = owner.Packet(actor, hit.HasValue ? CombatKind.WorldImpact : CombatKind.WorldDeathEffect);
            packet.FirstHit = skipKillFreeze;
            settlement.SendPresentation(packet, health, hit);
        }
        return true;
    }

    internal void AfterDamage(HealthManager health, HitInstance hit, int priorHp, int applied)
    {
        if (Owner(health.transform) is not { } actor || actor.Health != health ||
            actor.Owner is not { owns: true, ready: true, applying: false } owner ||
            actor.Life != EnemyLife.Alive || actor.Revision == 0 || applied == 0 && health.hp >= priorHp && !health.isDead) return;
        CombatPacket? credit = null;
        if (NativeHitSettlement.AttackFor(hit.Source) is { } remote && remote.IsWorld &&
            remote.EncounterId == owner.scopeId && remote.Epoch == owner.epoch && remote.Attempt == owner.attempt)
            credit = remote;
        else if (LocalAttackOwnership.IsLocal(hit.Source) && room.TryGetLocalParticipant(out var player, out var connection))
            credit = new CombatPacket { Attacker = player, AttackerConnection = connection, AttackerVisit = owner.visit,
                AttackSequence = settlement.NextSequence() };
        owner.Publish(actor, credit, applied);
    }
    private void BeginEpoch(ulong next)
    {
        epoch = next; owns = ready = pendingReady = false; attacks.Clear(); ClearWork();
        settlement.Synchronize(true, scopeId, next, attempt);
        foreach (var actor in actors.Values)
        {
            if (actor.LocalAftermath) continue;
            actor.Pose = actor.Visual = actor.Audio = 0; actor.NextVisualSample = 0;
            actor.Checkpoint = 0; actor.NativeCheckpoint = null; actor.CapturedNativeState = actor.RestoreError = "";
            actor.SentBoneRecovery = actor.StagedBoneRecovery = null;
            actor.CompactVisual?.ResetCadence();
            actor.RestoredNative = false; actor.NextNativeRestore = actor.NextNativeSample = actor.NextVisualSample = 0;
            if (actor.Object != null) { NativeFsmCheckpoint.Forget(actor.Object.transform); ReplicaMotion.Release(actor.Object.transform); }
            Freeze(actor, true);
            if (actor.Frozen && actor.Health != null && actor.Object != null)
                SuppressContact(actor, unconfirmed: true);
        }
    }
    internal void Receive(CombatPacket packet)
    {
        if (scopeId == 0 && packet.EncounterId != 0)
        {
            if (encounters.StateFor(packet.EncounterId) != null) Scope(packet.EncounterId).Receive(packet);
            return;
        }
        if (scopeId != 0 && (packet.Attempt != attempt ||
            encounters.StateFor(scopeId) is not { } controller ||
            controller.Epoch != packet.Epoch || controller.Attempt != packet.Attempt)) return;
        if (packet.Visit != visit || packet.Epoch < epoch) return;
        if (packet.Kind == CombatKind.WorldBaseline)
        {
            if (packet.Epoch > epoch) BeginEpoch(packet.Epoch);
            if (scopeId != 0) { scopeBaseline = true; SynchronizeScope(); return; }
            owns = packet.Authority; ready = !owns; pendingReady = owns;
            foreach (var actor in actors.Values) if (!actor.LocalAftermath) Freeze(actor, !ready || !owns);
            log($"[world-combat] baseline visit={visit} epoch={epoch} authority={owns} entities={actors.Count}"); return;
        }
        if (packet.Epoch > epoch)
        {
            if (packet.Kind == CombatKind.WorldSnapshot) BeginEpoch(packet.Epoch);
            else return;
        }
        switch (packet.Kind)
        {
            case CombatKind.WorldReady when owns:
                using (NativeFsmCheckpoint.BeginRestoreBatch())
                { ready = true; foreach (var actor in actors.Values) if (!actor.LocalAftermath) Freeze(actor, false); }
                break;
            case CombatKind.WorldSnapshot:
                if (packet.Spawned) spawnSequence = Math.Max(spawnSequence, packet.Entity & 0x3fffffffffffffffUL);
                if (actors.TryGetValue(packet.Entity, out var current) && !WorldSnapshotOrder.Accept(epoch, packet.Lifecycle, packet.Revision,
                    current.SnapshotEpoch, current.Lifecycle, current.Revision)) return;
                if (pending.TryGetValue(packet.Entity, out var buffered) &&
                    (packet.Lifecycle < buffered.Lifecycle || packet.Lifecycle == buffered.Lifecycle && packet.Revision <= buffered.Revision)) return;
                if (!referenceLifetimes.Observe(epoch, packet.Entity, packet.Lifecycle, packet.Revision, packet.Life)) return;
                authoredTombstones.Remove(packet.Entity);
                if (!pending.ContainsKey(packet.Entity)) snapshotWork.Enqueue(packet.Entity);
                pending[packet.Entity] = packet;
                if (packet.HasPresentation) visualWork.Remove(packet.Entity);
                else DiscardInvalidUpdate(visualWork, packet);
                DiscardInvalidUpdate(poseWork, packet);
                DiscardInvalidUpdate(checkpointWork, packet);
                break;
            case CombatKind.WorldImpact or CombatKind.WorldDeathEffect when !owns && CanReceiveRemotePresentation && settlement.AcceptPresentation(packet):
                if (actors.TryGetValue(packet.Entity, out var currentActor) && currentActor.Revision != 0 &&
                    currentActor.Lifecycle == packet.Lifecycle && currentActor.Life == EnemyLife.Alive && !currentActor.LocalAftermath &&
                    currentActor.Health != null && currentActor.Object.activeInHierarchy)
                    settlement.PlayPresentation(packet, currentActor.Health);
                else if (pending.TryGetValue(packet.Entity, out var initial) && initial.Lifecycle == packet.Lifecycle && initial.Life == EnemyLife.Alive)
                {
                    if (!presentationWork.TryGetValue(packet.Entity, out var queue))
                        presentationWork.Add(packet.Entity, queue = new Queue<CombatPacket>());
                    if (queue.Count < 16) queue.Enqueue(packet);
                }
                break;
            case CombatKind.WorldPose when !owns:
                KeepLatest(poseWork, packet);
                break;
            case CombatKind.WorldAudio when !owns && CanReceiveRemotePresentation && !pending.ContainsKey(packet.Entity) &&
                actors.TryGetValue(packet.Entity, out var audible) && audible.Revision != 0 &&
                audible.Lifecycle == packet.Lifecycle && audible.Life == EnemyLife.Alive && !audible.LocalAftermath && packet.Revision > audible.Audio:
                audible.Audio = packet.Revision;
                if (audioWork.Count < 32) audioWork.Enqueue((packet, Stopwatch.GetTimestamp()));
                break;
            case CombatKind.WorldVisual when !owns:
                KeepLatest(visualWork, packet);
                break;
            case CombatKind.WorldCheckpoint when !owns:
                KeepLatest(checkpointWork, packet);
                break;
            case CombatKind.WorldHit:
                if (deferredHits.Count < MaxDeferredHits) deferredHits.Enqueue((packet, Stopwatch.GetTimestamp()));
                break;
        }
    }

    private void DrainDeferredHits()
    {
        using var measurement = CombatTiming.Measure("WorldCombat.DrainDeferredHits");
        long now = Stopwatch.GetTimestamp();
        for (int remaining = Math.Min(deferredHits.Count, 8); remaining > 0; remaining--)
        {
            var (packet, arrived) = deferredHits.Dequeue();
            if (now - arrived > DeferredHitLifetime || packet.Epoch != epoch || packet.Attempt != attempt || packet.Visit != visit) continue;
            if (!owns || !ready || !actors.TryGetValue(packet.Entity, out var target) || target.Health == null || !target.Object.activeInHierarchy)
            {
                deferredHits.Enqueue((packet, arrived));
                continue;
            }
            if (target.Lifecycle != packet.Lifecycle || target.Life != EnemyLife.Alive) continue;
            var key = (packet.AttackerConnection, packet.AttackerVisit);
            if (!attacks.TryGetValue(key, out var window)) attacks.Add(key, window = new AttackSequenceWindow());
            if (!window.TryAccept(packet.AttackSequence)) continue;
            hitSource ??= new GameObject("SilkConnect forwarded native hit") { hideFlags = HideFlags.DontSave };
            using (var hitSettlement = settlement.Replay(packet, hitSource))
            {
                replaying = true;
                try
                {
                    NativeHitSettlement.ReplayEnemyHit(target.Health, packet, hitSource);
                    hitSettlement.Complete();
                }
                finally { replaying = false; }
            }
            Publish(target);
        }
    }
    private void Apply(CombatPacket packet)
    {
        using var measurement = CombatTiming.Measure("WorldCombat.ApplySnapshot");
        if (scopeId != 0 && !CanApplyScopeState) return;
        if (!actors.TryGetValue(packet.Entity, out var actor))
        {
            if (packet.Life != EnemyLife.Alive && !presentationWork.ContainsKey(packet.Entity))
            {
                // Scene objects can bind after an early baseline. Retain their terminal
                // state outside the promotion barrier so absent objects never stall it.
                if (!packet.Spawned) authoredTombstones[packet.Entity] = packet;
                pending.Remove(packet.Entity);
                presentationWork.Remove(packet.Entity);
                return;
            }
            if (!packet.Spawned) return;
            // Native intros may have already instantiated the authored actor on
            // this visitor. Adopt that exact object instead of duplicating it.
            var registry = active ?? this;
            var native = registry.scannedHealth.FirstOrDefault(item => item.SpawnPath == packet.ObjectPath &&
                item.Health != null && !registry.Contains(item.Health) && !reserved(item.Health) &&
                item.Health.GetComponentInParent<BattleWave>(true) == null && PrefabName(item.Health.name) == packet.Prefab).Health;
            if (native != null) actor = Bind(native.gameObject, packet.Entity, packet.ObjectPath, packet.Prefab, true);
            if (actor == null)
            {
            var prefab = (active ?? this).FindReplicaPrefab(packet.Prefab);
            if (prefab == null) return; // Retain for a prefab loaded by the native controller later.
            applying = true;
            try
            {
                var staging = new GameObject("SilkConnect world staging");
                staging.SetActive(false);
                try
                {
                    var created = UnityEngine.Object.Instantiate(prefab, new Vector3(packet.X, packet.Y), Quaternion.identity, staging.transform);
                    created.SetActive(false);
                    created.AddComponent<RemoteCombatObject>();
                    foreach (var damage in created.GetComponentsInChildren<DamageEnemies>(true)) damage.enabled = false;
                    actor = Bind(created, packet.Entity, packet.ObjectPath, packet.Prefab, true);
                    created.transform.SetParent(null, true);
                }
                finally { UnityEngine.Object.Destroy(staging); }
            }
            finally { applying = false; }
            if (actor == null) return;
            }
        }
        pending.Remove(packet.Entity);
        if (actor.LocalAftermath && actor.Lifecycle == packet.Lifecycle) return;
        bool newLife = actor.Lifecycle != packet.Lifecycle;
        actor.SnapshotEpoch = epoch;
        actor.Lifecycle = packet.Lifecycle; actor.Revision = packet.Revision; actor.Hp = packet.Hp; actor.Life = packet.Life;
        if (newLife)
        {
            actor.LocalAftermath = false;
            actor.Checkpoint = 0;
            actor.NativeCheckpoint = null;
            actor.SentBoneRecovery = actor.StagedBoneRecovery = null;
            actor.CompactVisual?.ResetCadence();
            actor.CapturedNativeState = actor.RestoreError = "";
            actor.RestoredNative = false; actor.NextNativeRestore = actor.NextNativeSample = actor.NextVisualSample = 0;
            settlement.Synchronize(true, scopeId, epoch, attempt, actor.Id, actor.Lifecycle);
            actor.Pose = actor.Visual = actor.Audio = 0; actor.NextVisualSample = 0;
            if (actor.Object != null)
            {
                NativeFsmCheckpoint.Forget(actor.Object.transform);
                ReplicaMotion.Release(actor.Object.transform);
                actor.Object.GetComponent<ReplicaPresentation>()?.Release();
                if (actor.Health != null) RapidAttackIsolation.Forget(actor.Health);
            }
        }
        applying = true;
        try
        {
            if (actor.Object == null || actor.LocalAftermath) { presentationWork.Remove(packet.Entity); return; }
            JArray? parsedPresentation = null;
            if (presentationWork.TryGetValue(packet.Entity, out var effects))
            {
                presentationWork.Remove(packet.Entity);
                // Reliable events can follow a queued spawn and precede its terminal
                // snapshot within one network update. Play them before hiding it.
                if (!owns && actor.Health != null)
                {
                    if (!actor.Object.activeSelf) actor.Object.SetActive(true);
                    if (packet.Life == EnemyLife.Alive)
                    {
                        // The effects may read the just-spawned pose. Reuse the decoded data
                        // when restoring the snapshot's visual and contact state afterward.
                        if (actor.BoneReplica == null && actor.CompactVisual == null) parsedPresentation = ReplicaPresentation.Decode(packet.Presentation);
                        Pose(actor, packet, immediate: true, parsedPresentation: parsedPresentation);
                    }
                    while (effects.TryDequeue(out var effect))
                        if (effect.Lifecycle == packet.Lifecycle) settlement.PlayPresentation(effect, actor.Health);
                }
            }
            if (packet.Life == EnemyLife.Alive)
            {
                bool activating = !actor.Object.activeSelf;
                if (actor.Frozen && (activating || newLife || actor.Pose == 0))
                    SuppressContact(actor);
                if (!actor.Object.activeSelf) actor.Object.SetActive(true);
                if (actor.Health != null)
                {
                    if (newLife || actor.Health.isDead) actor.Health.SetIsDead(false);
                    actor.Health.hp = packet.Hp;
                }
                Freeze(actor, !ready || !owns);
                if (actor.BoneReplica != null) SuppressContact(actor);
                else if (actor.Object.GetComponent<ReplicaPresentation>() is { } presentation)
                {
                    presentation.ReleaseUnconfirmedColliders();
                    if (actor.Frozen && (activating || newLife || actor.Pose == 0)) presentation.SuppressContact();
                }
                Pose(actor, packet, parsedPresentation: parsedPresentation);
            }
            else
            {
                actor.NativeCheckpoint = null;
                Freeze(actor, false);
                if (packet.Life == EnemyLife.Dead && actor.Health != null)
                {
                    actor.Health.hp = 0;
                    actor.Health.SetIsDead(true);
                    if (encounters.CompletesThroughActorDeath(scopeId, actor.Path))
                    {
                        var position = actor.Object.transform.position;
                        actor.Object.transform.position = new Vector3(packet.X, packet.Y, position.z);
                    }
                }
                if (actor.Object != null) actor.Object.SetActive(false);
            }
        }
        finally { applying = false; }
    }
    private GameObject? FindReplicaPrefab(string prefab)
    {
        if (replicaPrefabs.TryGetValue(prefab, out var cached))
        {
            if (cached != null) return cached;
            if (replicaPrefabIndexBuilt && Time.unscaledTime < nextReplicaPrefabs) return null;
        }
        if (!replicaPrefabIndexBuilt || Time.unscaledTime >= nextReplicaPrefabs)
        {
            replicaPrefabIndexBuilt = true;
            nextReplicaPrefabs = Time.unscaledTime + 5f;
            replicaPrefabs.Clear();
            foreach (var candidate in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (candidate == null || candidate.scene.IsValid()) continue;
                string key = candidate.name;
                if (replicaPrefabs.ContainsKey(key)) continue;
                if (candidate.GetComponent<HealthManager>() != null || candidate.GetComponentInChildren<DamageHero>(true) != null)
                    replicaPrefabs[key] = candidate;
            }
        }
        if (!replicaPrefabs.TryGetValue(prefab, out cached)) replicaPrefabs[prefab] = null;
        return cached;
    }
    private void Pose(Actor actor, CombatPacket packet, bool immediate = false, JArray? parsedPresentation = null)
    {
        if (packet.HasNativeState) actor.NativeCheckpoint = packet;
        actor.ResumeVelocity = new Vector2(packet.VelocityX, packet.VelocityY);
        if (actor.Object == null || actor.LocalAftermath) return;
        var position = actor.Object.transform.position; position.x = packet.X; position.y = packet.Y;
        bool initialPosition = actor.Pose == 0 && packet.Kind == CombatKind.WorldSnapshot;
        ReplicaMotion.For(actor.Object.transform).Push(position, immediate || initialPosition);
        if (packet.Kind == CombatKind.WorldSnapshot && packet.HasPresentation)
            ApplyVisual(actor, packet.Presentation, true, parsedPresentation);
        var scale = actor.Object.transform.localScale; scale.x = Mathf.Abs(scale.x) * packet.Facing; actor.Object.transform.localScale = scale;
    }
    private static void ApplyVisual(Actor actor, string payload, bool snapshot = false, JArray? parsed = null)
    {
        if (actor.BoneReplica != null) actor.BoneReplica.ApplyVisual(payload);
        else if (actor.CompactVisual != null && actor.CompactVisual.ApplyVisual(payload)) return;
        else ReplicaPresentation.For(actor.Object.transform).Apply(payload, snapshot, parsed);
    }

    private static void SuppressContact(Actor actor, bool unconfirmed = false)
    {
        if (actor.BoneReplica != null) actor.BoneReplica.SuppressContact(unconfirmed);
        else if (actor.CompactVisual != null) actor.CompactVisual.SuppressContact(unconfirmed);
        else ReplicaPresentation.For(actor.Object.transform).SuppressContact(unconfirmed);
    }

    private static void DiscardInvalidUpdate(Dictionary<ulong, CombatPacket> queue, CombatPacket baseline)
    {
        if (queue.TryGetValue(baseline.Entity, out var update) &&
            (update.Lifecycle != baseline.Lifecycle || baseline.Life != EnemyLife.Alive)) queue.Remove(baseline.Entity);
    }

    private void KeepLatest(Dictionary<ulong, CombatPacket> queue, CombatPacket packet)
    {
        // Reliable creation comes first. A compact pose that crosses that barrier
        // can be dropped and recovered by the next pose or the periodic repair.
        if (pending.TryGetValue(packet.Entity, out var baseline))
        {
            if (baseline.Lifecycle != packet.Lifecycle || baseline.Life != EnemyLife.Alive) return;
        }
        else if (!actors.TryGetValue(packet.Entity, out var actor) || actor.Revision == 0 ||
            actor.Lifecycle != packet.Lifecycle || actor.Life != EnemyLife.Alive) return;
        if (queue.TryGetValue(packet.Entity, out var prior) && (prior.Lifecycle > packet.Lifecycle ||
            prior.Lifecycle == packet.Lifecycle && prior.Revision >= packet.Revision)) return;
        if (packet.Kind == CombatKind.WorldPose && packet.PoseQueuedAt == 0 && CombatTiming.IsWindowOpen) packet.PoseQueuedAt = Stopwatch.GetTimestamp();
        queue[packet.Entity] = packet;
    }

    private void ClearWork()
    {
        deferredHits.Clear();
        while (entryHits.Count != 0) settlement.ForgetUnsent(entryHits.Dequeue().Packet);
        pending.Clear(); authoredTombstones.Clear(); snapshotWork.Clear(); poseWork.Clear(); visualWork.Clear(); checkpointWork.Clear(); audioWork.Clear(); presentationWork.Clear();
    }

    private void ApplyQueued(ref int snapshots, ref int updates, ref long poseTicks)
    {
        if (scopeId != 0 && !CanApplyScopeState) return;
        using var measure = CombatTiming.Measure("WorldCombat.ApplyQueued");
        int remaining = Math.Min(snapshotWork.Count, snapshots);
        while (remaining-- > 0 && poseTicks < PoseApplyBudgetTicks && snapshotWork.TryDequeue(out ulong entity))
        {
            if (!pending.TryGetValue(entity, out var snapshot)) continue;
            snapshots--;
            long started = Stopwatch.GetTimestamp();
            using (PerformanceTrace.BeginSync(35)) Apply(snapshot);
            poseTicks += Stopwatch.GetTimestamp() - started;
            if (pending.ContainsKey(entity)) snapshotWork.Enqueue(entity);
            else PerformanceTrace.AppliedSync(10, snapshot.PoseQueuedAt);
        }
        ApplyUpdates(checkpointWork, ref updates, ref poseTicks);
        if (!owns && CanReceiveRemotePresentation)
        {
            ApplyUpdates(visualWork, ref updates, ref poseTicks);
            ApplyUpdates(poseWork, ref updates, ref poseTicks);
        }
        if (pendingReady && pending.Count == 0 && checkpointWork.Count == 0 && PrepareNativePromotion())
        {
            pendingReady = false;
            room.SendCombat(new CombatPacket { Kind = CombatKind.WorldReady, Visit = visit, Epoch = epoch });
        }
    }

    private void DrainAudio(ref bool replayed)
    {
        if (!audioWork.TryPeek(out var oldest)) return;
        if (CombatTiming.IsWindowOpen) CombatTiming.ObserveBacklog("WorldAudio", audioWork.Count, oldest.QueuedAt);
        long now = Stopwatch.GetTimestamp();
        while (audioWork.TryPeek(out oldest) && now - oldest.QueuedAt >= AudioLifetime) audioWork.Dequeue();
        if (scopeId != 0 && !CanReceiveRemotePresentation) return;
        for (int remaining = 4; remaining > 0 && audioWork.TryPeek(out var next); remaining--)
        {
            var audio = next.Packet;
            if (pending.ContainsKey(audio.Entity) || !actors.TryGetValue(audio.Entity, out var owner) ||
                owner.Life != EnemyLife.Alive || owner.Lifecycle != audio.Lifecycle || owner.LocalAftermath)
            {
                audioWork.Dequeue();
                continue;
            }
            if (!CosmeticFrameBudget.CanStart(firstInLane: !replayed)) break;
            audioWork.Dequeue();
            replayed = true;
            long started = CosmeticFrameBudget.StartItem();
            NativeCombatActions.Replay(audio);
            CosmeticFrameBudget.FinishItem("WorldAudio.Replay", started);
        }
    }

    private void ApplyUpdates(Dictionary<ulong, CombatPacket> queue, ref int updates)
    {
        long unused = 0;
        ApplyUpdates(queue, ref updates, ref unused);
    }

    private void ApplyUpdates(Dictionary<ulong, CombatPacket> queue, ref int updates, ref long poseTicks)
    {
        if (updates == 0 || queue.Count == 0) return;
        // Entities with unfinished baselines must not starve unrelated updates.
        eligibleUpdates.Clear();
        foreach (var id in queue.Keys)
        {
            if (pending.ContainsKey(id) || !actors.TryGetValue(id, out var candidate) || candidate.Revision == 0) continue;
            eligibleUpdates.Add(id);
            if (eligibleUpdates.Count == updates) break;
        }
        foreach (var entity in eligibleUpdates)
        {
            var packet = queue[entity];
            var actor = actors[entity];
            if (actor.Lifecycle < packet.Lifecycle) continue;
            // Yield between whole native/visual items; keep reliable repair work queued.
            if (poseTicks >= PoseApplyBudgetTicks) break;
            queue.Remove(entity);
            if (actor.Lifecycle != packet.Lifecycle || actor.Life != EnemyLife.Alive || actor.LocalAftermath) continue;
            updates--;
            long started = Stopwatch.GetTimestamp();
            switch (packet.Kind)
            {
                case CombatKind.WorldCheckpoint when packet.Revision > actor.Checkpoint:
                    actor.Checkpoint = packet.Revision;
                    actor.NativeCheckpoint = packet;
                    break;
                case CombatKind.WorldVisual when packet.Revision > actor.Visual && actor.Object != null:
                    bool firstVisual = actor.Visual == 0;
                    actor.Visual = packet.Revision;
                    if (packet.Revision > actor.Pose)
                    {
                        actor.Pose = packet.Revision;
                        // Snap standalone contact objects only on their initial visual frame (or
                        // when inactive/teleported via PositionHistory) so moving bells/projectiles
                        // interpolate smoothly instead of snapping every 200ms keyframe.
                        Pose(actor, packet, immediate: actor.Health == null && firstVisual);
                    }
                    ApplyVisual(actor, packet.Presentation);
                    PerformanceTrace.AppliedSync(11, packet.PoseQueuedAt);
                    break;
                case CombatKind.WorldPose when packet.Revision > actor.Pose:
                    CombatTiming.ObservePoseWait(packet.PoseQueuedAt);
                    actor.Pose = packet.Revision;
                    Pose(actor, packet);
                    PerformanceTrace.AppliedSync(12, packet.PoseQueuedAt);
                    break;
            }
            poseTicks += Stopwatch.GetTimestamp() - started;
        }
    }

    internal void Tick()
    {
        using var measurement = CombatTiming.Measure("WorldCombat.Tick");
        if (room.IsConnected && scene == SceneManager.GetActiveScene().name)
        {
            using (PerformanceTrace.BeginSync(25)) BindScannedHealth();
            using (PerformanceTrace.BeginSync(26)) TickNativeObservations();
        }
        int samples = SamplesPerFrame, snapshots = SnapshotsPerFrame, updates = UpdatesPerFrame;
        long poseTicks = 0;
        using (PerformanceTrace.BeginSync(27))
        {
            foreach (var scope in scopes.Values) scope.Tick(ref samples, ref snapshots, ref updates, ref poseTicks);
            Tick(ref samples, ref snapshots, ref updates, ref poseTicks);
        }
        if (audioWork.Count == 0 && !scopes.Values.Any(scope => scope.audioWork.Count > 0)) return;
        var audioScopes = activeAudioScopes;
        audioScopes.Clear();
        audioScopes.Add(this);
        foreach (var scope in scopes.Values) audioScopes.Add(scope);
        int first = nextAudioScope % audioScopes.Count;
        nextAudioScope = (first + 1) % audioScopes.Count;
        bool replayed = false;
        for (int i = 0; i < audioScopes.Count; i++)
            audioScopes[(first + i) % audioScopes.Count].DrainAudio(ref replayed);
        audioScopes.Clear();
    }

    private void Tick(ref int samples, ref int snapshots, ref int updates, ref long poseTicks)
    {
        using (PerformanceTrace.BeginSync(28)) SynchronizeScope();
        using (PerformanceTrace.BeginSync(29)) ApplyQueued(ref snapshots, ref updates, ref poseTicks);
        using (PerformanceTrace.BeginSync(30))
        {
            if (entryHits.Count != 0) DrainEntryHits();
            if (deferredHits.Count != 0) DrainDeferredHits();
        }
        if (!ready || !owns || !room.IsConnected || sampling.Count == 0) return;
        using var measure = CombatTiming.MeasureWindow("WorldCombat.AuthoritySample");
        using var sampleTrace = PerformanceTrace.BeginSync(31);
        float now = Time.unscaledTime;
        Actor? checkpoint = null;
        Actor? visual = null;
        int remaining = sampling.Count;
        while (remaining-- > 0 && samples > 0)
        {
            if (sampleCursor >= sampling.Count) sampleCursor = 0;
            var actor = sampling[sampleCursor++];
            if (actor.LocalAftermath || actor.NextSample > now) continue;
            if (actor.Object == null && actor.Life != EnemyLife.Alive) continue;
            samples--;
            actor.NextSample = Math.Max(actor.NextSample + SampleInterval, now + .015f);
            Publish(actor);
            if (actor.Object == null || !actor.Object.activeInHierarchy || actor.Life != EnemyLife.Alive) continue;
            var point = actor.Object.transform.position;
            var velocity = actor.Body != null ? actor.Body.linearVelocity : Vector2.zero;
            var pose = (point.x, point.y, velocity.x, velocity.y, actor.Object.transform.localScale.x >= 0 ? 1f : -1f);
            if (actor.BoneReplica is { } bone)
            {
                PublishBoneRecovery(actor);
                if (room.HasSceneAudience)
                {
                    string delta = bone.CaptureVisual(now, actor.ResumePresentation);
                    actor.ResumePresentation = false;
                    if (delta.Length != 0) SendVisual(actor, delta, pose, now);
                    else if (actor.Pose == 0 || pose != actor.SentPose || now >= actor.PoseRepairAt) SendPose(actor, pose, now + .2f);
                }
                else
                {
                    actor.ResumePresentation = true;
                    if (now >= actor.PoseRepairAt) SendPose(actor, pose, now + 1f);
                }
                continue;
            }
            if (UsesSoloCadence(actor))
            {
                actor.HadSceneAudience = false;
                if (!actor.ResumePresentation)
                {
                    actor.ResumePresentation = true;
                    actor.PoseRepairAt = now;
                }
                if (now >= actor.PoseRepairAt) SendPose(actor, pose, now + 1f);
            }
            else if (IsOrdinaryActor(actor))
            {
                // Keep the ordinary stream light. A full visual keyframe is
                // selected below and shares one per-frame heavy-work slot with
                // the recovery checkpoint.
                bool hasAudience = room.HasSceneAudience;
                if (hasAudience && !actor.HadSceneAudience)
                {
                    actor.NextNativeSample = 0;
                    actor.NextVisualSample = now;
                }
                actor.HadSceneAudience = hasAudience;
                if (hasAudience && actor.CompactVisual is { } compact)
                {
                    string delta = compact.CaptureVisual(now, actor.ResumePresentation);
                    actor.ResumePresentation = false;
                    if (delta.Length != 0) SendVisual(actor, delta, pose, now);
                    else if (actor.Health != null && !actor.Spawned)
                    {
                        if (WorldPoseCadence.ShouldSend(pose, actor.SentPose, actor.Pose == 0, now >= actor.PoseRepairAt))
                        {
                            float repair = WorldPoseCadence.IsQuiet(pose) ? WorldPoseCadence.QuietRepairSeconds : WorldPoseCadence.MovingRepairSeconds;
                            SendPose(actor, pose, now + repair);
                        }
                    }
                    else if (actor.Pose == 0 || pose != actor.SentPose || now >= actor.PoseRepairAt)
                        SendPose(actor, pose, now + .2f);
                }
                else
                {
                    if (hasAudience && (actor.ResumePresentation || now >= actor.NextVisualSample) &&
                        (visual == null || (actor.ResumePresentation && !visual.ResumePresentation) ||
                         actor.NextVisualSample < visual.NextVisualSample))
                        visual = actor;
                    if (actor.Health != null && !actor.Spawned)
                    {
                        if (WorldPoseCadence.ShouldSend(pose, actor.SentPose, actor.Pose == 0, now >= actor.PoseRepairAt))
                        {
                            float repair = WorldPoseCadence.IsQuiet(pose) ? WorldPoseCadence.QuietRepairSeconds : WorldPoseCadence.MovingRepairSeconds;
                            SendPose(actor, pose, now + repair);
                        }
                    }
                    else if (actor.Pose == 0 || pose != actor.SentPose || now >= actor.PoseRepairAt)
                        SendPose(actor, pose, now + .2f);
                }
            }
            else
            {
                var visualSource = ReplicaPresentation.For(actor.Object.transform);
                if (actor.ResumePresentation)
                {
                    actor.ResumePresentation = false;
                    visualSource.RequestKeyframe();
                    actor.NextNativeSample = 0;
                }
                string presentation = visualSource.Capture();
                if (presentation.Length != 0)
                {
                    var visualPacket = Packet(actor, CombatKind.WorldVisual);
                    visualPacket.Revision = ++actor.Pose;
                    actor.SentPose = pose;
                    actor.PoseRepairAt = now + .2f;
                    visualPacket.Presentation = presentation;
                    room.SendCombat(visualPacket);
                }
                else if (actor.Pose == 0 || pose != actor.SentPose || now >= actor.PoseRepairAt)
                    SendPose(actor, pose, now + .2f);
            }
            if (!UsesSoloCadence(actor) && now >= actor.NextNativeSample &&
                (checkpoint == null || actor.NextNativeSample < checkpoint.NextNativeSample))
                checkpoint = actor;
        }

        if (checkpoint != null)
        {
            using var measurement = CombatTiming.Measure("WorldCombat.LegacyRecovery");
            using var checkpointTrace = PerformanceTrace.BeginSync(37);
            string prior = checkpoint.CapturedNativeState, native = CaptureNative(checkpoint);
            if (native.Length != 0 && native != prior)
            {
                var frame = Packet(checkpoint, CombatKind.WorldCheckpoint);
                frame.Revision = ++checkpoint.Checkpoint;
                frame.RecoveryOnly = IsOrdinaryActor(checkpoint);
                frame.NativeState = native;
                room.SendCombat(frame);
            }
        }
        if (visual != null && checkpoint == null)
        {
            using var measurement = CombatTiming.Measure("WorldCombat.VisualKeyframe");
            using var visualTrace = PerformanceTrace.BeginSync(38);
            var visualSource = ReplicaPresentation.For(visual.Object.transform);
            if (visual.ResumePresentation)
            {
                visual.ResumePresentation = false;
                visualSource.RequestKeyframe();
            }
            string presentation = visualSource.Capture();
            visual.NextVisualSample = now + .2f;
            if (presentation.Length != 0)
            {
                var visualPoint = visual.Object.transform.position;
                var visualVelocity = visual.Body != null ? visual.Body.linearVelocity : Vector2.zero;
                visual.SentPose = (visualPoint.x, visualPoint.y, visualVelocity.x, visualVelocity.y,
                    visual.Object.transform.localScale.x >= 0 ? 1f : -1f);
                visual.PoseRepairAt = now + .2f;
                var visualPacket = Packet(visual, CombatKind.WorldVisual);
                visualPacket.Revision = ++visual.Pose;
                visualPacket.Presentation = presentation;
                room.SendCombat(visualPacket);
            }
        }
    }
    // BellBeast's eight authored bells use the regular pose/keyframe lane. Their
    // full per-sample hierarchy capture flooded frames when multiple bells moved.
    private bool IsOrdinaryActor(Actor actor) => scopeId == 0 &&
        (actor.AuthoredBell || !actor.BossActor);
    private bool UsesSoloCadence(Actor actor) => !room.HasSceneAudience &&
        (IsOrdinaryActor(actor) || scopeId != 0 && !encounters.IsBossScope(scopeId));

    private void PublishBoneRecovery(Actor actor)
    {
        if (actor.BoneReplica?.Observe() is not { } state || actor.SentBoneRecovery is { } prior && state.Equals(prior)) return;
        var packet = Packet(actor, CombatKind.WorldCheckpoint);
        packet.Revision = ++actor.Checkpoint;
        packet.RecoveryOnly = true;
        packet.NativeState = state.Encode();
        room.SendCombat(packet);
        actor.SentBoneRecovery = state;
    }

    private void SendVisual(Actor actor, string presentation, (float X, float Y, float Vx, float Vy, float Facing) pose, float now)
    {
        var packet = Packet(actor, CombatKind.WorldVisual);
        packet.Revision = ++actor.Pose;
        actor.SentPose = pose;
        actor.PoseRepairAt = now + .2f;
        packet.Presentation = presentation;
        room.SendCombat(packet);
    }

    private void SendPose(Actor actor, (float X, float Y, float Vx, float Vy, float Facing) pose, float repairAt)
    {
        var packet = Packet(actor, CombatKind.WorldPose);
        packet.Revision = ++actor.Pose;
        actor.SentPose = pose;
        actor.PoseRepairAt = repairAt;
        room.SendCombat(packet);
    }

    internal static bool IsExpiredCheckpointObject(string path) => active is { } root &&
        root.scopes.Values.Prepend(root).Any(scope => scope.referenceLifetimes.IsExpired(path, scope.scopeId, scope.attempt));
    internal static GameObject? ResolveCheckpointObject(string path)
    {
        if (active == null) return null;
        return active.scopes.Values.Prepend(active).SelectMany(scope => scope.actors.Values)
            .FirstOrDefault(actor => actor.Path == path && actor.Life == EnemyLife.Alive && actor.Object != null)?.Object;
    }
    internal static string ScopeStatus(ushort id) => active is not { } root || !root.scopes.TryGetValue(id, out var scope) ? "scope=missing" :
        $"baseline={scope.scopeBaseline} pending={scope.pending.Count} unresolved={string.Join(",", scope.pending.Values.Select(item => item.Entity + ":" + item.Prefab + ":" + item.Life))}";
    internal static bool ScopePrepared(ushort id) => active is { } root && root.scopes.TryGetValue(id, out var scope) &&
        scope.scopeBaseline && scope.pending.Count == 0 && scope.checkpointWork.Count == 0 && scope.PrepareNativePromotion();
    internal static void FlushScope(ushort id)
    {
        if (active is not { } root || !root.scopes.TryGetValue(id, out var scope) || !scope.owns || !scope.ready) return;
        foreach (var actor in scope.actors.Values.ToArray()) scope.Publish(actor);
    }
    private CombatPacket Packet(Actor actor, CombatKind kind)
    {
        var point = actor.Object != null ? actor.Object.transform.position : Vector3.zero;
        var velocity = actor.Body != null ? actor.Body.linearVelocity : Vector2.zero;
        return new CombatPacket { Kind = kind, Visit = visit, Epoch = epoch, EncounterId = scopeId, Attempt = attempt, Entity = actor.Id, Lifecycle = actor.Lifecycle,
            Revision = actor.Revision, ObjectPath = actor.Path, Prefab = actor.Prefab, Spawned = actor.Spawned,
            Hp = actor.Hp, Life = actor.Life, X = point.x, Y = point.y, VelocityX = velocity.x, VelocityY = velocity.y,
            Facing = actor.Object == null || actor.Object.transform.localScale.x >= 0 ? 1 : -1,
            // Anchor a new incarnation before the first periodic checkpoint.
            // HP-only publishes use the independent visual and recovery streams.
            Presentation = kind == CombatKind.WorldPublish && (scopeId == 0 || actor.Revision == 1) &&
                !UsesSoloCadence(actor) && !IsOrdinaryActor(actor) && actor.Object != null && actor.Life == EnemyLife.Alive
                ? ReplicaPresentation.For(actor.Object.transform).Capture(force: true) : "",
            NativeState = kind == CombatKind.WorldPublish && (scopeId == 0 || actor.Revision == 1) &&
                !UsesSoloCadence(actor) && !IsOrdinaryActor(actor) ? CaptureNative(actor) : "" };
    }
    private string CaptureNative(Actor actor)
    {
        if (actor.Object == null || actor.Life != EnemyLife.Alive) return "";
        if (Time.unscaledTime < actor.NextNativeSample) return actor.CapturedNativeState;
        float interval = IsOrdinaryActor(actor) ? 1.5f : .75f;
        actor.NextNativeSample = Time.unscaledTime + interval;
        var data = NativeFsmCheckpoint.Capture(actor.Object.transform);
        string text = data.Count == 0 ? "" : data.ToString(Newtonsoft.Json.Formatting.None);
        actor.CapturedNativeState = text.Length <= 65536 ? text : new JArray(new JObject
        { ["unavailable"] = "Native checkpoint exceeds 65536 characters; promotion requires an adapter." }).ToString(Newtonsoft.Json.Formatting.None);
        return actor.CapturedNativeState;
    }
    private void Publish(Actor actor, CombatPacket? credit = null, int applied = 0)
    {
        if (actor.LocalAftermath) return;
        // Lace's native death removes the authored actor after publishing its killing hit.
        // Keep that tombstone and its corpse origin for visitors entering after completion.
        if (actor.Life == EnemyLife.Dead && encounters.CompletesThroughActorDeath(scopeId, actor.Path)) return;
        int hp = actor.Health != null ? Math.Max(0, actor.Health.hp) : actor.Hp;
        // A special-death Boss may set zero HP / isDead during a native phase
        // or local ending. Its controller, rather than that transient HP write,
        // owns the terminal boundary. Keep one incarnation through refills.
        bool stagedBoss = actor.Health is { hasSpecialDeath: true } && encounters.IsBossScope(scopeId);
        bool specialDeathBoss = actor.Health is { hasSpecialDeath: true } && BossOutcomeSync.IsBossScene(scene);
        var life = actor.Health != null && !stagedBoss && (actor.Health.isDead || (!specialDeathBoss && hp == 0)) ? EnemyLife.Dead :
            actor.Object == null || !actor.Object.activeInHierarchy ? EnemyLife.Retired : EnemyLife.Alive;
        if (actor.Revision == 0 && life != EnemyLife.Alive) return;
        if (actor.Revision > 0 && hp == actor.Hp && life == actor.Life && (credit == null || applied == 0)) return;
        if (life == EnemyLife.Dead && actor.Life != EnemyLife.Dead)
            WorldAuxRuntime.NotifyNativeDropActivity();
        if (life == EnemyLife.Alive && actor.Life != EnemyLife.Alive)
        {
            actor.Lifecycle = checked(actor.Lifecycle + 1); actor.Revision = 0; actor.Pose = actor.Visual = actor.Audio = 0;
            ForgetNative(actor);
            if (actor.Health != null)
            {
                RapidAttackIsolation.Forget(actor.Health);
                SilkConnect.Scaling.DynamicHealthRuntime.ForgetBudget(actor.Health);
            }
        }
        actor.Hp = hp; actor.Life = life; actor.Revision++;
        var packet = Packet(actor, CombatKind.WorldPublish);
        if (credit != null)
        {
            packet.Attacker = credit.Attacker; packet.AttackerConnection = credit.AttackerConnection;
            packet.AttackerVisit = credit.AttackerVisit; packet.AttackSequence = credit.AttackSequence;
            packet.Damage = applied;
        }
        room.SendCombat(packet);
    }
    private static void ForgetNative(Actor actor)
    {
        actor.NativeCheckpoint = null;
        actor.SentBoneRecovery = actor.StagedBoneRecovery = null;
        actor.CapturedNativeState = actor.RestoreError = "";
        actor.RestoredNative = false; actor.NextNativeRestore = actor.NextNativeSample = actor.NextVisualSample = 0; actor.LocalAftermath = false;
        if (actor.Object == null) return;
        NativeFsmCheckpoint.Forget(actor.Object.transform);
        ReplicaMotion.Release(actor.Object.transform);
        actor.Object.GetComponent<ReplicaPresentation>()?.Release();
    }
    internal static PlayMakerFSM? BeginLocalAftermath(ushort id, string path, string fsmName, bool requireDeadSnapshot = false)
    {
        if (active == null || !active.scopes.TryGetValue(id, out var scope) ||
            scope.encounters.StateFor(id) is not { Entered: true }) return null;
        var actor = scope.actors.Values.FirstOrDefault(item => item.Path == path && item.Object != null);
        if (actor == null || requireDeadSnapshot && actor.Life != EnemyLife.Dead) return null;
        var machine = actor.Object.GetComponents<PlayMakerFSM>().SingleOrDefault(item => item.FsmName == fsmName);
        if (machine == null) return null;
        // Releasing a local authored ending is separate from applying network
        // presentation. Clear staged remote callbacks before native entry.
        ForgetNative(actor); actor.LocalAftermath = true; Freeze(actor, false);
        if (!actor.Object.activeSelf) actor.Object.SetActive(true);
        return machine;
    }
    internal static PlayMakerFSM? BeginSceneAftermath(string path, string fsmName)
    {
        if (active == null) return null;
        var actor = active.actors.Values.FirstOrDefault(item => item.Path == path && item.Object != null);
        if (actor == null) return null;
        var machine = actor.Object.GetComponents<PlayMakerFSM>().SingleOrDefault(item => item.FsmName == fsmName);
        if (machine == null) return null;
        ForgetNative(actor); actor.LocalAftermath = true; Freeze(actor, false);
        if (!actor.Object.activeSelf) actor.Object.SetActive(true);
        return machine;
    }
    internal static void HideSceneActor(string path)
    {
        if (active == null) return;
        var actor = active.actors.Values.FirstOrDefault(item => item.Path == path && item.Object != null);
        if (actor == null) return;
        ForgetNative(actor); actor.LocalAftermath = true;
        if (actor.Object.activeSelf) actor.Object.SetActive(false);
    }
    private static bool RestoreNative(Actor actor)
    {
        if (actor.NativeCheckpoint is not { } checkpoint || actor.Object == null || actor.Life != EnemyLife.Alive) return true;
        if (Time.unscaledTime < actor.NextNativeRestore) return false;
        actor.NextNativeRestore = Time.unscaledTime + .2f;
        if (!checkpoint.TryExpandNative(out var native, out var error) || !PrepareRecovery(actor, native, out error))
        {
            if (actor.RestoreError != error) actor.Owner.log($"[world-combat] checkpoint-wait entity={actor.Id} reason={error}");
            actor.RestoreError = error; return false;
        }
        actor.NativeCheckpoint = null; actor.RestoreError = ""; actor.RestoredNative = true;
        actor.Owner.log($"[world-combat] checkpoint-restored entity={actor.Id} epoch={actor.Owner.epoch}");
        return true;
    }
    private static bool PrepareRecovery(Actor actor, string native, out string error)
    {
        if (actor.BoneReplica == null) return NativeFsmCheckpoint.Restore(actor.Object.transform, native, out error);
        if (actor.BoneReplica.TryDecode(native, out var recovery))
        {
            actor.StagedBoneRecovery = recovery;
            error = "";
            return true;
        }
        error = "Invalid Bone_03 recovery state.";
        return false;
    }

    private bool PrepareNativePromotion()
    {
        using var promotionTrace = PerformanceTrace.BeginSync(36);
        using var batch = NativeFsmCheckpoint.BeginRestoreBatch();
        bool complete = true;
        foreach (var actor in actors.Values)
        {
            if (actor.LocalAftermath) continue;
            if (actor.SnapshotEpoch == epoch && actor.Revision != 0 && actor.Life == EnemyLife.Alive &&
                (actor.Object == null || !actor.RestoredNative && actor.NativeCheckpoint == null))
            {
                const string reason = "Missing world native checkpoint.";
                if (actor.RestoreError != reason) log($"[world-combat] checkpoint-wait entity={actor.Id} reason={reason}");
                actor.RestoreError = reason;
                complete = false;
                continue;
            }
            if (actor.NativeCheckpoint != null && actor.Object != null && actor.Life == EnemyLife.Alive)
            {
                if (Time.unscaledTime < actor.NextNativeRestore) { complete = false; continue; }
                var budget = active ?? this;
                if (budget.nativeRestoreFrame != Time.frameCount)
                {
                    budget.nativeRestoreFrame = Time.frameCount;
                    budget.nativeRestores = 0; budget.nativeRestoreTicks = 0;
                }
                // All scopes share this allowance. Retain the authority barrier until
                // every actor is restored; never restore an entire scene in one pass.
                if (budget.nativeRestores >= 1 || budget.nativeRestoreTicks >= PoseApplyBudgetTicks)
                { complete = false; continue; }
                budget.nativeRestores++;
                long started = Stopwatch.GetTimestamp();
                using (PerformanceTrace.BeginSync(39)) complete &= RestoreNative(actor);
                budget.nativeRestoreTicks += Stopwatch.GetTimestamp() - started;
            }
        }
        return complete;
    }
    private static void Freeze(Actor actor, bool frozen)
    {
        if (actor.BoneReplica == null && frozen && actor.Object != null && (!actor.Frozen || Time.unscaledTime >= actor.NextSuspend))
        {
            NativeComponentCheckpoint.SuspendChildren(actor.Object.transform);
            actor.NextSuspend = Time.unscaledTime + .25f;
        }
        if (actor.Frozen == frozen) return;
        if (!frozen && !RestoreNative(actor)) return;
        actor.Frozen = frozen;
        if (actor.Object != null && frozen)
        {
            actor.BoneReplica?.Freeze();
            SuppressContact(actor, unconfirmed: actor.Health != null &&
                (actor.SnapshotEpoch != actor.Owner.epoch || actor.Revision == 0));
        }
        if (!frozen && actor.Object != null)
        {
            ReplicaMotion.Release(actor.Object.transform);
            actor.Object.GetComponent<ReplicaPresentation>()?.Release();
            actor.CompactVisual?.ResetCadence();
            if (actor.BoneReplica != null)
            {
                actor.BoneReplica.Release(actor.StagedBoneRecovery, actor.ResumeVelocity);
                actor.StagedBoneRecovery = null;
            }
            else ReleaseCheckpoint(actor);
        }
    }
    private static void ReleaseCheckpoint(Actor actor)
    {
        NativeComponentCheckpoint.ReleaseChildren(actor.Object.transform);
        if (actor.RestoredNative && actor.Body != null) actor.Body.linearVelocity = actor.ResumeVelocity;
        if (actor.RestoredNative && actor.Owner.owns && actor.Owner.ready) NativeFsmCheckpoint.RebindCallbacks(actor.Object.transform);
    }
    private static bool BeginNativeDispatch(Component __instance, out (Actor? Owner, bool Source, WorldCombat? Runtime) __state)
    {
        __state = (dispatchOwner, dispatchCombatSource, dispatchRuntime);
        dispatchOwner = null; dispatchCombatSource = false; dispatchRuntime = null;
        if (active is not { } root || __instance == null) return true;
        var actor = root.Owner(__instance.transform);
        var health = NativeChildOwnership.HealthOf(__instance.transform);
        var controller = health == null ? null : root.encounters.ForEnemy(health);
        dispatchOwner = actor;
        dispatchRuntime = actor?.Owner ?? (controller == null ? null : root.Scope(controller.Definition.Id));
        if (actor != null || controller != null) dispatchCombatSource = true;
        return actor != null ? !actor.Frozen || actor.Owner.applying :
            controller == null || controller.AllowsEnemyUpdate(health!);
    }
    private static bool BeginCoroutineDispatch(object __instance, ref bool __result, out (Actor? Owner, bool Source, WorldCombat? Runtime) __state)
    {
        var owner = iteratorOwners[__instance.GetType()].GetValue(__instance) as Component;
        bool allowed = BeginNativeDispatch(owner!, out __state);
        // Keep the native iterator suspended rather than completing it on a
        // replica. A successor can resume the same state after the barrier.
        if (!allowed) __result = true;
        return allowed;
    }
    private static bool BeforeCoroutineCurrent(object __instance, ref object? __result)
    {
        var owner = iteratorOwners[__instance.GetType()].GetValue(__instance) as Component;
        if (owner == null || active is not { } root) return true;
        var actor = root.Owner(owner.transform);
        bool allowed = actor != null ? !actor.Frozen || actor.Owner.applying :
            NativeChildOwnership.HealthOf(owner.transform) is not { } health || root.encounters.ForEnemy(health)?.AllowsEnemyUpdate(health) != false;
        if (allowed) return true;
        // A finished CustomYieldInstruction can be polled repeatedly within one
        // Unity frame. Keep its stored value, but yield one frame while frozen.
        __result = null;
        return false;
    }
    private static bool BeginDispatch(Fsm __instance, out (Actor? Owner, bool Source, WorldCombat? Runtime) __state)
    {
        __state = (dispatchOwner, dispatchCombatSource, dispatchRuntime); dispatchOwner = null; dispatchCombatSource = false; dispatchRuntime = null;
        if (active is not { } runtime || __instance.Owner == null) return true;
        int version = dispatchCacheVersion;
        if (dispatchCache.TryGetValue(__instance, out var cached) && cached.Version == version)
        {
            dispatchOwner = cached.Actor;
            dispatchRuntime = cached.Runtime;
            dispatchCombatSource = cached.CombatSource;
            return (cached.Runtime ?? runtime).applying || cached.Actor is not { Frozen: true };
        }
        var ownerTransform = __instance.Owner.transform;
        var actor = runtime.Owner(ownerTransform); dispatchOwner = actor;
        dispatchRuntime = actor?.Owner;
        if (dispatchRuntime == null && runtime.encounters.ForEnemyMachine(__instance) is { } controller)
            dispatchRuntime = runtime.Scope(controller.Definition.Id);
        if (dispatchRuntime == null && runtime.encounters.ForBossMachine(__instance) is { } boss)
            dispatchRuntime = runtime.Scope(boss.Id);
        dispatchCombatSource = actor != null || dispatchRuntime != null ||
            NativeChildOwnership.HealthOf(ownerTransform) != null;
        if (cached == null)
        {
            cached = new DispatchCacheEntry();
            dispatchCache.Add(__instance, cached);
        }
        cached.Version = version;
        cached.Actor = actor;
        cached.Runtime = dispatchRuntime;
        cached.CombatSource = dispatchCombatSource;
        return (dispatchRuntime ?? runtime).applying || actor is not { Frozen: true };
    }
    private static void EndDispatch((Actor? Owner, bool Source, WorldCombat? Runtime) __state) => (dispatchOwner, dispatchCombatSource, dispatchRuntime) = __state;
    private static void AfterSpawn(GameObject __result) => ObserveSpawn(__result);

    internal static void ObserveAudio(AudioSource source, AudioClip? clip, float volume)
    {
        if (clip == null || NativeAttackerEffects.IsCosmetic || dispatchOwner is not { Frozen: false } actor ||
            actor.Owner is not { owns: true, ready: true, applying: false } runtime ||
            actor.Revision == 0 || actor.Life != EnemyLife.Alive) return;
        bool bossAudioEligible = runtime.scopeId != 0 || actor.AuthoredBell ||
            actor.Health?.hasSpecialDeath == true || BossOutcomeSync.IsBossScene(runtime.scene);
        if (!bossAudioEligible) return;
        if (runtime.scopeId == 501 && actor.Health != null &&
            actor.Object.GetComponents<PlayMakerFSM>().Any(NativeBossEncounter.HasLocalSpinnerAudio)) return;
        var packet = runtime.Packet(actor, CombatKind.WorldAudio);
        packet.Revision = ++actor.Audio;
        packet.HitData = clip.name;
        var position = source.transform.position;
        packet.X = position.x; packet.Y = position.y;
        packet.VelocityX = source.pitch; packet.VelocityY = Mathf.Clamp01(volume);
        if (NativeCombatActions.ValidAudio(packet)) runtime.room.SendCombat(packet);
    }

    internal static void ObserveSpawn(GameObject __result)
    {
        var runtime = dispatchRuntime ?? active;
        runtime?.SynchronizeScope();
        if (runtime is not { owns: true, ready: true, applying: false } || SceneManager.GetActiveScene().name != runtime.scene || __result == null ||
            GlobProjectiles.OwnsSpawn(__result)) return;
        // A native pool slot can move between controllers. Keep the previous
        // entity's tombstone, but never let two scopes own the same live object.
        if (active?.Owner(__result.transform) is { } previous && previous.Object == __result && previous.Owner != runtime)
            previous.Owner.DetachCheckout(previous);
        if (runtime.objects.TryGetValue(__result, out var reused))
        {
            if (dispatchOwner != null) SilkConnect.Targeting.TargetingRuntime.NotifyAuthoritySpawn(dispatchOwner.Object, __result);
            reused.NextSample = Time.unscaledTime;
            return;
        }
        if (!dispatchCombatSource) return;
        if (__result.GetComponent<HealthManager>() == null && __result.GetComponentInChildren<DamageHero>(true) == null)
        {
            if (dispatchOwner != null) WorldAuxRuntime.ObserveVisual(__result, dispatchOwner.Object, runtime);
            return;
        }
        string objectPath = CombatSceneObjects.PathOf(__result.transform);
        runtime.Bind(__result, runtime.NextSpawnId(), objectPath, PrefabName(__result.name), true);
        if (dispatchOwner != null) SilkConnect.Targeting.TargetingRuntime.NotifyAuthoritySpawn(dispatchOwner.Object, __result);
    }

    internal bool OwnsAuthorityObject(GameObject obj) =>
        obj != null && Owner(obj.transform) is { } actor && !actor.Frozen && actor.Owner.owns && actor.Owner.ready;

    internal bool IsReplicaObject(GameObject obj) =>
        obj != null && Owner(obj.transform) is { } actor && (actor.Frozen || !actor.Owner.owns || !actor.Owner.ready);
    private void DetachCheckout(Actor actor)
    {
        if (actor.Revision > 0 && actor.Life == EnemyLife.Alive && owns && ready)
        {
            actor.Life = EnemyLife.Retired;
            actor.Revision++;
            room.SendCombat(Packet(actor, CombatKind.WorldPublish));
        }
        var velocity = actor.Body != null ? actor.Body.linearVelocity : Vector2.zero;
        float angular = actor.Body != null ? actor.Body.angularVelocity : 0;
        ForgetNative(actor);
        Freeze(actor, false);
        if (actor.Body != null) { actor.Body.linearVelocity = velocity; actor.Body.angularVelocity = angular; }
        if (actor.Health != null) RapidAttackIsolation.Forget(actor.Health);
        NativeChildOwnership.Forget(actor.Object.transform);
        objects.Remove(actor.Object);
        InvalidateDispatchCache();
        actor.Object = null!; actor.Health = null; actor.Body = null;
        actor.Life = EnemyLife.Retired;
    }
    private static void BeforeRecycle(GameObject __0)
    {
        if (__0 == null || active?.Owner(__0.transform) is not { } actor ||
            actor.Owner is not { owns: true, ready: true, applying: false } runtime || actor.Life != EnemyLife.Alive) return;
        actor.Life = actor.Health != null && actor.Health.isDead ? EnemyLife.Dead : EnemyLife.Retired;
        actor.Revision++;
        runtime.room.SendCombat(runtime.Packet(actor, CombatKind.WorldPublish));
    }
    internal void Reset()
    {
        foreach (var scope in scopes.Values) scope.Reset();
        scopes.Clear();
        owns = ready = scopeBaseline = false;
        foreach (var actor in actors.Values)
        {
            actor.NativeCheckpoint = null; actor.RestoredNative = false;
            if (actor.Object != null) NativeFsmCheckpoint.Forget(actor.Object.transform);
            Freeze(actor, false);
        }
        if (scopeId == 0)
        {
            NativeCombatActions.Clear();
            VisualAssetIdentity.Reset();
            InvalidateDispatchCache();
        }
        foreach (var actor in actors.Values)
                if (actor.Object != null && actor.Spawned)
                {
                    if (scopeId != 0 && ObjectPool.IsSpawned(actor.Object)) ObjectPool.Recycle(actor.Object);
                    else if (actor.Object.GetComponent<RemoteCombatObject>() != null) UnityEngine.Object.Destroy(actor.Object);
                }
        nativeObservationRoots.Clear(); nativeObservedRoots.Clear();
        scanRoots?.Dispose(); scanRoots = null;
        scannedHealth.Clear(); rootHealth.Clear(); scannedScenes.Clear(); scanCursor = 0;
        actors.Clear(); objects.Clear(); sampling.Clear(); sampleCursor = 0; ClearWork(); referenceLifetimes.Clear(); attacks.Clear();
        replicaPrefabs.Clear(); replicaPrefabIndexBuilt = false; nextReplicaPrefabs = 0;
        if (hitSource != null) UnityEngine.Object.Destroy(hitSource); hitSource = null;
        epoch = spawnSequence = 0; visit = 0; scene = ""; owns = ready = false; nextScan = 0; pendingReady = false;
        scopeBaseline = false;
    }
    internal static void NotifyAuthorityHealthReset(HealthManager health)
    {
        if (health == null || active is not { } root) return;
        if (root.Owner(health.transform) is not { } actor || actor.Health != health) return;
        var owner = actor.Owner;
        if (!owner.owns || !owner.ready || owner.applying) return;
        // Phase refills via PlayMaker SetHP overwrite HealthManager.hp and clear isDead directly.
        // Force immediate publication so replicas never stall at 0 HP or stale phase state.
        if (health.hp > 0) actor.NextSample = 0;
        owner.Publish(actor);
    }

    internal static bool TryBossOutcomeContext(GameObject? source, out WorldAuxPacket packet)
    {
        packet = new WorldAuxPacket();
        WorldCombat? runtime = null;
        Actor? actor = null;
        if (source != null && active?.Owner(source.transform) is { } owned)
        {
            actor = owned;
            runtime = owned.Owner;
        }
        if (runtime == null) runtime = dispatchRuntime ?? (dispatchOwner != null ? dispatchOwner.Owner : null);
        if (runtime == null && active is { owns: true, ready: true } world && world.room.IsConnected)
            runtime = world;
        if (runtime == null || !runtime.owns || !runtime.ready || runtime.applying || !runtime.room.IsConnected) return false;
        packet.Session = runtime.room.SessionId;
        packet.Visit = runtime.visit;
        packet.Epoch = runtime.epoch;
        packet.Scope = runtime.scopeId;
        packet.Attempt = runtime.attempt;
        packet.Scene = runtime.scene;
        if (actor != null) { packet.Source = actor.Id; packet.SourceLife = actor.Lifecycle; }
        return true;
    }

    internal static bool TrySceneCueContext(GameObject? source, out WorldAuxPacket packet)
    {
        packet = new WorldAuxPacket();
        var runtime = dispatchRuntime ?? (dispatchOwner != null ? dispatchOwner.Owner : null);
        if (runtime == null)
        {
            if (active is { owns: true, ready: true, applying: false } world && world.room.IsConnected &&
                (dispatchCombatSource || (BossOutcomeSync.IsBossScene(world.scene) && IsBossSceneControllerSource(source))))
                runtime = world;
            else return false;
        }
        if (!runtime.owns || !runtime.ready || runtime.applying || !runtime.room.IsConnected) return false;
        packet.Session = runtime.room.SessionId;
        packet.Visit = runtime.visit;
        packet.Epoch = runtime.epoch;
        packet.Scope = runtime.scopeId;
        packet.Attempt = runtime.attempt;
        packet.Scene = runtime.scene;
        if (dispatchOwner is { } actor)
        {
            packet.Source = actor.Id;
            packet.SourceLife = actor.Lifecycle;
        }
        return true;
    }

    internal static bool IsPerPlayerAftermathNode(Transform? node)
    {
        for (var cur = node; cur != null; cur = cur.parent)
            if (cur.name is "Death Sequence" or "Death Sequence Cursed")
                return true;
        return false;
    }

    private static bool IsBossSceneControllerSource(GameObject? source)
    {
        if (source == null || !source.scene.IsValid() || source.layer == 5) return false;
        if (HeroController.UnsafeInstance is { } hero &&
            (source == hero.gameObject || source.transform.IsChildOf(hero.transform)))
            return false;
        if (IsPerPlayerAftermathNode(source.transform)) return false;
        if (source.GetComponent<TransitionPoint>() != null) return false;
        if (source.name.IndexOf("Bench", StringComparison.OrdinalIgnoreCase) >= 0) return false;
        return true;
    }

    internal static bool TryAuxiliaryContext(GameObject source, out WorldAuxPacket packet) => TryAuxiliaryContext(source, null, out packet);
    internal static bool TryAuxiliaryContext(GameObject source, WorldCombat? preferred, out WorldAuxPacket packet)
    {
        packet = new WorldAuxPacket();
        // Detached native children must carry an observed owner edge. A nearest-
        // actor fallback can commit a drop to an unrelated enemy.
        var actor = active?.Owner(source.transform);
        if (actor == null) return false;
        var runtime = preferred != null && ReferenceEquals(actor.Owner, preferred) ? preferred : actor.Owner;
        if (runtime is not { owns: true, ready: true } || !runtime.room.IsConnected || actor.Life != EnemyLife.Dead && actor.Life != EnemyLife.Alive) return false;
        packet.Session = runtime.room.SessionId; packet.Visit = runtime.visit; packet.Epoch = runtime.epoch;
        packet.Scope = runtime.scopeId; packet.Attempt = runtime.attempt; packet.Source = actor.Id; packet.SourceLife = actor.Lifecycle;
        packet.Scene = runtime.scene; packet.X = source.transform.position.x; packet.Y = source.transform.position.y; packet.Z = source.transform.position.z;
        return true;
    }
    internal static bool RefreshAuxiliary(WorldAuxPacket packet, bool requireAuthority)
    {
        if (active == null || packet.Scope != 0 && !active.scopes.TryGetValue(packet.Scope, out _)) return false;
        var runtime = packet.Scope == 0 ? active : active.scopes[packet.Scope];
        if (!runtime.room.IsConnected || runtime.visit != packet.Visit || runtime.epoch != packet.Epoch || runtime.attempt != packet.Attempt) return false;
        return !requireAuthority || runtime.owns && runtime.ready;
    }
    internal static bool AuxiliarySourceDead(ulong id, uint lifecycle)
    {
        if (active == null) return false;
        if (active.AuxiliarySourceDeadLocal(id, lifecycle)) return true;
        return active.scopes.Values.Any(scope => scope.AuxiliarySourceDeadLocal(id, lifecycle));
    }
    private bool AuxiliarySourceDeadLocal(ulong id, uint lifecycle) => actors.TryGetValue(id, out var actor) &&
        actor.Lifecycle == lifecycle && (actor.Life == EnemyLife.Dead || actor.Health is { isDead: true });
    internal static bool AuxiliaryEpochValid(WorldAuxPacket packet) => RefreshAuxiliary(packet, false);

}
#endif
