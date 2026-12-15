using System.Collections.Generic;

namespace SilkConnect.Progress;

internal sealed class ProgressLedger
{
    private readonly HashSet<ProgressId> claims = new();
    internal IEnumerable<ProgressId> Claims => claims;
    internal bool Contains(ProgressId id) => claims.Contains(id);
    internal bool Merge(ProgressId id) => Merge(id, allowEncounterDefeats: true);
    internal bool Merge(ProgressId id, bool allowEncounterDefeats) =>
        ProgressCatalog.Contains(id) && (allowEncounterDefeats || !EncounterDefeatCatalog.IsEncounterDefeat(id)) && claims.Add(id);
    internal void Clear() => claims.Clear();
}

// Client-only, scoped to a loaded save and connection. Silence can also mean a
// rejected offer, so keep probing even after reaching the maximum delay.
internal sealed class ProgressOfferRetry
{
    private readonly Dictionary<ProgressId, (float Due, int Delay)> pending = new();

    internal bool IsDue(ProgressLedger shared, ProgressId id, float now) =>
        !shared.Contains(id) && (!pending.TryGetValue(id, out var retry) || now >= retry.Due);

    internal void Offered(ProgressId id, float now)
    {
        int delay = pending.TryGetValue(id, out var retry) ? System.Math.Min(30, retry.Delay * 2) : 1;
        // Spread a large save's later retries across eight scans, once per ID.
        int offset = delay == 8 ? (int)id % 8 : 0;
        pending[id] = (now + delay + offset, delay);
    }

    internal void Acknowledge(ProgressId id) => pending.Remove(id);
    internal void Clear() => pending.Clear();
}

internal sealed class ProgressApplyQueue
{
    private readonly Queue<ProgressId> queue = new();
    private readonly HashSet<ProgressId> pending = new();

    internal int Count => queue.Count;

    internal bool Enqueue(ProgressId id)
    {
        if (id == ProgressId.None || !ProgressCatalog.Contains(id) || !pending.Add(id)) return false;
        queue.Enqueue(id);
        return true;
    }

    internal bool TryTake(out ProgressId id)
    {
        if (queue.Count == 0)
        {
            id = ProgressId.None;
            return false;
        }

        id = queue.Dequeue();
        return true;
    }

    internal void Complete(ProgressId id) => pending.Remove(id);

    internal void Retry(ProgressId id)
    {
        if (pending.Contains(id)) queue.Enqueue(id);
    }

    internal void Clear()
    {
        queue.Clear();
        pending.Clear();
    }
}
