#if WITH_SSMP
using System;
using System.Runtime.InteropServices;
using System.Threading;
using SilkConnect.Steam.Bridge;
using Steamworks;

namespace SilkConnect.Steam;

internal sealed class SteamSocketLink : ISteamBridgeLink, ISteamLinkStats
{
    private readonly HSteamNetConnection handle;
    private readonly IntPtr[] receive = new IntPtr[1];
    private int closed;
    public string Description => "Steam peer";
    public string? CloseDescription { get; private set; }

    internal SteamSocketLink(HSteamNetConnection handle) => this.handle = handle;

    internal int EndReason { get; private set; }

    public SteamBridgeLinkState State
    {
        get
        {
            if (Volatile.Read(ref closed) != 0 || !SteamNetworkingSockets.GetConnectionInfo(handle, out var info))
                return SteamBridgeLinkState.Closed;
            EndReason = info.m_eEndReason;
            return info.m_eState switch
            {
                ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected => SteamBridgeLinkState.Connected,
                ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting or
                    ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_FindingRoute => SteamBridgeLinkState.Connecting,
                _ => SteamBridgeLinkState.Closed
            };
        }
    }

    public bool Sample(BridgeMetrics metrics)
    {
        SteamNetConnectionRealTimeStatus_t status = default;
        SteamNetConnectionRealTimeLaneStatus_t lane = default;
        if (SteamNetworkingSockets.GetConnectionRealTimeStatus(handle, ref status, 0, ref lane) != EResult.k_EResultOK)
            return false;
        metrics.Observe(status.m_nPing, status.m_flConnectionQualityLocal, status.m_flConnectionQualityRemote,
            status.m_usecQueueTime.m_SteamNetworkingMicroseconds, (long)status.m_cbPendingReliable + status.m_cbPendingUnreliable);
        return true;
    }

    public bool Send(byte[] buffer, int length, bool reliable)
    {
        if (Volatile.Read(ref closed) != 0 || length <= 0 || length > buffer.Length || length > SteamBridgeProtocol.MaxDatagramSize) return false;
        var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            int flags = Steamworks.Constants.k_nSteamNetworkingSend_NoNagle | (reliable ? Steamworks.Constants.k_nSteamNetworkingSend_Reliable : 0);
            return SteamNetworkingSockets.SendMessageToConnection(handle, pin.AddrOfPinnedObject(), (uint)length, flags, out _) == EResult.k_EResultOK;
        }
        finally { pin.Free(); }
    }

    public bool TryReceive(out byte[] data)
    {
        data = Array.Empty<byte>();
        if (Volatile.Read(ref closed) != 0 || SteamNetworkingSockets.ReceiveMessagesOnConnection(handle, receive, 1) <= 0) return false;
        IntPtr pointer = receive[0];
        try
        {
            var message = SteamNetworkingMessage_t.FromIntPtr(pointer);
            if (message.m_conn == handle && message.m_pData != IntPtr.Zero && message.m_cbSize > 0 && message.m_cbSize <= SteamBridgeProtocol.MaxDatagramSize)
            {
                data = new byte[message.m_cbSize];
                Marshal.Copy(message.m_pData, data, 0, data.Length);
            }
            return true;
        }
        finally { SteamNetworkingMessage_t.Release(pointer); }
    }

    public void Close(int reason, string debug)
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        CloseDescription = debug;
        SteamNetworkingSockets.CloseConnection(handle, reason, debug, reason == SteamBridgeProtocol.CloseReasonBase + (int)SteamBridgeResult.WrongPassword);
    }
}
#endif
