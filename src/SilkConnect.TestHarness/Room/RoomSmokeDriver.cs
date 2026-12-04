#if WITH_SSMP
using System;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using SSMP.Networking.Transport.Common;

namespace SilkConnect.Room;

// The production add-ons only use SSMP's public API. These entry points automate
// the same SSMP session in a disposable profile without driving the menu UI.
internal static class RoomSmokeDriver
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static bool republishOnConnect;

    internal static void ObserveChat(Action<string> log)
    {
        var assembly = Chainloader.PluginInfos["ssmp"].Instance.GetType().Assembly;
        var method = assembly.GetType("SSMP.Ui.Chat.ChatBox", true)!.GetMethod("AddMessage", Instance)!;
        chatLog = log;
        new Harmony("org.silkconnect.smoke-chat").Patch(method,
            postfix: new HarmonyMethod(typeof(RoomSmokeDriver), nameof(ChatReceived)));
    }

    private static Action<string>? chatLog;

    public static void ChatReceived(string messageText)
    {
        if (messageText.Contains("room-smoke-", StringComparison.Ordinal) ||
            messageText.StartsWith("SilkConnect:", StringComparison.Ordinal))
            chatLog?.Invoke("[room] chat.received " + messageText);
    }

    private static bool TryParsePortAndName(string argument, string defaultName, out int port, out string username)
    {
        port = 0;
        username = defaultName;
        if (string.IsNullOrWhiteSpace(argument)) return false;
        int sep = argument.IndexOf(':');
        string portPart = sep >= 0 ? argument.Substring(0, sep) : argument;
        if (!int.TryParse(portPart, out port) || port is < 1024 or > 65535) return false;
        if (sep >= 0)
        {
            string custom = argument.Substring(sep + 1).Trim();
            if (custom.Length is < 1 or > 24) return false;
            username = custom;
        }
        return true;
    }

    internal static bool Handle(string command, string argument, bool ready)
    {
        var client = RoomPlugin.Client;
        if (client?.Api == null || RoomPlugin.Server?.Api is not { } server) return false;
        var manager = client.Api.ClientManager;
        if (command == "@room-stop")
        {
            if (server.NetServer.IsStarted) Call(server.ServerManager, "Stop");
            return !server.NetServer.IsStarted;
        }
        if (command == "@room-leave")
        {
            manager.Disconnect();
            return true;
        }
        if (!ready) return false;
        switch (command)
        {
            case "@room-song04-bell":
                return client.ProbeSong04Bell();
            case "@room-song04-stale-traffic":
                return client.ProbeSong04StaleTraffic();
            case "@room-projectile-spit":
                return client.ProbeCollectorSpit(argument == "open-air");
            case "@room-projectile-hold":
                return client.ProbeProjectileHold();
            case "@room-projectile-contact":
                return client.ProbeProjectileContact(argument == "trajectory");
            case "@room-projectile-traffic":
                return client.ProbeProjectileTraffic(argument);
            case "@room-progress-interrupt-after-write":
                return client.ProbeInterruptNextKeyCommit();
            case "@room-combat-retire":
                return client.ProbeRetireGloomfly();
            case "@room-combat-retired-traffic":
                return client.ProbeSendRetiredTraffic();
            case "@room-host":
                if (!int.TryParse(argument, out var hostPort) || hostPort is < 1024 or > 65535) return false;
                Host(hostPort);
                return true;
            case "@room-join":
                if (!TryParsePortAndName(argument, "Silk" + (RoomPlugin.Server.Api.NetServer.IsStarted ? "Host" : "Guest"), out var port, out var joinName) ||
                    client.Api.NetClient.IsConnected) return false;
                if (!republishOnConnect)
                {
                    // QA connects after loading to make slot selection deterministic.
                    manager.ConnectEvent += () => Call(manager, "OnEnterScene");
                    republishOnConnect = true;
                }
                manager.GetType().GetField("_autoConnect", Instance)!.SetValue(manager, true);
                Call(manager, "Connect", "127.0.0.1", port, joinName, TransportType.Udp, null);
                return true;
            case "@room-chat":
                if (!client.Api.NetClient.IsConnected || argument.Length is < 1 or > 100) return false;
                Call(manager, "OnChatInput", argument);
                return true;
            default:
                return false;
        }
    }

    internal static JObject? JoinProbe(string action, string argument, int slot)
    {
        var client = RoomPlugin.Client;
        if (client?.Api == null || client.JoinConfirmation == null ||
            GameManager.instance?.GameState != GlobalEnums.GameState.MAIN_MENU) return null;
        if (action == "join-menu")
        {
            if (!TryParsePortAndName(argument, "SilkGuest", out int port, out var joinName) || client.IsConnected) return null;
            var manager = client.Api.ClientManager;
            manager.GetType().GetField("_autoConnect", Instance)!.SetValue(manager, false);
            Call(manager, "Connect", "127.0.0.1", port, joinName, TransportType.Udp, null);
            action = "join-probe";
        }
        else if (action == "join-disconnect")
        {
            client.Api.ClientManager.Disconnect();
            action = "join-probe";
        }
        return client.JoinConfirmation.Probe(action, slot);
    }

    internal static JObject? HudProbe(string action, bool ready)
    {
        var client = RoomPlugin.Client;
        var chat = client?.Api?.UiManager.ChatBox;
        var manager = GameManager.instance;
        if (client == null || chat == null || manager == null || RoomPlugin.Hud is not { } hud) return null;
        var selected = EventSystem.current?.currentSelectedGameObject;
        var field = selected != null ? selected.GetComponent<InputField>() : null;
        switch (action)
        {
            case "hud":
                break;
            case "hud-ranking-key":
                hud.HandleRankingKey(client, new Event { type = EventType.KeyDown, keyCode = KeyCode.F1 });
                break;
            case "hud-status-on":
                hud.SetStatusOverride(true);
                break;
            case "hud-status-off":
                hud.SetStatusOverride(false);
                break;
            case "hud-ranking-on":
                RoomPlugin.Server?.SetTestRankingOverride(true);
                break;
            case "hud-ranking-off":
                RoomPlugin.Server?.SetTestRankingOverride(false);
                break;
            case "hud-map-open":
                if (manager.gameMap != null) manager.gameMap.WorldMap();
                break;
            case "hud-map-close":
                if (manager.gameMap != null) manager.gameMap.CloseQuickMap();
                break;
            case "hud-open-chat" when ready && !chat.IsOpen && Equals(Call(chat, "CanOpenChat"), true):
                Call(chat, "ShowChatInput");
                break;
            case "hud-ime-start" when ready && ChatComposition.Patched:
                if (chat.IsOpen && field?.isFocused == true) field.text = "room-smoke-ime-接收";
                ChatComposition.QueueProbeComposition("にほん");
                break;
            case "hud-ime-end" when ChatComposition.Patched:
                ChatComposition.QueueProbeComposition("");
                break;
            case "hud-ime-commit" when chat.IsOpen && field?.isFocused == true && ChatComposition.Patched:
                ChatComposition.QueueProbeComposition("", enterAtCommit: true);
                break;
            case "hud-ime-enter" when chat.IsOpen && field?.isFocused == true && ChatComposition.Patched:
                ChatComposition.QueueProbeEnter();
                break;
            case "hud-close-chat" when chat.IsOpen:
                Call(chat, "HideChatInput");
                break;
            case "hud-native-pause" when !chat.IsOpen && !manager.IsInSceneTransition && manager.ui != null:
                manager.StartCoroutine((System.Collections.IEnumerator)Call(manager, "PauseGameToggleByMenu")!);
                break;
            case "hud-toggle-pause" when !chat.IsOpen && !manager.IsInSceneTransition && manager.ui != null:
                if (manager.isPaused)
                {
                    manager.isPaused = false;
                    Call(manager, "SetState", GlobalEnums.GameState.PLAYING);
                    Call(manager, "UpdateUIStateFromGameState");
                    Call(manager.ui, "UIClosePauseMenu");
                }
                else
                {
                    manager.isPaused = true;
                    Call(manager, "SetState", GlobalEnums.GameState.PAUSED);
                    Call(manager, "UpdateUIStateFromGameState");
                    Call(manager.ui, "UIGoToPauseMenu");
                }
                break;
            default:
                return null;
        }
        selected = EventSystem.current?.currentSelectedGameObject;
        field = selected != null ? selected.GetComponent<InputField>() : null;
        return new JObject
        {
            ["suppressed"] = RoomHud.SuppressionReason(client, ChatComposition.Active),
            ["compositionEvents"] = ChatComposition.EventCount,
            ["compositionLength"] = ChatComposition.EventLength,
            ["chatSubmitDecision"] = ChatComposition.ProbeDecision,
            ["chatDraft"] = field?.text,
            ["chatOpen"] = chat.IsOpen,
            ["inputFocused"] = field?.isFocused == true,
            ["paused"] = manager.isPaused,
            ["uiState"] = manager.ui?.uiState.ToString(),
            ["audioMuted"] = AudioListener.volume == 0,
            ["statusEnabled"] = hud.StatusEnabled,
            ["rankingVisible"] = hud.RankingVisible(client),
            ["rankingEnabled"] = RoomPlugin.Server?.RankingEnabled == true,
            ["rankingTitle"] = client.CurrentRanking?.Title,
            ["rankingFinished"] = client.CurrentRanking?.Finished == true,
            ["rankingCompleted"] = client.CurrentRanking?.Completed == true,
            ["rankingRows"] = new JArray((client.CurrentRanking?.Rows ?? Array.Empty<Combat.DamageRow>()).Select(r => new JObject
            {
                ["connection"] = r.Connection,
                ["name"] = r.Name,
                ["damage"] = r.Damage
            })),
            ["localRttMs"] = client.LocalRttMs,
            ["usingNativeMasks"] = hud.UsingNativeMasks,
            ["renderedStatusCount"] = hud.RenderedStatusCount,
            ["renderedRankingCount"] = hud.RenderedRankingCount,
            ["mapOpen"] = client.MapService?.IsMapOpen == true,
            ["localHasMap"] = client.MapService?.LastLocalHasMap == true,
            ["localMapX"] = client.MapService?.LastLocalMapPos.x,
            ["localMapY"] = client.MapService?.LastLocalMapPos.y,
            ["activeMapMarkers"] = client.MapService?.ActiveMarkerCount ?? 0,
            ["mapEntries"] = new JArray(client.TeammateMapEntries().Select(e => new JObject
            {
                ["player"] = e.Player,
                ["name"] = e.Name,
                ["scene"] = e.Scene,
                ["fresh"] = e.Fresh,
                ["hasMap"] = e.HasMap,
                ["mapX"] = e.MapX,
                ["mapY"] = e.MapY,
                ["iconActive"] = client.MapService?.IsIconActiveFor(e.Player) == true
            })),
            ["teleportStatus"] = client.Teleport?.LastStatus,
            ["teleportTargetScene"] = client.Teleport?.LastTargetScene,
            ["teammates"] = new JArray(client.Teammates().Select(row => new JObject
            {
                ["name"] = row.Name,
                ["own"] = row.Own,
                ["state"] = row.State,
                ["offline"] = row.Offline,
                ["rttMs"] = row.RttMs,
                ["health"] = row.Presence?.Health,
                ["capacity"] = row.Presence?.Capacity,
                ["temporary"] = row.Presence?.Temporary
            }))
        };
    }

    internal static JObject? PoseProbe(string command, HeroController hero)
    {
        var client = RoomPlugin.Client;
        if (client?.Api == null || !client.IsConnected || !client.HasLocalGameplay) return null;
        if (command == "@room-pose-step")
        {
            // Step on the tutorial entrance platform and turn through the native hero API.
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "Tut_01" || !hero.cState.onGround)
                return null;
            if (hero.cState.facingRight) hero.FaceLeft();
            else hero.FaceRight();
            hero.transform.position += Vector3.right * 0.9f;
            Physics2D.SyncTransforms();
        }

        return new JObject
        {
            ["local"] = Pose(hero.transform, hero.transform),
            ["teammates"] = new JArray(client.Api.ClientManager.Players
                .Where(player => player.PlayerContainer != null && player.PlayerObject != null && player.PlayerContainer.activeInHierarchy)
                .Select(player => Pose(player.PlayerContainer!.transform, player.PlayerObject!.transform)))
        };
    }

    private static JObject Pose(Transform position, Transform sprite) => new()
    {
        ["x"] = position.position.x,
        ["y"] = position.position.y,
        ["scaleSign"] = Mathf.Sign(sprite.localScale.x)
    };

    private static void Host(int port)
    {
        var assembly = Chainloader.PluginInfos["ssmp"].Instance.GetType().Assembly;
        var dtlsStart = assembly.GetType("SSMP.Networking.Server.DtlsServer", true)!.GetMethod("Start", Instance)!;
        var harmony = new Harmony("org.silkconnect.loopback-smoke");
        harmony.Patch(dtlsStart, prefix: new HarmonyMethod(typeof(RoomSmokeDriver), nameof(BindLoopback)));
        try
        {
            var transport = Activator.CreateInstance(assembly.GetType("SSMP.Networking.Transport.UDP.UdpEncryptedTransportServer", true)!);
            Call(RoomPlugin.Server!.Api!.ServerManager, "Start", port, false, transport);
        }
        finally { harmony.Unpatch(dtlsStart, HarmonyPatchType.Prefix, harmony.Id); }
    }

    public static void BindLoopback(int port, ref Socket? existingSocket)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try { socket.Bind(new IPEndPoint(IPAddress.Loopback, port)); }
        catch { socket.Dispose(); throw; }
        existingSocket = socket;
    }

    private static object? Call(object instance, string name, params object?[] arguments) =>
        instance.GetType().GetMethod(name, Instance)!.Invoke(instance, arguments);
}
#endif
