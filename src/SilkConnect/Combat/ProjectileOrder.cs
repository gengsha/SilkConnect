namespace SilkConnect.Combat;

internal static class ProjectileVisualRules
{
    // Solo cadence still repairs once a second. Only silence (not zero speed)
    // invalidates a remote attack; a stationary mine can remain live indefinitely.
    internal static bool IsSilentReplica(bool spawnedAttack, bool frozen, bool owns, bool alive, float silence,
        bool attackGroup = false) => (spawnedAttack || attackGroup) && frozen && !owns && alive && silence >= 2f;

    // A launcher's stationary root pose says nothing about the detached pins.
    internal static bool RefreshesAttack(bool spawnedAttack, bool attackGroup, bool hierarchy) =>
        spawnedAttack || attackGroup && hierarchy;

    // Only the registered beam carries opacity. Other spawned attacks reuse
    // the same wire shape with an opaque sentinel, never an authored actor.
    internal static bool Allowed(bool spawned, bool beam, ushort scope, ushort angle, byte alpha) =>
        spawned && angle < 3600 && (beam || scope == 0 && alpha == byte.MaxValue);

    internal static bool Changed((ushort Angle, byte Alpha)? sent, (ushort Angle, byte Alpha)? current)
    {
        if (!sent.HasValue || !current.HasValue) return sent.HasValue != current.HasValue;
        var before = sent.Value;
        var after = current.Value;
        int difference = System.Math.Abs(after.Angle - before.Angle);
        return System.Math.Min(difference, 3600 - difference) >= 15 || System.Math.Abs(after.Alpha - before.Alpha) >= 5 ||
            after.Alpha != before.Alpha && (after.Alpha is 0 or 255 || before.Alpha is 0 or 255);
    }
}

// Scoped to one room, scene visit and authority epoch. A retirement can arrive
// before its launch. Retain its tombstone until older ids leave the window.
internal sealed class ProjectileOrder
{
    private const int Window = 64;
    private readonly (uint Id, bool Retired, uint Pose)[] entries = new (uint, bool, uint)[Window];
    private uint latest;

    internal bool TryPose(uint id, uint revision)
    {
        ref var entry = ref entries[id % Window];
        if (id == 0 || entry.Id != id || entry.Retired || revision == 0 || revision <= entry.Pose) return false;
        entry.Pose = revision; return true;
    }
    internal bool TryApply(uint id, bool retired)
    {
        if (id == 0 || id <= latest && latest - id >= Window) return false;
        ref var entry = ref entries[id % Window];
        if (entry.Id == id && (!retired || entry.Retired)) return false;
        entry = (id, retired, 0);
        if (id > latest) latest = id;
        return true;
    }
}
