#if WITH_SSMP
// Provenance: Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd,
// GPL-3.0-only): src/HKMP/Menu/SkinLibraryMenu.cs.
//
// 100% Native Hollow Knight: Silksong UGUI Skin Manager MenuScreen:
// - Native MenuScreen shell with Silksong's animated TopFleur, serif Title, and Back button.
// - Native MenuOptionHorizontal selectors for Local Skin (cycles 原版外观 + all discovered packs),
//   Show Teammate Skins (default ON), and Local Full Theme (HUD / Texture2D / Boss).
// - Native MenuButtons for Open Skin Folder, Rescan Skins, and Back.
// - Live pack tag details & multiplayer teammate skin matching readout.

using System;
using System.Collections.Generic;
using System.Linq;
using SilkConnect.Ux;
using UnityEngine;
using UnityEngine.UI;

namespace SilkConnect.Skins;

internal sealed class SkinManagerOverlay : IDisposable
{
    private readonly SkinsPlugin plugin;
    private readonly SkinRuntimeEngine engine;
    private readonly Func<IReadOnlyList<SkinPackMetadata>> getCatalog;
    private readonly Func<IReadOnlyList<RemotePeerSkinState>> getPeers;

    private UIManager? builtForUi;
    private MenuScreen? screen;
    private NativeMenuScreenEntry? screenEntry;
    private Action? currentOnBack;

    private Text? titleLabel;
    private MenuOptionHorizontal? localSkinOption;
    private Text? localSkinLabel;
    private Text? packDetailText;
    private MenuOptionHorizontal? showTeammatesOption;
    private Text? showTeammatesLabel;
    private Text? teammateHelpText;
    private MenuOptionHorizontal? shareMySkinOption;
    private Text? shareMySkinLabel;
    private Text? shareMySkinHelpText;
    private MenuOptionHorizontal? peerOption;
    private Text? peerLabel;
    private ushort[] peerIds = Array.Empty<ushort>();
    private ushort? focusedPeer;
    private MenuOptionHorizontal? fullThemeOption;
    private Text? fullThemeLabel;
    private Text? fullThemeHelpText;
    private MenuButton? openFolderButton;
    private MenuButton? rescanButton;
    private Text? noticeText;
    private MenuButton? backButton;

    private string[] choiceIds = { "" };
    private IReadOnlyList<SkinPackMetadata>? choiceCatalog;
    private string choiceLang = "";
    private string transientNotice = "";
    private float transientNoticeUntil;
    private bool suppressingOptionCallbacks;

    internal MenuScreen? NativeScreen => screen;

    internal SkinManagerOverlay(
        SkinsPlugin plugin,
        SkinRuntimeEngine engine,
        Func<IReadOnlyList<SkinPackMetadata>> getCatalog,
        Func<IReadOnlyList<RemotePeerSkinState>> getPeers)
    {
        this.plugin = plugin;
        this.engine = engine;
        this.getCatalog = getCatalog;
        this.getPeers = getPeers;
    }

    internal void ResetTransientState()
    {
        transientNotice = "";
        transientNoticeUntil = 0f;
    }

    internal NativeMenuScreenEntry? PrepareNativeScreen(Action onBack)
    {
        currentOnBack = onBack;
        if (!EnsureScreenBuilt()) return null;
        RefreshAll();
        return screenEntry;
    }

    internal void RefreshIfVisible()
    {
        if (screen == null || !screen.gameObject.activeInHierarchy) return;
        RefreshStatusOnly();
    }

    private bool EnsureScreenBuilt()
    {
        var ui = UIManager.instance;
        if (ui == null || ui.optionsMenuScreen == null || ui.gameOptionsMenuScreen == null) return false;
        if (screen != null && builtForUi == ui) return true;

        if (screen != null)
        {
            UnityEngine.Object.Destroy(screen.gameObject);
            screen = null;
        }

        string lang = ResolveLanguage();
        string T(string key) => UxLocalization.Get(key, lang);
        var font = ResolveFont();

        void HandleBack() => currentOnBack?.Invoke();

        screen = NativeMenuHost.CreateScreenShell(
            "SilkConnectSkinsMenuScreen",
            T("皮肤管理器"),
            font,
            HandleBack,
            out titleLabel,
            out var content,
            out _,
            out backButton);
        if (screen == null) return false;

        // Row 1: Local Skin horizontal selector (HC SkinLibraryMenu LocalSkinChoice)
        localSkinOption = NativeMenuHost.CreateHorizontalOption(
            content,
            "LocalSkinChoice",
            T("本机皮肤"),
            new[] { T("原版外观") },
            0,
            new Vector2(0f, 292f),
            font,
            OnLocalSkinOptionChanged,
            HandleBack,
            out localSkinLabel,
            width: 1260f,
            height: 66f);

        packDetailText = NativeMenuHost.CreateText(
            content,
            "LocalSkinDetail",
            "",
            new Vector2(0f, 238f),
            new Vector2(1300f, 52f),
            font,
            fontSize: 26,
            alignment: TextAnchor.MiddleCenter,
            color: new Color(0.84f, 0.81f, 0.76f, 0.78f),
            minBestFit: 20);

        // Row 2: Show Teammate Skins toggle (default ON)
        showTeammatesOption = NativeMenuHost.CreateHorizontalOption(
            content,
            "ShowTeammateSkins",
            T("显示队友皮肤"),
            new[] { T("关闭"), T("开启") },
            plugin.ShowTeammateSkins ? 1 : 0,
            new Vector2(0f, 188f),
            font,
            OnShowTeammatesChanged,
            HandleBack,
            out showTeammatesLabel,
            width: 1260f,
            height: 64f);

        teammateHelpText = NativeMenuHost.CreateText(
            content,
            "TeammateSkinsHelp",
            T("本机装有队友正在用的皮肤包时，才能看到这套皮肤。缺少皮肤包时显示原版。"),
            new Vector2(0f, 138f),
            new Vector2(1300f, 52f),
            font,
            fontSize: 26,
            alignment: TextAnchor.MiddleCenter,
            color: new Color(0.84f, 0.81f, 0.76f, 0.74f),
            minBestFit: 20);

        // Row 3: Share my skin toggle (default ON)
        shareMySkinOption = NativeMenuHost.CreateHorizontalOption(
            content,
            "ShareMySkin",
            T("向队友展示我的皮肤"),
            new[] { T("关闭"), T("开启") },
            plugin.ShareMySkin ? 1 : 0,
            new Vector2(0f, 90f),
            font,
            OnShareMySkinChanged,
            HandleBack,
            out shareMySkinLabel,
            width: 1260f,
            height: 64f);

        shareMySkinHelpText = NativeMenuHost.CreateText(
            content,
            "ShareMySkinHelp",
            T("关闭后队友只会看到原版外观，不影响你自己正在穿的皮肤。"),
            new Vector2(0f, 40f),
            new Vector2(1300f, 52f),
            font,
            fontSize: 26,
            alignment: TextAnchor.MiddleCenter,
            color: new Color(0.84f, 0.81f, 0.76f, 0.74f),
            minBestFit: 20);

        // Row 4: Local Full Theme toggle (default OFF)
        fullThemeOption = NativeMenuHost.CreateHorizontalOption(
            content,
            "LocalFullTheme",
            T("本机完整主题（HUD / 贴图 / Boss）"),
            new[] { T("关闭"), T("开启") },
            plugin.FullThemeEnabled ? 1 : 0,
            new Vector2(0f, -8f),
            font,
            OnFullThemeChanged,
            HandleBack,
            out fullThemeLabel,
            width: 1260f,
            height: 64f);

        fullThemeHelpText = NativeMenuHost.CreateText(
            content,
            "LocalFullThemeHelp",
            T("角色、武器和动作特效可联机显示；HUD、世界和 Boss 主题仅本机生效。"),
            new Vector2(0f, -58f),
            new Vector2(1300f, 52f),
            font,
            fontSize: 26,
            alignment: TextAnchor.MiddleCenter,
            color: new Color(0.84f, 0.81f, 0.76f, 0.74f),
            minBestFit: 20);

        peerOption = NativeMenuHost.CreateHorizontalOption(content, "PeerSkinChoice", T("查看队友"),
            new[] { T("暂无队友") }, 0, new Vector2(0f, -108f), font, index =>
            {
                if (suppressingOptionCallbacks || (uint)index >= peerIds.Length) return;
                focusedPeer = peerIds[index];
                RefreshStatusOnly();
            }, HandleBack, out peerLabel, width: 1260f, height: 64f);

        openFolderButton = NativeMenuHost.CreateMenuButton(
            content,
            "OpenSkinFolder",
            T("打开皮肤目录"),
            new Vector2(0f, -172f),
            font,
            OnOpenSkinFolder,
            HandleBack,
            keepSelectedOnSubmit: true,
            width: 820f,
            height: 66f,
            fontSize: 38);

        rescanButton = NativeMenuHost.CreateMenuButton(
            content,
            "RescanSkins",
            T("重新扫描"),
            new Vector2(0f, -236f),
            font,
            OnRescanSkins,
            HandleBack,
            keepSelectedOnSubmit: true,
            width: 820f,
            height: 66f,
            fontSize: 38);

        noticeText = NativeMenuHost.CreateText(
            content,
            "SkinNotice",
            "",
            new Vector2(0f, 238f),
            new Vector2(1420f, 46f),
            font,
            fontSize: 28,
            alignment: TextAnchor.MiddleCenter,
            color: new Color(0.95f, 0.92f, 0.86f, 0.92f),
            minBestFit: 20);

        // Periodic lightweight status refresh while this screen is active (e.g. loading progress / peer skin changes)
        var refresher = screen.gameObject.AddComponent<SkinNativeRefresher>();
        refresher.OnTick = RefreshIfVisible;

        builtForUi = ui;
        screenEntry = new NativeMenuScreenEntry(screen, HandleBack, RefreshAll);
        return true;
    }

    internal void RefreshAll()
    {
        if (screen == null) return;
        string lang = ResolveLanguage();
        string T(string key) => UxLocalization.Get(key, lang);
        var font = ResolveFont();
        var titleFont = UxPlugin.Instance?.ResolveUiFont(isTitle: true) ?? font;

        if (titleLabel != null)
        {
            titleLabel.text = T("皮肤管理器");
            NativeMenuHost.ApplyFont(titleLabel, titleFont);
        }
        if (localSkinLabel != null) { localSkinLabel.text = T("本机皮肤"); NativeMenuHost.ApplyFont(localSkinLabel, font); }
        if (showTeammatesLabel != null) { showTeammatesLabel.text = T("显示队友皮肤"); NativeMenuHost.ApplyFont(showTeammatesLabel, font); }
        if (shareMySkinLabel != null) { shareMySkinLabel.text = T("向队友展示我的皮肤"); NativeMenuHost.ApplyFont(shareMySkinLabel, font); }
        if (peerLabel != null) { peerLabel.text = T("查看队友"); NativeMenuHost.ApplyFont(peerLabel, font); }
        if (peerOption != null) NativeMenuHost.ApplyFont(peerOption.optionText, font);
        if (fullThemeLabel != null) { fullThemeLabel.text = T("本机完整主题（HUD / 贴图 / Boss）"); NativeMenuHost.ApplyFont(fullThemeLabel, font); }
        if (teammateHelpText != null)
        {
            teammateHelpText.text = T("本机装有队友正在用的皮肤包时，才能看到这套皮肤。缺少皮肤包时显示原版。");
            NativeMenuHost.ApplyFont(teammateHelpText, font);
        }
        if (fullThemeHelpText != null)
        {
            fullThemeHelpText.text = T("角色、武器和动作特效可联机显示；HUD、世界和 Boss 主题仅本机生效。");
            NativeMenuHost.ApplyFont(fullThemeHelpText, font);
        }
        if (shareMySkinHelpText != null)
        {
            shareMySkinHelpText.text = T("关闭后队友只会看到原版外观，不影响你自己正在穿的皮肤。");
            NativeMenuHost.ApplyFont(shareMySkinHelpText, font);
        }

        NativeMenuHost.SetButtonLabel(openFolderButton, T("打开皮肤目录"), font);
        NativeMenuHost.SetButtonLabel(rescanButton, T("重新扫描"), font);
        NativeMenuHost.SetButtonLabel(backButton, T("返回"), font);

        RebuildChoiceList(lang, font);

        suppressingOptionCallbacks = true;
        try
        {
            if (showTeammatesOption != null)
            {
                NativeMenuHost.ApplyFont(showTeammatesOption.optionText, font);
                showTeammatesOption.SetOptionList(new[] { T("关闭"), T("开启") });
                showTeammatesOption.SetOptionTo(plugin.ShowTeammateSkins ? 1 : 0);
            }
            if (fullThemeOption != null)
            {
                NativeMenuHost.ApplyFont(fullThemeOption.optionText, font);
                fullThemeOption.SetOptionList(new[] { T("关闭"), T("开启") });
                fullThemeOption.SetOptionTo(plugin.FullThemeEnabled ? 1 : 0);
            }
            if (shareMySkinOption != null)
            {
                NativeMenuHost.ApplyFont(shareMySkinOption.optionText, font);
                shareMySkinOption.SetOptionList(new[] { T("关闭"), T("开启") });
                shareMySkinOption.SetOptionTo(plugin.ShareMySkin ? 1 : 0);
            }
        }
        finally { suppressingOptionCallbacks = false; }

        RefreshStatusOnly();

        var navRows = new List<Selectable>();
        if (localSkinOption != null) navRows.Add(localSkinOption);
        if (showTeammatesOption != null) navRows.Add(showTeammatesOption);
        if (shareMySkinOption != null) navRows.Add(shareMySkinOption);
        if (fullThemeOption != null) navRows.Add(fullThemeOption);
        if (peerOption != null) navRows.Add(peerOption);
        if (openFolderButton != null) navRows.Add(openFolderButton);
        if (rescanButton != null) navRows.Add(rescanButton);
        if (backButton != null) navRows.Add(backButton);
        NativeMenuHost.RelinkVerticalNavigation(screen, navRows, defaultFocus: localSkinOption);
    }

    private void RebuildChoiceList(string lang, Font? font)
    {
        var catalog = getCatalog();
        var ids = new List<string>(catalog.Count + 1) { "" };
        var labels = new List<string>(catalog.Count + 1) { UxLocalization.Get("原版外观", lang) };
        var duplicateNames = new HashSet<string>(catalog.GroupBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key), StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < catalog.Count; i++)
        {
            var pack = catalog[i];
            ids.Add(pack.Id);
            string label = duplicateNames.Contains(pack.DisplayName)
                ? $"{ShortName(pack.DisplayName, 16)} #{pack.AppearanceFingerprint.Substring(0, 6)}"
                : ShortName(pack.DisplayName, 24);
            labels.Add($"{label} ({i + 1}/{catalog.Count})");
        }

        choiceIds = ids.ToArray();
        choiceCatalog = catalog;
        choiceLang = lang;

        if (localSkinOption != null)
        {
            suppressingOptionCallbacks = true;
            try
            {
                NativeMenuHost.ApplyFont(localSkinOption.optionText, font);
                localSkinOption.SetOptionList(labels.ToArray());
                localSkinOption.SetOptionTo(CurrentChoiceIndex());
            }
            finally { suppressingOptionCallbacks = false; }
        }
    }

    private void RefreshStatusOnly()
    {
        string lang = ResolveLanguage();
        string T(string key) => UxLocalization.Get(key, lang);
        string Tf(string key, params object[] args) => UxLocalization.Format(key, lang, args);
        var font = ResolveFont();

        var catalog = getCatalog();
        if (!string.Equals(choiceLang, lang, StringComparison.Ordinal) || !ReferenceEquals(choiceCatalog, catalog))
        {
            RebuildChoiceList(lang, font);
        }
        else if (localSkinOption != null)
        {
            int cur = CurrentChoiceIndex();
            if (localSkinOption.selectedOptionIndex != cur)
            {
                suppressingOptionCallbacks = true;
                try { localSkinOption.SetOptionTo(cur); }
                finally { suppressingOptionCallbacks = false; }
            }
        }

        var active = engine.ActiveLocalPack;
        if (packDetailText != null)
        {
            NativeMenuHost.ApplyFont(packDetailText, font);
            if (active != null)
            {
                string srcTag = active.SourceKind == SkinSourceKind.ZipArchive ? "[ZIP]" : "[DIR]";
                string detail = $"{srcTag} · {FormatPackTags(active, lang)}";
                if (plugin.Selection.Pending) detail += " · " + T("本机预览");
                if (active.CoreCollectionCount == 0) detail += " · " + T("仅本机可见");
                string progress = engine.LoadingStatus(lang);
                if (progress.Length > 0) detail += " · " + progress;
                packDetailText.text = detail;
            }
            else if (plugin.Selection.Pending) packDetailText.text = T("本机预览");
            else if (catalog.Count > 0)
            {
                packDetailText.text = Tf("已发现 {0} 套皮肤 · 左右键或点击可切换", catalog.Count);
            }
            else
            {
                packDetailText.text = T("未找到皮肤包。请点击下方「打开皮肤目录」，放入文件夹或 .zip 后点击「重新扫描」。");
            }
        }

        RefreshPeerStatus(lang);
        if (noticeText != null)
        {
            NativeMenuHost.ApplyFont(noticeText, font);
            noticeText.text = plugin.SelectionFailed ? T("加载失败，已恢复上次选择。请检查皮肤包并重新扫描。") :
                Time.unscaledTime < transientNoticeUntil && transientNotice.Length > 0 ? transientNotice :
                !string.IsNullOrEmpty(plugin.LastScanNotice) ? T(plugin.LastScanNotice) :
                !plugin.Selection.Pending && !string.IsNullOrEmpty(plugin.SavedSkinId) && active == null
                    ? Tf("已保存的皮肤不可用：{0}", ShortName(plugin.SavedSkinId, 30)) : "";
            if (packDetailText != null) packDetailText.enabled = noticeText.text.Length == 0;
        }
    }

    private void RefreshPeerStatus(string lang)
    {
        string T(string key) => UxLocalization.Get(key, lang);
        string Tf(string key, params object[] args) => UxLocalization.Format(key, lang, args);
        var peers = getPeers();
        var peer = peers.FirstOrDefault(p => p.PlayerId == focusedPeer) ?? peers.FirstOrDefault();
        focusedPeer = peer?.PlayerId;
        peerIds = peers.Select(p => p.PlayerId).ToArray();
        if (peerOption != null)
        {
            var labels = peer == null ? new[] { T("暂无队友") } : peers.Select((p, i) =>
                $"{ShortName(p.PlayerName, 20)} ({i + 1}/{peers.Count})").ToArray();
            if (!labels.SequenceEqual(peerOption.optionList))
            {
                suppressingOptionCallbacks = true;
                try
                {
                    peerOption.SetOptionList(labels);
                    peerOption.SetOptionTo(peer == null ? 0 : Array.IndexOf(peerIds, peer.PlayerId));
                }
                finally { suppressingOptionCallbacks = false; }
            }
        }

        string Describe(SkinDisplayStatus state, string name) => state switch
        {
            SkinDisplayStatus.Default => T("原版外观"),
            SkinDisplayStatus.Waiting => T("等待同场确认"),
            SkinDisplayStatus.Loading => T("已匹配，等待加载"),
            SkinDisplayStatus.Matched => Tf("已显示「{0}」", ShortName(name, 24)),
            SkinDisplayStatus.Missing => Tf("缺少「{0}」· 安装后重新扫描", ShortName(name, 24)),
            SkinDisplayStatus.Conflict => T("版本不一致 · 请核对皮肤包版本"),
            SkinDisplayStatus.Variant => T("缺少对应变体 · 请核对武器和特效"),
            SkinDisplayStatus.Ambiguous => T("无法确认变体 · 暂用原版"),
            SkinDisplayStatus.BodyOnly => T("仅确认本体 · 武器和特效使用原版"),
            SkinDisplayStatus.NameOnly => T("仅按名称匹配 · 无法确认版本"),
            SkinDisplayStatus.Disabled => T("已关闭队友皮肤"),
            SkinDisplayStatus.Partial => T("部分加载 · 部分动作使用原版"),
            SkinDisplayStatus.Failed => T("加载失败 · 请检查皮肤包"),
            _ => T("未确认")
        };
        if (teammateHelpText != null) teammateHelpText.text = peer == null
            ? T("本机装有队友正在用的皮肤包时，才能看到这套皮肤。缺少皮肤包时显示原版。")
            : Tf("我看到的队友 · {0}：{1}", ShortName(peer.PlayerName, 16),
                Describe(peer.MyView, peer.MatchedPack?.DisplayName ?? peer.AdvertisedName));
        if (shareMySkinHelpText != null) shareMySkinHelpText.text = peer == null
            ? T("关闭后队友只会看到原版外观，不影响你自己正在穿的皮肤。")
            : Tf("队友看到的我 · {0}：{1}", ShortName(peer.PlayerName, 16),
                Describe(peer.MySkinOnPeer, plugin.Selection.Committed?.DisplayName ?? ""));
    }

    private void OnLocalSkinOptionChanged(int targetIndex)
    {
        if (suppressingOptionCallbacks || targetIndex < 0 || targetIndex >= choiceIds.Length) return;
        string lang = ResolveLanguage();
        int current = CurrentChoiceIndex();
        if (targetIndex == current) return;

        int direction = targetIndex == (current + choiceIds.Length - 1) % choiceIds.Length ? -1 : 1;
        string? skipped = null;
        int probe = targetIndex;

        while (probe != current)
        {
            string id = choiceIds[probe];
            if (plugin.PreviewLocalSkin(id))
            {
                SetNotice(skipped != null
                    ? UxLocalization.Format("无法读取皮肤「{0}」，已跳过。", lang, ShortName(skipped, 24))
                    : "");
                RefreshStatusOnly();
                return;
            }
            skipped ??= id;
            probe = (probe + direction + choiceIds.Length) % choiceIds.Length;
        }

        if (skipped != null)
            SetNotice(UxLocalization.Format("无法读取皮肤「{0}」，已跳过。", lang, ShortName(skipped, 24)));
        RefreshStatusOnly();
    }

    private void OnShowTeammatesChanged(int index)
    {
        if (suppressingOptionCallbacks) return;
        bool enabled = index == 1;
        plugin.SetShowTeammateSkins(enabled);
        string lang = ResolveLanguage();
        SetNotice(UxLocalization.Get(
            enabled ? "已开启显示队友皮肤" : "已关闭显示队友皮肤（队友已恢复原版）",
            lang));
        RefreshStatusOnly();
    }

    private void OnFullThemeChanged(int index)
    {
        if (suppressingOptionCallbacks) return;
        bool enabled = index == 1;
        plugin.SetFullThemeEnabled(enabled);
        string lang = ResolveLanguage();
        SetNotice(UxLocalization.Get(
            enabled ? "已开启完整主题模式（仅本机生效）" : "已切回角色核心模式",
            lang));
        RefreshStatusOnly();
    }

    private void OnShareMySkinChanged(int index)
    {
        if (suppressingOptionCallbacks) return;
        bool enabled = index == 1;
        plugin.SetShareMySkin(enabled);
        string lang = ResolveLanguage();
        SetNotice(UxLocalization.Get(
            enabled ? "已开启向队友展示我的皮肤" : "已关闭向队友展示我的皮肤（队友显示原版）",
            lang));
        RefreshStatusOnly();
    }

    private void OnOpenSkinFolder()
    {
        string lang = ResolveLanguage();
        if (plugin.TryOpenSkinFolder(out _))
            SetNotice(UxLocalization.Get("已打开皮肤目录，放入文件夹或 .zip 后点击「重新扫描」。", lang));
        else
            SetNotice(UxLocalization.Get("无法打开皮肤目录。", lang));
        RefreshStatusOnly();
    }

    private void OnRescanSkins()
    {
        string lang = ResolveLanguage();
        plugin.RescanSkins();
        RebuildChoiceList(lang, ResolveFont());
        SetNotice(plugin.LastScanNotice.Length == 0 ? UxLocalization.Format("已扫描到 {0} 套皮肤", lang, getCatalog().Count) : "");
        RefreshStatusOnly();
    }

    private int CurrentChoiceIndex()
    {
        var active = engine.ActiveLocalPack;
        if (active == null) return 0;
        for (int i = 1; i < choiceIds.Length; i++)
        {
            if (string.Equals(choiceIds[i], active.Id, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return 0;
    }

    private void SetNotice(string text)
    {
        transientNotice = text;
        transientNoticeUntil = Time.unscaledTime + 4.5f;
    }

    private static string FormatPackTags(SkinPackMetadata pack, string lang)
    {
        var tags = new List<string>();
        if (pack.HasHornetBody) tags.Add(UxLocalization.Get("本体", lang));
        if (pack.CrestWeaponCount > 0) tags.Add(UxLocalization.Format("纹章×{0}", lang, pack.CrestWeaponCount));
        if (pack.HudCollectionCount > 0) tags.Add("HUD");
        if (pack.Texture2Ds.Count > 0) tags.Add(UxLocalization.Format("贴图×{0}", lang, pack.Texture2Ds.Count));
        if (pack.WorldCollectionCount > 0) tags.Add(UxLocalization.Format("世界/Boss×{0}", lang, pack.WorldCollectionCount));
        tags.Add($"#{pack.AppearanceFingerprint.Substring(0, 6)}");
        return string.Join(" · ", tags);
    }

    private static string ShortName(string value, int maxLen)
    {
        if (string.IsNullOrEmpty(value)) return "";
        string clean = string.Concat(value.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        if (clean.Length <= maxLen) return clean;
        int cut = char.IsHighSurrogate(clean[maxLen - 1]) ? maxLen - 1 : maxLen;
        return clean.Substring(0, cut) + "…";
    }

    private static string ResolveLanguage()
    {
        try
        {
            if (UxPlugin.Instance != null) return UxPlugin.Instance.ActiveLanguageCode;
            return UxLocalization.NormalizeLanguage(TeamCherry.Localization.Language.CurrentLanguage().ToString());
        }
        catch { return "ZH"; }
    }

    private static Font? ResolveFont() =>
        UxPlugin.Instance?.ResolveUiFont(isTitle: false) ?? UxPlugin.Instance?.ResolveCjkFallbackFont();

    public void Dispose()
    {
        if (screen != null)
        {
            UnityEngine.Object.Destroy(screen.gameObject);
            screen = null;
        }
    }
}

internal sealed class SkinNativeRefresher : MonoBehaviour
{
    internal Action? OnTick;
    private float nextTick;

    private void Update()
    {
        if (Time.unscaledTime < nextTick) return;
        nextTick = Time.unscaledTime + 0.35f;
        OnTick?.Invoke();
    }
}
#endif
