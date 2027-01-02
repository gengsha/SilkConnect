using System;
using System.Collections.Generic;

namespace SilkConnect.Rescue;

internal readonly struct RescueMarkerPoint
{
    internal readonly float X;
    internal readonly float Y;

    internal RescueMarkerPoint(float x, float y)
    {
        X = x;
        Y = y;
    }
}

internal static class RescuePlacementRules
{
    // Native GetClosest has no distance limit. Rescue uses a local window so a
    // scene's unrelated anchor cannot force a death into another authored area.
    internal const float NativeMarkerRadius = 12f;

    internal static bool HasNearbyNativeMarker(float originX, float originY,
        IEnumerable<RescueMarkerPoint> markers, float radius = NativeMarkerRadius)
    {
        if (!Finite(originX) || !Finite(originY) || !Finite(radius) || radius < 0f) return false;
        float radiusSquared = radius * radius;
        foreach (var marker in markers)
            if (IsWithinNativeMarkerRadius(originX, originY, marker.X, marker.Y, radiusSquared)) return true;
        return false;
    }

    internal static bool IsWithinNativeMarkerRadius(float originX, float originY,
        float markerX, float markerY, float radiusSquared = NativeMarkerRadius * NativeMarkerRadius)
    {
        if (!Finite(originX) || !Finite(originY) || !Finite(markerX) || !Finite(markerY) ||
            !Finite(radiusSquared) || radiusSquared < 0f) return false;
        float dx = markerX - originX;
        float dy = markerY - originY;
        return dx * dx + dy * dy <= radiusSquared;
    }

    // A clear vertical cast into a pit is not proof that another player can reach it.
    internal const float ArenaBand = 3.5f;
    // A current can be far below the last walked deck. Only allow the larger
    // upward window for a traced footprint, never for an arbitrary floor below.
    internal static bool ArenaTrail(bool rushingWater, float rise, float distance) =>
        Finite(rise) && Finite(distance) && distance >= 0f &&
        (distance <= 12f && Math.Abs(rise) <= ArenaBand || rushingWater && rise > 0f && distance <= 24f);

    internal static bool ArenaApproach(float originY, float standY, float peerY) =>
        Finite(originY) && Finite(standY) && Finite(peerY) &&
        System.Math.Abs(standY - peerY) <= ArenaBand &&
        (System.Math.Abs(standY - originY) <= ArenaBand || System.Math.Abs(standY - peerY) <= 1f);

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
