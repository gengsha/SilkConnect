#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Diagnostics;
using SilkConnect.Combat;
namespace SilkConnect.Room;

internal sealed partial class RoomServer
{
    private ulong worldEpoch;
    private long nextWorldDeadlineCheck;
    private long nextWorldPoseFlush;
    private readonly Dictionary<(string Scene, SceneParticipant Owner, WorldCombatLedger Ledger, ulong Epoch, ulong Attempt),
        Dictionary<ulong, WorldPoseSample>> pendingWorldPoses = new();
    private readonly Dictionary<string, WorldCombatLedger> worlds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ulong Epoch, long Deadline)> worldReadyDeadlines = new(StringComparer.Ordinal);
    private readonly Dictionary<ushort, WorldCombatLedger> encounterWorlds = new();
    private readonly Dictionary<(string Scene, ushort Scope, ulong Entity), CombatPacket> worldFrames = new();
    private readonly Dictionary<(string Scene, ushort Scope, ulong Entity), (ulong Epoch, uint Life, uint Revision)> worldVisuals = new();
    private readonly Dictionary<(string Scene, ushort Scope, ulong Entity), (ulong Epoch, uint Life, uint Revision)> worldCheckpoints = new();
    private readonly HashSet<(string Scene, ushort Scope, ulong Entity, uint Life)> worldCurrencyDrops = new();
    private WorldCombatLedger FollowEncounterObjects(EncounterLedger encounter)
    {
        ushort scope = encounter.Definition.Id;
        if (!encounterWorlds.TryGetValue(scope, out var ledger)) encounterWorlds.Add(scope, ledger = new WorldCombatLedger(scope));
        ulong attempt = encounter.Snapshot?.Attempt ?? 0;
        if (ledger.Attempt != attempt)
            foreach (var key in new List<(string Scene, ushort Scope, ulong Entity)>(worldFrames.Keys))
                if (key.Scene == encounter.Definition.Scene && key.Scope == scope) { worldFrames.Remove(key); worldCheckpoints.Remove(key); worldVisuals.Remove(key); worldCurrencyDrops.RemoveWhere(drop => drop.Scene == key.Scene && drop.Scope == key.Scope && drop.Entity == key.Entity); }
        if (encounter.Epoch > ledger.Epoch) auxiliary.ExpireVisuals(encounter.Definition.Scene, scope, encounter.Epoch);
        ledger.FollowEncounter(encounter.Authority, encounter.Epoch, attempt, encounter.Ready);
        return ledger;
    }
    private void SendEncounterObjects(ushort id, Entry entry, EncounterLedger encounter) =>
        SendWorldBaseline(id, entry, FollowEncounterObjects(encounter));
    private void EnterWorld(ushort id, Entry entry)
    {
        string scene = entry.Visit.Scene;
        if (scene.Length == 0 || scene.StartsWith("Menu_", StringComparison.Ordinal)) return;
        if (!worlds.TryGetValue(scene, out var ledger)) worlds.Add(scene, ledger = new WorldCombatLedger(allocateEpoch: () => checked(++worldEpoch)));
        if (!ledger.Enter(Participant(id, entry))) return;
        if (!ledger.Ready && !worldReadyDeadlines.ContainsKey(scene)) StartWorldReadyDeadline(scene, ledger);
        SendWorldBaseline(id, entry, ledger);
    }
    private void LeaveWorld(string scene, SceneParticipant leaving)
    {
        if (!worlds.TryGetValue(scene, out var ledger) || !ledger.Leave(leaving)) return;
        if (ledger.Authority == null)
        {
            worlds.Remove(scene);
            worldReadyDeadlines.Remove(scene);
            foreach (var key in new List<(string Scene, ushort Scope, ulong Entity)>(worldFrames.Keys))
                if (key.Scene == scene && key.Scope == 0) { worldFrames.Remove(key); worldCheckpoints.Remove(key); worldVisuals.Remove(key); worldCurrencyDrops.RemoveWhere(drop => drop.Scene == key.Scene && drop.Scope == key.Scope && drop.Entity == key.Entity); }
            ClearAuxiliaryScene(scene);
            return;
        }
        StartWorldReadyDeadline(scene, ledger);
        BroadcastWorldBaseline(scene, ledger);
    }
    private void StartWorldReadyDeadline(string scene, WorldCombatLedger ledger) =>
        worldReadyDeadlines[scene] = (ledger.Epoch, Stopwatch.GetTimestamp() + 20 * Stopwatch.Frequency);

    private void FlushWorldReadyDeadlines()
    {
        if (worldReadyDeadlines.Count == 0) return;
        long now = Stopwatch.GetTimestamp();
        if (now < nextWorldDeadlineCheck) return;
        nextWorldDeadlineCheck = now + Stopwatch.Frequency;
        foreach (var pair in new List<KeyValuePair<string, (ulong Epoch, long Deadline)>>(worldReadyDeadlines))
        {
            if (pair.Value.Deadline > now) continue;
            if (!worlds.TryGetValue(pair.Key, out var ledger) || ledger.Ready || ledger.Epoch != pair.Value.Epoch)
            {
                worldReadyDeadlines.Remove(pair.Key);
                continue;
            }
            if (ledger.RotateUnreadyAuthority())
            {
                log($"[world-combat] authority timed out scene={pair.Key} epoch={pair.Value.Epoch}");
                BroadcastWorldBaseline(pair.Key, ledger);
            }
            StartWorldReadyDeadline(pair.Key, ledger);
        }
    }

    private void BroadcastWorldBaseline(string scene, WorldCombatLedger ledger)
    {
        auxiliary.ExpireVisuals(scene, ledger.ScopeId, ledger.Epoch);
        foreach (var recipient in entries)
            if (recipient.Value.Visit.Scene == scene) SendWorldBaseline(recipient.Key, recipient.Value, ledger);
    }
    private void SendWorldBaseline(ushort id, Entry entry, WorldCombatLedger ledger)
    {
        // Reliable collection order is the snapshot barrier. A successor cannot
        // become ready before receiving every retained incarnation.
        bool authority = ledger.Authority is { } owner && owner.Equals(Participant(id, entry));
        int live = 0, terminal = 0, sent = 0;
        long retainedBytes = 0, sentBytes = 0;
        foreach (var state in ledger.Snapshot())
        {
            var packet = WorldPacket(state);
            if (worldFrames.TryGetValue((entry.Visit.Scene, ledger.ScopeId, state.Id), out var pose)) CopyWorldPose(packet, pose);
            if (state.Life == EnemyLife.Alive) live++; else terminal++;
            retainedBytes += packet.NativeBytes + packet.PresentationBytes;
            // Encounter replicas consume pose and contact state. The authority
            // receives the retained native state before the readiness barrier.
            if (ledger.ScopeId != 0 && !authority) packet.ClearNative();
            if (SendOwnedWorld(id, entry, ledger, packet))
            {
                sent++;
                sentBytes += packet.NativeBytes + packet.PresentationBytes;
            }
        }
        SendOwnedWorld(id, entry, ledger, new CombatPacket { Kind = CombatKind.WorldBaseline, Authority = authority });
        if (TestRuntime.IsRoomTest)
            log($"[world-baseline] peer={id} scene={entry.Visit.Scene} scope={ledger.ScopeId} attempt={ledger.Attempt} epoch={ledger.Epoch} live={live} terminal={terminal} snapshots={sent} retainedPayloadBytes={retainedBytes} sentPayloadBytes={sentBytes}");
    }
    private static CombatPacket WorldPacket(WorldEntityState item) => new()
    {
        Kind = CombatKind.WorldSnapshot, Entity = item.Id, Lifecycle = item.Lifecycle, Revision = item.Revision,
        ObjectPath = item.Path, Prefab = item.Prefab, Spawned = item.Spawned, Hp = item.Hp, Life = item.Life
    };
    private static void CopyWorldPose(CombatPacket destination, CombatPacket source)
    {
        destination.X = source.X; destination.Y = source.Y; destination.VelocityX = source.VelocityX;
        destination.VelocityY = source.VelocityY; destination.Facing = source.Facing; destination.CopyPresentationFrom(source); destination.CopyNativeFrom(source);
        destination.ProjectileVisual = source.ProjectileVisual;
    }
    private void SendWorld(ushort id, Entry entry, WorldCombatLedger ledger, CombatPacket packet)
    {
        if (Api?.NetServer.IsStarted != true) return;
        // Never mutate a cached packet after enqueueing it for another recipient.
        var copy = WorldPacket(packet.WorldState);
        copy.Kind = packet.Kind; copy.PresentationPublisher = packet.PresentationPublisher;
        copy.Authority = packet.Authority; copy.RecoveryOnly = packet.RecoveryOnly; copy.Attacker = packet.Attacker; copy.AttackerConnection = packet.AttackerConnection;
        copy.AttackerVisit = packet.AttackerVisit; copy.AttackSequence = packet.AttackSequence; copy.Damage = packet.Damage;
        copy.Direction = packet.Direction; copy.SilkAllowed = packet.SilkAllowed; copy.NailAllowed = packet.NailAllowed; copy.ReaperAllowed = packet.ReaperAllowed; copy.CopyAttack(packet); CopyWorldPose(copy, packet);
        copy.WorldPoses = packet.WorldPoses;
        copy.DropX = packet.DropX; copy.DropY = packet.DropY; copy.DropZ = packet.DropZ;
        copy.DropSpeedMin = packet.DropSpeedMin; copy.DropSpeedMax = packet.DropSpeedMax;
        copy.DropAngleMin = packet.DropAngleMin; copy.DropAngleMax = packet.DropAngleMax;
        copy.SmallGeoCount = packet.SmallGeoCount; copy.MediumGeoCount = packet.MediumGeoCount;
        copy.LargeGeoCount = packet.LargeGeoCount; copy.LargeSmoothGeoCount = packet.LargeSmoothGeoCount;
        copy.ShellShardCount = packet.ShellShardCount; copy.DropGeoFlash = packet.DropGeoFlash; copy.DropShardFlash = packet.DropShardFlash;
        SendOwnedWorld(id, entry, ledger, copy);
    }
    // A baseline constructs one fresh snapshot per recipient. Transfer it directly
    // to SSMP without rebuilding its WorldEntityState and a second packet.
    private bool SendOwnedWorld(ushort id, Entry entry, WorldCombatLedger ledger, CombatPacket copy)
    {
        if (!CanSendTo(id)) return false;
        copy.Session = entry.Session; copy.Visit = entry.Visit.Visit; copy.Epoch = ledger.Epoch;
        copy.EncounterId = ledger.ScopeId; copy.Attempt = ledger.Attempt;
        return copy.RequiresChunk
            ? SafeSendChunk(copy.IsPose ? RoomMessage.CombatPose : RoomMessage.Combat, copy, id)
            : SafeSendCollection(copy.IsPose ? RoomMessage.CombatPose : RoomMessage.Combat, copy, id);
    }
    private void RelayWorld(ushort sender, Entry entry, WorldCombatLedger ledger, CombatPacket packet)
    {
        foreach (var recipient in entries)
            if (recipient.Key != sender && recipient.Value.Visit.Scene == entry.Visit.Scene)
                SendWorld(recipient.Key, recipient.Value, ledger, packet);
    }

    private void FlushWorldPoseBatches()
    {
        if (pendingWorldPoses.Count == 0) return;
        long now = Stopwatch.GetTimestamp();
        if (now < nextWorldPoseFlush) return;
        nextWorldPoseFlush = now + Stopwatch.Frequency / CombatPacket.WorldPoseBatchesPerSecond;
        foreach (var pair in pendingWorldPoses)
        {
            var (scene, owner, ledger, epoch, attempt) = pair.Key;
            if (epoch != ledger.Epoch || attempt != ledger.Attempt ||
                !entries.TryGetValue(owner.Player, out var entry) || entry.Visit.Scene != scene ||
                !Participant(owner.Player, entry).Equals(owner) || !ledger.Ready || !ledger.Owns(owner, epoch)) continue;
            if (ledger.ScopeId != 0 && (!encounters.TryGetValue(ledger.ScopeId, out var encounter) ||
                encounter.Epoch != ledger.Epoch || encounter.Snapshot?.Attempt != ledger.Attempt || !encounter.Ready)) continue;
            var batches = new WorldPoseBatchBuilder(pair.Value.Count, entry.Visit.Visit, epoch, ledger.ScopeId, attempt);
            foreach (var sample in pair.Value.Values)
            {
                if (!ledger.IsCurrentPose(sample.Entity, sample.Lifecycle, sample.Revision)) continue;
                if (batches.Add(sample) is { } full) RelayWorld(owner.Player, entry, ledger, full);
            }
            if (batches.Flush() is { } tail) RelayWorld(owner.Player, entry, ledger, tail);
        }
        pendingWorldPoses.Clear();
    }

    private void ReceiveWorld(ushort id, Entry entry, CombatPacket packet)
    {
        if (entry.Visit.Visit != packet.Visit) return;
        WorldCombatLedger? ledger;
        EncounterLedger? encounter = null;
        if (packet.EncounterId != 0)
        {
            if (!encounters.TryGetValue(packet.EncounterId, out encounter) || encounter.Definition.Scene != entry.Visit.Scene ||
                packet.Attempt != (encounter.Snapshot?.Attempt ?? 0)) return;
            ledger = FollowEncounterObjects(encounter);
        }
        else if (!worlds.TryGetValue(entry.Visit.Scene, out ledger)) return;
        if (packet.Epoch != ledger.Epoch) return;
        var member = Participant(id, entry);
        if (encounter != null && !encounter.HasEntered(member)) return;
        switch (packet.Kind)
        {
            case CombatKind.WorldReady when ledger.Acknowledge(member, packet.Epoch):
                if (ledger.ScopeId == 0) worldReadyDeadlines.Remove(entry.Visit.Scene);
                SendWorld(id, entry, ledger, new CombatPacket { Kind = CombatKind.WorldReady }); break;
            case CombatKind.WorldPublish:
                bool hadPrior = ledger.TryGet(packet.Entity, out var prior);
                if (packet.ObjectPath.Length > 1024 || packet.Prefab.Length > 256 || !packet.ValidPayloads ||
                    packet.Damage < 0 || packet.Damage > 100000000 || !ValidWorldPose(packet) || !ledger.Publish(member, packet.Epoch, packet.WorldState)) break;
                bool credited = rankBoss && encounter != null && hadPrior && prior.Lifecycle == packet.Lifecycle &&
                    packet.AttackerConnection != 0 && entries.TryGetValue(packet.Attacker, out var creditedAttacker) &&
                    creditedAttacker.Generation == packet.AttackerConnection && creditedAttacker.Visit.Scene == entry.Visit.Scene &&
                    creditedAttacker.Visit.Visit == packet.AttackerVisit && encounter.HasEntered(Participant(packet.Attacker, creditedAttacker)) &&
                    (packet.Attacker == id || creditedAttacker.Attacks.Contains(packet.AttackSequence)) &&
                    encounter.SettleDamage(new DamageFrom(packet.AttackerConnection, packet.AttackerVisit, packet.AttackSequence),
                        creditedAttacker.Name, Math.Min(packet.Damage, DamageRanking.HpDebit(prior.Hp, packet.Hp)), 0);
                RetainWorldFrame(entry.Visit.Scene, packet, packet.WorldState);
                foreach (var recipient in entries)
                    if (recipient.Value.Visit.Scene == entry.Visit.Scene)
                    {
                        if (recipient.Key != id)
                        {
                            var state = WorldPacket(packet.WorldState);
                            CopyWorldPose(state, packet);
                            if (ledger.ScopeId != 0) state.ClearNative();
                            SendWorld(recipient.Key, recipient.Value, ledger, state);
                        }
                        if (credited) UpdateRanking(recipient.Key, recipient.Value, encounter!.Definition.Id, changed: true);
                    }
                break;
            case CombatKind.WorldPose when RetainWorldPose(entry.Visit.Scene, ledger, member, packet):
                RelayWorld(id, entry, ledger, packet);
                break;
            case CombatKind.WorldPoseBatch when ledger.Ready && ledger.Owns(member, packet.Epoch) &&
                packet.Attempt == ledger.Attempt && packet.WorldPoses.Length is >= 1 and <= CombatPacket.MaxWorldPoses:
            {
                var route = (entry.Visit.Scene, member, ledger, packet.Epoch, packet.Attempt);
                pendingWorldPoses.TryGetValue(route, out var queued);
                // RetainWorldPose copies fields into the baseline. Only value samples escape this loop.
                var scratch = new CombatPacket();
                for (int i = 0; i < packet.WorldPoses.Length; i++)
                {
                    var pose = packet.ExpandWorldPose(i, scratch);
                    if (!RetainWorldPose(entry.Visit.Scene, ledger, member, pose)) continue;
                    if (queued == null) pendingWorldPoses.Add(route, queued = new Dictionary<ulong, WorldPoseSample>(packet.WorldPoses.Length));
                    queued[pose.Entity] = packet.WorldPoses.Span[i];
                }
                break;
            }
            case CombatKind.WorldVisual when ledger.Ready && ledger.Owns(member, packet.Epoch) && ledger.IsLive(packet.Entity, packet.Lifecycle):
                var visualKey = (entry.Visit.Scene, packet.EncounterId, packet.Entity);
                if (!ValidWorldPose(packet) || !packet.ValidPayloads || !packet.HasPresentation || packet.HasNativeState || packet.Revision == 0 ||
                    worldVisuals.TryGetValue(visualKey, out var lastVisual) && lastVisual.Epoch == packet.Epoch &&
                    lastVisual.Life == packet.Lifecycle && packet.Revision <= lastVisual.Revision) break;
                worldVisuals[visualKey] = (packet.Epoch, packet.Lifecycle, packet.Revision);
                if (worldFrames.TryGetValue(visualKey, out var visualFrame) && visualFrame.Lifecycle == packet.Lifecycle)
                {
                    // A newer compact pose may have overtaken a reliable visual update.
                    // Keep that newer position while accepting the reliable contact state.
                    if (ledger.AcceptPose(member, packet.Epoch, packet.Entity, packet.Lifecycle, packet.Revision))
                    {
                        visualFrame.X = packet.X; visualFrame.Y = packet.Y;
                        visualFrame.VelocityX = packet.VelocityX; visualFrame.VelocityY = packet.VelocityY;
                        visualFrame.Facing = packet.Facing;
                        // A newer full keyframe contains its own angle and alpha.
                        visualFrame.ProjectileVisual = null;
                    }
                    visualFrame.CopyPresentationFrom(packet);
                }
                RelayWorld(id, entry, ledger, packet);
                break;
            case CombatKind.WorldImpact or CombatKind.WorldDeathEffect when ledger.Ready && ledger.Owns(member, packet.Epoch) &&
                ledger.IsLive(packet.Entity, packet.Lifecycle) && AcceptCombatPresentation(entry, packet):
                foreach (var recipient in entries)
                    if (recipient.Key != id && recipient.Value.Visit.Scene == entry.Visit.Scene)
                        SendWorld(recipient.Key, recipient.Value, ledger, packet);
                break;
            case CombatKind.WorldCurrencyDrop when ledger.Ready && ledger.Owns(member, packet.Epoch) &&
                packet.Lifecycle != 0 && ValidCurrencyDrop(packet):
                if (!ledger.TryGet(packet.Entity, out var currencyState) || currencyState.Lifecycle != packet.Lifecycle ||
                    !worldCurrencyDrops.Add((entry.Visit.Scene, ledger.ScopeId, packet.Entity, packet.Lifecycle))) break;
                foreach (var recipient in entries)
                    if (recipient.Key != id && recipient.Value.Visit.Scene == entry.Visit.Scene)
                        SendWorld(recipient.Key, recipient.Value, ledger, packet);
                break;
            case CombatKind.WorldAudio when ledger.Ready && ledger.Owns(member, packet.Epoch) && ledger.IsLive(packet.Entity, packet.Lifecycle):
                if (packet.Revision == 0 || packet.HasNativeState || packet.HasPresentation || !ValidWorldAudioPose(packet) ||
                    !NativeCombatActions.ValidAudio(packet)) break;
                RelayWorld(id, entry, ledger, packet);
                break;
            case CombatKind.WorldCheckpoint when ledger.Ready && ledger.Owns(member, packet.Epoch) && ledger.IsLive(packet.Entity, packet.Lifecycle):
                var checkpointKey = (entry.Visit.Scene, packet.EncounterId, packet.Entity);
                if (!packet.ValidPayloads || !packet.HasNativeState || packet.Revision == 0 ||
                    packet.RecoveryOnly && ledger.ScopeId != 0 ||
                    worldCheckpoints.TryGetValue(checkpointKey, out var lastCheckpoint) && lastCheckpoint.Epoch == packet.Epoch && lastCheckpoint.Life == packet.Lifecycle && packet.Revision <= lastCheckpoint.Revision) break;
                if (!worldFrames.TryGetValue(checkpointKey, out var checkpointFrame) || checkpointFrame.Lifecycle != packet.Lifecycle) break;
                bool hadCheckpoint = checkpointFrame.HasNativeState;
                worldCheckpoints[checkpointKey] = (packet.Epoch, packet.Lifecycle, packet.Revision);
                checkpointFrame.CopyNativeFrom(packet);
                // Server retains every checkpoint in worldFrames and delivers the latest
                // native state through SendWorldBaseline on join or handoff. Relay only
                // the initial checkpoint per lifecycle in scope 0 so existing replicas
                // confirm recovery readiness without steady-state checkpoint floods.
                if (ledger.ScopeId == 0 && !hadCheckpoint) RelayWorld(id, entry, ledger, packet);
                break;
            case CombatKind.WorldHitRequest when ledger.IsLive(packet.Entity, packet.Lifecycle) && ValidAttackMetadata(packet) &&
                IsFinite(packet.Direction) && ledger.Authority is { } authority && authority.Player != id && entries.TryGetValue(authority.Player, out var host):
                if (!entry.Attacks.TryAccept(packet.AttackSequence)) break;
                packet.Kind = CombatKind.WorldHit; packet.Attacker = id; packet.AttackerConnection = entry.Generation;
                packet.AttackerVisit = entry.Visit.Visit;
                if (hitReceipts.Add(packet.Receipt, packet)) SendWorld(authority.Player, host, ledger, packet);
                break;
            case CombatKind.WorldHitResult when ledger.Ready && ledger.Owns(member, packet.Epoch):
                if (TakeHitReceipt(packet, entry.Visit.Scene, out var attacker)) SendWorld(packet.Attacker, attacker, ledger, packet);
                break;
        }
    }
    private bool RetainWorldPose(string scene, WorldCombatLedger ledger, SceneParticipant member, CombatPacket pose)
    {
        if (!ledger.Ready || !ValidWorldPose(pose) || !pose.ValidPayloads || pose.HasNativeState ||
            !ledger.TryGet(pose.Entity, out var state) ||
            pose.ProjectileVisual is { } visual && !ProjectileVisualRules.Allowed(state.Spawned,
                CombatCatalog.IsBlueAngelHeatseeker(scene, state.Prefab), ledger.ScopeId, visual.Angle, visual.Alpha) ||
            !ledger.AcceptPose(member, pose.Epoch, pose.Entity, pose.Lifecycle, pose.Revision)) return false;
        RetainWorldFrame(scene, pose, state);
        return true;
    }
    private static bool ValidWorldPose(CombatPacket packet) => IsFinite(packet.X) && IsFinite(packet.Y) &&
        IsFinite(packet.VelocityX) && IsFinite(packet.VelocityY) && Math.Abs(packet.X) < 65536 && Math.Abs(packet.Y) < 65536 &&
        Math.Abs(packet.VelocityX) < 10000 && Math.Abs(packet.VelocityY) < 10000 && Math.Abs(packet.Facing) == 1;
    private static bool ValidWorldAudioPose(CombatPacket packet) => IsFinite(packet.X) && IsFinite(packet.Y) &&
        Math.Abs(packet.X) < 65536 && Math.Abs(packet.Y) < 65536;
    private static bool ValidCurrencyDrop(CombatPacket packet)
    {
        if (packet.SmallGeoCount < 0 || packet.MediumGeoCount < 0 || packet.LargeGeoCount < 0 ||
            packet.LargeSmoothGeoCount < 0 || packet.ShellShardCount < 0 ||
            packet.SmallGeoCount + packet.MediumGeoCount + packet.LargeGeoCount + packet.LargeSmoothGeoCount + packet.ShellShardCount == 0 ||
            packet.SmallGeoCount > 1000 || packet.MediumGeoCount > 1000 || packet.LargeGeoCount > 1000 ||
            packet.LargeSmoothGeoCount > 1000 || packet.ShellShardCount > 1000 ||
            !IsFinite(packet.DropX) || !IsFinite(packet.DropY) || !IsFinite(packet.DropZ) ||
            !IsFinite(packet.DropSpeedMin) || !IsFinite(packet.DropSpeedMax) ||
            !IsFinite(packet.DropAngleMin) || !IsFinite(packet.DropAngleMax)) return false;
        return Math.Abs(packet.DropX) < 65536 && Math.Abs(packet.DropY) < 65536 && Math.Abs(packet.DropZ) < 65536 &&
            packet.DropSpeedMin is >= 0 and <= 10000 && packet.DropSpeedMax is >= 0 and <= 10000 &&
            packet.DropAngleMin is >= -3600 and <= 3600 && packet.DropAngleMax is >= -3600 and <= 3600;
    }
    private void RetainWorldFrame(string scene, CombatPacket packet, WorldEntityState state)
    {
        // Compact poses omit reliable identity/HP. Retain those from the ledger,
        // so a later baseline never inherits empty paths or zero HP from a pose.
        var key = (scene, packet.EncounterId, packet.Entity);
        if (packet.Kind == CombatKind.WorldPose && worldFrames.TryGetValue(key, out var cached) && cached.Lifecycle == packet.Lifecycle)
        {
            // The cache is owned by the server gate. SendWorld copies it before handing anything to SSMP.
            cached.X = packet.X; cached.Y = packet.Y;
            cached.VelocityX = packet.VelocityX; cached.VelocityY = packet.VelocityY;
            cached.Facing = packet.Facing;
            if (packet.ProjectileVisual.HasValue) cached.ProjectileVisual = packet.ProjectileVisual;
            if (packet.HasPresentation) cached.CopyPresentationFrom(packet);
            return;
        }
        var retained = WorldPacket(state);
        worldFrames.TryGetValue(key, out var prior);
        WorldFrameRetention.Capture(retained, packet, prior);
        if (prior == null || prior.Lifecycle != packet.Lifecycle || state.Life != EnemyLife.Alive)
        {
            worldCheckpoints.Remove(key);
            worldVisuals.Remove(key);
        }
        worldFrames[key] = retained;
    }
    private static bool ValidAttackMetadata(CombatPacket packet) => packet.Damage is >= 0 and <= 100000 && packet.Lifecycle != 0 && packet.HitData.Length <= 8192 &&
        packet.SilkGeneration <= (byte)HitSilkGeneration.None && Enum.IsDefined(typeof(AttackTypes), packet.AttackType) &&
        (packet.SpecialType & ~1023) == 0 && NativeHitMetadata.Valid(packet);
}
#endif
