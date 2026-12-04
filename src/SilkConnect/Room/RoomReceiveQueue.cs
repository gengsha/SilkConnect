using System.Collections.Generic;

namespace SilkConnect.Room;

// SSMP 0.3.1 delivers client addon callbacks and lifecycle events on Unity's thread.
internal sealed class RoomReceiveQueue<TKind> where TKind : struct
{
    internal readonly struct Delivery
    {
        internal readonly TKind Kind;
        internal readonly object Packet;
        internal readonly long EnqueuedAt;

        internal Delivery(TKind kind, object packet, long enqueuedAt) =>
            (Kind, Packet, EnqueuedAt) = (kind, packet, enqueuedAt);
    }
    private readonly Queue<Delivery> pending = new();
    internal int Generation { get; private set; }
    internal int Count => pending.Count;

    internal void Reset()
    {
        Generation++;
        pending.Clear();
    }

    internal void Enqueue(int generation, TKind kind, object packet, long enqueuedAt)
    {
        // A test fault can delay an SSMP callback until a later connection.
        if (generation == Generation) pending.Enqueue(new Delivery(kind, packet, enqueuedAt));
    }

    internal bool TryPeek(out Delivery delivery) => pending.TryPeek(out delivery);

    internal bool TryTake(int processed, int limit, long now, long deadline, out Delivery delivery)
    {
        if (processed < limit && (processed == 0 || now < deadline)) return pending.TryDequeue(out delivery);
        delivery = default;
        return false;
    }
}
