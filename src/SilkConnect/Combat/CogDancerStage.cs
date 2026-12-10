#if WITH_SSMP
using System;
using System.Linq;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

// The authoritative fight determines when the clock, gears and debris start.
// Their easing, rotation and physics are authored in the local scene.
internal static class CogDancerStage
{
    private const string Pendulum = "pendulum_pivot";
    private const string LeftGears = NativeStageSync.LeftGearsName, RightGears = NativeStageSync.RightGearsName;
    private const string FirstDebris = "Death Chunks 1", SecondDebris = "Death Chunks 2";
    private static RotationProbe leftGearProbe, rightGearProbe, pendulumProbe;

    private struct RotationProbe
    {
        internal Transform Target;
        internal string Signal;
        internal float Next;
        internal int Remaining;
    }

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(HutongGames.PlayMaker.Actions.SendMessage), "DoSendMessage"),
            postfix: new HarmonyMethod(typeof(CogDancerStage), nameof(ObserveGearSignal)));
    }

    internal static bool IsPendulumState(string state) => state is "Prepare" or "Activate SFX" or
        "Swing R In" or "Swing R Out" or "Swing L In" or "Swing L Out" or "Reset Pause" or "Reset Beat";

    internal static void ObservePendulumState(Fsm machine, FsmState state)
    {
        if (machine.Owner is not PlayMakerFSM receiver || receiver.name != Pendulum || receiver.FsmName != "Control" ||
            receiver.gameObject.scene.name != "Cog_Dancers" || receiver.transform.parent == null ||
            receiver.transform.parent.name != "Boss Scene" ||
            receiver.FsmVariables.FindFsmFloat("Beat Time") is not { } beatTime) return;
        bool reset = receiver.FsmVariables.FindFsmBool("Reset")?.Value == true;
        BossCueSync.PublishCogStage(Pendulum, state.Name, new Vector3(beatTime.Value, 0, 0), reset);
    }

    private static void ObserveGearSignal(HutongGames.PlayMaker.Actions.SendMessage __instance)
    {
        string signal = __instance.functionCall.FunctionName;
        if ((signal, __instance.State.Name) is not ((NativeStageSync.StartGears, "Windup" or "Windup OB") or
            (NativeStageSync.StopGears, "Windup End" or "Windup End OB")) || __instance.Fsm.Name != "Control" ||
            !BossCueSync.IsCogDancer(__instance.Owner) ||
            __instance.Fsm.GetOwnerDefaultTarget(__instance.gameObject) is not { } target || target == null ||
            target.name != (__instance.Owner.name == "Dancer A" ? RightGears : LeftGears) || target.scene.name != "Cog_Dancers") return;
        NativeStageSync.Publish(NativeStageSync.CogScene, NativeStageSync.CogScope,
            target.name == LeftGears ? NativeStageSync.LeftGear : NativeStageSync.RightGear, signal == NativeStageSync.StartGears);
        BeginGearProbe(target.transform, signal);
    }

    internal static void BeginGearProbe(Transform gear, string signal)
    {
        if (!TestRuntime.IsRoomTest || gear.Find("main cog") is not { } cog || cog == null) return;
        ref var probe = ref (gear.name == LeftGears ? ref leftGearProbe : ref rightGearProbe);
        probe = new RotationProbe { Target = cog, Signal = signal, Remaining = 6 };
    }

    internal static void SampleMotion(Action<string>? log)
    {
        SampleRotation(ref leftGearProbe, "gear", LeftGears, log);
        SampleRotation(ref rightGearProbe, "gear", RightGears, log);
        SampleRotation(ref pendulumProbe, "pendulum", Pendulum, log);
    }

    private static void SampleRotation(ref RotationProbe probe, string kind, string target, Action<string>? log)
    {
        if (probe.Remaining == 0 || probe.Target == null || Time.unscaledTime < probe.Next) return;
        log?.Invoke($"[boss-cue] cog {kind}-motion target={target} signal={probe.Signal} rotation={probe.Target.localEulerAngles.z:F3}");
        probe.Remaining--;
        probe.Next = Time.unscaledTime + .08f;
    }

    internal static bool IsDeathDebris(Transform target)
    {
        for (var current = target; current != null; current = current.parent)
            if (current.name is FirstDebris or SecondDebris && current.parent != null && current.parent.name == "Dancer Control")
                return true;
        return false;
    }

    internal static void ObserveDebris(ActivateGameObject action, GameObject target)
    {
        if (!target.activeSelf || target.scene.name != "Cog_Dancers_boss" || action.Owner == null ||
            action.Owner != target.transform.parent?.gameObject || action.Owner.name != "Dancer Control" ||
            (target.name, action.State.Name) is not ((FirstDebris, "Death Pause") or (SecondDebris, "Final Kill"))) return;
        BossCueSync.PublishCogStage(target.name, "Activate", target.transform.position);
    }

    internal static void Replay(WorldAuxPacket packet, Action<string>? log)
    {
        if (!WorldCombat.IsCogStageViewer(packet)) return;
        var scene = SceneManager.GetActiveScene();
        switch (packet.Prefab, packet.Item)
        {
            case (Pendulum, var signal) when IsPendulumState(signal) || signal is "PREPARE" or "BEAT" or "RESTART":
                var pendulum = scene.GetRootGameObjects().FirstOrDefault(root => root.name == "Boss Scene")?.transform.Find(Pendulum);
                var machine = pendulum?.GetComponent<PlayMakerFSM>();
                if (machine == null || machine.FsmName != "Control" || machine.FsmVariables.FindFsmFloat("Beat Time") is not { } beatTime ||
                    machine.FsmVariables.FindFsmBool("Reset") is not { } reset || packet.X is < .1f or > 5f) return;
                beatTime.Value = packet.X;
                reset.Value = packet.PersistentDrop;
                if (IsPendulumState(signal))
                {
                    if (signal == "Prepare" && machine.ActiveStateName == "Idle") machine.SendEvent("PREPARE");
                    else if (machine.ActiveStateName != signal) machine.SetState(signal);
                }
                else
                {
                    // Compatibility with older senders that publish the input event.
                    if (signal == "BEAT" && machine.ActiveStateName == "Idle") machine.SendEvent("PREPARE");
                    machine.SendEvent(signal);
                }
                if (TestRuntime.IsRoomTest && signal is "Swing R In" or "Swing R Out" or "Swing L In" or "Swing L Out")
                    pendulumProbe = new RotationProbe { Target = machine.transform, Signal = signal, Remaining = 3 };
                break;
            case (FirstDebris or SecondDebris, "Activate"):
                var additive = SceneManager.GetSceneByName("Cog_Dancers_boss");
                if (!additive.isLoaded) return;
                var debris = additive.GetRootGameObjects().FirstOrDefault(root => root.name == "Dancer Control")?.transform.Find(packet.Prefab);
                if (debris == null || debris.gameObject.activeSelf) return;
                debris.position = new Vector3(packet.X, packet.Y, packet.Z);
                debris.gameObject.SetActive(true);
                break;
            default:
                return;
        }
        if (TestRuntime.IsRoomTest) log?.Invoke($"[boss-cue] cog stage replay target={packet.Prefab} signal={packet.Item}");
    }
}
#endif
