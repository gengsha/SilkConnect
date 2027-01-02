#if WITH_SSMP
// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// HollowConnect/CoopServerAddon.cs (rescue, boss victory settlement, boss-room failure,
// personal return, anchor relocation, and party-wipe barrier).

using System;
using System.Collections.Generic;
using SSMP.Api.Server;
using SSMP.Api.Server.Networking;
using SSMP.Networking.Packet.Data;

namespace SilkConnect.Rescue;

internal sealed class RescueServer : ServerAddon
{
    private sealed class BossSettlement
    {
        internal string Scene = "";
        internal Dictionary<ushort, uint> Visits = new();
        internal double Expires;
    }

    private readonly Action<string> log;
    private readonly Func<RescueSettings> readSettings;
    private readonly RescueServerQueue queue = new();
    private readonly List<Action> drainBatch = new(64);
    private readonly List<uint> completedSettlements = new(4);
    private readonly Dictionary<uint, BossSettlement> bossSettlements = new();
    private readonly Dictionary<ushort, uint> lastBossReport = new();
    private readonly Func<ushort, string, bool> occupiesBossScene;
    private readonly Func<string, bool> hasExternalBossOccupant;

    private IServerApi? api;
    private IServerAddonNetworkSender<RescueChannel>? sender;
    private RescueParty party = new();
    private BossVictoryRecovery bossVictories = new();
    private RescueSettings activeSettings = RescueSettings.Default;
    private double nextRoster;

    private static readonly DateTime EpochUtc = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static double Now => (DateTime.UtcNow - EpochUtc).TotalSeconds;

    internal RescueServer(Action<string> log, Func<RescueSettings> readSettings)
    {
        this.log = log;
        this.readSettings = readSettings;
        occupiesBossScene = OccupiesBossScene;
        hasExternalBossOccupant = HasExternalBossOccupant;
    }

    protected override string Name => RescuePacket.AddonId;
    protected override string Version => RescuePacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    internal RescueSettings ActiveSettings => activeSettings;
    internal bool IsRunning => api?.NetServer.IsStarted == true;
    internal uint CurrentRound => party.Round;
    internal bool IsResetting => party.Resetting;

    public override void Initialize(IServerApi serverApi)
    {
        api = serverApi;
        sender = serverApi.NetServer.GetNetworkSender<RescueChannel>(this);
        var receiver = serverApi.NetServer.GetNetworkReceiver<RescueChannel>(this, id => id switch
        {
            RescueChannel.Presence => new RescuePacket(),
            _ => new PacketDataCollection<RescuePacket>()
        });
        receiver.RegisterPacketHandler<RescuePacket>(RescueChannel.Presence, (id, packet) => Enqueue(() => Receive(id, packet)));
        receiver.RegisterPacketHandler<RescuePacket>(RescueChannel.Event, (id, packet) => Enqueue(() => Receive(id, packet)));
        serverApi.ServerManager.PlayerDisconnectEvent += player =>
        {
            if (player != null) Enqueue(() => Leave(player.Id));
        };
        serverApi.ServerManager.ServerShutdownEvent += queue.MarkShutdown;
        log("[rescue] server.ready");
    }

    /// <summary>
    /// Test-only room option update (callable only when TestRuntime.IsRoomTest).
    /// Applies updated host settings and broadcasts updated Welcome rules to current room members.
    /// </summary>
    internal void ApplyTestSettings(RescueSettings settings)
    {
        if (!TestRuntime.IsRoomTest || !IsRunning) return;
        Enqueue(() =>
        {
            activeSettings = settings;
            party.RescueEnabled = settings.RescueEnabled;
            party.RescueLimit = settings.RescueLimit;
            party.SpectateAfterExhaustion = settings.SpectateAfterExhaustion;
            log($"[rescue] server.settings enabled={settings.RescueEnabled} limit={settings.RescueLimit} boss={settings.BossVictoryRescue} spectate={settings.SpectateAfterExhaustion} entry={settings.EntryProtection}");
            foreach (var member in party.Members.Values)
            {
                SendWelcome(member);
                SendRescueStatus(member);
            }
        });
    }

    private void Enqueue(Action action) => queue.Enqueue(action);

    private void ResetSessionState()
    {
        party = new RescueParty();
        bossVictories.Clear();
        bossSettlements.Clear();
        lastBossReport.Clear();
        nextRoster = 0;
    }

    private void BeginFreshSession()
    {
        party = new RescueParty();
        bossVictories = new BossVictoryRecovery();
        bossSettlements.Clear();
        lastBossReport.Clear();
        nextRoster = 0;

        activeSettings = readSettings();
        party.RescueEnabled = activeSettings.RescueEnabled;
        party.RescueLimit = activeSettings.RescueLimit;
        party.SpectateAfterExhaustion = activeSettings.SpectateAfterExhaustion;
        log($"[rescue] server.started session={party.Session} enabled={activeSettings.RescueEnabled} limit={activeSettings.RescueLimit} boss={activeSettings.BossVictoryRescue} spectate={activeSettings.SpectateAfterExhaustion} entry={activeSettings.EntryProtection}");
    }

    internal void Tick()
    {
        if (api == null || sender == null) return;
        bool started = api.NetServer.IsStarted;
        queue.SyncLifecycle(started, out bool needsStartReset, out bool needsStopReset);
        if (needsStopReset)
        {
            ResetSessionState();
            return;
        }
        if (!started) return;
        if (needsStartReset) BeginFreshSession();

        // Exact HC server tick ordering:
        // 1. Process all pending packets and disconnects for the active session generation
        int drained = queue.DrainCurrent(drainBatch, 2048);
        if (drained > 0)
        {
            try
            {
                for (int i = 0; i < drained; i++)
                {
                    if (!api.NetServer.IsStarted) break;
                    try { drainBatch[i](); }
                    catch (Exception ex) { log($"[rescue] warning: server packet error: {ex}"); }
                }
            }
            finally { drainBatch.Clear(); }
            if (!api.NetServer.IsStarted) return;
        }

        // 2. Flush boss victory settlements before evaluating wipe / room failure
        if (bossSettlements.Count > 0)
        {
            try { FlushBossSettlements(); }
            catch (Exception ex) { log($"[rescue] warning: server boss-settlement error: {ex}"); }
        }

        // 3. Evaluate whole-party wipe
        try { EvaluateWipe(); }
        catch (Exception ex) { log($"[rescue] warning: server wipe error: {ex}"); }

        // 4. Evaluate boss-room failure (defeated occupants return; outsiders untouched)
        try { EvaluateBossRooms(); }
        catch (Exception ex) { log($"[rescue] warning: server boss-rooms error: {ex}"); }

        // 5. Evaluate Wipe -> Ready -> Release barrier
        try { EvaluateRelease(); }
        catch (Exception ex) { log($"[rescue] warning: server release error: {ex}"); }

        // 6. Broadcast unreliable roster snapshot (10 Hz)
        try { BroadcastRoster(); }
        catch (Exception ex) { log($"[rescue] warning: server roster error: {ex}"); }
    }

    private void EvaluateWipe()
    {
        if (!(activeSettings.RescueEnabled || party.SpectateAfterExhaustion) || !party.BeginWipe()) return;
        bossVictories.Clear();
        bossSettlements.Clear();
        log($"[rescue] server.wipe round={party.Round} members={party.Members.Count}");
        Broadcast(new RescuePacket { Kind = RescueKind.Wipe });
    }

    private void EvaluateBossRooms()
    {
        var failedMembers = party.FailBossRooms(occupiesBossScene, hasExternalBossOccupant);
        for (int i = 0; i < failedMembers.Length; i++)
        {
            var failed = failedMembers[i];
            log($"[rescue] server.bossFailed player={failed.Id} scene={failed.Scene} return={failed.ReturnScene}");
            SendReturning(failed, "boss-failed");
        }
    }

    private void EvaluateRelease()
    {
        if (!party.TryRelease()) return;
        log($"[rescue] server.release round={party.Round} members={party.Members.Count}");
        Broadcast(new RescuePacket { Kind = RescueKind.Release });
    }

    private void BroadcastRoster()
    {
        double now = Now;
        if (now < nextRoster) return;
        nextRoster = now + 0.1;
        foreach (var m in party.Members.Values)
        {
            Broadcast(new RescuePacket
            {
                Kind = RescueKind.Roster,
                Id = m.Id,
                Serial = m.Sequence,
                Aux = m.LifeVersion,
                Visit = m.Visit,
                Target = (ushort)Math.Min(65535u, m.DownSerial),
                Value = (int)m.Life,
                Flag = now - m.Seen < RescueParty.FreshnessSeconds,
                Name = m.Name,
                Scene = m.Scene,
                Key = m.DownSerial == 0 ? "" : m.DownSerial.ToString(),
                X = m.X,
                Y = m.Y
            });
        }
    }

    private bool OccupiesBossScene(ushort memberId, string scene)
    {
        if (api?.ServerManager.GetPlayer(memberId) is { CurrentScene: { Length: > 0 } nativeScene })
            return GameManager.GetBaseSceneName(nativeScene) == scene;
        return party.Members.TryGetValue(memberId, out var member) && member.Scene == scene;
    }

    private bool HasExternalBossOccupant(string scene)
    {
        if (api == null) return false;
        foreach (var player in api.ServerManager.Players)
        {
            if (player == null || party.Members.ContainsKey(player.Id)) continue;
            if (!string.IsNullOrEmpty(player.CurrentScene) &&
                GameManager.GetBaseSceneName(player.CurrentScene) == scene)
                return true;
        }
        return false;
    }

    private void FlushBossSettlements()
    {
        if (bossSettlements.Count == 0) return;
        double now = Now;
        completedSettlements.Clear();
        foreach (var pair in bossSettlements)
        {
            uint token = pair.Key;
            var settlement = pair.Value;
            bool waiting = false;
            if (now < settlement.Expires)
            {
                foreach (var p in settlement.Visits)
                {
                    if (!bossVictories.IsSettled(token, p.Key) &&
                        party.Members.TryGetValue(p.Key, out var occupant) &&
                        occupant.Life is not (RescueLife.Returning or RescueLife.Resetting) &&
                        occupant.Scene == settlement.Scene &&
                        occupant.Visit == p.Value)
                    {
                        waiting = true;
                        break;
                    }
                }
            }
            if (!waiting) completedSettlements.Add(token);
        }

        for (int i = 0; i < completedSettlements.Count; i++)
        {
            uint token = completedSettlements[i];
            if (!bossSettlements.TryGetValue(token, out var settlement)) continue;
            bossSettlements.Remove(token);
            foreach (var participant in settlement.Visits)
            {
                Send(participant.Key, new RescuePacket
                {
                    Kind = RescueKind.BossSettlementReady,
                    Target = participant.Key,
                    Serial = token,
                    Aux = participant.Value,
                    Scene = settlement.Scene
                });
            }
        }
        completedSettlements.Clear();
    }

    private void Receive(ushort id, RescuePacket m)
    {
        if (api == null) return;
        var player = api.ServerManager.GetPlayer(id);
        if (player == null) return;

        if (m.Kind == RescueKind.Hello)
        {
            // SSMP's persisted credential survives display-name changes. Keep only
            // its hash in this room's in-memory budget ledger.
            string? identity = null;
            if (player.AuthKey is { Length: 56 } credential)
            {
                using var hash = System.Security.Cryptography.SHA256.Create();
                identity = Convert.ToBase64String(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(credential.ToUpperInvariant())));
            }
            party.Join(id, player.Username, identity);
            var joined = party.Members[id];
            SendWelcome(joined);
            SendRescueStatus(joined);
            if (party.Resetting)
                Send(id, new RescuePacket { Kind = RescueKind.Wipe });
            log($"[rescue] server.hello player={id} name=\"{player.Username}\" round={party.Round} used={joined.RescuesUsed}/{party.RescueLimit}");
            return;
        }

        if (m.Session != party.Session || !party.Members.TryGetValue(id, out var member)) return;
        if (m.Round != party.Round)
        {
            if (TestRuntime.IsRoomTest && m.IsReliable)
                log($"[rescue] server.staleRejected player={id} kind={m.Kind} packetRound={m.Round} activeRound={party.Round}");
            return;
        }

        bool sameNativeScene = !string.IsNullOrEmpty(player.CurrentScene) &&
            !string.IsNullOrEmpty(m.Scene) && GameManager.GetBaseSceneName(player.CurrentScene) == m.Scene;
        switch (m.Kind)
        {
            case RescueKind.Presence:
                if (!sameNativeScene) break;
                if (party.Presence(id, m.Round, m.Serial, m.Scene, m.Visit, m.X, m.Y, m.Flag, Now, (m.Aux & 1u) != 0))
                {
                    if (!RescueParty.IsDefeated(member.Life) && member.Life != RescueLife.Returning &&
                        !party.Resetting && RescueParty.ValidCheckpoint(m.Key, m.Name, m.Value))
                    {
                        member.CheckpointScene = m.Key;
                        member.CheckpointMarker = m.Name;
                        member.CheckpointRespawnType = m.Value;
                    }
                }
                break;

            case RescueKind.Down:
            {
                double now = Now;
                if (!sameNativeScene)
                {
                    log($"[rescue] server.downRejected player={id} serial={m.Serial} reason=scene-mismatch packetScene={m.Scene} nativeScene={player.CurrentScene}");
                    break;
                }
                if (!(activeSettings.RescueEnabled || party.SpectateAfterExhaustion))
                {
                    log($"[rescue] server.downRejected player={id} serial={m.Serial} reason=rescue-disabled");
                    break;
                }
                if (!RescueParty.MatchesDownPresence(member, m.Scene, m.Visit, m.X, m.Y, now))
                {
                    log($"[rescue] server.downRejected player={id} serial={m.Serial} reason=presence-mismatch scene={m.Scene} visit={m.Visit} memberScene={member.Scene} memberVisit={member.Visit} seq={member.Sequence} age={now - member.Seen:F2}s pos=({m.X:F2},{m.Y:F2}) memberPos=({member.X:F2},{member.Y:F2})");
                    break;
                }
                if (player.Position is { } observed && !RescueParty.InAnchorRange(observed.X, observed.Y, m.X, m.Y))
                {
                    log($"[rescue] server.downRejected player={id} serial={m.Serial} reason=observed-pos-range pos=({m.X:F2},{m.Y:F2}) observed=({observed.X:F2},{observed.Y:F2})");
                    break;
                }
                if (!RescueParty.ValidCheckpoint(m.Key, m.Name, m.Value))
                {
                    log($"[rescue] server.downRejected player={id} serial={m.Serial} reason=invalid-checkpoint cpScene={m.Key} cpMarker={m.Name} cpType={m.Value}");
                    break;
                }
                if (!party.Down(id, m.Round, m.Serial, m.Scene, m.Visit, m.X, m.Y, now, m.Flag))
                {
                    if (m.Serial > member.DownSerial)
                        log($"[rescue] server.downRejected player={id} serial={m.Serial} reason=party-state life={member.Life} curSerial={member.DownSerial} resetting={party.Resetting}");
                    break;
                }

                member.CheckpointScene = m.Key;
                member.CheckpointMarker = m.Name;
                member.CheckpointRespawnType = m.Value;
                log($"[rescue] server.down player={id} serial={m.Serial} scene={member.Scene} life={member.Life} pos=({member.X:F2},{member.Y:F2}) boss={member.InBossBattle}");
                Broadcast(new RescuePacket
                {
                    Kind = RescueKind.Down,
                    Id = id,
                    Serial = m.Serial,
                    Aux = member.LifeVersion,
                    Visit = member.Visit,
                    Value = (int)member.Life,
                    Name = member.Name,
                    Scene = member.Scene,
                    X = member.X,
                    Y = member.Y
                });
                SendRescueStatus(member);
                if (party.ReturnWithoutRescue(id))
                {
                    log($"[rescue] server.returnWithoutRescue player={id} used={member.RescuesUsed}/{party.RescueLimit}");
                    SendReturning(member, "exhausted");
                }
                break;
            }

            case RescueKind.CocoonHit:
                if (!activeSettings.RescueEnabled || !sameNativeScene || m.Scene != member.Scene ||
                    api.ServerManager.GetPlayer(m.Target) is not { CurrentScene: { Length: > 0 } targetScene } ||
                    GameManager.GetBaseSceneName(targetScene) != m.Scene)
                {
                    log($"[rescue] server.cocoonRejected rescuer={id} target={m.Target} serial={m.Serial} reason=disabled-or-scene");
                    break;
                }
                int hits = party.HitCocoon(id, m.Target, m.Round, m.Serial, m.Visit, m.Aux, Now);
                if (hits == 1)
                {
                    var struck = party.Members[m.Target];
                    log($"[rescue] server.cocoonStruck rescuer={id} target={m.Target} serial={m.Serial}");
                    Broadcast(new RescuePacket
                    {
                        Kind = RescueKind.CocoonStruck,
                        Id = m.Target,
                        Target = id,
                        Serial = m.Serial,
                        Aux = struck.LifeVersion,
                        Scene = struck.Scene,
                        X = struck.X,
                        Y = struck.Y
                    });
                }
                else if (hits == RescueParty.CocoonHitsToBreak)
                {
                    var revived = party.Members[m.Target];
                    log($"[rescue] server.revived rescuer={id} target={m.Target} serial={m.Serial} used={revived.RescuesUsed}/{party.RescueLimit} lifeVersion={revived.LifeVersion}");
                    Broadcast(new RescuePacket
                    {
                        Kind = RescueKind.Revived,
                        Id = m.Target,
                        Target = id,
                        Serial = m.Serial,
                        Aux = revived.LifeVersion,
                        Scene = revived.Scene,
                        X = revived.X,
                        Y = revived.Y
                    });
                    SendRescueStatus(revived);
                }
                else
                {
                    party.Members.TryGetValue(m.Target, out var downed);
                    log($"[rescue] server.cocoonRejected rescuer={id} target={m.Target} serial={m.Serial}/{downed?.DownSerial} life={member.Life}/{downed?.Life} visit={m.Visit}/{member.Visit} seq={m.Aux}/{member.LastCocoonHitSequence} from=({member.X:F2},{member.Y:F2}) to=({downed?.X:F2},{downed?.Y:F2})");
                }
                break;

            case RescueKind.RescueAnchorRequest:
                if (activeSettings.RescueEnabled && sameNativeScene &&
                    party.MoveRescueAnchor(id, m.Round, m.Serial, m.Aux, m.Scene, m.X, m.Y, Now))
                {
                    log($"[rescue] server.anchorMoved player={id} serial={member.DownSerial} rev={member.RescueAnchorSerial} pos=({member.X:F2},{member.Y:F2})");
                    Broadcast(new RescuePacket
                    {
                        Kind = RescueKind.RescueAnchor,
                        Id = id,
                        Serial = member.DownSerial,
                        Aux = member.LifeVersion,
                        Value = (int)member.RescueAnchorSerial,
                        Scene = member.Scene,
                        X = member.X,
                        Y = member.Y
                    });
                }
                else if (m.Aux > 0 && m.Aux <= int.MaxValue)
                {
                    Send(id, new RescuePacket
                    {
                        Kind = RescueKind.RescueAnchor,
                        Id = id,
                        Serial = m.Serial,
                        Value = -(int)m.Aux,
                        Scene = m.Scene
                    });
                }
                break;

            case RescueKind.RescueUnavailable:
                if (party.ReturnUnsafeRescue(id, m.Round, m.Serial, m.Aux, m.Scene))
                {
                    log($"[rescue] server.unsafeRescue player={id} serial={m.Serial} acceptedVersion={m.Aux}");
                    SendReturning(member, "unsafe-rescue");
                }
                break;

            case RescueKind.SpectateRequest:
                if (party.GiveUpOrSpectate(id, m.Round, m.Serial, m.Scene))
                {
                    if (member.Life == RescueLife.Spectating)
                    {
                        log($"[rescue] server.spectating player={id} serial={m.Serial} scene={member.Scene}");
                        Broadcast(new RescuePacket
                        {
                            Kind = RescueKind.Spectating,
                            Id = id,
                            Serial = m.Serial,
                            Aux = member.LifeVersion,
                            Scene = member.Scene
                        });
                    }
                    else
                    {
                        log($"[rescue] server.giveUpFallback player={id} serial={m.Serial}");
                        SendReturning(member, "give-up-no-spectator-target");
                    }
                }
                else
                {
                    Send(id, new RescuePacket { Kind = RescueKind.GiveUpDenied, Id = id, Serial = m.Serial });
                }
                break;

            case RescueKind.GiveUpRequest:
            {
                bool validCheckpoint = RescueParty.ValidCheckpoint(m.Scene, m.Key, m.Value);
                if (validCheckpoint && RescueParty.IsDefeated(member.Life) && member.DownSerial == m.Serial)
                {
                    member.CheckpointScene = m.Scene;
                    member.CheckpointMarker = m.Key;
                    member.CheckpointRespawnType = m.Value;
                }
                if ((activeSettings.RescueEnabled || party.SpectateAfterExhaustion) &&
                    validCheckpoint && party.GiveUp(id, m.Round, m.Serial))
                {
                    log($"[rescue] server.giveUp player={id} serial={m.Serial} return={member.ReturnScene}");
                    SendReturning(member, "give-up");
                }
                else
                {
                    Send(id, new RescuePacket { Kind = RescueKind.GiveUpDenied, Id = id, Serial = m.Serial });
                }
                break;
            }

            case RescueKind.BenchReady:
                if (party.FinishReturn(id, m.Round, m.Serial, m.Aux, m.Scene, m.Visit, m.X, m.Y, Now))
                {
                    log($"[rescue] server.returned player={id} serial={m.Serial} scene={member.Scene}");
                    Broadcast(new RescuePacket
                    {
                        Kind = RescueKind.Returned,
                        Id = id,
                        Serial = m.Serial,
                        Aux = member.LifeVersion,
                        Visit = member.Visit,
                        Scene = member.Scene,
                        X = member.X,
                        Y = member.Y
                    });
                }
                break;

            case RescueKind.Ready:
                if (party.Ready(id, m.Round, m.Scene, m.Visit))
                    log($"[rescue] server.readyMember player={id} round={party.Round} scene={m.Scene}");
                break;

            case RescueKind.BenchRest:
                if (party.Rest(id, m.Round, m.Serial, m.Scene))
                {
                    log($"[rescue] server.benchRest player={id} serial={m.Serial} scene={m.Scene}");
                    SendRescueStatus(member);
                    var benchRevived = party.ReviveExhaustedSpectatorsOnBenchRest(id, m.Round, Now);
                    foreach (var revived in benchRevived)
                    {
                        log($"[rescue] server.benchRevived rester={id} target={revived.Id} serial={revived.DownSerial} scene={revived.Scene} pos=({revived.X:F2},{revived.Y:F2}) lifeVersion={revived.LifeVersion}");
                        Broadcast(new RescuePacket
                        {
                            Kind = RescueKind.BenchRevived,
                            Id = revived.Id,
                            Target = id,
                            Serial = revived.DownSerial,
                            Aux = revived.LifeVersion,
                            Scene = revived.Scene,
                            X = revived.X,
                            Y = revived.Y,
                            Name = member.Name
                        });
                        SendRescueStatus(revived);
                    }
                }
                break;

            case RescueKind.BossDefeated:
                if (!(activeSettings.RescueEnabled && activeSettings.BossVictoryRescue || party.SpectateAfterExhaustion) ||
                    party.Resetting || m.Serial == 0 ||
                    (lastBossReport.TryGetValue(id, out var prevReport) && m.Serial <= prevReport) ||
                    member.Life is not (RescueLife.Alive or RescueLife.Loading) ||
                    member.Scene != m.Scene || member.Visit != m.Visit)
                    break;

                lastBossReport[id] = m.Serial;
                var visits = new Dictionary<ushort, uint>();
                foreach (var participant in party.Members.Values)
                {
                    if (participant.Life is RescueLife.Returning or RescueLife.Resetting) continue;
                    if (participant.Scene == m.Scene && participant.Visit != 0)
                        visits[participant.Id] = participant.Visit;
                }

                uint token = bossVictories.Open(party.Round, m.Scene, visits, Now);
                if (token != 0)
                {
                    bossSettlements[token] = new BossSettlement
                    {
                        Scene = m.Scene,
                        Visits = new Dictionary<ushort, uint>(visits),
                        Expires = Now + BossVictoryRecovery.SettlementTtlSeconds
                    };
                    log($"[rescue] server.bossVictoryOpened token={token} reporter={id} scene={m.Scene} participants={visits.Count}");
                    foreach (var participant in visits)
                    {
                        Send(participant.Key, new RescuePacket
                        {
                            Kind = RescueKind.BossVictory,
                            Target = participant.Key,
                            Serial = token,
                            Aux = participant.Value,
                            Scene = m.Scene
                        });
                    }
                }
                break;

            case RescueKind.BossRecoveryRequest:
            {
                if (member.Scene != m.Scene || member.Visit != m.Visit) break;
                if (m.Flag)
                {
                    if (member.Life is RescueLife.Alive or RescueLife.Loading ||
                        !(activeSettings.RescueEnabled && activeSettings.BossVictoryRescue ||
                          (party.SpectateAfterExhaustion && member.Life == RescueLife.Spectating)))
                    {
                        bossVictories.Acknowledge(m.Round, m.Aux, id, m.Scene, m.Visit, Now);
                    }
                    break;
                }

                if ((activeSettings.RescueEnabled && activeSettings.BossVictoryRescue ||
                     (party.SpectateAfterExhaustion && member.Life == RescueLife.Spectating)) &&
                    bossVictories.Revive(party, id, m.Round, m.Aux, m.Serial, m.Scene, m.Visit, Now, out ushort survivor,
                        (peerId, expectedVisit) => party.Members.TryGetValue(peerId, out var p) &&
                            p.Scene == m.Scene && p.Visit == expectedVisit))
                {
                    log($"[rescue] server.bossRevived player={id} survivor={survivor} token={m.Aux} serial={m.Serial} pos=({member.X:F2},{member.Y:F2}) used={member.RescuesUsed}");
                    Broadcast(new RescuePacket
                    {
                        Kind = RescueKind.BossRevived,
                        Id = id,
                        Target = survivor,
                        Serial = m.Serial,
                        Aux = member.LifeVersion,
                        Scene = member.Scene,
                        X = member.X,
                        Y = member.Y
                    });
                    SendRescueStatus(member);
                }
                break;
            }
        }
    }

    private void Leave(ushort id)
    {
        party.Leave(id);
        lastBossReport.Remove(id);
        bossVictories.RemoveParticipant(id);
        if (bossSettlements.Count > 0)
        {
            completedSettlements.Clear();
            foreach (var pair in bossSettlements)
            {
                pair.Value.Visits.Remove(id);
                if (pair.Value.Visits.Count == 0) completedSettlements.Add(pair.Key);
            }
            for (int i = 0; i < completedSettlements.Count; i++)
                bossSettlements.Remove(completedSettlements[i]);
            completedSettlements.Clear();
        }
        if (api?.NetServer.IsStarted == true)
            Broadcast(new RescuePacket { Kind = RescueKind.Left, Id = id });
        log($"[rescue] server.leave player={id}");
    }

    private void SendWelcome(RescueMember member) => Send(member.Id, new RescuePacket
    {
        Kind = RescueKind.Welcome,
        Id = member.Id,
        Name = member.Name,
        Aux = (uint)activeSettings.RescueLimit,
        Value = activeSettings.PackFlags()
    });

    private void SendRescueStatus(RescueMember member) => Send(member.Id, new RescuePacket
    {
        Kind = RescueKind.RescueStatus,
        Id = member.Id,
        Value = member.RescuesUsed,
        Serial = member.DownSerial,
        Aux = member.RestSerial
    });

    private void SendReturning(RescueMember member, string reason) => Broadcast(new RescuePacket
    {
        Kind = RescueKind.Returning,
        Id = member.Id,
        Serial = member.DownSerial,
        Aux = member.LifeVersion,
        Scene = member.ReturnScene,
        Key = member.ReturnMarker,
        Value = member.ReturnRespawnType,
        Name = reason
    });

    private bool Send(ushort id, RescuePacket packet)
    {
        if (api?.NetServer.IsStarted != true || sender == null) return false;
        if (api.ServerManager.GetPlayer(id) == null) return false;
        packet.Session = party.Session;
        packet.Round = party.Round;
        try
        {
            if (packet.IsReliable)
                sender.SendCollectionData(RescueChannel.Event, packet, id);
            else
                sender.SendCollectionData(RescueChannel.Presence, packet, id);
            return true;
        }
        catch (Exception ex)
        {
            log($"[rescue] warning: server send failed kind={packet.Kind} target={id}: {ex.Message}");
            return false;
        }
    }

    private void Broadcast(RescuePacket packet)
    {
        if (api?.NetServer.IsStarted != true || sender == null) return;
        packet.Session = party.Session;
        packet.Round = party.Round;
        foreach (ushort targetId in party.Members.Keys)
            Send(targetId, packet);
    }
}
#endif
