using System;
using System.Collections.Generic;
namespace SilkConnect.Combat;

// Observe the native damage writes, before a synchronous phase callback refills
// HP. A later nonlethal clamp is part of the same native subtraction.
internal sealed class DamageObservation<T> where T : class
{
    private readonly Dictionary<T, (int Before, int After)> targets = new();
    internal void Write(T target, int before, int after) => targets[target] =
        (targets.TryGetValue(target, out var prior) ? prior.Before : before, after);
    private static int Debit((int Before, int After) write) => Math.Max(0, Math.Max(0, write.Before) - Math.Max(0, write.After));

    internal IEnumerable<(T Target, int Before, int Applied)> Debits()
    {
        foreach (var item in targets)
        {
            int debit = Debit(item.Value);
            if (debit > 0) yield return (item.Key, item.Value.Before, debit);
        }
    }

    internal int Applied
    {
        get
        {
            long total = 0;
            foreach (var item in targets.Values) total += Debit(item);
            return (int)Math.Min(int.MaxValue, total);
        }
    }
}
