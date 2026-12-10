#if WITH_SSMP
using System.Collections.Generic;
using SilkConnect.Combat;
namespace SilkConnect.Room;

internal sealed partial class RoomServer
{
    private readonly Dictionary<ushort, EncounterFrames<CombatPacket>> encounterFrames = new();
    private readonly Dictionary<(ushort Scope, ulong Entity), CombatPacket> encounterCheckpoints = new();
    private EncounterFrames<CombatPacket> FramesFor(EncounterLedger encounter)
    {
        if (!encounterFrames.TryGetValue(encounter.Definition.Id, out var frames))
            encounterFrames.Add(encounter.Definition.Id, frames = new EncounterFrames<CombatPacket>());
        frames.Follow(encounter.Snapshot?.Attempt ?? 0, encounter.Epoch);
        return frames;
    }
    private static CombatPacket CopyEncounterFrame(CombatPacket frame, CombatKind kind, uint revision)
    {
        var copy = new CombatPacket()
    {
        Kind = kind, Attempt = frame.Attempt, Entity = frame.Entity, Revision = revision,
        X = frame.X, Y = frame.Y, VelocityX = frame.VelocityX, VelocityY = frame.VelocityY, Facing = frame.Facing,
        Epoch = frame.Epoch, Lifecycle = frame.Lifecycle
        };
        copy.CopyPresentationFrom(frame); copy.CopyNativeFrom(frame); return copy;
    }
    private bool RetainEncounterFrame(EncounterLedger encounter, CombatPacket frame)
    {
        var frames = FramesFor(encounter);
        var copy = CopyEncounterFrame(frame, CombatKind.EncounterPose, frame.Revision);
        if (!copy.HasPresentation)
            foreach (var prior in frames.Snapshot())
                if (prior.Entity == frame.Entity && prior.Data.Attempt == frame.Attempt) { copy.CopyPresentationFrom(prior.Data); break; }
        return frames.Store(frame.Attempt, frame.Epoch, frame.Entity, frame.Revision, copy);
    }
    private bool RetainEncounterCheckpoint(EncounterLedger encounter, CombatPacket packet)
    {
        var key = (encounter.Definition.Id, packet.Entity);
        if (encounterCheckpoints.TryGetValue(key, out var prior) && prior.Attempt == packet.Attempt && prior.Epoch == packet.Epoch && prior.Revision >= packet.Revision) return false;
        encounterCheckpoints[key] = CopyEncounterFrame(packet, packet.Kind, packet.Revision);
        return true;
    }
    private void SendEncounterFrames(ushort id, Entry entry, EncounterLedger encounter)
    {
        bool authority = encounter.Authority is { } owner && owner.Equals(Participant(id, entry));
        foreach (var frame in FramesFor(encounter).Snapshot())
        {
            if (encounter.Snapshot?.IsLive(frame.Entity) != true) continue;
            // A promoted owner starts a fresh sequence. Retained old-epoch
            // revisions must not suppress its first new pose on other clients.
            uint revision = frame.Epoch == encounter.Epoch ? frame.Revision : 1;
            var baseline = CopyEncounterFrame(frame.Data, CombatKind.EncounterPoseBaseline, revision);
            if (authority && encounterCheckpoints.TryGetValue((encounter.Definition.Id, frame.Entity), out var checkpoint) && checkpoint.Attempt == frame.Data.Attempt)
                baseline.CopyNativeFrom(checkpoint);
            SendEncounter(id, entry, encounter, baseline);
        }
    }
}
#endif
