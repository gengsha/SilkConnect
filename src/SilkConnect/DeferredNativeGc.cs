using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Scripting;
using Decision = SilkConnect.NativeGcSchedule.Decision;

namespace SilkConnect;

internal sealed class DeferredNativeGc : IDisposable
{
    private static readonly Guid ReviewedGame = new("d09c5986-2b06-4ab7-ac78-73cb41c05fbd");
    private const double MiB = 1024 * 1024;
    private static DeferredNativeGc? active;
    private readonly Harmony harmony = new("org.silkconnect.native-gc");
    private readonly MonoBehaviour runner;
    private readonly Action<string> log;
    private readonly int mainThread = Environment.CurrentManagedThreadId;
    private readonly NativeGcSchedule schedule;
    private readonly AccessTools.FieldRef<SceneLoad, GameManager.SceneLoadInfo> loadInfo;
    private int sampleMiB;
    private double sampleDeadline;
    private bool deferredThisUpdate;
    private Decision released;
    private int beforeCollections;
    private bool inputBeforeRelease;
    private double beforeMiB;
    private double waited;
    private long started;
    private PerformanceTrace.Scope trace;
    private SceneLoad? transition;
    private Coroutine? fadeObserver;
    private bool blackWasRendered;
    private bool loadCompleted;
    private static readonly WaitForEndOfFrame EndOfFrame = new();

    internal static DeferredNativeGc? Install(MonoBehaviour runner, Action<string> log,
        double extraHeapMiB, double fallbackAfterSeconds, bool adaptive)
    {
        bool incremental = GarbageCollector.isIncremental;
        Guid gameMvid = typeof(GCManager).Module.ModuleVersionId;
        log($"[native-gc] runtime incremental={incremental} gameMvid={gameMvid}");
        if (incremental || gameMvid != ReviewedGame || Application.version != "1.1.33339") return null;
        if (!NativeGcSchedule.ValidLimits(extraHeapMiB, fallbackAfterSeconds))
        {
            log($"[native-gc] invalid fallback limits headroomMiB={extraHeapMiB} fallbackAfterSeconds={fallbackAfterSeconds}; native behavior retained");
            return null;
        }
        try { return new DeferredNativeGc(runner, log, extraHeapMiB, fallbackAfterSeconds, adaptive); }
        catch (Exception error)
        {
            log($"[native-gc] native behavior retained: {error.GetBaseException().Message}");
            return null;
        }
    }

    private DeferredNativeGc(MonoBehaviour runner, Action<string> log, double extraHeapMiB, double fallbackAfterSeconds,
        bool adaptive)
    {
        this.runner = runner;
        this.log = log;
        adaptive = adaptive && Application.platform == RuntimePlatform.WindowsPlayer &&
                   extraHeapMiB >= NativeGcSchedule.MaxExtraMiB;
        schedule = new NativeGcSchedule(extraHeapMiB, fallbackAfterSeconds,
            adaptive ? NativeGcMemory.ReadAvailableMiB : null);
        loadInfo = AccessTools.FieldRefAccess<SceneLoad, GameManager.SceneLoadInfo>("SceneLoadInfo");
        try
        {
            harmony.Patch(AccessTools.Method(typeof(GCManager), "Update"),
                postfix: new HarmonyMethod(typeof(DeferredNativeGc), nameof(AfterUpdate)),
                transpiler: new HarmonyMethod(typeof(DeferredNativeGc), nameof(GuardAutoBranch)));
            GameManager.SceneTransitionBegan += BeginTransition;
            Application.lowMemory += LowMemory;
            active = this;
            log($"[native-gc] installed headroomMiB={schedule.ExtraMiB:F0} fallbackAfterSeconds={schedule.WaitSeconds:F0} configured={extraHeapMiB:F0}/{fallbackAfterSeconds:F0} adaptive={adaptive}");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static IEnumerable<CodeInstruction> GuardAutoBranch(IEnumerable<CodeInstruction> source)
    {
        var il = new List<CodeInstruction>(source);
        var force = AccessTools.Method(typeof(GCManager), "ForceCollect");
        var threshold = AccessTools.PropertyGetter(typeof(GCManager), nameof(GCManager.HeapUsageThreshold));
        var paused = AccessTools.Field(typeof(GCManager), "pauseGCAttempts");
        int call = il.FindIndex(instruction => instruction.Calls(force));
        if (call < 9 || call + 12 >= il.Count || il.FindLastIndex(instruction => instruction.Calls(force)) != call ||
            il[call - 9].opcode != OpCodes.Ldloc_0 || !il[call - 8].Calls(threshold) ||
            il[call - 6].opcode != OpCodes.Ldarg_0 || il[call - 5].opcode != OpCodes.Ldfld ||
            !Equals(il[call - 5].operand, paused) ||
            (il[call - 4].opcode != OpCodes.Brfalse_S && il[call - 4].opcode != OpCodes.Brfalse) ||
            il[call - 3].opcode != OpCodes.Ret || il[call - 2].opcode != OpCodes.Ldc_I4_1 ||
            il[call - 1].opcode != OpCodes.Ldc_I4_0 ||
            !il[call + 1].Calls(AccessTools.Method(typeof(GCManager), "HandleGCStutter")) ||
            il[call + 2].opcode != OpCodes.Ldloc_0 || !il[call + 3].Calls(threshold) ||
            il[call + 6].opcode != OpCodes.Ldc_I4_1 || il[call + 7].opcode != OpCodes.Stfld ||
            !Equals(il[call + 7].operand, paused) || il[call + 10].opcode != OpCodes.Ldc_I4_0 ||
            il[call + 11].opcode != OpCodes.Stfld || !Equals(il[call + 11].operand, paused) ||
            il[call + 12].opcode != OpCodes.Ret)
            throw new InvalidOperationException("Unexpected GCManager.Update automatic branch");

        // Extend only the bool on the stack before the native pause branch. The
        // original cooldown, ForceCollect, stutter handling and both flag writes stay intact.
        il.InsertRange(call - 4, new[] {
            new CodeInstruction(OpCodes.Ldloc_0),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(DeferredNativeGc), nameof(ShouldPause)))
        });
        return il;
    }

    private static bool ShouldPause(bool nativePaused, double usedMiB)
    {
        if (nativePaused || active is not { } self || Environment.CurrentManagedThreadId != self.mainThread)
            return nativePaused;
        if (GarbageCollector.GCMode != GarbageCollector.Mode.Disabled || GarbageCollector.isIncremental) return false;
        return self.Request(usedMiB);
    }

    internal static void BeginBlueAngelSample(int budgetMiB, double deadline)
    {
        if (!TestRuntime.IsRoomTest || !TestRuntime.IsDebugWarp || active is not { } self ||
            Environment.CurrentManagedThreadId != self.mainThread || self.sampleMiB != 0 ||
            UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "Bay_Cave_10" ||
            budgetMiB is not (512 or 2048) || self.schedule.ExtraMiB != 512 || self.schedule.WaitSeconds != 60 ||
            GCManager.HeapUsageThreshold < 1024 || GarbageCollector.GCMode != GarbageCollector.Mode.Disabled ||
            GarbageCollector.isIncremental || !(deadline > 0 && deadline <= Time.realtimeSinceStartupAsDouble + 120))
            throw new InvalidOperationException("Blue Angel GC sample requires the isolated room, active scheduler and standard 512 MiB / 60 s limits.");
        self.log($"[native-gc] sample start frame={Time.frameCount} budgetMiB={budgetMiB} waitSeconds=60 pending={self.schedule.Pending} thresholdMiB={GCManager.HeapUsageThreshold:F2}");
        self.sampleDeadline = deadline;
        self.sampleMiB = budgetMiB;
    }

    internal static void EndBlueAngelSample()
    {
        if (active is not { } self || self.sampleMiB == 0) return;
        int previous = self.sampleMiB;
        self.sampleMiB = 0;
        self.log($"[native-gc] sample end frame={Time.frameCount} budgetMiB={previous}");
    }

    private void LowMemory() => schedule.LowMemory(GC.CollectionCount(0));

    private bool Request(double usedMiB)
    {
        var gm = GameManager.UnsafeInstance;
        bool transitioning = gm != null && gm.IsInSceneTransition;
        bool inGame = gm != null && (gm.GameState == GlobalEnums.GameState.PLAYING || transitioning);
        bool safe = loadCompleted && blackWasRendered && InOpaqueLockedTransition();
        int collections = GC.CollectionCount(0);
        double now = Time.realtimeSinceStartupAsDouble;
        bool continuing = schedule.Continuing(collections);
        int previousBurst = schedule.BurstMiB;
        var decision = schedule.Evaluate(usedMiB, GCManager.HeapUsageThreshold, now, collections, inGame, safe,
            now < sampleDeadline ? sampleMiB : 0, transitioning);
        if (continuing && previousBurst != schedule.BurstMiB)
            log($"[native-gc] budget frame={Time.frameCount} availableMiB={schedule.AvailableMiB} burstMiB={schedule.BurstMiB} limitMiB={schedule.LimitMiB:F0}");
        if (decision == Decision.Native) return false;
        if (decision == Decision.Defer)
        {
            deferredThisUpdate = true;
            if (!continuing)
            {
                PerformanceTrace.MarkGc(10, (long)(usedMiB * MiB));
                log($"[native-gc] deferred frame={Time.frameCount} usedMiB={usedMiB:F2} thresholdMiB={GCManager.HeapUsageThreshold:F2} limitMiB={schedule.LimitMiB:F2}");
            }
            return true;
        }

        var hero = HeroController.UnsafeInstance;
        inputBeforeRelease = hero != null && hero.CanInput();
        released = decision;
        beforeCollections = collections;
        beforeMiB = usedMiB;
        waited = continuing ? now - schedule.RequestedAt : 0;
        PerformanceTrace.MarkGc((byte)decision, (long)(usedMiB * MiB));
        trace = PerformanceTrace.BeginGc();
        started = Stopwatch.GetTimestamp();
        return false;
    }

    private static void AfterUpdate()
    {
        if (active is { } self && Environment.CurrentManagedThreadId == self.mainThread) self.FinishUpdate();
    }

    private void FinishUpdate()
    {
        if (deferredThisUpdate)
        {
            deferredThisUpdate = false;
            return;
        }
        // No automatic request this Update (e.g. normal scene GC, cooldown,
        // pause or heap below threshold). Never replay a stale request in the postfix.
        if (schedule.Cancel())
        {
            PerformanceTrace.MarkGc(11, Profiler.GetMonoUsedSizeLong());
            log($"[native-gc] cancelled frame={Time.frameCount} collections={GC.CollectionCount(0)}");
        }
        if (released == Decision.Native) return;
        var reason = released;
        released = Decision.Native;
        trace.End(always: true);
        double elapsed = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        int delta = GC.CollectionCount(0) - beforeCollections;
        double after = Profiler.GetMonoUsedSizeLong() / MiB;
        log($"[native-gc] released reason={reason} frame={Time.frameCount} input={inputBeforeRelease} collections={delta} waitSeconds={waited:F3} elapsedMs={elapsed:F3} usedMiB={beforeMiB:F2} afterMiB={after:F2} thresholdMiB={GCManager.HeapUsageThreshold:F2} availableMiB={schedule.AvailableMiB} burstMiB={schedule.BurstMiB}");
    }

    private void BeginTransition(SceneLoad load)
    {
        EndBlueAngelSample();
        EndTransition();
        var info = loadInfo(load);
        if (info == null || info.PreventCameraFadeOut || !info.WaitForSceneTransitionCameraFade) return;
        transition = load;
        load.Complete += AfterNativeLoad;
        load.Finish += EndTransition;
        fadeObserver = runner.StartCoroutine(ObserveDrawnFade(load));
    }

    // SceneLoad first runs its own optional Collect/TryClearMemory. Complete
    // precedes a yield, leaving Update a chance to see the native cooldown.
    private void AfterNativeLoad() => loadCompleted = true;

    private IEnumerator ObserveDrawnFade(SceneLoad load)
    {
        while (ReferenceEquals(transition, load) && !load.IsFinished)
        {
            yield return EndOfFrame;
            bool opaque = InOpaqueLockedTransition();
            if (opaque && !blackWasRendered) PerformanceTrace.MarkGc(12, Profiler.GetMonoUsedSizeLong());
            blackWasRendered = opaque;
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

    private void EndTransition()
    {
        if (transition != null)
        {
            transition.Complete -= AfterNativeLoad;
            transition.Finish -= EndTransition;
        }
        if (fadeObserver != null) runner.StopCoroutine(fadeObserver);
        transition = null;
        fadeObserver = null;
        blackWasRendered = false;
        loadCompleted = false;
    }

    public void Dispose()
    {
        active = null;
        Application.lowMemory -= LowMemory;
        GameManager.SceneTransitionBegan -= BeginTransition;
        EndTransition();
        harmony.UnpatchSelf();
    }
}
