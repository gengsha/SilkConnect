#if WITH_SSMP
// Standalone BepInEx plugin entry for SilkConnect UX / Quality-of-Life features:
// 1. Localization (ZH / EN / JA) & In-game Settings Panel (F8 / /scsettings)
// 2. Chat History (Up/Down) & Command/Teammate Tab Completion
// 3. Off-Screen Teammate Edge Arrows
// 4. Local Diagnostics Panel (F9 / /scdebug) & Emergency Bench Recovery (Ctrl+Alt+F12)
//
// Strictly isolated in src/SilkConnect/Ux/* with NeedsNetwork=false ClientAddon,
// zero file/protocol conflicts with Combat/*, Room/*, Progress/*, or Rescue/*.

using System;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using SilkConnect.Api;
using SilkConnect.Room;
using SilkConnect.Steam;
using SSMP.Api.Client;
using SSMP.Api.Command.Client;
using UnityEngine;

namespace SilkConnect.Ux;

[BepInPlugin("org.silkconnect.ux", "SilkConnect UX", "0.1.0")]
[BepInDependency("ssmp")]
public sealed class UxPlugin : BaseUnityPlugin
{
    internal static UxPlugin? Instance { get; private set; }

    private ConfigEntry<LanguagePreference>? languagePref;
    private ConfigEntry<bool>? offscreenIndicators;
    private ConfigEntry<bool>? chatHistoryAndCompletion;
    private ConfigEntry<bool>? emergencyBenchEnabled;
    private ConfigEntry<bool>? showSsmpSteamLobbyEntry;
    private ConfigEntry<KeyCode>? settingsKey;
    private ConfigEntry<KeyCode>? diagnosticsKey;

    private UxLocalizationRuntime? localization;
    private NativeMenuHost? menuHost;
    private SettingsOverlay? settings;
    private HostLaunchPrompt? hostLaunchPrompt;
    private LanMultiplayerMenu? lanMenu;
    private SteamRoom? steamRoom;
    private SteamRoomMenu? steamMenu;
    private ChatEnhancer? chatEnhancer;
    private TeammateLocatorOverlay? locator;
    private DiagnosticsAndRecovery? diagnostics;
    private UxClientAddon? addon;
    private string lastHostPromptProbeResult = "none";

    private void Awake()
    {
        Instance = this;

        languagePref = Config.Bind("Localization", "Language", LanguagePreference.Auto,
            "UI language preference: Auto (follow game), Zh, En, or Ja.");
        offscreenIndicators = Config.Bind("Interface", "OffscreenIndicators", true,
            "Show edge arrows, names, and distance for off-screen teammates in the same room.");
        settingsKey = Config.Bind("Interface", "SettingsKey", KeyCode.F8,
            "Hotkey to toggle the in-game SilkConnect settings panel.");
        chatHistoryAndCompletion = Config.Bind("Chat", "HistoryAndCompletion", true,
            "Enable Up/Down chat history, inline / command previews, and Tab completion.");
        diagnosticsKey = Config.Bind("Diagnostics", "DiagnosticsKey", KeyCode.F9,
            "Hotkey to toggle the read-only F9 diagnostics panel.");
        emergencyBenchEnabled = Config.Bind("Diagnostics", "EmergencyBenchEnabled", true,
            "Allow Ctrl+Alt+F12 to disconnect, clear softlocks, return to a safe bench, and save.");
        showSsmpSteamLobbyEntry = Config.Bind("Experimental", "ShowSsmpSteamLobbyEntry", false,
            "Show a switch to SSMP's native Steam / Matchmaking tabs inside the LAN Multiplayer menu (hidden by default; use at your own risk).");

        localization = new UxLocalizationRuntime(() => languagePref.Value);
        menuHost = new NativeMenuHost(localization, () => settings?.OpenFromOrigin(NativeMenuOrigin.OptionsMenu), LogUx);
        menuHost.Install();
        settings = new SettingsOverlay(localization, menuHost, IsConnectedOrHosting, IsChatOpen, LogUx);
        hostLaunchPrompt = new HostLaunchPrompt(settings, IsConnectedOrHosting, LogUx);
        lanMenu = new LanMultiplayerMenu(
            localization,
            menuHost,
            () => showSsmpSteamLobbyEntry?.Value == true,
            () => settings?.IsOpen == true,
            () => settings?.OpenFromOrigin(NativeMenuOrigin.SsmpMultiplayer),
            LogUx);
        languagePref.SettingChanged += (_, _) =>
        {
            lanMenu?.RefreshMainMenuButtonLabel();
            menuHost?.RefreshInjectedLabels();
        };
        chatEnhancer = new ChatEnhancer(() => chatHistoryAndCompletion.Value, LogUx);
        locator = new TeammateLocatorOverlay(
            localization,
            () => offscreenIndicators.Value,
            () => settings.IsOpen,
            () => addon?.Api);
        diagnostics = new DiagnosticsAndRecovery(
            this,
            localization,
            () => addon?.Api,
            () => locator,
            () => emergencyBenchEnabled.Value,
            IsChatOpen,
            LogUx);

        if (Chainloader.PluginInfos.TryGetValue("ssmp", out var ssmpInfo) && ssmpInfo?.Instance != null)
        {
            var ssmpAsm = ssmpInfo.Instance.GetType().Assembly;
            chatEnhancer.Install(ssmpAsm);
            hostLaunchPrompt.Install(ssmpAsm);
            lanMenu.Install(ssmpAsm);
            steamRoom = new SteamRoom(lanMenu, () => addon?.Api?.NetClient.IsConnected == true,
                () => RoomPlugin.Server?.Api?.NetServer.IsStarted == true,
                () => showSsmpSteamLobbyEntry.Value, IsChatOpen, LogUx);
            steamRoom.Install(ssmpAsm);
            steamMenu = new SteamRoomMenu(steamRoom, menuHost, localization);
            lanMenu.AttachSteamMenu(() => steamMenu.Title, steamMenu.Open);
        }

        diagnostics.Install();

        addon = new UxClientAddon(this);
        ClientAddon.RegisterAddon(addon);
        SilkConnectApiBridge.AttachSettings(localization, IsConnectedOrHosting, () => settings?.OnExtensionsChanged());

        LogUx($"[ux] ready lang={localization.ActiveLanguage} offscreen={offscreenIndicators.Value} chat={chatHistoryAndCompletion.Value} steamEntry={showSsmpSteamLobbyEntry.Value}");
    }

    private void Update()
    {
        menuHost?.Tick();
        settings?.Tick(settingsKey?.Value ?? KeyCode.F8);
        hostLaunchPrompt?.Tick();
        steamRoom?.Tick();
        steamMenu?.Tick();
        lanMenu?.Tick();
        chatEnhancer?.Tick();
        diagnostics?.Tick();
    }

    private void LateUpdate()
    {
        locator?.Sample();
    }

    private void OnGUI()
    {
        var evt = Event.current;
        if (evt != null)
        {
            if (diagnostics != null && diagnostics.HandleInput(evt, diagnosticsKey?.Value ?? KeyCode.F9)) return;
        }

        locator?.Draw();
        diagnostics?.Draw();
    }

    private void OnDestroy()
    {
        steamMenu?.Dispose();
        steamRoom?.Dispose();
        lanMenu?.Dispose();
        hostLaunchPrompt?.Dispose();
        chatEnhancer?.Dispose();
        locator?.Dispose();
        settings?.Dispose();
        menuHost?.Dispose();
        diagnostics?.Dispose();
        SilksongUiTheme.Dispose();
        if (ReferenceEquals(Instance, this)) Instance = null;
    }

    internal void ProbeSteamBrowser(bool active)
    {
        if (TestRuntime.IsRoomTest) steamMenu?.PreviewBrowser(active);
    }

    internal void OnClientApiReady(IClientApi clientApi)
    {
        chatEnhancer?.BindApi(clientApi);
        diagnostics?.RecordEvent("ux-client-addon-initialized");
        LogUx("[ux] addon.initialized");
    }

    internal void HandleSettingsCommand(string[] args, IClientApi api)
    {
        if (localization == null || settings == null || languagePref == null) return;
        if (args.Length < 2 || string.Equals(args[1], "show", StringComparison.OrdinalIgnoreCase))
        {
            settings.Toggle();
            return;
        }
        if (string.Equals(args[1], "lang", StringComparison.OrdinalIgnoreCase) && args.Length >= 3)
        {
            if (UxLocalization.TryParsePreference(args[2], out var pref))
            {
                languagePref.Value = pref;
                Config.Save();
                string label = pref switch
                {
                    LanguagePreference.Zh => "简体中文",
                    LanguagePreference.En => "English",
                    LanguagePreference.Ja => "日本語",
                    _ => localization.T("跟随游戏")
                };
                api.UiManager.ChatBox.AddMessage(localization.Tf("SilkConnect：语言已切换为 {0}", label));
                LogUx($"[ux] settings.lang pref={pref} active={localization.ActiveLanguage}");
                return;
            }
        }
        api.UiManager.ChatBox.AddMessage(localization.T("用法：/scsettings [show|lang auto|lang zh|lang en|lang ja]"));
    }

    internal void HandleDebugCommand(string[] args, IClientApi api)
    {
        if (localization == null || diagnostics == null) return;
        if (args.Length < 2 || string.Equals(args[1], "show", StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.TogglePanel();
            return;
        }
        switch (args[1].ToLowerInvariant())
        {
            case "export":
                string path = diagnostics.ExportReport();
                api.UiManager.ChatBox.AddMessage(path.Length == 0
                    ? localization.T("SilkConnect：诊断导出失败，请查看日志")
                    : localization.Tf("SilkConnect：诊断已导出到 {0}", path));
                break;
            case "recover":
                if (args.Length < 3 || !string.Equals(args[2], "confirm", StringComparison.OrdinalIgnoreCase))
                {
                    api.UiManager.ChatBox.AddMessage(localization.T("SilkConnect：恢复临时状态请使用 /scdebug recover confirm（不会修改存档进度）"));
                }
                else
                {
                    bool recovered = diagnostics.RecoverTransientState();
                    api.UiManager.ChatBox.AddMessage(recovered
                        ? localization.T("SilkConnect：已执行受控临时状态恢复；若仍卡住请按 F9 导出诊断或按 Ctrl+Alt+F12 紧急回椅")
                        : localization.T("SilkConnect：当前正在场景切换中，跳过临时恢复；如需强制脱离请按 Ctrl+Alt+F12"));
                }
                break;
            default:
                api.UiManager.ChatBox.AddMessage(localization.T("用法：/scdebug [show|export|recover confirm]"));
                break;
        }
    }

    // Isolated room-test probe command (only enabled when launched with --silkconnect-room-test).
    internal void HandleTestProbeCommand(string[] args)
    {
        if (!TestRuntime.IsRoomTest || localization == null || settings == null ||
            chatEnhancer == null || locator == null || diagnostics == null)
            return;

        string sub = args.Length >= 2 ? args[1].ToLowerInvariant() : "status";
        switch (sub)
        {
            case "status":
                LogUx($"[ux] probe.status lang={localization.ActiveLanguage} settingsOpen={settings.IsOpen} bound={settings.BoundEntryCount} chatAttached={chatEnhancer.IsAttached} hist={chatEnhancer.HistoryCount} offscreen={locator.LastOffscreenCount} suppressed={locator.LastSuppressionReason} diagOpen={diagnostics.PanelOpen} events={diagnostics.EventCount} emergency={diagnostics.LastEmergencyResult}");
                break;
            case "settings":
                if (args.Length >= 3 && string.Equals(args[2], "open", StringComparison.OrdinalIgnoreCase))
                {
                    settings.SetOpen(true);
                }
                else if (args.Length >= 3 && string.Equals(args[2], "close", StringComparison.OrdinalIgnoreCase))
                {
                    settings.SetOpen(false);
                }
                else if (args.Length >= 5 && string.Equals(args[2], "set", StringComparison.OrdinalIgnoreCase))
                {
                    bool ok = settings.TrySetById(args[3], args[4], out var err);
                    LogUx($"[ux] probe.settingsSet id={args[3]} value={args[4]} ok={ok} err={err} label={settings.ReadValueLabel(args[3])} lang={localization.ActiveLanguage}");
                }
                break;
            case "chat":
                if (args.Length >= 3)
                {
                    string action = args[2].ToLowerInvariant();
                    string rest = args.Length >= 4 ? string.Join(" ", args, 3, args.Length - 3) : "";
                    switch (action)
                    {
                        case "set":
                            chatEnhancer.ProbeSetInput(rest);
                            break;
                        case "tab":
                            chatEnhancer.ProbeTab();
                            break;
                        case "up":
                            chatEnhancer.ProbeUp();
                            break;
                        case "down":
                            chatEnhancer.ProbeDown();
                            break;
                        case "record":
                            chatEnhancer.ProbeRecordSubmit(rest);
                            break;
                    }
                    LogUx($"[ux] probe.chat action={action} input='{chatEnhancer.CurrentInput}' ghost='{chatEnhancer.CurrentGhost}' hist={chatEnhancer.HistoryCount}");
                }
                break;
            case "locator":
                locator.Sample();
                LogUx($"[ux] probe.locator suppressed='{locator.LastSuppressionReason}' offscreen={locator.LastOffscreenCount} offscreenDetail='{locator.LastOffscreenSummary}'");
                break;
            case "diag":
                if (args.Length >= 3 && string.Equals(args[2], "export", StringComparison.OrdinalIgnoreCase))
                {
                    string p = diagnostics.ExportReport();
                    LogUx($"[ux] probe.diagExport ok={p.Length > 0} path={p}");
                }
                else if (args.Length >= 3 && string.Equals(args[2], "lock-and-recover", StringComparison.OrdinalIgnoreCase))
                {
                    var hero = HeroController.UnsafeInstance;
                    if (hero != null)
                    {
                        hero.RelinquishControl();
                        hero.IgnoreInput();
                        HeroBox.Inactive = true;
                    }
                    var before = diagnostics.BuildSnapshot();
                    bool ok = diagnostics.RecoverTransientState();
                    var after = diagnostics.BuildSnapshot();
                    LogUx($"[ux] probe.diagRecover ok={ok} beforeRisks={string.Join(",", before.RiskCodes())} afterRisks={string.Join(",", after.RiskCodes())} canInput={after.HeroCanInput}");
                }
                else if (args.Length >= 3 && string.Equals(args[2], "toggle", StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.TogglePanel();
                }
                break;
            case "emergency":
                bool started = diagnostics.RequestEmergencyBenchRecovery();
                LogUx($"[ux] probe.emergency started={started}");
                break;
            case "host-prompt":
                if (hostLaunchPrompt == null) break;
                string hpSub = args.Length >= 3 ? args[2].ToLowerInvariant() : "status";
                switch (hpSub)
                {
                    case "open":
                        lastHostPromptProbeResult = "pending";
                        hostLaunchPrompt.ProbeOpen(
                            onConfirmed: () => { lastHostPromptProbeResult = "confirmed"; LogUx("[ux] probe.hostPrompt callback=confirmed"); },
                            onCancelled: () => { lastHostPromptProbeResult = "cancelled"; LogUx("[ux] probe.hostPrompt callback=cancelled"); });
                        LogUx($"[ux] probe.hostPrompt open={settings.IsHostLaunchPromptOpen} result={lastHostPromptProbeResult}");
                        break;
                    case "confirm":
                        settings.ConfirmHostLaunchPrompt();
                        LogUx($"[ux] probe.hostPrompt open={settings.IsHostLaunchPromptOpen} result={lastHostPromptProbeResult}");
                        break;
                    case "cancel":
                        settings.CancelHostLaunchPrompt();
                        LogUx($"[ux] probe.hostPrompt open={settings.IsHostLaunchPromptOpen} result={lastHostPromptProbeResult}");
                        break;
                    default:
                        LogUx($"[ux] probe.hostPrompt armed={hostLaunchPrompt.IsArmed} active={hostLaunchPrompt.IsPromptActive} uiOpen={settings.IsHostLaunchPromptOpen} result={lastHostPromptProbeResult}");
                        break;
                }
                break;
            case "lan":
                if (lanMenu == null) break;
                string lanSub = args.Length >= 3 ? args[2].ToLowerInvariant() : "status";
                switch (lanSub)
                {
                    case "open":
                        lanMenu.ProbeOpen();
                        LogUx($"[ux] probe.lan installed={lanMenu.IsInstalled} open={lanMenu.IsOpen} steamVisible={lanMenu.IsSteamEntryVisible} nativeMenu={lanMenu.IsShowingNativeSsmpMenu} button=\"{lanMenu.ReadMainMenuButtonLabel()}\"");
                        break;
                    case "close":
                        lanMenu.ProbeClose();
                        LogUx($"[ux] probe.lan installed={lanMenu.IsInstalled} open={lanMenu.IsOpen} steamVisible={lanMenu.IsSteamEntryVisible} nativeMenu={lanMenu.IsShowingNativeSsmpMenu}");
                        break;
                    case "steam-open":
                        bool steamOk = lanMenu.TryOpenExperimentalSsmpMenu();
                        LogUx($"[ux] probe.lanSteam ok={steamOk} steamVisible={lanMenu.IsSteamEntryVisible} nativeMenu={lanMenu.IsShowingNativeSsmpMenu}");
                        break;
                    default:
                        LogUx($"[ux] probe.lan installed={lanMenu.IsInstalled} open={lanMenu.IsOpen} steamVisible={lanMenu.IsSteamEntryVisible} nativeMenu={lanMenu.IsShowingNativeSsmpMenu} locked={IsConnectedOrHosting()} serverRunning={RoomPlugin.Server?.Api?.NetServer.IsStarted == true} rankingActive={RoomPlugin.Server?.RankingEnabled == true} button=\"{lanMenu.ReadMainMenuButtonLabel()}\"");
                        break;
                }
                break;
        }
    }

    internal string ActiveLanguageCode => localization?.ActiveLanguage ?? "ZH";
    internal bool IsChatInputOpen => IsChatOpen();
    internal bool IsSettingsOpen => settings?.IsOpen == true;
    internal bool IsLanMenuOpen => lanMenu?.IsOpen == true;
    internal bool IsEmergencyRecoveryActive => diagnostics?.EmergencyActive == true;
    internal Font? ResolveUiFont(bool isTitle = false) => localization?.ResolveUiFont(isTitle);
    internal Font? ResolveCjkFallbackFont() => localization?.ResolveCjkFallbackFont();
    internal string Translate(string zh) => localization?.T(zh) ?? zh;
    internal string TranslateFormat(string zh, params object[] args) =>
        localization?.Tf(zh, args) ?? string.Format(System.Globalization.CultureInfo.InvariantCulture, zh, args);
    internal string FormatSceneLocation(string scene) => localization?.FormatSceneLocation(scene) ?? scene;
    internal bool IsSkinManagerOpen => settings?.IsSkinManagerOpen == true;
    internal void SetSkinManagerOpen(bool show) => settings?.SetSkinManagerOpen(show);
    internal void ToggleSkinManager() => settings?.ToggleSkinManager();

    private bool IsConnectedOrHosting() =>
        addon?.Api?.NetClient.IsConnected == true ||
        RoomPlugin.Client?.IsConnected == true ||
        RoomPlugin.Server?.Api?.NetServer.IsStarted == true ||
        Scaling.HealthScalingPlugin.Server?.IsRunning == true ||
        Targeting.TargetingPlugin.Server?.IsRunning == true ||
        Spectate.SpectatePlugin.Server?.IsRunning == true ||
        Rescue.RescuePlugin.Server?.IsRunning == true;

    private bool IsChatOpen() =>
        addon?.Api?.UiManager?.ChatBox?.IsOpen == true ||
        RoomPlugin.Client?.Api?.UiManager?.ChatBox?.IsOpen == true;

    private void LogUx(string message)
    {
        Logger.LogInfo($"{TestRuntime.LogPrefix()} {message}");
        ProbePlugin.Instance?.RecordExternalLog("ux", message);
    }
}

internal sealed class UxClientAddon : ClientAddon
{
    private readonly UxPlugin plugin;

    internal IClientApi? Api { get; private set; }

    protected override string Name => "SilkConnectUx";
    protected override string Version => "1";
    public override bool NeedsNetwork => false;
    public override uint ApiVersion => 1;

    internal UxClientAddon(UxPlugin plugin) => this.plugin = plugin;

    public override void Initialize(IClientApi clientApi)
    {
        Api = clientApi;
        clientApi.CommandManager.RegisterCommand(new SettingsCommand(plugin, clientApi));
        clientApi.CommandManager.RegisterCommand(new DebugCommand(plugin, clientApi));
        if (TestRuntime.IsRoomTest)
            clientApi.CommandManager.RegisterCommand(new ProbeCommand(plugin));
        plugin.OnClientApiReady(clientApi);
    }

    private sealed class SettingsCommand : IClientCommand
    {
        private readonly UxPlugin plugin;
        private readonly IClientApi api;
        internal SettingsCommand(UxPlugin plugin, IClientApi api) => (this.plugin, this.api) = (plugin, api);
        public string Trigger => "/scsettings";
        public string[] Aliases => new[] { "/scmenu" };
        public void Execute(string[] arguments) => plugin.HandleSettingsCommand(arguments, api);
    }

    private sealed class DebugCommand : IClientCommand
    {
        private readonly UxPlugin plugin;
        private readonly IClientApi api;
        internal DebugCommand(UxPlugin plugin, IClientApi api) => (this.plugin, this.api) = (plugin, api);
        public string Trigger => "/scdebug";
        public string[] Aliases => new[] { "/sc_debug" };
        public void Execute(string[] arguments) => plugin.HandleDebugCommand(arguments, api);
    }

    private sealed class ProbeCommand : IClientCommand
    {
        private readonly UxPlugin plugin;
        internal ProbeCommand(UxPlugin plugin) => this.plugin = plugin;
        public string Trigger => "/scux";
        public string[] Aliases => Array.Empty<string>();
        public void Execute(string[] arguments) => plugin.HandleTestProbeCommand(arguments);
    }
}
#endif
