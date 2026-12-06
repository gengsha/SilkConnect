using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Scripting;

namespace SilkConnect;

internal sealed class DeferredNativeGc : IDisposable
{
    private static readonly Guid ReviewedGame = new("d16b7df8-836a-4f56-9471-1c32983a4eee");
    private const double MiB = 1024 * 1024;
    private const double MinimumHeadroomMiB = 128;
    private const double MaximumHeadroomMiB = 2048;
    private const double MinimumFallbackAfterSeconds = 30;
    private const double MaximumFallbackAfterSeconds = 600;
    private static DeferredNativeGc? active;
    private readonly Harmony harmony = new("org.silkconnect.native-gc");
    private readonly MonoBehaviour runner;
    private readonly Action<string> log;
    private readonly int mainThread = Environment.CurrentManagedThreadId;
    private readonly Action<bool, bool> collect;
    private readonly Action handleStutter;
    private readonly double extraHeapMiB;
    private readonly double fallbackAfterSeconds;
    private readonly AccessTools.FieldRef<GCManager, bool> paused;
    private readonly AccessTools.FieldRef<SceneLoad, GameManager.SceneLoadInfo> loadInfo;
    private GCManager? pending;
    private double requestedAt;
    private int requestedFrame;
    private SceneLoad? transition;
    private Coroutine? fadeObserver;
    private bool blackWasRendered;
    private static readonly WaitForEndOfFrame EndOfFrame = new();

    internal static DeferredNativeGc? Install(MonoBehaviour runner, Action<string> log,
        double extraHeapMiB, double fallbackAfterSeconds)
    {
        bool incremental = GarbageCollector.isIncremental;
        Guid gameMvid = typeof(GCManager).Module.ModuleVersionId;
        log($"[native-gc] runtime incremental={incremental} gameMvid={gameMvid}");
        if (incremental || gameMvid != ReviewedGame) return null;
        if (double.IsNaN(extraHeapMiB) || double.IsInfinity(extraHeapMiB) ||
            extraHeapMiB < MinimumHeadroomMiB || extraHeapMiB > MaximumHeadroomMiB ||
            double.IsNaN(fallbackAfterSeconds) || double.IsInfinity(fallbackAfterSeconds) ||
            fallbackAfterSeconds < MinimumFallbackAfterSeconds || fallbackAfterSeconds > MaximumFallbackAfterSeconds)
        {
            log($"[native-gc] invalid fallback limits headroomMiB={extraHeapMiB} fallbackAfterSeconds={fallbackAfterSeconds}; native behavior retained");
            return null;
        }
        try { return new DeferredNativeGc(runner, log, extraHeapMiB, fallbackAfterSeconds); }
        catch (Exception error)
        {
            log($"[native-gc] native behavior retained: {error.GetBaseException().Message}");
            return null;
        }
    }

    private DeferredNativeGc(MonoBehaviour runner, Action<string> log, double extraHeapMiB, double fallbackAfterSeconds)
    {
        this.runner = runner;
        this.log = log;
        this.extraHeapMiB = extraHeapMiB;
        this.fallbackAfterSeconds = fallbackAfterSeconds;
        collect = AccessTools.MethodDelegate<Action<bool, bool>>(AccessTools.Method(typeof(GCManager), "ForceCollect"));
        handleStutter = AccessTools.MethodDelegate<Action>(AccessTools.Method(typeof(GCManager), "HandleGCStutter"));
        paused = AccessTools.FieldRefAccess<GCManager, bool>("pauseGCAttempts");
        loadInfo = AccessTools.FieldRefAccess<SceneLoad, GameManager.SceneLoadInfo>("SceneLoadInfo");
        var method = AccessTools.Method(typeof(GCManager), "Update");
        harmony.Patch(method, postfix: new HarmonyMethod(typeof(DeferredNativeGc), nameof(AfterUpdate)),
            transpiler: new HarmonyMethod(typeof(DeferredNativeGc), nameof(GuardAutoBranch)));
        active = this;
        GameManager.SceneTransitionBegan += BeginTransition;
        log($"[native-gc] installed headroomMiB={this.extraHeapMiB:F0} fallbackAfterSeconds={this.fallbackAfterSeconds:F0}; safety fallback retains native state semantics");
    }

    private static IEnumerable<CodeInstruction> GuardAutoBranch(IEnumerable<CodeInstruction> source, ILGenerator generator)
    {
        var il = new List<CodeInstruction>(source);
        var force = AccessTools.Method(typeof(GCManager), "ForceCollect");
        int call = il.FindIndex(instruction => instruction.Calls(force));
        if (call < 2 || il.FindLastIndex(instruction => instruction.Calls(force)) != call ||
            il[call - 2].opcode != OpCodes.Ldc_I4_1 || il[call - 1].opcode != OpCodes.Ldc_I4_0 ||
            !il[call + 1].Calls(AccessTools.Method(typeof(GCManager), "HandleGCStutter")) || il[^1].opcode != OpCodes.Ret)
            throw new InvalidOperationException("Unexpected GCManager.Update automatic branch");
        // Returning here bypasses all three native side effects until a collection runs.
        var branch = new CodeInstruction(OpCodes.Ldarg_0);
        // BepInEx Harmony exposes Mono's Label in mscorlib while this project
        // builds against netstandard. Move the boxed labels without compiling against that signature.
        var labels = AccessTools.Field(typeof(CodeInstruction), "labels");
        var originalLabels = (IList)labels.GetValue(il[call - 2]);
        var branchLabels = (IList)labels.GetValue(branch);
        foreach (var label in originalLabels) branchLabels.Add(label);
        originalLabels.Clear();
        var continueNative = generator.DefineLabel();
        originalLabels.Add(continueNative);
        il.InsertRange(call - 2, new[] {
            branch, new CodeInstruction(OpCodes.Ldloc_0),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(DeferredNativeGc), nameof(Defer))),
            new CodeInstruction(OpCodes.Brfalse_S, continueNative), new CodeInstruction(OpCodes.Ret)
        });
        return il;
    }

    private static bool Defer(GCManager manager, double heap) => active?.Request(manager, heap) == true;

    private bool Request(GCManager manager, double heap)
    {
        if (Environment.CurrentManagedThreadId != mainThread) return false;
        var gm = GameManager.UnsafeInstance;
        if (gm == null || (gm.GameState != GlobalEnums.GameState.PLAYING && !gm.IsInSceneTransition)) return false;
        if (pending == null)
        {
            pending = manager;
            requestedAt = Time.realtimeSinceStartupAsDouble;
            requestedFrame = Time.frameCount;
            PerformanceTrace.MarkGc(10, (long)(heap * MiB));
            log($"[native-gc] deferred frame={Time.frameCount} usedMiB={heap:F2} thresholdMiB={GCManager.HeapUsageThreshold:F2}");
        }
        return true;
    }

    private static void AfterUpdate() => active?.CheckPending();

    private void CheckPending()
    {
        if (pending == null || GarbageCollector.GCMode == GarbageCollector.Mode.Enabled || Time.frameCount == requestedFrame) return;
        double used = Profiler.GetMonoUsedSizeLong() / MiB;
        if (used <= GCManager.HeapUsageThreshold)
        {
            PerformanceTrace.MarkGc(11, (long)(used * MiB));
            log($"[native-gc] cancelled frame={Time.frameCount} usedMiB={used:F2}");
            pending = null;
            return;
        }
        var gm = GameManager.UnsafeInstance;
        bool opaqueLocked = blackWasRendered && InOpaqueLockedTransition();
        if (opaqueLocked)
        {
            Run("scene-fade", used);
            return;
        }

        // Request and safety checks are separated by at least one frame. The
        // opaque transition path wins; the calibrated safety ceiling prevents
        // unbounded growth if no transition arrives.
        if (gm == null || (gm.GameState != GlobalEnums.GameState.PLAYING && !gm.IsInSceneTransition))
            Run("left-gameplay", used);
        else if (used >= GCManager.HeapUsageThreshold + extraHeapMiB)
            Run("heap-limit", used);
        else if (Time.realtimeSinceStartupAsDouble - requestedAt >= fallbackAfterSeconds)
            Run("wait-limit", used);
    }

    private void BeginTransition(SceneLoad load)
    {
        EndTransition();
        var info = loadInfo(load);
        if (info.PreventCameraFadeOut || !info.WaitForSceneTransitionCameraFade) return;
        transition = load;
        load.StartCalled += AfterNativeLoad;
        fadeObserver = runner.StartCoroutine(ObserveDrawnFade(load));
    }

    private IEnumerator ObserveDrawnFade(SceneLoad load)
    {
        while (ReferenceEquals(transition, load) && !load.IsFinished)
        {
            yield return EndOfFrame;
            blackWasRendered = InOpaqueLockedTransition();
            if (blackWasRendered)
            {
                PerformanceTrace.MarkGc(12, Profiler.GetMonoUsedSizeLong());
                break;
            }
        }
        fadeObserver = null;
    }

    private static bool InOpaqueLockedTransition()
    {
        var gm = GameManager.UnsafeInstance;
        var hero = HeroController.UnsafeInstance;
        if (gm == null || !gm.IsInSceneTransition || hero == null || hero.CanInput() ||
            gm.screenFader_fsm == null) return false;
        var sprite = gm.screenFader_fsm.FsmVariables.FindFsmGameObject("Screen Fader")?.Value;
        if (sprite == null || !sprite.activeInHierarchy || !sprite.TryGetComponent<SpriteRenderer>(out var renderer) ||
            !renderer.enabled || !renderer.isVisible) return false;
        var color = renderer.color;
        return color.a >= .999f && color.r <= .001f && color.g <= .001f && color.b <= .001f;
    }

    private void AfterNativeLoad()
    {
        bool safe = blackWasRendered && InOpaqueLockedTransition();
        EndTransition();
        if (!safe || pending == null || GarbageCollector.GCMode == GarbageCollector.Mode.Enabled) return;
        double used = Profiler.GetMonoUsedSizeLong() / MiB;
        if (used <= GCManager.HeapUsageThreshold) CheckPending();
        else Run("scene-fade", used);
    }

    private void Run(string reason, double used)
    {
        var manager = pending;
        if (manager == null) return;
        if (Environment.CurrentManagedThreadId != mainThread)
        {
            log($"[native-gc] fallback-blocked reason={reason} blockedBy=non-main-thread frame={Time.frameCount}");
            return;
        }
        pending = null;
        double waited = Time.realtimeSinceStartupAsDouble - requestedAt;
        byte reasonCode = reason == "scene-fade" ? (byte)1 : reason == "heap-limit" ? (byte)2 : reason == "wait-limit" ? (byte)3 : (byte)4;
        PerformanceTrace.MarkGc((byte)(20 + reasonCode), (long)(used * MiB));
        var trace = PerformanceTrace.BeginGc();
        var before = Stopwatch.GetTimestamp();
        bool input = HeroController.UnsafeInstance is { } hero && hero.CanInput();
        try
        {
            collect(true, false);
            handleStutter();
            // The original branch compares the pre-collection sample against the
            // threshold after HandleGCStutter, which may have raised it.
            if (used > GCManager.HeapUsageThreshold) paused(manager) = true;
        }
        finally { trace.End(always: true); }
        double elapsed = (Stopwatch.GetTimestamp() - before) * 1000.0 / Stopwatch.Frequency;
        double after = Profiler.GetMonoUsedSizeLong() / MiB;
        log($"[native-gc] collected reason={reason} frame={Time.frameCount} input={input} waitSeconds={waited:F3} elapsedMs={elapsed:F3} usedMiB={used:F2} afterMiB={after:F2}");
    }

    private void EndTransition()
    {
        if (transition != null) transition.StartCalled -= AfterNativeLoad;
        if (fadeObserver != null) runner.StopCoroutine(fadeObserver);
        transition = null;
        fadeObserver = null;
        blackWasRendered = false;
    }

    public void Dispose()
    {
        GameManager.SceneTransitionBegan -= BeginTransition;
        EndTransition();
        active = null;
        harmony.UnpatchSelf();
    }
}
