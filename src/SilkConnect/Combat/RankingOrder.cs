using System.Collections.Generic;

namespace SilkConnect.Combat;

// Controllers sharing a room have independent epochs, attempts and rankings.
internal sealed class RankingOrder
{
    private readonly Dictionary<ushort, (ulong Attempt, ulong Epoch, uint Revision)> latest = new();
    internal bool Accept(ushort scope, ulong attempt, ulong epoch, uint revision)
    {
        if (latest.TryGetValue(scope, out var prior) &&
            (attempt < prior.Attempt || attempt == prior.Attempt &&
                (epoch < prior.Epoch || epoch == prior.Epoch && revision <= prior.Revision))) return false;
        latest[scope] = (attempt, epoch, revision);
        return true;
    }
    internal void Clear() => latest.Clear();
}
