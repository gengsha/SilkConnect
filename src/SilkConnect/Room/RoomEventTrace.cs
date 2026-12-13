#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
using SilkConnect.Combat;
using SilkConnect.Progress;
using UnityEngine;

namespace SilkConnect.Room;

// Opt-in isolated harness capture. Store value types and constant labels on the hot path.
internal sealed class RoomEventTrace
{
    private const int Capacity = 65536;
    private static volatile RoomEventTrace? active;
    private readonly object gate = new();
    private readonly EventRow[] rows = new EventRow[Capacity];
    // Motion samples can roll the main ring many times during one fight. Retain
    // the costliest deliveries separately, without retaining packets or payloads.
    private static readonly long SlowApplyTicks = Math.Max(1, Stopwatch.Frequency / 1000);
    private readonly EventRow[] slowApplies = new EventRow[64];
    private int slowApplyCount;
    private readonly List<FrameRow> frames = new();
    private readonly int mainThread = Environment.CurrentManagedThreadId;
    private readonly long origin = Stopwatch.GetTimestamp();
    private readonly DateTime utc = DateTime.UtcNow;
    private long count;
    private bool stopped;

    internal static bool Enabled => active != null;

    internal static RoomEventTrace Start()
    {
        active?.Stop();
        var trace = new RoomEventTrace();
        active = trace;
        CombatTiming.TracePhase = trace.RecordPhase;
        return trace;
    }

    internal void Stop()
    {
        lock (gate) stopped = true;
        if (ReferenceEquals(active, this))
        {
            CombatTiming.TracePhase = null;
            active = null;
        }
    }

    private int CurrentFrame => Environment.CurrentManagedThreadId == mainThread ? Time.frameCount : -1;

    private void RecordPhase(string stage, long started, long elapsed) => Record(new EventRow(stage, started,
        CurrentFrame, default, -1, -1, -1, -1) { Elapsed = elapsed, Outcome = "returned" });

    internal static void MarkFrame()
    {
        active?.RecordFrame(Time.frameCount);
    }

    private void RecordFrame(int frame)
    {
        lock (gate)
        {
            if (stopped || frames.Count >= Capacity) return;
            frames.Add(new FrameRow(Stopwatch.GetTimestamp(), frame, GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)));
        }
    }
    private void Record(EventRow row)
    {
        lock (gate)
        {
            if (stopped) return;
            rows[count % Capacity] = row;
            count++;
            if (row.Elapsed < SlowApplyTicks || row.Stage != "client.apply") return;
            int index = slowApplyCount++;
            if (index >= slowApplies.Length)
            {
                index = slowApplies.Length - 1;
                if (row.Elapsed <= slowApplies[index].Elapsed) return;
            }
            while (index > 0 && row.Elapsed > slowApplies[index - 1].Elapsed)
            {
                slowApplies[index] = slowApplies[index - 1];
                index--;
            }
            slowApplies[index] = row;
        }
    }

    internal static Span Measure(string stage, object? packet = null, RoomMessage? channel = null,
        int peer = -1, long queuedAt = 0, int depth = -1, int generation = -1) =>
        active is { } trace ? new Span(trace, stage, packet, channel, peer, queuedAt, depth, generation) : default;

    internal static void Mark(string stage, object? packet = null, RoomMessage? channel = null,
        int peer = -1, int depth = -1, int generation = -1, string outcome = "observed") =>
        Measure(stage, packet, channel, peer, depth: depth, generation: generation).Complete(outcome);

    internal readonly struct Span : IDisposable
    {
        private readonly RoomEventTrace? trace;
        private readonly EventRow row;

        internal Span(RoomEventTrace trace, string stage, object? packet, RoomMessage? channel,
            int peer, long queuedAt, int depth, int generation)
        {
            this.trace = trace;
            long now = Stopwatch.GetTimestamp();
            int frame = trace.CurrentFrame;
            row = new EventRow(stage, now, frame, new PacketInfo(packet, channel), peer,
                queuedAt >= trace.origin ? Math.Max(0, now - queuedAt) : -1, depth, generation);
        }

        public void Dispose() => Complete("returned");

        internal void Complete(string outcome)
        {
            if (trace == null) return;
            var completed = row;
            completed.Elapsed = Stopwatch.GetTimestamp() - row.Started;
            completed.Outcome = outcome;
            trace.Record(completed);
        }
    }

    private readonly struct FrameRow
    {
        internal readonly long Ticks;
        internal readonly int UnityFrame, GcGen0, GcGen1, GcGen2;
        internal FrameRow(long ticks, int unityFrame, int gcGen0, int gcGen1, int gcGen2) =>
            (Ticks, UnityFrame, GcGen0, GcGen1, GcGen2) = (ticks, unityFrame, gcGen0, gcGen1, gcGen2);
    }
    private struct EventRow
    {
        internal readonly string Stage;
        internal readonly long Started, Wait;
        internal readonly int Frame, Peer, Depth, Generation;
        internal readonly PacketInfo Packet;
        internal long Elapsed;
        internal string? Outcome;

        internal EventRow(string stage, long started, int frame, PacketInfo packet, int peer,
            long wait, int depth, int generation)
        {
            (Stage, Started, Frame, Packet, Peer, Wait, Depth, Generation) =
                (stage, started, frame, packet, peer, wait, depth, generation);
            Elapsed = 0;
            Outcome = null;
        }
    }

    private struct PacketInfo
    {
        internal RoomMessage? Channel;
        internal CombatKind? Combat;
        internal WorldAuxKind? Auxiliary;
        internal byte AuxOutcome;
        internal int Visit, Player, Subtype, NativeBytes, PresentationBytes;
        internal ulong Epoch, Attempt, Entity, Connection;
        internal uint Revision, Lifecycle, Sequence;
        internal ushort Encounter;

        internal PacketInfo(object? packet, RoomMessage? channel) : this()
        {
            Channel = channel;
            Player = Subtype = -1;
            switch (packet)
            {
                case CombatPacket combat:
                    Channel ??= combat.IsPose ? RoomMessage.CombatPose : RoomMessage.Combat;
                    Combat = combat.Kind;
                    Visit = combat.Visit;
                    Epoch = combat.Epoch;
                    Encounter = combat.EncounterId;
                    Attempt = combat.Attempt;
                    Entity = combat.Entity;
                    Revision = combat.Revision;
                    Lifecycle = combat.Lifecycle;
                    Player = combat.Attacker;
                    Connection = combat.AttackerConnection;
                    Sequence = combat.AttackSequence;
                    NativeBytes = combat.NativeBytes;
                    PresentationBytes = combat.PresentationBytes;
                    break;
                case WorldAuxPacket auxiliary:
                    Channel ??= RoomMessage.WorldAuxiliary;
                    Auxiliary = auxiliary.Kind;
                    AuxOutcome = auxiliary.Outcome;
                    Visit = auxiliary.Visit;
                    Epoch = auxiliary.Epoch;
                    Encounter = auxiliary.Scope;
                    Attempt = auxiliary.Attempt;
                    Entity = auxiliary.Source;
                    Lifecycle = auxiliary.SourceLife;
                    Sequence = auxiliary.Sequence;
                    PresentationBytes = auxiliary.VisualBytes;
                    break;
                case RoomPacket member:
                    Channel ??= member.Connection == 0 ? RoomMessage.Visit : RoomMessage.Member;
                    Visit = member.Visit;
                    Player = member.Player;
                    Connection = member.Connection;
                    Revision = member.Revision;
                    break;
                case RankingPacket ranking:
                    Channel ??= RoomMessage.Ranking;
                    Visit = ranking.Visit;
                    Epoch = ranking.Epoch;
                    Encounter = ranking.EncounterId;
                    Attempt = ranking.Attempt;
                    Revision = ranking.Revision;
                    break;
                case ProgressPacket progress:
                    Channel ??= RoomMessage.Progress;
                    Revision = progress.RoomRevision;
                    Subtype = (int)progress.Id;
                    break;
                case PresencePacket presence:
                    Channel ??= RoomMessage.Presence;
                    Player = presence.Player;
                    Connection = presence.Connection;
                    Revision = presence.VisitRevision;
                    Sequence = presence.Sequence;
                    Subtype = presence.IsEcho ? 1 : 0;
                    break;
                case TeleportPacket teleport:
                    Channel ??= RoomMessage.Teleport;
                    Player = teleport.TargetPlayer;
                    Sequence = teleport.Serial;
                    Subtype = (int)teleport.Result;
                    break;
            }
        }
    }

    // Called by the main-thread harness after Stop. Background writers only touch the buffer under gate.
    internal JObject Export()
    {
        Stop();
        var events = new JArray();
        long first = Math.Max(0, count - Capacity);
        for (long index = first; index < count; index++)
        {
            var row = rows[index % Capacity];
            var p = row.Packet;
            events.Add(new JArray(row.Stage, row.Started, row.Elapsed, row.Frame, row.Wait,
                row.Depth, row.Generation, row.Outcome ?? "", p.Channel?.ToString() ?? "", p.Combat?.ToString() ?? "",
                row.Peer, p.Player, p.Connection, p.Visit, p.Encounter, p.Epoch, p.Attempt,
                p.Entity, p.Lifecycle, p.Revision, p.Sequence, p.Subtype, p.NativeBytes, p.PresentationBytes));
        }
        var slow = new JArray();
        for (int i = 0; i < Math.Min(slowApplyCount, slowApplies.Length); i++)
        {
            var row = slowApplies[i];
            var p = row.Packet;
            slow.Add(new JObject
            {
                ["unityFrame"] = row.Frame, ["startTicks"] = row.Started, ["elapsedTicks"] = row.Elapsed,
                ["queueWaitTicks"] = row.Wait, ["depth"] = row.Depth, ["localGeneration"] = row.Generation,
                ["channel"] = p.Channel?.ToString() ?? "", ["combatKind"] = p.Combat?.ToString() ?? "",
                ["auxKind"] = p.Auxiliary?.ToString() ?? "", ["auxOutcome"] = p.AuxOutcome, ["subtype"] = p.Subtype,
                ["visit"] = p.Visit, ["encounter"] = p.Encounter, ["epoch"] = p.Epoch, ["attempt"] = p.Attempt,
                ["entity"] = p.Entity, ["lifecycle"] = p.Lifecycle, ["revision"] = p.Revision, ["sequence"] = p.Sequence,
                ["nativeBytes"] = p.NativeBytes, ["presentationBytes"] = p.PresentationBytes
            });
        }
        return new JObject
        {
            ["slowApplyThresholdTicks"] = SlowApplyTicks, ["slowApplyCount"] = slowApplyCount, ["slowClientApplies"] = slow,
            ["version"] = 1, ["ticksPerSecond"] = Stopwatch.Frequency, ["originTicks"] = origin,
            ["originUtc"] = utc.ToString("O"), ["overwrittenEvents"] = first,
            ["frameColumns"] = new JArray("ticks", "unityFrame", "gcGen0", "gcGen1", "gcGen2"),
            ["frames"] = new JArray(frames.Select(frame => new JArray(frame.Ticks, frame.UnityFrame, frame.GcGen0, frame.GcGen1, frame.GcGen2))),
            ["eventColumns"] = new JArray("stage", "startTicks", "elapsedTicks", "unityFrame", "queueWaitTicks",
                "depth", "localGeneration", "outcome", "channel", "combatKind", "peer", "player", "connection", "visit",
                "encounter", "epoch", "attempt", "entity", "lifecycle", "revision", "sequence", "subtype", "nativeBytes", "presentationBytes"),
            ["events"] = events
        };
    }
}
#endif
