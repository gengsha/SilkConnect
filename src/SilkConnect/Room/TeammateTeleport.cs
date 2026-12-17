#if WITH_SSMP
// `/tp <teammate>` command & warp flow adapted from HollowConnect v0.3.3
// (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd), TeammateTeleportCommand.cs & WarpRequests.cs
// — GPL-3.0-only, Copyright (c) 2026 HollowConnect contributors.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using SilkConnect.Combat;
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
    private static readonly FieldInfo? DarknessInsideRegionsField = AccessTools.Field(typeof(DarknessRegion), "_insideRegions");
    private static readonly FieldInfo? DarknessLevelField = AccessTools.Field(typeof(DarknessRegion), "darknessLevel");
    private static readonly FieldInfo? DarknessPriorityField = AccessTools.Field(typeof(DarknessRegion), "priority");
    private static readonly MethodInfo? TrackTriggerRefreshMethod = AccessTools.Method(typeof(TrackTriggerObjects), "Refresh", Type.EmptyTypes);
    private static readonly FieldInfo? RemaskerInsideField = AccessTools.Field(typeof(Remasker), "isInside");
    private static readonly FieldInfo? RemaskerFrozenField = AccessTools.Field(typeof(Remasker), "isFrozen");
    private static readonly FieldInfo? RemaskerHazardDisabledField = AccessTools.Field(typeof(Remasker), "hazardDisabled");
    private static readonly FieldInfo? RemaskerExitQueuedField = AccessTools.Field(typeof(Remasker), "exitQueued");
    private static readonly MethodInfo? RemaskerEnteredMethod = AccessTools.Method(typeof(Remasker), "Entered", Type.EmptyTypes);
    private static readonly MethodInfo? RemaskerExitedMethod = AccessTools.Method(typeof(Remasker), "Exited", new[] { typeof(bool) });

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
        if (pendingLanding.HasValue)
        {
            Say("SilkConnect: 上一次传送仍在进行");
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

        if (!CanPlaceHero(manager, hero))
        {
            LastStatus = "denied:RequesterBusy";
            log($"[tp] denied serial={reply.Serial} result=RequesterBusy scene={activeScene}");
            Say("SilkConnect: 当前状态无法传送，请在恢复操作后重试");
            return;
        }

        if (reply.Scene == activeScene)
        {
            FinishLanding(hero, activeScene, req.Name, reply.X, reply.Y, "same-scene");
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
            Say("SilkConnect: 目标场景未准备好，传送落地超时");
            return;
        }

        var manager = GameManager.instance;
        var hero = HeroController.instance;
        if (manager == null || hero == null || SceneManager.GetActiveScene().name != landing.Scene ||
            !CanPlaceHero(manager, hero)) return;

        pendingLanding = null;
        FinishLanding(hero, landing.Scene, landing.Name, landing.X, landing.Y, "cross-scene");
    }

    private static bool CanPlaceHero(GameManager manager, HeroController hero) =>
        manager.GameState == GameState.PLAYING && manager.IsGameplayScene() && !manager.isPaused &&
        !manager.IsInSceneTransition && manager.HasFinishedEnteringScene && !manager.RespawningHero &&
        hero.isActiveAndEnabled && hero.isHeroInPosition && !hero.cState.dead && !hero.cState.hazardDeath &&
        !hero.cState.hazardRespawning && !hero.IsInputBlocked() && PlayerData.instance is { atBench: false } &&
        !Spectate.SpectateRuntime.IsActive && Rescue.RescuePlugin.Client is not ({ Down: true } or { Returning: true });

    private void FinishLanding(HeroController hero, string scene, string name, float x, float y, string mode)
    {
        // Native regain checks these per-hero flags even after the scene loader has finished.
        hero.SetLockStates(HeroLockStates.None);
        hero.RelinquishControl();
        hero.ResetInputQueues();
        hero.transitionState = HeroTransitionState.WAITING_TO_TRANSITION;
        hero.cState.transitioning = false;

        var transform = hero.transform;
        hero.SetHeroParent(null);
        transform.position = new Vector3(x, y, transform.position.z);
        var body = hero.GetComponent<Rigidbody2D>();
        if (body != null)
        {
            body.simulated = true;
            body.bodyType = RigidbodyType2D.Dynamic;
            body.linearVelocity = Vector2.zero;
        }
        Physics2D.SyncTransforms();
        hero.RegainControl(false);
        hero.StartAnimationControl();
        hero.AffectedByGravity(true);
        hero.ResetGravity();
        if (body != null) body.linearVelocity = Vector2.zero;

        var cameras = GameCameras.SilentInstance;
        if (cameras != null && cameras.cameraController != null)
            cameras.cameraController.SnapTo(x, y);
        ReconcileLightingAndMasks(hero, scene);

        if (!hero.CanInput() || hero.controlReqlinquished || hero.IsInputBlocked())
        {
            LastStatus = "landing-blocked";
            log($"[tp] landing-blocked mode={mode} scene={scene}");
            Say("SilkConnect: 已移动到队友附近，角色控制仍被锁定");
            return;
        }
        LastStatus = $"arrived:{mode}";
        log(string.Format(CultureInfo.InvariantCulture,
            "[tp] arrived mode={0} scene={1} x={2:F2} y={3:F2}", mode, scene, x, y));
        Say($"SilkConnect: 已传送到 {name} 附近");
    }

    private void ReconcileLightingAndMasks(HeroController hero, string scene)
    {
        try
        {
            var heroColliders = hero.GetComponents<Collider2D>()
                .Where(c => c != null && c.isActiveAndEnabled && !c.isTrigger).ToArray();
            var heroPos = (Vector2)hero.transform.position;

            var insideRegions = DarknessInsideRegionsField?.GetValue(null) as List<DarknessRegion>;
            insideRegions?.Clear();
            DarknessRegion? bestRegion = null;
            int bestPriority = int.MinValue;
            foreach (var region in UnityEngine.Object.FindObjectsByType<DarknessRegion>(FindObjectsSortMode.None))
            {
                if (region == null || !region.isActiveAndEnabled) continue;
                TrackTriggerRefreshMethod?.Invoke(region, null);
                if (!OverlapsHero(region.gameObject, heroColliders, heroPos)) continue;
                insideRegions?.Add(region);
                int priority = DarknessPriorityField?.GetValue(region) is int p ? p : 0;
                if (bestRegion == null || priority >= bestPriority)
                {
                    bestRegion = region;
                    bestPriority = priority;
                }
            }
            int targetDarkness = bestRegion != null && DarknessLevelField?.GetValue(bestRegion) is int regionLevel
                ? regionLevel
                : GameManager.SilentInstance?.sm?.darknessLevel ?? 0;
            DarknessRegion.SetDarknessLevel(targetDarkness);

            foreach (var obj in UnityEngine.Object.FindObjectsByType(typeof(Remasker), FindObjectsSortMode.None))
            {
                if (obj is not Behaviour remasker || !remasker.isActiveAndEnabled) continue;
                if (RemaskerFrozenField?.GetValue(remasker) is true) continue;
                RemaskerHazardDisabledField?.SetValue(remasker, false);
                RemaskerExitQueuedField?.SetValue(remasker, false);
                bool wasInside = RemaskerInsideField?.GetValue(remasker) is true;
                bool isInside = OverlapsHero(remasker.gameObject, heroColliders, heroPos);
                if (isInside && !wasInside) RemaskerEnteredMethod?.Invoke(remasker, null);
                else if (!isInside && wasInside) RemaskerExitedMethod?.Invoke(remasker, new object[] { true });
            }

            NativeStageSync.ReapplySceneStageLighting(scene);
        }
        catch (Exception ex)
        {
            log($"[tp] lighting-reconcile failed scene={scene}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static bool OverlapsHero(GameObject region, Collider2D[] heroColliders, Vector2 heroPos)
    {
        foreach (var col in region.GetComponents<Collider2D>())
        {
            if (col == null || !col.isActiveAndEnabled) continue;
            if (col.OverlapPoint(heroPos)) return true;
            for (int i = 0; i < heroColliders.Length; i++)
                if (col.Distance(heroColliders[i]) is { isValid: true, distance: <= 0.05f })
                    return true;
        }
        return false;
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
