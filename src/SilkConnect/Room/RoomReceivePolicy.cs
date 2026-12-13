#if WITH_SSMP
using System;
using System.Diagnostics;
using System.Globalization;
using SilkConnect.Combat;

namespace SilkConnect.Room;

internal enum RoomMessage : byte { Visit, Member, Combat, CombatPose, Progress, Ranking, Presence, Teleport, WorldAuxiliary }

internal static class RoomReceivePolicy
{
    private const int VisualStreamOffset = 256;
    private static readonly long MotionLifetime = Stopwatch.Frequency / 4;
    private static readonly long PresenceLifetime = Stopwatch.Frequency;
    private static readonly long VisualLifetime = Stopwatch.Frequency * 5;

    internal static void Enqueue(RoomReceiveQueue<RoomMessage> queue, int generation, RoomMessage kind,
        object packet, string session, long now)
    {
        if (generation != queue.Generation) return;
        if (packet is CombatPacket { Kind: CombatKind.WorldPoseBatch } batch)
        {
            var poses = batch.WorldPoses.Span;
            if (kind != RoomMessage.CombatPose || batch.Session != session || session.Length == 0 ||
                poses.Length is < 1 or > CombatPacket.MaxWorldPoses) return;

            // Freeze the header once in case SSMP reuses its parser. Each sample still
            // owns a separate key, reliable prefix, revision, expiry and drain slot.
            var header = batch.Copy();
            for (int i = 0; i < poses.Length; i++)
            {
                ref readonly var pose = ref poses[i];
                var key = new RoomReceiveQueue<RoomMessage>.StateKey(kind, header.Session, header.Visit, header.Epoch,
                    header.EncounterId, header.Attempt, pose.Entity, pose.Lifecycle, 0, 0, (int)CombatKind.WorldPose);
                queue.EnqueueState(generation, kind, header, now, key, pose.Revision, MotionLifetime, batchIndex: i);
            }
            return;
        }
        if (TryState(kind, packet, out var stateKey, out var revision, out bool presence, out bool visual))
        {
            // A full motion lifetime behind: keep refreshing existing keys, but
            // don't open more slots for transient, unscoped VFX until we catch up.
            // Spawn (including repairs), Retire and reward facts stay reliable.
            bool replaceOnly = packet is WorldAuxPacket { Kind: WorldAuxKind.Frame, Scope: 0, Attempt: 0,
                Item.Length: 0, Persistence.Length: 0, PersistentDrop: false, SemiPersistent: false } &&
                queue.OldestReliableWait(now) >= MotionLifetime;
            queue.EnqueueState(generation, kind, packet, now, stateKey, revision,
                visual ? VisualLifetime : presence ? PresenceLifetime : MotionLifetime, replaceOnly);
        }
        else queue.Enqueue(generation, kind, packet, now, EstimateReliableBytes(packet));
    }

    // Approximate retained bytes: fixed packet/slot allowance plus the dominant
    // variable payloads. Never serialize or expand compressed data for diagnostics.
    private static int EstimateReliableBytes(object packet) => packet switch
    {
        WorldAuxPacket p => 192 + p.VisualBytes + sizeof(char) * (p.Session.Length + p.Id.Length + p.Scene.Length +
            p.SourcePath.Length + p.Prefab.Length + p.Item.Length + p.Persistence.Length),
        CombatPacket p => 320 + p.NativeBytes + p.PresentationBytes + sizeof(int) * (p.Encounter?.Hp.Length ?? 0) +
            sizeof(char) * (p.Session.Length + p.HitData.Length + p.ObjectPath.Length + p.Prefab.Length),
        _ => 192
    };

    // A volley can deliver twelve auxiliary events per frame. Let them use spare
    // drain time without lifting the cap for snapshots, hits or other channels.
    internal struct ReliableBudget
    {
        internal const int NonAuxLimit = 4, TotalLimit = 16;
        private int nonAux, total;

        internal bool TryTake<TKind>(RoomReceiveQueue<TKind> queue, int processed, int limit, long now,
            long deadline, out RoomReceiveQueue<TKind>.Delivery delivery) where TKind : struct
        {
            // TryPeek returns the reliable head first. Never search past a capped
            // head; the queue still owns state fairness and all prefix fences.
            bool allowReliable = total < TotalLimit && (nonAux < NonAuxLimit ||
                queue.TryPeek(out var head) && !head.IsState && head.Packet is WorldAuxPacket);
            if (!queue.TryTake(processed, limit, now, deadline, out delivery, allowReliable)) return false;
            if (delivery.IsState && delivery.BatchIndex >= 0 && now < delivery.ExpiresAt &&
                delivery.Packet is CombatPacket { Kind: CombatKind.WorldPoseBatch } batch)
            {
                // Superseded, rejected and expired samples never need a full packet.
                delivery = new RoomReceiveQueue<TKind>.Delivery(delivery.Kind, batch.ExpandWorldPose(delivery.BatchIndex),
                    delivery.EnqueuedAt, delivery.Fence, true, delivery.Sequence, delivery.ExpiresAt, delivery.FirstEnqueuedAt);
            }
            if (!delivery.IsState)
            {
                total++;
                if (delivery.Packet is not WorldAuxPacket) nonAux++;
            }
            return true;
        }
    }

    internal static bool TryState<TKind>(TKind kind, object packet, out RoomReceiveQueue<TKind>.StateKey key,
        out ulong sequence, out bool presence) where TKind : struct =>
        TryState(kind, packet, out key, out sequence, out presence, out _);

    internal static bool TryState<TKind>(TKind kind, object packet, out RoomReceiveQueue<TKind>.StateKey key,
        out ulong sequence, out bool presence, out bool visual) where TKind : struct
    {
        presence = false; visual = false; key = default; sequence = 0;
        if (packet is PresencePacket { IsEcho: false } sample)
        {
            key = new(kind, sample.Session, 0, sample.Connection, sample.VisitRevision, 0, sample.Player, 0, 0);
            sequence = sample.Sequence; presence = true; return true;
        }
        if (packet is WorldAuxPacket auxiliary && auxiliary.Kind == WorldAuxKind.Frame && auxiliary.Id.Length == 32 &&
            ulong.TryParse(auxiliary.Id.AsSpan(0, 16), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong visualEntity))
        {
            key = new(kind, auxiliary.Session, auxiliary.Visit, auxiliary.Epoch, auxiliary.Scope, auxiliary.Attempt,
                visualEntity, auxiliary.SourceLife, auxiliary.Source);
            sequence = auxiliary.Sequence; return true;
        }
        if (packet is not CombatPacket combat || combat.Kind == CombatKind.WorldPoseBatch || combat.HasNativeState) return false;
        if (combat.Kind == CombatKind.WorldVisual)
        {
            key = new(kind, combat.Session, combat.Visit, combat.Epoch, combat.EncounterId, combat.Attempt,
                combat.Entity, combat.Lifecycle, combat.PresentationPublisher, combat.AttackerVisit, (int)combat.Kind);
            sequence = combat.Revision;
            visual = true;
            return true;
        }
        if (combat.Kind == CombatKind.EncounterPose && combat.HasPresentation)
        {
            // Keep visual encounter poses on a distinct stream key so motion-only poses
            // can never overwrite or erase a presentation edge.
            key = new(kind, combat.Session, combat.Visit, combat.Epoch, combat.EncounterId, combat.Attempt,
                combat.Entity, combat.Lifecycle, combat.PresentationPublisher, combat.AttackerVisit,
                (int)combat.Kind + VisualStreamOffset);
            sequence = combat.Revision;
            visual = true;
            return true;
        }
        if (!combat.IsPose || (combat.Kind != CombatKind.PlayerPresentation && combat.HasPresentation)) return false;
        // Projectile Revision is its launch ID; AttackSequence orders that launch's motion.
        key = new(kind, combat.Session, combat.Visit, combat.Epoch, combat.EncounterId, combat.Attempt,
            combat.Kind == CombatKind.PlayerPresentation ? combat.Attacker : combat.Entity,
            combat.Kind == CombatKind.ProjectilePose ? combat.Revision : combat.Lifecycle,
            combat.Kind == CombatKind.PlayerPresentation ? combat.AttackerConnection : combat.PresentationPublisher,
            combat.AttackerVisit, (int)combat.Kind);
        sequence = combat.Kind == CombatKind.ProjectilePose ? combat.AttackSequence : combat.Revision;
        return true;
    }
}
#endif
