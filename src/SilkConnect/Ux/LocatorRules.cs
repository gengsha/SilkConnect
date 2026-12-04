// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// src/HollowConnect.Core/Geometry.cs & src/HollowConnect/MapService.cs.
// Pure C# off-screen edge projection, overlap de-cluttering, and cross-room teammate aggregation.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Ux;

public enum PeerLocatorState
{
    Alive = 0,
    Down = 1,
    Spectating = 2,
    Returning = 3,
    Offline = 4
}

public readonly struct OffscreenEdgeResult
{
    public bool VisibleOnScreen { get; }
    public float ScreenX { get; }
    public float ScreenY { get; }
    public string Arrow { get; }

    public OffscreenEdgeResult(bool visibleOnScreen, float screenX, float screenY, string arrow)
    {
        VisibleOnScreen = visibleOnScreen;
        ScreenX = screenX;
        ScreenY = screenY;
        Arrow = arrow;
    }
}

public sealed class OffscreenMarkerLayout
{
    public ushort PlayerId { get; set; }
    public float ScreenX { get; set; }
    public float ScreenY { get; set; }
    public string Arrow { get; set; } = "";
    public string Text { get; set; } = "";
}

public readonly struct CrossRoomInput
{
    public ushort PlayerId { get; }
    public string Name { get; }
    public string Scene { get; }
    public string DisplayLocation { get; }
    public PeerLocatorState State { get; }
    public bool Fresh { get; }

    public CrossRoomInput(ushort playerId, string name, string scene, string displayLocation, PeerLocatorState state, bool fresh)
    {
        PlayerId = playerId;
        Name = name;
        Scene = scene;
        DisplayLocation = displayLocation;
        State = state;
        Fresh = fresh;
    }
}

public readonly struct CrossRoomRow
{
    public ushort PlayerId { get; }
    public string Name { get; }
    public string Scene { get; }
    public string FormattedLine { get; }
    public PeerLocatorState State { get; }

    public CrossRoomRow(ushort playerId, string name, string scene, string formattedLine, PeerLocatorState state)
    {
        PlayerId = playerId;
        Name = name;
        Scene = scene;
        FormattedLine = formattedLine;
        State = state;
    }
}

public static class LocatorRules
{
    public const int DefaultMaxCrossRoomRows = 6;

    public static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    public static void Edge(float dx, float dy, float halfWidth, float halfHeight, out float x, out float y)
    {
        halfWidth = Math.Max(1f, halfWidth);
        halfHeight = Math.Max(1f, halfHeight);
        if (!IsFinite(dx) || !IsFinite(dy) || Math.Abs(dx) + Math.Abs(dy) < 0.001f)
        {
            x = halfWidth;
            y = 0f;
            return;
        }
        float scaleX = Math.Abs(dx) < 0.001f ? float.MaxValue : halfWidth / Math.Abs(dx);
        float scaleY = Math.Abs(dy) < 0.001f ? float.MaxValue : halfHeight / Math.Abs(dy);
        float scale = Math.Min(scaleX, scaleY);
        x = dx * scale;
        y = dy * scale;
    }

    public static OffscreenEdgeResult ProjectOffscreen(
        float viewportX,
        float viewportY,
        float viewportZ,
        float screenWidth,
        float screenHeight,
        float marginX = 112f,
        float marginY = 54f)
    {
        if (!IsFinite(viewportX) || !IsFinite(viewportY) || !IsFinite(viewportZ) ||
            screenWidth <= 1f || screenHeight <= 1f)
        {
            return new OffscreenEdgeResult(true, 0f, 0f, "");
        }

        if (viewportZ > 0f && viewportX >= 0f && viewportX <= 1f && viewportY >= 0f && viewportY <= 1f)
            return new OffscreenEdgeResult(true, 0f, 0f, "");

        // Convert Unity viewport (origin bottom-left) to IMGUI screen center delta (Y downwards).
        float dx = (viewportX - 0.5f) * screenWidth;
        float dy = (0.5f - viewportY) * screenHeight;
        if (viewportZ < 0f)
        {
            dx = -dx;
            dy = -dy;
        }

        float halfW = Math.Max(30f, screenWidth * 0.5f - marginX);
        float halfH = Math.Max(30f, screenHeight * 0.5f - marginY);
        Edge(dx, dy, halfW, halfH, out float ex, out float ey);

        string arrow = Math.Abs(dx) >= Math.Abs(dy)
            ? (dx >= 0f ? "▶" : "◀")
            : (dy >= 0f ? "▼" : "▲");

        return new OffscreenEdgeResult(false, screenWidth * 0.5f + ex, screenHeight * 0.5f + ey, arrow);
    }

    public static void SeparateVerticalOverlaps(
        IList<OffscreenMarkerLayout> markers,
        float minGap = 28f,
        float minY = 36f,
        float maxY = 1040f)
    {
        if (markers.Count <= 1) return;
        // Partition into horizontal edge clusters (e.g. left / middle / right) so an
        // opposite-edge marker at an intermediate Y cannot hide a same-edge overlap.
        var byX = markers.OrderBy(m => m.ScreenX).ThenBy(m => m.PlayerId).ToList();
        var clusters = new List<List<OffscreenMarkerLayout>>();
        foreach (var marker in byX)
        {
            if (clusters.Count == 0 || marker.ScreenX - clusters[clusters.Count - 1][0].ScreenX > 160f)
                clusters.Add(new List<OffscreenMarkerLayout> { marker });
            else
                clusters[clusters.Count - 1].Add(marker);
        }

        foreach (var cluster in clusters)
        {
            if (cluster.Count <= 1) continue;
            cluster.Sort((a, b) =>
            {
                int cmp = a.ScreenY.CompareTo(b.ScreenY);
                return cmp != 0 ? cmp : a.PlayerId.CompareTo(b.PlayerId);
            });
            for (int i = 1; i < cluster.Count; i++)
            {
                if (cluster[i].ScreenY - cluster[i - 1].ScreenY < minGap)
                    cluster[i].ScreenY = Math.Min(maxY, cluster[i - 1].ScreenY + minGap);
            }
            for (int i = cluster.Count - 2; i >= 0; i--)
            {
                if (cluster[i + 1].ScreenY - cluster[i].ScreenY < minGap)
                    cluster[i].ScreenY = Math.Max(minY, cluster[i + 1].ScreenY - minGap);
            }
        }
    }

    public static string StateTag(PeerLocatorState state, string language) =>
        state switch
        {
            PeerLocatorState.Down => UxLocalization.Get(" [倒地]", language),
            PeerLocatorState.Spectating => UxLocalization.Get(" [观战]", language),
            PeerLocatorState.Returning => UxLocalization.Get(" [回椅中]", language),
            PeerLocatorState.Offline => UxLocalization.Get(" [离线]", language),
            _ => ""
        };

    public static string FormatOffscreenText(string arrow, string name, PeerLocatorState state, float worldDistance, string language)
    {
        string tag = StateTag(state, language);
        int dist = worldDistance >= 0f && IsFinite(worldDistance) ? (int)Math.Round(worldDistance) : 0;
        return dist > 0
            ? $"{arrow} {name}{tag} ({dist}m)"
            : $"{arrow} {name}{tag}";
    }

    public static (CrossRoomRow[] Rows, int OverflowCount) BuildCrossRoomRows(
        IEnumerable<CrossRoomInput> inputs,
        string localBaseScene,
        string language,
        int maxRows = DefaultMaxCrossRoomRows)
    {
        var list = new List<CrossRoomRow>();
        foreach (var input in inputs.OrderBy(i => i.PlayerId))
        {
            if (string.IsNullOrWhiteSpace(input.Name)) continue;
            if (!string.IsNullOrEmpty(localBaseScene) &&
                !string.IsNullOrEmpty(input.Scene) &&
                string.Equals(input.Scene, localBaseScene, StringComparison.Ordinal))
            {
                continue;
            }
            string tag = StateTag(input.State, language);
            string location = input.Fresh && !string.IsNullOrWhiteSpace(input.DisplayLocation)
                ? input.DisplayLocation
                : UxLocalization.Get("定位更新中", language);
            string line = $"● {input.Name}{tag} · {location}";
            list.Add(new CrossRoomRow(input.PlayerId, input.Name, input.Scene, line, input.State));
        }

        if (list.Count <= maxRows)
            return (list.ToArray(), 0);
        return (list.Take(maxRows).ToArray(), list.Count - maxRows);
    }
}
