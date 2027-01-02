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
    private readonly WorldAuxLedger auxiliary = new();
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
                auxiliary.Acknowledge(packet.Id, identity);
                return;
            }
            if (!IsSsmpScene(id, entry.Visit.Scene)) return;
            var ledger = AuxiliaryWorld(entry, packet);
            if (ledger == null || packet.Epoch != ledger.Epoch || !ledger.Ready) return;
            if (BayEnvironmentSync.IsCue(packet))
            {
                if (packet.Scene != entry.Visit.Scene || !BayEnvironmentSync.Valid(packet)) return;
                bool requesterOwns = ledger.Owns(Participant(id, entry), packet.Epoch);
                if (!requesterOwns && (!entry.HasPosition || entry.LatestPresence is not { HasPosition: true, Dead: false } presence ||
                    Math.Abs(presence.X - packet.X) > 10 || Math.Abs(presence.Y - packet.Y) > 10)) return;
                if (packet.Outcome == BayEnvironmentSync.TouchBreakState)
                {
                    if (stageStates.TryGet(packet.Scene, packet.Prefab, packet.Outcome, out _)) return;
                    stageStates.Store(packet.Scene, packet.Prefab, packet.Outcome, packet.Copy());
                }
                foreach (var recipient in entries)
                    if (recipient.Key != id && recipient.Value.Visit.Scene == packet.Scene &&
                        (packet.Outcome != BayEnvironmentSync.BenchRestCue ||
                            ledger.Owns(Participant(recipient.Key, recipient.Value), packet.Epoch)))
                        SendAuxiliary(recipient.Key, recipient.Value, packet);
                return;
            }
            if (packet.Kind == WorldAuxKind.Claim)
            {
                if (!auxiliary.TryGetDrop(packet.Id, out var drop) || drop.Scene != entry.Visit.Scene || drop.Scope != packet.Scope || drop.Attempt != packet.Attempt ||
                    drop.Source != packet.Source || drop.SourceLife != packet.SourceLife) return;
                if (drop.Kind == WorldAuxKind.Grant) { ReplayAuxiliary(id, entry); return; }
                // The claimant's measured scene position, not a supplied item amount,
                // authorizes collection. Native delayed motion permits a small radius.
                if (!entry.HasPosition || entry.LatestPresence is not { HasPosition: true, Dead: false } presence ||
                    Math.Abs(presence.X - drop.X) > 5 || Math.Abs(presence.Y - drop.Y) > 5) return;
                var audience = new HashSet<(string, int)>();
                foreach (var recipient in entries)
                    if (recipient.Value.Visit.Scene == entry.Visit.Scene && recipient.Value.ProgressSlot > 0)
                        audience.Add((recipient.Value.Session, recipient.Value.ProgressSlot));
                if (!auxiliary.TryGrant(drop, audience, out var grant)) return;
                foreach (var recipient in entries)
                    if (recipient.Value.Visit.Scene == entry.Visit.Scene && audience.Contains((recipient.Value.Session, recipient.Value.ProgressSlot)))
                        SendAuxiliary(recipient.Key, recipient.Value, grant);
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
                if (acceptedCue.Outcome is BossCueSync.CueMusic or BossCueSync.CueSnapshot or BossCueSync.CueAtmos)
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
                bool memberAllowed = packet.Outcome == NativeStageSync.Subtype &&
                    NativeStageSync.AllowsAnySceneMember(packet.Scene, packet.Scope, packet.Prefab) &&
                    packet.Scene == entry.Visit.Scene && packet.Epoch == ledger.Epoch && ledger.Epoch != 0;
                if (!memberAllowed && !ledger.Owns(Participant(id, entry), packet.Epoch)) return;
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
                // Timed samples refresh the join snapshot while live peers advance their own floor FSMs.
                if (BossStageSync.IsTimedSongGolemFloor(packet)) return;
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
            long before = packet.IsDrop ? auxiliary.DropRefusals : auxiliary.VisualRefusals;
            if (!auxiliary.TryPublish(packet, entry.Visit.Scene, source.Path, out var accepted))
            {
                long refused = packet.IsDrop ? auxiliary.DropRefusals : auxiliary.VisualRefusals;
                if (refused != before && (refused & (refused - 1)) == 0)
                    log($"[world-aux] capacity scene={entry.Visit.Scene} drop={packet.IsDrop} refused={refused} visuals={auxiliary.LiveVisuals} drops={auxiliary.LiveDrops} bytes={auxiliary.LiveVisualBytes} retired={auxiliary.RetiredCount} grants={auxiliary.GrantCount}");
                return;
            }
            foreach (var recipient in entries)
                if (recipient.Value.Visit.Scene == entry.Visit.Scene) SendAuxiliary(recipient.Key, recipient.Value, accepted);
        }
    }
    private void SendAuxiliary(ushort id, Entry entry, WorldAuxPacket fact)
    {
        if (!CanSendTo(id)) return;
        var packet = fact.Copy(); packet.Session = entry.Session; packet.Visit = entry.Visit.Visit;
        SafeSendCollection(RoomMessage.WorldAuxiliary, packet, id);
    }
    private void ReplayAuxiliary(ushort id, Entry entry)
    {
        var identity = (entry.Session, entry.ProgressSlot);
        foreach (var fact in auxiliary.Replay(entry.Visit.Scene, identity))
        {
            if (fact.Kind != WorldAuxKind.Grant)
            {
                var ledger = AuxiliaryWorld(entry, fact);
                if (!fact.IsDrop && (ledger == null || fact.Epoch != ledger.Epoch)) continue;
                if (ledger != null) fact.Epoch = ledger.Epoch;
            }
            SendAuxiliary(id, entry, fact);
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
        auxiliary.ClearScene(scene);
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
