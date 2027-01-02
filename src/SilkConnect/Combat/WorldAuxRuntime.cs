#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using Newtonsoft.Json.Linq;
using SilkConnect.Progress;
using SilkConnect.Room;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SilkConnect.Combat;

// Auxiliary world entities carry presentation and collection facts only. Replica
// objects contain no native damage, physics, FSM, inventory or quest callbacks.
internal sealed class WorldAuxRuntime
{
    private static WorldAuxRuntime? active;
    private static Component? dropSource;
    private static PersistentEnemyItemDrop? persistentDropSource;
    private static bool restoring;
    private readonly RoomClient room;
    private readonly Action<string> log;
    private readonly Dictionary<string, Entity> entities = new(StringComparer.Ordinal);
    private readonly Dictionary<GameObject, Entity> objects = new();
    private readonly Queue<(CollectableItemPickup Pickup, Component Source)> pickups = new();
    private readonly Dictionary<GameObject, Component> pickupSources = new();
    private readonly Dictionary<GameObject, PersistentEnemyItemDrop> persistentSources = new();
    private readonly Dictionary<string, WorldAuxPacket> grants = new(StringComparer.Ordinal);
    private readonly Dictionary<byte, WorldAuxPacket> pendingOutcomes = new();
    private readonly Dictionary<byte, WorldAuxPacket> pendingAudioCues = new();
    private WorldAuxPacket? bellDeathSource;
    private readonly Dictionary<string, WorldAuxPacket> receivedOutcomes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float> outcomeRetry = new(StringComparer.Ordinal);
    private readonly HashSet<string> appliedOutcomes = new(StringComparer.Ordinal);
    private readonly HashSet<string> appliedNativeCollects = new(StringComparer.Ordinal);
    private readonly Dictionary<(ulong Source, uint Life, ulong Epoch), uint> sourceSequences = new();
    private readonly WorldAuxOrder order = new();
    private readonly Dictionary<string, (GameObject? Prefab, bool Ambiguous)> prefabIndex = new(StringComparer.Ordinal);
    // Two owners can reference distinct local assets with the same name.
    private readonly Dictionary<(GameObject Owner, string Name), GameObject> authoredVisuals = new();
    private readonly Dictionary<GameObject, GameObject> visualTemplates = new();
    private GameObject? templateHolder;
    private List<Component>? templateComponents;
    private float nextPrefabScan;
    private bool prefabIndexBuilt, nativeCollectablesDirty = true;
    private SceneData? save;
    private int slot, visit;
    private string session = "";
    private float nextTick, nextClaim, nextNativeScan;
    private bool saving;
    private static readonly FieldInfo SaveTask = AccessTools.Field(typeof(SaveDataUtility), "_runningSaveTask");
    private static readonly FieldInfo DropItem = AccessTools.Field(typeof(PersistentEnemyItemDrop), "item");
    private static readonly FieldInfo DropData = AccessTools.Field(typeof(PersistentEnemyItemDrop), "enemyItemData");
    private static readonly FieldInfo DropId = AccessTools.Field(typeof(PersistentEnemyItemDrop), "droppedItemID");
    private sealed class Entity
    {
        internal WorldAuxPacket Packet;
        internal GameObject? Object;
        internal CollectableItemPickup? Pickup;
        internal bool Replica, Collected, NativeCollect, CheckInitialVisual;
        internal float Repair;
        internal Entity(WorldAuxPacket packet, GameObject? obj, bool replica) => (Packet, Object, Replica) = (packet, obj, replica);
    }
    internal WorldAuxRuntime(RoomClient room, Harmony harmony, Action<string> log)
    {
        this.room = room; this.log = log; active = this;
        harmony.Patch(AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) }),
            prefix: new HarmonyMethod(typeof(WorldAuxRuntime), nameof(ObserveNativeOutcome)));
        harmony.Patch(AccessTools.Method(typeof(Fsm), "Event", new[] { typeof(FsmEvent) }),
            prefix: new HarmonyMethod(typeof(WorldAuxRuntime), nameof(BeforeNativeCollect)));
        harmony.Patch(AccessTools.Method(typeof(CollectableItemPickup), nameof(CollectableItemPickup.SetItem)),
            postfix: new HarmonyMethod(typeof(WorldAuxRuntime), nameof(ItemAssigned)));
        harmony.Patch(AccessTools.Method(typeof(CollectableItemPickup), "DoPickupAction"),
            prefix: new HarmonyMethod(typeof(WorldAuxRuntime), nameof(BeforePickup)));
        foreach (var method in new[] { AccessTools.Method(typeof(PersistentEnemyItemDrop), "DropItem"),
            AccessTools.Method(typeof(HealthManager), "SpawnItemDrop") })
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(WorldAuxRuntime), nameof(BeginDrop)),
                finalizer: new HarmonyMethod(typeof(WorldAuxRuntime), nameof(EndDrop)));
        BossCueSync.Install(harmony, Send, log);
        BossOutcomeSync.Install(harmony, Send, log);
        BossStageSync.Install(harmony, Send, log);
    }
    private static void BeginDrop(Component __instance, out (Component? Source, PersistentEnemyItemDrop? Persistent) __state)
    {
        __state = (dropSource, persistentDropSource);
        dropSource = __instance;
        if (__instance is PersistentEnemyItemDrop persistent) persistentDropSource = persistent;
    }
    private static void EndDrop((Component? Source, PersistentEnemyItemDrop? Persistent) __state)
    { dropSource = __state.Source; persistentDropSource = __state.Persistent; }
    private static void ObserveNativeOutcome(Fsm __instance, FsmState __0)
    {
        if (__0 != null)
        {
            if (__0.Name is "Dialogue Pause" or "Spawn Item") BossOutcomeSync.CheckTormentedOutro(__instance, __0);
            // The call, its landing test and the destination all belong to the local hero.
            // Log the native branch, never replay it or infer a grant from the room ledger.
            if (__0.Name is "Fast Travel Check" or "Needolin FT In" or "Can Fast Travel?" or "Fast Travel Fail" or
                "Needolin FT Antic" or "Begin Fast Travel" or "Fast Travel Error" or "Children Arrive" or "Children Leave Fade" &&
                active is { } travel && travel.room.IsConnected && PlayerData.instance is { } pd)
                travel.log($"[beastling] scene={SceneManager.GetActiveScene().name} visit={travel.visit} state={__0.Name} unlocked={pd.UnlockedFastTravelTeleport} station={pd.FastTravelNPCLocation} silk={pd.silk}");
            if (__0.Name is "Disable As Opens?" or "Spotlight Scan" or "Appear Antic" or "Quick Entrance 2" or "Quick Entrance 3" or
                "To P2 Pause" or "Death Pause" or "Boss Entry" or "Start Idle" or "Set P2" or "P3 Roar" or "Set P4" or "Stop Control" or "TK Final" ||
                NativeStageSync.IsWardControlState(__0.Name))
                NativeStageSync.ObserveStateEntry(__instance, __0);
            else if (__0.Name == "Drop") BossCueSync.ObserveBellEaterDrop(__instance);
            else if (CogDancerStage.IsPendulumState(__0.Name)) CogDancerStage.ObservePendulumState(__instance, __0);
            else if (__0.Name is "Challenge Cam" or "Title Up") SilkMotherIntro.ObserveStateEntry(__instance, __0);
            else if (__0.Name is "Web Appear" or "Cancel") SilkMotherWeb.ObserveStateEntry(__instance, __0);
            else if (__0.Name is "Set Attack" or "Set Attack Long" or "Idle" or "Death Slashes Up" or "Death Slashes Up E" or "Death Start" or "Death Start E")
                SilkMotherPresentation.ObserveStateEntry(__instance, __0.Name);
        }
        if (__instance.Owner is PlayMakerFSM owner && __0 != null && active is { } self &&
            NativeOutcomeCatalog.ForSource(owner, __0.Name) is { } outcome)
        {
            if (WorldCombat.TryAuxiliaryContext(owner.gameObject, out var packet))
            {
                self.bellDeathSource = packet;
                self.log($"[world-outcome] observed id={outcome.Id} scene={outcome.SourceScene} path={outcome.SourcePath} state={__0.Name}");
            }
            else self.log($"[world-outcome] observed-without-context id={outcome.Id} scene={outcome.SourceScene} path={outcome.SourcePath} state={__0.Name}");
        }
        if (__instance.Owner is PlayMakerFSM corpse && corpse.FsmName == "Death" && __0?.Name == "End" &&
            corpse.gameObject.name is "Bone Beast Corpse" or "Bone Beast Corpse(Clone)" &&
            active is { bellDeathSource: { } armed } runtime && armed.Visit == runtime.room.CurrentVisit &&
            WorldCombat.RefreshAuxiliary(armed, requireAuthority: true))
        {
            runtime.pendingOutcomes[NativeOutcomeCatalog.BellBeast] = armed;
            runtime.bellDeathSource = null;
        }
    }
    private static bool IsNativeCollectable(PlayMakerFSM machine, out string marker)
    {
        marker = machine.FsmVariables.FindFsmString("PD Bool")?.Value ?? "";
        if (marker.Length == 0) return false;
        bool collects = machine.FsmStates.Any(state => state.Transitions.Any(t => t.EventName == "COLLECT"));
        return collects && machine.GetComponentsInChildren<Renderer>(true).Length != 0 &&
            machine.GetComponentInChildren<HealthManager>(true) == null &&
            machine.GetComponentInChildren<DamageHero>(true) == null &&
            machine.GetComponentInChildren<DamageEnemies>(true) == null;
    }
    internal static void NotifyNativeDropActivity()
    {
        if (active is { } self) self.nativeCollectablesDirty = true;
    }

    private void ScanNativeCollectables(WorldCombat runtime)
    {
        if (!nativeCollectablesDirty || Time.unscaledTime < nextNativeScan) return;
        nativeCollectablesDirty = false;
        nextNativeScan = Time.unscaledTime + 1f;
        foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
        foreach (var machine in root.GetComponentsInChildren<PlayMakerFSM>(true))
        {
            var obj = machine.gameObject;
            if (!obj.activeInHierarchy || objects.ContainsKey(obj) || !IsNativeCollectable(machine, out var marker)) continue;
            if (!WorldCombat.TryAuxiliaryContext(obj, runtime, out var context)) continue;
            context.Persistence = marker; context.PersistentDrop = true; context.SemiPersistent = false;
            Track(obj, context, null);
        }
    }
    private static bool BeforeNativeCollect(Fsm __instance, FsmEvent __0)
    {
        if (restoring || __0 == null || __0.Name != "COLLECT" || active is not { } self ||
            __instance.Owner is not PlayMakerFSM owner || !self.objects.TryGetValue(owner.gameObject, out var entity)) return true;
        self.Claim(entity); return false;
    }
    private static bool Classified(SavedItem? item) => item is CollectableItem collectable && collectable.UseQuestForCap != null;
    internal static bool IsQuestCappedPickup(CollectableItemPickup? pickup) => pickup != null && Classified(pickup.Item);
    private static void ItemAssigned(CollectableItemPickup __instance)
    {
        if (restoring || active is not { } self || !self.room.IsConnected || dropSource == null || !Classified(__instance.Item)) return;
        self.pickupSources[__instance.gameObject] = dropSource;
        if (persistentDropSource != null) self.persistentSources[__instance.gameObject] = persistentDropSource;
        if (!self.TryTrackPickup(__instance, dropSource)) self.pickups.Enqueue((__instance, dropSource));
    }
    private static bool BeforePickup(CollectableItemPickup __instance, ref bool __result)
    {
        if (restoring || active is not { } self || !self.room.IsConnected) return true;
        if (!self.objects.TryGetValue(__instance.gameObject, out var entity) &&
            self.pickupSources.TryGetValue(__instance.gameObject, out var source))
        {
            self.TryTrackPickup(__instance, source);
            self.objects.TryGetValue(__instance.gameObject, out entity);
        }
        if (entity == null) return true;
        self.Claim(entity); __result = false; return false;
    }
    internal static void ObserveVisual(GameObject obj, GameObject source, WorldCombat runtime)
    {
        if (restoring || active is not { } self || obj == null || source == null) return;
        if (LocalAttackOwnership.IsHeroCorpse(obj) || LocalAttackOwnership.IsHeroCorpse(source)) return;
        if (BossCueSync.UsesExtraRoarCue(source, obj) || BossCueSync.TryPublishCogDeathEffect(source, obj)) return;
        if (self.objects.ContainsKey(obj) || self.entities.Count >= 256) return;
        // Outside boss scopes, skip tracking pure transient visual VFX when nobody else is in the scene,
        // and cap non-boss VFX slots so ordinary enemy hit dust cannot flood the 256-entity cap.
        bool bossContext = runtime.IsBossOrBellContext;
        if (!bossContext && (!self.room.HasSceneAudience || self.entities.Count >= 64)) return;
        if (obj.GetComponentInChildren<CollectableItemPickup>(true) != null || obj.GetComponentInChildren<HealthManager>(true) != null ||
            obj.GetComponentInChildren<DamageHero>(true) != null || obj.GetComponentInChildren<DamageEnemies>(true) != null ||
            obj.GetComponentInChildren<Renderer>(true) == null ||
            !WorldCombat.TryAuxiliaryContext(source, runtime, out var context)) return;
        self.Track(obj, context, null);
    }
    internal static void ObserveVisualRecycle(GameObject obj)
    {
        if (restoring || active is not { } self) return;
        if (!self.objects.TryGetValue(obj, out var entity) ||
            entity.Replica || entity.Collected || !IsTransientVisual(entity.Packet) ||
            !WorldCombat.RefreshAuxiliary(entity.Packet, requireAuthority: true)) return;
        // The pool can check this slot out again before the next inactive-state sample.
        self.Retire(entity);
    }
    private static bool IsTransientVisual(WorldAuxPacket packet) => !packet.IsDrop;
    private void Retire(Entity entity)
    {
        var packet = entity.Packet.Copy();
        packet.Kind = WorldAuxKind.Retire;
        packet.Sequence++;
        packet.ClearVisual();
        entity.Packet = packet;
        Send(packet);
        entity.Collected = true;
        if (!IsTransientVisual(packet)) return;
        if (entity.Object is { } obj) objects.Remove(obj);
        entities.Remove(packet.Id);
    }
    private bool TryTrackPickup(CollectableItemPickup pickup, Component source)
    {
        if (pickup == null || source == null || !Classified(pickup.Item)) return false;
        if (!WorldCombat.TryAuxiliaryContext(source.gameObject, out var context)) return false;
        context.Item = pickup.Item.name;
        if (persistentSources.TryGetValue(pickup.gameObject, out var persistent))
        {
            var native = DropData.GetValue(persistent) as PersistentItemData<bool>;
            context.Persistence = DropId.GetValue(persistent) as string ?? "";
            if (native == null || context.Persistence.Length == 0) return false;
            context.PersistentDrop = true; context.SemiPersistent = native.IsSemiPersistent;
        }
        Track(pickup.gameObject, context, pickup);
        bool tracked = objects.ContainsKey(pickup.gameObject);
        if (tracked) persistentSources.Remove(pickup.gameObject);
        return tracked;
    }
    private void Track(GameObject obj, WorldAuxPacket packet, CollectableItemPickup? pickup)
    {
        if (objects.ContainsKey(obj) || entities.Count >= 256) return;
        packet.Kind = WorldAuxKind.Spawn;
        packet.Prefab = obj.name.EndsWith("(Clone)", StringComparison.Ordinal) ? obj.name.Substring(0, obj.name.Length - 7) : "path:" + NativeChildOwnership.PathOf(obj.transform);
        var sequenceKey = (packet.Source, packet.SourceLife, packet.Epoch);
        sourceSequences.TryGetValue(sequenceKey, out uint next);
        packet.Sequence = checked(next + 1); sourceSequences[sequenceKey] = packet.Sequence;
        packet.Id = StableId(packet, packet.Sequence);
        var entity = new Entity(packet, obj, false) { Pickup = pickup, NativeCollect = pickup == null && packet.Persistence.Length != 0 };
        Capture(entity, force: true);
        if (!packet.HasVisual && pickup == null) return;
        if (IsTransientVisual(packet))
        {
            // The reliable initial Spawn already includes a full snapshot. Check again
            // after native initialization, but only repair early if something changed.
            entity.CheckInitialVisual = true;
            entity.Repair = Time.unscaledTime + 1f;
        }
        entities.Add(packet.Id, entity); objects.Add(obj, entity);
        Send(packet);
        log($"[world-drop] spawn id={packet.Id} source={packet.Source} item={packet.Item} scope={packet.Scope} epoch={packet.Epoch}");
    }
    private bool Capture(Entity entity, bool force)
    {
        var obj = entity.Object; if (obj == null) return false;
        var p = entity.Packet; var t = obj.transform; var pos = t.position;
        p.X = pos.x; p.Y = pos.y; p.Z = pos.z; p.Angle = t.eulerAngles.z;
        p.ScaleX = t.lossyScale.x; p.ScaleY = t.lossyScale.y;
        var presentation = ReplicaPresentation.For(t);
        // Forced actor checkpoints intentionally leave the incremental signature alone.
        // A visual checkout needs a fresh signature even when the pool reuses its object.
        if (force && IsTransientVisual(p))
        {
            presentation.RequestKeyframe();
            force = false;
        }
        string visual = presentation.Capture(force);
        if (visual.Length == 0 || System.Text.Encoding.UTF8.GetByteCount(visual) > 24000) return false;
        p.Visual = visual;
        return true;
    }
    private void Send(WorldAuxPacket packet) => room.SendAuxiliary(packet);
    private void Claim(Entity entity)
    {
        if (Time.unscaledTime < nextClaim || entity.Collected || entity.Packet.Item.Length == 0 && entity.Packet.Persistence.Length == 0) return;
        nextClaim = Time.unscaledTime + .3f;
        var claim = entity.Packet.Copy(); claim.Kind = WorldAuxKind.Claim;
        if (WorldCombat.RefreshAuxiliary(claim, requireAuthority: false)) Send(claim);
    }
    internal void Tick(WorldCombat runtime)
    {
        var manager = GameManager.instance;
        var data = SceneData.instance;
        if (!room.IsConnected || manager == null || manager.profileID <= 0 || data == null)
        { Clear(); return; }
        if (!ReferenceEquals(save, data) || slot != manager.profileID || session != room.SessionId)
        {
            Clear(); save = data; slot = manager.profileID; session = room.SessionId;
        }
        if (visit != room.CurrentVisit)
        {
            foreach (var entity in entities.Values) if (entity.Replica && !entity.NativeCollect && entity.Object != null) Object.Destroy(entity.Object);
            ClearVisualTemplates();
            BossCueSync.Reset();
            BossOutcomeSync.Reset();
            BossStageSync.Reset();
            entities.Clear(); objects.Clear(); pickups.Clear(); pickupSources.Clear();
            persistentSources.Clear(); receivedOutcomes.Clear(); order.Clear();
            prefabIndex.Clear(); prefabIndexBuilt = false; nextPrefabScan = 0; nativeCollectablesDirty = true; visit = room.CurrentVisit;
        }
        if (TestRuntime.IsRoomTest)
        {
            BossCueSync.SampleRoars();
            CogDancerStage.SampleMotion(log);
        }
        if (Time.unscaledTime < nextTick) return;
        nextTick = Time.unscaledTime + .1f;
        BossStageSync.SampleSongGolemFloors();
        ReplayPendingAudioCues();
        ScanNativeCollectables(runtime);
        int count = pickups.Count;
        while (count-- > 0 && pickups.TryDequeue(out var entry))
        {
            if (entry.Pickup == null || entry.Source == null || !Classified(entry.Pickup.Item)) continue;
            if (!TryTrackPickup(entry.Pickup, entry.Source)) pickups.Enqueue(entry);
        }
        foreach (var entity in entities.Values.ToArray())
        {
            if (entity.Collected) continue;
            var p = entity.Packet;
            if (WorldCombat.SupersededVisual(p))
            {
                // A stripped visual clone cannot run the original recycle callback.
                // Do not destroy the outgoing simulator's native pooled GameObject.
                order.MarkTerminal(p.Id);
                if (entity.Object is { } stale)
                {
                    objects.Remove(stale);
                    if (entity.Replica && stale != null) Object.Destroy(stale);
                }
                entities.Remove(p.Id);
                continue;
            }
            if (entity.Replica)
            {
                // A successor continues the retained drop; it never replays the
                // native enemy death or rolls its drop table again.
                if (WorldCombat.RefreshAuxiliary(p, requireAuthority: true)) entity.Replica = false;
                else
                {
                    if (entity.Object == null) CreateReplica(entity);
                    if (!entity.NativeCollect && p.Item.Length != 0 && entity.Object != null && HeroController.instance is { } hero &&
                        Vector2.Distance(hero.transform.position, entity.Object.transform.position) < 1.5f) Claim(entity);
                    continue;
                }
            }
            if (!WorldCombat.RefreshAuxiliary(p, requireAuthority: true)) continue;
            if (entity.Object == null || !entity.Object.activeInHierarchy)
            {
                Retire(entity); continue;
            }
            var oldX = p.X; var oldY = p.Y; var oldZ = p.Z; var oldAngle = p.Angle;
            bool repair = Time.unscaledTime >= entity.Repair;
            bool changed = Capture(entity, force: repair);
            bool moved = Math.Abs(oldX - p.X) > .01f || Math.Abs(oldY - p.Y) > .01f;
            if (entity.CheckInitialVisual)
            {
                entity.CheckInitialVisual = false;
                repair |= changed || moved || oldZ != p.Z || oldAngle != p.Angle;
            }
            // Reliable repairs carry the latest pose and complete visual start/stop state.
            if (repair || moved || changed && IsTransientVisual(p))
            {
                p.Kind = repair ? WorldAuxKind.Spawn : WorldAuxKind.Frame;
                p.Sequence++;
                Send(p);
                if (repair) entity.Repair = Time.unscaledTime + 1f;
            }
        }
        BossCueSync.Tick();
        SilkMotherIntro.Tick();
        BossOutcomeSync.TickPhantom();
        BossOutcomeSync.RetryLocalCorpses();
        PublishOutcomes();
        ApplyReceivedOutcomes(data);
        ApplyGrants(manager, data);
        ApplyNativeCollects();
    }
    internal void Receive(WorldAuxPacket packet)
    {
        if (!packet.Valid || packet.Visit != room.CurrentVisit) return;
        if (BayEnvironmentSync.IsCue(packet))
        {
            if (WorldCombat.AuxiliaryEpochValid(packet)) BayEnvironmentSync.Apply(packet);
            return;
        }
        if (packet.Kind == WorldAuxKind.SceneCue)
        {
            if (packet.Outcome is BossCueSync.CueMusic or BossCueSync.CueSnapshot or BossCueSync.CueAtmos)
            {
                ReceiveAudioCue(packet);
                return;
            }
            if (packet.Scene == SceneManager.GetActiveScene().name && WorldCombat.AuxiliaryEpochValid(packet))
            {
                if (packet.Outcome == SpineFloaterVolley.Cue) WorldCombat.ReceiveSpineVolley(packet);
                else BossCueSync.Replay(packet);
            }
            return;
        }
        if (packet.Kind == WorldAuxKind.JournalAward)
        {
            if (packet.Scene == SceneManager.GetActiveScene().name && WorldCombat.AuxiliaryEpochValid(packet))
                BossOutcomeSync.Apply(packet);
            return;
        }
        if (packet.Kind == WorldAuxKind.StageState)
        {
            if (packet.Scene == SceneManager.GetActiveScene().name && WorldCombat.AuxiliaryEpochValid(packet))
                BossStageSync.Apply(packet);
            return;
        }
        if (packet.Kind == WorldAuxKind.Outcome)
        {
            if (packet.Scene != SceneManager.GetActiveScene().name || !WorldCombat.AuxiliaryEpochValid(packet) ||
                NativeOutcomeCatalog.ById(packet.Outcome) is not { } outcome || outcome.Scene != packet.Scene) return;
            pendingOutcomes.Remove(packet.Outcome); outcomeRetry.Remove(packet.Id);
            if (!appliedOutcomes.Contains(packet.Id)) receivedOutcomes[packet.Id] = packet;
            return;
        }
        if (packet.Kind == WorldAuxKind.Grant)
        {
            order.CommitGrant(packet.Id);
            packet.ClearVisual();
            grants[packet.Id] = packet;
            if (entities.TryGetValue(packet.Id, out var collected))
            {
                collected.Packet.ClearVisual();
                if (packet.Item.Length != 0)
                {
                    collected.Collected = true;
                    if (!collected.NativeCollect && collected.Object != null) collected.Object.SetActive(false);
                }
            }
            return;
        }
        if (packet.Scene != SceneManager.GetActiveScene().name || !WorldCombat.AuxiliaryEpochValid(packet)) return;
        if (!order.Accept(packet.Id, packet.Epoch, packet.Sequence, packet.Kind == WorldAuxKind.Retire)) return;
        if (packet.Kind == WorldAuxKind.Retire) packet.ClearVisual();
        bool positionOnly = false;
        if (entities.TryGetValue(packet.Id, out var entity))
        {
            if (!entity.Replica || entity.Collected) return;
            // A motion frame may repeat the last compressed snapshot verbatim. Keep
            // local particle/animation clocks advancing until a change or reliable repair.
            var prior = entity.Packet;
            positionOnly = packet.Kind == WorldAuxKind.Frame && !entity.NativeCollect &&
                IsTransientVisual(packet) && IsTransientVisual(prior) && entity.Object != null && entity.Object.activeInHierarchy &&
                prior.Epoch == packet.Epoch && prior.Source == packet.Source && prior.SourceLife == packet.SourceLife &&
                prior.Scope == packet.Scope && prior.Attempt == packet.Attempt && prior.Prefab == packet.Prefab &&
                prior.Angle == packet.Angle && prior.ScaleX == packet.ScaleX && prior.ScaleY == packet.ScaleY &&
                packet.SameVisual(prior);
            entity.Packet = packet;
        }
        else
        {
            if (entities.Count >= 256 || packet.Kind != WorldAuxKind.Spawn) return;
            if (packet.Item.Length == 0 && packet.Persistence.Length != 0 && packet.Prefab.StartsWith("path:", StringComparison.Ordinal))
            {
                var target = TransformPath.FindInScene(SceneManager.GetActiveScene(), packet.Prefab.AsSpan(5));
                if (target == null) return;
                entity = new Entity(packet, target.gameObject, true) { NativeCollect = true };
                if (target.parent != null)
                {
                    // The authoritative death detached this authored collectable.
                    // Mirror only the hierarchy/presentation on peers; never replay
                    // the carrier death, its drop FSM, or damage logic.
                    NativeChildOwnership.BeforeParentChange(target);
                    target.SetParent(null, true);
                }
                objects[target.gameObject] = entity;
                entities.Add(packet.Id, entity);
            }
            else
                entities.Add(packet.Id, entity = new Entity(packet, null, true));
        }
        if (packet.Kind == WorldAuxKind.Retire)
        {
            entity.Collected = true;
            if (entity.Object != null) entity.Object.SetActive(false);
            if (IsTransientVisual(packet))
            {
                if (entity.Object != null) Object.Destroy(entity.Object);
                entities.Remove(packet.Id); // WorldAuxOrder retains the terminal ID.
            }
            return;
        }
        if (entity.Object == null) CreateReplica(entity);
        else if (positionOnly)
        {
            using var motion = CombatTiming.MeasureWindow("WorldAux.PositionOnly");
            entity.Object.transform.position = new Vector3(packet.X, packet.Y, packet.Z);
        }
        else
        {
            // Reliable Spawn also repairs an existing replica.
            using var update = CombatTiming.MeasureWindow(packet.Kind == WorldAuxKind.Spawn ?
                "WorldAux.ApplyExistingSpawn" : "WorldAux.ApplyUpdate");
            ApplyVisual(entity);
        }
    }

    private void ReceiveAudioCue(WorldAuxPacket packet)
    {
        if (packet.Scene == SceneManager.GetActiveScene().name && WorldCombat.AuxiliaryEpochValid(packet) && BossCueSync.Replay(packet))
        {
            if (pendingAudioCues.TryGetValue(packet.Outcome, out var pending) && pending.Sequence <= packet.Sequence)
                pendingAudioCues.Remove(packet.Outcome);
            return;
        }
        if (pendingAudioCues.TryGetValue(packet.Outcome, out var prior) && prior.Sequence > packet.Sequence) return;
        pendingAudioCues[packet.Outcome] = packet.Copy();
        if (TestRuntime.IsRoomTest)
            log($"[audio-state] deferred subtype={packet.Outcome} cue={packet.Prefab} scene={packet.Scene} active={SceneManager.GetActiveScene().name} visit={packet.Visit}");
    }

    private void ReplayPendingAudioCues()
    {
        string activeScene = SceneManager.GetActiveScene().name;
        foreach (var pair in pendingAudioCues.ToArray())
        {
            var packet = pair.Value;
            if (packet.Session != room.SessionId || packet.Visit != room.CurrentVisit)
            {
                pendingAudioCues.Remove(pair.Key);
                continue;
            }
            if (packet.Scene != activeScene || !WorldCombat.AuxiliaryEpochValid(packet) || !BossCueSync.Replay(packet)) continue;
            pendingAudioCues.Remove(pair.Key);
        }
    }

    private GameObject? FindAuthoredVisual(WorldAuxPacket packet)
    {
        // Resolve only an asset explicitly referenced by the current local source.
        // Never run its actions, instantiate scene objects or choose between namesakes.
        var owner = WorldCombat.ResolveCueActor(packet);
        if (owner == null) return null;
        var key = (owner, packet.Prefab);
        if (authoredVisuals.TryGetValue(key, out var cached) && cached != null) return cached;
        GameObject? match = null;
        foreach (var machine in owner.GetComponents<PlayMakerFSM>())
        foreach (var state in machine.FsmStates)
        foreach (var action in state.Actions)
        {
            var prefab = action switch
            {
                SpawnObjectFromGlobalPool spawn => spawn.gameObject?.Value,
                FlingObjectsFromGlobalPoolTime timed => timed.gameObject?.Value,
                FlingObjectsFromGlobalPool fling => fling.gameObject?.Value,
                CreateObject create => create.gameObject?.Value,
                _ => null
            };
            if (prefab == null || prefab.scene.IsValid() || prefab.name != packet.Prefab) continue;
            if (match != null && match != prefab) return null;
            match = prefab;
        }
        if (match != null && authoredVisuals.Count < 64) authoredVisuals[key] = match;
        return match;
    }

    private GameObject? FindUnambiguousPrefab(WorldAuxPacket packet)
    {
        string name = packet.Prefab;
        long started = CombatTiming.IsWindowOpen ? Stopwatch.GetTimestamp() : 0;
        // Preserve the miss breakdown in the window even after the event ring wraps.
        GameObject? Miss(string reason)
        {
            if (started != 0) CombatTiming.RecordCosmeticItem(reason, Stopwatch.GetTimestamp() - started);
            return null;
        }

        if (prefabIndex.TryGetValue(name, out var entry))
        {
            if (entry.Ambiguous) return Miss("WorldAux.Prefab.Ambiguous");
            if (entry.Prefab != null) return entry.Prefab;
        }
        // The cooldown covers the entire index, including absent and unloaded prefabs.
        // Keep only names actually seen in Resources, never a negative entry per request.
        if (prefabIndexBuilt && Time.unscaledTime < nextPrefabScan) return Miss("WorldAux.Prefab.Cooldown");
        if (IsTransientVisual(packet) && FindAuthoredVisual(packet) is { } authored)
        {
            if (started != 0) CombatTiming.RecordCosmeticItem("WorldAux.Prefab.Authored", Stopwatch.GetTimestamp() - started);
            return authored;
        }
        using var scan = CombatTiming.MeasureWindow(prefabIndexBuilt ? "WorldAux.Prefab.Rescan" : "WorldAux.Prefab.FirstScan");
        prefabIndexBuilt = true;
        nextPrefabScan = Time.unscaledTime + 5f;
        prefabIndex.Clear();
        foreach (var candidate in Resources.FindObjectsOfTypeAll<GameObject>())
        {
            if (candidate == null || candidate.scene.IsValid()) continue;
            string key = candidate.name;
            if (!prefabIndex.TryGetValue(key, out var existing))
                prefabIndex[key] = (candidate, false);
            else if (!existing.Ambiguous && existing.Prefab != candidate)
                prefabIndex[key] = (null, true);
        }
        if (!prefabIndex.TryGetValue(name, out entry)) return Miss("WorldAux.Prefab.Absent");
        return entry.Ambiguous ? Miss("WorldAux.Prefab.Ambiguous") : entry.Prefab;
    }

    private GameObject? GetOrBuildVisualTemplate(string prefabKey, GameObject sourcePrefab)
    {
        if (visualTemplates.TryGetValue(sourcePrefab, out var cached) && cached != null) return cached;
        using var build = CombatTiming.MeasureWindow("WorldAux.Template.Build");
        if (templateHolder == null)
        {
            templateHolder = new GameObject("SilkConnect visual templates") { hideFlags = HideFlags.HideAndDontSave };
            templateHolder.SetActive(false);
        }
        var template = Object.Instantiate(sourcePrefab, templateHolder.transform);
        template.SetActive(false);
        // DestroyImmediate can run callbacks. A nested build must get its own snapshot.
        var components = templateComponents ?? new List<Component>(16);
        templateComponents = null;
        try
        {
            template.GetComponentsInChildren(true, components);
            foreach (var component in components)
            {
                if (component == null || component is Transform || component is Renderer || component is MeshFilter ||
                    component is ParticleSystem || component is tk2dBaseSprite) continue;
                // Animator events, physics, damage, PlayMaker and every gameplay
                // behaviour are stripped once on the cached template while inactive.
                if (component is Animator animator) { animator.fireEvents = false; animator.applyRootMotion = false; continue; }
                Object.DestroyImmediate(component);
            }
        }
        finally
        {
            components.Clear();
            templateComponents = components;
        }
        template.name = prefabKey + " [template]";
        visualTemplates[sourcePrefab] = template;
        return template;
    }

    private void ClearVisualTemplates()
    {
        authoredVisuals.Clear();
        visualTemplates.Clear();
        templateComponents = null;
        if (templateHolder != null) { Object.Destroy(templateHolder); templateHolder = null; }
    }

    private void CreateReplica(Entity entity)
    {
        var p = entity.Packet;
        GameObject? sourcePrefab;
        bool path = p.Prefab.StartsWith("path:", StringComparison.Ordinal);
        using (CombatTiming.MeasureWindow(path ? "WorldAux.ResolvePath" : "WorldAux.ResolvePrefab"))
        {
            if (path)
            {
                var authored = TransformPath.FindInScene(SceneManager.GetActiveScene(), p.Prefab.AsSpan(5));
                if (authored == null) return;
                sourcePrefab = authored.gameObject;
            }
            else sourcePrefab = FindUnambiguousPrefab(p);
        }
        if (sourcePrefab == null) return;
        bool previousRestoring = restoring;
        restoring = true;
        try
        {
            var template = GetOrBuildVisualTemplate(p.Prefab, sourcePrefab);
            if (template == null) return;
            using (CombatTiming.MeasureWindow("WorldAux.Instantiate"))
            {
                var copy = Object.Instantiate(template);
                copy.SetActive(false);
                copy.name = p.Prefab + " [visual]";
                entity.Object = copy;
            }
            using (CombatTiming.MeasureWindow("WorldAux.ApplyFirst")) ApplyVisual(entity);
        }
        finally { restoring = previousRestoring; }
    }
    private static void ApplyVisual(Entity entity)
    {
        var obj = entity.Object; if (obj == null) return;
        var p = entity.Packet;
        obj.transform.position = new Vector3(p.X, p.Y, p.Z); obj.transform.rotation = Quaternion.Euler(0, 0, p.Angle);
        obj.transform.localScale = new Vector3(p.ScaleX, p.ScaleY, 1);
        // ReplicaPresentation's actor contact state is deliberately absent here.
        obj.SetActive(true);
        if (!p.HasVisual) return;
        string visual = p.Visual;
        if (visual.Length != 0) ReplicaPresentation.For(obj.transform).Apply(visual, snapshot: true);
    }
private void PublishOutcomes()
    {
        if (pendingOutcomes.Count != 0 && !outcomeRetry.ContainsKey("diagnostic:tick"))
        {
            outcomeRetry["diagnostic:tick"] = Time.unscaledTime + 3600f;
            log($"[world-outcome] tick pending={pendingOutcomes.Count} visit={room.CurrentVisit} scene={SceneManager.GetActiveScene().name} connected={room.IsConnected}");
        }
        foreach (var pair in pendingOutcomes.ToArray())
        {
            var packet = pair.Value.Copy();
            var outcome = Array.Find(NativeOutcomeCatalog.Definitions, item => item.Id == pair.Key);
            if (outcome == null) { pendingOutcomes.Remove(pair.Key); continue; }
            packet.Kind = WorldAuxKind.Outcome; packet.Outcome = outcome.Id; packet.Prefab = "outcome:" + outcome.Id; packet.Sequence = 1;
            packet.Id = StableOutcomeId(packet, outcome.Id);
            if (!outcomeRetry.TryGetValue(packet.Id, out var retryAt) || Time.unscaledTime >= retryAt)
            {
                outcomeRetry[packet.Id] = Time.unscaledTime + .75f;
                log($"[world-outcome] publish id={packet.Id} epoch={packet.Epoch} source={packet.Source} sourceLife={packet.SourceLife} scene={packet.Scene} path={packet.SourcePath}");
                Send(packet);
            }
        }
    }
    private void ApplyReceivedOutcomes(SceneData data)
    {
        foreach (var pair in receivedOutcomes.ToArray())
        {
            if (appliedOutcomes.Contains(pair.Key)) { receivedOutcomes.Remove(pair.Key); continue; }
            var packet = pair.Value;
            var outcome = NativeOutcomeCatalog.ById(packet.Outcome);
            if (outcome == null || SceneManager.GetActiveScene().name != outcome.Scene ||
                outcome.Id == NativeOutcomeCatalog.BellBeast && BossOutcomeSync.BellEndingInProgress) continue;
            if (PlayerData.instance != null && PlayerData.instance.GetBool(outcome.CompletionFlag))
            { appliedOutcomes.Add(pair.Key); receivedOutcomes.Remove(pair.Key); continue; }
            var targetScene = SceneManager.GetSceneByName(outcome.TargetScene);
            if (!targetScene.IsValid() || !targetScene.isLoaded) continue;
            var target = TransformPath.FindInScene(targetScene, outcome.TargetPath.AsSpan());
            var machine = target == null ? null : target.GetComponents<PlayMakerFSM>().SingleOrDefault(item => item.FsmName == outcome.TargetFsm);
            if (machine == null || machine.ActiveStateName == "Init") continue;
            if (machine.ActiveStateName == "Idle") machine.SendEvent(outcome.TargetEvent);
            appliedOutcomes.Add(pair.Key); receivedOutcomes.Remove(pair.Key);
            log($"[world-outcome] resumed id={pair.Key} scene={outcome.Scene} fsm={outcome.TargetFsm} event={outcome.TargetEvent}");
        }
    }
    private static string StableOutcomeId(WorldAuxPacket packet, byte outcome)
    {
        string identity = string.Join("|", packet.Session, packet.Visit, outcome, packet.Source, packet.SourceLife, packet.Scene);
        using var hash = System.Security.Cryptography.SHA256.Create();
        byte[] digest = hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(identity));
        var id = new byte[16]; Array.Copy(digest, id, id.Length); return new Guid(id).ToString("N");
    }
    private void ApplyGrants(GameManager manager, SceneData data)
    {
        if (saving || grants.Count == 0 || manager.IsInSceneTransition || HeroController.instance is not { isHeroInPosition: true } ||
            SaveTask.GetValue(null) != null || !CheatManager.AllowSaving || DemoHelper.IsDemoMode || manager.gameConfig.disableSaveGame ||
            Platform.Current == null || !Platform.Current.IsSaveStoreMounted) return;
        var committed = new List<WorldAuxPacket>();
        foreach (var fact in grants.Values)
        {
            string receipt = "WorldDrop/" + fact.Id;
            if (data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, receipt)) { committed.Add(fact); continue; }
            if (fact.Item == "Beastfly Remains" && !BeastflyHunt.HasWish(PlayerData.instance)) continue;
            var item = CollectableItemManager.GetItemByName(fact.Item);
            if (!Classified(item)) continue;
            // TryGet invokes only the save owner's classified native item API,
            // never the remote pickup's events, quest settlement or enemy death.
            if (!item.CanGetMore() || !item.TryGet(true, true)) continue;
            if (fact.PersistentDrop)
                data.PersistentBools.SetValue(new PersistentItemData<bool> { SceneName = fact.Scene, ID = fact.Persistence,
                    IsSemiPersistent = fact.SemiPersistent, Value = true });
            data.PersistentBools.SetValue(new PersistentItemData<bool> { SceneName = ProgressCatalog.ReceiptScene, ID = receipt, Value = true });
            committed.Add(fact);
            log($"[world-drop] applied id={fact.Id} item={fact.Item} slot={slot} amount={item.CollectedAmount}");
        }
        if (committed.Count == 0) return;
        saving = true; var expectedSlot = slot;
        manager.SaveGame(success =>
        {
            saving = false;
            if (!success || !ReferenceEquals(save, data) || slot != expectedSlot) return;
            foreach (var fact in committed)
            {
                grants.Remove(fact.Id);
                var receipt = fact.Copy(); receipt.Kind = WorldAuxKind.Receipt; receipt.Visit = room.CurrentVisit; Send(receipt);
            }
        });
    }
private void ApplyNativeCollects()
    {
        if (saving || grants.Count == 0 || GameManager.instance == null || PlayerData.instance == null ||
            GameManager.instance.IsInSceneTransition || HeroController.instance is not { isHeroInPosition: true } ||
            SaveTask.GetValue(null) != null || !CheatManager.AllowSaving || DemoHelper.IsDemoMode ||
            GameManager.instance.gameConfig.disableSaveGame || Platform.Current == null || !Platform.Current.IsSaveStoreMounted) return;
        foreach (var fact in grants.Values.ToArray())
        {
            if (fact.Item.Length != 0 || fact.Persistence.Length == 0 || !StringComparer.Ordinal.Equals(SceneManager.GetActiveScene().name, fact.Scene)) continue;
            string receiptKey = "WorldDrop/" + fact.Id;
            if (SceneData.instance.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, receiptKey))
            { grants.Remove(fact.Id); continue; }
            if (!PlayerData.instance.GetBool(fact.Persistence))
            {
                GameObject? target = entities.TryGetValue(fact.Id, out var tracked) && tracked.NativeCollect ? tracked.Object : null;
                if (target == null && fact.Prefab.StartsWith("path:", StringComparison.Ordinal))
                    target = TransformPath.FindInScene(SceneManager.GetActiveScene(), fact.Prefab.AsSpan(5))?.gameObject;
                var machine = target == null ? null : target.GetComponents<PlayMakerFSM>().SingleOrDefault(candidate =>
                    candidate.FsmVariables.FindFsmString("PD Bool")?.Value == fact.Persistence);
                if (machine == null || !machine.FsmStates.Any(state => state.Transitions.Any(t => t.EventName == "COLLECT"))) continue;
                restoring = true;
                try { machine.SendEvent("COLLECT"); }
                finally { restoring = false; }
                if (!PlayerData.instance.GetBool(fact.Persistence)) continue;
                if (entities.TryGetValue(fact.Id, out var collected))
                { collected.Collected = true; if (collected.Object != null) collected.Object.SetActive(false); }
            }
            SceneData.instance.PersistentBools.SetValue(new PersistentItemData<bool>
                { SceneName = ProgressCatalog.ReceiptScene, ID = receiptKey, Value = true });
            saving = true; var expectedSlot = slot; var expectedSave = save;
            GameManager.instance.SaveGame(success =>
            {
                saving = false;
                if (!success || !ReferenceEquals(save, expectedSave) || slot != expectedSlot) return;
                grants.Remove(fact.Id);
                var receipt = fact.Copy(); receipt.Kind = WorldAuxKind.Receipt; receipt.Visit = room.CurrentVisit; Send(receipt);
                appliedNativeCollects.Add(fact.Id);
                log($"[world-drop] applied-native id={fact.Id} marker={fact.Persistence} slot={slot}");
            });
            return;
        }
    }
    internal void Reset() => Clear();
    private static string StableId(WorldAuxPacket packet, uint sequence)
    {
        string identity = string.Join("|", packet.Session, packet.Visit, packet.Epoch, packet.Scope, packet.Attempt,
            packet.Source, packet.SourceLife, sequence, packet.Scene, packet.Persistence, packet.Item, packet.Prefab);
        using var hash = System.Security.Cryptography.SHA256.Create();
        byte[] digest = hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(identity));
        var id = new byte[16]; Array.Copy(digest, id, id.Length); return new Guid(id).ToString("N");
    }
    private void Clear()
    {
        foreach (var entity in entities.Values) if (entity.Replica && !entity.NativeCollect && entity.Object != null) Object.Destroy(entity.Object);
        ClearVisualTemplates();
        BossCueSync.Reset();
        BossCueSync.ClearPendingAudioStates();
        BossOutcomeSync.Reset();
        BossStageSync.Reset();
        entities.Clear(); objects.Clear(); pickups.Clear(); pickupSources.Clear();
        persistentSources.Clear(); grants.Clear(); pendingOutcomes.Clear();
        pendingAudioCues.Clear();
        bellDeathSource = null;
        receivedOutcomes.Clear(); outcomeRetry.Clear(); appliedOutcomes.Clear(); appliedNativeCollects.Clear(); order.Clear(); sourceSequences.Clear();
        prefabIndex.Clear(); prefabIndexBuilt = false; nextPrefabScan = 0; nativeCollectablesDirty = true;
        save = null; slot = visit = 0; session = "";
    }
}
#endif
