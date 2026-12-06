#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;

namespace SilkConnect;

// Samples fixed-size rows in LateUpdate. No native callback patches or per-row objects.
internal sealed class DebugFrameCounters : IDisposable
{
    internal const int Capacity = 16384;
    private readonly (int Frame, long Ticks, float Delta, long Allocated, int Gen0, int Gen1, int Gen2)[] samples =
        new (int, long, float, long, int, int, int)[Capacity];
    private readonly bool[] operable = new bool[Capacity];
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
        // Some embedded Mono builds omit this API. Keep the remaining counters usable.
        try { tracksAllocation = ReadAllocatedBytes() >= 0; }
        catch (MissingMethodException) { }
        catch (NotSupportedException) { }

        var handles = new List<ProfilerRecorderHandle>();
        ProfilerRecorderHandle.GetAvailable(handles);
        try
        {
            foreach (var counter in counters) counter.Open(handles);
        }
        catch { Dispose(); throw; }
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
        operable[count] = manager != null && manager.GameState == GlobalEnums.GameState.PLAYING &&
            !manager.IsInSceneTransition && !manager.isPaused && hero != null && !hero.cState.dead &&
            !hero.controlReqlinquished && hero.CanInput();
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
        var rows = new JArray();
        for (int i = 0; i < count; i++)
        {
            var sample = samples[i];
            var row = new JArray(sample.Frame, sample.Ticks, sample.Delta, sample.Allocated, sample.Gen0, sample.Gen1, sample.Gen2, operable[i]);
            foreach (var counter in counters)
                if (counter.Values is { } values) row.Add(values[i] < 0 ? JValue.CreateNull() : new JValue(values[i]));
            rows.Add(row);
        }
        return new JObject { ["stopwatchFrequency"] = Stopwatch.Frequency, ["gcMaxGeneration"] = GC.MaxGeneration,
            ["hasMainThreadAllocationCounter"] = tracksAllocation, ["engineFrameOffset"] = -1,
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
