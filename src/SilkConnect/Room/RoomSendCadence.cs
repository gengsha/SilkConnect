using System;

namespace SilkConnect.Room;

// One instance per recipient and ranking scope, discarded when the recipient leaves.
internal sealed class RankingPush
{
    private ulong epoch, attempt;
    private long lastSent;
    private bool sent, dirty;

    internal bool Pending => dirty;

    internal bool TrySend(long now, long interval, ulong currentEpoch, ulong currentAttempt, bool changed, bool immediate)
    {
        if (epoch != currentEpoch || attempt != currentAttempt)
        {
            epoch = currentEpoch;
            attempt = currentAttempt;
            sent = dirty = false;
        }
        dirty |= changed;
        if (!immediate && (!dirty || sent && now - lastSent < interval)) return false;
        sent = true;
        dirty = false;
        lastSent = now;
        return true;
    }
}

internal static class PresenceCadence
{
    internal const float FreshnessSeconds = 3f;
    internal const double HeartbeatSeconds = 1;
    internal const double MovementIntervalSeconds = .5;
    internal const float WorldDelta = .5f;
    internal const float MapDelta = .04f;
    internal const short RttDelta = 10;

    internal static bool Moved(float x, float y, float priorX, float priorY, float threshold)
    {
        float dx = x - priorX, dy = y - priorY;
        return dx * dx + dy * dy >= threshold * threshold;
    }

    // Treat a remote member as online when SSMP's ClientManager tracks it, when our
    // co-located RoomServer confirms its connection, or when fresh Presence traffic
    // proves liveness (recovering from SSMP concurrent-join ClientManager races).
    internal static bool IsPeerOnline(bool inNativeClient, bool inLocalServer, bool hasFreshPresence) =>
        inNativeClient || inLocalServer || hasFreshPresence;
}
