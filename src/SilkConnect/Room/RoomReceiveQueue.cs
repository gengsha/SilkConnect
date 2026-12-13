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
        internal readonly int EstimatedBytes, BatchIndex;
        internal Delivery(TKind kind, object packet, long enqueuedAt, ulong fence = 0,
            bool isState = false, ulong sequence = 0, long expiresAt = 0, long? firstEnqueuedAt = null, int estimatedBytes = 0,
            int batchIndex = -1) =>
            (Kind, Packet, EnqueuedAt, Fence, IsState, Sequence, ExpiresAt, FirstEnqueuedAt, EstimatedBytes, BatchIndex) =
            (kind, packet, enqueuedAt, fence, isState, sequence, expiresAt, firstEnqueuedAt ?? enqueuedAt, estimatedBytes, batchIndex);
    }
    private const int StateCapacity = 512;
    private readonly Queue<Delivery> reliable = new();
    private readonly LinkedList<(StateKey Key, Delivery State)> stateOrder = new();
    private readonly LinkedList<(StateKey Key, Delivery State)> freeNodes = new();
    private readonly Dictionary<StateKey, LinkedListNode<(StateKey Key, Delivery State)>> states = new();
    private ulong enqueuedReliable, completedReliable;
    private int reliableBurst;
    internal int Generation { get; private set; }
    internal int Count => reliable.Count + states.Count;
    internal int ReliableCount => reliable.Count;
    internal long ReliableBytes { get; private set; }
    internal int PeakReliableCount { get; private set; }
    internal long PeakReliableBytes { get; private set; }
    internal long MaxReliableWait { get; private set; }
    internal ulong DrainedReliable => completedReliable;
    internal long DrainedReliableBytes { get; private set; }
    internal long OldestReliableWait(long now) => reliable.TryPeek(out var head) ? Math.Max(0, now - head.EnqueuedAt) : 0;
    internal int StateCount => states.Count;
    internal long Coalesced { get; private set; }
    internal long Skipped { get; private set; }
    internal long PressureSkipped { get; private set; }

    internal void Reset()
    {
        Generation++;
        reliable.Clear(); stateOrder.Clear(); states.Clear();
        enqueuedReliable = completedReliable = 0; reliableBurst = 0;
        PeakReliableCount = 0;
        ReliableBytes = PeakReliableBytes = MaxReliableWait = DrainedReliableBytes = 0;
        Coalesced = Skipped = PressureSkipped = 0;
    }
    internal void Enqueue(int generation, TKind kind, object packet, long enqueuedAt, int estimatedBytes = 0)
    {
        if (generation != Generation) return;
        reliable.Enqueue(new Delivery(kind, packet, enqueuedAt, ++enqueuedReliable, estimatedBytes: estimatedBytes));
        ReliableBytes += estimatedBytes;
        PeakReliableCount = Math.Max(PeakReliableCount, reliable.Count);
        PeakReliableBytes = Math.Max(PeakReliableBytes, ReliableBytes);
    }
    internal void EnqueueState(int generation, TKind kind, object packet, long now, StateKey key, ulong sequence, long lifetime,
        bool replaceOnly = false, int batchIndex = -1)
    {
        if (generation != Generation) return;
        long first = now;
        if (states.TryGetValue(key, out var node))
        {
            var prior = node.Value.State;
            if (sequence <= prior.Sequence) { Skipped++; return; }
            Coalesced++;
            first = prior.FirstEnqueuedAt;
            // The current reliable prefix is monotonic. Only a newer fence moves
            // to the tail, keeping ready states reachable and equal fences FIFO.
            if (prior.Fence != enqueuedReliable)
            {
                stateOrder.Remove(node);
                stateOrder.AddLast(node);
            }
        }
        else
        {
            if (replaceOnly) { PressureSkipped++; Skipped++; return; }
            if (states.Count >= StateCapacity) { Skipped++; return; }
            node = freeNodes.First;
            if (node != null) freeNodes.RemoveFirst();
            else node = new LinkedListNode<(StateKey, Delivery)>(default);
            stateOrder.AddLast(node);
            states.Add(key, node);
        }
        node.Value = (key, new Delivery(kind, packet, now, enqueuedReliable, true, sequence, now + lifetime, first, batchIndex: batchIndex));
    }
    internal bool TryPeek(out Delivery delivery)
    {
        if (reliable.TryPeek(out delivery)) return true;
        if (stateOrder.First is { } node) { delivery = node.Value.State; return true; }
        return false;
    }
    internal bool TryTake(int processed, int limit, long now, long deadline, out Delivery delivery, bool allowReliable = true)
    {
        delivery = default;
        if (processed >= limit || (processed != 0 && now >= deadline)) return false;
        // At most one state lookup per take; expired work still consumes a packet slot.
        if (stateOrder.First is { } node && (reliableBurst >= 3 || reliable.Count == 0 || !allowReliable))
        {
            var (key, state) = node.Value;
            if (state.ExpiresAt <= now || state.Fence <= completedReliable)
            {
                stateOrder.RemoveFirst(); states.Remove(key); reliableBurst = 0;
                node.Value = default; // The bounded pool must not retain sessions or packets.
                freeNodes.AddFirst(node);
                delivery = state;
                if (state.ExpiresAt <= now) Skipped++;
                return true;
            }
        }
        if (!allowReliable || !reliable.TryDequeue(out delivery)) return false;
        completedReliable = delivery.Fence;
        ReliableBytes -= delivery.EstimatedBytes;
        DrainedReliableBytes += delivery.EstimatedBytes;
        MaxReliableWait = Math.Max(MaxReliableWait, now - delivery.EnqueuedAt);
        reliableBurst++;
        return true;
    }
}
