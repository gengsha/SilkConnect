#if WITH_SSMP
using System;
using System.Collections.Generic;
using SilkConnect.Combat;
using SSMP.Networking.Packet.Data;

namespace SilkConnect.Room;

internal sealed partial class RoomServer
{
    // Room-lifetime committed facts survive the last visitor and authority handoff.
    // Visuals are disposable; grant/continuation facts never evict to make room.
    private readonly Dictionary<string, WorldAuxPacket> auxiliary = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<(string Session, int Slot)>> auxiliaryAudience = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<(string Session, int Slot)>> auxiliaryReceipts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WorldAuxPacket> outcomes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Scene, byte Subtype), WorldAuxPacket> sceneCues = new();
    private readonly Dictionary<string, WorldAuxPacket> journalAwards = new(StringComparer.Ordinal);
    private readonly StageStateCache<WorldAuxPacket> stageStates = new();
    private WorldCombatLedger? AuxiliaryWorld(Entry entry, WorldAuxPacket packet)
    {
        if (packet.Scope == 0) return worlds.TryGetValue(entry.Visit.Scene, out var world) ? world : null;
        return encounters.TryGetValue(packet.Scope, out var encounter) && encounter.Definition.Scene == entry.Visit.Scene &&
            encounter.HasEntered(ParticipantForAux(entry)) && packet.Attempt == (encounter.Snapshot?.Attempt ?? 0)
            ? FollowEncounterObjects(encounter) : null;
    }
    private SceneParticipant ParticipantForAux(Entry entry)
    {
        foreach (var pair in entries) if (ReferenceEquals(pair.Value, entry)) return Participant(pair.Key, entry);
        return default;
    }
    private void ReceiveWorldAuxiliary(ushort id, WorldAuxPacket packet)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(id, out var entry) || entry.Session.Length == 0 || entry.ProgressSlot <= 0 ||
                packet.Session != entry.Session || packet.Visit != entry.Visit.Visit || !packet.Valid) return;
            var identity = (entry.Session, entry.ProgressSlot);
            if (packet.Kind is WorldAuxKind.Receipt)
            {
                if (auxiliary.TryGetValue(packet.Id, out var fact) && fact.Kind == WorldAuxKind.Grant &&
                    auxiliaryAudience.TryGetValue(packet.Id, out var audience) && audience.Contains(identity))
                {
                    if (!auxiliaryReceipts.TryGetValue(packet.Id, out var receipts)) auxiliaryReceipts.Add(packet.Id, receipts = new());
                    receipts.Add(identity);
                }
                return;
            }
            if (!IsSsmpScene(id, entry.Visit.Scene)) return;
            var ledger = AuxiliaryWorld(entry, packet);
            if (ledger == null || packet.Epoch != ledger.Epoch || !ledger.Ready) return;
            if (packet.Kind == WorldAuxKind.Claim)
            {
                if (!auxiliary.TryGetValue(packet.Id, out var drop) || drop.Kind == WorldAuxKind.Retire ||
                    drop.Item.Length == 0 && drop.Persistence.Length == 0 || drop.Scene != entry.Visit.Scene || drop.Scope != packet.Scope || drop.Attempt != packet.Attempt ||
                    drop.Source != packet.Source || drop.SourceLife != packet.SourceLife) return;
                if (drop.Kind == WorldAuxKind.Grant) { ReplayAuxiliary(id, entry); return; }
                // The claimant's measured scene position, not a supplied item amount,
                // authorizes collection. Native delayed motion permits a small radius.
                if (!entry.HasPosition || entry.LatestPresence is not { HasPosition: true, Dead: false } presence ||
                    Math.Abs(presence.X - drop.X) > 5 || Math.Abs(presence.Y - drop.Y) > 5) return;
                var grant = drop.Copy(); grant.Kind = WorldAuxKind.Grant; grant.Sequence++;
                auxiliary[grant.Id] = grant;
                var audience = new HashSet<(string, int)>();
                foreach (var recipient in entries)
                    if (recipient.Value.Visit.Scene == entry.Visit.Scene && recipient.Value.ProgressSlot > 0)
                    { audience.Add((recipient.Value.Session, recipient.Value.ProgressSlot)); SendAuxiliary(recipient.Key, recipient.Value, grant); }
                auxiliaryAudience[grant.Id] = audience;
                log($"[world-drop] committed id={grant.Id} source={grant.Source} item={grant.Item} recipients={audience.Count}");
                return;
            }
            if (packet.Kind == WorldAuxKind.SceneCue)
            {
                if (!ledger.Owns(Participant(id, entry), packet.Epoch)) return;
                var acceptedCue = packet.Copy();
                acceptedCue.Scene = entry.Visit.Scene;
                if (NativeStageSync.CogGearState(acceptedCue) is { } gear)
                    stageStates.Store(gear.Scene, gear.Prefab, gear.Outcome, gear);
                // Stateful audio cues (1=MusicCue, 2=AudioSnapshot, 10=AtmosCue) are retained per scene for late-join replay.
                // Transient cues (3=CameraShake, 4=ScreenFlash, 5=ScreenFlashBomb, 6=AudioStop) forward live only.
                if (acceptedCue.Outcome is 1 or 2 or 10)
                    sceneCues[(entry.Visit.Scene, acceptedCue.Outcome)] = acceptedCue;
                foreach (var recipient in entries)
                    if (recipient.Key != id && recipient.Value.Visit.Scene == entry.Visit.Scene)
                        SendAuxiliary(recipient.Key, recipient.Value, acceptedCue);
                return;
            }
            if (packet.Kind == WorldAuxKind.JournalAward)
            {
                if (!ledger.Owns(Participant(id, entry), packet.Epoch)) return;
                if (journalAwards.ContainsKey(packet.Id) || journalAwards.Count >= 256) return;
                var acceptedAward = packet.Copy();
                acceptedAward.Scene = entry.Visit.Scene;
                journalAwards[acceptedAward.Id] = acceptedAward;
                foreach (var recipient in entries)
                    if (recipient.Key != id && recipient.Value.Visit.Scene == entry.Visit.Scene)
                        SendAuxiliary(recipient.Key, recipient.Value, acceptedAward);
                return;
            }
            if (packet.Kind == WorldAuxKind.StageState)
            {
                if (!ledger.Owns(Participant(id, entry), packet.Epoch)) return;
                if (packet.Outcome == NativeStageSync.Subtype)
                {
                    if (packet.Scene != entry.Visit.Scene || packet.SemiPersistent ||
                        !NativeStageSync.IsBinding(packet.Scene, packet.Scope, packet.Prefab, packet.PersistentDrop)) return;
                    stageStates.Store(packet.Scene, packet.Prefab, packet.Outcome, packet.Copy());
                    foreach (var recipient in entries)
                        if (recipient.Key != id && recipient.Value.Visit.Scene == packet.Scene &&
                            (packet.Scope == 0 || encounters[packet.Scope].HasEntered(Participant(recipient.Key, recipient.Value))))
                            SendAuxiliary(recipient.Key, recipient.Value, packet);
                    return;
                }
                // Retain stateful stage mutations (Active=1, Collider=3, Renderer=4,
                // ParticleEmission=7, ParticleChildrenEmission=10, FadeGroup=11) for late-join replay.
                // Transient particle pulses (5, 6, 8, 9) forward live only without occupying cache slots.
                if (packet.Outcome is 1 or 3 or 4 or 7 or 10 or 11)
                {
                    var acceptedStage = packet.Copy();
                    acceptedStage.Scene = entry.Visit.Scene;
                    stageStates.Store(entry.Visit.Scene, packet.Prefab, packet.Outcome, acceptedStage);
                }
                foreach (var recipient in entries)
                    if (recipient.Key != id && recipient.Value.Visit.Scene == entry.Visit.Scene)
                        SendAuxiliary(recipient.Key, recipient.Value, packet);
                return;
            }
            if (!ledger.Owns(Participant(id, entry), packet.Epoch) || !ledger.TryGet(packet.Source, out var source) ||
                source.Lifecycle != packet.SourceLife)
            {
                if (packet.Kind == WorldAuxKind.Outcome) log($"[world-outcome] reject stage=authority peer={id} entity={packet.Source} life={packet.SourceLife} owns={ledger.Owns(Participant(id, entry), packet.Epoch)} tracked={ledger.TryGet(packet.Source, out var observed)} trackedLife={observed?.Lifecycle} trackedState={observed?.Life} hp={observed?.Hp}");
                return;
            }
            if (packet.Kind == WorldAuxKind.Outcome)
            {
                var definition = NativeOutcomeCatalog.ById(packet.Outcome);
                if (definition == null || definition.Scene != entry.Visit.Scene || definition.SourcePath != source.Path ||
                    source.Life != EnemyLife.Dead && source.Hp > 0 || outcomes.Count >= 128)
                {
                    log($"[world-outcome] reject stage=terminal scene={entry.Visit.Scene} expectedScene={definition?.Scene} path={source.Path} expectedPath={definition?.SourcePath} life={source.Life} hp={source.Hp}");
                    return;
                }
                if (outcomes.TryGetValue(packet.Id, out var duplicate))
                { SendAuxiliary(id, entry, duplicate); return; }
                var committed = packet.Copy(); committed.Scene = entry.Visit.Scene; committed.SourcePath = source.Path;
                outcomes.Add(committed.Id, committed);
                foreach (var recipient in entries)
                    if (recipient.Value.Visit.Scene == entry.Visit.Scene) SendAuxiliary(recipient.Key, recipient.Value, committed);
                log($"[world-outcome] committed id={committed.Id} source={committed.Source} outcome={definition.Id}");
                return;
            }
            if (packet.Kind is not (WorldAuxKind.Spawn or WorldAuxKind.Frame or WorldAuxKind.Retire)) return;
            if (auxiliary.TryGetValue(packet.Id, out var prior))
            {
                if (prior.Kind is WorldAuxKind.Grant or WorldAuxKind.Retire ||
                    prior.Source != packet.Source || prior.SourceLife != packet.SourceLife || prior.Scope != packet.Scope ||
                    prior.Attempt != packet.Attempt || prior.Prefab != packet.Prefab || prior.Item != packet.Item ||
                    prior.PersistentDrop != packet.PersistentDrop || prior.Persistence != packet.Persistence || prior.SemiPersistent != packet.SemiPersistent ||
                    packet.Epoch < prior.Epoch || packet.Epoch == prior.Epoch && packet.Sequence <= prior.Sequence) return;
            }
            else if (packet.Kind != WorldAuxKind.Spawn || auxiliary.Count >= WorldAuxOrder.Capacity) return;
            var accepted = packet.Copy(); accepted.Scene = entry.Visit.Scene; accepted.SourcePath = source.Path;
            auxiliary[accepted.Id] = accepted;
            foreach (var recipient in entries)
                if (recipient.Value.Visit.Scene == entry.Visit.Scene) SendAuxiliary(recipient.Key, recipient.Value, accepted);
        }
    }
    private void SendAuxiliary(ushort id, Entry entry, WorldAuxPacket fact)
    {
        if (Api?.NetServer.IsStarted != true) return;
        var packet = fact.Copy(); packet.Session = entry.Session; packet.Visit = entry.Visit.Visit;
        Api.NetServer.GetNetworkSender<RoomMessage>(this).SendCollectionData(RoomMessage.WorldAuxiliary, packet, id);
    }
    private void ReplayAuxiliary(ushort id, Entry entry)
    {
        var identity = (entry.Session, entry.ProgressSlot);
        foreach (var fact in auxiliary.Values)
        {
            if (fact.Kind == WorldAuxKind.Grant)
            {
                if (!auxiliaryAudience.TryGetValue(fact.Id, out var audience)) continue;
                if (!audience.Contains(identity) || auxiliaryReceipts.TryGetValue(fact.Id, out var receipts) && receipts.Contains(identity)) continue;
                SendAuxiliary(id, entry, fact);
            }
            else if (fact.Scene == entry.Visit.Scene && fact.Kind != WorldAuxKind.Retire)
            {
                var packet = fact.Copy();
                var ledger = AuxiliaryWorld(entry, packet);
                if (ledger != null) packet.Epoch = ledger.Epoch;
                // A late scene visitor has no earlier Spawn in its local cache.
                // Replay the retained Frame as a full visual keyframe.
                packet.Kind = WorldAuxKind.Spawn;
                SendAuxiliary(id, entry, packet);
            }
        }
        foreach (var fact in outcomes.Values)
        {
            if (fact.Scene != entry.Visit.Scene) continue;
            var packet = fact.Copy();
            var ledger = AuxiliaryWorld(entry, packet);
            if (ledger != null) packet.Epoch = ledger.Epoch;
            SendAuxiliary(id, entry, packet);
        }
        foreach (var pair in sceneCues)
        {
            if (pair.Key.Scene != entry.Visit.Scene) continue;
            var packet = pair.Value.Copy();
            var ledger = AuxiliaryWorld(entry, packet);
            if (ledger != null) packet.Epoch = ledger.Epoch;
            SendAuxiliary(id, entry, packet);
        }
        foreach (var fact in journalAwards.Values)
        {
            if (fact.Scene != entry.Visit.Scene) continue;
            var packet = fact.Copy();
            var ledger = AuxiliaryWorld(entry, packet);
            if (ledger != null) packet.Epoch = ledger.Epoch;
            SendAuxiliary(id, entry, packet);
        }
        foreach (var staged in stageStates.ForScene(entry.Visit.Scene))
        {
            if (staged.Outcome == NativeStageSync.Subtype)
            {
                if (staged.Scope == 0 && AuxiliaryWorld(entry, staged) is { } world)
                {
                    var recovery = staged.Copy();
                    recovery.Epoch = world.Epoch;
                    recovery.SemiPersistent = true;
                    SendAuxiliary(id, entry, recovery);
                }
                continue;
            }
            var packet = staged.Copy();
            var ledger = AuxiliaryWorld(entry, packet);
            if (ledger != null) packet.Epoch = ledger.Epoch;
            SendAuxiliary(id, entry, packet);
        }
    }
    private void ReplayNativeEncounterStage(ushort id, Entry entry, EncounterLedger encounter)
    {
        if (encounter.Definition.Id != NativeStageSync.CogScope || !encounter.HasEntered(Participant(id, entry)) ||
            !encounterWorlds.TryGetValue(encounter.Definition.Id, out var world) || !world.Ready ||
            world.Owns(Participant(id, entry), world.Epoch)) return;
        foreach (string path in new[] { NativeStageSync.LeftGear, NativeStageSync.RightGear })
            if (stageStates.TryGet(entry.Visit.Scene, path, NativeStageSync.Subtype, out var state) &&
                state.Epoch == world.Epoch && state.Attempt == encounter.Snapshot?.Attempt && state.PersistentDrop)
                SendAuxiliary(id, entry, state);
    }

    private void ClearAuxiliaryScene(string scene)
    {
        var remove = new List<string>();
        foreach (var pair in auxiliary)
            if (pair.Value.Scene == scene && pair.Value.Kind != WorldAuxKind.Grant) remove.Add(pair.Key);
        foreach (var key in remove) auxiliary.Remove(key);
        var removeCues = new List<(string, byte)>();
        foreach (var key in sceneCues.Keys) if (key.Scene == scene) removeCues.Add(key);
        foreach (var key in removeCues) sceneCues.Remove(key);
        var removeAwards = new List<string>();
        foreach (var pair in journalAwards) if (pair.Value.Scene == scene) removeAwards.Add(pair.Key);
        foreach (var key in removeAwards) journalAwards.Remove(key);
        stageStates.ClearScene(scene);
    }
}
#endif
