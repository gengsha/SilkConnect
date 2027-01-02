#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine.SceneManagement;
using Stopwatch = System.Diagnostics.Stopwatch;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using SilkConnect.Api;
using SilkConnect.Combat;
using SilkConnect.Progress;
using SilkConnect.Rescue;
using SSMP.Api.Client;
using SSMP.Api.Client.Networking;
using SSMP.Api.Command.Client;
using SSMP.Api.Server;
using SSMP.Api.Server.Networking;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SilkConnect.Room;

[BepInPlugin("org.silkconnect.room", "SilkConnect Room", PluginVersion.Current)]
[BepInDependency("ssmp")]
public sealed class RoomPlugin : BaseUnityPlugin
{
    internal static RoomClient? Client { get; private set; }
    internal static RoomServer? Server { get; private set; }
    internal static SilkExtensionTransport? ExtensionTransport { get; private set; }
    private ConfigEntry<KeyCode>? randomTeleportKey;

    private void Start() => ModPackCompatibility.Install(LogRoom);

    private void Update()
    {
        ChatComposition.Observe();
        Server?.TickLifecycle();
        ExtensionTransport?.Tick();
        CheckRandomTeleportHotkey();
    }

    private void CheckRandomTeleportHotkey()
    {
        var key = randomTeleportKey?.Value ?? KeyCode.F3;
        if (key == KeyCode.None || !Input.GetKeyDown(key)) return;
        if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
            Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt) ||
            Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            return;
        TriggerRandomTeleportHotkey();
    }

    internal static bool TriggerRandomTeleportHotkey()
    {
        if (Client is not { } client || client.Teleport is not { } teleport) return false;
        if (RoomHud.TeleportHotkeySuppressionReason(client, ChatComposition.Active) != null) return false;
        return teleport.ExecuteRandomSequence();
    }

    internal const string SupportedGameVersion = "1.1.33502";
    internal const string SupportedSteamBuild = "27590378";
    private static readonly Guid SupportedGameAssemblyMvid = new("9e0890be-ad49-454a-a4b0-2f9409d521ae");

    internal static bool SupportedGameBuild => Application.version == SupportedGameVersion &&
        typeof(HealthManager).Module.ModuleVersionId == SupportedGameAssemblyMvid;

    private readonly CutsceneAvatarVisibility cutsceneAvatars = new();
    private void OnDisable() => cutsceneAvatars.Restore();
    private void OnDestroy()
    {
        cutsceneAvatars.Restore();
        RoomPause.Uninstall();
        ModPackCompatibility.Release();
        SsmpLocalNameplate.ReleaseMaterials();
        DisconnectReturn.Reset();
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused) ChatComposition.Reset();
    }

    private void LateUpdate()
    {
        RoomEventTrace.MarkFrame();
        using var roomTrace = RoomEventTrace.Measure("RoomPlugin.LateUpdate");
        using var syncFrame = PerformanceTrace.BeginSync(15);
        long traceStarted = PerformanceTrace.Enabled ? Stopwatch.GetTimestamp() : 0;
        Client?.DrainIncoming();
        Client?.TickCombat();
        cutsceneAvatars.Tick(Client);
        Client?.TickMapPurchase();
        Client?.TickPresence();
        Client?.TickMap();
        Client?.TickTeleport();
        Client?.JoinConfirmation?.Tick();
        if (Client is { } client) Hud?.Refresh(client);
        if (traceStarted != 0 && Stopwatch.GetTimestamp() - traceStarted >= Stopwatch.Frequency / 100)
        {
            var manager = GameManager.instance;
            var hero = HeroController.instance;
            int flags = (manager != null && manager.GameState == GlobalEnums.GameState.PLAYING ? 1 : 0) |
                (manager != null && manager.IsInSceneTransition ? 2 : 0) | (manager != null && manager.isPaused ? 4 : 0) |
                (hero != null && !hero.cState.dead ? 8 : 0) | (hero != null && hero.controlReqlinquished ? 16 : 0) |
                (hero != null && hero.CanInput() ? 32 : 0);
            PerformanceTrace.Mark(15, 10, flags);
        }
    }

    internal static RoomHud? Hud { get; private set; }

    private void OnGUI()
    {
        if (Client is { } client)
        {
            Hud?.HandleRankingKey(client, Event.current);
            client.DrawMapOverlay();
        }
    }

    private void LogRoom(string message)
    {
        Logger.LogInfo($"{TestRuntime.LogPrefix()} {message}");
        ProbePlugin.Instance?.RecordExternalLog("room", message);
    }

    private void Awake()
    {
        var ssmp = Chainloader.PluginInfos["ssmp"].Instance.GetType().Assembly;
        ChatComposition.Install(ssmp, message => Logger.LogWarning(message));
        SsmpPingDisplay.Install(ssmp, message => Logger.LogWarning(message));
        SsmpLocalNameplate.Install(ssmp, message => Logger.LogWarning(message));
        SsmpCrestCompatibility.Install(ssmp, message => Logger.LogWarning(message));
        SsmpSlashCompatibility.Install(ssmp, message => Logger.LogWarning(message));
        Client = new RoomClient(LogRoom);
        RoomPause.Install(LogRoom);
        var status = Config.Bind("Interface", "TeammateStatus", false, "Show read-only health and connection state for teammates.");
        randomTeleportKey = Config.Bind("Interface", "RandomTeleportKey", KeyCode.F3,
            "Hotkey to teleport to online teammates in a random sequence.");
        bool statusProbe = TestRuntime.IsRoomTest && TestRuntime.HasArgument("--silkconnect-teammate-status");
        Hud = new RoomHud(() => status.Value || statusProbe);
        var ranking = Config.Bind("Cooperation", "BossDamageRanking", false, "Show the room's Boss and encounter damage ranking.");
        Func<bool> readRankBoss = () => TestRuntime.IsRoomTest
            ? (TestRuntime.HasArgument("--silkconnect-boss-ranking") || ranking.Value) : ranking.Value;
        var syncEncounterDefeats = Config.Bind("Cooperation", "SyncEncounterDefeats", true,
            "Sync defeated Boss and multi-wave arena states to teammates who have not cleared them.");
        Func<bool> readSyncEncounterDefeats = () => TestRuntime.IsRoomTest
            ? (!TestRuntime.HasArgument("--silkconnect-no-encounter-defeat-sync") && syncEncounterDefeats.Value)
            : syncEncounterDefeats.Value;
        Server = new RoomServer(LogRoom, readRankBoss, readSyncEncounterDefeats);
        ClientAddon.RegisterAddon(Client);
        ServerAddon.RegisterAddon(Server);
        ExtensionTransport = new SilkExtensionTransport(LogRoom);
        ExtensionTransport.RegisterAddons();
        SilkConnectApi.Transport = ExtensionTransport;
        SilkConnectApiBridge.AttachRoom(Client, Server);
    }
}

internal sealed class RoomPacket : IPacketData
{
    internal const string AddonId = "SilkConnect";
    internal const string Protocol = "81";
    internal string Session = "";
    internal ushort Player;
    internal ulong Connection;
    internal uint Revision;
    internal int Visit;
    internal string Scene = "";
    internal int Slot;
    internal bool Connected;
    internal bool IsSelf;
    internal bool CombatCapable;
    internal bool QuestStage;
    internal bool SyncEncounterDefeats;
    internal string Name = "";

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet)
    {
        packet.Write(Session);
        packet.Write(Player);
        packet.Write(Connection);
        packet.Write(Revision);
        packet.Write(Visit);
        packet.Write(Scene);
        packet.Write(Slot);
        packet.Write(Connected);
        packet.Write(IsSelf);
        packet.Write(CombatCapable);
        if (MemberVisit.SupportsQuestStage(Scene)) packet.Write(QuestStage);
        packet.Write(SyncEncounterDefeats);
        packet.Write(Name);
    }

    public void ReadData(IPacket packet)
    {
        Session = packet.ReadString();
        Player = packet.ReadUShort();
        Connection = packet.ReadULong();
        Revision = packet.ReadUInt();
        Visit = packet.ReadInt();
        Scene = packet.ReadString();
        Slot = packet.ReadInt();
        Connected = packet.ReadBool();
        IsSelf = packet.ReadBool();
        CombatCapable = packet.ReadBool();
        QuestStage = MemberVisit.SupportsQuestStage(Scene) && packet.ReadBool();
        SyncEncounterDefeats = packet.ReadBool();
        Name = packet.ReadString();
    }
}

internal sealed class RoomClient : ClientAddon, IClientCommand
{
    private readonly Action<string> log;
    private const int ReceivesPerFrame = 32;
    private static readonly long ReceiveBudgetTicks = Math.Max(1, Stopwatch.Frequency / 1000);
    private readonly RoomReceiveQueue<RoomMessage> incoming = new();
    private bool drainingIncoming;
    private int receiveFrame = -1, frameProcessed;
    private RoomReceivePolicy.ReliableBudget frameReliable;
    private long receiveSpent;
    private long deliveredReliable, deliveredState;
    private long fencedWorldPoses, coalescedWorldPoses, expiredWorldPoses, deliveredWorldPoses;
    private long maxLatestLatency, maxFirstLatency;
    private readonly Dictionary<ushort, MemberVisit> members = new();
    private IClientAddonNetworkSender<RoomMessage>? sender;
    private string session = "";
    private string localScene = "";
    internal uint PresentationAudienceRevision { get; private set; }
    internal bool HasSceneAudience { get; private set; }

    private bool IsRemotePlayerOnline(ushort id)
    {
        bool inNativeClient = Api?.ClientManager.GetPlayer(id) != null;
        bool inLocalServer = RoomPlugin.Server?.HasConnectedPlayer(id) == true;
        bool hasFreshPresence = teammateStatus.TryGetValue(id, out var status) &&
            status.Presence != null &&
            Time.unscaledTime - status.Received < PresenceCadence.FreshnessSeconds;
        return PresenceCadence.IsPeerOnline(inNativeClient, inLocalServer, hasFreshPresence);
    }

    internal bool HasQuestStagePeer()
    {
        if (localParticipant is not { } self || !MemberVisit.SupportsQuestStage(localScene)) return false;
        foreach (var pair in members)
            if (pair.Key != self.Player && pair.Value.QuestStage && pair.Value.IsInScene(localScene) &&
                IsRemotePlayerOnline(pair.Key)) return true;
        return false;
    }

    private void RefreshSceneAudience()
    {
        HasSceneAudience = false;
        if (localParticipant is not { } self || localScene.Length == 0) return;
        foreach (var pair in members)
            if (pair.Key != self.Player && pair.Value.IsInScene(localScene) && IsRemotePlayerOnline(pair.Key))
            {
                HasSceneAudience = true;
                break;
            }
    }

    private void MarkRemoteDisconnected(ushort id, string reason)
    {
        if (!members.TryGetValue(id, out var member) || !member.MarkDisconnectedLocally()) return;
        PresentationAudienceRevision = unchecked(PresentationAudienceRevision + 1);
        if (teammateStatus.TryGetValue(id, out var prior))
            teammateStatus[id] = (prior.Name, null, Time.unscaledTime);
        RefreshSceneAudience();
        log($"[room] member.local-disconnect localConnection={localConnection} player={id} reason={reason}");
    }
    private CombatRuntime? combat;
    private ProgressRuntime? progress;
    internal TeammateMapService? MapService { get; private set; }
    internal TeammateTeleportRuntime? Teleport { get; private set; }
    internal SaveJoinConfirmation? JoinConfirmation { get; private set; }
    private (ushort Player, ulong Connection)? localParticipant;
    private string localName = "";
    private int? localRttMs;
    private readonly Dictionary<ushort, (string Name, PresencePacket? Presence, float Received)> teammateStatus = new();
    private float nextPresence;
    private uint presenceSequence;
    internal bool HasLocalGameplay => published is { Scene.Length: > 0 };
    internal RankingPacket? CurrentRanking { get; private set; }
    internal bool? RoomSyncEncounterDefeats { get; private set; }
    private readonly RankingOrder rankingOrder = new();
    internal int? LocalRttMs => localRttMs;
    internal bool TryGetLocalParticipant(out ushort player, out ulong connection)
    {
        (player, connection) = localParticipant.GetValueOrDefault();
        return localParticipant.HasValue;
    }
    internal bool IsConnected => session.Length != 0 && Api?.NetClient.IsConnected == true;
    internal string SessionId => session;
    internal string LocalDisplayName => localName;
    internal string LocalSceneName => localScene;
    internal int CurrentVisit => published?.Visit ?? 0;

    internal void FillSameScenePeers(List<SilkPeerSnapshot> destination)
    {
        if (!IsConnected || localParticipant is not { } self || localScene.Length == 0) return;
        foreach (var pair in members)
        {
            if (pair.Key == self.Player || !pair.Value.IsInScene(localScene) || !IsRemotePlayerOnline(pair.Key))
                continue;
            string name = teammateStatus.TryGetValue(pair.Key, out var status) && status.Name.Length > 0
                ? status.Name
                : Api?.ClientManager.GetPlayer(pair.Key)?.Username ?? "";
            destination.Add(new SilkPeerSnapshot(
                pair.Key,
                name,
                pair.Value.Scene,
                pair.Value.Visit,
                pair.Value.Slot,
                pair.Value.Connected,
                isSameScene: true));
        }
    }

    internal bool TryGetPeerVitals(ushort playerId, out SilkPeerVitals vitals)
    {
        vitals = default;
        if (!IsConnected || !teammateStatus.TryGetValue(playerId, out var status) || status.Presence is not { } p)
            return false;
        vitals = new SilkPeerVitals(
            playerId,
            p.Health,
            p.Capacity,
            p.Temporary,
            p.Dead,
            p.HasPosition,
            p.X,
            p.Y,
            Math.Max(0f, Time.unscaledTime - status.Received));
        return true;
    }

    internal bool TryResolveParticipant(ushort playerId, out SceneParticipant participant)
    {
        participant = default;
        if (!IsConnected) return false;
        if (localParticipant is { } self && self.Player == playerId)
        {
            participant = new SceneParticipant(self.Player, self.Connection, CurrentVisit);
            return true;
        }
        if (members.TryGetValue(playerId, out var member) && member.Connected && member.Stamp.Connection != 0)
        {
            participant = new SceneParticipant(playerId, member.Stamp.Connection, member.Visit);
            return true;
        }
        return false;
    }
    private int localConnection;
    private uint revision;
    private uint progressSlotRevision;
    private string? compatibilityNotice;
    private (int Visit, string Scene, int Slot)? published;
    internal IClientApi? Api { get; private set; }

    internal RoomClient(Action<string> log) => this.log = log;
    protected override string Name => RoomPacket.AddonId;
    protected override string Version => RoomPacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;
    public string Trigger => "/scroom";
    public string[] Aliases => Array.Empty<string>();

    public override void Initialize(IClientApi api)
    {
        Api = api;
        sender = api.NetClient.GetNetworkSender<RoomMessage>(this);
        var receiver = api.NetClient.GetNetworkReceiver<RoomMessage>(this, id => id switch
        {
            RoomMessage.Combat => new PacketDataCollection<CombatPacket>(),
            RoomMessage.CombatPose => new PacketDataCollection<CombatPacket>(),
            RoomMessage.Progress => new PacketDataCollection<ProgressPacket>(),
            RoomMessage.Ranking => new PacketDataCollection<RankingPacket>(),
            RoomMessage.Presence => new PresencePacket(),
            RoomMessage.Teleport => new PacketDataCollection<TeleportPacket>(),
            RoomMessage.WorldAuxiliary => new PacketDataCollection<WorldAuxPacket>(),
            _ => new PacketDataCollection<RoomPacket>()
        });
        receiver.RegisterPacketHandler<RoomPacket>(RoomMessage.Member, packet =>
            QueueIncoming(RoomMessage.Member, "recv:Member", packet));
        receiver.RegisterPacketHandler<CombatPacket>(RoomMessage.Combat, packet =>
            QueueIncoming(RoomMessage.Combat, "recv:Combat", packet));
        receiver.RegisterPacketHandler<CombatPacket>(RoomMessage.CombatPose, packet =>
            QueueIncoming(RoomMessage.CombatPose, "recv:CombatPose", packet));
        receiver.RegisterPacketHandler<WorldAuxPacket>(RoomMessage.WorldAuxiliary, packet =>
            QueueIncoming(RoomMessage.WorldAuxiliary, "recv:WorldAuxiliary", packet));
        if (RoomPlugin.SupportedGameBuild)
        {
            try { combat = new CombatRuntime(this, log); SyncStartupWarmup.Run(log); combat.PrewarmNativeCombat(log); }
            catch (Exception ex)
            {
                log($"[room] combat disabled: native hook initialization failed: {ex.GetBaseException().Message}");
                compatibilityNotice = "SilkConnect 战斗同步初始化失败。此客户端无法加入 SilkConnect 房间同步。";
            }
            progress = new ProgressRuntime(this, log);
            MapService = new TeammateMapService(new HarmonyLib.Harmony("org.silkconnect.map"));
            Teleport = new TeammateTeleportRuntime(this, log);
            JoinConfirmation = new SaveJoinConfirmation(this, api.UiManager.GetType(), log);
            DisconnectReturn.Install(api.UiManager.GetType());
        }
        else
        {
            log($"[room] combat, progress and teleport disabled: unsupported Silksong build {Application.version} ({typeof(HealthManager).Module.ModuleVersionId})");
            compatibilityNotice = $"SilkConnect 当前不支持此游戏构建（{Application.version}）。当前支持 Steam {RoomPlugin.SupportedGameVersion} / {RoomPlugin.SupportedSteamBuild}。此客户端无法加入 SilkConnect 房间同步。";
        }
        receiver.RegisterPacketHandler<ProgressPacket>(RoomMessage.Progress, packet =>
            QueueIncoming(RoomMessage.Progress, "recv:Progress", packet));
        receiver.RegisterPacketHandler<RankingPacket>(RoomMessage.Ranking, packet =>
            QueueIncoming(RoomMessage.Ranking, "recv:Ranking", packet));
        receiver.RegisterPacketHandler<PresencePacket>(RoomMessage.Presence, packet =>
            QueueIncoming(RoomMessage.Presence, "recv:Presence", packet));
        receiver.RegisterPacketHandler<TeleportPacket>(RoomMessage.Teleport, packet =>
            QueueIncoming(RoomMessage.Teleport, "recv:Teleport", packet));
        api.ClientManager.ConnectEvent += Connected;
        api.ClientManager.DisconnectEvent += Disconnected;
        api.ClientManager.PlayerEnterSceneEvent += player =>
        {
            Native("enter", player);
            RefreshSceneAudience();
            // SSMP routes entry to the destination scene and positions the avatar before this event.
            // The add-on visit arrives separately, after gameplay is ready, for combat and progress.
            if (player.PlayerContainer is not { } container || !container.activeInHierarchy) return;
            PlayerMotion.BeginVisit(container.transform);
            log($"[room] avatar localConnection={localConnection} player={player.Id} scene={UnityEngine.SceneManagement.SceneManager.GetActiveScene().name} visible=True");
        };
        api.ClientManager.PlayerLeaveSceneEvent += player => Native("leave", player);
        api.ClientManager.PlayerDisconnectEvent += player =>
        {
            if (player == null) return;
            Native("disconnect", player);
            MarkRemoteDisconnected(player.Id, "native-disconnect");
        };
        api.CommandManager.RegisterCommand(this);
        api.CommandManager.RegisterCommand(new TeammateTeleportCommand(this));
        api.CommandManager.RegisterCommand(new RoomHudCommand(this));
        if (TestRuntime.IsRoomTest) TestRuntime.NotifyClientReady(log);
        log("[room] client.ready");
    }

    private void Connected()
    {
        incoming.Reset();
        receiveFrame = -1;
        deliveredReliable = deliveredState = maxLatestLatency = maxFirstLatency = 0;
        fencedWorldPoses = coalescedWorldPoses = expiredWorldPoses = deliveredWorldPoses = 0;
        drainingIncoming = false;
        session = Guid.NewGuid().ToString("N");
        localConnection++;
        revision = 0;
        progressSlotRevision = 0;
        published = null;
        members.Clear();
        teammateStatus.Clear();
        nextPresence = 0;
        presenceSequence = 0;
        localParticipant = null;
        localName = "";
        localRttMs = null;
        HasSceneAudience = false;
        SsmpPingDisplay.Reset();
        CurrentRanking = null; rankingOrder.Clear();
        RoomSyncEncounterDefeats = null;
        MapService?.Clear();
        Teleport?.Reset();
        if (compatibilityNotice != null) Api?.UiManager.ChatBox?.AddMessage(compatibilityNotice);
        SilkConnectApiBridge.NotifyConnectionChanged(true);
        log($"[room] client.connected localConnection={localConnection}");
    }

    private void Disconnected()
    {
        incoming.Reset();
        drainingIncoming = false;
        combat?.Reset();
        progress?.ResetConnection();
        MapService?.Clear();
        Teleport?.Reset();
        members.Clear();
        teammateStatus.Clear();
        nextPresence = 0;
        presenceSequence = 0;
        localParticipant = null;
        localName = "";
        localRttMs = null;
        HasSceneAudience = false;
        SsmpPingDisplay.Reset();
        CurrentRanking = null; rankingOrder.Clear();
        RoomSyncEncounterDefeats = null;
        session = "";
        localScene = "";
        published = null;
        log($"[room] client.disconnected localConnection={localConnection}");
        SilkConnectApiBridge.NotifyConnectionChanged(false);
        RoomPause.Interrupt();
        JoinConfirmation?.Disconnected();
    }

    private void QueueIncoming(RoomMessage kind, string channel, object packet)
    {
        if (packet is WorldAuxPacket auxiliary && !auxiliary.Valid) { log("[room] dropped invalid world auxiliary packet"); return; }
        int generation = incoming.Generation;
        if (TestRuntime.InterceptPacket is { } hook && InterceptIncoming(hook, generation, kind, channel, packet)) return;
        EnqueueIncoming(generation, kind, packet);
    }

    private bool InterceptIncoming(Func<string, object, Action, bool> hook, int generation,
        RoomMessage kind, string channel, object packet) => hook(channel, packet, () =>
            EnqueueIncoming(generation, kind, packet));

    private void EnqueueIncoming(int generation, RoomMessage kind, object packet)
    {
        RoomEventTrace.Mark("client.enqueue", packet, kind, depth: incoming.Count, generation: generation);
        int priorDepth = incoming.StateCount;
        long priorCoalesced = incoming.Coalesced;
        RoomReceivePolicy.Enqueue(incoming, generation, kind, packet, session, Stopwatch.GetTimestamp());
        if (packet is CombatPacket { Kind: CombatKind.WorldPoseBatch or CombatKind.WorldPose })
        {
            // Count accepted samples, including replacements, not the batch envelope.
            long replaced = incoming.Coalesced - priorCoalesced;
            coalescedWorldPoses += replaced;
            if (incoming.ReliableCount != 0) fencedWorldPoses += incoming.StateCount - priorDepth + replaced;
        }
    }

    internal void DrainIncoming()
    {
        if (drainingIncoming || incoming.Count == 0) return;
        if (receiveFrame != Time.frameCount)
        {
            receiveFrame = Time.frameCount;
            frameProcessed = 0; frameReliable = default; receiveSpent = 0;
        }
        // BeforeHit also calls this method. It must consume the SAME frame allowance.
        if (frameProcessed >= ReceivesPerFrame || receiveSpent >= ReceiveBudgetTicks) return;
        drainingIncoming = true;
        long started = Stopwatch.GetTimestamp();
        var trace = PerformanceTrace.BeginSync(5);
        try
        {
            using var measurement = CombatTiming.MeasureWindow("RoomClient.DrainIncoming");
            long now = started, deadline = started + ReceiveBudgetTicks - receiveSpent;
            int applied = 0, depth = incoming.Count;
            long longestWait = 0, firstWait = 0;
            while (frameReliable.TryTake(incoming, frameProcessed, ReceivesPerFrame, now, deadline, out var next))
            {
                frameProcessed++;
                if (!next.IsState || now < next.ExpiresAt)
                {
                    var applyTrace = PerformanceTrace.BeginSync(6);
                    try
                    {
                        ApplyIncoming(next); applied++;
                        if (next.IsState) deliveredState++; else deliveredReliable++;
                        if (next.IsState && next.Packet is CombatPacket { Kind: CombatKind.WorldPose }) deliveredWorldPoses++;
                    }
                    catch (Exception ex) { log($"[room] client delivery failed for {next.Kind}: {ex}"); }
                    finally
                    {
                        long detail = (long)next.Kind << 32;
                        if (next.Packet is CombatPacket combatPacket) detail |= (uint)combatPacket.Kind;
                        applyTrace.End(detail, always: true);
                    }
                    now = Stopwatch.GetTimestamp();
                    longestWait = Math.Max(longestWait, now - next.EnqueuedAt);
                    firstWait = Math.Max(firstWait, now - next.FirstEnqueuedAt);
                }
                else
                {
                    if (next.Packet is CombatPacket { Kind: CombatKind.WorldPose or CombatKind.WorldPoseBatch }) expiredWorldPoses++;
                    now = Stopwatch.GetTimestamp();
                }
            }
            maxLatestLatency = Math.Max(maxLatestLatency, longestWait);
            maxFirstLatency = Math.Max(maxFirstLatency, firstWait);
            CombatTiming.ObserveRoomQueue(depth, applied, incoming.Count, longestWait);
            if (PerformanceTrace.Enabled)
            {
                PerformanceTrace.Mark(14, 10, incoming.ReliableCount);
                PerformanceTrace.Mark(14, 11, incoming.StateCount);
                PerformanceTrace.Mark(14, 12, incoming.Coalesced);
                PerformanceTrace.Mark(14, 13, incoming.Skipped);
                PerformanceTrace.Mark(14, 14, longestWait);
                PerformanceTrace.Mark(14, 15, firstWait);
                PerformanceTrace.Mark(14, 16, applied);
                PerformanceTrace.Mark(14, 17, incoming.Count);
            }
        }
        finally
        {
            receiveSpent += Stopwatch.GetTimestamp() - started;
            trace.End(always: true);
            drainingIncoming = false;
        }
    }

    internal Newtonsoft.Json.Linq.JObject ReceiveInventory() => new()
    {
        ["frame"] = Time.frameCount, ["generation"] = incoming.Generation,
        ["reliableDepth"] = incoming.ReliableCount, ["stateDepth"] = incoming.StateCount,
        ["reliableEstimatedBytes"] = incoming.ReliableBytes, ["peakReliableEstimatedBytes"] = incoming.PeakReliableBytes,
        ["peakReliableDepth"] = incoming.PeakReliableCount,
        ["oldestReliableWaitMs"] = incoming.OldestReliableWait(Stopwatch.GetTimestamp()) * 1000d / Stopwatch.Frequency,
        ["maxDequeuedReliableWaitMs"] = incoming.MaxReliableWait * 1000d / Stopwatch.Frequency,
        // Difference same-generation samples to measure drain rate independently of handler success.
        ["sampleTimeMs"] = Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency,
        ["dequeuedReliable"] = incoming.DrainedReliable, ["dequeuedReliableEstimatedBytes"] = incoming.DrainedReliableBytes,
        ["pressureSkippedAuxFrames"] = incoming.PressureSkipped,
        ["coalesced"] = incoming.Coalesced, ["skipped"] = incoming.Skipped,
        ["deliveredReliable"] = deliveredReliable, ["deliveredState"] = deliveredState,
        ["fencedWorldPoses"] = fencedWorldPoses, ["coalescedWorldPoses"] = coalescedWorldPoses,
        ["expiredWorldPoses"] = expiredWorldPoses, ["deliveredWorldPoses"] = deliveredWorldPoses,
        ["maxLatestDeliveryMs"] = maxLatestLatency * 1000d / Stopwatch.Frequency,
        ["maxFirstDeliveryMs"] = maxFirstLatency * 1000d / Stopwatch.Frequency,
        ["receiveBudgetMs"] = 1, ["reliablePerFrame"] = RoomReceivePolicy.ReliableBudget.TotalLimit,
        ["nonAuxReliablePerFrame"] = RoomReceivePolicy.ReliableBudget.NonAuxLimit, ["totalPerFrame"] = ReceivesPerFrame,
        ["motionLifetimeMs"] = 250, ["presenceLifetimeMs"] = 1000,
        ["semantics"] = "delivery-to-handler counters; handlers still validate session/epoch/visit"
    };

    private void ApplyIncoming(RoomReceiveQueue<RoomMessage>.Delivery delivery)
    {
        using var roomTrace = RoomEventTrace.Measure("client.apply", delivery.Packet, delivery.Kind, queuedAt: delivery.EnqueuedAt, depth: incoming.Count, generation: incoming.Generation);
        switch (delivery.Packet)
        {
            case RoomPacket packet: Receive(packet); break;
            case WorldAuxPacket packet when IsConnected && packet.Session == session && published is { } current &&
                packet.Visit == current.Visit:
                combat?.ReceiveAuxiliary(packet); break;
            case CombatPacket packet:
                packet.PoseQueuedAt = delivery.EnqueuedAt;
                ReceiveCombat(packet);
                break;
            case ProgressPacket packet when IsConnected && packet.Session == session && published is { Slot: > 0 } &&
                packet.RoomRevision >= progressSlotRevision && packet.RoomRevision <= revision:
                progress?.Receive(packet);
                break;
            case RankingPacket packet: ReceiveRanking(packet); break;
            case PresencePacket packet: ReceivePresence(packet); break;
            case TeleportPacket packet when IsConnected && packet.Session == session:
                Teleport?.ReceiveReply(packet);
                break;
        }
    }

    private void ReceiveRanking(RankingPacket packet)
    {
        if (!IsConnected || packet.Session != session || published is not { } current ||
            current.Visit != packet.Visit || current.Scene.Length == 0 ||
            !rankingOrder.Accept(packet.EncounterId, packet.Attempt, packet.Epoch, packet.Revision)) return;
        // Empty baselines clear the board for their scope without hiding a different active board.
        if (packet.Rows.Length != 0 || CurrentRanking is not { } prior || prior.EncounterId == packet.EncounterId)
            CurrentRanking = packet;
        if (packet.Enabled && TestRuntime.IsRoomTest)
            log($"[ranking] epoch={packet.Epoch} rev={packet.Revision} damage={string.Join(",", packet.Rows.Select(row => $"{row.Name}={row.Damage}"))}");
    }

    private bool TrySend(Action send)
    {
        if (!IsConnected) return false;
        try { send(); return true; }
        catch (InvalidOperationException) when (!IsConnected) { return false; }
    }

    private void DispatchSend(string channel, object packet, Action send)
    {
        RoomEventTrace.Mark("client.submit", packet, outcome: channel);
        if (TestRuntime.InterceptPacket is { } hook && hook(channel, packet, () => TrySend(send))) return;
        TrySend(send);
    }

    internal void Sample(int visit, string scene, int slot)
    {
        if (localScene != scene)
        {
            localScene = scene;
            RefreshSceneAudience();
        }
        combat?.Sample(visit, scene);
        if (combat == null || !IsConnected || sender == null) return;
        if (published != (visit, scene, slot))
        {
            if (slot != published?.Slot)
            {
                progress?.ResetConnection();
                progressSlotRevision = revision + 1;
            }
            CurrentRanking = null; rankingOrder.Clear();
            published = (visit, scene, slot);
            nextPresence = 0;
            var visitPacket = new RoomPacket
            {
                Session = session, Revision = ++revision, Visit = visit, Scene = scene, Slot = slot, Connected = true, CombatCapable = combat != null,
                QuestStage = QuestProgress.CanHostQuestStage(scene)
            };
            DispatchSend("send:Visit", visitPacket, () => sender.SendCollectionData(RoomMessage.Visit, visitPacket));
        }
        progress?.Sample(visit, scene, slot);
    }

    internal void OfferProgress(ProgressId id)
    {
        if (!IsConnected || sender == null || published is not { Scene.Length: > 0 }) return;
        var packet = new ProgressPacket
        {
            Session = session, RoomRevision = revision, Id = id
        };
        DispatchSend("send:Progress", packet, () =>
        {
            if (!IsConnected || packet.Session != session || packet.RoomRevision != revision) return;
            if (TryGetLocalParticipant(out var player, out var connection) &&
                RoomPlugin.Server?.OfferLocalProgress(player, connection, packet) == true) return;
            sender?.SendCollectionData(RoomMessage.Progress, packet);
        });
    }

    internal bool ProbeInterruptNextKeyCommit() => progress?.ProbeInterruptNextKeyCommit() == true;
    internal void TickCombat() { using var trace = PerformanceTrace.BeginSync(7); combat?.Tick(); }
    internal void TickMapPurchase() { using var trace = PerformanceTrace.BeginSync(8); progress?.TickMapPurchase(); }
    internal void EndProjectileVisit() => combat?.EndProjectileVisit();
    internal bool ProbeRetireGloomfly() => combat?.ProbeRetireGloomfly() == true;
    internal bool ProbeSendRetiredTraffic() => combat?.ProbeSendRetiredTraffic() == true;
    internal bool ProbeSong04Bell() => combat?.ProbeSong04Bell() == true;
    internal bool ProbeSong04StaleTraffic() => combat?.ProbeSong04StaleTraffic() == true;
    internal bool ProbeProjectileHold() => combat?.ProbeProjectileHold() == true;
    internal bool ProbeProjectileContact(bool trajectory) => combat?.ProbeProjectileContact(trajectory) == true;
    internal bool ProbeCollectorSpit(bool openAir) => combat?.ProbeCollectorSpit(openAir) == true;
    internal bool ProbeProjectileTraffic(string scenario) => combat?.ProbeProjectileTraffic(scenario) == true;
    internal Newtonsoft.Json.Linq.JObject? ProbeProjectiles() => combat?.ProbeProjectiles();
    private void ReceiveCombat(CombatPacket packet)
    {
        using var measurement = CombatTiming.MeasureSyncFrame("RoomClient.ReceiveCombat", TestRuntime.IsRoomTest ? Time.frameCount : -1);
        if (IsConnected && packet.Session == session) combat?.Receive(packet);
    }

    internal bool MatchesPresentation(CombatPacket packet) => published is { } local && packet.Visit == local.Visit &&
        members.TryGetValue(packet.Attacker, out var member) && member.IsInScene(local.Scene) &&
        member.Stamp.Connection == packet.AttackerConnection && member.Visit == packet.AttackerVisit;
    internal void SendAuxiliary(WorldAuxPacket packet)
    {
        if (!IsConnected || sender == null) return;
        packet.Session = session; packet.Visit = CurrentVisit;
        if (TryGetLocalParticipant(out var player, out var connection) &&
            RoomPlugin.Server?.OfferLocalAuxiliary(player, connection, packet) == true) return;
        sender.SendCollectionData(RoomMessage.WorldAuxiliary, packet);
    }

    internal void SendCombat(CombatPacket packet)
    {
        if (!IsConnected || sender == null) return;
        using var measurement = CombatTiming.MeasureWindow("RoomClient.SendCombat");
        packet.Session = session;
        if (packet.RequiresChunk)
            DispatchSend("send:CombatChunk", packet, () => sender.SendChunkData(packet.IsPose ? RoomMessage.CombatPose : RoomMessage.Combat, packet));
        else if (packet.IsPose)
            DispatchSend("send:CombatPose", packet, () => sender.SendCollectionData(RoomMessage.CombatPose, packet));
        else
            DispatchSend("send:Combat", packet, () => sender.SendCollectionData(RoomMessage.Combat, packet));
    }

    internal void TickMap() { using var trace = PerformanceTrace.BeginSync(10); MapService?.Tick(this); }
    internal void DrawMapOverlay() => MapService?.DrawOverlay(this);
    internal void TickTeleport() { using var trace = PerformanceTrace.BeginSync(11); Teleport?.Tick(); }

    internal void SendTeleportRequest(uint serial, ushort targetPlayer)
    {
        if (!IsConnected || sender == null) return;
        var packet = new TeleportPacket
        {
            Session = session, Serial = serial, TargetPlayer = targetPlayer, Result = TeleportResult.Request
        };
        DispatchSend("send:Teleport", packet, () => sender.SendCollectionData(RoomMessage.Teleport, packet));
    }

    internal (ushort Id, string Name)[] OnlineTeammateNames() =>
        teammateStatus.Where(pair => members.TryGetValue(pair.Key, out var member) && member.Connected && IsRemotePlayerOnline(pair.Key))
            .Select(pair => (pair.Key, pair.Value.Name)).ToArray();

    private static bool IsPeerSpectating(ushort id) =>
        Spectate.SpectateRuntime.IsPeerObserving(id) ||
        RescuePlugin.Client is { } rescue && rescue.Peers.TryGetValue(id, out var peer) && peer.Life == RescueLife.Spectating;

    internal (ushort Id, string Name)[] OnlineTeleportTeammates() =>
        teammateStatus.Where(pair =>
                members.TryGetValue(pair.Key, out var member) &&
                member.Connected &&
                member.Scene.Length > 0 &&
                IsRemotePlayerOnline(pair.Key) &&
                !IsPeerSpectating(pair.Key))
            .Select(pair => (pair.Key, pair.Value.Name))
            .ToArray();

    internal bool? TeammateSharesScene(ushort id, string scene) =>
        members.TryGetValue(id, out var member) && IsRemotePlayerOnline(id) ? member.IsInScene(scene) : null;

    internal IEnumerable<TeammateMapEntry> TeammateMapEntries()
    {
        float now = Time.unscaledTime;
        foreach (var pair in teammateStatus)
        {
            if (!members.TryGetValue(pair.Key, out var member) || !member.Connected || !IsRemotePlayerOnline(pair.Key)) continue;
            var (name, presence, received) = pair.Value;
            bool fresh = presence != null && now - received < PresenceCadence.FreshnessSeconds;
            yield return new TeammateMapEntry(pair.Key, name, member.Scene, fresh,
                fresh && presence!.HasMap, fresh ? presence!.MapX : 0f, fresh ? presence!.MapY : 0f,
                fresh && presence!.Dead);
        }
    }

    private static bool IsDown(HeroController hero) => hero.cState.dead ||
        RescuePlugin.Client is { Down: true } or { Returning: true } or { Resetting: true };

    internal void TickPresence()
    {
        using var trace = PerformanceTrace.BeginSync(9);
        if (!IsConnected || sender == null || !HasLocalGameplay || PlayerData.instance is not { } data ||
            HeroController.instance is not { } hero || Time.unscaledTime < nextPresence) return;
        nextPresence = Time.unscaledTime + 0.25f;
        int capacity = Mathf.Clamp(data.CurrentMaxHealth, 1, 99);
        var pos = hero.transform.position;
        bool hasPos = !float.IsNaN(pos.x) && !float.IsNaN(pos.y) && !float.IsInfinity(pos.x) && !float.IsInfinity(pos.y);
        Vector2 mapPos = default;
        bool hasMap = MapService != null && MapService.TryLocalMapPosition(out mapPos);
        TrySend(() => sender.SendSingleData(RoomMessage.Presence, new PresencePacket
        {
            Session = session, VisitRevision = revision, Sequence = ++presenceSequence,
            IsEcho = false, ClientStampMs = unchecked((uint)Environment.TickCount),
            RttMs = (short)(localRttMs ?? -1),
            Health = (byte)Mathf.Clamp(data.health, 0, capacity), Capacity = (byte)capacity,
            Temporary = (byte)Mathf.Clamp(data.healthBlue, 0, 99), Dead = IsDown(hero),
            HasPosition = hasPos, X = hasPos ? pos.x : 0f, Y = hasPos ? pos.y : 0f,
            HasMap = hasMap, MapX = hasMap ? mapPos.x : 0f, MapY = hasMap ? mapPos.y : 0f
        }));
    }

    private void ReceivePresence(PresencePacket packet)
    {
        if (!IsConnected || packet.Session != session) return;
        if (packet.IsEcho)
        {
            uint elapsed = unchecked((uint)Environment.TickCount - packet.ClientStampMs);
            if (elapsed <= 15000)
            {
                int sample = (int)Math.Min(elapsed, 9999);
                localRttMs = localRttMs.HasValue ? (int)Math.Round(localRttMs.Value * 0.6 + sample * 0.4) : sample;
            }
            return;
        }
        if (!members.TryGetValue(packet.Player, out var member) ||
            !member.Connected || packet.Connection != member.Stamp.Connection || packet.VisitRevision != member.Stamp.Revision ||
            !teammateStatus.TryGetValue(packet.Player, out var prior) ||
            prior.Presence != null && packet.Sequence <= prior.Presence.Sequence) return;
        teammateStatus[packet.Player] = (prior.Name, packet, Time.unscaledTime);
        if (!HasSceneAudience && localScene.Length != 0 && member.IsInScene(localScene))
            RefreshSceneAudience();
    }

    internal IEnumerable<TeammateRow> Teammates()
    {
        if (localParticipant.HasValue && localName.Length > 0 && PlayerData.instance is { } data &&
            HeroController.instance is { } hero)
        {
            int capacity = Mathf.Clamp(data.CurrentMaxHealth, 1, 99);
            var ownPresence = new PresencePacket
            {
                Health = (byte)Mathf.Clamp(data.health, 0, capacity),
                Capacity = (byte)capacity,
                Temporary = (byte)Mathf.Clamp(data.healthBlue, 0, 99),
                Dead = IsDown(hero),
                RttMs = (short)(localRttMs ?? -1)
            };
            yield return new TeammateRow(localName, ownPresence, ownPresence.Dead ? "Down" : "",
                own: true, rttMs: localRttMs, offline: false);
        }

        float now = Time.unscaledTime;
        foreach (var pair in teammateStatus)
        {
            if (!members.TryGetValue(pair.Key, out var member)) continue;
            var (name, presence, received) = pair.Value;
            bool online = member.Connected && IsRemotePlayerOnline(pair.Key);
            if (!online && now - received > 8) continue;
            presence = now - received < PresenceCadence.FreshnessSeconds ? presence : null;
            int? rtt = online && presence is { RttMs: >= 0 } ? presence.RttMs : null;
            yield return new TeammateRow(name, online ? presence : null,
                !online ? "Disconnected" : member.Scene.Length == 0 ? "Loading" :
                presence == null ? "No signal" : presence.Dead ? "Down" : member.IsInScene(localScene) ? "" : member.Scene,
                own: false, rttMs: rtt, offline: !online);
        }
    }

    internal IEnumerable<(ushort Id, string Scene, bool Connected, double SeenAgeSeconds, bool Dead)> SnapshotPresenceSamples()
    {
        float now = Time.unscaledTime;
        foreach (var pair in teammateStatus)
        {
            if (!members.TryGetValue(pair.Key, out var member)) continue;
            var (_, presence, received) = pair.Value;
            double age = Math.Max(0.0, now - received);
            yield return (pair.Key, member.Scene, member.Connected, age, presence is { Dead: true });
        }
    }

    private void Receive(RoomPacket packet)
    {
        if (session.Length == 0 || packet.Session != session) return;
        if (!members.TryGetValue(packet.Player, out var member)) members[packet.Player] = member = new MemberVisit();
        if (!member.Apply(new VisitStamp(packet.Connection, packet.Revision), packet.Visit, packet.Scene, packet.Slot, packet.Connected, packet.QuestStage)) return;
        if (packet.IsSelf && packet.Connected)
        {
            localParticipant = (packet.Player, packet.Connection);
            localName = packet.Name;
            if (RoomSyncEncounterDefeats != packet.SyncEncounterDefeats)
            {
                RoomSyncEncounterDefeats = packet.SyncEncounterDefeats;
                progress?.OnRoomRulesUpdated();
                log($"[room] rules localConnection={localConnection} syncEncounterDefeats={packet.SyncEncounterDefeats}");
            }
        }
        else if (!packet.IsSelf)
        {
            PresentationAudienceRevision = unchecked(PresentationAudienceRevision + 1);
            teammateStatus[packet.Player] = (packet.Name, null, Time.unscaledTime);
            if (packet.Connected && packet.Name.Length != 0)
            {
                List<ushort>? superseded = null;
                foreach (var prior in teammateStatus)
                {
                    if (prior.Key == packet.Player || !string.Equals(prior.Value.Name, packet.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    if (members.TryGetValue(prior.Key, out var stale) && stale.Connected && !IsRemotePlayerOnline(prior.Key))
                        (superseded ??= new List<ushort>()).Add(prior.Key);
                }
                if (superseded != null)
                    foreach (ushort staleId in superseded) MarkRemoteDisconnected(staleId, "superseded-name");
            }
        }
        RefreshSceneAudience();
        log($"[room] member localConnection={localConnection} player={packet.Player} generation={packet.Connection} rev={packet.Revision} visit={packet.Visit} slot={packet.Slot} scene={packet.Scene} present={packet.Connected} questStage={member.QuestStage}");
    }

    private void Native(string action, IClientPlayer player) =>
        log($"[room] native.{action} localConnection={localConnection} player={player.Id} active={player.PlayerContainer?.activeInHierarchy == true}");

    public void Execute(string[] arguments)
    {
        var chat = Api?.UiManager.ChatBox;
        if (chat == null) return;
        if (compatibilityNotice != null) { chat.AddMessage(compatibilityNotice); return; }
        if (session.Length == 0) { chat.AddMessage("SilkConnect: disconnected"); return; }
        var manager = Api!.ClientManager;
        chat.AddMessage($"SilkConnect: {manager.Players.Count + 1} connected, {manager.Players.Count(p => p.PlayerContainer?.activeInHierarchy == true)} teammate(s) here");
    }
}

internal sealed partial class RoomServer : ServerAddon
{
    private readonly Action<string> log;
    private readonly Dictionary<ushort, Entry> entries = new();
    private readonly HashSet<string> gameplayScenes = new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate = new();
    private readonly Dictionary<string, SceneCombatLedger> combatScenes = new()
    {
        [CombatCatalog.CrawlerScene] = new(),
        [CombatCatalog.GloomflyScene] = new(),
        [CombatCatalog.MotherScene] = new(),
        [CombatCatalog.CollectorScene] = new()
    };
    private readonly Dictionary<ushort, EncounterLedger> encounters = new();
    private readonly HitReceiptWindow<CombatPacket> hitReceipts = new();
    private readonly ProgressLedger progress = new();
    private readonly Func<bool> readRankBoss;
    private readonly Func<bool> readSyncEncounterDefeats;
    private bool rankBoss;
    private bool syncEncounterDefeats;
    private bool sessionActive;
    private bool? testRankingOverride;
    private long nextMemberPrune;
    private bool? testSyncEncounterDefeatsOverride;
    private readonly SortedDictionary<uint, CombatPacket> pendingMotherUpdates = new();
    private ulong generation;
    private long nextCombatDeadlineCheck;
    internal IServerApi? Api { get; private set; }
    internal bool RankingEnabled
    {
        get { lock (gate) return rankBoss; }
    }
    internal bool SyncEncounterDefeatsEnabled
    {
        get { lock (gate) return syncEncounterDefeats; }
    }

    internal void SetTestRankingOverride(bool enabled)
    {
        if (!TestRuntime.IsRoomTest) return;
        lock (gate)
        {
            testRankingOverride = enabled;
            rankBoss = enabled;
        }
    }

    internal void SetTestSyncEncounterDefeatsOverride(bool enabled)
    {
        if (!TestRuntime.IsRoomTest) return;
        lock (gate)
        {
            testSyncEncounterDefeatsOverride = enabled;
            syncEncounterDefeats = enabled;
        }
    }

    internal void TickLifecycle()
    {
        bool running = Api?.NetServer.IsStarted == true;
        lock (gate)
        {
            if (running && !sessionActive)
            {
                sessionActive = true;
                rankBoss = testRankingOverride ?? readRankBoss();
                syncEncounterDefeats = testSyncEncounterDefeatsOverride ?? readSyncEncounterDefeats();
            }
            else if (!running && sessionActive)
            {
                sessionActive = false;
            }
            if (running)
            {
                if (Stopwatch.GetTimestamp() >= nextMemberPrune)
                {
                    nextMemberPrune = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
                    PruneDisconnectedEntries();
                }
                FlushPendingVisits();
                FlushWorldReadyDeadlines();
                FlushCombatReadyDeadlines();
                FlushPendingReliableSends();
                FlushWorldPoseBatches();
                if (rankBoss) FlushRankings();
            }
        }
    }

    internal RoomServer(Action<string> log, Func<bool> readRankBoss, Func<bool> readSyncEncounterDefeats)
    {
        this.log = log;
        this.readRankBoss = readRankBoss;
        this.readSyncEncounterDefeats = readSyncEncounterDefeats;
        rankBoss = readRankBoss();
        syncEncounterDefeats = readSyncEncounterDefeats();
    }
    protected override string Name => RoomPacket.AddonId;
    protected override string Version => RoomPacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    private sealed class Entry
    {
        internal readonly ulong Generation;
        internal readonly MemberVisit Visit = new();
        internal RoomPacket? PendingVisit;
        internal long PendingVisitDeadline;
        internal string Session = "";
        internal AttackSequenceWindow Attacks = new();
        internal AttackSequenceWindow Clashes = new();
        internal AttackSequenceWindow CombatPresentations = new();
        internal uint PoseRevision;
        internal uint PresenceSequence;
        internal long NextPresenceEcho;
        internal PresencePacket? LatestPresence, LastPresenceRelay;
        internal long PresenceAt, PresenceRelayAt;
        internal readonly Dictionary<ushort, RankingPush> RankingPushes = new();
        internal readonly Queue<(RoomMessage Message, IPacketData Packet, int Bytes)> PendingReliable = new();
        internal int ReliableWindowBytes;
        internal long ReliableWindowResetAt;
        internal long LastOverflowLogAt;
        internal int ProgressSlot;
        internal bool HasPosition;
        internal float X;
        internal float Y;
        internal bool Dead;
        internal readonly string Name;
        internal Entry(ulong generation, string name)
        {
            Generation = generation;
            Name = new string(name.Where(character => !char.IsControl(character)).Take(24).ToArray());
            if (Name.Length == 0) Name = $"Player {generation}";
        }
    }

    public override void Initialize(IServerApi api)
    {
        Api = api;
        LoadSceneCatalog();
        api.ServerManager.PlayerConnectEvent += player =>
        {
            lock (gate)
            {
                if (!sessionActive)
                {
                    sessionActive = true;
                    rankBoss = testRankingOverride ?? readRankBoss();
                    syncEncounterDefeats = testSyncEncounterDefeatsOverride ?? readSyncEncounterDefeats();
                }
                PruneDisconnectedEntries(excludeId: player.Id);
                if (entries.ContainsKey(player.Id)) RemoveMember(player.Id);
                entries[player.Id] = new Entry(++generation, player.Username);
            }
        };
        api.ServerManager.PlayerDisconnectEvent += Gone;
        api.ServerManager.ServerShutdownEvent += () =>
        {
            lock (gate)
            {
                sessionActive = false;
                entries.Clear();
                worlds.Clear();
                worldReadyDeadlines.Clear();
                encounterWorlds.Clear();
                worldFrames.Clear(); worldCheckpoints.Clear(); worldVisuals.Clear(); encounterCheckpoints.Clear();
                pendingWorldPoses.Clear(); nextWorldPoseFlush = 0;
                hitReceipts.Clear();
                pendingMotherUpdates.Clear();
                progress.Clear();
                auxiliary.Clear(); outcomes.Clear();
                sceneCues.Clear(); journalAwards.Clear(); stageStates.Clear();
                foreach (var encounter in encounters.Values) encounter.Clear();
                foreach (var combat in combatScenes.Values) combat.Clear();
            }
        };
        var receiver = api.NetServer.GetNetworkReceiver<RoomMessage>(this, id => id switch
        {
            RoomMessage.Combat => new PacketDataCollection<CombatPacket>(),
            RoomMessage.CombatPose => new PacketDataCollection<CombatPacket>(),
            RoomMessage.Progress => new PacketDataCollection<ProgressPacket>(),
            RoomMessage.Ranking => new PacketDataCollection<RankingPacket>(),
            RoomMessage.Presence => new PresencePacket(),
            RoomMessage.Teleport => new PacketDataCollection<TeleportPacket>(),
            RoomMessage.WorldAuxiliary => new PacketDataCollection<WorldAuxPacket>(),
            _ => new PacketDataCollection<RoomPacket>()
        });
        receiver.RegisterPacketHandler<RoomPacket>(RoomMessage.Visit, Receive);
        receiver.RegisterPacketHandler<PresencePacket>(RoomMessage.Presence, ReceivePresence);
        receiver.RegisterPacketHandler<TeleportPacket>(RoomMessage.Teleport, ReceiveTeleport);
        receiver.RegisterPacketHandler<ProgressPacket>(RoomMessage.Progress, ReceiveProgress);
        receiver.RegisterPacketHandler<CombatPacket>(RoomMessage.Combat, ReceiveCombat);
        receiver.RegisterPacketHandler<CombatPacket>(RoomMessage.CombatPose, ReceiveCombat);
        receiver.RegisterPacketHandler<WorldAuxPacket>(RoomMessage.WorldAuxiliary, ReceiveAuxiliary);
        api.ServerManager.PlayerChatEvent += e =>
        {
            // Never log player chat outside the isolated QA session.
            if (TestRuntime.IsRoomTest)
                log($"[room] server.chat player={e.Player.Id} length={e.Message.Length}");
        };
        log("[room] server.ready");
    }

    private void Receive(ushort id, RoomPacket packet)
    {
        lock (gate) ReceiveVisit(id, packet);
    }

    private void LoadSceneCatalog()
    {
        for (int i = 0; i < SceneManager.sceneCountInBuildSettings; i++)
            gameplayScenes.Add(Path.GetFileNameWithoutExtension(SceneUtility.GetScenePathByBuildIndex(i)));
        var bundles = Path.Combine(Application.streamingAssetsPath, "aa", "StandaloneWindows64", "scenes_scenes_scenes");
        if (!Directory.Exists(bundles))
        {
            log("[room] addressable scene catalog unavailable: only build settings scenes can join scene ledgers");
            return;
        }
        foreach (var bundle in Directory.EnumerateFiles(bundles, "*.bundle"))
            gameplayScenes.Add(Path.GetFileNameWithoutExtension(bundle));
    }

    private bool IsSsmpScene(ushort id, string scene) => scene.Length != 0 &&
        Api?.ServerManager.GetPlayer(id)?.CurrentScene == scene;

    private void ReceiveVisit(ushort id, RoomPacket packet)
    {
        if (!packet.CombatCapable || !entries.TryGetValue(id, out var entry) || !Guid.TryParseExact(packet.Session, "N", out var token) ||
            !string.Equals(packet.Session, token.ToString("N"), StringComparison.Ordinal) ||
            (entry.Session.Length != 0 && entry.Session != packet.Session) || !packet.Connected ||
            packet.Revision <= (entry.PendingVisit?.Revision ?? entry.Visit.Stamp.Revision) ||
            !entry.Visit.CanApply(new VisitStamp(entry.Generation, packet.Revision), packet.Visit, packet.Scene, packet.Slot, true)) return;
        if (packet.Scene.Length != 0)
        {
            if (!gameplayScenes.Contains(packet.Scene) || packet.Scene.StartsWith("Menu_", StringComparison.OrdinalIgnoreCase) ||
                packet.Scene is "Quit_To_Menu" or "Opening_Sequence") return;
            if (!IsSsmpScene(id, packet.Scene))
            {
                entry.PendingVisit = packet;
                entry.PendingVisitDeadline = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
                return;
            }
        }
        entry.PendingVisit = null;
        CommitVisit(id, entry, packet);
    }

    private void FlushPendingVisits()
    {
        long now = Stopwatch.GetTimestamp();
        foreach (var (id, entry) in entries)
        {
            if (entry.PendingVisit is not { } packet) continue;
            if (now >= entry.PendingVisitDeadline) { entry.PendingVisit = null; continue; }
            if (!IsSsmpScene(id, packet.Scene)) continue;
            entry.PendingVisit = null;
            CommitVisit(id, entry, packet);
        }
    }

    private void CommitVisit(ushort id, Entry entry, RoomPacket packet)
    {
        var previousScene = entry.Visit.Scene;
        var previousVisit = entry.Visit.Visit;
        if (!entry.Visit.Apply(new VisitStamp(entry.Generation, packet.Revision), packet.Visit, packet.Scene, packet.Slot, true, packet.QuestStage)) return;
        bool first = entry.Session.Length == 0;
        entry.Session = packet.Session;
        // Positions from the previous visit cannot authorize a teleport into the new scene.
        entry.HasPosition = false;
        entry.LatestPresence = entry.LastPresenceRelay = null;
        if (previousScene != entry.Visit.Scene || previousVisit != entry.Visit.Visit)
        {
            entry.RankingPushes.Clear();
            var prior = new SceneParticipant(id, entry.Generation, previousVisit);
            LeaveEncounters(previousScene, prior, except: id);
            LeaveWorld(previousScene, prior);
            hitReceipts.RemoveConnection(entry.Generation);
            if (combatScenes.ContainsKey(previousScene)) LeaveCombat(previousScene, prior);
            entry.Attacks = new AttackSequenceWindow();
            entry.CombatPresentations = new AttackSequenceWindow();
            entry.Clashes = new AttackSequenceWindow();
            entry.PoseRevision = 0;
            foreach (var definition in EncounterCatalog.ForVisit(entry.Visit.Scene))
            {
                if (!encounters.TryGetValue(definition.Id, out var encounter))
                    encounters.Add(definition.Id, encounter = new EncounterLedger(definition));
                if (encounter.Enter(Participant(id, entry))) SendEncounter(id, entry, encounter, CombatKind.EncounterBaseline);
            }
            if (combatScenes.TryGetValue(entry.Visit.Scene, out var combat) && combat.Enter(Participant(id, entry)))
                SendBaseline(id, entry, combat);
        }
        EnterWorld(id, entry);
        if (entry.Visit.Slot == 0) entry.ProgressSlot = 0;
        if (entry.Visit.Scene.Length != 0 && entry.Visit.Slot > 0 && entry.ProgressSlot != entry.Visit.Slot)
        {
            entry.ProgressSlot = entry.Visit.Slot;
            SendProgress(id, entry, ProgressId.None);
            foreach (var claim in progress.Claims) SendProgress(id, entry, claim);
        }
        ReplayAuxiliary(id, entry);
        if (first)
            foreach (var pair in entries)
                if (pair.Key != id && pair.Value.Session.Length != 0)
                {
                    Send(id, entry, pair.Key, pair.Value);
                    if (pair.Value.LatestPresence is { } sample &&
                        Stopwatch.GetTimestamp() - pair.Value.PresenceAt <= Stopwatch.Frequency)
                        SendPresenceRelay(id, entry, sample);
                }
        Broadcast(id, entry);
        log($"[room] server.visit player={id} generation={entry.Generation} rev={packet.Revision} visit={packet.Visit} slot={packet.Slot} scene={packet.Scene}");
    }

    private void ReceivePresence(ushort id, PresencePacket packet)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(id, out var entry) || entry.Session.Length == 0 || packet.Session != entry.Session ||
                packet.IsEcho || !IsSsmpScene(id, entry.Visit.Scene) || packet.VisitRevision != entry.Visit.Stamp.Revision ||
                packet.Sequence <= entry.PresenceSequence || packet.Capacity is 0 or > 99 ||
                packet.Health > packet.Capacity || packet.Temporary > 99) return;
            bool validPos = packet.HasPosition && IsFinite(packet.X) && IsFinite(packet.Y) &&
                Math.Abs(packet.X) < 4096f && Math.Abs(packet.Y) < 4096f;
            bool validMap = packet.HasMap && IsFinite(packet.MapX) && IsFinite(packet.MapY) &&
                Math.Abs(packet.MapX) < 4096f && Math.Abs(packet.MapY) < 4096f;
            entry.PresenceSequence = packet.Sequence;
            entry.HasPosition = validPos;
            entry.X = validPos ? packet.X : 0f;
            entry.Y = validPos ? packet.Y : 0f;
            entry.Dead = packet.Dead;

            long now = Stopwatch.GetTimestamp();
            if (now >= entry.NextPresenceEcho)
            {
                entry.NextPresenceEcho = now + Stopwatch.Frequency;
                SafeSendSingle(RoomMessage.Presence, new PresencePacket
                {
                    Session = entry.Session, Player = id, IsEcho = true, ClientStampMs = packet.ClientStampMs
                }, id);
            }

            var sample = new PresencePacket
            {
                Player = id, Connection = entry.Generation, VisitRevision = packet.VisitRevision, Sequence = packet.Sequence,
                RttMs = packet.RttMs is >= 0 and <= 9999 ? packet.RttMs : (short)-1,
                Capacity = packet.Capacity, Health = packet.Health, Temporary = packet.Temporary, Dead = packet.Dead,
                HasPosition = validPos, X = entry.X, Y = entry.Y,
                HasMap = validMap, MapX = validMap ? packet.MapX : 0f, MapY = validMap ? packet.MapY : 0f
            };
            entry.LatestPresence = sample;
            entry.PresenceAt = now;
            if (!sample.ShouldRelay(entry.LastPresenceRelay, (now - entry.PresenceRelayAt) / (double)Stopwatch.Frequency)) return;
            entry.LastPresenceRelay = sample;
            entry.PresenceRelayAt = now;
            foreach (var recipient in entries)
                if (recipient.Key != id && recipient.Value.Session.Length != 0)
                    SendPresenceRelay(recipient.Key, recipient.Value, sample);
        }
    }

    private void SendPresenceRelay(ushort id, Entry entry, PresencePacket sample) =>
        SafeSendSingle(RoomMessage.Presence, sample.ForSession(entry.Session), id);

    private void ReceiveTeleport(ushort id, TeleportPacket packet)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(id, out var requester) || requester.Session.Length == 0 ||
                packet.Session != requester.Session || packet.Result != TeleportResult.Request) return;
            var reply = new TeleportPacket
            {
                Session = requester.Session, Serial = packet.Serial, TargetPlayer = packet.TargetPlayer
            };
            bool targetConnected = entries.TryGetValue(packet.TargetPlayer, out var target) &&
                target.Session.Length != 0 && target.Visit.Connected;
            reply.Result = TeleportCommandParser.EvaluateServerTarget(
                id,
                packet.TargetPlayer,
                targetConnected,
                targetConnected ? target!.Visit.Scene : null,
                targetConnected && target!.HasPosition,
                targetConnected ? target!.X : 0f,
                targetConnected ? target!.Y : 0f);
            if (reply.Result == TeleportResult.Granted && target != null)
            {
                reply.Scene = target.Visit.Scene;
                reply.X = target.X;
                reply.Y = target.Y;
            }
            SafeSendCollection(RoomMessage.Teleport, reply, id);
            if (TestRuntime.IsRoomTest)
                log($"[tp] server requester={id} target={packet.TargetPlayer} result={reply.Result} scene={reply.Scene}");
        }
    }

    internal bool OfferLocalProgress(ushort id, ulong connection, ProgressPacket packet)
    {
        lock (gate)
        {
            if (Api?.NetServer.IsStarted != true || !entries.TryGetValue(id, out var entry) ||
                entry.Generation != connection || entry.Session.Length == 0 || entry.Session != packet.Session) return false;
            MergeProgress(id, entry, packet);
            return true;
        }
    }

    internal bool OfferLocalAuxiliary(ushort id, ulong connection, WorldAuxPacket packet)
    {
        lock (gate)
        {
            if (Api?.NetServer.IsStarted != true || !entries.TryGetValue(id, out var entry) ||
                entry.Generation != connection || entry.Session.Length == 0 || entry.Session != packet.Session) return false;
            ReceiveWorldAuxiliary(id, packet);
            return true;
        }
    }

    private void ReceiveProgress(ushort id, ProgressPacket packet)
    {
        lock (gate)
            if (entries.TryGetValue(id, out var entry)) MergeProgress(id, entry, packet);
    }

    private void MergeProgress(ushort id, Entry entry, ProgressPacket packet)
    {
        if (entry.Session.Length == 0 || packet.Session != entry.Session || entry.ProgressSlot <= 0 ||
            !IsSsmpScene(id, entry.Visit.Scene) || packet.RoomRevision != entry.Visit.Stamp.Revision ||
            !progress.Merge(packet.Id, syncEncounterDefeats)) return;
        log($"[progress] ledger player={id} id={packet.Id}");
        foreach (var recipient in entries)
            if (recipient.Value.ProgressSlot > 0) SendProgress(recipient.Key, recipient.Value, packet.Id);
    }

    private void SendProgress(ushort id, Entry entry, ProgressId claim) =>
        SafeSendCollection(RoomMessage.Progress, new ProgressPacket
        {
            Session = entry.Session, RoomRevision = entry.Visit.Stamp.Revision, Id = claim
        }, id);

    private void Gone(IServerPlayer player)
    {
        lock (gate) RemoveMember(player.Id);
    }

    private void RemoveMember(ushort id)
    {
        if (!entries.TryGetValue(id, out var entry)) return;
        entries.Remove(id);
        hitReceipts.RemoveConnection(entry.Generation);
        LeaveEncounters(entry.Visit.Scene, Participant(id, entry));
        LeaveWorld(entry.Visit.Scene, Participant(id, entry));
        if (combatScenes.ContainsKey(entry.Visit.Scene)) LeaveCombat(entry.Visit.Scene, Participant(id, entry));
        if (entry.Session.Length == 0) return;
        var visit = entry.Visit;
        visit.Apply(new VisitStamp(entry.Generation, visit.Stamp.Revision + 1), visit.Visit, "", 0, false);
        Broadcast(id, entry);
    }

    private static SceneParticipant Participant(ushort id, Entry entry) => new(id, entry.Generation, entry.Visit.Visit);

    private void LeaveCombat(string scene, SceneParticipant leaving)
    {
        var combat = combatScenes[scene];
        ulong priorEpoch = combat.Epoch;
        bool wasAuthority = combat.Authority is { } owner && owner.Equals(leaving);
        if (!combat.Leave(leaving) || !wasAuthority) return;
        if (scene == CombatCatalog.MotherScene) pendingMotherUpdates.Clear();
        if (combat.Epoch == priorEpoch) return;
        foreach (var member in entries)
            if (member.Key != leaving.Player && member.Value.Visit.Scene == scene)
                SendBaseline(member.Key, member.Value, combat);
    }

    private void SendBaseline(ushort id, Entry entry, SceneCombatLedger combat)
    {
        var packet = new CombatPacket
        {
            Kind = CombatKind.Baseline, Authority = combat.Authority is { } host && host.Equals(Participant(id, entry))
        };
        ulong entity = CombatCatalog.Entity(entry.Visit.Scene);
        if (combat.Snapshot().TryGetValue(entity, out var state))
        {
            packet.Entity = entity;
            packet.Revision = state.Revision;
            packet.Hp = state.Hp;
            packet.Life = state.Life;
        }
        SendCombat(id, entry, combat, packet);
        if (entity == CombatCatalog.Mother) UpdateRanking(id, entry, immediate: true);
    }

    private void FlushCombatReadyDeadlines()
    {
        long now = Stopwatch.GetTimestamp();
        if (now < nextCombatDeadlineCheck) return;
        nextCombatDeadlineCheck = now + Stopwatch.Frequency;
        long expired = now - 20 * Stopwatch.Frequency;

        foreach (var (scene, combat) in combatScenes)
        {
            if (combat.AuthorityStartedAt > expired || !combat.RotateUnreadyAuthority()) continue;
            if (scene == CombatCatalog.MotherScene) pendingMotherUpdates.Clear();
            log($"[combat] authority timed out scene={scene} epoch={combat.Epoch - 1}");
            foreach (var (id, entry) in entries)
                if (entry.Visit.Scene == scene) SendBaseline(id, entry, combat);
        }

        foreach (var encounter in encounters.Values)
        {
            if (encounter.AuthorityStartedAt > expired || !encounter.RotateUnreadyAuthority()) continue;
            log($"[encounter] authority timed out scene={encounter.Definition.Scene} encounter={encounter.Definition.Id} epoch={encounter.Epoch - 1}");
            BroadcastEncounter(encounter, CombatKind.EncounterBaseline);
        }
    }

    private void FlushRankings()
    {
        foreach (var recipient in entries)
            foreach (var ranking in recipient.Value.RankingPushes)
                if (ranking.Value.Pending) UpdateRanking(recipient.Key, recipient.Value, ranking.Key);
    }

    private void UpdateRanking(ushort id, Entry entry, ushort scope = 0, bool changed = false, bool immediate = false)
    {
        if (!rankBoss || Api?.NetServer.IsStarted != true) return;
        ulong epoch, attempt;
        uint revision;
        string title;
        bool finished, completed;
        DamageRanking ranking;
        if (scope == 0)
        {
            if (entry.Visit.Scene != CombatCatalog.MotherScene || !combatScenes.TryGetValue(entry.Visit.Scene, out var combat)) return;
            epoch = combat.Epoch;
            attempt = 0;
            finished = completed = combat.TryGetState(CombatCatalog.Mother, out var state) && state.Life != EnemyLife.Alive;
            revision = state.Revision;
            title = "Mossbone Mother";
            ranking = combat.Ranking;
        }
        else
        {
            if (!encounters.TryGetValue(scope, out var encounter) || encounter.Definition.Scene != entry.Visit.Scene) return;
            epoch = encounter.Epoch;
            attempt = encounter.LastAttempt;
            revision = encounter.RankingRevision;
            finished = encounter.Snapshot is { Phase: >= EncounterPhase.Settling };
            completed = encounter.Snapshot is { Phase: EncounterPhase.Completed };
            title = encounter.Definition.Scene;
            ranking = encounter.Ranking;
        }
        if (!entry.RankingPushes.TryGetValue(scope, out var push)) entry.RankingPushes.Add(scope, push = new RankingPush());
        if (!push.TrySend(Stopwatch.GetTimestamp(), (Stopwatch.Frequency + 1) / 2, epoch, attempt, changed, immediate)) return;
        SafeSendCollection(RoomMessage.Ranking, new RankingPacket
        {
            Session = entry.Session, Visit = entry.Visit.Visit, Epoch = epoch, Revision = revision, EncounterId = scope,
            Attempt = attempt, Enabled = true, Title = title, Finished = finished, Completed = completed, Rows = ranking.Snapshot()
        }, id);
    }

    private void PublishCombat(ushort id, Entry entry, SceneCombatLedger combat, SceneParticipant sender, CombatPacket packet)
    {
        bool hadPrior = combat.TryGetState(packet.Entity, out var prior);
        if (!combat.Publish(sender, packet.Epoch, packet.Entity, new EnemyState(packet.Revision, packet.Hp, packet.Life))) return;
        bool ranked = rankBoss && packet.Entity == CombatCatalog.Mother;
        bool newCredit = ranked && hadPrior && packet.Damage is > 0 and <= 100000000 && packet.AttackerConnection != 0 &&
            entries.TryGetValue(packet.Attacker, out var attacker) && attacker.Generation == packet.AttackerConnection &&
            attacker.Visit.Scene == entry.Visit.Scene && attacker.Visit.Visit == packet.AttackerVisit &&
            (packet.Attacker == id || attacker.Attacks.Contains(packet.AttackSequence)) &&
            combat.Ranking.Settle(new DamageFrom(attacker.Generation, packet.AttackerVisit, packet.AttackSequence),
                attacker.Name, Math.Min(packet.Damage, DamageRanking.HpDebit(prior.Hp, packet.Hp)), 0);
        bool finished = ranked && hadPrior && prior.Life == EnemyLife.Alive && packet.Life != EnemyLife.Alive;
        foreach (var recipient in entries)
        {
            if (recipient.Value.Visit.Scene != entry.Visit.Scene) continue;
            if (recipient.Key != id)
                SendCombat(recipient.Key, recipient.Value, combat, new CombatPacket
                {
                    Kind = CombatKind.Snapshot, Entity = packet.Entity, Revision = packet.Revision,
                    Hp = packet.Hp, Life = packet.Life
                });
            if (newCredit || finished) UpdateRanking(recipient.Key, recipient.Value, changed: newCredit, immediate: finished);
        }
    }

    private void LeaveEncounters(string scene, SceneParticipant member, ushort? except = null)
    {
        foreach (var definition in EncounterCatalog.ForVisit(scene))
            if (encounters.TryGetValue(definition.Id, out var encounter) && encounter.Leave(member))
                BroadcastEncounter(encounter, CombatKind.EncounterBaseline, except);
    }

    private void SendEncounter(ushort id, Entry entry, EncounterLedger encounter, CombatKind kind)
    {
        var snapshot = encounter.Snapshot;
        SendEncounter(id, entry, encounter, new CombatPacket
        {
            Kind = kind, Attempt = snapshot?.Attempt ?? 0, Encounter = snapshot,
            Entered = encounter.HasEntered(Participant(id, entry)),
            Authority = encounter.Authority is { } authority && authority.Equals(Participant(id, entry))
        });
        if (kind == CombatKind.EncounterBaseline)
        {
            SendEncounterFrames(id, entry, encounter);
            SendEncounterObjects(id, entry, encounter);
            UpdateRanking(id, entry, encounter.Definition.Id, immediate: true);
        }
    }

    private void SendEncounter(ushort id, Entry entry, EncounterLedger encounter, CombatPacket packet)
    {
        if (!CanSendTo(id)) return;
        packet.EncounterId = encounter.Definition.Id;
        packet.Visit = entry.Visit.Visit;
        packet.Session = entry.Session;
        packet.Epoch = encounter.Epoch;
        if (packet.RequiresChunk) SafeSendChunk(packet.IsPose ? RoomMessage.CombatPose : RoomMessage.Combat, packet, id);
        else if (packet.IsPose) SafeSendCollection(RoomMessage.CombatPose, packet, id);
        else SafeSendCollection(RoomMessage.Combat, packet, id);
    }

    private void BroadcastEncounter(EncounterLedger encounter, CombatKind kind, ushort? except = null)
    {
        foreach (var recipient in entries)
            if (recipient.Key != except && recipient.Value.Visit.Scene == encounter.Definition.Scene)
                SendEncounter(recipient.Key, recipient.Value, encounter, kind);
    }

    private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    private bool AcceptCombatPresentation(Entry entry, CombatPacket packet)
    {
        if (packet.PresentationPublisher != 0 || packet.HasNativeState || packet.HasPresentation || !ValidWorldPose(packet)) return false;
        if (packet.IsImpact)
        {
            if (packet.HitData.Length == 0 || !IsFinite(packet.Direction) || !ValidAttackMetadata(packet)) return false;
            if (packet.AttackerConnection != 0 && (!entries.TryGetValue(packet.Attacker, out var attacker) ||
                attacker.Generation != packet.AttackerConnection || attacker.Visit.Scene != entry.Visit.Scene ||
                attacker.Visit.Visit != packet.AttackerVisit || !hitReceipts.Contains(packet.Receipt))) return false;
        }
        else if (packet.HitData.Length != 0 || packet.AttackerConnection != 0) return false;
        if (!entry.CombatPresentations.TryAccept(packet.Revision)) return false;
        packet.PresentationPublisher = entry.Generation;
        return true;
    }

    private void ReceiveEncounter(ushort id, Entry entry, EncounterLedger encounter, CombatPacket packet)
    {
        if (packet.Epoch != encounter.Epoch || packet.Attempt != (encounter.Snapshot?.Attempt ?? 0))
        {
            if (TestRuntime.IsRoomTest && packet.Kind is (CombatKind.EncounterHitRequest or CombatKind.EncounterPublish or CombatKind.EncounterWithdraw))
                log($"[encounter] probe.stale-rejected kind={packet.Kind} player={id} connection={entry.Generation} visit={entry.Visit.Visit} " +
                    $"packetEpoch={packet.Epoch} packetAttempt={packet.Attempt} epoch={encounter.Epoch} attempt={encounter.Snapshot?.Attempt ?? 0}");
            return;
        }
        var member = Participant(id, entry);
        switch (packet.Kind)
        {
            case CombatKind.EncounterEnter:
                if (encounter.ActiveAlternative(encounters) is { } activeArena)
                {
                    SendEncounter(id, entry, activeArena, CombatKind.EncounterBaseline);
                    break;
                }
                var admission = encounter.Admit(member, packet.Epoch, packet.Attempt);
                if (admission == EncounterAdmission.NewAuthority)
                {
                    BroadcastEncounter(encounter, CombatKind.EncounterBaseline);
                    log($"[encounter] authority player={id} connection={member.Connection} visit={member.Visit} epoch={encounter.Epoch} attempt={encounter.Snapshot?.Attempt} encounter={encounter.Definition.Id}");
                }
                else
                {
                    SendEncounter(id, entry, encounter, CombatKind.EncounterBaseline);
                    ReplayNativeEncounterStage(id, entry, encounter);
                }
                break;
            case CombatKind.EncounterWithdraw when encounter.Withdraw(member, packet.Epoch, packet.Attempt):
                BroadcastEncounter(encounter, CombatKind.EncounterBaseline);
                break;
            case CombatKind.EncounterReady when encounter.Acknowledge(member, packet.Epoch, packet.Attempt) ||
                encounter.Ready && encounter.Owns(member, packet.Epoch, packet.Attempt):
                SendEncounter(id, entry, encounter, CombatKind.EncounterReady);
                break;
            case CombatKind.EncounterPublish when packet.Encounter is { } state:
                var priorSnap = encounter.Snapshot;
                if (!encounter.Publish(member, packet.Epoch, state)) break;
                bool encounterCredit = false;
                if (rankBoss && priorSnap != null && packet.Damage is > 0 and <= 100000000 && packet.AttackerConnection != 0 &&
                    entries.TryGetValue(packet.Attacker, out var encAttacker) &&
                    encAttacker.Generation == packet.AttackerConnection &&
                    encAttacker.Visit.Scene == entry.Visit.Scene && encAttacker.Visit.Visit == packet.AttackerVisit &&
                    encounter.HasEntered(Participant(packet.Attacker, encAttacker)) &&
                    (packet.Attacker == id || encounter.HasHitSequence(Participant(packet.Attacker, encAttacker), packet.AttackSequence)))
                {
                    if (state.TryDamage(packet.Entity, priorSnap, out int before, out int after))
                        encounterCredit = encounter.SettleDamage(
                            new DamageFrom(encAttacker.Generation, packet.AttackerVisit, packet.AttackSequence),
                            encAttacker.Name, Math.Min(packet.Damage, DamageRanking.HpDebit(before, after)), 0);
                }
                BroadcastEncounter(encounter, CombatKind.EncounterSnapshot);
                bool phaseFinished = state.Phase >= EncounterPhase.Settling && state.Phase != priorSnap?.Phase;
                if (rankBoss && (encounterCredit || phaseFinished))
                    foreach (var recipient in entries)
                        if (recipient.Value.Visit.Scene == encounter.Definition.Scene)
                            UpdateRanking(recipient.Key, recipient.Value, encounter.Definition.Id, encounterCredit, phaseFinished);
                log($"[encounter] publish player={id} epoch={encounter.Epoch} attempt={state.Attempt} rev={state.Revision} phase={state.Phase} active={state.ActiveWave} queued={state.QueuedWave} hp={string.Join(",", state.Hp)} encounter={encounter.Definition.Id}");
                break;
            case CombatKind.EncounterHitRequest when encounter.CanHit(member, packet.Epoch, packet.Attempt, packet.Entity) &&
                ValidAttack(packet) && IsFinite(packet.Direction) &&
                encounter.Authority is { } owner && owner.Player != id && entries.TryGetValue(owner.Player, out var host) &&
                encounter.AcceptHitSequence(member, packet.AttackSequence):
                var forwarded = new CombatPacket
                {
                    Kind = CombatKind.EncounterHit, Attempt = packet.Attempt, Entity = packet.Entity,
                    Attacker = id, AttackerConnection = member.Connection, AttackerVisit = member.Visit,
                    AttackSequence = packet.AttackSequence, Damage = packet.Damage, Direction = packet.Direction
                };
                forwarded.CopyAttack(packet);
                forwarded.Epoch = packet.Epoch; forwarded.EncounterId = packet.EncounterId;
                if (hitReceipts.Count < 8192 && hitReceipts.Add(forwarded.Receipt, forwarded))
                    SendEncounter(owner.Player, host, encounter, forwarded);
                break;
            case CombatKind.BossPresentation when packet.Entity == 1 && packet.PresentationPublisher == 0 &&
                packet.HitData.Length == 0 && !packet.HasPresentation && !packet.HasNativeState && ValidWorldPose(packet) &&
                encounter.AcceptBossPresentation(member, packet.Epoch, packet.Attempt, packet.Revision):
                foreach (var recipient in entries)
                    if (recipient.Key != id && recipient.Value.Visit.Scene == entry.Visit.Scene && encounter.HasEntered(Participant(recipient.Key, recipient.Value)))
                        SendEncounter(recipient.Key, recipient.Value, encounter, packet.Copy());
                break;
            case CombatKind.EncounterImpact or CombatKind.EncounterDeathEffect when encounter.Owns(member, packet.Epoch, packet.Attempt) &&
                encounter.CanHit(member, packet.Epoch, packet.Attempt, packet.Entity) && packet.Lifecycle == 1 && AcceptCombatPresentation(entry, packet):
                foreach (var recipient in entries)
                    if (recipient.Key != id && recipient.Value.Visit.Scene == entry.Visit.Scene)
                        SendEncounter(recipient.Key, recipient.Value, encounter, packet.Copy());
                break;
            case CombatKind.EncounterHitResult when encounter.Ready && encounter.Owns(member, packet.Epoch, packet.Attempt):
                if (TakeHitReceipt(packet, entry.Visit.Scene, out var silkRecipient))
                    SendEncounter(packet.Attacker, silkRecipient, encounter, packet);
                break;
            case CombatKind.EncounterCheckpoint when encounter.Owns(member, packet.Epoch, packet.Attempt) &&
                encounter.CanHit(member, packet.Epoch, packet.Attempt, packet.Entity) && packet.Revision != 0 && packet.ValidPayloads && packet.HasNativeState:
                // Retain checkpoints server-side and deliver the latest native state to
                // the promoted authority via SendEncounterFrames on handoff.
                RetainEncounterCheckpoint(encounter, packet);
                break;
            case CombatKind.EncounterPose when encounter.Owns(member, packet.Epoch, packet.Attempt) &&
                encounter.CanHit(member, packet.Epoch, packet.Attempt, packet.Entity) && packet.Revision != 0 &&
                packet.ValidPayloads && !packet.HasNativeState && IsFinite(packet.X) && IsFinite(packet.Y) && IsFinite(packet.VelocityX) && IsFinite(packet.VelocityY) &&
                packet.Facing is -1f or 1f:
                if (!RetainEncounterFrame(encounter, packet)) break;
                foreach (var recipient in entries)
                    if (recipient.Key != id && recipient.Value.Visit.Scene == encounter.Definition.Scene)
                        SendEncounter(recipient.Key, recipient.Value, encounter, CopyEncounterFrame(packet, packet.Kind, packet.Revision));
                break;
            default:
                if (packet.Kind is (CombatKind.EncounterHitRequest or CombatKind.EncounterPublish or CombatKind.EncounterWithdraw) &&
                    TestRuntime.IsRoomTest && encounter.Snapshot is { } active &&
                    (packet.Epoch < encounter.Epoch || packet.Attempt < active.Attempt))
                    log($"[encounter] probe.stale-rejected kind={packet.Kind} player={id} connection={member.Connection} visit={member.Visit} " +
                        $"packetEpoch={packet.Epoch} packetAttempt={packet.Attempt} epoch={encounter.Epoch} attempt={active.Attempt}");
                break;
        }
    }

    private void ReceiveAuxiliary(ushort id, WorldAuxPacket packet) => ReceiveWorldAuxiliary(id, packet);

    private void ReceiveCombat(ushort id, CombatPacket packet)
    {
        RoomEventTrace.Mark("server.receive", packet, RoomMessage.Combat, peer: id);
        lock (gate)
        {
            if (!entries.TryGetValue(id, out var entry) || entry.Session.Length == 0 || entry.Session != packet.Session ||
                !IsSsmpScene(id, entry.Visit.Scene)) return;
            if (packet.Kind is CombatKind.PlayerPresentation or CombatKind.PlayerClash)
            {
                if (packet.Visit != entry.Visit.Visit || entry.Visit.Scene.Length == 0 || packet.Revision == 0 || !packet.ValidPayloads || packet.HasNativeState) return;
                bool clash = packet.Kind == CombatKind.PlayerClash;
                if (clash && (!packet.ValidClash || !entry.Clashes.TryAccept(packet.Revision))) return;
                foreach (var recipient in entries)
                {
                    if (recipient.Key == id || recipient.Value.Visit.Scene != entry.Visit.Scene) continue;
                    var copy = new CombatPacket { Kind = packet.Kind, Session = recipient.Value.Session, Visit = recipient.Value.Visit.Visit,
                        Attacker = id, AttackerConnection = entry.Generation, AttackerVisit = entry.Visit.Visit, Revision = packet.Revision };
                    if (clash) { copy.X = packet.X; copy.Y = packet.Y; copy.SmallClash = packet.SmallClash; }
                    else copy.CopyPresentationFrom(packet);
                    SafeSendCollection(clash ? RoomMessage.Combat : RoomMessage.CombatPose, copy, recipient.Key);
                }
                return;
            }
            if (packet.IsWorld) { ReceiveWorld(id, entry, packet); return; }
            if (packet.IsEncounter)
            {
                if (!packet.InvalidEncounter && entry.Visit.Visit == packet.Visit &&
                    encounters.TryGetValue(packet.EncounterId, out var encounter) && encounter.Definition.Scene == entry.Visit.Scene)
                    ReceiveEncounter(id, entry, encounter, packet);
                return;
            }
            if (!combatScenes.TryGetValue(entry.Visit.Scene, out var combat)) return;
            if (entry.Visit.Visit != packet.Visit || combat.Epoch != packet.Epoch)
            {
                TraceProjectile(packet, "scope-rejected");
                return;
            }
            var member = Participant(id, entry);
            ulong entity = CombatCatalog.Entity(entry.Visit.Scene);
            if (TestRuntime.IsRoomTest && packet.Entity == entity &&
                combat.TryGetState(entity, out var terminal) && terminal.Life == EnemyLife.Retired)
                log($"[combat] retired.traffic kind={packet.Kind} epoch={combat.Epoch} entity={entity}");
            switch (packet.Kind)
            {
                case CombatKind.ProjectilePose:
                    if (entity != CombatCatalog.Collector || packet.Entity != entity || !packet.ValidPayloads || packet.HasNativeState ||
                        !ValidWorldPose(packet) || !combat.ApplyProjectilePose(member, packet.Epoch, entity, packet.Revision, packet.AttackSequence)) break;
                    foreach (var recipient in entries)
                        if (recipient.Key != id && recipient.Value.Visit.Scene == entry.Visit.Scene)
                        {
                            var copy = new CombatPacket { Kind = packet.Kind, Entity = entity, Revision = packet.Revision, AttackSequence = packet.AttackSequence,
                                X = packet.X, Y = packet.Y, VelocityX = packet.VelocityX, VelocityY = packet.VelocityY, Facing = packet.Facing };
                            copy.CopyPresentationFrom(packet); SendCombat(recipient.Key, recipient.Value, combat, copy);
                        }
                    break;
                case CombatKind.ProjectileLaunch:
                case CombatKind.ProjectileRetire:
                    bool retired = packet.Kind == CombatKind.ProjectileRetire;
                    if (entity != CombatCatalog.Collector || packet.Entity != entity ||
                        !retired && !(Math.Abs(packet.X) < 2048 && Math.Abs(packet.Y) < 2048 &&
                            Math.Abs(packet.VelocityX) < 100 && Math.Abs(packet.VelocityY) < 100) ||
                        !combat.ApplyProjectile(member, packet.Epoch, entity, packet.Revision, retired))
                    {
                        TraceProjectile(packet, "rejected");
                        break;
                    }
                    TraceProjectile(packet, "accepted");
                    foreach (var recipient in entries)
                        if (recipient.Key != id && recipient.Value.Visit.Scene == entry.Visit.Scene)
                            SendCombat(recipient.Key, recipient.Value, combat, new CombatPacket
                            {
                                Kind = packet.Kind, Entity = entity, Revision = packet.Revision,
                                X = packet.X, Y = packet.Y, VelocityX = packet.VelocityX, VelocityY = packet.VelocityY
                            });
                    break;
                case CombatKind.Ready when !combat.Ready && combat.AcknowledgeBaseline(member, packet.Epoch):
                    SendCombat(id, entry, combat, new CombatPacket { Kind = CombatKind.Ready });
                    break;
                case CombatKind.Publish when packet.Entity == entity && packet.Hp <= CombatCatalog.MaxHp(entity):
                    if (entity != CombatCatalog.Mother)
                    {
                        PublishCombat(id, entry, combat, member, packet);
                        break;
                    }
                    if (!combat.Ready || combat.Authority is not { } publisher || !publisher.Equals(member)) break;
                    uint applied = combat.TryGetState(entity, out var last) ? last.Revision : 0;
                    if (packet.Revision <= applied || packet.Revision - applied > 128) break;
                    if (packet.Revision == applied + 1)
                    {
                        PublishCombat(id, entry, combat, member, packet);
                        while (combat.TryGetState(entity, out last) && last.Revision != uint.MaxValue &&
                            pendingMotherUpdates.TryGetValue(last.Revision + 1, out var next))
                        {
                            pendingMotherUpdates.Remove(next.Revision);
                            PublishCombat(id, entry, combat, member, next);
                        }
                    }
                    else if (!pendingMotherUpdates.ContainsKey(packet.Revision)) pendingMotherUpdates.Add(packet.Revision, packet);
                    break;
                case CombatKind.Pose when combat.Ready && combat.Authority is { } owner && owner.Equals(member) &&
                    packet.Entity == entity && combat.IsLive(entity) && packet.Revision > entry.PoseRevision && packet.ValidPayloads && !packet.HasNativeState &&
                    Math.Abs(packet.X) < 2048 && Math.Abs(packet.Y) < 2048 && Math.Abs(packet.VelocityX) < 100 &&
                    Math.Abs(packet.VelocityY) < 100 && Math.Abs(packet.Facing) == 1:
                    entry.PoseRevision = packet.Revision;
                    foreach (var recipient in entries)
                        if (recipient.Key != id && recipient.Value.Visit.Scene == entry.Visit.Scene)
                            SendCombat(recipient.Key, recipient.Value, combat, CopyEncounterFrame(packet, packet.Kind, packet.Revision));
                    break;
                case CombatKind.Impact or CombatKind.DeathEffect when combat.Ready && combat.Authority is { } fxOwner && fxOwner.Equals(member) &&
                    packet.Entity == entity && combat.IsLive(entity) && packet.Lifecycle == 1 && AcceptCombatPresentation(entry, packet):
                    foreach (var recipient in entries)
                        if (recipient.Key != id && recipient.Value.Visit.Scene == entry.Visit.Scene)
                            SendCombat(recipient.Key, recipient.Value, combat, packet.Copy());
                    break;
                case CombatKind.HitResult when combat.Ready && combat.Authority is { } resultOwner && resultOwner.Equals(member):
                    if (TakeHitReceipt(packet, entry.Visit.Scene, out var hitRecipient))
                        SendCombat(packet.Attacker, hitRecipient, combat, packet);
                    break;
                case CombatKind.HitRequest when combat.Ready && packet.Entity == entity && combat.IsLive(entity) &&
                    ValidAttack(packet) &&
                    !float.IsNaN(packet.Direction) && !float.IsInfinity(packet.Direction) &&
                    combat.Authority is { } authority && authority.Player != id && entries.TryGetValue(authority.Player, out var host):
                    if (!entry.Attacks.TryAccept(packet.AttackSequence)) break;
                    var hitForward = new CombatPacket
                    {
                        Kind = CombatKind.Hit, Entity = packet.Entity, Attacker = id, AttackSequence = packet.AttackSequence,
                        AttackerConnection = entry.Generation, AttackerVisit = entry.Visit.Visit, Damage = packet.Damage, Direction = packet.Direction
                    };
                    hitForward.CopyAttack(packet); hitForward.Epoch = packet.Epoch;
                    if (hitReceipts.Add(hitForward.Receipt, hitForward))
                        SendCombat(authority.Player, host, combat, hitForward);
                    break;
            }
        }
    }

    private static bool ValidAttack(CombatPacket packet) => packet.Damage is >= 0 and <= 100000 && packet.Lifecycle == 1 && packet.HitData.Length <= 8192 &&
        packet.SilkGeneration <= (byte)HitSilkGeneration.None && Enum.IsDefined(typeof(AttackTypes), packet.AttackType) &&
        (packet.SpecialType & ~1023) == 0 && NativeHitMetadata.Valid(packet);

    private bool TakeHitReceipt(CombatPacket packet, string scene, out Entry recipient)
    {
        recipient = null!;
        if (!entries.TryGetValue(packet.Attacker, out var candidate) || candidate.Generation != packet.AttackerConnection ||
            candidate.Visit.Visit != packet.AttackerVisit || candidate.Visit.Scene != scene ||
            !hitReceipts.Take(packet.Receipt, out var request)) return false;
        // Authority cannot redirect a result or change the attacker's silk mode.
        packet.CopyAttack(request);
        recipient = candidate;
        return true;
    }

    private void TraceProjectile(CombatPacket packet, string disposition)
    {
        if (packet.IsProjectile && TestRuntime.IsRoomTest)
            log($"[projectile] server {disposition} kind={packet.Kind} visit={packet.Visit} epoch={packet.Epoch} shot={packet.Revision}");
    }

    internal bool HasConnectedPlayer(ushort id)
    {
        lock (gate)
        {
            return Api?.NetServer.IsStarted == true &&
                entries.TryGetValue(id, out var entry) &&
                entry.Visit.Connected &&
                Api.ServerManager.GetPlayer(id) != null;
        }
    }

    private bool CanSendTo(ushort id) => Api?.NetServer.IsStarted == true && Api.ServerManager.GetPlayer(id) != null;

    private bool SafeSendSingle<TPacket>(RoomMessage message, TPacket packet, ushort id)
        where TPacket : IPacketData
    {
        if (!CanSendTo(id)) return false;
        try { Api!.NetServer.GetNetworkSender<RoomMessage>(this).SendSingleData(message, packet, id); return true; }
        catch (Exception error)
        {
            log($"[room] server.send-failed kind={message} to={id}: {error.GetType().Name}: {error.Message}");
            return false;
        }
    }

    private readonly LengthCountingPacket reliableSizeCounter = new();
    private static readonly long ReliableWindowTicks = Math.Max(1L, Stopwatch.Frequency / 30);

    private int MeasurePacketBytes(IPacketData packet)
    {
        reliableSizeCounter.Reset();
        packet.WriteData(reliableSizeCounter);
        return reliableSizeCounter.Length;
    }

    private void EnqueueDeferredReliable(ushort id, Entry entry, RoomMessage message, IPacketData packet, int bytes, string reason)
    {
        if (entry.PendingReliable.Count >= ServerSendBudget.MaxQueuedPackets)
        {
            long now = Stopwatch.GetTimestamp();
            if (now >= entry.LastOverflowLogAt)
            {
                entry.LastOverflowLogAt = now + Stopwatch.Frequency;
                log($"[room] server.send-queue-full kind={message} to={id} queued={entry.PendingReliable.Count} bytes={bytes}");
            }
            return;
        }
        entry.PendingReliable.Enqueue((message, packet, bytes));
        if (reason.Length != 0)
        {
            long now = Stopwatch.GetTimestamp();
            if (now >= entry.LastOverflowLogAt)
            {
                entry.LastOverflowLogAt = now + Stopwatch.Frequency;
                log($"[room] server.send-deferred kind={message} to={id} bytes={bytes} queued={entry.PendingReliable.Count} reason={reason}");
            }
        }
    }

    private void FlushPendingReliableSends()
    {
        if (Api?.NetServer.IsStarted != true || entries.Count == 0) return;
        long now = Stopwatch.GetTimestamp();
        var sender = Api.NetServer.GetNetworkSender<RoomMessage>(this);
        foreach (var pair in entries)
        {
            ushort id = pair.Key;
            var entry = pair.Value;
            if (entry.PendingReliable.Count == 0) continue;
            if (!CanSendTo(id))
            {
                entry.PendingReliable.Clear();
                continue;
            }
            while (entry.PendingReliable.Count > 0)
            {
                var next = entry.PendingReliable.Peek();
                int priorUsed = entry.ReliableWindowBytes;
                long priorReset = entry.ReliableWindowResetAt;
                if (!ServerSendBudget.TryConsume(ref entry.ReliableWindowBytes, ref entry.ReliableWindowResetAt, now, ReliableWindowTicks, next.Bytes))
                    break;
                try
                {
                    SendTypedCollection(sender, next.Message, next.Packet, id);
                    entry.PendingReliable.Dequeue();
                }
                catch (Exception error) when (ServerSendBudget.IsAddonOverflow(error))
                {
                    ServerSendBudget.MarkWindowFull(ref entry.ReliableWindowBytes, ref entry.ReliableWindowResetAt, now, ReliableWindowTicks);
                    break;
                }
                catch (Exception error)
                {
                    entry.ReliableWindowBytes = priorUsed;
                    entry.ReliableWindowResetAt = priorReset;
                    entry.PendingReliable.Dequeue();
                    log($"[room] server.send-failed kind={next.Message} to={id}: {error.GetType().Name}: {error.Message}");
                    break;
                }
            }
        }
    }

    private static void SendTypedCollection(IServerAddonNetworkSender<RoomMessage> sender, RoomMessage message, IPacketData packet, ushort id)
    {
        switch (packet)
        {
            case CombatPacket combat: sender.SendCollectionData(message, combat, id); break;
            case WorldAuxPacket aux: sender.SendCollectionData(message, aux, id); break;
            case RoomPacket room: sender.SendCollectionData(message, room, id); break;
            case ProgressPacket progress: sender.SendCollectionData(message, progress, id); break;
            case RankingPacket ranking: sender.SendCollectionData(message, ranking, id); break;
            case TeleportPacket teleport: sender.SendCollectionData(message, teleport, id); break;
            default: throw new InvalidOperationException("Unsupported queued collection packet type: " + packet.GetType().Name);
        }
    }

    private bool SafeSendCollection<TPacket>(RoomMessage message, TPacket packet, ushort id)
        where TPacket : IPacketData, new()
    {
        if (!CanSendTo(id)) return false;
        if (packet.IsReliable)
        {
            int bytes = MeasurePacketBytes(packet);
            if (ServerSendBudget.RequiresChunk(bytes))
                return SafeSendChunk(message, packet, id);
            if (entries.TryGetValue(id, out var entry))
            {
                long now = Stopwatch.GetTimestamp();
                if (entry.PendingReliable.Count > 0 ||
                    !ServerSendBudget.TryConsume(ref entry.ReliableWindowBytes, ref entry.ReliableWindowResetAt, now, ReliableWindowTicks, bytes))
                {
                    EnqueueDeferredReliable(id, entry, message, packet, bytes, "");
                    return true;
                }
                try
                {
                    Api!.NetServer.GetNetworkSender<RoomMessage>(this).SendCollectionData(message, packet, id);
                    return true;
                }
                catch (Exception error) when (ServerSendBudget.IsAddonOverflow(error))
                {
                    ServerSendBudget.MarkWindowFull(ref entry.ReliableWindowBytes, ref entry.ReliableWindowResetAt, now, ReliableWindowTicks);
                    EnqueueDeferredReliable(id, entry, message, packet, bytes, error.Message);
                    return true;
                }
                catch (Exception error)
                {
                    log($"[room] server.send-failed kind={message} to={id}: {error.GetType().Name}: {error.Message}");
                    return false;
                }
            }
        }
        try { Api!.NetServer.GetNetworkSender<RoomMessage>(this).SendCollectionData(message, packet, id); return true; }
        catch (Exception error)
        {
            log($"[room] server.send-failed kind={message} to={id}: {error.GetType().Name}: {error.Message}");
            return false;
        }
    }

    private bool SafeSendChunk<TPacket>(RoomMessage message, TPacket packet, ushort id)
        where TPacket : IPacketData, new()
    {
        if (!CanSendTo(id)) return false;
        try { Api!.NetServer.GetNetworkSender<RoomMessage>(this).SendChunkData(message, packet, id); return true; }
        catch (Exception error)
        {
            log($"[room] server.send-failed kind={message} to={id}: {error.GetType().Name}: {error.Message}");
            return false;
        }
    }

    private void PruneDisconnectedEntries(ushort? excludeId = null)
    {
        if (Api?.NetServer.IsStarted != true || entries.Count == 0) return;
        List<ushort>? stale = null;
        foreach (ushort id in entries.Keys)
            if (id != excludeId && Api.ServerManager.GetPlayer(id) == null)
                (stale ??= new List<ushort>()).Add(id);
        if (stale == null) return;
        foreach (ushort id in stale)
        {
            log($"[room] server.prune-orphan player={id}");
            RemoveMember(id);
        }
    }

    private void SendCombat(ushort id, Entry entry, SceneCombatLedger combat, CombatPacket packet)
    {
        if (!CanSendTo(id)) return;
        packet.Session = entry.Session;
        packet.Visit = entry.Visit.Visit;
        packet.Epoch = combat.Epoch;
        if (packet.RequiresChunk) SafeSendChunk(packet.IsPose ? RoomMessage.CombatPose : RoomMessage.Combat, packet, id);
        else if (packet.IsPose) SafeSendCollection(RoomMessage.CombatPose, packet, id);
        else SafeSendCollection(RoomMessage.Combat, packet, id);
    }

    private void Broadcast(ushort id, Entry entry)
    {
        if (Api?.NetServer.IsStarted != true) return;
        foreach (var pair in entries)
            if (pair.Value.Session.Length != 0) Send(pair.Key, pair.Value, id, entry);
    }

    private void Send(ushort to, Entry recipient, ushort from, Entry entry)
    {
        var visit = entry.Visit;
        SafeSendCollection(RoomMessage.Member, new RoomPacket
        {
            Session = recipient.Session, Player = from, Connection = entry.Generation, Revision = visit.Stamp.Revision,
            Visit = visit.Visit, Scene = visit.Scene, Slot = visit.Slot, Connected = visit.Connected, IsSelf = to == from,
            SyncEncounterDefeats = syncEncounterDefeats, Name = entry.Name, QuestStage = visit.QuestStage
        }, to);
    }
}
#endif
