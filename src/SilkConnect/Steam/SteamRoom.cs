#if WITH_SSMP
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using SilkConnect.Room;
using SilkConnect.Steam.Bridge;
using SilkConnect.Ux;
using Steamworks;
using UnityEngine;

namespace SilkConnect.Steam;

internal sealed partial class SteamRoom : IDisposable
{
    private enum Phase { Idle, SelectHost, StartHost, CreateLobby, Hosting, JoinLobby, Password, OpenLink, ConnectGuest, Guest }
    private const string MarkerKey = "sc_marker", VersionKey = "sc_version", OwnerKey = "sc_owner",
        SessionKey = "sc_session", ReadyKey = "sc_ready", ScopeKey = "sc_scope", NameKey = "sc_name",
        HostNameKey = "sc_host", PasswordKey = "sc_lock", DisplayVersionKey = "sc_display", MembersKey = "sc_count";
    private readonly LanMultiplayerMenu lan;
    private readonly Func<bool> connected, hosting;
    private readonly Func<bool> chatOpen;
    private readonly Action<string> log;
    private readonly ConcurrentQueue<Action> callbacks = new();
    private readonly Dictionary<HSteamNetConnection, (CSteamID Peer, float Deadline)> incoming = new();
    private static SteamRoom? instance;
    private Harmony? hooks;
    private volatile bool gamePumpsSteam;
    private readonly bool isolated = TestRuntime.IsRoomTest || TestRuntime.IsDebugWarp;
    private bool disposed, launchRead, presenceOwned, online;
    private Phase phase;
    private float deadline, nextCheck;
    private int pendingOperation;
    private CSteamID lobby, invitation, owner;
    private Guid session;
    private string version = "";
    private bool publicLobby;
    private string roomName = "", hostPassword = "";
    private SteamSocketLink? guestLink;
    private int publishedMembers;

    internal string DisplayVersion { get; private set; } = "";
    internal SteamLobbyRow? PasswordRoom { get; private set; }
    internal bool NeedsPassword => phase == Phase.Password;
    internal bool PasswordFlow => PasswordRoom.HasValue && (phase is Phase.Password or Phase.OpenLink);
    internal bool ActiveRoom => phase is Phase.Hosting or Phase.Guest;
    internal bool IsHost => phase == Phase.Hosting;
    internal bool OpenMenuRequested { get; set; }
    private Socket? reservedSocket;
    private int hostPort;
    private HSteamListenSocket listener;
    private SteamBridgeHostCore? hostBridge;
    private SteamBridgeClientCore? guestBridge;
    private SteamBridgeWorker? worker;
    private Callback<GameLobbyJoinRequested_t>? lobbyInvite;
    private Callback<GameRichPresenceJoinRequested_t>? richInvite;
    private Callback<SteamNetConnectionStatusChangedCallback_t>? connectionChanged;
    private CallResult<LobbyCreated_t>? createResult;
    private CallResult<LobbyEnter_t>? joinResult;

    internal string Status { get; private set; } = "";
    internal bool HasInvitation => invitation != CSteamID.Nil;
    internal bool CanStart => online && phase == Phase.Idle && pendingOperation == 0 && lan.CanStartSteamFlow &&
        !connected() && !hosting() && GameManager.instance?.GameState == GameState.MAIN_MENU;
    internal bool InProgress => phase is Phase.JoinLobby or Phase.Password or Phase.OpenLink or Phase.ConnectGuest;
    internal bool Online => online;
    internal bool IsTitleIdle => UIManager.instance is { } ui && ui.menuState == MainMenuState.MAIN_MENU &&
        GameManager.instance?.GameState == GameState.MAIN_MENU;

    internal SteamRoom(LanMultiplayerMenu lan, Func<bool> connected, Func<bool> hosting,
        Func<bool> chatOpen, Action<string> log)
    {
        this.lan = lan;
        this.connected = connected;
        this.hosting = hosting;
        this.chatOpen = chatOpen;
        this.log = log;
    }

    internal void Install(Assembly ssmp)
    {
        instance = this;
        hooks = new Harmony("org.silkconnect.steam");
        try
        {
            var dtls = ssmp.GetType("SSMP.Networking.Server.DtlsServer", true);
            var legacy = ssmp.GetType("SSMP.Game.SteamManager", true);
            var ui = ssmp.GetType("SSMP.Ui.UiManager", true);
            Patch(AccessTools.Method(dtls, "Start", new[] { typeof(int), typeof(Socket) }), nameof(BeforeDtlsStart));
            Patch(AccessTools.Method(ui, "OpenSaveSlotSelection"), nameof(BeforeSaveSelection));
            Patch(AccessTools.Method(typeof(SteamOnlineSubsystem), "Update"), nameof(AfterSteamUpdate), postfix: true);
            Patch(AccessTools.Method(legacy, "OnCallbackTimerElapsed"), nameof(AllowLegacyTimer));
            Patch(AccessTools.Method(legacy, "OnGameLobbyJoinRequested"), nameof(BlockLegacyInvites));
            Patch(AccessTools.Method(legacy, "OnGameRichPresenceJoinRequested"), nameof(BlockLegacyInvites));
            BridgeLog.Write = log;
            log("[steam] installed (game-owned Steam API)");
        }
        catch (Exception ex)
        {
            hooks.UnpatchSelf();
            hooks = null;
            log($"[steam] install-failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void Patch(MethodInfo? original, string method, bool postfix = false)
    {
        if (original == null) throw new MissingMethodException(method);
        var patch = new HarmonyMethod(typeof(SteamRoom), method);
        if (postfix) hooks!.Patch(original, postfix: patch);
        else hooks!.Patch(original, prefix: patch);
    }

    private static void BeforeSaveSelection()
    {
        if (instance is { phase: Phase.ConnectGuest or Phase.Guest } room)
            room.lan.CloseForSteamSaveSelection();
    }

    private static void AfterSteamUpdate(SteamOnlineSubsystem __instance)
    {
        if (instance is { isolated: false } room) room.gamePumpsSteam = __instance.DidInitialize;
    }

    // Keep SSMP from consuming invitations, even before the game starts pumping callbacks.
    private static bool BlockLegacyInvites() => false;
    private static bool AllowLegacyTimer() => instance is not { gamePumpsSteam: true };

    private static void BeforeDtlsStart(int __0, ref Socket? __1)
    {
        if (__1 != null || instance is not { phase: Phase.SelectHost or Phase.StartHost, reservedSocket: { } bound } room ||
            __0 != room.hostPort) return;
        // SSMP takes ownership and closes the socket on stop. No wildcard bind/port race.
        __1 = bound;
        room.reservedSocket = null;
        room.phase = Phase.StartHost;
        room.deadline = Time.unscaledTime + 30f;
    }

    internal bool Host(bool isPublic, string name, string password)
    {
        if (!CanStart) return false;
        try
        {
            publicLobby = isPublic;
            roomName = SteamRoomRules.SingleLine(name, LocalUsername());
            hostPassword = SteamRoomRules.Password(password);
            reservedSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            reservedSocket.ExclusiveAddressUse = true;
            reservedSocket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            hostPort = ((IPEndPoint)reservedSocket.LocalEndPoint).Port;
            phase = Phase.SelectHost;
            Status = "select-save";
            lan.StartSteamHost(hostPort, LocalUsername());
            return true;
        }
        catch (Exception ex) { Fail("host-failed", ex); return false; }
    }

    internal void JoinInvitation()
    {
        if (HasInvitation && Join(invitation.m_SteamID)) invitation = CSteamID.Nil;
    }

    internal bool Join(ulong id)
    {
        if (!CanStart) return false;
        var target = new CSteamID(id);
        if (!target.IsValid() || !target.IsLobby()) return false;
        lobby = target;
        phase = Phase.JoinLobby;
        deadline = Time.unscaledTime + 20f;
        Status = "joining";
        try
        {
            var call = SteamMatchmaking.JoinLobby(lobby);
            if (call == SteamAPICall_t.Invalid) throw new InvalidOperationException("JoinLobby");
            pendingOperation = 1;
            joinResult!.Set(call);
        }
        catch (Exception ex) { pendingOperation = 0; Fail("join-failed", ex); return false; }
        return true;
    }

    internal void ConfirmPassword(string password)
    {
        if (!NeedsPassword) return;
        if (SteamRoomRules.Password(password).Length == 0) { Status = "password-empty"; return; }
        try { OpenGuestLink(password); }
        catch (Exception ex) { Fail("join-failed", ex); }
    }

    internal void LeaveRoom()
    {
        if (ActiveRoom) Reset("room-ended", stopSsmp: true);
    }

    internal void CancelGuestJoin()
    {
        if (InProgress) Reset("", stopSsmp: true);
    }

    private long lastGameTick = -1, lastGapReport = -1;

    internal void Tick()
    {
        if (disposed || isolated || hooks == null) return;
        try
        {
            if (phase is Phase.Hosting or Phase.Guest)
            {
                long tick = SteamBridgeClock.NowMs();
                if (lastGameTick >= 0 && tick - lastGameTick >= 100 && (lastGapReport < 0 || tick - lastGapReport >= 1000))
                {
                    lastGapReport = tick;
                    log($"[steam-net] role={phase} gameTickGapMs={tick - lastGameTick} scene={UnityEngine.SceneManagement.SceneManager.GetActiveScene().name}");
                }
                lastGameTick = tick;
            }
            var now = Time.unscaledTime;
            if (now >= nextCheck)
            {
                nextCheck = now + 1f;
                online = gamePumpsSteam && SteamUtils.GetAppID().m_AppId == SteamRoomRules.AppId && SteamUser.BLoggedOn();
                if (online) EnsureCallbacks();
                else if (phase != Phase.Idle && phase != Phase.SelectHost) Reset("steam-offline", stopSsmp: true);
                if (online && lobby != CSteamID.Nil && (phase is Phase.Password or Phase.OpenLink or Phase.ConnectGuest or Phase.Guest) &&
                    (SteamMatchmaking.GetLobbyOwner(lobby) != owner || Data(ReadyKey) != "1" || Data(SessionKey) != session.ToString("N")))
                    Reset("room-ended", stopSsmp: true);
                if (online && phase == Phase.Hosting)
                {
                    if (SteamMatchmaking.GetLobbyOwner(lobby) != SteamUser.GetSteamID()) Reset("room-ended", stopSsmp: true);
                    else PublishMemberCount();
                }
            }
            for (int i = 0; i < 64 && callbacks.TryDequeue(out var callback); i++) callback();
            TickBrowser(now);
            if (!online) return;
            if (!chatOpen() && ((GameManager.instance?.GameState is GameState.PLAYING or GameState.PAUSED) || IsTitleIdle) &&
                Input.GetKeyDown(KeyCode.F10)) OpenMenuRequested = true;
            switch (phase)
            {
                case Phase.SelectHost:
                    if (!lan.SteamSaveSelectionActive) Reset("", stopSsmp: false);
                    break;
                case Phase.StartHost:
                    if (lan.SteamClientFailed) Reset("host-failed", stopSsmp: true);
                    else if (hosting() && connected()) CreateLobby(now);
                    else if (now >= deadline) Reset("host-failed", stopSsmp: true);
                    break;
                case Phase.CreateLobby:
                    if (!hosting() || !connected() || now >= deadline) Reset("host-failed", stopSsmp: true);
                    break;
                case Phase.Hosting:
                    if (!hosting() || !connected() || worker?.IsRunning != true) Reset("room-ended", stopSsmp: true);
                    else
                    {
                        AcceptIncoming(now);

                    }
                    break;
                case Phase.JoinLobby:
                    if (now >= deadline) Reset("join-failed", stopSsmp: false);
                    break;
                case Phase.Password:
                    if (now >= deadline) Reset("join-failed", stopSsmp: false);
                    break;
                case Phase.OpenLink:
                case Phase.ConnectGuest:
                case Phase.Guest:
                    TickGuest(now);
                    break;
            }
        }
        catch (Exception ex) { Fail("steam-error", ex); }
    }

    private void EnsureCallbacks()
    {
        if (lobbyInvite == null)
        {
            lobbyInvite = Callback<GameLobbyJoinRequested_t>.Create(evt => callbacks.Enqueue(() => QueueInvite(evt.m_steamIDLobby)));
            richInvite = Callback<GameRichPresenceJoinRequested_t>.Create(evt => callbacks.Enqueue(() =>
            {
                if (SteamRoomRules.TryInvite(evt.m_rgchConnect, out ulong id)) QueueInvite(new CSteamID(id));
            }));
            connectionChanged = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(evt =>
            {
                if (evt.m_info.m_hListenSocket != HSteamListenSocket.Invalid)
                    callbacks.Enqueue(() => OnIncoming(evt));
            });
            InstallBrowserCallbacks();
            createResult = CallResult<LobbyCreated_t>.Create((evt, error) => callbacks.Enqueue(() => OnCreated(evt, error)));
            joinResult = CallResult<LobbyEnter_t>.Create((evt, error) => callbacks.Enqueue(() => OnJoined(evt, error)));
        }
        if (launchRead) return;
        launchRead = true;
        if (SteamRoomRules.TryInvite(Environment.GetCommandLineArgs(), out ulong lobbyId) ||
            (SteamApps.GetLaunchCommandLine(out var command, 1024) > 0 && SteamRoomRules.TryInvite(command, out lobbyId)))
            QueueInvite(new CSteamID(lobbyId));
        version = $"{SteamApps.GetAppBuildId()}|{typeof(GameManager).Module.ModuleVersionId:N}|{typeof(SteamRoom).Assembly.GetName().Version}|{RoomPacket.Protocol}";
        DisplayVersion = $"{typeof(SteamRoom).Assembly.GetName().Version?.ToString(3)} / {SteamApps.GetAppBuildId()}";
        log($"[steam] ready compatibility={version}");
    }

    private void QueueInvite(CSteamID id)
    {
        if (!id.IsValid() || !id.IsLobby() || id == lobby) return;
        invitation = id;
        log("[steam] invite-queued");
    }

    private void CreateLobby(float now)
    {
        var call = SteamMatchmaking.CreateLobby(publicLobby ? ELobbyType.k_ELobbyTypePublic : ELobbyType.k_ELobbyTypeFriendsOnly,
            SteamRoomRules.MemberLimit);
        if (call == SteamAPICall_t.Invalid) throw new InvalidOperationException("CreateLobby");
        phase = Phase.CreateLobby;
        pendingOperation = 1;
        deadline = now + 20f;
        createResult!.Set(call);
    }

    private void OnCreated(LobbyCreated_t evt, bool error)
    {
        pendingOperation = 0;
        if (error || evt.m_eResult != EResult.k_EResultOK)
        {
            if (phase == Phase.CreateLobby) Reset("host-failed", stopSsmp: true);
            return;
        }
        var created = new CSteamID(evt.m_ulSteamIDLobby);
        if (!online || phase != Phase.CreateLobby || !hosting() || !connected())
        {
            SteamMatchmaking.LeaveLobby(created);
            if (phase == Phase.CreateLobby) Reset("host-failed", stopSsmp: true);
            return;
        }
        lobby = created;
        if (!SteamMatchmaking.SetLobbyJoinable(lobby, false)) throw new InvalidOperationException("SetLobbyJoinable");
        session = Guid.NewGuid();
        SteamNetworkingUtils.InitRelayNetworkAccess();
        listener = SteamNetworkingSockets.CreateListenSocketP2P(SteamRoomRules.VirtualPort, 0, null);
        if (listener == HSteamListenSocket.Invalid) throw new InvalidOperationException("CreateListenSocketP2P");
        hostBridge = new SteamBridgeHostCore(new IPEndPoint(IPAddress.Loopback, hostPort), SteamRoomRules.BridgeToken(session, hostPassword),
            new SteamBridgeLimits { MaxConnections = SteamRoomRules.MemberLimit - 1 });
        worker = new SteamBridgeWorker("SilkConnect Steam host", hostBridge);
        worker.Start();
        if (!SteamMatchmaking.SetLobbyData(lobby, MarkerKey, SteamRoomRules.Marker) ||
            !SteamMatchmaking.SetLobbyData(lobby, VersionKey, version) ||
            !SteamMatchmaking.SetLobbyData(lobby, OwnerKey, SteamUser.GetSteamID().m_SteamID.ToString(CultureInfo.InvariantCulture)) ||
            !SteamMatchmaking.SetLobbyData(lobby, SessionKey, session.ToString("N")) ||
            !SteamMatchmaking.SetLobbyData(lobby, ScopeKey, publicLobby ? "public" : "friends") ||
            !SteamMatchmaking.SetLobbyData(lobby, NameKey, roomName) ||
            !SteamMatchmaking.SetLobbyData(lobby, HostNameKey, SteamRoomRules.SingleLine(SteamFriends.GetPersonaName(), LocalUsername())) ||
            !SteamMatchmaking.SetLobbyData(lobby, PasswordKey, hostPassword.Length > 0 ? "1" : "0") ||
            !SteamMatchmaking.SetLobbyData(lobby, DisplayVersionKey, DisplayVersion) ||
            !SteamMatchmaking.SetLobbyData(lobby, ReadyKey, "1") ||
            !SteamMatchmaking.SetLobbyJoinable(lobby, true)) throw new InvalidOperationException("SetLobbyData");
        hostPassword = "";
        presenceOwned = SteamFriends.SetRichPresence("connect", SteamRoomRules.ConnectCommand(lobby.m_SteamID));
        phase = Phase.Hosting;
        publishedMembers = 0;
        PublishMemberCount();
        Status = "hosting";
        log("[steam] host-ready (F10 opens the Steam lobby)");
    }

    private void PublishMemberCount()
    {
        int members = Math.Clamp(SteamMatchmaking.GetNumLobbyMembers(lobby), 1, SteamRoomRules.MemberLimit);
        if (members != publishedMembers && SteamMatchmaking.SetLobbyData(lobby, MembersKey, members.ToString(CultureInfo.InvariantCulture)))
            publishedMembers = members;
    }

    internal void InviteFriends()
    {
        if (!IsHost || !online) return;
        if (SteamUtils.IsOverlayEnabled()) SteamFriends.ActivateGameOverlayInviteDialog(lobby);
        else log("[steam] Steam Overlay unavailable; invite via the Steam friends list");
    }

    private void OnJoined(LobbyEnter_t evt, bool error)
    {
        pendingOperation = 0;
        var joined = new CSteamID(evt.m_ulSteamIDLobby);
        bool success = !error && evt.m_EChatRoomEnterResponse == (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess;
        if (phase != Phase.JoinLobby || !online || joined != lobby)
        {
            if (success) SteamMatchmaking.LeaveLobby(joined);
            if (phase == Phase.JoinLobby) Reset("join-failed", stopSsmp: false);
            return;
        }
        if (!success) { Reset("join-failed", stopSsmp: false); return; }
        phase = Phase.OpenLink; // From here on we own a joined lobby, even if validation fails.
        owner = SteamMatchmaking.GetLobbyOwner(lobby);
        if (!owner.IsValid() || owner == SteamUser.GetSteamID() ||
            !SteamRoomRules.TrySession(Data(MarkerKey), Data(VersionKey), version, Data(OwnerKey), owner.m_SteamID,
                Data(ReadyKey), Data(SessionKey), out session))
        {
            Reset("incompatible", stopSsmp: false);
            return;
        }
        if (Data(PasswordKey) == "1")
        {
            PasswordRoom = ReadRow(lobby);
            if (!PasswordRoom.HasValue) { Reset("incompatible", stopSsmp: false); return; }
            phase = Phase.Password;
            Status = "password";
            deadline = Time.unscaledTime + 90f;
        }
        else OpenGuestLink("");
    }

    private void OpenGuestLink(string password)
    {
        SteamNetworkingUtils.InitRelayNetworkAccess();
        var identity = default(SteamNetworkingIdentity);
        identity.SetSteamID(owner);
        var handle = SteamNetworkingSockets.ConnectP2P(ref identity, SteamRoomRules.VirtualPort, 0, null);
        if (handle == HSteamNetConnection.Invalid) throw new InvalidOperationException("ConnectP2P");
        var link = new SteamSocketLink(handle);
        guestLink = link;
        try { guestBridge = new SteamBridgeClientCore(link, SteamRoomRules.BridgeToken(session, password)); }
        catch { link.Close(1000, "local bridge failed"); throw; }
        worker = new SteamBridgeWorker("SilkConnect Steam guest", guestBridge);
        worker.Start();
        phase = Phase.OpenLink;
        Status = "opening-link";
    }

    private void TickGuest(float now)
    {
        if (worker?.IsRunning != true || guestBridge == null || guestBridge.State is SteamBridgeClientState.Closed or SteamBridgeClientState.Failed)
        {
            if (phase == Phase.OpenLink && PasswordRoom.HasValue && (guestBridge?.HostResult == SteamBridgeResult.WrongPassword ||
                guestLink?.EndReason == SteamBridgeProtocol.CloseReasonBase + (int)SteamBridgeResult.WrongPassword))
            {
                CloseGuestWorker();
                phase = Phase.Password;
                deadline = now + 90f;
                Status = "password-wrong";
                return;
            }
            log($"[steam] link-ended: {guestBridge?.FailureMessage}");
            Reset(phase == Phase.Guest ? "room-ended" : "join-failed", stopSsmp: true);
            return;
        }
        if (phase == Phase.OpenLink && guestBridge.State == SteamBridgeClientState.Ready)
        {
            if (!lan.CanStartSteamFlow || connected() || hosting() || GameManager.instance?.GameState != GameState.MAIN_MENU)
            {
                Reset("join-failed", stopSsmp: false);
                return;
            }
            phase = Phase.ConnectGuest;
            deadline = now + 35f;
            Status = "connecting-ssmp";
            lan.ConnectSteamGuest(guestBridge.LocalPort, LocalUsername());
        }
        else if (phase == Phase.ConnectGuest)
        {
            if (connected()) { phase = Phase.Guest; Status = ""; log("[steam] guest-connected via SSMP"); }
            else if (now >= deadline || lan.SteamClientFailed) Reset("join-failed", stopSsmp: true);
        }
        else if (phase == Phase.Guest && !connected()) Reset("room-ended", stopSsmp: false);
    }

    private void OnIncoming(SteamNetConnectionStatusChangedCallback_t evt)
    {
        if (evt.m_info.m_hListenSocket != listener || listener == HSteamListenSocket.Invalid) return;
        if (evt.m_info.m_eState != ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting) return;
        var peer = evt.m_info.m_identityRemote.GetSteamID();
        if (phase != Phase.Hosting || !peer.IsValid() || incoming.Count >= SteamRoomRules.MemberLimit)
        {
            SteamNetworkingSockets.CloseConnection(evt.m_hConn, 1000, "room not accepting", false);
            return;
        }
        incoming[evt.m_hConn] = (peer, Time.unscaledTime + 2f);
    }

    private void AcceptIncoming(float now)
    {
        if (incoming.Count == 0) return;
        var members = new HashSet<CSteamID>();
        int count = SteamMatchmaking.GetNumLobbyMembers(lobby);
        for (int i = 0; i < count; i++) members.Add(SteamMatchmaking.GetLobbyMemberByIndex(lobby, i));
        foreach (var pair in new List<KeyValuePair<HSteamNetConnection, (CSteamID Peer, float Deadline)>>(incoming))
        {
            bool member = members.Contains(pair.Value.Peer);
            if (!member && now < pair.Value.Deadline) continue;
            incoming.Remove(pair.Key);
            var link = new SteamSocketLink(pair.Key);
            if (!member || SteamNetworkingSockets.AcceptConnection(pair.Key) != EResult.k_EResultOK || hostBridge?.TryAdd(link) != true)
                link.Close(1000, "room not accepting");
        }
    }

    private void CloseGuestWorker()
    {
        if (worker != null && !worker.Stop(250)) log("[steam] waiting for bridge worker cleanup in background");
        worker = null;
        guestBridge = null;
        guestLink = null;
    }

    private string Data(string key) => SteamMatchmaking.GetLobbyData(lobby, key);
    private static string LocalUsername() => SteamRoomRules.Username(SteamFriends.GetPersonaName(), SteamUser.GetSteamID().m_SteamID);

    private void Fail(string status, Exception error)
    {
        log($"[steam] {status}: {error.GetType().Name}: {error.Message}");
        Reset(status, stopSsmp: true);
    }

    private void Reset(string status, bool stopSsmp)
    {
        var previous = phase;
        phase = Phase.Idle;
        lastGameTick = lastGapReport = -1;
        Status = status;
        if (previous == Phase.Idle) return;
        if (status.Length > 0) log($"[steam] closed phase={previous} status={status}");
        if (stopSsmp && (previous is Phase.StartHost or Phase.CreateLobby or Phase.Hosting or Phase.ConnectGuest or Phase.Guest))
            Cleanup(lan.StopSteamSession);
        reservedSocket?.Dispose();
        reservedSocket = null;
        hostPort = 0;
        if (presenceOwned) Cleanup(() => SteamFriends.SetRichPresence("connect", ""));
        presenceOwned = false;
        if (lobby != CSteamID.Nil && previous != Phase.JoinLobby)
        {
            if (previous is Phase.CreateLobby or Phase.Hosting)
                Cleanup(() => SteamMatchmaking.SetLobbyJoinable(lobby, false));
            Cleanup(() => SteamMatchmaking.LeaveLobby(lobby));
        }
        lobby = CSteamID.Nil;
        owner = CSteamID.Nil;
        session = Guid.Empty;
        hostPassword = "";
        PasswordRoom = null;
        CloseGuestWorker();
        hostBridge = null;
        foreach (var handle in incoming.Keys)
            Cleanup(() => SteamNetworkingSockets.CloseConnection(handle, 1000, "room closed", false));
        incoming.Clear();
        if (listener != HSteamListenSocket.Invalid) Cleanup(() => SteamNetworkingSockets.CloseListenSocket(listener));
        listener = HSteamListenSocket.Invalid;
    }

    private void Cleanup(Action action)
    {
        try { action(); }
        catch (Exception ex) { log($"[steam] cleanup: {ex.GetType().Name}: {ex.Message}"); }
    }

    public void Dispose()
    {
        disposed = true;
        Reset("", stopSsmp: false);
        Cleanup(() => lobbyInvite?.Dispose());
        Cleanup(() => richInvite?.Dispose());
        Cleanup(() => connectionChanged?.Dispose());
        Cleanup(() => createResult?.Dispose());
        Cleanup(() => joinResult?.Dispose());
        DisposeBrowser();
        hooks?.UnpatchSelf();
        if (ReferenceEquals(instance, this)) instance = null;
        BridgeLog.Write = null;
    }
}
#endif
