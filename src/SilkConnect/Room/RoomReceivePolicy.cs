#if WITH_SSMP
using System.Globalization;
using SilkConnect.Combat;

namespace SilkConnect.Room;

internal static class RoomReceivePolicy
{
    private const int VisualStreamOffset = 256;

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
            ulong.TryParse(auxiliary.Id.Substring(0, 16), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong visualEntity))
        {
            key = new(kind, auxiliary.Session, auxiliary.Visit, auxiliary.Epoch, auxiliary.Scope, auxiliary.Attempt,
                visualEntity, auxiliary.SourceLife, auxiliary.Source);
            sequence = auxiliary.Sequence; return true;
        }
        if (packet is not CombatPacket combat || combat.HasNativeState) return false;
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
