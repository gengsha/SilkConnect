namespace SilkConnect.Combat;

// SSMP collections are reliable but their callbacks can arrive out of order.
internal sealed class AttackSequenceWindow
{
    private uint highest;
    private ulong seen;

    internal bool Contains(uint sequence) => sequence != 0 && sequence <= highest && highest - sequence < 64 &&
        (seen & (1UL << (int)(highest - sequence))) != 0;

    internal bool TryAccept(uint sequence)
    {
        if (sequence == 0) return false;
        if (sequence > highest)
        {
            uint advance = sequence - highest;
            seen = (advance >= 64 ? 0 : seen << (int)advance) | 1;
            highest = sequence;
            return true;
        }

        uint age = highest - sequence;
        if (age >= 64) return false;
        ulong bit = 1UL << (int)age;
        if ((seen & bit) != 0) return false;
        seen |= bit;
        return true;
    }
}

// A future update can be newer than the baseline that introduces its epoch.
// Retain the newest absolute state for the one catalogued entity while waiting.
internal sealed class CombatReplicaTimeline
{
    internal ulong Epoch { get; private set; }
    internal EnemyState State { get; private set; }
    internal bool AcceptsLiveTraffic(ulong epoch) => epoch == Epoch && State.IsLive;
    private ulong bufferedEpoch;
    private EnemyState buffered;

    internal bool Begin(ulong epoch)
    {
        if (epoch <= Epoch || epoch < bufferedEpoch) return false;
        Epoch = epoch;
        return true;
    }

    internal bool AcceptSnapshot(ulong epoch, EnemyState state)
    {
        if (epoch == Epoch && epoch != 0) return Advance(state);
        if (epoch > Epoch && epoch >= bufferedEpoch && state.CanFollow(State) &&
            (bufferedEpoch == 0 || state.CanFollow(buffered)))
        {
            bufferedEpoch = epoch;
            buffered = state;
        }
        return false;
    }

    internal bool Drain(out EnemyState state)
    {
        state = buffered;
        if (bufferedEpoch != Epoch || Epoch == 0) return false;
        bufferedEpoch = 0;
        buffered = default;
        return Advance(state);
    }

    internal bool Advance(EnemyState state)
    {
        if (!state.CanFollow(State)) return false;
        State = state;
        return true;
    }
}
