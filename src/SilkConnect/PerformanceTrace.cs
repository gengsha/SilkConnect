using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using UnityEngine;

namespace SilkConnect;

internal static class PerformanceTrace
{
    private const int Capacity = 65536;
    private const byte FrameKind = 1;
    private const byte GcKind = 2;
    private const byte CombatKind = 3;
    private const byte ProgressKind = 4;
    private const byte BeginStage = 1;
    private const byte EndStage = 2;
    private const byte MarkStage = 3;
    private static readonly long[] SpanCounts = new long[48];
    private static readonly long[] SpanTicks = new long[48];
    private static readonly long[] SpanMaximumTicks = new long[48];
    private static Entry[]? entries;
    private static long[]? committed;
    private static long nextEventId;
    private static long nextSpanId;
    private static long writes;
    private static long thresholdTicks = Math.Max(1, Stopwatch.Frequency / 10000); // 100 us
    private static int enabled;

    private struct Entry
    {
        internal long EventId;
        internal long SpanId;
        internal long Timestamp;
        internal long Value;
        internal int Frame;
        internal int Thread;
        internal byte Kind;
        internal byte Stage;
    }

    internal readonly struct Scope : IDisposable
    {
        private readonly long spanId;
        private readonly long started;
        private readonly int frame;
        private readonly int thread;
        private readonly byte kind;

        internal Scope(long spanId, long started, int frame, int thread, byte kind) =>
            (this.spanId, this.started, this.frame, this.thread, this.kind) = (spanId, started, frame, thread, kind);

        public void Dispose() => End(always: kind == 15);

        internal void End(long value = 0, bool always = false) =>
            PerformanceTrace.End(spanId, started, frame, thread, kind, value, always);
    }

    internal static void Configure(bool enable, double thresholdMicroseconds)
    {
        if (!enable)
        {
            Volatile.Write(ref enabled, 0);
            return;
        }

        if (double.IsNaN(thresholdMicroseconds) || double.IsInfinity(thresholdMicroseconds) ||
            thresholdMicroseconds < 1 || thresholdMicroseconds > 10000)
            thresholdMicroseconds = 100;

        entries ??= new Entry[Capacity];
        committed ??= new long[Capacity];
        thresholdTicks = Math.Max(1, (long)(Stopwatch.Frequency * thresholdMicroseconds / 1_000_000d));
        Volatile.Write(ref enabled, 1);
    }

    internal static Scope BeginFrame() => Begin(FrameKind);
    internal static Scope BeginGc() => Begin(GcKind);
    internal static Scope BeginCombat() => Begin(CombatKind);
    internal static Scope BeginProgress() => Begin(ProgressKind);
    internal static Scope BeginSync(byte kind) => Begin(kind);
    internal static void AppliedSync(byte stage, long receivedAt)
    {
        if (receivedAt != 0 && Enabled) Mark(16, stage, Stopwatch.GetTimestamp() - receivedAt);
    }
    internal static bool Enabled => Volatile.Read(ref enabled) != 0;

    private static Scope Begin(byte kind)
    {
        if (Volatile.Read(ref enabled) == 0) return default;
        return new Scope(Interlocked.Increment(ref nextSpanId), Stopwatch.GetTimestamp(), Time.frameCount,
            Environment.CurrentManagedThreadId, kind);
    }

    internal static void MarkGc(byte stage, long value = 0) => Mark(GcKind, stage, value);
    internal static void Mark(byte kind, byte stage, long value = 0)
    {
        if (Volatile.Read(ref enabled) == 0) return;
        Write(Interlocked.Increment(ref nextEventId), 0, Stopwatch.GetTimestamp(), Time.frameCount,
            Environment.CurrentManagedThreadId, kind, stage, value);
    }

    private static void End(long spanId, long started, int frame, int thread, byte kind, long value, bool always)
    {
        if (spanId == 0) return;
        long ended = Stopwatch.GetTimestamp();
        long elapsed = Math.Max(0, ended - started);
        Interlocked.Increment(ref SpanCounts[kind]);
        Interlocked.Add(ref SpanTicks[kind], elapsed);
        UpdateMaximum(ref SpanMaximumTicks[kind], elapsed);
        if (!always && elapsed < Volatile.Read(ref thresholdTicks)) return;

        Write(Interlocked.Increment(ref nextEventId), spanId, started, frame, thread, kind, BeginStage, 0);
        Write(Interlocked.Increment(ref nextEventId), spanId, ended, Time.frameCount,
            Environment.CurrentManagedThreadId, kind, EndStage, value == 0 ? elapsed : value);
    }

    private static void UpdateMaximum(ref long target, long value)
    {
        long prior;
        while (value > (prior = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, prior) != prior) { }
    }

    private static void Write(long eventId, long spanId, long timestamp, int frame, int thread, byte kind, byte stage, long value)
    {
        var buffer = entries;
        var commits = committed;
        if (buffer == null || commits == null) return;
        int index = (int)((eventId - 1) % Capacity);
        buffer[index] = new Entry
        {
            EventId = eventId,
            SpanId = spanId,
            Timestamp = timestamp,
            Value = value,
            Frame = frame,
            Thread = thread,
            Kind = kind,
            Stage = stage
        };
        Volatile.Write(ref commits[index], eventId);
        Interlocked.Increment(ref writes);
    }

    internal static bool Export(string path, out string failure)
    {
        failure = "";
        var buffer = entries;
        var commits = committed;
        if (buffer == null || commits == null || Volatile.Read(ref writes) == 0) return true;
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            long newest = Volatile.Read(ref nextEventId);
            long first = Math.Max(1, newest - Capacity + 1);
            using var writer = new StreamWriter(path, false, new System.Text.UTF8Encoding(false));
            writer.WriteLine($"#silkconnect-perf-v1,frequency={Stopwatch.Frequency},capacity={Capacity},firstEventId={first},lastEventId={newest},overwritten={Math.Max(0, Volatile.Read(ref writes) - Capacity)}");
            writer.WriteLine("#kinds,1=frame,2=gc,3=combat-owner-lookup,4=progress-sample,5=receive-drain,6=receive-event,7=combat-tick,8=map-purchase,9=presence-tick,10=map-tick,11=teleport-tick,12=hud,13=progress-reconcile,14=receive-metrics,15=room-lateupdate,16=native-apply-latency,17=progress-save-latency,18=presentation-compress,19=presentation-expand,20=player-animation-decode,21=player-animation-apply,22=player-motion-tick,23=encounter-tick,24=world-tick,25=world-bind-scan,26=world-observations,27=world-scopes,28=world-scope-sync,29=world-apply-queued,30=world-deferred-hits,31=world-authority-sample,32=player-state-capture,33=player-cadence-compare,34=player-state-send,35=world-snapshot-item,36=world-promotion,37=world-checkpoint-capture,38=world-visual-capture,39=world-promotion-actor,40=progress-bind-sources,41=progress-scan-claims,42=progress-warm-claims; kind 15 stage 10 flags: bit0=PLAYING,bit1=scene-transition,bit2=paused,bit3=hero-alive,bit4=control-relinquished,bit5=can-input; native apply stages 10=world-snapshot,11=world-visual,12=world-pose,13=encounter-pose; progress save stage 10=ProgressId followed by 11=receipt-to-confirmed-save-ticks; receive metrics stage 10=reliable-depth,11=state-depth,12=coalesced-total,13=skipped-total,14=max-latest-apply-latency-ticks,15=max-first-state-latency-ticks,16=applied,17=deferred; stages 1=begin,2=end,3=mark; GC mark codes are stage values: 10=deferred,11=cancelled,12=opaque-fade-rendered,21=scene-fade-collect,22=heap-limit-collect,23=wait-limit-collect,24=left-gameplay-collect; timestamp is Stopwatch ticks; value is bytes for GC heap marks, elapsed ticks on span end except kind 6 value=(RoomMessage<<32)|CombatKind (zero low bits for noncombat)");
            writer.WriteLine("summary,kind,count,totalMs,maxMs");
            for (int kind = 1; kind <= 42; kind++)
                writer.WriteLine(string.Join(",", "summary", kind.ToString(CultureInfo.InvariantCulture),
                    Volatile.Read(ref SpanCounts[kind]).ToString(CultureInfo.InvariantCulture),
                    (Volatile.Read(ref SpanTicks[kind]) * 1000d / Stopwatch.Frequency).ToString("F3", CultureInfo.InvariantCulture),
                    (Volatile.Read(ref SpanMaximumTicks[kind]) * 1000d / Stopwatch.Frequency).ToString("F3", CultureInfo.InvariantCulture)));
            writer.WriteLine("record,eventId,spanId,timestampTicks,frame,thread,kind,stage,value");
            for (long id = first; id <= newest; id++)
            {
                int index = (int)((id - 1) % Capacity);
                if (Volatile.Read(ref commits[index]) != id) continue;
                var entry = buffer[index];
                if (entry.EventId != id) continue;
                writer.WriteLine(string.Join(",", "event", entry.EventId.ToString(CultureInfo.InvariantCulture),
                    entry.SpanId.ToString(CultureInfo.InvariantCulture), entry.Timestamp.ToString(CultureInfo.InvariantCulture),
                    entry.Frame.ToString(CultureInfo.InvariantCulture), entry.Thread.ToString(CultureInfo.InvariantCulture),
                    entry.Kind.ToString(CultureInfo.InvariantCulture), entry.Stage.ToString(CultureInfo.InvariantCulture),
                    entry.Value.ToString(CultureInfo.InvariantCulture)));
            }
        }
        catch (Exception error)
        {
            failure = error.GetBaseException().Message;
            return false;
        }
        return true;
    }
}
