#if WITH_SSMP
using System;
using HarmonyLib;
using UnityEngine.SceneManagement;

namespace SilkConnect.Progress;

internal static class ReelbugDepositProgress
{
    private const string Mansion = "Bay_Mansion_Interior";
    private static readonly Action<ReelbugBoardOwner, string> Deposit = AccessTools.MethodDelegate<Action<ReelbugBoardOwner, string>>(
        AccessTools.Method(typeof(ReelbugBoardOwner), "DoNewItemDeposit"));
    private static ReelbugBoardOwner? board;
    private static int boundHandle;

    internal static bool HasClaim(string asset, PlayerData player) => player.ReelbugsDeposited.GetData(asset).IsDeposited;

    internal static bool TryApply(string asset, PlayerData player, string scene)
    {
        // Keep the first meeting and the attendant's board setup local. Use the
        // native deposit handler for the hanging display as well as the save entry.
        var active = SceneManager.GetActiveScene();
        if (scene != Mansion || active.name != Mansion || !player.GetBool("BayMansionAttendantPutUpBoards")) return false;
        if (boundHandle != active.handle || board == null)
        {
            boundHandle = active.handle;
            board = null;
            foreach (var root in active.GetRootGameObjects())
            {
                board = root.GetComponentInChildren<ReelbugBoardOwner>();
                if (board != null) break;
            }
        }
        if (board == null || !board.isActiveAndEnabled) return false;
        Deposit(board, asset);
        return HasClaim(asset, player);
    }
}
#endif
