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
    private MenuOptionHorizontal? fullThemeOption;
    private Text? fullThemeLabel;
    private Text? fullThemeHelpText;
    private MenuButton? openFolderButton;
    private MenuButton? rescanButton;
    private Text? noticeText;
    private MenuButton? backButton;

    private string[] choiceIds = { "" };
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
            new Vector2(0f, 265f),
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
            new Vector2(0f, 198f),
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
            new Vector2(0f, 115f),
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
            new Vector2(0f, 52f),
            new Vector2(1300f, 52f),
            font,
            fontSize: 26,
            alignment: TextAnchor.MiddleCenter,
            color: new Color(0.84f, 0.81f, 0.76f, 0.74f),
            minBestFit: 20);

        // Row 3: Local Full Theme toggle (default OFF)
        fullThemeOption = NativeMenuHost.CreateHorizontalOption(
            content,
            "LocalFullTheme",
            T("本机完整主题（HUD / 贴图 / Boss）"),
            new[] { T("关闭"), T("开启") },
            plugin.FullThemeEnabled ? 1 : 0,
            new Vector2(0f, -26f),
            font,
            OnFullThemeChanged,
            HandleBack,
            out fullThemeLabel,
            width: 1260f,
            height: 64f);

        fullThemeHelpText = NativeMenuHost.CreateText(
            content,
            "LocalFullThemeHelp",
            T("默认仅替换角色本体与纹章武器；开启后按需额外替换本机 HUD、贴图与 Boss（不影响队友）。"),
            new Vector2(0f, -88f),
            new Vector2(1300f, 52f),
            font,
            fontSize: 26,
            alignment: TextAnchor.MiddleCenter,
            color: new Color(0.84f, 0.81f, 0.76f, 0.74f),
            minBestFit: 20);

        // Row 4 & 5: Open Skin Folder + Rescan Skins (exact HC SkinLibraryMenu order)
        openFolderButton = NativeMenuHost.CreateMenuButton(
            content,
            "OpenSkinFolder",
            T("打开皮肤目录"),
            new Vector2(0f, -166f),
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
            new Vector2(0f, -242f),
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
            new Vector2(0f, -334f),
            new Vector2(1420f, 100f),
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
        if (fullThemeLabel != null) { fullThemeLabel.text = T("本机完整主题（HUD / 贴图 / Boss）"); NativeMenuHost.ApplyFont(fullThemeLabel, font); }
        if (teammateHelpText != null)
        {
            teammateHelpText.text = T("本机装有队友正在用的皮肤包时，才能看到这套皮肤。缺少皮肤包时显示原版。");
            NativeMenuHost.ApplyFont(teammateHelpText, font);
        }
        if (fullThemeHelpText != null)
        {
            fullThemeHelpText.text = T("默认仅替换角色本体与纹章武器；开启后按需额外替换本机 HUD、贴图与 Boss（不影响队友）。");
            NativeMenuHost.ApplyFont(fullThemeHelpText, font);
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
        }
        finally { suppressingOptionCallbacks = false; }

        RefreshStatusOnly();

        var navRows = new List<Selectable>();
        if (localSkinOption != null) navRows.Add(localSkinOption);
        if (showTeammatesOption != null) navRows.Add(showTeammatesOption);
        if (fullThemeOption != null) navRows.Add(fullThemeOption);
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

        for (int i = 0; i < catalog.Count; i++)
        {
            var pack = catalog[i];
            ids.Add(pack.Id);
            labels.Add($"{ShortName(pack.DisplayName, 24)} ({i + 1}/{catalog.Count})");
        }

        choiceIds = ids.ToArray();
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
        if (!string.Equals(choiceLang, lang, StringComparison.Ordinal) || choiceIds.Length != catalog.Count + 1)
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
                if (engine.IsLoading) detail += " · " + engine.LoadingStatus;
                packDetailText.text = detail;
            }
            else if (catalog.Count > 0)
            {
                packDetailText.text = Tf("已发现 {0} 套皮肤 · 左右键或点击可切换", catalog.Count);
            }
            else
            {
                packDetailText.text = T("未找到皮肤包。请点击下方「打开皮肤目录」，放入文件夹或 .zip 后点击「重新扫描」。");
            }
        }

        if (noticeText != null)
        {
            NativeMenuHost.ApplyFont(noticeText, font);
            var lines = new List<string>(2);
            if (Time.unscaledTime < transientNoticeUntil && transientNotice.Length > 0)
                lines.Add(transientNotice);
            else if (engine.IsLoading)
                lines.Add(Tf("正在加载皮肤：{0}", engine.LoadingStatus));
            else if (!string.IsNullOrEmpty(plugin.SavedSkinId) && active == null)
                lines.Add(Tf("已保存的皮肤不可用：{0}", ShortName(plugin.SavedSkinId, 30)));

            if (!plugin.ShowTeammateSkins)
            {
                lines.Add(T("已关闭显示队友皮肤（联机队友均显示原版外观）。"));
            }
            else
            {
                var peers = getPeers();
                if (peers.Count == 0)
                {
                    lines.Add(T("当前房间暂无其他队友；联机时将按核心指纹自动匹配队友皮肤。"));
                }
                else
                {
                    var peerParts = new List<string>();
                    for (int i = 0; i < peers.Count && i < 3; i++)
                    {
                        var peer = peers[i];
                        string pState = !peer.WantsCustomSkin
                            ? T("原版外观")
                            : peer.MatchedPack != null
                                ? ShortName(peer.MatchedPack.DisplayName, 18)
                                : Tf("缺少「{0}」", ShortName(peer.AdvertisedName, 14));
                        peerParts.Add($"{peer.PlayerName}: {pState}");
                    }
                    lines.Add(string.Join("   ·   ", peerParts));
                }
            }
            noticeText.text = string.Join("\n", lines);
        }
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
            if (id.Length == 0)
            {
                plugin.SelectLocalSkin("");
                SetNotice(UxLocalization.Get("已恢复原版大黄蜂外观", lang));
                RefreshStatusOnly();
                return;
            }
            if (plugin.SelectLocalSkin(id))
            {
                var active = engine.ActiveLocalPack;
                SetNotice(skipped != null
                    ? UxLocalization.Format("无法读取皮肤「{0}」，已跳过。", lang, ShortName(skipped, 24))
                    : UxLocalization.Format("正在应用皮肤：{0}", lang, ShortName(active?.DisplayName ?? id, 28)));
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
        SetNotice(UxLocalization.Format("已扫描到 {0} 套皮肤", lang, getCatalog().Count));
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
        tags.Add($"#{pack.Fingerprint.Substring(0, Math.Min(6, pack.Fingerprint.Length))}");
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
