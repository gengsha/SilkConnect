#if WITH_SSMP
using System;
using System.Linq;
using SilkConnect.Combat;
using UnityEngine.SceneManagement;

namespace SilkConnect.Progress;

internal static class LastJudgeGateProgress
{
    internal static bool HasClaim(PlayerData player) => player.defeatedLastJudge && player.SeenLastJudgeGateOpen;

    // Set Black Thread can set both flags on a save that bypassed Judge via the alternate Act 2 route.
    internal static bool CanOffer(PlayerData player) => HasClaim(player) && (!player.blackThreadWorld || player.visitedGrandGate);

    internal static bool TryApply(GameManager manager, PlayerData player, string scene)
    {
        PlayMakerFSM? control = null;
        if (scene == NativeBossCatalog.LastJudgeScene)
        {
            var root = TransformPath.FindInScene(SceneManager.GetActiveScene(), "Boss Scene[0]".AsSpan());
            control = root?.GetComponents<PlayMakerFSM>().SingleOrDefault(fsm => fsm.FsmName == "Control");
            if (control == null || !control.isActiveAndEnabled ||
                control.ActiveStateName is not ("Out of Range" or "In Range" or "Encountered" or
                    "Wait for enter" or "Wait for enter 2" or "Wait for enter 3")) return false;
            if (control.Fsm.GetState("Defeated") == null || control.Fsm.GetState("Gate Opened") == null) return false;
        }

        manager.SetPlayerDataBool(nameof(PlayerData.defeatedLastJudge), true);
        manager.SetPlayerDataBool(nameof(PlayerData.SeenLastJudgeGateOpen), true);
        // Reevaluate the native defeated branch if the arena was already loaded at receipt.
        if (control != null) control.Fsm.SetState("Defeated");
        return HasClaim(player);
    }
}
#endif
