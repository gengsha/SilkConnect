using System.Collections.Generic;

namespace SilkConnect.Progress;

internal sealed class ProgressLedger
{
    private readonly HashSet<ProgressId> claims = new();
    internal IEnumerable<ProgressId> Claims => claims;
    internal bool Contains(ProgressId id) => claims.Contains(id);
    internal bool Merge(ProgressId id) => ProgressCatalog.Contains(id) && claims.Add(id);
    internal void Clear() => claims.Clear();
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
