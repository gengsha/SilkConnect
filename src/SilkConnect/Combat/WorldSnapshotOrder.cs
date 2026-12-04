namespace SilkConnect.Combat;

// HP/lifecycle revision is stable through authority transfer. The first reliable
// baseline in a new epoch must still install its native checkpoint, even if HP
// and the publication revision did not change before the previous owner left.
internal static class WorldSnapshotOrder
{
    internal static bool Accept(ulong epoch, uint lifecycle, uint revision,
        ulong installedEpoch, uint installedLifecycle, uint installedRevision) =>
        epoch != 0 && epoch >= installedEpoch && lifecycle >= installedLifecycle &&
        (lifecycle != installedLifecycle || revision > installedRevision || epoch != installedEpoch && revision == installedRevision);
}
