#if WITH_SSMP
// Unified native Hollow Knight: Silksong UGUI MenuScreen builder & transition host.
// Clones Silksong's live UIManager prefabs (optionsMenuScreen, gameOptionsMenuScreen,
// achievementsMenuScreen, quitGamePrompt) so every SilkConnect menu inherits Silksong's
// authentic TopFleur/BottomFleur animators, LeftCursor/RightCursor silk pointers,
// FlashEffect, native serif typography, native Scrollbar, MenuAudioController sounds,
// and full mouse/keyboard/controller EventSystem navigation.
//
// Provenance: Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd,
// GPL-3.0-only): NativeConnectionMenu.cs, MenuPointerNavigation.cs, CoopMenu.cs, ModMenu.cs.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using InControl;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SilkConnect.Ux;

internal enum NativeMenuOrigin
{
    None = 0,
    MainMenu = 1,
    OptionsMenu = 2,
    PauseMenu = 3,
    Gameplay = 4,
    HostSaveSelection = 5,
    SsmpMultiplayer = 6
}

internal sealed class NativeMenuScreenEntry
{
    internal readonly MenuScreen Screen;
    internal readonly Action OnBack;
    internal readonly Action? OnRefresh;

    internal NativeMenuScreenEntry(MenuScreen screen, Action onBack, Action? onRefresh = null)
    {
        Screen = screen;
        OnBack = onBack;
        OnRefresh = onRefresh;
    }
}

internal sealed class NativeMenuHost : IDisposable
{
    private static readonly FieldInfo? IsFadingMenuField = AccessTools.Field(typeof(UIManager), "isFadingMenu");
    private static readonly FieldInfo? GameTitleField = AccessTools.Field(typeof(UIManager), "gameTitle");
    private static readonly FieldInfo? SubtitleFsmField = AccessTools.Field(typeof(UIManager), "subtitleFSM");
    private static readonly FieldInfo? InputHandlerField = AccessTools.Field(typeof(UIManager), "ih");
    private static readonly MethodInfo? StopCurrentFadeMethod = AccessTools.Method(typeof(UIManager), "StopCurrentFade");
    private static readonly MethodInfo? FadeOutSpriteMethod = AccessTools.Method(typeof(UIManager), "FadeOutSprite");
    private static readonly FieldInfo? HasApplyButtonField = AccessTools.Field(typeof(MenuOptionHorizontal), "hasApplyButton");
    private static readonly FieldInfo? MenuButtonListEntriesField = AccessTools.Field(typeof(MenuButtonList), "entries");
    private static readonly MethodInfo? MenuButtonListSetupActiveMethod = AccessTools.Method(typeof(MenuButtonList), "SetupActive");
    private static readonly MethodInfo? MenuSelectableCacheCancelMethod = AccessTools.Method(typeof(MenuSelectable), "CacheCancelEvent");
    private static readonly FieldInfo? MenuSelectableDeselectForcedField = AccessTools.Field(typeof(MenuSelectable), "deselectWasForced");
    private static readonly FieldInfo? MenuPreventDeselectForcedField = AccessTools.Field(typeof(MenuPreventDeselect), "deselectWasForced");

    private static NativeMenuHost? instance;

    private readonly UxLocalizationRuntime localization;
    private readonly Action openModSettingsFromOptions;
    private readonly Action<string> log;

    private Harmony? harmony;
    private readonly List<NativeMenuScreenEntry> stack = new();
    private readonly Queue<IEnumerator> transitions = new();
    private Coroutine? transitionRoutine;
    private MenuScreen? showingScreen;
    private UIManager? transitionUi;
    private NativeMenuOrigin origin = NativeMenuOrigin.None;
    private bool gameplayInputPaused;
    private bool gameplayModalDimmerShown;
    private UIManager? optionsInjectedUi;
    private MenuButton? optionsEntryButton;
    private Text? optionsEntryLabel;
    private float nextOptionsCheck;
    private int cancelInputFrame = -1;

    internal bool HasOpenScreen => stack.Count > 0;
    internal MenuScreen? TopScreen => stack.Count > 0 ? stack[stack.Count - 1].Screen : null;
    internal NativeMenuOrigin CurrentOrigin => origin;
    internal bool IsInstalled => harmony != null;

    internal static bool IsTypingInInputField
    {
        get
        {
            var selected = EventSystem.current?.currentSelectedGameObject;
            if (selected == null) return false;
            var input = selected.GetComponent<InputField>();
            return input != null && input.isFocused;
        }
    }

    internal NativeMenuHost(
        UxLocalizationRuntime localization,
        Action openModSettingsFromOptions,
        Action<string> log)
    {
        this.localization = localization;
        this.openModSettingsFromOptions = openModSettingsFromOptions;
        this.log = log;
        instance = this;
    }

    internal void Install()
    {
        if (harmony != null) return;
        try
        {
            harmony = new Harmony("org.silkconnect.ux.native-menu");

            var updateSetting = AccessTools.Method(typeof(MenuOptionHorizontal), "UpdateSetting");
            if (updateSetting != null)
                harmony.Patch(updateSetting, postfix: new HarmonyMethod(typeof(NativeMenuHost), nameof(AfterHorizontalUpdateSetting)));

            var onPointerClick = AccessTools.Method(typeof(MenuOptionHorizontal), nameof(MenuOptionHorizontal.OnPointerClick));
            if (onPointerClick != null)
                harmony.Patch(onPointerClick, prefix: new HarmonyMethod(typeof(NativeMenuHost), nameof(BeforeHorizontalPointerClick)));

            var uiGoBack = AccessTools.Method(typeof(UIManager), nameof(UIManager.UIGoBack));
            if (uiGoBack != null)
                harmony.Patch(uiGoBack, prefix: new HarmonyMethod(typeof(NativeMenuHost), nameof(BeforeUIGoBack)));

            var sendMenuButtons = AccessTools.Method(typeof(HollowKnightInputModule), "SendButtonEventToSelectedObject");
            harmony.Patch(sendMenuButtons, prefix: new HarmonyMethod(typeof(NativeMenuHost), nameof(BeforeSendMenuButtons)));

            var pauseGameToggle = AccessTools.Method(typeof(GameManager), "PauseGameToggle", new[] { typeof(bool) });
            harmony.Patch(pauseGameToggle, prefix: new HarmonyMethod(typeof(NativeMenuHost), nameof(BeforePauseGameToggle)));

            var setCursorVisible = AccessTools.Method(typeof(InputHandler), "SetCursorVisible");
            harmony.Patch(setCursorVisible, prefix: new HarmonyMethod(typeof(NativeMenuHost), nameof(BeforeSetCursorVisible)));

            log("[ux] native-menu.installed");
        }
        catch (Exception ex)
        {
            harmony?.UnpatchSelf();
            harmony = null;
            log($"[ux] native-menu.installFailed error={ex.GetType().Name}:{ex.Message}");
        }
    }

    internal void Tick()
    {
        // Prune any destroyed screens (e.g. after full scene reload).
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            if (stack[i].Screen == null)
                stack.RemoveAt(i);
        }
        if (stack.Count == 0 && transitions.Count == 0 && transitionRoutine == null && gameplayInputPaused)
        {
            RestoreGameplayInputAndDimmer();
        }

        if (Time.unscaledTime >= nextOptionsCheck)
        {
            nextOptionsCheck = Time.unscaledTime + 0.5f;
            EnsureOptionsMenuEntry();
        }
    }

    internal void RefreshInjectedLabels()
    {
        if (optionsEntryLabel != null)
        {
            string label = localization.T("SilkConnect 设置");
            if (optionsEntryLabel.text != label) optionsEntryLabel.text = label;
            ApplyFont(optionsEntryLabel, localization.ResolveUiFont(isTitle: false));
        }
    }

    internal void EnsureOptionsMenuEntry()
    {
        var ui = UnityEngine.Object.FindFirstObjectByType<UIManager>();
        if (ui == null || ui.optionsMenuScreen == null) return;
        if (optionsInjectedUi == ui && optionsEntryButton != null)
        {
            RefreshInjectedLabels();
            return;
        }

        try
        {
            var optScreen = ui.optionsMenuScreen;
            var content = optScreen.transform.Find("Content") as RectTransform;
            if (content == null) return;

            var existing = content.Find("SilkConnectOptions");
            if (existing != null)
            {
                optionsInjectedUi = ui;
                optionsEntryButton = existing.GetComponentInChildren<MenuButton>(true);
                optionsEntryLabel = existing.GetComponentInChildren<Text>(true);
                RefreshInjectedLabels();
                return;
            }

            // Clone KeyboardOptions wrapper row so spacing, anchors, cursors, flash, and audio match natively.
            var templateWrapper = content.Find("KeyboardOptions") ?? content.Find("GameOptions");
            if (templateWrapper == null) return;

            var cloneWrapper = UnityEngine.Object.Instantiate(templateWrapper.gameObject, content, false);
            cloneWrapper.name = "SilkConnectOptions";
            var cloneRect = (RectTransform)cloneWrapper.transform;
            var tplRect = (RectTransform)templateWrapper;
            cloneRect.anchoredPosition = tplRect.anchoredPosition + new Vector2(0f, -105f);

            var btn = cloneWrapper.GetComponentInChildren<MenuButton>(true);
            if (btn == null)
            {
                UnityEngine.Object.Destroy(cloneWrapper);
                return;
            }
            btn.gameObject.name = "SilkConnectOptionsButton";
            ConfigureClonedMenuButton(
                btn,
                localization.T("SilkConnect 设置"),
                localization.ResolveUiFont(isTitle: false),
                onSubmit: () => openModSettingsFromOptions(),
                onCancel: null,
                keepSelectedOnSubmit: false,
                useCustomCancel: false);
            btn.cancelAction = CancelAction.LeaveOptionsMenu;

            // Append to OptionsMenuScreen's MenuButtonList before Back/ApplyButton so keyboard/gamepad nav links smoothly.
            var list = optScreen.GetComponent<MenuButtonList>();
            if (list != null && MenuButtonListEntriesField != null)
            {
                var arr = MenuButtonListEntriesField.GetValue(list) as Array;
                var entryType = arr?.GetType().GetElementType();
                if (arr != null && entryType != null)
                {
                    int backIdx = arr.Length;
                    for (int i = 0; i < arr.Length; i++)
                    {
                        var sel = AccessTools.Field(entryType, "selectable")?.GetValue(arr.GetValue(i)) as Selectable;
                        if (sel != null && sel == optScreen.backButton)
                        {
                            backIdx = i;
                            break;
                        }
                    }

                    var newArr = Array.CreateInstance(entryType, arr.Length + 1);
                    for (int i = 0; i < backIdx; i++)
                        newArr.SetValue(arr.GetValue(i), i);

                    object newEntry = Activator.CreateInstance(entryType);
                    AccessTools.Field(entryType, "selectable")?.SetValue(newEntry, btn);
                    AccessTools.Field(entryType, "forceEnable")?.SetValue(newEntry, true);
                    newArr.SetValue(newEntry, backIdx);

                    for (int i = backIdx; i < arr.Length; i++)
                        newArr.SetValue(arr.GetValue(i), i + 1);

                    MenuButtonListEntriesField.SetValue(list, newArr);
                    MenuButtonListSetupActiveMethod?.Invoke(list, Array.Empty<object>());
                }
            }

            optionsInjectedUi = ui;
            optionsEntryButton = btn;
            optionsEntryLabel = btn.GetComponentInChildren<Text>(true);
            log("[ux] native-menu.optionsEntryInjected");
        }
        catch (Exception ex)
        {
            log($"[ux] native-menu.optionsEntryFailed error={ex.GetBaseException()}");
        }
    }

    internal NativeMenuOrigin DetectCurrentOrigin()
    {
        var gm = GameManager.instance;
        var ui = UIManager.instance;
        if (gm == null || ui == null) return NativeMenuOrigin.None;

        if (gm.GameState == GameState.MAIN_MENU)
        {
            if (ui.menuState == MainMenuState.OPTIONS_MENU && ui.optionsMenuScreen != null && ui.optionsMenuScreen.gameObject.activeInHierarchy)
                return NativeMenuOrigin.OptionsMenu;
            return NativeMenuOrigin.MainMenu;
        }
        if (gm.isPaused || gm.GameState == GameState.PAUSED)
        {
            if (ui.menuState == MainMenuState.OPTIONS_MENU && ui.optionsMenuScreen != null && ui.optionsMenuScreen.gameObject.activeInHierarchy)
                return NativeMenuOrigin.OptionsMenu;
            return NativeMenuOrigin.PauseMenu;
        }
        return NativeMenuOrigin.Gameplay;
    }

    internal void OpenRootScreen(NativeMenuScreenEntry entry, NativeMenuOrigin openOrigin, bool dimGameplay = true)
    {
        var ui = UIManager.instance;
        if (ui == null || entry.Screen == null) return;

        // If already on top of stack, just refresh.
        if (stack.Count > 0 && stack[stack.Count - 1].Screen == entry.Screen)
        {
            entry.OnRefresh?.Invoke();
            return;
        }

        // Hide any previous custom screens if reopening a fresh root.
        foreach (var prev in stack)
        {
            if (prev.Screen != null && prev.Screen != entry.Screen)
                HideScreenImmediate(prev.Screen);
        }
        stack.Clear();

        if (origin == NativeMenuOrigin.Gameplay && openOrigin != NativeMenuOrigin.Gameplay)
            RestoreGameplayInputAndDimmer();
        origin = openOrigin;
        stack.Add(entry);
        entry.OnRefresh?.Invoke();
        QueueTransition(ui, OpenRootRoutine(ui, entry.Screen, openOrigin, dimGameplay));
    }

    internal void PushScreen(NativeMenuScreenEntry entry)
    {
        var ui = UIManager.instance;
        if (ui == null || entry.Screen == null) return;

        if (stack.Count == 0)
        {
            OpenRootScreen(entry, DetectCurrentOrigin());
            return;
        }

        var prev = stack[stack.Count - 1];
        if (prev.Screen == entry.Screen)
        {
            entry.OnRefresh?.Invoke();
            return;
        }

        stack.Add(entry);
        entry.OnRefresh?.Invoke();
        HideScreenImmediate(prev.Screen);
        QueueTransition(ui, ShowScreenNative(ui, entry.Screen));
    }

    internal void PopScreen()
    {
        var ui = UIManager.instance;
        if (stack.Count == 0) return;

        var top = stack[stack.Count - 1];
        stack.RemoveAt(stack.Count - 1);
        HideScreenImmediate(top.Screen);

        if (stack.Count > 0)
        {
            var under = stack[stack.Count - 1];
            under.OnRefresh?.Invoke();
            if (ui != null)
                QueueTransition(ui, ShowScreenNative(ui, under.Screen));
            return;
        }

        var returnOrigin = origin;
        origin = NativeMenuOrigin.None;
        if (ui != null)
            QueueTransition(ui, CloseRootRoutine(ui, returnOrigin));
        else
            RestoreGameplayInputAndDimmer();
    }

    internal void CloseAllSilently()
    {
        CancelTransitions();
        foreach (var item in stack)
        {
            if (item.Screen != null) HideScreenImmediate(item.Screen);
        }
        stack.Clear();
        origin = NativeMenuOrigin.None;
        RestoreGameplayInputAndDimmer();
    }

    internal void HideTopWithoutReturningToOrigin()
    {
        if (stack.Count == 0) return;
        var top = stack[stack.Count - 1];
        stack.RemoveAt(stack.Count - 1);
        HideScreenImmediate(top.Screen);
        if (stack.Count == 0)
        {
            CancelTransitions();
            origin = NativeMenuOrigin.None;
            RestoreGameplayInputAndDimmer();
        }
    }

    internal bool HandleCancelFromTop()
    {
        if (stack.Count == 0) return false;
        if (IsTypingInInputField) return true;
        var top = stack[stack.Count - 1];
        top.OnBack?.Invoke();
        return true;
    }

    private void QueueTransition(UIManager ui, IEnumerator transition)
    {
        if (transitionUi != null && transitionUi != ui) CancelTransitions();
        transitions.Enqueue(transition);
        if (transitionRoutine != null) return;
        transitionUi = ui;
        transitionRoutine = ui.StartCoroutine(DrainTransitions());
    }

    private IEnumerator DrainTransitions()
    {
        // The first yield also lets callbacks from the current pointer event finish.
        yield return null;
        while (transitions.Count > 0)
            yield return transitions.Dequeue();
        transitionRoutine = null;
        transitionUi = null;
    }

    private void CancelTransitions()
    {
        transitions.Clear();
        var ui = transitionUi;
        if (ui != null && transitionRoutine != null) ui.StopCoroutine(transitionRoutine);
        transitionRoutine = null;
        transitionUi = null;
        if (showingScreen != null) HideScreenImmediate(showingScreen);
        showingScreen = null;
        if (ui != null) IsFadingMenuField?.SetValue(ui, false);
    }

    private IEnumerator OpenRootRoutine(UIManager ui, MenuScreen target, NativeMenuOrigin openOrigin, bool dimGameplay)
    {
        if (stack.Count == 0 || stack[0].Screen != target) yield break;
        if (openOrigin == NativeMenuOrigin.MainMenu)
        {
            FadeOutMainMenuTitleAndButtons(ui);
            yield return new WaitForSecondsRealtime(0.10f);
        }
        else if (openOrigin == NativeMenuOrigin.OptionsMenu && ui.optionsMenuScreen != null)
        {
            yield return ui.HideMenu(ui.optionsMenuScreen, true);
        }
        else if (openOrigin == NativeMenuOrigin.PauseMenu && ui.pauseMenuScreen != null)
        {
            yield return ui.HideMenu(ui.pauseMenuScreen, true);
        }
        else if (openOrigin == NativeMenuOrigin.Gameplay)
        {
            AcquireGameplayInputPauseAndDimmer(ui, dimGameplay);
        }
        // HostSaveSelection and SsmpMultiplayer handle their own outgoing screen fade.

        if (target == null || TopScreen != target) yield break;
        yield return ShowScreenNative(ui, target);
    }

    private IEnumerator CloseRootRoutine(UIManager ui, NativeMenuOrigin returnOrigin)
    {
        if (stack.Count > 0) yield break;

        if (returnOrigin == NativeMenuOrigin.OptionsMenu && ui.optionsMenuScreen != null)
        {
            yield return ui.ShowMenu(ui.optionsMenuScreen);
        }
        else if (returnOrigin == NativeMenuOrigin.PauseMenu && ui.pauseMenuScreen != null)
        {
            yield return ui.ShowMenu(ui.pauseMenuScreen);
        }
        else if (returnOrigin == NativeMenuOrigin.MainMenu)
        {
            ui.UIGoToMainMenu();
        }
        else if (returnOrigin == NativeMenuOrigin.Gameplay)
        {
            RestoreGameplayInputAndDimmer();
        }
        // HostSaveSelection and SsmpMultiplayer restore their own screen in their callback.
    }

    private IEnumerator ShowScreenNative(UIManager ui, MenuScreen target)
    {
        if (target == null || TopScreen != target) yield break;
        showingScreen = target;
        // Immediate hides cancel MenuSelectable.ValidateDeselect coroutines mid-frame;
        // clear any stale deselectWasForced flag before reactivating the screen so
        // hover-to-empty-space cannot drop focus to null on reopen.
        ResetMenuSelectableDeselectFlags(target);
        target.gameObject.SetActive(true);
        target.transform.SetAsLastSibling();
        yield return ui.ShowMenu(target);
        showingScreen = null;
        if (target == null || TopScreen != target)
        {
            HideScreenImmediate(target);
            yield break;
        }
        // Clear any lingering fade flag and ensure focus lands on defaultHighlight.
        IsFadingMenuField?.SetValue(ui, false);
        // ShowMenu uses the non-persistent fade path, which does not restore blocksRaycasts.
        if (target.ScreenCanvasGroup is { } group) group.blocksRaycasts = true;
        foreach (string section in new[] { "Content", "Controls" })
            if (target.transform.Find(section)?.GetComponent<CanvasGroup>() is { } sectionGroup)
                sectionGroup.blocksRaycasts = true;
        if (InputHandlerField?.GetValue(ui) is InputHandler input)
        {
            input.StartUIInput();
        }
        if (target.defaultHighlight != null && EventSystem.current != null)
        {
            var cur = EventSystem.current.currentSelectedGameObject;
            if (cur == null || !cur.transform.IsChildOf(target.transform))
            {
                UIManager.HighlightSelectableNoSound(target.defaultHighlight);
            }
        }
    }

    internal static void HideScreenImmediate(MenuScreen? screen)
    {
        if (screen == null) return;
        var ui = UIManager.instance;
        if (ui != null) StopCurrentFadeMethod?.Invoke(ui, new object[] { screen });
        var cg = screen.ScreenCanvasGroup;
        if (cg != null)
        {
            cg.alpha = 0f;
            cg.interactable = false;
            cg.blocksRaycasts = false;
        }
        screen.gameObject.SetActive(false);
        ResetMenuSelectableDeselectFlags(screen);
    }

    private static void ResetMenuSelectableDeselectFlags(MenuScreen? screen)
    {
        if (screen == null) return;
        if (MenuSelectableDeselectForcedField != null)
        {
            foreach (var selectable in screen.GetComponentsInChildren<MenuSelectable>(true))
                MenuSelectableDeselectForcedField.SetValue(selectable, false);
        }
        if (MenuPreventDeselectForcedField != null)
        {
            foreach (var prevent in screen.GetComponentsInChildren<MenuPreventDeselect>(true))
                MenuPreventDeselectForcedField.SetValue(prevent, false);
        }
    }

    private static void FadeOutMainMenuTitleAndButtons(UIManager ui)
    {
        try
        {
            if (GameTitleField?.GetValue(ui) is SpriteRenderer sr && sr != null &&
                FadeOutSpriteMethod?.Invoke(ui, new object[] { sr }) is IEnumerator fadeTitle)
                ui.StartCoroutine(fadeTitle);
            if (SubtitleFsmField?.GetValue(ui) is PlayMakerFSM fsm && fsm != null)
                fsm.SendEvent("FADE OUT");
            if (ui.mainMenuScreen != null)
                ui.StartCoroutine(ui.FadeOutCanvasGroup(ui.mainMenuScreen, true, false));
        }
        catch { }
    }

    private void AcquireGameplayInputPauseAndDimmer(UIManager ui, bool dimGameplay)
    {
        try
        {
            if (dimGameplay && ui.modalDimmer != null)
            {
                ui.StartCoroutine(ui.FadeInCanvasGroup(ui.modalDimmer, false));
                gameplayModalDimmerShown = true;
            }
            if (!gameplayInputPaused)
            {
                var hero = HeroController.UnsafeInstance;
                if (hero != null && !hero.controlReqlinquished)
                {
                    hero.IgnoreInput();
                    gameplayInputPaused = true;
                }
            }
            if (InputHandlerField?.GetValue(ui) is InputHandler ih && ih != null)
                ih.StartUIInput();
        }
        catch { }
    }

    private void RestoreGameplayInputAndDimmer()
    {
        try
        {
            var ui = UIManager.instance;
            if (gameplayModalDimmerShown && ui != null && ui.modalDimmer != null)
            {
                ui.StartCoroutine(ui.FadeOutCanvasGroup(ui.modalDimmer, true, false));
            }
            gameplayModalDimmerShown = false;

            if (gameplayInputPaused)
            {
                var hero = HeroController.UnsafeInstance;
                if (hero != null) hero.AcceptInput();
                gameplayInputPaused = false;
            }

            if (ui != null && GameManager.instance?.GameState == GameState.PLAYING)
            {
                if (InputHandlerField?.GetValue(ui) is InputHandler ih && ih != null)
                {
                    ih.StopUIInput();
                    // StopUIInput() clears acceptingInput alongside UI nav/mouse; restore it so
                    // InputHandler.Update() keeps running PlayingInput() (Needolin/Inventory) and Pause.
                    ih.StartAcceptingInput();
                }
            }
        }
        catch { }
    }

    // --- Harmony hooks ---

    private static void AfterHorizontalUpdateSetting(MenuOptionHorizontal __instance)
    {
        var hook = __instance.GetComponent<NativeOptionHook>();
        hook?.HandleChanged(__instance.selectedOptionIndex);
    }

    private static bool BeforeHorizontalPointerClick(MenuOptionHorizontal __instance, PointerEventData __0)
    {
        var nav = __instance.GetComponent<NativePointerRow>();
        if (nav == null) return true;
        return !nav.HandlePointerClick(__instance, __0);
    }

    private static void BeforeSetCursorVisible(ref bool __0)
    {
        // InputHandler decides every frame, and hides/locks the cursor during unpaused gameplay.
        // InControl skips ProcessMouseEvent entirely while the cursor is hidden.
        if (instance?.TopScreen is { } screen && screen != null && screen.gameObject.activeInHierarchy)
            __0 = true;
    }

    private bool TryConsumeCancelInput()
    {
        // Escape can reach both the pause poll and the menu input module in the same frame.
        if (cancelInputFrame == Time.frameCount) return true;
        if (TopScreen == null) return false;
        cancelInputFrame = Time.frameCount;
        if (transitionRoutine == null && UIManager.instance?.IsFadingMenu != true)
            HandleCancelFromTop();
        return true;
    }

    private static bool BeforeSendMenuButtons(HollowKnightInputModule __instance)
    {
        return __instance.CancelAction?.WasPressed != true || instance?.TryConsumeCancelInput() != true;
    }

    private static bool BeforePauseGameToggle(GameManager __instance, bool __0, ref IEnumerator __result)
    {
        // The keyboard pause poll calls this with playSound=true, separately from UI cancel.
        if (!__0 || __instance.inputHandler?.inputActions?.Pause.WasPressed != true ||
            instance?.TryConsumeCancelInput() != true)
            return true;
        __result = Array.Empty<object>().GetEnumerator();
        return false;
    }

    private static bool BeforeUIGoBack(ref bool __result)
    {
        if (instance == null || !instance.HasOpenScreen) return true;
        if (IsTypingInInputField)
        {
            __result = true;
            return false;
        }
        instance.HandleCancelFromTop();
        __result = true;
        return false;
    }

    // --- Static Silksong Native Prefab Cloning & Layout Helpers ---

    internal static MenuScreen? CreateScreenShell(
        string objectName,
        string titleText,
        Font? font,
        Action onBack,
        out Text titleLabel,
        out RectTransform contentArea,
        out RectTransform controlsArea,
        out MenuButton backButton)
    {
        titleLabel = null!;
        contentArea = null!;
        controlsArea = null!;
        backButton = null!;

        var ui = UIManager.instance;
        if (ui == null || ui.UICanvas == null || ui.optionsMenuScreen == null) return null;

        var clone = UnityEngine.Object.Instantiate(ui.optionsMenuScreen.gameObject, ui.UICanvas.transform, false);
        clone.name = objectName;

        // Remove native MenuButtonList so our explicit navigation never gets overwritten.
        foreach (var mbl in clone.GetComponentsInChildren<MenuButtonList>(true))
            UnityEngine.Object.DestroyImmediate(mbl);

        var screen = clone.GetComponent<MenuScreen>();
        if (screen == null)
        {
            UnityEngine.Object.Destroy(clone);
            return null;
        }

        // Configure Title
        var titleTf = clone.transform.Find("Title");
        if (titleTf != null)
        {
            StripLocalizers(titleTf.gameObject);
            titleLabel = titleTf.GetComponent<Text>() ?? titleTf.GetComponentInChildren<Text>(true);
            if (titleLabel != null)
            {
                titleLabel.text = titleText;
                titleLabel.supportRichText = false;
                titleLabel.verticalOverflow = VerticalWrapMode.Overflow;
                ApplyFont(titleLabel, font);
            }
        }

        // Clear Content area & strip layout groups so we place rows deterministically
        contentArea = clone.transform.Find("Content") as RectTransform ?? new GameObject("Content", typeof(RectTransform)).GetComponent<RectTransform>();
        if (contentArea.parent != clone.transform) contentArea.SetParent(clone.transform, false);
        foreach (var lg in contentArea.GetComponents<LayoutGroup>()) UnityEngine.Object.DestroyImmediate(lg);
        foreach (var csf in contentArea.GetComponents<ContentSizeFitter>()) UnityEngine.Object.DestroyImmediate(csf);
        for (int i = contentArea.childCount - 1; i >= 0; i--)
            UnityEngine.Object.DestroyImmediate(contentArea.GetChild(i).gameObject);

        // Configure Controls area & BackButton
        controlsArea = clone.transform.Find("Controls") as RectTransform ?? new GameObject("Controls", typeof(RectTransform)).GetComponent<RectTransform>();
        if (controlsArea.parent != clone.transform) controlsArea.SetParent(clone.transform, false);
        MenuButton? foundBack = null;
        for (int i = controlsArea.childCount - 1; i >= 0; i--)
        {
            var ch = controlsArea.GetChild(i);
            var mb = ch.GetComponent<MenuButton>();
            if (foundBack == null && mb != null)
            {
                foundBack = mb;
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(ch.gameObject);
            }
        }
        backButton = foundBack!;
        if (backButton != null)
        {
            backButton.gameObject.name = "BackButton";
            ConfigureClonedMenuButton(backButton, "返回", font, onBack, onBack, keepSelectedOnSubmit: false);
            screen.backButton = backButton;
        }

        HideScreenImmediate(screen);
        return screen;
    }

    internal static MenuButton? CreateMenuButton(
        Transform parent,
        string objectName,
        string label,
        Vector2 anchoredPosition,
        Font? font,
        Action onSubmit,
        Action onCancel,
        bool keepSelectedOnSubmit = false,
        float width = 900f,
        float height = 74f,
        int fontSize = 40)
    {
        var ui = UIManager.instance;
        var template = FindMenuButtonTemplate(ui);
        if (template == null) return null;

        var clone = UnityEngine.Object.Instantiate(template.gameObject, parent, false);
        clone.name = objectName;
        var rect = (RectTransform)clone.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = new Vector2(width, height);

        var btn = clone.GetComponent<MenuButton>();
        ConfigureClonedMenuButton(btn, label, font, onSubmit, onCancel, keepSelectedOnSubmit);
        var text = btn.GetComponentInChildren<Text>(true);
        if (text != null)
        {
            text.fontSize = fontSize;
            text.alignment = TextAnchor.MiddleCenter;
            text.supportRichText = false;
            ApplyFont(text, font);
        }
        return btn;
    }

    internal static MenuButton? CreateInputRow(
        Transform parent,
        string objectName,
        string label,
        string initialValue,
        Vector2 anchoredPosition,
        int charLimit,
        Font? font,
        Action onCancel,
        InputField.OnValidateInput? validator,
        Action<string>? onChanged,
        out InputField inputField,
        out Text captionLabel,
        bool concealed = false,
        string placeholder = "",
        float rowWidth = 1120f,
        float rowHeight = 72f)
    {
        inputField = null!;
        captionLabel = null!;

        InputField? localInput = null;
        var row = CreateMenuButton(
            parent,
            objectName,
            label,
            anchoredPosition,
            font,
            onSubmit: () =>
            {
                if (localInput != null)
                {
                    localInput.Select();
                    localInput.ActivateInputField();
                }
            },
            onCancel: onCancel,
            keepSelectedOnSubmit: true,
            width: rowWidth,
            height: rowHeight,
            fontSize: 38);
        if (row == null) return null;

        // Reposition caption to left column and reparent CursorLeft/CursorRight to outer edges of the full row (HC pattern).
        captionLabel = row.GetComponentInChildren<Text>(true);
        if (captionLabel != null)
        {
            foreach (var csf in captionLabel.GetComponents<ContentSizeFitter>())
                UnityEngine.Object.DestroyImmediate(csf);

            foreach (var (cursorName, cursorX) in new[] { ("CursorLeft", -(rowWidth * 0.5f + 26f)), ("CursorRight", rowWidth * 0.5f + 26f) })
            {
                var cursor = captionLabel.transform.Find(cursorName) ?? row.transform.Find(cursorName);
                if (cursor == null) continue;
                cursor.SetParent(row.transform, false);
                var cr = (RectTransform)cursor;
                cr.anchorMin = cr.anchorMax = cr.pivot = new Vector2(0.5f, 0.5f);
                cr.anchoredPosition = new Vector2(cursorX, 0f);
            }

            captionLabel.alignment = TextAnchor.MiddleLeft;
            captionLabel.fontSize = 38;
            captionLabel.supportRichText = false;
            ApplyFont(captionLabel, font);
            var capRect = captionLabel.rectTransform;
            capRect.anchorMin = capRect.anchorMax = capRect.pivot = new Vector2(0.5f, 0.5f);
            float captionWidth = rowWidth - 640f;
            capRect.sizeDelta = new Vector2(captionWidth, rowHeight);
            capRect.anchoredPosition = new Vector2((captionWidth - rowWidth) * 0.5f, 0f);
            captionLabel.resizeTextForBestFit = true;
            captionLabel.resizeTextMinSize = 24;
            captionLabel.resizeTextMaxSize = 38;
            captionLabel.verticalOverflow = VerticalWrapMode.Overflow;
        }

        // Right-column InputField with subtle native ivory hairline underline
        var fieldGo = new GameObject("Input", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(InputField));
        fieldGo.transform.SetParent(row.transform, false);
        var fieldRect = (RectTransform)fieldGo.transform;
        fieldRect.anchorMin = fieldRect.anchorMax = fieldRect.pivot = new Vector2(0.5f, 0.5f);
        fieldRect.sizeDelta = new Vector2(560f, 58f);
        fieldRect.anchoredPosition = new Vector2((rowWidth * 0.5f) - 310f, 0f);

        var bg = fieldGo.GetComponent<Image>();
        bg.color = new Color(1f, 1f, 1f, 0.04f);

        var underlineGo = new GameObject("Underline", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        underlineGo.transform.SetParent(fieldGo.transform, false);
        var ulRect = (RectTransform)underlineGo.transform;
        ulRect.anchorMin = new Vector2(0f, 0f);
        ulRect.anchorMax = new Vector2(1f, 0f);
        ulRect.pivot = new Vector2(0.5f, 0f);
        ulRect.anchoredPosition = Vector2.zero;
        ulRect.sizeDelta = new Vector2(0f, 2f);
        var ulImg = underlineGo.GetComponent<Image>();
        ulImg.color = new Color(0.92f, 0.89f, 0.84f, 0.34f);
        ulImg.raycastTarget = false;

        var valGo = new GameObject("Value", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        valGo.transform.SetParent(fieldGo.transform, false);
        var valText = valGo.GetComponent<Text>();
        ApplyFont(valText, font ?? captionLabel?.font);
        valText.color = Color.white;
        valText.supportRichText = false;
        valText.alignment = TextAnchor.MiddleRight;
        valText.fontSize = 36;
        valText.resizeTextForBestFit = true;
        valText.resizeTextMinSize = 22;
        valText.resizeTextMaxSize = 36;
        valText.rectTransform.anchorMin = Vector2.zero;
        valText.rectTransform.anchorMax = Vector2.one;
        valText.rectTransform.offsetMin = new Vector2(12f, 2f);
        valText.rectTransform.offsetMax = new Vector2(-12f, -2f);

        Text? phText = null;
        if (!string.IsNullOrEmpty(placeholder))
        {
            var phGo = new GameObject("Placeholder", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            phGo.transform.SetParent(fieldGo.transform, false);
            phText = phGo.GetComponent<Text>();
            ApplyFont(phText, font ?? captionLabel?.font);
            phText.text = placeholder;
            phText.color = new Color(0.75f, 0.72f, 0.68f, 0.48f);
            phText.supportRichText = false;
            phText.alignment = TextAnchor.MiddleRight;
            phText.fontSize = 32;
            phText.raycastTarget = false;
            phText.rectTransform.anchorMin = Vector2.zero;
            phText.rectTransform.anchorMax = Vector2.one;
            phText.rectTransform.offsetMin = new Vector2(12f, 2f);
            phText.rectTransform.offsetMax = new Vector2(-12f, -2f);
        }

        var input = fieldGo.GetComponent<InputField>();
        input.targetGraphic = bg;
        input.textComponent = valText;
        if (phText != null) input.placeholder = phText;
        input.characterLimit = charLimit;
        input.lineType = InputField.LineType.SingleLine;
        input.shouldActivateOnSelect = false;
        input.navigation = new Navigation { mode = Navigation.Mode.None };
        input.selectionColor = new Color(0.72f, 0.20f, 0.24f, 0.45f);
        input.caretColor = Color.white;
        input.onValidateInput = validator;
        input.text = initialValue ?? "";
        if (onChanged != null) input.onValueChanged.AddListener(v => onChanged(v));

        fieldGo.AddComponent<NativeInputBehavior>().Initialize(row, input, ulImg, concealed);
        localInput = input;
        inputField = input;
        return row;
    }

    internal static MenuOptionHorizontal? CreateHorizontalOption(
        Transform parent,
        string objectName,
        string label,
        string[] options,
        int initialIndex,
        Vector2 anchoredPosition,
        Font? font,
        Action<int> onChanged,
        Action onCancel,
        out Text labelText,
        float width = 1220f,
        float height = 64f,
        bool indented = false)
    {
        labelText = null!;
        var ui = UIManager.instance;
        var template = FindHorizontalOptionTemplate(ui);
        if (template == null) return null;

        var clone = UnityEngine.Object.Instantiate(template.gameObject, parent, false);
        clone.name = objectName;
        StripLocalizers(clone);

        // Strip native MenuSetting so we never mutate Silksong's native GameSettings!
        foreach (var ms in clone.GetComponents<MenuSetting>())
            UnityEngine.Object.DestroyImmediate(ms);
        foreach (var extra in clone.GetComponents<MenuButtonListCondition>())
            UnityEngine.Object.DestroyImmediate(extra);

        var rect = (RectTransform)clone.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = new Vector2(width, height);

        var option = clone.GetComponent<MenuOptionHorizontal>();
        option.menuSetting = null;
        option.refreshListOnChange = null;
        HasApplyButtonField?.SetValue(option, false);
        option.applyButton = null;
        option.localizeText = false;
        option.sheetTitle = "";
        option.applySettingOn = MenuOptionHorizontal.ApplyOnType.Scroll;
        option.cancelAction = CancelAction.DoNothing;

        // Clean label and value columns (exact HC CoopMenuHelpPanel FitColumn ergonomics)
        var lblTf = clone.transform.Find("Menu Option Label") ?? clone.transform.Find("Label");
        if (lblTf != null)
        {
            labelText = lblTf.GetComponent<Text>();
            if (labelText != null)
            {
                labelText.text = label;
                labelText.supportRichText = false;
                labelText.alignment = TextAnchor.MiddleLeft;
                labelText.fontSize = indented ? 34 : 38;
                labelText.resizeTextForBestFit = true;
                labelText.resizeTextMinSize = 24;
                labelText.resizeTextMaxSize = indented ? 34 : 38;
                labelText.horizontalOverflow = HorizontalWrapMode.Wrap;
                labelText.verticalOverflow = VerticalWrapMode.Truncate;
                ApplyFont(labelText, font);
                var lr = labelText.rectTransform;
                lr.anchorMin = new Vector2(0f, 0f);
                lr.anchorMax = new Vector2(0.62f, 1f);
                lr.offsetMin = new Vector2(indented ? 52f : 0f, 0f);
                lr.offsetMax = Vector2.zero;
            }
        }

        if (option.optionText != null)
        {
            option.optionText.supportRichText = false;
            option.optionText.alignment = TextAnchor.MiddleRight;
            option.optionText.fontSize = 36;
            option.optionText.resizeTextForBestFit = true;
            option.optionText.resizeTextMinSize = 22;
            option.optionText.resizeTextMaxSize = 36;
            option.optionText.horizontalOverflow = HorizontalWrapMode.Wrap;
            option.optionText.verticalOverflow = VerticalWrapMode.Truncate;
            ApplyFont(option.optionText, font);
            var vr = option.optionText.rectTransform;
            vr.anchorMin = new Vector2(0.64f, 0f);
            vr.anchorMax = new Vector2(1f, 1f);
            vr.offsetMin = Vector2.zero;
            vr.offsetMax = Vector2.zero;
        }

        // Disable inline Description animator text (shown in dedicated bottom HelpPanel instead, HC style)
        var descTf = clone.transform.Find("Description");
        if (descTf != null)
        {
            var dt = descTf.GetComponent<Text>();
            if (dt != null)
            {
                dt.enabled = false;
                dt.raycastTarget = false;
            }
        }

        // Position CursorLeft/CursorRight cleanly at outer edges of the row
        if (option.leftCursor != null)
        {
            var cr = (RectTransform)option.leftCursor.transform;
            cr.SetParent(option.transform, false);
            cr.anchorMin = cr.anchorMax = cr.pivot = new Vector2(0f, 0.5f);
            cr.anchoredPosition = new Vector2(-62f, 0f);
        }
        if (option.rightCursor != null)
        {
            var cr = (RectTransform)option.rightCursor.transform;
            cr.SetParent(option.transform, false);
            cr.anchorMin = cr.anchorMax = cr.pivot = new Vector2(1f, 0.5f);
            cr.anchoredPosition = new Vector2(62f, 0f);
        }

        // Strip stale click/submit/cancel triggers, wire fresh Cancel trigger + pointer hover/click
        WireCancelAndHover(clone, option, onCancel);

        option.gameObject.AddComponent<NativePointerRow>();
        var hook = option.gameObject.AddComponent<NativeOptionHook>();
        hook.OnChanged = onChanged;

        option.SetOptionList(options.Length > 0 ? options : new[] { "" });
        option.SetOptionTo(Mathf.Clamp(initialIndex, 0, Math.Max(0, options.Length - 1)));
        return option;
    }

    internal static Text CreateText(
        Transform parent,
        string objectName,
        string value,
        Vector2 anchoredPosition,
        Vector2 size,
        Font? font,
        int fontSize = 32,
        TextAnchor alignment = TextAnchor.MiddleCenter,
        Color? color = null,
        int minBestFit = 22)
    {
        var go = new GameObject(objectName, typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
        go.transform.SetParent(parent, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = size;

        var text = go.GetComponent<Text>();
        ApplyFont(text, font);
        text.text = value;
        text.fontSize = fontSize;
        text.alignment = alignment;
        text.color = color ?? new Color(0.87f, 0.85f, 0.80f, 0.90f);
        text.supportRichText = false;
        text.raycastTarget = false;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        if (minBestFit > 0 && minBestFit < fontSize)
        {
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = minBestFit;
            text.resizeTextMaxSize = fontSize;
        }
        return text;
    }

    internal static Image CreateDivider(Transform parent, string name, Vector2 anchoredPosition, float width, float alpha = 0.28f)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(parent, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = new Vector2(width, 2f);
        var img = go.GetComponent<Image>();
        img.color = new Color(0.90f, 0.87f, 0.82f, alpha);
        img.raycastTarget = false;
        return img;
    }

    internal static NativeSettingsScroll CreateScrollViewport(
        RectTransform parent,
        float viewportWidth,
        float viewportHeight,
        Vector2 viewportCenterOffset,
        float contentHeight,
        out RectTransform scrollContent)
    {
        var viewportGo = new GameObject("ScrollViewport", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(RectMask2D), typeof(NativeSettingsScroll));
        viewportGo.transform.SetParent(parent, false);
        var vpRect = (RectTransform)viewportGo.transform;
        vpRect.anchorMin = vpRect.anchorMax = vpRect.pivot = new Vector2(0.5f, 0.5f);
        vpRect.anchoredPosition = viewportCenterOffset;
        vpRect.sizeDelta = new Vector2(viewportWidth, viewportHeight);
        // Transparent hit graphic so mouse wheel scrolls anywhere inside the viewport
        var vpImg = viewportGo.GetComponent<Image>();
        vpImg.color = new Color(0f, 0f, 0f, 0f);
        vpImg.raycastTarget = true;

        var contentGo = new GameObject("ScrollContent", typeof(RectTransform));
        contentGo.transform.SetParent(viewportGo.transform, false);
        scrollContent = (RectTransform)contentGo.transform;
        scrollContent.anchorMin = new Vector2(0.5f, 1f);
        scrollContent.anchorMax = new Vector2(0.5f, 1f);
        scrollContent.pivot = new Vector2(0.5f, 1f);
        scrollContent.anchoredPosition = Vector2.zero;
        scrollContent.sizeDelta = new Vector2(viewportWidth, Math.Max(viewportHeight, contentHeight));

        var scroll = viewportGo.GetComponent<NativeSettingsScroll>();
        scroll.viewport = vpRect;
        scroll.content = scrollContent;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 48f;
        scroll.inertia = false;
        scroll.onValueChanged.AddListener(_ => scroll.KeepFocusInView());

        // Clone Silksong's native Scrollbar from AchievementsMenuScreen if available
        var ui = UIManager.instance;
        var nativeBar = ui?.achievementsMenuScreen?.GetComponentInChildren<Scrollbar>(true);
        if (nativeBar != null)
        {
            var barClone = UnityEngine.Object.Instantiate(nativeBar.gameObject, parent, false);
            barClone.name = "NativeScrollbar";
            var barRect = (RectTransform)barClone.transform;
            barRect.anchorMin = barRect.anchorMax = barRect.pivot = new Vector2(0.5f, 0.5f);
            barRect.anchoredPosition = new Vector2(viewportCenterOffset.x + viewportWidth * 0.5f + 30f, viewportCenterOffset.y);
            barRect.sizeDelta = new Vector2(38f, viewportHeight);
            var bgTf = barClone.transform.Find("Background") as RectTransform;
            if (bgTf != null)
            {
                bgTf.anchorMin = new Vector2(0.5f, 0f);
                bgTf.anchorMax = new Vector2(0.5f, 1f);
                bgTf.anchoredPosition = Vector2.zero;
                bgTf.sizeDelta = new Vector2(4f, 0f);
            }
            var sb = barClone.GetComponent<Scrollbar>();
            if (sb != null)
            {
                sb.navigation = new Navigation { mode = Navigation.Mode.None };
                sb.onValueChanged = new Scrollbar.ScrollEvent();
                sb.SetValueWithoutNotify(1f);
                // The track is decorative. Only the thumb accepts clicks and drags.
                foreach (var graphic in barClone.GetComponentsInChildren<Graphic>(true))
                    graphic.raycastTarget = sb.handleRect != null && graphic.transform.IsChildOf(sb.handleRect);
                if (sb.handleRect != null && sb.handleRect.GetComponent<Graphic>() == null)
                {
                    var hitArea = sb.handleRect.gameObject.AddComponent<Image>();
                    hitArea.color = Color.clear;
                }
                scroll.verticalScrollbar = sb;
                scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            }
        }

        return scroll;
    }

    internal static void RelinkVerticalNavigation(MenuScreen screen, IEnumerable<Selectable> rows, Selectable? defaultFocus = null, bool wrap = true)
    {
        var active = rows.Where(s => s != null && s.gameObject.activeSelf && s.interactable).ToArray();
        if (active.Length == 0) return;

        for (int i = 0; i < active.Length; i++)
        {
            active[i].navigation = new Navigation
            {
                mode = Navigation.Mode.Explicit,
                selectOnUp = i > 0 ? active[i - 1] : wrap ? active[active.Length - 1] : null,
                selectOnDown = i + 1 < active.Length ? active[i + 1] : wrap ? active[0] : null
            };
        }

        screen.defaultHighlight = defaultFocus != null && active.Contains(defaultFocus) ? defaultFocus : active[0];
    }

    internal static void SetButtonLabel(MenuButton? button, string label, Font? font = null)
    {
        if (button == null) return;
        var text = button.GetComponentInChildren<Text>(true);
        if (text == null) return;
        text.supportRichText = false;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        if (text.text != label) text.text = label;
        if (font != null) ApplyFont(text, font);
    }

    internal static void ConfigureClonedMenuButton(
        MenuButton btn,
        string label,
        Font? font,
        Action onSubmit,
        Action? onCancel,
        bool keepSelectedOnSubmit,
        bool useCustomCancel = true)
    {
        StripLocalizers(btn.gameObject);
        // Some native templates only expose the label as a raycast target.
        var hitArea = btn.GetComponent<Graphic>();
        if (hitArea == null)
        {
            var image = btn.gameObject.AddComponent<Image>();
            image.color = Color.clear;
            hitArea = image;
        }
        hitArea.raycastTarget = true;
        btn.buttonType = keepSelectedOnSubmit ? MenuButton.MenuButtonType.Activate : MenuButton.MenuButtonType.Proceed;
        // Replace UnityEvent to wipe Inspector persistent listeners cloned from native buttons!
        btn.OnSubmitPressed = new UnityEvent();
        btn.OnSubmitPressed.AddListener(() => onSubmit());
        if (useCustomCancel)
            btn.cancelAction = CancelAction.DoNothing;

        WireCancelAndHover(btn.gameObject, btn, onCancel);

        var text = btn.GetComponentInChildren<Text>(true);
        if (text != null)
        {
            text.raycastTarget = true;
            text.supportRichText = false;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.text = label;
            ApplyFont(text, font);
        }
    }

    internal static void WireCancelAndHover(GameObject target, Selectable selectable, Action? onCancel)
    {
        var trigger = target.GetComponent<EventTrigger>() ?? target.AddComponent<EventTrigger>();
        trigger.triggers ??= new List<EventTrigger.Entry>();
        // Remove cloned native submit/click/cancel triggers while keeping PointerEnter intact.
        trigger.triggers.RemoveAll(e =>
            e.eventID == EventTriggerType.Submit ||
            e.eventID == EventTriggerType.PointerClick ||
            e.eventID == EventTriggerType.Cancel);

        if (onCancel != null)
        {
            var cancelEntry = new EventTrigger.Entry { eventID = EventTriggerType.Cancel };
            cancelEntry.callback.AddListener(ev =>
            {
                ev?.Use();
                onCancel();
            });
            trigger.triggers.Add(cancelEntry);
        }

        if (selectable is MenuSelectable ms)
        {
            AccessTools.Field(typeof(MenuSelectable), "eventTrigger")?.SetValue(ms, trigger);
            MenuSelectableCacheCancelMethod?.Invoke(ms, Array.Empty<object>());
        }

        var hover = target.GetComponent<NativeHoverSelect>() ?? target.AddComponent<NativeHoverSelect>();
        hover.Selectable = selectable;
    }

    internal static void StripLocalizers(GameObject root)
    {
        foreach (var loc in root.GetComponentsInChildren<AutoLocalizeTextUI>(true))
            UnityEngine.Object.DestroyImmediate(loc);
    }

    internal static void ApplyFont(Text? text, Font? font)
    {
        if (text == null || font == null) return;
        if (text.font != font) text.font = font;
    }

    internal static MenuButton? FindMenuButtonTemplate(UIManager? ui)
    {
        if (ui == null) return null;
        var optContent = ui.optionsMenuScreen?.transform.Find("Content");
        var btn = optContent?.GetComponentInChildren<MenuButton>(true);
        if (btn != null) return btn;
        if (ui.optionsMenuScreen?.backButton != null) return ui.optionsMenuScreen.backButton;
        return ui.mainMenuButtons?.optionsButton;
    }

    internal static MenuOptionHorizontal? FindHorizontalOptionTemplate(UIManager? ui)
    {
        if (ui == null) return null;
        // Language/video subclasses override UpdateText and interpret optionList as native settings.
        // Only clone the base control so SilkConnect values and callbacks stay independent.
        var opt = ui.gameOptionsMenuScreen?.GetComponentsInChildren<MenuOptionHorizontal>(true)
            .FirstOrDefault(o => o.GetType() == typeof(MenuOptionHorizontal));
        if (opt != null) return opt;
        return ui.videoMenuScreen?.GetComponentsInChildren<MenuOptionHorizontal>(true)
            .FirstOrDefault(o => o.GetType() == typeof(MenuOptionHorizontal));
    }

    public void Dispose()
    {
        CloseAllSilently();
        harmony?.UnpatchSelf();
        harmony = null;
        if (ReferenceEquals(instance, this)) instance = null;
    }
}

internal sealed class NativeOptionHook : MonoBehaviour
{
    internal Action<int>? OnChanged;
    internal void HandleChanged(int index) => OnChanged?.Invoke(index);
}

internal sealed class NativePointerRow : MonoBehaviour
{
    internal bool HandlePointerClick(MenuOptionHorizontal option, PointerEventData pointer)
    {
        if (!option.interactable) return true;
        var rect = (RectTransform)option.transform;
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, pointer.position, pointer.pressEventCamera, out var localPoint))
        {
            option.OnMove(new AxisEventData(EventSystem.current)
            {
                moveDir = localPoint.x < rect.rect.center.x ? MoveDirection.Left : MoveDirection.Right
            });
        }
        return true;
    }
}

internal sealed class NativeHoverSelect : MonoBehaviour, IPointerEnterHandler
{
    internal Selectable? Selectable;

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (Selectable == null || !Selectable.IsActive() || !Selectable.IsInteractable()) return;
        if (NativeMenuHost.IsTypingInInputField) return;
        if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject != gameObject)
        {
            EventSystem.current.SetSelectedGameObject(gameObject);
        }
    }
}

internal sealed class NativeInputBehavior : MonoBehaviour, ISelectHandler, ICancelHandler
{
    private MenuButton? ownerRow;
    private InputField? input;
    private Image? underline;
    private bool concealed;

    internal void Initialize(MenuButton owner, InputField field, Image? underlineGraphic, bool hideWhenBlurred)
    {
        ownerRow = owner;
        input = field;
        underline = underlineGraphic;
        concealed = hideWhenBlurred;

        if (concealed)
        {
            input.inputType = InputField.InputType.Password;
            input.ForceLabelUpdate();
        }

        input.onEndEdit.AddListener(_ =>
        {
            if (concealed && input != null)
            {
                input.inputType = InputField.InputType.Password;
                input.ForceLabelUpdate();
            }
            if (underline != null)
                underline.color = new Color(0.92f, 0.89f, 0.84f, 0.34f);
            if (ownerRow != null && ownerRow.gameObject.activeInHierarchy &&
                EventSystem.current != null && EventSystem.current.currentSelectedGameObject == gameObject)
            {
                ownerRow.Select();
            }
        });
    }

    public void OnSelect(BaseEventData eventData)
    {
        if (concealed && input != null)
        {
            input.inputType = InputField.InputType.Standard;
            input.ForceLabelUpdate();
        }
        if (underline != null)
            underline.color = new Color(1f, 0.96f, 0.88f, 0.85f);
    }

    public void OnCancel(BaseEventData eventData)
    {
        input?.DeactivateInputField();
        if (ownerRow != null && ownerRow.gameObject.activeInHierarchy)
            ownerRow.Select();
        eventData?.Use();
    }
}

// The list accepts mouse wheel input, but only the native scrollbar thumb can be dragged.
internal sealed class NativeSettingsScroll : ScrollRect
{
    private readonly List<NativeSettingsScrollRow> rows = new();

    internal void AddRow(Selectable row)
    {
        var handler = row.gameObject.AddComponent<NativeSettingsScrollRow>();
        handler.Scroll = this;
        handler.Control = row;
        rows.Add(handler);
    }

    public override void OnInitializePotentialDrag(PointerEventData eventData) { }
    public override void OnBeginDrag(PointerEventData eventData) { }
    public override void OnDrag(PointerEventData eventData) { }
    public override void OnEndDrag(PointerEventData eventData) { }

    internal void Reveal(RectTransform row)
    {
        var bounds = GetRowBounds(row);
        var clip = viewport.rect;
        float delta = bounds.y > clip.yMax ? clip.yMax - bounds.y :
            bounds.x < clip.yMin ? clip.yMin - bounds.x : 0f;
        if (Mathf.Abs(delta) < .5f) return;
        var pos = content.anchoredPosition;
        pos.y = Mathf.Clamp(pos.y + delta, 0f, Mathf.Max(0f, content.rect.height - clip.height));
        SetContentAnchoredPosition(pos);
    }

    internal void KeepFocusInView()
    {
        if (viewport == null || content == null) return;
        var selected = EventSystem.current?.currentSelectedGameObject;
        var activeRow = selected != null ? selected.GetComponentInParent<NativeSettingsScrollRow>() : null;
        if (activeRow == null || activeRow.Scroll != this || NativeMenuHost.IsTypingInInputField) return;
        var clip = viewport.rect;
        var bounds = GetRowBounds((RectTransform)activeRow.transform);
        if (IsVisible(bounds, clip)) return;

        // Mouse scrolling never follows selection. If it leaves the old row offscreen,
        // rebase focus in the current viewport so the next arrow starts there.
        bool movedDown = bounds.y > clip.yMax;
        var next = movedDown ? rows.FirstOrDefault(Fits) : rows.LastOrDefault(Fits);
        if (next != null) UIManager.HighlightSelectableNoSound(next.Control);

        bool Fits(NativeSettingsScrollRow row) => row.Control.IsActive() && row.Control.IsInteractable() &&
            IsVisible(GetRowBounds((RectTransform)row.transform), clip);
    }

    private Vector2 GetRowBounds(RectTransform row) => new(
        viewport.InverseTransformPoint(row.TransformPoint(new Vector3(0, row.rect.yMin))).y,
        viewport.InverseTransformPoint(row.TransformPoint(new Vector3(0, row.rect.yMax))).y);

    private static bool IsVisible(Vector2 bounds, Rect clip) => bounds.x >= clip.yMin - 1f && bounds.y <= clip.yMax + 1f;
}

internal sealed class NativeSettingsScrollRow : MonoBehaviour, ISelectHandler, IScrollHandler
{
    internal NativeSettingsScroll Scroll = null!;
    internal Selectable Control = null!;

    // Cloned EventTriggers receive scroll events before the viewport can.
    public void OnScroll(PointerEventData eventData) => Scroll.OnScroll(eventData);

    public void OnSelect(BaseEventData eventData)
    {
        // Selectable passes its AxisEventData through navigation. Hover, clicks and
        // programmatic highlighting use other event data and must not move the list.
        if (eventData is AxisEventData { moveDir: MoveDirection.Up or MoveDirection.Down })
            Scroll.Reveal((RectTransform)transform);
    }
}
#endif
