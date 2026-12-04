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
