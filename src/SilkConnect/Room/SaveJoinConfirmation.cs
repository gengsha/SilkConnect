#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using System.Linq;
using SilkConnect.Ux;
using TeamCherry.Localization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SilkConnect.Room;

internal sealed class SaveJoinConfirmation
{
    private static readonly FieldInfo IsFadingMenu = AccessTools.Field(typeof(UIManager), "isFadingMenu");
    private static readonly FieldInfo? SlotSaveStatsField = AccessTools.Field(typeof(SaveSlotButton), "saveStats");
    private static readonly FieldInfo? SaveStatsGameDataField = AccessTools.Field(typeof(SaveStats), "saveGameData");
    private readonly RoomClient room;
    private readonly Action<string> log;
    private readonly MethodInfo backToMultiplayer;
    private readonly FieldInfo selectionActive;
    private object? selector;
    private UIManager? ui;
    private GameObject? dialog;
    private GameObject? previousSelection;
    private MenuButton? cancel;
    private MenuButton? confirm;
    private Action? activeCancelCallback;
    private string? activeSummary;
    private bool resuming;
    private bool waitingForProfiles;
    private Action? probeStaleConfirm;
    private int generation;
    private readonly List<(CanvasGroup Group, float Alpha, bool Interactable, bool BlocksRaycasts)> disabled = new();

    internal SaveJoinConfirmation(RoomClient room, Type ssmpUI, Action<string> log)
    {
        this.room = room;
        this.log = log;
        backToMultiplayer = AccessTools.Method(ssmpUI, "OnSaveMenuBackPressed");
        selectionActive = AccessTools.Field(ssmpUI, "_isSlotSelectionActive");
        var harmony = new Harmony("org.silkconnect.save-join");
        harmony.Patch(AccessTools.Method(ssmpUI, "OpenSaveSlotSelection"), postfix: Hook(nameof(Opened)));
        harmony.Patch(backToMultiplayer, prefix: Hook(nameof(LeavingSelection)));
        harmony.Patch(AccessTools.Method(typeof(UIManager), nameof(UIManager.UIGoBack)), prefix: Hook(nameof(NativeBack)));
        harmony.Patch(AccessTools.Method(typeof(UIManager), nameof(UIManager.UIContinueGame), new[] { typeof(int) }),
            prefix: Hook(nameof(ContinueSlot)));
        harmony.Patch(AccessTools.Method(typeof(UIManager), nameof(UIManager.UIContinueGame), new[] { typeof(int), typeof(SaveGameData) }),
            prefix: Hook(nameof(ContinueLoadedSlot)));
        harmony.Patch(AccessTools.Method(typeof(UIManager), nameof(UIManager.StartNewGame), new[] { typeof(bool), typeof(bool) }),
            prefix: Hook(nameof(StartSlot)));
    }

    private static HarmonyMethod Hook(string name) => new(typeof(SaveJoinConfirmation), name);
    private static SaveJoinConfirmation? Current => RoomPlugin.Client?.JoinConfirmation;

    private static void Opened(object __instance) => Current?.Arm(__instance);
    private static void LeavingSelection(object __instance)
    {
        if (Current is { } confirmation && ReferenceEquals(confirmation.selector, __instance)) confirmation.Clear();
    }

    private static bool NativeBack(UIManager __instance, ref bool __result)
    {
        if (Current is not { } confirmation || confirmation.ui != __instance || confirmation.selector == null ||
            __instance.menuState != MainMenuState.SAVE_PROFILES || confirmation.waitingForProfiles) return true;
        if (confirmation.activeCancelCallback != null) confirmation.activeCancelCallback();
        else confirmation.backToMultiplayer.Invoke(confirmation.selector, Array.Empty<object>());
        __result = true;
        return false;
    }

    private static bool ContinueSlot(UIManager __instance, int __0) =>
        Current?.Intercept(__instance, false, BuildExistingSummary(__instance, __0, null), () => __instance.UIContinueGame(__0)) ?? true;

    private static bool ContinueLoadedSlot(UIManager __instance, int __0, SaveGameData __1) =>
        Current?.Intercept(__instance, false, BuildExistingSummary(__instance, __0, __1), () => __instance.UIContinueGame(__0, __1)) ?? true;

    private static bool StartSlot(UIManager __instance, bool __0, bool __1) =>
        Current?.Intercept(__instance, true, BuildNewGameSummary(__0), () => __instance.StartNewGame(__0, __1)) ?? true;

    private void Arm(object instance)
    {
        // SSMP hosts select before starting their own server. This hook is for connected guests.
        if (room.Api?.NetClient.IsConnected != true || selectionActive.GetValue(instance) is not true) return;
        Clear();
        selector = instance;
        ui = UIManager.instance;
        waitingForProfiles = true;
        log("[save-join] selection armed");
    }

    internal void Disconnected()
    {
        var previous = selector;
        var manager = ui;
        Clear();
        if (previous != null && manager != null && GameManager.instance?.GameState == GameState.MAIN_MENU)
        {
            // SSMP calls DisconnectEvent after it clears the active selection flag.
            if (manager.menuState == MainMenuState.PLAY_MODE_MENU)
                manager.StartCoroutine(ReturnFromMode(manager, previous));
            else
                backToMultiplayer.Invoke(previous, Array.Empty<object>());
            log("[save-join] selection invalidated on disconnect");
        }
    }

    private System.Collections.IEnumerator ReturnFromMode(UIManager manager, object previous)
    {
        int ticket = generation;
        yield return manager.GoToProfileMenu();
        if (ticket == generation && !room.IsConnected && manager.menuState == MainMenuState.SAVE_PROFILES)
            backToMultiplayer.Invoke(previous, Array.Empty<object>());
    }

    internal void Tick()
    {
        if (selector == null) return;
        if (ui == null || GameManager.instance?.GameState != GameState.MAIN_MENU)
        {
            Clear();
            return;
        }
        // The native slot's deferred deselect can clear the EventSystem after OnSubmit.
        // Keep keyboard/controller navigation within the modal while it is open.
        if (cancel != null && confirm != null && EventSystem.current is { } events &&
            events.currentSelectedGameObject != cancel.gameObject && events.currentSelectedGameObject != confirm.gameObject)
            events.SetSelectedGameObject(cancel.gameObject);
        if (waitingForProfiles && ui.menuState == MainMenuState.SAVE_PROFILES && !UIManager.IsSaveProfileMenu &&
            ui.saveProfileScreen != null && ui.saveProfileScreen.gameObject.activeInHierarchy && ui.saveProfileScreen.interactable)
        {
            waitingForProfiles = false;
            // SSMP hides the outgoing native menu first. HideCurrentMenu leaves its fade flag
            // set on the MAIN_MENU branch. GoToProfileMenu has finished and restarted UI input.
            IsFadingMenu.SetValue(ui, false);
        }
    }

    private bool Intercept(UIManager manager, bool newGame, SaveJoinSummarySnapshot summarySnapshot, Action native)
    {
        if (resuming || selector == null || manager != ui) return true;
        if (!room.IsConnected || selectionActive.GetValue(selector) is not true) return false;
        if (dialog != null) return false;

        var eventSystem = EventSystem.current;
        previousSelection = eventSystem?.currentSelectedGameObject;
        Disable(manager.saveProfileScreen);
        Disable(manager.saveProfileTitle);
        Disable(manager.saveProfileControls);
        Disable(manager.playModeMenuScreen?.ScreenCanvasGroup);

        string lang = ResolveDialogLanguage();
        string titleText = lang switch
        {
            "ZH" => "确认加入联机",
            "JA" => "マルチプレイ参加の確認",
            _ => "Confirm joining multiplayer"
        };
        string summaryText = SaveJoinSummaryRules.FormatSummary(summarySnapshot, lang);
        activeSummary = summaryText;
        string warning1 = lang switch
        {
            "ZH" => "共享进度可能永久改变存档。",
            "JA" => "進行状況の共有によりセーブが恒久的に変更される場合があります。",
            _ => "Shared progress may permanently change your save."
        };
        string warning2 = lang switch
        {
            "ZH" => "请确保你选择的存档不会覆盖房间原有进度。",
            "JA" => "選択したセーブがルームの既存進行を上書きしないか確認してください。",
            _ => "Make sure the save you select will not overwrite existing room progress."
        };
        string cancelText = lang switch { "ZH" => "取消", "JA" => "キャンセル", _ => "Cancel" };
        string confirmText = lang switch { "ZH" => "确认加入", "JA" => "参加する", _ => "Confirm join" };

        int ticket = ++generation;
        Action onCancel = () => Resolve(ticket, false, newGame, native);
        Action onConfirm = () => Resolve(ticket, true, newGame, native);
        activeCancelCallback = onCancel;

        BuildNativePromptDialog(manager, titleText, summaryText, warning1, warning2, cancelText, confirmText, onCancel, onConfirm);

        if (TestRuntime.IsRoomTest)
            probeStaleConfirm = onConfirm;
        log($"[save-join] warning newGame={newGame} default=cancel summary=\"{summaryText}\"");
        return false;
    }

    private void BuildNativePromptDialog(
        UIManager manager,
        string titleText,
        string summaryText,
        string warning1,
        string warning2,
        string cancelText,
        string confirmText,
        Action onCancel,
        Action onConfirm)
    {
        var font = UxPlugin.Instance?.ResolveUiFont(isTitle: false) ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        var titleFont = UxPlugin.Instance?.ResolveUiFont(isTitle: true) ?? font;

        // Clone Silksong's native QuitGamePrompt directly on UICanvas (authentic TopFleur, BottomFleur, Title, MenuButtons)
        var templatePrompt = manager.quitGamePrompt != null ? manager.quitGamePrompt.gameObject : null;
        if (templatePrompt != null && manager.UICanvas != null)
        {
            var clone = UnityEngine.Object.Instantiate(templatePrompt, manager.UICanvas.transform, false);
            clone.name = "SilkConnect Save Join Prompt";
            dialog = clone;

            foreach (var mbl in clone.GetComponentsInChildren<MenuButtonList>(true))
                UnityEngine.Object.DestroyImmediate(mbl);

            var rootRect = (RectTransform)clone.transform;
            rootRect.anchorMin = rootRect.anchorMax = rootRect.pivot = new Vector2(0.5f, 0.5f);
            rootRect.anchoredPosition = Vector2.zero;
            rootRect.sizeDelta = new Vector2(1500f, 820f);

            var cg = clone.GetComponent<CanvasGroup>() ?? clone.AddComponent<CanvasGroup>();
            cg.alpha = 1f;
            cg.interactable = true;
            cg.blocksRaycasts = true;

            var titleTf = clone.transform.Find("Title");
            if (titleTf != null)
            {
                NativeMenuHost.StripLocalizers(titleTf.gameObject);
                var tr = (RectTransform)titleTf;
                tr.anchorMin = tr.anchorMax = tr.pivot = new Vector2(0.5f, 0.5f);
                tr.anchoredPosition = new Vector2(0f, 300f);
                tr.sizeDelta = new Vector2(1440f, 96f);
                var tLabel = titleTf.GetComponent<Text>() ?? titleTf.GetComponentInChildren<Text>(true);
                if (tLabel != null)
                {
                    tLabel.text = titleText;
                    tLabel.fontSize = 54;
                    tLabel.supportRichText = false;
                    tLabel.verticalOverflow = VerticalWrapMode.Overflow;
                    NativeMenuHost.ApplyFont(tLabel, titleFont);
                }
            }

            var topFleurTf = clone.transform.Find("TopFleur");
            if (topFleurTf != null)
            {
                var fr = (RectTransform)topFleurTf;
                fr.anchorMin = fr.anchorMax = fr.pivot = new Vector2(0.5f, 0.5f);
                fr.anchoredPosition = new Vector2(0f, 212f);
            }

            var bottomFleurTf = clone.transform.Find("BottomFleur");
            if (bottomFleurTf != null)
            {
                var br = (RectTransform)bottomFleurTf;
                br.anchorMin = br.anchorMax = br.pivot = new Vector2(0.5f, 0.5f);
                br.anchoredPosition = new Vector2(0f, -310f);
            }

            // Summary and warning copy centered cleanly below TopFleur
            NativeMenuHost.CreateText(clone.transform, "SummaryText", summaryText,
                new Vector2(0f, 120f), new Vector2(1380f, 56f), font, 34, TextAnchor.MiddleCenter,
                new Color(0.84f, 0.93f, 1f, 0.96f), minBestFit: 22);
            NativeMenuHost.CreateText(clone.transform, "Warning1Text", warning1,
                new Vector2(0f, 52f), new Vector2(1380f, 56f), font, 36, TextAnchor.MiddleCenter,
                Color.white, minBestFit: 24);
            NativeMenuHost.CreateText(clone.transform, "Warning2Text", warning2,
                new Vector2(0f, -12f), new Vector2(1380f, 56f), font, 32, TextAnchor.MiddleCenter,
                new Color(0.90f, 0.88f, 0.84f, 0.92f), minBestFit: 22);

            var controlsTf = clone.transform.Find("Controls");
            if (controlsTf != null)
            {
                var cr = (RectTransform)controlsTf;
                cr.anchorMin = cr.anchorMax = cr.pivot = new Vector2(0.5f, 0.5f);
                cr.anchoredPosition = new Vector2(0f, -165f);
                cr.sizeDelta = new Vector2(1200f, 190f);

                var yesTf = controlsTf.Find("YesButton");
                var noTf = controlsTf.Find("NoButton");
                cancel = noTf?.GetComponent<MenuButton>();
                confirm = yesTf?.GetComponent<MenuButton>();
            }

            if (cancel != null && confirm != null)
            {
                var cancelRect = (RectTransform)cancel.transform;
                cancelRect.anchorMin = cancelRect.anchorMax = cancelRect.pivot = new Vector2(0.5f, 0.5f);
                cancelRect.anchoredPosition = new Vector2(0f, 44f);
                cancelRect.sizeDelta = new Vector2(540f, 76f);
                cancel.gameObject.name = "CancelJoinButton";
                NativeMenuHost.ConfigureClonedMenuButton(cancel, cancelText, font, onCancel, onCancel, keepSelectedOnSubmit: false);

                var confirmRect = (RectTransform)confirm.transform;
                confirmRect.anchorMin = confirmRect.anchorMax = confirmRect.pivot = new Vector2(0.5f, 0.5f);
                confirmRect.anchoredPosition = new Vector2(0f, -44f);
                confirmRect.sizeDelta = new Vector2(540f, 76f);
                confirm.gameObject.name = "ConfirmJoinButton";
                NativeMenuHost.ConfigureClonedMenuButton(confirm, confirmText, font, onConfirm, onCancel, keepSelectedOnSubmit: false);

                var upDownCancel = new Navigation
                {
                    mode = Navigation.Mode.Explicit,
                    selectOnUp = confirm,
                    selectOnDown = confirm,
                    selectOnLeft = confirm,
                    selectOnRight = confirm
                };
                var upDownConfirm = new Navigation
                {
                    mode = Navigation.Mode.Explicit,
                    selectOnUp = cancel,
                    selectOnDown = cancel,
                    selectOnLeft = cancel,
                    selectOnRight = cancel
                };
                cancel.navigation = upDownCancel;
                confirm.navigation = upDownConfirm;

                var promptScreen = clone.GetComponent<MenuScreen>();
                if (promptScreen != null)
                {
                    promptScreen.defaultHighlight = cancel;
                    promptScreen.backButton = cancel;
                }

                clone.SetActive(true);
                if (promptScreen?.topFleur != null)
                {
                    promptScreen.topFleur.ResetTrigger("hide");
                    promptScreen.topFleur.SetTrigger("show");
                }
                if (promptScreen?.bottomFleur != null)
                {
                    promptScreen.bottomFleur.ResetTrigger("hide");
                    promptScreen.bottomFleur.SetTrigger("show");
                }
                EventSystem.current?.SetSelectedGameObject(cancel.gameObject);
                return;
            }

            // If button structure unexpectedly differed, clean up clone and fall back cleanly.
            UnityEngine.Object.Destroy(clone);
            dialog = null;
            cancel = confirm = null;
        }

        // Defensive fallback if quitGamePrompt is unavailable
        var fallbackScreen = NativeMenuHost.CreateScreenShell(
            "SilkConnect Save Join Prompt",
            titleText,
            titleFont,
            onCancel,
            out _,
            out var content,
            out _,
            out var backBtn);
        if (fallbackScreen != null)
        {
            dialog = fallbackScreen.gameObject;
            NativeMenuHost.CreateText(content, "SummaryText", summaryText, new Vector2(0f, 160f), new Vector2(1300f, 56f), font, 34, TextAnchor.MiddleCenter, new Color(0.84f, 0.93f, 1f, 0.96f));
            NativeMenuHost.CreateText(content, "Warning1Text", warning1, new Vector2(0f, 92f), new Vector2(1300f, 56f), font, 36, TextAnchor.MiddleCenter, Color.white);
            NativeMenuHost.CreateText(content, "Warning2Text", warning2, new Vector2(0f, 28f), new Vector2(1300f, 56f), font, 32, TextAnchor.MiddleCenter, new Color(0.90f, 0.88f, 0.84f, 0.92f));
            cancel = backBtn;
            NativeMenuHost.SetButtonLabel(cancel, cancelText, font);
            confirm = NativeMenuHost.CreateMenuButton(content, "ConfirmJoinButton", confirmText, new Vector2(0f, -80f), font, onConfirm, onCancel, false, 540f, 76f, 40);
            if (cancel != null && confirm != null)
            {
                NativeMenuHost.RelinkVerticalNavigation(fallbackScreen, new Selectable[] { cancel, confirm }, defaultFocus: cancel);
            }
            var cg = fallbackScreen.ScreenCanvasGroup;
            if (cg != null) { cg.alpha = 1f; cg.interactable = true; cg.blocksRaycasts = true; }
            dialog.SetActive(true);
            if (cancel != null) EventSystem.current?.SetSelectedGameObject(cancel.gameObject);
        }
    }

    private static string ResolveDialogLanguage()
    {
        if (UxPlugin.Instance?.ActiveLanguageCode is { Length: > 0 } uxLang) return uxLang;
        try
        {
            return UxLocalization.ResolveLanguage(LanguagePreference.Auto, Language.CurrentLanguage().ToString());
        }
        catch
        {
            return Application.systemLanguage switch
            {
                SystemLanguage.Chinese or SystemLanguage.ChineseSimplified or SystemLanguage.ChineseTraditional => "ZH",
                SystemLanguage.Japanese => "JA",
                _ => "EN"
            };
        }
    }

    private static SaveJoinSummarySnapshot BuildNewGameSummary(bool permadeath)
    {
        int slot = GameManager.instance != null ? GameManager.instance.profileID : 0;
        return new SaveJoinSummarySnapshot(
            slot: slot,
            isNewGame: true,
            isSteelSoul: permadeath,
            actNumber: 1,
            keyAbilityCount: 0,
            keyAbilityTotal: SaveJoinSummaryRules.TotalKeyAbilities,
            maxHealth: 0,
            playTimeSeconds: 0f,
            hasCompletionPercent: false,
            completionPercent: 0f,
            hasFullPlayerData: true);
    }

    private static SaveJoinSummarySnapshot BuildExistingSummary(UIManager manager, int slot, SaveGameData? saveData)
    {
        SaveStats? stats = null;
        try
        {
            var slotButton = new[] { manager.slotOne, manager.slotTwo, manager.slotThree, manager.slotFour }
                .FirstOrDefault(button => button != null && button.SaveSlotIndex == slot);
            if (slotButton != null && SlotSaveStatsField != null)
                stats = SlotSaveStatsField.GetValue(slotButton) as SaveStats;
            if (saveData == null && stats != null && SaveStatsGameDataField != null)
                saveData = SaveStatsGameDataField.GetValue(stats) as SaveGameData;
        }
        catch
        {
            // Fall back cleanly to whichever fields are already available.
        }

        var player = saveData?.playerData;
        if (player != null)
        {
            int act = SaveJoinSummaryRules.ResolveAct(
                blackThreadWorld: player.blackThreadWorld,
                act3WokeUp: player.act3_wokeUp,
                act3EnclaveWakeCompleted: player.act3_enclaveWakeSceneCompleted,
                citadelWoken: player.citadelWoken,
                visitedEnclave: player.visitedEnclave,
                defeatedLastJudge: player.defeatedLastJudge,
                seenLastJudgeGateOpen: player.SeenLastJudgeGateOpen,
                defeatedCogworkDancers: player.defeatedCogworkDancers,
                hasHarpoonDash: player.hasHarpoonDash,
                hasDoubleJump: player.hasDoubleJump,
                hasMelodyArchitect: player.HasMelodyArchitect,
                hasMelodyConductor: player.HasMelodyConductor,
                hasMelodyLibrarian: player.HasMelodyLibrarian);
            int abilities = SaveJoinSummaryRules.CountKeyAbilities(
                hasDash: player.hasDash,
                hasWalljump: player.hasWalljump,
                hasBrolly: player.hasBrolly,
                hasNeedolin: player.hasNeedolin,
                hasHarpoonDash: player.hasHarpoonDash,
                hasDoubleJump: player.hasDoubleJump,
                hasChargeSlash: player.hasChargeSlash,
                hasSuperJump: player.hasSuperJump);
            bool steelSoul = player.permadeathMode != PermadeathModes.Off;
            bool hasCompletion = stats?.UnlockedCompletionRate == true;
            float completion = stats != null ? stats.CompletionPercentage : 0f;
            return new SaveJoinSummarySnapshot(
                slot: slot,
                isNewGame: false,
                isSteelSoul: steelSoul,
                actNumber: act,
                keyAbilityCount: abilities,
                keyAbilityTotal: SaveJoinSummaryRules.TotalKeyAbilities,
                maxHealth: player.maxHealthBase,
                playTimeSeconds: player.playTime,
                hasCompletionPercent: hasCompletion,
                completionPercent: completion,
                hasFullPlayerData: true);
        }

        if (stats != null && !stats.IsBlank)
        {
            return new SaveJoinSummarySnapshot(
                slot: slot,
                isNewGame: false,
                isSteelSoul: stats.PermadeathMode != PermadeathModes.Off,
                actNumber: stats.IsAct3 ? 3 : 0,
                keyAbilityCount: 0,
                keyAbilityTotal: SaveJoinSummaryRules.TotalKeyAbilities,
                maxHealth: stats.MaxHealth,
                playTimeSeconds: stats.PlayTime,
                hasCompletionPercent: stats.UnlockedCompletionRate,
                completionPercent: stats.CompletionPercentage,
                hasFullPlayerData: false);
        }

        return new SaveJoinSummarySnapshot(
            slot: slot,
            isNewGame: false,
            isSteelSoul: false,
            actNumber: 0,
            keyAbilityCount: 0,
            keyAbilityTotal: SaveJoinSummaryRules.TotalKeyAbilities,
            maxHealth: 0,
            playTimeSeconds: 0f,
            hasCompletionPercent: false,
            completionPercent: 0f,
            hasFullPlayerData: false);
    }

    private void Resolve(int ticket, bool accepted, bool newGame, Action native)
    {
        if (ticket != generation || dialog == null || selector == null || ui == null ||
            !room.IsConnected || selectionActive.GetValue(selector) is not true) return;
        var manager = ui;
        var restoreFocus = previousSelection;
        CloseDialog();
        if (!accepted)
        {
            if (newGame && manager.menuState == MainMenuState.PLAY_MODE_MENU)
            {
                waitingForProfiles = true;
                manager.UIGoBackToSaveProfiles();
            }
            else if (restoreFocus != null) EventSystem.current?.SetSelectedGameObject(restoreFocus);
            log("[save-join] cancelled");
            return;
        }
        Clear();
        resuming = true;
        try
        {
            log($"[save-join] confirmed newGame={newGame}");
            native();
        }
        finally { resuming = false; }
    }

    internal JObject Probe(string action, int slot)
    {
        var manager = UIManager.instance;
        if (manager == null) throw new InvalidOperationException("Native title UI is unavailable.");
        var events = EventSystem.current;
        var selected = events?.currentSelectedGameObject;
        switch (action)
        {
            case "join-slot" when selector != null && slot is >= 1 and <= 4 &&
                manager.menuState == MainMenuState.SAVE_PROFILES && !manager.IsFadingMenu:
                var button = new[] { manager.slotOne, manager.slotTwo, manager.slotThree, manager.slotFour }
                    .Single(b => b.SaveSlotIndex == slot);
                events?.SetSelectedGameObject(button.gameObject);
                button.OnSubmit(new BaseEventData(events));
                break;
            case "join-calibrated-display" when selector == null && dialog == null:
                var settings = GameManager.instance.gameSettings;
                settings.overscanAdjusted = 1;
                settings.brightnessAdjusted = 1;
                break;
            case "join-mode-enable" when selector == null && dialog == null:
                GameManager.instance.SetStatusRecordInt("RecPermadeathMode", 1);
                break;
            case "join-mode" when selector != null && manager.menuState == MainMenuState.PLAY_MODE_MENU && !manager.IsFadingMenu:
                var mode = manager.playModeMenuScreen.GetComponentsInChildren<MenuButton>()
                    .SingleOrDefault(button => button.name == "NormalButton" && button.IsInteractable());
                if (mode == null) throw new InvalidOperationException("Native normal mode choice is unavailable.");
                events?.SetSelectedGameObject(mode.gameObject);
                ExecuteEvents.Execute(mode.gameObject, new BaseEventData(events), ExecuteEvents.submitHandler);
                break;
            case "join-stale-confirm":
                var stale = probeStaleConfirm;
                probeStaleConfirm = null;
                stale?.Invoke();
                break;
            case "join-cancel" when selected != null && dialog != null:
                ExecuteEvents.Execute(selected, new BaseEventData(events), ExecuteEvents.cancelHandler);
                break;
            case "join-confirm" when confirm != null:
                confirm.OnSubmit(new BaseEventData(events));
                break;
            case "join-back" when selector != null && dialog == null:
                manager.UIGoBack();
                break;
            case "join-probe":
                break;
            default:
                throw new InvalidOperationException($"Unavailable selection action {action} in {manager.menuState}.");
        }
        var currentSelection = events?.currentSelectedGameObject;
        return new JObject
        {
            ["connected"] = room.IsConnected,
            ["armed"] = selector != null,
            ["menu"] = manager.menuState.ToString(),
            ["fading"] = manager.IsFadingMenu,
            ["selection"] = currentSelection != null ? currentSelection.name : null,
            ["warning"] = dialog != null,
            ["summary"] = dialog != null ? activeSummary : null,
            ["cancelSelected"] = cancel != null && events?.currentSelectedGameObject == cancel.gameObject,
            ["text"] = dialog != null ? new JArray(dialog.GetComponentsInChildren<Text>().Select(t => t.text)) : new JArray()
        };
    }

    private void Disable(CanvasGroup? group)
    {
        if (group == null) return;
        disabled.Add((group, group.alpha, group.interactable, group.blocksRaycasts));
        group.alpha = 0f;
        group.interactable = false;
        group.blocksRaycasts = false;
    }

    private void CloseDialog()
    {
        generation++;
        if (dialog != null)
        {
            if (EventSystem.current is { } events && (events.currentSelectedGameObject == cancel?.gameObject ||
                events.currentSelectedGameObject == confirm?.gameObject)) events.SetSelectedGameObject(null);
            dialog.SetActive(false);
            UnityEngine.Object.Destroy(dialog);
        }
        dialog = null;
        previousSelection = null;
        confirm = cancel = null;
        activeCancelCallback = null;
        activeSummary = null;
        foreach (var (group, alpha, interactable, blocks) in disabled)
        {
            if (group == null) continue;
            group.alpha = alpha;
            group.interactable = interactable;
            group.blocksRaycasts = blocks;
        }
        disabled.Clear();
    }

    private void Clear()
    {
        CloseDialog();
        selector = null;
        ui = null;
        waitingForProfiles = false;
    }
}

#endif
