#if WITH_SSMP
using System;
using System.Collections.Generic;
using GlobalEnums;
using SilkConnect.Combat;
using SilkConnect.Rescue;
using SilkConnect.Room;
using SilkConnect.Ux;
using SilkConnect.Visuals;
using SSMP.Api.Client;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SilkConnect.Api;

internal static class SilkConnectApiBridge
{
    private static RoomContextBridge? roomBridge;
    private static CombatAuthorityBridge? combatBridge;
    private static RescueBridge? rescueBridge;
    private static PlayerEventsBridge? playerBridge;
    private static SettingsHostBridge? settingsBridge;
    private static bool avatarEventsWired;

    internal static void AttachRoom(RoomClient client, RoomServer? server)
    {
        roomBridge = new RoomContextBridge(client, server);
        combatBridge ??= new CombatAuthorityBridge();
        playerBridge = new PlayerEventsBridge(client);

        SilkConnectApi.Room = roomBridge;
        SilkConnectApi.Combat = combatBridge;
        SilkConnectApi.Players = playerBridge;

        WireAvatarLifecycle();
        SilkConnectApi.NotifyReady();
    }

    internal static void AttachRescue(RescueClient client)
    {
        rescueBridge = new RescueBridge(client);
        SilkConnectApi.Rescue = rescueBridge;
    }

    internal static void AttachSettings(UxLocalizationRuntime localization, Func<bool> isConnectedOrHosting, Action onChanged)
    {
        settingsBridge = new SettingsHostBridge(localization, isConnectedOrHosting, onChanged);
        SilkConnectApi.Settings = settingsBridge;
    }

    internal static void NotifyConnectionChanged(bool connected) => roomBridge?.RaiseConnectionChanged(connected);
    internal static void NotifyLocalClash(ushort playerId, float x, float y, bool small) =>
        combatBridge?.RaiseLocalClash(new SilkMeleeClashEvent(playerId, isLocal: true, x, y, small));
    internal static void NotifyRemoteClash(ushort playerId, float x, float y, bool small) =>
        combatBridge?.RaiseRemoteClash(new SilkMeleeClashEvent(playerId, isLocal: false, x, y, small));
    internal static void NotifyRescueRevived(ushort playerId, bool isLocal, uint serial, Vector3 position, SilkReviveReason reason) =>
        rescueBridge?.RaiseRevived(new SilkRescueRevivedEvent(playerId, isLocal, serial, position.x, position.y, reason));
    internal static void NotifyCocoonStruck(ushort playerId, uint serial) =>
        rescueBridge?.RaiseCocoonStruck(playerId, serial);

    private static void WireAvatarLifecycle()
    {
        if (avatarEventsWired) return;
        avatarEventsWired = true;
        RemoteAvatarLifecycle.Ready += OnAvatarReady;
        RemoteAvatarLifecycle.Released += OnAvatarReleased;
    }

    private static void OnAvatarReady(IClientPlayer player)
    {
        if (player != null && player.PlayerContainer != null)
            playerBridge?.RaiseAvatarReady(player.Id, player.PlayerContainer);
    }

    private static void OnAvatarReleased(IClientPlayer player)
    {
        if (player != null && player.PlayerContainer != null)
            playerBridge?.RaiseAvatarReleased(player.Id, player.PlayerContainer);
    }

    private sealed class RoomContextBridge : ISilkRoomContext
    {
        private readonly RoomClient client;
        private readonly RoomServer? server;

        internal RoomContextBridge(RoomClient client, RoomServer? server)
        {
            this.client = client;
            this.server = server;
        }

        public bool IsConnected => client.IsConnected;
        public bool IsHost => server?.Api?.NetServer.IsStarted == true;
        public string SessionId => client.SessionId;
        public ushort LocalPlayerId => client.TryGetLocalParticipant(out var id, out _) ? id : ushort.MaxValue;
        public bool TryGetLocalPlayerId(out ushort playerId) => client.TryGetLocalParticipant(out playerId, out _);
        public string LocalPlayerName => client.LocalDisplayName;
        public string CurrentScene => client.LocalSceneName;
        public int CurrentVisit => client.CurrentVisit;
        public bool HasLocalGameplay => client.HasLocalGameplay;

        public void GetSameScenePeers(List<SilkPeerSnapshot> destination)
        {
            if (destination == null) return;
            destination.Clear();
            client.FillSameScenePeers(destination);
        }

        public GameObject? GetRemotePlayerAvatar(ushort playerId)
        {
            var player = client.Api?.ClientManager.GetPlayer(playerId);
            if (player == null || !player.IsInLocalScene || player.PlayerContainer == null ||
                !player.PlayerContainer.activeInHierarchy)
                return null;
            return player.PlayerContainer;
        }

        public event Action<bool>? ConnectionChanged;
        internal void RaiseConnectionChanged(bool connected) => ConnectionChanged?.Invoke(connected);
    }

    private sealed class CombatAuthorityBridge : ISilkCombatAuthority
    {
        public bool IsLocalAuthority(HealthManager? target) => CombatRuntime.IsManagedAuthorityHealth(target);
        public bool IsManagedReplica(HealthManager? target) => target != null && CombatRuntime.IsManagedReplica(target);
        public HealthManager? ResolvePrimaryEnemy(Collider2D? collider) => CombatRuntime.ResolvePrimaryEnemy(collider);
        public bool IsBossOrLockedEncounterActive() => CombatRuntime.IsBossOrLockedEncounterActive();
        public bool IsBossEnemy(HealthManager? target) => CombatRuntime.IsBossEnemy(target);

        public bool TryApplyCoopDamage(HealthManager target, HitInstance hit, ushort? contributorPlayerId, out int appliedDamage) =>
            CombatRuntime.TryApplyAuthoritativeCoopHit(target, hit, contributorPlayerId, out appliedDamage);

        public event Action<SilkMeleeClashEvent>? LocalMeleeClash;
        public event Action<SilkMeleeClashEvent>? RemoteMeleeClash;

        internal void RaiseLocalClash(SilkMeleeClashEvent ev) => LocalMeleeClash?.Invoke(ev);
        internal void RaiseRemoteClash(SilkMeleeClashEvent ev) => RemoteMeleeClash?.Invoke(ev);
    }

    private sealed class RescueBridge : ISilkRescueBridge
    {
        private readonly RescueClient client;
        internal RescueBridge(RescueClient client) => this.client = client;

        public bool IsEnabled => client.Connected && client.RescueEnabled;
        public bool IsLocalDown => client.Down;
        public bool IsLocalSpectating => client.Spectating;

        public bool IsPeerDown(ushort playerId) =>
            client.Peers.TryGetValue(playerId, out var peer) &&
            peer.Life == RescueLife.Down &&
            peer.Scene == client.LocalScene &&
            RescueClient.Now - peer.Seen < RescueParty.FreshnessSeconds;

        public bool TryGetCocoonPosition(ushort playerId, out Vector3 position) =>
            client.TryGetCocoonPosition(playerId, out position);

        public bool TryProposeLocalCocoonMove(Vector2 targetPosition) =>
            client.TryProposeExternalCocoonMove(targetPosition);

        public event Action<SilkRescueRevivedEvent>? Revived;
        public event Action<ushort, uint>? CocoonStruck;

        internal void RaiseRevived(SilkRescueRevivedEvent ev) => Revived?.Invoke(ev);
        internal void RaiseCocoonStruck(ushort playerId, uint serial) => CocoonStruck?.Invoke(playerId, serial);
    }

    private sealed class PlayerEventsBridge : ISilkPlayerEvents
    {
        private readonly RoomClient client;
        internal PlayerEventsBridge(RoomClient client) => this.client = client;

        public bool TryGetPeerVitals(ushort playerId, out SilkPeerVitals vitals) =>
            client.TryGetPeerVitals(playerId, out vitals);

        public bool IsLocalGameplayActionable()
        {
            var gm = GameManager.UnsafeInstance;
            var hero = HeroController.UnsafeInstance;
            if (gm == null || hero == null || PlayerData.instance == null) return false;
            if (gm.GameState != GameState.PLAYING || gm.isPaused || gm.IsInSceneTransition || !gm.HasFinishedEnteringScene)
                return false;
            if (!hero.isActiveAndEnabled || hero.cState.dead || hero.cState.hazardDeath ||
                hero.cState.hazardRespawning || hero.cState.transitioning ||
                hero.controlReqlinquished || !hero.acceptingInput)
                return false;
            if (PlayerData.instance.health <= 0 || PlayerData.instance.atBench || PlayerData.instance.isInventoryOpen)
                return false;
            if (GameCameras.SilentInstance is { IsInCinematic: true }) return false;
            if (UIManager.instance?.uiState != UIState.PLAYING) return false;
            if (Spectate.SpectateRuntime.IsActive) return false;
            if (RescuePlugin.Client is { Down: true }) return false;
            return true;
        }

        public event Action<ushort, GameObject>? RemoteAvatarReady;
        public event Action<ushort, GameObject>? RemoteAvatarReleased;

        internal void RaiseAvatarReady(ushort playerId, GameObject avatar) => RemoteAvatarReady?.Invoke(playerId, avatar);
        internal void RaiseAvatarReleased(ushort playerId, GameObject avatar) => RemoteAvatarReleased?.Invoke(playerId, avatar);
    }

    private sealed class SettingsHostBridge : ISilkSettingsHost
    {
        private readonly UxLocalizationRuntime localization;
        private readonly Func<bool> isConnectedOrHosting;
        private readonly Action onChanged;

        internal SettingsHostBridge(UxLocalizationRuntime localization, Func<bool> isConnectedOrHosting, Action onChanged)
        {
            this.localization = localization;
            this.isConnectedOrHosting = isConnectedOrHosting;
            this.onChanged = onChanged;
        }

        public bool IsConnectedOrHosting => isConnectedOrHosting();
        public string ActiveLanguage => localization.ActiveLanguage;

        public bool RegisterExtensionPage(SilkExtensionPageDescriptor page)
        {
            bool added = SilkExtensionRegistry.Register(page);
            onChanged();
            return added;
        }

        public bool UnregisterExtensionPage(string pageId)
        {
            bool removed = SilkExtensionRegistry.Unregister(pageId);
            if (removed) onChanged();
            return removed;
        }

        public void NotifyExtensionSettingsChanged() => onChanged();
    }
}

/// <summary>
/// Renders any registered SilkExtensionPageDescriptor as a native Silksong MenuScreen sub-page
/// inside the F8 Settings menu, with a permanent non-hideable attribution banner at top and
/// automatic HostRule locking when connected or hosting.
/// </summary>
internal sealed class SilkExtensionPageScreen
{
    private readonly UxLocalizationRuntime localization;
    private readonly Func<bool> isConnectedOrHosting;
    private readonly Func<bool> inHostLaunchMode;
    private readonly Action onBack;

    private UIManager? builtForUi;
    private MenuScreen? screen;
    private NativeMenuScreenEntry? entry;
    private SilkExtensionPageDescriptor? currentPage;
    private Text? titleLabel;
    private Text? attributionLabel;
    private Text? statusLabel;
    private Text? helpLabel;
    private MenuButton? backButton;
    private readonly List<(SilkExtensionSettingItem Item, MenuOptionHorizontal Option, Text? Label)> rows = new();
    private readonly Dictionary<GameObject, Func<string>> helpResolvers = new();
    private bool suppressingCallbacks;

    internal MenuScreen? NativeScreen => screen;

    internal SilkExtensionPageScreen(
        UxLocalizationRuntime localization,
        Func<bool> isConnectedOrHosting,
        Func<bool> inHostLaunchMode,
        Action onBack)
    {
        this.localization = localization;
        this.isConnectedOrHosting = isConnectedOrHosting;
        this.inHostLaunchMode = inHostLaunchMode;
        this.onBack = onBack;
    }

    internal NativeMenuScreenEntry? Prepare(SilkExtensionPageDescriptor page)
    {
        var ui = UIManager.instance;
        if (ui == null || ui.optionsMenuScreen == null || ui.gameOptionsMenuScreen == null) return null;

        if (screen != null)
        {
            UnityEngine.Object.Destroy(screen.gameObject);
            screen = null;
            entry = null;
        }

        currentPage = page;
        builtForUi = ui;
        rows.Clear();
        helpResolvers.Clear();

        var font = localization.ResolveUiFont(isTitle: false);
        var titleFont = localization.ResolveUiFont(isTitle: true) ?? font;

        screen = NativeMenuHost.CreateScreenShell(
            "SilkConnectExtensionScreen_" + page.Id,
            page.Title,
            titleFont,
            onBack,
            out titleLabel,
            out var contentArea,
            out var controlsArea,
            out backButton);
        if (screen == null || contentArea == null || controlsArea == null) return null;

        // Permanent non-hideable attribution header pinned above the scroll viewport.
        if (!string.IsNullOrWhiteSpace(page.AttributionNotice))
        {
            attributionLabel = NativeMenuHost.CreateText(
                contentArea,
                "ExtensionAttributionNotice",
                page.AttributionNotice,
                new Vector2(0f, 344f),
                new Vector2(1300f, 54f),
                font,
                fontSize: 24,
                alignment: TextAnchor.MiddleCenter,
                color: new Color(0.92f, 0.87f, 0.74f, 0.90f),
                minBestFit: 17);
        }

        var items = page.GetItems() ?? Array.Empty<SilkExtensionSettingItem>();
        const float viewportWidth = 1380f;
        const float viewportHeight = 470f;
        float estimatedHeight = Math.Max(viewportHeight, items.Count * 74f + 70f);

        var scroll = NativeMenuHost.CreateScrollViewport(
            contentArea,
            viewportWidth,
            viewportHeight,
            new Vector2(0f, 76f),
            estimatedHeight,
            out var scrollContent);

        float cursorY = -36f;
        foreach (var item in items)
        {
            float rowY = cursorY;
            cursorY -= 74f;
            var option = NativeMenuHost.CreateHorizontalOption(
                scrollContent,
                "ExtSetting_" + item.Id,
                item.Indented ? "↳ " + item.Label : item.Label,
                item.ChoiceLabels,
                item.ReadClampedIndex(),
                new Vector2(0f, rowY),
                font,
                idx => OnRowSelected(item, idx),
                onBack,
                out var lbl,
                width: 1220f,
                height: 64f,
                indented: item.Indented);
            if (option == null) continue;

            var rect = (RectTransform)option.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = new Vector2(0f, rowY);

            AnchorCursor(option.leftCursor, 0f);
            AnchorCursor(option.rightCursor, 1f);
            scroll.AddRow(option);
            rows.Add((item, option, lbl));
            helpResolvers[option.gameObject] = () => BuildHelp(item);
        }

        scrollContent.sizeDelta = new Vector2(viewportWidth, Math.Max(viewportHeight, -cursorY + 24f));
        scroll.verticalNormalizedPosition = 1f;

        NativeMenuHost.CreateDivider(contentArea, "ExtHelpDivider", new Vector2(0f, -172f), 1280f, 0.36f);
        helpLabel = NativeMenuHost.CreateText(
            contentArea,
            "ExtSelectedOptionHelp",
            "",
            new Vector2(0f, -242f),
            new Vector2(1280f, 118f),
            font,
            fontSize: 28,
            alignment: TextAnchor.UpperLeft,
            color: new Color(0.88f, 0.86f, 0.82f, 0.90f),
            minBestFit: 20);
        statusLabel = NativeMenuHost.CreateText(
            contentArea,
            "ExtStatusBanner",
            "",
            new Vector2(0f, -330f),
            new Vector2(1280f, 44f),
            font,
            fontSize: 25,
            alignment: TextAnchor.MiddleCenter,
            color: new Color(1f, 0.95f, 0.84f, 0.96f),
            minBestFit: 18);

        if (backButton != null)
        {
            helpResolvers[backButton.gameObject] = () => localization.T("返回上一级设置页面。");
            screen.backButton = backButton;
        }

        var navOrder = new List<Selectable>(rows.Count + 1);
        for (int i = 0; i < rows.Count; i++)
            navOrder.Add(rows[i].Option);
        if (backButton != null) navOrder.Add(backButton);
        NativeMenuHost.RelinkVerticalNavigation(
            screen,
            navOrder,
            defaultFocus: navOrder.Count > 0 ? navOrder[0] : null,
            wrap: false);

        entry = new NativeMenuScreenEntry(screen, onBack, Refresh);
        Refresh();
        return entry;
    }

    internal void Refresh()
    {
        if (screen == null || currentPage == null || builtForUi != UIManager.instance) return;
        var font = localization.ResolveUiFont(isTitle: false);
        var titleFont = localization.ResolveUiFont(isTitle: true) ?? font;
        bool lockedRoom = isConnectedOrHosting();
        bool hostLaunch = inHostLaunchMode();

        if (titleLabel != null) NativeMenuHost.ApplyFont(titleLabel, titleFont);
        if (attributionLabel != null) NativeMenuHost.ApplyFont(attributionLabel, font);
        if (backButton != null) NativeMenuHost.SetButtonLabel(backButton, localization.T("返回"), font);

        suppressingCallbacks = true;
        try
        {
            foreach (var (item, option, label) in rows)
            {
                bool locked = SilkExtensionRegistry.IsSettingLocked(item.Category, lockedRoom, hostLaunch);
                bool editable = !locked && (item.IsEditable?.Invoke() ?? true);
                int idx = item.ReadClampedIndex();
                option.optionList = item.ChoiceLabels;
                option.SetOptionTo(idx);
                if (label != null)
                {
                    string baseLabel = item.Indented ? "↳ " + item.Label : item.Label;
                    label.text = locked ? baseLabel + " " + localization.T("(已锁定)") : baseLabel;
                    label.color = editable ? new Color(0.96f, 0.95f, 0.92f, 1f) : new Color(0.62f, 0.60f, 0.56f, 0.72f);
                    NativeMenuHost.ApplyFont(label, font);
                }
                if (option.optionText != null)
                {
                    option.optionText.color = editable ? Color.white : new Color(0.65f, 0.63f, 0.58f, 0.75f);
                    NativeMenuHost.ApplyFont(option.optionText, font);
                }
            }
        }
        finally
        {
            suppressingCallbacks = false;
        }

        UpdateHelpAndStatus();
    }

    internal void Tick()
    {
        if (screen == null || !screen.gameObject.activeInHierarchy || currentPage == null) return;
        UpdateHelpAndStatus();
    }

    private void UpdateHelpAndStatus()
    {
        if (currentPage == null) return;
        var font = localization.ResolveUiFont(isTitle: false);
        if (statusLabel != null)
        {
            NativeMenuHost.ApplyFont(statusLabel, font);
            string banner = currentPage.GetStatusBanner?.Invoke() ?? "";
            if (statusLabel.text != banner) statusLabel.text = banner;
        }
        if (helpLabel != null)
        {
            NativeMenuHost.ApplyFont(helpLabel, font);
            var selected = EventSystem.current?.currentSelectedGameObject;
            string text = selected != null && helpResolvers.TryGetValue(selected, out var resolver)
                ? resolver()
                : currentPage.EntryDescription;
            if (helpLabel.text != text) helpLabel.text = text;
        }
    }

    private void OnRowSelected(SilkExtensionSettingItem item, int idx)
    {
        if (suppressingCallbacks) return;
        bool locked = SilkExtensionRegistry.IsSettingLocked(item.Category, isConnectedOrHosting(), inHostLaunchMode());
        bool editable = !locked && (item.IsEditable?.Invoke() ?? true);
        if (!editable)
        {
            Refresh();
            return;
        }
        item.SetIndex(idx);
        Refresh();
    }

    private string BuildHelp(SilkExtensionSettingItem item)
    {
        bool locked = SilkExtensionRegistry.IsSettingLocked(item.Category, isConnectedOrHosting(), inHostLaunchMode());
        string desc = localization.T("说明：") + item.Description;
        if (locked)
            desc = localization.T("联机中已锁定。请先断开联机；房主还需停止开房，再返回此处修改。") + "\n" + desc;
        return desc;
    }

    private static void AnchorCursor(Animator? cursor, float side)
    {
        if (cursor == null) return;
        var rect = (RectTransform)cursor.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(side, .5f);
        rect.pivot = new Vector2(.5f, .5f);
        rect.anchoredPosition = new Vector2(side == 0f ? -42f : 42f, 0f);
        foreach (var graphic in rect.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
    }
}
#endif
