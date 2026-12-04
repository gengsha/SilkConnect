using System;

namespace SilkConnect.Combat;

internal static class WorldPoseCadence
{
    internal const float MovingRepairSeconds = .2f;
    internal const float QuietRepairSeconds = .5f;
    private const float PositionTolerance = .025f;
    private const float QuietSpeed = .12f;

    internal static bool IsQuiet((float X, float Y, float Vx, float Vy, float Facing) pose) =>
        Math.Abs(pose.Vx) < QuietSpeed && Math.Abs(pose.Vy) < QuietSpeed;

    internal static bool ShouldSend((float X, float Y, float Vx, float Vy, float Facing) pose,
        (float X, float Y, float Vx, float Vy, float Facing) sent, bool first, bool repairDue)
    {
        if (first || repairDue || pose.Facing != sent.Facing) return true;
        if (!IsQuiet(pose) || !IsQuiet(sent)) return pose != sent;
        return Math.Abs(pose.X - sent.X) >= PositionTolerance || Math.Abs(pose.Y - sent.Y) >= PositionTolerance;
    }
}
