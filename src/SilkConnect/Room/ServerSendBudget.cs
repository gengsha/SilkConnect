using System;

namespace SilkConnect.Room;

// Paces reliable server addon collections per peer so burst sends (world/encounter
// baselines and auxiliary replays) never exceed SSMP's 65535-byte per-update limit
// across single or combined channels, while preserving strict FIFO delivery order.
internal static class ServerSendBudget
{
    internal const int MaxBytesPerWindow = 48 * 1024;
    internal const int MaxSingleCollectionBytes = ushort.MaxValue;
    internal const int MaxQueuedPackets = 4096;

    internal static bool IsAddonOverflow(Exception error) =>
        error is InvalidOperationException &&
        error.Message.StartsWith("Addon packet data size (", StringComparison.Ordinal);

    internal static bool RequiresChunk(int packetBytes) => packetBytes > MaxSingleCollectionBytes;

    internal static bool TryConsume(ref int usedBytes, ref long nextResetTick, long nowTick, long windowTicks, int packetBytes)
    {
        if (packetBytes < 0) packetBytes = 0;
        if (nowTick >= nextResetTick)
        {
            usedBytes = 0;
            nextResetTick = nowTick + Math.Max(1L, windowTicks);
        }
        // Always permit one valid packet in a fresh window so a 50-65KB single
        // packet does not stall forever; subsequent packets defer to the next window.
        if (usedBytes > 0 && usedBytes + packetBytes > MaxBytesPerWindow)
            return false;
        usedBytes += packetBytes;
        return true;
    }

    internal static void MarkWindowFull(ref int usedBytes, ref long nextResetTick, long nowTick, long windowTicks)
    {
        usedBytes = MaxBytesPerWindow;
        nextResetTick = nowTick + Math.Max(1L, windowTicks);
    }
}
