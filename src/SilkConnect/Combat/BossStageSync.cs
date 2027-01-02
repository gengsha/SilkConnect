#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

// Event-driven signal-only synchronization for dynamic Boss/gauntlet stage objects
// (41/47 Bosses), dynamic terrain colliders (20/47 Bosses), reward pickups, and
// out-of-subtree telegraph VFX (PlayParticleEmitter*, SetParticleEmission*,
// FadeNestedFadeGroup*, FadeGroupUp/Down).
// Zero per-frame hierarchy polling: authoritative PlayMaker actions emit compact
// WorldAuxKind.StageState signals and peers replay native Unity VFX locally.
internal static class BossStageSync
{
    internal const byte StageActive = 1;
    internal const byte StageCollider = 3;
    internal const byte StageRenderer = 4;
    internal const byte StageParticlePlay = 5;
    internal const byte StageParticleStop = 6;
    internal const byte StageParticleEmission = 7;
    internal const byte StageParticleChildrenPlay = 8;
    internal const byte StageParticleChildrenStop = 9;
    internal const byte StageParticleChildrenEmission = 10;
    internal const byte StageFadeGroup = 11;

    private const string BeastflyPlatforms = BossOutcomeRules.BeastflyRoot + "Lava Plats[0]/";
    private const string SongGolemLavaPlatforms = "Boss Scene[0]/Lava Plats[0]/";
    private const string SongGolemFloorBreak = "Break";
    private const string SongGolemFloorReformAntic = "Reform Antic";
    private const float MaxSongGolemFloorWait = 10f;
    private static readonly AccessTools.FieldRef<Wait, float> WaitTimer =
        AccessTools.FieldRefAccess<Wait, float>("timer");
    private static readonly AccessTools.FieldRef<Wait, float> WaitStart =
        AccessTools.FieldRefAccess<Wait, float>("startTime");
    private static readonly List<(PlayMakerFSM Floor, string Path)> timedSongGolemFloors = new();
    private static float nextTimedFloorSample;
    private const string BlueAngelSplash = CombatCatalog.BlueAngelPath + "/Splash Particles[0]";
    private const string BlueAngelBattleGrade = CombatCatalog.BlueAngelRoot + "/GradeMarker Battle[0]";

    private static Action<WorldAuxPacket>? sendPacket;
    private static Action<string>? log;
    private static bool installed, replaying;
    private static uint sequence;
    private static int loggedVfxInVisit;

    private static Type? nestedFadeBaseType;
    private static MethodInfo? nestedFadeToMethod;
    private static readonly Dictionary<Type, (FieldInfo? Target, FieldInfo? Alpha, FieldInfo? Time)> nestedFadeFields = new();

    private sealed class StageMeta
    {
        internal int SceneHandle;
        internal bool Eligible;
        internal bool RewardPickup;
        internal string Path = "";
    }

    private static readonly ConditionalWeakTable<GameObject, StageMeta> metaCache = new();
    private static readonly Dictionary<string, (bool State, float X, float Y, float Extra)> lastSent = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, float> lastPulseSent = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Transform?> resolvedTargets = new(StringComparer.Ordinal);
    private static readonly List<GameObject> rootScanBuffer = new();

    internal static void Install(Harmony harmony, Action<WorldAuxPacket> send, Action<string>? logger = null)
    {
        sendPacket = send;
        log = logger;
        if (installed) return;
        installed = true;

        PatchMethod(harmony, typeof(ActivateGameObject), "DoActivateGameObject", nameof(AfterActivateGameObject));
        PatchMethod(harmony, typeof(ActivateGameObject), "OnExit", nameof(AfterActivateGameObjectExit));
        PatchMethod(harmony, typeof(ActivateGameObjectDelay), "DoActivateGameObject", nameof(AfterActivateGameObjectDelay));
        PatchMethod(harmony, typeof(ActivateGameObjectDelay), "OnExit", nameof(AfterActivateGameObjectDelayExit));
        PatchMethod(harmony, typeof(HutongGames.PlayMaker.Actions.ActivateAllChildren), "OnEnter", nameof(AfterActivateAllChildren));
        PatchMethod(harmony, typeof(SetCollider), "OnEnter", nameof(AfterSetCollider));
        PatchMethod(harmony, typeof(SetCollider), "OnExit", nameof(AfterSetColliderExit));
        PatchMethod(harmony, typeof(SetMeshRenderer), "OnEnter", nameof(AfterSetMeshRenderer));

        // Signal-only telegraph particle emitters (outside bound actor subtrees).
        PatchMethod(harmony, typeof(PlayParticleEmitter), "OnEnter", nameof(AfterPlayParticleEmitter));
        PatchMethod(harmony, typeof(PlayParticleEmitterInState), "OnEnter", nameof(AfterPlayParticleEmitterInStateEnter));
        PatchMethod(harmony, typeof(PlayParticleEmitterInState), "OnExit", nameof(AfterPlayParticleEmitterInStateExit));
        PatchMethod(harmony, typeof(PlayParticleEmitterChildren), "OnEnter", nameof(AfterPlayParticleEmitterChildrenEnter));
        PatchMethod(harmony, typeof(PlayParticleEmitterChildren), "OnExit", nameof(AfterPlayParticleEmitterChildrenExit));
        PatchMethod(harmony, typeof(StopParticleEmittersInChildren), "OnEnter", nameof(AfterStopParticleEmittersInChildren));
        PatchMethod(harmony, typeof(StopParticleEmitter), "OnEnter", nameof(AfterStopParticleEmitter));
        PatchMethod(harmony, typeof(SetParticleEmission), "OnEnter", nameof(AfterSetParticleEmission));
        PatchMethod(harmony, typeof(SetParticleEmission), "OnExit", nameof(AfterSetParticleEmissionExit));
        PatchMethod(harmony, typeof(Gate), nameof(Gate.Open), nameof(AfterGateOpen));
        PatchMethod(harmony, typeof(SetParticleEmissionChildren), "DoAction", nameof(AfterSetParticleEmissionChildren));
        PatchMethod(harmony, typeof(SetParticleEmissionChildren), "OnExit", nameof(AfterSetParticleEmissionChildrenExit));

        // Signal-only fade groups (NestedFadeGroup V1/V2/V3 via cached reflection + legacy FadeGroupUp/Down).
        nestedFadeBaseType = AccessTools.TypeByName("TeamCherry.NestedFadeGroup.NestedFadeGroupBase");
        if (nestedFadeBaseType != null)
        {
            nestedFadeToMethod = AccessTools.Method(nestedFadeBaseType, "FadeTo", new[]
            {
                typeof(float), typeof(float), typeof(AnimationCurve), typeof(bool), typeof(Action<bool>)
            });
            foreach (string actionName in new[]
            {
                "HutongGames.PlayMaker.Actions.FadeNestedFadeGroup",
                "HutongGames.PlayMaker.Actions.FadeNestedFadeGroupV2",
                "HutongGames.PlayMaker.Actions.FadeNestedFadeGroupV3"
            })
            {
                if (AccessTools.TypeByName(actionName) is { } actionType &&
                    AccessTools.Method(actionType, "OnEnter", Type.EmptyTypes) is { } onEnter)
                {
                    nestedFadeFields[actionType] = (
                        AccessTools.Field(actionType, "Target"),
                        AccessTools.Field(actionType, "ToAlpha"),
                        AccessTools.Field(actionType, "FadeTime")
                    );
                    harmony.Patch(onEnter, postfix: new HarmonyMethod(typeof(BossStageSync), nameof(AfterFadeNestedFadeGroup)));
                }
            }
        }
        PatchMethod(harmony, typeof(FadeGroupUp), "OnEnter", nameof(AfterFadeGroupUp));
        PatchMethod(harmony, typeof(FadeGroupDown), "OnEnter", nameof(AfterFadeGroupDown));
    }

    private static void PatchMethod(Harmony harmony, Type type, string methodName, string postfixName)
    {
        if (AccessTools.Method(type, methodName, Type.EmptyTypes) is { } method)
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(BossStageSync), postfixName));
    }

    internal static void Reset()
    {
        NativeStageSync.Reset();
        timedSongGolemFloors.Clear();
        nextTimedFloorSample = 0f;
        lastSent.Clear();
        lastPulseSent.Clear();
        resolvedTargets.Clear();
        loggedVfxInVisit = 0;
    }

    private static void AfterActivateGameObject(ActivateGameObject __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target == null) return;
        CogDancerStage.ObserveDebris(__instance, target);
        ObserveState(__instance.Owner, target, StageActive, target.activeSelf, includePose: true);
    }

    private static void AfterActivateGameObjectExit(ActivateGameObject __instance)
    {
        if (replaying || __instance == null || !__instance.resetOnExit) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null) ObserveState(__instance.Owner, target, StageActive, target.activeSelf, includePose: true);
    }

    private static void AfterActivateGameObjectDelay(ActivateGameObjectDelay __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null) ObserveState(__instance.Owner, target, StageActive, target.activeSelf, includePose: true);
    }

    private static void AfterActivateGameObjectDelayExit(ActivateGameObjectDelay __instance)
    {
        if (replaying || __instance == null || !__instance.resetOnExit) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null) ObserveState(__instance.Owner, target, StageActive, target.activeSelf, includePose: true);
    }

    private static void AfterActivateAllChildren(HutongGames.PlayMaker.Actions.ActivateAllChildren __instance)
    {
        if (replaying || __instance?.gameObject == null || __instance.gameObject.Value == null) return;
        var parent = __instance.gameObject.Value.transform;
        int limit = Math.Min(parent.childCount, 24);
        for (int i = 0; i < limit; i++)
        {
            var child = parent.GetChild(i).gameObject;
            ObserveState(__instance.Owner, child, StageActive, child.activeSelf, includePose: false);
        }
    }

    private static void AfterSetCollider(SetCollider __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null && target.GetComponent<Collider2D>() is { } col)
            ObserveState(__instance.Owner, target, StageCollider, col.enabled, includePose: false,
                brokenFloor: !col.enabled && target == __instance.Owner &&
                    target.scene.name is SongGolemRocks.Scene or BossOutcomeRules.BeastflyAdditive &&
                    __instance.State.Name == SongGolemFloorBreak && __instance.Fsm?.Owner is PlayMakerFSM floor &&
                    floor.FsmName == "Control" ? floor : null);
    }

    private static void AfterSetColliderExit(SetCollider __instance)
    {
        if (replaying || __instance == null || !__instance.resetOnExit) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null && target.GetComponent<Collider2D>() is { } col)
            ObserveState(__instance.Owner, target, StageCollider, col.enabled, includePose: false);
    }

    private static void AfterSetMeshRenderer(SetMeshRenderer __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null && target.GetComponent<MeshRenderer>() is { } mr)
            ObserveState(__instance.Owner, target, StageRenderer, mr.enabled, includePose: false);
    }

    private static void AfterPlayParticleEmitter(PlayParticleEmitter __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target == null) return;
        int emitCount = __instance.emit != null ? __instance.emit.Value : 0;
        ObserveParticlePulse(__instance.Owner, target, StageParticlePlay, emitCount, __instance.resetIfPlaying);
    }

    private static void AfterPlayParticleEmitterInStateEnter(PlayParticleEmitterInState __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null) ObserveParticlePulse(__instance.Owner, target, StageParticlePlay, 0, resetIfPlaying: false);
    }

    private static void AfterPlayParticleEmitterInStateExit(PlayParticleEmitterInState __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null) ObserveParticlePulse(__instance.Owner, target, StageParticleStop, 0, resetIfPlaying: false);
    }

    private static void AfterPlayParticleEmitterChildrenEnter(PlayParticleEmitterChildren __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null) ObserveParticlePulse(__instance.Owner, target, StageParticleChildrenPlay, 0, __instance.resetTimeIfPlaying);
    }

    private static void AfterPlayParticleEmitterChildrenExit(PlayParticleEmitterChildren __instance)
    {
        if (replaying || __instance == null || !__instance.stopOnStateExit) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null) ObserveParticlePulse(__instance.Owner, target, StageParticleChildrenStop, 0, resetIfPlaying: false);
    }

    private static void AfterStopParticleEmittersInChildren(StopParticleEmittersInChildren __instance)
    {
        if (replaying || __instance?.gameObject == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null) ObserveParticlePulse(__instance.Owner, target, StageParticleChildrenStop, 0, resetIfPlaying: false);
    }

    private static void AfterStopParticleEmitter(StopParticleEmitter __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null) ObserveParticlePulse(__instance.Owner, target, StageParticleStop, 0, resetIfPlaying: false);
    }

    private static void AfterSetParticleEmission(SetParticleEmission __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null && target.GetComponent<ParticleSystem>() is { } ps)
            ObserveState(__instance.Owner, target, StageParticleEmission, ps.emission.enabled, includePose: true);
    }

    private static void AfterSetParticleEmissionExit(SetParticleEmission __instance)
    {
        if (replaying || __instance == null || !__instance.resetOnExit) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        if (target != null && target.GetComponent<ParticleSystem>() is { } ps)
            ObserveState(__instance.Owner, target, StageParticleEmission, ps.emission.enabled, includePose: true);
    }

    private static void AfterSetParticleEmissionChildren(SetParticleEmissionChildren __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.Target);
        if (target == null) return;
        bool enable = __instance.SetEmission != null && __instance.SetEmission.Value;
        ObserveState(__instance.Owner, target, StageParticleChildrenEmission, enable, includePose: true);
    }

    private static void AfterSetParticleEmissionChildrenExit(SetParticleEmissionChildren __instance)
    {
        if (replaying || __instance == null || !__instance.stopOnExit) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.Target);
        if (target != null) ObserveState(__instance.Owner, target, StageParticleChildrenEmission, false, includePose: false);
    }

    private static void AfterFadeNestedFadeGroup(FsmStateAction __instance)
    {
        if (replaying || __instance == null || !nestedFadeFields.TryGetValue(__instance.GetType(), out var fields)) return;
        if (fields.Target?.GetValue(__instance) is not FsmOwnerDefault ownerDefault) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(ownerDefault);
        if (target == null) return;
        float toAlpha = (fields.Alpha?.GetValue(__instance) as FsmFloat)?.Value ?? 1f;
        float fadeTime = (fields.Time?.GetValue(__instance) as FsmFloat)?.Value ?? 0f;
        ObserveFade(__instance.Owner, target, toAlpha, fadeTime, legacyFadeGroup: false, fast: false);
    }

    private static void AfterFadeGroupUp(FadeGroupUp __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.target);
        if (target != null) ObserveFade(__instance.Owner, target, 1f, 0f, legacyFadeGroup: true, fast: false);
    }

    private static void AfterFadeGroupDown(FadeGroupDown __instance)
    {
        if (replaying || __instance == null) return;
        var target = __instance.Fsm?.GetOwnerDefaultTarget(__instance.target);
        if (target != null) ObserveFade(__instance.Owner, target, 0f, 0f, legacyFadeGroup: true, fast: __instance.fast != null && __instance.fast.Value);
    }

    private static void ObserveParticlePulse(GameObject? source, GameObject target, byte subtype, int emitCount, bool resetIfPlaying)
    {
        if (sendPacket == null || target == null || !target.scene.IsValid() ||
            BossOutcomeSync.IsLocalAftermathEffect(source) && BossOutcomeSync.IsLocalAftermathEffect(target)) return;
        if (!WorldCombat.TrySceneCueContext(source, out var packet)) return;
        var meta = GetStageMeta(target);
        bool kelpBossParticle = IsParticlePulse(subtype) &&
            EncounterCatalog.IsHulkParticle(packet.Scene, packet.Scope, CombatSceneObjects.PathOf(target.transform));
        string path = kelpBossParticle ? CombatSceneObjects.PathOf(target.transform) : meta.Path;
        if ((!meta.Eligible && !kelpBossParticle) || meta.RewardPickup) return;
        if (packet.Scope == 0 && !BossOutcomeSync.IsBossScene(packet.Scene)) return;

        if (path.Length == 0 || path.Length > 256) return;

        string pulseKey = subtype + "|" + path;
        float now = Time.unscaledTime;
        if (lastPulseSent.TryGetValue(pulseKey, out float prevTime) && now - prevTime < .05f) return;
        if (lastPulseSent.Count >= 256 && !lastPulseSent.ContainsKey(pulseKey)) return;
        lastPulseSent[pulseKey] = now;

        bool includePose = !kelpBossParticle && path != BlueAngelSplash && (subtype is StageParticlePlay or StageParticleChildrenPlay);
        packet.Kind = WorldAuxKind.StageState;
        packet.Outcome = subtype;
        packet.Prefab = path;
        packet.PersistentDrop = resetIfPlaying;
        packet.SemiPersistent = includePose;
        packet.ScaleX = Mathf.Clamp(emitCount, 0, 100);
        packet.ScaleY = 1f;
        if (includePose)
        {
            var pos = target.transform.position;
            packet.X = pos.x; packet.Y = pos.y; packet.Z = pos.z;
            packet.Angle = target.transform.eulerAngles.z;
        }
        packet.Sequence = checked(++sequence);
        packet.Id = Guid.NewGuid().ToString("N");
        sendPacket(packet);
    }

    private static void ObserveFade(GameObject? source, GameObject target, float toAlpha, float fadeTime, bool legacyFadeGroup, bool fast)
    {
        if (sendPacket == null || target == null || !target.scene.IsValid()) return;
        if (!WorldCombat.TrySceneCueContext(source, out var packet)) return;
        var meta = GetStageMeta(target);
        if (!meta.Eligible || meta.RewardPickup) return;
        if (packet.Scope == 0 && !BossOutcomeSync.IsBossScene(packet.Scene)) return;

        string path = meta.Path;
        if (path.Length == 0 || path.Length > 256) return;

        float clampedAlpha = Mathf.Clamp01(toAlpha);
        float clampedTime = Mathf.Clamp(fadeTime, 0f, 30f);
        string stateKey = StageFadeGroup + "|" + path;
        if (lastSent.TryGetValue(stateKey, out var prior) && prior.State == legacyFadeGroup &&
            Math.Abs(prior.Extra - clampedAlpha) < .01f && Math.Abs(prior.X - clampedTime) < .05f)
            return;
        if (lastSent.Count >= 256 && !lastSent.ContainsKey(stateKey)) return;
        lastSent[stateKey] = (legacyFadeGroup, clampedTime, 0f, clampedAlpha);

        packet.Kind = WorldAuxKind.StageState;
        packet.Outcome = StageFadeGroup;
        packet.Prefab = path;
        packet.PersistentDrop = legacyFadeGroup;
        packet.SemiPersistent = fast;
        packet.ScaleX = clampedAlpha;
        packet.ScaleY = clampedTime;
        packet.Sequence = checked(++sequence);
        packet.Id = Guid.NewGuid().ToString("N");
        sendPacket(packet);
    }

    private static bool IsParticlePulse(byte subtype) => subtype is StageParticlePlay or StageParticleStop;

    internal static bool IsHulkParticle(Transform target)
    {
        if (target.name is not ("Pt Run" or "Pt Tele Antic")) return false;
        string scene = target.gameObject.scene.name;
        string path = CombatSceneObjects.PathOf(target);
        return EncounterCatalog.IsHulkParticle(scene, 0, path) ||
            EncounterCatalog.IsHulkParticle(scene, EncounterCatalog.KelpPirateCrewId, path) ||
            EncounterCatalog.IsHulkParticle(scene, EncounterCatalog.FortHulkId, path) ||
            EncounterCatalog.IsHulkParticle(scene, EncounterCatalog.ArmadaBId, path);
    }

    private static void ObserveState(GameObject? source, GameObject target, byte subtype, bool enabled, bool includePose,
        PlayMakerFSM? brokenFloor = null)
    {
        if (sendPacket == null || target == null || !target.scene.IsValid()) return;
        if (subtype is StageParticleEmission or StageParticleChildrenEmission &&
            BossOutcomeSync.IsLocalAftermathEffect(source) && BossOutcomeSync.IsLocalAftermathEffect(target)) return;
        if (!WorldCombat.TrySceneCueContext(source, out var packet)) return;
        var meta = GetStageMeta(target);
        if (!meta.Eligible) return;
        if (!meta.RewardPickup && packet.Scope == 0 && !BossOutcomeSync.IsBossScene(packet.Scene)) return;
        // For Boss/gauntlet reward pickups (non-quest CollectableItemPickup or their wrapper
        // chunks), only forward one-way activation so collecting on Host never hides Guest's
        // independent local pickup.
        if (meta.RewardPickup && (subtype != StageActive || !enabled)) return;

        string path = meta.Path;
        if (path.Length == 0 || path.Length > 256 || path == BlueAngelSplash) return;

        var pos = target.transform.position;
        string stateKey = subtype + "|" + path;
        float nativeBreak = 0f;
        if (brokenFloor != null && IsSongGolemFloor(packet.Scene, packet.Scope, path))
        {
            nativeBreak = 1f;
            TrackSongGolemFloor(brokenFloor, path);
        }
        if (lastSent.TryGetValue(stateKey, out var prior) && prior.State == enabled && prior.Extra == nativeBreak &&
            (!includePose || (Math.Abs(prior.X - pos.x) < .05f && Math.Abs(prior.Y - pos.y) < .05f)))
            return;

        if (lastSent.Count >= 256 && !lastSent.ContainsKey(stateKey)) return;
        lastSent[stateKey] = (enabled, pos.x, pos.y, nativeBreak);

        packet.Kind = WorldAuxKind.StageState;
        packet.Outcome = subtype;
        packet.Prefab = path;
        if (nativeBreak != 0f) packet.Item = SongGolemFloorBreak;
        packet.PersistentDrop = enabled;
        packet.SemiPersistent = includePose;
        if (includePose)
        {
            packet.X = pos.x; packet.Y = pos.y; packet.Z = pos.z;
            packet.Angle = target.transform.eulerAngles.z;
        }
        packet.Sequence = checked(++sequence);
        packet.Id = Guid.NewGuid().ToString("N");
        sendPacket(packet);
    }

    private static StageMeta GetStageMeta(GameObject target)
    {
        int handle = target.scene.handle;
        if (metaCache.TryGetValue(target, out var meta) && meta.SceneHandle == handle) return meta;
        bool eligible = ComputeEligibleStageObject(target, out bool rewardPickup);
        string path = eligible ? NativeChildOwnership.AuthoredStagePathOf(target.transform) : "";
        if (!eligible && target.scene.name == CombatCatalog.BlueAngelScene && (target.name is "Splash Particles" or "GradeMarker Battle"))
        {
            path = NativeChildOwnership.AuthoredStagePathOf(target.transform);
            eligible = path is BlueAngelSplash or BlueAngelBattleGrade;
        }
        if (eligible && IsLocalPresentation(target.scene.name, path))
            eligible = false;
        if (meta == null)
        {
            meta = new StageMeta();
            metaCache.Add(target, meta);
        }
        meta.SceneHandle = handle;
        meta.Eligible = eligible;
        meta.RewardPickup = rewardPickup;
        meta.Path = path;
        return meta;
    }

    private static bool IsSongGolemFloor(string scene, ushort scope, string path)
    {
        string floorPrefix = path.StartsWith(BeastflyPlatforms, StringComparison.Ordinal)
            ? BeastflyPlatforms + "Song Golem Floor" : SongGolemLavaPlatforms + "Song Golem Floor";
        return scene == SongGolemRocks.Scene && scope == 0 && path.StartsWith(floorPrefix, StringComparison.Ordinal) &&
            path.AsSpan(floorPrefix.Length).IndexOf('/') < 0;
    }

    internal static bool IsTimedSongGolemFloor(WorldAuxPacket packet) =>
        packet.Kind == WorldAuxKind.StageState && packet.Outcome == StageCollider && packet.SemiPersistent &&
        !packet.PersistentDrop && packet.Item is SongGolemFloorBreak or SongGolemFloorReformAntic &&
        packet.X is >= 0f and <= MaxSongGolemFloorWait && IsSongGolemFloor(packet.Scene, packet.Scope, packet.Prefab);

    private static Wait? ActiveSongGolemFloorWait(PlayMakerFSM floor) =>
        floor.Fsm.ActiveState is { Name: SongGolemFloorBreak or SongGolemFloorReformAntic } state
            ? Array.Find(state.Actions, action => action is Wait) as Wait : null;

    private static void TrackSongGolemFloor(PlayMakerFSM floor, string path)
    {
        if (!timedSongGolemFloors.Contains((floor, path))) timedSongGolemFloors.Add((floor, path));
    }

    internal static void SampleSongGolemFloors()
    {
        if (timedSongGolemFloors.Count == 0 || sendPacket == null || Time.unscaledTime < nextTimedFloorSample ||
            !WorldCombat.TryNativeStageContext(SongGolemRocks.Scene, 0, out var context)) return;
        nextTimedFloorSample = Time.unscaledTime + .2f;
        for (int i = timedSongGolemFloors.Count - 1; i >= 0; i--)
        {
            var (floor, path) = timedSongGolemFloors[i];
            if (floor == null || !floor.isActiveAndEnabled || ActiveSongGolemFloorWait(floor) is not { } wait)
            {
                timedSongGolemFloors.RemoveAt(i);
                continue;
            }
            float elapsed = wait.realTime ? FsmTime.RealtimeSinceStartup - WaitStart(wait) : WaitTimer(wait);
            var packet = context.Copy();
            packet.Kind = WorldAuxKind.StageState;
            packet.Outcome = StageCollider;
            packet.Prefab = path;
            packet.Item = floor.ActiveStateName;
            packet.SemiPersistent = true;
            packet.X = Mathf.Clamp(wait.time.Value - elapsed, 0f, MaxSongGolemFloorWait);
            packet.Sequence = checked(++sequence);
            packet.Id = Guid.NewGuid().ToString("N");
            sendPacket(packet);
        }
    }

    private static void RestoreSongGolemFloorTimer(PlayMakerFSM floor, WorldAuxPacket packet)
    {
        if (floor.ActiveStateName == "Invincible") return;
        // Reform Antic assumes Break already disabled the collider.
        if (packet.Item == SongGolemFloorReformAntic && floor.GetComponent<Collider2D>() is { } collider)
            collider.enabled = false;
        if (floor.ActiveStateName != packet.Item) floor.SetState(packet.Item);
        if (ActiveSongGolemFloorWait(floor) is not { } wait) return;
        float duration = wait.time.Value;
        float elapsed = Mathf.Max(0f, duration - packet.X);
        WaitTimer(wait) = elapsed;
        if (wait.realTime) WaitStart(wait) = FsmTime.RealtimeSinceStartup - elapsed;
        TrackSongGolemFloor(floor, packet.Prefab);
        if (TestRuntime.IsRoomTest)
            log?.Invoke(FormattableString.Invariant($"[song-golem-floor] restored state={packet.Item} remaining={packet.X:F3} duration={duration:F3} path={packet.Prefab}"));
    }

    private static bool IsLocalPresentation(string scene, string path) =>
        SilkMotherIntro.OwnsPresentation(scene, path) || SilkMotherWeb.OwnsPresentation(scene, path) ||
        SilkMotherPresentation.OwnsRubble(scene, path) || CarmelitaPresentation.OwnsChallenge(scene, path) ||
        // Inspection waits for its own Bind Thread animation to finish.
        (scene == "Slab_10b" && path.StartsWith("Shrine First Weaver[0]/", StringComparison.Ordinal)) ||
        // Only the local quest branch may enable the upgrade pickup.
        (scene == NativeStageSync.TrobbioScene && path.StartsWith("Grand Stage Scene[0]/Boss Scene TormentedTrobbio[0]/Item Spawn[0]", StringComparison.Ordinal)) ||
        // The clash doubles and skill sequence belong to the local player.
        (scene == BossOutcomeRules.PhantomScene && path.StartsWith("Boss Scene[0]/DC Parent[0]", StringComparison.Ordinal)) ||
        // A peer may still be waiting for its own additive platforms. Never remove its floor remotely.
        (scene == SongGolemRocks.Scene && path == "Boss Scene[0]/Lava Plats[0]" && PlayerData.instance?.defeatedSongGolem == true) ||
        // The safety platform follows this player's lava death and recovery.
        (scene == SongGolemRocks.Scene && path == SongGolemLavaPlatforms + "Hazard Saver[0]") ||
        (scene is SongGolemRocks.Scene or BossOutcomeRules.BeastflyAdditive &&
            (path == BeastflyPlatforms + "Hazard Saver[0]" ||
             path.StartsWith(BossOutcomeRules.BeastflyRoot + "Beastfly States[0]/Defeated[0]", StringComparison.Ordinal))) ||
        // Bind hides this actor before the same-scene reload. Replaying that state strands the return animation.
        (scene == EncounterCatalog.FortHulkScene && path == "Crest Get Shrine[0]/Crest Get Hornet[0]") ||
        // Bell Eater plays the authored wall, camera, and rescue sequences on each client.
        (scene == NativeStageSync.BellEaterScene && path.StartsWith(NativeStageSync.BellEaterRoot, StringComparison.Ordinal));

    private static bool ComputeEligibleStageObject(GameObject target, out bool rewardPickup)
    {
        rewardPickup = false;
        if (HeroController.UnsafeInstance is { } hero &&
            (target == hero.gameObject || target.transform.IsChildOf(hero.transform)))
            return false;
        if (WorldCombat.IsLocalBossNode(target.transform) || WorldCombat.IsOwnedByBoundActor(target.transform) ||
            WorldCombat.IsPerPlayerAftermathNode(target.transform))
            return false;
        if (target.GetComponent<HealthManager>() != null ||
            target.GetComponent<BattleWave>() != null ||
            target.GetComponent<CameraLockArea>() != null ||
            target.GetComponent<TransitionPoint>() != null)
            return false;
        // Non-quest scene-placed Boss/gauntlet reward pickups (tools, relics, crests, etc.).
        // Quest-capped drops remain owned by WorldAuxRuntime.
        if (target.GetComponent<CollectableItemPickup>() is { } directPickup)
        {
            if (WorldAuxRuntime.IsQuestCappedPickup(directPickup)) return false;
            rewardPickup = true;
            return true;
        }
        // Skip ALL battle gates, doors, and entry hatches (both BG Control and non-BG gates
        // such as Threaded Bell Gate, Flower Gate, Big Battle Gate, Great Gate, Pipe_Vent_Hatch)
        // so Host entering a Boss arena can never remotely slam a gate shut on a latecomer.
        if (IsGateOrEntryBarrier(target.transform)) return false;
        // Direct gameplay-visible collision, hazard, rendering, particle, or fade surface.
        if (target.GetComponent<DamageHero>() != null ||
            target.GetComponent<Collider2D>() != null ||
            target.GetComponent<Renderer>() != null ||
            target.GetComponent<ParticleSystem>() != null ||
            target.GetComponent<tk2dBaseSprite>() != null ||
            target.GetComponent<FadeGroup>() != null ||
            (nestedFadeBaseType != null && target.GetComponent(nestedFadeBaseType) != null))
            return true;
        // Also support multi-child dynamic stage/terrain containers, particle emitter parents,
        // and Boss/gauntlet reward wrappers (e.g. Battle End Floor, Wall L/R, Lava Plats,
        // Item Spawn, Item Chunk), provided the subtree contains no Boss actors, Battle Gates,
        // camera locks, doors, or quest-capped drops.
        if (target.transform.childCount == 0) return false;
        if (target.GetComponentInChildren<HealthManager>(true) != null ||
            target.GetComponentInChildren<CameraLockArea>(true) != null ||
            target.GetComponentInChildren<TransitionPoint>(true) != null)
            return false;
        var childPickups = target.GetComponentsInChildren<CollectableItemPickup>(true);
        if (childPickups.Length != 0)
        {
            for (int i = 0; i < childPickups.Length; i++)
                if (WorldAuxRuntime.IsQuestCappedPickup(childPickups[i])) return false;
            rewardPickup = true;
        }
        foreach (var childTransform in target.GetComponentsInChildren<Transform>(true))
            if (childTransform != null && IsGateName(childTransform.name)) return false;
        foreach (var fsm in target.GetComponentsInChildren<PlayMakerFSM>(true))
            if (fsm != null && fsm.FsmName == "BG Control") return false;
        return rewardPickup ||
               target.GetComponentInChildren<DamageHero>(true) != null ||
               target.GetComponentInChildren<Collider2D>(true) != null ||
               target.GetComponentInChildren<Renderer>(true) != null ||
               target.GetComponentInChildren<ParticleSystem>(true) != null;
    }

    private static bool IsGateOrEntryBarrier(Transform transform)
    {
        for (var cur = transform; cur != null; cur = cur.parent)
        {
            if (IsGateName(cur.name)) return true;
            foreach (var fsm in cur.GetComponents<PlayMakerFSM>())
                if (fsm != null && fsm.FsmName == "BG Control") return true;
        }
        return false;
    }

    private static bool IsGateName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (name.IndexOf("Gate", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (name.IndexOf("Hatch", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (name.IndexOf("Door", StringComparison.OrdinalIgnoreCase) >= 0 &&
            name.IndexOf("Trapdoor", StringComparison.OrdinalIgnoreCase) < 0)
            return true;
        return false;
    }

    internal static void SendNativeStage(WorldAuxPacket packet, string path, bool state)
    {
        if (sendPacket == null || replaying) return;
        packet.Kind = WorldAuxKind.StageState;
        packet.Outcome = NativeStageSync.Subtype;
        packet.Prefab = path;
        packet.PersistentDrop = state;
        packet.Sequence = checked(++sequence);
        packet.Id = Guid.NewGuid().ToString("N");
        sendPacket(packet);
    }

    private static void AfterGateOpen(Gate __instance)
    {
        if (!replaying) NativeStageSync.ObserveGateOpen(__instance);
    }

    internal static void Apply(WorldAuxPacket packet)
    {
        if (packet.Kind != WorldAuxKind.StageState || string.IsNullOrEmpty(packet.Prefab)) return;
        // A retained pre-death arena mutation cannot supersede the native return branch.
        if (packet.Scene == CombatCatalog.BlueAngelScene &&
            (PlayerData.instance?.GetBool(CombatCatalog.BlueAngelDefeated) == true || BossOutcomeSync.BlueAngelLocalRewardPending)) return;
        if (packet.Outcome == NativeStageSync.Subtype)
        {
            if (!NativeStageSync.IsBinding(packet.Scene, packet.Scope, packet.Prefab, packet.PersistentDrop)) return;
        }
        else if (IsLocalPresentation(packet.Scene, packet.Prefab)) return;
        if (packet.Scene == BossOutcomeRules.GiantConchflyScene && packet.Prefab == BossOutcomeRules.GiantConchflyMournPath &&
            packet.Outcome == StageActive && packet.PersistentDrop)
        {
            // Mourn needs the corpse and sends BATTLE END back to the controller.
            BossOutcomeSync.QueueGiantConchflyMourning();
            return;
        }
        var target = ResolveTarget(packet.Prefab);
        if (target == null) return;
        // An exact native binding may drive a protected local branch through its
        // own controller. Generic component mirroring still skips that branch.
        if (packet.Outcome == NativeStageSync.Subtype)
        {
            replaying = true;
            try { NativeStageSync.Apply(packet, target, log); }
            finally { replaying = false; }
            return;
        }
        // Splash is attached to the replicated boss. Replay its authored particle pulse
        // on the existing child without taking control of the child transform or FSM.
        bool blueAngelSplash = packet.Scene == CombatCatalog.BlueAngelScene && packet.Prefab == BlueAngelSplash &&
            packet.Outcome is StageParticlePlay or StageParticleStop or StageParticleChildrenPlay or StageParticleChildrenStop;
        bool kelpBossParticle = IsParticlePulse(packet.Outcome) &&
            EncounterCatalog.IsHulkParticle(packet.Scene, packet.Scope, packet.Prefab);
        if (!blueAngelSplash && !kelpBossParticle && (WorldCombat.IsLocalBossNode(target) || WorldCombat.IsOwnedByBoundActor(target) ||
            WorldCombat.IsPerPlayerAftermathNode(target))) return;
        bool isRewardPickup = target.GetComponent<CollectableItemPickup>() != null ||
            target.GetComponentInChildren<CollectableItemPickup>(true) != null;
        if (isRewardPickup && (packet.Outcome != StageActive || !packet.PersistentDrop)) return;

        replaying = true;
        try
        {
            switch (packet.Outcome)
            {
                case StageActive:
                    if (packet.SemiPersistent && packet.PersistentDrop)
                        ApplyPoseIfMoved(target, packet);
                    if (target.gameObject.activeSelf != packet.PersistentDrop)
                    {
                        target.gameObject.SetActive(packet.PersistentDrop);
                        if (isRewardPickup)
                            log?.Invoke($"[boss-stage] activated reward-pickup path={packet.Prefab} scene={packet.Scene}");
                    }
                    break;
                case StageCollider:
                    bool timedFloor = IsTimedSongGolemFloor(packet);
                    if ((timedFloor || !packet.PersistentDrop && packet.Item == SongGolemFloorBreak &&
                        IsSongGolemFloor(packet.Scene, packet.Scope, packet.Prefab)) &&
                        Array.Find(target.GetComponents<PlayMakerFSM>(), fsm => fsm.FsmName == "Control") is { } floor)
                    {
                        // Break handles the local LAVA DEATH END event and reforms beneath the player.
                        if (timedFloor) RestoreSongGolemFloorTimer(floor, packet);
                        else if (floor.ActiveStateName is not (SongGolemFloorBreak or "Invincible"))
                        {
                            floor.SetState(SongGolemFloorBreak);
                            TrackSongGolemFloor(floor, packet.Prefab);
                        }
                        break;
                    }
                    if (target.GetComponent<Collider2D>() is { } col && col.enabled != packet.PersistentDrop)
                        col.enabled = packet.PersistentDrop;
                    if (!packet.PersistentDrop &&
                        target.name.IndexOf("Challenge Region", StringComparison.OrdinalIgnoreCase) >= 0)
                        DisableChallengeRegion(target);
                    break;
                case StageRenderer:
                    if (target.GetComponent<MeshRenderer>() is { } mr && mr.enabled != packet.PersistentDrop)
                        mr.enabled = packet.PersistentDrop;
                    break;
                case StageParticlePlay:
                    if (packet.SemiPersistent && !kelpBossParticle) ApplyPoseIfMoved(target, packet);
                    if (target.GetComponent<ParticleSystem>() is { } playPs)
                    {
                        int emitCount = (int)Math.Round(packet.ScaleX);
                        if (emitCount > 0) playPs.Emit(Mathf.Clamp(emitCount, 1, 100));
                        else
                        {
                            if (packet.PersistentDrop && playPs.isPlaying) playPs.Stop();
                            playPs.Play();
                        }
                        LogVfxSample("particle-play", packet);
                    }
                    break;
                case StageParticleStop:
                    if (target.GetComponent<ParticleSystem>() is { } stopPs && stopPs.isPlaying)
                    {
                        stopPs.Stop(kelpBossParticle, ParticleSystemStopBehavior.StopEmitting);
                        LogVfxSample("particle-stop", packet);
                    }
                    break;
                case StageParticleEmission:
                    if (packet.SemiPersistent && packet.PersistentDrop) ApplyPoseIfMoved(target, packet);
                    if (target.GetComponent<ParticleSystem>() is { } emPs)
                    {
                        var emission = emPs.emission;
                        if (emission.enabled != packet.PersistentDrop) emission.enabled = packet.PersistentDrop;
                        LogVfxSample("particle-emission", packet);
                    }
                    break;
                case StageParticleChildrenPlay:
                    if (packet.SemiPersistent) ApplyPoseIfMoved(target, packet);
                    foreach (var childPs in target.GetComponentsInChildren<ParticleSystem>(false))
                    {
                        if (childPs == null) continue;
                        if (packet.PersistentDrop && childPs.isPlaying) childPs.Stop();
                        childPs.Play();
                    }
                    LogVfxSample("particle-children-play", packet);
                    break;
                case StageParticleChildrenStop:
                    foreach (var childPs in target.GetComponentsInChildren<ParticleSystem>(false))
                        if (childPs != null && childPs.isPlaying) childPs.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                    LogVfxSample("particle-children-stop", packet);
                    break;
                case StageParticleChildrenEmission:
                    if (packet.SemiPersistent && packet.PersistentDrop) ApplyPoseIfMoved(target, packet);
                    foreach (var childPs in target.GetComponentsInChildren<ParticleSystem>(false))
                    {
                        if (childPs == null) continue;
                        var emission = childPs.emission;
                        if (emission.enabled != packet.PersistentDrop) emission.enabled = packet.PersistentDrop;
                    }
                    LogVfxSample("particle-children-emission", packet);
                    break;
                case StageFadeGroup:
                    if (packet.PersistentDrop)
                    {
                        if (target.GetComponent<FadeGroup>() is { } fg)
                        {
                            if (packet.ScaleX >= .5f) fg.FadeUp();
                            else if (packet.SemiPersistent) fg.FadeDownFast();
                            else fg.FadeDown();
                            LogVfxSample("fade-group", packet);
                        }
                    }
                    else if (nestedFadeBaseType != null && nestedFadeToMethod != null &&
                             target.GetComponent(nestedFadeBaseType) is { } nfg)
                    {
                        nestedFadeToMethod.Invoke(nfg, new object?[]
                        {
                            Mathf.Clamp01(packet.ScaleX), Mathf.Clamp(packet.ScaleY, 0f, 30f), null, false, null
                        });
                        LogVfxSample("nested-fade", packet);
                    }
                    break;
            }
        }
        finally { replaying = false; }
    }

    internal static void DisableChallengeRegion(Transform target)
    {
        foreach (var childCol in target.GetComponentsInChildren<Collider2D>(true))
            if (childCol != null) childCol.enabled = false;
        if (target.gameObject.activeSelf)
            target.gameObject.SetActive(false);
        if (HeroController.UnsafeInstance is { } hero)
        {
            foreach (var fsm in hero.GetComponents<PlayMakerFSM>())
            {
                if (fsm != null && fsm.FsmName == "Silk Specials" &&
                    fsm.FsmVariables.FindFsmBool("In Challenge Region") is { } inRegion)
                    inRegion.Value = false;
            }
        }
    }

    private static void ApplyPoseIfMoved(Transform target, WorldAuxPacket packet)
    {
        var pos = new Vector3(packet.X, packet.Y, packet.Z);
        if ((target.position - pos).sqrMagnitude > .0004f) target.position = pos;
        var rot = Quaternion.Euler(0f, 0f, packet.Angle);
        if (Quaternion.Angle(target.rotation, rot) > .25f) target.rotation = rot;
    }

    private static void LogVfxSample(string kind, WorldAuxPacket packet)
    {
        if (loggedVfxInVisit >= 8) return;
        loggedVfxInVisit++;
        log?.Invoke($"[boss-stage] applied {kind} path={packet.Prefab} scene={packet.Scene}");
    }

    internal static Transform? ResolveTarget(string path)
    {
        if (resolvedTargets.TryGetValue(path, out var cached))
        {
            if (cached != null) return cached;
            if (ReferenceEquals(cached, null)) return null;
        }
        string lookup = path;
        string? sceneFilter = null;
        if (path.StartsWith("$scene:", StringComparison.Ordinal))
        {
            int slash = path.IndexOf('/');
            if (slash > 7)
            {
                sceneFilter = path.Substring(7, slash - 7);
                lookup = path.Substring(slash + 1);
            }
        }
        var targetScene = sceneFilter != null ? SceneManager.GetSceneByName(sceneFilter) : SceneManager.GetActiveScene();
        if (!targetScene.IsValid() || !targetScene.isLoaded) return null;

        int firstSlash = lookup.IndexOf('/');
        string rootToken = firstSlash > 0 ? lookup.Substring(0, firstSlash) : lookup;
        int rootBracket = rootToken.LastIndexOf('[');
        Transform? found = null;
        if (rootBracket >= 0 && rootToken.EndsWith("]", StringComparison.Ordinal) &&
            int.TryParse(rootToken.Substring(rootBracket + 1, rootToken.Length - rootBracket - 2), out int rootOccurrence) &&
            rootOccurrence >= 0)
        {
            string rootName = rootToken.Substring(0, rootBracket);
            Transform? matchedRoot = null;
            rootScanBuffer.Clear();
            targetScene.GetRootGameObjects(rootScanBuffer);
            int seen = 0;
            for (int i = 0; i < rootScanBuffer.Count; i++)
            {
                var root = rootScanBuffer[i];
                if (root != null && root.name == rootName && seen++ == rootOccurrence)
                {
                    matchedRoot = root.transform;
                    break;
                }
            }
            rootScanBuffer.Clear();

            if (matchedRoot != null)
            {
                if (firstSlash < 0)
                {
                    found = matchedRoot;
                }
                else
                {
                    var current = matchedRoot;
                    int pos = firstSlash + 1;
                    while (current != null && pos <= lookup.Length)
                    {
                        int nextSlash = lookup.IndexOf('/', pos);
                        int segEnd = nextSlash < 0 ? lookup.Length : nextSlash;
                        int segLen = segEnd - pos;
                        if (segLen <= 0) { current = null; break; }
                        int bracket = lookup.LastIndexOf('[', segEnd - 1, segLen);
                        if (bracket < pos || lookup[segEnd - 1] != ']' ||
                            !int.TryParse(lookup.Substring(bracket + 1, segEnd - bracket - 2), out int occ) || occ < 0)
                        {
                            current = null;
                            break;
                        }
                        string segName = lookup.Substring(pos, bracket - pos);
                        Transform? next = null;
                        for (int c = 0; c < current.childCount; c++)
                        {
                            var candidate = current.GetChild(c);
                            if (candidate.name == segName && occ-- == 0) { next = candidate; break; }
                        }
                        current = next;
                        if (nextSlash < 0) break;
                        pos = nextSlash + 1;
                    }
                    found = current;
                }
            }
        }
        if (resolvedTargets.Count < 512) resolvedTargets[path] = found;
        return found;
    }
}
#endif
