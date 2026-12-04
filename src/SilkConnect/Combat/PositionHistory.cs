// Adapted from hollowConnect v0.3.3, src/HKMP/Fsm/PositionInterpolation.cs,
// ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd. Copyright the original HC authors.
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Numerics;

namespace SilkConnect.Combat;

internal sealed class PositionHistory
{
    internal const float Delay = .05f;
    private readonly Vector3[] positions = new Vector3[8];
    private readonly float[] times = new float[8];
    private int count;
    internal bool HasSamples => count != 0;
    internal Vector3 Latest => positions[count - 1];
    internal void Clear() => count = 0;
    internal bool Add(Vector3 position, float time)
    {
        if (count == 0 || time - times[count - 1] > .25f || Vector3.DistanceSquared(position, Latest) > 64f)
        {
            count = 1; positions[0] = position; times[0] = time; return true;
        }
        if (time <= times[count - 1]) { positions[count - 1] = position; return false; }
        if (count == positions.Length) RemoveFirst();
        positions[count] = position; times[count++] = time; return false;
    }
    internal Vector3 Evaluate(float now, bool predictPlayer = false, float delay = Delay)
    {
        if (count == 0) throw new InvalidOperationException("No position samples.");
        float time = now - delay;
        while (count > (predictPlayer ? 2 : 1) && times[1] <= time) RemoveFirst();
        if (count == 1 || time <= times[0]) return positions[0];
        if (predictPlayer && time > times[1])
        {
            float age = time - times[1];
            var offset = (positions[1] - positions[0]) / (times[1] - times[0]) * Math.Min(age, .075f);
            if (offset.LengthSquared() > 4f) offset = Vector3.Normalize(offset) * 2f;
            float fade = Math.Max(0f, Math.Min(1f, (age - .075f) / .125f));
            return positions[1] + offset * (1f - fade * fade * (3f - 2f * fade));
        }
        return Vector3.Lerp(positions[0], positions[1], (time - times[0]) / (times[1] - times[0]));
    }
    private void RemoveFirst()
    {
        for (int i = 1; i < count; i++) { positions[i - 1] = positions[i]; times[i - 1] = times[i]; }
        count--;
    }
}
