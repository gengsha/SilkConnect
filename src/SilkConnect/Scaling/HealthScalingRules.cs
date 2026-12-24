// Pure C# dynamic health scaling rules, HC v0.3.3 geometric multiplier, fractional damage budget,
// active participant counting, and Silksong Boss vs Ordinary enemy classification (no Unity/SSMP deps).
//
// Design & arithmetic adapted from hollowConnect v0.3.3
// (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only, Copyright (c) 2026 HollowConnect contributors):
// - src/HKMP/Game/Client/Entity/BossHealthScale.cs (BossHealthScale.Multiplier & BossDamageBudget)
// - src/HollowConnect/BossHealthParameterRow.cs (0-400% normalization, parsing & formatting)
// - src/HollowConnect/CoopRuntime.cs (CurrentBossHealthMultiplier 2s freshness & participant rules)
// SilkConnect uses separate opt-in switches and coefficients for bosses and ordinary enemies.

using System;
using System.Collections.Generic;
using System.Globalization;

namespace SilkConnect.Scaling;

public enum EnemyScalingKind : byte
{
    Ordinary = 0,
    Boss = 1
}

public enum ParticipantLife : byte
{
    Loading = 0,
    Alive = 1,
    Down = 2,
    Resetting = 3,
    Returning = 4,
    Spectating = 5,
    Observing = 6
}

public readonly struct ParticipantSample
{
    public string Scene { get; }
    public double SeenAgeSeconds { get; }
    public ParticipantLife Life { get; }

    public ParticipantSample(string scene, double seenAgeSeconds, ParticipantLife life)
    {
        Scene = scene ?? "";
        SeenAgeSeconds = seenAgeSeconds;
        Life = life;
    }
}

public readonly struct HealthScalingSettings : IEquatable<HealthScalingSettings>
{
    public const float DefaultExtraHealthPerPlayer = 0.6f;
    public const float MinExtraHealthPerPlayer = 0.0f;
    public const float MaxExtraHealthPerPlayer = 4.0f;

    public bool DynamicBossHealth { get; }
    public bool DynamicOrdinaryEnemyHealth { get; }
    // Retain the original public property and config key for the boss coefficient.
    public float ExtraHealthPerPlayer { get; }
    public float OrdinaryExtraHealthPerPlayer { get; }
    public bool EffectiveOrdinaryEnemyHealth => DynamicOrdinaryEnemyHealth;

    public static HealthScalingSettings Default => new(false, false, DefaultExtraHealthPerPlayer);

    public HealthScalingSettings(bool dynamicBossHealth, bool dynamicOrdinaryEnemyHealth, float extraHealthPerPlayer)
        : this(dynamicBossHealth, dynamicOrdinaryEnemyHealth, extraHealthPerPlayer, extraHealthPerPlayer) { }

    public HealthScalingSettings(bool dynamicBossHealth, bool dynamicOrdinaryEnemyHealth,
        float extraHealthPerPlayer, float ordinaryExtraHealthPerPlayer)
    {
        DynamicBossHealth = dynamicBossHealth;
        DynamicOrdinaryEnemyHealth = dynamicOrdinaryEnemyHealth;
        ExtraHealthPerPlayer = HealthScalingRules.NormalizeParameter(extraHealthPerPlayer);
        OrdinaryExtraHealthPerPlayer = HealthScalingRules.NormalizeParameter(ordinaryExtraHealthPerPlayer);
    }

    public bool AppliesTo(EnemyScalingKind kind) => kind switch
    {
        EnemyScalingKind.Boss => DynamicBossHealth,
        EnemyScalingKind.Ordinary => DynamicOrdinaryEnemyHealth,
        _ => false
    };

    public HealthScalingSettings WithBossEnabled(bool enabled) =>
        new(enabled, DynamicOrdinaryEnemyHealth, ExtraHealthPerPlayer, OrdinaryExtraHealthPerPlayer);

    public HealthScalingSettings WithOrdinaryEnabled(bool enabled) =>
        new(DynamicBossHealth, enabled, ExtraHealthPerPlayer, OrdinaryExtraHealthPerPlayer);

    public HealthScalingSettings WithExtraHealth(float parameter) =>
        new(DynamicBossHealth, DynamicOrdinaryEnemyHealth, parameter, OrdinaryExtraHealthPerPlayer);

    public HealthScalingSettings WithOrdinaryExtraHealth(float parameter) =>
        new(DynamicBossHealth, DynamicOrdinaryEnemyHealth, ExtraHealthPerPlayer, parameter);

    public bool Equals(HealthScalingSettings other) =>
        DynamicBossHealth == other.DynamicBossHealth &&
        DynamicOrdinaryEnemyHealth == other.DynamicOrdinaryEnemyHealth &&
        ExtraHealthPerPlayer == other.ExtraHealthPerPlayer &&
        OrdinaryExtraHealthPerPlayer == other.OrdinaryExtraHealthPerPlayer;

    public override bool Equals(object? obj) => obj is HealthScalingSettings other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(DynamicBossHealth, DynamicOrdinaryEnemyHealth,
        ExtraHealthPerPlayer, OrdinaryExtraHealthPerPlayer);
}

public static class HealthScalingRules
{
    public const double FreshnessWindowSeconds = 2.0;
    public const double MaxMultiplier = 10.0;
    public const int MaxPlayerIterations = 256;

    public static readonly float[] ParameterPresets =
    {
        0.0f, 0.25f, 0.50f, 0.60f, 0.80f, 1.00f, 1.50f, 2.00f, 3.00f, 4.00f
    };

    private static readonly HashSet<string> KnownBossNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mossbone Mother",
        "Moss Mother",
        "Bone Beast",
        "Bone Flyer Giant",
        "SG_head",
        "Song Golem",
        "Bone Hunter Trapper",
        "Dancer A",
        "Dancer B",
        "Driller A",
        "Driller B",
        "Last Judge",
        "Phantom",
        "Splinter Queen",
        "First Weaver",
        "Giant Centipede Head",
        "Giant Centipede Coil",
        "Giant Centipede Butt",
        "Spinner Boss",
        "Silk Boss",
        "Conductor Boss",
        "Hunter Queen Boss",
        "Flower Queen Boss",
        "Cloverstag White Boss",
        "Lace",
        "Lost Lace",
        "Trobbio",
        "Moorwing",
        "Vampire Gnat",
        "Skull King",
        "Broodmother",
        "Slab Fly Broodmother",
        "Roachkeeper Chef",
        "Shakra",
        "Garmond",
        "Seth",
        "Karmelita",
        "Nyleth",
        "Grand Mother Silk",
        "Widow",
        "Craggler"
    };

    private static readonly string[] OrdinaryAddHints =
    {
        "Smn", "Spike", "Goomba", "Crawler", "Pilgrim", "Shooter", "Bullet", "Glob", "Harp", "Ground Bell", "Handmaiden"
    };

    public static float NormalizeParameter(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value))
            return HealthScalingSettings.DefaultExtraHealthPerPlayer;
        float clamped = Math.Max(HealthScalingSettings.MinExtraHealthPerPlayer,
            Math.Min(HealthScalingSettings.MaxExtraHealthPerPlayer, value));
        return (float)Math.Round(clamped, 6);
    }

    public static bool TryParsePercent(string? raw, out float parameter)
    {
        parameter = HealthScalingSettings.DefaultExtraHealthPerPlayer;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string trimmed = raw!.Trim();
        if (trimmed.EndsWith("%", StringComparison.Ordinal))
            trimmed = trimmed.Substring(0, trimmed.Length - 1).Trim();
        if (!float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out float percent))
            return false;
        if (float.IsNaN(percent) || float.IsInfinity(percent) || percent < 0f || percent > 400f)
            return false;
        parameter = NormalizeParameter(percent / 100f);
        return true;
    }

    public static string FormatPercentNumber(float parameter) =>
        (NormalizeParameter(parameter) * 100f).ToString("0.###", CultureInfo.InvariantCulture);

    public static string FormatPercentLabel(float parameter) =>
        FormatPercentNumber(parameter) + "%";

    public static int ParameterToNearestPresetIndex(float parameter)
    {
        float norm = NormalizeParameter(parameter);
        int best = 0;
        float bestDiff = float.MaxValue;
        for (int i = 0; i < ParameterPresets.Length; i++)
        {
            float diff = Math.Abs(ParameterPresets[i] - norm);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = i;
            }
        }
        return best;
    }

    public static float StepPreset(float current, int delta)
    {
        int idx = ParameterToNearestPresetIndex(current);
        int len = ParameterPresets.Length;
        int next = (idx + delta) % len;
        if (next < 0) next += len;
        return ParameterPresets[next];
    }

    /// <summary>
    /// Exact hollowConnect v0.3.3 BossHealthScale.Multiplier:
    /// M(N, p) = min(10, 1 + p + p^2 + ... + p^(N-1)).
    /// </summary>
    public static double Multiplier(int players, double parameter)
    {
        if (players <= 1) return 1.0;
        if (double.IsNaN(parameter) || double.IsInfinity(parameter)) return 1.0;
        parameter = Math.Round(Math.Max(0.0, Math.Min(4.0, parameter)), 6);
        double total = 1.0;
        double term = parameter;
        int limit = Math.Min(MaxPlayerIterations, players);
        for (int i = 1; i < limit; i++)
        {
            total += term;
            if (total >= MaxMultiplier) return MaxMultiplier;
            term *= parameter;
        }
        return total;
    }

    /// <summary>
    /// Counts active same-scene participants matching HC v0.3.3 CoopRuntime.CurrentBossHealthMultiplier:
    /// - Returns 0 (multiplier 1.0) when local player is resetting or returning.
    /// - Local counts as 1 unless voluntarily observing (Down and death-Spectating ARE counted).
    /// - Remote peers count when in localScene, seen within &lt; 2.0s, and not Returning/Resetting/Loading/Observing.
    /// </summary>
    public static int CountActiveParticipants(
        string localScene,
        bool localResetting,
        bool localReturning,
        bool localObserving,
        IEnumerable<ParticipantSample>? peers)
    {
        if (string.IsNullOrWhiteSpace(localScene) || localResetting || localReturning)
            return 0;

        int count = localObserving ? 0 : 1;
        if (peers == null) return count;

        foreach (var peer in peers)
        {
            if (!string.Equals(peer.Scene, localScene, StringComparison.Ordinal))
                continue;
            if (double.IsNaN(peer.SeenAgeSeconds) || peer.SeenAgeSeconds < 0.0 || peer.SeenAgeSeconds >= FreshnessWindowSeconds)
                continue;
            if (peer.Life == ParticipantLife.Returning ||
                peer.Life == ParticipantLife.Resetting ||
                peer.Life == ParticipantLife.Loading ||
                peer.Life == ParticipantLife.Observing)
                continue;
            // Alive, Down, and death-Spectating are counted (exact HC rule).
            count++;
        }
        return count;
    }

    public static double ComputeMultiplier(
        HealthScalingSettings settings,
        EnemyScalingKind enemyKind,
        bool connected,
        string localScene,
        bool localResetting,
        bool localReturning,
        bool localObserving,
        IEnumerable<ParticipantSample>? peers,
        out int activePlayers)
    {
        activePlayers = 0;
        if (!connected || !settings.AppliesTo(enemyKind))
            return 1.0;

        activePlayers = CountActiveParticipants(localScene, localResetting, localReturning, localObserving, peers);
        if (activePlayers <= 1) return 1.0;
        return Multiplier(activePlayers, enemyKind == EnemyScalingKind.Ordinary
            ? settings.OrdinaryExtraHealthPerPlayer : settings.ExtraHealthPerPlayer);
    }

    public static EnemyScalingKind ClassifyEnemy(
        string? sceneName,
        string? objectName,
        string? hierarchyPath,
        int initHp,
        bool isDedicatedBoss,
        bool isInNativeBossScope)
    {
        string obj = StripUnityCloneAndIndex(objectName);
        string path = hierarchyPath ?? "";
        string scene = sceneName ?? "";

        if (isDedicatedBoss) return EnemyScalingKind.Boss;

        // Explicitly exclude summoned minions, spikes, projectiles, and ordinary mobs even inside Boss arenas.
        if (IsOrdinaryAddName(obj))
            return EnemyScalingKind.Ordinary;

        if (KnownBossNames.Contains(obj))
            return EnemyScalingKind.Boss;

        // The network scope also contains attack controllers and summons.
        if (isInNativeBossScope)
            return EnemyScalingKind.Ordinary;

        if (obj.IndexOf("Boss", StringComparison.OrdinalIgnoreCase) >= 0)
            return EnemyScalingKind.Boss;

        bool inBossContext =
            scene.IndexOf("_boss", StringComparison.OrdinalIgnoreCase) >= 0 ||
            path.IndexOf("Boss Scene", StringComparison.OrdinalIgnoreCase) >= 0 ||
            path.IndexOf("Boss Control", StringComparison.OrdinalIgnoreCase) >= 0 ||
            path.IndexOf("Boss Holder", StringComparison.OrdinalIgnoreCase) >= 0;

        if (inBossContext && initHp >= 120 && !string.Equals(obj, "Enemy", StringComparison.OrdinalIgnoreCase))
            return EnemyScalingKind.Boss;

        return EnemyScalingKind.Ordinary;
    }

    private static bool IsOrdinaryAddName(string normalizedName)
    {
        if (normalizedName.Length == 0) return false;
        if (string.Equals(normalizedName, "Enemy", StringComparison.OrdinalIgnoreCase)) return true;
        if (normalizedName.EndsWith(" Flyer", StringComparison.OrdinalIgnoreCase) &&
            normalizedName.IndexOf("Giant", StringComparison.OrdinalIgnoreCase) < 0)
            return true;
        foreach (var hint in OrdinaryAddHints)
        {
            if (normalizedName.IndexOf(hint, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        return false;
    }

    internal static string StripUnityCloneAndIndex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw!.Trim();
        int cloneIdx = s.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
        if (cloneIdx >= 0) s = s.Substring(0, cloneIdx).Trim();

        // Strip trailing "[0]" or "(1)" numbering used in Unity scene hierarchies.
        while (s.Length > 0)
        {
            if (s[s.Length - 1] == ']')
            {
                int open = s.LastIndexOf('[');
                if (open > 0) { s = s.Substring(0, open).Trim(); continue; }
            }
            if (s[s.Length - 1] == ')')
            {
                int open = s.LastIndexOf('(');
                if (open > 0 && IsAllDigits(s, open + 1, s.Length - 1))
                {
                    s = s.Substring(0, open).Trim();
                    continue;
                }
            }
            break;
        }
        return s;
    }

    private static bool IsAllDigits(string s, int start, int endExclusive)
    {
        if (start >= endExclusive) return false;
        for (int i = start; i < endExclusive; i++)
        {
            if (s[i] < '0' || s[i] > '9') return false;
        }
        return true;
    }
}

/// <summary>
/// Fractional damage accumulator matching hollowConnect v0.3.3 BossDamageBudget.
/// Preserves native hit/silk/evasion flow while dividing accepted HP debit by M(N, p)
/// and carrying fractional remainder across strikes.
/// </summary>
public sealed class DamageScalingBudget
{
    private double remainder;

    public double Remainder => remainder;

    public void Reset() => remainder = 0.0;

    public int Scale(int damage, double multiplier)
    {
        if (damage <= 0) return damage;
        if (double.IsNaN(multiplier) || double.IsInfinity(multiplier) || multiplier <= 1.0)
        {
            remainder = 0.0;
            return damage;
        }
        double exact = damage / Math.Min(HealthScalingRules.MaxMultiplier, multiplier) + remainder;
        int result = (int)Math.Floor(exact + 1e-9);
        remainder = Math.Max(0.0, exact - result);
        return result;
    }
}
