#if WITH_SSMP
// Dedicated lightweight SSMP ServerAddon/ClientAddon ("SilkConnectTargeting") for:
// 1. Synchronizing host-authoritative Flexible Targeting mode (default ON) to all clients,
//    late-joiners, and reconnectors (with client pull-retry against SSMP handshake races).
// 2. Synchronizing active Boss target commitments (entityKey, targetPlayerId, remainingHoldMs, epoch)
//    so late-joiners and authority handoffs seamlessly inherit the mid-fight committed target.

using System;
using System.Collections.Generic;
using SilkConnect.Room;
using SSMP.Api.Client;
using SSMP.Api.Client.Networking;
using SSMP.Api.Server;
using SSMP.Api.Server.Networking;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;

namespace SilkConnect.Targeting;

internal enum TargetingChannel : byte
{
    Config = 0,
    Commitment = 1
}

internal sealed class TargetingConfigPacket : IPacketData
{
    internal const string AddonId = "SilkConnectTargeting";
    internal const string Protocol = "1";

    internal byte Flags = 1; // bit 0: FlexibleTargeting (default ON)

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    internal static TargetingConfigPacket FromSettings(TargetingSettings settings) => new()
    {
        Flags = (byte)(settings.FlexibleTargeting ? 1 : 0)
    };

    internal TargetingSettings ToSettings() => new(flexibleTargeting: (Flags & 1) != 0);

    public void WriteData(IPacket packet) => packet.Write(Flags);
    public void ReadData(IPacket packet) => Flags = packet.ReadByte();
}

internal sealed class TargetCommitmentPacket : IPacketData
{
    internal string Scene = "";
    internal string EntityKey = "";
    internal ulong Epoch;
    internal int TargetPlayerId = -1;
    internal ushort RemainingHoldMs;

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet)
    {
        packet.Write(Scene ?? "");
        packet.Write(EntityKey ?? "");
        packet.Write(Epoch);
        packet.Write(TargetPlayerId);
        packet.Write(RemainingHoldMs);
    }

    public void ReadData(IPacket packet)
    {
        Scene = packet.ReadString() ?? "";
        EntityKey = packet.ReadString() ?? "";
        Epoch = packet.ReadULong();
        TargetPlayerId = packet.ReadInt();
        RemainingHoldMs = packet.ReadUShort();
    }
}

internal sealed class TargetingServer : ServerAddon
{
    private readonly Action<string> log;
    private readonly Func<TargetingSettings> readHostSettings;
    private readonly PacketInbox<Action> pending = new(256);
    private float nextOverflowLog;
    internal const int CommitmentCapacity = 256;
    private readonly Dictionary<(string Scene, string EntityKey), (TargetCommitmentPacket Packet, double Expires)> commitments = new();
    private static double Now => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
    private IServerApi? api;
    private IServerAddonNetworkSender<TargetingChannel>? sender;
    private TargetingSettings activeSettings = TargetingSettings.Default;
    private bool started;

    protected override string Name => TargetingConfigPacket.AddonId;
    protected override string Version => TargetingConfigPacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    internal TargetingSettings ActiveSettings => activeSettings;
    internal bool IsRunning => api?.NetServer.IsStarted == true;

    internal TargetingServer(Action<string> log, Func<TargetingSettings> readHostSettings)
    {
        this.log = log;
        this.readHostSettings = readHostSettings;
    }

    public override void Initialize(IServerApi serverApi)
    {
        api = serverApi;
        sender = serverApi.NetServer.GetNetworkSender<TargetingChannel>(this);
        var receiver = serverApi.NetServer.GetNetworkReceiver<TargetingChannel>(this, id => id switch
        {
            TargetingChannel.Commitment => new PacketDataCollection<TargetCommitmentPacket>(),
            _ => new PacketDataCollection<TargetingConfigPacket>()
        });

        receiver.RegisterPacketHandler<TargetingConfigPacket>(
            TargetingChannel.Config,
            (id, _) => pending.EnqueuePacket(() => SendConfigTo(id), id));

        receiver.RegisterPacketHandler<TargetCommitmentPacket>(
            TargetingChannel.Commitment,
            (id, packet) =>
            {
                if (packet != null) pending.EnqueuePacket(() => RelayCommitment(id, packet), id);
            });

        serverApi.ServerManager.PlayerConnectEvent += player =>
        {
            if (player != null)
            {
                ushort id = player.Id;
                pending.EnqueueLifecycle(() =>
                {
                    SendConfigTo(id);
                    SendCommitmentsTo(id);
                });
            }
        };

        serverApi.ServerManager.PlayerDisconnectEvent += player => pending.ForgetPeer(player.Id);
        serverApi.ServerManager.ServerShutdownEvent += () =>
        {
            pending.ClearPeerRates();
            pending.EnqueueLifecycle(() =>
            {
                started = false;
                activeSettings = TargetingSettings.Default;
                commitments.Clear();
            });
        };

        log("[targeting] server.ready");
    }

    internal void Tick()
    {
        bool running = api != null && api.NetServer.IsStarted;
        if (running && !started)
        {
            started = true;
            commitments.Clear();
            activeSettings = readHostSettings();
            log($"[targeting] server.started flexible={activeSettings.FlexibleTargeting}");
            BroadcastConfigAll();
        }
        else if (!running && started)
        {
            started = false;
            activeSettings = TargetingSettings.Default;
            commitments.Clear();
        }

        if (UnityEngine.Time.unscaledTime >= nextOverflowLog)
        {
            nextOverflowLog = UnityEngine.Time.unscaledTime + 5f;
            long dropped = pending.TakeDropped();
            if (dropped > 0) log($"[targeting] dropped {dropped} packets at the inbox capacity or peer rate limit");
            PruneCommitments(Now);
        }
        int processed = 0;
        while (processed < 32 && pending.TryDequeue(out var action))
        {
            processed++;
            try { action(); }
            catch (Exception ex) { log($"[targeting] server.error {ex.GetType().Name}:{ex.Message}"); }
        }
    }

    internal void ApplyTestSettings(TargetingSettings settings)
    {
        if (!TestRuntime.IsRoomTest) return;
        activeSettings = settings;
        commitments.Clear();
        BroadcastConfigAll();
        log($"[targeting] server.testSet flexible={activeSettings.FlexibleTargeting}");
    }

    private void SendConfigTo(ushort playerId)
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;
        if (!started)
        {
            started = true;
            activeSettings = readHostSettings();
            log($"[targeting] server.started flexible={activeSettings.FlexibleTargeting}");
        }
        sender.SendCollectionData(TargetingChannel.Config, TargetingConfigPacket.FromSettings(activeSettings), playerId);
    }

    private void BroadcastConfigAll()
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;
        foreach (var peer in api.ServerManager.Players)
        {
            if (peer == null) continue;
            sender.SendCollectionData(TargetingChannel.Config, TargetingConfigPacket.FromSettings(activeSettings), peer.Id);
        }
    }

    private void SendCommitmentsTo(ushort playerId)
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;
        double now = Now;
        PruneCommitments(now);
        foreach (var (item, expires) in commitments.Values)
        {
            sender.SendCollectionData(TargetingChannel.Commitment, new TargetCommitmentPacket
            {
                Scene = item.Scene, EntityKey = item.EntityKey, Epoch = item.Epoch, TargetPlayerId = item.TargetPlayerId,
                RemainingHoldMs = (ushort)Math.Clamp((expires - now) * 1000, 0, 6000)
            }, playerId);
        }
    }

    private void PruneCommitments(double now)
    {
        if (commitments.Count == 0) return;
        foreach (var key in new List<(string Scene, string EntityKey)>(commitments.Keys))
            if (commitments[key].Expires <= now) commitments.Remove(key);
    }

    private void RelayCommitment(ushort senderId, TargetCommitmentPacket packet)
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;
        if (string.IsNullOrWhiteSpace(packet.Scene) || string.IsNullOrWhiteSpace(packet.EntityKey)) return;
        if (packet.Scene.Length > 64 || packet.EntityKey.Length > 200 || packet.Epoch == 0 ||
            packet.TargetPlayerId is < -1 or > ushort.MaxValue || packet.RemainingHoldMs > 6000) return;
        var origin = api.ServerManager.GetPlayer(senderId);
        if (origin == null || string.IsNullOrEmpty(origin.CurrentScene) ||
            packet.Scene != GameManager.GetBaseSceneName(origin.CurrentScene)) return;
        if (packet.TargetPlayerId >= 0 && (api.ServerManager.GetPlayer((ushort)packet.TargetPlayerId) is not { } target ||
            string.IsNullOrEmpty(target.CurrentScene) || packet.Scene != GameManager.GetBaseSceneName(target.CurrentScene))) return;

        var key = (packet.Scene, packet.EntityKey);
        if (packet.TargetPlayerId < 0)
            commitments.Remove(key);
        else
        {
            double now = Now;
            if (!commitments.ContainsKey(key) && commitments.Count >= CommitmentCapacity)
            {
                PruneCommitments(now);
                if (commitments.Count >= CommitmentCapacity) return;
            }
            commitments[key] = (packet, now + packet.RemainingHoldMs / 1000.0);
        }

        foreach (var peer in api.ServerManager.Players)
        {
            if (peer == null || peer.Id == senderId) continue;
            sender.SendCollectionData(TargetingChannel.Commitment, packet, peer.Id);
        }
    }
}

internal sealed class TargetingClient : ClientAddon
{
    private readonly Action<string> log;
    private readonly TargetingPlugin plugin;
    private float nextOverflowLog;
    private readonly PacketInbox<TargetingConfigPacket> configInbox = new(32);
    private readonly PacketInbox<TargetCommitmentPacket> commitmentInbox = new(256);

    private IClientApi? api;
    private IClientAddonNetworkSender<TargetingChannel>? sender;
    private TargetingSettings activeSettings = TargetingSettings.Default;
    private bool receivedRoomSettings;
    private float nextRequestAt;

    protected override string Name => TargetingConfigPacket.AddonId;
    protected override string Version => TargetingConfigPacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    internal IClientApi? Api => api;
    internal bool IsConnected => api != null && api.NetClient.IsConnected;
    internal bool HasRoomSettings => IsConnected && receivedRoomSettings;
    internal TargetingSettings ActiveSettings => HasRoomSettings ? activeSettings : TargetingSettings.Default;

    internal TargetingClient(Action<string> log, TargetingPlugin plugin)
    {
        this.log = log;
        this.plugin = plugin;
    }

    public override void Initialize(IClientApi clientApi)
    {
        api = clientApi;
        sender = clientApi.NetClient.GetNetworkSender<TargetingChannel>(this);
        var receiver = clientApi.NetClient.GetNetworkReceiver<TargetingChannel>(this, id => id switch
        {
            TargetingChannel.Commitment => new PacketDataCollection<TargetCommitmentPacket>(),
            _ => new PacketDataCollection<TargetingConfigPacket>()
        });

        receiver.RegisterPacketHandler<TargetingConfigPacket>(
            TargetingChannel.Config,
            packet =>
            {
                if (packet != null) configInbox.EnqueuePacket(packet);
            });

        receiver.RegisterPacketHandler<TargetCommitmentPacket>(
            TargetingChannel.Commitment,
            packet =>
            {
                if (packet != null) commitmentInbox.EnqueuePacket(packet);
            });

        clientApi.ClientManager.DisconnectEvent += () =>
        {
            while (configInbox.TryDequeue(out _)) { }
            while (commitmentInbox.TryDequeue(out _)) { }
            receivedRoomSettings = false;
            nextRequestAt = 0f;
            activeSettings = TargetingSettings.Default;
            TargetingRuntime.ResetAll();
        };

        plugin.RegisterClientCommands(clientApi);
        log("[targeting] client.ready");
    }

    internal void SendCommitment(string scene, string entityKey, ulong epoch, int targetPlayerId, double remainingHoldSeconds)
    {
        if (!IsConnected || sender == null || string.IsNullOrEmpty(scene) || string.IsNullOrEmpty(entityKey)) return;
        ushort holdMs = (ushort)Math.Clamp((int)Math.Round(remainingHoldSeconds * 1000.0), 0, 6000);
        try
        {
            sender.SendCollectionData(TargetingChannel.Commitment, new TargetCommitmentPacket
            {
                Scene = scene,
                EntityKey = entityKey,
                Epoch = epoch,
                TargetPlayerId = targetPlayerId,
                RemainingHoldMs = holdMs
            });
        }
        catch
        {
            // Transient send error during disconnect/reconnect.
        }
    }

    internal void Tick()
    {
        if (!IsConnected && receivedRoomSettings)
        {
            receivedRoomSettings = false;
            nextRequestAt = 0f;
            activeSettings = TargetingSettings.Default;
            TargetingRuntime.ResetAll();
        }

        if (IsConnected && !receivedRoomSettings && sender != null && UnityEngine.Time.unscaledTime >= nextRequestAt)
        {
            nextRequestAt = UnityEngine.Time.unscaledTime + 0.4f;
            try
            {
                sender.SendCollectionData(TargetingChannel.Config, new TargetingConfigPacket());
            }
            catch
            {
                // Handshake still settling; retry on next tick.
            }
        }

        if (UnityEngine.Time.unscaledTime >= nextOverflowLog)
        {
            nextOverflowLog = UnityEngine.Time.unscaledTime + 5f;
            long dropped = configInbox.TakeDropped() + commitmentInbox.TakeDropped();
            if (dropped > 0) log($"[targeting] dropped {dropped} packets at the inbox capacity or peer rate limit");
        }
        int processed = 0;
        while (processed < 32 && configInbox.TryDequeue(out var cfg))
        {
            processed++;
            var next = cfg.ToSettings();
            activeSettings = next;
            receivedRoomSettings = true;
            log($"[targeting] client.synced flexible={activeSettings.FlexibleTargeting}");
        }

        processed = 0;
        while (processed < 64 && commitmentInbox.TryDequeue(out var commit))
        {
            processed++;
            TargetingRuntime.ReceiveRemoteCommitment(commit);
        }
    }
}
#endif
