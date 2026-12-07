using System;
using System.Collections.Generic;

namespace SilkConnect.Combat;

// A checkout has one identity for its whole lifetime, including authority changes.
// Neither a late frame nor a successor can resurrect a committed pickup or stop.
internal sealed class WorldAuxOrder
{
    private readonly Dictionary<string, (ulong Epoch, uint Sequence, bool Terminal)> states = new(StringComparer.Ordinal);
    internal const int Capacity = 2048;
    internal bool Accept(string id, ulong epoch, uint sequence, bool terminal)
    {
        if (!Guid.TryParseExact(id, "N", out _) || epoch == 0 || sequence == 0) return false;
        if (states.TryGetValue(id, out var prior))
        {
            if (epoch < prior.Epoch || prior.Terminal && !terminal ||
                epoch == prior.Epoch && sequence <= prior.Sequence) return false;
        }
        else if (states.Count >= Capacity) return false;
        states[id] = (epoch, sequence, terminal); return true;
    }
    internal void Clear() => states.Clear();
}
