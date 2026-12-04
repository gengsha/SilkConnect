#if WITH_SSMP
using System.Diagnostics;
using UnityEngine;

namespace SilkConnect.Combat;

// Counts only complete cosmetic items, even across Update and LateUpdate.
internal static class CosmeticFrameBudget
{
    private static readonly long Limit = Stopwatch.Frequency / 500;
    private static int frame = -1;
    private static long spent;

    internal static bool CanStart(bool firstInLane)
    {
        if (frame != Time.frameCount)
        {
            frame = Time.frameCount;
            spent = 0;
        }
        // Give both audio and tool replay forward progress under sustained load.
        return firstInLane || spent < Limit;
    }

    internal static long StartItem() => Stopwatch.GetTimestamp();

    internal static void FinishItem(string lane, long started)
    {
        long elapsed = Stopwatch.GetTimestamp() - started;
        spent += elapsed;
        CombatTiming.RecordCosmeticItem(lane, elapsed);
    }
}
#endif
