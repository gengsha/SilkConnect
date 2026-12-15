#if WITH_SSMP
// Dedicated lightweight SSMP ClientAddon/ServerAddon ("SilkConnectSkins") for multiplayer
// per-player skin synchronization.
// Only transmits skin display name + 16-char core atlas content fingerprint (~40-80 bytes);
// never transfers multi-hundred-MB texture packs over the network.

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

namespace SilkConnect.Skins;

internal enum SkinChannel : byte
{
    Control = 0
}

internal enum SkinPacketKind : byte
{
    Announce = 0,
    PeerSkin = 1,
    PeerCleared = 2
}

internal sealed class SkinPacket : IPacketData
{
    internal const string AddonId = "SilkConnectSkins";
    internal const string Protocol = "1";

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

    internal bool WantsCustomSkin => !string.IsNullOrEmpty(AdvertisedName) || !string.IsNullOrEmpty(AdvertisedFingerprint);
}

internal sealed class SkinSyncServer : ServerAddon
{
    private readonly Action<string> log;
    private readonly ConcurrentQueue<Action> pending = new();
    private readonly Dictionary<ushort, (string Name, string Fingerprint)> peerSkins = new();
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
                    PlayerId = senderId,
                    SkinName = packet.SkinName ?? "",
                    Fingerprint = packet.Fingerprint ?? ""
                };
                pending.Enqueue(() => HandleAnnounce(senderId, copy));
            });

        serverApi.ServerManager.PlayerConnectEvent += player =>
        {
            if (player != null) pending.Enqueue(() => SendRosterTo(player.Id));
        };
        serverApi.ServerManager.PlayerDisconnectEvent += player =>
        {
            if (player != null) pending.Enqueue(() => HandleDisconnect(player.Id));
        };
        serverApi.ServerManager.ServerShutdownEvent += () => pending.Enqueue(() => peerSkins.Clear());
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
        string fp = packet.Fingerprint.Trim();
        bool firstAnnounce = !peerSkins.ContainsKey(senderId);
        peerSkins[senderId] = (name, fp);

        // Send existing roster to a freshly connected client in case PlayerConnectEvent raced addon init.
        if (firstAnnounce) SendRosterTo(senderId);

        foreach (var peer in api.ServerManager.Players)
        {
            if (peer == null || peer.Id == senderId) continue;
            sender.SendCollectionData(SkinChannel.Control, new SkinPacket
            {
                Kind = SkinPacketKind.PeerSkin,
                PlayerId = senderId,
                SkinName = name,
                Fingerprint = fp
            }, peer.Id);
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
                Fingerprint = kv.Value.Fingerprint
            }, targetId);
        }
    }

    private void HandleDisconnect(ushort playerId)
    {
        peerSkins.Remove(playerId);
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
    private float nextBindingCheck;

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

        RemoteAvatarLifecycle.Install(log);
        RemoteAvatarLifecycle.Ready += OnAvatarReady;
        RemoteAvatarLifecycle.Released += OnAvatarReleased;

        plugin.RegisterClientCommands(clientApi);
        log("[skins] client.ready");
    }

    private void OnConnected()
    {
        // SSMP raises ConnectEvent after processing server info and assigning addon IDs.
        addonReady = true;
        AnnounceLocalSkin();
    }

    private void OnDisconnected()
    {
        addonReady = false;
        while (inbox.TryDequeue(out _)) { }
        peerStates.Clear();
        engine.ClearAllRemotePlayers();
    }

    internal void AnnounceLocalSkin()
    {
        if (!addonReady || api == null || sender == null || !api.NetClient.IsConnected) return;
        var active = engine.ActiveLocalPack;
        sender.SendCollectionData(SkinChannel.Control, new SkinPacket
        {
            Kind = SkinPacketKind.Announce,
            SkinName = active?.DisplayName ?? "",
            Fingerprint = active?.Fingerprint ?? ""
        });
        log($"[skins] announce pack=\"{active?.DisplayName ?? "Default"}\" fp={active?.Fingerprint ?? ""}");
    }

    internal void ReResolveAllPeers()
    {
        var catalog = getCatalog();
        foreach (var state in peerStates.Values)
        {
            state.MatchedPack = state.WantsCustomSkin
                ? SkinCatalogRules.ResolveRemoteSkin(catalog, state.AdvertisedName, state.AdvertisedFingerprint)
                : null;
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

    internal IReadOnlyList<RemotePeerSkinState> SnapshotPeers()
    {
        if (api == null || !api.NetClient.IsConnected) return Array.Empty<RemotePeerSkinState>();
        var list = new List<RemotePeerSkinState>();
        var seenIds = new HashSet<ushort>();

        foreach (var peer in api.ClientManager.Players)
        {
            if (peer == null) continue;
            seenIds.Add(peer.Id);
            if (!peerStates.TryGetValue(peer.Id, out var state))
            {
                state = new RemotePeerSkinState { PlayerId = peer.Id, PlayerName = peer.Username ?? $"#{peer.Id}" };
            }
            else if (!string.IsNullOrEmpty(peer.Username))
            {
                state.PlayerName = peer.Username;
            }
            list.Add(state);
        }

        foreach (var kv in peerStates)
        {
            if (!seenIds.Contains(kv.Key)) list.Add(kv.Value);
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
    }

    private void HandlePacket(SkinPacket packet)
    {
        if (packet.Kind == SkinPacketKind.PeerCleared)
        {
            peerStates.Remove(packet.PlayerId);
            engine.ClearRemotePlayer(packet.PlayerId);
            return;
        }

        if (packet.Kind != SkinPacketKind.PeerSkin) return;

        var catalog = getCatalog();
        var matched = (!string.IsNullOrEmpty(packet.SkinName) || !string.IsNullOrEmpty(packet.Fingerprint))
            ? SkinCatalogRules.ResolveRemoteSkin(catalog, packet.SkinName, packet.Fingerprint)
            : null;

        if (!peerStates.TryGetValue(packet.PlayerId, out var state))
        {
            state = new RemotePeerSkinState { PlayerId = packet.PlayerId };
            peerStates[packet.PlayerId] = state;
        }
        state.AdvertisedName = packet.SkinName ?? "";
        state.AdvertisedFingerprint = packet.Fingerprint ?? "";
        state.MatchedPack = matched;

        var peer = FindClientPlayer(packet.PlayerId);
        if (peer != null && !string.IsNullOrEmpty(peer.Username)) state.PlayerName = peer.Username;

        log($"[skins] peer.update player={packet.PlayerId} advertised=\"{state.AdvertisedName}\" fp={state.AdvertisedFingerprint} matched=\"{matched?.DisplayName ?? "Default"}\" showTeammates={plugin.ShowTeammateSkins}");

        if (peer != null) OnAvatarReady(peer);
    }

    private void RefreshMatchedPeers()
    {
        if (api?.NetClient.IsConnected != true) return;
        foreach (var state in peerStates.Values)
        {
            if (state.MatchedPack == null) engine.ClearRemotePlayer(state.PlayerId);
            else if (FindClientPlayer(state.PlayerId) is { } player) OnAvatarReady(player);
        }
    }

    private void OnAvatarReady(IClientPlayer player)
    {
        if (!peerStates.TryGetValue(player.Id, out var state)) return;
        if (!string.IsNullOrEmpty(player.Username)) state.PlayerName = player.Username;
        engine.ApplyRemotePlayerSkin(player.Id, player.PlayerContainer,
            plugin.ShowTeammateSkins ? state.MatchedPack : null);
    }

    private void OnAvatarReleased(IClientPlayer player) => engine.ClearRemotePlayer(player.Id);

    public void Dispose()
    {
        RemoteAvatarLifecycle.Ready -= OnAvatarReady;
        RemoteAvatarLifecycle.Released -= OnAvatarReleased;
        if (api != null)
        {
            api.ClientManager.ConnectEvent -= OnConnected;
            api.ClientManager.DisconnectEvent -= OnDisconnected;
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
