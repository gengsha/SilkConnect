#if WITH_SSMP
// Teammate status and damage ranking overlay layout adapted from HollowConnect v0.3.3
// (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd), TeammateStatusView.cs & DamageRankingView.cs
// — GPL-3.0-only, Copyright (c) 2026 HollowConnect contributors.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GlobalEnums;
using SilkConnect.Combat;
using SilkConnect.Progress;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SilkConnect.Room;

internal readonly struct TeammateRow
{
    internal readonly string Name;
    internal readonly PresencePacket? Presence;
    internal readonly string State;
    internal readonly bool Own;
    internal readonly int? RttMs;
    internal readonly bool Offline;

    internal TeammateRow(string name, PresencePacket? presence, string state,
        bool own = false, int? rttMs = null, bool offline = false) =>
        (Name, Presence, State, Own, RttMs, Offline) = (name, presence, state, own, rttMs, offline);
}

internal sealed class RoomHud
{
    internal const int MaxStatusRows = 8;
    internal const int MaxRankingRows = 8;

    private const float StatusWidth = 330f;
    private const float StatusRowHeight = 29f;
    private const float StatusRowGap = 3f;
    private const float MaskSize = 19f;
    private const float MaskStep = 18f;
    private const float MaskLine = 20f;
    private const int MasksPerLine = 10;
    private const float PrimaryColumnHeight = 148f;
    private const float OverflowColumnHeight = 580f;

    private const float RankWidth = 236f;
    private const float RankRowHeight = 44f;

    private static readonly Color RowWash = new(0.03f, 0.04f, 0.06f, 0.36f);
    private static readonly Color RankWash = new(0.025f, 0.035f, 0.055f, 0.28f);
    private static readonly Color Ivory = new(0.94f, 0.91f, 0.85f, 1f);
    private static readonly Color PeerText = new(0.80f, 0.83f, 0.84f, 0.92f);
    private static readonly Color Muted = new(0.72f, 0.76f, 0.78f, 0.88f);
    private static readonly Color Accent = new(0.66f, 0.82f, 0.96f, 0.92f);
    private static readonly Color PingBlue = new Color32(103, 141, 184, 255);
    private static readonly Color LifebloodBlue = new(0.48f, 0.78f, 0.98f, 1f);
    private static readonly Color DownText = new Color32(221, 168, 152, 255);
    private static readonly Color DownLine = new Color32(166, 114, 103, 160);
    private static readonly Color DividerLine = new(0.75f, 0.77f, 0.74f, 0.65f);
    private static readonly Color TrackColor = new(0.45f, 0.53f, 0.60f, 0.24f);
    private static readonly Color PeerBar = new(0.65f, 0.74f, 0.79f, 0.85f);

    private readonly Func<bool> statusEnabled;
    private bool? statusOverride;
    private bool showRanking = true;
    private Canvas? canvas;
    private RectTransform? statusPanel;
    private RectTransform? rankPanel;
    private RectTransform? rankWashRect;
    private Text? rankTitle;
    private Text? rankContext;
    private Text? rankShortcut;
    private readonly List<StatusRowVisual> statusRows = new();
    private readonly List<RankingRowVisual> rankRows = new();
    private tk2dSpriteDefinition? whiteMaskFrame;
    private tk2dSpriteDefinition? blueMaskFrame;
    private Sprite? fallbackMaskSprite;
    private Font? cachedFont;
    private float nextMaskLookup;
    private readonly List<TeammateRow> sampledRows = new(MaxStatusRows);
    private readonly List<TeammateRow> displayedRows = new(MaxStatusRows);
    private RankingPacket? displayedRanking;
    private ulong displayedLocalConnection;
    private int displayedHeight;
    private Font? displayedFont;
    private bool statusDrawn;
    private float statusBottom, nextRankingDraw;

    private static bool SameStatus(TeammateRow a, TeammateRow b) =>
        a.Name == b.Name && a.State == b.State && a.Own == b.Own && a.RttMs == b.RttMs && a.Offline == b.Offline &&
        a.Presence?.Health == b.Presence?.Health && a.Presence?.Temporary == b.Presence?.Temporary &&
        a.Presence?.Dead == b.Presence?.Dead;
    internal int RenderedStatusCount { get; private set; }
    internal int RenderedRankingCount { get; private set; }
    internal bool UsingNativeMasks => whiteMaskFrame?.material != null || fallbackMaskSprite != null;

    internal RoomHud(Func<bool> statusEnabled) => this.statusEnabled = statusEnabled;

    internal bool StatusEnabled => statusOverride ?? statusEnabled();
    internal void SetStatusOverride(bool? enabled) => statusOverride = enabled;
    internal bool RankingVisible(RoomClient client) => showRanking && client.CurrentRanking is { Enabled: true, Rows.Length: > 0 };

    private float nextRefresh;

    internal void Refresh(RoomClient client)
    {
        using var trace = PerformanceTrace.BeginSync(12);
        if (SuppressionReason(client, ChatComposition.Active) != null)
        {
            if (canvas != null) canvas.enabled = false;
            RenderedStatusCount = 0;
            RenderedRankingCount = 0;
            return;
        }

        if (Time.unscaledTime < nextRefresh) return;
        nextRefresh = Time.unscaledTime + 0.1f;

        sampledRows.Clear();
        if (StatusEnabled)
            foreach (var row in client.Teammates())
            {
                sampledRows.Add(row);
                if (sampledRows.Count == MaxStatusRows) break;
            }
        var ranking = RankingVisible(client) ? client.CurrentRanking : null;
        if (sampledRows.Count == 0 && ranking == null)
        {
            if (canvas != null) canvas.enabled = false;
            RenderedStatusCount = 0;
            RenderedRankingCount = 0;
            return;
        }

        EnsureCanvas();
        var oldWhite = whiteMaskFrame;
        var oldBlue = blueMaskFrame;
        var oldFallback = fallbackMaskSprite;
        ResolveNativeMasks();
        var font = ResolveFont();
        if (!canvas!.enabled) canvas.enabled = true;
        if (displayedHeight != Screen.height)
        {
            displayedHeight = Screen.height;
            canvas.scaleFactor = Mathf.Clamp(displayedHeight / 760f, 0.75f, 1.5f);
        }

        bool fontChanged = font != displayedFont;
        bool statusChanged = !statusDrawn || sampledRows.Count != displayedRows.Count || fontChanged ||
            oldWhite != whiteMaskFrame || oldBlue != blueMaskFrame || oldFallback != fallbackMaskSprite;
        for (int i = 0; !statusChanged && i < sampledRows.Count; i++)
            statusChanged = !SameStatus(sampledRows[i], displayedRows[i]);
        float priorBottom = statusBottom;
        if (statusChanged)
        {
            statusBottom = RenderStatusRows(sampledRows, font);
            displayedRows.Clear();
            displayedRows.AddRange(sampledRows);
            statusDrawn = true;
        }
        RenderedStatusCount = sampledRows.Count;

        if (ranking != null)
        {
            client.TryGetLocalParticipant(out _, out ulong connection);
            bool redrawImmediately = displayedRanking == null || displayedLocalConnection != connection || fontChanged ||
                priorBottom != statusBottom || displayedRanking.EncounterId != ranking.EncounterId ||
                displayedRanking.Attempt != ranking.Attempt || displayedRanking.Epoch != ranking.Epoch ||
                displayedRanking.Visit != ranking.Visit || displayedRanking.Finished != ranking.Finished ||
                displayedRanking.Completed != ranking.Completed;
            if (redrawImmediately || displayedRanking != ranking && Time.unscaledTime >= nextRankingDraw)
            {
                RenderRankingBoard(ranking, font, statusBottom, connection);
                displayedRanking = ranking;
                displayedLocalConnection = connection;
                nextRankingDraw = Time.unscaledTime + .5f;
            }
            RenderedRankingCount = Math.Min(ranking.Rows.Length, MaxRankingRows);
        }
        else
        {
            if (displayedRanking != null && rankPanel != null) rankPanel.gameObject.SetActive(false);
            displayedRanking = null;
            RenderedRankingCount = 0;
        }
        displayedFont = font;
    }

    private float RenderStatusRows(List<TeammateRow> players, Font font)
    {
        if (statusPanel == null) return 0f;
        statusPanel.gameObject.SetActive(players.Count > 0);
        float y = 0f;
        float maxPrimaryY = 0f;
        int column = 0;
        for (int i = 0; i < players.Count; i++)
        {
            var value = players[i];
            int white = value.Presence != null && !value.Offline && !value.Presence.Dead ? value.Presence.Health : 0;
            int blue = value.Presence != null && !value.Offline && !value.Presence.Dead ? value.Presence.Temporary : 0;
            int count = white + blue;
            bool showMasks = count > 0 && (value.State.Length == 0 || value.Own);
            int maskLines = showMasks ? Math.Max(1, (count + MasksPerLine - 1) / MasksPerLine) : 1;
            float height = StatusRowHeight + MaskLine * (maskLines - 1);
            float columnHeight = column == 0 ? PrimaryColumnHeight : OverflowColumnHeight;
            if (y > 0f && y + height > columnHeight)
            {
                column++;
                y = 0f;
            }
            if (statusRows.Count <= i) statusRows.Add(new StatusRowVisual(statusPanel, font));
            var row = statusRows[i];
            row.Rect.gameObject.SetActive(true);
            row.Rect.anchoredPosition = new Vector2(-column * (StatusWidth + 10f), -y);
            row.Rect.sizeDelta = new Vector2(StatusWidth, height);
            row.Apply(value, font, white, blue, showMasks, whiteMaskFrame, blueMaskFrame, fallbackMaskSprite);
            y += height + StatusRowGap;
            if (column == 0) maxPrimaryY = Math.Max(maxPrimaryY, y);
        }
        for (int i = players.Count; i < statusRows.Count; i++)
            statusRows[i].Rect.gameObject.SetActive(false);
        return maxPrimaryY;
    }

    private void RenderRankingBoard(RankingPacket ranking, Font font, float statusBottom, ulong localConn)
    {
        if (rankPanel == null || rankTitle == null || rankContext == null || rankShortcut == null) return;
        rankPanel.gameObject.SetActive(true);
        float topOffset = statusBottom > 0f ? 28f + statusBottom + 18f : 36f;
        rankPanel.anchoredPosition = new Vector2(-28f, -topOffset);

        rankTitle.font = font;
        rankContext.font = font;
        rankShortcut.font = font;
        rankTitle.text = ranking.Finished ? (ranking.Completed ? "本轮结算" : "本轮结束") : "伤害占比";
        string scope = string.IsNullOrEmpty(ranking.Title) ? "Boss 战" : ranking.Title;
        rankContext.text = ranking.Finished
            ? scope + (ranking.Completed ? " · 已击败" : " · 已结束")
            : scope + " · 累计";

        var visible = ranking.Rows.Take(MaxRankingRows).ToList();
        if (localConn != 0 && visible.All(r => r.Connection != localConn))
        {
            var own = ranking.Rows.FirstOrDefault(r => r.Connection == localConn);
            if (own.Connection == localConn && visible.Count > 0)
                visible[visible.Count - 1] = own;
        }

        long total = 0;
        foreach (var row in ranking.Rows) total += Math.Max(0, row.Damage);

        while (rankRows.Count < visible.Count)
            rankRows.Add(new RankingRowVisual(rankPanel, font));

        for (int i = 0; i < rankRows.Count; i++)
        {
            var visual = rankRows[i];
            visual.Root.SetActive(i < visible.Count);
            if (i >= visible.Count) continue;
            var entry = visible[i];
            bool ownRow = localConn != 0 && entry.Connection == localConn;
            double ratio = total > 0 ? (double)Math.Max(0, entry.Damage) / total : 0d;
            visual.Apply(i, entry.Name, ownRow, ratio, font);
        }

        float bodyBottom = 92f + visible.Count * RankRowHeight;
        rankPanel.sizeDelta = new Vector2(RankWidth, bodyBottom + 28f);
        if (rankWashRect != null) rankWashRect.sizeDelta = new Vector2(RankWidth + 24f, bodyBottom + 42f);
        rankShortcut.rectTransform.anchoredPosition = new Vector2(0f, -bodyBottom);
        rankShortcut.text = ModPackCompatibility.RankingKey.ToString();
    }

    private void ResolveNativeMasks()
    {
        if (whiteMaskFrame?.material != null && blueMaskFrame?.material != null) return;
        if (Time.unscaledTime < nextMaskLookup) return;
        nextMaskLookup = Time.unscaledTime + 1.5f;

        var animator = NativeMaskGraphic.FindHudAnimator();
        if (animator != null)
        {
            whiteMaskFrame ??= NativeMaskGraphic.ReadFrame(animator, "Health Idle", "Idle", "Health Full");
            blueMaskFrame ??= NativeMaskGraphic.ReadFrame(animator, "Blue Idle", "Blue Health Idle", "Lifeblood Idle");
        }
        if (fallbackMaskSprite == null)
            NativeInventoryAtlas.TryGetSprite("Hornet_Spool_Upgrade_Shop_Icon_Heart", out fallbackMaskSprite, out _);
    }

    private Font ResolveFont()
    {
        if (cachedFont != null) return cachedFont;
        cachedFont = Resources.FindObjectsOfTypeAll<Font>()
            .FirstOrDefault(f => f != null && (f.name.IndexOf("NotoSerifCJK", StringComparison.OrdinalIgnoreCase) >= 0 ||
                f.name.IndexOf("SourceHan", StringComparison.OrdinalIgnoreCase) >= 0))
            ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        return cachedFont;
    }

    private void EnsureCanvas()
    {
        if (canvas != null) return;
        var root = new GameObject("SilkConnect HUD", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup))
        {
            hideFlags = HideFlags.DontSave
        };
        UnityEngine.Object.DontDestroyOnLoad(root);
        root.layer = 5;
        canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 100;
        var group = root.GetComponent<CanvasGroup>();
        group.interactable = false;
        group.blocksRaycasts = false;

        statusPanel = Rect("Teammate Status", root.transform, 0, 0, StatusWidth, PrimaryColumnHeight);
        statusPanel.anchorMin = statusPanel.anchorMax = statusPanel.pivot = Vector2.one;
        statusPanel.anchoredPosition = new Vector2(-28f, -24f);

        rankPanel = Rect("Damage Ranking", root.transform, 0, 0, RankWidth, 240f);
        rankPanel.anchorMin = rankPanel.anchorMax = rankPanel.pivot = Vector2.one;
        rankPanel.anchoredPosition = new Vector2(-28f, -210f);
        rankWashRect = Fill("Wash", rankPanel, -12f, -12f, RankWidth + 24f, 260f, RankWash).rectTransform;

        bool IsOrnament(string n) => n.IndexOf("fleur", StringComparison.OrdinalIgnoreCase) >= 0 ||
            n.IndexOf("divider", StringComparison.OrdinalIgnoreCase) >= 0 ||
            n.IndexOf("flourish", StringComparison.OrdinalIgnoreCase) >= 0;
        var ornament = Resources.FindObjectsOfTypeAll<Sprite>().FirstOrDefault(s => s != null && IsOrnament(s.name));
        if (ornament != null)
        {
            var deco = Fill("Ornament", rankPanel, 0f, -2f, RankWidth, 22f, Ivory);
            deco.sprite = ornament;
            deco.preserveAspect = true;
            deco.rectTransform.pivot = new Vector2(0.5f, 0.5f);
            deco.rectTransform.anchoredPosition = new Vector2(RankWidth * 0.5f, -8f);
        }
        Fill("Divider Left", rankPanel, 0f, 8f, 92f, 1f, DividerLine);
        Fill("Divider Right", rankPanel, RankWidth - 92f, 8f, 92f, 1f, DividerLine);

        var font = ResolveFont();
        rankTitle = Label("Title", rankPanel, 0f, 20f, RankWidth, 34f, 20, TextAnchor.MiddleCenter, font, Ivory);
        rankContext = Label("Context", rankPanel, 0f, 56f, RankWidth, 22f, 13, TextAnchor.MiddleCenter, font, Muted);
        rankShortcut = Label("Shortcut", rankPanel, 0f, 200f, RankWidth, 20f, 13, TextAnchor.MiddleCenter, font, Muted);
        rankPanel.gameObject.SetActive(false);
    }

    internal void Capture(RenderTexture target)
    {
        if (canvas == null || !canvas.enabled) return;
        var cameraObject = new GameObject("SilkConnect HUD capture") { hideFlags = HideFlags.DontSave };
        var camera = cameraObject.AddComponent<Camera>();
        camera.enabled = false;
        camera.clearFlags = CameraClearFlags.Depth;
        camera.orthographic = true;
        camera.cullingMask = 1 << 5; // UI; the capture uses an independent camera and depth buffer.
        camera.targetTexture = target;
        try
        {
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = camera;
            canvas.planeDistance = 1;
            canvas.scaleFactor = Mathf.Clamp(target.height / 760f, 0.75f, 1.5f);
            Canvas.ForceUpdateCanvases();
            camera.Render();
        }
        finally
        {
            canvas.worldCamera = null;
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            camera.targetTexture = null;
            UnityEngine.Object.Destroy(cameraObject);
        }
    }

    internal void HandleRankingKey(RoomClient client, Event input)
    {
        if (input.type != EventType.KeyDown || input.keyCode != ModPackCompatibility.RankingKey || ModPackCompatibility.MenuOpen ||
            client.CurrentRanking is not { Enabled: true } || SuppressionReason(client, ChatComposition.Active) != null) return;
        showRanking = !showRanking;
        input.Use();
    }

    internal static string? SuppressionReason(RoomClient client, bool composing)
    {
        if (!client.IsConnected || !client.HasLocalGameplay) return "session";
        var manager = GameManager.instance;
        if (manager == null || manager.IsInSceneTransition) return "transition";
        if (manager.isPaused || manager.GameState != GameState.PLAYING ||
            manager.ui == null || manager.ui.uiState != UIState.PLAYING) return "menu";
        if (client.Api?.UiManager.ChatBox.IsOpen == true) return "chat";
        if (composing) return "composition";
        var selected = EventSystem.current?.currentSelectedGameObject;
        return selected != null && (selected.GetComponent<InputField>()?.isFocused == true ||
            selected.GetComponent<TMP_InputField>()?.isFocused == true) ? "textField" : null;
    }

    internal static string? TeleportHotkeySuppressionReason(RoomClient client, bool composing)
    {
        if (!client.IsConnected || !client.HasLocalGameplay) return "session";
        var manager = GameManager.instance;
        if (manager == null || manager.isPaused || manager.GameState != GameState.PLAYING ||
            manager.ui == null || manager.ui.uiState != UIState.PLAYING) return "menu";
        if (ModPackCompatibility.MenuOpen) return "menu";
        if (Ux.UxPlugin.Instance is { IsSettingsOpen: true } or { IsLanMenuOpen: true } or { IsSkinManagerOpen: true })
            return "menu";
        if (client.Api?.UiManager.ChatBox.IsOpen == true) return "chat";
        if (composing) return "composition";
        var selected = EventSystem.current?.currentSelectedGameObject;
        return selected != null && (selected.GetComponent<InputField>()?.isFocused == true ||
            selected.GetComponent<TMP_InputField>()?.isFocused == true) ? "textField" : null;
    }

    private static RectTransform Rect(string name, Transform parent, float x, float top, float width, float height)
    {
        var child = new GameObject(name, typeof(RectTransform)) { layer = 5 };
        var rect = (RectTransform)child.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.up;
        rect.anchoredPosition = new Vector2(x, -top);
        rect.sizeDelta = new Vector2(width, height);
        return rect;
    }

    private static Image Fill(string name, Transform parent, float x, float top, float width, float height, Color color)
    {
        var image = Rect(name, parent, x, top, width, height).gameObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private static Text Label(string name, Transform parent, float x, float top, float width, float height,
        int size, TextAnchor alignment, Font font, Color color)
    {
        var text = Rect(name, parent, x, top, width, height).gameObject.AddComponent<Text>();
        text.font = font;
        text.fontSize = size;
        text.color = color;
        text.alignment = alignment;
        text.supportRichText = false;
        text.raycastTarget = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        var shadow = text.gameObject.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.8f);
        shadow.effectDistance = new Vector2(1f, -1f);
        return text;
    }

    private static void SetEllipsized(Text label, string text, string suffix, float maxWidth)
    {
        label.text = text + suffix;
        if (label.preferredWidth <= maxWidth || text.Length <= 1) return;
        var elements = StringInfo.ParseCombiningCharacters(text);
        for (int i = elements.Length - 1; i >= 0; i--)
        {
            label.text = text.Substring(0, elements[i]) + "…" + suffix;
            if (label.preferredWidth <= maxWidth) break;
        }
    }

    private sealed class StatusRowVisual
    {
        internal RectTransform Rect { get; }
        private readonly CanvasGroup group;
        private readonly Image marker;
        private readonly Text name;
        private readonly Text ping;
        private readonly RectTransform badge;
        private readonly Text badgeLabel;
        private readonly Image badgeLeftLine;
        private readonly Image badgeRightLine;
        private readonly List<NativeMaskGraphic> tk2dMasks = new();
        private readonly List<Image> spriteMasks = new();
        private string? lastName;

        internal StatusRowVisual(Transform parent, Font font)
        {
            Rect = RoomHud.Rect("Teammate", parent, 0f, 0f, StatusWidth, StatusRowHeight);
            group = Rect.gameObject.AddComponent<CanvasGroup>();
            group.blocksRaycasts = false;
            var bg = Rect.gameObject.AddComponent<Image>();
            bg.color = RowWash;
            bg.raycastTarget = false;

            marker = Fill("Local Marker", Rect, 0f, 7f, 2.5f, 15f, Accent);
            name = Label("Name", Rect, 9f, 0f, 84f, StatusRowHeight, 15, TextAnchor.MiddleLeft, font, Ivory);
            ping = Label("Ping", Rect, 95f, 0f, 52f, StatusRowHeight, 13, TextAnchor.MiddleRight, font, PingBlue);

            badge = RoomHud.Rect("Status Badge", Rect, StatusWidth - 168f, 0f, 160f, StatusRowHeight);
            badgeLabel = Label("Label", badge, 18f, 0f, 124f, StatusRowHeight, 13, TextAnchor.MiddleCenter, font, DownText);
            badgeLeftLine = Fill("Rule Left", badge, 0f, (StatusRowHeight - 1f) * 0.5f, 14f, 1f, DownLine);
            badgeRightLine = Fill("Rule Right", badge, 146f, (StatusRowHeight - 1f) * 0.5f, 14f, 1f, DownLine);
        }

        internal void Apply(TeammateRow row, Font font, int white, int blue, bool showMasks,
            tk2dSpriteDefinition? whiteFrame, tk2dSpriteDefinition? blueFrame, Sprite? fallbackSprite)
        {
            if (name.font != font) name.font = ping.font = badgeLabel.font = font;
            if (lastName != row.Name)
            {
                lastName = row.Name;
                SetEllipsized(name, row.Name, "", 84f);
            }

            bool down = row.Presence is { Dead: true } && !row.Offline;
            marker.gameObject.SetActive(row.Own);
            group.alpha = row.Offline ? 0.42f : 1f;
            name.color = down ? Muted : Ivory;

            int? rtt = row.Offline ? null : row.RttMs;
            ping.text = rtt.HasValue ? Math.Min(9999, Math.Max(0, rtt.Value)).ToString(CultureInfo.InvariantCulture) + " ms" : "—";
            ping.color = rtt.HasValue ? PingBlue : Muted;

            int count = showMasks ? white + blue : 0;
            bool useTk2d = count > 0 && whiteFrame?.material != null;
            bool useSprite = count > 0 && !useTk2d && fallbackSprite != null;

            bool showBadge = !useTk2d && !useSprite;
            badge.gameObject.SetActive(showBadge);
            if (showBadge)
            {
                string label = row.Offline ? "离线"
                    : down ? "倒地"
                    : row.State.Length > 0 ? row.State
                    : row.Presence != null ? $"{row.Presence.Health}/{row.Presence.Capacity}"
                    : "—";
                badgeLabel.text = label;
                badgeLabel.color = down ? DownText : Muted;
                bool showRules = down || row.Offline;
                badgeLeftLine.enabled = badgeRightLine.enabled = showRules;
            }

            if (useTk2d)
            {
                while (tk2dMasks.Count < count)
                {
                    var icon = RoomHud.Rect("Mask", Rect, 0f, 0f, MaskSize, MaskSize).gameObject.AddComponent<NativeMaskGraphic>();
                    icon.raycastTarget = false;
                    tk2dMasks.Add(icon);
                }
                for (int i = 0; i < tk2dMasks.Count; i++)
                {
                    var icon = tk2dMasks[i];
                    icon.gameObject.SetActive(i < count);
                    if (i >= count) continue;
                    bool isBlue = i >= white;
                    icon.SetFrame(isBlue && blueFrame?.material != null ? blueFrame : whiteFrame);
                    icon.color = isBlue && blueFrame?.material == null ? LifebloodBlue : Color.white;
                    PositionMask(icon.rectTransform, i, count);
                }
                for (int i = 0; i < spriteMasks.Count; i++) spriteMasks[i].gameObject.SetActive(false);
            }
            else if (useSprite)
            {
                while (spriteMasks.Count < count)
                {
                    var icon = RoomHud.Rect("MaskIcon", Rect, 0f, 0f, MaskSize, MaskSize).gameObject.AddComponent<Image>();
                    icon.raycastTarget = false;
                    icon.preserveAspect = true;
                    spriteMasks.Add(icon);
                }
                for (int i = 0; i < spriteMasks.Count; i++)
                {
                    var icon = spriteMasks[i];
                    icon.gameObject.SetActive(i < count);
                    if (i >= count) continue;
                    icon.sprite = fallbackSprite;
                    icon.color = i < white ? Ivory : LifebloodBlue;
                    PositionMask(icon.rectTransform, i, count);
                }
                for (int i = 0; i < tk2dMasks.Count; i++) tk2dMasks[i].gameObject.SetActive(false);
            }
            else
            {
                for (int i = 0; i < tk2dMasks.Count; i++) tk2dMasks[i].gameObject.SetActive(false);
                for (int i = 0; i < spriteMasks.Count; i++) spriteMasks[i].gameObject.SetActive(false);
            }
        }

        private static void PositionMask(RectTransform rect, int index, int total)
        {
            int col = index % MasksPerLine;
            int line = index / MasksPerLine;
            int onLine = Math.Min(MasksPerLine, total - line * MasksPerLine);
            rect.anchoredPosition = new Vector2(
                StatusWidth - 8f - (onLine - col - 1) * MaskStep - MaskSize,
                -(StatusRowHeight - MaskSize) * 0.5f - line * MaskLine);
        }
    }

    private sealed class RankingRowVisual
    {
        internal GameObject Root { get; }
        private readonly RectTransform rect;
        private readonly Text name;
        private readonly Text percent;
        private readonly Image bar;

        internal RankingRowVisual(Transform parent, Font font)
        {
            rect = RoomHud.Rect("Rank Row", parent, 0f, 0f, RankWidth, RankRowHeight);
            Root = rect.gameObject;
            name = Label("Name", rect, 0f, 0f, 168f, 26f, 16, TextAnchor.MiddleLeft, font, Ivory);
            percent = Label("Percent", rect, 170f, 0f, 66f, 26f, 18, TextAnchor.MiddleRight, font, Ivory);
            Fill("Track", rect, 0f, 30f, RankWidth, 2.5f, TrackColor);
            bar = Fill("Contribution", rect, 0f, 30f, RankWidth, 2.5f, Ivory);
        }

        internal void Apply(int index, string playerName, bool ownRow, double ratio, Font font)
        {
            if (name.font != font) name.font = percent.font = font;
            rect.anchoredPosition = new Vector2(0f, -92f - index * RankRowHeight);
            SetEllipsized(name, playerName, ownRow ? " · 你" : "", 168f);
            name.color = ownRow ? Ivory : PeerText;
            percent.text = (ratio * 100d).ToString("0.0", CultureInfo.InvariantCulture) + "%";
            percent.color = ownRow ? Ivory : PeerText;
            bar.rectTransform.sizeDelta = new Vector2((float)(RankWidth * Math.Max(0d, Math.Min(1d, ratio))), 2.5f);
            bar.color = ownRow ? Ivory : PeerBar;
        }
    }
}
#endif
