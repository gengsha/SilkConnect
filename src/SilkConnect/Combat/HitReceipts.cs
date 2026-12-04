using System;
using System.Collections.Generic;
namespace SilkConnect.Combat;

// A receipt names the original attack, independently of HP deltas or arrival order.
internal readonly struct HitReceiptKey : IEquatable<HitReceiptKey>
{
    internal readonly ushort Encounter;
    internal readonly ulong Epoch, Attempt, Entity, Connection;
    internal readonly uint Lifecycle, Sequence;
    internal readonly int Visit;
    internal HitReceiptKey(ushort encounter, ulong epoch, ulong attempt, ulong entity, uint lifecycle,
        ulong connection, int visit, uint sequence) =>
        (Encounter, Epoch, Attempt, Entity, Lifecycle, Connection, Visit, Sequence) =
        (encounter, epoch, attempt, entity, lifecycle, connection, visit, sequence);
    public bool Equals(HitReceiptKey other) => Encounter == other.Encounter && Epoch == other.Epoch && Attempt == other.Attempt &&
        Entity == other.Entity && Lifecycle == other.Lifecycle && Connection == other.Connection && Visit == other.Visit && Sequence == other.Sequence;
    public override bool Equals(object? obj) => obj is HitReceiptKey other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Encounter, Epoch, Attempt, Entity, Lifecycle, Connection, Visit, Sequence);
}

internal sealed class HitReceiptWindow<T>
{
    private readonly Dictionary<HitReceiptKey, T> pending = new();
    private readonly Queue<HitReceiptKey> order = new();
    private readonly int capacity;
    internal HitReceiptWindow(int capacity = 4096)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
    }
    internal bool Add(HitReceiptKey key, T value)
    {
        if (pending.ContainsKey(key)) return false;
        while (order.Count >= capacity) pending.Remove(order.Dequeue());
        pending.Add(key, value); order.Enqueue(key);
        return true;
    }
    internal bool Contains(HitReceiptKey key) => pending.ContainsKey(key);
    internal bool Take(HitReceiptKey key, out T value)
    {
        if (!pending.TryGetValue(key, out value!)) return false;
        pending.Remove(key);
        return true;
    }
    internal int Count => pending.Count;
    internal void Synchronize(bool world, ushort encounter, ulong epoch, ulong attempt = 0, ulong entity = 0, uint lifecycle = 0)
    {
        foreach (var key in new List<HitReceiptKey>(pending.Keys))
            if ((key.Entity >= (1UL << 63)) == world && key.Encounter == encounter &&
                (key.Epoch != epoch || key.Attempt != attempt || entity != 0 && key.Entity == entity && key.Lifecycle != lifecycle))
                pending.Remove(key);
    }
    internal void RemoveConnection(ulong connection)
    {
        foreach (var key in new List<HitReceiptKey>(pending.Keys))
            if (key.Connection == connection) pending.Remove(key);
    }
    internal void Clear() { pending.Clear(); order.Clear(); }
}
