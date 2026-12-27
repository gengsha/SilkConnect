using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using InControl;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

// Drives the isolated client's hero action set at InControl's native input tick.
internal sealed class DebugInputRoute : IDisposable
{
    [Flags]
    private enum Keys
    {
        None = 0,
        Left = 1,
        Right = 2,
        Up = 4,
        Down = 8,
        Jump = 16,
        Dash = 32,
        SuperDash = 64,
        Evade = 128,
        Attack = 256,
        Cast = 512,
        QuickCast = 1024,
        Needolin = 2048,
        MenuSubmit = 4096,
        MenuCancel = 8192,
        OpenInventoryTools = 16384,
        QuickMap = 32768
    }

    private readonly struct StepSpec
    {
        internal readonly int Milliseconds;
        internal readonly Keys Held;
        internal readonly float? StopXGte;
        internal readonly float? StopXLte;
        internal StepSpec(int ms, Keys held, float? stopXGte, float? stopXLte) =>
            (Milliseconds, Held, StopXGte, StopXLte) = (ms, held, stopXGte, stopXLte);
    }

    private static readonly Dictionary<string, Keys> KeyNames = new(StringComparer.Ordinal)
    {
        ["Left"] = Keys.Left, ["Right"] = Keys.Right, ["Up"] = Keys.Up, ["Down"] = Keys.Down,
        ["Jump"] = Keys.Jump, ["Dash"] = Keys.Dash, ["SuperDash"] = Keys.SuperDash, ["Evade"] = Keys.Evade,
        ["Attack"] = Keys.Attack, ["Cast"] = Keys.Cast, ["QuickCast"] = Keys.QuickCast, ["Needolin"] = Keys.Needolin,
        ["MenuSubmit"] = Keys.MenuSubmit, ["MenuCancel"] = Keys.MenuCancel,
        ["OpenInventoryTools"] = Keys.OpenInventoryTools, ["QuickMap"] = Keys.QuickMap
    };

    private static DebugInputRoute? active;
    private static readonly System.Reflection.FieldInfo? OwnerEnabledField =
        AccessTools.Field(typeof(OneAxisInputControl), "ownerEnabled");
    private readonly Harmony harmony = new("org.silkconnect.debug-input-route");
    private readonly bool priorSuspendInBackground;
    private readonly GameManager manager;
    private readonly HeroController hero;
    private readonly HeroActions actions;
    private readonly Dictionary<PlayerAction, Keys> input;
    private readonly StepSpec[] steps;
    private readonly Action<OneAxisInputControl, float, ulong> setValue;
    private readonly JArray trace = new();
#if WITH_SSMP
    private readonly JArray gameplayTrace = new();
    private string? lastGameplaySignature;
    private readonly Room.SkinActionProbe? skinProbe;
    private readonly Room.QuickMapProbe? mapProbe;
#endif
    private readonly JArray sprintTrace = new();
    private readonly JArray doubleJumpFxTrace = new();
    private readonly GameObject? doubleJumpFxPrefab;
    private string? lastSprint, lastSprintClip;
    private readonly DebugTraversalContact? traversal;
    private readonly int sourceHandle = SceneManager.GetActiveScene().handle;
    internal readonly string RequestId;
    internal readonly string SourceScene;
    internal readonly int SourceVisit;
    private readonly float startReal = Time.realtimeSinceStartup;
    private int index = -1;
    private int ticks;
    private int applyCalls;
    private ulong lastInputUpdateTick;
    private bool hasInputUpdateTick;
    private float maxMoveVecAbs;
    private float maxMoveInputAbs;
    private int stepTicks;
    private float stepStarted;
    // Inventory panes may pause gameplay while still polling InControl.
    private readonly bool unscaled;
    private float Clock => unscaled ? Time.unscaledTime : Time.time;
    private Keys held;
    private bool released;
    private bool transition;

    internal DebugInputRoute(GameManager manager, HeroController hero, JArray plan, string requestId, string sourceScene, int sourceVisit,
        bool traceDoubleJumpFx = false, JObject? traversal = null, string? skinShots = null, bool uiRoute = false,
        string? mapShots = null)
    {
        unscaled = uiRoute;
        RequestId = requestId;
        SourceScene = sourceScene;
        SourceVisit = sourceVisit;
        if (active != null) throw new InvalidOperationException("An input route is already active.");
        this.manager = manager;
        this.hero = hero;
        steps = Parse(plan);
        if (!uiRoute && steps.Any(step => (step.Held & (Keys.OpenInventoryTools | Keys.MenuCancel | Keys.QuickMap)) != 0))
            throw new ArgumentException("Inventory and map input require a RoomTest UI route.");
#if WITH_SSMP
        if (skinShots != null) skinProbe = new Room.SkinActionProbe(skinShots);
#endif
        if (traceDoubleJumpFx)
        {
            doubleJumpFxPrefab = AccessTools.Field(typeof(HeroController), "doubleJumpEffectPrefab")?.GetValue(hero) as GameObject;
            if (doubleJumpFxPrefab == null) throw new InvalidOperationException("The hero's double-jump effect prefab was not found.");
        }
        actions = InputHandler.Instance.inputActions;
        input = new Dictionary<PlayerAction, Keys>
        {
            [actions.Left] = Keys.Left, [actions.Right] = Keys.Right,
            [actions.Up] = Keys.Up, [actions.Down] = Keys.Down,
            [actions.Jump] = Keys.Jump, [actions.Dash] = Keys.Dash,
            [actions.SuperDash] = Keys.SuperDash, [actions.Evade] = Keys.Evade,
            [actions.Attack] = Keys.Attack, [actions.Cast] = Keys.Cast,
            [actions.QuickCast] = Keys.QuickCast, [actions.DreamNail] = Keys.Needolin
        };
        if (steps.Any(step => (step.Held & Keys.MenuSubmit) != 0)) input[actions.MenuSubmit] = Keys.MenuSubmit;
        if (steps.Any(step => (step.Held & Keys.MenuCancel) != 0)) input[actions.MenuCancel] = Keys.MenuCancel;
        if (steps.Any(step => (step.Held & Keys.OpenInventoryTools) != 0)) input[actions.OpenInventoryTools] = Keys.OpenInventoryTools;
        if (steps.Any(step => (step.Held & Keys.QuickMap) != 0)) input[actions.QuickMap] = Keys.QuickMap;
        setValue = AccessTools.MethodDelegate<Action<OneAxisInputControl, float, ulong>>(
            AccessTools.Method(typeof(OneAxisInputControl), "SetValue"));
        priorSuspendInBackground = InputManager.SuspendInBackground;
        InputManager.SuspendInBackground = false;
        trace.Add(Sample(hero, "start"));
        try
        {
            harmony.Patch(AccessTools.Method(typeof(PlayerActionSet), "Update"),
                prefix: new HarmonyMethod(typeof(DebugInputRoute), nameof(BeginTick)));
            harmony.Patch(AccessTools.Method(typeof(PlayerAction), "UpdateBindings"),
                prefix: new HarmonyMethod(typeof(DebugInputRoute), nameof(ApplyInput)));
            if (doubleJumpFxPrefab != null)
            {
                harmony.Patch(AccessTools.Method(typeof(ObjectPool), nameof(ObjectPool.Spawn),
                    new[] { typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion), typeof(bool) }),
                    postfix: new HarmonyMethod(typeof(DebugInputRoute), nameof(RecordDoubleJumpFx)));
            }
            if (traversal != null) this.traversal = new DebugTraversalContact(hero, sourceScene, traversal);
#if WITH_SSMP
            if (mapShots != null && input.ContainsKey(actions.QuickMap))
                mapProbe = new Room.QuickMapProbe(manager.gameMap, hero, mapShots);
#endif
            active = this;
            RecordGameplaySample();
        }
        catch
        {
#if WITH_SSMP
            mapProbe?.Dispose();
#endif
            InputManager.SuspendInBackground = priorSuspendInBackground;
            harmony.UnpatchSelf();
            throw;
        }
    }

    private static StepSpec[] Parse(JArray plan)
    {
        if (plan.Count is < 1 or > 32) throw new ArgumentException("Input route needs 1 to 32 steps.");
        var steps = new StepSpec[plan.Count];
        int total = 0;
        for (int i = 0; i < plan.Count; i++)
        {
            if (plan[i] is not JObject item || item["ms"]?.Type != JTokenType.Integer ||
                item.Value<long>("ms") is not (>= 40 and <= 5000) || item["keys"] is not JArray keys)
                throw new ArgumentException($"Input route step {i + 1} needs ms from 40 to 5000 and a keys array.");

            Keys held = Keys.None;
            foreach (var key in keys)
            {
                if (key.Type != JTokenType.String || key.Value<string>() is not { } name ||
                    !KeyNames.TryGetValue(name, out var mask) || (held & mask) != 0)
                    throw new ArgumentException($"Input route step {i + 1} contains an unknown or duplicate key.");
                held |= mask;
            }
            if ((held & (Keys.Left | Keys.Right)) == (Keys.Left | Keys.Right) ||
                (held & (Keys.Up | Keys.Down)) == (Keys.Up | Keys.Down))
                throw new ArgumentException($"Input route step {i + 1} contains opposite directions.");

            int duration = item.Value<int>("ms");
            total += duration;
            float? stopXGte = item["stopWhen"]?["xGte"]?.Value<float?>();
            float? stopXLte = item["stopWhen"]?["xLte"]?.Value<float?>();
            steps[i] = new StepSpec(duration, held, stopXGte, stopXLte);
        }
        if (total > 15000) throw new ArgumentException("Input route duration exceeds 15 seconds.");
        return steps;
    }

    private static void BeginTick(PlayerActionSet __instance)
    {
        if (active is { } route && ReferenceEquals(route.actions, __instance)) route.Advance();
    }

    private void Advance()
    {
        if (hero == null || hero.cState.dead || SceneManager.GetActiveScene().handle != sourceHandle || manager.IsInSceneTransition)
        {
            transition |= manager.IsInSceneTransition || SceneManager.GetActiveScene().handle != sourceHandle;
            held = Keys.None;
            released = true;
            return;
        }
        if (released || !actions.Enabled) return;

        float now = Clock;
        bool stepStopped = false;
        if (index >= 0)
        {
            var cur = steps[index];
            float x = hero.transform.position.x;
            if ((cur.StopXGte.HasValue && x >= cur.StopXGte.Value) ||
                (cur.StopXLte.HasValue && x <= cur.StopXLte.Value))
                stepStopped = true;
        }

        if (index == -1 || stepStopped || now - stepStarted >= steps[index].Milliseconds / 1000f)
        {
            if (index >= 0) trace.Add(StepSample(index, held, now));
            if (++index == steps.Length)
            {
                held = Keys.None;
                released = true;
                return;
            }
            stepStarted = now;
            stepTicks = 0;
            held = steps[index].Held;
        }
        ticks++;
        stepTicks++;
        float mv = Mathf.Abs(actions.MoveVector.X);
        if (mv > maxMoveVecAbs) maxMoveVecAbs = mv;
        float mi = Mathf.Abs(hero.move_input);
        if (mi > maxMoveInputAbs) maxMoveInputAbs = mi;
        RecordGameplaySample();
    }

    private static bool ApplyInput(PlayerAction __instance, ulong __0, float __1)
    {
        if (active is not { } route || !route.actions.Enabled || !route.input.TryGetValue(__instance, out var key)) return true;
        route.applyCalls++;
        route.lastInputUpdateTick = __0;
        route.hasInputUpdateTick = true;
        route.setValue(__instance, (route.held & key) != 0 ? 1f : 0f, __0);
        __instance.Commit();
        // PlayerAction.UpdateBindings normally updates ownerEnabled after Commit(); keep it synced so
        // OneAxisInputControl.EnabledInHierarchy stays true right after scene loads or pauses.
        OwnerEnabledField?.SetValue(__instance, route.actions.Enabled);
        return false;
    }

    // The native DoDoubleJump spawns this exact prefab on the local hero.
    private static void RecordDoubleJumpFx(GameObject __0, Transform __1, GameObject __result)
    {
        if (active is not { released: false, index: >= 0 } route || __0 != route.doubleJumpFxPrefab ||
            route.hero == null || __1 != route.hero.transform || __result == null || !__result.activeInHierarchy) return;

        var sample = Sample(route.hero, "doubleJumpFx");
        sample["index"] = route.index + 1;
        sample["ms"] = Mathf.RoundToInt((Time.realtimeSinceStartup - route.startReal) * 1000);
        sample["prefab"] = __0.name;
        sample["instance"] = __result.name;
        route.doubleJumpFxTrace.Add(sample);
    }

    internal string? Observe(HeroController? currentHero, string scene, int visit, bool ready)
    {
#if WITH_SSMP
        mapProbe?.Observe(actions.QuickMap.IsPressed);
#endif
        if (SourceScene == "Chapel_Wanderer" && scene == SourceScene && currentHero == hero && hero != null && sprintTrace.Count < 128)
        {
            string? sprint = hero.sprintFSM?.ActiveStateName;
            string? clip = hero.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name;
            if (sprintTrace.Count == 0 || sprint != lastSprint || clip != lastSprintClip)
            {
                lastSprint = sprint;
                lastSprintClip = clip;
                var sample = Sample(hero, "sprint");
                sample["ms"] = Mathf.RoundToInt((Time.realtimeSinceStartup - startReal) * 1000);
                sample["state"] = sprint;
                sample["clip"] = clip;
                sample["vx"] = hero.GetComponent<Rigidbody2D>().linearVelocity.x;
                sample["facingRight"] = hero.cState.facingRight;
                sample["canInput"] = hero.CanInput();
                sprintTrace.Add(sample);
            }
        }
        traversal?.Observe();
        bool leftSource = scene != SourceScene || visit != SourceVisit || SceneManager.GetActiveScene().handle != sourceHandle;
        transition |= leftSource || manager.IsInSceneTransition;
        if (transition && leftSource && ready) return "entered";
        if (!transition && (hero == null || hero.cState.dead || !ReferenceEquals(hero, currentHero))) return "heroUnavailable";
        if (Time.realtimeSinceStartup - startReal >= 23f) return "timeout";
        if (!transition && released && ready) return "finished";
        return null;
    }

    private JObject StepSample(int stepIndex, Keys stepKeys, float now)
    {
        var sample = Sample(hero, "step");
        sample["index"] = stepIndex + 1;
        sample["keys"] = new JArray(KeyNames.Where(entry => (stepKeys & entry.Value) != 0).Select(entry => entry.Key));
        sample["elapsedMs"] = Mathf.RoundToInt((now - stepStarted) * 1000);
        sample["inputTicks"] = stepTicks;
        return sample;
    }

    private static JObject Sample(HeroController? hero, string phase)
    {
        var sample = new JObject { ["phase"] = phase };
        if (hero == null) return sample;
        var position = hero.transform.position;
        sample["x"] = position.x;
        sample["y"] = position.y;
        sample["grounded"] = hero.cState.onGround;
        return sample;
    }

    private void RecordGameplaySample()
    {
#if WITH_SSMP
        if (skinProbe == null) return;
        skinProbe.Observe(hero);
        var animator = hero.GetComponent<tk2dSpriteAnimator>();
        string clip = animator?.CurrentClip?.name ?? "";
        bool grounded = hero.cState.onGround;
        bool attacking = hero.cState.attacking;
        bool dashing = hero.cState.dashing;
        bool canInput = hero.CanInput();
        var velocity = hero.GetComponent<Rigidbody2D>()?.linearVelocity ?? Vector2.zero;
        string signature = string.Join("|", held, clip, grounded, attacking, dashing, canInput, Math.Sign(velocity.y), Math.Sign(velocity.x));
        if (signature == lastGameplaySignature) return;
        lastGameplaySignature = signature;

        var sample = Sample(hero, "gameplay");
        sample["ms"] = Mathf.RoundToInt((Time.realtimeSinceStartup - startReal) * 1000);
        sample["keys"] = new JArray(KeyNames.Where(entry => (held & entry.Value) != 0).Select(entry => entry.Key));
        sample["clip"] = clip;
        sample["attacking"] = attacking;
        sample["dashing"] = dashing;
        sample["canInput"] = canInput;
        sample["moveInput"] = hero.move_input;
        sample["vx"] = velocity.x;
        sample["vy"] = velocity.y;
        gameplayTrace.Add(sample);
#endif
    }

    internal JObject Report(string outcome, string scene, int visit, int? slot, HeroController? currentHero)
    {
        if (!released && index >= 0) trace.Add(StepSample(index, held, Clock));
        var report = Sample(currentHero, outcome);
        report["scene"] = scene;
        report["visit"] = visit;
        report["slot"] = slot;
        report["inputTicks"] = ticks;
        report["applyCalls"] = applyCalls;
        report["maxMoveVecAbs"] = maxMoveVecAbs;
        report["maxMoveInputAbs"] = maxMoveInputAbs;
        report["heroState"] = currentHero != null ? currentHero.hero_state.ToString() : null;
        report["acceptingInput"] = currentHero != null && currentHero.acceptingInput;
        report["actionsEnabled"] = actions.Enabled;
        report["transition"] = transition;
        report["trace"] = trace;
#if WITH_SSMP
        if (mapProbe != null) report["quickMap"] = mapProbe.Report;
        if (skinProbe != null)
        {
            report["gameplayTrace"] = gameplayTrace;
            report["skinTrace"] = skinProbe.Frames;
        }
#endif
        if (traversal != null) report["traversal"] = traversal.Report();
        if (doubleJumpFxPrefab != null) report["doubleJumpFxTrace"] = doubleJumpFxTrace;
        if (sprintTrace.Count != 0)
        {
            report["sprintTrace"] = sprintTrace;
            if (currentHero != null) report["sprintFinalVx"] = currentHero.GetComponent<Rigidbody2D>().linearVelocity.x;
        }
        var gate = currentHero != null ? currentHero.sceneEntryGate : null;
        if (gate != null && gate.gameObject.scene.handle == SceneManager.GetActiveScene().handle) report["gate"] = gate.name;
        return report;
    }

    public void Dispose()
    {
        try
        {
            if (ReferenceEquals(active, this) && hasInputUpdateTick)
            {
                foreach (var action in input.Keys)
                {
                    setValue(action, 0f, lastInputUpdateTick);
                    action.Commit();
                    OwnerEnabledField?.SetValue(action, actions.Enabled);
                }
            }
        }
        finally
        {
#if WITH_SSMP
            mapProbe?.Dispose();
#endif
            traversal?.Dispose();
            if (ReferenceEquals(active, this)) active = null;
            InputManager.SuspendInBackground = priorSuspendInBackground;
            harmony.UnpatchSelf();
        }
    }
}
