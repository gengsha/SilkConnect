#if WITH_SSMP
using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

// The boss chooses a layout and random offset once. The authored scene FSMs
// animate the entire pattern and retire its strands on their native schedule.
internal static class SilkMotherWeb
{
    private const string First = "Pattern 1", Second = "Pattern 2";
    private const string Control = "silk_boss_pattern_control";
    private const string ParentPath = "Boss Scene[0]/Strand Patterns[0]";
    private const string Clear = "ATTACK CLEAR";
    private const string Cancel = "SILK STUNNED";
    internal static readonly int ClearHash = EventRegister.GetEventHashCode(Clear);
    private static readonly Dictionary<string, PlayMakerFSM> patterns = new(StringComparer.Ordinal);

    internal static bool OwnsPresentation(string scene, string path) => scene == SilkMotherIntro.Scene &&
        (path.StartsWith(ParentPath + "/", StringComparison.Ordinal) ||
         path.StartsWith(First + "[0]/", StringComparison.Ordinal) ||
         path.StartsWith(Second + "[0]/", StringComparison.Ordinal));

    internal static void ObserveStateEntry(Fsm machine, FsmState state)
    {
        if (machine.Owner is not PlayMakerFSM owner || owner.gameObject.scene.name != SilkMotherIntro.Scene ||
            owner.FsmName != Control || owner.name is not (First or Second)) return;
        BossCueSync.SendSilkWeb(state.Name == "Web Appear" ? owner.name : Cancel, state.Name == "Web Appear" ? owner.transform : null);
    }

    internal static void ObserveClear()
    {
        if (SceneManager.GetActiveScene().name == SilkMotherIntro.Scene) BossCueSync.SendSilkWeb(Clear, null);
    }

    internal static void Replay(WorldAuxPacket packet, Action<string>? log)
    {
        if (packet.Scene != SilkMotherIntro.Scene || packet.Scope != 0) return;
        if (packet.Prefab is Clear or Cancel)
        {
            ClearPattern(First, packet.Prefab);
            ClearPattern(Second, packet.Prefab);
            if (packet.Prefab == Clear) SilkMotherPresentation.ClearRubble();
            return;
        }
        if (packet.Prefab is not (First or Second) || packet.X is < 20 or > 65 || packet.Y is < 90 or > 160 ||
            Mathf.Abs(packet.ScaleX) is < .01f or > 5f || Mathf.Abs(packet.ScaleY) is < .01f or > 5f ||
            FindPattern(packet.Prefab) is not { ActiveStateName: "Idle" } pattern) return;

        // Random Shift temporarily detaches the pattern. Apply its chosen pose
        // and enter the original Web Appear state without rerolling the layout.
        var target = pattern.transform;
        target.SetParent(null, true);
        target.position = new Vector3(packet.X, packet.Y, packet.Z);
        var scale = target.localScale;
        target.localScale = new Vector3(packet.ScaleX, packet.ScaleY, scale.z);
        pattern.SetState("Web Appear");
        if (TestRuntime.IsRoomTest) log?.Invoke($"[boss-cue] silk web replay pattern={packet.Prefab} state={pattern.ActiveStateName}");
    }

    private static void ClearPattern(string name, string signal)
    {
        if (!patterns.TryGetValue(name, out var pattern) || pattern == null) return;
        if (signal == Cancel) pattern.SendEvent(Cancel);
        else FSMUtility.SendEventToGameObject(pattern.gameObject, Clear, true);
    }

    private static PlayMakerFSM? FindPattern(string name)
    {
        if (patterns.TryGetValue(name, out var cached) && cached != null) return cached;
        foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
        {
            if (root.name != "Boss Scene" || root.transform.Find("Strand Patterns/" + name) is not { } child) continue;
            foreach (var machine in child.GetComponents<PlayMakerFSM>())
                if (machine.FsmName == Control) return patterns[name] = machine;
        }
        return null;
    }

    internal static void Reset() => patterns.Clear();
}
#endif
