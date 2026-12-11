#if WITH_SSMP
using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using UnityEngine;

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

    private static readonly Dictionary<string, (WorldAuxPacket Packet, Transform Target)> applied = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (ulong Epoch, ulong Attempt, bool State)> sent = new(StringComparer.Ordinal);

    internal static bool IsBinding(string scene, ushort scope, string path, bool state) => (scene, scope, path) switch
    {
        (CogScene, CogScope, LeftGear or RightGear) => true,
        (TrapdoorScene, 0, Trapdoor) => state,
        (TrobbioScene, 0, LeftSpotlight or RightSpotlight) => true,
        (BellEaterScene, 0, BellEaterController) => true,
        (SilkMotherIntro.Scene, 0, SilkMotherIntro.ChallengePath or SilkMotherIntro.TitlePath) => state,
        _ => false
    };

    internal static void ObserveStateEntry(Fsm machine, FsmState state)
    {
        if (machine.Owner is not PlayMakerFSM owner) return;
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

    internal static void Publish(string scene, ushort scope, string path, bool state)
    {
        if (!IsBinding(scene, scope, path, state) || !WorldCombat.TryNativeStageContext(scene, scope, out var packet)) return;
        var revision = (packet.Epoch, packet.Attempt, state);
        if (sent.TryGetValue(path, out var previous) && previous == revision) return;
        sent[path] = revision;
        if (scope == CogScope)
            BossCueSync.SendCogGear(packet, path == LeftGear ? LeftGearsName : RightGearsName, state);
        else
            BossStageSync.SendNativeStage(packet, path, state);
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
