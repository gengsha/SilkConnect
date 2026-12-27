#if WITH_SSMP
// Design reference: hollowConnect v0.3.3, HKMP/Game/Client/PauseManager.cs
// (GPL-3.0-only). Silksong has a separate world pause and snapshots the hero body.
using System;
using GlobalEnums;
using HarmonyLib;
using SilkConnect.Rescue;
using UnityEngine;

namespace SilkConnect.Room;

internal static class RoomPause
{
    private static readonly Harmony Hooks = new("org.silkconnect.room.pause");
    private static GameManager? owner;

    internal static void Install(Action<string> log)
    {
        if (!RoomPlugin.SupportedGameBuild) return;
        try
        {
            Hooks.Patch(AccessTools.Method(typeof(GameManager), "SetPausedState", new[] { typeof(bool) }),
                prefix: new HarmonyMethod(typeof(RoomPause), nameof(BeforeWorldPause)));
            var interrupt = new HarmonyMethod(typeof(RoomPause), nameof(Interrupt)) { priority = Priority.First };
            Hooks.Patch(PersonalDeathContext.DieMethod, prefix: interrupt);
            Hooks.Patch(AccessTools.Method(typeof(HeroController), "DieFromHazard"), prefix: interrupt);
            Hooks.Patch(AccessTools.Method(typeof(TransitionPoint), "TryDoTransition"),
                prefix: new HarmonyMethod(typeof(RoomPause), nameof(BeforeTransition)));
        }
        catch (Exception ex)
        {
            Hooks.UnpatchSelf();
            log($"[room] pause.installFailed {ex}");
        }
    }

    internal static void Uninstall()
    {
        owner = null;
        Hooks.UnpatchSelf();
    }

    // PauseGameToggle sets isPaused and changes UI *before* this call, then sets
    // GameState and calls HeroController.Pause. Keep that input/menu lifecycle,
    // but skip both freezing the world and rewinding the body on resume. The
    // inventory and loading paths also call SetPausedState; leave them alone.
    private static bool BeforeWorldPause(GameManager __instance, bool __0)
    {
        if (!__0)
        {
            bool resume = owner == __instance && __instance.GameState == GameState.PAUSED;
            owner = null;
            return !resume;
        }

        owner = null;
        if (!__instance.isPaused || __instance.GameState != GameState.PLAYING ||
            RoomPlugin.Client?.IsConnected != true || __instance.IsInSceneTransition) return true;

        owner = __instance;
        // Clear held movement before PauseInput snapshots it, without cancelling
        // gravity or recoil. Native UnPauseInput handles returning control.
        HeroController.UnsafeInstance?.IgnoreInput();
        return false;
    }

    private static void BeforeTransition(Collider2D __0)
    {
        if (owner != null && __0 != null && __0.attachedRigidbody == HeroController.UnsafeInstance?.Body)
            Interrupt();
    }

    // A fatal hit or falling through a gate can replace PLAYING before the
    // ordinary toggle can run again. Close the menu before rescue/respawn takes over.
    internal static void Interrupt()
    {
        var gm = owner;
        owner = null;
        if (gm == null || !gm.isPaused || gm.GameState != GameState.PAUSED) return;
        gm.isPaused = false;
        gm.ui?.SetState(UIState.PLAYING);
        gm.SetState(GameState.PLAYING);
        HeroController.UnsafeInstance?.UnPause();
        gm.inputHandler?.AllowPause();
    }
}
#endif
