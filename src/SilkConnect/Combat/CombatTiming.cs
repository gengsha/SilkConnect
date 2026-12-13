#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
namespace SilkConnect.Combat;

// Isolated harness diagnostics. Normal play takes no clocks or allocations.
internal static class CombatTiming
{
    private sealed class Measurement { internal long Count, Total, Maximum; }
    private sealed class Backlog { internal int Peak; internal double OldestMs; }
    private sealed class Traffic { internal long Packets, Bytes, NativeBytes, PresentationBytes, MaxBytes; }
    private sealed class Counters
    {
        internal readonly Dictionary<string, Measurement> Measurements = new();
        internal readonly Dictionary<string, Traffic> Traffic = new();
        private readonly Dictionary<string, Backlog> backlogs = new();
        // Packet serialization also runs on the networking thread. Take the
        // same lock when the harness reads a report on the main thread.
        private readonly object trafficLock = new();
        // A 0.1 ms histogram keeps diagnostics bounded across long visits.
        private readonly int[] frameHistogram = new int[2001];
        private int measuredFrames, overBudgetFrames, lastFrame = -1, peakFrame = -1;
        private long frameTicks, peakTicks, totalTicks;
        internal void RecordFrame(int frame, long elapsed)
        {
            if (frame != lastFrame)
            {
                if (lastFrame >= 0) frameHistogram[FrameBucket(frameTicks)]++;
                lastFrame = frame;
                frameTicks = 0;
                measuredFrames++;
            }
            bool wasOverBudget = frameTicks >= Stopwatch.Frequency / 100d;
            frameTicks += elapsed;
            totalTicks += elapsed;
            if (!wasOverBudget && frameTicks >= Stopwatch.Frequency / 100d) overBudgetFrames++;
            if (frameTicks > peakTicks) { peakTicks = frameTicks; peakFrame = frame; }
        }
        private int FrameBucket(long ticks) => (int)Math.Min(frameHistogram.Length - 1,
            Math.Ceiling(ticks * 10000d / Stopwatch.Frequency));
        private JObject FrameInventory()
        {
            int rank = (int)Math.Ceiling(measuredFrames * .99);
            int latest = FrameBucket(frameTicks);
            int bucket = 0;
            for (; bucket < frameHistogram.Length - 1; bucket++)
            {
                rank -= frameHistogram[bucket] + (lastFrame >= 0 && latest == bucket ? 1 : 0);
                if (rank <= 0) break;
            }
            return new JObject
            {
                ["measuredFrames"] = measuredFrames, ["atLeast10Ms"] = overBudgetFrames,
                ["meanMs"] = Math.Round(totalTicks * 1000d / Stopwatch.Frequency / Math.Max(1, measuredFrames), 3),
                ["p99BucketMs"] = bucket / 10d, ["p99BucketSaturated"] = bucket == frameHistogram.Length - 1,
                ["maxMs"] = Math.Round(peakTicks * 1000d / Stopwatch.Frequency, 3), ["peakUnityFrame"] = peakFrame
            };
        }
        internal void Packet(string kind, int bytes, int native, int presentation)
        {
            lock (trafficLock)
            {
                if (!Traffic.TryGetValue(kind, out var row)) Traffic.Add(kind, row = new Traffic());
                row.Packets++; row.Bytes += bytes; row.NativeBytes += native;
                row.PresentationBytes += presentation; row.MaxBytes = Math.Max(row.MaxBytes, bytes);
            }
        }
        internal void Record(string name, long elapsed)
        {
            if (!Measurements.TryGetValue(name, out var row)) Measurements.Add(name, row = new Measurement());
            row.Count++; row.Total += elapsed; row.Maximum = Math.Max(row.Maximum, elapsed);
        }
        internal void ObserveBacklog(string name, int count, double ageMs)
        {
            if (!backlogs.TryGetValue(name, out var row)) backlogs.Add(name, row = new Backlog());
            row.Peak = Math.Max(row.Peak, count);
            row.OldestMs = Math.Max(row.OldestMs, ageMs);
        }
        internal JObject Inventory()
        {
            var result = new JObject();
            foreach (var entry in Measurements)
                result[entry.Key] = new JObject { ["calls"] = entry.Value.Count,
                    ["meanMs"] = Math.Round(entry.Value.Total * 1000.0 / Stopwatch.Frequency / Math.Max(1, entry.Value.Count), 3),
                    ["maxMs"] = Math.Round(entry.Value.Maximum * 1000.0 / Stopwatch.Frequency, 3) };
            var network = new JObject();
            lock (trafficLock)
                foreach (var entry in Traffic)
                    network[entry.Key] = new JObject { ["packets"] = entry.Value.Packets, ["bytes"] = entry.Value.Bytes,
                        ["nativeBytes"] = entry.Value.NativeBytes, ["presentationBytes"] = entry.Value.PresentationBytes, ["maxBytes"] = entry.Value.MaxBytes };
            result["network"] = network;
            result["syncFrames"] = FrameInventory();
            if (backlogs.Count != 0)
            {
                var queues = new JObject();
                foreach (var entry in backlogs)
                    queues[entry.Key] = new JObject { ["peak"] = entry.Value.Peak,
                        ["oldestMs"] = Math.Round(entry.Value.OldestMs, 3) };
                result["cosmeticQueues"] = queues;
            }
            return result;
        }
    }
    private static Counters counters = new();
    private static int visit;
    private static long started;
    internal static Action<string, long, long>? TracePhase { get; set; }
    private static volatile Window? activeWindow;
    // Only the first sample of each tracked actor goes through the full writer
    // even when its lower bound is already conclusive. Keep no native objects.
    internal sealed class CheckpointProbe
    {
        internal long Attempts, EarlyOverflow, MinBytes = long.MaxValue, MaxBytes;
        private JObject? first;
        internal void MeasureFirst(string name, JArray data)
        {
            using var text = new PresentationCodec.JsonBuffer();
            long Measure(JToken? token)
            {
                if (token == null) return 0;
                long start = text.Length;
                using (var writer = text.OpenWriter()) token.WriteTo(writer);
                return text.Length - start;
            }
            long actions = 0, variables = 0, keys = 0;
            foreach (var node in data)
            {
                actions += Measure(node["actions"]);
                variables += Measure(node["variables"]);
                if (node["actions"] is JArray records)
                    foreach (var record in records)
                        if (record["fields"] is JObject fields)
                            foreach (var field in fields.Properties()) keys += field.Name.Length;
            }
            first = new JObject
            {
                ["name"] = name.Length <= 100 ? name : name.Substring(0, 100), ["minimumBytes"] = MinBytes,
                ["actionChars"] = actions, ["actionFieldNameChars"] = keys, ["variableChars"] = variables,
                ["componentChars"] = Measure(data[0]!["components"]), ["callbackChars"] = Measure(data[0]!["physicsCallbacks"])
            };
        }
        internal JObject Report(ulong id) => new()
        {
            ["id"] = id.ToString("X16"), ["attempts"] = Attempts, ["earlyOverflow"] = EarlyOverflow,
            ["minActionLowerBound"] = MinBytes, ["maxActionLowerBound"] = MaxBytes, ["first"] = first
        };
    }
    internal sealed class Window
    {
        private readonly Counters counters = new();
        private readonly long started = Stopwatch.GetTimestamp();
        private readonly int visit = CombatTiming.visit;
        private readonly int mainThread = Environment.CurrentManagedThreadId;
        private FramePhases phases;
        // Exact workload counts, independent of Mono's allocation counter. Only the
        // main-thread capture/parse paths contribute to these window-local totals.
        private struct JsonWrites
        {
            internal long Count, Reused, Chars, Peak, Overflow;
            internal void Record(long chars, bool reused, bool overflow)
            {
                Count++;
                if (reused) Reused++;
                if (overflow) Overflow++;
                Chars += chars;
                Peak = Math.Max(Peak, chars);
            }
            internal JObject Report() => new()
            {
                ["writes"] = Count, ["reusedBuffers"] = Reused, ["utf16Chars"] = Chars,
                ["peakChars"] = Peak, ["overBudget"] = Overflow
            };
        }
        private readonly Dictionary<ulong, CheckpointProbe> checkpoints = new();
        private long checkpointAttempts, earlyOverflow;
        internal CheckpointProbe? ObserveCheckpoint(ulong id, long minimum)
        {
            if (ended != 0 || Environment.CurrentManagedThreadId != mainThread) return null;
            checkpointAttempts++;
            if (!checkpoints.TryGetValue(id, out var probe) && checkpoints.Count < 8)
                checkpoints.Add(id, probe = new CheckpointProbe());
            if (probe != null)
            {
                probe.Attempts++;
                probe.MinBytes = Math.Min(probe.MinBytes, minimum);
                probe.MaxBytes = Math.Max(probe.MaxBytes, minimum);
                if (probe.Attempts == 1) return probe;
            }
            if (minimum > PresentationCodec.MaximumBytes)
            {
                earlyOverflow++;
                if (probe != null) probe.EarlyOverflow++;
            }
            return null;
        }
        private JsonWrites visualWrites, checkpointWrites;
        private long decodedChars, decodedNodes;
        internal void RecordJsonWrite(bool checkpoint, long chars, bool reused, bool overflow)
        {
            if (ended != 0 || Environment.CurrentManagedThreadId != mainThread) return;
            if (checkpoint) checkpointWrites.Record(chars, reused, overflow);
            else visualWrites.Record(chars, reused, overflow);
        }
        internal void RecordVisualRead(int chars, int nodes)
        {
            if (ended != 0 || Environment.CurrentManagedThreadId != mainThread) return;
            decodedChars += chars;
            decodedNodes += nodes;
        }
        private long ended;
        private string reason = "running";
        internal void Stop(string reason = "saved")
        {
            if (ended != 0) return;
            ended = Stopwatch.GetTimestamp(); this.reason = reason;
            if (ReferenceEquals(activeWindow, this)) activeWindow = null;
        }
        internal JObject Inventory()
        {
            var result = counters.Inventory();
            var actors = new JArray();
            foreach (var entry in checkpoints) actors.Add(entry.Value.Report(entry.Key));
            var world = checkpointWrites.Report();
            world["attempts"] = checkpointAttempts;
            world["earlyOverflow"] = earlyOverflow;
            world["actors"] = actors;
            result["jsonWork"] = new JObject
            {
                ["presentation"] = visualWrites.Report(), ["worldCheckpoint"] = world,
                ["parsedPresentationChars"] = decodedChars, ["parsedPresentationNodes"] = decodedNodes
            };
            result["window"] = new JObject { ["scope"] = "motion-trace", ["visit"] = visit,
                ["seconds"] = Math.Round(((ended == 0 ? Stopwatch.GetTimestamp() : ended) - started) / (double)Stopwatch.Frequency, 6),
                ["endedBy"] = reason, ["trafficBasis"] = "serialized bytes including server forwarding; excludes UDP framing" };
            return result;
        }
        internal void Packet(string kind, int bytes, int native, int presentation) { if (ended == 0) counters.Packet(kind, bytes, native, presentation); }
        internal void Record(string name, long elapsed)
        {
            if (ended != 0) return;
            counters.Record(name, elapsed);
            if (Environment.CurrentManagedThreadId == mainThread) phases.Record(name, elapsed);
        }
        internal FramePhases TakeFramePhases()
        {
            var result = phases;
            phases = default;
            return result;
        }
        internal void RecordPoseWait(long elapsed)
        {
            phases.PoseQueueCount++;
            phases.PoseQueueMaxWait = Math.Max(phases.PoseQueueMaxWait, elapsed);
            counters.Record("WorldCombat.PoseQueueWait", elapsed);
        }
        internal void RecordRoomQueue(int depth, int applied, int deferred, long wait)
        {
            if (ended != 0) return;
            phases.RoomReceiveDepth = Math.Max(phases.RoomReceiveDepth, depth);
            phases.RoomReceiveApplied += applied;
            phases.RoomReceiveDeferred = deferred;
            phases.RoomReceiveMaxWait = Math.Max(phases.RoomReceiveMaxWait, wait);
        }
        internal void RecordFrame(int frame, long elapsed) { if (ended == 0) counters.RecordFrame(frame, elapsed); }
        internal void ObserveBacklog(string name, int count, double ageMs)
        {
            if (ended == 0) counters.ObserveBacklog(name, count, ageMs);
        }
    }
    internal struct FramePhases
    {
        internal long Sampling, Encoding, Receive, ApplyQueued, Send, PoseQueueMaxWait;
        internal int PoseQueueCount;
        internal long RoomReceiveDrain, RoomReceiveMaxWait;
        internal int RoomReceiveDepth, RoomReceiveApplied, RoomReceiveDeferred;
        internal void Record(string name, long elapsed)
        {
            switch (name)
            {
                case "WorldCombat.AuthoritySample": Sampling += elapsed; break;
                case "PresentationCodec.Encode": Encoding += elapsed; break;
                case "RoomClient.ReceiveCombat": Receive += elapsed; break;
                case "RoomClient.DrainIncoming": RoomReceiveDrain += elapsed; break;
                case "WorldCombat.ApplyQueued": ApplyQueued += elapsed; break;
                case "RoomClient.SendCombat": Send += elapsed; break;
            }
        }
    }
    internal static void ObservePoseWait(long enqueued)
    {
        if (enqueued != 0 && activeWindow is { } window)
            window.RecordPoseWait(Stopwatch.GetTimestamp() - enqueued);
    }
    internal static void ObserveRoomQueue(int depth, int applied, int deferred, long wait) =>
        activeWindow?.RecordRoomQueue(depth, applied, deferred, wait);
    internal static bool IsWindowOpen => activeWindow != null;
    internal static CheckpointProbe? ObserveCheckpoint(ulong id, long minimum) => activeWindow?.ObserveCheckpoint(id, minimum);
    internal static void RecordJsonWrite(bool checkpoint, long chars, bool reused, bool overflow) =>
        activeWindow?.RecordJsonWrite(checkpoint, chars, reused, overflow);
    internal static void RecordVisualRead(int chars, int nodes) => activeWindow?.RecordVisualRead(chars, nodes);
    internal static void RecordCosmeticItem(string name, long elapsed) => activeWindow?.Record(name, elapsed);
    internal static void ObserveBacklog(string name, int count, long oldest)
    {
        double ageMs = oldest == 0 ? 0 : (Stopwatch.GetTimestamp() - oldest) * 1000.0 / Stopwatch.Frequency;
        activeWindow?.ObserveBacklog(name, count, ageMs);
    }
    internal static Window BeginWindow()
    {
        activeWindow?.Stop("replaced");
        return activeWindow = new Window();
    }
    internal static void Packet(string kind, int bytes, int native, int presentation)
    {
        if (!TestRuntime.IsRoomTest) return;
        counters.Packet(kind, bytes, native, presentation); activeWindow?.Packet(kind, bytes, native, presentation);
    }
    internal static void BeginVisit(int next)
    {
        if (!TestRuntime.IsRoomTest || visit == next) return;
        activeWindow?.Stop("scene-change");
        visit = next; counters = new Counters(); started = Stopwatch.GetTimestamp();
    }
    [ThreadStatic] private static int frameScopeDepth;
    internal readonly struct Scope : IDisposable
    {
        private readonly string? name;
        private readonly long started;
        private readonly int visit;
        private readonly Window? window;
        private readonly bool frameRoot;
        private readonly int frame;
        internal Scope(string name, bool windowOnly = false, int syncFrame = -1)
        {
            this.name = (windowOnly ? activeWindow != null : TestRuntime.IsRoomTest) ? name : null;
            frameRoot = this.name != null && syncFrame >= 0;
            if (frameRoot) frameScopeDepth++;
            frame = syncFrame;
            started = this.name == null ? 0 : Stopwatch.GetTimestamp(); visit = CombatTiming.visit; window = activeWindow;
        }
        public void Dispose()
        {
            if (name == null) return;
            long elapsed = Stopwatch.GetTimestamp() - started;
            TracePhase?.Invoke(name, started, elapsed);
            if (visit == CombatTiming.visit) counters.Record(name, elapsed);
            window?.Record(name, elapsed);
            if (frameRoot && --frameScopeDepth == 0)
            {
                if (visit == CombatTiming.visit) counters.RecordFrame(frame, elapsed);
                window?.RecordFrame(frame, elapsed);
            }
        }
    }
    internal static Scope Measure(string name) => new(name);
    internal static Scope MeasureSyncFrame(string name, int frame) => new(name, syncFrame: frame);
    internal static Scope MeasureWindow(string name) => new(name, windowOnly: true);
    internal static JObject Inventory()
    {
        var result = counters.Inventory();
        result["window"] = new JObject { ["scope"] = "scene-visit", ["visit"] = visit,
            ["seconds"] = started == 0 ? 0 : Math.Round((Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency, 6),
            ["trafficBasis"] = "serialized bytes including server forwarding; excludes UDP framing" };
        return result;
    }
}
#endif
