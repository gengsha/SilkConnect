#if WITH_SSMP
// Dedicated unreliable SSMP ClientAddon/ServerAddon ("SilkConnectVisuals") for lightweight
// teammate tool effects omitted by SSMP 0.3.1.
// Strictly isolated from Combat/*, Room/*, Progress/*, and Rescue/* protocols.

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using SilkConnect.Combat;
using System.Collections.Generic;
using GlobalSettings;
using SilkConnect.Room;
using SSMP.Api.Client;
using SSMP.Api.Client.Networking;
using SSMP.Api.Server;
using SSMP.Api.Server.Networking;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilkConnect.Visuals;

internal enum VisualChannel : byte
{
    ToolCue = 0
}

internal sealed class ToolEffectPacket : IPacketData
{
    internal const string AddonId = "SilkConnectVisuals";
    internal const string Protocol = "1";

    internal ushort SenderId;
    internal string ToolName = "";
    internal string Scene = "";
    internal float X;
    internal float Y;
    internal float Facing;
    internal float VelocityX;
    internal float VelocityY;
    internal byte Flags;

    // Strictly unreliable: dropped visual cues never cause retransmission stalls or head-of-line lag.
    public bool IsReliable => false;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet)
    {
        packet.Write(SenderId);
        packet.Write(ToolName ?? "");
        packet.Write(Scene ?? "");
        packet.Write(X);
        packet.Write(Y);
        packet.Write(Facing);
        packet.Write(VelocityX);
        packet.Write(VelocityY);
        packet.Write(Flags);
    }

    public void ReadData(IPacket packet)
    {
        SenderId = packet.ReadUShort();
        ToolName = packet.ReadString();
        Scene = packet.ReadString();
        X = packet.ReadFloat();
        Y = packet.ReadFloat();
        Facing = packet.ReadFloat();
        VelocityX = packet.ReadFloat();
        VelocityY = packet.ReadFloat();
        Flags = packet.ReadByte();
    }
}

internal sealed class ToolEffectServer : ServerAddon
{
    private static readonly DateTime EpochUtc = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static double NowSec => (DateTime.UtcNow - EpochUtc).TotalSeconds;

    private readonly Action<string> log;
    private readonly ConcurrentQueue<Action> pending = new();
    private readonly Dictionary<ushort, SlidingRateLimiter> senderLimiters = new();
    private IServerApi? api;
    private IServerAddonNetworkSender<VisualChannel>? sender;
    private int relayedCount;
    private int droppedCount;

    protected override string Name => ToolEffectPacket.AddonId;
    protected override string Version => ToolEffectPacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    internal int RelayedCount => relayedCount;
    internal int DroppedCount => droppedCount;

    internal ToolEffectServer(Action<string> log)
    {
        this.log = log;
    }

    public override void Initialize(IServerApi serverApi)
    {
        api = serverApi;
        sender = serverApi.NetServer.GetNetworkSender<VisualChannel>(this);
        var receiver = serverApi.NetServer.GetNetworkReceiver<VisualChannel>(
            this,
            _ => new PacketDataCollection<ToolEffectPacket>());
        receiver.RegisterPacketHandler<ToolEffectPacket>(
            VisualChannel.ToolCue,
            (senderId, packet) =>
            {
                if (packet == null) return;
                var copy = Clone(packet);
                pending.Enqueue(() => HandleRelay(senderId, copy));
            });

        serverApi.ServerManager.PlayerDisconnectEvent += player =>
        {
            if (player != null) pending.Enqueue(() => senderLimiters.Remove(player.Id));
        };
        serverApi.ServerManager.ServerShutdownEvent += () => pending.Enqueue(() => senderLimiters.Clear());
        log("[visuals] server.ready");
    }

    internal void Tick()
    {
        int processed = 0;
        while (processed < 64 && pending.TryDequeue(out var action))
        {
            processed++;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                log($"[visuals] server.error {ex.GetType().Name}:{ex.Message}");
            }
        }
    }

    private void HandleRelay(ushort senderId, ToolEffectPacket incoming)
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;

        if (!ToolEffectRules.IsValidToolName(incoming.ToolName) ||
            ToolEffectRules.IsHandledBySsmp(incoming.ToolName) ||
            !IsFinite(incoming.X) || !IsFinite(incoming.Y) ||
            !IsFinite(incoming.Facing) || !IsFinite(incoming.VelocityX) || !IsFinite(incoming.VelocityY))
        {
            droppedCount++;
            return;
        }

        if (!senderLimiters.TryGetValue(senderId, out var limiter))
        {
            limiter = new SlidingRateLimiter(ToolEffectRules.ServerMaxRelaysPerSecond, 1.0);
            senderLimiters[senderId] = limiter;
        }
        if (!limiter.TryAcquire(NowSec))
        {
            droppedCount++;
            return;
        }

        var origin = api.ServerManager.GetPlayer(senderId);
        if (origin == null || string.IsNullOrEmpty(origin.CurrentScene))
        {
            droppedCount++;
            return;
        }

        string scene = origin.CurrentScene;
        foreach (var peer in api.ServerManager.Players)
        {
            if (peer == null || peer.Id == senderId) continue;
            if (!string.Equals(peer.CurrentScene, scene, StringComparison.Ordinal)) continue;

            var relay = new ToolEffectPacket
            {
                SenderId = senderId,
                ToolName = incoming.ToolName.Trim(),
                Scene = scene,
                X = incoming.X,
                Y = incoming.Y,
                Facing = incoming.Facing >= 0f ? 1f : -1f,
                VelocityX = Mathf.Clamp(incoming.VelocityX, -80f, 80f),
                VelocityY = Mathf.Clamp(incoming.VelocityY, -80f, 80f),
                Flags = incoming.Flags
            };
            sender.SendCollectionData(VisualChannel.ToolCue, relay, peer.Id);
            relayedCount++;
        }
    }

    private static ToolEffectPacket Clone(ToolEffectPacket src) => new()
    {
        SenderId = src.SenderId,
        ToolName = src.ToolName,
        Scene = src.Scene,
        X = src.X,
        Y = src.Y,
        Facing = src.Facing,
        VelocityX = src.VelocityX,
        VelocityY = src.VelocityY,
        Flags = src.Flags
    };

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
}

internal sealed class ToolEffectClient : ClientAddon
{
    private readonly Action<string> log;
    private readonly VisualsPlugin plugin;
    private readonly LiteToolEffectPool pool;
    private readonly TeammateOpacityManager opacityManager;
    private readonly Func<bool> isToolEffectsEnabled;
    private readonly ConcurrentQueue<(ToolEffectPacket Packet, long QueuedAt)> inbox = new();
    private static readonly long CueLifetime = Stopwatch.Frequency / 4;
    private readonly SlidingRateLimiter sendLimiter =
        new(ToolEffectRules.MaxSendsPerSecond, 1.0, ToolEffectRules.MinSendIntervalSec);

    private IClientApi? api;
    private IClientAddonNetworkSender<VisualChannel>? sender;
    private bool hookedToolEvent;
    private int sentCount;
    private int skippedSsmpCount;
    private int receivedCount;

    protected override string Name => ToolEffectPacket.AddonId;
    protected override string Version => ToolEffectPacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    internal IClientApi? Api => api;
    internal int SentCount => sentCount;
    internal int SkippedSsmpCount => skippedSsmpCount;
    internal int ReceivedCount => receivedCount;

    internal ToolEffectClient(
        Action<string> log,
        VisualsPlugin plugin,
        LiteToolEffectPool pool,
        TeammateOpacityManager opacityManager,
        Func<bool> isToolEffectsEnabled)
    {
        this.log = log;
        this.plugin = plugin;
        this.pool = pool;
        this.opacityManager = opacityManager;
        this.isToolEffectsEnabled = isToolEffectsEnabled;
    }

    public override void Initialize(IClientApi clientApi)
    {
        api = clientApi;
        opacityManager.BindApi(clientApi);

        sender = clientApi.NetClient.GetNetworkSender<VisualChannel>(this);
        var receiver = clientApi.NetClient.GetNetworkReceiver<VisualChannel>(
            this,
            _ => new PacketDataCollection<ToolEffectPacket>());
        receiver.RegisterPacketHandler<ToolEffectPacket>(
            VisualChannel.ToolCue,
            packet =>
            {
                if (packet != null && inbox.Count < 64) inbox.Enqueue((packet, Stopwatch.GetTimestamp()));
            });

        clientApi.ClientManager.DisconnectEvent += ClearReplay;
        UnitySceneManager.activeSceneChanged += OnSceneChanged;

        if (!hookedToolEvent)
        {
            ToolItemManager.BoundAttackToolUsed += OnLocalAttackToolUsed;
            hookedToolEvent = true;
        }

        plugin.RegisterClientCommands(clientApi);
        log("[visuals] client.ready");
    }

    internal void Unhook()
    {
        if (hookedToolEvent)
        {
            ToolItemManager.BoundAttackToolUsed -= OnLocalAttackToolUsed;
            hookedToolEvent = false;
        }
        if (api != null) api.ClientManager.DisconnectEvent -= ClearReplay;
        UnitySceneManager.activeSceneChanged -= OnSceneChanged;
        ClearReplay();
    }

    private void OnSceneChanged(UnityEngine.SceneManagement.Scene _, UnityEngine.SceneManagement.Scene __) => ClearReplay();

    private void ClearReplay()
    {
        while (inbox.TryDequeue(out _)) { }
        pool.ClearActive();
    }

    internal void Tick()
    {
        if (!inbox.TryPeek(out var next)) return;
        if (CombatTiming.IsWindowOpen) CombatTiming.ObserveBacklog("ToolCue", inbox.Count, next.QueuedAt);
        bool rendered = false;
        for (int remaining = 32; remaining > 0 && inbox.TryPeek(out next); remaining--)
        {
            if (Stopwatch.GetTimestamp() - next.QueuedAt >= CueLifetime)
            {
                inbox.TryDequeue(out _);
                continue;
            }
            if (!CosmeticFrameBudget.CanStart(firstInLane: !rendered) || !inbox.TryDequeue(out var item)) break;
            rendered = true;
            long started = CosmeticFrameBudget.StartItem();
            HandleIncoming(item.Packet);
            CosmeticFrameBudget.FinishItem("ToolCue.Replay", started);
        }
    }

    internal bool TryEmitToolCue(
        string toolName,
        bool forcePoison = false,
        bool bypassSameSceneCheck = false,
        float overrideVx = float.NaN,
        float overrideVy = float.NaN)
    {
        if (api == null || sender == null || !api.NetClient.IsConnected) return false;
        if (!ToolEffectRules.IsValidToolName(toolName)) return false;

        if (ToolEffectRules.IsHandledBySsmp(toolName))
        {
            skippedSsmpCount++;
            return false;
        }

        if (!bypassSameSceneCheck && CountSameScenePeers() == 0)
            return false;

        if (!sendLimiter.TryAcquire(Time.unscaledTimeAsDouble))
            return false;

        var hero = HeroController.instance;
        if (hero == null) return false;

        bool onWall = hero.IsOnWall();
        bool facingRight = hero.cState != null && hero.cState.facingRight;
        if (onWall) facingRight = !facingRight;
        float facing = facingRight ? 1f : -1f;

        Vector3 spawnPos = hero.transform.position + new Vector3(0.45f * facing, 0.15f, 0f);
        float vx = 0f;
        float vy = 0f;

        try
        {
            var tool = ToolItemManager.GetToolByName(toolName);
            if (tool != null)
            {
                var usage = tool.Usage;
                spawnPos += new Vector3(usage.ThrowOffset.x * facing, usage.ThrowOffset.y, 0f);
                if (usage.ThrowVelocity.sqrMagnitude > 0.01f)
                {
                    vx = usage.ThrowVelocity.x * facing;
                    vy = usage.ThrowVelocity.y;
                }
            }
        }
        catch
        {
            // Fall back to rule defaults when tool metadata is unavailable.
        }

        if (!float.IsNaN(overrideVx)) vx = overrideVx;
        if (!float.IsNaN(overrideVy)) vy = overrideVy;

        var flags = ToolEffectFlags.None;
        try
        {
            if (forcePoison || (Gameplay.PoisonPouchTool != null && Gameplay.PoisonPouchTool.IsEquipped))
                flags |= ToolEffectFlags.Poisoned;
            if (Gameplay.ZapImbuementTool != null && Gameplay.ZapImbuementTool.IsEquipped)
                flags |= ToolEffectFlags.ZapImbued;
        }
        catch
        {
            // Ignore optional tint queries if gameplay globals are not initialized yet.
        }
        if (onWall) flags |= ToolEffectFlags.OnWall;

        var packet = new ToolEffectPacket
        {
            ToolName = toolName.Trim(),
            Scene = UnitySceneManager.GetActiveScene().name ?? "",
            X = spawnPos.x,
            Y = spawnPos.y,
            Facing = facing,
            VelocityX = vx,
            VelocityY = vy,
            Flags = (byte)flags
        };

        sender.SendCollectionData(VisualChannel.ToolCue, packet);
        sentCount++;
        return true;
    }

    private void OnLocalAttackToolUsed(AttackToolBinding binding)
    {
        try
        {
            var tool = ToolItemManager.GetBoundAttackTool(binding, ToolEquippedReadSource.Active);
            if (tool == null) return;
            TryEmitToolCue(tool.name);
        }
        catch (Exception ex)
        {
            log($"[visuals] tool.sendFailed error={ex.GetType().Name}");
        }
    }

    private void HandleIncoming(ToolEffectPacket packet)
    {
        if (api == null || !api.NetClient.IsConnected) return;
        receivedCount++;

        string activeScene = UnitySceneManager.GetActiveScene().name ?? "";
        if (!string.IsNullOrEmpty(packet.Scene) &&
            !string.Equals(packet.Scene, activeScene, StringComparison.Ordinal))
        {
            return;
        }

        Transform? followTarget = null;
        Vector3 origin = new(packet.X, packet.Y, 0f);
        foreach (var peer in api.ClientManager.Players)
        {
            if (peer == null || peer.Id != packet.SenderId || !peer.IsInLocalScene) continue;
            if (peer.PlayerContainer != null)
            {
                followTarget = peer.PlayerContainer.transform.Find("Player Prefab") ?? peer.PlayerContainer.transform;
                origin.z = followTarget.position.z;
            }
            break;
        }

        bool spawned = pool.TrySpawn(
            packet.SenderId,
            packet.ToolName,
            origin,
            packet.Facing,
            packet.VelocityX,
            packet.VelocityY,
            (ToolEffectFlags)packet.Flags,
            followTarget,
            isToolEffectsEnabled());

        if (TestRuntime.IsRoomTest)
        {
            log($"[visuals] tool.recv sender={packet.SenderId} tool={packet.ToolName} spawned={spawned} active={pool.ActiveCount} alpha={pool.LastSpawnedAlpha:0.###} opacity={TeammateOpacityManager.CurrentOpacity:0.###}");
        }
    }

    private int CountSameScenePeers()
    {
        if (api == null) return 0;
        int count = 0;
        foreach (var peer in api.ClientManager.Players)
        {
            if (peer != null && peer.IsInLocalScene) count++;
        }
        if (count > 0) return count;

        // Fallback to RoomClient Presence roster to stay immune to SSMP 0.3.1's
        // "Could not find player data for player entering scene" AlreadyInScene quirk.
        string activeScene = UnitySceneManager.GetActiveScene().name ?? "";
        string localBaseScene = string.IsNullOrEmpty(activeScene) ? "" : GameManager.GetBaseSceneName(activeScene);
        var room = RoomPlugin.Client;
        if (room != null && room.IsConnected && !string.IsNullOrEmpty(localBaseScene))
        {
            foreach (var row in room.Teammates())
            {
                if (row.Own || row.Offline) continue;
                bool sameRoom = row.State.Length == 0 ||
                                string.Equals(row.State, "Down", StringComparison.Ordinal) ||
                                string.Equals(GameManager.GetBaseSceneName(row.State), localBaseScene, StringComparison.Ordinal);
                if (sameRoom) count++;
            }
        }
        return count;
    }
}
#endif
