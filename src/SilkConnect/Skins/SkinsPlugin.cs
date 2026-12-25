#if WITH_SSMP
// Standalone BepInEx plugin entry for SilkConnect Skin Manager:
// - Discovers Silksong SSCustomizer skin packs directly from folders & .zip archives
//   (auto-unwraps nested download folders, rejects draft backups, normalizes sactx hashes)
// - Frame-sliced, reversible TK2D hot-swapping + optional local Full-Theme mode (HUD/Texture2D/Boss)
// - Multiplayer per-player independent skins matched automatically by core-atlas SHA-256 fingerprint
// - Embedded HC-style Skin Manager subpage directly inside SilkConnect Mod Config (F8 / /scsettings / /scskin),
//   leaving all global hotkeys untouched and enabling teammate skin display by default.
//
// Strictly isolated in src/SilkConnect/Skins/* with dedicated SSMP addon ("SilkConnectSkins"),
// zero conflict with Combat/*, Room/*, Progress/*, or Rescue/*.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using SSMP.Api.Client;
using SSMP.Api.Command.Client;
using SSMP.Api.Server;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Skins;

[BepInPlugin("org.silkconnect.skins", "SilkConnect Skins", "0.1.0")]
[BepInDependency("ssmp")]
public sealed class SkinsPlugin : BaseUnityPlugin
{
    internal static SkinsPlugin? Instance { get; private set; }

    private ConfigEntry<string>? selectedSkinConfig;
    private ConfigEntry<bool>? showTeammateSkinsConfig;
    private ConfigEntry<bool>? fullThemeConfig;
    private ConfigEntry<string>? extraScanPathsConfig;

    private SkinRuntimeEngine? engine;
    private SkinSyncServer? server;
    private SkinSyncClient? client;
    private SkinManagerOverlay? embeddedView;

    private List<SkinPackMetadata> catalog = new();
    private bool initialScanDone;
    private bool commandsRegistered;
    private bool pendingInitialApply;
    private float nextHeroWatch;
    private int lastHeroInstanceId;

    internal string DefaultSkinsFolder { get; private set; } = "";
    internal bool ShowTeammateSkins => showTeammateSkinsConfig?.Value ?? true;
    internal bool FullThemeEnabled => fullThemeConfig?.Value ?? false;
    internal string SavedSkinId => selectedSkinConfig?.Value ?? "";
    internal IReadOnlyList<SkinPackMetadata> Catalog => catalog;
    internal SkinPackMetadata? ActiveLocalPack => engine?.ActiveLocalPack;
    internal bool IsLoading => engine?.IsLoading ?? false;
    internal string LoadingStatus => engine?.LoadingStatus ?? "";
    internal bool IsConnected => client?.IsConnected ?? false;

    private void Awake()
    {
        Instance = this;

        DefaultSkinsFolder = Path.Combine(Paths.PluginPath, "SilkConnect", "Skins");
        EnsureDefaultSkinFolder();

        selectedSkinConfig = Config.Bind("Skins", "SelectedSkin", "",
            "Selected local skin pack ID or display name (empty = native Hornet default).");
        showTeammateSkinsConfig = Config.Bind("Skins", "ShowTeammateSkins", true,
            "Show teammates' custom skins when matching skin packs are installed locally. Enabled by default.");
        fullThemeConfig = Config.Bind("Skins", "FullThemeEnabled", false,
            "Local-only full theme mode: also apply HUD, Texture2D, and world/Boss overrides lazily. Does not affect teammates.");
        extraScanPathsConfig = Config.Bind("Skins", "ExtraScanPaths", "",
            "Optional semicolon-separated extra folders or .zip files to scan for skins.");

        showTeammateSkinsConfig.SettingChanged += (_, _) =>
        {
            client?.RefreshTeammateSkinVisibility();
            LogSkins($"[skins] teammates.visibility show={ShowTeammateSkins}");
        };

        fullThemeConfig.SettingChanged += (_, _) =>
        {
            if (engine != null)
            {
                engine.SetLocalSkin(engine.ActiveLocalPack, FullThemeEnabled);
            }
        };

        int textureBudgetMiB = Config.Bind("Skins", "TextureBudgetMiB", 1024,
            "Estimated skin texture and decode budget in MiB, including readable theme backups. Read at startup.").Value;
        engine = new SkinRuntimeEngine(this, LogSkins, textureBudgetMiB);
        server = new SkinSyncServer(LogSkins);
        client = new SkinSyncClient(LogSkins, this, engine, () => catalog);
        embeddedView = new SkinManagerOverlay(
            this,
            engine,
            () => catalog,
            () => client != null ? client.SnapshotPeers() : Array.Empty<RemotePeerSkinState>());

        ServerAddon.RegisterAddon(server);
        ClientAddon.RegisterAddon(client);

        SceneManager.sceneLoaded += OnSceneLoaded;

        EnsureInitialScan();
        pendingInitialApply = !string.IsNullOrWhiteSpace(selectedSkinConfig.Value);

        LogSkins($"[skins] ready packs={catalog.Count} selected=\"{selectedSkinConfig.Value}\" showTeammates={ShowTeammateSkins} fullTheme={FullThemeEnabled}");
    }

    private void Update()
    {
        server?.Tick();
        client?.Tick();

        if (Time.unscaledTime >= nextHeroWatch)
        {
            nextHeroWatch = Time.unscaledTime + 0.4f;
            var hero = HeroController.instance;
            if (hero != null)
            {
                int heroId = hero.GetInstanceID();
                if (heroId != lastHeroInstanceId)
                {
                    lastHeroInstanceId = heroId;
                    if (pendingInitialApply || engine?.ActiveLocalPack != null)
                    {
                        pendingInitialApply = false;
                        ApplySavedSkinIfPresent();
                    }
                }
            }
        }
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (engine != null && engine.ActiveLocalPack != null)
        {
            engine.RefreshLocalForCurrentScene();
        }
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        embeddedView?.Dispose();
        client?.Dispose();
        engine?.Dispose();
        if (ReferenceEquals(Instance, this)) Instance = null;
    }

    internal Ux.NativeMenuScreenEntry? PrepareNativeManager(Action onBack)
    {
        EnsureInitialScan();
        return embeddedView?.PrepareNativeScreen(onBack);
    }

    internal void OnEmbeddedManagerOpened()
    {
        EnsureInitialScan();
        embeddedView?.ResetTransientState();
    }

    internal MenuScreen? NativeManagerScreen => embeddedView?.NativeScreen;

    internal void OpenManagerUi() => Ux.UxPlugin.Instance?.SetSkinManagerOpen(true);
    internal void ToggleManagerUi() => Ux.UxPlugin.Instance?.ToggleSkinManager();

    internal IReadOnlyList<RemotePeerSkinState> SnapshotPeers() =>
        client != null ? client.SnapshotPeers() : Array.Empty<RemotePeerSkinState>();

    internal void EnsureInitialScan()
    {
        if (initialScanDone) return;
        RescanSkins();
    }

    internal void RescanSkins()
    {
        initialScanDone = true;
        var roots = BuildScanRoots();
        catalog = SkinCatalogRules.DiscoverFromRoots(roots);
        LogSkins($"[skins] scan.done roots={roots.Count} packs={catalog.Count}");
        client?.ReResolveAllPeers();
    }

    internal bool SelectLocalSkin(string? idOrName)
    {
        EnsureInitialScan();
        string target = (idOrName ?? "").Trim();
        if (target.Length == 0 ||
            string.Equals(target, "default", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(target, "off", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(target, "none", StringComparison.OrdinalIgnoreCase))
        {
            if (selectedSkinConfig != null)
            {
                selectedSkinConfig.Value = "";
                Config.Save();
            }
            engine?.SetLocalSkin(null, FullThemeEnabled);
            client?.AnnounceLocalSkin();
            return true;
        }

        var found = FindPackByQuery(target);
        if (found == null) return false;

        if (selectedSkinConfig != null)
        {
            selectedSkinConfig.Value = found.Id;
            Config.Save();
        }
        engine?.SetLocalSkin(found, FullThemeEnabled);
        client?.AnnounceLocalSkin();
        return true;
    }

    internal void SetShowTeammateSkins(bool enabled)
    {
        if (showTeammateSkinsConfig == null) return;
        bool changed = showTeammateSkinsConfig.Value != enabled;
        showTeammateSkinsConfig.Value = enabled;
        Config.Save();
        if (!changed)
        {
            client?.RefreshTeammateSkinVisibility();
        }
    }

    internal void SetFullThemeEnabled(bool enabled)
    {
        if (fullThemeConfig == null) return;
        fullThemeConfig.Value = enabled;
        Config.Save();
        if (engine != null && engine.ActiveLocalPack != null)
        {
            engine.SetLocalSkin(engine.ActiveLocalPack, enabled);
        }
    }

    // HC SkinLibraryMenu selector semantics: index 0 = native default, 1..N = discovered packs.
    // Stepping skips unreadable packs in the chosen direction so a bad file never traps the selector.
    internal bool TryCycleLocalSkin(int direction, out string? skippedName)
    {
        skippedName = null;
        EnsureInitialScan();
        int total = catalog.Count + 1;
        if (total <= 1) return false;

        int current = GetCurrentSkinChoiceIndex();
        int step = direction < 0 ? -1 : 1;
        int candidate = (current + step + total) % total;

        while (candidate != current)
        {
            if (candidate == 0)
            {
                SelectLocalSkin("");
                return true;
            }
            var pack = catalog[candidate - 1];
            if (CanReadPrimaryAtlas(pack))
            {
                SelectLocalSkin(pack.Id);
                return true;
            }
            skippedName ??= pack.DisplayName;
            candidate = (candidate + step + total) % total;
        }
        return false;
    }

    internal int GetCurrentSkinChoiceIndex()
    {
        var active = engine?.ActiveLocalPack;
        if (active == null) return 0;
        for (int i = 0; i < catalog.Count; i++)
        {
            if (string.Equals(catalog[i].Id, active.Id, StringComparison.OrdinalIgnoreCase))
                return i + 1;
        }
        return 0;
    }

    internal bool TryOpenSkinFolder(out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(DefaultSkinsFolder);
            if (TestRuntime.IsRoomTest) return true;
            if (SystemInfo.operatingSystemFamily == OperatingSystemFamily.Windows)
            {
                using var process = Process.Start(new ProcessStartInfo(DefaultSkinsFolder) { UseShellExecute = true });
            }
            else
            {
                Application.OpenURL(new Uri(DefaultSkinsFolder + Path.DirectorySeparatorChar).AbsoluteUri);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            LogSkins($"[skins] openFolder.failed error={ex.GetType().Name}:{ex.Message}");
            return false;
        }
    }

    private static bool CanReadPrimaryAtlas(SkinPackMetadata pack)
    {
        try
        {
            if (!pack.Collections.TryGetValue("Knight", out var atlases) || atlases.Count == 0)
                return pack.Collections.Count > 0;
            var bytes = pack.ReadBytes(atlases[0]);
            return bytes != null && SkinCatalogRules.TryReadPngDimensions(bytes, out int w, out int h) && w > 0 && h > 0;
        }
        catch
        {
            return false;
        }
    }

    private void ApplySavedSkinIfPresent()
    {
        string saved = selectedSkinConfig?.Value ?? "";
        if (string.IsNullOrWhiteSpace(saved)) return;
        var pack = FindPackByQuery(saved);
        if (pack != null)
        {
            engine?.SetLocalSkin(pack, FullThemeEnabled);
            client?.AnnounceLocalSkin();
        }
    }

    private SkinPackMetadata? FindPackByQuery(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        string q = query.Trim();

        // Exact ID or DisplayName or Fingerprint
        foreach (var p in catalog)
        {
            if (string.Equals(p.Id, q, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.DisplayName, q, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Fingerprint, q, StringComparison.OrdinalIgnoreCase))
            {
                return p;
            }
        }

        // Prefix or substring match (convenient for /scskin set 吸血鬼 or /scskin set Pure)
        string normQ = SkinCatalogRules.NormalizeSkinDisplayName(q);
        foreach (var p in catalog)
        {
            if (p.DisplayName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                (normQ.Length > 0 && SkinCatalogRules.NormalizeSkinDisplayName(p.DisplayName).IndexOf(normQ, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return p;
            }
        }
        return null;
    }

    private List<string> BuildScanRoots()
    {
        var roots = new List<string>();
        void AddPath(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            string trimmed = p!.Trim().Trim('"');
            if (trimmed.Length > 0 && !roots.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                roots.Add(trimmed);
        }

        // In isolated room tests, allow pointing directly at read-only test roots without copying large archives.
        if (TestRuntime.IsRoomTest)
        {
            string? cliRoots = TestRuntime.GetArgumentValue("--silkconnect-skin-roots");
            if (!string.IsNullOrWhiteSpace(cliRoots))
            {
                foreach (var part in cliRoots!.Split(';')) AddPath(part);
                return roots;
            }
        }

        AddPath(DefaultSkinsFolder);
        AddPath(Path.Combine(Application.dataPath, "Mods", "Customizer"));
        AddPath(Path.Combine(Paths.PluginPath, "Customizer", "Skins"));
        AddPath(Path.Combine(Paths.PluginPath, "SSCustomizer", "Skins"));
        AddPath(Path.Combine(Paths.PluginPath, "SilksongCustomizer", "Skins"));

        string extra = extraScanPathsConfig?.Value ?? "";
        if (!string.IsNullOrWhiteSpace(extra))
        {
            foreach (var part in extra.Split(';')) AddPath(part);
        }
        return roots;
    }

    private void EnsureDefaultSkinFolder()
    {
        try
        {
            if (!Directory.Exists(DefaultSkinsFolder))
                Directory.CreateDirectory(DefaultSkinsFolder);
            string readme = Path.Combine(DefaultSkinsFolder, "README.txt");
            if (!File.Exists(readme))
            {
                File.WriteAllText(readme,
                    "SilkConnect Skin Manager\r\n" +
                    "Drop Silksong Customizer (SSCustomizer) skin folders or .zip archives directly into this folder.\r\n" +
                    "Open SilkConnect Mod Settings (F8 or /scsettings) -> Skin Manager (or run /scskin in chat) to switch skins in-game without restarting.\r\n" +
                    "Multiplayer peers wearing different skins are automatically matched by core atlas fingerprint.\r\n");
            }
        }
        catch
        {
            // Ignore read-only environments cleanly.
        }
    }

    internal void RegisterClientCommands(IClientApi api)
    {
        if (commandsRegistered) return;
        commandsRegistered = true;

        api.CommandManager.RegisterCommand(new SkinCommand(this, api));
        if (TestRuntime.IsRoomTest)
        {
            api.CommandManager.RegisterCommand(new SkinProbeCommand(this));
        }
    }

    internal void HandleSkinCommand(string[] args, IClientApi api)
    {
        if (args.Length < 2 || string.Equals(args[1], "show", StringComparison.OrdinalIgnoreCase))
        {
            ToggleManagerUi();
            return;
        }

        string sub = args[1].ToLowerInvariant();
        switch (sub)
        {
            case "list":
                EnsureInitialScan();
                if (catalog.Count == 0)
                {
                    api.UiManager.ChatBox.AddMessage($"SilkConnect: 暂未找到皮肤包（目录：{DefaultSkinsFolder}）");
                }
                else
                {
                    string names = string.Join(", ", catalog.Select(p => p.DisplayName));
                    api.UiManager.ChatBox.AddMessage($"SilkConnect: 已找到 {catalog.Count} 套皮肤：{names}");
                }
                break;

            case "default":
            case "off":
            case "reset":
                SelectLocalSkin("");
                api.UiManager.ChatBox.AddMessage("SilkConnect: 已恢复原版大黄蜂皮肤");
                break;

            case "rescan":
                RescanSkins();
                api.UiManager.ChatBox.AddMessage($"SilkConnect: 已重新扫描，找到 {catalog.Count} 套皮肤");
                break;

            case "teammates":
            case "peers":
                bool nextPeers = args.Length >= 3
                    ? string.Equals(args[2], "on", StringComparison.OrdinalIgnoreCase) || string.Equals(args[2], "true", StringComparison.OrdinalIgnoreCase)
                    : !ShowTeammateSkins;
                SetShowTeammateSkins(nextPeers);
                api.UiManager.ChatBox.AddMessage(nextPeers
                    ? "SilkConnect: 已开启显示队友皮肤"
                    : "SilkConnect: 已关闭显示队友皮肤（队友均显示原版）");
                break;

            case "fulltheme":
                bool nextFt = args.Length >= 3
                    ? string.Equals(args[2], "on", StringComparison.OrdinalIgnoreCase) || string.Equals(args[2], "true", StringComparison.OrdinalIgnoreCase)
                    : !FullThemeEnabled;
                SetFullThemeEnabled(nextFt);
                api.UiManager.ChatBox.AddMessage(nextFt
                    ? "SilkConnect: 本机完整主题模式已开启"
                    : "SilkConnect: 本机完整主题模式已关闭（仅角色核心）");
                break;

            case "set":
                if (args.Length < 3)
                {
                    api.UiManager.ChatBox.AddMessage("SilkConnect: 用法 /scskin set <皮肤名>");
                    return;
                }
                string query = string.Join(" ", args, 2, args.Length - 2);
                if (SelectLocalSkin(query))
                {
                    api.UiManager.ChatBox.AddMessage($"SilkConnect: 正在应用皮肤「{engine?.ActiveLocalPack?.DisplayName ?? "原版"}」");
                }
                else
                {
                    api.UiManager.ChatBox.AddMessage($"SilkConnect: 未找到皮肤「{query}」，可用 /scskin list 查看");
                }
                break;

            default:
                // Allow direct "/scskin <name>" shorthand
                string direct = string.Join(" ", args, 1, args.Length - 1);
                if (SelectLocalSkin(direct))
                {
                    api.UiManager.ChatBox.AddMessage($"SilkConnect: 正在应用皮肤「{engine?.ActiveLocalPack?.DisplayName ?? "原版"}」");
                }
                else
                {
                    api.UiManager.ChatBox.AddMessage("SilkConnect: 用法 /scskin [show|list|default|set <皮肤名>|rescan|teammates on|off|fulltheme on|off]");
                }
                break;
        }
    }

    internal void HandleProbeCommand(string[] args)
    {
        if (!TestRuntime.IsRoomTest || engine == null || client == null) return;
        string sub = args.Length >= 2 ? args[1].ToLowerInvariant() : "status";
        switch (sub)
        {
            case "status":
            {
                engine.TryReadLocalKnightTextureName(out var localTex);
                var peers = client.SnapshotPeers();
                string remoteTex = "";
                string peerSummary = "none";
                if (peers.Count > 0)
                {
                    var p0 = peers[0];
                    var container = client.FindPlayerContainer(p0.PlayerId);
                    engine.TryReadRemoteKnightTextureName(container, out remoteTex);
                    peerSummary = $"{p0.PlayerId}:{p0.AdvertisedName}:{p0.AdvertisedFingerprint}->{(p0.MatchedPack?.DisplayName ?? "Default")}";
                }
                bool uiOpen = Ux.UxPlugin.Instance?.IsSkinManagerOpen == true;
                LogSkins(
                    $"[skins] probe.status packs={catalog.Count} active=\"{engine.ActiveLocalPack?.DisplayName ?? "Default"}\" " +
                    $"activeFp={engine.ActiveLocalPack?.Fingerprint ?? "none"} loading={engine.IsLoading} " +
                    $"showTeammates={ShowTeammateSkins} fullTheme={FullThemeEnabled} localCols={engine.LocalAppliedCollections} cache={engine.CachedPackCount} " +
                    $"localTex=\"{localTex}\" remoteTex=\"{remoteTex}\" peer=\"{peerSummary}\" uiOpen={uiOpen} {engine.TextureStatus()}");
                break;
            }
            case "select":
            {
                string query = args.Length >= 3 ? string.Join(" ", args, 2, args.Length - 2).Replace('_', ' ') : "";
                bool ok = SelectLocalSkin(query);
                LogSkins($"[skins] probe.select query=\"{query}\" ok={ok} active=\"{engine.ActiveLocalPack?.DisplayName ?? "Default"}\" fp={engine.ActiveLocalPack?.Fingerprint ?? "none"}");
                break;
            }
            case "default":
            {
                SelectLocalSkin("");
                LogSkins("[skins] probe.default ok=True");
                break;
            }
            case "rescan":
            {
                RescanSkins();
                LogSkins($"[skins] probe.rescan packs={catalog.Count}");
                break;
            }
            case "teammates":
            {
                bool enable = args.Length < 3 || string.Equals(args[2], "on", StringComparison.OrdinalIgnoreCase) || string.Equals(args[2], "true", StringComparison.OrdinalIgnoreCase);
                SetShowTeammateSkins(enable);
                LogSkins($"[skins] probe.teammates show={ShowTeammateSkins}");
                break;
            }
            case "ui":
            {
                bool show = args.Length >= 3 && string.Equals(args[2], "open", StringComparison.OrdinalIgnoreCase);
                Ux.UxPlugin.Instance?.SetSkinManagerOpen(show);
                Ux.SilksongUiTheme.RefreshNativeAssets();
                string titleFont = Ux.UxPlugin.Instance?.ResolveUiFont(true)?.name ?? "none";
                string bodyFont = Ux.UxPlugin.Instance?.ResolveUiFont(false)?.name ?? "none";
                LogSkins(
                    $"[skins] probe.ui open={Ux.UxPlugin.Instance?.IsSkinManagerOpen == true} " +
                    $"nativeFleur={Ux.SilksongUiTheme.HasNativeFleur} nativeCursor={Ux.SilksongUiTheme.HasNativeCursor} " +
                    $"nativeAudio={Ux.SilksongUiTheme.HasAudioPlayer} titleFont=\"{titleFont}\" bodyFont=\"{bodyFont}\"");
                break;
            }
        }
    }

    private void LogSkins(string message)
    {
        Logger.LogInfo($"{TestRuntime.LogPrefix()} {message}");
        ProbePlugin.Instance?.RecordExternalLog("skins", message);
    }

    private sealed class SkinCommand : IClientCommand
    {
        private readonly SkinsPlugin owner;
        private readonly IClientApi api;
        public string Trigger => "/scskin";
        public string[] Aliases => new[] { "/scskins" };
        internal SkinCommand(SkinsPlugin owner, IClientApi api) { this.owner = owner; this.api = api; }
        public void Execute(string[] arguments) => owner.HandleSkinCommand(arguments, api);
    }

    private sealed class SkinProbeCommand : IClientCommand
    {
        private readonly SkinsPlugin owner;
        public string Trigger => "/scskinprobe";
        public string[] Aliases => Array.Empty<string>();
        internal SkinProbeCommand(SkinsPlugin owner) { this.owner = owner; }
        public void Execute(string[] arguments) => owner.HandleProbeCommand(arguments);
    }
}
#endif
