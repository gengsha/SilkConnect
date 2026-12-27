#if WITH_SSMP
// 100% Native Hollow Knight: Silksong UGUI Mod Config & Host Launch MenuScreen.
// Provenance: Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd,
// GPL-3.0-only): CoopMenu.cs, BossHealthParameterRow.cs, ModMenu.cs.
//
// Features:
// - Clones Silksong's native MenuScreen (animated TopFleur, serif Title, native Scrollbar,
//   cloned MenuOptionHorizontal rows with LeftCursor/RightCursor silk pointers, native audio,
//   and full mouse/keyboard/controller navigation).
// - Accessible from Options -> SilkConnect 设置 (both Main Menu & Pause Menu), 局域网联机 -> 模组配置,
//   F8 hotkey, /scsettings chat command, and Host Launch Pre-Game confirmation.
// - Dedicated HC-style bottom HelpPanel outside the scroll viewport showing live selected-row help.
// - Room rules lock automatically while connected/hosting (focusable greyed-out "(已锁定)" rows).
// - Direct numeric InputField row for Extra Health % (0-400) matching HC's BossHealthParameterRow.
// - Prominent native Skin Manager button transitioning smoothly to SilkConnectSkinsScreen.

using System;
using System.Collections.Generic;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using SilkConnect.Api;
using SilkConnect.Rescue;
using SilkConnect.Room;
using SilkConnect.Scaling;
using SilkConnect.Targeting;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SilkConnect.Ux;

internal sealed class SettingsOverlay
{
    private readonly UxLocalizationRuntime localization;
    private readonly NativeMenuHost menuHost;
    private readonly Func<bool> isConnectedOrHosting;
    private readonly Func<bool> isChatOpen;
    private readonly Action<string> log;

    private readonly Dictionary<string, (ConfigFile File, ConfigEntryBase Entry)> bindings = new(StringComparer.Ordinal);
    internal const string AuthorGithubUrl = "https://github.com/gengsha";

    private sealed class SettingRowWidgets
    {
        internal readonly SettingDescriptor Descriptor;
        internal MenuOptionHorizontal? Option;
        internal MenuButton? InputRowButton;
        internal InputField? InputField;
        internal Text? LabelText;
        internal Selectable PrimarySelectable => (Selectable?)Option ?? InputRowButton!;

        internal SettingRowWidgets(SettingDescriptor descriptor) => Descriptor = descriptor;
    }

    private UIManager? builtForUi;
    private MenuScreen? screen;
    private NativeMenuScreenEntry? screenEntry;
    private Text? titleLabel;
    private RectTransform? contentArea;
    private RectTransform? controlsArea;
    private RectTransform? scrollContent;
    private Text? helpLabel;
    private Text? statusLabel;
    private MenuButton? backButton;
    private MenuButton? hostCancelButton;
    private MenuButton? hostConfirmButton;

    private MenuButton? skinManagerButton;
    private MenuButton? githubButton;
    private readonly List<(SilkExtensionPageDescriptor Page, MenuButton Button)> extensionButtons = new();
    private SilkExtensionPageScreen? extensionScreen;
    private SilkExtensionPageDescriptor? openExtensionPage;
    private int builtForExtensionsVersion = -1;
    private readonly Dictionary<SettingCategory, Text> sectionHeaders = new();
    private readonly Dictionary<SettingCategory, Image> sectionDividers = new();
    private readonly Dictionary<string, SettingRowWidgets> rowWidgets = new(StringComparer.Ordinal);
    private readonly Dictionary<GameObject, Func<string>> helpResolvers = new();

    private bool open;
    private bool skinManagerViewOpen;
    private bool skinManagerOpenedDirectly;
    private bool hostLaunchMode;
    private bool builtForHostOrder;
    private Action? hostOnConfirm;
    private Action? hostOnCancel;
    private string statusBanner = "";
    private float statusBannerUntil;
    private float nextDiscovery;
    private bool suppressingOptionCallbacks;
    private bool lastKnownLocked;
    private string lastKnownLang = "";

    internal bool IsOpen => open;
    internal bool IsSkinManagerOpen => open && skinManagerViewOpen;
    internal bool IsHostLaunchPromptOpen => open && hostLaunchMode;
    internal int BoundEntryCount => bindings.Count;
    internal MenuScreen? NativeScreen => screen;

    internal SettingsOverlay(
        UxLocalizationRuntime localization,
        NativeMenuHost menuHost,
        Func<bool> isConnectedOrHosting,
        Func<bool> isChatOpen,
        Action<string> log)
    {
        this.localization = localization;
        this.menuHost = menuHost;
        this.isConnectedOrHosting = isConnectedOrHosting;
        this.isChatOpen = isChatOpen;
        this.log = log;
    }

    internal void Toggle() => SetOpen(!open);

    internal void OpenFromOrigin(NativeMenuOrigin explicitOrigin)
    {
        if (hostLaunchMode) return;
        open = true;
        skinManagerViewOpen = false;
        RefreshBindings(force: true);
        if (EnsureScreenBuilt(forHostLaunch: false))
        {
            RefreshAllVisuals();
            if (explicitOrigin == NativeMenuOrigin.SsmpMultiplayer && menuHost.HasOpenScreen)
                menuHost.PushScreen(screenEntry!);
            else
                menuHost.OpenRootScreen(screenEntry!, explicitOrigin);
        }
        log($"[ux] settings.panel open=True locked={isConnectedOrHosting()} bound={bindings.Count}");
    }

    internal void SetOpen(bool value)
    {
        if (!value && hostLaunchMode)
        {
            CancelHostLaunchPrompt();
            return;
        }
        if (open == value) return;
        if (value)
        {
            OpenFromOrigin(menuHost.HasOpenScreen ? NativeMenuOrigin.SsmpMultiplayer : menuHost.DetectCurrentOrigin());
            return;
        }

        bool wasSkinManagerOpen = skinManagerViewOpen;
        var wasExtensionOpen = openExtensionPage;
        if (wasSkinManagerOpen) Skins.SkinsPlugin.Instance?.CommitPreviewSelection();
        open = false;
        skinManagerViewOpen = false;
        openExtensionPage = null;
        if (wasExtensionOpen != null)
        {
            if (extensionScreen?.NativeScreen is { } extScreen && menuHost.TopScreen == extScreen)
                menuHost.PopScreen();
            wasExtensionOpen.OnClosed?.Invoke();
        }
        var skinScreen = Skins.SkinsPlugin.Instance?.NativeManagerScreen;
        if (wasSkinManagerOpen && skinScreen != null && menuHost.TopScreen == skinScreen)
            menuHost.PopScreen();
        if (screen != null && menuHost.TopScreen == screen)
            menuHost.PopScreen();
        log($"[ux] settings.panel open=False locked={isConnectedOrHosting()} bound={bindings.Count}");
    }

    internal void OpenHostLaunchPrompt(Action onConfirm, Action onCancel, NativeMenuOrigin origin = NativeMenuOrigin.HostSaveSelection)
    {
        open = true;
        hostLaunchMode = true;
        skinManagerViewOpen = false;
        hostOnConfirm = onConfirm;
        hostOnCancel = onCancel;
        RefreshBindings(force: true);

        if (!EnsureScreenBuilt(forHostLaunch: true) || hostConfirmButton == null)
        {
            // Never strand the native slot/mode picker behind an invisible modal.
            log("[ux] settings.hostPrompt unavailable; returning to save selection");
            CancelHostLaunchPrompt();
            return;
        }
        RefreshAllVisuals();
        menuHost.OpenRootScreen(screenEntry!, origin);
        log($"[ux] settings.hostPrompt open=True bound={bindings.Count}");
    }

    internal void ConfirmHostLaunchPrompt()
    {
        if (!hostLaunchMode) return;
        CommitFocusedPercentInput();
        var cb = hostOnConfirm;
        hostLaunchMode = false;
        hostOnConfirm = null;
        hostOnCancel = null;
        skinManagerViewOpen = false;
        open = false;

        if (screen != null && menuHost.TopScreen == screen)
            menuHost.HideTopWithoutReturningToOrigin();
        else
            NativeMenuHost.HideScreenImmediate(screen);

        log("[ux] settings.hostPrompt confirmed");
        cb?.Invoke();
    }

    internal void CancelHostLaunchPrompt()
    {
        if (!hostLaunchMode) return;
        CommitFocusedPercentInput();
        var cb = hostOnCancel;
        hostLaunchMode = false;
        hostOnConfirm = null;
        hostOnCancel = null;
        skinManagerViewOpen = false;
        open = false;

        if (screen != null && menuHost.TopScreen == screen)
            menuHost.HideTopWithoutReturningToOrigin();
        else
            NativeMenuHost.HideScreenImmediate(screen);

        log("[ux] settings.hostPrompt cancelled");
        cb?.Invoke();
    }

    internal void CloseSilentlyForHostPromptTeardown()
    {
        hostLaunchMode = false;
        hostOnConfirm = null;
        hostOnCancel = null;
        skinManagerViewOpen = false;
        open = false;
        if (screen != null && menuHost.TopScreen == screen)
            menuHost.HideTopWithoutReturningToOrigin();
        else
            NativeMenuHost.HideScreenImmediate(screen);
    }

    internal void StepBackFromSkinManager()
    {
        if (!skinManagerViewOpen) return;
        Skins.SkinsPlugin.Instance?.CommitPreviewSelection();
        skinManagerViewOpen = false;
        if (skinManagerOpenedDirectly) open = false;
        var skinScreen = Skins.SkinsPlugin.Instance?.NativeManagerScreen;
        if (skinScreen != null && menuHost.TopScreen == skinScreen)
            menuHost.PopScreen();
        log("[ux] settings.skinManager open=False");
    }

    internal void SetSkinManagerOpen(bool show)
    {
        if (show)
        {
            var skins = Skins.SkinsPlugin.Instance;
            if (skins == null || skinManagerViewOpen) return;

            bool openedDirectly = !open;
            if (openedDirectly)
            {
                open = true;
                RefreshBindings(force: true);
            }
            skinManagerViewOpen = true;
            skins.OnEmbeddedManagerOpened();

            skinManagerOpenedDirectly = openedDirectly;
            var skinEntry = skins.PrepareNativeManager(StepBackFromSkinManager);

            if (skinEntry != null)
            {
                if (openedDirectly)
                    menuHost.OpenRootScreen(skinEntry, menuHost.DetectCurrentOrigin());
                else
                    menuHost.PushScreen(skinEntry);
            }
            if (skinEntry == null)
            {
                skinManagerViewOpen = false;
                if (openedDirectly) open = false;
                return;
            }
            log("[ux] settings.skinManager open=True");
        }
        else
        {
            StepBackFromSkinManager();
        }
    }

    internal void OnExtensionsChanged()
    {
        if (openExtensionPage != null)
            extensionScreen?.Refresh();
        if (open && screen != null && builtForExtensionsVersion != SilkExtensionRegistry.Version)
        {
            if (EnsureScreenBuilt(forHostLaunch: hostLaunchMode))
                RefreshAllVisuals();
        }
    }

    private void OpenExtensionPage(SilkExtensionPageDescriptor page)
    {
        if (openExtensionPage != null) return;
        extensionScreen ??= new SilkExtensionPageScreen(
            localization,
            isConnectedOrHosting,
            () => hostLaunchMode,
            StepBackFromExtensionPage);
        var entry = extensionScreen.Prepare(page);
        if (entry == null) return;
        openExtensionPage = page;
        page.OnOpened?.Invoke();
        menuHost.PushScreen(entry);
        log($"[ux] settings.extension open=True id={page.Id}");
    }

    private void StepBackFromExtensionPage()
    {
        if (openExtensionPage == null) return;
        var closed = openExtensionPage;
        openExtensionPage = null;
        if (extensionScreen?.NativeScreen is { } extScreen && menuHost.TopScreen == extScreen)
            menuHost.PopScreen();
        closed.OnClosed?.Invoke();
        log($"[ux] settings.extension open=False id={closed.Id}");
    }

    internal void ToggleSkinManager()
    {
        if (open && skinManagerViewOpen)
            SetSkinManagerOpen(false);
        else
            SetSkinManagerOpen(true);
    }

    internal void Tick(KeyCode toggleKey)
    {
        // Hotkey F8 in Update() so it works cleanly with Silksong's native UGUI without IMGUI!
        if (toggleKey != KeyCode.None &&
            !isChatOpen() &&
            !NativeMenuHost.IsTypingInInputField &&
            Input.GetKeyDown(toggleKey) && !ModPackCompatibility.MenuOpen &&
            !Input.GetKey(KeyCode.LeftControl) && !Input.GetKey(KeyCode.RightControl) &&
            !Input.GetKey(KeyCode.LeftAlt) && !Input.GetKey(KeyCode.RightAlt) &&
            !Input.GetKey(KeyCode.LeftShift) && !Input.GetKey(KeyCode.RightShift))
        {
            if (hostLaunchMode)
                CancelHostLaunchPrompt();
            else if (open && openExtensionPage != null)
                StepBackFromExtensionPage();
            else if (open && skinManagerViewOpen)
                SetSkinManagerOpen(false);
            else
                Toggle();
            return;
        }

        if (open && openExtensionPage != null)
        {
            extensionScreen?.Tick();
            return;
        }

        if (!open || screen == null || !screen.gameObject.activeInHierarchy) return;

        bool lockedNow = isConnectedOrHosting() && !hostLaunchMode;
        string langNow = localization.ActiveLanguage;
        if (lockedNow != lastKnownLocked || !string.Equals(langNow, lastKnownLang, StringComparison.Ordinal))
        {
            RefreshAllVisuals();
        }
        UpdateHelpAndStatusText();
    }

    internal bool TrySetById(string settingId, string valueText, out string error)
    {
        error = "";
        RefreshBindings(force: true);
        SettingDescriptor? descriptor = FindDescriptor(settingId);
        if (descriptor == null)
        {
            error = "unknown-setting";
            return false;
        }
        if (descriptor.IsLocked(isConnectedOrHosting() && !hostLaunchMode))
        {
            error = "locked-while-connected";
            return false;
        }
        if (!bindings.TryGetValue(descriptor.Id, out var bound))
        {
            error = "plugin-not-loaded";
            return false;
        }

        if (descriptor.Id == "ux.language")
        {
            if (!UxLocalization.TryParsePreference(valueText, out var pref))
            {
                error = "invalid-language";
                return false;
            }
            bound.Entry.BoxedValue = pref;
            bound.File.Save();
            RefreshAllVisuals();
            return true;
        }
        if (descriptor.Id == "rescue.limit")
        {
            if (!int.TryParse(valueText, out int limit) || Array.IndexOf(SettingsCatalog.RescueLimitPresets, limit) < 0)
            {
                error = "invalid-limit";
                return false;
            }
            if (RescuePlugin.Instance is { } rp) rp.SetRescueLimit(limit);
            else { bound.Entry.BoxedValue = limit; bound.File.Save(); }
            RefreshAllVisuals();
            return true;
        }
        if (descriptor.Id == "visuals.teammateOpacity")
        {
            if (!SilkConnect.Visuals.ToolEffectRules.TryParseOpacityInput(valueText, out float opacity))
            {
                error = "invalid-opacity";
                return false;
            }
            bound.Entry.BoxedValue = opacity;
            bound.File.Save();
            RefreshAllVisuals();
            return true;
        }
        if (descriptor.Id == "targeting.flexible")
        {
            bool flag;
            if (bool.TryParse(valueText, out bool parsedBool)) flag = parsedBool;
            else if (string.Equals(valueText, "flexible", StringComparison.OrdinalIgnoreCase) || string.Equals(valueText, "on", StringComparison.OrdinalIgnoreCase)) flag = true;
            else if (string.Equals(valueText, "vanilla", StringComparison.OrdinalIgnoreCase) || string.Equals(valueText, "off", StringComparison.OrdinalIgnoreCase)) flag = false;
            else
            {
                error = "invalid-bool";
                return false;
            }
            if (TargetingPlugin.Instance is { } tp) tp.SetFlexibleTargeting(flag);
            else { bound.Entry.BoxedValue = flag; bound.File.Save(); }
            RefreshAllVisuals();
            return true;
        }
        if (descriptor.Kind == SettingKind.PercentInput)
        {
            if (!HealthScalingRules.TryParsePercent(valueText, out float param))
            {
                error = "invalid-percent";
                return false;
            }
            bound.Entry.BoxedValue = param;
            bound.File.Save();
            RefreshAllVisuals();
            return true;
        }
        if (descriptor.Kind == SettingKind.Toggle)
        {
            if (!bool.TryParse(valueText, out bool flag))
            {
                error = "invalid-bool";
                return false;
            }
            bound.Entry.BoxedValue = flag;
            bound.File.Save();
            RefreshAllVisuals();
            return true;
        }

        error = "unsupported";
        return false;
    }

    internal string ReadValueLabel(string settingId)
    {
        RefreshBindings(force: false);
        var item = FindDescriptor(settingId);
        return item != null ? FormatCurrentValue(item, isConnectedOrHosting() && !hostLaunchMode) : "";
    }

    // --- Native Silksong MenuScreen construction ---

    private bool EnsureScreenBuilt(bool forHostLaunch)
    {
        var ui = UIManager.instance;
        if (ui == null || ui.optionsMenuScreen == null || ui.gameOptionsMenuScreen == null) return false;
        int extVersion = SilkExtensionRegistry.Version;
        if (screen != null && builtForUi == ui && builtForHostOrder == forHostLaunch && builtForExtensionsVersion == extVersion)
            return true;

        if (screen != null)
        {
            UnityEngine.Object.Destroy(screen.gameObject);
            screen = null;
        }

        sectionHeaders.Clear();
        sectionDividers.Clear();
        rowWidgets.Clear();
        helpResolvers.Clear();
        extensionButtons.Clear();
        builtForExtensionsVersion = extVersion;

        var font = localization.ResolveUiFont(isTitle: false);
        void HandleBack()
        {
            if (hostLaunchMode) CancelHostLaunchPrompt();
            else SetOpen(false);
        }

        screen = NativeMenuHost.CreateScreenShell(
            "SilkConnectSettingsMenuScreen",
            localization.T(forHostLaunch ? "开房前模组配置" : "SilkConnect 设置"),
            font,
            HandleBack,
            out titleLabel,
            out contentArea,
            out controlsArea,
            out backButton);
        if (screen == null || contentArea == null || controlsArea == null) return false;

        // Viewport occupies top 540px of Content (766px tall); bottom 200px holds HC-style dedicated HelpPanel!
        const float viewportWidth = 1380f;
        const float viewportHeight = 540f;
        var categoryOrder = forHostLaunch
            ? new[] { SettingCategory.HostRoomRule, SettingCategory.LocalInterface }
            : new[] { SettingCategory.LocalInterface, SettingCategory.HostRoomRule };

        // Compute total vertical layout height cleanly
        float cursorY = -36f;
        float MeasureNext(float step) { float y = cursorY; cursorY -= step; return y; }

        // Pre-pass to compute exact content height
        var extensionPages = SilkExtensionRegistry.Snapshot();
        int itemCount = SettingsCatalog.All.Length;
        float estimatedHeight = 90f /*Skins*/ + (extensionPages.Length * 84f) + (categoryOrder.Length * 76f) + (itemCount * 76f) + 110f /*GitHub*/ + 40f;

        var scroll = NativeMenuHost.CreateScrollViewport(
            contentArea,
            viewportWidth,
            viewportHeight,
            new Vector2(0f, 110f),
            estimatedHeight,
            out scrollContent);

        // Helper to place elements top-anchored inside scrollContent
        Vector2 TopPos(float y) => new Vector2(0f, y);
        void AnchorTopCenter(Component? c, float y)
        {
            if (c == null) return;
            var r = (RectTransform)c.transform;
            r.anchorMin = r.anchorMax = new Vector2(0.5f, 1f);
            r.pivot = new Vector2(0.5f, 0.5f);
            r.anchoredPosition = TopPos(y);
        }

        // In normal mode, Skin Manager sits prominently at top (exact HC ModMenu -> SkinLibraryMenu feel).
        if (!forHostLaunch && Skins.SkinsPlugin.Instance != null)
        {
            skinManagerButton = CreateSkinManagerRow(scrollContent, MeasureNext(84f), font, HandleBack);
            AnchorTopCenter(skinManagerButton, -36f);
            if (skinManagerButton != null) scroll.AddRow(skinManagerButton);
        }

        foreach (var extPage in extensionPages)
        {
            var captured = extPage;
            float extY = MeasureNext(84f);
            var extBtn = NativeMenuHost.CreateMenuButton(
                scrollContent,
                "ExtensionEntry_" + captured.Id,
                captured.EntryLabel,
                new Vector2(0f, extY),
                font,
                () => OpenExtensionPage(captured),
                HandleBack,
                keepSelectedOnSubmit: false,
                width: 1120f,
                height: 70f,
                fontSize: 38);
            if (extBtn != null)
            {
                AnchorTopCenter(extBtn, extY);
                scroll.AddRow(extBtn);
                extensionButtons.Add((captured, extBtn));
                helpResolvers[extBtn.gameObject] = () => localization.T("说明：") + captured.EntryDescription;
            }
        }

        foreach (var cat in categoryOrder)
        {
            float headerY = MeasureNext(44f);
            var header = NativeMenuHost.CreateText(
                scrollContent,
                "Section_" + cat,
                localization.T(GetCategoryTitleKey(cat)),
                Vector2.zero,
                new Vector2(1220f, 38f),
                font,
                fontSize: 28,
                alignment: TextAnchor.MiddleLeft,
                color: new Color(0.90f, 0.86f, 0.78f, 0.72f),
                minBestFit: 20);
            AnchorTopCenter(header, headerY);
            sectionHeaders[cat] = header;

            var divider = NativeMenuHost.CreateDivider(scrollContent, "Divider_" + cat, Vector2.zero, 1220f, 0.24f);
            AnchorTopCenter(divider, headerY - 22f);
            sectionDividers[cat] = divider;
            cursorY -= 26f;

            foreach (var item in SettingsCatalog.All)
            {
                if (item.Category != cat) continue;
                float rowY = MeasureNext(74f);
                var widgets = BuildSettingRow(scrollContent, item, rowY, font, HandleBack);
                if (widgets != null)
                {
                    AnchorTopCenter(widgets.PrimarySelectable, rowY);
                    if (widgets.PrimarySelectable is { } row) scroll.AddRow(row);
                    rowWidgets[item.Id] = widgets;
                }
            }

            if (forHostLaunch && cat == SettingCategory.HostRoomRule && Skins.SkinsPlugin.Instance != null)
            {
                cursorY -= 12f;
                float skinY = MeasureNext(84f);
                skinManagerButton = CreateSkinManagerRow(scrollContent, skinY, font, HandleBack);
                AnchorTopCenter(skinManagerButton, skinY);
                if (skinManagerButton != null) scroll.AddRow(skinManagerButton);
            }

            cursorY -= 18f;
        }

        // Author GitHub entry at the bottom of the scroll list
        float ghY = MeasureNext(82f);
        githubButton = NativeMenuHost.CreateMenuButton(
            scrollContent,
            "AuthorGithubButton",
            "GitHub · gengsha",
            Vector2.zero,
            font,
            OpenAuthorGithub,
            HandleBack,
            keepSelectedOnSubmit: true,
            width: 980f,
            height: 66f,
            fontSize: 34);
        if (githubButton != null)
        {
            AnchorTopCenter(githubButton, ghY);
            scroll.AddRow(githubButton);
            helpResolvers[githubButton.gameObject] = () =>
                localization.T("说明：") + localization.Tf("点击使用默认浏览器打开作者 GitHub 主页：{0}", AuthorGithubUrl);
        }

        scrollContent.sizeDelta = new Vector2(viewportWidth, Math.Max(viewportHeight, -cursorY + 24f));

        // Dedicated bottom HelpPanel outside ScrollViewport (exact HC CoopMenuHelpPanel ergonomics!)
        NativeMenuHost.CreateDivider(contentArea, "HelpDivider", new Vector2(0f, -172f), 1280f, 0.36f);
        helpLabel = NativeMenuHost.CreateText(
            contentArea,
            "SelectedOptionHelp",
            "",
            new Vector2(0f, -242f),
            new Vector2(1280f, 118f),
            font,
            fontSize: 30,
            alignment: TextAnchor.UpperLeft,
            color: new Color(0.88f, 0.86f, 0.82f, 0.90f),
            minBestFit: 22);
        statusLabel = NativeMenuHost.CreateText(
            contentArea,
            "SettingsStatusBanner",
            "",
            new Vector2(0f, -330f),
            new Vector2(1280f, 44f),
            font,
            fontSize: 26,
            alignment: TextAnchor.MiddleCenter,
            color: new Color(1f, 0.95f, 0.84f, 0.96f),
            minBestFit: 20);

        // Controls bar: Back button (normal) OR side-by-side Cancel + Confirm CTA (Host Launch Mode)
        if (forHostLaunch)
        {
            if (backButton != null) backButton.gameObject.SetActive(false);

            hostCancelButton = NativeMenuHost.CreateMenuButton(
                controlsArea,
                "HostCancelButton",
                localization.T("返回选档"),
                new Vector2(-280f, -52f),
                font,
                CancelHostLaunchPrompt,
                CancelHostLaunchPrompt,
                keepSelectedOnSubmit: false,
                width: 420f,
                height: 68f,
                fontSize: 38);
            hostConfirmButton = NativeMenuHost.CreateMenuButton(
                controlsArea,
                "HostConfirmButton",
                localization.T("确认配置并进入游戏"),
                new Vector2(240f, -52f),
                font,
                ConfirmHostLaunchPrompt,
                CancelHostLaunchPrompt,
                keepSelectedOnSubmit: false,
                width: 560f,
                height: 68f,
                fontSize: 40);

            if (hostCancelButton != null)
            {
                helpResolvers[hostCancelButton.gameObject] = () => localization.T("返回存档选择界面，暂不开房。");
                screen.backButton = hostCancelButton;
            }
            if (hostConfirmButton != null)
            {
                helpResolvers[hostConfirmButton.gameObject] = () =>
                    localization.T("房主开房前提示：可先核对下方房主联机规则（进入房间后将锁定），配置完成后点击底部按钮直接进入游戏。");
            }
        }
        else
        {
            hostCancelButton = null;
            hostConfirmButton = null;
            if (backButton != null)
            {
                backButton.gameObject.SetActive(true);
                helpResolvers[backButton.gameObject] = () =>
                    localization.T("快捷键：F3 传送队友 · F8 设置 · F9 诊断 · Ctrl+Alt+F12 紧急回椅");
            }
        }

        builtForUi = ui;
        builtForHostOrder = forHostLaunch;
        screenEntry = new NativeMenuScreenEntry(screen, HandleBack, RefreshAllVisuals);
        return true;
    }

    private MenuButton? CreateSkinManagerRow(RectTransform parent, float y, Font? font, Action onCancel)
    {
        var btn = NativeMenuHost.CreateMenuButton(
            parent,
            "SkinManagerEntry",
            FormatSkinManagerLabel(),
            new Vector2(0f, y),
            font,
            () => SetSkinManagerOpen(true),
            onCancel,
            keepSelectedOnSubmit: false,
            width: 1120f,
            height: 70f,
            fontSize: 40);
        if (btn != null)
        {
            helpResolvers[btn.gameObject] = () =>
                localization.T("说明：") + localization.T("集中管理本机大黄蜂外观与联机队友皮肤显示；支持免解压放入文件夹或 .zip 压缩包，联机按核心指纹自动匹配。");
        }
        return btn;
    }

    private SettingRowWidgets? BuildSettingRow(RectTransform parent, SettingDescriptor item, float y, Font? font, Action onCancel)
    {
        var widgets = new SettingRowWidgets(item);
        bool indented = item.ParentId != null;

        if (item.Kind == SettingKind.PercentInput)
        {
            // HC BossHealthParameterRow pattern: native InputField row accepting 0-400 numeric percent.
            widgets.InputRowButton = NativeMenuHost.CreateInputRow(
                parent,
                "Setting_" + item.Id,
                FormatRowLabel(item),
                HealthScalingRules.FormatPercentNumber(HealthScalingSettings.DefaultExtraHealthPerPlayer),
                new Vector2(0f, y),
                7,
                font,
                onCancel,
                (_, _, c) => (c >= '0' && c <= '9') || c == '.' ? c : '\0',
                null,
                out var inputField,
                out var capLabel,
                concealed: false,
                placeholder: "60",
                rowWidth: 1220f,
                rowHeight: 64f);
            if (widgets.InputRowButton == null) return null;

            widgets.InputField = inputField;
            widgets.LabelText = capLabel;
            if (capLabel != null && indented)
            {
                capLabel.fontSize = 34;
                capLabel.rectTransform.anchoredPosition += new Vector2(44f, 0f);
            }
            inputField.onEndEdit.AddListener(val => OnPercentInputEnded(item, val));
            helpResolvers[widgets.InputRowButton.gameObject] = () => BuildSettingHelp(item);
            helpResolvers[inputField.gameObject] = () => BuildSettingHelp(item);
            return widgets;
        }

        widgets.Option = NativeMenuHost.CreateHorizontalOption(
            parent,
            "Setting_" + item.Id,
            FormatRowLabel(item),
            new[] { "" },
            0,
            new Vector2(0f, y),
            font,
            idx => OnHorizontalOptionSelected(item, idx),
            onCancel,
            out var lbl,
            width: 1220f,
            height: 64f,
            indented: indented);
        if (widgets.Option == null) return null;

        AnchorCursor(widgets.Option.leftCursor, 0f);
        AnchorCursor(widgets.Option.rightCursor, 1f);
        widgets.LabelText = lbl;
        helpResolvers[widgets.Option.gameObject] = () => BuildSettingHelp(item);
        return widgets;
    }

    private static void AnchorCursor(Animator? cursor, float side)
    {
        if (cursor == null) return;
        var rect = (RectTransform)cursor.transform;
        // The cloned image is wider than the visible ornament. Anchor its center,
        // rather than its original left pivot, in the gap outside the text columns.
        rect.anchorMin = rect.anchorMax = new Vector2(side, .5f);
        rect.pivot = new Vector2(.5f, .5f);
        rect.anchoredPosition = new Vector2(side == 0f ? -42f : 42f, 0f);
        foreach (var graphic in rect.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
    }

    private void RefreshAllVisuals()
    {
        if (screen == null) return;
        RefreshBindings(force: false);

        bool locked = isConnectedOrHosting() && !hostLaunchMode;
        lastKnownLocked = locked;
        lastKnownLang = localization.ActiveLanguage;

        var font = localization.ResolveUiFont(isTitle: false);
        var titleFont = localization.ResolveUiFont(isTitle: true) ?? font;

        if (titleLabel != null)
        {
            titleLabel.text = localization.T(hostLaunchMode ? "开房前模组配置" : "SilkConnect 设置");
            NativeMenuHost.ApplyFont(titleLabel, titleFont);
        }

        if (skinManagerButton != null)
            NativeMenuHost.SetButtonLabel(skinManagerButton, FormatSkinManagerLabel(), font);

        foreach (var (extPage, extBtn) in extensionButtons)
            NativeMenuHost.SetButtonLabel(extBtn, extPage.EntryLabel, font);

        if (githubButton != null)
            NativeMenuHost.SetButtonLabel(githubButton, "GitHub · gengsha   (" + localization.T("访问主页 ↗") + ")", font);

        foreach (var kv in sectionHeaders)
        {
            kv.Value.text = localization.T(GetCategoryTitleKey(kv.Key));
            NativeMenuHost.ApplyFont(kv.Value, font);
        }

        suppressingOptionCallbacks = true;
        try
        {
            foreach (var item in SettingsCatalog.All)
            {
                if (!rowWidgets.TryGetValue(item.Id, out var w)) continue;
                RefreshSettingRow(w, locked, font);
            }
        }
        finally { suppressingOptionCallbacks = false; }

        if (backButton != null)
            NativeMenuHost.SetButtonLabel(backButton, localization.T("返回"), font);
        if (hostCancelButton != null)
            NativeMenuHost.SetButtonLabel(hostCancelButton, localization.T("返回选档"), font);
        if (hostConfirmButton != null)
            NativeMenuHost.SetButtonLabel(hostConfirmButton, localization.T("确认配置并进入游戏"), font);

        // Relink full vertical navigation cleanly
        var navOrder = new List<Selectable>();
        var catOrder = hostLaunchMode
            ? new[] { SettingCategory.HostRoomRule, SettingCategory.LocalInterface }
            : new[] { SettingCategory.LocalInterface, SettingCategory.HostRoomRule };

        if (!hostLaunchMode && skinManagerButton != null) navOrder.Add(skinManagerButton);
        foreach (var (_, extBtn) in extensionButtons)
        {
            if (extBtn != null) navOrder.Add(extBtn);
        }
        foreach (var cat in catOrder)
        {
            foreach (var item in SettingsCatalog.All)
            {
                if (item.Category == cat && rowWidgets.TryGetValue(item.Id, out var w) && w.PrimarySelectable != null)
                    navOrder.Add(w.PrimarySelectable);
            }
            if (hostLaunchMode && cat == SettingCategory.HostRoomRule && skinManagerButton != null)
                navOrder.Add(skinManagerButton);
        }
        if (githubButton != null) navOrder.Add(githubButton);

        if (hostLaunchMode)
        {
            if (hostConfirmButton != null) navOrder.Add(hostConfirmButton);
            NativeMenuHost.RelinkVerticalNavigation(screen, navOrder, defaultFocus: hostConfirmButton, wrap: false);
            if (hostCancelButton != null && hostConfirmButton != null)
            {
                var confirmNav = hostConfirmButton.navigation;
                confirmNav.selectOnLeft = hostCancelButton;
                confirmNav.selectOnRight = hostCancelButton;
                hostConfirmButton.navigation = confirmNav;

                hostCancelButton.navigation = new Navigation
                {
                    mode = Navigation.Mode.Explicit,
                    selectOnUp = confirmNav.selectOnUp,
                    selectOnDown = confirmNav.selectOnDown,
                    selectOnLeft = hostConfirmButton,
                    selectOnRight = hostConfirmButton
                };
            }
        }
        else
        {
            if (backButton != null) navOrder.Add(backButton);
            NativeMenuHost.RelinkVerticalNavigation(screen, navOrder, defaultFocus: navOrder.Count > 0 ? navOrder[0] : null, wrap: false);
        }

        UpdateHelpAndStatusText();
    }

    private void RefreshSettingRow(SettingRowWidgets w, bool connectedOrHosting, Font? font)
    {
        var item = w.Descriptor;
        bool itemLocked = item.IsLocked(connectedOrHosting);
        bool hasBinding = bindings.TryGetValue(item.Id, out _);
        bool visuallyMuted = itemLocked || !hasBinding;

        Color textColor = visuallyMuted ? new Color(0.58f, 0.56f, 0.54f, 0.86f) : Color.white;

        if (w.LabelText != null)
        {
            w.LabelText.text = FormatRowLabel(item);
            w.LabelText.color = textColor;
            NativeMenuHost.ApplyFont(w.LabelText, font);
        }

        if (item.Kind == SettingKind.PercentInput && w.InputField != null)
        {
            NativeMenuHost.ApplyFont(w.InputField.textComponent, font);
            w.InputField.readOnly = itemLocked || !hasBinding;
            w.InputField.textComponent.color = textColor;
            if (!w.InputField.isFocused)
            {
                w.InputField.SetTextWithoutNotify(FormatCurrentValue(item, connectedOrHosting));
            }
            return;
        }

        if (w.Option == null) return;
        NativeMenuHost.ApplyFont(w.Option.optionText, font);
        w.Option.optionText.color = textColor;

        if (!hasBinding)
        {
            w.Option.SetOptionList(new[] { localization.T("插件未加载") });
            w.Option.SetOptionTo(0);
            return;
        }

        if (itemLocked)
        {
            w.Option.SetOptionList(new[] { FormatCurrentValue(item, connectedOrHosting) });
            w.Option.SetOptionTo(0);
            return;
        }

        BuildOptionChoices(item, out var choices, out int currentIdx);
        w.Option.SetOptionList(choices);
        w.Option.SetOptionTo(Mathf.Clamp(currentIdx, 0, Math.Max(0, choices.Length - 1)));
    }

    private void BuildOptionChoices(SettingDescriptor item, out string[] choices, out int currentIndex)
    {
        var bound = bindings[item.Id];
        if (item.Id == "ux.language")
        {
            choices = new string[item.ChoiceKeys.Length];
            for (int i = 0; i < item.ChoiceKeys.Length; i++)
                choices[i] = localization.T(item.ChoiceKeys[i]);
            var pref = bound.Entry.BoxedValue is LanguagePreference p ? p : LanguagePreference.Auto;
            int idx = Array.IndexOf(SettingsCatalog.LanguagePresets, pref);
            currentIndex = idx >= 0 ? idx : 0;
            return;
        }
        if (item.Id == "rescue.limit")
        {
            choices = new string[SettingsCatalog.RescueLimitPresets.Length];
            for (int i = 0; i < SettingsCatalog.RescueLimitPresets.Length; i++)
                choices[i] = SettingsCatalog.FormatRescueLimit(SettingsCatalog.RescueLimitPresets[i], localization.ActiveLanguage);
            int cur = bound.Entry.BoxedValue is int v ? v : 0;
            currentIndex = SettingsCatalog.RescueLimitToIndex(cur);
            return;
        }
        if (item.Id == "visuals.teammateOpacity")
        {
            choices = new string[SettingsCatalog.TeammateOpacityPresets.Length];
            for (int i = 0; i < SettingsCatalog.TeammateOpacityPresets.Length; i++)
                choices[i] = SettingsCatalog.FormatTeammateOpacity(SettingsCatalog.TeammateOpacityPresets[i], localization.ActiveLanguage);
            float cur = bound.Entry.BoxedValue is float f ? f : 1f;
            currentIndex = SettingsCatalog.TeammateOpacityToIndex(cur);
            return;
        }
        if (item.Id == "targeting.flexible")
        {
            choices = new[] { localization.T("原版"), localization.T("灵活") };
            bool enabled = ReadEffectiveToggle(item, bound.Entry, locked: false);
            currentIndex = enabled ? 1 : 0;
            return;
        }

        choices = new[] { localization.T("关闭"), localization.T("开启") };
        bool toggleVal = ReadEffectiveToggle(item, bound.Entry, locked: false);
        currentIndex = toggleVal ? 1 : 0;
    }

    private void OnHorizontalOptionSelected(SettingDescriptor item, int index)
    {
        if (suppressingOptionCallbacks) return;
        bool locked = isConnectedOrHosting() && !hostLaunchMode;
        if (item.IsLocked(locked) || !bindings.TryGetValue(item.Id, out var bound))
        {
            RefreshAllVisuals();
            return;
        }

        try
        {
            if (item.Id == "ux.language")
            {
                int safe = Mathf.Clamp(index, 0, SettingsCatalog.LanguagePresets.Length - 1);
                bound.Entry.BoxedValue = SettingsCatalog.LanguagePresets[safe];
                bound.File.Save();
            }
            else if (item.Id == "rescue.limit")
            {
                int nextLimit = SettingsCatalog.IndexToRescueLimit(index);
                if (RescuePlugin.Instance is { } rp) rp.SetRescueLimit(nextLimit);
                else { bound.Entry.BoxedValue = nextLimit; bound.File.Save(); }
            }
            else if (item.Id == "visuals.teammateOpacity")
            {
                bound.Entry.BoxedValue = SettingsCatalog.IndexToTeammateOpacity(index);
                bound.File.Save();
            }
            else if (item.Id == "targeting.flexible")
            {
                bool on = index == 1;
                if (TargetingPlugin.Instance is { } tp) tp.SetFlexibleTargeting(on);
                else { bound.Entry.BoxedValue = on; bound.File.Save(); }
            }
            else if (item.Kind == SettingKind.Toggle)
            {
                bound.Entry.BoxedValue = index == 1;
                bound.File.Save();
            }

            SetStatusBanner(localization.T("已保存配置") + " · " + localization.T(item.LabelKey));
            log($"[ux] settings.changed id={item.Id} value={bound.Entry.BoxedValue}");
        }
        catch (Exception ex)
        {
            log($"[ux] settings.changeFailed id={item.Id} error={ex.GetType().Name}");
        }

        RefreshAllVisuals();
    }

    private void OnPercentInputEnded(SettingDescriptor item, string rawText)
    {
        if (item.IsLocked(isConnectedOrHosting() && !hostLaunchMode) || !bindings.TryGetValue(item.Id, out var bound))
        {
            RefreshAllVisuals();
            return;
        }
        if (HealthScalingRules.TryParsePercent(rawText, out float parsed))
        {
            bound.Entry.BoxedValue = parsed;
            bound.File.Save();
            SetStatusBanner(localization.T("已保存配置") + " · " + localization.T(item.LabelKey) + " " + HealthScalingRules.FormatPercentLabel(parsed));
            log($"[ux] settings.changed id={item.Id} value={parsed}");
        }
        else
        {
            SetStatusBanner(localization.T("无效增血参数：请输入 0–400 之间的数值"));
            SilksongUiTheme.PlayCancel();
        }
        RefreshAllVisuals();
    }

    private void CommitFocusedPercentInput()
    {
        // Unfocused rows have already committed onEndEdit. Do not write their formatted
        // display text back to another setting when the host confirms the menu.
        foreach (var row in rowWidgets.Values)
        {
            if (row.InputField != null && row.InputField.isFocused && !row.InputField.readOnly)
            {
                OnPercentInputEnded(row.Descriptor, row.InputField.text);
                return;
            }
        }
    }

    private void UpdateHelpAndStatusText()
    {
        var font = localization.ResolveUiFont(isTitle: false);
        if (helpLabel != null)
        {
            NativeMenuHost.ApplyFont(helpLabel, font);
            var selected = EventSystem.current?.currentSelectedGameObject;
            string text = "";
            if (selected != null && helpResolvers.TryGetValue(selected, out var resolver))
            {
                text = resolver();
            }
            else if (hostLaunchMode)
            {
                text = localization.T("房主开房前提示：可先核对下方房主联机规则（进入房间后将锁定），配置完成后点击底部按钮直接进入游戏。");
            }
            else
            {
                text = localization.T("快捷键：F3 传送队友 · F8 设置 · F9 诊断 · Ctrl+Alt+F12 紧急回椅");
            }
            if (helpLabel.text != text) helpLabel.text = text;
        }

        if (statusLabel != null)
        {
            NativeMenuHost.ApplyFont(statusLabel, font);
            string shown = Time.unscaledTime < statusBannerUntil ? statusBanner : "";
            if (statusLabel.text != shown) statusLabel.text = shown;
        }
    }

    private string BuildSettingHelp(SettingDescriptor item)
    {
        bool locked = isConnectedOrHosting() && !hostLaunchMode;
        string desc = localization.T("说明：") + localization.T(item.DescriptionKey);
        if (item.Id == "room.bossRanking") desc = desc.Replace("F1", ModPackCompatibility.RankingKey.ToString());
        if (item.IsLocked(locked))
            desc = localization.T("联机中已锁定。请先断开联机；房主还需停止开房，再返回此处修改。") + "\n" + desc;
        return desc;
    }

    private string FormatSkinManagerLabel()
    {
        var skins = Skins.SkinsPlugin.Instance;
        if (skins == null) return localization.T("皮肤管理器");
        var active = skins.ActiveLocalPack;
        string cur = active == null ? localization.T("原版外观") : active.DisplayName;
        if (cur.Length > 18) cur = cur.Substring(0, 17) + "…";
        return $"{localization.T("皮肤管理器")}  —  {cur} ({skins.Catalog.Count})";
    }

    private string FormatRowLabel(SettingDescriptor item) =>
        item.ParentId != null ? "↳ " + localization.T(item.LabelKey) : localization.T(item.LabelKey);

    private static string GetCategoryTitleKey(SettingCategory category) => category switch
    {
        SettingCategory.LocalInterface => "界面与体验（本机即时生效）",
        SettingCategory.HostRoomRule => "房主联机规则（开房前设置）",
        _ => "界面与体验（本机即时生效）"
    };

    private void OpenAuthorGithub()
    {
        bool launched = false;
        if (!TestRuntime.IsRoomTest)
        {
            try
            {
                Application.OpenURL(AuthorGithubUrl);
                launched = true;
            }
            catch
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AuthorGithubUrl) { UseShellExecute = true });
                    launched = true;
                }
                catch { }
            }
        }
        SetStatusBanner(localization.Tf("已在浏览器打开 {0}", AuthorGithubUrl));
        log($"[ux] settings.openGithub url={AuthorGithubUrl} launched={launched}");
    }

    private void SetStatusBanner(string message)
    {
        statusBanner = message;
        statusBannerUntil = Time.unscaledTime + 3.5f;
    }

    private string FormatCurrentValue(SettingDescriptor item, bool connectedOrHosting)
    {
        if (!bindings.TryGetValue(item.Id, out var bound))
            return localization.T("插件未加载");

        bool locked = item.IsLocked(connectedOrHosting);
        string raw;
        if (item.Id == "ux.language")
        {
            var pref = bound.Entry.BoxedValue is LanguagePreference p ? p : LanguagePreference.Auto;
            int idx = Array.IndexOf(SettingsCatalog.LanguagePresets, pref);
            raw = localization.T(item.ChoiceKeys[idx >= 0 ? idx : 0]);
        }
        else if (item.Id == "rescue.limit")
        {
            int limit = locked && RescuePlugin.Client is { Connected: true } rc
                ? rc.RescueLimit
                : (bound.Entry.BoxedValue is int v ? v : 0);
            raw = SettingsCatalog.FormatRescueLimit(limit, localization.ActiveLanguage);
        }
        else if (item.Id == "visuals.teammateOpacity")
        {
            float opacity = bound.Entry.BoxedValue is float f ? f : 1.0f;
            raw = SettingsCatalog.FormatTeammateOpacity(opacity, localization.ActiveLanguage);
        }
        else if (item.Kind == SettingKind.PercentInput)
        {
            float param = locked && HealthScalingPlugin.Client is { HasRoomSettings: true } sc
                ? (item.Id == "scaling.ordinaryExtraHealthPercent"
                    ? sc.ActiveSettings.OrdinaryExtraHealthPerPlayer : sc.ActiveSettings.ExtraHealthPerPlayer)
                : (bound.Entry.BoxedValue is float f ? f : HealthScalingSettings.DefaultExtraHealthPerPlayer);
            raw = HealthScalingRules.FormatPercentLabel(param);
        }
        else if (item.Id == "targeting.flexible")
        {
            bool enabled = ReadEffectiveToggle(item, bound.Entry, locked);
            raw = localization.T(enabled ? "灵活" : "原版");
        }
        else if (item.Kind == SettingKind.Toggle)
        {
            bool enabled = ReadEffectiveToggle(item, bound.Entry, locked);
            raw = localization.T(enabled ? "开启" : "关闭");
        }
        else
        {
            raw = bound.Entry.BoxedValue?.ToString() ?? "";
        }

        return locked ? raw + localization.T("（已锁定）") : raw;
    }

    private static bool ReadEffectiveToggle(SettingDescriptor item, ConfigEntryBase entry, bool locked)
    {
        if (locked && RescuePlugin.Client is { Connected: true } rc)
        {
            switch (item.Id)
            {
                case "rescue.enabled": return rc.RescueEnabled;
                case "rescue.bossVictory": return rc.BossVictoryRescue;
                case "rescue.deathSpectate": return rc.SpectateAfterExhaustion;
                case "rescue.entryInvul": return rc.EntryProtectionEnabled;
            }
        }
        if (locked && HealthScalingPlugin.Client is { HasRoomSettings: true } sc)
        {
            switch (item.Id)
            {
                case "scaling.dynamicBossHealth": return sc.ActiveSettings.DynamicBossHealth;
                case "scaling.ordinaryEnemyHealth": return sc.ActiveSettings.EffectiveOrdinaryEnemyHealth;
            }
        }
        if (locked && item.Id == "targeting.flexible" && TargetingPlugin.Client is { HasRoomSettings: true } tc)
            return tc.ActiveSettings.FlexibleTargeting;
        if (locked && item.Id == "room.bossRanking" && RoomPlugin.Client?.CurrentRanking is { } rank)
            return rank.Enabled;
        if (locked && item.Id == "room.syncEncounterDefeats" && RoomPlugin.Client?.RoomSyncEncounterDefeats is { } syncEnc)
            return syncEnc;
        return entry.BoxedValue is bool b && b;
    }

    private void RefreshBindings(bool force)
    {
        if (!force && Time.unscaledTime < nextDiscovery && bindings.Count == SettingsCatalog.All.Length)
            return;
        nextDiscovery = Time.unscaledTime + 2f;

        foreach (var item in SettingsCatalog.All)
        {
            if (bindings.ContainsKey(item.Id)) continue;
            if (!Chainloader.PluginInfos.TryGetValue(item.PluginGuid, out var info) || info?.Instance == null)
                continue;
            var config = info.Instance.Config;
            if (config == null) continue;
            var def = new ConfigDefinition(item.Section, item.Key);
            if (((IDictionary<ConfigDefinition, ConfigEntryBase>)config).TryGetValue(def, out var entry) && entry != null)
                bindings[item.Id] = (config, entry);
        }
    }

    private static SettingDescriptor? FindDescriptor(string id)
    {
        foreach (var item in SettingsCatalog.All)
            if (string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)) return item;
        return null;
    }

    internal void Dispose()
    {
        if (screen != null)
        {
            UnityEngine.Object.Destroy(screen.gameObject);
            screen = null;
        }
    }
}
#endif
