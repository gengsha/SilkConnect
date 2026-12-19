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
    private const float BusyNoticeCooldownSeconds = 0.8f;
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
    private static readonly FieldInfo? SlideSurfacesField = AccessTools.Field(typeof(SlideSurface), "_slideSurfaces");
    private static readonly FieldInfo? SlideHeroAttachedField = AccessTools.Field(typeof(SlideSurface), "isHeroAttached");
    private static readonly MethodInfo? SlideCancelMethod = AccessTools.Method(typeof(SlideSurface), "Cancel", Type.EmptyTypes);
    private static readonly MethodInfo? SlideSetHeroSlidingMethod = AccessTools.PropertySetter(typeof(SlideSurface), nameof(SlideSurface.IsHeroSliding));
    private static readonly FieldInfo? HeroCol2dField = AccessTools.Field(typeof(HeroController), "col2d");
    private static readonly FieldInfo? HeroWaterCtrlField = AccessTools.Field(typeof(HeroController), "waterCtrl");

    private readonly RoomClient client;
    private readonly Action<string> log;
    private readonly TeammateTeleportSequence sequence = new(new System.Random());
    private uint serial;
    private (uint Serial, ushort Target, string Name, float Deadline, bool FromSequence, bool MultiTarget)? pendingRequest;
    private (string Scene, ushort Target, string Name, float X, float Y, float Deadline, bool FromSequence)? pendingLanding;
    private float nextBusyNoticeAt;

    internal string LastStatus { get; private set; } = "idle";
    internal string LastTargetScene { get; private set; } = "";
    internal ushort LastTargetPlayer { get; private set; }
    internal string LastTargetName { get; private set; } = "";
    internal bool HasPendingLanding => pendingLanding.HasValue;
    internal ushort[] SequenceSnapshot() => sequence.Targets.ToArray();

    internal TeammateTeleportRuntime(RoomClient client, Action<string> log) => (this.client, this.log) = (client, log);

    internal void Reset()
    {
        pendingRequest = null;
        pendingLanding = null;
        sequence.Clear();
        nextBusyNoticeAt = 0f;
        LastStatus = "idle";
        LastTargetScene = "";
        LastTargetPlayer = 0;
        LastTargetName = "";
    }

    internal void ExecuteCommand(string[] arguments)
    {
        if (!client.IsConnected || !client.HasLocalGameplay)
        {
            Say(T("请先加入房间并进入游戏存档"));
            return;
        }
        if (pendingLanding.HasValue)
        {
            Say(T("上一次传送仍在进行"));
            return;
        }
        if (!TeleportCommandParser.TryParseTarget(arguments, out var query, out var parseError))
        {
            Say(T(parseError));
            return;
        }
        var teammates = client.OnlineTeammateNames();
        if (!TeleportCommandParser.TryResolveTarget(query, teammates, out var targetId, out var matchedName, out var resolveError))
        {
            Say(T(resolveError));
            return;
        }

        uint nextSerial = ++serial;
        pendingRequest = (nextSerial, targetId, matchedName, Time.unscaledTime + RequestTimeoutSeconds, false, false);
        LastStatus = "requested";
        LastTargetPlayer = targetId;
        LastTargetName = matchedName;
        client.SendTeleportRequest(nextSerial, targetId);
        log($"[tp] request serial={nextSerial} target={targetId} name={matchedName}");
    }

    internal bool ExecuteRandomSequence()
    {
        if (!client.IsConnected || !client.HasLocalGameplay)
        {
            Say(T("请先加入房间并进入游戏存档"));
            return false;
        }
        if (pendingRequest.HasValue || pendingLanding.HasValue)
        {
            if (Time.unscaledTime >= nextBusyNoticeAt)
            {
                nextBusyNoticeAt = Time.unscaledTime + BusyNoticeCooldownSeconds;
                Say(T("上一次传送仍在进行"));
            }
            return false;
        }
        if (HeroController.instance is not { } hero || GameManager.instance is not { } manager || !CanPlaceHero(manager, hero))
        {
            LastStatus = "denied:RequesterBusy";
            log($"[tp] random denied result=RequesterBusy scene={SceneManager.GetActiveScene().name}");
            Say(T("当前状态无法传送，请在恢复操作后重试"));
            return false;
        }

        var teammates = client.OnlineTeleportTeammates();
        if (teammates.Length == 0)
        {
            int onlineCount = client.OnlineTeammateNames().Length;
            if (onlineCount == 0)
            {
                sequence.Clear();
                LastStatus = "empty";
                Say(T("房间里没有其他在线队友"));
            }
            else
            {
                LastStatus = "unavailable";
                Say(T("没有可传送的在线队友"));
            }
            log($"[tp] random empty eligible=0 online={onlineCount}");
            return false;
        }

        var ids = new ushort[teammates.Length];
        for (int i = 0; i < teammates.Length; i++) ids[i] = teammates[i].Id;
        sequence.Prepare(ids);
        ushort targetId = sequence.CurrentTarget;
        string matchedName = "";
        for (int i = 0; i < teammates.Length; i++)
        {
            if (teammates[i].Id == targetId)
            {
                matchedName = teammates[i].Name;
                break;
            }
        }
        if (string.IsNullOrEmpty(matchedName)) matchedName = $"#{targetId}";

        uint nextSerial = ++serial;
        pendingRequest = (nextSerial, targetId, matchedName, Time.unscaledTime + RequestTimeoutSeconds, true, teammates.Length > 1);
        LastStatus = "requested";
        LastTargetPlayer = targetId;
        LastTargetName = matchedName;
        client.SendTeleportRequest(nextSerial, targetId);
        log($"[tp] random request serial={nextSerial} target={targetId} name={matchedName} pool={teammates.Length} order=[{string.Join(",", sequence.Targets)}]");
        return true;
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
                TeleportResult.TargetMissing => T("目标队友已不在房间"),
                TeleportResult.TargetBusy => T("目标队友正在转场或暂未就位"),
                TeleportResult.RequesterBusy => T("当前状态无法传送"),
                TeleportResult.SameTarget => T("不能传送到自己"),
                TeleportResult.InvalidScene => T("目标所在场景不可传送"),
                _ => T("当前无法传送")
            };
            log($"[tp] denied serial={reply.Serial} result={reply.Result}");
            Say(reason);
            return;
        }

        if (string.IsNullOrEmpty(reply.Scene) || !IsFinite(reply.X) || !IsFinite(reply.Y) ||
            HeroController.instance is not { } hero || GameManager.instance is not { } manager)
        {
            LastStatus = "denied:InvalidTarget";
            Say(T("队友位置暂不可用"));
            return;
        }

        string activeScene = SceneManager.GetActiveScene().name;
        LastTargetScene = reply.Scene;

        if (!CanPlaceHero(manager, hero))
        {
            LastStatus = "denied:RequesterBusy";
            log($"[tp] denied serial={reply.Serial} result=RequesterBusy scene={activeScene}");
            Say(T("当前状态无法传送，请在恢复操作后重试"));
            return;
        }

        if (reply.Scene == activeScene)
        {
            FinishLanding(hero, activeScene, req.Target, req.Name, reply.X, reply.Y, "same-scene", req.FromSequence);
            return;
        }

        // Prefer the scene's authored entry, but let the game try its default if
        // this save has no map entry. The caller accepts the destination risk.
        string gate = ResolveEntryGate(reply.Scene) ?? string.Empty;

        pendingLanding = (reply.Scene, req.Target, req.Name, reply.X, reply.Y, Time.unscaledTime + LandingTimeoutSeconds, req.FromSequence);
        LastStatus = "transitioning";
        log(string.Format(CultureInfo.InvariantCulture,
            "[tp] begin mode=cross-scene targetScene={0} gate={1} x={2:F2} y={3:F2} target={4} source={5}",
            reply.Scene, gate, reply.X, reply.Y, req.Target, req.FromSequence ? "random" : "command"));
        if (req.FromSequence)
            Say(Tf(req.MultiTarget ? "正在按随机顺序传送到 {0}…" : "正在传送到 {0}…", req.Name));
        try
        {
            ReleaseEnvironmentalTraversalLocks(hero, log);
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
            Say(T("跨场传送失败，请稍后重试"));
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
            Say(T("传送请求超时，请重试"));
        }

        if (pendingLanding is not { } landing) return;
        if (now >= landing.Deadline)
        {
            pendingLanding = null;
            LastStatus = "landing-timeout";
            log($"[tp] landing-timeout scene={landing.Scene}");
            Say(T("目标场景未准备好，传送落地超时"));
            return;
        }

        var manager = GameManager.instance;
        var hero = HeroController.instance;
        if (manager == null || hero == null || SceneManager.GetActiveScene().name != landing.Scene ||
            !CanPlaceHero(manager, hero)) return;

        pendingLanding = null;
        FinishLanding(hero, landing.Scene, landing.Target, landing.Name, landing.X, landing.Y, "cross-scene", landing.FromSequence);
    }

    private static bool CanPlaceHero(GameManager manager, HeroController hero) =>
        manager.GameState == GameState.PLAYING && manager.IsGameplayScene() && !manager.isPaused &&
        !manager.IsInSceneTransition && manager.HasFinishedEnteringScene && !manager.RespawningHero &&
        hero.isActiveAndEnabled && hero.isHeroInPosition && !hero.cState.dead && !hero.cState.hazardDeath &&
        !hero.cState.hazardRespawning && !hero.IsInputBlocked() && PlayerData.instance is { atBench: false } &&
        !Spectate.SpectateRuntime.IsActive && Rescue.RescuePlugin.Client is not ({ Down: true } or { Returning: true }) &&
        Ux.UxPlugin.Instance?.IsEmergencyRecoveryActive != true;

    private void FinishLanding(HeroController hero, string scene, ushort targetId, string name, float x, float y, string mode, bool fromSequence)
    {
        ReleaseEnvironmentalTraversalLocks(hero, log);
        // Native regain checks these per-hero flags even after the scene loader has finished.
        hero.SetLockStates(HeroLockStates.None);
        hero.RelinquishControl();
        hero.ResetInputQueues();
        hero.transitionState = HeroTransitionState.WAITING_TO_TRANSITION;
        hero.cState.transitioning = false;

        var transform = hero.transform;
        hero.SetHeroParent(null);
        transform.position = new Vector3(x, y, transform.position.z);
        if (fromSequence) sequence.Complete(targetId);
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
            log($"[tp] landing-blocked mode={mode} scene={scene} target={targetId} source={(fromSequence ? "random" : "command")}");
            Say(T("已移动到队友附近，角色控制仍被锁定"));
            return;
        }
        LastStatus = $"arrived:{mode}";
        log(string.Format(CultureInfo.InvariantCulture,
            "[tp] arrived mode={0} scene={1} x={2:F2} y={3:F2} target={4} name={5} source={6}",
            mode, scene, x, y, targetId, name, fromSequence ? "random" : "command"));
        Say(Tf("已传送到 {0} 附近", name));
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
        return TeleportCommandParser.SelectEntryGate(info.TransitionGates);
    }

    private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    // SlideSurface disables HeroController's BoxCollider2D while attached and does not
    // call Cancel() in OnDisable/OnDestroy when a scene unloads mid-slide; HeroWaterController
    // similarly relinquishes control without blocking input during same-scene teleports.
    internal static void ReleaseEnvironmentalTraversalLocks(HeroController hero, Action<string>? log = null)
    {
        bool cancelledSlide = false;
        bool clearedStaleSlide = false;
        bool exitedWater = false;
        bool restoredCollider = false;

        try
        {
            if (SlideSurfacesField?.GetValue(null) is List<SlideSurface> surfaces)
            {
                for (int i = surfaces.Count - 1; i >= 0; i--)
                {
                    var surface = surfaces[i];
                    if (surface == null) continue;
                    if (SlideHeroAttachedField?.GetValue(surface) is true)
                    {
                        SlideCancelMethod?.Invoke(surface, null);
                        cancelledSlide = true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"[tp] slide-cancel failed: {ex.GetType().Name}: {ex.Message}");
        }

        if (SlideSurface.IsHeroSliding)
        {
            try
            {
                SlideSetHeroSlidingMethod?.Invoke(null, new object[] { false });
                GameCameras.SilentInstance?.cameraTarget?.SetSliding(false);
                clearedStaleSlide = true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"[tp] slide-flag-reset failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        try
        {
            var waterCtrl = HeroWaterCtrlField?.GetValue(hero) as HeroWaterController ?? hero.GetComponent<HeroWaterController>();
            if (waterCtrl != null && waterCtrl.IsInWater)
            {
                waterCtrl.ExitWaterRegionIfInside();
                exitedWater = true;
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"[tp] water-exit failed: {ex.GetType().Name}: {ex.Message}");
        }

        var rootCol = HeroCol2dField?.GetValue(hero) as Collider2D;
        if (rootCol != null && !rootCol.enabled)
        {
            rootCol.enabled = true;
            restoredCollider = true;
        }
        if (hero.GetComponent<BoxCollider2D>() is { } boxCol && !boxCol.enabled)
        {
            boxCol.enabled = true;
            restoredCollider = true;
        }

        if (cancelledSlide || clearedStaleSlide || exitedWater || restoredCollider)
        {
            log?.Invoke($"[tp] release-traversal slide={cancelledSlide} staleSlide={clearedStaleSlide} water={exitedWater} collider={restoredCollider}");
        }
    }

    private static string T(string zh) => Ux.UxPlugin.Instance?.Translate(zh) ?? zh;

    private static string Tf(string zh, params object[] args) =>
        Ux.UxPlugin.Instance?.TranslateFormat(zh, args) ?? string.Format(CultureInfo.InvariantCulture, zh, args);

    private void Say(string message) =>
        client.Api?.UiManager.ChatBox?.AddMessage(
            message.StartsWith("SilkConnect:", StringComparison.Ordinal) ? message : "SilkConnect: " + message);
}
#endif
