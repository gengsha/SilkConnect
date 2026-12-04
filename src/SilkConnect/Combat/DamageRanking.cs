using System;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Combat;

internal readonly struct DamageFrom : IEquatable<DamageFrom>
{
    internal readonly ulong Connection;
    internal readonly int Visit;
    internal readonly uint Sequence;

    internal DamageFrom(ulong connection, int visit, uint sequence) => (Connection, Visit, Sequence) = (connection, visit, sequence);
    public bool Equals(DamageFrom other) => Connection == other.Connection && Visit == other.Visit && Sequence == other.Sequence;
    public override bool Equals(object? obj) => obj is DamageFrom other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Connection, Visit, Sequence);
}

internal readonly struct DamageRow
{
    internal readonly ulong Connection;
    internal readonly string Name;
    internal readonly int Damage;

    internal DamageRow(ulong connection, string name, int damage) => (Connection, Name, Damage) = (connection, name, damage);
}

// Lives on the scene ledger so a new authority continues the same encounter.
internal sealed class DamageRanking
{
    private readonly HashSet<DamageFrom> credited = new();
    private readonly Dictionary<ulong, DamageRow> players = new();

    internal static int HpDebit(int before, int after) => Math.Max(0, Math.Max(0, before) - Math.Max(0, after));

    internal bool Settle(DamageFrom hit, string name, int before, int after)
    {
        if (before <= 0 || after >= before || hit.Connection == 0 || hit.Visit <= 0 || hit.Sequence == 0 || !credited.Add(hit))
            return false;
        int applied = HpDebit(before, after);
        players.TryGetValue(hit.Connection, out var prior);
        int total = (int)Math.Min(int.MaxValue, (long)prior.Damage + applied);
        players[hit.Connection] = new DamageRow(hit.Connection, name, total);
        return true;
    }

    internal DamageRow[] Snapshot() => players.Values.OrderByDescending(row => row.Damage).ThenBy(row => row.Connection).ToArray();

    internal void Clear()
    {
        credited.Clear();
        players.Clear();
    }
}
