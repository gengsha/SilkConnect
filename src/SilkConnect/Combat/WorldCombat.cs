#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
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
    private readonly Dictionary<int, Actor> healthActors = new();
    private readonly HashSet<int> duplicateObjectTraces = new();
    private readonly Dictionary<ulong, CombatPacket> pending = new(), authoredTombstones = new();
    private readonly Queue<ulong> snapshotWork = new();
    private readonly Dictionary<ulong, CombatPacket> poseWork = new(), visualWork = new(), checkpointWork = new();
    private readonly WorldSampleSet<Actor> sampling = new();
    private readonly Dictionary<ulong, WorldPoseSample> batchedPoses = new(SamplesPerFrame);
    private float nextPoseFlush;
    private int scanCursor;
    private readonly List<(HealthManager Health, string? SpawnPath)> scannedHealth = new();
    private readonly HashSet<int> scannedHealthIds = new();
    private IEnumerator<GameObject>? scanRoots;
    private readonly List<HealthManager> rootHealth = new();
    private readonly HashSet<int> scannedScenes = new();
    private bool pendingReady;
    private float promotionStartedAt = -1f;
    private readonly Queue<(CombatPacket Packet, long QueuedAt)> audioWork = new();
    private readonly List<ulong> eligibleUpdates = new(UpdatesPerFrame);
    private int nextAudioScope;
    private readonly List<WorldCombat> activeAudioScopes = new();
    private readonly Dictionary<ulong, Queue<CombatPacket>> presentationWork = new();
    private readonly Dictionary<ulong, Queue<CombatPacket>> currencyDropWork = new();
    private const int SamplesPerFrame = 16, SnapshotsPerFrame = 2, UpdatesPerFrame = 16, BindsPerFrame = 4;
    private const float SampleInterval = .05f;
    private static readonly long PoseApplyBudgetTicks = Math.Max(1, Stopwatch.Frequency / 1000);
    private static readonly long AudioLifetime = Stopwatch.Frequency / 4;
    private readonly Dictionary<string, GameObject> emitterPrefabs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GameObject?> replicaPrefabs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GameObject?> corpsePrefabs = new(StringComparer.Ordinal);
    private float nextCorpseScan;
    private bool replicaPrefabIndexBuilt;
    private Dictionary<string, GameObject?>? attackPrefabs;
    private const ReplicaRootPose AttackRootPose = ReplicaRootPose.Depth | ReplicaRootPose.AngleAndFacing;
    private GameObject? replicaStaging;
    private readonly Dictionary<string, Stack<GameObject>> projectileReplicas = new(StringComparer.Ordinal);
    private const int ProjectileReplicasPerPrefab = 8;
    private sealed class DispatchCacheEntry
    {
        internal int Version;
        internal Actor? Actor;
        internal WorldCombat? Runtime;
        internal bool CombatSource;
        internal bool UnboundWorldCandidate;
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
    private readonly Queue<(WorldAuxPacket Packet, float Expires)> spineVolleys = new();
    private static readonly long DeferredHitLifetime = Stopwatch.Frequency * 2;
    // Only the root schedules observation. A visit may bind actors before anyone
    // else arrives so HP, tombstones and encounter state reach the room ledger.
    private readonly Queue<GameObject> nativeObservationRoots = new();
    private ConditionalWeakTable<GameObject, object>? nativeObservedRoots;
    private readonly HashSet<Type> nativeObservedTypes = new();
    private readonly List<MonoBehaviour> nativeBehaviours = new();
    private readonly Queue<(MethodBase Method, string Prefix, bool Dispatch)> nativePatches = new();
    private readonly HashSet<MethodBase> patched = new();
    private static readonly Dictionary<Type, FieldInfo> iteratorOwners = new();
    private static WorldCombat? active;
    private static Actor? dispatchOwner;
    private static bool dispatchCombatSource;
    private static WorldCombat? dispatchRuntime;
    private static bool applyingCurrencyDrop;
    private static readonly AccessTools.FieldRef<HealthManager, Vector3> EffectOrigin =
        AccessTools.FieldRefAccess<HealthManager, Vector3>("effectOrigin");
    private delegate void SpawnCurrency(HealthManager instance, Transform? spawnPoint, float speedMin, float speedMax,
        float angleMin, float angleMax, int smallGeo, int mediumGeo, int largeGeo, int largeSmoothGeo,
        bool geoFlash, int shellShards, bool shardFlash);
    private static readonly SpawnCurrency InvokeSpawnCurrency = AccessTools.MethodDelegate<SpawnCurrency>(
        AccessTools.Method(typeof(HealthManager), "SpawnCurrency", new[] { typeof(Transform), typeof(float), typeof(float), typeof(float), typeof(float),
            typeof(int), typeof(int), typeof(int), typeof(int), typeof(bool), typeof(int), typeof(bool) }));
    private GameObject? hitSource;
    private bool applying, replaying, owns, ready;
    private int visit;
    private ulong epoch;
    private ulong spawnSequence;
    private float nextScan;
    private int nativeRestoreFrame = -1, nativeRestores;
    private long nativeRestoreTicks;
    private float nextReplicaPrefabs;
    private int authorityReadyFrame = -1;
    private float epochReadyAt = -1f, nextUnconfirmedSweep;
    private bool hasConfirmedActorInEpoch;
    private string scene = "";
    private static readonly FieldInfo? TestActivatorActivateField = AccessTools.Field(typeof(TestGameObjectActivator), "activateGameObject");
    private static readonly FieldInfo? TestActivatorDeactivateField = AccessTools.Field(typeof(TestGameObjectActivator), "deactivateGameObject");
    private static readonly FieldInfo? TestActivatorStartedField = AccessTools.Field(typeof(TestGameObjectActivator), "hasStarted");
    private static readonly FieldInfo? ToolActivatorActivateField = AccessTools.Field(typeof(ToolGameObjectActivator), "activateGameObject");
    private static readonly FieldInfo? ToolActivatorDeactivateField = AccessTools.Field(typeof(ToolGameObjectActivator), "deactivateGameObject");
    private static readonly FieldInfo? DeactivatePdTrueTargetField = AccessTools.Field(typeof(DeactivateIfPlayerdataTrue), "objectToDeactivate");
    private static readonly FieldInfo? DeactivatePdTrueStartedField = AccessTools.Field(typeof(DeactivateIfPlayerdataTrue), "hasStarted");
    private static readonly FieldInfo? DeactivatePdFalseTargetField = AccessTools.Field(typeof(DeactivateIfPlayerdataFalse), "objectToDeactivate");
    private static readonly FieldInfo? DeactivatePdFalseStartedField = AccessTools.Field(typeof(DeactivateIfPlayerdataFalse), "hasStarted");
    private static readonly FieldInfo? DeactivatePdTestStartedField = AccessTools.Field(typeof(DeactivatePlayerDataTest), "hasStarted");
    private static readonly FieldInfo? DeactivateSavedItemStartedField = AccessTools.Field(typeof(DeactivateSavedItemCondition), "hasStarted");
    private static readonly FieldInfo? ActivatePdTrueTargetField = AccessTools.Field(typeof(ActivateIfPlayerdataTrue), "objectToActivate");
    private static readonly FieldInfo? ActivatePdFalseTargetField = AccessTools.Field(typeof(ActivateIfPlayerdataFalse), "objectToActivate");
    private static readonly FieldInfo? ActivateRandomObjectsField = AccessTools.Field(typeof(ActivateRandomObjectsPersistent), "objects");
    private static readonly FieldInfo? SharedDataBoolObjectsField = AccessTools.Field(typeof(SharedDataBoolActivator), "gameObjects");
    private static readonly FieldInfo? PersistentBoolDisablePrefabField = AccessTools.Field(typeof(PersistentBoolItem), "disablePrefabIfActivated");
    private bool CanApplyScopeState
    {
        get
        {
            if (scopeId == 0) return true;
            var controller = encounters.StateFor(scopeId);
            // A native aftermath may retain the fight's last live visual frame.
            // An already-rewarded return uses the authored defeated scene.
            return scopeBaseline && controller is { } state &&
                (state.Entered || EncounterViewRules.CanObserve(scopeBaseline, state.Attempt, state.Phase)) &&
                !encounters.ProtectsBossIntro(scopeId) && !encounters.KeepsCompletedBossAftermathLocal(scopeId);
        }
    }
    private bool CanReceiveRemotePresentation => scopeId == 0 ? ready : CanApplyScopeState;
    internal const string SongGolemRoot = "$scene:Bone_East_08_boss_golem/Boss Scene[0]/song_golem[0]";
    private static readonly AccessTools.FieldRef<StartRoarEmitter, bool> RoarStarted =
        AccessTools.FieldRefAccess<StartRoarEmitter, bool>("didRoar");

    // A missing final frame must not leave a frozen hitbox behind. Do not deactivate
    // or recycle the root: native OnDisable can return it to a pool, and a delayed
    // pose or promotion may still need the same checkout. Preserve disabled parts.
    private sealed class SilentAttack
    {
        private readonly Renderer[] renderers;
        private readonly Collider2D[] colliders;
        private readonly DamageHero[] damage;

        internal SilentAttack(Actor actor)
        {
            // Group slots can detach in flight, but keep their authored owner.
            var root = actor.Object;
            var nodes = actor.AttackGroup ? NativeChildOwnership.Nodes(root.transform).ToArray() : null;
            IEnumerable<T> Components<T>() where T : Component => nodes == null ? root.GetComponentsInChildren<T>(true) :
                nodes.SelectMany(node => node.GetComponents<T>());
            renderers = Components<Renderer>().Where(r => !r.forceRenderingOff).ToArray();
            colliders = Components<Collider2D>().Where(c => c.enabled).ToArray();
            damage = Components<DamageHero>().Where(d => d.enabled).ToArray();
            foreach (var d in damage) d.enabled = false;
            foreach (var c in colliders) c.enabled = false;
            foreach (var r in renderers) r.forceRenderingOff = true;
        }

        internal void Restore()
        {
            foreach (var r in renderers) if (r != null) r.forceRenderingOff = false;
            foreach (var c in colliders) if (c != null) c.enabled = true;
            foreach (var d in damage) if (d != null) d.enabled = true;
        }
    }

    private sealed class Actor : WorldSampleSlot
    {
        internal GameObject Object;
        internal readonly WorldCombat Owner;
        internal HealthManager? Health;
        internal readonly PlayMakerFSM? HiveDestruction;
        internal Rigidbody2D? Body;
        internal bool Frozen, Spawned, AdmissionDriver, LocalAftermath, UnconfirmedHidden, InitialAbsent;
        internal int BoundFrame;
        internal float BoundAt;
        internal uint CurrencyDropLifecycle;
        internal readonly bool AuthoredBell, BossActor, PooledProjectile, SmoothTrobbioBody, Heatseeker, DirectedAttack, AttackGroup;
        internal readonly bool SpawnedAttack;
        internal float LastAttackFrame;
        internal SilentAttack? Silent;
        internal bool CompactAngle => Heatseeker || DirectedAttack;
        internal float LastVisualFacing;
        internal bool MayReturnReplica, ReusedReplica;
        internal int ReplicaInstance;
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
        internal uint SpineVolley;
        internal Vector2 ResumeVelocity;
        internal (float X, float Y, float Vx, float Vy, float Facing) SentPose;
        internal float PoseRepairAt, SentPoseAt;
        internal (ushort Angle, byte Alpha)? LastProjectileVisual;
        internal ulong SnapshotEpoch;
        internal int Hp;
        internal EnemyLife Life = EnemyLife.Alive;
        internal Actor(WorldCombat owner, GameObject item, ulong id, string path, string prefab, bool spawned, HealthManager? health, bool attackGroup)
        {
            AttackGroup = attackGroup;
            Owner = owner; Object = item; Id = id; Path = path; Prefab = prefab; Spawned = spawned;
            BoundFrame = Time.frameCount; BoundAt = Time.unscaledTime;
            AuthoredBell = BellBeastPresentation.IsBell(item);
            Health = health ?? item.GetComponent<HealthManager>();
            if (!spawned && Health != null && IsShellwoodHive(owner.scene, path) && item.transform.parent is { } hive)
                HiveDestruction = hive.GetComponents<PlayMakerFSM>().SingleOrDefault(machine => machine.FsmName == "Destroy");
            Body = item.GetComponent<Rigidbody2D>();
            SmoothTrobbioBody = owner.scene == NativeStageSync.TrobbioScene && path == NativeStageSync.TrobbioActor &&
                Body != null && Body.interpolation == RigidbodyInterpolation2D.None;
            PooledProjectile = spawned && Health == null && owner.UsesProjectilePool(prefab);
            DirectedAttack = spawned && Health == null && owner.scopeId == 0 && !PooledProjectile &&
                item.GetComponentInChildren<DamageHero>(true) != null;
            SpawnedAttack = spawned && (Health != null ? owner.FindProjectileBinding(prefab) != null :
                PooledProjectile || DirectedAttack || item.GetComponentInChildren<DamageHero>(true) != null);
            Heatseeker = PooledProjectile && CombatCatalog.IsBlueAngelHeatseeker(owner.scene, prefab);
            Hp = Health != null ? Math.Max(0, Health.hp) : 1;
            BossActor = !AuthoredBell && Health != null &&
                BossOutcomeSync.IsBossScene(owner.scene) && (Health.hasSpecialDeath || Hp >= 100);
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
        harmony.Patch(AccessTools.Method(typeof(HealthManager), "SpawnCurrency", new[] { typeof(Transform), typeof(float), typeof(float), typeof(float), typeof(float),
            typeof(int), typeof(int), typeof(int), typeof(int), typeof(bool), typeof(int), typeof(bool) }),
            prefix: new HarmonyMethod(typeof(WorldCombat), nameof(ObserveCurrencyDrop)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(EventRegister), "ReceiveEvent"),
            prefix: new HarmonyMethod(typeof(WorldCombat), nameof(BeforeEnemyDeathNotification)));
        NativeCombatActions.Install(harmony, log);
        NativeFsmCheckpoint.Install(harmony);
        BayEnvironmentSync.Install(harmony, room);
        harmony.Patch(AccessTools.Method(typeof(Fsm), "Event", new[] { typeof(FsmEventTarget), typeof(FsmEvent) }),
            prefix: new HarmonyMethod(typeof(WorldCombat), nameof(BeforeSpineVolley)));
        harmony.Patch(AccessTools.Method(typeof(ReceivedDamageProxy), nameof(ReceivedDamageProxy.Hit)),
            prefix: new HarmonyMethod(typeof(WorldCombat), nameof(BeforeSpineHit)));
        harmony.Patch(AccessTools.Method(typeof(ObjectPool), "RemoveSpawnedObject", new[] { typeof(GameObject) }),
            prefix: new HarmonyMethod(typeof(WorldCombat), nameof(BeforeRecycle)));
        harmony.Patch(AccessTools.Method(typeof(PlayMakerFSM), nameof(PlayMakerFSM.FindFsmOnGameObject),
            new[] { typeof(GameObject), typeof(string) }), finalizer: new HarmonyMethod(typeof(WorldCombat), nameof(RecoverFsmLookup)));
        if (AccessTools.DeclaredMethod(typeof(BlackThreadState), "SetupThreaded", new[] { typeof(bool) }) is { } blackThreadSetup)
            harmony.Patch(blackThreadSetup, prefix: new HarmonyMethod(typeof(WorldCombat), nameof(BeforeBlackThreadSetup)));
        foreach (var type in new[] { typeof(HealthManager), typeof(PlayMakerFSM) })
            foreach (string name in new[] { "OnEnable", "OnDisable" })
                if (AccessTools.Method(type, name, Type.EmptyTypes) is { } method)
                {
                    patched.Add(method);
                    var hook = type != typeof(PlayMakerFSM) ? nameof(BeforeVisualLifecycle) :
                        name == "OnEnable" ? nameof(BeforeFsmEnable) : nameof(BeforeFsmDisable);
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(WorldCombat), hook));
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
            scannedHealthIds.Clear();
            scanCursor = 0;
            scanRoots = CombatSceneObjects.Roots().GetEnumerator();
        }
    }

    private void BindScannedHealth()
    {
        using var measurement = CombatTiming.Measure("WorldCombat.BindScannedHealth");
        long started = Stopwatch.GetTimestamp();
        ScanSceneRoots();
        if (scanCursor >= scannedHealth.Count) return;
        using var paths = TransformPath.ReadSnapshot();
        int bound = 0;
        while (bound < BindsPerFrame && scanCursor < scannedHealth.Count)
        {
            if (bound > 0 && Stopwatch.GetTimestamp() - started >= PoseApplyBudgetTicks) break;
            var (health, spawnPath) = scannedHealth[scanCursor++];
            if (health == null || Contains(health) || !IsWorldCandidate(health)) continue;
            if (!CanBindLivingHealth(health))
            {
                // The native save can remember a kill across visits even after
                // the room has created a fresh instance. Only a live snapshot
                // with this exact authored identity may rebind the local object,
                // unless the ready scene authority is publishing an absent tombstone.
                if (spawnPath != null) continue;
                bool hasLivePending = pending.TryGetValue(StableId(CombatSceneObjects.PathOf(ControlRoot(health, scene))), out var snapshot) &&
                    snapshot.Life == EnemyLife.Alive;
                if (!hasLivePending && !(scopeId == 0 && owns && ready && IsDefinitivelyAbsentOnAuthority(health))) continue;
            }
            BindHealth(health, spawnPath);
            bound++;
        }
    }

    private bool CanBindLivingHealth(HealthManager health) => !health.isDead &&
        (health.hp > 0 || IsGiantConchfly(scene, health.transform));

    private static bool IsPersistentBoolActivated(PersistentBoolItem item) =>
        item != null && (item.HasLoadedValue && item.LoadedValue || item.ItemData != null && item.ItemData.Value);

    private bool IsDefinitivelyAbsentOnAuthority(HealthManager health) =>
        health != null && !health.hasSpecialDeath &&
        (health.isDead || !health.gameObject.activeInHierarchy && HasSaveOrWorldStateDeactivation(health.transform));

    private static bool HasSaveOrWorldStateDeactivation(Transform target)
    {
        for (var cur = target; cur != null; cur = cur.parent)
        {
            if (cur.gameObject.activeSelf) continue;
            if (IsNodeDeactivatedBySaveOrWorldGate(cur)) return true;
        }
        return false;
    }

    private static bool IsNodeDeactivatedBySaveOrWorldGate(Transform node)
    {
        var go = node.gameObject;
        foreach (var persistent in node.GetComponents<PersistentBoolItem>())
            if (IsPersistentBoolActivated(persistent)) return true;
        if (node.GetComponent<DeactivateIfPlayerdataFalseDelayed>() != null ||
            node.GetComponent<DeactivateRandomly>() != null) return true;
        foreach (var pdTest in node.GetComponents<DeactivatePlayerDataTest>())
            if (DeactivatePdTestStartedField == null || DeactivatePdTestStartedField.GetValue(pdTest) is true) return true;
        foreach (var savedItem in node.GetComponents<DeactivateSavedItemCondition>())
            if (DeactivateSavedItemStartedField == null || DeactivateSavedItemStartedField.GetValue(savedItem) is true) return true;

        // Check activators/deactivators on the inactive node itself and its active ancestor chain
        // (for example Black Thread States / Return Scene switching Normal World vs Black Thread World).
        for (var host = node; host != null; host = host.parent)
        {
            bool same = host == node;
            if (!same)
            {
                foreach (var persistent in host.GetComponents<PersistentBoolItem>())
                    if (IsPersistentBoolActivated(persistent) &&
                        ReferenceEquals(PersistentBoolDisablePrefabField?.GetValue(persistent), go)) return true;
            }
            foreach (var activator in host.GetComponents<TestGameObjectActivator>())
                if ((TestActivatorStartedField == null || TestActivatorStartedField.GetValue(activator) is true) &&
                    (ReferenceEquals(TestActivatorActivateField?.GetValue(activator), go) ||
                     ReferenceEquals(TestActivatorDeactivateField?.GetValue(activator), go))) return true;
            foreach (var toolActivator in host.GetComponents<ToolGameObjectActivator>())
                if (ReferenceEquals(ToolActivatorActivateField?.GetValue(toolActivator), go) ||
                    ReferenceEquals(ToolActivatorDeactivateField?.GetValue(toolActivator), go)) return true;
            foreach (var pdTrue in host.GetComponents<DeactivateIfPlayerdataTrue>())
                if ((DeactivatePdTrueStartedField == null || DeactivatePdTrueStartedField.GetValue(pdTrue) is true) &&
                    MatchesOptionalTarget(DeactivatePdTrueTargetField?.GetValue(pdTrue) as GameObject, host.gameObject, go)) return true;
            foreach (var pdFalse in host.GetComponents<DeactivateIfPlayerdataFalse>())
                if ((DeactivatePdFalseStartedField == null || DeactivatePdFalseStartedField.GetValue(pdFalse) is true) &&
                    MatchesOptionalTarget(DeactivatePdFalseTargetField?.GetValue(pdFalse) as GameObject, host.gameObject, go)) return true;
            foreach (var actTrue in host.GetComponents<ActivateIfPlayerdataTrue>())
                if (MatchesOptionalTarget(ActivatePdTrueTargetField?.GetValue(actTrue) as GameObject, host.gameObject, go)) return true;
            foreach (var actFalse in host.GetComponents<ActivateIfPlayerdataFalse>())
                if (MatchesOptionalTarget(ActivatePdFalseTargetField?.GetValue(actFalse) as GameObject, host.gameObject, go)) return true;
            foreach (var random in host.GetComponents<ActivateRandomObjectsPersistent>())
                if (ActivateRandomObjectsField?.GetValue(random) is List<GameObject> list && list.Contains(go)) return true;
            foreach (var shared in host.GetComponents<SharedDataBoolActivator>())
                if (SharedDataBoolObjectsField?.GetValue(shared) is GameObject[] items && Array.IndexOf(items, go) >= 0) return true;
        }
        return false;
    }

    private static bool MatchesOptionalTarget(GameObject? configured, GameObject host, GameObject target) =>
        configured == null ? ReferenceEquals(host, target) : ReferenceEquals(configured, target);

    // Coral_11's two Drillers use their summed HP and Death Checker FSMs.
    // Driller B can participate in the fight with zero individual HP.
    internal static bool IsGiantConchfly(string scene, Transform target) =>
        scene == BossOutcomeRules.GiantConchflyScene && (target.name is "Driller A" or "Driller B") &&
        BossOutcomeRules.IsGiantConchfly(scene, CombatSceneObjects.PathOf(target));

    private bool IsWorldCandidate(HealthManager health)
    {
        var activeScene = SceneManager.GetActiveScene();
        var actorScene = health.gameObject.scene;
        return room.IsConnected && visit > 0 && scene.Length != 0 && scene == activeScene.name &&
            (actorScene == activeScene || scannedScenes.Contains(actorScene.handle)) &&
            !LocalTraversalRules.IsLocal(health) && !reserved(health) && !encounters.IsLocalBossNode(health.transform) &&
            !NativeCorpseParts.PreloadedEnemy(health) && !BossOutcomeSync.IsLocalAftermathEffect(health.gameObject) &&
            health.GetComponentInParent<BattleWave>(true) == null;
    }

    private Actor? BindHealth(HealthManager health, string? spawnPath)
    {
        bool spawned = spawnPath != null;
        // A new attempt clears the simulation root between scan batches. A queued
        // child (notably Blue Whale's Head) must not bind to the scene for the entire visit.
        var target = Owner(health.transform)?.Owner;
        if (target == null && !spawned && scopeId == 0)
        {
            ushort id = encounters.AuthoredBossScope(health.transform);
            if (id != 0) target = Scope(id);
        }
        target ??= this;
        target.SynchronizeScope();
        if (spawned && !target.owns) return null;
        var controlRoot = spawned ? health.transform : ControlRoot(health, target.scene);
        string objectPath = spawnPath ?? CombatSceneObjects.PathOf(controlRoot);
        return target.Bind(controlRoot.gameObject, spawned ? target.NextSpawnId() : StableId(objectPath),
            objectPath, PrefabName(controlRoot.name), spawned, health);
    }

    private static Transform ControlRoot(HealthManager health, string scene)
    {
        if (scene == "Bone_East_08" && health.name == "SG_head")
            for (var parent = health.transform.parent; parent != null; parent = parent.parent)
                if (parent.name == "song_golem" && CombatSceneObjects.PathOf(parent) == SongGolemRoot) return parent;
        return health.transform;
    }

    private static bool IsShellwoodHive(string scene, string path) => scene switch
    {
        "Shellwood_01" => path == "Wasp Scene[0]/Hive Scene[0]/Shellwood Hive[0]/Control[0]",
        "Shellwood_02" or "Shellwood_26" => path == "Shellwood Hive (1)[0]/Control[0]",
        _ => false
    };

    private Actor? FindDamageActor(HealthManager health, out bool bindingPending)
    {
        bindingPending = false;
        if (objects.TryGetValue(health.gameObject, out var actor)) return actor;
        var owner = Owner(health.transform);
        if (owner?.Health == health) return owner;
        if (!IsWorldCandidate(health)) return owner;
        if (CanBindLivingHealth(health))
        {
            bool spawned = health.name.EndsWith("(Clone)", StringComparison.Ordinal);
            actor = BindHealth(health, spawned ? CombatSceneObjects.PathOf(health.transform) : null);
            if (actor != null) return actor;
        }
        bindingPending = owner == null;
        return owner;
    }

    // Bind the launcher and its authored slots as one simulation island. The
    // ownership graph preserves each slot's original path through SetParent(null).
    // Loose decoration, battle gates and reward branches remain local.
    private void BindAttackGroup(Transform stage, string groupName, string slotName)
    {
        var group = stage.Find(groupName);
        if (group == null || objects.ContainsKey(group.gameObject) || group.childCount == 0 ||
            group.GetComponentInChildren<HealthManager>(true) != null ||
            group.GetComponentInChildren<CollectableItemPickup>(true) != null) return;
        foreach (Transform slot in group)
            if (!(slot.name == slotName || slot.name.StartsWith(slotName + " (", StringComparison.Ordinal)) ||
                slot.GetComponent<PlayMakerFSM>() == null || slot.GetComponentInChildren<DamageHero>(true) == null) return;
        string path = CombatSceneObjects.PathOf(group);
        Bind(group.gameObject, StableId(path), path, group.name, false, attackGroup: true);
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
            if (target.Bind(driver.Object, StableId(path), path, driver.Object.name, false,
                admissionDriver: driver.AdmissionDriver) != null)
                target.SynchronizeScope();
        }
        if (scene == "Slab_10b")
            foreach (var root in roots)
                if (root.name == "Boss Scene" && root.transform.Find("First Weaver") != null)
                {
                    BindAttackGroup(root.transform, "Pin Projectiles", "FW Pin Projectile");
                    BindAttackGroup(root.transform, "Blasts", "First Weaver Blast");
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
                if (health == null || !scannedHealthIds.Add(health.GetInstanceID()) || Contains(health)) continue;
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
    private Actor? Bind(GameObject item, ulong id, string objectPath, string prefab, bool spawned,
        HealthManager? health = null, bool admissionDriver = false, bool attackGroup = false)
    {
        if (LocalTraversalRules.IsLocal(prefab)) return null;
        // ObjectPool/scene scanning can observe the same live root through two
        // paths: once before its HealthManager is initialized and again after
        // it is ready. Keep the original identity and complete its health slot
        // instead of registering the GameObject a second time.
        if (objects.TryGetValue(item, out var existing))
        {
            if (existing.Health == null && health != null)
            {
                existing.Health = health;
                existing.Hp = Math.Max(0, health.hp);
            }
            if (existing.Health != null) healthActors[existing.Health.GetInstanceID()] = existing;
            if (TestRuntime.IsRoomTest && (existing.Id != id || existing.Health != health) && duplicateObjectTraces.Add(item.GetInstanceID()))
                log($"[world-combat] bind-duplicate object={item.name} instance={item.GetInstanceID()} existingEntity={existing.Id} incomingEntity={id} existingPath={existing.Path} incomingPath={objectPath} existingHealth={existing.Health != null} incomingHealth={health != null}");
            return existing;
        }
        if (actors.TryGetValue(id, out var prior)) return prior.Object == item ? prior : null;
        // A separately bound authored controller must run alongside the simulation root until admission.
        admissionDriver = admissionDriver || !spawned && scopeId != 0 && encounters.IsBossAdmissionController(scopeId, item.transform);
        var actor = new Actor(this, item, id, objectPath, prefab, spawned, health, attackGroup)
        {
            AdmissionDriver = admissionDriver,
            NextSample = Time.unscaledTime + SampleInterval * (id % 17) / 17f
        };
        actors.Add(id, actor);
        RegisterObject(actor);
        if (actor.Health != null) healthActors[actor.Health.GetInstanceID()] = actor;
        if (scopeId == 0 && !spawned)
        {
            actor.BoneReplica = BoneReplica.Bind(scene, actor.Health, actor.Body);
            if (actor.BoneReplica == null && actor.Health != null && actor.Health.gameObject == item)
                actor.CompactVisual = CompactVisualReplica.TryBind(actor.Health, actor.Body);
        }
        if (actor.BoneReplica == null) ObserveNative(item);
        BossOutcomeSync.CacheLocalCorpseSource(scene, objectPath, item);
        Freeze(actor, (!ready || !owns) && !(admissionDriver && encounters.AwaitingBossEntry(scopeId)));
        if (!actor.Frozen && ready && owns) SetTrobbioBodyInterpolation(actor, true);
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
        if (active is not { } root || item == null) return;
        var observed = root.nativeObservedRoots ??= new();
        if (observed.TryGetValue(item, out _)) return;
        observed.Add(item, root);
        root.nativeObservationRoots.Enqueue(item);
    }

    private static readonly string[] CommonNativeTypeNames =
    {
        "Walker", "WalkerV2", "Crawler", "Climber", "Recoil",
        "EnemyHitEffectsRegular", "EnemyDeathEffects", "EnemyDeathEffectsRegular", "EnemyDeathEffectsUninfected",
        "EnemyDreamnailReaction", "EnemyEdgeControl", "EnemySingDuration", "EnemyPusher", "EnemyBullet",
        "ExtraDamageable", "TagDamageTaker", "BlackThreadState", "BattleSceneEnemy",
        "AlertRange", "LineOfSightDetector", "BouncerElement", "NonBouncer",
        "ConstrainPosition", "KeepInScene", "KeepRotation", "FaceAngleSimple",
        "AutoRecycleSelf", "PersonalObjectPool", "DeactivateAfterDelay", "RecycleAfter2dtkAnimation",
        "PlayParticleEffects", "FlashMaterialGroup", "JitterSelf", "JitterSelfForTime",
        "HitResponse", "DamageEnemies", "TriggerEnterEvent", "CollisionEnterEvent",
        "TrackTriggerObjects", "PushableRubble", "PersistentEnemyItemDrop",
        "Corpse", "CorpseRegular", "CorpseItems", "StopAnimatorsAtPoint"
    };

    internal void PrewarmNativeTypes(Action<string> logger)
    {
        long started = Stopwatch.GetTimestamp();
        var gameAssembly = typeof(HealthManager).Assembly;
        int typesQueued = 0;
        for (int i = 0; i < CommonNativeTypeNames.Length; i++)
        {
            var resolved = gameAssembly.GetType(CommonNativeTypeNames[i], throwOnError: false);
            if (resolved == null || !typeof(MonoBehaviour).IsAssignableFrom(resolved)) continue;
            for (var type = resolved; type != null && type.Assembly == gameAssembly && nativeObservedTypes.Add(type); type = type.BaseType)
            {
                QueueNativeType(type);
                typesQueued++;
            }
        }
        int installedCount = 0;
        while (nativePatches.TryDequeue(out var patch))
        {
            harmony.Patch(patch.Method, prefix: new HarmonyMethod(typeof(WorldCombat), patch.Prefix),
                finalizer: patch.Dispatch ? new HarmonyMethod(typeof(WorldCombat), nameof(EndDispatch)) : null);
            installedCount++;
        }
        logger($"[world-combat] prewarmed native patches types={typesQueued} patches={installedCount} ms={(Stopwatch.GetTimestamp() - started) * 1000d / Stopwatch.Frequency:F2}");
    }

    private void TickNativeObservations()
    {
        // Drain newly discovered enemy types as soon as the scene epoch is active
        // (including solo authority visits) so late-joining combat avoids cold Harmony bursts.
        if (epoch == 0 && !room.HasSceneAudience) return;
        using var measurement = CombatTiming.Measure("WorldCombat.NativeObservationFrame");
        if (nativeObservationRoots.TryDequeue(out var item) && item != null)
        {
            using var discovery = CombatTiming.Measure("WorldCombat.DiscoverNative");
            item.GetComponentsInChildren(true, nativeBehaviours);
            foreach (var behaviour in nativeBehaviours)
            {
                if (behaviour == null || behaviour is HealthManager || behaviour is DamageHero || behaviour is InteractableBase) continue;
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
        // Mono shares reference-type generic code. Patching a closed type can redirect
        // sibling types into the wrong implementation and static fields (e.g. CurrencyObject<T>).
        // InteractableBase / NPCControlBase drive local player prompts (e.g. Bay_Cave_11 Inspect Region
        // nested under Wave Final's Hulk); never freeze their MovePlayer coroutines as enemy AI.
        if (type.IsGenericType || typeof(InteractableBase).IsAssignableFrom(type)) return;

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
            if (iterator.IsGenericType) continue;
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
    // The native callbacks also maintain the global registry used by inventory, travel and journal UI.
    // Suppress AI callbacks on replicas, never the registration half of an enable/disable pair.
    private static bool BeforeFsmEnable(PlayMakerFSM __instance)
    {
        if (BeforeVisualLifecycle(__instance)) return true;
        var list = PlayMakerFSM.FsmList;
        if (!list.Contains(__instance)) list.Add(__instance);
        return false;
    }

    private static bool BeforeFsmDisable(PlayMakerFSM __instance)
    {
        if (BeforeVisualLifecycle(__instance)) return true;
        PlayMakerFSM.FsmList.Remove(__instance);
        return false;
    }

    // Only pay for a sweep on a failed native lookup. Do not swallow an unrelated UI exception.
    private static Exception? RecoverFsmLookup(Exception? __exception, GameObject __0, string __1, ref PlayMakerFSM? __result)
    {
        if (__exception is not (NullReferenceException or MissingReferenceException)) return __exception;
        var list = PlayMakerFSM.FsmList;
        int dead = list.RemoveAll(machine => machine == null);
        if (dead == 0) return __exception;
        var seen = new HashSet<PlayMakerFSM>();
        int duplicates = list.RemoveAll(machine => !seen.Add(machine));
        active?.log($"[combat] fsm.registry repaired dead={dead} duplicates={duplicates} lookup={__1}");
        __result = null;
        foreach (var machine in list)
            if (machine.gameObject == __0 && machine.FsmName == __1) { __result = machine; break; }
        return null;
    }

    // Act 3 BlackThreadState.Start runs SetupThreaded independently per client, rolling
    // random black-threading, writing SceneData, and multiplying HP. Only the simulating
    // authority rolls native BlackThreadState; replicas receive HP and visuals from snapshots.
    private static bool BeforeBlackThreadSetup(BlackThreadState __instance)
    {
        if (active is not { } root || !root.room.IsConnected || __instance == null) return true;
        var health = __instance.GetComponent<HealthManager>();
        if (health == null || LocalTraversalRules.IsLocal(health)) return true;
        if (root.encounters.ForEnemy(health) is { } encounter)
            return encounter.OwnsAuthority(health);
        if (root.Owner(__instance.transform) is { } actor)
            return !actor.Frozen && actor.Owner.owns;
        if (root.epoch != 0 && !root.owns && health.GetComponentInParent<BattleWave>(true) == null)
            return false;
        return true;
    }

    private static bool BeforeVisualLifecycle(Component __instance)
    {
        if (active is not { } root) return true;
        if (__instance is PlayMakerFSM && root.Owner(__instance.transform) is { Frozen: true, Spawned: true }) return false;
        if (!ReplicaPresentation.IsApplying) return true;
        return root.Owner(__instance.transform) == null &&
            (NativeChildOwnership.HealthOf(__instance.transform) is not { } health || root.encounters.ForEnemy(health) == null);
    }
    internal static bool IsLocalBossNode(Transform transform) => active?.encounters.IsLocalBossNode(transform) == true;
    internal static bool IsLocalBossMachine(PlayMakerFSM machine) => active?.encounters.ForBossMachine(machine.Fsm) is { KeepsControllerInCheckpoint: false };
    private Actor? Owner(Transform transform)
    {
        if (NativeChildOwnership.IsEffect(transform) || encounters.IsLocalBossNode(transform)) return null;
        var detachedOwner = NativeChildOwnership.DetachedOwner(transform);
        if (detachedOwner == null && NativeChildOwnership.TryDetachedIdentity(transform, out var detachedRuntime,
            out var detachedId, out var detachedLifecycle, out _, out _) &&
            detachedRuntime.actors.TryGetValue(detachedId, out var detachedActor) && detachedActor.Lifecycle == detachedLifecycle)
            return detachedActor;
        for (var current = detachedOwner ?? transform; current != null; current = current.parent)
        {
            if (SpineFloaterVolley.IsSpine(current.name)) return null;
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
    internal static bool IsAmbientActorRoot(GameObject item) => active is { } world &&
        world.objects.TryGetValue(item, out var actor) && !actor.Spawned && !actor.LocalAftermath;
    internal static bool IsAttackGroup(Transform root) => active != null &&
        active.objects.TryGetValue(root.gameObject, out var actor) && actor.AttackGroup;
    internal static bool IsBoundRoot(Transform transform) => active is { } root &&
        (root.objects.ContainsKey(transform.gameObject) || root.scopes.Values.Any(scope => scope.objects.ContainsKey(transform.gameObject)));
    internal static bool IsOwnedByBoundActor(Transform transform) => active is { } root &&
        (root.Owner(transform) != null ||
         (NativeChildOwnership.HealthOf(transform) is { } health &&
          (root.encounters.Contains(health) || health.GetComponentInParent<BattleWave>(true) != null)));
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
                    ["sampleActive"] = actor.SampleIndex >= 0 && !actor.Parked, ["sampleParked"] = actor.Parked,
                    ["entity"] = actor.Id.ToString(), ["lifecycle"] = actor.Lifecycle, ["life"] = actor.Life.ToString(), ["hp"] = actor.Hp, ["frozen"] = actor.Frozen,
                    ["prefab"] = actor.Prefab, ["active"] = actor.Object != null && actor.Object.activeInHierarchy,
                    ["instance"] = actor.Object != null ? actor.Object.GetInstanceID() : 0,
                    ["replicaInstance"] = actor.ReplicaInstance, ["reusedReplica"] = actor.ReusedReplica,
                    ["x"] = actor.Object != null ? actor.Object.transform.position.x : 0,
                    ["y"] = actor.Object != null ? actor.Object.transform.position.y : 0,
                    ["rotationZ"] = actor.CompactAngle && actor.Object != null ? new JValue(actor.Object.transform.eulerAngles.z) : JValue.CreateNull(),
                    ["replicatedAngle"] = actor.CompactAngle && !runtime.owns && actor.LastProjectileVisual is { } visual
                        ? new JValue(visual.Angle * .1f) : JValue.CreateNull(),
                    ["replicatedBeamAlpha"] = actor.Heatseeker && !runtime.owns && actor.LastProjectileVisual is { } beam
                        ? new JValue(beam.Alpha / 255f) : JValue.CreateNull(),
                    ["samples"] = actor.Object != null ? actor.Object.GetComponent<ReplicaMotion>()?.Samples ?? 0 : 0,
                    ["presentationCaptures"] = actor.Object != null ? actor.Object.GetComponent<ReplicaPresentation>()?.Captures ?? 0 : 0,
                    ["presentationSerializations"] = actor.Object != null ? actor.Object.GetComponent<ReplicaPresentation>()?.Serializations ?? 0 : 0,
                    ["compactRecovery"] = actor.BoneReplica != null,
                    ["nativeCheckpoint"] = actor.NativeCheckpoint?.NativeBytes ?? 0, ["nativeRestored"] = actor.RestoredNative, ["restoreError"] = actor.RestoreError
                });
        return result;
    }
    internal bool OwnsAuthority(HealthManager health) => Owner(health.transform) is { } actor && actor.Owner.owns && actor.Owner.ready;
    private Actor? HealthActor(HealthManager health)
    {
        int id = health.GetInstanceID();
        if (healthActors.TryGetValue(id, out var actor))
        {
            if (actor.Health == health) return actor;
            healthActors.Remove(id);
        }
        if (objects.TryGetValue(health.gameObject, out actor) && actor.Health == health) return actor;
        foreach (var scope in scopes.Values)
            if (scope.healthActors.TryGetValue(id, out actor) && actor.Health == health) return actor;
        return null;
    }
    internal bool Contains(HealthManager health) => HealthActor(health) != null || Owner(health.transform)?.Health == health;
    internal static HealthManager? ActorHealthForRoot(Transform root) =>
        active?.Owner(root) is { } actor && actor.Object == root.gameObject ? actor.Health : null;
    internal static bool IsActorHealthForRoot(Transform root, HealthManager health) =>
        health != null && ActorHealthForRoot(root) == health;

    private static readonly ProjectileBinding[] projectileBindings =
    {
        new("Vampire Gnat Sickle", null, BossOutcomeRules.MoorwingPath),
        new("BlueAngel Heatseeker", CombatCatalog.BlueAngelScene, CombatCatalog.BlueAngelPath,
            ReplicaRootPose.Depth | ReplicaRootPose.AngleAndFacing, fadeChild: "Antic Beam"),
        new("BlueAngel Heatseeker Storm Variant", CombatCatalog.BlueAngelScene, CombatCatalog.BlueAngelPath,
            ReplicaRootPose.Depth | ReplicaRootPose.AngleAndFacing, fadeChild: "Antic Beam"),
        new("Shot Giant Centipede", NativeStageSync.BellEaterScene, NativeStageSync.BellEaterHead,
            ReplicaRootPose.Depth | ReplicaRootPose.AngleAndFacing),
        new("Giant Centipede Bomb", NativeStageSync.BellEaterScene, NativeStageSync.BellEaterButt,
            ReplicaRootPose.Depth | ReplicaRootPose.AngleAndFacing),
        new("Conch Projectile Heavy", "Coral_27", BossOutcomeRules.CoralDrillerPath,
            ReplicaRootPose.Depth | ReplicaRootPose.AngleAndFacing, 119, typeof(ConchProjectileCollision)),
        new("Hunter_Queen_ground_spear_set", CarmelitaPresentation.Scene, CarmelitaPresentation.BossPath,
            ReplicaRootPose.Depth),
        new("Carmelita Sickle", CarmelitaPresentation.Scene, CarmelitaPresentation.BossPath,
            ReplicaRootPose.Depth | ReplicaRootPose.AngleAndFacing),
        new("Bay Jelly Tiny Recycle Variant", EncounterCatalog.KelpPirateCrewScene, EncounterCatalog.KelpPirateCrewBossPath,
            ReplicaRootPose.Depth | ReplicaRootPose.AngleAndFacing),
        new("Bay Kelp Jelly Bomb", EncounterCatalog.KelpPirateCrewScene, EncounterCatalog.KelpPirateCrewBossPath,
            ReplicaRootPose.Depth | ReplicaRootPose.AngleAndFacing),
        new("Pirate_Flare", NativeBossCatalog.TreasureScene, NativeBossCatalog.TreasureFlareDropper,
            AttackRootPose, NativeBossCatalog.BluebloodId, fadeChild: "flare")
    };

    private sealed class ProjectileBinding(string prefab, string? scene, string ownerPath,
        ReplicaRootPose rootPose = ReplicaRootPose.None, ushort scope = 0, Type? nativeCollision = null, string? fadeChild = null)
    {
        internal readonly string Prefab = prefab, OwnerPath = ownerPath;
        internal readonly string? Scene = scene;
        internal readonly ReplicaRootPose RootPose = rootPose;
        internal readonly ushort Scope = scope;
        internal readonly Type? NativeCollision = nativeCollision;
        internal readonly string? FadeChild = fadeChild;
    }

    private ProjectileBinding? FindProjectileBinding(string prefab)
    {
        foreach (var binding in projectileBindings)
            if (binding.Prefab == prefab && (binding.Scene == null || binding.Scene == scene)) return binding;
        return null;
    }

    private bool UsesProjectilePool(string prefab) => FindProjectileBinding(prefab) != null || FindAttackPrefab(prefab) != null;

    private static bool BeforeSpineHit(ReceivedDamageProxy __instance, HitInstance __0, ref IHitResponder.HitResponse __result)
    {
        if (active is not { } runtime || !runtime.room.IsConnected || !SpineFloaterVolley.IsSpine(__instance.name) ||
            (NativeHitSettlement.RemoteAttacker == null && !LocalAttackOwnership.IsRemote(__0.Source))) return true;
        __result = IHitResponder.Response.None;
        if (TestRuntime.IsRoomTest) runtime.log("[spine-volley] ignored remote hit on local spine");
        return false;
    }

    private static void BeforeSpineVolley(Fsm __instance, FsmEventTarget __0, FsmEvent __1)
    {
        if (__1?.Name != SpineFloaterVolley.Antic || __instance.Name != "Control" ||
            __instance.Owner == null || !SpineFloaterVolley.IsFloater(__instance.Owner.name) ||
            __0?.sendToChildren?.Value != true || __instance.GetOwnerDefaultTarget(__0.gameObject) != SpineFloaterVolley.Mount(__instance) ||
            active?.Owner(__instance.Owner.transform) is not { Frozen: false, Life: EnemyLife.Alive } actor ||
            actor.Object != __instance.Owner.gameObject || actor.Owner is not { scopeId: 0, applying: false } runtime ||
            !runtime.room.HasSceneAudience || !TryAuxiliaryContext(actor.Object, runtime, out var cue)) return;
        cue.Kind = WorldAuxKind.SceneCue;
        cue.Outcome = SpineFloaterVolley.Cue;
        cue.Prefab = SpineFloaterVolley.Spine;
        cue.Sequence = ++actor.SpineVolley;
        cue.Id = Guid.NewGuid().ToString("N");
        runtime.room.SendAuxiliary(cue);
    }

    internal static void ReceiveSpineVolley(WorldAuxPacket cue)
    {
        if (active is not { owns: false } runtime || cue.Scope != 0 || cue.Prefab != SpineFloaterVolley.Spine ||
            runtime.spineVolleys.Count >= 32) return;
        runtime.spineVolleys.Enqueue((cue, Time.unscaledTime + .5f));
    }

    private void DrainSpineVolleys()
    {
        for (int remaining = spineVolleys.Count; remaining > 0; remaining--)
        {
            var (cue, expires) = spineVolleys.Dequeue();
            if (Time.unscaledTime >= expires || owns || cue.Epoch != epoch || cue.Visit != visit) continue;
            if (!ready || !actors.TryGetValue(cue.Source, out var actor) || actor.SnapshotEpoch != epoch)
            {
                spineVolleys.Enqueue((cue, expires));
                continue;
            }
            if (!actor.Frozen || actor.Life != EnemyLife.Alive || actor.Lifecycle != cue.SourceLife ||
                actor.Object == null || !actor.Object.activeInHierarchy || !SpineFloaterVolley.IsFloater(actor.Prefab) ||
                cue.Sequence <= actor.SpineVolley) continue;
            actor.SpineVolley = cue.Sequence;
            SpineFloaterVolley.Fire(actor.Object);
        }
    }

    internal bool BeforeHit(HealthManager health, HitInstance hit, out CombatPacket? request)
    {
        request = null;
        if (applying || replaying) return true;
        var actor = FindDamageActor(health, out bool bindingPending);
        if (actor == null)
        {
            TraceHitRoute("BeforeHit", health, null, bindingPending, bindingPending ? "binding-pending" : "unmanaged", hit);
            return !bindingPending;
        }
        var owner = actor.Owner;
        if (owner.applying || owner.replaying || actor.LocalAftermath)
        {
            TraceHitRoute("BeforeHit", health, actor, false, "allow-bypass", hit);
            return true;
        }
        // A joiner can contact an enemy on the same frame its reliable world
        // baseline is delivered. Apply that queued barrier before deciding
        // whether the native hit can become an authoritative request.
        if (!owner.ready && room.IsConnected) owner.room.DrainIncoming();
        if (!owner.ready)
        {
            TraceHitRoute("BeforeHit", health, actor, false, "block-unready", hit);
            return false;
        }
        if (LocalAttackOwnership.IsRemote(hit.Source) && NativeHitSettlement.RemoteAttacker == null)
        {
            TraceHitRoute("BeforeHit", health, actor, false, "block-remote-source", hit);
            return false;
        }
        if (owner.owns)
        {
            owner.PublishInitialDamageTarget(actor);
            TraceHitRoute("BeforeHit", health, actor, false, "allow-authority", hit);
            return true;
        }
        if (actor.Health != health || actor.Life != EnemyLife.Alive || !LocalAttackOwnership.IsLocal(hit.Source))
        {
            TraceHitRoute("BeforeHit", health, actor, false, "block-replica-mismatch", hit);
            return false;
        }
        int damage = Mathf.RoundToInt(hit.DamageDealt * hit.Multiplier);
        if (damage is < 0 or > 100000)
        {
            TraceHitRoute("BeforeHit", health, actor, false, "block-invalid-damage", hit);
            return false;
        }
        bool confirmed = actor.SnapshotEpoch == owner.epoch && actor.Revision != 0;
        // The scene baseline can arrive before a newly bound authored actor's snapshot.
        // Keep the native contact locally until the exact incarnation is confirmed.
        if (!confirmed && (owner.scopeId != 0 || owner.epoch == 0 || actor.Spawned || actor.Revision != 0 ||
            owner.entryHits.Count >= MaxDeferredHits))
        {
            TraceHitRoute("BeforeHit", health, actor, false, "block-unconfirmed", hit);
            return false;
        }
        var attack = new CombatPacket { Kind = CombatKind.WorldHitRequest, Visit = owner.visit, Epoch = owner.epoch, EncounterId = owner.scopeId, Attempt = owner.attempt, Entity = actor.Id,
            Lifecycle = actor.Lifecycle, AttackSequence = settlement.NextSequence(), Damage = damage, Direction = hit.Direction };
        if (confirmed)
        {
            request = attack;
            TraceHitRoute("BeforeHit", health, actor, false, "forward", hit);
        }
        else if (settlement.Remember(attack, hit, health))
        {
            owner.entryHits.Enqueue((attack, actor, Stopwatch.GetTimestamp()));
            TraceHitRoute("BeforeHit", health, actor, false, "entry-deferred", hit);
        }
        else TraceHitRoute("BeforeHit", health, actor, false, "remember-failed", hit);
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
            {
                if (TestRuntime.IsRoomTest) log($"[world-combat] entry-hit.send entity={packet.Entity} lifecycle={packet.Lifecycle} sequence={packet.AttackSequence} revision={target.Revision}");
                room.SendCombat(packet);
            }
            else
                entryHits.Enqueue((packet, target, arrived));
        }
    }
    internal bool BeforeDamage(HealthManager health)
    {
        if (applying || replaying) return true;
        var actor = FindDamageActor(health, out bool bindingPending);
        if (actor == null)
        {
            TraceHitRoute("BeforeDamage", health, null, bindingPending, bindingPending ? "binding-pending" : "unmanaged");
            return !bindingPending;
        }
        var owner = actor.Owner;
        if (owner.applying || actor.LocalAftermath)
        {
            TraceHitRoute("BeforeDamage", health, actor, false, "allow-bypass");
            return true;
        }
        if (!owner.owns || !owner.ready)
        {
            TraceHitRoute("BeforeDamage", health, actor, false, "block-replica");
            return false;
        }
        owner.PublishInitialDamageTarget(actor);
        TraceHitRoute("BeforeDamage", health, actor, false, "allow-authority");
        return true;
    }

    private void TraceHitRoute(string phase, HealthManager health, Actor? actor, bool bindingPending, string decision, HitInstance? hit = null)
    {
        if (!TestRuntime.IsRoomTest) return;
        var owner = actor?.Owner;
        string source = hit is { } value ? value.Source?.name ?? "null" : "none";
        int instance = health == null ? 0 : health.gameObject.GetInstanceID();
        log($"[world-combat] hit-route phase={phase} decision={decision} entity={(actor?.Id.ToString() ?? "none")} health={health?.name ?? "null"} instance={instance} bindingPending={bindingPending} owns={owner?.owns ?? false} ready={owner?.ready ?? false} revision={actor?.Revision ?? 0} snapshotEpoch={actor?.SnapshotEpoch ?? 0} lifecycle={actor?.Lifecycle ?? 0} life={actor?.Life.ToString() ?? "none"} source={source} local={hit is { } localHit && LocalAttackOwnership.IsLocal(localHit.Source)} remote={hit is { } remoteHit && LocalAttackOwnership.IsRemote(remoteHit.Source)}");
    }

    private void PublishInitialDamageTarget(Actor actor)
    {
        if (actor.Revision == 0 && actor.Health != null && CanBindLivingHealth(actor.Health) &&
            actor.Object.activeInHierarchy) Publish(actor);
    }

    internal bool IsReplica(HealthManager health) => Owner(health.transform) is { } actor && !actor.Owner.owns;
    internal bool IsInNativeBossScope(HealthManager health) => Owner(health.transform) is { } actor && actor.Owner.scopeId != 0 && encounters.IsBossScope(actor.Owner.scopeId);
    internal bool SendPresentation(HealthManager health, HitInstance? hit, DeathCue death)
    {
        if (Owner(health.transform) is not { } actor || actor.Health != health) return false;
        var owner = actor.Owner;
        // The admitted replica plays the full authored death, including the gate-releasing corpse.
        if (!hit.HasValue && (encounters.CompletesThroughActorDeath(owner.scopeId, actor.Path) ||
            BossOutcomeRules.PlaysOpeningDeathEffectsWithCorpse(owner.scene, actor.Path))) return true;
        if (owner.owns && owner.ready && !owner.applying && actor.Revision != 0 && actor.Life == EnemyLife.Alive)
        {
            var packet = owner.Packet(actor, hit.HasValue ? CombatKind.WorldImpact : CombatKind.WorldDeathEffect);
            settlement.SendPresentation(packet, health, hit, death);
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
        BossCueSync.CancelRemoteRumbles(scopeId);
        BossCueSync.StopRemoteRoars(scopeId);
        NativeCombatActions.StopScopeLoops(scopeId);
        NativeStageSync.ResetScope(scopeId);
        epoch = next; owns = ready = pendingReady = false; promotionStartedAt = -1f; authorityReadyFrame = -1; epochReadyAt = -1f; hasConfirmedActorInEpoch = false; attacks.Clear(); ClearWork();
        InvalidateDispatchCache();
        spineVolleys.Clear();
        settlement.Synchronize(true, scopeId, next, attempt);
        bool protectIntro = scopeId != 0 && encounters.ProtectsBossIntro(scopeId);
        foreach (var actor in actors.Values)
        {
            if (actor.LocalAftermath) continue;
            actor.Pose = actor.Visual = actor.Audio = actor.SpineVolley = 0; actor.NextVisualSample = 0;
            actor.LastProjectileVisual = null;
            actor.Checkpoint = 0; actor.NativeCheckpoint = null; actor.CapturedNativeState = actor.RestoreError = "";
            actor.SentBoneRecovery = actor.StagedBoneRecovery = null;
            actor.CompactVisual?.ResetCadence();
            actor.RestoredNative = false; actor.NextNativeRestore = actor.NextNativeSample = actor.NextVisualSample = 0;
            if (actor.Object != null) { NativeFsmCheckpoint.Forget(actor.Object.transform); ReplicaMotion.Release(actor.Object.transform); }
            if (actor.AdmissionDriver && protectIntro) continue;
            Freeze(actor, true);
            if (actor.Frozen && actor.Health != null && actor.Object != null)
                SuppressContact(actor, unconfirmed: true);
        }
    }
    internal void Receive(CombatPacket packet)
    {
        if (packet.Kind == CombatKind.WorldSnapshot && LocalTraversalRules.IsLocal(packet.Prefab)) return;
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
            if (scopeId != 0)
            {
                scopeBaseline = true;
                if (promotionStartedAt < 0f) promotionStartedAt = Time.unscaledTime;
                SynchronizeScope();
                return;
            }
            owns = packet.Authority; ready = !owns; pendingReady = owns;
            promotionStartedAt = owns ? Time.unscaledTime : -1f;
            authorityReadyFrame = -1;
            epochReadyAt = !owns && ready ? Time.unscaledTime : -1f;
            foreach (var actor in actors.Values)
            {
                if (actor.LocalAftermath) continue;
                Freeze(actor, !ready || !owns);
                if (owns && !ready && actor.Frozen && actor.Object != null) SuppressContact(actor);
            }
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
                promotionStartedAt = -1f;
                authorityReadyFrame = Time.frameCount;
                using (NativeFsmCheckpoint.BeginRestoreBatch())
                { ready = true; foreach (var actor in actors.Values) if (!actor.LocalAftermath) Freeze(actor, false); }
                if (scopeId == 0)
                {
                    // Rescan so authored enemies that loaded isDead/inactive before readiness can publish Retired tombstones.
                    nextScan = 0;
                    foreach (var actor in actors.Values)
                        if (!actor.LocalAftermath && !actor.Spawned && actor.Revision == 0 && actor.Object != null &&
                            actor.Health != null && !actor.Health.hasSpecialDeath && !actor.BossActor && !actor.AuthoredBell && actor.Parked)
                        {
                            sampling.Track(actor, dormant: false);
                            actor.NextSample = 0;
                        }
                }
                break;
            case CombatKind.WorldSnapshot:
                if (packet.Spawned) spawnSequence = Math.Max(spawnSequence, packet.Entity & 0x3fffffffffffffffUL);
                if (actors.TryGetValue(packet.Entity, out var current) && !WorldSnapshotOrder.Accept(epoch, packet.Lifecycle, packet.Revision,
                    current.SnapshotEpoch, current.Lifecycle, current.Revision)) return;
                if (pending.TryGetValue(packet.Entity, out var buffered) &&
                    (packet.Lifecycle < buffered.Lifecycle || packet.Lifecycle == buffered.Lifecycle && packet.Revision <= buffered.Revision)) return;
                if (!referenceLifetimes.Observe(epoch, packet.Entity, packet.Lifecycle, packet.Revision, packet.Life)) return;
                authoredTombstones.Remove(packet.Entity);
                // An absent dynamic terminal has already advanced the spawn ID and
                // reference fences. It needs no binding or snapshot application slot,
                // unless a native intro spawner (e.g. Shellwood Hive) already created
                // that local clone on this visitor before baseline arrived.
                bool adoptableTerminal = packet.Spawned && packet.Life != EnemyLife.Alive &&
                    current == null && buffered == null &&
                    FindAdoptableNativeHealth(active ?? this, packet.ObjectPath, packet.Prefab) != null;
                if (packet.Life != EnemyLife.Alive && WorldFrameRetention.EvidenceOnly(packet,
                    current != null, buffered != null, presentationWork.ContainsKey(packet.Entity), adoptableTerminal))
                {
                    visualWork.Remove(packet.Entity); poseWork.Remove(packet.Entity); checkpointWork.Remove(packet.Entity);
                    PerformanceTrace.AppliedSync(10, packet.PoseQueuedAt);
                    return;
                }
                bool carriesNewPresentation = packet.HasPresentation;
                if (buffered == null) snapshotWork.Enqueue(packet.Entity);
                else if (buffered.Lifecycle == packet.Lifecycle && packet.Life == EnemyLife.Alive)
                {
                    // If HP advances before the spawn is applied, keep its initial visual and recovery data.
                    if (!carriesNewPresentation) packet.CopyPresentationFrom(buffered);
                    if (!packet.HasNativeState) packet.CopyNativeFrom(buffered);
                }
                pending[packet.Entity] = packet;
                if (carriesNewPresentation) visualWork.Remove(packet.Entity);
                else DiscardInvalidUpdate(visualWork, packet);
                DiscardInvalidUpdate(poseWork, packet);
                DiscardInvalidUpdate(checkpointWork, packet);
                break;
            case CombatKind.WorldCurrencyDrop when !owns && CanReceiveRemotePresentation && packet.Lifecycle != 0:
                ApplyCurrencyDrop(packet);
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
            case CombatKind.WorldPoseBatch when !owns:
                for (int i = 0; i < packet.WorldPoses.Length; i++)
                {
                    var pose = packet.ExpandWorldPose(i);
                    pose.PoseQueuedAt = packet.PoseQueuedAt;
                    KeepLatest(poseWork, pose);
                }
                break;
            case CombatKind.WorldAudio when !owns && CanReceiveRemotePresentation && audioWork.Count < 32:
                // Reliable audio can follow an actor snapshot in the same network update.
                if (pending.TryGetValue(packet.Entity, out var audioSnapshot)
                    ? audioSnapshot.Lifecycle == packet.Lifecycle && audioSnapshot.Life == EnemyLife.Alive
                    : actors.TryGetValue(packet.Entity, out var audible) && audible.Revision != 0 &&
                        audible.Lifecycle == packet.Lifecycle && audible.Life == EnemyLife.Alive &&
                        !audible.LocalAftermath && packet.Revision > audible.Audio)
                    audioWork.Enqueue((packet, Stopwatch.GetTimestamp()));
                break;
            case CombatKind.WorldVisual when !owns:
                KeepLatest(visualWork, packet);
                break;
            case CombatKind.WorldCheckpoint when !owns:
                KeepLatest(checkpointWork, packet);
                break;
            case CombatKind.WorldHit:
                if (deferredHits.Count < MaxDeferredHits)
                {
                    deferredHits.Enqueue((packet, Stopwatch.GetTimestamp()));
                    if (TestRuntime.IsRoomTest) log($"[world-combat] deferred-hit.receive entity={packet.Entity} lifecycle={packet.Lifecycle} sequence={packet.AttackSequence} queue={deferredHits.Count} owns={owns} ready={ready}");
                }
                else if (TestRuntime.IsRoomTest) log($"[world-combat] deferred-hit.drop entity={packet.Entity} lifecycle={packet.Lifecycle} sequence={packet.AttackSequence} reason=queue-full");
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
            if (!owns || !ready || !actors.TryGetValue(packet.Entity, out var target) || target.Object == null || !target.Object.activeInHierarchy)
            {
                deferredHits.Enqueue((packet, arrived));
                continue;
            }
            if (target.Lifecycle != packet.Lifecycle || target.Life != EnemyLife.Alive) continue;
            if (target.Health == null) continue;
            var key = (packet.AttackerConnection, packet.AttackerVisit);
            if (!attacks.TryGetValue(key, out var window)) attacks.Add(key, window = new AttackSequenceWindow());
            if (!window.TryAccept(packet.AttackSequence)) continue;
            hitSource ??= new GameObject("SilkConnect forwarded native hit") { hideFlags = HideFlags.DontSave };
            using (var hitSettlement = settlement.Replay(packet, hitSource))
            {
                replaying = true;
                try
                {
                    int hpBefore = target.Health.hp;
                    NativeHitSettlement.ReplayEnemyHit(target.Health, packet, hitSource);
                    hitSettlement.Complete();
                    if (TestRuntime.IsRoomTest) log($"[world-combat] deferred-hit.replay entity={packet.Entity} lifecycle={packet.Lifecycle} sequence={packet.AttackSequence} hpBefore={hpBefore} hpAfter={target.Health.hp} authority={owns} ready={ready}");
                }
                finally { replaying = false; }
            }
            Publish(target);
        }
    }
    private void ApplyCurrencyDrop(CombatPacket packet)
    {
        if (packet.SmallGeoCount + packet.MediumGeoCount + packet.LargeGeoCount + packet.LargeSmoothGeoCount + packet.ShellShardCount == 0) return;
        if (!actors.TryGetValue(packet.Entity, out var actor) || actor.Lifecycle != packet.Lifecycle || actor.Health == null)
        {
            if (!currencyDropWork.TryGetValue(packet.Entity, out var queue)) currencyDropWork.Add(packet.Entity, queue = new Queue<CombatPacket>());
            if (queue.Count < 2) queue.Enqueue(packet);
            return;
        }
        applyingCurrencyDrop = true;
        try
        {
            Vector3 prior = EffectOrigin(actor.Health);
            try
            {
                EffectOrigin(actor.Health) = new Vector3(packet.DropX, packet.DropY, packet.DropZ);
                InvokeSpawnCurrency(actor.Health, null, packet.DropSpeedMin, packet.DropSpeedMax, packet.DropAngleMin, packet.DropAngleMax,
                    packet.SmallGeoCount, packet.MediumGeoCount, packet.LargeGeoCount, packet.LargeSmoothGeoCount,
                    packet.DropGeoFlash, packet.ShellShardCount, packet.DropShardFlash);
            }
            finally { EffectOrigin(actor.Health) = prior; }
            if (TestRuntime.IsRoomTest) log($"[combat] currency-drop.apply entity={packet.Entity} lifecycle={packet.Lifecycle} geo={packet.SmallGeoCount}/{packet.MediumGeoCount}/{packet.LargeGeoCount}/{packet.LargeSmoothGeoCount} shards={packet.ShellShardCount}");
        }
        finally { applyingCurrencyDrop = false; }
    }

    private HealthManager? FindAdoptableNativeHealth(WorldCombat registry, string objectPath, string prefab)
    {
        var native = registry.scannedHealth.FirstOrDefault(item => item.SpawnPath == objectPath &&
            item.Health != null && !registry.Contains(item.Health) && !reserved(item.Health) &&
            item.Health.GetComponentInParent<BattleWave>(true) == null && PrefabName(item.Health.name) == prefab).Health;
        if (native != null || string.IsNullOrEmpty(objectPath) || UsesProjectilePool(prefab)) return native;
        // ScanSceneRoots is frame-sliced; a native intro/hive spawner (e.g. Shellwood Hive)
        // can already have instantiated the exact actor before the scanner reaches its root.
        if (CombatSceneObjects.Find(objectPath) is { } target &&
            target.GetComponent<HealthManager>() is { } found &&
            target.GetComponent<RemoteCombatObject>() == null &&
            !registry.Contains(found) && !reserved(found) &&
            found.GetComponentInParent<BattleWave>(true) == null &&
            PrefabName(found.name) == prefab)
            return found;
        return null;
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
                else if (FindAdoptableNativeHealth(active ?? this, packet.ObjectPath, packet.Prefab) is { } deadNative)
                    actor = Bind(deadNative.gameObject, packet.Entity, packet.ObjectPath, packet.Prefab, true, deadNative);
                if (actor == null)
                {
                    pending.Remove(packet.Entity);
                    presentationWork.Remove(packet.Entity);
                    return;
                }
            }
            if (actor == null)
            {
                if (!packet.Spawned) return;
                // Native intros may have already instantiated the authored actor on
                // this visitor. Adopt that exact object instead of duplicating it.
                var native = FindAdoptableNativeHealth(active ?? this, packet.ObjectPath, packet.Prefab);
                if (native != null) actor = Bind(native.gameObject, packet.Entity, packet.ObjectPath, packet.Prefab, true, native);
                if (actor == null)
                {
                    actor = AcquireReplica(packet);
                    if (actor == null) return;
                }
            }
        }
        else if (actor.Object == null && packet.Life == EnemyLife.Alive)
        {
            // A native hazard can recycle its local clone on disable. The authority
            // can then publish another checkout of its pool slot under the same ID.
            bool respawnedHazard = !owns && actor.Spawned && actor.Health == null && packet.Lifecycle > actor.Lifecycle;
            if ((actor.PooledProjectile || respawnedHazard) && AcquireReplica(packet, actor) == null) return;
        }
        var hive = actor.HiveDestruction;
        // The destroy event is only accepted after the parent resolves its native targets.
        if (packet.Life == EnemyLife.Dead && hive != null && hive.isActiveAndEnabled &&
            hive.ActiveStateName is null or "" or "Pause" or "Init") return;
        pending.Remove(packet.Entity);
        if (actor.LocalAftermath && actor.Lifecycle == packet.Lifecycle) return;
        bool newLife = actor.Lifecycle != packet.Lifecycle;
        if (newLife && actor.Lifecycle != 0)
            NativeCombatActions.StopActorLoops(epoch, scopeId, actor.Id, actor.Lifecycle);
        actor.SnapshotEpoch = epoch;
        hasConfirmedActorInEpoch = true;
        actor.UnconfirmedHidden = false;
        if (packet.Life == EnemyLife.Alive) actor.InitialAbsent = false;
        if (actor.Lifecycle != packet.Lifecycle) actor.SpineVolley = 0;
        actor.Lifecycle = packet.Lifecycle; actor.Revision = packet.Revision; actor.Hp = packet.Hp; actor.Life = packet.Life;
        if (packet.Life != EnemyLife.Alive)
            NativeCombatActions.StopActorLoops(epoch, scopeId, actor.Id, packet.Lifecycle);
        if (newLife)
        {
            actor.LocalAftermath = false;
            actor.Checkpoint = 0;
            actor.NativeCheckpoint = null;
            actor.SentBoneRecovery = actor.StagedBoneRecovery = null;
            actor.CompactVisual?.ResetCadence();
            actor.CapturedNativeState = actor.RestoreError = "";
            actor.RestoredNative = false; actor.NextNativeRestore = actor.NextNativeSample = actor.NextVisualSample = 0; actor.CurrencyDropLifecycle = 0;
            settlement.Synchronize(true, scopeId, epoch, attempt, actor.Id, actor.Lifecycle);
            actor.Pose = actor.Visual = actor.Audio = actor.SpineVolley = 0; actor.NextVisualSample = 0;
            actor.LastProjectileVisual = null;
            if (actor.Object != null)
            {
                NativeFsmCheckpoint.Forget(actor.Object.transform);
                ReplicaMotion.Release(actor.Object.transform);
                actor.Object.GetComponent<ReplicaPresentation>()?.Release();
                if (actor.PooledProjectile) NativeChildOwnership.ObserveTree(actor.Object.transform);
                if (actor.Health != null) RapidAttackIsolation.Forget(actor.Health);
            }
        }
        if (actor.Object != null) sampling.Track(actor, dormant: packet.Life != EnemyLife.Alive);
        else sampling.Remove(actor);
        if (!owns && actor.Health != null && currencyDropWork.TryGetValue(actor.Id, out var currencyQueue))
        {
            currencyDropWork.Remove(actor.Id);
            while (currencyQueue.TryDequeue(out var currency))
                if (currency.Lifecycle == actor.Lifecycle) ApplyCurrencyDrop(currency);
        }
        applying = true;
        try
        {
            if (actor.Object == null || actor.LocalAftermath) { presentationWork.Remove(packet.Entity); return; }
            if (actor.Silent != null && packet.Life != EnemyLife.Alive) RestoreSilentAttack(actor);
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
                    Room.ModPackCompatibility.ApplyHp(actor.Health, packet.Hp, !owns && !newLife);
                }
                Freeze(actor, !ready || !owns);
                if (actor.BoneReplica != null) SuppressContact(actor);
                else if (actor.Object.GetComponent<ReplicaPresentation>() is { } presentation)
                {
                    presentation.ReleaseUnconfirmedColliders();
                    if (actor.Frozen && (activating || newLife || actor.Pose == 0)) presentation.SuppressContact();
                }
                Pose(actor, packet, parsedPresentation: parsedPresentation);
                if (TestRuntime.IsRoomTest && activating && CorpseRules.IsChild(actor.Prefab))
                    log($"[combat] corpse.enemy entity={actor.Id} prefab={actor.Prefab} hp={actor.Health?.hp} frozen={actor.Frozen} renderer={actor.Object.GetComponentsInChildren<Renderer>().Any(r => r.enabled)}");
                if (owns && !ready && actor.Frozen) SuppressContact(actor);
            }
            else
            {
                actor.NativeCheckpoint = null;
                BossCueSync.CancelRemoteRumbles(scopeId, actor.Id, actor.Lifecycle);
                BossCueSync.StopRemoteRoars(scopeId, actor.Id, actor.Lifecycle);
                StopLoops(actor.Object.transform);
                if (packet.Life == EnemyLife.Dead && !owns && actor.Path == SongGolemRoot &&
                    BeginSceneAftermath(actor.Path, "Control") is { } ending)
                {
                    if (actor.Health != null)
                    {
                        actor.Health.hp = 0;
                        actor.Health.SetIsDead(true);
                    }
                    ending.SetState("Death Start");
                    return;
                }
                if (packet.Life == EnemyLife.Retired && actor.MayReturnReplica && actor.Frozen && !owns && !actor.RestoredNative)
                {
                    ReturnProjectileReplica(actor);
                    return;
                }
                if (packet.Life == EnemyLife.Dead && !owns && scopeId == NativeBossCatalog.LastJudgeId &&
                    actor.Path == NativeBossCatalog.LastJudgePath && actor.Health != null &&
                    PlayerData.instance?.GetBool("defeatedLastJudge") != true)
                {
                    var position = actor.Object.transform.position;
                    actor.Object.transform.position = new Vector3(packet.X, packet.Y, position.z);
                    if (StartLastJudgeDeath(actor)) return;
                }
                Freeze(actor, false);
                if (packet.Life == EnemyLife.Dead && actor.Health != null)
                {
                    actor.Health.hp = 0;
                    actor.Health.SetIsDead(true);
                    // The hitbox is on the child. The parent updates the art,
                    // terrain, camera and native persistent flag together.
                    if (hive != null && hive.isActiveAndEnabled && hive.ActiveStateName == "Idle")
                        hive.SendEvent("DESTROY");
                    if (encounters.CompletesThroughActorDeath(scopeId, actor.Path))
                    {
                        var position = actor.Object.transform.position;
                        actor.Object.transform.position = new Vector3(packet.X, packet.Y, position.z);
                    }
                }
                if (actor.Object != null && AbsentAuthoredEnemyRules.ShouldDeactivateOnTerminal(packet.Life, actor.Object.activeInHierarchy))
                    actor.Object.SetActive(false);
            }
        }
        finally { applying = false; }
    }
    private void RegisterObject(Actor actor)
    {
        if (objects.TryGetValue(actor.Object, out var existing))
        {
            if (ReferenceEquals(existing, actor)) return;
            if (TestRuntime.IsRoomTest)
                log($"[world-combat] register-duplicate object={actor.Object.name} instance={actor.Object.GetInstanceID()} existingEntity={existing.Id} incomingEntity={actor.Id} existingPath={existing.Path} incomingPath={actor.Path}");
            return;
        }
        objects.Add(actor.Object, actor);
        sampling.Track(actor);
        // A native pool may place the root in DontDestroyOnLoad. Use its encounter binding.
        if (actor.Spawned)
        {
            var binding = FindProjectileBinding(actor.Prefab);
            var pose = binding?.RootPose ?? (actor.DirectedAttack || FindAttackPrefab(actor.Prefab) != null ? AttackRootPose : ReplicaRootPose.None);
            if (pose != ReplicaRootPose.None || binding?.FadeChild != null)
                ReplicaPresentation.For(actor.Object.transform).ConfigureRootPose(pose, binding?.FadeChild);
        }
        InvalidateDispatchCache();
        NativeChildOwnership.ObserveTree(actor.Object.transform);
    }

    private Transform ReplicaStaging()
    {
        if (replicaStaging == null)
        {
            replicaStaging = new GameObject("SilkConnect world staging");
            replicaStaging.SetActive(false);
        }
        return replicaStaging.transform;
    }

    private Actor? AcquireReplica(CombatPacket packet, Actor? actor = null)
    {
        var prefab = FindAttackPrefab(packet.Prefab) ?? (active ?? this).FindReplicaPrefab(packet.Prefab);
        if (prefab == null) return null; // Retry after the native controller loads the prefab.
        bool canPool = UsesProjectilePool(packet.Prefab) && prefab.GetComponent<HealthManager>() == null;
        applying = true;
        try
        {
            GameObject? replica = null;
            // The first presentation replaces the previous checkout's renderer, animation and contact state.
            if (canPool && packet.HasPresentation && projectileReplicas.TryGetValue(packet.Prefab, out var available))
                while (replica == null && available.TryPop(out var parked)) replica = parked;
            bool reused = replica != null;
            var position = new Vector3(packet.X, packet.Y, 0f);
            if (replica == null)
            {
                replica = UnityEngine.Object.Instantiate(prefab, position, Quaternion.identity, ReplicaStaging());
                replica.SetActive(false);
                replica.AddComponent<RemoteCombatObject>();
                foreach (var damage in replica.GetComponentsInChildren<DamageEnemies>(true)) damage.enabled = false;
            }
            replica.transform.SetParent(null, true);
            replica.transform.SetPositionAndRotation(position, prefab.transform.rotation);
            if (actor == null) actor = Bind(replica, packet.Entity, packet.ObjectPath, packet.Prefab, true);
            else
            {
                // Destroyed Unity objects compare equal to null but remain dictionary keys.
                if (!ReferenceEquals(actor.Object, null)) objects.Remove(actor.Object);
                actor.Object = replica;
                actor.Body = replica.GetComponent<Rigidbody2D>();
                RegisterObject(actor);
                Freeze(actor, !ready || !owns);
            }
            if (actor == null) UnityEngine.Object.Destroy(replica);
            else if (canPool)
            {
                actor.MayReturnReplica = !owns;
                actor.ReplicaInstance = replica.GetInstanceID();
                actor.ReusedReplica = reused;
            }
            return actor;
        }
        finally { applying = false; }
    }

    private void ReturnProjectileReplica(Actor actor)
    {
        var replica = actor.Object;
        replica.SetActive(false);
        Freeze(actor, false);
        StopLoops(replica.transform);
        foreach (var particle in replica.GetComponentsInChildren<ParticleSystem>(true))
            particle.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
        foreach (var trail in replica.GetComponentsInChildren<TrailRenderer>(true)) trail.Clear();
        bool detachedChild = NativeChildOwnership.Nodes(replica.transform).Any(child => child != replica.transform && !child.IsChildOf(replica.transform));
        NativeFsmCheckpoint.Forget(replica.transform);
        NativeChildOwnership.Forget(replica.transform);
        objects.Remove(replica);
        if (actor.Health != null) healthActors.Remove(actor.Health.GetInstanceID());
        sampling.Remove(actor);
        InvalidateDispatchCache();
        actor.Object = null!;
        actor.Body = null;
        actor.MayReturnReplica = false;
        if (!projectileReplicas.TryGetValue(actor.Prefab, out var available))
            projectileReplicas.Add(actor.Prefab, available = new Stack<GameObject>());
        if (detachedChild || available.Count >= ProjectileReplicasPerPrefab) UnityEngine.Object.Destroy(replica);
        else
        {
            replica.transform.SetParent(ReplicaStaging(), true);
            available.Push(replica);
        }
    }

    // A prewarmed enemy can leave the body via SetParent(null) without a pool
    // checkout or a (Clone) suffix. Admit the actual native instances before the
    // scene scanner mistakes them for authored roots. Inactive slots stay parked.
    internal static void ObserveCorpseEnemies(HealthManager parent, GameObject prefab, GameObject corpse)
    {
        if (active is not { } root || !root.room.IsConnected || prefab == null) return;
        var children = corpse.GetComponentsInChildren<HealthManager>(true);
        if (children.Length == 0) return;
        var runtime = root.encounters.ForEnemy(parent) is { } battle ? root.Scope(battle.Definition.Id) : root.Owner(parent.transform)?.Owner;
        runtime?.SynchronizeScope();
        if (runtime is not { owns: true, ready: true, applying: false }) return;
        var templates = prefab.GetComponentsInChildren<HealthManager>(true);
        if (TestRuntime.IsRoomTest) root.log($"[combat] corpse.children prefab={prefab.name} count={children.Length} slots={templates.Length} scope={runtime.scopeId}");
        if (templates.Length != children.Length) return;
        for (int i = 0; i < children.Length; i++)
        {
            var child = children[i];
            if (child == null || child.name != templates[i].name || root.Contains(child) || root.reserved(child)) continue;
            string key = CorpseRules.ChildKey(prefab.name, i);
            runtime.Bind(child.gameObject, runtime.NextSpawnId(), CombatSceneObjects.PathOf(child.transform), key, true, child);
        }
    }

    internal static void IndexCorpseEnemies(GameObject source)
    {
        if (active is not { } root || source == null || source.scene.IsValid()) return;
        var slots = source.GetComponentsInChildren<HealthManager>(true);
        for (int i = 0; i < slots.Length; i++)
        {
            string key = CorpseRules.ChildKey(source.name, i);
            var template = slots[i].gameObject;
            if (root.corpsePrefabs.TryGetValue(key, out var prior) && prior != template) template = null;
            root.corpsePrefabs[key] = template;
        }
    }

    private GameObject? FindReplicaPrefab(string prefab)
    {
        if (emitterPrefabs.TryGetValue(prefab, out var resolved) && resolved != null) return resolved;
        bool indexed = replicaPrefabs.TryGetValue(prefab, out var cached);
        if (indexed && cached != null && cached.GetComponent<HealthManager>() != null) return cached;
        using var measurement = CombatTiming.MeasureWindow("WorldCombat.FindReplicaPrefab");
        if (CorpseRules.IsChild(prefab))
        {
            // A late join has no live death event. Resolve from installed native
            // assets only; never require the parent or its corpse to still exist.
            if (corpsePrefabs.TryGetValue(prefab, out var template) && template != null) return template;
            if (Time.unscaledTime < nextCorpseScan) return null;
            nextCorpseScan = Time.unscaledTime + 5f;
            var sources = new HashSet<GameObject>();
            foreach (var effects in Resources.FindObjectsOfTypeAll<EnemyDeathEffects>())
            {
                var source = effects.CorpsePrefab;
                if (source == null || source.scene.IsValid() || !sources.Add(source)) continue;
                if (source.GetComponentInChildren<HealthManager>(true) != null && NativeCorpseParts.IsVisual(source)) IndexCorpseEnemies(source);
            }
            return corpsePrefabs.GetValueOrDefault(prefab);
        }
        bool registered = UsesProjectilePool(prefab);
        if ((registered ? FindAuthoredProjectilePrefab(prefab) :
                ResolveProjectilePrefab(prefab, actors.Values.Where(a => a.Health != null && a.Object != null && !a.Spawned)
                    .Select(a => a.Object))) is { } authored &&
            (registered || authored.GetComponentInChildren<DamageHero>(true) != null))
        {
            emitterPrefabs[prefab] = authored;
            if (TestRuntime.IsRoomTest) log($"[world-combat] replica.prefab source=native-action prefab={prefab}");
            return authored;
        }
        if (cached != null) return cached;
        if (replicaPrefabIndexBuilt && Time.unscaledTime < nextReplicaPrefabs)
        {
            replicaPrefabs[prefab] = null;
            return null;
        }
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
        if (!replicaPrefabs.TryGetValue(prefab, out cached)) replicaPrefabs[prefab] = null;
        return cached;
    }

    private GameObject? FindAuthoredProjectilePrefab(string name)
    {
        // Resolve the native attack's asset without executing its FSM. The
        // registered owner can be bound by BattleEncounter or a native Boss scope.
        if (FindProjectileBinding(name) is { } binding && CombatSceneObjects.Find(binding.OwnerPath) is { } owner &&
            ResolveProjectilePrefab(name, new[] { owner.gameObject }) is { } authored) return authored;
        return ResolveProjectilePrefab(name, actors.Values.Where(actor => actor.BossActor && actor.Object != null).Select(actor => actor.Object));
    }

    private static GameObject? ResolveProjectilePrefab(string name, IEnumerable<GameObject> owners)
    {
        GameObject? match = null;
        foreach (var owner in owners)
        foreach (var prefab in SpawnPrefabs(owner.GetComponents<PlayMakerFSM>()))
        {
            if (prefab.name != name) continue;
            if (match != null && match != prefab) return null;
            match = prefab;
        }
        return match;
    }

    private static IEnumerable<GameObject> SpawnPrefabs(PlayMakerFSM[] machines)
    {
        foreach (var machine in machines)
        foreach (var state in machine.FsmStates)
        foreach (var action in state.Actions)
        {
            var prefab = action switch
            {
                SpawnObjectFromGlobalPool spawn => spawn.gameObject?.Value,
                FlingObjectsFromGlobalPool fling => fling.gameObject?.Value,
                FlingObjectsFromGlobalPoolTime timed => timed.gameObject?.Value,
                CreateObject create => create.gameObject?.Value,
                _ => null
            };
            if (prefab != null && !prefab.scene.IsValid()) yield return prefab;
        }
    }

    private GameObject? FindAttackPrefab(string name)
    {
        if (scopeId == 0) return null;
        if (attackPrefabs == null)
        {
            var paths = encounters.AttackEmitterPaths(scopeId);
            if (paths.Count == 0) return null;
            var emitters = new List<GameObject>(paths.Count);
            foreach (var path in paths)
            {
                var emitter = CombatSceneObjects.Find(path);
                if (emitter == null) return null;
                emitters.Add(emitter.gameObject);
            }
            attackPrefabs = IndexAttackPrefabs(emitters);
        }
        return attackPrefabs.GetValueOrDefault(name);
    }

    private static Dictionary<string, GameObject?> IndexAttackPrefabs(IEnumerable<GameObject> emitters)
    {
        const int MaxPrefabs = 64;
        var index = new Dictionary<string, GameObject?>(StringComparer.Ordinal);
        var parents = new Dictionary<GameObject, HashSet<GameObject>>();
        var pending = new Queue<GameObject>();
        var combat = new HashSet<GameObject>();
        var attacks = new Queue<GameObject>();
        foreach (var emitter in emitters)
        foreach (var prefab in SpawnPrefabs(emitter.GetComponents<PlayMakerFSM>()))
        {
            if (!parents.TryAdd(prefab, new HashSet<GameObject>())) continue;
            if (parents.Count > MaxPrefabs) return index;
            pending.Enqueue(prefab);
        }
        while (pending.TryDequeue(out var prefab))
        {
            if (prefab.GetComponent<HealthManager>() != null || prefab.GetComponentInChildren<DamageHero>(true) != null)
            {
                combat.Add(prefab);
                attacks.Enqueue(prefab);
            }
            foreach (var child in SpawnPrefabs(prefab.GetComponentsInChildren<PlayMakerFSM>(true)))
            {
                if (!parents.TryGetValue(child, out var sources))
                {
                    if (parents.Count >= MaxPrefabs) return index;
                    parents.Add(child, sources = new HashSet<GameObject>());
                    pending.Enqueue(child);
                }
                sources.Add(prefab);
            }
        }
        // A non-damaging prefab can be a warning or an intermediate spawner.
        // Follow the authored spawn edges backwards from damaging objects.
        while (attacks.TryDequeue(out var attack))
            foreach (var source in parents[attack])
                if (combat.Add(source)) attacks.Enqueue(source);
        foreach (var prefab in parents.Keys)
            if (!index.TryAdd(prefab.name, combat.Contains(prefab) ? prefab : null)) index[prefab.name] = null;
        return index;
    }

    private void Pose(Actor actor, CombatPacket packet, bool immediate = false, JArray? parsedPresentation = null)
    {
        if (packet.HasNativeState) actor.NativeCheckpoint = packet;
        actor.ResumeVelocity = new Vector2(packet.VelocityX, packet.VelocityY);
        if (actor.Object == null || actor.LocalAftermath) return;
        if (ProjectileVisualRules.RefreshesAttack(actor.SpawnedAttack, actor.AttackGroup, packet.HasPresentation))
        {
            actor.LastAttackFrame = Time.time;
            if (actor.Silent != null) { RestoreSilentAttack(actor); immediate = true; }
        }
        var position = actor.Object.transform.position; position.x = packet.X; position.y = packet.Y;
        bool initialPosition = actor.Pose == 0 && packet.Kind == CombatKind.WorldSnapshot;
        var motion = ReplicaMotion.For(actor.Object.transform);
        // Tornado is continuous, fast root movement. Allow for one skipped
        // 20 Hz pose so it can keep interpolating between the adjacent samples.
        if (scene == NativeStageSync.TrobbioScene && actor.Path == NativeStageSync.TrobbioActor) motion.InterpolationDelay = .125f;
        if (actor.Heatseeker) motion.InterpolationDelay = .105f;
        motion.Push(position, immediate || initialPosition);
        if (packet.Kind == CombatKind.WorldSnapshot && packet.HasPresentation)
            ApplyVisual(actor, packet.Presentation, true, parsedPresentation);
        if (actor.CompactAngle && packet.Kind is CombatKind.WorldPose or CombatKind.WorldSnapshot)
        {
            actor.LastVisualFacing = packet.Facing;
            actor.LastProjectileVisual = packet.ProjectileVisual;
            if (packet.ProjectileVisual is { } visual)
                ReplicaPresentation.For(actor.Object.transform).ApplyProjectileVisual(visual);
        }
        motion.ApplyPoseFacing(packet.Facing, actor.DirectedAttack);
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
        batchedPoses.Clear(); nextPoseFlush = 0;
        pending.Clear(); authoredTombstones.Clear(); snapshotWork.Clear(); poseWork.Clear(); visualWork.Clear(); checkpointWork.Clear(); audioWork.Clear(); presentationWork.Clear(); currencyDropWork.Clear();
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
        if (pendingReady && pending.Count != 0 && promotionStartedAt >= 0f &&
            PromotionBarrierRules.CanDropStuckPending(Time.unscaledTime - promotionStartedAt))
            DropStuckPendingForPromotion();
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
        for (int remaining = Math.Min(audioWork.Count, 4); remaining > 0 && audioWork.TryPeek(out var next); remaining--)
        {
            var audio = next.Packet;
            if (now - next.QueuedAt >= AudioLifetime)
            {
                audioWork.Dequeue();
                continue;
            }
            if (pending.TryGetValue(audio.Entity, out var snapshot))
            {
                audioWork.Dequeue();
                if (snapshot.Lifecycle == audio.Lifecycle && snapshot.Life == EnemyLife.Alive)
                    audioWork.Enqueue(next);
                continue;
            }
            if (!actors.TryGetValue(audio.Entity, out var owner) || owner.Revision == 0 ||
                owner.Life != EnemyLife.Alive || owner.Lifecycle != audio.Lifecycle || owner.LocalAftermath ||
                audio.Revision <= owner.Audio)
            {
                audioWork.Dequeue();
                continue;
            }
            if (!CosmeticFrameBudget.CanStart(firstInLane: !replayed)) break;
            audioWork.Dequeue();
            owner.Audio = audio.Revision;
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
                    if (actor.AttackGroup)
                    {
                        if (!packet.HasPresentation) break;
                        actor.LastAttackFrame = Time.time;
                        if (actor.Silent != null) RestoreSilentAttack(actor);
                    }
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
                    if (actor.CompactAngle)
                    {
                        // A late reliable hierarchy frame still repairs contact and effects.
                        // Preserve the angle/alpha already received in a newer pose.
                        if (packet.Revision < actor.Pose && actor.LastProjectileVisual is { } newer)
                        {
                            ReplicaPresentation.For(actor.Object.transform).ApplyProjectileVisual(newer);
                            if (actor.DirectedAttack) ReplicaMotion.For(actor.Object.transform).ApplyPoseFacing(actor.LastVisualFacing, true);
                        }
                        else actor.LastProjectileVisual = null;
                    }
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
        if (spineVolleys.Count != 0) DrainSpineVolleys();
        using (PerformanceTrace.BeginSync(30))
        {
            if (entryHits.Count != 0) DrainEntryHits();
            if (deferredHits.Count != 0) DrainDeferredHits();
        }
        if (!owns && epoch != 0 && room.IsConnected)
            HideStaleReplicas();
        if (!ready || !owns || !room.IsConnected) return;
        if (sampling.ActiveCount == 0 && sampling.ParkedCount == 0 && batchedPoses.Count == 0) return;
        using var measure = CombatTiming.MeasureWindow("WorldCombat.AuthoritySample");
        using var sampleTrace = PerformanceTrace.BeginSync(31);
        float now = Time.unscaledTime;
        Actor? checkpoint = null;
        Actor? visual = null;
        WakeParked(now);
        int remaining = sampling.ActiveCount;
        while (remaining-- > 0 && samples > 0 && sampling.ActiveCount != 0)
        {
            var actor = sampling.Next();
            if (actor.LocalAftermath) { sampling.Remove(actor); continue; }
            if (actor.NextSample > now) continue;
            if (actor.Object == null)
            {
                // A destroyed live object still owes the room its final publication.
                if (actor.Life != EnemyLife.Alive || actor.Revision == 0) { sampling.Remove(actor); continue; }
            }
            else if (actor.Revision == 0 && (!actor.Object.activeInHierarchy || actor.Health is { isDead: true }))
            {
                if (TryHandleInitialAbsent(actor, now, ref samples)) continue;
                sampling.Track(actor, dormant: true);
                continue;
            }
            samples--;
            actor.NextSample = Math.Max(actor.NextSample + SampleInterval, now + .015f);
            // Reuse only the reliable anchor produced by this exact sample. A
            // spawn or damage callback earlier in the frame may predate changes.
            var published = Publish(actor);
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
                if (now >= actor.PoseRepairAt)
                {
                    var compact = actor.CompactAngle ? ReplicaPresentation.For(actor.Object.transform).CaptureProjectileVisual() : null;
                    SendPose(actor, pose, now + 1f, compact);
                }
            }
            else if (IsOrdinaryActor(actor))
            {
                // Keep the ordinary stream light. A full visual keyframe is
                // selected below and shares one per-frame heavy-work slot with
                // the recovery checkpoint.
                bool hasAudience = room.HasSceneAudience;
                if (hasAudience && !actor.HadSceneAudience)
                {
                    if (published?.HasNativeState != true) actor.NextNativeSample = 0;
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
                    if (!actor.DirectedAttack && hasAudience && published?.HasPresentation != true && (actor.ResumePresentation || now >= actor.NextVisualSample) &&
                        (visual == null || (actor.ResumePresentation && !visual.ResumePresentation) ||
                         actor.NextVisualSample < visual.NextVisualSample))
                        visual = actor;
                    if (actor.CompactAngle)
                    {
                        var source = ReplicaPresentation.For(actor.Object.transform);
                        bool sentHierarchy = false;
                        if (actor.DirectedAttack && published?.HasPresentation != true)
                        {
                            // A bounce, impact or contact toggle needs a reliable hierarchy
                            // frame now. Rotation alone stays in the compact pose batch.
                            if (actor.ResumePresentation) source.RequestKeyframe();
                            actor.ResumePresentation = false;
                            string delta = source.Capture(compactProjectile: true);
                            if (delta.Length != 0)
                            {
                                SendVisual(actor, delta, pose, now);
                                sentHierarchy = true;
                            }
                        }
                        var compactFrame = source.CaptureProjectileVisual();
                        if (sentHierarchy) actor.LastProjectileVisual = compactFrame;
                        else if (ShouldSendProjectilePose(actor, pose, now) || ProjectileVisualRules.Changed(actor.LastProjectileVisual, compactFrame))
                        {
                            float repair = WorldPoseCadence.IsQuiet(pose) ? WorldPoseCadence.QuietRepairSeconds : .09f;
                            SendPose(actor, pose, now + repair, compactFrame);
                        }
                    }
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
            }
            else
            {
                var visualSource = ReplicaPresentation.For(actor.Object.transform);
                if (actor.ResumePresentation)
                {
                    actor.ResumePresentation = false;
                    visualSource.RequestKeyframe();
                    if (published?.HasNativeState != true) actor.NextNativeSample = 0;
                }
                string presentation = published?.HasPresentation == true ? "" : visualSource.Capture();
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
            string presentation = visualSource.Capture(compactProjectile: visual.Heatseeker);
            visual.NextVisualSample = now + .2f;
            if (presentation.Length != 0)
            {
                var visualPoint = visual.Object.transform.position;
                var visualVelocity = visual.Body != null ? visual.Body.linearVelocity : Vector2.zero;
                SendVisual(visual, presentation, (visualPoint.x, visualPoint.y, visualVelocity.x, visualVelocity.y,
                    visual.Object.transform.localScale.x >= 0 ? 1f : -1f), now);
            }
        }
        if (batchedPoses.Count != 0 && now >= nextPoseFlush)
        {
            nextPoseFlush = now + 1f / CombatPacket.WorldPoseBatchesPerSecond;
            var batches = new WorldPoseBatchBuilder(batchedPoses.Count, visit, epoch, scopeId, attempt);
            foreach (var sample in batchedPoses.Values)
            {
                if (!actors.TryGetValue(sample.Entity, out var current) || current.Life != EnemyLife.Alive ||
                    current.Lifecycle != sample.Lifecycle || current.Pose != sample.Revision) continue;
                if (batches.Add(sample) is { } full) room.SendCombat(full);
            }
            if (batches.Flush() is { } tail) room.SendCombat(tail);
            batchedPoses.Clear();
        }
    }
    // BellBeast's eight authored bells use the regular pose/keyframe lane. Their
    // full per-sample hierarchy capture flooded frames when multiple bells moved.
    private bool IsOrdinaryActor(Actor actor) => actor.PooledProjectile || scopeId == 0 &&
        !actor.AttackGroup && (actor.AuthoredBell || !actor.BossActor);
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

    private static bool ShouldSendProjectilePose(Actor actor, (float X, float Y, float Vx, float Vy, float Facing) pose, float now)
    {
        var sent = actor.SentPose;
        float age = now - actor.SentPoseAt;
        if (actor.Pose == 0 || pose.Facing != sent.Facing || now >= actor.PoseRepairAt) return true;
        if (WorldPoseCadence.IsQuiet(pose) && WorldPoseCadence.IsQuiet(sent))
            return WorldPoseCadence.ShouldSend(pose, sent, first: false, repairDue: false);
        // Keep the 20 Hz sampling for turns, launches and stops. On a steady
        // flight the adjacent samples interpolate the same line with fewer packets.
        var velocityChange = new Vector2(pose.Vx - sent.Vx, pose.Vy - sent.Vy);
        var error = new Vector2(pose.X - sent.X - sent.Vx * age, pose.Y - sent.Y - sent.Vy * age);
        return age >= .09f || velocityChange.sqrMagnitude > .5f * .5f || error.sqrMagnitude > .1f * .1f;
    }

    private void SendVisual(Actor actor, string presentation, (float X, float Y, float Vx, float Vy, float Facing) pose, float now)
    {
        var packet = Packet(actor, CombatKind.WorldVisual);
        packet.Revision = ++actor.Pose;
        actor.SentPose = pose;
        actor.SentPoseAt = now;
        actor.PoseRepairAt = now + .2f;
        packet.Presentation = presentation;
        room.SendCombat(packet);
    }

    private void SendPose(Actor actor, (float X, float Y, float Vx, float Vy, float Facing) pose, float repairAt,
        (ushort Angle, byte Alpha)? visual = null)
    {
        uint revision = ++actor.Pose;
        actor.SentPose = pose;
        actor.PoseRepairAt = repairAt;
        if (actor.CompactAngle)
        {
            actor.SentPoseAt = Time.unscaledTime;
            actor.LastProjectileVisual = visual;
            batchedPoses[actor.Id] = new WorldPoseSample(actor.Id, actor.Lifecycle, revision, pose, visual);
            return;
        }
        var packet = Packet(actor, CombatKind.WorldPose);
        packet.Revision = revision;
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
    internal static bool TryCogStageContext(out WorldAuxPacket packet)
    {
        packet = new WorldAuxPacket();
        if (active == null || active.scene != "Cog_Dancers" || !active.scopes.TryGetValue(500, out var scope) ||
            scope.encounters.StateFor(500)?.Simulating != true || !scope.scopeBaseline || !scope.room.IsConnected) return false;
        packet.Session = scope.room.SessionId;
        packet.Visit = scope.visit;
        packet.Epoch = scope.epoch;
        packet.Attempt = scope.attempt;
        packet.Scope = 500;
        packet.Scene = scope.scene;
        return true;
    }

    internal static bool TryBayEnvironmentContext(string sceneName, out WorldAuxPacket packet)
    {
        packet = null!;
        if (active is not { ready: true, applying: false } world || world.scene != sceneName ||
            world.epoch == 0 || !world.room.IsConnected) return false;
        packet = new WorldAuxPacket { Session = world.room.SessionId, Visit = world.visit, Epoch = world.epoch, Scene = sceneName };
        return true;
    }

    internal static bool IsSceneAuthority(string sceneName) =>
        active is { owns: true, ready: true } world && world.scene == sceneName && world.room.IsConnected;

    internal static bool TryNativeStageContext(string sceneName, ushort scopeId, out WorldAuxPacket packet, bool requireAuthority = true)
    {
        if (scopeId == NativeStageSync.CogScope) return TryCogStageContext(out packet);
        packet = null!;
        if (scopeId != 0 || active is not { ready: true, applying: false } world ||
            requireAuthority && !world.owns || world.epoch == 0 ||
            world.scene != sceneName || !world.room.IsConnected) return false;
        packet = new WorldAuxPacket { Session = world.room.SessionId, Visit = world.visit, Epoch = world.epoch, Scene = world.scene };
        return true;
    }

    internal static bool IsCogStageViewer(WorldAuxPacket packet) => packet.Scope == 500 && packet.Scene == "Cog_Dancers" &&
        active?.encounters.StateFor(500) is { Entered: true, Simulating: false };

    internal static GameObject? ResolveCueActor(WorldAuxPacket packet)
    {
        if (active == null) return null;
        var scope = packet.Scope == 0 ? active : active.scopes.GetValueOrDefault(packet.Scope);
        if (scope is not { ready: true } || !scope.actors.TryGetValue(packet.Source, out var actor) ||
            actor.Lifecycle != packet.SourceLife) return null;
        return actor.Object;
    }
    internal static string ScopeStatus(ushort id) => active is not { } root || !root.scopes.TryGetValue(id, out var scope) ? "scope=missing" :
        $"baseline={scope.scopeBaseline} pending={scope.pending.Count} unresolved={string.Join(",", scope.pending.Values.Select(item => item.Entity + ":" + item.Prefab + ":" + item.Life))}";
    internal static bool ScopePrepared(ushort id)
    {
        if (active is not { } root || !root.scopes.TryGetValue(id, out var scope) || !scope.scopeBaseline) return false;
        if (scope.pending.Count != 0 && scope.promotionStartedAt >= 0f &&
            PromotionBarrierRules.CanDropStuckPending(Time.unscaledTime - scope.promotionStartedAt))
            scope.DropStuckPendingForPromotion();
        return scope.pending.Count == 0 && scope.checkpointWork.Count == 0 && scope.PrepareNativePromotion();
    }

    private void DropStuckPendingForPromotion()
    {
        foreach (ulong entity in pending.Keys)
            log($"[world-combat] promotion-drop-pending scope={scopeId} entity={entity} epoch={epoch}");
        pending.Clear();
        snapshotWork.Clear();
    }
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
            Presentation = kind == CombatKind.WorldPublish && actor.Revision == 1 &&
                !UsesSoloCadence(actor) && (!IsOrdinaryActor(actor) || actor.PooledProjectile || actor.DirectedAttack) &&
                actor.Object != null && actor.Life == EnemyLife.Alive
                ? ReplicaPresentation.For(actor.Object.transform).Capture(force: true) : "",
            NativeState = kind == CombatKind.WorldPublish && actor.Revision == 1 &&
                !UsesSoloCadence(actor) && (!IsOrdinaryActor(actor) || actor.PooledProjectile && scopeId != 0)
                ? CaptureNative(actor) : "" };
    }
    private string CaptureNative(Actor actor)
    {
        if (actor.Object == null || actor.Life != EnemyLife.Alive) return "";
        if (Time.unscaledTime < actor.NextNativeSample) return actor.CapturedNativeState;
        float interval = IsOrdinaryActor(actor) ? 3.5f : .75f;
        actor.NextNativeSample = Time.unscaledTime + interval;
        actor.CapturedNativeState = NativeFsmCheckpoint.CaptureWorld(actor.Object.transform, actor.Id);
        if (TestRuntime.IsRoomTest && actor.BossActor)
            foreach (var machine in actor.Object.GetComponentsInChildren<PlayMakerFSM>())
                if (NativeChildOwnership.IsEffect(machine.transform))
                    log($"[world-combat] checkpoint-optional entity={actor.Id} epoch={epoch} effect={machine.name} fsm={machine.FsmName}");
        return actor.CapturedNativeState;
    }
    private bool TryHandleInitialAbsent(Actor actor, float now, ref int samples)
    {
        if (actor.Health == null || actor.Object == null) return false;
        int framesSinceReady = authorityReadyFrame < 0 ? 0 : Time.frameCount - authorityReadyFrame;
        int framesSinceBound = Time.frameCount - actor.BoundFrame;
        bool activeInHierarchy = actor.Object.activeInHierarchy;
        if (AbsentAuthoredEnemyRules.ShouldDeferInitialAbsentCheck(scopeId, owns, ready, actor.Spawned,
            actor.Health.hasSpecialDeath, actor.BossActor, actor.AuthoredBell, actor.Revision, activeInHierarchy,
            framesSinceReady, framesSinceBound))
        {
            actor.NextSample = now + SampleInterval;
            return true;
        }
        bool hasGate = !actor.Health.isDead && !activeInHierarchy && HasSaveOrWorldStateDeactivation(actor.Health.transform);
        if (!AbsentAuthoredEnemyRules.CanPublishInitialAbsent(scopeId, owns, ready, actor.Spawned,
            actor.Health.hasSpecialDeath, actor.BossActor, actor.AuthoredBell, actor.Revision, actor.Health.isDead,
            activeInHierarchy, hasGate, framesSinceReady, framesSinceBound)) return false;
        samples--;
        PublishAbsent(actor);
        return true;
    }

    private void PublishAbsent(Actor actor)
    {
        actor.InitialAbsent = true;
        actor.Hp = 0;
        actor.Life = EnemyLife.Retired;
        actor.Revision = 1;
        sampling.Track(actor, dormant: true);
        room.SendCombat(Packet(actor, CombatKind.WorldPublish));
        if (TestRuntime.IsRoomTest)
            log($"[world-combat] publish-absent entity={actor.Id} path={actor.Path} dead={actor.Health?.isDead}");
    }

    private static void RestoreSilentAttack(Actor actor)
    {
        actor.Silent?.Restore();
        actor.Silent = null;
    }

    private void HideStaleReplicas()
    {
        float now = Time.unscaledTime;
        if (now < nextUnconfirmedSweep) return;
        float gameTime = Time.time;
        nextUnconfirmedSweep = now + .25f;
        float secondsSinceEpochReady = now - epochReadyAt;
        foreach (var actor in actors.Values)
        {
            if (actor.Object == null || actor.LocalAftermath) continue;
            if (actor.Silent == null && actor.Revision != 0 &&
                ProjectileVisualRules.IsSilentReplica(actor.SpawnedAttack, actor.Frozen, owns,
                    actor.Life == EnemyLife.Alive, gameTime - actor.LastAttackFrame, actor.AttackGroup) && actor.Object.activeInHierarchy)
            {
                // Reject hierarchy packets older than the last live pose. A fresh
                // repair may still trail a newer root-only launcher heartbeat.
                actor.Visual = Math.Max(actor.Visual, actor.Pose);
                actor.Silent = new SilentAttack(actor);
                log($"[world-combat] silence-attack scene={scene} scope={scopeId} epoch={epoch} entity={actor.Id} life={actor.Lifecycle} prefab={actor.Prefab} pose={actor.Pose}");
            }
            if (scopeId != 0 || !ready || epochReadyAt < 0f) continue;
            if (!AbsentAuthoredEnemyRules.ShouldHideUnconfirmedReplica(scopeId, owns, ready, epoch, actor.Spawned,
                actor.Health != null, actor.Health?.hasSpecialDeath == true, actor.BossActor, actor.AuthoredBell,
                actor.Frozen, actor.Revision, actor.SnapshotEpoch, pending.ContainsKey(actor.Id),
                actor.Object.activeInHierarchy, actor.UnconfirmedHidden, secondsSinceEpochReady,
                now - actor.BoundAt, hasConfirmedActorInEpoch)) continue;
            actor.UnconfirmedHidden = true;
            actor.Object.SetActive(false);
            log($"[world-combat] hide-unconfirmed entity={actor.Id} path={actor.Path} epoch={epoch}");
        }
    }

    private void WakeParked(float now)
    {
        // Pool checkout wakes immediately in ObserveSpawn. Authored objects can
        // also be re-enabled directly by native scripts, without a spawn event.
        int checks = Math.Min(SamplesPerFrame, sampling.ParkedCount);
        while (checks-- > 0 && sampling.ParkedCount != 0)
        {
            var actor = sampling.Next(dormant: true);
            if (actor.LocalAftermath || actor.Object == null) { sampling.Remove(actor); continue; }
            if (actor.NextSample > now) continue;
            var life = ReadLife(actor, out int hp);
            if (life == EnemyLife.Alive || actor.Revision != 0 && (hp != actor.Hp || life != actor.Life))
                sampling.Track(actor);
            else actor.NextSample = now + SampleInterval;
        }
    }
    private EnemyLife ReadLife(Actor actor, out int hp)
    {
        hp = actor.Health != null ? Math.Max(0, actor.Health.hp) : actor.Hp;
        // The hive's native ending destroys the hitbox GameObject. Preserve the
        // death in the room baseline after the child HealthManager disappears.
        if (actor.HiveDestruction != null && actor.HiveDestruction.ActiveStateName == "Destroy")
        {
            hp = 0;
            return EnemyLife.Dead;
        }
        // A special-death Boss may set zero HP / isDead during a native phase
        // or local ending. Its controller, rather than that transient HP write,
        // owns the terminal boundary. Keep one incarnation through refills.
        bool stagedBoss = actor.Health is { hasSpecialDeath: true } && encounters.IsBossScope(scopeId);
        bool specialDeathBoss = actor.Health is { hasSpecialDeath: true } && BossOutcomeSync.IsBossScene(scene);
        var life = actor.Health != null && !stagedBoss && (actor.Health.isDead || (!specialDeathBoss && hp == 0)) ? EnemyLife.Dead :
            actor.Object == null || !actor.Object.activeInHierarchy ? EnemyLife.Retired : EnemyLife.Alive;
        life = AbsentAuthoredEnemyRules.NormalizeInitialAbsentLife(actor.InitialAbsent, life);
        if (actor.InitialAbsent && life == EnemyLife.Retired) hp = 0;
        return life;
    }
    private CombatPacket? Publish(Actor actor, CombatPacket? credit = null, int applied = 0)
    {
        if (actor.LocalAftermath) return null;
        // Lace's native death removes the authored actor after publishing its killing hit.
        // Keep that tombstone and its corpse origin for visitors entering after completion.
        if (actor.Life == EnemyLife.Dead && encounters.CompletesThroughActorDeath(scopeId, actor.Path))
        { sampling.Remove(actor); return null; }
        var life = ReadLife(actor, out int hp);
        if (actor.Object == null) sampling.Remove(actor);
        else sampling.Track(actor, dormant: life != EnemyLife.Alive);
        if (actor.Revision == 0 && life != EnemyLife.Alive) return null;
        if (actor.Revision > 0 && hp == actor.Hp && life == actor.Life && (credit == null || applied == 0)) return null;
        if (life == EnemyLife.Dead && actor.Life != EnemyLife.Dead)
            WorldAuxRuntime.NotifyNativeDropActivity();
        if (life == EnemyLife.Alive && actor.Life != EnemyLife.Alive)
        {
            actor.InitialAbsent = false;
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
        return packet;
    }
    private static void ForgetNative(Actor actor)
    {
        actor.NativeCheckpoint = null;
        actor.LastProjectileVisual = null;
        actor.SentBoneRecovery = actor.StagedBoneRecovery = null;
        actor.CapturedNativeState = actor.RestoreError = "";
        actor.RestoredNative = false; actor.NextNativeRestore = actor.NextNativeSample = actor.NextVisualSample = 0; actor.LocalAftermath = false; actor.CurrencyDropLifecycle = 0;
        if (actor.Object == null) return;
        NativeFsmCheckpoint.Forget(actor.Object.transform);
        ReplicaMotion.Release(actor.Object.transform);
        actor.Object.GetComponent<ReplicaPresentation>()?.Release();
    }
    internal static bool ReleaseLocalBossSimulation(ushort id)
    {
        if (active == null || !active.scopes.TryGetValue(id, out var scope) ||
            scope.encounters.StateFor(id) is not { Entered: true }) return false;
        var authored = scope.actors.Values.Where(actor => !actor.Spawned && actor.Object != null).ToArray();
        if (!authored.Any(actor => actor.AdmissionDriver)) return false;
        foreach (var actor in authored)
        {
            ForgetNative(actor);
            actor.LocalAftermath = true;
            Freeze(actor, false);
        }
        return true;
    }

    internal static bool TryStartLastJudgeDeath()
    {
        if (active == null || !active.scopes.TryGetValue(NativeBossCatalog.LastJudgeId, out var scope)) return false;
        var actor = scope.actors.Values.FirstOrDefault(item => item.Path == NativeBossCatalog.LastJudgePath);
        return actor != null && StartLastJudgeDeath(actor);
    }

    private static bool StartLastJudgeDeath(Actor actor)
    {
        if (actor.LocalAftermath) return true;
        if (actor.Life != EnemyLife.Dead || actor.Health == null || actor.Object == null) return false;

        // The terminal packet is the handoff to the native corpse. Keep the
        // replica visible through that handoff and release its frozen attack.
        ForgetNative(actor);
        actor.LocalAftermath = true;
        Freeze(actor, false);
        var root = actor.Object.transform;
        // Both attack arcs detach during native playback. Resolve their authored
        // paths through the same owner graph that tracks them for replication.
        foreach (var child in NativeChildOwnership.Nodes(root))
        {
            if (child.name is not ("Swing Attack" or "Swing Attack Flame" or "Swing Flame")) continue;
            if (NativeChildOwnership.Relative(root, child) is "Swing Attack[0]" or "Swing Attack Flame[0]" or "Swing Flame[0]")
                child.gameObject.SetActive(false);
        }
        StopLoops(root);
        if (!actor.Object.activeSelf) actor.Object.SetActive(true);
        actor.Health.SetIsDead(false);
        actor.Health.Die(null, AttackTypes.Nail, false);
        if (TestRuntime.IsRoomTest) actor.Owner.log($"[native-boss] judge-death-start visit={actor.Owner.visit} attempt={actor.Owner.attempt}");
        return true;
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
        float elapsed = promotionStartedAt >= 0f ? Math.Max(0f, Time.unscaledTime - promotionStartedAt) : 0f;
        bool hasWork = pending.Count != 0 || checkpointWork.Count != 0;
        bool fallbackMissing = PromotionBarrierRules.CanFallbackMissingCheckpoint(elapsed, hasWork);
        bool fallbackFailure = PromotionBarrierRules.CanFallbackRestoreFailure(elapsed);
        foreach (var actor in actors.Values)
        {
            if (actor.LocalAftermath) continue;
            if (actor.SnapshotEpoch == epoch && actor.Revision != 0 && actor.Life == EnemyLife.Alive &&
                (actor.Object == null || !actor.RestoredNative && actor.NativeCheckpoint == null))
            {
                if (fallbackMissing)
                {
                    if (actor.RestoreError != "fallback")
                    {
                        log($"[world-combat] checkpoint-fallback scope={scopeId} entity={actor.Id} epoch={epoch} reason={(actor.Object == null ? "Missing actor object." : "Missing world native checkpoint.")}");
                        actor.RestoreError = "fallback";
                    }
                    continue;
                }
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
                bool restored;
                using (PerformanceTrace.BeginSync(39)) restored = RestoreNative(actor);
                budget.nativeRestoreTicks += Stopwatch.GetTimestamp() - started;
                if (!restored)
                {
                    if (fallbackFailure)
                    {
                        log($"[world-combat] checkpoint-fallback scope={scopeId} entity={actor.Id} epoch={epoch} reason={actor.RestoreError}");
                        actor.NativeCheckpoint = null;
                        actor.RestoreError = "fallback";
                        continue;
                    }
                    complete = false;
                }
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
        if (frozen && actor.Object != null)
        {
            foreach (var machine in actor.Object.GetComponentsInChildren<PlayMakerFSM>(true))
                if (machine.Fsm?.ActiveState is { } state)
                    foreach (var action in state.Actions)
                        if (action is StartRoarEmitter roar && RoarStarted(roar)) roar.OnExit();
            StopLoops(actor.Object.transform);
        }
        if (!frozen && !RestoreNative(actor)) return;
        if (!frozen && actor.Silent != null) RestoreSilentAttack(actor);
        if (!frozen && actor.Owner.owns && actor.Owner.ready) actor.MayReturnReplica = false;
        actor.Frozen = frozen;
        if (actor.Object != null && frozen)
        {
            SetTrobbioBodyInterpolation(actor, false);
            actor.BoneReplica?.Freeze();
            SuppressContact(actor, unconfirmed: actor.Health != null &&
                (actor.SnapshotEpoch != actor.Owner.epoch || actor.Revision == 0));
        }
        if (!frozen && actor.Object != null)
        {
            ReplicaMotion.Release(actor.Object.transform);
            actor.Object.GetComponent<ReplicaPresentation>()?.Release();
            actor.CompactVisual?.ResetCadence();
            if (AbsentAuthoredEnemyRules.ShouldRestoreUnconfirmedHidden(actor.UnconfirmedHidden, actor.Revision))
            {
                actor.UnconfirmedHidden = false;
                if (!actor.Object.activeSelf) actor.Object.SetActive(true);
            }
            if (actor.BoneReplica != null)
            {
                actor.BoneReplica.Release(actor.StagedBoneRecovery, actor.ResumeVelocity);
                actor.StagedBoneRecovery = null;
            }
            else ReleaseCheckpoint(actor);
            if (actor.Owner.owns && actor.Owner.ready && !actor.LocalAftermath)
                SetTrobbioBodyInterpolation(actor, true);
        }
    }
    private static void SetTrobbioBodyInterpolation(Actor actor, bool simulate)
    {
        if (!actor.SmoothTrobbioBody || actor.Body == null) return;
        // Tornado integrates at the fixed physics rate. Interpolate the native
        // render pose between those steps before displaying or sampling it.
        actor.Body.interpolation = simulate ? RigidbodyInterpolation2D.Interpolate : RigidbodyInterpolation2D.None;
    }
    private static void ReleaseCheckpoint(Actor actor)
    {
        NativeComponentCheckpoint.ReleaseChildren(actor.Object.transform);
        if (actor.RestoredNative && actor.Body != null) actor.Body.linearVelocity = actor.ResumeVelocity;
        if (actor.RestoredNative && actor.Owner.owns && actor.Owner.ready)
        {
            NativeFsmCheckpoint.RebindCallbacks(actor.Object.transform);
            if (actor.BossActor)
                actor.Owner.log($"[world-combat] checkpoint-resumed entity={actor.Id} epoch={actor.Owner.epoch} hp={actor.Hp} states={string.Join(",", actor.Object.GetComponents<PlayMakerFSM>().Select(f => f.FsmName + ":" + f.ActiveStateName))}");
        }
    }
    private static bool BeginNativeDispatch(Component __instance, out (Actor? Owner, bool Source, WorldCombat? Runtime) __state)
    {
        __state = (dispatchOwner, dispatchCombatSource, dispatchRuntime);
        dispatchOwner = null; dispatchCombatSource = false; dispatchRuntime = null;
        if (active is not { } root || !root.room.IsConnected || __instance == null) return true;
        var actor = root.Owner(__instance.transform);
        var health = NativeChildOwnership.HealthOf(__instance.transform);
        var controller = health == null ? null : root.encounters.ForEnemy(health);
        dispatchOwner = actor;
        dispatchRuntime = actor?.Owner ?? (controller == null ? null : root.Scope(controller.Definition.Id));
        if (actor != null || controller != null) dispatchCombatSource = true;
        return actor != null ? !actor.Frozen || actor.Owner.applying :
            controller == null || controller.AllowsEnemyUpdate(__instance, health!);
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
        if (owner == null || active is not { } root || !root.room.IsConnected) return true;
        var actor = root.Owner(owner.transform);
        bool allowed = actor != null ? !actor.Frozen || actor.Owner.applying :
            NativeChildOwnership.HealthOf(owner.transform) is not { } health || root.encounters.ForEnemy(health)?.AllowsEnemyUpdate(owner, health) != false;
        if (allowed) return true;
        // A finished CustomYieldInstruction can be polled repeatedly within one
        // Unity frame. Keep its stored value, but yield one frame while frozen.
        __result = null;
        return false;
    }
    private static void ObserveCurrencyDrop(HealthManager __instance, Transform spawnPoint, float dropFlingSpeedMin, float dropFlingSpeedMax,
        float dropFlingAngleMin, float dropFlingAngleMax, int smallGeoCount, int mediumGeoCount, int largeGeoCount, int largeSmoothGeoCount,
        bool shouldGeoFlash, int shellShardCount, bool shouldShardsFlash)
    {
        if (applyingCurrencyDrop || active is not { } root || !root.room.IsConnected ||
            root.Owner(__instance.transform) is not { } actor || actor.Owner is not { owns: true, ready: true } ||
            actor.CurrencyDropLifecycle == actor.Lifecycle) return;
        // HealthManager.Die calls SpawnCurrency once for the base roll, then
        // again for local charm modifiers. Only the base roll is shared.
        actor.CurrencyDropLifecycle = actor.Lifecycle;
        if (smallGeoCount + mediumGeoCount + largeGeoCount + largeSmoothGeoCount + shellShardCount == 0) return;
        Vector3 origin = spawnPoint == null ? EffectOrigin(__instance) : spawnPoint.TransformPoint(EffectOrigin(__instance));
        var packet = actor.Owner.Packet(actor, CombatKind.WorldCurrencyDrop);
        packet.Revision = actor.Revision;
        packet.DropX = origin.x; packet.DropY = origin.y; packet.DropZ = origin.z;
        packet.DropSpeedMin = dropFlingSpeedMin; packet.DropSpeedMax = dropFlingSpeedMax;
        packet.DropAngleMin = dropFlingAngleMin; packet.DropAngleMax = dropFlingAngleMax;
        packet.SmallGeoCount = smallGeoCount; packet.MediumGeoCount = mediumGeoCount; packet.LargeGeoCount = largeGeoCount;
        packet.LargeSmoothGeoCount = largeSmoothGeoCount; packet.ShellShardCount = shellShardCount;
        packet.DropGeoFlash = shouldGeoFlash; packet.DropShardFlash = shouldShardsFlash;
        root.room.SendCombat(packet);
        if (TestRuntime.IsRoomTest) root.log($"[combat] currency-drop entity={packet.Entity} lifecycle={packet.Lifecycle} geo={smallGeoCount}/{mediumGeoCount}/{largeGeoCount}/{largeSmoothGeoCount} shards={shellShardCount}");
    }

    // EventRegister writes setFsmBool directly after SendEventRecursive, bypassing
    // the FSM dispatch guard. A personal death must not latch a party defeat into
    // the outgoing checkpoint. Never suppress the global send or local death flow.
    private static bool BeforeEnemyDeathNotification(EventRegister __instance, PlayMakerFSM? ___targetFsm)
    {
        if (__instance.SubscribedEvent != "HORNET DEATH" || ___targetFsm == null || active is not { } root ||
            root.Owner(___targetFsm.transform) is not { LocalAftermath: false, Life: EnemyLife.Alive } actor ||
            actor.Health == null || actor.Health.isDead || actor.Health.hp <= 0 ||
            Rescue.RescuePlugin.Client?.ContinuesAfterPersonalDeath(actor.Owner.scene) != true) return true;
        actor.Owner.log($"[world-combat] personal-death-isolated entity={actor.Id} epoch={actor.Owner.epoch} fsm={___targetFsm.FsmName}");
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
            if (cached.Actor == null && cached.Runtime == null && cached.UnboundWorldCandidate &&
                runtime.epoch != 0 && !runtime.owns) return false;
            return cached.Actor is not { Frozen: true } || (cached.Runtime ?? runtime).applying && !cached.Actor.Spawned;
        }
        var ownerTransform = __instance.Owner.transform;
        var actor = runtime.Owner(ownerTransform); dispatchOwner = actor;
        dispatchRuntime = actor?.Owner;
        if (dispatchRuntime == null && runtime.encounters.ForEnemyMachine(__instance) is { } controller)
            dispatchRuntime = runtime.Scope(controller.Definition.Id);
        if (dispatchRuntime == null && runtime.encounters.ForBossMachine(__instance) is { } boss)
            dispatchRuntime = runtime.Scope(boss.Id);
        var ownerHealth = actor == null && dispatchRuntime == null ? NativeChildOwnership.HealthOf(ownerTransform) : null;
        dispatchCombatSource = actor != null || dispatchRuntime != null ||
            ownerHealth != null && !LocalTraversalRules.IsLocal(ownerHealth);
        bool unboundWorldCandidate = actor == null && dispatchRuntime == null &&
            ownerHealth != null && runtime.IsWorldCandidate(ownerHealth);
        if (cached == null)
        {
            cached = new DispatchCacheEntry();
            dispatchCache.Add(__instance, cached);
        }
        cached.Version = version;
        cached.Actor = actor;
        cached.Runtime = dispatchRuntime;
        cached.CombatSource = dispatchCombatSource;
        cached.UnboundWorldCandidate = unboundWorldCandidate;
        if (unboundWorldCandidate && runtime.epoch != 0 && !runtime.owns) return false;
        return actor is not { Frozen: true } || (dispatchRuntime ?? runtime).applying && !actor.Spawned;
    }
    private static void EndDispatch((Actor? Owner, bool Source, WorldCombat? Runtime) __state) => (dispatchOwner, dispatchCombatSource, dispatchRuntime) = __state;
    private static void AfterSpawn(GameObject __0, GameObject __result)
    {
        if (__result == null) return;
        if (active != null) NativeChildOwnership.ObserveCheckout(__0, __result);
        if (dispatchOwner is { Frozen: false } actor &&
            BossCueSync.TryPublishStunEffect(actor.Object, __0, __result)) return;
        ObserveSpawn(__result);
    }

    internal static void ObserveAudio(AudioSource source, AudioClip? clip, float volume, bool loop)
    {
        if (source == null) return;
        ObserveAudio(clip, source.transform.position, volume, source.pitch, source.spatialBlend, loop, source);
    }

    internal static void ObserveAudio(AudioClip? clip, Vector3 position, float volume, float pitch) =>
        ObserveAudio(clip, position, volume, pitch, 1f, false, null);

    private static void ObserveAudio(AudioClip? clip, Vector3 position, float volume, float pitch,
        float spatialBlend, bool loop, AudioSource? source)
    {
        if (clip == null || NativeAttackerEffects.IsCosmetic) return;
        var actor = dispatchOwner;
        var runtime = dispatchRuntime ?? actor?.Owner;
        if (actor == null && source != null && active is { } world)
        {
            actor = world.Owner(source.transform);
            runtime ??= actor?.Owner;
        }
        if (actor is { Frozen: true } || active?.scene == NativeBossCatalog.LastJudgeScene &&
            NativeBossEncounter.IsLastJudgeCorpse(NativeCombatActions.StageAudioOrigin)) return;
        // Death Blow retires the dancer as the explosion starts. Its one-shot must outlive the actor.
        if (!loop && clip.name == "boss_death_pt_3" &&
            NativeCombatActions.StageAudioOrigin is { } dancer && BossCueSync.IsCogDancer(dancer) &&
            TrySceneCueContext(dancer, out var deathCue) && deathCue.Scope == 500)
        {
            BossCueSync.SendOneShotAudio(deathCue, clip, position, volume, pitch, spatialBlend, false, source);
            return;
        }
        if (actor is { Frozen: false, LocalAftermath: false, Life: EnemyLife.Alive } &&
            actor.Owner is { owns: true, ready: true, applying: false } owner &&
            (actor.Revision > 0 || owner.CanSendOrdinaryAudio(actor, loop)))
        {
            SendActorAudio(owner, actor, clip, position, volume, pitch, spatialBlend, loop, source);
            return;
        }

        GameObject? cueSource = source != null ? source.gameObject : null;
        if (runtime == null)
        {
            var stageOrigin = NativeCombatActions.StageAudioOrigin;
            if (!IsAuthoredStageAudio(stageOrigin, clip)) return;
            cueSource = stageOrigin;
        }
        else if (!runtime.owns || !runtime.ready || runtime.applying) return;
        if (!TrySceneCueContext(cueSource, out var cueContext)) return;
        BossCueSync.SendOneShotAudio(cueContext, clip, position, volume, pitch, spatialBlend, loop, source);
    }

    private static bool IsAuthoredStageAudio(GameObject? source, AudioClip clip)
    {
        if (source == null || source.scene.name != SongGolemRocks.Scene || clip.name != "breakable_wall_death") return false;
        var floor = source.transform;
        return floor.name.StartsWith("Song Golem Floor", StringComparison.Ordinal) &&
            floor.parent is { } platforms && platforms.name == "Lava Plats" && platforms.parent?.name == "Boss Scene";
    }

    private bool CanSendOrdinaryAudio(Actor actor, bool loop) =>
        !loop && scopeId == 0 && actor.Health != null && room.HasSceneAudience;

    private static void SendActorAudio(WorldCombat runtime, Actor actor, AudioClip clip, Vector3 position,
        float volume, float pitch, float spatialBlend, bool loop, AudioSource? source)
    {
        if (!runtime.CanSendOrdinaryAudio(actor, loop) && runtime.scopeId == 0 &&
            !actor.AuthoredBell && !BossOutcomeSync.IsBossScene(runtime.scene)) return;
        // The phase cue plays the native roar sample with the native emitter.
        if (actor.Path == BossOutcomeRules.BellBeastPath &&
            BellBeastPresentation.RoarAudio(actor.Object)?.oneShotClip?.Value == clip) return;
        if (runtime.scopeId == 501 && actor.Health != null &&
            actor.Object.GetComponents<PlayMakerFSM>().Any(NativeBossEncounter.HasLocalSpinnerAudio)) return;
        // A newly activated enemy can announce itself before the first sampling tick.
        if (actor.Revision == 0 && (runtime.Publish(actor) == null || actor.Life != EnemyLife.Alive)) return;
        var packet = runtime.Packet(actor, CombatKind.WorldAudio);
        packet.HitData = NativeCombatActions.AssetKey(clip);
        // WorldAudio identifies its actor by entity and lifecycle. This field carries the audio template.
        packet.Prefab = NativeCombatActions.SourceTemplateKey(source);
        packet.X = position.x; packet.Y = position.y;
        packet.VelocityX = Mathf.Clamp(pitch, .01f, 3f); packet.VelocityY = Mathf.Clamp01(volume);
        packet.Facing = Mathf.Clamp01(spatialBlend) + (loop ? 2f : 0f);
        if (!NativeCombatActions.ValidAudio(packet)) return;
        packet.Revision = ++actor.Audio;
        runtime.room.SendCombat(packet);
        if (TestRuntime.IsRoomTest)
            runtime.log($"[world-audio] send actor={actor.Prefab} clip={clip.name} key={packet.HitData} revision={packet.Revision} scope={runtime.scopeId} spatial={Mathf.Clamp01(spatialBlend):F2} loop={loop}");
    }

    internal static void ObserveSpawn(GameObject __result)
    {
        if (__result == null || SpineFloaterVolley.IsLocalSpawn(__result.name) || LocalTraversalRules.IsLocal(__result)) return;
        var runtime = dispatchRuntime ?? active;
        runtime?.SynchronizeScope();
        if (runtime is not { owns: true, ready: true, applying: false } || SceneManager.GetActiveScene().name != runtime.scene ||
            GlobProjectiles.OwnsSpawn(__result)) return;
        // A native pool slot can move between controllers. Keep the previous
        // entity's tombstone, but never let two scopes own the same live object.
        if (active?.Owner(__result.transform) is { } previous && previous.Object == __result && previous.Owner != runtime)
            previous.Owner.DetachCheckout(previous);
        if (runtime.objects.TryGetValue(__result, out var reused))
        {
            if (dispatchOwner != null) SilkConnect.Targeting.TargetingRuntime.NotifyAuthoritySpawn(dispatchOwner.Object, __result);
            runtime.sampling.Track(reused);
            reused.NextSample = Time.unscaledTime;
            return;
        }
        if (!dispatchCombatSource) return;
        string prefab = PrefabName(__result.name);
        var binding = runtime.FindProjectileBinding(prefab);
        bool nativeProjectile = binding is { NativeCollision: { } collision } && binding.Scope == runtime.scopeId &&
            __result.GetComponent(collision) != null;
        if (!nativeProjectile && __result.GetComponent<HealthManager>() == null && __result.GetComponentInChildren<DamageHero>(true) == null &&
            runtime.FindAttackPrefab(prefab) == null)
        {
            if (dispatchOwner != null) WorldAuxRuntime.ObserveVisual(__result, dispatchOwner.Object, runtime);
            return;
        }
        string objectPath = CombatSceneObjects.PathOf(__result.transform);
        runtime.Bind(__result, runtime.NextSpawnId(), objectPath, prefab, true);
        if (dispatchOwner != null) SilkConnect.Targeting.TargetingRuntime.NotifyAuthoritySpawn(dispatchOwner.Object, __result);
    }

    internal static bool IsFrozenReplica(Transform target) => active?.Owner(target) is { Frozen: true };

    internal static bool CanDispatchBossActor(ushort scopeId, GameObject source) =>
        active?.Owner(source.transform) is { Frozen: false } actor && actor.Object == source &&
        actor.Owner.scopeId == scopeId && actor.Owner.owns && actor.Owner.ready;

    private static void StopLoops(Transform root, string? clip = null)
    {
        foreach (var source in root.GetComponentsInChildren<AudioSource>(true))
            if (source.loop && (clip == null || source.clip != null && source.clip.name == clip)) source.Stop();
    }

    internal static void StopReplicaLoop(WorldAuxPacket packet)
    {
        if (active is not { } root) return;
        var scope = packet.Scope == 0 ? root : root.scopes.GetValueOrDefault(packet.Scope);
        if (scope?.epoch != packet.Epoch || !scope.actors.TryGetValue(packet.Source, out var actor) ||
            actor.Lifecycle != packet.SourceLife || !actor.Frozen || actor.Object == null) return;
        StopLoops(actor.Object.transform, packet.Prefab);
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
        if (actor.Health != null) healthActors.Remove(actor.Health.GetInstanceID());
        sampling.Remove(actor);
        InvalidateDispatchCache();
        actor.Object = null!; actor.Health = null; actor.Body = null;
        actor.Life = EnemyLife.Retired;
    }
    private static void BeforeRecycle(GameObject __0)
    {
        if (__0 == null) return;
        WorldAuxRuntime.ObserveVisualRecycle(__0);
        if (active?.Owner(__0.transform) is not { } actor || actor.Object != __0 || actor.Revision == 0 ||
            actor.Owner is not { owns: true, ready: true, applying: false } runtime || actor.Life != EnemyLife.Alive) return;
        actor.Life = actor.Health != null && actor.Health.isDead ? EnemyLife.Dead : EnemyLife.Retired;
        actor.Revision++;
        runtime.sampling.Track(actor, dormant: true);
        runtime.room.SendCombat(runtime.Packet(actor, CombatKind.WorldPublish));
    }
    internal void Reset()
    {
        spineVolleys.Clear();
        foreach (var scope in scopes.Values) scope.Reset();
        scopes.Clear();
        if (scopeId != 0) NativeCombatActions.StopScopeLoops(scopeId);
        owns = ready = scopeBaseline = false;
        foreach (var actor in actors.Values)
        {
            actor.NativeCheckpoint = null; actor.RestoredNative = false;
            if (actor.Object != null) NativeFsmCheckpoint.Forget(actor.Object.transform);
            Freeze(actor, false);
            SetTrobbioBodyInterpolation(actor, false);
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
        nativeObservationRoots.Clear(); nativeObservedRoots = null;
        scanRoots?.Dispose(); scanRoots = null;
        scannedHealth.Clear(); scannedHealthIds.Clear(); rootHealth.Clear(); scannedScenes.Clear(); scanCursor = 0;
        actors.Clear(); objects.Clear(); healthActors.Clear(); duplicateObjectTraces.Clear(); sampling.Clear(); ClearWork(); referenceLifetimes.Clear(); attacks.Clear();
        corpsePrefabs.Clear(); nextCorpseScan = 0;
        emitterPrefabs.Clear(); replicaPrefabs.Clear(); attackPrefabs = null; replicaPrefabIndexBuilt = false; nextReplicaPrefabs = 0;
        projectileReplicas.Clear();
        if (replicaStaging != null) UnityEngine.Object.Destroy(replicaStaging);
        replicaStaging = null;
        if (hitSource != null) UnityEngine.Object.Destroy(hitSource); hitSource = null;
        epoch = spawnSequence = 0; visit = 0; scene = ""; owns = ready = false; nextScan = 0; pendingReady = false;
        promotionStartedAt = -1f;
        authorityReadyFrame = -1; epochReadyAt = -1f; nextUnconfirmedSweep = 0f; hasConfirmedActorInEpoch = false;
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
        // Encounter wave actors are not world actors. A lethal needle hit can
        // enter EnemyDeathEffects outside an FSM dispatch.
        if (runtime == null && source != null && source.GetComponent<HealthManager>() is { } health &&
            active is { } root && root.encounters.ForEnemy(health) is { } encounter &&
            BossOutcomeRules.GetCorpsePresentation(root.scene, CombatSceneObjects.PathOf(source.transform)) != null)
            runtime = root.Scope(encounter.Definition.Id);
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

    internal static bool TrySceneCueContext(GameObject? source, out WorldAuxPacket packet, bool authoredTitle = false)
    {
        packet = new WorldAuxPacket();
        var runtime = dispatchRuntime ?? (dispatchOwner != null ? dispatchOwner.Owner : null);
        if (active?.scene == NativeBossCatalog.LastJudgeScene &&
            (NativeBossEncounter.IsLastJudgeCorpse(source) || NativeBossEncounter.IsLastJudgeCorpse(NativeCombatActions.StageAudioOrigin))) return false;
        if (active?.encounters.KeepsJudgeIntroLocal() == true &&
            (runtime?.scopeId == NativeBossCatalog.LastJudgeId || source != null &&
                source.scene.name == NativeBossCatalog.LastJudgeScene &&
                (source.transform.root.name == "Boss Scene" || source.transform.root.name == "Gate Bells"))) return false;
        if (authoredTitle && runtime == null && source != null)
            runtime = active?.Owner(source.transform)?.Owner;
        if (runtime == null)
        {
            if (active is { owns: true, ready: true, applying: false } world && world.room.IsConnected &&
                (dispatchCombatSource || ((authoredTitle || BossOutcomeSync.IsBossScene(world.scene)) && IsBossSceneControllerSource(source))))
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
        var sourceActor = source != null ? active?.Owner(source.transform) : null;
        if ((sourceActor?.Owner == runtime ? sourceActor : dispatchOwner) is { } actor)
        {
            packet.Source = actor.Id;
            packet.SourceLife = actor.Lifecycle;
        }
        return true;
    }

    internal static bool TryGlobalSceneCueContext(out WorldAuxPacket packet)
    {
        packet = new WorldAuxPacket();
        if (active is not { scopeId: 0, owns: true, ready: true, applying: false } world ||
            !world.room.IsConnected || world.scene != SceneManager.GetActiveScene().name) return false;
        packet.Session = world.room.SessionId;
        packet.Visit = world.visit;
        packet.Epoch = world.epoch;
        packet.Scene = world.scene;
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
        if (LocalAttackOwnership.IsHeroCorpse(source)) return false;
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
    internal static bool SupersededVisual(WorldAuxPacket packet) => !packet.IsDrop && active is { } root &&
        (packet.Scope == 0 ? root : root.scopes.GetValueOrDefault(packet.Scope)) is { } runtime &&
        runtime.visit == packet.Visit && runtime.epoch > packet.Epoch;
    internal static bool AuxiliaryEpochValid(WorldAuxPacket packet) => RefreshAuxiliary(packet, false);

    internal static bool IsRemoteAudioContext(WorldAuxPacket packet) => IsRemoteSceneCueContext(packet);

    internal static bool IsRemoteSceneCueContext(WorldAuxPacket packet)
    {
        var world = active;
        if (world == null || world.scene != packet.Scene || world.room.SessionId != packet.Session ||
            SceneManager.GetActiveScene().name != packet.Scene || !RefreshAuxiliary(packet, false)) return false;
        return packet.Scope == 0 ? !world.owns : !world.scopes[packet.Scope].owns;
    }

}
#endif
