#if WITH_SSMP
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SilkConnect.Room;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

// One runtime per checked native controller. The room owns the wave timeline.
internal sealed class BattleEncounter
{
    private static EncounterRuntime? active;
    private static BattleEncounter? attackOwner;
    private static readonly AccessTools.FieldRef<StartRoarEmitter, bool> RoarStarted =
        AccessTools.FieldRefAccess<StartRoarEmitter, bool>("didRoar");
    private static readonly FieldInfo Completed = AccessTools.Field(typeof(BattleScene), "completed");
    private static readonly FieldInfo RemainingEnemies = AccessTools.Field(typeof(BattleWave), "remainingEnemyToEnd");
    private static readonly FieldInfo Waves = AccessTools.Field(typeof(BattleScene), "waves");
    private static readonly FieldInfo CompletionFlag = AccessTools.Field(typeof(BattleScene), "setPDBoolOnEnd");
    private static readonly FieldInfo Wake = AccessTools.Field(typeof(BattleScene), "activeBeforeBattle");
    private static readonly FieldInfo Gates = AccessTools.Field(typeof(BattleScene), "gates");
    private static readonly FieldInfo Started = AccessTools.Field(typeof(BattleScene), "started");
    private static readonly FieldInfo CurrentWave = AccessTools.Field(typeof(BattleScene), "currentWave");
    private static readonly FieldInfo CurrentEnemies = AccessTools.Field(typeof(BattleScene), "currentEnemies");
    private static readonly FieldInfo EnemiesToNext = AccessTools.Field(typeof(BattleScene), "enemiesToNext");
    private static readonly FieldInfo ActivateOnStart = AccessTools.Field(typeof(BattleWave), "activateEnemiesOnStart");
    private static readonly MethodInfo StartWave = AccessTools.Method(typeof(BattleScene), "StartWave");
    private static readonly FieldInfo LastDecrementFrame = AccessTools.Field(typeof(BattleScene), "lastDecrementFrame");
    private static readonly FieldInfo NoEndSlomo = AccessTools.Field(typeof(BattleScene), "noEndSlomo");
    private static readonly MethodInfo EndFromSnapshot = AccessTools.Method(typeof(BattleScene), "EndBattle");
    private static readonly Func<BattleScene, IEnumerator> CheckCompletion = AccessTools.MethodDelegate<Func<BattleScene, IEnumerator>>(
        AccessTools.Method(typeof(BattleScene), "CheckCompletion"));
    private static readonly FieldInfo ActiveAfterBattle = AccessTools.Field(typeof(BattleScene), "activeAfterBattle");
    private static readonly FieldInfo InactiveAfterBattle = AccessTools.Field(typeof(BattleScene), "inactiveAfterBattle");
    private static readonly Action<HealthManager, bool> SetJournalAward = AccessTools.MethodDelegate<Action<HealthManager, bool>>(
        AccessTools.PropertySetter(typeof(HealthManager), nameof(HealthManager.WillAwardJournalKill)));

    private readonly RoomClient room;
    private readonly EncounterRuntime runtime;
    private readonly NativeHitSettlement settlement;
    private readonly Action<string> log;
    internal EncounterDefinition Definition { get; private set; }
    private readonly CombatPacket?[] poses, visuals;
    private readonly Dictionary<(ulong, int), AttackSequenceWindow> hits = new();
    private readonly Dictionary<Fsm, int> enemyMachines = new();
    private readonly Dictionary<HealthManager, int> enemyIds = new();
    private readonly HashSet<Fsm> gateMachines = new();
    private Collider2D? roofExit;
    private Collider2D[] gateColliders = Array.Empty<Collider2D>();
    private readonly HashSet<GameObject> borrowedAttacks = new();
    private readonly Enemy[] enemies;
    private readonly bool[] nativeEntryActors;
    private readonly int[] sampledHp;
    private List<BattleWave>? waves;
    private BattleScene? battle, awaitingActivation;
    private Collider2D? wakeTrigger, childStartTrigger;
    private bool hasOwnTriggerCollider, townCaptainDefeated;
    private PlayMakerFSM? entryAlertMachine, controllerWakeMachine, kelpInspectMachine;
    private PlayMakerNPC? kelpInspectPrompt;
    private AlertRange? controllerEntryRange;
    private AlertRange[] entryAlertRanges = Array.Empty<AlertRange>();
    private Vector2[] entryAnchors = Array.Empty<Vector2>();
    private bool entryAlertSeen;
    private Coroutine? waveRoutine;
    private EncounterSnapshot? state;
    private EncounterSnapshot? published, appliedSnapshot;
    private CombatPacket? futureSnapshot;
    private ulong epoch;
    private int visit;
    private byte appliedWave, runningQueue;
    private uint poseSequence, attackSequence;
    private uint? poseAudienceRevision;
    private float nextPose, nextRequest, nextPromotionDiagnostic;
    private float promotionStartedAt = -1f;
    private int visualCursor, receivedVisualCursor;
    private bool preferCheckpoint = true;
    private bool hasBaseline, entryRequested, admitted, dead, authority, pendingOwner, sentReady;
    internal bool BindingChecked { get; private set; }
    private bool nativeStarted, nativeEnding, nativeEndFinished, allowNativeStart, allowNativeWave, applying, forwarding;
    private bool checkedCompletionObjects, finishedCarmelitaChallenge;
    private GameObject? hitSource;
    private GameObject? probeBell;

    private sealed class Enemy
    {
        internal readonly HealthManager Health;
        internal readonly Rigidbody2D? Body;
        internal bool Frozen;
        internal bool WasAlive = true;
        internal uint AppliedPose, AppliedVisual;
        internal uint? VisualAudience;
        internal float NextVisualSample;
        internal string NativeState = "", CapturedNativeState = "", RestoreError = "";
        internal uint Checkpoint;
        internal Vector2 ResumeVelocity;
        internal bool RestoredNative;
        internal float NextNativeSample, NextNativeRestore, NextSuspend;
        internal Enemy(HealthManager health)
        {
            Health = health;
            Body = health.GetComponent<Rigidbody2D>();
        }
    }

    internal BattleEncounter(EncounterDefinition definition, RoomClient room, Action<string> log, NativeHitSettlement settlement, EncounterRuntime runtime)
    {
        this.settlement = settlement;
        this.runtime = runtime;
        Definition = definition;
        this.room = room;
        this.log = log;
        poses = new CombatPacket?[definition.EnemyCount];
        visuals = new CombatPacket?[definition.EnemyCount];
        enemies = new Enemy[definition.EnemyCount];
        nativeEntryActors = new bool[definition.EnemyCount];
        sampledHp = new int[definition.EnemyCount];
    }

    internal static void Install(Harmony harmony, EncounterRuntime owner)
    {
        Patch(harmony, typeof(BattleScene), "StartBattle", nameof(BeforeStart));
        Patch(harmony, typeof(BattleScene), "OnTriggerEnter2D", nameof(BeforeNativeEntry));
        Patch(harmony, typeof(BattleScene), "WaveEnd", nameof(BeforeWaveEnd));
        Patch(harmony, typeof(BattleScene), "DecrementEnemy", nameof(BeforeEnemyCount));
        Patch(harmony, typeof(BattleScene), "DecrementBigEnemy", nameof(BeforeEnemyCount));
        Patch(harmony, typeof(BattleScene), "StartWave", nameof(BeforeWaveRoutine));
        Patch(harmony, typeof(BattleWave), "WaveStarted", nameof(BeforeWaveStarted), nameof(AfterWaveStarted));
        Patch(harmony, typeof(Fsm), "Event", nameof(BeforeFsmEvent), arguments: new[] { typeof(FsmEvent) });
        Patch(harmony, typeof(Fsm), "EnterState", nameof(EnteringEnemyState), arguments: new[] { typeof(FsmState) });
        Patch(harmony, typeof(ObjectPool), nameof(ObjectPool.Spawn), null, nameof(AfterSpawn),
            new[] { typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion), typeof(bool) });
        Patch(harmony, typeof(ObjectPool), "RemoveSpawnedObject", nameof(BeforeRecycle), arguments: new[] { typeof(GameObject) });
        var dispatch = new HarmonyMethod(typeof(BattleEncounter), nameof(BeginAttackDispatch));
        var endDispatch = new HarmonyMethod(typeof(BattleEncounter), nameof(EndAttackDispatch));
        foreach (string method in new[] { "Update", "FixedUpdate", "LateUpdate", "Event", "ProcessEvent", "SetState" })
        {
            var arguments = method switch
            {
                "Event" => new[] { typeof(FsmEvent) },
                "ProcessEvent" => new[] { typeof(FsmEvent), typeof(FsmEventData) },
                "SetState" => new[] { typeof(string) },
                _ => Type.EmptyTypes
            };
            harmony.Patch(AccessTools.Method(typeof(Fsm), method, arguments), prefix: dispatch, finalizer: endDispatch);
        }
        active = owner;
    }

    private static void Patch(Harmony harmony, Type type, string native, string? prefix, string? postfix = null, Type[]? arguments = null) =>
        harmony.Patch(AccessTools.Method(type, native, arguments),
            prefix == null ? null : new HarmonyMethod(typeof(BattleEncounter), prefix),
            postfix == null ? null : new HarmonyMethod(typeof(BattleEncounter), postfix));

    // DeactivateIfPlayerdataFalse checks Cling Grip on Start, but cannot wake its own
    // disabled object when a room grant arrives later. Leave entry and the waves native.
    internal static void OnSharedClingGrip(PlayerData player, SceneData data)
    {
        var scene = SceneManager.GetActiveScene();
        if (scene.name != "Bone_18" || player.blackThreadWorld || !player.hasWalljump ||
            data.PersistentBools.GetValueOrDefault("Bone_18", "Battle Scene")) return;
        var definition = EncounterCatalog.ForVisit(scene.name).FirstOrDefault(d => d.Id == 111);
        if (definition == null || TransformPath.FindInScene(scene, definition.ControllerPath) is not { } root ||
            root.gameObject.activeSelf || root.parent?.gameObject.activeInHierarchy != true ||
            root.GetComponent<DeactivateIfPlayerdataFalse>() == null || root.GetComponent<BattleScene>() is not { } controller ||
            (bool)Started.GetValue(controller) || (bool)Completed.GetValue(controller)) return;
        root.gameObject.SetActive(true);
    }

    internal void Sample(int currentVisit, IReadOnlyList<BattleScene> controllers)
    {
        if (BindingChecked) return;
        visit = currentVisit;
        awaitingActivation = null;
        var matches = controllers.Where(MatchesNativeController).Take(2).ToArray();
        if (matches.Length == 1)
        {
            if (matches[0].isActiveAndEnabled) Bind(matches[0]);
            else awaitingActivation = matches[0];
        }
    }

    internal bool MatchesNativeController(BattleScene controller) => controller.gameObject.scene.name == Definition.SimulationScene &&
        (CompletionFlag.GetValue(controller) as string ?? "") == Definition.CompletionFlag &&
        TransformPath.PathOf(controller.transform) == Definition.ControllerPath;

    private bool IsComplete => battle != null && EncounterEntryRules.IsNativeSettlementComplete(
        true, (bool)Completed.GetValue(battle), nativeEnding || Definition.RequiresNativeEnd, nativeEndFinished,
        Definition.CompletionFlag.Length != 0,
        Definition.CompletionFlag.Length != 0 && PlayerData.instance.GetBool(Definition.CompletionFlag),
        (Definition.RequiresNativeEnd || GatesSettled()));

    private bool GatesSettled()
    {
        bool roofOpen = roofExit != null && !roofExit.enabled;
        if (Definition.HasRoofExit && !roofOpen) return false;
        foreach (var gate in gateColliders)
        {
            if (gate == null || !gate.isActiveAndEnabled) continue;
            if (Definition.Scene != "Memory_Coral_Tower") return false;
            // Both the door and its child Wall Collider remain solid on the entry
            // side. Keep them in gateColliders for admission and arena bounds.
            var control = gate.GetComponentInParent<PlayMakerFSM>();
            if (control == null || !gateMachines.Contains(control.Fsm) || !Definition.IsSealedEntrance(control.FsmName,
                control.FsmVariables.FindFsmBool("Stay Closed")?.Value == true, control.ActiveStateName, roofOpen)) return false;
        }
        return true;
    }

    private string? lastBindFailure;
    private bool RejectBinding(string reason)
    {
        if (lastBindFailure != reason)
            log($"[encounter] bind.rejected scene={Definition.Scene} visit={visit} id={Definition.Id} reason={reason}");
        lastBindFailure = reason;
        return false;
    }

    // Only borrow a live wave set after our own native trigger. The local BattleScene
    // keeps its gates, NPCs, camera, end events and PersistentBoolItem. In particular
    // never enable the other world's Shakra or its quest logic in Ant_04_mid.
    internal bool TryJoinWorldFight(BattleEncounter local)
    {
        if (!local.entryRequested || local.admitted || local.dead || local.nativeStarted || local.state != null ||
            !local.hasBaseline || local.visit != visit || GameManager.instance.IsInSceneTransition ||
            !hasBaseline || state?.Phase is not (EncounterPhase.Opening or EncounterPhase.Fighting) ||
            battle != null || awaitingActivation == null || awaitingActivation.gameObject.activeInHierarchy ||
            local.battle == null || !local.battle.isActiveAndEnabled || local.waves == null ||
            (bool)Started.GetValue(local.battle) || (bool)Completed.GetValue(local.battle) ||
            !IsLocalHeroReady() || Waves.GetValue(awaitingActivation) is not List<BattleWave> incoming ||
            incoming.Count != Definition.WaveCount || Definition.WavesUnder(local.Definition) is not { } joined) return false;

        var source = awaitingActivation;
        var target = local.battle;
        var outgoing = local.waves;
        if (outgoing.Any(w => w == null || w.transform.parent != target.transform) ||
            incoming.Any(w => w == null || w.transform.parent != source.transform || !w.gameObject.activeSelf)) return false;

        // The dormant wave objects are authored in the same scene, at the same world coordinates.
        // Move only the direct BattleWave children. Keep indexed paths unique while binding.
        var original = Definition;
        try
        {
            foreach (var wave in outgoing) wave.transform.SetParent(source.transform, true);
            foreach (var wave in incoming) wave.transform.SetParent(target.transform, true);
            Waves.SetValue(target, incoming);
            Definition = joined;
            if (!Bind(target)) return false;
            // The forum invitation belongs to the local world, not the borrowed enemies.
            // Keep it in the normal world at wave two so native BATTLE START runs its own visit
            // checks and finds the local Shakra via the wave's parent. Never force her in.
            if (Definition.Scene == "Ant_04_mid" && outgoing.Count > 1 && incoming.Count > 1)
            {
                var normal = local.Definition.Id == 102 ? outgoing : incoming;
                var other = local.Definition.Id == 102 ? incoming : outgoing;
                var invitation = normal[1].transform.Find("Call Ally");
                if (invitation != null) invitation.SetParent(other[1].transform, true);
            }
            foreach (var wave in incoming) wave.Init(target);
            runtime.ForgetWorldBranch(local.enemyIds.Keys, local.enemyMachines.Keys);
            awaitingActivation = null;
            entryRequested = true;
            nextRequest = 0;
            log($"[encounter] branch.join scene={Definition.Scene} visit={visit} local={local.Definition.Id} encounter={Definition.Id}");
            return true;
        }
        finally
        {
            if (!BindingChecked)
            {
                Definition = original;
                Waves.SetValue(target, outgoing);
                foreach (var wave in incoming) wave.transform.SetParent(source.transform, true);
                foreach (var wave in outgoing) wave.transform.SetParent(target.transform, true);
                Array.Clear(enemies, 0, enemies.Length);
            }
        }
    }

    private bool Bind(BattleScene controller)
    {
        if (battle == controller) return true;
        if (battle != null || !controller.isActiveAndEnabled || (bool)Started.GetValue(controller) || (bool)Completed.GetValue(controller) ||
            (Definition.CompletionFlag.Length != 0 && PlayerData.instance.GetBool(Definition.CompletionFlag)) ||
            Waves.GetValue(controller) is not List<BattleWave> candidateWaves || candidateWaves.Count != Definition.WaveCount ||
            Gates.GetValue(controller) is not GameObject && !Definition.ScannedLayout)
            return RejectBinding($"controller active={controller.isActiveAndEnabled} started={Started.GetValue(controller)} completed={Completed.GetValue(controller)} waves={(Waves.GetValue(controller) as List<BattleWave>)?.Count}/{Definition.WaveCount}");
        var gates = Gates.GetValue(controller) as GameObject;
        PlayMakerFSM? kelpInspect = null;
        if (Definition.Id == EncounterCatalog.KelpPirateCrewId)
        {
            kelpInspect = controller.transform.Find(EncounterCatalog.KelpPirateCrewInspect)?.GetComponents<PlayMakerFSM>()
                .SingleOrDefault(machine => machine.FsmName == "Control");
            if (kelpInspect == null || kelpInspect.GetComponent<PlayMakerNPC>() == null) return false;
        }

        var wake = Wake.GetValue(controller) as GameObject;
        var trigger = wake != null ? wake.GetComponents<Collider2D>().FirstOrDefault(area => area.isTrigger) : null;
        if (Definition.WakeObject is { } expectedWake)
        {
            if (wake == null || wake.name != expectedWake || !Definition.ScannedLayout && (trigger == null || !trigger.isTrigger))
                return RejectBinding($"wake expected={expectedWake} actual={wake?.name}");
        }
        else if (!Definition.ScannedLayout && (wake != null || !controller.GetComponents<Collider2D>().Any(area => area.isTrigger))) return false;

        var gateFsms = gates != null ? gates.GetComponentsInChildren<PlayMakerFSM>(true) : Array.Empty<PlayMakerFSM>();
        if (Definition.GateCount >= 0 && gateFsms.Count(machine => machine.FsmName == "BG Control") != Definition.GateCount) return false;
        int boundEnemies = 0;
        PlayMakerFSM? alertMachine = null;
        var entry = Definition.EntryAlert;
        var entryRange = entry is { ControllerOwnsRange: true } ? AlertRange.Find(controller.gameObject, entry.RangeObject) : null;
        if (entry is { ControllerOwnsRange: true } && entryRange == null) return false;
        var wakeMachine = entry?.WakeEvent == null ? null : controller.GetComponents<PlayMakerFSM>()
            .SingleOrDefault(machine => machine.FsmName == "Start Control");
        if (entry?.WakeEvent != null && wakeMachine == null) return false;
        for (int wave = 1; wave <= candidateWaves.Count; wave++)
        {
            var nativeWave = candidateWaves[wave - 1];
            if (nativeWave == null || (int)RemainingEnemies.GetValue(nativeWave) != Definition.RemainingToAdvance(wave))
                return RejectBinding($"wave={wave} invalid survivor limit or missing wave");
            var actors = nativeWave.GetComponentsInChildren<HealthManager>(true)
                .Where(item => !NativeCorpseParts.PreloadedEnemy(item))
                .Where(item => !Definition.NestedWaveActors || !IsNestedActorContainer(nativeWave, item))
                .Where(item => Definition.Scene != "Memory_Coral_Tower" || item.transform.parent == nativeWave.transform ||
                    !Definition.IsPreloadedSwimmer(wave, TransformPath.PathOf(item.transform)))
                .ToLookup(item => item.name);
            boundEnemies += actors.Sum(group => group.Count());
            for (int i = 0; i < enemies.Length; i++)
            {
                var identity = Definition.Enemy(i);
                if (identity.Wave != wave) continue;
                var expectedPath = Definition.EnemyPath(i);
                var matches = actors[identity.Name].Where(actor => expectedPath == null ||
                    TransformPath.PathOf(actor.transform) == expectedPath).Take(2).ToArray();
                if (matches.Length != 1 || !Definition.ScannedLayout && matches[0].transform.parent != nativeWave.transform)
                    return RejectBinding($"wave={wave} expected={expectedPath ?? identity.Name} matches={matches.Length}");
                enemies[i] = new Enemy(matches[0]);
                if (entry is { ControllerOwnsRange: false, WakeEvent: null } && entry.Wave == wave && entry.Enemy == identity.Name)
                {
                    var machines = matches[0].GetComponents<PlayMakerFSM>().Where(machine => machine.FsmName == "Control").ToArray();
                    if (machines.Length != 1) return false;
                    alertMachine = machines[0];
                }
            }
        }
        if (boundEnemies != enemies.Length || entry is { ControllerOwnsRange: false, WakeEvent: null } && alertMachine == null)
            return RejectBinding($"actors={boundEnemies}/{enemies.Length} alert={alertMachine != null}");
        // Wave entrances can animate toward or away from the perspective camera.
        // Keep the world depth authoritative along with the existing visual scale.
        foreach (var actor in enemies)
        {
            ReplicaPresentation.For(actor.Health.transform).ConfigureRootPose(ReplicaRootPose.Depth);
            if (EncounterCatalog.IsHulkEncounter(Definition.Id) && IsPirateHulk(actor.Health))
                BossOutcomeSync.CacheLocalCorpseSource(Definition.Scene, CombatSceneObjects.PathOf(actor.Health.transform), actor.Health.gameObject);
        }
        battle = controller;
        BindingChecked = true;
        waves = candidateWaves;
        wakeTrigger = trigger;
        entryAlertMachine = alertMachine;
        kelpInspectMachine = kelpInspect;
        kelpInspectPrompt = kelpInspect != null ? kelpInspect.GetComponent<PlayMakerNPC>() : null;
        controllerEntryRange = entryRange;
        controllerWakeMachine = wakeMachine;
        roofExit = Definition.HasRoofExit
            ? controller.transform.Find("End Scene/Chamber_04_roof_break/roof")?.GetComponent<BoxCollider2D>() : null;
        gateColliders = gates != null ? gates.GetComponentsInChildren<Collider2D>(true).Where(collider => !collider.isTrigger).ToArray() : Array.Empty<Collider2D>();
        hasOwnTriggerCollider = controller.GetComponents<Collider2D>().Any(area => area != null && area.isActiveAndEnabled && area.isTrigger);
        childStartTrigger = !hasOwnTriggerCollider && trigger == null
            ? controller.transform.Find("Start Range")?.GetComponents<Collider2D>().FirstOrDefault(area => area != null && area.isActiveAndEnabled && area.isTrigger)
            : null;
        bool hasNativeTriggerCollider = hasOwnTriggerCollider || trigger != null && trigger.isActiveAndEnabled && trigger.isTrigger ||
            childStartTrigger != null;
        var subscribedEvents = CollectControllerEvents(controller);
        Array.Clear(nativeEntryActors, 0, nativeEntryActors.Length);
        List<string>? autoDetectedActors = null;
        List<AlertRange>? detectedRanges = null;
        List<Vector2>? anchors = null;
        bool collectDetectedRanges = Definition.EntryAlert is null or { RangeObject.Length: 0 };
        bool collectAnchors = !hasOwnTriggerCollider && !HasEnclosingGates(out _, out _, out _, out _, out _);
        for (int i = 0; i < enemies.Length; i++)
        {
            var health = enemies[i].Health;
            var identity = Definition.Enemy(i);
            bool explicitEntry = Definition.EntryAlert?.IsEntryActor(identity.Wave, identity.Name) == true;
            bool autoEntry = EncounterEntryRules.CanAutoDetectEntryActor(
                Definition.EntryAlert != null, hasNativeTriggerCollider, identity.Wave,
                health.gameObject.activeInHierarchy, health.GetComponent<BattleSceneEnemy>() != null,
                CanTriggerNativeBattleStart(health, subscribedEvents));
            nativeEntryActors[i] = explicitEntry || autoEntry;
            if (autoEntry) (autoDetectedActors ??= new List<string>()).Add(identity.Name);
            if (nativeEntryActors[i] && collectDetectedRanges)
                CollectEntryAlertRanges(health, detectedRanges ??= new List<AlertRange>());
            if (collectAnchors && (nativeEntryActors[i] || identity.Wave == 1))
                (anchors ??= new List<Vector2>()).Add(health.transform.position);
            enemyIds.Add(health, i);
            runtime.RegisterEnemy(health, this);
            foreach (var node in NativeChildOwnership.Nodes(health.transform))
            foreach (var machine in node.GetComponents<PlayMakerFSM>())
            {
                enemyMachines[machine.Fsm] = i;
                runtime.RegisterMachine(machine.Fsm, this);
            }
            WorldCombat.ObserveNative(health.gameObject);
            if (TestRuntime.IsRoomTest) TraceInitialization(health);
        }
        entryAlertRanges = detectedRanges != null ? detectedRanges.ToArray() : Array.Empty<AlertRange>();
        entryAnchors = anchors != null ? anchors.ToArray() : Array.Empty<Vector2>();
        foreach (var machine in gateFsms) gateMachines.Add(machine.Fsm);
        RefreshActors();
        if (autoDetectedActors != null)
            log($"[encounter] entry-actors id={Definition.Id} scene={Definition.Scene} actors={string.Join(",", autoDetectedActors)} ranges={entryAlertRanges.Length}");
        log($"[encounter] bound scene={Definition.Scene} visit={visit} controller={Definition.ControllerPath} id={Definition.Id}");
        return true;
    }

    private static bool IsNestedActorContainer(BattleWave wave, HealthManager item) =>
        item.transform.parent == wave.transform &&
        item.GetComponentsInChildren<HealthManager>(true)
            .Any(child => child != item && !NativeCorpseParts.PreloadedEnemy(child));

    private void TraceInitialization(HealthManager health)
    {
        foreach (var component in health.GetComponents<PlayMakerFSM>())
        {
            var machine = component.Fsm;
            var action = machine.ActiveState?.Actions.FirstOrDefault();
            var nullEvent = action == null ? null : AccessTools.Field(action.GetType(), "isNull")?.GetValue(action) as FsmEvent;
            var pending = AccessTools.Field(typeof(Fsm), "switchToState").GetValue(machine) as FsmState;
            log($"[encounter-init] id={Definition.Id} enemy={health.name} fsm={component.FsmName} state={component.ActiveStateName} started={machine.Started} finished={machine.Finished} pending={pending?.Name} nullEvent={nullEvent?.Name}");
        }
    }

    private static void BeforeNativeEntry(BattleScene __instance, Collider2D __0)
    {
        var runtime = active?.ForController(__instance);
        var hero = HeroController.instance;
        if (runtime == null || hero == null || __0 == null || !__0.transform.IsChildOf(hero.transform) ||
            !hero.isHeroInPosition || hero.cState.dead || GameManager.instance.IsInSceneTransition) return;
        runtime.entryAlertSeen = true;
    }

    private static bool BeforeStart(BattleScene __instance)
    {
        var runtime = active?.ForController(__instance);
        if (runtime == null || !runtime.Bind(__instance) || runtime.allowNativeStart) return true;
        if (!runtime.entryRequested && !runtime.admitted && !runtime.dead &&
            EncounterEntryRules.AcceptsNativeStartCall(IsLocalHeroReady(), runtime.Definition.EntryAlert != null,
                runtime.hasOwnTriggerCollider, runtime.IsAtNativeTrigger(), runtime.Definition.ScannedLayout, runtime.entryAlertSeen))
        {
            runtime.entryRequested = true;
            runtime.nextRequest = 0;
            runtime.log($"[encounter] local.entry visit={runtime.visit} hero={HeroController.instance.transform.position} controller={runtime.Definition.Id}");
        }
        return false;
    }

    private static bool IsLocalHeroReady() =>
        HeroController.instance is { isHeroInPosition: true } hero && !hero.cState.dead &&
        !GameManager.instance.IsInSceneTransition;

    private static HashSet<string>? CollectControllerEvents(BattleScene controller)
    {
        HashSet<string>? events = null;
        foreach (var register in controller.GetComponents<EventRegister>())
        {
            if (register == null || !register.isActiveAndEnabled) continue;
            var name = register.SubscribedEvent;
            if (!string.IsNullOrEmpty(name)) (events ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
        }
        return events;
    }

    private static bool CanTriggerNativeBattleStart(HealthManager health, HashSet<string>? controllerEvents)
    {
        foreach (var component in health.GetComponents<PlayMakerFSM>())
        {
            if (component == null || !component.enabled || component.Fsm is not { Initialized: true } machine) continue;
            var states = machine.States;
            if (states == null) continue;
            for (int s = 0; s < states.Length; s++)
            {
                var actions = states[s]?.Actions;
                if (actions == null) continue;
                for (int a = 0; a < actions.Length; a++)
                {
                    switch (actions[a])
                    {
                        case HutongGames.PlayMaker.Actions.SendMessage send when string.Equals(send.functionCall?.FunctionName, "StartBattle", StringComparison.Ordinal):
                        case CallMethodProper call when string.Equals(call.methodName?.Value, "StartBattle", StringComparison.Ordinal):
                            return true;
                        case SendEventToRegister reg when controllerEvents != null && reg.eventName?.Value is { Length: > 0 } ev && controllerEvents.Contains(ev):
                        case SendEventToRegisterV2 reg2 when controllerEvents != null && reg2.EventName?.Value is { Length: > 0 } ev2 && controllerEvents.Contains(ev2):
                        case SendEventByName byName when controllerEvents != null && byName.sendEvent?.Value is { Length: > 0 } ev3 && controllerEvents.Contains(ev3):
                            return true;
                    }
                }
            }
        }
        return false;
    }

    private static void CollectEntryAlertRanges(HealthManager health, List<AlertRange> target)
    {
        int before = target.Count;
        foreach (var component in health.GetComponents<PlayMakerFSM>())
        {
            if (component == null || !component.enabled || component.Fsm is not { Initialized: true } machine) continue;
            var actions = machine.ActiveState?.Actions;
            if (actions == null) continue;
            for (int i = 0; i < actions.Length; i++)
                if (actions[i] is CheckAlertRange check && check.alertRange?.Value is AlertRange range && range != null && !target.Contains(range))
                    target.Add(range);
        }
        if (target.Count != before) return;
        foreach (var range in health.GetComponentsInChildren<AlertRange>(true))
        {
            if (range == null || target.Contains(range)) continue;
            if (range.name.IndexOf("Wake", StringComparison.OrdinalIgnoreCase) >= 0 ||
                range.name.IndexOf("Start", StringComparison.OrdinalIgnoreCase) >= 0)
                target.Add(range);
        }
    }

    private bool IsAtNativeTrigger()
    {
        if (HeroController.instance is not { isHeroInPosition: true } hero || hero.cState.dead ||
            GameManager.instance.IsInSceneTransition) return false;
        // The Library Scholar begins a local roar from its alert range and calls
        // StartBattle after the roar. The earlier door trigger just closes gates.
        if (Definition.EntryAlert != null) return entryAlertSeen || IsInEntryAlert();
        foreach (var body in hero.GetComponents<Collider2D>())
        {
            if (!body.isActiveAndEnabled || body.isTrigger) continue;
            if (Touches(wakeTrigger, body) || Touches(childStartTrigger, body) ||
                battle!.GetComponents<Collider2D>().Any(area => area.isTrigger && Touches(area, body)))
                return true;
        }
        return false;
    }

    private bool IsInEntryAlert()
    {
        if (Definition.EntryAlert is not { } alert) return false;
        var range = alert.ControllerOwnsRange ? controllerEntryRange :
            entryAlertMachine?.FsmVariables.FindFsmObject("Battle Start")?.Value as AlertRange;
        return range != null && range.isActiveAndEnabled && range.name == alert.RangeObject && range.IsHeroInRange();
    }

    private void ObserveEntryAlert(Fsm machine)
    {
        if (entryAlertMachine != null && ReferenceEquals(entryAlertMachine.Fsm, machine) &&
            HeroController.instance is { isHeroInPosition: true } hero && !hero.cState.dead &&
            !GameManager.instance.IsInSceneTransition && IsInEntryAlert()) entryAlertSeen = true;
    }

    private static bool Touches(Collider2D? area, Collider2D body) => area != null && area.isActiveAndEnabled &&
        area.Distance(body) is { isValid: true, distance: <= 0.1f };

    internal bool IsBoundTo(BattleScene controller) => battle == controller;
    internal bool OwnsGate(Fsm fsm) => gateMachines.Contains(fsm);
    internal bool RegisterDynamicMachine(Fsm fsm, HealthManager health)
    {
        if (!enemyIds.TryGetValue(health, out int id)) return false;
        enemyMachines[fsm] = id;
        return true;
    }
    internal bool IsStarting(BattleWave wave) => authority && waves != null && runningQueue != 0 && waves[runningQueue - 1] == wave;
    internal bool OwnsAuthority(HealthManager health) => authority && OwnsEnemy(health);
    internal bool OwnsEnemy(HealthManager health) => enemyIds.ContainsKey(health);
    internal bool CanSimulate => authority && admitted && !dead && state?.Phase < EncounterPhase.Settling;
    internal bool HasEntered => admitted && !dead;
    private bool HasRemoteActiveFight => hasBaseline && state is { Attempt: > 0, Phase: >= EncounterPhase.Fighting } && !authority;
    internal ulong Attempt => state?.Attempt ?? 0;
    internal EncounterPhase Phase => state?.Phase ?? EncounterPhase.Idle;
    internal ulong CurrentEpoch => epoch;

    private static bool BeforeWaveEnd(BattleScene __instance) => active?.BoundController(__instance) == null;

    private static bool BeforeEnemyCount(BattleScene __instance) => active?.BoundController(__instance) is not { } runtime ||
        runtime.authority && runtime.admitted && runtime.appliedWave > 0 && runtime.state?.Phase == EncounterPhase.Fighting;

    private static bool BeforeWaveRoutine(BattleScene __instance, ref IEnumerator __result)
    {
        if (active?.BoundController(__instance) is not { } runtime || runtime.allowNativeWave) return true;
        __result = EmptyWave();
        return false;
    }

    private static IEnumerator EmptyWave() { yield break; }

    private static void BeforeWaveStarted(BattleWave __instance)
    {
        if (active?.StartingWave(__instance) is { } runtime)
            runtime.PrepareSlabFlyWave(runtime.runningQueue);
    }

    private void PrepareSlabFlyWave(int wave)
    {
        if (Definition.Scene != "Slab_16" || Definition.CompletionFlag != "slab_cloak_battle_completed") return;
        for (int i = 0; i < enemies.Length; i++)
        {
            var actor = enemies[i];
            if (Definition.Enemy(i).Wave != wave || !actor.WasAlive || actor.Health == null || !actor.Health.gameObject.activeInHierarchy) continue;
            var control = actor.Health.GetComponents<PlayMakerFSM>().FirstOrDefault(fsm => fsm.FsmName == "Control");
            // BATTLE START has no transition from the two sleep states. Finish
            // the native wake-up only if the intro has left this fly asleep.
            if (control == null || control.ActiveStateName is not ("Crowd Sleep" or "Sleep To Pause")) continue;
            control.Fsm.SetState("Sleep To Crowd Roar");
            log($"[encounter] slab.fly-ready id={Definition.Id} wave={wave} enemy={actor.Health.name} state={control.ActiveStateName}");
        }
    }

    private static void AfterWaveStarted(BattleWave __instance)
    {
        if (active?.StartingWave(__instance) is not { } runtime) return;
        runtime.appliedWave = runtime.runningQueue;
        runtime.runningQueue = 0;
        runtime.Capture(EncounterPhase.Fighting, runtime.appliedWave, 0);
    }

    private static void EnteringEnemyState(Fsm __instance, FsmState __0)
    {
        if (__0?.Name != "Bay Death Start" || __instance.Name != "Control" ||
            active?.ForEnemyMachine(__instance) is not { authority: true } encounter ||
            encounter.Definition.Id != EncounterCatalog.TownAssaultId || __instance.Owner?.name != "Bay Pirate Boss") return;
        encounter.townCaptainDefeated = true;
    }

    private static bool BeforeFsmEvent(Fsm __instance, FsmEvent __0)
    {
        if (TestRuntime.IsRoomTest && __instance.ActiveStateName == "Custom Target?" && active?.ForEnemyMachine(__instance) is { } trace)
            trace.log($"[encounter-init] event id={trace.Definition.Id} enemy={__instance.Owner?.name} event={__0?.Name}");
        if (__0?.Name == "DO BATTLE START") active?.ForEnemyMachine(__instance)?.ObserveEntryAlert(__instance);
        // WaveStarted also sends BATTLE START to replicas. The Driller's intro
        // locks the local hero before replica suspension can prevent ROAR ENTER,
        // then never reaches ROAR EXIT. Only the authority runs this actor intro.
        if (__0?.Name == "BATTLE START" && __instance.Name == "Control" &&
            active?.ForEnemyMachine(__instance) is { IsCoralDrillerSolo: true, authority: false }) return false;
        if (__0 != null) active?.ObserveControllerWake(__instance, __0.Name);
        if (__0?.Name is not ("BG CLOSE" or "BG QUICK CLOSE") || active?.ForGate(__instance) is not { } runtime) return true;
        return runtime.admitted && !runtime.dead && runtime.state?.Phase < EncounterPhase.Settling;
    }

    // The final-wave actor owns the local inspect prompt in the hierarchy. Its
    // inspection must finish before the native BattleScene.StartBattle call.
    internal bool AllowsEnemyUpdate(Fsm fsm) => applying || ReferenceEquals(kelpInspectMachine?.Fsm, fsm) ||
        !enemyMachines.TryGetValue(fsm, out int id) ||
        AllowsSlabFlyPrelude(fsm, id) ||
        Definition.Id == EncounterCatalog.TownAssaultId && Definition.Enemy(id).Name == "Bay Pirate Boss" && !enemies[id].WasAlive ||
        EncounterEntryRules.AllowsPreBattleSimulation(IsNativeEntryActor(id), Definition.Enemy(id).Wave, appliedWave, HasRemoteActiveFight) ||
        authority && admitted && Definition.Enemy(id).Wave <= Math.Max(appliedWave, runningQueue) && enemies[id].WasAlive;

    // The cloaked intro sends CROWD ROAR before StartBattle. Let the sleeping
    // wave actors receive it and finish waking before authority starts wave one.
    private bool AllowsSlabFlyPrelude(Fsm fsm, int id) =>
        Definition.Scene == "Slab_16" && fsm.Name == "Control" &&
        enemies[id].Health is { } health && health != null && ReferenceEquals(fsm.Owner, health.gameObject) &&
        (fsm.ActiveStateName is "Init" or "State Check" ||
         Definition.CompletionFlag == "slab_cloak_battle_completed" && !HasRemoteActiveFight &&
         fsm.ActiveStateName is "Crowd Sleep" or "Sleep To Pause" or "Sleep To Crowd Roar" or "Roar End" or "Crowd Idle");

    internal bool AllowsEnemyUpdate(HealthManager health) => applying || !enemyIds.TryGetValue(health, out int id) ||
        EncounterEntryRules.AllowsPreBattleSimulation(IsNativeEntryActor(id), Definition.Enemy(id).Wave, appliedWave, HasRemoteActiveFight) ||
        authority && admitted && Definition.Enemy(id).Wave <= Math.Max(appliedWave, runningQueue) && enemies[id].WasAlive;

    internal bool AllowsEnemyUpdate(Component owner, HealthManager health) =>
        (kelpInspectPrompt != null && owner.transform.IsChildOf(kelpInspectPrompt.transform)) ||
        (kelpInspectMachine != null && owner.transform.IsChildOf(kelpInspectMachine.transform)) ||
        AllowsEnemyUpdate(health);

    internal void ObserveControllerWake(Fsm machine, string wakeEvent)
    {
        if (controllerWakeMachine == null || !ReferenceEquals(controllerWakeMachine.Fsm, machine) ||
            Definition.EntryAlert?.WakeEvent != wakeEvent || machine.ActiveStateName != "Idle" ||
            !IsLocalHeroReady()) return;
        entryAlertSeen = true;
    }

    private bool IsNativeEntryActor(int id) => (uint)id < (uint)nativeEntryActors.Length && nativeEntryActors[id];

    private static void BeginAttackDispatch(Fsm __instance, out BattleEncounter? __state)
    {
        __state = attackOwner;
        if (active?.ForEnemyMachine(__instance) is { } runtime) attackOwner = runtime;
    }

    private static void EndAttackDispatch(BattleEncounter? __state) => attackOwner = __state;

    private static void AfterSpawn(GameObject __result)
    {
        if (__result == null || active == null) return;
        active.ForgetAttack(__result);
        if (attackOwner is { } runtime && __result.GetComponentInChildren<DamageHero>(true) != null)
            runtime.borrowedAttacks.Add(__result);
    }

    private static void BeforeRecycle(GameObject __0) => active?.ForgetAttack(__0);

    internal void ForgetAttack(GameObject item) => borrowedAttacks.Remove(item);

    private void ClearAttacks(string reason)
    {
        int count = 0;
        foreach (var item in borrowedAttacks.ToArray())
            if (item != null && ObjectPool.IsSpawned(item))
            {
                ObjectPool.Recycle(item);
                if (!ObjectPool.IsSpawned(item)) count++;
            }
        borrowedAttacks.Clear();
        if (probeBell is { } bell)
        {
            log($"[encounter] probe.bell.cleanup visit={visit} epoch={epoch} instance={(bell != null ? bell.GetInstanceID() : 0)} spawned={bell != null && ObjectPool.IsSpawned(bell)} active={bell != null && bell.activeInHierarchy} reason={reason}");
            probeBell = null;
        }
        if (count != 0) log($"[encounter] attacks.cleared visit={visit} epoch={epoch} count={count} reason={reason}");
    }

    internal static bool ProbeWasDefeated(string path) => active?.ProbeWasDefeated(path) == true;

    internal bool MatchesRetiredActor(string path)
    {
        if (battle == null || waves == null) return false;
        for (int index = 0; index < enemies.Length; index++)
        {
            var identity = Definition.Enemy(index);
            if (identity.Wave > appliedWave || enemies[index] is not { WasAlive: false } actor) continue;
            var wave = waves[identity.Wave - 1];
            if (wave == null || path != $"{TransformPath.PathOf(wave.transform)}/{identity.Name}[0]") continue;
            var enemy = actor.Health;
            return enemy == null || enemy.isDead || enemy.hp <= 0;
        }
        return false;
    }

    internal bool ProbeThrowBell()
    {
        if (Definition != EncounterCatalog.Song04 || !TestRuntime.IsRoomTest || !authority || appliedWave != 3 ||
            enemies[6] is not { WasAlive: true } thrower || thrower.Health == null ||
            !thrower.Health.gameObject.activeInHierarchy) return false;
        var control = thrower.Health.GetComponentsInChildren<PlayMakerFSM>(false).Single(machine => machine.FsmName == "Control");
        // The isolated projectile probe must not interrupt the entrance. Its
        // Activate state enables the real hurtbox; jumping straight to Throw
        // would manufacture an unkillable enemy unrelated to handoff.
        if (!thrower.Health.GetComponents<Collider2D>().Any(collider => collider.isActiveAndEnabled && !collider.isTrigger) ||
            control.ActiveStateName is not ("In Range" or "Out of Range" or "Recover" or "Rethrow?" or "Throw Antic" or "Throw Antic Quick" or "Throw")) return false;
        if (control.ActiveStateName != "Throw") control.SetState("Throw");
        var bell = borrowedAttacks.FirstOrDefault(item => item != null && item.activeInHierarchy &&
            item.name == "Throwing Bell(Clone)" && ObjectPool.IsSpawned(item));
        if (bell == null) return false;
        probeBell = bell;
        log($"[encounter] probe.bell visit={visit} epoch={epoch} attempt={state?.Attempt} instance={bell.GetInstanceID()}");
        return true;
    }

    internal bool ProbeStaleTraffic()
    {
        if (Definition != EncounterCatalog.Song04 || !TestRuntime.IsRoomTest || !admitted || epoch <= 1 ||
            state is not { Phase: EncounterPhase.Fighting, Attempt: > 1 } current || !current.IsLive(6)) return false;

        void Replay(ulong packetEpoch, ulong attempt)
        {
            var stale = new CombatPacket { EncounterId = Definition.Id, Visit = visit, Epoch = packetEpoch, Attempt = attempt, Entity = 6 };
            if (authority)
            {
                var hp = (int[])current.Hp.Clone();
                hp[5]--;
                stale.Kind = CombatKind.EncounterPublish;
                stale.Encounter = new EncounterSnapshot(attempt, checked(current.Revision + 1), current.Phase,
                    current.ActiveWave, current.QueuedWave, hp);
                room.SendCombat(stale);
                room.SendCombat(new CombatPacket { Kind = CombatKind.EncounterWithdraw, EncounterId = Definition.Id, Visit = visit, Epoch = packetEpoch, Attempt = attempt });
            }
            else
            {
                stale.Kind = CombatKind.EncounterHitRequest;
                stale.Damage = 1;
                stale.AttackSequence = ++attackSequence;
                room.SendCombat(stale);
            }
        }

        Replay(epoch - 1, current.Attempt);
        Replay(epoch, current.Attempt - 1);
        return true;
    }

    internal void Receive(CombatPacket packet)
    {
        if (visit == 0 || packet.Visit != visit || packet.Epoch < epoch || packet.InvalidEncounter ||
            (packet.Encounter is { } candidate && !candidate.IsValid(Definition))) return;
        if (packet.Kind == CombatKind.EncounterSnapshot && (!hasBaseline || packet.Epoch > epoch))
        {
            if (futureSnapshot is not { } buffered || packet.Epoch > buffered.Epoch ||
                packet.Epoch == buffered.Epoch && packet.Encounter?.Revision > buffered.Encounter?.Revision)
                futureSnapshot = packet;
            return;
        }
        if (packet.Kind == CombatKind.EncounterBaseline)
        {
            bool changed = !hasBaseline || packet.Epoch != epoch;
            if (!changed && state is { } known && packet.Encounter is { } incoming && incoming.Revision < known.Revision) return;
            if (changed)
            {
                StopQueue();
                ClearAttacks("epoch");
                epoch = packet.Epoch;
                authority = sentReady = false;
                pendingOwner = packet.Authority;
                promotionStartedAt = pendingOwner ? Time.unscaledTime : -1f;
                hits.Clear();
                poseSequence = 0;
                Array.Clear(poses, 0, poses.Length);
                Array.Clear(visuals, 0, visuals.Length);
                poseAudienceRevision = null;
                visualCursor = receivedVisualCursor = 0;
                preferCheckpoint = true;
                appliedSnapshot = null;
                foreach (var actor in enemies)
                    if (actor != null && actor.Health != null)
                    {
                        NativeFsmCheckpoint.Forget(actor.Health.transform);
                        actor.AppliedPose = actor.AppliedVisual = actor.Checkpoint = 0;
                        actor.VisualAudience = null;
                        actor.NextVisualSample = 0;
                        actor.NativeState = actor.CapturedNativeState = actor.RestoreError = "";
                        actor.NextNativeSample = 0;
                        actor.RestoredNative = false; actor.NextNativeRestore = 0;
                        ReplicaMotion.Release(actor.Health.transform);
                    }
            }
            hasBaseline = true;
            admitted = packet.Entered && !dead;
            state = packet.Encounter;
            settlement.Synchronize(false, Definition.Id, epoch, state?.Attempt ?? 0);
            if (futureSnapshot is { } pending && pending.Epoch <= epoch)
            {
                if (pending.Epoch == epoch && state is { } origin && pending.Encounter is { } next && next.CanFollow(Definition, origin))
                    state = next;
                futureSnapshot = null;
            }
            if (changed || !authority) published = state;
            return;
        }
        if (!hasBaseline || packet.Epoch != epoch || state?.Attempt != packet.Attempt) return;
        switch (packet.Kind)
        {
            case CombatKind.EncounterReady when pendingOwner && sentReady:
                authority = true;
                pendingOwner = false;
                promotionStartedAt = -1f;
                RefreshActors();
                log($"[encounter] local.authority visit={visit} epoch={epoch} attempt={state.Attempt} encounter={Definition.Id}");
                break;
            case CombatKind.EncounterImpact or CombatKind.EncounterDeathEffect when !authority && state is { } visibleState &&
                EncounterViewRules.CanObserve(hasBaseline, visibleState.Attempt, visibleState.Phase) &&
                visibleState.IsLive(packet.Entity) && settlement.AcceptPresentation(packet):
                if (enemies[(int)packet.Entity - 1]?.Health is { } presentationTarget)
                    settlement.PlayPresentation(packet, presentationTarget);
                break;
            case CombatKind.EncounterSnapshot when packet.Encounter is { } next && next.CanFollow(Definition, state):
                state = next;
                if (!authority) published = next;
                break;
            case CombatKind.EncounterPose:
            case CombatKind.EncounterPoseBaseline:
                if (authority || !state.IsLive(packet.Entity)) break;
                int id = (int)packet.Entity - 1;
                if (poses[id] == null || packet.Revision > poses[id]!.Revision) poses[id] = packet;
                // UDP may deliver a newer motion-only packet before a visual edge.
                if (packet.HasPresentation && (visuals[id] == null || packet.Revision > visuals[id]!.Revision)) visuals[id] = packet;
                if (packet.Kind == CombatKind.EncounterPoseBaseline)
                {
                    poseSequence = Math.Max(poseSequence, packet.Revision);
                    var baselineActor = enemies[id];
                    if (baselineActor is { Checkpoint: 0 } && packet.HasNativeState) baselineActor.NativeState = packet.NativeState;
                }
                break;
            case CombatKind.EncounterCheckpoint:
                if (authority || !state.IsLive(packet.Entity)) break;
                var checkpointActor = enemies[(int)packet.Entity - 1];
                if (checkpointActor == null || packet.Revision <= checkpointActor.Checkpoint) break;
                checkpointActor.Checkpoint = packet.Revision;
                if (packet.HasNativeState) checkpointActor.NativeState = packet.NativeState;
                break;
            case CombatKind.EncounterHit when authority && state.IsLive(packet.Entity):
                ReplayHit(packet);
                break;
        }
    }

    internal void Tick()
    {
        using var measurement = CombatTiming.MeasureWindow("BattleEncounter.Tick");
        if (awaitingActivation != null && awaitingActivation.isActiveAndEnabled)
        {
            Bind(awaitingActivation);
            awaitingActivation = null;
        }
        if (battle == null || !hasBaseline || HeroController.instance is not { } hero) return;
        if (hero.cState.dead && !dead)
        {
            dead = true;
            if (admitted || entryRequested) Send(CombatKind.EncounterWithdraw);
            admitted = entryRequested = authority = false;
            StopQueue();
            ClearAttacks("death");
        }
        if (dead)
        {
            if (state?.Phase < EncounterPhase.Settling && Time.unscaledTime >= nextRequest)
            {
                nextRequest = Time.unscaledTime + 0.4f;
                Send(CombatKind.EncounterWithdraw);
            }
            return;
        }
        if (!hero.isHeroInPosition || GameManager.instance.IsInSceneTransition) return;
        if (nativeEnding && !checkedCompletionObjects && IsComplete && (bool)Completed.GetValue(battle))
        {
            checkedCompletionObjects = true;
            // EndBattle opens gates and sets the save flag. The native scene's completion
            // check updates the before/after objects and lets pickups load their own receipts.
            if (!Definition.RequiresNativeEnd && (ActiveAfterBattle.GetValue(battle) is GameObject reward && reward != null ||
                InactiveAfterBattle.GetValue(battle) is GameObject inactive && inactive != null))
                battle.StartCoroutine(CheckCompletion(battle));
        }
        var snapshot = state;
        if (kelpInspectPrompt != null && snapshot is { Attempt: > 0, Phase: >= EncounterPhase.Fighting })
        {
            if (!kelpInspectPrompt.IsDisabled) kelpInspectPrompt.Deactivate(false);
            if (!PlayerData.instance.GetBool(EncounterCatalog.KelpPirateCrewEncountered))
                PlayerData.instance.SetBool(EncounterCatalog.KelpPirateCrewEncountered, true);
        }
        if (Definition.Id == CarmelitaPresentation.Encounter && !authority && !pendingOwner && !finishedCarmelitaChallenge &&
            snapshot is { Phase: >= EncounterPhase.Fighting })
            finishedCarmelitaChallenge = CarmelitaPresentation.FinishLocalChallenge(battle, hero, log);
        if (HasRemoteActiveFight && !entryRequested && !admitted && IsAtLateJoinEntry(hero))
        {
            entryRequested = true;
            nextRequest = 0;
            log($"[encounter] late.entry visit={visit} hero={hero.transform.position} controller={Definition.Id}");
        }
        if (entryRequested && !admitted)
        {
            if (snapshot?.Phase == EncounterPhase.Completed) admitted = true;
            else if (Time.unscaledTime >= nextRequest)
            {
                Send(CombatKind.EncounterEnter);
                nextRequest = Time.unscaledTime + 0.4f;
            }
        }
        if (!admitted)
        {
            // A scene visitor mirrors the active wave and its latest poses without
            // starting the visitor's native cutscene or admitting local combat.
            if (snapshot != null && battle.isActiveAndEnabled &&
                EncounterViewRules.CanObserve(hasBaseline, snapshot.Attempt, snapshot.Phase))
            {
                ApplySnapshot(snapshot);
                ApplyPendingPoses(snapshot);
            }
            return;
        }
        if (snapshot == null || !battle.isActiveAndEnabled) return;
        if (snapshot.Phase == EncounterPhase.Settling && !nativeStarted && !pendingOwner) return;
        if (snapshot.Phase == EncounterPhase.Completed || !authority && !pendingOwner && nativeStarted && snapshot.Phase == EncounterPhase.Settling)
        {
            ApplySnapshot(snapshot);
            FinishNative(quiet: !nativeStarted);
            return;
        }
        if (!nativeStarted)
        {
            allowNativeStart = true;
            try { battle.StartBattle(); }
            finally { allowNativeStart = false; }
            nativeStarted = true;
        }
        if (!(bool)Started.GetValue(battle) && !nativeEnding && snapshot.Phase < EncounterPhase.Settling)
        {
            if (!authority && !pendingOwner)
            {
                ApplySnapshot(snapshot);
                ApplyPendingPoses(snapshot);
            }
            return;
        }
        if (!authority)
        {
            ApplySnapshot(snapshot);
            ApplyPendingPoses(snapshot);
            if (TestRuntime.IsRoomTest && pendingOwner && !sentReady && Time.unscaledTime >= nextPromotionDiagnostic)
            {
                nextPromotionDiagnostic = Time.unscaledTime + 2f;
                log($"[encounter] promotion-wait id={Definition.Id} epoch={epoch} {WorldCombat.ScopeStatus(Definition.Id)} live={string.Join(",", enemies.Select((actor, index) => state!.Hp[index] > 0 ? $"{index + 1}:pose={poses[index]?.Revision}:native={actor.NativeState.Length}:restored={actor.RestoredNative}" : "").Where(item => item.Length != 0))}");
            }
            if (pendingOwner && !sentReady && WorldCombat.ScopePrepared(Definition.Id) && PrepareNativePromotion())
            {
                sentReady = true;
                Send(CombatKind.EncounterReady);
            }
            return;
        }

        RefreshActors();
        var prior = published ?? snapshot;
        if (prior.Phase < EncounterPhase.Settling)
        {
            Capture(prior.Phase, appliedWave, prior.QueuedWave);
            prior = published!;
            if (prior.QueuedWave > appliedWave) RunQueuedWave(prior.QueuedWave);
            else if (appliedWave > 0 && remaining(prior) <= Definition.RemainingToAdvance(appliedWave))
            {
                if (appliedWave < Definition.WaveCount) Capture(prior.Phase, appliedWave, (byte)(appliedWave + 1));
                else
                {
                    Capture(EncounterPhase.Settling, appliedWave, 0);
                    FinishNative(quiet: false);
                }
            }
            SendPoses();
        }
        else
        {
            FinishNative(quiet: !nativeStarted);
            if (IsComplete) Capture(EncounterPhase.Completed, appliedWave, 0);
        }

        static int remaining(EncounterSnapshot current) => current.Hp.Count(hp => hp > 0);
    }

    private bool IsCoralDrillerSolo => Definition.Scene == "Coral_27" && Definition.ControllerPath == "Battle Scene[0]";

    private bool IsAtLateJoinEntry(HeroController hero)
    {
        // Coral_27's west rockfall colliders span the arrival point. Their origins
        // make the gate enclosure include players who have not crossed the rockfall yet.
        if (IsCoralDrillerSolo)
            return IsAtNativeTrigger();

        return EncounterEntryRules.CanAdmitLateJoin(IsAtNativeTrigger(), IsInsideGateBounds(hero),
            IsInDetectedEntryRange(), IsNearUnenclosedArena(hero));
    }

    private bool IsInDetectedEntryRange()
    {
        for (int i = 0; i < entryAlertRanges.Length; i++)
        {
            var range = entryAlertRanges[i];
            if (range != null && range.isActiveAndEnabled && range.IsHeroInRange()) return true;
        }
        return false;
    }

    private bool IsNearUnenclosedArena(HeroController hero)
    {
        if (hasOwnTriggerCollider || state is not { } current ||
            HasEnclosingGates(out int validGates, out float minGateX, out float maxGateX, out _, out _))
            return false;
        var heroPos = (Vector2)hero.transform.position;
        if (validGates > 0 && entryAnchors.Length > 0)
        {
            float anchorSumX = 0f;
            for (int i = 0; i < entryAnchors.Length; i++) anchorSumX += entryAnchors[i].x;
            if (!EncounterEntryRules.IsOnArenaSideOfSingleGate(validGates, minGateX, maxGateX, anchorSumX / entryAnchors.Length, heroPos.x))
                return false;
        }
        if (current.Phase == EncounterPhase.Fighting)
        {
            for (int i = 0; i < enemies.Length; i++)
            {
                var actor = enemies[i];
                if (!actor.WasAlive || current.Hp[i] <= 0 || actor.Health == null || !actor.Health.gameObject.activeInHierarchy) continue;
                var pos = (Vector2)actor.Health.transform.position;
                if (Mathf.Abs(heroPos.x - pos.x) <= 14f && Mathf.Abs(heroPos.y - pos.y) <= 10f) return true;
            }
            for (int i = 0; i < entryAnchors.Length; i++)
                if (Mathf.Abs(heroPos.x - entryAnchors[i].x) <= 14f && Mathf.Abs(heroPos.y - entryAnchors[i].y) <= 10f)
                    return true;
            return false;
        }
        if (current.Phase >= EncounterPhase.Settling)
        {
            for (int i = 0; i < gateColliders.Length; i++)
            {
                var gate = gateColliders[i];
                if (gate == null || !gate.isActiveAndEnabled) continue;
                var center = (Vector2)gate.bounds.center;
                if (Mathf.Abs(heroPos.x - center.x) <= 14f && Mathf.Abs(heroPos.y - center.y) <= 10f) return true;
            }
            for (int i = 0; i < entryAnchors.Length; i++)
                if (Mathf.Abs(heroPos.x - entryAnchors[i].x) <= 14f && Mathf.Abs(heroPos.y - entryAnchors[i].y) <= 10f)
                    return true;
        }
        return false;
    }

    private int MeasureGateSpan(out float minX, out float maxX, out float minY, out float maxY)
    {
        minX = float.PositiveInfinity; maxX = float.NegativeInfinity;
        minY = float.PositiveInfinity; maxY = float.NegativeInfinity;
        int valid = 0;
        for (int i = 0; i < gateColliders.Length; i++)
        {
            var gate = gateColliders[i];
            if (gate == null) continue;
            var pos = gate.transform.position;
            if (pos.x < minX) minX = pos.x;
            if (pos.x > maxX) maxX = pos.x;
            if (pos.y < minY) minY = pos.y;
            if (pos.y > maxY) maxY = pos.y;
            valid++;
        }
        return valid;
    }

    private bool HasEnclosingGates(out int valid, out float minX, out float maxX, out float minY, out float maxY)
    {
        valid = MeasureGateSpan(out minX, out maxX, out minY, out maxY);
        return EncounterEntryRules.HasEnclosingHorizontalGates(valid, minX, maxX) ||
            EncounterEntryRules.HasEnclosingVerticalGates(valid, minX, maxX, minY, maxY);
    }

    private bool IsInsideGateBounds(HeroController hero)
    {
        int valid = MeasureGateSpan(out float minX, out float maxX, out float minY, out float maxY);
        var heroPos = hero.transform.position;
        return EncounterEntryRules.IsInsideGateEnclosure(valid, minX, maxX, minY, maxY, heroPos.x, heroPos.y);
    }

    private void RunQueuedWave(byte index)
    {
        if (runningQueue == index) return;
        using var measurement = CombatTiming.MeasureWindow("BattleEncounter.RunQueuedWave");
        runningQueue = index;
        // Native WaveStarting/WaveStarted may synchronously initialize bodies
        // and leap velocities. Release this authority's wave before those
        // callbacks, so a saved pre-entry body type cannot overwrite them.
        RefreshActors();
        allowNativeWave = true;
        try { waveRoutine = battle!.StartCoroutine((IEnumerator)StartWave.Invoke(battle, new object[] { index - 1 })); }
        finally { allowNativeWave = false; }
    }

    private void StopQueue()
    {
        if (battle != null && waveRoutine != null) battle.StopCoroutine(waveRoutine);
        waveRoutine = null;
        runningQueue = 0;
    }

    private void Capture(EncounterPhase phase, byte wave, byte queued,
        (ushort Player, ulong Connection, int Visit, uint Sequence, ulong Entity)? credit = null, int applied = 0)
    {
        if (published is not { } prior) return;
        bool changed = phase != prior.Phase || wave != prior.ActiveWave || queued != prior.QueuedWave ||
            credit != null && applied != 0;
        // Sample into scratch space. Reliable packets retain their own HP array
        // so neither retries nor receiver application can see later samples.
        for (int i = 0; i < sampledHp.Length; i++)
        {
            var enemy = enemies[i];
            var health = enemy.Health;
            var slot = Definition.Enemy(i);
            if (slot.Wave > wave) sampledHp[i] = -1;
            else if (prior.Hp[i] == 0 || !enemy.WasAlive || health == null ||
                (Definition.Id == EncounterCatalog.TownAssaultId && slot.Name == "Bay Pirate Boss" ? townCaptainDefeated : health.isDead)) sampledHp[i] = 0;
            // A special-death transition can hit zero before the native terminal state.
            // Act 3 BlackThreadState can multiply authority HP up to Definition.MaxEnemyHp(i).
            else sampledHp[i] = Mathf.Clamp(health.hp, health.hasSpecialDeath ? 1 : 0, Definition.MaxEnemyHp(i));
            changed |= sampledHp[i] != prior.Hp[i];
        }
        if (!changed) return;
        var next = new EncounterSnapshot(prior.Attempt, checked(prior.Revision + 1), phase, wave, queued, (int[])sampledHp.Clone());
        if (!next.CanFollow(Definition, prior)) return;
        published = next;
        var packet = new CombatPacket { Kind = CombatKind.EncounterPublish, Encounter = next };
        if (credit is { } hit)
        {
            packet.Entity = hit.Entity;
            packet.Attacker = hit.Player;
            packet.AttackerConnection = hit.Connection;
            packet.AttackerVisit = hit.Visit;
            packet.AttackSequence = hit.Sequence;
            packet.Damage = applied;
        }
        SendCombat(packet);
    }

    private void ApplySnapshot(EncounterSnapshot snapshot)
    {
        if (ReferenceEquals(snapshot, appliedSnapshot)) return;
        applying = true;
        try
        {
            // Remove terminal slots before restoring an activated wave. This prevents
            // BATTLE START, native drops, or journal credit for a historical death.
            for (int i = 0; i < enemies.Length; i++)
            {
                var actor = enemies[i];
                if (snapshot.Hp[i] != 0 || !actor.WasAlive) continue;
                actor.WasAlive = false;
                if (actor.Health == null) continue;
                if (Definition.Id == EncounterCatalog.TownAssaultId && Definition.Enemy(i).Name == "Bay Pirate Boss" && nativeStarted)
                {
                    if (poses[i] is { } finalPose) ApplyPose(actor, finalPose);
                    var transform = actor.Health.transform;
                    ReplicaMotion.Release(transform);
                    transform.GetComponent<ReplicaPresentation>()?.Release();
                    NativeComponentCheckpoint.ReleaseChildren(transform);
                    var control = actor.Health.GetComponents<PlayMakerFSM>().Single(machine => machine.FsmName == "Control");
                    control.Fsm.SetState("Death Type");
                    continue;
                }
                if (!actor.Frozen) EndInterruptedEntryRoar(i);
                actor.Health.gameObject.SetActive(false);
                actor.Health.transform.SetParent(null, true);
                UnityEngine.Object.Destroy(actor.Health.gameObject);
            }
            for (int i = appliedWave; i < snapshot.ActiveWave; i++)
            {
                var wave = waves![i];
                wave.SetActive(true);
                wave.WaveStarting();
                if (wave.HasFSM) wave.Fsm.SendEvent("WAVE QUEUED");
                if (wave.HasFSM) wave.Fsm.SendEvent("WAVE START");
                PrepareSlabFlyWave(i + 1);
                int ignored = 0;
                wave.WaveStarted((bool)ActivateOnStart.GetValue(wave), ref ignored);
            }
            appliedWave = snapshot.ActiveWave;
            if (appliedWave > 0)
            {
                CurrentWave.SetValue(battle, appliedWave - 1);
                CurrentEnemies.SetValue(battle, snapshot.Hp.Count(hp => hp > 0));
                EnemiesToNext.SetValue(battle, Definition.RemainingToAdvance(appliedWave));
            }
            for (int i = 0; i < enemies.Length; i++)
            {
                var actor = enemies[i];
                if (snapshot.Hp[i] <= 0 || actor.Health == null) continue;
                Room.ModPackCompatibility.ApplyHp(actor.Health, snapshot.Hp[i], !authority);
            }
            RefreshActors();
            appliedSnapshot = snapshot;
        }
        finally { applying = false; }
    }

    private void ApplyPendingPoses(EncounterSnapshot snapshot)
    {
        for (int i = 0; i < enemies.Length; i++)
        {
            var actor = enemies[i];
            if (snapshot.Hp[i] > 0 && poses[i] is { } pose && pose.Revision > actor.AppliedPose &&
                actor.Health != null && actor.Health.gameObject.activeInHierarchy) ApplyPose(actor, pose);
        }
        for (int remaining = enemies.Length; remaining > 0; remaining--)
        {
            int i = receivedVisualCursor;
            receivedVisualCursor = (i + 1) % enemies.Length;
            var actor = enemies[i];
            if (snapshot.Hp[i] <= 0 || visuals[i] is not { } visual || visual.Revision <= actor.AppliedVisual ||
                actor.Health == null || !actor.Health.gameObject.activeInHierarchy) continue;
            using var measurement = CombatTiming.Measure("BattleEncounter.ApplyVisual");
            actor.AppliedVisual = visual.Revision;
            ReplicaPresentation.For(actor.Health.transform).Apply(visual.Presentation);
            break;
        }
    }

    private void RefreshActors()
    {
        using var measurement = CombatTiming.MeasureWindow("BattleEncounter.RefreshActors");
        for (int i = 0; i < enemies.Length; i++)
        {
            var actor = enemies[i];
            if (actor.Health == null || actor.Health.isDead || !actor.WasAlive) continue;
            var body = actor.Body;
            bool maySimulate = authority && admitted && Definition.Enemy(i).Wave <= Math.Max(appliedWave, runningQueue) ||
                EncounterEntryRules.AllowsPreBattleSimulation(IsNativeEntryActor(i), Definition.Enemy(i).Wave, appliedWave, HasRemoteActiveFight);
            if (!maySimulate && (!actor.Frozen || Time.unscaledTime >= actor.NextSuspend))
            {
                if (!actor.Frozen) EndInterruptedEntryRoar(i);
                NativeComponentCheckpoint.SuspendChildren(actor.Health.transform);
                actor.NextSuspend = Time.unscaledTime + .25f;
                actor.Frozen = true;
            }
            else if (maySimulate && actor.Frozen)
            {
                ReplicaMotion.Release(actor.Health.transform);
                actor.Health.GetComponent<ReplicaPresentation>()?.Release();
                NativeComponentCheckpoint.ReleaseChildren(actor.Health.transform);
                if (actor.RestoredNative && body != null) body.linearVelocity = actor.ResumeVelocity;
                actor.Frozen = false;
                if (actor.RestoredNative) NativeFsmCheckpoint.RebindCallbacks(actor.Health.transform);
            }
        }
    }

    private void EndInterruptedEntryRoar(int id)
    {
        if (!IsNativeEntryActor(id)) return;
        // The entry actor can run locally before admission, even for a late visitor.
        // Freezing it suppresses the state exit that stops the camera emitter and hero stun.
        foreach (var pair in enemyMachines)
        {
            if (pair.Value != id || pair.Key.ActiveState?.Actions is not { } actions) continue;
            foreach (var action in actions)
                if (action is StartRoarEmitter roar && RoarStarted(roar)) roar.OnExit();
        }
    }

    private void FinishNative(bool quiet)
    {
        if (nativeEnding || IsComplete) return;
        // The town captain's outro calls DoEndBattle from the per-player NPC.
        if (Definition.Id == EncounterCatalog.TownAssaultId && !quiet) return;
        nativeEnding = true;
        nativeEndFinished = false;
        ClearAttacks("completion");
        NativeCombatActions.StopScopeLoops(Definition.Id);
        bool waitExtra = !quiet && Time.frameCount == (int)LastDecrementFrame.GetValue(battle);
        if (quiet)
        {
            // A cleared encounter can arrive before local entry. Run the native flag,
            // cleanup and open sequence without the final-hit camera freeze.
            var prior = NoEndSlomo.GetValue(battle);
            NoEndSlomo.SetValue(battle, true);
            try { battle!.StartCoroutine(RunEndBattle((IEnumerator)EndFromSnapshot.Invoke(battle, new object[] { false }))); }
            finally { NoEndSlomo.SetValue(battle, prior); }
        }
        else battle!.StartCoroutine(RunEndBattle((IEnumerator)EndFromSnapshot.Invoke(battle, new object[] { waitExtra })));
    }

    private IEnumerator RunEndBattle(IEnumerator routine)
    {
        try
        {
            while (routine.MoveNext()) yield return routine.Current;
        }
        finally
        {
            nativeEndFinished = true;
        }
    }

    internal bool BeforeHit(HealthManager health, HitInstance hit, out CombatPacket? request)
    {
        request = null;
        if (!enemyIds.TryGetValue(health, out int id)) return true;
        if (forwarding) return true;
        if (!admitted || state?.Phase != EncounterPhase.Fighting || Definition.Enemy(id).Wave > appliedWave || !enemies[id].WasAlive) return false;
        if (authority) return true;
        var hero = HeroController.instance;
        if (hero != null && LocalAttackOwnership.IsLocal(hit.Source))
        {
            int damage = Mathf.RoundToInt(hit.DamageDealt * hit.Multiplier);
            if (damage is >= 0 and <= 100000)
            {
                request = new CombatPacket
                {
                    Kind = CombatKind.EncounterHitRequest, Entity = (ulong)id + 1, AttackSequence = settlement.NextSequence(),
                    Damage = damage, Direction = hit.Direction,
                    Visit = visit, Epoch = epoch, Attempt = state.Attempt, EncounterId = Definition.Id
                };
            }
        }
        return false;
    }

    internal void SendPresentation(HealthManager health, HitInstance? hit, DeathCue death)
    {
        if (!room.HasSceneAudience || !CanSimulate || !enemyIds.TryGetValue(health, out int id) || published is not { Phase: EncounterPhase.Fighting } prior ||
            !prior.IsLive((ulong)id + 1)) return;
        settlement.SendPresentation(new CombatPacket
        {
            Kind = hit.HasValue ? CombatKind.EncounterImpact : CombatKind.EncounterDeathEffect,
            Entity = (ulong)id + 1, Visit = visit, Epoch = epoch, Attempt = prior.Attempt,
            EncounterId = Definition.Id
        }, health, hit, death);
    }

    internal bool BeforeDamage(HealthManager health) => !enemyIds.TryGetValue(health, out int id) ||
        authority && Definition.Enemy(id).Wave <= appliedWave && enemies[id].WasAlive;

    internal void AfterDamage(HealthManager health, HitInstance hit, int priorHp, int applied)
    {
        // Commit each accepted native hit before the next actor can overwrite
        // credit. A frame-wide HP diff cannot attribute simultaneous attackers.
        if (authority && published is { Phase: EncounterPhase.Fighting } prior &&
            enemyIds.TryGetValue(health, out int id) && (applied > 0 || health.hp < priorHp || health.isDead))
        {
            (ushort, ulong, int, uint, ulong)? credit = null;
            if (NativeHitSettlement.AttackFor(hit.Source) is { Kind: CombatKind.EncounterHit } remote &&
                remote.EncounterId == Definition.Id && remote.Epoch == epoch && remote.Attempt == prior.Attempt)
                credit = (remote.Attacker, remote.AttackerConnection, remote.AttackerVisit, remote.AttackSequence, (ulong)id + 1);
            else if (LocalAttackOwnership.IsLocal(hit.Source) && room.TryGetLocalParticipant(out var player, out var connection))
                credit = (player, connection, visit, settlement.NextSequence(), (ulong)id + 1);
            Capture(prior.Phase, appliedWave, prior.QueuedWave, credit, applied);
        }
    }

    private void ReplayHit(CombatPacket packet)
    {
        if (packet.AttackerConnection == 0 || packet.AttackerVisit <= 0) return;
        var target = enemies[(int)packet.Entity - 1].Health;
        if (target == null || !target.gameObject.activeInHierarchy || target.isDead) return;
        var attacker = (packet.AttackerConnection, packet.AttackerVisit);
        if (!hits.TryGetValue(attacker, out var window)) hits.Add(attacker, window = new AttackSequenceWindow());
        if (!window.TryAccept(packet.AttackSequence)) return;
        var source = room.Api?.ClientManager.GetPlayer(packet.Attacker)?.PlayerObject;
        if (source == null)
        {
            if (hitSource == null) hitSource = new GameObject("SilkConnect Encounter Hit") { hideFlags = HideFlags.DontSave };
            source = hitSource;
            source.transform.position = target.transform.position;
        }
        using var hitSettlement = settlement.Replay(packet, source);
        forwarding = true;
        try
        {
            SetJournalAward(target, true);
            NativeHitSettlement.ReplayEnemyHit(target, packet, source);
            hitSettlement.Complete();
        }
        finally { forwarding = false; }
    }

    private void SendPoses()
    {
        if (published is not { } snapshot) return;
        float now = Time.unscaledTime;
        bool hasAudience = room.HasSceneAudience;
        bool sendMotion = now >= nextPose;
        if (!sendMotion && !hasAudience) return;
        using var measurement = CombatTiming.Measure("BattleEncounter.SendPoses");

        uint? audience = hasAudience ? room.PresentationAudienceRevision : null;
        bool resumeCheckpoints = hasAudience && poseAudienceRevision == null;
        poseAudienceRevision = audience;
        sendMotion |= resumeCheckpoints;
        if (sendMotion) nextPose = now + (hasAudience ? .04f : .25f);

        int checkpoint = -1, visual = -1;
        for (int offset = 0; offset < enemies.Length; offset++)
        {
            int i = (visualCursor + offset) % enemies.Length;
            if (!LiveActor(snapshot, i)) continue;
            var actor = enemies[i];
            if (resumeCheckpoints) actor.NextNativeSample = 0;
            if (hasAudience)
            {
                if (now >= actor.NextNativeSample && (checkpoint < 0 || actor.NextNativeSample < enemies[checkpoint].NextNativeSample))
                    checkpoint = i;
                if (visual < 0 && (actor.VisualAudience != audience || now >= actor.NextVisualSample)) visual = i;
            }
        }

        // Two expensive Unity hierarchy captures never run together here.
        // Alternate under contention so a late entrant can receive both streams.
        bool captureCheckpoint = checkpoint >= 0 && (preferCheckpoint || visual < 0);
        string presentation = "";
        if (captureCheckpoint) visual = -1;
        else if (visual >= 0)
        {
            using var capture = CombatTiming.Measure("BattleEncounter.CaptureVisual");
            var actor = enemies[visual];
            var source = ReplicaPresentation.For(actor.Health.transform);
            if (actor.VisualAudience != audience) source.RequestKeyframe();
            presentation = source.Capture();
            actor.VisualAudience = audience;
            actor.NextVisualSample = now + .04f;
            visualCursor = (visual + 1) % enemies.Length;
            preferCheckpoint = true;
        }

        if (sendMotion)
        {
            for (int i = 0; i < enemies.Length; i++)
                if (LiveActor(snapshot, i)) SendPose(i, i == visual ? presentation : "");
        }
        else if (visual >= 0 && presentation.Length != 0) SendPose(visual, presentation);

        if (captureCheckpoint)
        {
            using var capture = CombatTiming.Measure("BattleEncounter.CaptureRecovery");
            preferCheckpoint = false;
            var actor = enemies[checkpoint];
            string prior = actor.CapturedNativeState, native = CaptureNative(actor);
            if (native.Length != 0 && native != prior)
                SendCombat(new CombatPacket { Kind = CombatKind.EncounterCheckpoint, Entity = (ulong)checkpoint + 1,
                    Revision = ++actor.Checkpoint, NativeState = native });
        }
    }

    private bool LiveActor(EncounterSnapshot snapshot, int index) => snapshot.IsLive((ulong)index + 1) &&
        enemies[index].Health != null && enemies[index].Health.gameObject.activeInHierarchy;

    private void SendPose(int index, string presentation)
    {
        var actor = enemies[index];
        var transform = actor.Health.transform;
        var position = transform.position;
        var velocity = actor.Body != null ? actor.Body.linearVelocity : Vector2.zero;
        SendCombat(new CombatPacket
        {
            Kind = CombatKind.EncounterPose, Entity = (ulong)index + 1, Revision = ++poseSequence,
            X = position.x, Y = position.y, VelocityX = velocity.x, VelocityY = velocity.y,
            Facing = transform.localScale.x < 0 ? -1 : 1, Presentation = presentation
        });
    }

    private static string CaptureNative(Enemy actor)
    {
        if (Time.unscaledTime < actor.NextNativeSample) return actor.CapturedNativeState;
        actor.NextNativeSample = Time.unscaledTime + 1.5f;
        var data = NativeFsmCheckpoint.Capture(actor.Health.transform);
        string text = data.ToString(Newtonsoft.Json.Formatting.None);
        actor.CapturedNativeState = text.Length <= 65536 ? text : new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject
        { ["unavailable"] = "Native checkpoint exceeds 65536 characters; promotion requires an adapter." }).ToString(Newtonsoft.Json.Formatting.None);
        return actor.CapturedNativeState;
    }
    private bool PrepareNativePromotion()
    {
        if (state == null) return false;
        bool complete = true;
        float elapsed = promotionStartedAt >= 0f ? Math.Max(0f, Time.unscaledTime - promotionStartedAt) : 0f;
        bool fallbackMissing = PromotionBarrierRules.CanFallbackMissingCheckpoint(elapsed, hasPendingWork: false);
        bool fallbackFailure = PromotionBarrierRules.CanFallbackRestoreFailure(elapsed);
        for (int i = 0; i < enemies.Length; i++)
        {
            var actor = enemies[i];
            if (state.Hp[i] <= 0 || actor.RestoredNative) continue;
            // A live ledger slot cannot be silently omitted from the promotion
            // barrier while its native instance is still loading or activating.
            if (actor.Health == null || !actor.Health.gameObject.activeInHierarchy)
            {
                if (fallbackFailure)
                {
                    if (actor.RestoreError != "fallback")
                    {
                        log($"[encounter] checkpoint-fallback id={Definition.Id} entity={i + 1} epoch={epoch} reason=Inactive actor.");
                        actor.RestoreError = "fallback";
                    }
                    continue;
                }
                complete = false;
                continue;
            }
            if (poses[i] == null)
            {
                if (fallbackMissing)
                {
                    if (actor.RestoreError != "fallback")
                    {
                        log($"[encounter] checkpoint-fallback id={Definition.Id} entity={i + 1} epoch={epoch} reason=Missing encounter pose.");
                        actor.RestoreError = "fallback";
                    }
                    continue;
                }
                complete = false;
                continue;
            }
            if (Time.unscaledTime < actor.NextNativeRestore) { complete = false; continue; }
            actor.NextNativeRestore = Time.unscaledTime + .2f;
            string error = "";
            if (actor.NativeState.Length == 0 || !NativeFsmCheckpoint.Restore(actor.Health.transform,
                actor.NativeState, out error))
            {
                bool missing = actor.NativeState.Length == 0;
                string reason = missing ? "Missing encounter native checkpoint." : error;
                if (missing ? fallbackMissing : fallbackFailure)
                {
                    if (actor.RestoreError != "fallback")
                    {
                        log($"[encounter] checkpoint-fallback id={Definition.Id} entity={i + 1} epoch={epoch} reason={reason}");
                        actor.RestoreError = "fallback";
                    }
                    continue;
                }
                complete = false;
                if (actor.RestoreError != reason) log($"[encounter] checkpoint-wait id={Definition.Id} entity={i + 1} reason={reason}");
                actor.RestoreError = reason;
                continue;
            }
            actor.RestoredNative = true; actor.RestoreError = "";
            log($"[encounter] checkpoint-restored id={Definition.Id} entity={i + 1} epoch={epoch}");
        }
        return complete;
    }

    private void ApplyPose(Enemy actor, CombatPacket pose)
    {
        if (pose.Revision <= actor.AppliedPose) return;
        actor.AppliedPose = pose.Revision;
        if (actor.Checkpoint == 0 && pose.HasNativeState && actor.NativeState.Length == 0) actor.NativeState = pose.NativeState;
        actor.ResumeVelocity = new Vector2(pose.VelocityX, pose.VelocityY);
        var transform = actor.Health.transform;
        var motion = ReplicaMotion.For(transform);
        if (EncounterCatalog.IsHulkEncounter(Definition.Id) && IsPirateHulk(actor.Health))
            motion.UseKelpMesh();
        motion.Push(new Vector3(pose.X, pose.Y, transform.position.z));
        motion.ApplyPoseFacing(pose.Facing);
        PerformanceTrace.AppliedSync(13, pose.PoseQueuedAt);
    }

    private void Send(CombatKind kind, EncounterSnapshot? snapshot = null) =>
        SendCombat(new CombatPacket { Kind = kind, Encounter = snapshot });

    private void SendCombat(CombatPacket packet)
    {
        packet.EncounterId = Definition.Id;
        packet.Visit = visit;
        packet.Epoch = epoch;
        packet.Attempt = state?.Attempt ?? 0;
        room.SendCombat(packet);
    }

    private static bool IsPirateHulk(HealthManager health) => health.name is "Bay Pirate Hulk" or "Bay Pirate Hulk Kelp Variant";

    internal void Reset()
    {
        StopQueue();
        ClearAttacks("visit");
        if (hitSource != null) UnityEngine.Object.Destroy(hitSource);
        foreach (var actor in enemies)
        {
            if (actor?.Health == null) continue;
            RapidAttackIsolation.Forget(actor.Health);
            var target = actor.Health.transform;
            if (EncounterCatalog.IsHulkEncounter(Definition.Id) && IsPirateHulk(actor.Health))
                ReplicaMotion.Release(target);
            NativeFsmCheckpoint.Forget(target);
            if (actor.Frozen) NativeComponentCheckpoint.ReleaseChildren(target);
        }
        hitSource = null;
        battle = null;
        waves = null;
        wakeTrigger = childStartTrigger = null;
        hasOwnTriggerCollider = townCaptainDefeated = false;
        awaitingActivation = null;
        entryAlertMachine = null;
        controllerEntryRange = null;
        controllerWakeMachine = null;
        kelpInspectMachine = null;
        kelpInspectPrompt = null;
        entryAlertRanges = Array.Empty<AlertRange>();
        entryAnchors = Array.Empty<Vector2>();
        entryAlertSeen = false;
        Array.Clear(nativeEntryActors, 0, nativeEntryActors.Length);
        enemyIds.Clear();
        enemyMachines.Clear();
        gateMachines.Clear();
        roofExit = null;
        gateColliders = Array.Empty<Collider2D>();
        Array.Clear(enemies, 0, enemies.Length);
        Array.Clear(poses, 0, poses.Length);
        Array.Clear(visuals, 0, visuals.Length);
        hits.Clear();
        epoch = 0;
        visit = 0;
        appliedWave = 0;
        attackSequence = poseSequence = 0;
        state = published = appliedSnapshot = null;
        futureSnapshot = null;
        lastBindFailure = null;
        BindingChecked = checkedCompletionObjects = finishedCarmelitaChallenge = false;
        hasBaseline = entryRequested = admitted = dead = authority = pendingOwner = sentReady = nativeStarted = nativeEnding = nativeEndFinished = false;
        poseAudienceRevision = null;
        visualCursor = receivedVisualCursor = 0;
        preferCheckpoint = true;
        nextPose = nextRequest = 0;
        promotionStartedAt = -1f;
    }
}
#endif
