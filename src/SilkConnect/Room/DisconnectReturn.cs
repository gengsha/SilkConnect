#if WITH_SSMP
// Return sequencing adapted from HollowConnect v0.3.3, src/HKMP/Ui/UiManager.cs
// (ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only).
using System;
using System.Collections;
using GlobalEnums;
using HarmonyLib;
using SilkConnect.Rescue;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Room;

internal static class DisconnectReturn
{
    private static GameManager? returnOwner;
    private static uint returnSequence;
    private static float cleanupDeadline;
    private static bool nativeReturnStarted;

    internal static void Reset()
    {
        returnSequence++;
        returnOwner = null;
        nativeReturnStarted = false;
    }

    internal static void Install(Type ssmpUi)
    {
        var method = AccessTools.Method(ssmpUi, "ReturnToMainMenuFromGame", new[] { typeof(bool) });
        if (method != null)
            new Harmony("org.silkconnect.disconnect-return").Patch(method,
                prefix: new HarmonyMethod(typeof(DisconnectReturn), nameof(QueueReturn)));
    }

    private static bool QueueReturn(bool __0)
    {
        var game = GameManager.UnsafeInstance;
        if (game != null && game.GameState is not (GameState.MAIN_MENU or GameState.INACTIVE) &&
            (returnOwner != game || !nativeReturnStarted && Time.realtimeSinceStartup >= cleanupDeadline))
        {
            returnOwner = game;
            nativeReturnStarted = false;
            cleanupDeadline = Time.realtimeSinceStartup + 30f;
            uint sequence = ++returnSequence;
            try { game.StartCoroutine(ReturnAfterCleanup(game, __0, sequence, cleanupDeadline)); }
            catch { Reset(); throw; }
        }
        return false;
    }

    private static IEnumerator ReturnAfterCleanup(GameManager game, bool save, uint sequence, float deadline)
    {
        int slot = game.profileID;
        var player = PlayerData.instance;
        try
        {
            // SSMP invokes its disconnect handlers after asking to return. Give
            // rescue, spectating and combat a frame to release their native state.
            yield return null;
            while (sequence == returnSequence && game != null && game == GameManager.UnsafeInstance &&
                (game.IsInSceneTransition || RescueClient.DisconnectDeathPending) && Time.realtimeSinceStartup < deadline)
                yield return null;

            if (sequence != returnSequence || game == null || game != GameManager.UnsafeInstance || game.GameState is GameState.MAIN_MENU or GameState.INACTIVE ||
                SceneManager.GetActiveScene().name == "Quit_To_Menu" || RoomPlugin.Client?.Api?.NetClient.IsConnected == true) yield break;

            if (game.IsInSceneTransition || RescueClient.DisconnectDeathPending || GameCameras.SilentInstance == null)
            {
                Debug.LogWarning("[room] Return to menu deferred by native scene load. Use the pause menu after the load completes.");
                yield break;
            }

            if (save && (slot != game.profileID || !Platform.IsSaveSlotIndexValid(slot) || player == null ||
                !ReferenceEquals(player, PlayerData.instance) || HeroController.UnsafeInstance == null || !game.IsGameplayScene()))
                yield break;

            nativeReturnStarted = true;
            var input = game.inputHandler;
            input?.StopUIInput();
            // SSMP restores a paused timescale during disconnect cleanup. The
            // native Quit_To_Menu loader needs the game clock to continue.
            Time.timeScale = 1f;
            bool saved = !save;
            try { yield return game.ReturnToMainMenu(save, result => saved = result || !save); }
            finally
            {
                if (input != null) { input.StartUIInput(); input.AllowPause(); }
            }
            if (!saved) Debug.LogWarning("[room] Return to menu cancelled because the local save failed.");
        }
        finally { if (sequence == returnSequence) Reset(); }
    }
}
#endif
