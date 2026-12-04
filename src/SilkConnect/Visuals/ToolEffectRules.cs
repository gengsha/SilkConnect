// Lightweight teammate tool visual classification, kinematic simplification, opacity scaling,
// and anti-lag rate/cap/distance budgets (pure C#, zero Unity/SSMP dependencies).
//
// Teammate opacity preset & immediate-refresh semantics adapted from hollowConnect v0.3.3
// (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// src/HollowConnect/CoopMod.cs & src/HKMP/Animation/RemotePlayerVisuals.cs.

using System;
using System.Collections.Generic;

namespace SilkConnect.Visuals;

public enum ToolVisualArchetype : byte
{
    LinearDart = 0,
    BallisticArc = 1,
    BoomerangArc = 2,
    RollingDisc = 3,
    HoverDeployable = 4,
    SelfBuffAura = 5
}

[Flags]
public enum ToolEffectFlags : byte
{
    None = 0,
    Poisoned = 1 << 0,
    OnWall = 1 << 1,
    QuickSlingAlt = 1 << 2,
    Upward = 1 << 3,
    ZapImbued = 1 << 4
}

public readonly struct ToolVisualSpec
{
    public ToolVisualArchetype Archetype { get; }
    public float DefaultSpeed { get; }
    public float DefaultUpVelocity { get; }
    public float Gravity { get; }
    public float SpinDegreesPerSec { get; }
    public float LifetimeSec { get; }
    public float ReachOrDrift { get; }
    public float VisualScale { get; }
    public bool ShowEndBurst { get; }
    public uint AccentRgb { get; }

    public ToolVisualSpec(
        ToolVisualArchetype archetype,
        float defaultSpeed,
        float defaultUpVelocity,
        float gravity,
        float spinDegreesPerSec,
        float lifetimeSec,
        float reachOrDrift,
        float visualScale,
        bool showEndBurst,
        uint accentRgb)
    {
        Archetype = archetype;
        DefaultSpeed = defaultSpeed;
        DefaultUpVelocity = defaultUpVelocity;
        Gravity = gravity;
        SpinDegreesPerSec = spinDegreesPerSec;
        LifetimeSec = lifetimeSec;
        ReachOrDrift = reachOrDrift;
        VisualScale = visualScale;
        ShowEndBurst = showEndBurst;
        AccentRgb = accentRgb;
    }
}

public readonly struct ToolVisualSample
{
    public float X { get; }
    public float Y { get; }
    public float AngleDeg { get; }
    public float FadeAlpha { get; }
    public float BurstProgress { get; }

    public ToolVisualSample(float x, float y, float angleDeg, float fadeAlpha, float burstProgress)
    {
        X = x;
        Y = y;
        AngleDeg = angleDeg;
        FadeAlpha = fadeAlpha;
        BurstProgress = burstProgress;
    }
}

public static class ToolEffectRules
{
    public const int MaxToolNameLength = 64;
    public const int MaxActivePerPlayer = 10;
    public const int MaxActiveGlobal = 28;
    public const float MaxDistance = 32f;
    public const float MaxDistanceSq = MaxDistance * MaxDistance;
    public const float MinSendIntervalSec = 0.055f;
    public const int MaxSendsPerSecond = 12;
    public const int ServerMaxRelaysPerSecond = 16;
    public const float MaxLifetimeSec = 5.0f;
    public const float MinOpacityThreshold = 0.001f;

    // Matches hollowConnect v0.3.3 CoopMod.cs OpacityMenuEntry presets.
    public static readonly float[] OpacityPresets = { 1.0f, 0.75f, 0.50f, 0.25f, 0.0f };

    // Tools already synchronized by SSMP 0.3.1 (AnimationManager / BaseAttackTool / BindBurst).
    // Skipping these on our lightweight tool channel prevents duplicate effects while
    // TeammateOpacityManager still fades SSMP's native remote effects.
    private static readonly HashSet<string> SsmpHandledTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "Straight Pin",
        "Tri Pin",
        "Harpoon",
        "Tack",
        "Flea Brew",
        "Brolly Spike",
        "Fractured Mask",
        "Lava Charm",
        "Magnetite Dice",
        "Bell Bind",
        "Dazzle Bind",
        "Dazzle Bind Upgraded"
    };

    private static readonly Dictionary<string, ToolVisualSpec> Specs = new(StringComparer.OrdinalIgnoreCase)
    {
        // Standard ThrowPrefab attack tools omitted by SSMP 0.3.1
        ["Sting Shard"] = new(ToolVisualArchetype.HoverDeployable, 10f, 0f, 0f, 180f, 1.85f, 2.3f, 0.85f, true, 0xD96B6B),
        ["Curve Claws"] = new(ToolVisualArchetype.BoomerangArc, 18f, 1.4f, 0f, 1080f, 0.85f, 8.5f, 0.90f, false, 0xE6D5B8),
        ["Curve Claws Upgraded"] = new(ToolVisualArchetype.BoomerangArc, 21f, 1.7f, 0f, 1260f, 0.95f, 10.5f, 0.95f, false, 0xF5D98E),
        ["Shakra Ring"] = new(ToolVisualArchetype.RollingDisc, 22f, 2.0f, 12f, 1080f, 0.90f, 18f, 0.88f, false, 0xF2C96B),
        ["Pimpilo"] = new(ToolVisualArchetype.BallisticArc, 14.5f, 13.5f, 34f, 520f, 0.72f, 12f, 0.90f, true, 0xFF7B3B),
        ["Dustpilo"] = new(ToolVisualArchetype.BallisticArc, 14.0f, 12.0f, 30f, 460f, 0.72f, 12f, 0.88f, true, 0xD2C6B8),
        ["Conch Drill"] = new(ToolVisualArchetype.LinearDart, 27f, 0f, 0f, 840f, 0.80f, 20f, 0.92f, false, 0xE89B6C),
        ["Cogwork Saw"] = new(ToolVisualArchetype.RollingDisc, 17.5f, 0f, 18f, 1440f, 0.95f, 16f, 0.92f, false, 0xE3B25C),
        ["Cogwork Flier"] = new(ToolVisualArchetype.HoverDeployable, 6.5f, 1.6f, 0f, 0f, 2.10f, 4.8f, 0.82f, false, 0xD9B46A),

        // FSM-driven attack/active red tools omitted by SSMP 0.3.1
        ["WebShot Weaver"] = new(ToolVisualArchetype.LinearDart, 36f, 0f, 0f, 0f, 0.42f, 22f, 0.80f, false, 0xF4F6FF),
        ["WebShot Architect"] = new(ToolVisualArchetype.LinearDart, 34f, 0f, 0f, 0f, 0.45f, 22f, 0.85f, false, 0xFFE6A3),
        ["WebShot Forge"] = new(ToolVisualArchetype.LinearDart, 32f, 0f, 0f, 0f, 0.48f, 22f, 0.85f, true, 0xFF9F5A),
        ["Screw Attack"] = new(ToolVisualArchetype.SelfBuffAura, 0f, 0f, 0f, 960f, 0.65f, 0.9f, 0.95f, false, 0xE8D8C3),
        ["Rosary Cannon"] = new(ToolVisualArchetype.LinearDart, 35f, 0f, 0f, 360f, 0.48f, 22f, 0.72f, false, 0xFF6B6B),
        ["Lightning Rod"] = new(ToolVisualArchetype.LinearDart, 30f, 0f, 0f, 0f, 0.65f, 20f, 0.90f, true, 0x7CE6FF),
        ["Flintstone"] = new(ToolVisualArchetype.SelfBuffAura, 0f, 0f, 0f, 240f, 4.50f, 1.15f, 1.00f, true, 0xFF8C3A),
        ["Silk Snare"] = new(ToolVisualArchetype.HoverDeployable, 6f, 0f, 0f, 90f, 2.00f, 1.4f, 1.05f, true, 0xF2ECFF),
        ["Lifeblood Syringe"] = new(ToolVisualArchetype.SelfBuffAura, 0f, 0f, 0f, 120f, 1.10f, 1.20f, 1.00f, true, 0x62D8FF),
        ["Extractor"] = new(ToolVisualArchetype.SelfBuffAura, 0f, 0f, 0f, 180f, 0.70f, 0.95f, 0.90f, true, 0x9BE7FF)
    };

    private static readonly ToolVisualSpec FallbackLinearSpec =
        new(ToolVisualArchetype.LinearDart, 24f, 0f, 0f, 360f, 0.65f, 18f, 0.85f, false, 0xE6E6E6);

    private static readonly ToolVisualSpec FallbackArcSpec =
        new(ToolVisualArchetype.BallisticArc, 14f, 11f, 30f, 480f, 0.75f, 12f, 0.85f, false, 0xE6E6E6);

    public static bool IsHandledBySsmp(string? toolName) =>
        !string.IsNullOrWhiteSpace(toolName) && SsmpHandledTools.Contains(toolName!.Trim());

    public static bool IsValidToolName(string? toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return false;
        string trimmed = toolName!.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxToolNameLength) return false;
        for (int i = 0; i < trimmed.Length; i++)
        {
            if (char.IsControl(trimmed[i])) return false;
        }
        return true;
    }

    public static ToolVisualSpec ResolveSpec(string? toolName, float throwVelocityY = 0f)
    {
        if (!string.IsNullOrWhiteSpace(toolName) && Specs.TryGetValue(toolName!.Trim(), out var spec))
            return spec;
        return Math.Abs(throwVelocityY) > 4f ? FallbackArcSpec : FallbackLinearSpec;
    }

    public static float ClampOpacity(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value)) return 1.0f;
        if (value < 0f) return 0f;
        if (value > 1f) return 1f;
        return value;
    }

    public static int OpacityToPresetIndex(float value)
    {
        float clamped = ClampOpacity(value);
        int bestIdx = 0;
        float bestDiff = float.MaxValue;
        for (int i = 0; i < OpacityPresets.Length; i++)
        {
            float diff = Math.Abs(OpacityPresets[i] - clamped);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    public static bool TryParseOpacityInput(string? raw, out float opacity)
    {
        opacity = 1.0f;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string token = raw!.Trim();
        if (string.Equals(token, "off", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(token, "full", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(token, "opaque", StringComparison.OrdinalIgnoreCase))
        {
            opacity = 1.0f;
            return true;
        }
        if (string.Equals(token, "hide", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(token, "hidden", StringComparison.OrdinalIgnoreCase))
        {
            opacity = 0.0f;
            return true;
        }

        bool isPercent = token.EndsWith("%", StringComparison.Ordinal);
        if (isPercent) token = token.Substring(0, token.Length - 1).Trim();

        if (!float.TryParse(token, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float parsed))
            return false;
        if (float.IsNaN(parsed) || float.IsInfinity(parsed) || parsed < 0f)
            return false;

        if (isPercent || parsed > 1.0001f)
        {
            if (parsed > 100f) return false;
            opacity = ClampOpacity(parsed / 100f);
            return true;
        }

        opacity = ClampOpacity(parsed);
        return true;
    }

    public static float ComputeEffectiveAlpha(float baseAlpha, float fadeMultiplier, float teammateOpacity)
    {
        float a = Clamp01(baseAlpha) * Clamp01(fadeMultiplier) * ClampOpacity(teammateOpacity);
        return Clamp01(a);
    }

    public static bool ShouldSpawnRemoteVisual(
        bool featureEnabled,
        float teammateOpacity,
        float dx,
        float dy,
        float maxDistanceSq = MaxDistanceSq)
    {
        if (!featureEnabled) return false;
        if (ClampOpacity(teammateOpacity) <= MinOpacityThreshold) return false;
        if (float.IsNaN(dx) || float.IsNaN(dy) || float.IsInfinity(dx) || float.IsInfinity(dy)) return false;
        return (dx * dx + dy * dy) <= maxDistanceSq;
    }

    public static ToolVisualSample EvaluateKinematics(
        ToolVisualSpec spec,
        float originX,
        float originY,
        float dirX,
        float vx,
        float vy,
        float elapsedSec,
        float wallDistance)
    {
        float duration = Clamp(spec.LifetimeSec, 0.1f, MaxLifetimeSec);
        float t = Clamp(elapsedSec, 0f, duration);
        float progress = t / duration;
        float facing = dirX >= 0f ? 1f : -1f;

        float x = originX;
        float y = originY;
        float angle = spec.SpinDegreesPerSec * t * -facing;
        float fade = 1f;
        float burst = 0f;

        switch (spec.Archetype)
        {
            case ToolVisualArchetype.LinearDart:
            {
                float speedX = Math.Abs(vx) > 0.5f ? vx : spec.DefaultSpeed * facing;
                float speedY = Math.Abs(vy) > 0.1f ? vy : spec.DefaultUpVelocity;
                float speed = (float)Math.Sqrt(speedX * speedX + speedY * speedY);
                float maxDist = wallDistance > 0f ? Math.Min(wallDistance, spec.ReachOrDrift) : spec.ReachOrDrift;
                float traveled = Math.Min(speed * t, maxDist);
                float ratio = speed > 0.001f ? traveled / speed : 0f;
                x = originX + speedX * ratio;
                y = originY + speedY * ratio;
                if (Math.Abs(spec.SpinDegreesPerSec) < 0.01f && speed > 0.001f)
                    angle = (float)(Math.Atan2(speedY, speedX) * (180.0 / Math.PI));
                bool hitWall = wallDistance > 0f && speed * t >= wallDistance;
                if (hitWall && spec.ShowEndBurst)
                {
                    float wallTime = speed > 0.001f ? wallDistance / speed : 0f;
                    burst = Clamp01((t - wallTime) / Math.Max(0.12f, duration - wallTime));
                }
                else if (spec.ShowEndBurst && progress > 0.72f)
                {
                    burst = Clamp01((progress - 0.72f) / 0.28f);
                }
                fade = progress > 0.70f ? 1f - ((progress - 0.70f) / 0.30f) : 1f;
                break;
            }
            case ToolVisualArchetype.BallisticArc:
            {
                float speedX = Math.Abs(vx) > 0.5f ? vx : spec.DefaultSpeed * facing;
                float speedY = Math.Abs(vy) > 0.5f ? vy : spec.DefaultUpVelocity;
                float activeSpan = spec.ShowEndBurst ? duration * 0.76f : duration;
                float flightT = Math.Min(t, activeSpan);
                float dx = speedX * flightT;
                if (wallDistance > 0f && Math.Abs(dx) > wallDistance)
                    dx = Math.Sign(dx) * wallDistance;
                x = originX + dx;
                y = originY + speedY * flightT - 0.5f * spec.Gravity * flightT * flightT;
                if (spec.ShowEndBurst && t >= activeSpan)
                {
                    burst = Clamp01((t - activeSpan) / Math.Max(0.08f, duration - activeSpan));
                    fade = 1f - burst;
                }
                else
                {
                    fade = progress > 0.75f ? 1f - ((progress - 0.75f) / 0.25f) : 1f;
                }
                break;
            }
            case ToolVisualArchetype.BoomerangArc:
            {
                float reach = wallDistance > 0f ? Math.Min(wallDistance, spec.ReachOrDrift) : spec.ReachOrDrift;
                // Smooth out-and-back curve: 0 -> reach -> -0.15*reach
                float outFactor = (float)Math.Sin(progress * Math.PI);
                x = originX + facing * reach * outFactor;
                y = originY + spec.DefaultUpVelocity * (float)Math.Sin(progress * Math.PI * 2.0) * 0.35f;
                fade = progress > 0.78f ? 1f - ((progress - 0.78f) / 0.22f) : 1f;
                break;
            }
            case ToolVisualArchetype.RollingDisc:
            {
                float speedX = Math.Abs(vx) > 0.5f ? vx : spec.DefaultSpeed * facing;
                float maxDist = wallDistance > 0f ? Math.Min(wallDistance, spec.ReachOrDrift) : spec.ReachOrDrift;
                float rawDx = speedX * t;
                float clampedDx = Math.Abs(rawDx) > maxDist ? Math.Sign(rawDx) * maxDist : rawDx;
                x = originX + clampedDx;
                // Gentle settle toward ground level without heavy physics
                float drop = Math.Min(1.2f, 0.25f * spec.Gravity * t * t);
                y = originY + spec.DefaultUpVelocity * Math.Min(t, 0.15f) - drop * 0.25f;
                fade = progress > 0.75f ? 1f - ((progress - 0.75f) / 0.25f) : 1f;
                break;
            }
            case ToolVisualArchetype.HoverDeployable:
            {
                float popT = Clamp01(t / 0.18f);
                float easeOut = 1f - (1f - popT) * (1f - popT);
                float maxDist = wallDistance > 0f ? Math.Min(wallDistance, spec.ReachOrDrift) : spec.ReachOrDrift;
                float drift = spec.DefaultSpeed > 0f && spec.ReachOrDrift > 3.0f
                    ? Math.Min(maxDist, 1.4f * easeOut + (spec.ReachOrDrift - 1.4f) * progress)
                    : Math.Min(maxDist, spec.ReachOrDrift * easeOut);
                x = originX + facing * drift;
                y = originY + spec.DefaultUpVelocity * 0.35f * easeOut + 0.22f * (float)Math.Sin(t * 5.0);
                if (spec.ShowEndBurst && progress > 0.80f)
                    burst = Clamp01((progress - 0.80f) / 0.20f);
                fade = progress < 0.08f
                    ? progress / 0.08f
                    : (progress > 0.76f ? 1f - ((progress - 0.76f) / 0.24f) : 1f);
                break;
            }
            case ToolVisualArchetype.SelfBuffAura:
            {
                x = originX;
                y = originY;
                burst = progress;
                fade = progress < 0.10f
                    ? progress / 0.10f
                    : (progress > 0.75f ? 1f - ((progress - 0.75f) / 0.25f) : 0.85f + 0.15f * (float)Math.Sin(t * 10.0));
                break;
            }
        }

        return new ToolVisualSample(x, y, angle, Clamp01(fade), Clamp01(burst));
    }

    private static float Clamp(float value, float min, float max) =>
        value < min ? min : (value > max ? max : value);

    private static float Clamp01(float value) => Clamp(value, 0f, 1f);
}

public sealed class SlidingRateLimiter
{
    private readonly double[] stamps;
    private readonly double windowSec;
    private readonly double minIntervalSec;
    private int count;
    private int head;
    private double lastAccepted = double.NegativeInfinity;

    public SlidingRateLimiter(int maxPerWindow, double windowSec = 1.0, double minIntervalSec = 0.0)
    {
        if (maxPerWindow < 1) throw new ArgumentOutOfRangeException(nameof(maxPerWindow));
        stamps = new double[maxPerWindow];
        this.windowSec = windowSec > 0 ? windowSec : 1.0;
        this.minIntervalSec = minIntervalSec >= 0 ? minIntervalSec : 0.0;
    }

    public bool TryAcquire(double nowSec)
    {
        if (double.IsNaN(nowSec) || double.IsInfinity(nowSec)) return false;
        if (nowSec < lastAccepted)
        {
            Reset();
        }

        if (minIntervalSec > 0 && (nowSec - lastAccepted) < minIntervalSec)
            return false;

        double cutoff = nowSec - windowSec;
        while (count > 0 && stamps[head] <= cutoff)
        {
            head = (head + 1) % stamps.Length;
            count--;
        }

        if (count >= stamps.Length)
            return false;

        int tail = (head + count) % stamps.Length;
        stamps[tail] = nowSec;
        count++;
        lastAccepted = nowSec;
        return true;
    }

    public void Reset()
    {
        count = 0;
        head = 0;
        lastAccepted = double.NegativeInfinity;
    }
}
