#if WITH_SSMP
// Dedicated lightweight SSMP ServerAddon/ClientAddon ("SilkConnectSpectate") for:
// 1. Synchronizing voluntary observer state (PlayerId, Observing, TargetId, Scene) across all clients
//    so peers hide observers' avatars and exclude them from Dynamic Health & Flexible Targeting.
// 2. Providing authoritative server-side target scene lookup (IServerPlayer.CurrentScene) for cross-scene
//    `/watch <player>` even before Room presence updates settle.
// Uses reliable packets with client pull-sync on connect to avoid SSMP loopback handshake races.

using System;
using System.Collections.Generic;
using SilkConnect.Room;
using SSMP.Api.Client;
using SSMP.Api.Client.Networking;
using SSMP.Api.Server;
using SSMP.Api.Server.Networking;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;

namespace SilkConnect.Spectate;

internal enum SpectateChannel : byte
{
    State = 0,
    QueryTarget = 1
}

internal sealed class SpectateStatePacket : IPacketData
{
    internal const string AddonId = "SilkConnectSpectate";
    internal const string Protocol = "1";

    internal const byte FlagObserving = 1;
    internal const byte FlagSnapshotRequest = 2;
    internal const byte FlagSnapshotAck = 4;

    internal ushort PlayerId;
    internal byte Flags;
    internal ushort TargetId;
    internal string Scene = "";

    internal bool Observing => (Flags & FlagObserving) != 0;
    internal bool IsSnapshotRequest => (Flags & FlagSnapshotRequest) != 0;
    internal bool IsSnapshotAck => (Flags & FlagSnapshotAck) != 0;

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet)
    {
        packet.Write(PlayerId);
        packet.Write(Flags);
        packet.Write(TargetId);
        packet.Write(Scene ?? "");
    }

    public void ReadData(IPacket packet)
    {
        PlayerId = packet.ReadUShort();
        Flags = packet.ReadByte();
        TargetId = packet.ReadUShort();
        Scene = packet.ReadString() ?? "";
    }
}

internal sealed class SpectateTargetQueryPacket : IPacketData
{
    internal const byte StatusNotFound = 0;
    internal const byte StatusFound = 1;
    internal const byte StatusTargetObserving = 2;

    internal uint Serial;
    internal ushort TargetPlayerId;
    internal byte Status;
    internal string Scene = "";
    internal string Username = "";

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet)
    {
        packet.Write(Serial);
        packet.Write(TargetPlayerId);
        packet.Write(Status);
        packet.Write(Scene ?? "");
        packet.Write(Username ?? "");
    }

    public void ReadData(IPacket packet)
    {
        Serial = packet.ReadUInt();
        TargetPlayerId = packet.ReadUShort();
        Status = packet.ReadByte();
        Scene = packet.ReadString() ?? "";
        Username = packet.ReadString() ?? "";
    }
}

internal readonly struct RemoteSpectateState
{
    internal readonly ushort PlayerId;
    internal readonly bool Observing;
    internal readonly ushort TargetId;
    internal readonly string Scene;

    internal RemoteSpectateState(ushort playerId, bool observing, ushort targetId, string scene)
    {
        PlayerId = playerId;
        Observing = observing;
        TargetId = targetId;
        Scene = scene ?? "";
    }
}

internal sealed class SpectateServer : ServerAddon
{
    private readonly Action<string> log;
    private readonly PacketInbox<Action> pending = new(256);
    private float nextOverflowLog;
    private readonly Dictionary<ushort, RemoteSpectateState> peerStates = new();
    private IServerApi? api;
    private IServerAddonNetworkSender<SpectateChannel>? sender;
    private bool started;

    protected override string Name => SpectateStatePacket.AddonId;
    protected override string Version => SpectateStatePacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    internal bool IsRunning => api?.NetServer.IsStarted == true;

    internal SpectateServer(Action<string> log) => this.log = log;

    public override void Initialize(IServerApi serverApi)
    {
        api = serverApi;
        sender = serverApi.NetServer.GetNetworkSender<SpectateChannel>(this);
        var receiver = serverApi.NetServer.GetNetworkReceiver<SpectateChannel>(this, id => id switch
        {
            SpectateChannel.QueryTarget => new PacketDataCollection<SpectateTargetQueryPacket>(),
            _ => new PacketDataCollection<SpectateStatePacket>()
        });

        receiver.RegisterPacketHandler<SpectateStatePacket>(
            SpectateChannel.State,
            (senderId, packet) =>
            {
                if (packet != null) pending.EnqueuePacket(() => HandleState(senderId, packet), senderId);
            });

        receiver.RegisterPacketHandler<SpectateTargetQueryPacket>(
            SpectateChannel.QueryTarget,
            (senderId, packet) =>
            {
                if (packet != null) pending.EnqueuePacket(() => HandleQueryTarget(senderId, packet), senderId);
            });

        serverApi.ServerManager.PlayerConnectEvent += player =>
        {
            if (player != null)
            {
                ushort id = player.Id;
                pending.EnqueueLifecycle(() => SendSnapshotTo(id));
            }
        };

        serverApi.ServerManager.PlayerDisconnectEvent += player =>
        {
            if (player != null)
            {
                ushort id = player.Id;
                pending.ForgetPeer(id);
                pending.EnqueueLifecycle(() => HandlePeerDisconnect(id));
            }
        };

        serverApi.ServerManager.ServerShutdownEvent += () =>
        {
            pending.ClearPeerRates();
            pending.EnqueueLifecycle(() =>
            {
                started = false;
                peerStates.Clear();
            });
        };

        log("[spectate] server.ready");
    }

    internal void Tick()
    {
        bool running = api != null && api.NetServer.IsStarted;
        if (running && !started)
        {
            started = true;
            peerStates.Clear();
            log("[spectate] server.started");
        }
        else if (!running && started)
        {
            started = false;
            peerStates.Clear();
        }

        if (UnityEngine.Time.unscaledTime >= nextOverflowLog)
        {
            nextOverflowLog = UnityEngine.Time.unscaledTime + 5f;
            long dropped = pending.TakeDropped();
            if (dropped > 0) log($"[spectate] dropped {dropped} packets at the inbox capacity or peer rate limit");
        }
        int processed = 0;
        while (processed < 32 && pending.TryDequeue(out var action))
        {
            processed++;
            try { action(); }
            catch (Exception ex) { log($"[spectate] server.error {ex.GetType().Name}:{ex.Message}"); }
        }
    }

    private void HandleState(ushort senderId, SpectateStatePacket packet)
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;

        if (packet.IsSnapshotRequest)
        {
            SendSnapshotTo(senderId);
            return;
        }

        var origin = api.ServerManager.GetPlayer(senderId);
        if (origin == null) return;
        if (packet.Observing)
        {
            var target = api.ServerManager.GetPlayer(packet.TargetId);
            if (target == null || senderId == target.Id || string.IsNullOrEmpty(origin.CurrentScene) ||
                string.IsNullOrEmpty(target.CurrentScene) || peerStates.ContainsKey(target.Id) ||
                packet.Scene != GameManager.GetBaseSceneName(target.CurrentScene)) return;
        }
        var record = new RemoteSpectateState(senderId, packet.Observing, packet.TargetId, packet.Scene);
        if (record.Observing) peerStates[senderId] = record;
        else peerStates.Remove(senderId);

        var outbound = new SpectateStatePacket
        {
            PlayerId = senderId,
            Flags = record.Observing ? SpectateStatePacket.FlagObserving : (byte)0,
            TargetId = record.TargetId,
            Scene = record.Scene
        };

        foreach (var peer in api.ServerManager.Players)
        {
            if (peer == null || peer.Id == senderId) continue;
            try { sender.SendCollectionData(SpectateChannel.State, outbound, peer.Id); }
            catch { }
        }

        log($"[spectate] server.state player={senderId} observing={record.Observing} target={record.TargetId} scene={record.Scene}");
    }

    private void HandleQueryTarget(ushort senderId, SpectateTargetQueryPacket query)
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;

        var target = api.ServerManager.GetPlayer(query.TargetPlayerId);
        var reply = new SpectateTargetQueryPacket
        {
            Serial = query.Serial,
            TargetPlayerId = query.TargetPlayerId,
            Status = SpectateTargetQueryPacket.StatusNotFound,
            Scene = "",
            Username = ""
        };

        if (target != null)
        {
            reply.Username = target.Username ?? "";
            reply.Scene = target.CurrentScene ?? "";
            bool targetObserving = peerStates.TryGetValue(target.Id, out var st) && st.Observing;
            reply.Status = targetObserving
                ? SpectateTargetQueryPacket.StatusTargetObserving
                : (!string.IsNullOrEmpty(reply.Scene)
                    ? SpectateTargetQueryPacket.StatusFound
                    : SpectateTargetQueryPacket.StatusNotFound);
        }

        try { sender.SendCollectionData(SpectateChannel.QueryTarget, reply, senderId); }
        catch (Exception ex) { log($"[spectate] server.queryReplyError target={senderId} err={ex.Message}"); }
    }

    private void HandlePeerDisconnect(ushort peerId)
    {
        bool wasObserving = peerStates.Remove(peerId);
        if (!wasObserving || api == null || sender == null || !api.NetServer.IsStarted) return;

        var clear = new SpectateStatePacket
        {
            PlayerId = peerId,
            Flags = 0,
            TargetId = 0,
            Scene = ""
        };
        foreach (var peer in api.ServerManager.Players)
        {
            if (peer == null || peer.Id == peerId) continue;
            try { sender.SendCollectionData(SpectateChannel.State, clear, peer.Id); }
            catch { }
        }
    }

    private void SendSnapshotTo(ushort playerId)
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;
        // Always send an explicit snapshot ack (FlagSnapshotAck) so the client stops its
        // connect pull-retry loop even when zero peers are currently observing.
        // Note: SSMP player IDs are 0-based (Host = 0), so never overload PlayerId == 0 as a sentinel!
        var ack = new SpectateStatePacket
        {
            PlayerId = 0,
            Flags = SpectateStatePacket.FlagSnapshotAck,
            TargetId = ushort.MaxValue,
            Scene = ""
        };
        try { sender.SendCollectionData(SpectateChannel.State, ack, playerId); }
        catch { }

        foreach (var kv in peerStates)
        {
            if (kv.Key == playerId || !kv.Value.Observing) continue;
            var pkt = new SpectateStatePacket
            {
                PlayerId = kv.Value.PlayerId,
                Flags = SpectateStatePacket.FlagObserving,
                TargetId = kv.Value.TargetId,
                Scene = kv.Value.Scene
            };
            try { sender.SendCollectionData(SpectateChannel.State, pkt, playerId); }
            catch { }
        }
    }
}

internal sealed class SpectateClient : ClientAddon
{
    private readonly Action<string> log;
    private readonly SpectatePlugin plugin;
    private readonly PacketInbox<Action> pending = new(256);
    private float nextOverflowLog;
    private readonly Dictionary<ushort, RemoteSpectateState> peerStates = new();
    private IClientApi? api;
    private IClientAddonNetworkSender<SpectateChannel>? sender;
    private bool wasConnected;
    private bool receivedInitialSnapshot;
    private float nextSnapshotPullAt;
    private float snapshotPullDeadline;

    protected override string Name => SpectateStatePacket.AddonId;
    protected override string Version => SpectateStatePacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    internal IClientApi? Api => api;
    internal bool IsConnected => api?.NetClient.IsConnected == true;
    internal IReadOnlyDictionary<ushort, RemoteSpectateState> PeerStates => peerStates;

    internal event Action<SpectateTargetQueryPacket>? TargetQueryReplied;
    internal event Action? Disconnected;
    internal event Action<ushort>? PeerDisconnected;

    internal SpectateClient(Action<string> log, SpectatePlugin plugin)
    {
        this.log = log;
        this.plugin = plugin;
    }

    public override void Initialize(IClientApi clientApi)
    {
        api = clientApi;
        sender = clientApi.NetClient.GetNetworkSender<SpectateChannel>(this);
        var receiver = clientApi.NetClient.GetNetworkReceiver<SpectateChannel>(this, id => id switch
        {
            SpectateChannel.QueryTarget => new PacketDataCollection<SpectateTargetQueryPacket>(),
            _ => new PacketDataCollection<SpectateStatePacket>()
        });

        receiver.RegisterPacketHandler<SpectateStatePacket>(
            SpectateChannel.State,
            packet =>
            {
                if (packet != null) pending.EnqueuePacket(() => ApplyStatePacket(packet));
            });

        receiver.RegisterPacketHandler<SpectateTargetQueryPacket>(
            SpectateChannel.QueryTarget,
            packet =>
            {
                if (packet != null) pending.EnqueuePacket(() => TargetQueryReplied?.Invoke(packet));
            });

        clientApi.ClientManager.ConnectEvent += () =>
        {
            pending.EnqueueLifecycle(() =>
            {
                receivedInitialSnapshot = false;
                peerStates.Clear();
                nextSnapshotPullAt = 0f;
                snapshotPullDeadline = UnityEngine.Time.unscaledTime + 3.0f;
                RequestSnapshot();
            });
        };

        clientApi.ClientManager.DisconnectEvent += () =>
        {
            pending.EnqueueLifecycle(() =>
            {
                receivedInitialSnapshot = false;
                peerStates.Clear();
                Disconnected?.Invoke();
            });
        };

        clientApi.ClientManager.PlayerDisconnectEvent += player =>
        {
            if (player != null)
            {
                ushort id = player.Id;
                pending.EnqueueLifecycle(() =>
                {
                    peerStates.Remove(id);
                    PeerDisconnected?.Invoke(id);
                });
            }
        };

        plugin.RegisterClientCommands(clientApi);
        log("[spectate] client.ready");
    }

    internal void Tick()
    {
        bool connected = IsConnected;
        if (connected && !wasConnected)
        {
            wasConnected = true;
            receivedInitialSnapshot = false;
            nextSnapshotPullAt = 0f;
            snapshotPullDeadline = UnityEngine.Time.unscaledTime + 3.0f;
        }
        else if (!connected && wasConnected)
        {
            wasConnected = false;
            receivedInitialSnapshot = false;
            peerStates.Clear();
            Disconnected?.Invoke();
        }

        if (connected && !receivedInitialSnapshot &&
            UnityEngine.Time.unscaledTime >= nextSnapshotPullAt &&
            UnityEngine.Time.unscaledTime <= snapshotPullDeadline)
        {
            nextSnapshotPullAt = UnityEngine.Time.unscaledTime + 0.4f;
            RequestSnapshot();
        }

        if (UnityEngine.Time.unscaledTime >= nextOverflowLog)
        {
            nextOverflowLog = UnityEngine.Time.unscaledTime + 5f;
            long dropped = pending.TakeDropped();
            if (dropped > 0) log($"[spectate] dropped {dropped} packets at the inbox capacity or peer rate limit");
        }
        int processed = 0;
        while (processed < 32 && pending.TryDequeue(out var action))
        {
            processed++;
            try { action(); }
            catch (Exception ex) { log($"[spectate] client.error {ex.GetType().Name}:{ex.Message}"); }
        }
    }

    internal bool IsPeerObserving(ushort playerId) =>
        peerStates.TryGetValue(playerId, out var state) && state.Observing;

    internal void PublishLocalState(bool observing, ushort? targetId, string scene)
    {
        if (!IsConnected || sender == null) return;
        try
        {
            sender.SendCollectionData(SpectateChannel.State, new SpectateStatePacket
            {
                PlayerId = 0,
                Flags = observing ? SpectateStatePacket.FlagObserving : (byte)0,
                TargetId = targetId ?? ushort.MaxValue,
                Scene = scene ?? ""
            });
        }
        catch (Exception ex)
        {
            log($"[spectate] client.publishError {ex.Message}");
        }
    }

    internal void RequestTargetScene(uint serial, ushort targetId)
    {
        if (!IsConnected || sender == null) return;
        try
        {
            sender.SendCollectionData(SpectateChannel.QueryTarget, new SpectateTargetQueryPacket
            {
                Serial = serial,
                TargetPlayerId = targetId,
                Status = 0,
                Scene = "",
                Username = ""
            });
        }
        catch (Exception ex)
        {
            log($"[spectate] client.queryError {ex.Message}");
        }
    }

    private void RequestSnapshot()
    {
        if (!IsConnected || sender == null) return;
        try
        {
            sender.SendCollectionData(SpectateChannel.State, new SpectateStatePacket
            {
                PlayerId = 0,
                Flags = SpectateStatePacket.FlagSnapshotRequest,
                TargetId = 0,
                Scene = ""
            });
        }
        catch { }
    }

    private void ApplyStatePacket(SpectateStatePacket packet)
    {
        if (packet.IsSnapshotAck)
        {
            receivedInitialSnapshot = true;
            return;
        }
        if (packet.IsSnapshotRequest) return;

        // SSMP player IDs are 0-based (Host is PlayerId 0), so PlayerId == 0 is a real peer!
        if (packet.Observing)
        {
            peerStates[packet.PlayerId] = new RemoteSpectateState(
                packet.PlayerId, observing: true, packet.TargetId, packet.Scene);
        }
        else
        {
            peerStates.Remove(packet.PlayerId);
        }
        log($"[spectate] client.peerState player={packet.PlayerId} observing={packet.Observing} target={packet.TargetId} scene={packet.Scene}");
    }
}
#endif
