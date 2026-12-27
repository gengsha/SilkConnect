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

[BepInPlugin("org.silkconnect.skins", "SilkConnect Skins", PluginVersion.Current)]
[BepInDependency("ssmp")]
public sealed class SkinsPlugin : BaseUnityPlugin
{
    internal static SkinsPlugin? Instance { get; private set; }

    private ConfigEntry<string>? selectedSkinConfig;
    private ConfigEntry<bool>? showTeammateSkinsConfig;
    private ConfigEntry<bool>? shareMySkinConfig;
    private ConfigEntry<bool>? fullThemeConfig;
    private ConfigEntry<string>? extraScanPathsConfig;

    private SkinRuntimeEngine? engine;
    private SkinSyncServer? server;
    private SkinSyncClient? client;
    private SkinManagerOverlay? embeddedView;

    private List<SkinPackMetadata> catalog = new();
    private bool initialScanDone;
    private bool commandsRegistered;
    private Action? pendingInitialApply;
    private bool restoringSelection;
    private float nextHeroWatch;
    private int lastHeroInstanceId;
    private const string ScanIncomplete = "扫描未完成，请检查皮肤包后重试。";
    private const string ScanVerifying = "正在验证皮肤，请稍候。";
    internal SkinSelection Selection { get; } = new();
    internal bool SelectionFailed { get; private set; }
    private int selectionWrites;

    internal string DefaultSkinsFolder { get; private set; } = "";
    internal bool ShowTeammateSkins => showTeammateSkinsConfig?.Value ?? true;
    internal bool ShareMySkin => shareMySkinConfig?.Value ?? true;
    internal bool FullThemeEnabled => fullThemeConfig?.Value ?? false;
    internal string SavedSkinId => selectedSkinConfig?.Value ?? "";
    internal IReadOnlyList<SkinPackMetadata> Catalog => catalog;
    internal SkinPackMetadata? ActiveLocalPack => engine?.ActiveLocalPack;
    internal bool IsLoading => engine?.IsLoading ?? false;
    internal bool IsConnected => client?.IsConnected ?? false;
    internal string LastScanNotice { get; private set; } = "";

    private void Awake()
    {
        Instance = this;

        DefaultSkinsFolder = Path.Combine(Paths.PluginPath, "SilkConnect", "Skins");
        EnsureDefaultSkinFolder();

        selectedSkinConfig = Config.Bind("Skins", "SelectedSkin", "",
            "Selected local skin pack ID or display name (empty = native Hornet default).");
        showTeammateSkinsConfig = Config.Bind("Skins", "ShowTeammateSkins", true,
            "Show teammates' custom skins when matching skin packs are installed locally. Enabled by default.");
        shareMySkinConfig = Config.Bind("Skins", "ShareMySkin", true,
            "Allow teammates to display my matched custom skin. Does not change my local appearance.");
        fullThemeConfig = Config.Bind("Skins", "FullThemeEnabled", false,
            "Local-only full theme mode: also apply HUD, Texture2D, and world/Boss overrides lazily. Does not affect teammates.");
        extraScanPathsConfig = Config.Bind("Skins", "ExtraScanPaths", "",
            "Optional semicolon-separated extra folders or .zip files to scan for skins.");

        showTeammateSkinsConfig.SettingChanged += (_, _) =>
        {
            client?.RefreshTeammateSkinVisibility();
            LogSkins($"[skins] teammates.visibility show={ShowTeammateSkins}");
        };

        shareMySkinConfig.SettingChanged += (_, _) =>
        {
            client?.AnnounceLocalSkin();
            LogSkins($"[skins] share.visibility share={ShareMySkin}");
        };

        fullThemeConfig.SettingChanged += (_, _) =>
        {
            if (engine != null)
            {
                if (engine.IsStaging || pendingInitialApply != null) RescanSkins();
                else engine.SetLocalSkin(engine.ActiveLocalPack, FullThemeEnabled);
            }
        };

        int textureBudgetMiB = Config.Bind("Skins", "TextureBudgetMiB", 1024,
            "Estimated skin texture and decode budget in MiB, including readable theme backups. Read at startup.").Value;
        if (TestRuntime.IsRoomTest && int.TryParse(TestRuntime.GetArgumentValue("--silkconnect-skin-budget-mib"), out int testBudget)
            && testBudget is >= 1 and <= 4096) textureBudgetMiB = testBudget;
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

        LogSkins($"[skins] ready packs={catalog.Count} selected=\"{selectedSkinConfig.Value}\" showTeammates={ShowTeammateSkins} share={ShareMySkin} fullTheme={FullThemeEnabled}");
    }

    private void Update()
    {
        server?.Tick();
        client?.Tick();
        engine?.RetryDeferred();
        if (Selection.Pending) AdvanceSelection(false);
        if (restoringSelection && engine is { IsLoading: false })
        {
            restoringSelection = false;
            engine.ReleasePreviewFallback();
            if (!engine.LocalUsable)
            {
                // No cached rollback and the old source is no longer usable.
                // Keep the saved ID for a later retry, but withdraw the skin.
                engine.SetLocalSkin(null, FullThemeEnabled);
                Selection.Reset(null);
                SelectionFailed = false;
                LastScanNotice = ScanIncomplete;
                client?.AnnounceLocalSkin();
            }
        }

        if (Time.unscaledTime >= nextHeroWatch)
        {
            nextHeroWatch = Time.unscaledTime + 0.4f;
            var hero = HeroController.instance;
            if (hero != null)
            {
                int heroId = hero.GetInstanceID();
                if (heroId != lastHeroInstanceId || pendingInitialApply != null)
                {
                    lastHeroInstanceId = heroId;
                    if (pendingInitialApply is { } apply)
                    {
                        pendingInitialApply = null;
                        apply();
                    }
                    else if (!Selection.Pending && engine?.ActiveLocalPack != null) engine.RefreshLocalForCurrentScene();
                }
            }
        }
    }

    private void LateUpdate() => engine?.UpdateAvatarActions();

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
        if (engine == null) return;
        bool initialScan = !initialScanDone;
        var prior = Selection.Committed;
        string saved = SavedSkinId;
        initialScanDone = true;
        pendingInitialApply = null;
        restoringSelection = false;
        engine.CancelRescan();
        Selection.Reset(prior);
        SelectionFailed = false;
        LastScanNotice = "";
        embeddedView?.ResetTransientState();

        // Discovery runs on the game thread. The only asynchronous part is the
        // staged application, cancelled by the next browse, reset or scan.
        var roots = BuildScanRoots();
        var scan = SkinCatalogRules.Scan(roots, prior);
        var (result, replacement) = SkinCatalogRules.ResolveRescannedSelection(prior, saved, scan);
        if (initialScan) catalog = scan.Packs;

        void Finish(bool verified)
        {
            if (!verified)
            {
                if (engine.ActiveLocalPack != prior) RestoreCommittedSkin();
                else engine.ReleasePreviewFallback();
                LastScanNotice = ScanIncomplete;
                LogSkins($"[skins] scan.incomplete kept={catalog.Count} reason={scan.Error ?? "incomplete source or failed load"}");
                return;
            }
            if (replacement == null && engine.ActiveLocalPack != null) engine.SetLocalSkin(null, FullThemeEnabled);
            catalog = scan.Packs;
            Selection.Reset(replacement);
            engine.ReleasePreviewFallback();
            // On a cold start there is no original path to confirm that an
            // ambiguous saved selection was deleted. Leave it available for retry.
            if (prior != null || result != SkinRescanResult.Ambiguous) SaveSelectedSkin(replacement?.Id ?? "");
            LastScanNotice = result switch
            {
                SkinRescanResult.Removed => "当前皮肤已移除，已恢复原版外观。",
                SkinRescanResult.Ambiguous => "无法确认原皮肤，请重新选择。",
                _ when replacement != null && replacement.Id != saved => "已验证并更新当前皮肤。",
                _ => ""
            };
            LogSkins($"[skins] scan.done roots={roots.Count} packs={catalog.Count} result={result}");
            client?.ReResolveAllPeers();
            client?.AnnounceLocalSkin();
        }

        if (result == SkinRescanResult.Incomplete || replacement == null)
        {
            Finish(result != SkinRescanResult.Incomplete);
            return;
        }
        LastScanNotice = ScanVerifying;
        void Apply() => engine.StageRescan(replacement, FullThemeEnabled, Finish);
        if (initialScan || HeroController.instance == null) pendingInitialApply = Apply;
        else Apply();
    }

    private void SaveSelectedSkin(string id)
    {
        if (selectedSkinConfig == null) return;
        if (string.Equals(selectedSkinConfig.Value, id, StringComparison.Ordinal)) return;
        selectedSkinConfig.Value = id;
        selectionWrites++;
        if (!Config.SaveOnConfigSet) Config.Save();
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
            BeginSelection(null, true);
            return true;
        }
        var found = SkinCatalogRules.ResolveLocalSelection(catalog, target, allowPartialName: true);
        if (found == null || !CanReadPrimaryAtlas(found)) return false;
        BeginSelection(found, true);
        return true;
    }

    internal bool PreviewLocalSkin(string id)
    {
        var pack = id.Length == 0 ? null : SkinCatalogRules.ResolveLocalSelection(catalog, id);
        if (id.Length != 0 && (pack == null || !CanReadPrimaryAtlas(pack))) return false;
        BeginSelection(pack, false);
        return true;
    }

    private void BeginSelection(SkinPackMetadata? pack, bool immediate)
    {
        pendingInitialApply = null;
        restoringSelection = false;
        engine?.CancelRescan();
        engine?.KeepPreviewFallback(Selection.Committed);
        SelectionFailed = false;
        LastScanNotice = "";
        Selection.Browse(pack, Time.unscaledTimeAsDouble);
        if (engine?.ActiveLocalPack != pack) engine?.SetLocalSkin(pack, FullThemeEnabled);
        if (TestRuntime.IsRoomTest) LogSkins($"[skins] preview fp={pack?.Fingerprint ?? "none"} immediate={immediate} at={Time.unscaledTimeAsDouble:F4}");
        if (immediate) CommitPreviewSelection();
    }

    internal void CommitPreviewSelection() => AdvanceSelection(true);

    private void RestoreCommittedSkin()
    {
        restoringSelection = true;
        engine?.SetLocalSkin(Selection.Committed, FullThemeEnabled);
    }

    private void AdvanceSelection(bool flush)
    {
        if (engine == null || !Selection.Pending) return;
        var change = Selection.Advance(Time.unscaledTimeAsDouble, engine.ActiveLocalPack,
            engine.IsLoading, engine.LocalUsable, flush);
        if (change == SkinSelectionChange.Restore)
        {
            SelectionFailed = true;
            RestoreCommittedSkin();
            LogSkins("[skins] preview.failed restored previous selection");
            return;
        }
        if (change == SkinSelectionChange.None) return;
        engine.ReleasePreviewFallback();
        if (change == SkinSelectionChange.Commit)
        {
            SaveSelectedSkin(Selection.Committed?.Id ?? "");
            client?.AnnounceLocalSkin();
        }
        else if (change == SkinSelectionChange.Unchanged && Selection.Committed == null && flush)
            SaveSelectedSkin("");
    }

    internal void SetShowTeammateSkins(bool enabled)
    {
        if (showTeammateSkinsConfig == null) return;
        bool changed = showTeammateSkinsConfig.Value != enabled;
        showTeammateSkinsConfig.Value = enabled;
        if (changed && !Config.SaveOnConfigSet) Config.Save();
        if (!changed)
        {
            client?.RefreshTeammateSkinVisibility();
        }
    }

    internal void SetShareMySkin(bool enabled)
    {
        if (shareMySkinConfig == null || shareMySkinConfig.Value == enabled) return;
        shareMySkinConfig.Value = enabled;
        if (!Config.SaveOnConfigSet) Config.Save();
    }

    internal void SetFullThemeEnabled(bool enabled)
    {
        if (fullThemeConfig == null) return;
        fullThemeConfig.Value = enabled;
        if (!Config.SaveOnConfigSet) Config.Save();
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
                return PreviewLocalSkin("");
            }
            var pack = catalog[candidate - 1];
            if (CanReadPrimaryAtlas(pack))
            {
                BeginSelection(pack, false);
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
            return atlases.TryGetValue(0, out var primary) && SkinAtlasSource.HasCurrentHeader(pack, primary);
        }
        catch
        {
            return false;
        }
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
        void AddOptional(string path)
        {
            try { File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception) { /* Let the scan report the error. */ }
            AddPath(path);
        }
        AddOptional(Path.Combine(Application.dataPath, "Mods", "Customizer"));
        AddOptional(Path.Combine(Paths.PluginPath, "Customizer", "Skins"));
        AddOptional(Path.Combine(Paths.PluginPath, "SSCustomizer", "Skins"));
        AddOptional(Path.Combine(Paths.PluginPath, "SilksongCustomizer", "Skins"));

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
                string lang = Ux.UxPlugin.Instance?.ActiveLanguageCode ?? "ZH";
                api.UiManager.ChatBox.AddMessage("SilkConnect: " + (LastScanNotice.Length > 0
                    ? Ux.UxLocalization.Get(LastScanNotice, lang) : Ux.UxLocalization.Format("已扫描到 {0} 套皮肤", lang, catalog.Count)));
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

            case "share":
            case "showme":
                bool nextShare = args.Length >= 3
                    ? string.Equals(args[2], "on", StringComparison.OrdinalIgnoreCase) || string.Equals(args[2], "true", StringComparison.OrdinalIgnoreCase)
                    : !ShareMySkin;
                SetShareMySkin(nextShare);
                api.UiManager.ChatBox.AddMessage(nextShare
                    ? "SilkConnect: 已开启向队友展示我的皮肤"
                    : "SilkConnect: 已关闭向队友展示我的皮肤（队友显示原版）");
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
                    api.UiManager.ChatBox.AddMessage("SilkConnect: 用法 /scskin [show|list|default|set <皮肤名>|rescan|teammates on|off|share on|off|fulltheme on|off]");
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
                    $"committedFp={Selection.Committed?.Fingerprint ?? "none"} pending={Selection.Pending} saved={selectionWrites} announces={client.Announcements} " +
                    $"myView={peers.FirstOrDefault()?.MyView} receipt={peers.FirstOrDefault()?.MySkinOnPeer} " +
                    $"localLoads={engine.LocalLoads} remoteLoads={engine.RemoteLoads} decodes={engine.Decodes} " +
                    $"showTeammates={ShowTeammateSkins} share={ShareMySkin} fullTheme={FullThemeEnabled} localCols={engine.LocalAppliedCollections} cache={engine.CachedPackCount} " +
                    $"localTex=\"{localTex}\" remoteTex=\"{remoteTex}\" peer=\"{peerSummary}\" uiOpen={uiOpen} {engine.TextureStatus()}");
                break;
            }
            case "receipts":
                client.PauseTestReceipts = args.Length >= 3 && args[2] == "pause";
                LogSkins($"[skins] probe.receipts paused={client.PauseTestReceipts}");
                break;
            case "replay":
                LogSkins($"[skins] probe.replay accepted={client.ReplayTestReceipt()}");
                break;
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
            case "share":
            {
                bool enable = args.Length < 3 || string.Equals(args[2], "on", StringComparison.OrdinalIgnoreCase) || string.Equals(args[2], "true", StringComparison.OrdinalIgnoreCase);
                SetShareMySkin(enable);
                LogSkins($"[skins] probe.share share={ShareMySkin}");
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
