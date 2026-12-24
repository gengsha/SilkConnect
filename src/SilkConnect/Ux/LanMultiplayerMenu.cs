#if WITH_SSMP
// Provenance: Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd,
// GPL-3.0-only): src/HKMP/Ui/ConnectInterface.cs & NativeConnectionMenu.cs.
//
// 100% Native Hollow Knight: Silksong UGUI "局域网联机" (LAN Multiplayer) MenuScreen:
// - Localizes SSMP's native main menu "Start Multiplayer" button to "局域网联机" (ZH/EN/JA).
// - Clones Silksong's native MenuScreen (TopFleur, serif Title, native MenuButtons,
//   LeftCursor/RightCursor silk pointers, FlashEffect, MenuAudioController sounds, and
//   full mouse/keyboard/controller navigation).
// - Inserts SilkConnect Steam Multiplayer directly below LAN on the title menu.
// - Keeps the explicitly enabled legacy SSMP UI inside the LAN screen.

using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using SSMP.Networking.Transport.Common;
using UnityEngine;
using UnityEngine.UI;

namespace SilkConnect.Ux;

internal sealed class LanMultiplayerMenu : IDisposable
{
    private readonly UxLocalizationRuntime localization;
    private readonly NativeMenuHost menuHost;
    private readonly Func<bool> showExperimentalSteamEntry;
    private readonly Func<bool> isSettingsOpen;
    private readonly Action openSettingsFromLan;
    private readonly Action<string> log;

    private Harmony? harmony;
    private object? ssmpUiManager;
    private FieldInfo? modSettingsField;
    private FieldInfo? connectInterfaceField;
    private MethodInfo? showMenuMethod;
    private MethodInfo? hideMenuMethod;
    private MethodInfo? handlePauseKeyMethod;
    private MethodInfo? onConnectRequestedMethod;
    private MethodInfo? onStartHostRequestedMethod;
    private MethodInfo? findMultiplayerButtonMethod;
    private MethodInfo? returnToMainMenuMethod;
    private FieldInfo? slotActiveField;
    private FieldInfo? netClientField;
    private PropertyInfo? clientStatusProperty;
    private MethodInfo? cancelClientConnect;
    private Func<string>? steamTitle;
    private Action? openSteam;
    private MenuButton? titleSteamButton, titleLanButton, titleOptionsButton;
    private MethodInfo? switchTabMethod;
    private Type? connectTabEnumType;

    private UIManager? builtForUi;
    private MenuScreen? screen;
    private Text? titleLabel;
    private MenuButton? usernameRow;
    private MenuButton? addressRow;
    private MenuButton? portRow;
    private Text? usernameCaption;
    private Text? addressCaption;
    private Text? portCaption;
    private InputField? usernameInput;
    private InputField? addressInput;
    private InputField? portInput;
    private MenuButton? joinButton;
    private MenuButton? hostButton;
    private MenuButton? settingsButton;
    private MenuButton? steamButton;
    private MenuButton? backButton;
    private Text? feedbackLabel;
    private NativeMenuScreenEntry? screenEntry;

    private bool open;
    private bool allowNativeSsmpMenu;
    private bool connecting;
    private string feedbackText = "";
    private bool feedbackIsError;
    private float feedbackExpiresAt;

    private static LanMultiplayerMenu? instance;

    internal bool IsInstalled => harmony != null;
    internal bool IsOpen => open;
    internal bool IsShowingNativeSsmpMenu => allowNativeSsmpMenu;
    internal bool IsSteamEntryVisible => showExperimentalSteamEntry();
    internal string CurrentFeedback => feedbackText;
    internal bool SteamClientFailed { get; private set; }
    internal bool SteamSaveSelectionActive => ssmpUiManager != null && slotActiveField?.GetValue(ssmpUiManager) is true;
    internal bool CanStartSteamFlow => ssmpUiManager != null && onStartHostRequestedMethod != null &&
        onConnectRequestedMethod != null && returnToMainMenuMethod != null && slotActiveField != null &&
        !SteamSaveSelectionActive && !connecting && !allowNativeSsmpMenu &&
        netClientField?.GetValue(ssmpUiManager) is { } client &&
        clientStatusProperty?.GetValue(client)?.ToString() == "NotConnected";

    internal void AttachSteamMenu(Func<string> title, Action show)
    {
        steamTitle = title;
        openSteam = show;
        var options = UIManager.instance?.mainMenuButtons?.optionsButton;
        var lan = options != null ? options.transform.parent.Find("StartMultiplayerButton") : null;
        if (lan != null) EnsureTitleSteamEntry(lan.gameObject);
    }

    private void EnsureTitleSteamEntry(GameObject lanObject)
    {
        var ui = UIManager.instance;
        var options = ui?.mainMenuButtons?.optionsButton;
        var lan = lanObject.GetComponent<MenuButton>();
        if (openSteam == null || steamTitle == null || lan == null || options == null) return;
        if (titleSteamButton == null || titleLanButton != lan)
        {
            RemoveTitleSteamEntry();
            var row = UnityEngine.Object.Instantiate(lan.gameObject, lan.transform.parent, false);
            row.name = "SilkConnectSteamButton";
            titleLanButton = lan;
            titleOptionsButton = options;
            titleSteamButton = row.GetComponent<MenuButton>();
            NativeMenuHost.ConfigureClonedMenuButton(titleSteamButton, steamTitle(),
                localization.ResolveUiFont(), openSteam, onCancel: null, keepSelectedOnSubmit: false,
                useCustomCancel: false);
        }

        // SSMP fixes LAN navigation again when controller input initializes. Re-link
        // the Steam row after each fix without cloning it twice.
        titleSteamButton.transform.SetSiblingIndex(lan.transform.GetSiblingIndex() + 1);
        SetTitleNavigation(lan, down: titleSteamButton);
        SetTitleNavigation(titleSteamButton, up: lan, down: options);
        SetTitleNavigation(options, up: titleSteamButton);
    }

    private static void SetTitleNavigation(MenuButton button, Selectable? up = null, Selectable? down = null)
    {
        var nav = button.navigation;
        nav.mode = Navigation.Mode.Explicit;
        if (up != null) nav.selectOnUp = up;
        if (down != null) nav.selectOnDown = down;
        button.navigation = nav;
    }

    private void RemoveTitleSteamEntry()
    {
        if (titleSteamButton != null)
        {
            if (titleLanButton != null && titleOptionsButton != null)
            {
                if (titleLanButton.navigation.selectOnDown == titleSteamButton)
                    SetTitleNavigation(titleLanButton, down: titleOptionsButton);
                if (titleOptionsButton.navigation.selectOnUp == titleSteamButton)
                    SetTitleNavigation(titleOptionsButton, up: titleLanButton);
            }
            UnityEngine.Object.Destroy(titleSteamButton.gameObject);
        }
        titleSteamButton = titleLanButton = titleOptionsButton = null;
    }

    internal void StartSteamHost(int port, string username)
    {
        if (!CanStartSteamFlow) throw new InvalidOperationException("SSMP host menu is busy");
        SteamClientFailed = false;
        menuHost.CloseAllSilently();
        HideNativeScreenOnly();
        onStartHostRequestedMethod!.Invoke(ssmpUiManager, new object?[] { "", port, username, TransportType.Udp, null });
        if (!SteamSaveSelectionActive) throw new InvalidOperationException("SSMP did not open host save selection");
    }

    internal void ConnectSteamGuest(int port, string username)
    {
        if (!CanStartSteamFlow) throw new InvalidOperationException("SSMP connection is busy");
        SteamClientFailed = false;
        onConnectRequestedMethod!.Invoke(ssmpUiManager, new object?[] { "127.0.0.1", port, username, TransportType.Udp, null });
    }

    internal void CloseForSteamSaveSelection()
    {
        menuHost.CloseAllSilently();
        HideNativeScreenOnly();
    }

    internal void StopSteamSession()
    {
        returnToMainMenuMethod?.Invoke(ssmpUiManager, Array.Empty<object>());
        // SSMP's UI disconnect calls ClientManager.Disconnect, which only handles established clients.
        if (ssmpUiManager != null && netClientField?.GetValue(ssmpUiManager) is { } client &&
            clientStatusProperty?.GetValue(client)?.ToString() == "Connecting")
            cancelClientConnect?.Invoke(client, Array.Empty<object>());
    }

    internal LanMultiplayerMenu(
        UxLocalizationRuntime localization,
        NativeMenuHost menuHost,
        Func<bool> showExperimentalSteamEntry,
        Func<bool> isSettingsOpen,
        Action openSettingsFromLan,
        Action<string> log)
    {
        this.localization = localization;
        this.menuHost = menuHost;
        this.showExperimentalSteamEntry = showExperimentalSteamEntry;
        this.isSettingsOpen = isSettingsOpen;
        this.openSettingsFromLan = openSettingsFromLan;
        this.log = log;
        instance = this;
    }

    internal void Install(Assembly ssmpAssembly)
    {
        if (harmony != null) return;
        try
        {
            var uiType = ssmpAssembly.GetType("SSMP.Ui.UiManager", throwOnError: false);
            var connectType = ssmpAssembly.GetType("SSMP.Ui.ConnectInterface", throwOnError: false);
            if (uiType == null)
            {
                log("[ux] lan-menu.skipped reason=no-ssmp-uimanager");
                return;
            }

            modSettingsField = AccessTools.Field(uiType, "_modSettings");
            connectInterfaceField = AccessTools.Field(uiType, "_connectInterface");
            showMenuMethod = AccessTools.Method(uiType, "ShowMultiplayerMenu");
            hideMenuMethod = AccessTools.Method(uiType, "HideMultiplayerMenu");
            handlePauseKeyMethod = AccessTools.Method(uiType, "HandlePauseKey");
            onConnectRequestedMethod = AccessTools.Method(uiType, "OnConnectRequested");
            onStartHostRequestedMethod = AccessTools.Method(uiType, "OnStartHostRequested");
            findMultiplayerButtonMethod = AccessTools.Method(uiType, "FindMultiplayerButton");
            returnToMainMenuMethod = AccessTools.Method(uiType, "OnReturnToMainMenu");
            slotActiveField = AccessTools.Field(uiType, "_isSlotSelectionActive");
            netClientField = AccessTools.Field(uiType, "_netClient");
            if (netClientField != null)
            {
                clientStatusProperty = AccessTools.Property(netClientField.FieldType, "ConnectionStatus");
                cancelClientConnect = AccessTools.Method(netClientField.FieldType, "Disconnect", Type.EmptyTypes);
            }

            var onLangGet = AccessTools.Method(uiType, "OnLanguageGet");
            var onSuccess = AccessTools.Method(uiType, "OnSuccessfulConnect");
            var onFail = AccessTools.Method(uiType, "OnFailedConnect");
            var onDisc = AccessTools.Method(uiType, "OnClientDisconnect");

            if (connectType != null)
            {
                switchTabMethod = AccessTools.Method(connectType, "SwitchTab");
                connectTabEnumType = connectType.GetNestedType("Tab", BindingFlags.Public | BindingFlags.NonPublic);
            }

            if (showMenuMethod == null || hideMenuMethod == null || onLangGet == null)
            {
                log("[ux] lan-menu.skipped reason=missing-ssmp-methods");
                return;
            }

            harmony = new Harmony("org.silkconnect.ux.lan-menu");
            harmony.Patch(onLangGet, postfix: new HarmonyMethod(typeof(LanMultiplayerMenu), nameof(AfterLanguageGet)));
            harmony.Patch(showMenuMethod, prefix: new HarmonyMethod(typeof(LanMultiplayerMenu), nameof(BeforeShowMultiplayerMenu)));
            harmony.Patch(hideMenuMethod, prefix: new HarmonyMethod(typeof(LanMultiplayerMenu), nameof(BeforeHideMultiplayerMenu)));
            if (onSuccess != null)
                harmony.Patch(onSuccess, postfix: new HarmonyMethod(typeof(LanMultiplayerMenu), nameof(AfterSuccessfulConnect)));
            if (onFail != null)
                harmony.Patch(onFail, postfix: new HarmonyMethod(typeof(LanMultiplayerMenu), nameof(AfterFailedConnect)));
            if (onDisc != null)
                harmony.Patch(onDisc, postfix: new HarmonyMethod(typeof(LanMultiplayerMenu), nameof(AfterClientDisconnect)));

            var tryAdd = AccessTools.Method(uiType, "TryAddMultiplayerScreen");
            if (tryAdd != null)
                harmony.Patch(tryAdd, postfix: new HarmonyMethod(typeof(LanMultiplayerMenu), nameof(AfterTryAddMultiplayerScreen)));

            var fixTitleNavigation = AccessTools.Method(uiType, "FixMultiplayerButtonNavigation");
            if (fixTitleNavigation != null)
                harmony.Patch(fixTitleNavigation, postfix: new HarmonyMethod(typeof(LanMultiplayerMenu), nameof(AfterFixTitleNavigation)));

            log("[ux] lan-menu.installed");
        }
        catch (Exception ex)
        {
            harmony?.UnpatchSelf();
            harmony = null;
            log($"[ux] lan-menu.installFailed error={ex.GetType().Name}:{ex.Message}");
        }
    }

    internal void RefreshMainMenuButtonLabel()
    {
        try
        {
            GameObject? btn = null;
            if (ssmpUiManager != null && findMultiplayerButtonMethod != null)
                btn = findMultiplayerButtonMethod.Invoke(ssmpUiManager, Array.Empty<object>()) as GameObject;
            if (btn == null)
                btn = GameObject.Find("StartMultiplayerButton");
            if (btn == null) return;

            var loc = btn.GetComponentInChildren<AutoLocalizeTextUI>(true);
            if (loc != null) loc.RefreshTextFromLocalization();
            if (steamTitle != null)
                NativeMenuHost.SetButtonLabel(titleSteamButton, steamTitle(), localization.ResolveUiFont());
        }
        catch { }

        if (screen != null) RefreshScreenVisuals();
    }

    internal string ReadMainMenuButtonLabel()
    {
        try
        {
            GameObject? btn = null;
            if (ssmpUiManager != null && findMultiplayerButtonMethod != null)
                btn = findMultiplayerButtonMethod.Invoke(ssmpUiManager, Array.Empty<object>()) as GameObject;
            if (btn == null)
                btn = GameObject.Find("StartMultiplayerButton");
            if (btn == null) return "";
            var uiText = btn.GetComponentInChildren<Text>(true);
            return uiText != null ? uiText.text : "";
        }
        catch
        {
            return "";
        }
    }

    internal void Tick()
    {
        if (!open) return;
        var gm = GameManager.instance;
        if (gm == null || gm.GameState != GameState.MAIN_MENU)
        {
            HideNativeScreenOnly();
            return;
        }
        if (feedbackText.Length > 0 && feedbackExpiresAt > 0f && Time.unscaledTime >= feedbackExpiresAt)
        {
            feedbackText = "";
            feedbackIsError = false;
            feedbackExpiresAt = 0f;
            RefreshFeedbackLabel();
        }
    }

    // Test-only probe helpers (strictly guarded by TestRuntime.IsRoomTest).
    internal void ProbeOpen()
    {
        if (!TestRuntime.IsRoomTest) return;
        open = true;
        allowNativeSsmpMenu = false;
        connecting = false;
        if (EnsureScreenBuilt())
        {
            LoadFromSsmpSettings();
            RefreshScreenVisuals();
            menuHost.OpenRootScreen(screenEntry!, NativeMenuOrigin.MainMenu);
        }
        log($"[ux] lan-menu.probeOpened steamVisible={IsSteamEntryVisible} button=\"{ReadMainMenuButtonLabel()}\"");
    }

    internal void ProbeClose()
    {
        if (!TestRuntime.IsRoomTest) return;
        CloseToMainMenu();
        log("[ux] lan-menu.probeClosed");
    }

    internal bool TryOpenExperimentalSsmpMenu()
    {
        if (!showExperimentalSteamEntry())
        {
            SetFeedback(localization.T("Steam / 大厅联机入口已隐藏；如需启用请在模组配置最底部手动开启（风险自担）。"), isError: true);
            log("[ux] lan-menu.steamBlocked reason=disabled-by-default");
            return false;
        }

        open = false;
        allowNativeSsmpMenu = true;
        if (menuHost.TopScreen == screen)
            menuHost.HideTopWithoutReturningToOrigin();
        else
            NativeMenuHost.HideScreenImmediate(screen);

        log("[ux] lan-menu.steamOpened");
        try
        {
            if (ssmpUiManager != null && showMenuMethod != null)
            {
                showMenuMethod.Invoke(ssmpUiManager, Array.Empty<object>());
                if (connectInterfaceField != null && switchTabMethod != null && connectTabEnumType != null)
                {
                    var ci = connectInterfaceField.GetValue(ssmpUiManager);
                    if (ci != null && Enum.IsDefined(connectTabEnumType, 1))
                        switchTabMethod.Invoke(ci, new[] { Enum.ToObject(connectTabEnumType, 1) });
                }
            }
        }
        catch (Exception ex)
        {
            log($"[ux] lan-menu.steamOpenError error={ex.GetType().Name}:{ex.Message}");
        }
        return true;
    }

    public void Dispose()
    {
        RemoveTitleSteamEntry();
        HideNativeScreenOnly();
        if (screen != null)
        {
            UnityEngine.Object.Destroy(screen.gameObject);
            screen = null;
        }
        harmony?.UnpatchSelf();
        harmony = null;
        if (ReferenceEquals(instance, this)) instance = null;
    }

    // --- Harmony hooks ---

    private static void AfterLanguageGet(string key, string sheet, ref string? __result)
    {
        if (instance == null) return;
        if (string.Equals(key, "StartMultiplayerBtn", StringComparison.Ordinal) &&
            string.Equals(sheet, "MainMenu", StringComparison.Ordinal))
        {
            __result = instance.localization.T("局域网联机");
        }
    }

    private static void AfterTryAddMultiplayerScreen(object __instance)
    {
        if (instance == null) return;
        instance.ssmpUiManager = __instance;
        instance.RefreshMainMenuButtonLabel();
        instance.log($"[ux] lan-menu.button text=\"{instance.ReadMainMenuButtonLabel()}\"");
    }

    private static void AfterFixTitleNavigation(GameObject __0)
    {
        if (__0 != null) instance?.EnsureTitleSteamEntry(__0);
    }

    private static bool BeforeShowMultiplayerMenu(object __instance)
    {
        if (instance == null) return true;
        instance.ssmpUiManager = __instance;
        if (instance.allowNativeSsmpMenu) return true;
        instance.OpenLanMenu();
        return false;
    }

    private static void BeforeHideMultiplayerMenu()
    {
        instance?.HideNativeScreenOnly();
    }

    private static void AfterSuccessfulConnect()
    {
        if (instance == null) return;
        instance.connecting = false;
        instance.SteamClientFailed = false;
        instance.SetFeedback(instance.localization.T("已连接"), isError: false);
        instance.HideNativeScreenOnly();
    }

    private static void AfterFailedConnect(object __0)
    {
        if (instance == null) return;
        instance.connecting = false;
        instance.SteamClientFailed = true;
        string detail = FormatConnectionFailure(__0, instance.localization);
        instance.SetFeedback(detail, isError: true);
        instance.RefreshScreenVisuals();
        instance.log($"[ux] lan-menu.connectFailed detail=\"{detail}\"");
    }

    private static void AfterClientDisconnect()
    {
        if (instance == null) return;
        instance.connecting = false;
        instance.RefreshScreenVisuals();
    }

    // --- Native Silksong MenuScreen construction ---

    private bool EnsureScreenBuilt()
    {
        var ui = UIManager.instance;
        if (ui == null || ui.optionsMenuScreen == null) return false;
        if (screen != null && builtForUi == ui) return true;

        if (screen != null)
        {
            UnityEngine.Object.Destroy(screen.gameObject);
            screen = null;
        }

        var font = localization.ResolveUiFont(isTitle: false);
        screen = NativeMenuHost.CreateScreenShell(
            "SilkConnectLanMenuScreen",
            localization.T("局域网联机"),
            font,
            CloseToMainMenu,
            out titleLabel,
            out var content,
            out _,
            out backButton);
        if (screen == null) return false;

        usernameRow = NativeMenuHost.CreateInputRow(
            content,
            "LanUsername",
            localization.T("玩家名"),
            "",
            new Vector2(0f, 255f),
            LanMenuRules.MaxUsernameLength,
            font,
            CloseToMainMenu,
            (_, _, c) => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '\0',
            null,
            out usernameInput,
            out usernameCaption,
            concealed: false,
            placeholder: localization.T("输入玩家名"));

        addressRow = NativeMenuHost.CreateInputRow(
            content,
            "LanAddress",
            localization.T("服务器地址"),
            "",
            new Vector2(0f, 165f),
            LanMenuRules.MaxAddressLength,
            font,
            CloseToMainMenu,
            (_, _, c) => !char.IsWhiteSpace(c) && !char.IsControl(c) ? c : '\0',
            null,
            out addressInput,
            out addressCaption,
            concealed: true,
            placeholder: localization.T("例如 127.0.0.1"));

        portRow = NativeMenuHost.CreateInputRow(
            content,
            "LanPort",
            localization.T("端口"),
            LanMenuRules.DefaultPort.ToString(),
            new Vector2(0f, 75f),
            5,
            font,
            CloseToMainMenu,
            (_, _, c) => c >= '0' && c <= '9' ? c : '\0',
            null,
            out portInput,
            out portCaption,
            concealed: false,
            placeholder: LanMenuRules.DefaultPort.ToString());

        NativeMenuHost.CreateDivider(content, "LanDivider", new Vector2(0f, 15f), 1040f, 0.28f);

        joinButton = NativeMenuHost.CreateMenuButton(
            content,
            "LanJoinButton",
            localization.T("加入游戏"),
            new Vector2(0f, -45f),
            font,
            TryJoinGame,
            CloseToMainMenu,
            keepSelectedOnSubmit: true,
            width: 820f,
            height: 70f,
            fontSize: 42);

        hostButton = NativeMenuHost.CreateMenuButton(
            content,
            "LanHostButton",
            localization.T("主持游戏"),
            new Vector2(0f, -125f),
            font,
            TryHostGame,
            CloseToMainMenu,
            keepSelectedOnSubmit: false,
            width: 820f,
            height: 70f,
            fontSize: 42);

        settingsButton = NativeMenuHost.CreateMenuButton(
            content,
            "LanSettingsButton",
            localization.T("模组配置"),
            new Vector2(0f, -205f),
            font,
            () => openSettingsFromLan(),
            CloseToMainMenu,
            keepSelectedOnSubmit: false,
            width: 820f,
            height: 66f,
            fontSize: 38);

        steamButton = NativeMenuHost.CreateMenuButton(
            content,
            "LanSteamButton",
            localization.T("Steam / 大厅联机（实验性 · 风险自担）"),
            new Vector2(0f, -280f),
            font,
            () => TryOpenExperimentalSsmpMenu(),
            CloseToMainMenu,
            keepSelectedOnSubmit: false,
            width: 1080f,
            height: 60f,
            fontSize: 30);

        feedbackLabel = NativeMenuHost.CreateText(
            content,
            "LanFeedbackText",
            localization.T("支持局域网、直连及内网穿透"),
            new Vector2(0f, -352f),
            new Vector2(1320f, 68f),
            font,
            fontSize: 30,
            alignment: TextAnchor.MiddleCenter,
            color: new Color(0.87f, 0.85f, 0.80f, 0.86f),
            minBestFit: 22);

        builtForUi = ui;
        screenEntry = new NativeMenuScreenEntry(screen, CloseToMainMenu, RefreshScreenVisuals);
        RefreshScreenVisuals();
        return true;
    }

    private void RefreshScreenVisuals()
    {
        if (screen == null) return;
        var font = localization.ResolveUiFont(isTitle: false);
        var titleFont = localization.ResolveUiFont(isTitle: true) ?? font;

        if (titleLabel != null)
        {
            titleLabel.text = localization.T("局域网联机");
            NativeMenuHost.ApplyFont(titleLabel, titleFont);
        }
        if (usernameCaption != null) { usernameCaption.text = localization.T("玩家名"); NativeMenuHost.ApplyFont(usernameCaption, font); }
        if (addressCaption != null) { addressCaption.text = localization.T("服务器地址"); NativeMenuHost.ApplyFont(addressCaption, font); }
        if (portCaption != null) { portCaption.text = localization.T("端口"); NativeMenuHost.ApplyFont(portCaption, font); }
        if (usernameInput?.textComponent != null) NativeMenuHost.ApplyFont(usernameInput.textComponent, font);
        if (addressInput?.textComponent != null) NativeMenuHost.ApplyFont(addressInput.textComponent, font);
        if (portInput?.textComponent != null) NativeMenuHost.ApplyFont(portInput.textComponent, font);

        if (joinButton != null)
        {
            NativeMenuHost.SetButtonLabel(joinButton, connecting ? localization.T("正在连接…") : localization.T("加入游戏"), font);
            joinButton.interactable = !connecting;
        }
        if (hostButton != null)
        {
            NativeMenuHost.SetButtonLabel(hostButton, localization.T("主持游戏"), font);
            hostButton.interactable = !connecting;
        }
        if (settingsButton != null)
        {
            NativeMenuHost.SetButtonLabel(settingsButton, localization.T("模组配置"), font);
            settingsButton.interactable = !connecting;
        }

        bool steamVisible = showExperimentalSteamEntry();
        if (steamButton != null)
        {
            steamButton.gameObject.SetActive(steamVisible);
            NativeMenuHost.SetButtonLabel(steamButton, localization.T("Steam / 大厅联机（实验性 · 风险自担）"), font);
            steamButton.interactable = !connecting;
        }
        if (backButton != null)
            NativeMenuHost.SetButtonLabel(backButton, localization.T("返回"), font);

        RefreshFeedbackLabel();

        var navRows = new List<Selectable>();
        if (usernameRow != null) navRows.Add(usernameRow);
        if (addressRow != null) navRows.Add(addressRow);
        if (portRow != null) navRows.Add(portRow);
        if (joinButton != null) navRows.Add(joinButton);
        if (hostButton != null) navRows.Add(hostButton);
        if (settingsButton != null) navRows.Add(settingsButton);
        if (steamButton != null && steamVisible) navRows.Add(steamButton);
        if (backButton != null) navRows.Add(backButton);
        NativeMenuHost.RelinkVerticalNavigation(screen, navRows, defaultFocus: usernameRow);
    }

    private void RefreshFeedbackLabel()
    {
        if (feedbackLabel == null) return;
        NativeMenuHost.ApplyFont(feedbackLabel, localization.ResolveUiFont(isTitle: false));
        feedbackLabel.text = feedbackText.Length > 0
            ? feedbackText
            : localization.T("支持局域网、直连及内网穿透");
        feedbackLabel.color = feedbackIsError
            ? new Color(1f, 0.62f, 0.56f, 0.96f)
            : new Color(0.87f, 0.85f, 0.80f, 0.86f);
    }

    // --- Actions ---

    private void OpenLanMenu()
    {
        open = true;
        connecting = false;
        allowNativeSsmpMenu = false;
        feedbackText = "";
        feedbackIsError = false;
        feedbackExpiresAt = 0f;

        if (EnsureScreenBuilt())
        {
            LoadFromSsmpSettings();
            RefreshScreenVisuals();
            menuHost.OpenRootScreen(screenEntry!, NativeMenuOrigin.MainMenu);
        }
        log($"[ux] lan-menu.opened steamVisible={IsSteamEntryVisible}");
    }

    private void HideNativeScreenOnly()
    {
        open = false;
        connecting = false;
        allowNativeSsmpMenu = false;
        if (screen != null && menuHost.TopScreen == screen)
            menuHost.HideTopWithoutReturningToOrigin();
        else
            NativeMenuHost.HideScreenImmediate(screen);
    }

    private void CloseToMainMenu()
    {
        if (isSettingsOpen()) return;
        open = false;
        connecting = false;
        allowNativeSsmpMenu = false;
        if (menuHost.TopScreen == screen)
            menuHost.PopScreen();
        else
        {
            NativeMenuHost.HideScreenImmediate(screen);
            UIManager.instance?.UIGoToMainMenu();
        }
    }

    private void TryJoinGame()
    {
        string rawUser = usernameInput != null ? usernameInput.text : "";
        string rawAddr = addressInput != null ? addressInput.text : "";
        string rawPort = portInput != null ? portInput.text : "";

        if (!LanMenuRules.ValidateUsername(rawUser, out string user, out string userErr))
        {
            SetFeedback(localization.T(userErr), isError: true);
            SilksongUiTheme.PlayCancel();
            return;
        }
        if (!LanMenuRules.ValidateAddress(rawAddr, out string addr, out string addrErr))
        {
            SetFeedback(localization.T(addrErr), isError: true);
            SilksongUiTheme.PlayCancel();
            return;
        }
        if (!LanMenuRules.ValidatePort(rawPort, out int port, out string portErr))
        {
            SetFeedback(localization.T(portErr), isError: true);
            SilksongUiTheme.PlayCancel();
            return;
        }

        if (usernameInput != null) usernameInput.SetTextWithoutNotify(user);
        if (addressInput != null) addressInput.SetTextWithoutNotify(addr);
        if (portInput != null) portInput.SetTextWithoutNotify(port.ToString());
        SaveToSsmpSettings(addr, port, user);

        if (ssmpUiManager == null || onConnectRequestedMethod == null)
        {
            SetFeedback(localization.T("SSMP 联机组件尚未就绪"), isError: true);
            return;
        }

        connecting = true;
        SetFeedback(localization.T("正在连接…"), isError: false, autoClearSeconds: 0f);
        RefreshScreenVisuals();
        log($"[ux] lan-menu.join port={port} userLen={user.Length}");
        try
        {
            onConnectRequestedMethod.Invoke(ssmpUiManager, new object?[] { addr, port, user, TransportType.Udp, null });
        }
        catch (Exception ex)
        {
            connecting = false;
            SetFeedback(localization.Tf("连接失败：{0}", ex.InnerException?.Message ?? ex.Message), isError: true);
            RefreshScreenVisuals();
        }
    }

    private void TryHostGame()
    {
        string rawUser = usernameInput != null ? usernameInput.text : "";
        string rawPort = portInput != null ? portInput.text : "";

        if (!LanMenuRules.ValidateUsername(rawUser, out string user, out string userErr))
        {
            SetFeedback(localization.T(userErr), isError: true);
            SilksongUiTheme.PlayCancel();
            return;
        }
        if (!LanMenuRules.ValidatePort(rawPort, out int port, out string portErr))
        {
            SetFeedback(localization.T(portErr), isError: true);
            SilksongUiTheme.PlayCancel();
            return;
        }

        if (usernameInput != null) usernameInput.SetTextWithoutNotify(user);
        if (portInput != null) portInput.SetTextWithoutNotify(port.ToString());
        SaveToSsmpSettings(null, port, user);

        if (ssmpUiManager == null || onStartHostRequestedMethod == null)
        {
            SetFeedback(localization.T("SSMP 联机组件尚未就绪"), isError: true);
            return;
        }

        HideNativeScreenOnly();
        log($"[ux] lan-menu.host port={port} userLen={user.Length}");
        try
        {
            onStartHostRequestedMethod.Invoke(ssmpUiManager, new object?[] { "", port, user, TransportType.Udp, null });
        }
        catch (Exception ex)
        {
            OpenLanMenu();
            SetFeedback(localization.Tf("开房失败：{0}", ex.InnerException?.Message ?? ex.Message), isError: true);
        }
    }

    private void LoadFromSsmpSettings()
    {
        if (ssmpUiManager == null || modSettingsField == null) return;
        try
        {
            var ms = modSettingsField.GetValue(ssmpUiManager);
            if (ms == null) return;
            var t = ms.GetType();
            string? u = t.GetProperty("Username")?.GetValue(ms) as string;
            string? a = t.GetProperty("ConnectAddress")?.GetValue(ms) as string;
            object? pObj = t.GetProperty("ConnectPort")?.GetValue(ms);
            int p = pObj is int pi ? pi : -1;

            string user = LanMenuRules.SanitizeUsernameInput(u);
            string addr = LanMenuRules.SanitizeAddressInput(a);
            string port = p is >= LanMenuRules.MinPort and <= LanMenuRules.MaxPort
                ? p.ToString()
                : LanMenuRules.DefaultPort.ToString();

            usernameInput?.SetTextWithoutNotify(user);
            addressInput?.SetTextWithoutNotify(addr);
            portInput?.SetTextWithoutNotify(port);
            addressInput?.ForceLabelUpdate();
        }
        catch { }
    }

    private void SaveToSsmpSettings(string? address, int port, string username)
    {
        if (ssmpUiManager == null || modSettingsField == null) return;
        try
        {
            var ms = modSettingsField.GetValue(ssmpUiManager);
            if (ms == null) return;
            var t = ms.GetType();
            if (address != null) t.GetProperty("ConnectAddress")?.SetValue(ms, address);
            t.GetProperty("ConnectPort")?.SetValue(ms, port);
            t.GetProperty("Username")?.SetValue(ms, username);
            t.GetMethod("Save")?.Invoke(ms, Array.Empty<object>());
        }
        catch (Exception ex)
        {
            log($"[ux] lan-menu.saveSettingsFailed error={ex.GetType().Name}:{ex.Message}");
        }
    }

    private void SetFeedback(string message, bool isError, float autoClearSeconds = 10f)
    {
        feedbackText = message;
        feedbackIsError = isError;
        feedbackExpiresAt = autoClearSeconds > 0f ? Time.unscaledTime + autoClearSeconds : 0f;
        RefreshFeedbackLabel();
    }

    private static string FormatConnectionFailure(object? result, UxLocalizationRuntime loc)
    {
        if (result == null) return loc.Tf("连接失败：{0}", loc.T("未知原因"));
        try
        {
            var reason = result.GetType().GetProperty("Reason")?.GetValue(result)?.ToString();
            if (string.Equals(reason, "Other", StringComparison.Ordinal))
            {
                string? msg = result.GetType().GetProperty("Message")?.GetValue(result) as string;
                if (!string.IsNullOrWhiteSpace(msg))
                    return loc.Tf("连接失败：{0}", msg!.Trim());
            }
            string mapped = LanMenuRules.MapFailureReasonKey(reason);
            return loc.Tf("连接失败：{0}", loc.T(mapped));
        }
        catch
        {
            return loc.Tf("连接失败：{0}", loc.T("未知原因"));
        }
    }
}
#endif
