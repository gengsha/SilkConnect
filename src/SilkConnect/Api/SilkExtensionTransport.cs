#if WITH_SSMP
using System;
using System.Collections.Generic;
using SilkConnect.Room;
using SSMP.Api.Client;
using SSMP.Api.Client.Networking;
using SSMP.Api.Server;
using SSMP.Api.Server.Networking;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;

namespace SilkConnect.Api;

internal enum SilkExtChannel : byte
{
    Reliable = 0,
    Unreliable = 1
}

internal abstract class SilkExtPacketBase : IPacketData
{
    internal const string AddonId = "SilkConnectExt";
    internal const string Protocol = "1";

    internal string Channel = "";
    internal byte[] Payload = Array.Empty<byte>();

    public abstract bool IsReliable { get; }
    public bool DropReliableDataIfNewerExists => false;

    public void WriteData(IPacket packet)
    {
        packet.Write(Channel ?? "");
        int len = Payload?.Length ?? 0;
        if (len > SilkExtensionTransportRules.MaxPayloadBytes) len = SilkExtensionTransportRules.MaxPayloadBytes;
        packet.Write((ushort)len);
        for (int i = 0; i < len; i++) packet.Write(Payload![i]);
    }

    public void ReadData(IPacket packet)
    {
        Channel = packet.ReadString() ?? "";
        ushort len = packet.ReadUShort();
        if (len > SilkExtensionTransportRules.MaxPayloadBytes)
            throw new InvalidOperationException($"SilkConnectExt payload exceeds limit: {len}");
        if (len == 0)
        {
            Payload = Array.Empty<byte>();
            return;
        }
        var data = new byte[len];
        for (int i = 0; i < len; i++) data[i] = packet.ReadByte();
        Payload = data;
    }
}

internal sealed class SilkExtReliablePacket : SilkExtPacketBase
{
    public override bool IsReliable => true;
}

internal sealed class SilkExtUnreliablePacket : SilkExtPacketBase
{
    public override bool IsReliable => false;
}

internal sealed class SilkExtensionTransport : ISilkExtensionTransport
{
    private readonly SilkExtensionClientAddon clientAddon;
    private readonly SilkExtensionServerAddon serverAddon;
    private readonly Dictionary<string, Action<byte[]>> clientHandlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<ushort, byte[]>> serverHandlers = new(StringComparer.Ordinal);
    private readonly object handlerSync = new();

    internal SilkExtensionTransport(Action<string> log)
    {
        clientAddon = new SilkExtensionClientAddon(this, log);
        serverAddon = new SilkExtensionServerAddon(this, log);
    }

    internal void RegisterAddons()
    {
        ClientAddon.RegisterAddon(clientAddon);
        ServerAddon.RegisterAddon(serverAddon);
    }

    internal void Tick()
    {
        serverAddon.Tick();
        clientAddon.Tick();
    }

    public bool IsClientConnected => clientAddon.IsConnected;
    public bool IsServerRunning => serverAddon.IsRunning;

    public event Action<ushort>? ServerClientConnected;
    public event Action<ushort>? ServerClientDisconnected;
    public event Action? ServerStarted;
    public event Action? ServerStopped;

    public bool SendToServer(string channelId, byte[] payload, bool reliable = true)
    {
        if (!SilkExtensionTransportRules.IsValidChannel(channelId) || !SilkExtensionTransportRules.IsValidPayload(payload))
            return false;
        return clientAddon.Send(channelId, payload, reliable);
    }

    public bool SendToClient(string channelId, ushort playerId, byte[] payload, bool reliable = true)
    {
        if (!SilkExtensionTransportRules.IsValidChannel(channelId) || !SilkExtensionTransportRules.IsValidPayload(payload))
            return false;
        return serverAddon.SendToClient(channelId, playerId, payload, reliable);
    }

    public void BroadcastToClients(string channelId, byte[] payload, bool reliable = true, ushort? excludePlayerId = null)
    {
        if (!SilkExtensionTransportRules.IsValidChannel(channelId) || !SilkExtensionTransportRules.IsValidPayload(payload))
            return;
        serverAddon.Broadcast(channelId, payload, reliable, excludePlayerId);
    }

    public void BroadcastToSameScene(string channelId, ushort sourcePlayerId, byte[] payload, bool reliable = true, bool includeSender = false)
    {
        if (!SilkExtensionTransportRules.IsValidChannel(channelId) || !SilkExtensionTransportRules.IsValidPayload(payload))
            return;
        serverAddon.BroadcastSameScene(channelId, sourcePlayerId, payload, reliable, includeSender);
    }

    public void RegisterClientHandler(string channelId, Action<byte[]> handler)
    {
        if (!SilkExtensionTransportRules.IsValidChannel(channelId))
            throw new ArgumentException("Invalid extension channel id.", nameof(channelId));
        if (handler == null) throw new ArgumentNullException(nameof(handler));
        lock (handlerSync) clientHandlers[channelId] = handler;
    }

    public void UnregisterClientHandler(string channelId)
    {
        if (string.IsNullOrEmpty(channelId)) return;
        lock (handlerSync) clientHandlers.Remove(channelId);
    }

    public void RegisterServerHandler(string channelId, Action<ushort, byte[]> handler)
    {
        if (!SilkExtensionTransportRules.IsValidChannel(channelId))
            throw new ArgumentException("Invalid extension channel id.", nameof(channelId));
        if (handler == null) throw new ArgumentNullException(nameof(handler));
        lock (handlerSync) serverHandlers[channelId] = handler;
    }

    public void UnregisterServerHandler(string channelId)
    {
        if (string.IsNullOrEmpty(channelId)) return;
        lock (handlerSync) serverHandlers.Remove(channelId);
    }

    internal void DispatchClient(string channelId, byte[] payload)
    {
        Action<byte[]>? handler;
        lock (handlerSync) clientHandlers.TryGetValue(channelId, out handler);
        handler?.Invoke(payload);
    }

    internal void DispatchServer(ushort senderId, string channelId, byte[] payload)
    {
        Action<ushort, byte[]>? handler;
        lock (handlerSync) serverHandlers.TryGetValue(channelId, out handler);
        handler?.Invoke(senderId, payload);
    }

    internal void RaiseServerClientConnected(ushort playerId) => ServerClientConnected?.Invoke(playerId);
    internal void RaiseServerClientDisconnected(ushort playerId) => ServerClientDisconnected?.Invoke(playerId);
    internal void RaiseServerStarted() => ServerStarted?.Invoke();
    internal void RaiseServerStopped() => ServerStopped?.Invoke();

    private static SilkExtPacketBase CreatePacket(string channelId, byte[] payload, bool reliable)
    {
        var copy = payload.Length == 0 ? Array.Empty<byte>() : (byte[])payload.Clone();
        SilkExtPacketBase packet = reliable ? new SilkExtReliablePacket() : new SilkExtUnreliablePacket();
        packet.Channel = channelId;
        packet.Payload = copy;
        return packet;
    }

    private sealed class SilkExtensionClientAddon : ClientAddon
    {
        private readonly SilkExtensionTransport owner;
        private readonly Action<string> log;
        private readonly PacketInbox<Action> pending = new(256);
        private IClientApi? api;
        private IClientAddonNetworkSender<SilkExtChannel>? sender;

        internal SilkExtensionClientAddon(SilkExtensionTransport owner, Action<string> log)
        {
            this.owner = owner;
            this.log = log;
        }

        protected override string Name => SilkExtPacketBase.AddonId;
        protected override string Version => SilkExtPacketBase.Protocol;
        public override bool NeedsNetwork => true;
        public override uint ApiVersion => 1;

        internal bool IsConnected => api?.NetClient.IsConnected == true;

        public override void Initialize(IClientApi clientApi)
        {
            api = clientApi;
            sender = clientApi.NetClient.GetNetworkSender<SilkExtChannel>(this);
            var receiver = clientApi.NetClient.GetNetworkReceiver<SilkExtChannel>(this, id => id switch
            {
                SilkExtChannel.Unreliable => new PacketDataCollection<SilkExtUnreliablePacket>(),
                _ => new PacketDataCollection<SilkExtReliablePacket>()
            });

            receiver.RegisterPacketHandler<SilkExtReliablePacket>(SilkExtChannel.Reliable, OnPacket);
            receiver.RegisterPacketHandler<SilkExtUnreliablePacket>(SilkExtChannel.Unreliable, OnPacket);
            clientApi.ClientManager.DisconnectEvent += () => pending.EnqueueLifecycle(() => pending.ClearPeerRates());
            log("[ext] client.ready");
        }

        private void OnPacket(SilkExtPacketBase? packet)
        {
            if (packet == null || !SilkExtensionTransportRules.IsValidChannel(packet.Channel)) return;
            string channel = packet.Channel;
            byte[] payload = packet.Payload ?? Array.Empty<byte>();
            pending.EnqueuePacket(() => owner.DispatchClient(channel, payload), 0);
        }

        internal bool Send(string channelId, byte[] payload, bool reliable)
        {
            if (sender == null || !IsConnected) return false;
            var channel = reliable ? SilkExtChannel.Reliable : SilkExtChannel.Unreliable;
            var packet = CreatePacket(channelId, payload, reliable);
            try
            {
                if (reliable) sender.SendCollectionData(channel, (SilkExtReliablePacket)packet);
                else sender.SendCollectionData(channel, (SilkExtUnreliablePacket)packet);
                return true;
            }
            catch (Exception ex)
            {
                log($"[ext] client.send failed channel={channelId}: {ex.Message}");
                return false;
            }
        }

        internal void Tick()
        {
            while (pending.TryDequeue(out var work))
            {
                try { work(); }
                catch (Exception ex) { log($"[ext] client.dispatch error: {ex}"); }
            }
        }
    }

    private sealed class SilkExtensionServerAddon : ServerAddon
    {
        private readonly SilkExtensionTransport owner;
        private readonly Action<string> log;
        private readonly PacketInbox<Action> pending = new(512);
        private IServerApi? api;
        private IServerAddonNetworkSender<SilkExtChannel>? sender;
        private bool started;

        internal SilkExtensionServerAddon(SilkExtensionTransport owner, Action<string> log)
        {
            this.owner = owner;
            this.log = log;
        }

        protected override string Name => SilkExtPacketBase.AddonId;
        protected override string Version => SilkExtPacketBase.Protocol;
        public override bool NeedsNetwork => true;
        public override uint ApiVersion => 1;

        internal bool IsRunning => api?.NetServer.IsStarted == true;

        public override void Initialize(IServerApi serverApi)
        {
            api = serverApi;
            sender = serverApi.NetServer.GetNetworkSender<SilkExtChannel>(this);
            var receiver = serverApi.NetServer.GetNetworkReceiver<SilkExtChannel>(this, id => id switch
            {
                SilkExtChannel.Unreliable => new PacketDataCollection<SilkExtUnreliablePacket>(),
                _ => new PacketDataCollection<SilkExtReliablePacket>()
            });

            receiver.RegisterPacketHandler<SilkExtReliablePacket>(SilkExtChannel.Reliable, OnPacket);
            receiver.RegisterPacketHandler<SilkExtUnreliablePacket>(SilkExtChannel.Unreliable, OnPacket);

            serverApi.ServerManager.PlayerConnectEvent += player =>
            {
                if (player == null) return;
                ushort id = player.Id;
                pending.EnqueueLifecycle(() => owner.RaiseServerClientConnected(id));
            };
            serverApi.ServerManager.PlayerDisconnectEvent += player =>
            {
                if (player == null) return;
                ushort id = player.Id;
                pending.ForgetPeer(id);
                pending.EnqueueLifecycle(() => owner.RaiseServerClientDisconnected(id));
            };
            serverApi.ServerManager.ServerShutdownEvent += () =>
            {
                pending.ClearPeerRates();
                pending.EnqueueLifecycle(() =>
                {
                    if (!started) return;
                    started = false;
                    owner.RaiseServerStopped();
                });
            };
            log("[ext] server.ready");
        }

        private void OnPacket(ushort senderId, SilkExtPacketBase? packet)
        {
            if (packet == null || !SilkExtensionTransportRules.IsValidChannel(packet.Channel)) return;
            string channel = packet.Channel;
            byte[] payload = packet.Payload ?? Array.Empty<byte>();
            pending.EnqueuePacket(() => owner.DispatchServer(senderId, channel, payload), senderId);
        }

        internal bool SendToClient(string channelId, ushort playerId, byte[] payload, bool reliable)
        {
            if (sender == null || !IsRunning) return false;
            var channel = reliable ? SilkExtChannel.Reliable : SilkExtChannel.Unreliable;
            var packet = CreatePacket(channelId, payload, reliable);
            try
            {
                if (reliable) sender.SendCollectionData(channel, (SilkExtReliablePacket)packet, playerId);
                else sender.SendCollectionData(channel, (SilkExtUnreliablePacket)packet, playerId);
                return true;
            }
            catch (Exception ex)
            {
                log($"[ext] server.send failed channel={channelId} target={playerId}: {ex.Message}");
                return false;
            }
        }

        internal void Broadcast(string channelId, byte[] payload, bool reliable, ushort? excludePlayerId)
        {
            if (api == null || !IsRunning) return;
            foreach (var player in api.ServerManager.Players)
            {
                if (player == null || (excludePlayerId.HasValue && player.Id == excludePlayerId.Value)) continue;
                SendToClient(channelId, player.Id, payload, reliable);
            }
        }

        internal void BroadcastSameScene(string channelId, ushort sourcePlayerId, byte[] payload, bool reliable, bool includeSender)
        {
            if (api == null || !IsRunning) return;
            var source = api.ServerManager.GetPlayer(sourcePlayerId);
            if (source == null || string.IsNullOrEmpty(source.CurrentScene)) return;
            string scene = source.CurrentScene;
            foreach (var player in api.ServerManager.Players)
            {
                if (player == null || (!includeSender && player.Id == sourcePlayerId)) continue;
                if (string.Equals(player.CurrentScene, scene, StringComparison.Ordinal))
                    SendToClient(channelId, player.Id, payload, reliable);
            }
        }

        internal void Tick()
        {
            bool running = IsRunning;
            if (running && !started)
            {
                started = true;
                owner.RaiseServerStarted();
            }
            else if (!running && started)
            {
                started = false;
                owner.RaiseServerStopped();
            }

            while (pending.TryDequeue(out var work))
            {
                try { work(); }
                catch (Exception ex) { log($"[ext] server.dispatch error: {ex}"); }
            }
        }
    }
}
#endif
