#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Scripting;

namespace SilkConnect;

// Samples fixed-size rows in LateUpdate. No native callback patches or per-row objects.
internal sealed class DebugFrameCounters : IDisposable
{
    internal const int Capacity = 16384;
    private readonly (int Frame, long Ticks, float Delta, long Allocated, int Gen0, int Gen1, int Gen2)[] samples =
        new (int, long, float, long, int, int, int)[Capacity];
    private readonly (long Used, long Heap, double ThresholdMiB, GarbageCollector.Mode Mode, bool? Transition, bool Operable)[] gcSamples =
        new (long, long, double, GarbageCollector.Mode, bool?, bool)[Capacity];
    private readonly bool incrementalAtStart = GarbageCollector.isIncremental;
    private readonly Counter[] counters =
    {
        new("CPU Main Thread Frame Time"), new("CPU Render Thread Frame Time"),
        new("Main Thread"), new("PlayerLoop"), new("WaitForTargetFPS"),
        new("Gfx.WaitForPresentOnGfxThread"), new("GC.Collect"), new("GC.Alloc"),
        new("GC Allocated In Frame"), new("GC Used Memory"),
    };
    private readonly bool tracksAllocation;
    private int count;

    internal DebugFrameCounters()
    {
        // Embedded Mono may expose the API but always return zero. Verify a real
        // increase across the recorder setup allocations before sampling each frame.
        long before = TryReadAllocationCounter();
        var handles = new List<ProfilerRecorderHandle>();
        ProfilerRecorderHandle.GetAvailable(handles);
        tracksAllocation = before >= 0 && TryReadAllocationCounter() > before;
        try
        {
            foreach (var counter in counters) counter.Open(handles);
        }
        catch { Dispose(); throw; }
    }

    private static long TryReadAllocationCounter()
    {
        try { return ReadAllocatedBytes(); }
        catch (MissingMethodException) { return -1; }
        catch (NotSupportedException) { return -1; }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static long ReadAllocatedBytes() => GC.GetAllocatedBytesForCurrentThread();

    internal void Capture(int frame)
    {
        samples[count] = (frame, Stopwatch.GetTimestamp(), Time.unscaledDeltaTime,
            tracksAllocation ? ReadAllocatedBytes() : -1, GC.CollectionCount(0),
            GC.MaxGeneration >= 1 ? GC.CollectionCount(1) : -1,
            GC.MaxGeneration >= 2 ? GC.CollectionCount(2) : -1);
        var manager = GameManager.instance;
        var hero = HeroController.instance;
        bool? transition = manager != null ? manager.IsInSceneTransition : (bool?)null;
        bool operable = manager != null && manager.GameState == GlobalEnums.GameState.PLAYING &&
            transition == false && !manager.isPaused && hero != null && !hero.cState.dead &&
            !hero.controlReqlinquished && hero.CanInput();
        // Same units and heap source as GCManager.Update. These readings belong to this
        // LateUpdate, while ProfilerRecorder.LastValue describes the completed frame.
        gcSamples[count] = (Profiler.GetMonoUsedSizeLong(), Profiler.GetMonoHeapSizeLong(),
            GCManager.HeapUsageThreshold, GarbageCollector.GCMode, transition, operable);
        foreach (var counter in counters) counter.Capture(count);
        count++;
    }

    internal JObject Report()
    {
        var columns = new JArray("unityFrame", "lateUpdateTicks", "unityUnscaledDeltaSeconds", "mainThreadAllocatedBytesCumulative",
            "gcGen0Cumulative", "gcGen1Cumulative", "gcGen2Cumulative", "localOperable");
        var metadata = new JArray();
        foreach (var counter in counters)
        {
            if (counter.Values != null) columns.Add(counter.Name);
            metadata.Add(new JObject { ["name"] = counter.Name, ["status"] = counter.Status, ["unit"] = counter.Unit });
        }
        columns.Add("monoUsedBytes");
        columns.Add("monoHeapBytes");
        columns.Add("gcThresholdMiB");
        columns.Add("gcMode");
        columns.Add("sceneTransition");
        var rows = new JArray();
        for (int i = 0; i < count; i++)
        {
            var sample = samples[i];
            var gc = gcSamples[i];
            var row = new JArray(sample.Frame, sample.Ticks, sample.Delta, sample.Allocated, sample.Gen0, sample.Gen1, sample.Gen2, gc.Operable);
            foreach (var counter in counters)
                if (counter.Values is { } values) row.Add(values[i] < 0 ? JValue.CreateNull() : new JValue(values[i]));
            row.Add(gc.Used > 0 ? new JValue(gc.Used) : JValue.CreateNull());
            row.Add(gc.Heap > 0 ? new JValue(gc.Heap) : JValue.CreateNull());
            row.Add(gc.ThresholdMiB > 0 ? new JValue(gc.ThresholdMiB) : JValue.CreateNull());
            row.Add(gc.Mode.ToString());
            row.Add(gc.Transition.HasValue ? new JValue(gc.Transition.Value) : JValue.CreateNull());
            rows.Add(row);
        }
        return new JObject { ["stopwatchFrequency"] = Stopwatch.Frequency, ["gcMaxGeneration"] = GC.MaxGeneration,
            ["hasMainThreadAllocationCounter"] = tracksAllocation, ["gcIncrementalAtStart"] = incrementalAtStart,
            ["engineFrameOffset"] = -1,
            ["engineSampleScope"] = "ProfilerRecorder.LastValue read in LateUpdate, labeled for the previous completed Unity frame",
            ["columns"] = columns, ["engine"] = metadata, ["rows"] = rows };
    }

    public void Dispose()
    {
        foreach (var counter in counters) counter.Dispose();
    }

    private sealed class Counter : IDisposable
    {
        internal string Name { get; }
        internal string? Unit { get; private set; }
        internal string Status { get; private set; } = "unavailable";
        internal long[]? Values { get; private set; }
        private ProfilerRecorder recorder;

        internal Counter(string name) => Name = name;

        internal void Open(List<ProfilerRecorderHandle> handles)
        {
            foreach (var handle in handles)
            {
                var description = ProfilerRecorderHandle.GetDescription(handle);
                if (description.Name != Name) continue;
                recorder = new ProfilerRecorder(handle, 1, ProfilerRecorderOptions.Default);
                if (!recorder.Valid) { recorder.Dispose(); continue; }
                recorder.Start();
                Unit = description.UnitType.ToString();
                Status = "recording";
                Values = new long[Capacity];
                return;
            }
        }

        internal void Capture(int row)
        {
            if (Values is { } values) values[row] = recorder.Count == 0 ? -1 : recorder.LastValue;
        }

        public void Dispose() => recorder.Dispose();
    }
}
#endif
