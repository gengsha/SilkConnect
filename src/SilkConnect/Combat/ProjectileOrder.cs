namespace SilkConnect.Combat;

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
