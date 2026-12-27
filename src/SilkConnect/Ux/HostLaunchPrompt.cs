#if WITH_SSMP
// Host Pre-Game Mod Config Prompt on Save Selection (SilkConnect original UX).
// When the player starts hosting via SSMP (OnStartHostRequested -> OpenSaveSlotSelection),
// selecting a save slot (existing UIContinueGame or new-game StartNewGame) opens SilkConnect's
// native Silksong-styled Mod Config panel once BEFORE the host server starts and BEFORE the save
// loads, letting the host review/adjust unlocked room rules (Dynamic Health, Rescue, etc.) and
// click a prominent "确认配置并进入游戏" CTA button (or cancel back to save selection).
//
// Strictly mutually exclusive with guest SaveJoinConfirmation (only arms when OnStartHostRequested
// fired and NetClient.IsConnected == false). Single-player save loading is never affected.

using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace SilkConnect.Ux;

internal sealed class HostLaunchPrompt : IDisposable
{
    private readonly SettingsOverlay settings;
    private readonly Func<bool> isConnected;
    private readonly Action<string> log;

    private static readonly FieldInfo? IsFadingMenuField = AccessTools.Field(typeof(UIManager), "isFadingMenu");

    private Harmony? harmony;
    private FieldInfo? selectionActiveField;
    private FieldInfo? callbackField;
    private MethodInfo? restoreBackButton;
    private Action<bool>? hostCallback;
    private object? hostSelector;
    private UIManager? activeUi;
    private bool hostSelectionArmed;
    private bool waitingForProfiles;
    private bool resuming;
    private bool promptActive;
    private bool probeMode;
    private int generation;
    private GameObject? previousSelection;
    private readonly List<(CanvasGroup Group, float Alpha, bool Interactable, bool BlocksRaycasts)> hiddenGroups = new();

    private static HostLaunchPrompt? instance;

    internal bool IsArmed => hostSelectionArmed;
    internal bool IsPromptActive => promptActive;

    internal HostLaunchPrompt(SettingsOverlay settings, Func<bool> isConnected, Action<string> log)
    {
        this.settings = settings;
        this.isConnected = isConnected;
        this.log = log;
        instance = this;
    }

    internal void Install(Assembly ssmpAssembly)
    {
        if (harmony != null) return;
        try
        {
            var ssmpUi = ssmpAssembly.GetType("SSMP.Ui.UiManager", throwOnError: false);
            if (ssmpUi == null)
            {
                log("[ux] host-prompt.skipped reason=no-ssmp-uimanager");
                return;
            }
            var onStartHost = AccessTools.Method(ssmpUi, "OnStartHostRequested");
            var onBack = AccessTools.Method(ssmpUi, "OnSaveMenuBackPressed");
            selectionActiveField = AccessTools.Field(ssmpUi, "_isSlotSelectionActive");
            callbackField = AccessTools.Field(ssmpUi, "_saveSlotSelectedAction");
            restoreBackButton = AccessTools.Method(ssmpUi, "RestoreSaveMenuBackButton");
            if (onStartHost == null || onBack == null || selectionActiveField == null ||
                callbackField == null || restoreBackButton == null)
            {
                log("[ux] host-prompt.skipped reason=missing-ssmp-hooks");
                return;
            }

            harmony = new Harmony("org.silkconnect.ux.host-prompt");
            harmony.Patch(onStartHost, postfix: new HarmonyMethod(typeof(HostLaunchPrompt), nameof(AfterStartHostRequested)));
            harmony.Patch(onBack, prefix: new HarmonyMethod(typeof(HostLaunchPrompt), nameof(EndHostSelection)));
            harmony.Patch(AccessTools.Method(ssmpUi, "OnSaveSlotSelected"),
                prefix: new HarmonyMethod(typeof(HostLaunchPrompt), nameof(EndHostSelection)));
            harmony.Patch(AccessTools.Method(typeof(UIManager), nameof(UIManager.UIGoToMainMenu)),
                prefix: new HarmonyMethod(typeof(HostLaunchPrompt), nameof(LeavingForTitle)));
            harmony.Patch(AccessTools.Method(typeof(UIManager), nameof(UIManager.UIGoToProfileMenu)),
                prefix: new HarmonyMethod(typeof(HostLaunchPrompt), nameof(OpeningSoloProfiles)));
            harmony.Patch(AccessTools.Method(typeof(UIManager), nameof(UIManager.UIGoBack)),
                prefix: new HarmonyMethod(typeof(HostLaunchPrompt), nameof(BeforeNativeGoBack)));
            harmony.Patch(AccessTools.Method(typeof(UIManager), nameof(UIManager.UIContinueGame), new[] { typeof(int) }),
                prefix: new HarmonyMethod(typeof(HostLaunchPrompt), nameof(BeforeContinueSlot)));
            harmony.Patch(AccessTools.Method(typeof(UIManager), nameof(UIManager.UIContinueGame), new[] { typeof(int), typeof(SaveGameData) }),
                prefix: new HarmonyMethod(typeof(HostLaunchPrompt), nameof(BeforeContinueLoadedSlot)));
            harmony.Patch(AccessTools.Method(typeof(UIManager), nameof(UIManager.StartNewGame), new[] { typeof(bool), typeof(bool) }),
                prefix: new HarmonyMethod(typeof(HostLaunchPrompt), nameof(BeforeStartNewGame)));

            log("[ux] host-prompt.installed");
        }
        catch (Exception ex)
        {
            harmony?.UnpatchSelf();
            harmony = null;
            log($"[ux] host-prompt.installFailed error={ex.GetType().Name}:{ex.Message}");
        }
    }

    internal void Tick()
    {
        if (probeMode) return;
        if (hostSelector == null) return;

        var gm = GameManager.instance;
        if (gm == null || gm.GameState != GameState.MAIN_MENU || isConnected())
        {
            Clear();
            return;
        }

        if (waitingForProfiles && !promptActive && activeUi != null && activeUi.menuState == MainMenuState.SAVE_PROFILES &&
            !UIManager.IsSaveProfileMenu && activeUi.saveProfileScreen != null &&
            activeUi.saveProfileScreen.gameObject.activeInHierarchy && activeUi.saveProfileScreen.interactable)
        {
            waitingForProfiles = false;
            IsFadingMenuField?.SetValue(activeUi, false);
            activeUi.saveProfileScreen.blocksRaycasts = true;
        }

        if (!OwnsSelection) Clear();
        else if (!waitingForProfiles && activeUi != null && activeUi.menuState == MainMenuState.MAIN_MENU)
            AbandonHostSelection();
    }

    internal bool ProbeOpen(Action onConfirmed, Action onCancelled)
    {
        if (!TestRuntime.IsRoomTest) return false;
        promptActive = true;
        probeMode = true;
        int ticket = ++generation;
        settings.OpenHostLaunchPrompt(
            onConfirm: () =>
            {
                if (ticket != generation || !promptActive) return;
                promptActive = false;
                probeMode = false;
                onConfirmed();
            },
            onCancel: () =>
            {
                if (ticket != generation || !promptActive) return;
                promptActive = false;
                probeMode = false;
                onCancelled();
            },
            origin: GameManager.instance?.GameState == GameState.MAIN_MENU
                ? NativeMenuOrigin.MainMenu
                : GameManager.instance?.isPaused == true ? NativeMenuOrigin.PauseMenu : NativeMenuOrigin.Gameplay);
        log("[ux] host-prompt.probeOpened");
        return true;
    }

    public void Dispose()
    {
        Clear();
        harmony?.UnpatchSelf();
        harmony = null;
        if (ReferenceEquals(instance, this)) instance = null;
    }

    private static void AfterStartHostRequested(object __instance)
    {
        instance?.ArmForHost(__instance);
    }

    private bool OwnsSelection => hostSelector != null && hostCallback != null &&
        selectionActiveField?.GetValue(hostSelector) is true && ReferenceEquals(callbackField?.GetValue(hostSelector), hostCallback);

    // Cancel on a slot goes directly to the title, bypassing SSMP's replacement Back
    // button. Its callback(false) removes BOTH GameManager launch hooks without
    // opening another multiplayer screen on top of the native title transition.
    private void AbandonHostSelection()
    {
        if (OwnsSelection)
        {
            hostCallback!(false);
            restoreBackButton!.Invoke(hostSelector, Array.Empty<object>());
            log("[ux] host-prompt.abandoned");
        }
        Clear();
    }

    private static void LeavingForTitle(UIManager __instance)
    {
        if (instance is { } p && p.activeUi == __instance) p.AbandonHostSelection();
    }

    private static void OpeningSoloProfiles(UIManager __instance)
    {
        // SSMP calls GoToProfileMenu directly, not the native Start Game wrapper.
        if (__instance.menuState == MainMenuState.MAIN_MENU) LeavingForTitle(__instance);
    }

    private static void EndHostSelection(object __instance)
    {
        if (instance is { } p && ReferenceEquals(p.hostSelector, __instance))
            p.Clear();
    }

    private static bool BeforeNativeGoBack(UIManager __instance, ref bool __result)
    {
        if (instance is not { promptActive: true } p) return true;
        if (p.settings.IsSkinManagerOpen)
        {
            p.settings.StepBackFromSkinManager();
        }
        else
        {
            p.settings.CancelHostLaunchPrompt();
        }
        __result = true;
        return false;
    }

    private static bool BeforeContinueSlot(UIManager __instance, int __0) =>
        instance?.TryIntercept(__instance, newGame: false, () => __instance.UIContinueGame(__0)) ?? true;

    private static bool BeforeContinueLoadedSlot(UIManager __instance, int __0, SaveGameData __1) =>
        instance?.TryIntercept(__instance, newGame: false, () => __instance.UIContinueGame(__0, __1)) ?? true;

    private static bool BeforeStartNewGame(UIManager __instance, bool __0, bool __1)
    {
        // Unlike ContinueGame, StartNewGame reads the slot from mutable global state.
        if (instance is not { hostSelectionArmed: true } p) return true;
        int slot = GameManager.instance.profileID;
        return p.TryIntercept(__instance, newGame: true, () =>
        {
            GameManager.instance.profileID = slot;
            __instance.StartNewGame(__0, __1);
        });
    }

    private void ArmForHost(object selector)
    {
        Clear();
        if (isConnected()) return;
        if (selectionActiveField?.GetValue(selector) is not true ||
            callbackField?.GetValue(selector) is not Action<bool> callback) return;
        hostSelector = selector;
        hostCallback = callback;
        activeUi = UIManager.instance;
        hostSelectionArmed = true;
        waitingForProfiles = true;
        log("[ux] host-prompt.armed");
    }

    private bool TryIntercept(UIManager manager, bool newGame, Action nativeLaunch)
    {
        if (resuming || !hostSelectionArmed || hostSelector == null || manager == null)
            return true;
        if (isConnected())
        {
            Clear();
            return true;
        }
        if (manager != activeUi || !OwnsSelection || GameManager.instance?.GameState != GameState.MAIN_MENU)
        {
            Clear();
            return true;
        }
        if (promptActive) return false;

        promptActive = true;
        previousSelection = EventSystem.current?.currentSelectedGameObject;
        HideCanvasGroup(manager.saveProfileScreen);
        HideCanvasGroup(manager.saveProfileTitle);
        HideCanvasGroup(manager.saveProfileControls);
        HideCanvasGroup(manager.playModeMenuScreen?.ScreenCanvasGroup);

        int ticket = ++generation;
        log($"[ux] host-prompt.shown newGame={newGame}");

        settings.OpenHostLaunchPrompt(
            onConfirm: () => ResolveLaunch(ticket, confirmed: true, newGame, nativeLaunch),
            onCancel: () => ResolveLaunch(ticket, confirmed: false, newGame, nativeLaunch));
        return false;
    }

    private void ResolveLaunch(int ticket, bool confirmed, bool newGame, Action nativeLaunch)
    {
        if (ticket != generation || !promptActive) return;
        if (!OwnsSelection || isConnected() || activeUi == null || GameManager.instance?.GameState != GameState.MAIN_MENU)
        {
            Clear();
            return;
        }

        var manager = activeUi;
        var restoreFocus = previousSelection;
        promptActive = false;
        previousSelection = null;
        RestoreCanvasGroups();

        if (!confirmed)
        {
            if (newGame && manager != null && manager.menuState == MainMenuState.PLAY_MODE_MENU)
            {
                waitingForProfiles = true;
                manager.UIGoBackToSaveProfiles();
            }
            else if (restoreFocus != null)
            {
                EventSystem.current?.SetSelectedGameObject(restoreFocus);
            }
            log($"[ux] host-prompt.cancelled newGame={newGame}");
            return;
        }

        // Display calibration and save-space checks may still return to the title.
        // Keep ownership until SSMP actually consumes the GameManager launch.
        hostSelectionArmed = false;

        resuming = true;
        try
        {
            log($"[ux] host-prompt.confirmed newGame={newGame}");
            nativeLaunch();
        }
        finally
        {
            resuming = false;
        }
    }

    private void HideCanvasGroup(CanvasGroup? group)
    {
        if (group == null) return;
        hiddenGroups.Add((group, group.alpha, group.interactable, group.blocksRaycasts));
        group.alpha = 0f;
        group.interactable = false;
        group.blocksRaycasts = false;
    }

    private void RestoreCanvasGroups()
    {
        foreach (var (group, alpha, wasInteractable, blocks) in hiddenGroups)
        {
            if (group == null) continue;
            group.alpha = alpha;
            group.interactable = wasInteractable;
            group.blocksRaycasts = blocks;
        }
        hiddenGroups.Clear();
    }

    private void Clear()
    {
        generation++;
        if (promptActive)
        {
            promptActive = false;
            settings.CloseSilentlyForHostPromptTeardown();
        }
        RestoreCanvasGroups();
        hostSelectionArmed = false;
        waitingForProfiles = false;
        probeMode = false;
        hostSelector = null;
        hostCallback = null;
        activeUi = null;
        previousSelection = null;
    }
}
#endif
