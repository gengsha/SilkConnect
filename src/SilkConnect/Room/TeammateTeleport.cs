#if WITH_SSMP
// `/tp <teammate>` command & warp flow adapted from HollowConnect v0.3.3
// (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd), TeammateTeleportCommand.cs & WarpRequests.cs
// — GPL-3.0-only, Copyright (c) 2026 HollowConnect contributors.
using System;
using System.Globalization;
using System.Linq;
using GlobalEnums;
using SilkConnect.Rescue;
using SSMP.Api.Command.Client;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Room;

internal sealed class TeammateTeleportCommand : IClientCommand
{
    private readonly RoomClient client;
    internal TeammateTeleportCommand(RoomClient client) => this.client = client;
    public string Trigger => "/tp";
    public string[] Aliases => new[] { "/teleport" };

    public void Execute(string[] arguments) => client.Teleport?.ExecuteCommand(arguments);
}

internal sealed class RoomHudCommand : IClientCommand
{
    private readonly RoomClient client;
    internal RoomHudCommand(RoomClient client) => this.client = client;
    public string Trigger => "/schud";
    public string[] Aliases => new[] { "/hud" };

    public void Execute(string[] arguments)
    {
        var chat = client.Api?.UiManager.ChatBox;
        var hud = RoomPlugin.Hud;
        if (chat == null || hud == null) return;
        bool next = arguments.Length > 1
            ? arguments[1].Equals("on", StringComparison.OrdinalIgnoreCase) || arguments[1] == "1" || arguments[1].Equals("true", StringComparison.OrdinalIgnoreCase)
            : !hud.StatusEnabled;
        hud.SetStatusOverride(next);
        chat.AddMessage(next ? "SilkConnect: 队友状态条已开启" : "SilkConnect: 队友状态条已关闭");
    }
}

internal sealed class TeammateTeleportRuntime
{
    private const float RequestTimeoutSeconds = 4f;
    private const float LandingTimeoutSeconds = 15f;

    private readonly RoomClient client;
    private readonly Action<string> log;
    private uint serial;
    private (uint Serial, ushort Target, string Name, float Deadline)? pendingRequest;
    private (string Scene, string Name, float X, float Y, float Deadline)? pendingLanding;

    internal string LastStatus { get; private set; } = "idle";
    internal string LastTargetScene { get; private set; } = "";
    internal bool HasPendingLanding => pendingLanding.HasValue;

    internal TeammateTeleportRuntime(RoomClient client, Action<string> log) => (this.client, this.log) = (client, log);

    internal void Reset()
    {
        pendingRequest = null;
        pendingLanding = null;
        LastStatus = "idle";
        LastTargetScene = "";
    }

    internal void ExecuteCommand(string[] arguments)
    {
        if (!client.IsConnected || !client.HasLocalGameplay)
        {
            Say("SilkConnect: 请先加入房间并进入游戏存档");
            return;
        }
        if (!TeleportCommandParser.TryParseTarget(arguments, out var query, out var parseError))
        {
            Say(parseError);
            return;
        }
        if (!CanStartLocalTeleport())
        {
            Say("SilkConnect: 当前状态无法传送，请等待操作或转场结束");
            return;
        }

        var teammates = client.OnlineTeammateNames();
        if (!TeleportCommandParser.TryResolveTarget(query, teammates, out var targetId, out var matchedName, out var resolveError))
        {
            Say(resolveError);
            return;
        }

        uint nextSerial = ++serial;
        pendingRequest = (nextSerial, targetId, matchedName, Time.unscaledTime + RequestTimeoutSeconds);
        LastStatus = "requested";
        client.SendTeleportRequest(nextSerial, targetId);
        log($"[tp] request serial={nextSerial} target={targetId} name={matchedName}");
    }

    internal void ReceiveReply(TeleportPacket reply)
    {
        if (pendingRequest is not { } req || reply.Serial != req.Serial || reply.TargetPlayer != req.Target) return;
        pendingRequest = null;
        if (reply.Result != TeleportResult.Granted)
        {
            LastStatus = $"denied:{reply.Result}";
            string reason = reply.Result switch
            {
                TeleportResult.TargetMissing => "目标队友已不在房间",
                TeleportResult.TargetBusy => "目标队友正在转场或暂未就位",
                TeleportResult.RequesterBusy => "当前状态无法传送",
                TeleportResult.SameTarget => "不能传送到自己",
                TeleportResult.InvalidScene => "目标所在场景不可传送",
                _ => "当前无法传送"
            };
            log($"[tp] denied serial={reply.Serial} result={reply.Result}");
            Say($"SilkConnect: {reason}");
            return;
        }

        if (!CanStartLocalTeleport() || string.IsNullOrEmpty(reply.Scene) || !IsFinite(reply.X) || !IsFinite(reply.Y))
        {
            LastStatus = "denied:LocalBusy";
            Say("SilkConnect: 当前状态无法传送");
            return;
        }

        var hero = HeroController.instance!;
        var manager = GameManager.instance!;
        string activeScene = SceneManager.GetActiveScene().name;
        LastTargetScene = reply.Scene;

        if (reply.Scene == activeScene)
        {
            if (!TryPlaceHeroAt(hero, reply.X, reply.Y))
            {
                LastStatus = "denied:UnsafeLanding";
                Say("SilkConnect: 队友附近没有安全落点");
                return;
            }
            LastStatus = "arrived:same-scene";
            log(string.Format(CultureInfo.InvariantCulture,
                "[tp] arrived mode=same-scene scene={0} x={1:F2} y={2:F2}", activeScene, reply.X, reply.Y));
            Say($"SilkConnect: 已传送到 {req.Name} 附近");
            return;
        }

        if (PlayerData.instance?.scenesVisited?.Contains(reply.Scene) != true)
        {
            LastStatus = "denied:UnvisitedScene";
            log($"[tp] denied serial={reply.Serial} reason=unvisited scene={reply.Scene}");
            Say("SilkConnect: 当前存档尚未到过目标场景");
            return;
        }

        string? gate = ResolveEntryGate(reply.Scene);
        if (gate == null)
        {
            LastStatus = "denied:UnreachableScene";
            log($"[tp] denied serial={reply.Serial} reason=no-entry-gate scene={reply.Scene}");
            Say($"SilkConnect: 无法载入场景 {reply.Scene}");
            return;
        }

        pendingLanding = (reply.Scene, req.Name, reply.X, reply.Y, Time.unscaledTime + LandingTimeoutSeconds);
        LastStatus = "transitioning";
        log(string.Format(CultureInfo.InvariantCulture,
            "[tp] begin mode=cross-scene targetScene={0} gate={1} x={2:F2} y={3:F2}", reply.Scene, gate, reply.X, reply.Y));
        try
        {
            hero.RecordLeaveSceneCState();
            manager.BeginSceneTransition(new GameManager.SceneLoadInfo
            {
                SceneName = reply.Scene,
                EntryGateName = gate,
                WaitForSceneTransitionCameraFade = true
            });
        }
        catch (Exception ex)
        {
            pendingLanding = null;
            LastStatus = "error";
            log($"[tp] failed scene={reply.Scene} error={ex.GetBaseException().Message}");
            Say("SilkConnect: 跨场传送失败，请稍后重试");
        }
    }

    internal void Tick()
    {
        float now = Time.unscaledTime;
        if (pendingRequest is { } req && now >= req.Deadline)
        {
            pendingRequest = null;
            LastStatus = "timeout";
            log($"[tp] timeout serial={req.Serial} target={req.Target}");
            Say("SilkConnect: 传送请求超时，请重试");
        }

        if (pendingLanding is not { } landing) return;
        if (now >= landing.Deadline)
        {
            pendingLanding = null;
            LastStatus = "landing-timeout";
            log($"[tp] landing-timeout scene={landing.Scene}");
            return;
        }

        var manager = GameManager.instance;
        var hero = HeroController.instance;
        if (manager == null || hero == null || manager.IsInSceneTransition || manager.GameState != GameState.PLAYING ||
            !hero.isHeroInPosition || SceneManager.GetActiveScene().name != landing.Scene) return;

        pendingLanding = null;
        if (hero.cState.dead || hero.controlReqlinquished || !TryPlaceHeroAt(hero, landing.X, landing.Y))
        {
            LastStatus = "arrived:entry-gate";
            log($"[tp] kept native entry point scene={landing.Scene}");
            Say("SilkConnect: 已留在场景入口");
            return;
        }
        LastStatus = "arrived:cross-scene";
        log(string.Format(CultureInfo.InvariantCulture,
            "[tp] arrived mode=cross-scene scene={0} x={1:F2} y={2:F2}", landing.Scene, landing.X, landing.Y));
        Say($"SilkConnect: 已传送到 {landing.Name} 附近");
    }

    private static bool CanStartLocalTeleport()
    {
        var manager = GameManager.instance;
        var hero = HeroController.instance;
        // SSMP chat submission can temporarily hold input focus / relinquish control for the frame Execute runs.
        return manager != null && hero != null && !manager.IsInSceneTransition && !manager.isPaused &&
            manager.GameState == GameState.PLAYING && !hero.cState.dead && hero.isHeroInPosition &&
            RescuePlugin.Client is not ({ Down: true } or { Returning: true } or { Resetting: true }) &&
            !Spectate.SpectateRuntime.IsObservingOrTransitioning;
    }

    private static bool TryPlaceHeroAt(HeroController hero, float x, float y)
    {
        var transform = hero.transform;
        if (RescuePlugin.Client?.FindSafeTeleportLanding(hero, new Vector3(x, y, transform.position.z)) is not { } landing)
            return false;
        hero.SetHeroParent(null);
        transform.position = landing;
        if (hero.GetComponent<Rigidbody2D>() is { } body) body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        var cam = GameCameras.instance != null ? GameCameras.instance.cameraController : null;
        if (cam != null) cam.SnapTo(landing.x, landing.y);
        return true;
    }

    private static string? ResolveEntryGate(string sceneName)
    {
        var map = SceneTeleportMap.GetTeleportMap();
        if (map == null || !map.TryGetValue(sceneName, out var info) || info == null) return null;
        return info.TransitionGates?.FirstOrDefault(g => !string.IsNullOrEmpty(g));
    }

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    private void Say(string message) =>
        client.Api?.UiManager.ChatBox?.AddMessage(
            message.StartsWith("SilkConnect:", StringComparison.Ordinal) ? message : "SilkConnect: " + message);
}
#endif
