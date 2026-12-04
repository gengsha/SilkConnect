using System.Collections.Generic;
using System.Diagnostics;
using SilkConnect.Visuals;

namespace SilkConnect.Room;

// Network traffic cannot consume the lifecycle queue's capacity. Preserve the
// relative order of accepted packets and lifecycle notifications.
internal sealed class PacketInbox<T>
{
    private readonly Queue<(T Item, bool IsPacket, ushort? Peer)> items = new();
    private readonly Dictionary<ushort, int> queuedByPeer = new();
    private readonly Dictionary<ushort, SlidingRateLimiter> rateByPeer = new();
    private readonly int capacity;
    private readonly int peerCapacity;
    private readonly int peerRate;
    private int queuedPackets;
    private long dropped;

    internal PacketInbox(int capacity, int peerCapacity = 16, int peerRate = 32) =>
        (this.capacity, this.peerCapacity, this.peerRate) = (capacity, peerCapacity, peerRate);

    internal void EnqueuePacket(T item, ushort? peer = null)
    {
        lock (items)
        {
            if (queuedPackets >= capacity) { dropped++; return; }
            if (peer is { } id)
            {
                queuedByPeer.TryGetValue(id, out int queued);
                if (queued >= peerCapacity) { dropped++; return; }
                if (!rateByPeer.TryGetValue(id, out var limiter))
                    rateByPeer.Add(id, limiter = new SlidingRateLimiter(peerRate));
                if (!limiter.TryAcquire(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency)) { dropped++; return; }
                queuedByPeer[id] = queued + 1;
            }
            items.Enqueue((item, true, peer));
            queuedPackets++;
        }
    }

    internal void EnqueueLifecycle(T item)
    {
        lock (items) items.Enqueue((item, false, null));
    }

    internal bool TryDequeue(out T item)
    {
        lock (items)
        {
            if (!items.TryDequeue(out var entry)) { item = default!; return false; }
            item = entry.Item;
            if (entry.IsPacket) queuedPackets--;
            if (entry.Peer is { } id)
            {
                if (queuedByPeer[id] == 1) queuedByPeer.Remove(id);
                else queuedByPeer[id]--;
            }
            return true;
        }
    }

    internal void ForgetPeer(ushort peer)
    {
        lock (items) rateByPeer.Remove(peer);
    }

    internal void ClearPeerRates()
    {
        lock (items) rateByPeer.Clear();
    }

    internal long TakeDropped()
    {
        lock (items)
        {
            long count = dropped;
            dropped = 0;
            return count;
        }
    }
}
