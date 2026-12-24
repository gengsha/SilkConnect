using System;
using System.Collections.Generic;
using SilkConnect.Scaling;

int checks = 0;

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException("FAILED: " + label);
    checks++;
}

void CheckNear(double actual, double expected, double tol, string label)
{
    if (Math.Abs(actual - expected) > tol)
        throw new InvalidOperationException($"FAILED [{label}]: expected {expected}, actual {actual}");
    checks++;
}

void CheckEq<T>(T actual, T expected, string label)
{
    if (!EqualityComparer<T>.Default.Equals(actual, expected))
        throw new InvalidOperationException($"FAILED [{label}]: expected '{expected}', actual '{actual}'");
    checks++;
}

// 1. Switches, parameters and legacy shared values
var def = HealthScalingSettings.Default;
Check(!def.DynamicBossHealth && !def.DynamicOrdinaryEnemyHealth, "Both switches default off");
CheckNear(def.ExtraHealthPerPlayer, 0.6, 1e-6, "Boss default 60%");
CheckNear(def.OrdinaryExtraHealthPerPlayer, 0.6, 1e-6, "Ordinary default 60%");
var bossOnly = def.WithBossEnabled(true);
var ordinaryOnly = def.WithOrdinaryEnabled(true);
var bothOn = bossOnly.WithOrdinaryEnabled(true);
Check(bothOn.WithBossEnabled(false).Equals(ordinaryOnly), "Turning off bosses preserves ordinary");
Check(bothOn.WithOrdinaryEnabled(false).Equals(bossOnly), "Turning off ordinary preserves bosses");
Check(ordinaryOnly.WithBossEnabled(true).Equals(bothOn), "Boss re-enable preserves ordinary");
CheckNear(new HealthScalingSettings(true, true, 0.37f).OrdinaryExtraHealthPerPlayer, 0.37, 1e-6, "Legacy shared parameter");
var split = bothOn.WithOrdinaryExtraHealth(0.2f);
Check(!split.Equals(bothOn), "Ordinary parameter participates in equality");
Check(split.WithExtraHealth(0.8f).Equals(new HealthScalingSettings(true, true, 0.8f, 0.2f)), "Boss change preserves ordinary parameter");
Check(split.WithBossEnabled(false).WithOrdinaryEnabled(false).Equals(new HealthScalingSettings(false, false, 0.6f, 0.2f)), "Turning off preserves both values");
Check(split.WithOrdinaryExtraHealth(99f).Equals(new HealthScalingSettings(true, true, 0.6f, 4f)), "Ordinary independently clamped");
foreach (bool boss in new[] { false, true })
foreach (bool ordinary in new[] { false, true })
{
    var settings = new HealthScalingSettings(boss, ordinary, 0.6f, 0.2f);
    var duo = new[] { new ParticipantSample("Tut_02", 0.1, ParticipantLife.Alive) };
    double Scale(EnemyScalingKind kind) => HealthScalingRules.ComputeMultiplier(settings, kind, true, "Tut_02", false, false, false, duo, out _);
    CheckNear(Scale(EnemyScalingKind.Boss), boss ? 1.6 : 1, 1e-9, $"Boss {boss}/{ordinary}");
    CheckNear(Scale(EnemyScalingKind.Ordinary), ordinary ? 1.2 : 1, 1e-9, $"Ordinary {boss}/{ordinary}");
}

// 2. Parameter parsing, clamping & formatting (0-400%)
Check(HealthScalingRules.TryParsePercent("60", out var p60) && Math.Abs(p60 - 0.6f) < 1e-6f, "parse 60");
Check(HealthScalingRules.TryParsePercent("60%", out var p60b) && Math.Abs(p60b - 0.6f) < 1e-6f, "parse 60%");
Check(HealthScalingRules.TryParsePercent("0", out var p0) && p0 == 0f, "parse 0");
Check(HealthScalingRules.TryParsePercent("400", out var p400) && Math.Abs(p400 - 4f) < 1e-6f, "parse 400");
Check(HealthScalingRules.TryParsePercent("80.5", out var p805) && Math.Abs(p805 - 0.805f) < 1e-5f, "parse 80.5");
Check(!HealthScalingRules.TryParsePercent("-1", out _), "reject negative");
Check(!HealthScalingRules.TryParsePercent("400.1", out _), "reject > 400");
Check(!HealthScalingRules.TryParsePercent("abc", out _), "reject non-numeric");
Check(!HealthScalingRules.TryParsePercent("NaN", out _), "reject NaN");
Check(!HealthScalingRules.TryParsePercent("Infinity", out _), "reject Infinity");
Check(!HealthScalingRules.TryParsePercent("", out _), "reject empty");
CheckEq(HealthScalingRules.FormatPercentLabel(0.6f), "60%", "format 60%");
CheckEq(HealthScalingRules.FormatPercentLabel(0.0f), "0%", "format 0%");
CheckEq(HealthScalingRules.FormatPercentLabel(4.0f), "400%", "format 400%");
CheckNear(HealthScalingRules.NormalizeParameter(float.NaN), 0.6, 1e-6, "NaN -> 0.6");
CheckNear(HealthScalingRules.NormalizeParameter(99f), 4.0, 1e-6, "clamp >4 -> 4");
CheckNear(HealthScalingRules.NormalizeParameter(-2f), 0.0, 1e-6, "clamp <0 -> 0");

// 3. Exact HC geometric multiplier formula M(N, p) = min(10, 1 + p + p^2 + ... + p^(N-1))
CheckNear(HealthScalingRules.Multiplier(0, 0.6), 1.0, 1e-9, "N=0 -> 1.0");
CheckNear(HealthScalingRules.Multiplier(1, 0.6), 1.0, 1e-9, "N=1 -> 1.0");
CheckNear(HealthScalingRules.Multiplier(2, 0.6), 1.6, 1e-9, "N=2 p=0.6 -> 1.60");
CheckNear(HealthScalingRules.Multiplier(3, 0.6), 1.96, 1e-9, "N=3 p=0.6 -> 1.96");
CheckNear(HealthScalingRules.Multiplier(4, 0.6), 2.176, 1e-9, "N=4 p=0.6 -> 2.176");
CheckNear(HealthScalingRules.Multiplier(3, 0.8), 2.44, 1e-9, "N=3 p=0.8 -> 2.44");
CheckNear(HealthScalingRules.Multiplier(4, 0.0), 1.0, 1e-9, "p=0 -> 1.0");
CheckNear(HealthScalingRules.Multiplier(3, 4.0), 10.0, 1e-9, "cap at 10x (1+4+16 -> 10)");
CheckNear(HealthScalingRules.Multiplier(500, 1.0), 10.0, 1e-9, "large N capped at 10x");
CheckNear(HealthScalingRules.Multiplier(3, double.NaN), 1.0, 1e-9, "NaN parameter -> 1.0");

// 4. Fractional DamageScalingBudget remainder accumulation & reset
var budget = new DamageScalingBudget();
// 8 strikes of 1 damage at M=1.6 => exact total 8 / 1.6 = 5 HP!
int[] seq1 = new int[8];
int sum1 = 0;
for (int i = 0; i < 8; i++)
{
    seq1[i] = budget.Scale(1, 1.6);
    sum1 += seq1[i];
}
CheckEq(seq1[0], 0, "1 damage at 1.6x -> 0 integer debit on hit 1 (remainder 0.625)");
CheckEq(seq1[1], 1, "hit 2 -> 1 debit (remainder 0.25)");
CheckEq(sum1, 5, "8 hits of 1 damage at 1.6x total exactly 5 HP");
CheckNear(budget.Remainder, 0.0, 1e-6, "remainder cleared cleanly at exact multiple");

// 5 damage at 1.6x => 3.125 -> 3 (rem 0.125); then 5 => 3.25 -> 3 (rem 0.25); ... 8 hits of 5 = 40 / 1.6 = 25 exact!
budget.Reset();
int sum5 = 0;
for (int i = 0; i < 8; i++) sum5 += budget.Scale(5, 1.6);
CheckEq(sum5, 25, "8 needle hits of 5 damage at 1.6x total exactly 25 HP");

// Returning to multiplier 1.0 clears remainder and passes raw damage through
budget.Reset();
CheckEq(budget.Scale(1, 1.6), 0, "seed non-zero remainder");
Check(budget.Remainder > 0.5, "remainder stored");
CheckEq(budget.Scale(5, 1.0), 5, "multiplier 1.0 returns raw damage");
CheckNear(budget.Remainder, 0.0, 1e-9, "multiplier 1.0 clears remainder");

// Non-positive damage passes through unchanged
CheckEq(budget.Scale(0, 1.6), 0, "0 damage unchanged");
CheckEq(budget.Scale(-3, 1.6), -3, "negative damage unchanged");

// 5. HC active same-scene participant counting (2s freshness, Down & death-Spectating counted, Returning/Observing/stale excluded)
var peers = new[]
{
    new ParticipantSample("Tut_03", 0.3, ParticipantLife.Alive),       // counted (+1)
    new ParticipantSample("Tut_03", 1.2, ParticipantLife.Down),        // counted (+1, HC rule)
    new ParticipantSample("Tut_03", 0.8, ParticipantLife.Spectating),  // counted (+1, HC death-spectate rule)
    new ParticipantSample("Tut_03", 0.4, ParticipantLife.Returning),   // excluded
    new ParticipantSample("Tut_03", 0.4, ParticipantLife.Resetting),   // excluded
    new ParticipantSample("Tut_03", 0.4, ParticipantLife.Observing),   // excluded
    new ParticipantSample("Tut_03", 0.4, ParticipantLife.Loading),     // excluded
    new ParticipantSample("Tut_03", 2.0, ParticipantLife.Alive),       // stale (>= 2s), excluded
    new ParticipantSample("Tut_02", 0.1, ParticipantLife.Alive)        // other scene, excluded
};
int counted = HealthScalingRules.CountActiveParticipants("Tut_03", false, false, false, peers);
CheckEq(counted, 4, "local + Alive + Down + Spectating = 4 active participants");
CheckEq(HealthScalingRules.CountActiveParticipants("Tut_03", localResetting: true, false, false, peers), 0, "local resetting -> 0");
CheckEq(HealthScalingRules.CountActiveParticipants("Tut_03", false, localReturning: true, false, peers), 0, "local returning -> 0");
CheckEq(HealthScalingRules.CountActiveParticipants("Tut_03", false, false, localObserving: true, peers), 3, "local voluntary observing excludes self");

double mBoss = HealthScalingRules.ComputeMultiplier(bossOnly, EnemyScalingKind.Boss, true, "Tut_03", false, false, false,
    new[] { new ParticipantSample("Tut_03", 0.2, ParticipantLife.Alive) }, out int nBoss);
CheckEq(nBoss, 2, "2 active players in Tut_03");
CheckNear(mBoss, 1.6, 1e-9, "Boss multiplier 1.6x for 2 players at 60%");

double mOrdOff = HealthScalingRules.ComputeMultiplier(bossOnly, EnemyScalingKind.Ordinary, true, "Tut_03", false, false, false,
    new[] { new ParticipantSample("Tut_03", 0.2, ParticipantLife.Alive) }, out _);
CheckNear(mOrdOff, 1.0, 1e-9, "Ordinary stays 1.0x when ordinary toggle OFF");

double mOrdOn = HealthScalingRules.ComputeMultiplier(bothOn, EnemyScalingKind.Ordinary, true, "Tut_02", false, false, false,
    new[] { new ParticipantSample("Tut_02", 0.2, ParticipantLife.Alive) }, out _);
CheckNear(mOrdOn, 1.6, 1e-9, "Ordinary scales to 1.6x when ordinary toggle manually ON");

// 6. Boss vs Ordinary classification across Silksong scenes
CheckEq(HealthScalingRules.ClassifyEnemy("Tut_03", "Mossbone Mother", "Battle Scene/Wave 1/Mossbone Mother", 120, true, false),
    EnemyScalingKind.Boss, "Mossbone Mother -> Boss");
CheckEq(HealthScalingRules.ClassifyEnemy("Cog_Dancers_boss", "Dancer A", "Dancer Control/Dancer A", 350, false, true),
    EnemyScalingKind.Boss, "Cog Dancer A -> Boss");
CheckEq(HealthScalingRules.ClassifyEnemy("Belltown_Shrine", "Spinner Boss", "Boss Scene/Spinner Boss", 360, false, true),
    EnemyScalingKind.Boss, "Shrine Spinner Boss -> Boss");
CheckEq(HealthScalingRules.ClassifyEnemy("Belltown_Shrine", "Spinner AtkBell", "Boss Scene/Spinner AtkBell", 120, false, true),
    EnemyScalingKind.Ordinary, "Shrine attack bell does not inherit Boss scaling from its scope");
CheckEq(HealthScalingRules.ClassifyEnemy("Bone_05_boss", "Bone Beast", "Boss Scene/Bone Beast", 150, false, false),
    EnemyScalingKind.Boss, "Bell Beast -> Boss");
CheckEq(HealthScalingRules.ClassifyEnemy("Ant_19", "Bone Flyer Giant", "Boss Scene/Bone Flyer Giant", 220, false, false),
    EnemyScalingKind.Boss, "Savage Beastfly -> Boss");
CheckEq(HealthScalingRules.ClassifyEnemy("Ant_19", "Bone Flyer Smn (1)", "Boss Scene/Bone Flyer Smn (1)", 25, false, false),
    EnemyScalingKind.Ordinary, "Boss-summoned minion -> Ordinary (not Boss)");
CheckEq(HealthScalingRules.ClassifyEnemy("Shellwood_18", "Splinter Queen Spike (2)", "Boss Scene/Splinter Queen Spike (2)", 20, false, false),
    EnemyScalingKind.Ordinary, "Boss spike add -> Ordinary");
CheckEq(HealthScalingRules.ClassifyEnemy("Tut_02", "MossBone Crawler (1)", "MossBone Crawler (1)", 10, false, false),
    EnemyScalingKind.Ordinary, "Tut_02 crawler -> Ordinary");
CheckEq(HealthScalingRules.ClassifyEnemy("Song_04", "Song Handmaiden", "Battle Scene/Wave 2/Song Handmaiden", 45, false, false),
    EnemyScalingKind.Ordinary, "Song_04 wave mob -> Ordinary");

Console.WriteLine($"ScalingRules passed {checks} checks.");
