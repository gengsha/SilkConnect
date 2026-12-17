using System;

namespace SilkConnect.Combat;

internal static class AnimationPlaybackRules
{
    // Matches TeamCherry.TK2D tk2dSpriteAnimationClip.WrapMode values without requiring Unity/TK2D in RoomRules.
    internal const int WrapLoop = 0;
    internal const int WrapLoopSection = 1;
    internal const int WrapOnce = 2;
    internal const int WrapPingPong = 3;
    internal const int WrapRandomLoop = 5;

    internal static bool IsAdvancing(bool playing, bool paused, bool realtime, float timeScale) =>
        playing && !paused && (realtime || timeScale > 0f);

    internal static float NormalizeTime(float time, float fps, int frameCount, int loopStart, int wrapMode, bool playing)
    {
        if (float.IsNaN(time) || float.IsInfinity(time) || time < 0f) time = 0f;
        if (frameCount <= 0 || fps <= 0f || float.IsNaN(fps) || float.IsInfinity(fps)) return time;

        float frame = time * fps;
        if (wrapMode == WrapOnce)
            return Math.Min(frame, frameCount - 1f) / fps;

        if (wrapMode == WrapLoop || wrapMode == WrapRandomLoop)
        {
            if (frame >= frameCount) frame = PositiveModulo(frame, frameCount);
            return frame / fps;
        }

        if (wrapMode == WrapLoopSection && frame >= frameCount && loopStart >= 0 && loopStart < frameCount)
        {
            float loopLength = frameCount - loopStart;
            frame = loopStart + PositiveModulo(frame - loopStart, loopLength);
            return frame / fps;
        }

        if (wrapMode == WrapPingPong)
        {
            if (frameCount == 1) return 0f;
            float cycle = 2f * (frameCount - 1);
            frame = PositiveModulo(frame, cycle);
            if (!playing && frame >= frameCount)
                frame = Math.Max(0f, Math.Min(frameCount - 1f, cycle - (float)Math.Floor(frame)));
            return frame / fps;
        }

        return frame / fps;
    }

    internal static float Drift(float localTime, float targetTime, float fps, int frameCount, int loopStart, int wrapMode, bool playing)
    {
        if (float.IsNaN(localTime) || float.IsInfinity(localTime) || localTime < 0f) localTime = 0f;
        if (float.IsNaN(targetTime) || float.IsInfinity(targetTime) || targetTime < 0f) targetTime = 0f;
        if (fps <= 0f || float.IsNaN(fps) || float.IsInfinity(fps) || frameCount <= 0)
            return Math.Abs(localTime - targetTime);

        if (wrapMode == WrapOnce)
        {
            float lastFrameTime = (frameCount - 1f) / fps;
            return Math.Abs(Math.Min(localTime, lastFrameTime) - Math.Min(targetTime, lastFrameTime));
        }

        float difference = Math.Abs(localTime - targetTime);
        float period = 0f;
        if (wrapMode == WrapLoop || wrapMode == WrapRandomLoop)
            period = frameCount / fps;
        else if (wrapMode == WrapLoopSection && loopStart >= 0 && loopStart < frameCount &&
            localTime * fps >= loopStart && targetTime * fps >= loopStart)
            period = (frameCount - loopStart) / fps;
        else if (wrapMode == WrapPingPong && frameCount > 1 && playing)
            period = 2f * (frameCount - 1) / fps;

        if (period <= 0f) return difference;
        float wrapped = PositiveModulo(difference, period);
        return Math.Min(wrapped, period - wrapped);
    }

    private static float PositiveModulo(float value, float modulus)
    {
        float result = value % modulus;
        return result < 0f ? result + modulus : result;
    }
}
