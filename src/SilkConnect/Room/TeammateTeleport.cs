#if WITH_SSMP
// `/tp <teammate>` command & warp flow adapted from HollowConnect v0.3.3
// (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd), TeammateTeleportCommand.cs & WarpRequests.cs
// — GPL-3.0-only, Copyright (c) 2026 HollowConnect contributors.
using System;
using System.Globalization;
using System.Linq;
using GlobalEnums;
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

        if (string.IsNullOrEmpty(reply.Scene) || !IsFinite(reply.X) || !IsFinite(reply.Y) ||
            HeroController.instance is not { } hero || GameManager.instance is not { } manager)
        {
            LastStatus = "denied:InvalidTarget";
            Say("SilkConnect: 队友位置暂不可用");
            return;
        }

        string activeScene = SceneManager.GetActiveScene().name;
        LastTargetScene = reply.Scene;

        if (reply.Scene == activeScene)
        {
            PlaceHeroAt(hero, reply.X, reply.Y);
            LastStatus = "arrived:same-scene";
            log(string.Format(CultureInfo.InvariantCulture,
                "[tp] arrived mode=same-scene scene={0} x={1:F2} y={2:F2}", activeScene, reply.X, reply.Y));
            Say($"SilkConnect: 已传送到 {req.Name} 附近");
            return;
        }

        // Prefer the scene's authored entry, but let the game try its default if
        // this save has no map entry. The caller accepts the destination risk.
        string gate = ResolveEntryGate(reply.Scene) ?? string.Empty;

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
        PlaceHeroAt(hero, landing.X, landing.Y);
        LastStatus = "arrived:cross-scene";
        log(string.Format(CultureInfo.InvariantCulture,
            "[tp] arrived mode=cross-scene scene={0} x={1:F2} y={2:F2}", landing.Scene, landing.X, landing.Y));
        Say($"SilkConnect: 已传送到 {landing.Name} 附近");
    }

    private static void PlaceHeroAt(HeroController hero, float x, float y)
    {
        var transform = hero.transform;
        hero.SetHeroParent(null);
        transform.position = new Vector3(x, y, transform.position.z);
        if (hero.GetComponent<Rigidbody2D>() is { } body) body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        var cam = GameCameras.instance != null ? GameCameras.instance.cameraController : null;
        if (cam != null) cam.SnapTo(x, y);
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
