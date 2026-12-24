#if WITH_SSMP
// Dedicated lightweight SSMP ServerAddon/ClientAddon ("SilkConnectScaling") for synchronizing
// host-authoritative Dynamic Boss Health + optional Ordinary Enemy Dynamic Health rules
// to all clients, late-joiners, and reconnectors.

using System;
using System.Collections.Concurrent;
using SSMP.Api.Client;
using SSMP.Api.Client.Networking;
using SSMP.Api.Server;
using SSMP.Api.Server.Networking;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;

namespace SilkConnect.Scaling;

internal enum ScalingChannel : byte
{
    Control = 0
}

internal sealed class HealthScalingPacket : IPacketData
{
    internal const string AddonId = "SilkConnectScaling";
    internal const string Protocol = "2";

    internal byte Flags;
    internal float ExtraHealthPerPlayer = HealthScalingSettings.DefaultExtraHealthPerPlayer;
    internal float OrdinaryExtraHealthPerPlayer = HealthScalingSettings.DefaultExtraHealthPerPlayer;

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    internal static HealthScalingPacket FromSettings(HealthScalingSettings settings) => new()
    {
        Flags = (byte)((settings.DynamicBossHealth ? 1 : 0) | (settings.EffectiveOrdinaryEnemyHealth ? 2 : 0)),
        ExtraHealthPerPlayer = settings.ExtraHealthPerPlayer,
        OrdinaryExtraHealthPerPlayer = settings.OrdinaryExtraHealthPerPlayer
    };

    internal HealthScalingSettings ToSettings() => new(
        dynamicBossHealth: (Flags & 1) != 0,
        dynamicOrdinaryEnemyHealth: (Flags & 2) != 0,
        extraHealthPerPlayer: ExtraHealthPerPlayer,
        ordinaryExtraHealthPerPlayer: OrdinaryExtraHealthPerPlayer);

    public void WriteData(IPacket packet)
    {
        packet.Write(Flags);
        packet.Write(ExtraHealthPerPlayer);
        packet.Write(OrdinaryExtraHealthPerPlayer);
    }

    public void ReadData(IPacket packet)
    {
        Flags = packet.ReadByte();
        ExtraHealthPerPlayer = packet.ReadFloat();
        OrdinaryExtraHealthPerPlayer = packet.ReadFloat();
    }
}

internal sealed class HealthScalingServer : ServerAddon
{
    private readonly Action<string> log;
    private readonly Func<HealthScalingSettings> readHostSettings;
    private readonly ConcurrentQueue<Action> pending = new();
    private IServerApi? api;
    private IServerAddonNetworkSender<ScalingChannel>? sender;
    private HealthScalingSettings activeSettings = HealthScalingSettings.Default;
    private bool started;

    protected override string Name => HealthScalingPacket.AddonId;
    protected override string Version => HealthScalingPacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    internal HealthScalingSettings ActiveSettings => activeSettings;
    internal bool IsRunning => api?.NetServer.IsStarted == true;

    internal HealthScalingServer(Action<string> log, Func<HealthScalingSettings> readHostSettings)
    {
        this.log = log;
        this.readHostSettings = readHostSettings;
    }

    public override void Initialize(IServerApi serverApi)
    {
        api = serverApi;
        sender = serverApi.NetServer.GetNetworkSender<ScalingChannel>(this);
        var receiver = serverApi.NetServer.GetNetworkReceiver<ScalingChannel>(
            this,
            _ => new PacketDataCollection<HealthScalingPacket>());
        receiver.RegisterPacketHandler<HealthScalingPacket>(
            ScalingChannel.Control,
            (id, _) => pending.Enqueue(() => SendSettingsTo(id)));

        serverApi.ServerManager.PlayerConnectEvent += player =>
        {
            if (player != null)
            {
                ushort id = player.Id;
                pending.Enqueue(() => SendSettingsTo(id));
            }
        };
        serverApi.ServerManager.ServerShutdownEvent += () =>
        {
            pending.Enqueue(() =>
            {
                started = false;
                activeSettings = HealthScalingSettings.Default;
            });
        };
        log("[scaling] server.ready");
    }

    internal void Tick()
    {
        bool running = api != null && api.NetServer.IsStarted;
        if (running && !started)
        {
            started = true;
            // Read fresh host settings right when hosting starts (e.g. immediately after Host Launch Config Prompt).
            activeSettings = readHostSettings();
            log($"[scaling] server.started boss={activeSettings.DynamicBossHealth} ordinary={activeSettings.EffectiveOrdinaryEnemyHealth} param={HealthScalingRules.FormatPercentLabel(activeSettings.ExtraHealthPerPlayer)} ordinaryParam={HealthScalingRules.FormatPercentLabel(activeSettings.OrdinaryExtraHealthPerPlayer)}");
            BroadcastAll();
        }
        else if (!running && started)
        {
            started = false;
            activeSettings = HealthScalingSettings.Default;
        }

        int processed = 0;
        while (processed < 32 && pending.TryDequeue(out var action))
        {
            processed++;
            try { action(); }
            catch (Exception ex) { log($"[scaling] server.error {ex.GetType().Name}:{ex.Message}"); }
        }
    }

    internal void ApplyTestSettings(HealthScalingSettings settings)
    {
        if (!TestRuntime.IsRoomTest) return;
        activeSettings = settings;
        BroadcastAll();
        log($"[scaling] server.testSet boss={activeSettings.DynamicBossHealth} ordinary={activeSettings.EffectiveOrdinaryEnemyHealth} param={HealthScalingRules.FormatPercentLabel(activeSettings.ExtraHealthPerPlayer)} ordinaryParam={HealthScalingRules.FormatPercentLabel(activeSettings.OrdinaryExtraHealthPerPlayer)}");
    }

    private void SendSettingsTo(ushort playerId)
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;
        if (!started)
        {
            started = true;
            activeSettings = readHostSettings();
            log($"[scaling] server.started boss={activeSettings.DynamicBossHealth} ordinary={activeSettings.EffectiveOrdinaryEnemyHealth} param={HealthScalingRules.FormatPercentLabel(activeSettings.ExtraHealthPerPlayer)} ordinaryParam={HealthScalingRules.FormatPercentLabel(activeSettings.OrdinaryExtraHealthPerPlayer)}");
        }
        if (!started)
        {
            started = true;
            activeSettings = readHostSettings();
            log($"[scaling] server.started boss={activeSettings.DynamicBossHealth} ordinary={activeSettings.EffectiveOrdinaryEnemyHealth} param={HealthScalingRules.FormatPercentLabel(activeSettings.ExtraHealthPerPlayer)} ordinaryParam={HealthScalingRules.FormatPercentLabel(activeSettings.OrdinaryExtraHealthPerPlayer)}");
        }
        sender.SendCollectionData(ScalingChannel.Control, HealthScalingPacket.FromSettings(activeSettings), playerId);
    }

    private void BroadcastAll()
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;
        foreach (var peer in api.ServerManager.Players)
        {
            if (peer == null) continue;
            sender.SendCollectionData(ScalingChannel.Control, HealthScalingPacket.FromSettings(activeSettings), peer.Id);
        }
    }
}

internal sealed class HealthScalingClient : ClientAddon
{
    private readonly Action<string> log;
    private readonly HealthScalingPlugin plugin;
    private readonly ConcurrentQueue<HealthScalingPacket> inbox = new();
    private IClientApi? api;
    private IClientAddonNetworkSender<ScalingChannel>? sender;
    private HealthScalingSettings activeSettings = HealthScalingSettings.Default;
    private bool receivedRoomSettings;
    private float nextRequestAt;

    protected override string Name => HealthScalingPacket.AddonId;
    protected override string Version => HealthScalingPacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    internal IClientApi? Api => api;
    internal bool IsConnected => api != null && api.NetClient.IsConnected;
    internal bool HasRoomSettings => IsConnected && receivedRoomSettings;
    internal HealthScalingSettings ActiveSettings => HasRoomSettings ? activeSettings : HealthScalingSettings.Default;

    internal HealthScalingClient(Action<string> log, HealthScalingPlugin plugin)
    {
        this.log = log;
        this.plugin = plugin;
    }

    public override void Initialize(IClientApi clientApi)
    {
        api = clientApi;
        sender = clientApi.NetClient.GetNetworkSender<ScalingChannel>(this);
        var receiver = clientApi.NetClient.GetNetworkReceiver<ScalingChannel>(
            this,
            _ => new PacketDataCollection<HealthScalingPacket>());
        receiver.RegisterPacketHandler<HealthScalingPacket>(
            ScalingChannel.Control,
            packet =>
            {
                if (packet != null) inbox.Enqueue(packet);
            });

        clientApi.ClientManager.DisconnectEvent += () =>
        {
            while (inbox.TryDequeue(out _)) { }
            receivedRoomSettings = false;
            nextRequestAt = 0f;
            activeSettings = HealthScalingSettings.Default;
            DynamicHealthRuntime.ClearBudgets();
        };

        plugin.RegisterClientCommands(clientApi);
        log("[scaling] client.ready");
    }

    internal void Tick()
    {
        if (!IsConnected && receivedRoomSettings)
        {
            receivedRoomSettings = false;
            nextRequestAt = 0f;
            activeSettings = HealthScalingSettings.Default;
            DynamicHealthRuntime.ClearBudgets();
        }

        if (IsConnected && !receivedRoomSettings && sender != null && UnityEngine.Time.unscaledTime >= nextRequestAt)
        {
            nextRequestAt = UnityEngine.Time.unscaledTime + 0.4f;
            try
            {
                sender.SendCollectionData(ScalingChannel.Control, new HealthScalingPacket());
            }
            catch
            {
                // Handshake still settling; retry on next interval.
            }
        }

        int processed = 0;
        while (processed < 32 && inbox.TryDequeue(out var packet))
        {
            processed++;
            var next = packet.ToSettings();
            activeSettings = next;
            receivedRoomSettings = true;
            DynamicHealthRuntime.ClearBudgets();
            log($"[scaling] client.settings boss={next.DynamicBossHealth} ordinary={next.EffectiveOrdinaryEnemyHealth} param={HealthScalingRules.FormatPercentLabel(next.ExtraHealthPerPlayer)} ordinaryParam={HealthScalingRules.FormatPercentLabel(next.OrdinaryExtraHealthPerPlayer)}");
        }
    }
}
#endif
