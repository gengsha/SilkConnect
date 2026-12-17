#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

// Authored scene controllers play their own animations. Each binding declares
// what to do for a live change and when restoring the last retained state.
internal static class NativeStageSync
{
    internal const byte Subtype = 12;
    internal const ushort CogScope = 500;
    internal const string CogScene = "Cog_Dancers", TrapdoorScene = "Bone_03";
    internal const string Trapdoor = "song_trap_door[0]";
    private const string CogRoot = "Boss Scene[0]/Core_rotator[0]/pivot[0]/";
    internal const string BellEaterScene = "Bellway_Centipede_Arena";
    internal const string BellEaterRoot = "Boss Scene[0]/";
    private const string BellEaterController = BellEaterRoot + "Centipede Control[0]";
    internal const string BellEaterHead = BellEaterRoot + "Giant Centipede Head[0]";
    internal const string BellEaterButt = BellEaterRoot + "Giant Centipede Butt[0]";
    internal const string TrobbioScene = "Library_13";
    private const string TrobbioStage = "Grand Stage Scene[0]/Boss Scene Trobbio[0]/";
    internal const string TrobbioActor = TrobbioStage + "Trobbio[0]";
    private const string LeftSpotlight = TrobbioStage + "Spotlight L[0]", RightSpotlight = TrobbioStage + "Spotlight R[0]";
    internal const string LeftGear = CogRoot + "Wind Up Cogs L[0]", RightGear = CogRoot + "Wind Up Cogs R[0]";
    internal const string LeftGearsName = "Wind Up Cogs L", RightGearsName = "Wind Up Cogs R";
    internal const string StartGears = "StartAnimation", StopGears = "StopAtCurrentPoint";
    internal const string WardScene = "Ward_02", WardBossScene = "Ward_02_boss";
    internal const string WardBossStagePath = "Boss Scene Parent[0]";
    private const string WardBossControllerPath = "$scene:Ward_02_boss/Boss Scene[0]";
    internal const string WardSlideHatch = "Boss Scene Parent[0]/ward_slide_hatch[0]";
    private const string WardSlideHatchBottom = "Boss Scene Parent[0]/ward_slide_hatch bottom[0]";
    private const string WardPipeVentHatch = "Boss Scene Parent[0]/Pipe_Vent_Hatch[0]";
    private const float WardPitCeilingY = 22f;
    private const float WardPitCloseY = 18.5f;

    private static readonly FieldInfo? GateActivatedField = AccessTools.Field(typeof(Gate), "activated");
    private static readonly FieldInfo? GateClosedField = AccessTools.Field(typeof(Gate), "isClosed");
    private static readonly FieldInfo? ReceptacleActivatedField = AccessTools.Field(typeof(ItemReceptacle), "isActivated");

    private static readonly Dictionary<string, (WorldAuxPacket Packet, Transform Target)> applied = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (ulong Epoch, ulong Attempt, bool State, int Phase)> sent = new(StringComparer.Ordinal);

    private static PlayMakerFSM? blueAngelStarted;
    private static int appliedWardPhase;
    private static ulong appliedWardEpoch;
    private static bool applyingWardDarkness;

    internal static bool AllowsAnySceneMember(string scene, ushort scope, string path) =>
        scene == WardScene && scope == 0 && path == WardSlideHatch;

    internal static bool IsBinding(string scene, ushort scope, string path, bool state) => (scene, scope, path) switch
    {
        (CogScene, CogScope, LeftGear or RightGear) => true,
        (TrapdoorScene, 0, Trapdoor) => state,
        (TrobbioScene, 0, LeftSpotlight or RightSpotlight) => true,
        (BellEaterScene, 0, BellEaterController) => true,
        (CombatCatalog.BlueAngelScene, 0, CombatCatalog.BlueAngelPath or CombatCatalog.BlueAngelWater) => state,
        (SilkMotherIntro.Scene, 0, SilkMotherIntro.ChallengePath or SilkMotherIntro.TitlePath) => state,
        (WardScene, 0, WardBossStagePath or WardSlideHatch) => state,
        _ => false
    };

    internal static bool IsWardControlState(string state) => WardPhaseForState(state) != 0;

    internal static int WardPhaseForState(string state) => state switch
    {
        "Arena Start" or "Boss Title" or "Shuffle R" or "Encountered Start" or "Encountered Pause" or "First Slasher" => 1,
        "P2 Pause" or "P2 Setup" or "P2 Start" or "P2" => 2,
        "P3 Pause" or "P3 Shake" or "Headpiece Antic" or "Headpiece Pause" or "Headpiece Suck" or
            "Boss Phase 1" or "Twin Slammers" or "P3 Shake 2" or "Boss Phase 2" or "Slammer, Slasher" or "Boss Phase 3" => 3,
        "Death Steam" or "Death Explode" or "Silk Heart" or "Battle End" or "Open Gate" => 4,
        _ => 0
    };

    internal static int WardDarknessForPhase(int phase) => phase <= 1 ? 2 : phase == 2 ? 1 : 0;

    internal static void ObserveGateOpen(Gate gate)
    {
        if (gate == null || gate.gameObject.scene.name != WardScene ||
            CombatSceneObjects.PathOf(gate.transform) != WardSlideHatch) return;
        Publish(WardScene, 0, WardSlideHatch, true, requireAuthority: false);
    }

    internal static void TryOverrideWardDarkness(ref int level)
    {
        if (applyingWardDarkness || appliedWardPhase <= 0 || SceneManager.GetActiveScene().name != WardScene ||
            WorldCombat.IsSceneAuthority(WardScene) || HeroController.UnsafeInstance is not { } hero ||
            hero.transform.position.y >= WardPitCeilingY) return;
        level = WardDarknessForPhase(appliedWardPhase);
    }

    internal static void ReapplySceneStageLighting(string scene)
    {
        if (scene != WardScene || appliedWardPhase <= 0 || WorldCombat.IsSceneAuthority(WardScene)) return;
        ApplyWardStageEffects(appliedWardPhase);
    }

    private static void ApplyWardStageEffects(int phase)
    {
        var hero = HeroController.UnsafeInstance;
        if (hero != null && hero.transform.position.y < WardPitCeilingY)
        {
            applyingWardDarkness = true;
            try { DarknessRegion.SetDarknessLevel(WardDarknessForPhase(phase)); }
            finally { applyingWardDarkness = false; }
        }
        EnforceWardContainment(phase, hero);
    }

    private static void EnforceWardContainment(int phase, HeroController? hero)
    {
        if (phase is < 1 or > 3) return;
        if (PlayerData.instance is { } pd && (pd.GetBool("wardBossDefeated") || pd.GetBool("wardBossHatchOpened"))) return;
        if (BossStageSync.ResolveTarget(WardPipeVentHatch) is { } ventTransform)
        {
            if (ventTransform.GetComponent<Trapdoor>() is { IsOpen: true } trapdoor)
                trapdoor.CloseDoorCustom();
            if (ventTransform.Find("mask_beam") is { } beam && beam.gameObject.activeSelf)
                beam.gameObject.SetActive(false);
        }
        if (hero != null && hero.transform.position.y < WardPitCloseY &&
            BossStageSync.ResolveTarget(WardSlideHatchBottom) is { } bottomTransform &&
            bottomTransform.GetComponent<Gate>() is { } bottomGate &&
            GateClosedField?.GetValue(bottomGate) is false)
        {
            bottomGate.Close();
        }
    }

    internal static void ObserveStateEntry(Fsm machine, FsmState state)
    {
        if (machine.Owner is not PlayMakerFSM owner) return;
        if (owner.gameObject.scene.name == WardBossScene)
        {
            if (owner.FsmName == "Control" && CombatSceneObjects.PathOf(owner.transform) == WardBossControllerPath &&
                WardPhaseForState(state.Name) is > 0 and var wardPhase)
                Publish(WardScene, 0, WardBossStagePath, true, wardPhase);
            return;
        }
        if (owner.gameObject.scene.name == CombatCatalog.BlueAngelScene)
        {
            ObserveBlueAngelStage(owner, state.Name);
            return;
        }
        if (state.Name is "To P2 Pause" or "Death Pause")
        {
            if (owner.name == "Centipede Control" && owner.FsmName == "Control" &&
                owner.gameObject.scene.name == BellEaterScene && CombatSceneObjects.PathOf(owner.transform) == BellEaterController)
                Publish(BellEaterScene, 0, BellEaterController, state.Name == "Death Pause");
            return;
        }
        if (state.Name is "Spotlight Scan" or "Appear Antic" or "Quick Entrance 2" or "Quick Entrance 3")
        {
            if (owner.gameObject.scene.name != TrobbioScene || owner.FsmName != "Control" ||
                CombatSceneObjects.PathOf(owner.transform) != TrobbioActor) return;
            bool scan = state.Name is "Spotlight Scan" or "Quick Entrance 2";
            Publish(TrobbioScene, 0, LeftSpotlight, scan);
            Publish(TrobbioScene, 0, RightSpotlight, scan);
            return;
        }
        if (state.Name != "Disable As Opens?" || owner.name != "song_trap_door" || owner.transform.parent != null ||
            owner.gameObject.scene.name != TrapdoorScene || owner.FsmName != "Control" ||
            CombatSceneObjects.PathOf(owner.transform) != Trapdoor) return;
        Publish(TrapdoorScene, 0, Trapdoor, true);
    }

    private static void ObserveBlueAngelStage(PlayMakerFSM owner, string state)
    {
        string path = CombatSceneObjects.PathOf(owner.transform);
        if (path == CombatCatalog.BlueAngelRoot && owner.FsmName == "Intro Sequence" && state == "Boss Entry")
        {
            // A replica may finish its own native intro after receiving the host's start cue.
            BossCueSync.EnterBlueAngelLocalIntro(owner);
            if (applied.TryGetValue(CombatCatalog.BlueAngelPath, out var start) && start.Target != null &&
                start.Target.parent == owner.transform)
                FinishBlueAngelIntro(owner);
            return;
        }
        if (owner.FsmName != "Control") return;
        if (path == CombatCatalog.BlueAngelWater && state == "Stop Control")
        {
            Publish(CombatCatalog.BlueAngelScene, 0, path, true);
            return;
        }
        if (path != CombatCatalog.BlueAngelPath) return;
        int phase = state switch { "Set P2" => 2, "P3 Roar" => 3, "Set P4" => 4, "TK Final" => 5, _ => 0 };
        if (state == "Start Idle" && blueAngelStarted != owner &&
            WorldCombat.TryNativeStageContext(CombatCatalog.BlueAngelScene, 0, out _))
        {
            blueAngelStarted = owner;
            phase = 1;
            if (BlueAngelIntro(owner.transform) is { ActiveStateName: "Boss Entry" } intro)
                FinishBlueAngelIntro(intro);
        }
        if (phase != 0) Publish(CombatCatalog.BlueAngelScene, 0, path, true, phase);
    }

    private static PlayMakerFSM? BlueAngelIntro(Transform actor) =>
        Array.Find(actor.parent.GetComponents<PlayMakerFSM>(), fsm => fsm.FsmName == "Intro Sequence");

    private static void FinishBlueAngelIntro(PlayMakerFSM intro)
    {
        if (PlayerData.instance?.GetBool(CombatCatalog.BlueAngelDefeated) == true) return;
        intro.FsmVariables.GetFsmGameObject("CamLock Intro Roar").Value?.SetActive(false);
        if (HeroController.UnsafeInstance is not { } hero || hero.cState.dead || !hero.controlReqlinquished ||
            hero.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name is not ("Roar Lock" or "Surface Idle")) return;

        // Battle Start exits the actor's roar. The replica skips that state, and
        // the intro capture can also outlast ROAR EXIT when the hero is in water.
        hero.RegainControl();
        hero.GetComponent<HeroAnimationController>()?.StartControlToIdle();
    }

    internal static void Publish(string scene, ushort scope, string path, bool state, int phase = 0, bool requireAuthority = true)
    {
        if (!IsBinding(scene, scope, path, state) || !WorldCombat.TryNativeStageContext(scene, scope, out var packet, requireAuthority)) return;
        var revision = (packet.Epoch, packet.Attempt, state, phase);
        if (sent.TryGetValue(path, out var previous) && previous == revision) return;
        sent[path] = revision;
        if (scope == CogScope)
            BossCueSync.SendCogGear(packet, path == LeftGear ? LeftGearsName : RightGearsName, state);
        else
        {
            packet.X = phase;
            BossStageSync.SendNativeStage(packet, path, state);
        }
    }

    // Keep the existing Cog gear cue on the wire for protocol-63 peers. Convert
    // its content to stage state for the bounded cache and local playback.
    internal static WorldAuxPacket? CogGearState(WorldAuxPacket cue)
    {
        if (cue.Outcome != BossCueSync.CueCogStage || cue.Scene != CogScene || cue.Scope != CogScope ||
            cue.Prefab is not (LeftGearsName or RightGearsName) || cue.Item is not (StartGears or StopGears)) return null;
        var state = cue.Copy();
        state.Kind = WorldAuxKind.StageState;
        state.Outcome = Subtype;
        state.Prefab = cue.Prefab == LeftGearsName ? LeftGear : RightGear;
        state.PersistentDrop = cue.Item == StartGears;
        return state;
    }

    internal static void Apply(WorldAuxPacket packet, Transform target, Action<string>? log)
    {
        if (packet.Scope != 0 && !WorldCombat.IsCogStageViewer(packet)) return;
        if (applied.TryGetValue(packet.Prefab, out var previous) && previous.Packet.Epoch == packet.Epoch &&
            previous.Packet.Attempt == packet.Attempt && previous.Packet.Sequence >= packet.Sequence) return;
        string signal;
        if (packet.Prefab == Trapdoor)
        {
            if (target.GetComponent<PlayMakerFSM>() is not { } door || door.FsmName != "Control" || door.ActiveStateName != "Idle") return;
            signal = packet.SemiPersistent ? "ACTIVATE" : "OPEN";
            door.SendEvent(signal);
        }
        else if (packet.Scene == TrobbioScene)
        {
            // The authored spotlight FSM eases the scan and follows the locally
            // rendered boss. Its separate Fade FSM already receives fade cues.
            var controller = Array.Find(target.GetComponents<PlayMakerFSM>(), fsm => fsm.FsmName == "FSM");
            if (controller == null) return;
            signal = packet.PersistentDrop ? "SCAN" : "FOLLOW";
            controller.SendEvent(signal);
        }
        else if (packet.Scene == BellEaterScene)
        {
            var controller = Array.Find(target.GetComponents<PlayMakerFSM>(), fsm => fsm.FsmName == "Control");
            if (controller == null || !controller.isActiveAndEnabled) return;
            string current = controller.ActiveStateName;
            // The head and tail replicas cannot answer the controller's native wait states.
            if (!packet.PersistentDrop && current is ("P1" or "Wait For Clear"))
                signal = "To P2 Pause";
            else if (packet.PersistentDrop && current is ("P1" or "Wait For Clear" or "To P2 Pause" or "To P2" or "Set Wide" or
                "P2" or "Set P3" or "Can Die" or "Wait For Both Left"))
                signal = "Death Pause";
            else return;
            controller.SetState(signal);
        }
        else if (packet.Scene == CombatCatalog.BlueAngelScene)
        {
            if (PlayerData.instance?.GetBool(CombatCatalog.BlueAngelDefeated) == true ||
                Array.Find(target.GetComponents<PlayMakerFSM>(), fsm => fsm.FsmName == "Control") is not { } controller) return;
            if (packet.Prefab == CombatCatalog.BlueAngelWater)
            {
                if (!controller.isActiveAndEnabled) return;
                signal = "Stop Control";
                if (controller.ActiveStateName != signal) controller.SetState(signal);
            }
            else
            {
                if (packet.X is not (1f or 2f or 3f or 4f or 5f)) return;
                int phase = (int)packet.X;
                if (!applied.ContainsKey(packet.Prefab) && BlueAngelIntro(target) is { ActiveStateName: "Boss Entry" } intro)
                    FinishBlueAngelIntro(intro);
                controller.FsmVariables.GetFsmBool("P2").Value = phase >= 2;
                controller.FsmVariables.GetFsmBool("P3").Value = phase >= 3;
                controller.FsmVariables.GetFsmBool("P4").Value = phase >= 4;
                controller.FsmVariables.GetFsmBool("Removed All Platforms").Value = phase == 5;
                // Live platform decisions are forwarded individually by BossCueSync.
                signal = $"Phase {phase}";
            }
        }
        else if (packet.Scene == WardScene)
        {
            if (packet.Prefab == WardSlideHatch)
            {
                if (target.Find("lock_machine")?.GetComponent<ItemReceptacle>() is { } receptacle &&
                    ReceptacleActivatedField?.GetValue(receptacle) is false)
                {
                    ReceptacleActivatedField.SetValue(receptacle, true);
                    receptacle.Deactivate(false);
                }
                if (target.GetComponent<Gate>() is { } hatch && GateActivatedField?.GetValue(hatch) is false)
                    hatch.Open();
                signal = "WARD HATCH OPEN";
            }
            else if (packet.Prefab == WardBossStagePath)
            {
                int phase = (int)packet.X;
                if (phase is < 1 or > 4) return;
                if (appliedWardEpoch != packet.Epoch) { appliedWardEpoch = packet.Epoch; appliedWardPhase = 0; }
                if (phase > appliedWardPhase) appliedWardPhase = phase;
                ApplyWardStageEffects(appliedWardPhase);
                signal = $"WARD PHASE {appliedWardPhase}";
            }
            else return;
        }
        else if (packet.Scene == SilkMotherIntro.Scene)
        {
            SilkMotherIntro.Receive(packet.Prefab, target);
            signal = packet.Prefab == SilkMotherIntro.ChallengePath ? "SPECIAL CHALLENGE" : "TITLE UP";
        }
        else
        {
            signal = packet.PersistentDrop ? StartGears : StopGears;
            target.gameObject.BroadcastMessage(signal, SendMessageOptions.DontRequireReceiver);
            CogDancerStage.BeginGearProbe(target, signal);
        }
        applied[packet.Prefab] = (packet, target);
        if (TestRuntime.IsRoomTest)
            log?.Invoke($"[native-stage] replay target={target.name} signal={signal} recovery={packet.SemiPersistent}");
    }

    internal static void Reset()
    {
        ResetScope(CogScope);
        SilkMotherIntro.Reset();
        blueAngelStarted = null;
        appliedWardPhase = 0;
        appliedWardEpoch = 0;
        applyingWardDarkness = false;
        applied.Clear();
        sent.Clear();
    }

    internal static void ResetScope(ushort scope)
    {
        if (scope != CogScope) return;
        StopGear(LeftGear);
        StopGear(RightGear);
    }

    private static void StopGear(string path)
    {
        if (applied.Remove(path, out var gear) && gear.Packet.PersistentDrop && gear.Target != null)
            gear.Target.gameObject.BroadcastMessage(StopGears, SendMessageOptions.DontRequireReceiver);
    }
}
#endif
