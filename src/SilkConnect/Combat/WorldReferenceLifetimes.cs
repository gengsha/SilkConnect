using System;
using System.Collections.Generic;

namespace SilkConnect.Combat;

// Scope/attempt-local authority evidence. A missing live dependency still blocks
// promotion; only an explicitly ended checkout can resolve as an expired null.
internal sealed class WorldReferenceLifetimes
{
    private readonly Dictionary<ulong, (ulong Epoch, uint Lifecycle, uint Revision, EnemyLife Life)> latest = new();
    internal bool Observe(ulong epoch, ulong entity, uint lifecycle, uint revision, EnemyLife life)
    {
        if (entity == 0 || lifecycle == 0 || epoch == 0) return false;
        if (latest.TryGetValue(entity, out var prior) &&
            (!WorldSnapshotOrder.Accept(epoch, lifecycle, revision, prior.Epoch, prior.Lifecycle, prior.Revision) ||
             lifecycle == prior.Lifecycle && prior.Life != EnemyLife.Alive && life == EnemyLife.Alive)) return false;
        latest[entity] = (epoch, lifecycle, revision, life);
        return true;
    }
    internal bool IsExpired(string path, ushort scope, ulong attempt)
    {
        int slash = path.IndexOf('/');
        string[] parts = (slash < 0 ? path : path.Substring(0, slash)).Split(':');
        return parts.Length == 5 && parts[0] == "$entity" &&
            ushort.TryParse(parts[1], out var parsedScope) && parsedScope == scope &&
            ulong.TryParse(parts[2], out var parsedAttempt) && parsedAttempt == attempt &&
            ulong.TryParse(parts[3], out var entity) && uint.TryParse(parts[4], out var lifecycle) && lifecycle != 0 &&
            latest.TryGetValue(entity, out var current) &&
            (lifecycle < current.Lifecycle || lifecycle == current.Lifecycle && current.Life != EnemyLife.Alive);
    }
    internal void Clear() => latest.Clear();
}
