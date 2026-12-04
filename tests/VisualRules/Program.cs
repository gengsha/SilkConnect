using System;
using SilkConnect.Visuals;

int checks = 0;

void Check(bool condition, string label)
{
    checks++;
    if (!condition)
    {
        Console.Error.WriteLine($"FAIL [{checks}]: {label}");
        Environment.Exit(1);
    }
}

void CheckNear(float actual, float expected, float eps, string label)
{
    Check(Math.Abs(actual - expected) <= eps, $"{label} (expected {expected}, got {actual})");
}

// 1. SSMP native tool deduplication
foreach (var handled in new[]
{
    "Straight Pin", "Tri Pin", "Harpoon", "Tack", "Flea Brew",
    "Brolly Spike", "Fractured Mask", "Lava Charm", "Magnetite Dice",
    "Bell Bind", "Dazzle Bind", "Dazzle Bind Upgraded", "straight pin"
})
{
    Check(ToolEffectRules.IsHandledBySsmp(handled), $"SSMP handled: {handled}");
}

foreach (var missing in new[]
{
    "Sting Shard", "Curve Claws", "Curve Claws Upgraded", "Shakra Ring",
    "Pimpilo", "Dustpilo", "Conch Drill", "Cogwork Saw", "Cogwork Flier",
    "WebShot Weaver", "WebShot Architect", "WebShot Forge", "Screw Attack",
    "Rosary Cannon", "Lightning Rod", "Flintstone", "Silk Snare",
    "Lifeblood Syringe", "Extractor"
})
{
    Check(!ToolEffectRules.IsHandledBySsmp(missing), $"Not SSMP handled: {missing}");
    Check(ToolEffectRules.IsValidToolName(missing), $"Valid tool name: {missing}");
    var spec = ToolEffectRules.ResolveSpec(missing);
    Check(spec.LifetimeSec > 0.1f && spec.LifetimeSec <= ToolEffectRules.MaxLifetimeSec, $"Spec lifetime bounded: {missing}");
    Check(spec.VisualScale > 0.2f && spec.VisualScale <= 2.0f, $"Spec scale valid: {missing}");
}

Check(!ToolEffectRules.IsHandledBySsmp(null), "Null not SSMP handled");
Check(!ToolEffectRules.IsValidToolName(""), "Empty tool invalid");
Check(!ToolEffectRules.IsValidToolName("bad\nname"), "Control char invalid");
Check(!ToolEffectRules.IsValidToolName(new string('A', 65)), "Too long name invalid");
Check(ToolEffectRules.IsValidToolName(new string('A', 64)), "Max length name valid");

// 2. Archetype classification & fallback
Check(ToolEffectRules.ResolveSpec("Curve Claws").Archetype == ToolVisualArchetype.BoomerangArc, "Curve Claws -> BoomerangArc");
Check(ToolEffectRules.ResolveSpec("Pimpilo").Archetype == ToolVisualArchetype.BallisticArc, "Pimpilo -> BallisticArc");
Check(ToolEffectRules.ResolveSpec("Pimpilo").ShowEndBurst, "Pimpilo shows end burst");
Check(ToolEffectRules.ResolveSpec("Flintstone").Archetype == ToolVisualArchetype.SelfBuffAura, "Flintstone -> SelfBuffAura");
Check(ToolEffectRules.ResolveSpec("Silk Snare").Archetype == ToolVisualArchetype.HoverDeployable, "Silk Snare -> HoverDeployable");
Check(ToolEffectRules.ResolveSpec("Shakra Ring").Archetype == ToolVisualArchetype.RollingDisc, "Shakra Ring -> RollingDisc");
Check(ToolEffectRules.ResolveSpec("WebShot Weaver").Archetype == ToolVisualArchetype.LinearDart, "WebShot Weaver -> LinearDart");
Check(ToolEffectRules.ResolveSpec("FutureModTool", 0f).Archetype == ToolVisualArchetype.LinearDart, "Fallback linear");
Check(ToolEffectRules.ResolveSpec("FutureModTool", 10f).Archetype == ToolVisualArchetype.BallisticArc, "Fallback arc");

// 3. Teammate opacity presets, parsing, clamping & effective alpha
Check(ToolEffectRules.OpacityPresets.Length == 5, "5 HC opacity presets");
CheckNear(ToolEffectRules.ClampOpacity(float.NaN), 1f, 0.0001f, "NaN clamps to 1");
CheckNear(ToolEffectRules.ClampOpacity(-0.5f), 0f, 0.0001f, "Negative clamps to 0");
CheckNear(ToolEffectRules.ClampOpacity(2.0f), 1f, 0.0001f, ">1 clamps to 1");
Check(ToolEffectRules.OpacityToPresetIndex(1.0f) == 0, "100% -> preset 0");
Check(ToolEffectRules.OpacityToPresetIndex(0.74f) == 1, "74% -> preset 1 (75%)");
Check(ToolEffectRules.OpacityToPresetIndex(0.50f) == 2, "50% -> preset 2");
Check(ToolEffectRules.OpacityToPresetIndex(0.25f) == 3, "25% -> preset 3");
Check(ToolEffectRules.OpacityToPresetIndex(0.0f) == 4, "0% -> preset 4");

Check(ToolEffectRules.TryParseOpacityInput("50", out var p50) && Math.Abs(p50 - 0.5f) < 0.001f, "Parse 50");
Check(ToolEffectRules.TryParseOpacityInput("75%", out var p75) && Math.Abs(p75 - 0.75f) < 0.001f, "Parse 75%");
Check(ToolEffectRules.TryParseOpacityInput("0.25", out var p25) && Math.Abs(p25 - 0.25f) < 0.001f, "Parse 0.25");
Check(ToolEffectRules.TryParseOpacityInput("0", out var p0) && Math.Abs(p0) < 0.001f, "Parse 0");
Check(ToolEffectRules.TryParseOpacityInput("off", out var pOff) && Math.Abs(pOff - 1f) < 0.001f, "Parse off -> 1");
Check(ToolEffectRules.TryParseOpacityInput("hide", out var pHide) && Math.Abs(pHide) < 0.001f, "Parse hide -> 0");
Check(!ToolEffectRules.TryParseOpacityInput("150", out _), "Reject >100");
Check(!ToolEffectRules.TryParseOpacityInput("-10", out _), "Reject negative");
Check(!ToolEffectRules.TryParseOpacityInput("abc", out _), "Reject invalid text");

CheckNear(ToolEffectRules.ComputeEffectiveAlpha(1.0f, 1.0f, 0.5f), 0.5f, 0.001f, "Effective alpha 50%");
CheckNear(ToolEffectRules.ComputeEffectiveAlpha(0.8f, 0.5f, 0.25f), 0.1f, 0.001f, "Effective alpha product");
CheckNear(ToolEffectRules.ComputeEffectiveAlpha(1.0f, 1.0f, 0.0f), 0.0f, 0.001f, "Effective alpha 0%");

// 4. Spawn distance & 0%-opacity fast-skip culling
Check(ToolEffectRules.ShouldSpawnRemoteVisual(true, 0.5f, 5f, 5f), "Spawn within range at 50%");
Check(!ToolEffectRules.ShouldSpawnRemoteVisual(false, 1.0f, 0f, 0f), "Disabled suppresses spawn");
Check(!ToolEffectRules.ShouldSpawnRemoteVisual(true, 0.0f, 0f, 0f), "0% opacity suppresses spawn");
Check(!ToolEffectRules.ShouldSpawnRemoteVisual(true, 1.0f, 33f, 0f), "Beyond 32u suppresses spawn");
Check(!ToolEffectRules.ShouldSpawnRemoteVisual(true, 1.0f, float.NaN, 0f), "NaN coords suppressed");

// 5. Kinematics evaluation & wall clamping
var dartSpec = ToolEffectRules.ResolveSpec("WebShot Weaver");
var sWall = ToolEffectRules.EvaluateKinematics(dartSpec, 10f, 5f, 1f, 36f, 0f, 0.30f, wallDistance: 4.0f);
CheckNear(sWall.X, 14.0f, 0.05f, "LinearDart clamped to wallDistance");

var boomSpec = ToolEffectRules.ResolveSpec("Curve Claws");
var boomMid = ToolEffectRules.EvaluateKinematics(boomSpec, 0f, 0f, 1f, 0f, 0f, boomSpec.LifetimeSec * 0.5f, 0f);
var boomEnd = ToolEffectRules.EvaluateKinematics(boomSpec, 0f, 0f, 1f, 0f, 0f, boomSpec.LifetimeSec, 0f);
CheckNear(boomMid.X, boomSpec.ReachOrDrift, 0.1f, "Boomerang reaches apex at mid-life");
CheckNear(boomEnd.X, 0f, 0.1f, "Boomerang returns near origin at end");
Check(boomEnd.FadeAlpha <= 0.05f, "Boomerang fades out at end");

var bombSpec = ToolEffectRules.ResolveSpec("Pimpilo");
var bombMid = ToolEffectRules.EvaluateKinematics(bombSpec, 0f, 0f, -1f, -14f, 13f, 0.25f, 0f);
var bombBurst = ToolEffectRules.EvaluateKinematics(bombSpec, 0f, 0f, -1f, -14f, 13f, bombSpec.LifetimeSec * 0.90f, 0f);
Check(bombMid.X < -2.0f && bombMid.Y > 1.0f, "BallisticArc moves left and rises initially");
Check(bombBurst.BurstProgress > 0.3f, "BallisticArc enters burst near end");

// 6. Sliding rate limiter (anti-flood / anti-lag)
var limiter = new SlidingRateLimiter(maxPerWindow: 3, windowSec: 1.0, minIntervalSec: 0.10);
Check(limiter.TryAcquire(1.00), "Rate #1 ok");
Check(!limiter.TryAcquire(1.05), "Min interval rejects #2 at +0.05s");
Check(limiter.TryAcquire(1.12), "Rate #2 ok at +0.12s");
Check(limiter.TryAcquire(1.25), "Rate #3 ok at +0.25s");
Check(!limiter.TryAcquire(1.40), "Window cap rejects #4 inside 1s");
Check(limiter.TryAcquire(2.05), "Window advances and accepts at 2.05s");

Console.WriteLine($"VisualRules passed {checks} checks.");
