#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SilkConnect.Combat;
using UnityEngine;
namespace SilkConnect;

// Opt-in bounded render-frame evidence. Numeric rows stay in memory; JSON is
// built once on stop so the recorder does not add per-frame JSON/GC pressure.
internal sealed class DebugMotionTrace
{
    private readonly struct Row
    {
        internal readonly int Frame, Id; internal readonly float Time, X, Y, Rx, Ry, AnimationTime;
        internal readonly uint Samples, Applied, Corrections, Serial; internal readonly string Clip;
        internal Row(int id, Transform target, ReplicaMotion? motion)
        {
            Frame = UnityEngine.Time.frameCount; Time = UnityEngine.Time.unscaledTime; Id = id;
            var point = motion is { WorldSpace: false } ? target.localPosition : target.position;
            var received = motion?.Latest ?? point;
            X = point.x; Y = point.y; Rx = received.x; Ry = received.y;
            Samples = motion?.Samples ?? 0; Applied = motion?.AppliedFrames ?? 0;
            var animator = target.GetComponent<tk2dSpriteAnimator>() ?? target.GetComponentInChildren<tk2dSpriteAnimator>();
            Clip = animator?.CurrentClip?.name ?? ""; AnimationTime = animator?.CurrentClip == null ? 0 : animator.ClipTimeSeconds;
            Serial = animator == null ? 0 : ReplicaPresentation.PlaybackSerial(animator);
            Corrections = target.GetComponent<ReplicaPresentation>()?.AnimationCorrections ?? 0;
        }
        internal JArray Json() => new(Frame, Time, Id, X, Y, Rx, Ry, Samples, Applied, Clip, AnimationTime, Serial, Corrections);
    }
    private readonly List<Row> rows = new();
    private readonly Dictionary<int, JObject> entities = new();
    private (Transform Target, ReplicaMotion? Motion)[] tracked = Array.Empty<(Transform, ReplicaMotion?)>();
    private float nextScan;
    private readonly float started = Time.unscaledTime;
    private readonly double deadline;
    private readonly int gcBudgetMiB;
    private bool stopped;
    private readonly string contains, path;
    private readonly bool framesOnly;
    private readonly Room.RoomEventTrace? roomEvents;
    private readonly List<double> frameTimes = new(2048);
    private readonly List<(int Frame, int Collections, CombatTiming.FramePhases Phases)> framePhases = new(2048);
    private readonly DebugFrameCounters? frameCounters;
    private readonly int initialCollections = GC.CollectionCount(0);
    private readonly CombatTiming.Window timingWindow = CombatTiming.BeginWindow();
    internal DebugMotionTrace(JObject options)
    {
        bool captureCounters = options.Value<bool>("frameCounters");
        gcBudgetMiB = options.Value<int?>("gcBudgetMiB") ?? 0;
        path = options.Value<string>("path") ?? "";
        deadline = Time.realtimeSinceStartupAsDouble + Mathf.Clamp(options.Value<float?>("seconds") ?? 6f, 1, captureCounters ? 120 : path.Length != 0 ? 30 : 10);
        contains = options.Value<string>("contains") ?? "";
        framesOnly = captureCounters || options.Value<bool>("framesOnly");
        if (captureCounters)
        {
            frameTimes.Capacity = framePhases.Capacity = DebugFrameCounters.Capacity;
            frameCounters = new DebugFrameCounters();
        }
        if (gcBudgetMiB != 0)
        {
            try
            {
                if (!captureCounters || options.Value<double?>("seconds") != 120)
                    throw new InvalidOperationException("GC comparison requires 120 seconds of frame counters.");
                DeferredNativeGc.BeginBlueAngelSample(gcBudgetMiB, deadline);
            }
            catch
            {
                timingWindow.Stop("invalid-gc-sample");
                frameCounters?.Dispose();
                throw;
            }
        }
        if (options.Value<bool>("roomEvents")) roomEvents = Room.RoomEventTrace.Start();
    }
    internal void Tick()
    {
        if (stopped) return;
        if (rows.Count >= 24000 || frameTimes.Count == DebugFrameCounters.Capacity)
        { Stop("row-limit"); return; }
        if (Time.realtimeSinceStartupAsDouble > deadline)
        { Stop("time-limit"); return; }
        if (framesOnly || roomEvents != null)
        {
            frameTimes.Add(Time.realtimeSinceStartupAsDouble);
            framePhases.Add((Time.frameCount, GC.CollectionCount(0) - initialCollections, timingWindow.TakeFramePhases()));
            frameCounters?.Capture(Time.frameCount);
            if (framesOnly) return;
        }
        if (Time.unscaledTime >= nextScan)
        {
            nextScan = Time.unscaledTime + .2f;
            if (path.Length != 0)
            {
                var target = UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects()
                    .Select(root => TransformPath.Find(root.transform, path)).FirstOrDefault(item => item != null);
                var motion = target?.GetComponent<ReplicaMotion>();
                tracked = target == null ? Array.Empty<(Transform, ReplicaMotion?)>() :
                    new[] { (target, motion is { Controlled: true } ? motion : null) };
            }
            else
            {
                var targets = UnityEngine.Object.FindObjectsByType<ReplicaMotion>(FindObjectsSortMode.None).Where(item => item.Controlled && item.gameObject.activeInHierarchy)
                    .Select(item => (Target: item.transform, Motion: (ReplicaMotion?)item)).ToList();
                if (HeroController.instance is { } hero) targets.Add((hero.transform, null));
                tracked = targets.Where(item => contains.Length == 0 || item.Target.name.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0).Take(64).ToArray();
            }
            foreach (var item in tracked)
                if (!entities.ContainsKey(item.Target.GetInstanceID())) entities[item.Target.GetInstanceID()] = new JObject
                { ["id"] = item.Target.GetInstanceID(), ["path"] = TransformPath.PathOf(item.Target), ["predictPlayer"] = item.Motion?.PredictPlayer ?? false,
                    ["worldSpace"] = item.Motion?.WorldSpace ?? true, ["replica"] = item.Motion != null,
                    ["bodyInterpolation"] = item.Target.GetComponent<Rigidbody2D>()?.interpolation.ToString() };
        }
        foreach (var item in tracked) if (item.Target != null && item.Target.gameObject.activeInHierarchy) rows.Add(new Row(item.Target.GetInstanceID(), item.Target, item.Motion));
    }
    internal void Stop(string reason = "saved")
    {
        if (stopped) return;
        stopped = true;
        roomEvents?.Stop();
        if (gcBudgetMiB != 0) DeferredNativeGc.EndBlueAngelSample();
        timingWindow.Stop(reason);
        frameCounters?.Dispose();
    }

    internal JObject Save(string directory)
    {
        Stop();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "motion-" + Guid.NewGuid().ToString("N") + ".json");
        var report = new JObject { ["columns"] = new JArray("frame", "time", "entity", "x", "y", "receivedX", "receivedY", "samples", "applied", "clip", "clipTime", "serial", "corrections"),
            ["seconds"] = Time.unscaledTime - started, ["entities"] = new JArray(entities.Values), ["rows"] = new JArray(rows.Select(row => row.Json())), ["timing"] = CombatTiming.Inventory(), ["windowTiming"] = timingWindow.Inventory() };
        if (framesOnly || roomEvents != null)
        {
            static double Ms(long ticks) => Math.Round(ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 3);
            report["frameTimes"] = new JArray(frameTimes);
            report["framePhaseColumns"] = new JArray("unityFrame", "gcGen0Cumulative", "authoritySampleMs", "encodeMs",
                "receiveApplyMs", "worldQueuedApplyMs", "sendMs", "appliedWorldPoses", "worldPoseMaxQueueWaitMs",
                "roomDrainMs", "roomQueueDepth", "roomQueueApplied", "roomQueueDeferred", "roomQueueMaxWaitMs");
            report["framePhases"] = new JArray(framePhases.Select(row => new JArray(row.Frame, row.Collections,
                Ms(row.Phases.Sampling), Ms(row.Phases.Encoding), Ms(row.Phases.Receive), Ms(row.Phases.ApplyQueued),
                Ms(row.Phases.Send), row.Phases.PoseQueueCount, Ms(row.Phases.PoseQueueMaxWait),
                Ms(row.Phases.RoomReceiveDrain), row.Phases.RoomReceiveDepth, row.Phases.RoomReceiveApplied,
                row.Phases.RoomReceiveDeferred, Ms(row.Phases.RoomReceiveMaxWait))));
            report["collections"] = GC.CollectionCount(0) - initialCollections;
            report["targetFrameRate"] = Application.targetFrameRate;
            if (frameCounters != null) report["frameCounters"] = frameCounters.Report();
        }
        if (roomEvents != null) report["roomEventTrace"] = roomEvents.Export();
        var receipt = new JObject { ["path"] = path, ["rows"] = rows.Count, ["entities"] = entities.Count };
        if (gcBudgetMiB != 0)
        {
            report["gcBudgetMiB"] = receipt["gcBudgetMiB"] = gcBudgetMiB;
            receipt["sampleSeconds"] = frameTimes.Count < 2 ? 0 : frameTimes[^1] - frameTimes[0];
            receipt["endedBy"] = report["windowTiming"]?["window"]?["endedBy"];
        }
        File.WriteAllText(path, report.ToString(Formatting.None));
        return receipt;
    }
}
#endif
