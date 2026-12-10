#if WITH_SSMP
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace SilkConnect.Combat;

// Bone_05_boss, Silksong 1.0.30000: Control launches eight authored bells.
// Their Init/attack states can reparent them, so identity cannot use the live hierarchy.
internal static class BellBeastPresentation
{
    internal const string Scene = "Bone_05_boss";
    internal static bool IsBoss(GameObject item) => item != null && item.scene.name == Scene && item.name == "Bone Beast";

    internal static AudioPlaySimple? RoarAudio(GameObject boss) => boss.GetComponents<PlayMakerFSM>()
        .FirstOrDefault(machine => machine.FsmName == "Control")?.FsmStates
        .FirstOrDefault(state => state.Name == "Rage Roar")?.Actions.OfType<AudioPlaySimple>().FirstOrDefault();

    internal static bool IsBell(GameObject item) =>
        item.scene.name == Scene && item.name is
            "BoneBeast AtkBell L" or "BoneBeast AtkBell R" or
            "BoneBeast DropBell L" or "BoneBeast DropBell M" or "BoneBeast DropBell R" or
            "BoneBeast DropBell L2" or "BoneBeast DropBell M2" or "BoneBeast DropBell R2";

    internal static IEnumerable<GameObject> Bells(GameObject root)
    {
        if (IsBell(root)) { yield return root; yield break; }
        if (root.name != "Boss Scene" || root.scene.name != Scene) yield break;
        foreach (Transform child in root.transform)
            if (IsBell(child.gameObject)) yield return child.gameObject;
    }

    internal static string Identity(GameObject bell) => "$scene:" + Scene + "/Boss Scene[0]/" + bell.name + "[0]";
}
#endif
