#if WITH_SSMP
// Thin, stable public extension contract for optional SilkConnect add-on plugins.
// Never exposes internal mutable RoomClient, CombatRuntime, or PlayMakerFSM internals directly.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SilkConnect.Api;

public static class SilkConnectApi
{
    public static int ApiVersion => 1;

    public static ISilkRoomContext? Room { get; internal set; }
    public static ISilkCombatAuthority? Combat { get; internal set; }
    public static ISilkRescueBridge? Rescue { get; internal set; }
    public static ISilkPlayerEvents? Players { get; internal set; }
    public static ISilkSettingsHost? Settings { get; internal set; }
    public static ISilkExtensionTransport? Transport { get; internal set; }

    public static bool IsReady => Room != null && Combat != null && Transport != null;

    public static event Action? Ready;

    internal static void NotifyReady()
    {
        if (!IsReady) return;
        Ready?.Invoke();
    }
}

public interface ISilkRoomContext
{
    bool IsConnected { get; }
    bool IsHost { get; }
    string SessionId { get; }
    ushort LocalPlayerId { get; }
    bool TryGetLocalPlayerId(out ushort playerId);
    string LocalPlayerName { get; }
    string CurrentScene { get; }
    int CurrentVisit { get; }
    bool HasLocalGameplay { get; }

    void GetSameScenePeers(List<SilkPeerSnapshot> destination);
    GameObject? GetRemotePlayerAvatar(ushort playerId);

    event Action<bool>? ConnectionChanged;
}

public interface ISilkCombatAuthority
{
    bool IsLocalAuthority(HealthManager? target);
    bool IsManagedReplica(HealthManager? target);
    HealthManager? ResolvePrimaryEnemy(Collider2D? collider);
    bool IsBossOrLockedEncounterActive();
    bool IsBossEnemy(HealthManager? target);

    /// <summary>
    /// Applies expansion-pack bonus co-op damage through SilkConnect's authoritative hit settlement path.
    /// Automatically validates local authority, strips rapid-decay flags so native multi-hit counters are never
    /// polluted, and attributes damage ranking credit to contributorPlayerId.
    /// </summary>
    bool TryApplyCoopDamage(HealthManager target, HitInstance hit, ushort? contributorPlayerId, out int appliedDamage);

    event Action<SilkMeleeClashEvent>? LocalMeleeClash;
    event Action<SilkMeleeClashEvent>? RemoteMeleeClash;
}

public interface ISilkRescueBridge
{
    bool IsEnabled { get; }
    bool IsLocalDown { get; }
    bool IsLocalSpectating { get; }
    bool IsPeerDown(ushort playerId);
    bool TryGetCocoonPosition(ushort playerId, out Vector3 position);
    bool TryProposeLocalCocoonMove(Vector2 targetPosition);

    event Action<SilkRescueRevivedEvent>? Revived;
    event Action<ushort, uint>? CocoonStruck;
}

public interface ISilkPlayerEvents
{
    bool TryGetPeerVitals(ushort playerId, out SilkPeerVitals vitals);
    bool IsLocalGameplayActionable();

    event Action<ushort, GameObject>? RemoteAvatarReady;
    event Action<ushort, GameObject>? RemoteAvatarReleased;
}

public interface ISilkSettingsHost
{
    bool IsConnectedOrHosting { get; }
    string ActiveLanguage { get; }

    bool RegisterExtensionPage(SilkExtensionPageDescriptor page);
    bool UnregisterExtensionPage(string pageId);
    void NotifyExtensionSettingsChanged();
}

/// <summary>
/// Built-in opaque optional-extension transport ("SilkConnectExt") shipped inside SilkConnect.dll.
/// Optional expansion plugins use this transport instead of registering extra NeedsNetwork=true SSMP addons,
/// ensuring 100% unilateral-install compatibility without SSMP InvalidAddons login rejections.
/// All handler callbacks are marshaled onto the Unity main thread.
/// </summary>
public interface ISilkExtensionTransport
{
    bool IsClientConnected { get; }
    bool IsServerRunning { get; }

    bool SendToServer(string channelId, byte[] payload, bool reliable = true);
    bool SendToClient(string channelId, ushort playerId, byte[] payload, bool reliable = true);
    void BroadcastToClients(string channelId, byte[] payload, bool reliable = true, ushort? excludePlayerId = null);
    void BroadcastToSameScene(string channelId, ushort sourcePlayerId, byte[] payload, bool reliable = true, bool includeSender = false);

    void RegisterClientHandler(string channelId, Action<byte[]> handler);
    void UnregisterClientHandler(string channelId);
    void RegisterServerHandler(string channelId, Action<ushort, byte[]> handler);
    void UnregisterServerHandler(string channelId);

    event Action<ushort>? ServerClientConnected;
    event Action<ushort>? ServerClientDisconnected;
    event Action? ServerStarted;
    event Action? ServerStopped;
}
#endif
