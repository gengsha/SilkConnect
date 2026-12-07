#if WITH_SSMP
// Off-screen same-room teammate arrows.
// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// src/HollowConnect/MapService.cs.
// Read-only consumer of SSMP IClientApi, RoomPlugin.Client, and RescuePlugin.Client;
// zero protocol or file overlap with active Combat/Room work.

using System;
using System.Collections.Generic;
using GlobalEnums;
using SilkConnect.Rescue;
using SilkConnect.Room;
using SSMP.Api.Client;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilkConnect.Ux;

internal sealed class TeammateLocatorOverlay
{
    private readonly UxLocalizationRuntime localization;
    private readonly Func<bool> offscreenEnabled;
    private readonly Func<bool> isSettingsOpen;
    private readonly Func<IClientApi?> getApi;

    private readonly List<OffscreenMarkerLayout> offscreenMarkers = new();
    private GUIStyle? pillStyle;
    private Texture2D? pillBg;

    internal int LastOffscreenCount { get; private set; }
    internal string LastSuppressionReason { get; private set; } = "";
    internal string LastOffscreenSummary => string.Join("; ",
        offscreenMarkers.ConvertAll(m => $"{m.Arrow} {m.PlayerId}@{m.ScreenX:F0},{m.ScreenY:F0}"));
    internal TeammateLocatorOverlay(
        UxLocalizationRuntime localization,
        Func<bool> offscreenEnabled,
        Func<bool> isSettingsOpen,
        Func<IClientApi?> getApi)
    {
        this.localization = localization;
        this.offscreenEnabled = offscreenEnabled;
        this.isSettingsOpen = isSettingsOpen;
        this.getApi = getApi;
    }

    internal void Sample()
    {
        offscreenMarkers.Clear();

        string? reason = GetSuppressionReason();
        LastSuppressionReason = reason ?? "";
        if (reason != null)
        {
            LastOffscreenCount = 0;
            return;
        }

        string lang = localization.ActiveLanguage;
        string localBaseScene = GameManager.GetBaseSceneName(UnitySceneManager.GetActiveScene().name);

        if (offscreenEnabled())
            SampleOffscreen(localBaseScene, lang);

        LastOffscreenCount = offscreenMarkers.Count;
    }

    internal void Draw()
    {
        if (LastSuppressionReason.Length != 0) return;
        if (offscreenMarkers.Count == 0) return;

        EnsureStyles();
        DrawOffscreenMarkers();
    }

    private string? GetSuppressionReason()
    {
        var api = getApi();
        bool connected = api?.NetClient.IsConnected == true || RoomPlugin.Client?.IsConnected == true;
        if (!connected) return "disconnected";

        var gm = GameManager.instance;
        var hero = HeroController.instance;
        if (gm == null || hero == null) return "no-gameplay";
        if (gm.IsInSceneTransition || !gm.HasFinishedEnteringScene) return "transition";
        if (gm.isPaused || gm.GameState != GameState.PLAYING ||
            gm.ui == null || gm.ui.uiState != UIState.PLAYING) return "menu";
        if (api?.UiManager?.ChatBox?.IsOpen == true) return "chat";
        if (ChatComposition.Active) return "composition";
        if (RoomPlugin.Client?.MapService?.IsMapOpen == true) return "map";
        if (isSettingsOpen()) return "settings";

        var selected = EventSystem.current?.currentSelectedGameObject;
        if (selected != null && selected.GetComponent<InputField>()?.isFocused == true)
            return "textField";
        return null;
    }

    private void SampleOffscreen(string localBaseScene, string lang)
    {
        var api = getApi();
        var hero = HeroController.instance;
        var camera = GameCameras.instance != null ? GameCameras.instance.mainCamera : Camera.main;
        if (hero == null || camera == null) return;

        Vector2 heroPos = hero.transform.position;
        float heroZ = hero.transform.position.z;
        float screenW = Screen.width;
        float screenH = Screen.height;
        var seen = new HashSet<ushort>();

        void AddCandidate(ushort id, string name, Vector2 worldPos, PeerLocatorState state)
        {
            if (!seen.Add(id)) return;
            if (state == PeerLocatorState.Spectating) return;

            Vector3 viewport = camera.WorldToViewportPoint(new Vector3(worldPos.x, worldPos.y, heroZ));
            var projected = LocatorRules.ProjectOffscreen(viewport.x, viewport.y, viewport.z, screenW, screenH);
            if (projected.VisibleOnScreen) return;

            float dist = Vector2.Distance(heroPos, worldPos);
            string displayName = string.IsNullOrWhiteSpace(name) ? ("P" + id) : name;
            string text = LocatorRules.FormatOffscreenText(projected.Arrow, displayName, state, dist, lang);

            offscreenMarkers.Add(new OffscreenMarkerLayout
            {
                PlayerId = id,
                ScreenX = projected.ScreenX,
                ScreenY = projected.ScreenY,
                Arrow = projected.Arrow,
                Text = text
            });
        }

        // 1. Prefer live SSMP avatar container position when spawned in local scene.
        if (api?.ClientManager?.Players is { } players)
        {
            foreach (var player in players)
            {
                if (player == null || !player.IsInLocalScene) continue;
                var container = player.PlayerContainer;
                if (container == null || !container.activeInHierarchy) continue;
                var state = ResolvePeerState(player.Id, fallbackDead: false);
                Vector3 pos = container.transform.position;
                AddCandidate(player.Id, player.Username, new Vector2(pos.x, pos.y), state);
            }
        }

        // 2. Fallback to fresh same-room Presence coordinates from RoomPlugin.Client.Teammates()
        // (covers SSMP 0.3.1 AlreadyInScene late-avatar gaps even when RescuePlugin is absent).
        if (RoomPlugin.Client is { IsConnected: true } room)
        {
            foreach (var row in room.Teammates())
            {
                if (row.Own || row.Offline || row.Presence is not { HasPosition: true } p) continue;
                bool sameRoom = row.State.Length == 0 ||
                                string.Equals(row.State, "Down", StringComparison.Ordinal) ||
                                (!string.IsNullOrEmpty(localBaseScene) &&
                                 string.Equals(GameManager.GetBaseSceneName(row.State), localBaseScene, StringComparison.Ordinal));
                if (!sameRoom) continue;
                var state = ResolvePeerState(p.Player, fallbackDead: p.Dead);
                AddCandidate(p.Player, row.Name, new Vector2(p.X, p.Y), state);
            }
        }

        // 3. Fallback to fresh same-room Presence coordinates from RescueClient.Peers
        // (covers downed teammates with hidden avatars or rooms without RoomPlugin presence).
        if (RescuePlugin.Client is { Connected: true } rescue && !string.IsNullOrEmpty(localBaseScene))
        {
            double now = RescueClient.Now;
            foreach (var pair in rescue.Peers)
            {
                var peer = pair.Value;
                if (now - peer.Seen > 2.5) continue;
                string peerBase = string.IsNullOrEmpty(peer.Scene) ? "" : GameManager.GetBaseSceneName(peer.Scene);
                if (!string.Equals(peerBase, localBaseScene, StringComparison.Ordinal)) continue;
                var state = Spectate.SpectateRuntime.IsPeerObserving(pair.Key) ? PeerLocatorState.Spectating : MapRescueLife(peer.Life);
                AddCandidate(pair.Key, peer.Name, new Vector2(peer.X, peer.Y), state);
            }
        }

        if (offscreenMarkers.Count > 1)
            LocatorRules.SeparateVerticalOverlaps(offscreenMarkers, minGap: 30f, minY: 42f, maxY: Math.Max(80f, screenH - 42f));
    }

    private static PeerLocatorState ResolvePeerState(ushort playerId, bool fallbackDead)
    {
        if (Spectate.SpectateRuntime.IsPeerObserving(playerId))
            return PeerLocatorState.Spectating;
        if (RescuePlugin.Client is { Connected: true } rescue && rescue.Peers.TryGetValue(playerId, out var peer))
            return MapRescueLife(peer.Life);
        return fallbackDead ? PeerLocatorState.Down : PeerLocatorState.Alive;
    }

    private static PeerLocatorState MapRescueLife(RescueLife life) =>
        life switch
        {
            RescueLife.Down => PeerLocatorState.Down,
            RescueLife.Spectating => PeerLocatorState.Spectating,
            RescueLife.Returning => PeerLocatorState.Returning,
            _ => PeerLocatorState.Alive
        };

    private void DrawOffscreenMarkers()
    {
        foreach (var marker in offscreenMarkers)
        {
            var content = new GUIContent(marker.Text);
            Vector2 size = pillStyle!.CalcSize(content);
            float w = Mathf.Clamp(size.x + 18f, 88f, 260f);
            float h = 26f;
            float x = Mathf.Clamp(marker.ScreenX - w * 0.5f, 8f, Screen.width - w - 8f);
            float y = Mathf.Clamp(marker.ScreenY - h * 0.5f, 8f, Screen.height - h - 8f);

            pillStyle.normal.textColor = TeammateMapService.PeerColor(marker.PlayerId);
            GUI.Box(new Rect(x, y, w, h), content, pillStyle);
        }
    }

    private void EnsureStyles()
    {
        var font = localization.ResolveUiFont();
        if (pillBg == null)
        {
            pillBg = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave };
            pillBg.SetPixel(0, 0, new Color(0.03f, 0.04f, 0.07f, 0.72f));
            pillBg.Apply();
        }
        pillStyle ??= new GUIStyle(GUI.skin.box)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = false,
            normal = { background = pillBg, textColor = Color.white }
        };
        if (font != null) pillStyle.font = font;
    }

    internal void Dispose()
    {
        if (pillBg != null) UnityEngine.Object.Destroy(pillBg);
        pillBg = null;
    }
}
#endif
