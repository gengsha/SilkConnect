#if WITH_SSMP
// Dedicated lightweight SSMP ClientAddon/ServerAddon ("SilkConnectSkins") for multiplayer
// per-player skin synchronization.
// Only transmits selection metadata and negotiated display receipts, never skin files.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using SSMP.Api.Client;
using SSMP.Api.Client.Networking;
using SSMP.Api.Server;
using SSMP.Api.Server.Networking;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using SilkConnect.Visuals;
using SilkConnect.Room;

namespace SilkConnect.Skins;

internal enum SkinChannel : byte
{
    Control = 0
}

internal enum SkinPacketKind : byte
{
    Announce = 0,
    PeerSkin = 1,
    PeerCleared = 2,
    Capabilities = 3,
    PeerReceipt = 4,
    ReceiptRequest = 5
}

internal sealed class SkinPacket : IPacketData
{
    internal const string AddonId = "SilkConnectSkins";
    // Keep the SSMP addon version and SkinPacket field order stable. The optional
    // appearance capability is negotiated inside the existing packet envelope so
    // old clients continue to join and receive the original body fingerprint.
    internal const string Protocol = "1";
    internal const string AppearanceCapability = "appearance-v1";
    internal const string ReceiptCapability = "receipt-v1";

    internal SkinPacketKind Kind;
    internal ushort PlayerId;
    internal string SkinName = "";
    internal string Fingerprint = "";

    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet)
    {
        packet.Write((byte)Kind);
        packet.Write(PlayerId);
        packet.Write(SkinName ?? "");
        packet.Write(Fingerprint ?? "");
    }

    public void ReadData(IPacket packet)
    {
        Kind = (SkinPacketKind)packet.ReadByte();
        PlayerId = packet.ReadUShort();
        SkinName = packet.ReadString();
        Fingerprint = packet.ReadString();
    }
}

internal sealed class RemotePeerSkinState
{
    internal ushort PlayerId;
    internal string PlayerName = "";
    internal string AdvertisedName = "";
    internal string AdvertisedFingerprint = "";
    internal SkinPackMetadata? MatchedPack;
    internal SkinDisplayStatus MatchStatus = SkinDisplayStatus.Default;
    internal readonly SkinReceipt Receipt = new();
    internal readonly SkinDeclarationOrder DeclarationOrder = new();
    internal SkinDisplayStatus MySkinOnPeer;
    internal SkinDisplayStatus MyView;
    internal SkinDisplayStatus SentDisplayStatus;
    internal string RequestedTicket = "";
    internal ulong Connection;

    internal void ClearAdvertisement()
    {
        AdvertisedName = AdvertisedFingerprint = RequestedTicket = "";
        MatchedPack = null;
        MatchStatus = SkinDisplayStatus.Default;
        SentDisplayStatus = SkinDisplayStatus.Unknown;
    }

    internal bool WantsCustomSkin => !string.IsNullOrEmpty(AdvertisedName) || !string.IsNullOrEmpty(AdvertisedFingerprint);
}

internal sealed class SkinSyncServer : ServerAddon
{
    private readonly Action<string> log;
    private readonly ConcurrentQueue<Action> pending = new();
    private readonly Dictionary<ushort, (string Name, string BodyFingerprint, string AppearanceFingerprint, bool HasAppearance)> peerSkins = new();
    private readonly HashSet<ushort> appearancePeers = new();
    private readonly HashSet<ushort> receiptPeers = new();
    private readonly Dictionary<ushort, SkinDeclarationOrder> declarationOrder = new();
    private IServerApi? api;
    private IServerAddonNetworkSender<SkinChannel>? sender;

    protected override string Name => SkinPacket.AddonId;
    protected override string Version => SkinPacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    internal SkinSyncServer(Action<string> log)
    {
        this.log = log;
    }

    public override void Initialize(IServerApi serverApi)
    {
        api = serverApi;
        sender = serverApi.NetServer.GetNetworkSender<SkinChannel>(this);
        var receiver = serverApi.NetServer.GetNetworkReceiver<SkinChannel>(
            this,
            _ => new PacketDataCollection<SkinPacket>());
        receiver.RegisterPacketHandler<SkinPacket>(
            SkinChannel.Control,
            (senderId, packet) =>
            {
                if (packet == null) return;
                var copy = new SkinPacket
                {
                    Kind = packet.Kind,
                    // Only the directed receipt messages use this as a destination.
                    // The sender's identity always comes from SSMP.
                    PlayerId = packet.PlayerId,
                    SkinName = packet.SkinName ?? "",
                    Fingerprint = packet.Fingerprint ?? ""
                };
                pending.Enqueue(() => HandlePacket(senderId, copy));
            });

        serverApi.ServerManager.PlayerConnectEvent += player =>
        {
            if (player != null) pending.Enqueue(() => SendRosterTo(player.Id));
        };
        serverApi.ServerManager.PlayerDisconnectEvent += player =>
        {
            if (player != null) pending.Enqueue(() => HandleDisconnect(player.Id));
        };
        serverApi.ServerManager.ServerShutdownEvent += () => pending.Enqueue(() =>
        {
            peerSkins.Clear();
            appearancePeers.Clear();
            receiptPeers.Clear();
            declarationOrder.Clear();
        });
        log("[skins] server.ready");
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
                log($"[skins] server.error {ex.GetType().Name}:{ex.Message}");
            }
        }
    }

    private void HandlePacket(ushort senderId, SkinPacket packet)
    {
        switch (packet.Kind)
        {
            case SkinPacketKind.Announce:
                HandleAnnounce(senderId, packet);
                break;
            case SkinPacketKind.Capabilities:
                HandleCapabilities(senderId, packet);
                break;
            case SkinPacketKind.ReceiptRequest:
            case SkinPacketKind.PeerReceipt:
                HandlePeerReceipt(senderId, packet);
                break;
        }
    }

    private void HandleCapabilities(ushort senderId, SkinPacket packet)
    {
        if (api == null || sender == null || !api.NetServer.IsStarted ||
            packet.Fingerprint != SkinPacket.AppearanceCapability) return;

        bool changed = appearancePeers.Add(senderId);
        if (packet.SkinName == SkinPacket.ReceiptCapability) receiptPeers.Add(senderId);
        sender.SendCollectionData(SkinChannel.Control, new SkinPacket
        {
            Kind = SkinPacketKind.Capabilities,
            SkinName = receiptPeers.Contains(senderId) ? SkinPacket.ReceiptCapability : "",
            Fingerprint = SkinPacket.AppearanceCapability
        }, senderId);

        // The target may have received the roster before its capability probe
        // was processed. Resend it now using the negotiated representation.
        if (changed) SendRosterTo(senderId);
    }

    private void HandleAnnounce(ushort senderId, SkinPacket packet)
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;
        if (packet.Kind != SkinPacketKind.Announce) return;
        if (!SkinCatalogRules.IsValidNetworkToken(packet.SkinName, SkinCatalogRules.MaxSkinNameLength) ||
            !SkinCatalogRules.IsValidNetworkToken(packet.Fingerprint, SkinCatalogRules.MaxFingerprintLength))
        {
            return;
        }

        string name = packet.SkinName.Trim();
        string advertised = packet.Fingerprint.Trim();
        if (name.Length == 0 && advertised.Length == 0)
        {
            peerSkins.Remove(senderId);
            foreach (var peer in api.ServerManager.Players)
            {
                if (peer == null || peer.Id == senderId) continue;
                sender.SendCollectionData(SkinChannel.Control, new SkinPacket
                {
                    Kind = SkinPacketKind.PeerCleared,
                    PlayerId = senderId
                }, peer.Id);
            }
            return;
        }
        string bodyFingerprint = "";
        string appearanceFingerprint = "";
        bool hasAppearance = false;
        if (advertised.Length > 0 && !SkinCatalogRules.TryDecodeNetworkFingerprint(
            advertised, out bodyFingerprint, out appearanceFingerprint, out hasAppearance)) return;
        if (hasAppearance && !appearancePeers.Contains(senderId)) return;
        if (!declarationOrder.TryGetValue(senderId, out var order))
            declarationOrder[senderId] = order = new SkinDeclarationOrder();
        if (!order.Accept(name, advertised)) return;

        bool firstAnnounce = !peerSkins.ContainsKey(senderId);
        peerSkins[senderId] = (name, bodyFingerprint, appearanceFingerprint, hasAppearance);

        // Send existing roster to a freshly connected client in case PlayerConnectEvent raced addon init.
        if (firstAnnounce) SendRosterTo(senderId);

        foreach (var peer in api.ServerManager.Players)
        {
            if (peer == null || peer.Id == senderId) continue;
            SendPeerSkin(senderId, peer.Id);
        }
    }

    private void SendRosterTo(ushort targetId)
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;
        foreach (var kv in peerSkins)
        {
            if (kv.Key == targetId) continue;
            sender.SendCollectionData(SkinChannel.Control, new SkinPacket
            {
                Kind = SkinPacketKind.PeerSkin,
                PlayerId = kv.Key,
                SkinName = kv.Value.Name,
                Fingerprint = EncodeForTarget(kv.Value, targetId)
            }, targetId);
        }
    }

    private void HandleDisconnect(ushort playerId)
    {
        peerSkins.Remove(playerId);
        appearancePeers.Remove(playerId);
        receiptPeers.Remove(playerId);
        declarationOrder.Remove(playerId);
        if (api == null || sender == null || !api.NetServer.IsStarted) return;
        foreach (var peer in api.ServerManager.Players)
        {
            if (peer == null || peer.Id == playerId) continue;
            sender.SendCollectionData(SkinChannel.Control, new SkinPacket
            {
                Kind = SkinPacketKind.PeerCleared,
                PlayerId = playerId
            }, peer.Id);
        }
    }

    private void HandlePeerReceipt(ushort senderId, SkinPacket packet)
    {
        if (api == null || sender == null || !api.NetServer.IsStarted) return;
        bool request = packet.Kind == SkinPacketKind.ReceiptRequest;
        ushort owner = request ? senderId : packet.PlayerId;
        if (!peerSkins.TryGetValue(owner, out var state) || !state.HasAppearance ||
            !SkinReceipt.CanRoute(senderId, packet.PlayerId, receiptPeers.Contains(senderId),
                receiptPeers.Contains(packet.PlayerId), state.BodyFingerprint + state.AppearanceFingerprint, packet.Fingerprint)) return;
        if (request ? !SkinReceipt.ValidTicket(packet.SkinName) : !SkinReceipt.TryDecode(packet.SkinName, out _, out _)) return;

        sender.SendCollectionData(SkinChannel.Control, new SkinPacket
        {
            Kind = packet.Kind,
            PlayerId = senderId,
            SkinName = packet.SkinName,
            Fingerprint = packet.Fingerprint
        }, packet.PlayerId);
    }

    private void SendPeerSkin(ushort playerId, ushort targetId)
    {
        if (sender == null || !peerSkins.TryGetValue(playerId, out var state)) return;
        sender.SendCollectionData(SkinChannel.Control, new SkinPacket
        {
            Kind = SkinPacketKind.PeerSkin,
            PlayerId = playerId,
            SkinName = state.Name,
            Fingerprint = EncodeForTarget(state, targetId)
        }, targetId);
    }

    private string EncodeForTarget(
        (string Name, string BodyFingerprint, string AppearanceFingerprint, bool HasAppearance) state,
        ushort targetId)
    {
        return state.HasAppearance && appearancePeers.Contains(targetId)
            ? state.BodyFingerprint + state.AppearanceFingerprint
            : state.BodyFingerprint;
    }
}

internal sealed class SkinSyncClient : ClientAddon, IDisposable
{
    private readonly Action<string> log;
    private readonly SkinsPlugin plugin;
    private readonly SkinRuntimeEngine engine;
    private readonly Func<IReadOnlyList<SkinPackMetadata>> getCatalog;
    private readonly ConcurrentQueue<SkinPacket> inbox = new();
    private readonly Dictionary<ushort, RemotePeerSkinState> peerStates = new();

    private IClientApi? api;
    private IClientAddonNetworkSender<SkinChannel>? sender;
    private bool addonReady;
    private bool appearanceCapabilityConfirmed;
    private bool receiptsConfirmed;
    private (string Name, string Fingerprint)? published;
    private string PublishedFingerprint => published?.Fingerprint ?? "";
    internal int Announcements { get; private set; }
    internal bool PauseTestReceipts;
    private SkinPacket? lastTestReceipt;
    private float nextBindingCheck;
    private float nextReceiptCheck;

    protected override string Name => SkinPacket.AddonId;
    protected override string Version => SkinPacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    internal IClientApi? Api => api;
    internal bool IsConnected => api != null && api.NetClient.IsConnected;

    internal SkinSyncClient(
        Action<string> log,
        SkinsPlugin plugin,
        SkinRuntimeEngine engine,
        Func<IReadOnlyList<SkinPackMetadata>> getCatalog)
    {
        this.log = log;
        this.plugin = plugin;
        this.engine = engine;
        this.getCatalog = getCatalog;
    }

    public override void Initialize(IClientApi clientApi)
    {
        api = clientApi;
        sender = clientApi.NetClient.GetNetworkSender<SkinChannel>(this);
        var receiver = clientApi.NetClient.GetNetworkReceiver<SkinChannel>(
            this,
            _ => new PacketDataCollection<SkinPacket>());
        receiver.RegisterPacketHandler<SkinPacket>(
            SkinChannel.Control,
            packet =>
            {
                if (packet != null) inbox.Enqueue(packet);
            });

        clientApi.ClientManager.ConnectEvent += OnConnected;
        clientApi.ClientManager.DisconnectEvent += OnDisconnected;
        clientApi.ClientManager.PlayerDisconnectEvent += OnPeerDisconnected;

        RemoteAvatarLifecycle.Install(log);
        RemoteAvatarLifecycle.Ready += OnAvatarReady;
        RemoteAvatarLifecycle.Released += OnAvatarReleased;

        plugin.RegisterClientCommands(clientApi);
        log("[skins] client.ready");
    }

    private void OnConnected()
    {
        // SSMP raises ConnectEvent after processing server info and assigning addon IDs.
        engine.CheckLocalAfterPoolChange();
        addonReady = true;
        appearanceCapabilityConfirmed = false;
        receiptsConfirmed = false;
        published = null;
        sender?.SendCollectionData(SkinChannel.Control, new SkinPacket
        {
            Kind = SkinPacketKind.Capabilities,
            SkinName = SkinPacket.ReceiptCapability,
            Fingerprint = SkinPacket.AppearanceCapability
        });
        AnnounceLocalSkin();
    }

    private void OnDisconnected()
    {
        addonReady = false;
        appearanceCapabilityConfirmed = false;
        receiptsConfirmed = false;
        published = null;
        lastTestReceipt = null;
        while (inbox.TryDequeue(out _)) { }
        peerStates.Clear();
        engine.ReleaseAvatars();
        engine.ClearAllRemotePlayers();
        engine.CheckLocalAfterPoolChange();
    }

    internal void AnnounceLocalSkin()
    {
        if (!addonReady || api == null || sender == null || !api.NetClient.IsConnected) return;
        var selection = plugin.Selection.Publication(plugin.ShareMySkin, appearanceCapabilityConfirmed);
        if (published == selection) return;
        foreach (var state in peerStates.Values) state.Receipt.Reset();
        sender.SendCollectionData(SkinChannel.Control, new SkinPacket
        {
            Kind = SkinPacketKind.Announce,
            SkinName = selection.Name,
            Fingerprint = selection.Fingerprint
        });
        published = selection;
        Announcements++;
        log($"[skins] announce pack=\"{selection.Name}\" fp={selection.Fingerprint} share={plugin.ShareMySkin} at={Time.unscaledTimeAsDouble:F4}");
    }

    internal void ReResolveAllPeers()
    {
        var catalog = getCatalog();
        foreach (var state in peerStates.Values)
        {
            (state.MatchedPack, state.MatchStatus) = SkinMatch.Resolve(catalog, state.AdvertisedName, state.AdvertisedFingerprint);
        }
        RefreshTeammateSkinVisibility();
    }

    internal void RefreshTeammateSkinVisibility()
    {
        if (!plugin.ShowTeammateSkins)
        {
            engine.ClearAllRemotePlayers();
            return;
        }
        RefreshMatchedPeers();
    }

    private RemotePeerSkinState GetPeer(ushort id)
    {
        if (!peerStates.TryGetValue(id, out var state))
            peerStates[id] = state = new RemotePeerSkinState { PlayerId = id };
        if (RoomPlugin.Client is { } room && room.TryResolveParticipant(id, out var peer))
        {
            if (state.Connection != 0 && state.Connection != peer.Connection)
            {
                engine.ClearRemotePlayer(id);
                peerStates[id] = state = new RemotePeerSkinState { PlayerId = id };
            }
            state.Connection = peer.Connection;
        }
        return state;
    }

    private static (ulong, int, int)? SceneScope(IClientPlayer? player)
    {
        if (player == null || !player.IsInLocalScene || player.PlayerContainer == null ||
            RoomPlugin.Client is not { } room || !room.TryGetLocalParticipant(out var local, out _) ||
            local == player.Id || room.TeammateSharesScene(player.Id, room.LocalSceneName) != true ||
            !room.TryResolveParticipant(player.Id, out var peer)) return null;
        return (peer.Connection, room.CurrentVisit, peer.Visit);
    }

    internal IReadOnlyList<RemotePeerSkinState> SnapshotPeers()
    {
        if (api == null || !api.NetClient.IsConnected) return Array.Empty<RemotePeerSkinState>();
        var list = new List<RemotePeerSkinState>();
        foreach (var peer in api.ClientManager.Players)
        {
            if (peer == null) continue;
            var state = GetPeer(peer.Id);
            state.PlayerName = string.IsNullOrEmpty(peer.Username) ? $"#{peer.Id}" : peer.Username;
            var scope = SceneScope(peer);
            state.MySkinOnPeer = state.Receipt.Read(PublishedFingerprint, scope, Time.unscaledTimeAsDouble);
            state.MyView = DisplayStatus(state, peer, scope.HasValue);
            list.Add(state);
        }
        return list.OrderBy(p => p.PlayerId).ToArray();
    }

    internal void Tick()
    {
        if (api?.NetClient.IsConnected != true)
        {
            if (addonReady) OnDisconnected();
            return;
        }
        if (!addonReady) return;

        int processed = 0;
        while (processed < 32 && inbox.TryDequeue(out var packet))
        {
            processed++;
            HandlePacket(packet);
        }

        // Check only matched custom bindings for in-place renderer/library replacement.
        if (plugin.ShowTeammateSkins && Time.unscaledTime >= nextBindingCheck)
        {
            nextBindingCheck = Time.unscaledTime + 2f;
            RefreshMatchedPeers();
        }
        if (Time.unscaledTime >= nextReceiptCheck)
        {
            nextReceiptCheck = Time.unscaledTime + 0.25f;
            SendPeerReceipts();
        }
    }

    private void HandlePacket(SkinPacket packet)
    {
        if (packet.Kind == SkinPacketKind.Capabilities)
        {
            if (packet.Fingerprint == SkinPacket.AppearanceCapability && !appearanceCapabilityConfirmed)
            {
                appearanceCapabilityConfirmed = true;
                receiptsConfirmed = packet.SkinName == SkinPacket.ReceiptCapability;
                AnnounceLocalSkin();
            }
            return;
        }
        if (packet.Kind == SkinPacketKind.PeerReceipt)
        {
            if (AcceptReceipt(packet) && TestRuntime.IsRoomTest) lastTestReceipt = packet;
            return;
        }
        if (packet.Kind == SkinPacketKind.ReceiptRequest)
        {
            if (!receiptsConfirmed || !SkinReceipt.ValidTicket(packet.SkinName) ||
                !peerStates.TryGetValue(packet.PlayerId, out var viewer) ||
                viewer.AdvertisedFingerprint != packet.Fingerprint) return;
            viewer.RequestedTicket = packet.SkinName;
            viewer.SentDisplayStatus = SkinDisplayStatus.Unknown;
            return;
        }
        if (packet.Kind == SkinPacketKind.PeerCleared)
        {
            // A withdrawal is independent of this viewer's receipt for our skin.
            if (peerStates.TryGetValue(packet.PlayerId, out var cleared)) cleared.ClearAdvertisement();
            engine.ClearRemotePlayer(packet.PlayerId);
            return;
        }

        if (packet.Kind != SkinPacketKind.PeerSkin) return;

        var state = GetPeer(packet.PlayerId);
        if (!state.DeclarationOrder.Accept(packet.SkinName, packet.Fingerprint))
        {
            if (TestRuntime.IsRoomTest) log($"[skins] peer.ignored player={packet.PlayerId} digits={packet.Fingerprint.Length}");
            return;
        }
        if (state.AdvertisedFingerprint != packet.Fingerprint) state.ClearAdvertisement();
        state.AdvertisedName = packet.SkinName ?? "";
        state.AdvertisedFingerprint = packet.Fingerprint ?? "";
        (state.MatchedPack, state.MatchStatus) = SkinMatch.Resolve(getCatalog(), state.AdvertisedName, state.AdvertisedFingerprint);

        var peer = FindClientPlayer(packet.PlayerId);
        if (peer != null && !string.IsNullOrEmpty(peer.Username)) state.PlayerName = peer.Username;

        log($"[skins] peer.update player={packet.PlayerId} advertised=\"{state.AdvertisedName}\" fp={state.AdvertisedFingerprint} matched=\"{state.MatchedPack?.DisplayName ?? "Default"}\" showTeammates={plugin.ShowTeammateSkins}");

        if (peer != null) ApplyPeerSkin(peer);
    }

    private void RefreshMatchedPeers()
    {
        if (api?.NetClient.IsConnected != true) return;
        foreach (var state in peerStates.Values)
        {
            if (state.MatchedPack == null) engine.ClearRemotePlayer(state.PlayerId);
            else if (FindClientPlayer(state.PlayerId) is { } player) ApplyPeerSkin(player);
        }
    }

    private void OnAvatarReady(IClientPlayer player)
    {
        // Checkout can precede the first skin packet, including for peers
        // without this addon. Only sanitize the clone on actual checkout.
        engine.PrepareRemoteAvatar(player.Id, player.PlayerContainer);
        engine.TrackAvatar(player);
        ApplyPeerSkin(player);
    }

    private void ApplyPeerSkin(IClientPlayer player)
    {
        if (!peerStates.TryGetValue(player.Id, out var state)) return;
        if (!string.IsNullOrEmpty(player.Username)) state.PlayerName = player.Username;
        engine.ApplyRemotePlayerSkin(player.Id, player.PlayerContainer,
            plugin.ShowTeammateSkins ? state.MatchedPack : null, state.MatchStatus == SkinDisplayStatus.BodyOnly);
    }

    private void OnAvatarReleased(IClientPlayer player)
    {
        engine.ReleaseAvatar(player.Id);
        engine.ClearRemotePlayer(player.Id);
        if (!peerStates.TryGetValue(player.Id, out var state)) return;
        state.Receipt.Reset();
        state.SentDisplayStatus = SkinDisplayStatus.Unknown;
    }

    private void OnPeerDisconnected(IClientPlayer player)
    {
        peerStates.Remove(player.Id);
        engine.ReleaseAvatar(player.Id);
        engine.ClearRemotePlayer(player.Id);
    }

    private bool AcceptReceipt(SkinPacket packet) => receiptsConfirmed && IsConnected &&
        peerStates.TryGetValue(packet.PlayerId, out var state) &&
        state.Receipt.Accept(PublishedFingerprint, SceneScope(FindClientPlayer(packet.PlayerId)),
            packet.Fingerprint, packet.SkinName, Time.unscaledTimeAsDouble);

    internal bool? ReplayTestReceipt() => TestRuntime.IsRoomTest && lastTestReceipt != null
        ? AcceptReceipt(lastTestReceipt) : null;

    private SkinDisplayStatus DisplayStatus(RemotePeerSkinState state, IClientPlayer peer, bool sameScene)
    {
        if (!plugin.ShowTeammateSkins) return SkinDisplayStatus.Disabled;
        if (!state.WantsCustomSkin) return SkinDisplayStatus.Default;
        if (!sameScene) return SkinDisplayStatus.Waiting;
        if (state.MatchedPack == null) return state.MatchStatus;
        var rendered = engine.RemoteDisplayStatus(state.PlayerId, peer.PlayerContainer, state.MatchedPack);
        return rendered == SkinDisplayStatus.Matched ? state.MatchStatus : rendered;
    }

    private void SendPeerReceipts()
    {
        if (!receiptsConfirmed || sender == null || api == null || !api.NetClient.IsConnected) return;
        foreach (var peer in api.ClientManager.Players)
        {
            if (peer == null) continue;
            var state = GetPeer(peer.Id);
            if (SceneScope(peer) is not { } scope)
            {
                state.Receipt.Reset();
                continue;
            }
            if (PublishedFingerprint.Length > 0 && state.Receipt.Begin(PublishedFingerprint, scope, Time.unscaledTimeAsDouble))
            {
                sender.SendCollectionData(SkinChannel.Control, new SkinPacket
                {
                    Kind = SkinPacketKind.ReceiptRequest, PlayerId = peer.Id,
                    SkinName = state.Receipt.Ticket, Fingerprint = PublishedFingerprint
                });
            }
            if (state.RequestedTicket.Length == 0 || (TestRuntime.IsRoomTest && PauseTestReceipts)) continue;
            var status = DisplayStatus(state, peer, true);
            if (status == state.SentDisplayStatus) continue;
            state.SentDisplayStatus = status;
            sender.SendCollectionData(SkinChannel.Control, new SkinPacket
            {
                Kind = SkinPacketKind.PeerReceipt,
                PlayerId = state.PlayerId,
                SkinName = state.RequestedTicket + ":" + status,
                Fingerprint = state.AdvertisedFingerprint
            });
        }
    }

    public void Dispose()
    {
        RemoteAvatarLifecycle.Ready -= OnAvatarReady;
        RemoteAvatarLifecycle.Released -= OnAvatarReleased;
        if (api != null)
        {
            api.ClientManager.ConnectEvent -= OnConnected;
            api.ClientManager.DisconnectEvent -= OnDisconnected;
            api.ClientManager.PlayerDisconnectEvent -= OnPeerDisconnected;
        }
        OnDisconnected();
    }

    internal IClientPlayer? FindClientPlayer(ushort id)
    {
        if (api == null) return null;
        foreach (var p in api.ClientManager.Players)
        {
            if (p != null && p.Id == id) return p;
        }
        return null;
    }

    internal GameObject? FindPlayerContainer(ushort id) => FindClientPlayer(id)?.PlayerContainer;
}
#endif
