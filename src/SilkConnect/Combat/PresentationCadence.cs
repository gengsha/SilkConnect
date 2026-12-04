using System.Collections.Generic;
namespace SilkConnect.Combat;

// Compare semantic animation state before allocating JSON or compressing it.
// Playback clocks advance locally; bounded repair frames recover lost UDP edges.
internal sealed class PresentationCadence<T>
{
    private double nextSample, nextRepair;
    private bool hasState;
    private T last = default!;
    internal bool CanSample(double now)
    {
        if (now < nextSample) return false;
        nextSample = now + .1;
        return true;
    }
    internal bool ShouldSend(T state, double now)
    {
        if (hasState && EqualityComparer<T>.Default.Equals(last, state) && now < nextRepair) return false;
        last = state; hasState = true; nextRepair = now + .85;
        return true;
    }
    internal void Reset() { hasState = false; last = default!; nextSample = nextRepair = 0; }
}
