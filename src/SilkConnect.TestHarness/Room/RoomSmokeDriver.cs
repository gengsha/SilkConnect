#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using System.Linq;
using Newtonsoft.Json.Linq;
using SilkConnect.Combat;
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
    private static (GeoControl Rosary, ShellShard Shard)? currencyDrops;

    internal static JObject RescueWipeFixture(string scene, string action)
    {
        if ((scene is "Under_17" or "Bellshrine_Enclave") && action == "checkpoint")
        {
            var player = PlayerData.instance;
            player.respawnScene = scene;
            player.respawnMarkerName = "RestBench";
            player.respawnType = 1;
            player.ResetTempRespawn();
            return new JObject { ["prepared"] = true };
        }
        if (scene == "Under_19b" && action == "observe-currency")
        {
            // Exercise automatic hook discovery without activating the silk ration.
            var marker = new GameObject("SilkConnectTestCurrencyObservation");
            marker.SetActive(false);
            marker.AddComponent<SilkRationObject>();
            WorldCombat.ObserveNative(marker);

            var position = HeroController.instance.transform.position + Vector3.up * 5f;
            var rosary = GlobalSettings.Gameplay.SmallGeoPrefab.Spawn(position + Vector3.left).GetComponent<GeoControl>();
            var shard = GlobalSettings.Gameplay.ShellShardPrefab.Spawn(position + Vector3.right).GetComponent<ShellShard>();
            currencyDrops = (rosary, shard);
            return new JObject { ["prepared"] = true };
        }
        if (scene == "Under_19b" && action == "recycle-currency")
            return CheckCurrencyRecycle();
        if ((scene is "Under_19b" or "Library_01") && action == "broken-drop")
        {
            // Mimic a registered currency object that has no cached physics components.
            var registry = AccessTools.Field(typeof(CurrencyObjectBase), "_currencyObjects").GetValue(null);
            var add = AccessTools.Method(registry.GetType(), "Add", new[] { typeof(CurrencyObjectBase) });
            var remove = AccessTools.Method(registry.GetType(), "Remove", new[] { typeof(CurrencyObjectBase) });
            var fixture = new GameObject("SilkConnectTestInvalidCurrency");
            fixture.SetActive(false);
            var drop = fixture.AddComponent<ShellShard>();
            add.Invoke(registry, new object[] { drop });
            int handle = fixture.scene.handle;
            void RemoveFixture(UnityEngine.SceneManagement.Scene unloaded)
            {
                if (unloaded.handle != handle) return;
                UnityEngine.SceneManagement.SceneManager.sceneUnloaded -= RemoveFixture;
                remove.Invoke(registry, new object[] { drop });
            }
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded += RemoveFixture;
            return new JObject { ["prepared"] = true };
        }
        throw new ArgumentException($"Unexpected rescue wipe fixture {scene}/{action}.");
    }

    internal static JObject PrepareBeastlingCall(int slot, bool checkOnly)
    {
        var player = PlayerData.instance;
        var hero = HeroController.instance;
        var landing = hero.transform.position;
        if (!player.UnlockedFastTravelTeleport || !player.hasNeedolin || !player.UnlockedFastTravel || !player.UnlockedDocksStation)
            throw new InvalidOperationException("Missing local Beastling Call or unlocked stations.");
        // Use the native clearance check, not an injected success event or forced travel.
        var clear = AccessTools.Method(typeof(HutongGames.PlayMaker.Actions.FindFastTravelTeleportPoint), "IsClear");
        bool CanCall(Vector2 point) => (bool)clear.Invoke(null, new object[] { point, Vector2.zero, 0f, false, false, false });
        if (checkOnly) return new JObject
        {
            ["x"] = landing.x, ["y"] = landing.y, ["clear"] = CanCall(landing), ["silk"] = player.silk,
            ["station"] = FastTravelScenes.GetSceneName(player.FastTravelNPCLocation)
        };
        // right1 can fail clearance. Stay off the lip of the step just inside the entrance.
        var terrain = LayerMask.GetMask("Terrain");
        var start = landing;
        if (!CanCall(landing))
        {
            for (int offset = 7; offset <= 45; ++offset)
            {
                var hit = Physics2D.Raycast(new Vector2(start.x - offset, start.y + 3f), Vector2.down, 16f, terrain);
                if (hit.collider == null || hit.collider.isTrigger || hit.normal.y < 0.95f) continue;
                float standOffset = hero.GetComponent<Collider2D>() is { } heroCol && heroCol.bounds.extents.y > 0f
                    ? Mathf.Max(0.6f, hero.transform.position.y - heroCol.bounds.min.y)
                    : 1.57f;
                var candidate = hit.point + Vector2.up * standOffset;
                bool Flat(float dx)
                {
                    var ground = Physics2D.Raycast(hit.point + new Vector2(dx, 1.5f), Vector2.down, 3f, terrain);
                    return ground.collider != null && !ground.collider.isTrigger && Mathf.Abs(ground.point.y - hit.point.y) < 0.1f;
                }
                if (!Flat(-1f) || !Flat(1f)) continue;
                if (!CanCall(candidate) || !CanCall(candidate + Vector2.left) || !CanCall(candidate + Vector2.right)) continue;
                landing = new Vector3(candidate.x, candidate.y, start.z);
                var body = hero.GetComponent<Rigidbody2D>();
                hero.move_input = 0f;
                hero.transform.position = landing;
                body.position = landing;
                body.linearVelocity = Vector2.zero;
                Physics2D.SyncTransforms();
                break;
            }
        }
        var previous = player.FastTravelNPCLocation;
        player.FastTravelNPCLocation = slot == 1 ? GlobalEnums.FastTravelLocations.Bonetown : GlobalEnums.FastTravelLocations.Docks;
        return new JObject
        {
            ["before"] = previous.ToString(), ["destination"] = FastTravelScenes.GetSceneName(player.FastTravelNPCLocation),
            ["entryX"] = start.x, ["entryY"] = start.y, ["x"] = landing.x, ["y"] = landing.y, ["clear"] = CanCall(landing)
        };
    }

    internal static JObject CheckFsmRegistry()
    {
        var list = PlayMakerFSM.FsmList;
        var target = list.FirstOrDefault(f => f != null && f.FsmName == "Inventory Control") ?? list.First(f => f != null);
        var fixture = new GameObject("SilkConnectTestStaleFsm");
        fixture.SetActive(false);
        var stale = fixture.AddComponent<PlayMakerFSM>();
        UnityEngine.Object.DestroyImmediate(fixture);
        list.Insert(0, stale);
        list.Add(target);
        try
        {
            var found = PlayMakerFSM.FindFsmOnGameObject(target.gameObject, target.FsmName);
            bool repaired = found == target && !list.Any(f => f == null) && list.Count(f => f == target) == 1;
            return new JObject { ["repaired"] = repaired, ["lookup"] = target.FsmName };
        }
        finally
        {
            list.RemoveAll(f => ReferenceEquals(f, stale));
            if (list.Count(f => f == target) > 1) list.RemoveAt(list.LastIndexOf(target));
        }
    }

    internal static JObject CheckCameraBindings()
    {
        var boulder = GameObject.Find("Bone_Boulder") ?? throw new InvalidOperationException("Missing Coral_32 boulder.");
        var control = boulder.GetComponents<PlayMakerFSM>().Single(fsm => fsm.FsmName == "Control");
        control.SetState("Shake");
        var action = control.FsmStates.Single(state => state.Name == "Shake").Actions
            .OfType<HutongGames.PlayMaker.Actions.CheckOutOfCamera>().Single();
        var targetField = AccessTools.Field(action.GetType(), "targetTransform");
        var cameraField = AccessTools.Field(action.GetType(), "camTransform");
        var nativeTarget = (Transform?)targetField.GetValue(action);
        if (nativeTarget == null) throw new InvalidOperationException("The native camera check did not initialize.");
        targetField.SetValue(action, null);
        cameraField.SetValue(action, null);
        AccessTools.DeclaredMethod(action.GetType(), "DoCheck").Invoke(action, Array.Empty<object>());
        if ((Transform?)targetField.GetValue(action) != nativeTarget ||
            (Transform?)cameraField.GetValue(action) != GameCameras.instance.mainCamera.transform)
            throw new InvalidOperationException("The resumed camera check did not restore local bindings.");
        return new JObject { ["prepared"] = true };
    }

    internal static JObject PrepareCameraTeardown()
    {
        var manager = ScriptableObject.CreateInstance<CameraManagerReference>();
        var shake = ScriptableObject.CreateInstance<CameraShakeProfile>();
        UnityEngine.Object.DestroyImmediate(shake);
        try { manager.CancelShake(shake); }
        finally { UnityEngine.Object.DestroyImmediate(manager); }

        // Keep a real native filter alive across the title transition, as with a pooled emitter.
        var root = new GameObject("SilkConnectTestCameraTeardown");
        UnityEngine.Object.DontDestroyOnLoad(root);
        root.SetActive(false);
        var source = root.AddComponent<AudioSource>();
        var filter = root.AddComponent<AudioLowPassFilter>();
        var distance = root.AddComponent<LowPassDistance>();
        AccessTools.Field(typeof(LowPassDistance), "audioSource").SetValue(distance, source);
        AccessTools.Field(typeof(LowPassDistance), "lowPassFilter").SetValue(distance, filter);
        root.SetActive(true);
        return new JObject { ["prepared"] = distance.enabled };
    }

    private static JObject CheckCurrencyRecycle()
    {
        if (currencyDrops is not { } drops || drops.Rosary == null || drops.Shard == null)
            throw new InvalidOperationException("Currency pool fixtures are missing.");

        static bool HasVisualHook(Type type, string name) =>
            Harmony.GetPatchInfo(AccessTools.DeclaredMethod(type, name))?.Prefixes.Any(patch =>
                patch.PatchMethod.DeclaringType == typeof(WorldCombat) && patch.PatchMethod.Name == "BeforeVisualLifecycle") == true;

        var rosaryNode = (LinkedListNode<GeoControl>?)AccessTools.Field(typeof(CurrencyObject<GeoControl>), "activeObjectNode").GetValue(drops.Rosary);
        var shardNode = (LinkedListNode<ShellShard>?)AccessTools.Field(typeof(CurrencyObject<ShellShard>), "activeObjectNode").GetValue(drops.Shard);
        if (!HasVisualHook(typeof(SilkRationObject), "OnEnable") || !HasVisualHook(typeof(CurrencyObjectBase), "OnDisable") ||
            rosaryNode?.List == null || shardNode?.List == null)
            return new JObject { ["prepared"] = false };

        var registry = (UniqueList<CurrencyObjectBase>)AccessTools.Field(typeof(CurrencyObjectBase), "_currencyObjects").GetValue(null);
        if (!registry.List.Contains(drops.Rosary) || !registry.List.Contains(drops.Shard))
            throw new InvalidOperationException("Pooled currency did not register before recycle.");
        if (HasVisualHook(typeof(CurrencyObject<SilkRationObject>), "OnDisable"))
            throw new InvalidOperationException("Shared generic currency cleanup was patched after discovery.");

        currencyDrops = null;
        drops.Rosary.gameObject.Recycle();
        drops.Shard.gameObject.Recycle();
        if (drops.Rosary.gameObject.activeSelf || drops.Shard.gameObject.activeSelf ||
            rosaryNode.List != null || shardNode.List != null ||
            registry.List.Contains(drops.Rosary) || registry.List.Contains(drops.Shard))
            throw new InvalidOperationException("Native recycle left currency active or registered.");
        return new JObject { ["prepared"] = true };
    }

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
        bool? teleportTriggered = null;
        switch (action)
        {
            case "hud":
                break;
            case "hud-ranking-key":
                hud.HandleRankingKey(client, new Event { type = EventType.KeyDown, keyCode = KeyCode.F1 });
                break;
            case "hud-random-tp-key":
                teleportTriggered = RoomPlugin.TriggerRandomTeleportHotkey();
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
            case "hud-pause-hit" when manager.isPaused && client.IsConnected && !manager.IsInSceneTransition &&
                HeroController.UnsafeInstance is { } hero && PlayerData.instance.health > 1:
                // Exercise the same buffered contact as an enemy, not a direct health write.
                var source = new GameObject("RoomTest Pause Contact");
                source.transform.position = hero.transform.position + Vector3.right;
                UnityEngine.Object.Destroy(source, 1f);
                var damage = source.AddComponent<DamageHero>();
                damage.damageDealt = 1;
                damage.hazardType = GlobalEnums.HazardType.ENEMY;
                AccessTools.Field(typeof(DamageHero), "OnDamagedHero")?.SetValue(damage, new UnityEngine.Events.UnityEvent());
                Call(hero.GetComponentInChildren<HeroBox>(), "CheckForDamage", source);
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
            ["teleportTargetPlayer"] = client.Teleport?.LastTargetPlayer ?? 0,
            ["teleportTargetName"] = client.Teleport?.LastTargetName ?? "",
            ["teleportSequence"] = new JArray(client.Teleport?.SequenceSnapshot().Select(id => (int)id) ?? Array.Empty<int>()),
            ["teleportTriggered"] = teleportTriggered,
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
