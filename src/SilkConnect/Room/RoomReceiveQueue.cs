using System;
using System.Collections.Generic;

namespace SilkConnect.Room;

// SSMP callbacks run on Unity's thread. Reliable work keeps one FIFO; replaceable
// state waits for the reliable prefix observed at arrival (baseline/roster fence).
internal sealed class RoomReceiveQueue<TKind> where TKind : struct
{
    internal readonly struct StateKey : IEquatable<StateKey>
    {
        private readonly TKind kind;
        private readonly string session;
        private readonly int stream;
        private readonly int visit, publisherVisit;
        private readonly ulong epoch, scope, attempt, entity, publisher;
        private readonly uint lifecycle;
        internal StateKey(TKind kind, string session, int visit, ulong epoch, ulong scope, ulong attempt,
            ulong entity, uint lifecycle, ulong publisher, int publisherVisit = 0, int stream = 0)
        {
            this.kind = kind; this.session = session; this.stream = stream;
            this.visit = visit; this.epoch = epoch; this.scope = scope; this.attempt = attempt;
            this.entity = entity; this.lifecycle = lifecycle; this.publisher = publisher; this.publisherVisit = publisherVisit;
        }
        public bool Equals(StateKey other) => EqualityComparer<TKind>.Default.Equals(kind, other.kind) &&
            session == other.session && stream == other.stream && visit == other.visit && epoch == other.epoch &&
            scope == other.scope && attempt == other.attempt && entity == other.entity && lifecycle == other.lifecycle &&
            publisher == other.publisher && publisherVisit == other.publisherVisit;
        public override bool Equals(object? obj) => obj is StateKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(HashCode.Combine(kind, session, stream, visit, epoch, scope, attempt, entity), lifecycle, publisher, publisherVisit);
    }
    internal readonly struct Delivery
    {
        internal readonly TKind Kind;
        internal readonly object Packet;
        internal readonly long EnqueuedAt, FirstEnqueuedAt, ExpiresAt;
        internal readonly ulong Fence, Sequence;
        internal readonly bool IsState;
        internal Delivery(TKind kind, object packet, long enqueuedAt, ulong fence = 0,
            bool isState = false, ulong sequence = 0, long expiresAt = 0, long firstEnqueuedAt = 0) =>
            (Kind, Packet, EnqueuedAt, Fence, IsState, Sequence, ExpiresAt, FirstEnqueuedAt) =
            (kind, packet, enqueuedAt, fence, isState, sequence, expiresAt, firstEnqueuedAt == 0 ? enqueuedAt : firstEnqueuedAt);
    }
    private const int StateCapacity = 512;
    private readonly Queue<Delivery> reliable = new();
    private readonly Queue<StateKey> stateOrder = new();
    private readonly Dictionary<StateKey, Delivery> states = new();
    private ulong enqueuedReliable, completedReliable;
    private int reliableBurst;
    internal int Generation { get; private set; }
    internal int Count => reliable.Count + states.Count;
    internal int ReliableCount => reliable.Count;
    internal int StateCount => states.Count;
    internal long Coalesced { get; private set; }
    internal long Skipped { get; private set; }

    internal void Reset()
    {
        Generation++;
        reliable.Clear(); stateOrder.Clear(); states.Clear();
        enqueuedReliable = completedReliable = 0; reliableBurst = 0;
        Coalesced = Skipped = 0;
    }
    internal void Enqueue(int generation, TKind kind, object packet, long enqueuedAt)
    {
        if (generation == Generation) reliable.Enqueue(new Delivery(kind, packet, enqueuedAt, ++enqueuedReliable));
    }
    internal void EnqueueState(int generation, TKind kind, object packet, long now, StateKey key, ulong sequence, long lifetime)
    {
        if (generation != Generation) return;
        long first = now;
        if (states.TryGetValue(key, out var prior))
        {
            if (sequence <= prior.Sequence) { Skipped++; return; }
            Coalesced++;
            first = prior.FirstEnqueuedAt;
        }
        else
        {
            if (states.Count >= StateCapacity) { Skipped++; return; }
            stateOrder.Enqueue(key);
        }
        states[key] = new Delivery(kind, packet, now, enqueuedReliable, true, sequence, now + lifetime, first);
    }
    internal bool TryPeek(out Delivery delivery)
    {
        if (reliable.TryPeek(out delivery)) return true;
        if (stateOrder.TryPeek(out var key)) { delivery = states[key]; return true; }
        return false;
    }
    internal bool TryTake(int processed, int limit, long now, long deadline, out Delivery delivery, bool allowReliable = true)
    {
        delivery = default;
        if (processed >= limit || (processed != 0 && now >= deadline)) return false;
        // At most one state lookup per take; expired work still consumes a packet slot.
        if (stateOrder.TryPeek(out var key) && (reliableBurst >= 3 || reliable.Count == 0 || !allowReliable))
        {
            var state = states[key];
            if (state.ExpiresAt <= now || state.Fence <= completedReliable)
            {
                stateOrder.Dequeue(); states.Remove(key); reliableBurst = 0;
                delivery = state;
                if (state.ExpiresAt <= now) Skipped++;
                return true;
            }
        }
        if (!allowReliable || !reliable.TryDequeue(out delivery)) return false;
        completedReliable = delivery.Fence;
        reliableBurst++;
        return true;
    }
}
