using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx;
using GlobalEnums;
using UnityEngine;

namespace SilkConnect;

internal sealed class DebugWarp
{
    private const string EnableArgument = "--silkconnect-debug-warp";
    private const string RequestFile = "SilkConnect.warp.request";
    private const float ArrivalTimeout = 20f;
    private readonly string requestPath = Path.Combine(Paths.BepInExRootPath, RequestFile);
    private readonly string replyDirectory = Path.Combine(Paths.BepInExRootPath, "debug-replies");
    private readonly string screenshotDirectory = Path.Combine(Paths.BepInExRootPath, "screenshots");
    private readonly string run;
    private readonly Func<string, string, string> emit;
    private readonly bool silent = HasArgument("--silkconnect-silent") || HasArgument("--silkconnect-room-test");
    private readonly Dictionary<string, RpcRequest> pendingRpc = new(StringComparer.Ordinal);
    private DebugRpcServer? rpcServer;
    private DebugFaultInjector? faultInjector;
    private PendingWarp? pending;
    private DebugBossExit? bossExit;
    private DebugEncounterWalk? encounterWalk;
    private DebugInputRoute? inputRoute;
    private DebugWait? activeWait;
#if WITH_SSMP
    private DebugMotionTrace? motionTrace;
    private Room.RoomEventTrace? roomEventTrace;
    private DebugShrinePresentation? shrinePresentation;
    internal void RecordMotion()
    {
        motionTrace?.Tick();
        shrinePresentation?.Tick();
    }
#endif
    private (string Id, string Path, float Deadline, bool Receipt)? screenshot;
    private (string Id, int Slot, float Deadline)? loading;
    private bool checkingSlot;
    private float nextOpeningSkip;
    private int openingSkipVisit;
    private float openingSkipDeadline;
    private bool menuReady;
    private DebugState? debugState;
    private DebugCombatProbe? combatProbe;
    private DebugHitOptions? hitOptions;
    private DebugNativeProfile? nativeProfile;
    private PendingCombatAttacks? combatAttacks;
    private (string Scene, string Path, int Slot, int SourceVisit)? entryAttack;
    private int lastSingleEnemyId;
    private int lastSingleEnemyHp;
    private int lastSingleMisses;
    private int? debugStateSlot;
    private (string Id, DebugAbilityProbe Probe, int Visit, int Slot)? abilityProbe;

    private DebugWarp(string run, Func<string, string, string> emit)
    {
        this.run = run;
        this.emit = emit;
        try
        {
            rpcServer = new DebugRpcServer(run);
            emit("rpc.ready", $"port={rpcServer.Port} transport=loopback-http");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[SilkConnect] Loopback RPC server unavailable: {ex.Message}");
        }
        faultInjector = new DebugFaultInjector((name, fields) => emit(name, fields));
    }

    internal static DebugWarp? TryEnable(string run, Func<string, string, string> emit)
    {
        if (!HasArgument(EnableArgument) ||
            !Regex.IsMatch(Application.companyName, @"\ASC[0-9a-f]{9}\z"))
            return null;

        emit("warp.enabled", "transport=loopback-http,local-file");
        return new DebugWarp(run, emit);
    }

    internal static bool HasArgument(string argument) => TestRuntime.HasArgument(argument);

    internal void Tick(GameManager? manager, HeroController? hero, int? slot, int visit, string scene, bool ready)
    {
        if (scene != "Menu_Title") menuReady = false;
        if (!menuReady && scene == "Menu_Title" && manager != null && manager.GameState == GameState.MAIN_MENU &&
            !manager.IsInSceneTransition && Platform.Current != null)
        {
            menuReady = true;
            emit("debug.menuReady", "");
        }
        ObserveCommands(slot, ready);
        faultInjector?.Tick();
        if (bossExit != null && bossExit.Finished) StopBossExit();
        if (encounterWalk is { Finished: true }) StopEncounterWalk();
        ObserveInputRoute(hero, slot, visit, scene, ready);
        ObserveWait(manager, hero, slot, visit, scene, ready);
        ObserveCombatAttacks(hero, slot, visit, ready);
        if (entryAttack is { } first && visit != first.SourceVisit && slot == first.Slot && scene == first.Scene &&
            ready && hero != null && hero.CanAttack())
        {
            entryAttack = null;
            try
            {
                var enemy = DebugCombatProbe.FindEnemy(first.Path, includeInactive: false);
                if (enemy == null || enemy.isDead || enemy.IsInvincible)
                    throw new InvalidOperationException("Entry attack target is unavailable on the first attackable frame.");
                var (anchor, dx, dy) = DebugCombatProbe.ComputeApproach(enemy, 0);
                emit("combat.entryAttack", $"enemy=\"{first.Path}\" hp={enemy.hp}");
                DebugCombatProbe.Attack(hero, enemy, dx, dy, anchor);
            }
            catch (Exception error) { emit("combat.entryAttackError", error.GetBaseException().Message); }
        }
        if ((loading.HasValue || (openingSkipVisit == visit && Time.realtimeSinceStartup < openingSkipDeadline)) &&
            scene == "Opening_Sequence" && manager?.GameState == GameState.CUTSCENE && Time.realtimeSinceStartup >= nextOpeningSkip)
        {
            nextOpeningSkip = Time.realtimeSinceStartup + 2;
            manager.SkipCutscene();
        }
        if (pending != null)
        {
            if (ready && visit != pending.SourceVisit && hero != null)
            {
                var entry = hero.sceneEntryGate;
                string actualGate = entry != null ? entry.name : "";
                var position = hero.transform.position;
                ClearCutsceneCameraEffects(manager, stopTutIntro: false);
                string details = FormattableString.Invariant($"actualScene=\"{scene}\" actualGate=\"{actualGate}\" x={position.x:F3} y={position.y:F3} facingRight={hero.cState.facingRight.ToString().ToLowerInvariant()}");
                bool matched = scene == pending.Scene && actualGate == pending.Gate && slot == pending.Slot &&
                               entry != null && entry.gameObject.scene.handle == UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
                Result(pending.Id, matched ? "arrived" : "wrongDestination", details);
                pending = null;
                StopBossExit();
                StopEncounterWalk();
            }
            else if (Time.realtimeSinceStartup >= pending.Deadline)
            {
                Result(pending.Id, "arrivalTimeout", $"target=\"{pending.Scene}\" gate=\"{pending.Gate}\"");
                pending = null;
                StopBossExit();
                StopEncounterWalk();
            }
        }

        if (nativeProfile is { Finished: true } profile)
        {
            var report = profile.Report();
            profile.Dispose(); nativeProfile = null;
            WriteStateResult(profile.RequestId, "nativeProfile", report);
        }
        DrainRpc(manager, hero, slot, visit, scene, ready);

        string[]? request = ReadRequest();
        if (request == null)
            return;

        if ((request.Length < 6 || request.Length > 7) || !Guid.TryParseExact(request[1], "N", out _) ||
            !ValidName(request[2]) || (request[3].Length > 0 && !(request[2] == "@room-chat" ? ValidChat(request[3]) : ValidName(request[3]))) ||
            (request[4].Length > 0 && !ValidName(request[4])) ||
            !int.TryParse(request[5], NumberStyles.None, CultureInfo.InvariantCulture, out int requiredSlot))
        {
            emit("warp.invalidRequest", "reason=invalidFields");
            return;
        }

        string id = request[1];
        string target = request[2];
        string gate = request[3];
        string requiredScene = request[4];
        if (request[0] != run)
        {
            Result(id, "staleRun");
            return;
        }

        string? extraPayload = request.Length == 7 ? request[6] : null;
        DispatchLegacyCommand(id, target, gate, requiredScene, requiredSlot, extraPayload, manager, hero, slot, visit, scene, ready);
    }

    private void DrainRpc(GameManager? manager, HeroController? hero, int? slot, int visit, string scene, bool ready)
    {
        if (rpcServer == null) return;
        int processed = 0;
        while (processed < 8 && rpcServer.TryDequeue(out var rpc))
        {
            processed++;
            pendingRpc[rpc.Id] = rpc;
            try
            {
                HandleRpc(rpc, manager, hero, slot, visit, scene, ready);
            }
            catch (Exception error)
            {
                var cause = error.GetBaseException();
                WriteStateResult(rpc.Id, "rpcError", new JObject
                {
                    ["method"] = rpc.Method,
                    ["error"] = cause.Message,
                    ["type"] = cause.GetType().Name
                });
            }
        }
    }

    private void HandleRpc(RpcRequest rpc, GameManager? manager, HeroController? hero, int? slot, int visit, string scene, bool ready)
    {
        string id = rpc.Id;
        var p = rpc.Params;
        switch (rpc.Method)
        {
            case "debug.capabilities":
                WriteStateResult(id, "capabilities", DebugSceneQuery.Capabilities(run, rpcServer?.Port ?? 0));
                return;
#if WITH_SSMP
            case "debug.syncTrace":
                if (p["enabled"] != null) PerformanceTrace.Configure(p.Value<bool>("enabled"), 100);
                var traceResult = Room.RoomPlugin.Client?.ReceiveInventory() ?? new JObject();
                if (p.Value<bool?>("export") == true)
                {
                    string tracePath = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "SilkConnect-sync-trace.csv");
                    if (!PerformanceTrace.Export(tracePath, out string failure)) throw new InvalidOperationException(failure);
                    traceResult["path"] = tracePath;
                }
                WriteStateResult(id, "syncTrace", traceResult);
                return;
            case "combat.sceneIndexCheck":
                WriteStateResult(id, "sceneIndexCheck", DebugSceneIndex.Check());
                return;
            case "combat.nativeCheckpoint":
                var checkpointPath = p.Value<string>("path") ?? throw new ArgumentException("path is required.");
                var checkpointRoot = Combat.CombatSceneObjects.Roots().SelectMany(root => root.GetComponentsInChildren<Transform>(true))
                    .Single(item => Combat.CombatSceneObjects.PathOf(item) == checkpointPath);
                WriteStateResult(id, "nativeCheckpoint", new JObject
                {
                    ["native"] = Combat.NativeFsmCheckpoint.Capture(checkpointRoot),
                    ["components"] = new JArray(checkpointRoot.GetComponents<Component>().Where(item => item != null).Select(item => item.GetType().FullName)),
                    ["bodies"] = new JArray(checkpointRoot.GetComponentsInChildren<Rigidbody2D>(true).Select(body => new JObject
                    { ["path"] = Combat.CombatSceneObjects.PathOf(body.transform), ["type"] = body.bodyType.ToString(), ["gravity"] = body.gravityScale,
                      ["vx"] = body.linearVelocity.x, ["vy"] = body.linearVelocity.y, ["simulated"] = body.simulated }))
                });
                return;
#endif
            case "debug.nativeProfile":
                nativeProfile?.Dispose(); nativeProfile = null;
                nativeProfile = new DebugNativeProfile(id, p.Value<float?>("seconds") ?? 3f, p.Value<bool>("suspendRender"), p.Value<bool>("pluginsOnly"));
                return;
#if WITH_SSMP
            case "debug.shrinePresentation":
                if (p.Value<bool>("stop"))
                {
                    var report = shrinePresentation?.Report() ?? new JObject();
                    shrinePresentation?.Dispose(); shrinePresentation = null;
        motionTrace?.Stop("shutdown"); motionTrace = null;
        roomEventTrace?.Stop(); roomEventTrace = null;
                    WriteStateResult(id, "shrinePresentation", report);
                }
                else
                {
                    shrinePresentation?.Dispose();
                    bool song04 = p.Value<bool>("song04");
                    string prefix = song04 ? "song04-" : "shrine-";
                    shrinePresentation = new DebugShrinePresentation(Path.Combine(screenshotDirectory, prefix + Guid.NewGuid().ToString("N")),
                        song04, p.Value<bool>("verticalWarnings"));
                    WriteStateResult(id, "shrinePresentation", new JObject { ["started"] = true });
                }
                return;
            case "debug.roomEventTrace":
                if (p.Value<bool?>("stop") == true)
                {
                    var trace = roomEventTrace;
                    roomEventTrace = null;
                    if (trace == null) { WriteStateResult(id, "roomEventTrace", new JObject()); return; }
                    string tracePath = Path.Combine(screenshotDirectory, "room-events-" + Guid.NewGuid().ToString("N") + ".json");
                    File.WriteAllText(tracePath, new JObject { ["roomEventTrace"] = trace.Export() }.ToString(Formatting.None));
                    WriteStateResult(id, "roomEventTrace", new JObject { ["path"] = tracePath });
                }
                else
                {
                    roomEventTrace?.Stop();
                    roomEventTrace = Room.RoomEventTrace.Start();
                    WriteStateResult(id, "roomEventTrace", new JObject { ["started"] = true });
                }
                return;
            case "debug.motion":
                if (p.Value<bool?>("stop") == true)
                { WriteStateResult(id, "motionTrace", motionTrace?.Save(screenshotDirectory) ?? new JObject()); motionTrace = null; }
                else
                {
                    motionTrace?.Stop("replaced");
                    motionTrace = new DebugMotionTrace(p);
                    WriteStateResult(id, "motionTrace", new JObject { ["started"] = true });
                }
                return;
#endif
            case "scene.query":
                WriteStateResult(id, "sceneQuery", DebugSceneQuery.Query(p, manager, hero, slot, visit, scene, ready));
                return;
            case "combat.hitOptions":
                if (p.Value<bool?>("clear") == true)
                {
                    hitOptions?.Dispose(); hitOptions = null;
                    WriteStateResult(id, "hitOptions", new JObject { ["cleared"] = true });
                }
                else if (p.Value<bool?>("status") == true)
                    WriteStateResult(id, "hitOptions", hitOptions?.Status() ?? new JObject());
                else
                {
                    hitOptions?.Dispose(); hitOptions = null;
                    hitOptions = new DebugHitOptions(p);
                    WriteStateResult(id, "hitOptions", hitOptions.Status());
                }
                return;
            case "fsm.act":
                if (!silent || (!TestRuntime.IsRoomTest && !TestRuntime.IsDebugWarp))
                {
                    Result(id, "fsmActUnavailable");
                    return;
                }
                WriteStateResult(id, "fsmAct", DebugSceneQuery.FsmAct(p));
                return;
            case "wait.until":
                if (activeWait != null)
                {
                    Result(id, "busy");
                    return;
                }
                activeWait = new DebugWait(id, p);
                ObserveWait(manager, hero, slot, visit, scene, ready);
                return;
            case "input.route":
            {
                if (!ready || !silent || manager == null || hero == null || pending != null || inputRoute != null)
                {
                    Result(id, "inputRouteUnavailable");
                    return;
                }
                string? reqScene = p.Value<string>("scene");
                if (!string.IsNullOrEmpty(reqScene) && reqScene != scene)
                {
                    Result(id, "sourceMismatch", $"expectedScene=\"{reqScene}\" actualScene=\"{scene}\"");
                    return;
                }
                var steps = p["steps"] as JArray ?? throw new ArgumentException("Missing 'steps' array.");
                inputRoute = new DebugInputRoute(manager, hero, steps, id, scene, visit,
                    traceDoubleJumpFx: p.Value<bool>("traceDoubleJumpFx"), traversal: p["traversal"] as JObject,
                    skinShots: TestRuntime.IsRoomTest && p.Value<bool>("traceSkin") ? screenshotDirectory : null,
                    uiRoute: TestRuntime.IsRoomTest && p.Value<bool>("uiRoute"),
                    mapShots: TestRuntime.IsRoomTest && p.Value<bool>("traceMap") ? screenshotDirectory : null);
                emit("input.route", $"request={id} scene=\"{scene}\" visit={visit}");
                return;
            }
#if WITH_SSMP
            case "combat.armEntryAttack":
                string destination = p.Value<string>("scene") ?? "";
                string enemyPath = p.Value<string>("path") ?? "";
                if (!silent || !ready || !slot.HasValue || !TestRuntime.IsRoomTest || pending != null ||
                    entryAttack != null || destination == scene || !ValidName(destination) || !ValidName(enemyPath))
                {
                    Result(id, "combatUnavailable");
                    return;
                }
                combatProbe ??= new DebugCombatProbe(details => emit("combat.damage", details));
                entryAttack = (destination, enemyPath, slot.Value, visit);
                Result(id, "combatAttack");
                return;
            case "combat.healthAction":
                if (!silent || !ready || hero == null || !TestRuntime.IsRoomTest)
                {
                    Result(id, "combatUnavailable");
                    return;
                }
                combatProbe ??= new DebugCombatProbe(details => emit("combat.damage", details));
                string healthAction = p.Value<string>("action") ?? "read";
                int nativeHp = p.Value<int>("value");
                string? healthPath = p.Value<string>("path");
                WriteStateResult(id, "healthAction", healthPath == null
                    ? DebugCombatProbe.GloomflyHealthAction(healthAction, nativeHp, hero)
                    : DebugCombatProbe.LibraryHealthAction(healthPath, healthAction, nativeHp, hero));
                return;
            case "combat.collectorExtraDamage":
                if (!silent || !ready || hero == null || !TestRuntime.IsRoomTest)
                {
                    Result(id, "combatUnavailable");
                    return;
                }
                WriteStateResult(id, "collectorExtraDamage", DebugCombatProbe.ApplyCollectorExtraDamage(
                    p.Value<string>("source") ?? "", p.Value<int>("damage"), hero));
                return;
#endif
            case "fault.inject":
                if (!silent || faultInjector == null) { Result(id, "faultUnavailable"); return; }
                WriteStateResult(id, "faultStatus", faultInjector.Inject(p));
                return;
            case "fault.clear":
                if (!silent || faultInjector == null) { Result(id, "faultUnavailable"); return; }
                WriteStateResult(id, "faultStatus", faultInjector.Clear(p.Value<string>("target")));
                return;
            case "fault.status":
                if (faultInjector == null) { Result(id, "faultUnavailable"); return; }
                WriteStateResult(id, "faultStatus", faultInjector.Status());
                return;
            case "session.reset":
                WriteStateResult(id, "sessionReset", ResetSession(manager, ready));
                return;
            case "screenshot":
                Capture(id, returnBinary: p.Value<bool>("returnBinary"), windowFrame: p.Value<bool>("windowFrame"));
                return;
            case "legacy":
            {
                string target = p.Value<string>("target") ?? "";
                string gate = p.Value<string>("argument") ?? "";
                string fromScene = p.Value<string>("fromScene") ?? "";
                int reqSlot = p.Value<int?>("slot") ?? 0;
                string? payload = p.Value<string>("payload");
                if (!ValidName(target) || (gate.Length > 0 && !(target == "@room-chat" ? ValidChat(gate) : ValidName(gate))) ||
                    (fromScene.Length > 0 && !ValidName(fromScene)))
                {
                    Result(id, "invalidFields");
                    return;
                }
                DispatchLegacyCommand(id, target, gate, fromScene, reqSlot, payload, manager, hero, slot, visit, scene, ready);
                return;
            }
            default:
                WriteStateResult(id, "unknownMethod", new JObject { ["method"] = rpc.Method });
                return;
        }
    }

    private JObject ResetSession(GameManager? manager, bool ready)
    {
#if WITH_SSMP
        shrinePresentation?.Dispose(); shrinePresentation = null;
        motionTrace?.Stop("shutdown"); motionTrace = null;
        roomEventTrace?.Stop(); roomEventTrace = null;
#endif
        StopAbilityProbe();
        StopCombatProbe();
        StopInputRoute();
        activeWait = null;
        pending = null;
        ClearDebugState();
        faultInjector?.Clear("all");

        bool clearedInvincible = false;
        if (PlayerData.instance != null && PlayerData.instance.isInvincible)
        {
            PlayerData.instance.isInvincible = false;
            clearedInvincible = true;
        }

        bool unpaused = false;
        if (manager != null && manager.isPaused)
        {
            manager.isPaused = false;
            Time.timeScale = 1f;
            unpaused = true;
        }
        ClearCutsceneCameraEffects(manager, stopTutIntro: false);

        bool leftRoom = false, stoppedServer = false;
#if WITH_SSMP
        if (Room.RoomPlugin.Client?.Api is { } clientApi && clientApi.NetClient.IsConnected)
        {
            clientApi.ClientManager.Disconnect();
            leftRoom = true;
        }
        if (Room.RoomPlugin.Server?.Api is { } serverApi && serverApi.NetServer.IsStarted)
        {
            Room.RoomSmokeDriver.Handle("@room-stop", "", ready);
            stoppedServer = true;
        }
#endif
        bool returningToTitle = false;
        if (manager != null && manager.GameState != GameState.MAIN_MENU && !manager.IsInSceneTransition)
        {
            manager.ReturnToMainMenuNoSave();
            returningToTitle = true;
        }

        emit("session.reset", $"leftRoom={leftRoom} stoppedServer={stoppedServer} returningToTitle={returningToTitle}");
        return new JObject
        {
            ["clearedInvincible"] = clearedInvincible,
            ["unpaused"] = unpaused,
            ["leftRoom"] = leftRoom,
            ["stoppedServer"] = stoppedServer,
            ["returningToTitle"] = returningToTitle,
            ["menuReady"] = menuReady
        };
    }

    private void DispatchLegacyCommand(string id, string target, string gate, string requiredScene, int requiredSlot,
        string? extraPayload, GameManager? manager, HeroController? hero, int? slot, int visit, string scene, bool ready)
    {
        if (target == "@reset-session" && silent)
        {
            WriteStateResult(id, "sessionReset", ResetSession(manager, ready));
            return;
        }

#if WITH_SSMP
        if (target == "@native-ui" && silent && (menuReady || ready) && HasArgument("--silkconnect-room-test"))
        {
            try { WriteStateResult(id, "nativeUi", menuReady && gate == "nameplates" ? Room.NameplateProbe.Run() : Room.NativeMenuProbe.Run(gate)); }
            catch (Exception error) { WriteStateResult(id, "nativeUiError", new JObject { ["error"] = error.GetBaseException().ToString() }); }
            return;
        }
        if (target == "@rescue-wipe-fixture" && silent && ready && slot == requiredSlot &&
            HasArgument("--silkconnect-room-test"))
        {
            WriteStateResult(id, "rescueWipeFixture", Room.RoomSmokeDriver.RescueWipeFixture(scene, gate));
            return;
        }
        if (target == "@beastling-call-fixture" && silent && ready && slot == requiredSlot && scene == "Tut_02" &&
            HasArgument("--silkconnect-room-test") && requiredSlot is 1 or 2)
        {
            WriteStateResult(id, "beastlingFixture", Room.RoomSmokeDriver.PrepareBeastlingCall(requiredSlot, gate == "check"));
            return;
        }
        if (target == "@guest-interaction" && silent && ready && slot == requiredSlot && requiredSlot is 1 or 2 &&
            scene == requiredScene && HasArgument("--silkconnect-room-test"))
        {
            WriteStateResult(id, "guestInteraction", Room.GuestInteractionProbe.Run(scene, gate));
            return;
        }
        if (target == "@fsm-registry-fixture" && silent && ready && slot == requiredSlot && HasArgument("--silkconnect-room-test"))
        {
            WriteStateResult(id, "fsmRegistryFixture", Room.RoomSmokeDriver.CheckFsmRegistry());
            return;
        }
        if ((target is "@camera-check-fixture" or "@camera-teardown-fixture") && silent && ready &&
            slot == requiredSlot && scene == "Coral_32" && HasArgument("--silkconnect-room-test"))
        {
            WriteStateResult(id, "cameraFixture", target == "@camera-check-fixture"
                ? Room.RoomSmokeDriver.CheckCameraBindings() : Room.RoomSmokeDriver.PrepareCameraTeardown());
            return;
        }
        if (target == "@test-status" && silent && HasArgument("--silkconnect-room-test"))
        {
            var client = Room.RoomPlugin.Client;
            WriteStateResult(id, "testStatus", new JObject
            {
                ["scene"] = scene,
                ["slot"] = slot,
                ["visit"] = visit,
                ["ready"] = ready,
                ["menuReady"] = menuReady && manager != null && !manager.IsInSceneTransition,
                ["connected"] = client?.Api?.NetClient.IsConnected == true,
                ["roomReady"] = client?.IsConnected == true,
                ["hosting"] = Room.RoomPlugin.Server?.Api?.NetServer.IsStarted == true
            });
            return;
        }
        if (target.StartsWith("@room-", StringComparison.Ordinal))
        {
            try
            {
                bool roomTest = HasArgument("--silkconnect-room-test");
                if (roomTest && silent && menuReady && target.StartsWith("@room-join-", StringComparison.Ordinal) &&
                    Room.RoomSmokeDriver.JoinProbe(target.Substring("@room-".Length), gate, requiredSlot) is { } joinState)
                {
                    WriteStateResult(id, "roomJoin", joinState);
                    return;
                }
                if (roomTest && silent && target.StartsWith("@room-hud", StringComparison.Ordinal) &&
                    Room.RoomSmokeDriver.HudProbe(target.Substring("@room-".Length), ready) is { } hudState)
                {
                    WriteStateResult(id, "roomHud", hudState);
                    return;
                }
                if (roomTest && silent && ready && hero != null && (target is "@room-pose" or "@room-pose-step") &&
                    Room.RoomSmokeDriver.PoseProbe(target, hero) is { } poseState)
                {
                    WriteStateResult(id, "roomPose", poseState);
                    return;
                }
                if (roomTest && silent && ready && slot == requiredSlot && scene == "Tut_02" &&
                    target == "@room-tp-control-fixture" && hero != null && hero.CanInput())
                {
                    hero.RelinquishControl();
                    hero.StopAnimationControl();
                    hero.AffectedByGravity(false);
                    hero.SetLockStates(GlobalEnums.HeroLockStates.All);
                    hero.cState.transitioning = true;
                    hero.transitionState = GlobalEnums.HeroTransitionState.EXITING_SCENE;
                    Result(id, "roomAccepted");
                    return;
                }
                if (roomTest && silent && ready && slot == requiredSlot && target == "@room-projectiles" &&
                    Room.RoomPlugin.Client?.ProbeProjectiles() is { } projectileState)
                {
                    WriteStateResult(id, "roomProjectiles", projectileState);
                    return;
                }
                bool accepted = roomTest && (target != "@room-progress-interrupt-after-write" ||
                    silent && slot == requiredSlot) && Room.RoomSmokeDriver.Handle(target, gate, ready);
                Result(id, accepted ? "roomAccepted" : "roomUnavailable");
            }
            catch (Exception error)
            {
                WriteStateResult(id, "roomError", new JObject { ["error"] = error.GetBaseException().ToString() });
            }
            return;
        }
#endif
#if WITH_SSMP
        if (target is "@progress-unlocks" or "@progress-unlock-grant" or "@progress-dock-key" or "@progress-dock-key-grant" or "@progress-dock-key-open" or "@progress-soar" or "@progress-soar-grant" or "@progress-soar-sit" or "@progress-soar-travel" or "@progress-soar-skip-dive-film" or "@progress-gated-abilities" or "@progress-clawline-grant" or "@progress-maps" or "@progress-map-open" or "@progress-map-select" or "@progress-map-confirm" or "@progress-map-close" or "@progress-bellways" or "@progress-bellway-open" or "@progress-bellway-confirm" or "@progress-bellway-cancel" or "@progress-benches" or "@progress-bench-open" or "@progress-bench-confirm" or "@progress-bench-cancel" or "@progress-bench-sit" or "@progress-bench-stand" or "@progress-items" or "@progress-local-quest" or "@progress-faydown-approach" or "@progress-popup-claims" or "@progress-popup-deposit-reelbug")
        {
            if (!ready || !silent || manager == null || slot != requiredSlot || pending != null || !HasArgument("--silkconnect-room-test"))
            {
                Result(id, "progressUnavailable");
                return;
            }
            try
            {
                var result = target switch
                {
                    "@progress-unlocks" or "@progress-unlock-grant" => DebugProgressProbe.Unlocks(target == "@progress-unlock-grant"),
                    "@progress-dock-key" or "@progress-dock-key-grant" or "@progress-dock-key-open" => DebugProgressProbe.DivingBellKey(target),
                    "@progress-gated-abilities" or "@progress-clawline-grant" => DebugProgressProbe.GatedAbilities(target == "@progress-clawline-grant"),
                    "@progress-maps" or "@progress-map-open" or "@progress-map-select" or "@progress-map-confirm" or "@progress-map-close" => DebugProgressProbe.Maps(target),
                    "@progress-bellways" or "@progress-bellway-open" or "@progress-bellway-confirm" or "@progress-bellway-cancel" => DebugProgressProbe.Bellways(target),
                    "@progress-benches" or "@progress-bench-open" or "@progress-bench-confirm" or "@progress-bench-cancel" or "@progress-bench-sit" or "@progress-bench-stand" => DebugProgressProbe.Benches(target),
                    "@progress-items" => DebugProgressProbe.SharedItems(),
                    "@progress-popup-claims" => DebugProgressProbe.PopupClaims(gate),
                    "@progress-popup-deposit-reelbug" => DebugProgressProbe.DepositPopupTestReelbug(),
                    "@progress-local-quest" => DebugProgressProbe.LocalQuest(gate),
                    "@progress-faydown-approach" => DebugFaydownProbe.Approach(hero),
                    _ => DebugProgressProbe.SilkSoar(target)
                };
                WriteStateResult(id, "progressProbe", result);
            }
            catch (Exception error)
            {
                WriteStateResult(id, "progressError", new JObject { ["error"] = error.GetBaseException().ToString() });
            }
            return;
        }
        if (target is "@progress-fragments" or "@progress-fragment-pickup" or "@progress-fleas" or "@progress-flea-rescue")
        {
            if (!ready || !silent || manager == null || slot != requiredSlot || pending != null || !HasArgument("--silkconnect-room-test"))
            {
                Result(id, "progressUnavailable");
                return;
            }
            try { WriteStateResult(id, "progressProbe", target is "@progress-fleas" or "@progress-flea-rescue"
                    ? DebugProgressProbe.Fleas(target == "@progress-flea-rescue")
                    : DebugProgressProbe.Fragments(target == "@progress-fragment-pickup")); }
            catch (Exception error)
            {
                WriteStateResult(id, "progressError", new JObject { ["error"] = error.GetBaseException().ToString() });
            }
            return;
        }
        if (target.StartsWith("@progress-gourmand", StringComparison.Ordinal))
        {
            if (!ready || !silent || manager == null || slot != requiredSlot || pending != null || !HasArgument("--silkconnect-room-test"))
            {
                Result(id, "progressUnavailable");
                return;
            }
            try { WriteStateResult(id, "progressProbe", DebugProgressProbe.Gourmand(target)); }
            catch (Exception error)
            {
                WriteStateResult(id, "progressError", new JObject { ["error"] = error.GetBaseException().ToString() });
            }
            return;
        }
#endif
        if (target == "@skip-opening" && silent && HasArgument("--silkconnect-room-test") &&
            manager != null && slot == requiredSlot && scene == "Opening_Sequence" && manager.GameState == GameState.CUTSCENE)
        {
            openingSkipVisit = visit;
            openingSkipDeadline = Time.realtimeSinceStartup + 30;
            nextOpeningSkip = 0;
            Result(id, "skippedOpening");
            return;
        }
        if (target is "@progress" or "@progress-pickup" or "@progress-spend" or "@progress-metal-break" or "@progress-metal-pickup" or "@progress-oil-pickup" or "@progress-locket-pickup" or "@progress-journal" or "@progress-acknowledge-save-failure" or "@return-title")
        {
            if (!ready || manager == null || slot != requiredSlot || pending != null || !HasArgument("--silkconnect-room-test"))
            {
                Result(id, "progressUnavailable");
                return;
            }
            try
            {
                if (target == "@return-title")
                {
                    manager.ReturnToMainMenuNoSave();
                    Result(id, "returningToTitle");
                    return;
                }
                else if (target == "@progress-pickup") DebugProgressProbe.Pickup();
                else if (target == "@progress-metal-break") DebugProgressProbe.OpenMetalDeposit();
                else if (target == "@progress-metal-pickup") DebugProgressProbe.PickupMetal();
                else if (target == "@progress-oil-pickup") DebugProgressProbe.PickupOil();
                else if (target == "@progress-locket-pickup") DebugProgressProbe.PickupLocket();
                else if (target == "@progress-spend") DebugProgressProbe.Spend();
                else if (target == "@progress-journal") PlayerData.instance.SetBool(nameof(PlayerData.hasJournal), true);
                else if (target == "@progress-acknowledge-save-failure") DebugProgressProbe.AcknowledgeSaveFailure();
                WriteStateResult(id, "progressProbe", DebugProgressProbe.Read());
            }
            catch (Exception error)
            {
                WriteStateResult(id, "progressError", new JObject { ["error"] = error.GetBaseException().ToString() });
            }
            return;
        }
        if (target == "@input-route")
        {
            if (!ready || !silent || manager == null || hero == null || slot != requiredSlot || pending != null || inputRoute != null ||
                !HasArgument("--silkconnect-room-test") || string.IsNullOrEmpty(extraPayload) || requiredScene.Length == 0 || scene != requiredScene)
            {
                Result(id, "inputRouteUnavailable");
                return;
            }
            try
            {
                var json = Encoding.UTF8.GetString(Convert.FromBase64String(extraPayload));
                inputRoute = new DebugInputRoute(manager, hero, JArray.Parse(json), id, scene, visit);
                emit("input.route", $"request={id} scene=\"{scene}\" visit={visit}");
            }
            catch (Exception error)
            {
                StopInputRoute();
                WriteStateResult(id, "inputRouteError", new JObject { ["error"] = error.GetBaseException().Message });
            }
            return;
        }
        if (target is "@song04-walk" or "@song04-exit" or "@encounter-walk" or "@encounter-jump-walk")
        {
            if (!ready || !silent || hero == null || slot != requiredSlot || pending != null || !HasArgument("--silkconnect-room-test"))
            {
                Result(id, "combatUnavailable");
                return;
            }
            try
            {
                StopEncounterWalk();
                bool exit = target == "@song04-exit";
                if ((target == "@song04-walk" && scene != "Song_04") ||
                    (exit && (scene != "Song_04" || !PlayerData.instance.song_04_battleCompleted)))
                {
                    Result(id, "songExitUnavailable");
                    return;
                }
                encounterWalk = new DebugEncounterWalk(hero, exit ? "143" : gate, details => emit("combat.songWalk", details), eastExit: exit,
                    jumpAtLedges: target == "@encounter-jump-walk");
                if (exit)
                    pending = new PendingWarp(id, visit, "Song_10", "left1", requiredSlot,
                        Time.realtimeSinceStartup + ArrivalTimeout);
                else Result(id, "combatApproach");
            }
            catch (Exception error)
            {
                WriteStateResult(id, "combatError", new JObject { ["error"] = error.GetBaseException().ToString() });
            }
            return;
        }
        if (target == "@combat-exit-mother")
        {
            if (!ready || hero == null || slot != requiredSlot || pending != null ||
                scene != "Tut_03" || !PlayerData.instance.defeatedMossMother || !HasArgument("--silkconnect-room-test"))
            {
                Result(id, "bossExitUnavailable");
                return;
            }
            try
            {
                bossExit = new DebugBossExit(hero, details => emit("combat.exitInput", details));
                pending = new PendingWarp(id, visit, bossExit.Destination, bossExit.Entry, requiredSlot,
                    Time.realtimeSinceStartup + ArrivalTimeout);
                emit("combat.exitWalk", $"door=\"{bossExit.Door}\"");
            }
            catch (Exception error)
            {
                WriteStateResult(id, "combatError", new JObject { ["error"] = error.GetBaseException().ToString() });
            }
            return;
        }
#if WITH_SSMP
        if (target == "@coral-tower" && ready && silent && hero != null && pending == null && slot == requiredSlot &&
            requiredSlot is 1 or 2 && scene == "Memory_Coral_Tower" && TestRuntime.IsRoomTest)
        {
            try
            {
                combatProbe ??= new DebugCombatProbe(details => emit("combat.damage", details));
                WriteStateResult(id, "coralTower", combatProbe.CoralTower(hero, gate));
            }
            catch (Exception error) { WriteStateResult(id, "combatError", new JObject { ["error"] = error.GetBaseException().Message }); }
            return;
        }
#endif
        if (target == "@encounter-strike")
        {
            bool silkMother = scene == DebugCombatProbe.SilkMotherScene && gate == DebugCombatProbe.SilkMotherPath;
            bool giantPair = DebugCombatProbe.IsGiantConchfly(scene, gate);
            if (!ready || !silent || hero == null || requiredSlot != slot || pending != null || combatAttacks != null ||
                !HasArgument("--silkconnect-room-test") ||
                (scene == "Coral_11" ? !giantPair : Combat.EncounterCatalog.ForScene(scene).Length == 0 && scene != "Bone_05" && !silkMother) ||
                !int.TryParse(requiredScene, NumberStyles.None, CultureInfo.InvariantCulture, out int limit) || limit is < 0 or > 14)
            {
                Result(id, "combatUnavailable");
                return;
            }
            try
            {
                var enemy = DebugCombatProbe.FindEnemy(gate, includeInactive: true);
                if (enemy == null)
                {
#if WITH_SSMP
                    // A wide native slash can already have retired the next target in a clear sequence.
                    if (limit == 0 && Combat.BattleEncounter.ProbeWasDefeated(gate))
                    {
                        WriteStateResult(id, "combatAttack", new JObject
                        {
                            ["target"] = gate, ["sent"] = 0, ["hp"] = 0,
                            ["defeated"] = true, ["alreadyDefeated"] = true
                        });
                        return;
                    }
#endif
                    throw new ArgumentException($"Unknown enemy path: {gate}");
                }
                combatProbe ??= new DebugCombatProbe(details => emit("combat.damage", details));
                int initialMisses = 0;
                int enemyId = enemy.GetInstanceID();
                if (limit == 1 && enemyId == lastSingleEnemyId && enemy.hp == lastSingleEnemyHp)
                    initialMisses = ++lastSingleMisses;
                else
                {
                    lastSingleEnemyId = enemyId;
                    lastSingleEnemyHp = enemy.hp;
                    lastSingleMisses = 0;
                }
                combatAttacks = new PendingCombatAttacks(id, visit, requiredSlot, limit, enemy)
                {
                    Misses = initialMisses,
                    AwaitNativeDeath = silkMother,
                    GiantConchflyPair = giantPair,
                    GuardCoralDriller = giantPair || (scene == "Coral_27" && gate == "Battle Scene[0]/Wave 1[0]/Coral Conch Driller Giant Solo[0]")
                };
            }
            catch (Exception error)
            {
                WriteStateResult(id, "combatError", new JObject { ["error"] = error.GetBaseException().Message });
            }
            return;
        }
        if (target is "@combat" or "@combat-clash" or "@combat-attack" or "@combat-approach-cocoon" or "@combat-approach-mother" or "@combat-approach-library" or "@combat-approach-moorwing" or "@combat-approach-blue-angel" or "@combat-approach-blue-whale" or "@combat-approach-blueblood" or "@combat-approach-phantom" or "@combat-approach-giant-gull" or "@combat-approach-armada" or "@combat-approach-fort-hulk" or "@combat-approach-bone18" or "@combat-approach-slab-battle" or "@combat-place-kelp-pirate-crew" or "@combat-approach-fourth-chorus" or "@combat-approach-carmelita" or "@combat-approach-silk-mother" or "@combat-challenge-silk-mother" or "@combat-spike-offline-fly" or "@combat-spine")
        {
            if (!ready || hero == null || slot != requiredSlot || pending != null)
            {
                Result(id, "combatUnavailable");
                return;
            }
            try
            {
                combatProbe ??= new DebugCombatProbe(details => emit("combat.damage", details));
                if (target == "@combat-attack")
                {
                    if (scene == "Bay_Cave_10" && gate == DebugCombatProbe.BlueAngelPath && HasArgument("--silkconnect-room-test"))
                        WriteStateResult(id, "combatAttack", new JObject { ["sent"] = DebugCombatProbe.TryBlueAngelAttack(hero) });
                    else if (silent && TestRuntime.IsRoomTest && scene == Combat.NativeBossCatalog.WhaleScene && gate == Combat.NativeBossCatalog.WhaleHead)
                        WriteStateResult(id, "combatAttack", new JObject { ["sent"] = DebugCombatProbe.TryBlueWhaleAttack(hero) });
                    else
                    {
                        DebugCombatProbe.Attack(hero, gate);
                        Result(id, "combatAttack");
                    }
                }
                else if (target == "@combat-spine")
                    WriteStateResult(id, "combatSpine", DebugCombatProbe.ProbeSpine(hero, gate));
                else if (target == "@combat-spike-offline-fly")
                {
                    DebugCombatProbe.SpikeOfflineGloomfly();
                    Result(id, "combatAttack");
                }
                else if (target == "@combat-approach-cocoon")
                {
                    DebugCombatProbe.ApproachCocoon(hero);
                    Result(id, "combatApproach");
                }
                else if (target == "@combat-approach-library")
                {
                    DebugCombatProbe.ApproachLibrary(hero);
                    Result(id, "combatApproach");
                }
                else if (target == "@combat-approach-moorwing")
                {
                    DebugCombatProbe.ApproachMoorwing(hero);
                    Result(id, "combatApproach");
                }
                else if (target == "@combat-approach-blue-angel")
                    WriteStateResult(id, "combatApproach", DebugCombatProbe.ApproachBlueAngel(hero));
                else if (target == "@combat-approach-blue-whale" && silent)
                    WriteStateResult(id, "combatApproach", gate == "escape"
                        ? DebugCombatProbe.StageBlueWhaleEscape(hero) : DebugCombatProbe.ApproachBlueWhale(hero));
                else if (target == "@combat-approach-blueblood" && silent)
                    WriteStateResult(id, "combatApproach", DebugCombatProbe.ApproachBlueblood(hero));
                else if (target == "@combat-clash" && silent && TestRuntime.IsRoomTest)
                    WriteStateResult(id, "combatClash", DebugCombatProbe.Clash(hero, gate));
                else if (target == "@combat-approach-phantom" && silent)
                    WriteStateResult(id, "combatApproach", DebugCombatProbe.ApproachPhantom(hero));
                else if (target == "@combat-approach-giant-gull" && silent)
                    WriteStateResult(id, "combatApproach", DebugCombatProbe.ApproachGiantGull(hero));
                else if (target == "@combat-approach-armada" && silent)
                    WriteStateResult(id, "combatApproach", DebugCombatProbe.ApproachBayArmada(hero, gate));
                else if (target == "@combat-approach-bone18" && silent)
                    WriteStateResult(id, "combatApproach", DebugCombatProbe.ApproachBone18(hero));
                else if (target == "@combat-approach-slab-battle" && silent)
                    WriteStateResult(id, "combatApproach", DebugCombatProbe.ApproachSlabCloakedBattle(hero));
                else if (target == "@combat-approach-fort-hulk" && silent)
                    WriteStateResult(id, "combatApproach", DebugCombatProbe.ApproachFortHulk(hero));
                else if (target == "@combat-place-kelp-pirate-crew" && silent)
                    WriteStateResult(id, "combatApproach", DebugCombatProbe.PlaceKelpPirateCrew(hero, gate));
                else if (target == "@combat-approach-fourth-chorus" && silent)
                    WriteStateResult(id, "combatApproach", DebugCombatProbe.ApproachFourthChorus(hero, gate));
                else if (target == "@combat-approach-carmelita" && silent)
                    WriteStateResult(id, "combatApproach", DebugCombatProbe.ApproachCarmelita(hero));
                else if (target == "@combat-approach-silk-mother")
                {
                    DebugCombatProbe.ApproachSilkMother(hero);
                    Result(id, "combatApproach");
                }
                else if (target == "@combat-challenge-silk-mother")
                    WriteStateResult(id, "combatApproach", DebugCombatProbe.ChallengeSilkMother(hero));
                else if (target == "@combat-approach-mother")
                {
                    DebugCombatProbe.ApproachMother(hero);
                    Result(id, "combatApproach");
                }
                else WriteStateResult(id, "combatInventory", DebugCombatProbe.Inventory());
            }
            catch (Exception error)
            {
                WriteStateResult(id, "combatError", new JObject { ["error"] = error.GetBaseException().ToString() });
            }
            return;
        }
        if (abilityProbe.HasValue && target != "@quit")
        {
            Result(id, "busy");
            return;
        }
        if (target == "@probe-abilities")
        {
            if (!silent || !ready || hero == null || slot != requiredSlot || pending != null)
            {
                Result(id, "abilityProbeUnavailable");
                return;
            }
            try { abilityProbe = (id, new DebugAbilityProbe(hero), visit, requiredSlot); }
            catch (Exception error)
            {
                WriteStateResult(id, "abilityProbeFailed", new JObject { ["error"] = error.GetBaseException().Message });
            }
            return;
        }
        if (target is "@state" or "@verify-state" or "@catalog" or "@inventory")
        {
            if (!ready || hero == null || manager == null || slot != requiredSlot ||
                manager.GameState != GameState.PLAYING || pending != null)
            {
                Result(id, "stateSourceUnavailable");
                return;
            }
            try
            {
                if (target == "@state")
                {
                    if (string.IsNullOrEmpty(extraPayload)) throw new ArgumentException("Missing state JSON.");
                    var json = Encoding.UTF8.GetString(Convert.FromBase64String(extraPayload));
                    var config = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                    var plan = new DebugState(config, hero); // Preflight all IDs and parameters before changing state.
                    ClearDebugState();
                    try { plan.Apply(); }
                    catch { plan.RestoreRoomInvincibility(); throw; }
                    debugState = plan;
                    debugStateSlot = slot;
                    if (PlayerData.instance != null && PlayerData.instance.bindCutscenePlayed)
                        ClearCutsceneCameraEffects(manager, stopTutIntro: scene == "Tut_01");
                }
                if (target is "@state" or "@verify-state")
                {
                    if (debugState == null || debugStateSlot != slot) throw new ArgumentException("No applied state for the active slot.");
                    var data = debugState.Readback(out var mismatches);
                    data["mismatches"] = new JArray(mismatches);
                    data["scene"] = scene;
                    data["slot"] = slot;
                    WriteStateResult(id, mismatches.Length == 0 ? "stateVerified" : "stateMismatch", data);
                }
                else
                {
                    var data = target == "@catalog" ? DebugState.Catalog() : DebugState.Inventory();
                    data["scene"] = scene;
                    data["slot"] = slot;
                    WriteStateResult(id, target == "@catalog" ? "catalog" : "inventory", data);
                }
            }
            catch (Exception error)
            {
                var cause = error.GetBaseException();
                WriteStateResult(id, cause is ArgumentException or JsonException or FormatException ? "invalidState" : "stateError",
                    new JObject { ["error"] = cause.Message, ["scene"] = scene });
                if (cause is not (ArgumentException or JsonException or FormatException)) Debug.LogException(error);
            }
            return;
        }
        if (target == "@screenshot")
        {
            Capture(id);
            return;
        }
        if (target == "@load" || target == "@new")
        {
            ClearDebugState();
            LoadSlot(id, manager, scene, requiredSlot, target == "@new");
            return;
        }
        if (target == "@save")
        {
            if (!ready || manager == null || !slot.HasValue || manager.GameState != GameState.PLAYING)
                Result(id, "heroNotReady");
            else
                manager.SaveGame(saved => Result(id, saved ? "saved" : "saveFailed"));
            return;
        }
        if (target == "@quit")
        {
            StopAbilityProbe();
            StopCombatProbe();
            StopInputRoute();
            activeWait = null;
            Result(id, "quitting");
            Application.Quit();
            return;
        }

        var map = SceneTeleportMap.GetTeleportMap();
        if (map == null)
        {
            Result(id, "mapUnavailable");
            return;
        }
        if (!map.TryGetValue(target, out var destination))
        {
            Result(id, "unknownScene", $"target=\"{target}\"");
            return;
        }

        string gates = $"gates=\"{string.Join(", ", destination.TransitionGates.OrderBy(name => name, StringComparer.Ordinal))}\"";
        if (gate.Length == 0)
        {
            Result(id, "listed", $"target=\"{target}\" {gates}");
            return;
        }
        if (!destination.TransitionGates.Contains(gate))
        {
            Result(id, "unknownGate", $"target=\"{target}\" gate=\"{gate}\" {gates}");
            return;
        }
        if (pending != null)
        {
            Result(id, "busy");
            return;
        }
        if (!ready || manager == null || hero == null || !slot.HasValue || manager.GameState != GameState.PLAYING || hero.IsPaused())
        {
            Result(id, "heroNotReady");
            return;
        }
        if ((requiredScene.Length > 0 && scene != requiredScene) || (requiredSlot > 0 && slot != requiredSlot))
        {
            Result(id, "sourceMismatch", $"expectedScene=\"{requiredScene}\" expectedSlot={requiredSlot}");
            return;
        }
        if (scene == target)
        {
            Result(id, "alreadyInScene");
            return;
        }

        pending = new PendingWarp(id, visit, target, gate, slot.Value, Time.realtimeSinceStartup + ArrivalTimeout);
        try
        {
            ClearCutsceneCameraEffects(manager, stopTutIntro: scene == "Tut_01");
            hero.RecordLeaveSceneCState();
            if (HasArgument("--silkconnect-quickwarp"))
            {
                var warp = FindQuickWarp();
                if (warp == null)
                {
                    pending = null;
                    StopBossExit();
                    StopEncounterWalk();
                    Result(id, "quickWarpUnavailable");
                    return;
                }

                emit("warp.begin", $"request={id} target=\"{target}\" gate=\"{gate}\" backend=QuickWarp");
                warp.Invoke(null, new object[] { target, gate });
            }
            else
            {
                var load = new GameManager.SceneLoadInfo
                {
                    SceneName = target,
                    EntryGateName = gate,
                    WaitForSceneTransitionCameraFade = true
                };
                emit("warp.begin", $"request={id} target=\"{target}\" gate=\"{gate}\" backend=native transition={load.TransitionID}");
                manager.BeginSceneTransition(load);
            }
        }
        catch (Exception exception)
        {
            pending = null;
            Result(id, "nativeError", $"type={exception.GetBaseException().GetType().Name}");
            Debug.LogException(exception);
        }
    }

    private static void ClearCutsceneCameraEffects(GameManager? manager, bool stopTutIntro)
    {
        if (stopTutIntro)
        {
            try
            {
                var intro = GameObject.Find("Tutorial Intro Cutscene");
                if (intro != null && intro.activeSelf)
                    intro.SetActive(false);
            }
            catch { }
        }
        try
        {
            CameraBlurPlane.Spacing = 0f;
            CameraBlurPlane.Vibrancy = 0f;
            CameraBlurPlane.MaskLerp = 0f;
        }
        catch { }
        try
        {
            if (GameCameras.SilentInstance?.forceCameraAspect is { } aspect)
            {
                aspect.SetFovOffset(0f, 0f, null);
                aspect.SetExtraFovOffset(0f);
            }
        }
        catch { }
        try
        {
            if (manager == null || !manager.isPaused)
                AudioListener.pause = false;
        }
        catch { }
    }

    private static MethodInfo? FindQuickWarp()
    {
        if (!Chainloader.PluginInfos.TryGetValue("io.github.hk-speedrunning.quickwarp", out var plugin) || plugin.Instance == null)
            return null;

        return plugin.Instance.GetType().Assembly.GetType("QuickWarp.Warp")?
            .GetMethod("TryWarp", new[] { typeof(string), typeof(string) });
    }

    private void Capture(string id, bool returnBinary = false, bool windowFrame = false)
    {
        if (screenshot.HasValue)
        {
            Result(id, "busy");
            return;
        }

        try
        {
            Directory.CreateDirectory(screenshotDirectory);
            var path = Path.Combine(screenshotDirectory, id + ".png");
            if ((silent && !windowFrame) || returnBinary)
            {
                var image = DebugCapture.Render();
                if (image == null)
                {
                    Result(id, "blankCapture");
                    return;
                }
                if (returnBinary && pendingRpc.TryGetValue(id, out var rpc))
                {
                    pendingRpc.Remove(id);
                    string line = emit("warp.result", $"request={id} status=captured backend=cameras-binary bytes={image.Length}");
                    rpc.Completion.TrySetResult(new RpcResponse(200, "captured", replyLine: line,
                        binaryBody: image, binaryContentType: "image/png"));
                    return;
                }
                File.WriteAllBytes(path, image);
                Result(id, "captured", $"path=\"{path}\" backend=cameras");
                return;
            }

            ScreenCapture.CaptureScreenshot(path);
            screenshot = (id, path, Time.realtimeSinceStartup + 10, windowFrame);
        }
        catch (Exception error)
        {
            Result(id, "captureFailed", $"type={error.GetType().Name}");
            Debug.LogException(error);
        }
    }

    private void ObserveCommands(int? slot, bool ready)
    {
        if (screenshot is { } capture)
        {
            if (IsCompletePng(capture.Path))
            {
                if (capture.Receipt) WriteStateResult(capture.Id, "captured", new JObject { ["path"] = capture.Path });
                else Result(capture.Id, "captured", $"path=\"{capture.Path}\"");
                screenshot = null;
            }
            else if (Time.realtimeSinceStartup >= capture.Deadline)
            {
                Result(capture.Id, "captureTimeout");
                screenshot = null;
            }
        }

        if (loading is { } load && (ready || Time.realtimeSinceStartup >= load.Deadline))
        {
            Result(load.Id, ready && slot == load.Slot ? "loaded" : "loadFailed");
            loading = null;
        }
    }

    private static bool IsCompletePng(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < 32)
                return false;

            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt64() != 0x0A1A0A0D474E5089UL)
                return false;

            stream.Seek(-8, SeekOrigin.End);
            return reader.ReadUInt64() == 0x826042AE444E4549UL; // IEND and its CRC
        }
        catch (IOException)
        {
            return false;
        }
    }

    private void LoadSlot(string id, GameManager? manager, string scene, int slot, bool create)
    {
        var platform = Platform.Current;
        if (manager == null || scene != "Menu_Title" || manager.GameState != GameState.MAIN_MENU ||
            manager.IsInSceneTransition || platform == null || !Platform.IsSaveSlotIndexValid(slot))
        {
            Result(id, "menuOrSlotUnavailable");
            return;
        }

        if (checkingSlot || loading.HasValue)
        {
            Result(id, "busy");
            return;
        }

        checkingSlot = true;
        platform.IsSaveSlotInUse(slot, occupied =>
        {
            checkingSlot = false;
            if (create == occupied)
            {
                Result(id, create ? "slotOccupied" : "slotEmpty");
                return;
            }
            if (manager == null || manager.GameState != GameState.MAIN_MENU || manager.IsInSceneTransition)
            {
                Result(id, "menuOrSlotUnavailable");
                return;
            }

            loading = (id, slot, Time.realtimeSinceStartup + (create ? 110 : 25));
            emit("debug.load", $"request={id} requestedSlot={slot} create={create}");
            if (create)
            {
                manager.profileID = slot;
                manager.StartNewGame(false, false);
            }
            else
            {
                manager.LoadGameFromUI(slot);
            }
        });
    }

    private string[]? ReadRequest()
    {
        if (!File.Exists(requestPath))
            return null;

        try
        {
            string[] fields;
            using (var stream = File.Open(requestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new StreamReader(stream))
                fields = stream.Length <= 90000 ? reader.ReadToEnd().TrimEnd('\r', '\n').Replace("\r\n", "\n").Split('\n') : Array.Empty<string>();

            File.Delete(requestPath);
            return fields;
        }
        catch (IOException)
        {
            // If delivery overlaps a file lock, leave the request for the next tick.
            return null;
        }
    }

    private static bool ValidChat(string value) => value.Length <= 100 && !value.Any(char.IsControl);

    private static bool ValidName(string value) =>
        value.Length is > 0 and <= 160 && value.All(c => !char.IsControl(c) && c != '"');

    internal void ObserveAbilityProbe(int visit, string scene, int? slot)
    {
        if (abilityProbe is not { } active) return;
        JObject? report;
        try
        {
            if (active.Visit != visit || active.Slot != slot)
                report = new JObject { ["error"] = "Game changed scene or save during the ability probe." };
            else if (!active.Probe.Update(out report)) return;
        }
        catch (Exception error) { report = new JObject { ["error"] = error.GetBaseException().Message }; }
        StopAbilityProbe();
        report!["scene"] = scene;
        report["slot"] = slot;
        WriteStateResult(active.Id, report.Value<bool>("passed") ? "abilityProbePassed" : "abilityProbeFailed", report);
    }

    private void ObserveInputRoute(HeroController? hero, int? slot, int visit, string scene, bool ready)
    {
        if (inputRoute is not { } active) return;
        string? outcome = active.Observe(hero, scene, visit, ready);
        if (outcome == null) return;
        var report = active.Report(outcome, scene, visit, slot, hero);
        StopInputRoute();
        WriteStateResult(active.RequestId, outcome is "entered" or "finished" ? "inputRoute" : "inputRouteError", report);
    }

    private void ObserveWait(GameManager? manager, HeroController? hero, int? slot, int visit, string scene, bool ready)
    {
        if (activeWait is not { } wait) return;
        bool isMenuReady = menuReady && manager != null && !manager.IsInSceneTransition;
        if (!wait.TryFinish(manager, hero, slot, visit, scene, ready, isMenuReady, out bool matched, out var report))
            return;
        activeWait = null;
        WriteStateResult(wait.RequestId, matched ? "waitMatched" : "waitTimeout", report);
    }

    private sealed class PendingCombatAttacks
    {
        internal readonly string Id;
        internal readonly int Visit, Slot, Count;
        internal readonly HealthManager Enemy;
        internal readonly int InitialHp;
        internal readonly float Deadline = Time.realtimeSinceStartup + 45f;
        internal int Sent, LastHp, Misses;
        internal float NextAttack;
        internal bool AwaitNativeDeath;
        internal bool GuardCoralDriller;
        internal bool GiantConchflyPair;
        internal int UnsafeApproaches;
        internal readonly JArray StrikePositions = new();

        internal PendingCombatAttacks(string id, int visit, int slot, int count, HealthManager enemy) =>
            (Id, Visit, Slot, Count, Enemy, InitialHp) = (id, visit, slot, count, enemy, enemy.hp);
    }

    private void ObserveCombatAttacks(HeroController? hero, int? slot, int visit, bool ready)
    {
        if (combatAttacks is not { } active) return;
        var enemy = active.Enemy;
        // Silk Mother checks the previous HP on TOOK DAMAGE before subtracting the hit.
        // A phase can need one more native strike after reaching zero.
        bool defeated = enemy == null || enemy.isDead || (!active.AwaitNativeDeath && !active.GiantConchflyPair && enemy.hp <= 0);
        bool pairSettling = active.GiantConchflyPair && enemy != null && !DebugCombatProbe.GiantConchfliesAreFighting(enemy);
        bool silkTransition = active.AwaitNativeDeath && enemy != null && !DebugCombatProbe.SilkMotherCanStrike(enemy);
        string? error = null;
        if (visit != active.Visit || slot != active.Slot || !ready || hero == null || hero.cState.dead)
            error = "The attacker changed scene or save, lost control, or died.";
        else if (!defeated && !silkTransition && !pairSettling && !(active.Count > 0 && active.Sent >= active.Count && Time.time >= active.NextAttack))
        {
            // Space attacks by the native cooldown and wait until the enemy has finished spawning an active hitbox.
            if (Time.realtimeSinceStartup >= active.Deadline || active.Sent >= 32 && Time.time >= active.NextAttack)
                error = "The native attack sequence did not settle.";
            else if (active.Sent < 32 && enemy != null && enemy.gameObject.activeInHierarchy &&
                     !enemy.IsInvincible &&
                     DebugCombatProbe.FindPrimaryHurtbox(enemy) != null &&
                     Time.time >= active.NextAttack && hero.CanAttack())
            {
                try
                {
                    if (active.Sent > 0) active.Misses = enemy.hp < active.LastHp ? 0 : active.Misses + 1;
                    active.LastHp = enemy.hp;
                    var (anchor, dx, dy) = DebugCombatProbe.ComputeApproach(enemy, active.Misses);
                    if (active.GuardCoralDriller)
                    {
                        bool safe = hero.CanInput() && !hero.IsInputBlocked() &&
                            DebugCombatProbe.CanApproachCoralDriller(hero, enemy, anchor, dx, dy, active.GiantConchflyPair);
                        if (active.GiantConchflyPair && !safe && hero.CanInput() && !hero.IsInputBlocked())
                        {
                            for (int i = 1; i < 8 && !safe; i++)
                            {
                                (anchor, dx, dy) = DebugCombatProbe.ComputeApproach(enemy, active.Misses + i);
                                safe = DebugCombatProbe.CanApproachCoralDriller(hero, enemy, anchor, dx, dy, giantPair: true);
                            }
                        }
                        if (!safe)
                        {
                            active.UnsafeApproaches++;
                            active.LastHp = enemy.hp;
                            active.NextAttack = Time.time + .06f;
                            return;
                        }
                        var from = hero.transform.position;
                        active.StrikePositions.Add(new JObject
                        {
                            ["fromX"] = from.x, ["fromY"] = from.y,
                            ["x"] = anchor.x + dx, ["y"] = anchor.y + dy
                        });
                    }
                    DebugCombatProbe.Attack(hero, enemy, dx, dy, anchor);
                    active.Sent++;
                    active.NextAttack = Time.time + .46f;
                }
                catch (Exception exception) { error = exception.GetBaseException().Message; }
            }
            if (error == null) return;
        }
        combatAttacks = null;
        WriteStateResult(active.Id, error == null ? "combatAttack" : "combatError", new JObject
        {
            ["sent"] = active.Sent, ["initialHp"] = active.InitialHp, ["hp"] = enemy == null ? 0 : enemy.hp,
            ["defeated"] = defeated, ["error"] = error,
            ["unsafeApproachesSkipped"] = active.GuardCoralDriller ? active.UnsafeApproaches : (int?)null,
            ["strikePositions"] = active.GuardCoralDriller ? active.StrikePositions : null
        });
    }

    private void StopInputRoute()
    {
        inputRoute?.Dispose();
        inputRoute = null;
    }

    private void StopBossExit()
    {
        bossExit?.Dispose();
        bossExit = null;
    }

    private void StopEncounterWalk()
    {
        encounterWalk?.Dispose();
        encounterWalk = null;
    }

    internal void StopCombatProbe()
    {
        hitOptions?.Dispose(); hitOptions = null;
        StopBossExit();
        StopEncounterWalk();
        combatAttacks = null;
        entryAttack = null;
        lastSingleEnemyId = 0;
        lastSingleEnemyHp = 0;
        lastSingleMisses = 0;
        combatProbe?.Dispose();
        combatProbe = null;
    }

    internal void StopAbilityProbe()
    {
        if (abilityProbe is not { } active) return;
        abilityProbe = null;
        active.Probe.Dispose();
    }

    private void ClearDebugState()
    {
        debugState?.RestoreRoomInvincibility();
        debugState = null;
        debugStateSlot = null;
    }

    internal void Shutdown()
    {
#if WITH_SSMP
        shrinePresentation?.Dispose(); shrinePresentation = null;
        motionTrace?.Stop("shutdown"); motionTrace = null;
        roomEventTrace?.Stop(); roomEventTrace = null;
#endif
        StopAbilityProbe();
        StopCombatProbe();
        StopInputRoute();
        activeWait = null;
        ClearDebugState();
        faultInjector?.Dispose();
        faultInjector = null;
        rpcServer?.Dispose();
        rpcServer = null;
    }

    private void WriteStateResult(string id, string status, JObject data)
    {
        if (pendingRpc.TryGetValue(id, out var rpc))
        {
            pendingRpc.Remove(id);
            string line = emit("warp.result", $"request={id} status={status}");
            int code = IsSuccessStatus(status) ? 200 : 400;
            rpc.Completion.TrySetResult(new RpcResponse(code, status, data, line));
            return;
        }
        Directory.CreateDirectory(replyDirectory);
        string path = Path.Combine(replyDirectory, id + ".json");
        File.WriteAllText(path, data.ToString(Formatting.Indented));
        Result(id, status);
    }

    private void Result(string id, string status, string details = "")
    {
        string line = emit("warp.result", $"request={id} status={status}" + (details.Length > 0 ? $" {details}" : ""));
        if (pendingRpc.TryGetValue(id, out var rpc))
        {
            pendingRpc.Remove(id);
            int code = IsSuccessStatus(status) ? 200 : 400;
            rpc.Completion.TrySetResult(new RpcResponse(code, status, replyLine: line));
            return;
        }
        try
        {
            Directory.CreateDirectory(replyDirectory);
            string path = Path.Combine(replyDirectory, id + ".reply");
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, line);
            File.Move(temporary, path);
        }
        catch (IOException error)
        {
            Debug.LogException(error);
        }
    }

    private static bool IsSuccessStatus(string status) => status is
        "arrived" or "listed" or "captured" or "loaded" or "saved" or "quitting" or "skippedOpening" or
        "stateVerified" or "catalog" or "inventory" or "abilityProbePassed" or "roomAccepted" or "roomJoin" or
        "roomHud" or "roomPose" or "roomProjectiles" or "combatInventory" or "combatClash" or "combatAttack" or "combatApproach" or "combatSpine" or "collectorExtraDamage" or "healthAction" or
        "progressProbe" or "returningToTitle" or "nativeUi" or "rescueWipeFixture" or "cameraFixture" or "coralTower" or "guestInteraction" or "fsmRegistryFixture" or "beastlingFixture" or "testStatus" or "inputRoute" or "capabilities" or "sceneQuery" or
        "fsmAct" or "waitMatched" or "faultStatus" or "sessionReset" or "hitOptions" or "nativeProfile" or "nativeCheckpoint" or "motionTrace" or "roomEventTrace" or "sceneIndexCheck" or "shrinePresentation" or "syncTrace";

    private sealed class PendingWarp
    {
        internal PendingWarp(string id, int sourceVisit, string scene, string gate, int slot, float deadline) =>
            (Id, SourceVisit, Scene, Gate, Slot, Deadline) = (id, sourceVisit, scene, gate, slot, deadline);

        internal string Id { get; }
        internal int SourceVisit { get; }
        internal string Scene { get; }
        internal string Gate { get; }
        internal int Slot { get; }
        internal float Deadline { get; }
    }
}
