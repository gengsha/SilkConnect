// Random-order teammate teleport sequence adapted from HollowConnect (TeammateWarpSequence.cs)
// — GPL-3.0-only, Copyright (c) 2026 HollowConnect contributors.
using System;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Room;

internal sealed class TeammateTeleportSequence
{
    private readonly Random random;
    private readonly List<ushort> order = new();
    private readonly HashSet<ushort> members = new();
    private bool started;
    private ushort? lastCompleted;

    internal TeammateTeleportSequence(Random random) =>
        this.random = random ?? throw new ArgumentNullException(nameof(random));

    internal int Count => order.Count;
    internal ushort CurrentTarget => order[0];
    internal IReadOnlyList<ushort> Targets => order;

    internal void Prepare(IEnumerable<ushort> available)
    {
        if (available == null) throw new ArgumentNullException(nameof(available));
        var ids = available.Distinct().OrderBy(id => id).ToArray();
        if (ids.Length == 0)
        {
            Clear();
            return;
        }
        if (!started)
        {
            StartRound(ids);
            return;
        }
        var current = new HashSet<ushort>(ids);
        foreach (var departed in members.Where(id => !current.Contains(id)).ToArray())
        {
            members.Remove(departed);
            order.Remove(departed);
        }
        var added = ids.Where(id => !members.Contains(id)).ToList();
        Shuffle(added);
        foreach (var id in added)
        {
            members.Add(id);
            order.Add(id);
        }
        if (order.Count == 0 && ids.Length != 0)
            StartRound(ids);
    }

    internal bool Complete(ushort target)
    {
        if (order.Count == 0 || order[0] != target) return false;
        order.RemoveAt(0);
        lastCompleted = target;
        return true;
    }

    internal void Clear()
    {
        order.Clear();
        members.Clear();
        started = false;
        lastCompleted = null;
    }

    private void StartRound(ushort[] available)
    {
        order.Clear();
        members.Clear();
        order.AddRange(available);
        Shuffle(order);
        if (order.Count > 1 && lastCompleted.HasValue && order[0] == lastCompleted.Value)
        {
            int swapIndex = 1 + random.Next(order.Count - 1);
            (order[0], order[swapIndex]) = (order[swapIndex], order[0]);
        }
        foreach (var id in order) members.Add(id);
        started = order.Count != 0;
    }

    private void Shuffle(IList<ushort> values)
    {
        for (int i = values.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (values[i], values[j]) = (values[j], values[i]);
        }
    }
}
