#if WITH_SSMP
// Voluntary Spectating Runtime for Hollow Knight: Silksong.
// Design adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// HollowConnect/VoluntaryObservation.cs.
// Extended with:
// - `/watch <player>` (same-scene & cross-scene spectating, target switching, and cross-scene target following)
// - `/unwatch` (native GameManager.ReadyForRespawn(false) return to the player's own captured last respawn point
//   without calling Die, without losing rosaries, and without touching silk cocoons)
// - Observer isolation: local hero hidden/suspended/invulnerable, remote observer avatars hidden on all peers,
//   and observers excluded from Dynamic Health scaling, Flexible Targeting, and local Combat damage.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using SilkConnect.Rescue;
using SilkConnect.Room;
using SilkConnect.Ux;
using SSMP.Api.Client;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilkConnect.Spectate;

internal sealed class SpectateRuntime
{
    private static readonly FieldInfo? HeroTakeNoDamageField =
        AccessTools.Field(typeof(HeroController), "takeNoDamage");
    private static readonly MethodInfo? GmGetRespawnInfoMethod =
        AccessTools.Method(typeof(GameManager), "GetRespawnInfo",
            new[] { typeof(string).MakeByRefType(), typeof(string).MakeByRefType() });

    private static SpectateRuntime? active;

    private readonly MonoBehaviour coroutineHost;
    private readonly Action<string> log;
    private readonly Func<SpectateClient?> getClient;

    private Harmony? harmony;
    private readonly RescueVisualHide localHide = new();
    private readonly Dictionary<ushort, RescueVisualHide> remoteObserverHides = new();
    private readonly List<Collider2D> disabledHeroColliders = new();

    private SpectatePhase phase = SpectatePhase.Inactive;
    private ushort? targetPlayerId;
    private string targetPlayerName = "";
    private string targetScene = "";
    private SavedRespawnAnchor? savedAnchor;

    private HeroController? lockedHero;
    private bool savedSimulated = true;
    private bool savedNoDamage;
    private bool savedHeroBoxInactive;

    private CameraController? activeCamera;
    private CameraController.CameraMode savedCameraMode = CameraController.CameraMode.FOLLOWING;
    private bool cameraCaptured;
    private bool cameraSnapped;

    private uint querySerial;
    private (uint Serial, ushort TargetId, string TargetName, float Deadline)? pendingQuery;
    private Coroutine? transitionRoutine;
    private Coroutine? unwatchRoutine;

    private string lastObservedTargetScene = "";
    private float targetSceneMismatchSince = -1f;
    private float lastSceneTransitionAt = -10f;
    private float lastFallbackPosLogAt = -10f;

    private string lastStatus = "idle";
    private string toastText = "";
    private float toastUntil;

    // HUD styles (Silksong dark ivory/crimson palette)
    private GUIStyle? bannerBoxStyle;
    private GUIStyle? bannerTitleStyle;
    private GUIStyle? bannerSubStyle;
    private GUIStyle? toastStyle;
    private Texture2D? bannerBgTex;
    private Texture2D? toastBgTex;

    internal static SpectatePhase CurrentPhase => active?.phase ?? SpectatePhase.Inactive;
    internal static bool IsObserving => active is { phase: SpectatePhase.Observing };
    internal static bool IsObservingOrTransitioning =>
        active is { phase: SpectatePhase.Observing or SpectatePhase.TransitioningToTarget };
    internal static bool IsActive => active is { phase: not SpectatePhase.Inactive };
    internal static ushort? CurrentTargetId => active?.targetPlayerId;
    internal static string CurrentTargetName => active?.targetPlayerName ?? "";
    internal static string LastStatus => active?.lastStatus ?? "idle";
    internal static SavedRespawnAnchor? CurrentSavedAnchor => active?.savedAnchor;
    internal static bool IsPeerObserving(ushort playerId) =>
        SpectatePlugin.Client?.IsPeerObserving(playerId) == true;
    internal static int HiddenRemoteObserverCount => active?.remoteObserverHides.Count ?? 0;

    internal SpectateRuntime(MonoBehaviour coroutineHost, Func<SpectateClient?> getClient, Action<string> log)
    {
        this.coroutineHost = coroutineHost;
        this.getClient = getClient;
        this.log = log;
    }

    internal void Install()
    {
        if (harmony != null) return;
        active = this;
        try
        {
            harmony = new Harmony("org.silkconnect.spectate");

            var takeDamage = AccessTools.Method(typeof(HeroController), nameof(HeroController.TakeDamage),
                new[] { typeof(GameObject), typeof(CollisionSide), typeof(int), typeof(HazardType), typeof(DamagePropertyFlags), typeof(bool) })
                ?? throw new MissingMethodException(nameof(HeroController), nameof(HeroController.TakeDamage));
            var die = PersonalDeathContext.DieMethod ?? throw new MissingMethodException(nameof(HeroController), "Die");
            harmony.Patch(takeDamage, prefix: new HarmonyMethod(typeof(SpectateRuntime), nameof(BeforeTakeDamage)));
            harmony.Patch(die, prefix: new HarmonyMethod(typeof(SpectateRuntime), nameof(BeforeDie)));

            var regain = AccessTools.Method(typeof(HeroController), nameof(HeroController.RegainControl), Type.EmptyTypes);
            if (regain != null)
                harmony.Patch(regain, prefix: new HarmonyMethod(typeof(SpectateRuntime), nameof(BeforeRegainControl)));

            var canInput = AccessTools.Method(typeof(HeroController), nameof(HeroController.CanInput), Type.EmptyTypes);
            if (canInput != null)
                harmony.Patch(canInput, postfix: new HarmonyMethod(typeof(SpectateRuntime), nameof(AfterCanInput)));

            var camLate = AccessTools.Method(typeof(CameraController), "LateUpdate", Type.EmptyTypes);
            if (camLate != null)
            {
                harmony.Patch(camLate,
                    prefix: new HarmonyMethod(typeof(SpectateRuntime), nameof(BeforeCameraLateUpdate)),
                    postfix: new HarmonyMethod(typeof(SpectateRuntime), nameof(AfterCameraLateUpdate)));
            }

            log("[spectate] runtime.hooksInstalled");
        }
        catch (Exception ex)
        {
            log($"[spectate] runtime.hookError {ex.GetType().Name}:{ex.Message}");
            Uninstall();
        }
    }

    internal void Uninstall()
    {
        StopRoutines();
        ReleaseObserverBody(restoreControlNow: true);
        RestoreAllRemoteObservers();
        harmony?.UnpatchSelf();
        harmony = null;
        if (ReferenceEquals(active, this)) active = null;
    }

    internal static void ForceCancelForExternalRecovery(string reason)
    {
        active?.AbortImmediately(reason);
    }

    internal void BindClientEvents(SpectateClient client)
    {
        client.TargetQueryReplied += OnTargetQueryReplied;
        client.Disconnected += OnDisconnected;
        client.PeerDisconnected += OnPeerDisconnected;
    }

    internal void HandleWatchCommand(string[] arguments)
    {
        if (!WatchCommandParser.TryParseTarget(arguments, out var query, out var parseErr))
        {
            lastStatus = $"parse:{parseErr}";
            Say(T("用法：/watch <玩家名>；名字含空格时加引号"));
            return;
        }

        var client = getClient();
        var gm = GameManager.UnsafeInstance;
        var hero = HeroController.UnsafeInstance;
        var rescue = RescuePlugin.Client;
        bool connected = client?.IsConnected == true || RoomPlugin.Client?.IsConnected == true;
        bool playable = gm != null && hero != null && gm.GameState == GameState.PLAYING && hero.isHeroInPosition;
        bool inTransition = gm != null && gm.IsInSceneTransition;
        bool paused = gm != null && gm.isPaused;
        bool heroDead = hero != null && hero.cState != null && (hero.cState.dead || hero.cState.hazardDeath);
        bool rescueActive = rescue != null && (rescue.Down || rescue.Returning || rescue.Resetting || rescue.Spectating);
        bool emergencyActive = UxPlugin.Instance?.IsEmergencyRecoveryActive == true;

        var enterCheck = WatchGuard.EvaluateEnter(
            connected, playable, inTransition, paused, heroDead, rescueActive, emergencyActive, phase);
        if (enterCheck != WatchRejectReason.None)
        {
            lastStatus = $"reject:{enterCheck}";
            Say(DescribeRejectReason(enterCheck));
            return;
        }

        var candidates = CollectOnlinePeers();
        ushort? localId = TryGetLocalPlayerId();
        string localName = TryGetLocalPlayerName();

        if (!WatchCommandParser.TryResolveTarget(query, localId, localName, candidates,
                out var matched, out var resolveErr, out var ambiguous))
        {
            lastStatus = $"resolve:{resolveErr}";
            Say(DescribeResolveError(resolveErr, query, ambiguous));
            return;
        }

        var targetCheck = WatchGuard.EvaluateTarget(in matched, phase == SpectatePhase.Observing ? targetPlayerId : null, phase);
        if (targetCheck != WatchRejectReason.None)
        {
            lastStatus = $"target:{targetCheck}";
            Say(DescribeRejectReason(targetCheck, matched.Name));
            return;
        }

        // Capture personal respawn anchor ONLY on first entry from Inactive (never overwrite when switching target!).
        if (phase == SpectatePhase.Inactive)
        {
            savedAnchor = CaptureLocalRespawnAnchor();
            log($"[spectate] anchor.captured scene={savedAnchor.Value.RespawnScene} marker=\"{savedAnchor.Value.RespawnMarkerName}\" type={savedAnchor.Value.RespawnType} temp=\"{savedAnchor.Value.TempRespawnScene}\" tempType={savedAnchor.Value.TempRespawnType}");
        }

        string localBaseScene = ResolveLocalBaseScene();
        bool inLocalScene = IsPeerInLocalScene(matched.Id, matched.Scene, localBaseScene);

        if (inLocalScene)
        {
            StartSameSceneObservation(matched.Id, matched.Name, localBaseScene);
            return;
        }

        if (!string.IsNullOrWhiteSpace(matched.Scene))
        {
            BeginCrossSceneObservation(matched.Id, matched.Name, matched.Scene);
            return;
        }

        // Ask server for authoritative target scene when local presence hasn't reported it yet.
        if (client != null && client.IsConnected)
        {
            uint serial = ++querySerial;
            pendingQuery = (serial, matched.Id, matched.Name, Time.unscaledTime + 3.0f);
            lastStatus = $"querying:{matched.Name}";
            client.RequestTargetScene(serial, matched.Id);
            log($"[spectate] query.sent serial={serial} target={matched.Id} name=\"{matched.Name}\"");
            return;
        }

        lastStatus = "target:TargetSceneUnknown";
        Say(Tf("无法获取队友 {0} 所在场景，请稍后重试", matched.Name));
    }

    internal void HandleUnwatchCommand()
    {
        // 1. Voluntary spectating (/watch) exits via native ReadyForRespawn to saved personal respawn point.
        if (phase is SpectatePhase.Observing or SpectatePhase.TransitioningToTarget)
        {
            BeginUnwatch("command");
            return;
        }

        // 2. Rescue death-spectating (rescue exhaustion / F6 abandon) also accepts /unwatch,
        //    delegating cleanly to RescueClient.RequestPersonalReturn so party/wipe state stays authoritative.
        if (RescuePlugin.Client is { Connected: true, Down: true, Spectating: true, Returning: false, Resetting: false } rescue)
        {
            lastStatus = "unwatch:rescue-death-spectate";
            log("[spectate] unwatch.delegatedToRescueDeathSpectate");
            rescue.RequestPersonalReturn("正在退出死亡观战，返回自己的复活点…");
            return;
        }

        var exitCheck = WatchGuard.EvaluateExit(phase);
        lastStatus = $"unwatch:{exitCheck}";
        Say(DescribeRejectReason(exitCheck));
    }

    internal void Tick()
    {
        SyncRemoteObserverHides();

        // Check target scene query timeout
        if (pendingQuery is { } q && Time.unscaledTime >= q.Deadline)
        {
            pendingQuery = null;
            lastStatus = "query:timeout";
            if (phase == SpectatePhase.Inactive) savedAnchor = null;
            Say(Tf("获取队友 {0} 所在场景超时，请重试", q.TargetName));
        }

        // If Rescue wipe begins while we are observing, yield immediately so wipe reload has full control.
        if (phase is SpectatePhase.Observing or SpectatePhase.TransitioningToTarget &&
            RescuePlugin.Client is { Resetting: true })
        {
            AbortImmediately("rescue-wipe");
            return;
        }

        // If returned to main menu unexpectedly while observing, clean up without triggering gameplay respawn.
        if (phase != SpectatePhase.Inactive && GameManager.UnsafeInstance is { GameState: GameState.MAIN_MENU or GameState.INACTIVE })
        {
            AbortImmediately("main-menu");
            return;
        }

        if (phase == SpectatePhase.TransitioningToTarget)
        {
            if (HeroController.UnsafeInstance is { } tHero)
            {
                HeroTakeNoDamageField?.SetValue(tHero, true);
                HeroBox.Inactive = true;
                localHide.Hide(tHero.gameObject);
            }
            return;
        }

        if (phase != SpectatePhase.Observing) return;

        // Reinforce local body lock, invulnerability, renderer hide, and saved respawn anchor every frame.
        var hero = HeroController.UnsafeInstance;
        if (hero != null)
        {
            if (lockedHero != hero) HoldObserverBody(hero);
            else ReinforceObserverBody(hero);
        }
        EnforceSavedRespawnAnchor();

        // Check if watched target left the room or switched scenes.
        TickTargetTracking();
    }

    internal void DrawHud()
    {
        if (Event.current?.type != EventType.Repaint) return;
        var gm = GameManager.UnsafeInstance;
        if (gm == null || gm.GameState != GameState.PLAYING || gm.isPaused) return;

        EnsureStyles();

        if (phase is SpectatePhase.Observing or SpectatePhase.TransitioningToTarget or SpectatePhase.ReturningToRespawn)
        {
            string title;
            string sub;
            if (phase == SpectatePhase.TransitioningToTarget)
            {
                title = Tf("正在前往观战目标：{0}…", targetPlayerName);
                sub = T("输入 /unwatch 可取消并返回最后重生点");
            }
            else if (phase == SpectatePhase.ReturningToRespawn)
            {
                title = T("正在退出观战，返回最后重生点…");
                sub = savedAnchor.HasValue ? FormatSceneLabel(savedAnchor.Value.EffectiveScene) : "";
            }
            else
            {
                bool targetDown = targetPlayerId.HasValue && IsTargetDown(targetPlayerId.Value);
                title = targetDown
                    ? Tf("正在观战：{0} [倒地]", targetPlayerName)
                    : Tf("正在观战：{0}", targetPlayerName);
                sub = T("输入 /unwatch 退出并返回最后重生点 · /watch <玩家名> 切换目标");
            }

            float width = Mathf.Min(Screen.width - 48f, 640f);
            float height = string.IsNullOrEmpty(sub) ? 38f : 56f;
            float x = (Screen.width - width) * 0.5f;
            float y = Screen.height - height - 24f;

            GUI.Box(new Rect(x, y, width, height), GUIContent.none, bannerBoxStyle);
            if (string.IsNullOrEmpty(sub))
            {
                GUI.Label(new Rect(x + 12f, y + 6f, width - 24f, 26f), title, bannerTitleStyle);
            }
            else
            {
                GUI.Label(new Rect(x + 12f, y + 6f, width - 24f, 24f), title, bannerTitleStyle);
                GUI.Label(new Rect(x + 12f, y + 30f, width - 24f, 20f), sub, bannerSubStyle);
            }
            return;
        }

        if (!string.IsNullOrEmpty(toastText) && Time.unscaledTime < toastUntil)
        {
            float width = Mathf.Min(Screen.width - 48f, 560f);
            var rect = new Rect((Screen.width - width) * 0.5f, Screen.height - 84f, width, 34f);
            GUI.Box(rect, toastText, toastStyle);
        }
    }

    // ---- Observation Lifecycle ----

    private void StartSameSceneObservation(ushort id, string name, string scene)
    {
        bool switching = phase == SpectatePhase.Observing;
        StopTransitionRoutine();
        pendingQuery = null;

        targetPlayerId = id;
        targetPlayerName = name;
        targetScene = scene;
        lastObservedTargetScene = scene;
        targetSceneMismatchSince = -1f;
        cameraSnapped = false;
        phase = SpectatePhase.Observing;
        lastStatus = switching ? $"switched:{name}" : $"observing:{name}";

        if (HeroController.UnsafeInstance is { } hero)
            HoldObserverBody(hero);

        getClient()?.PublishLocalState(observing: true, targetPlayerId, scene);

        log($"[spectate] enter mode=same-scene switching={switching} target={id} name=\"{name}\" scene={scene} anchor={savedAnchor?.EffectiveScene ?? ""}");
        Say(switching
            ? Tf("已切换观战目标：{0}（输入 /unwatch 退出并返回最后重生点）", name)
            : Tf("已进入观战：{0}（输入 /unwatch 退出并返回最后重生点）", name));
    }

    private void BeginCrossSceneObservation(ushort id, string name, string destinationScene)
    {
        string? gate = ResolveEntryGate(destinationScene);
        if (gate == null)
        {
            lastStatus = $"unreachable:{destinationScene}";
            if (phase == SpectatePhase.Inactive) savedAnchor = null;
            log($"[spectate] denied reason=no-entry-gate target={id} scene={destinationScene}");
            Say(Tf("无法载入目标所在场景 {0}", destinationScene));
            return;
        }

        var gm = GameManager.UnsafeInstance;
        var hero = HeroController.UnsafeInstance;
        if (gm == null || hero == null)
        {
            lastStatus = "reject:NotPlayable";
            if (phase == SpectatePhase.Inactive) savedAnchor = null;
            Say(T("当前状态无法进入观战"));
            return;
        }

        bool wasObserving = phase == SpectatePhase.Observing;
        StopTransitionRoutine();
        pendingQuery = null;

        // Release camera/body freeze cleanly before triggering Silksong's scene transition so
        // BeginSceneTransition runs normally, while keeping hero hidden and invulnerable.
        if (wasObserving)
            ReleaseObserverBody(restoreControlNow: false);

        targetPlayerId = id;
        targetPlayerName = name;
        targetScene = destinationScene;
        lastObservedTargetScene = NormalizeScene(destinationScene);
        targetSceneMismatchSince = -1f;
        lastSceneTransitionAt = Time.unscaledTime;
        cameraSnapped = false;
        phase = SpectatePhase.TransitioningToTarget;
        lastStatus = $"transitioning:{name}@{destinationScene}";

        HeroTakeNoDamageField?.SetValue(hero, true);
        HeroBox.Inactive = true;
        localHide.Hide(hero.gameObject);

        getClient()?.PublishLocalState(observing: true, targetPlayerId, NormalizeScene(destinationScene));

        log($"[spectate] enter mode=cross-scene target={id} name=\"{name}\" targetScene={destinationScene} gate={gate} anchor={savedAnchor?.EffectiveScene ?? ""}");
        Say(Tf("正在前往 {0} 所在场景（{1}）进入观战…", name, FormatSceneLabel(destinationScene)));

        transitionRoutine = coroutineHost.StartCoroutine(RunCrossSceneWatch(id, name, destinationScene, gate));
    }

    private IEnumerator RunCrossSceneWatch(ushort id, string name, string destinationScene, string gate)
    {
        try
        {
            var gm = GameManager.UnsafeInstance;
            var hero = HeroController.UnsafeInstance;
            if (gm == null || hero == null)
            {
                AbortImmediately("missing-gm-or-hero");
                yield break;
            }

            int originHandle = UnitySceneManager.GetActiveScene().handle;
            try
            {
                hero.RecordLeaveSceneCState();
                gm.BeginSceneTransition(new GameManager.SceneLoadInfo
                {
                    SceneName = destinationScene,
                    EntryGateName = gate,
                    WaitForSceneTransitionCameraFade = true
                });
            }
            catch (Exception ex)
            {
                log($"[spectate] crossScene.beginFailed scene={destinationScene} err={ex.GetBaseException().Message}");
                Say(T("跨场景观战载入失败，正在返回最后重生点…"));
                BeginUnwatch("cross-scene-failed");
                yield break;
            }

            float deadline = Time.realtimeSinceStartup + 25f;
            string expectedBase = NormalizeScene(destinationScene);
            while (phase == SpectatePhase.TransitioningToTarget && targetPlayerId == id)
            {
                gm = GameManager.UnsafeInstance;
                hero = HeroController.UnsafeInstance;
                if (gm == null || gm.GameState == GameState.MAIN_MENU || gm.GameState == GameState.INACTIVE)
                {
                    AbortImmediately("menu-during-transition");
                    yield break;
                }

                if (hero != null)
                {
                    HeroTakeNoDamageField?.SetValue(hero, true);
                    HeroBox.Inactive = true;
                    localHide.Hide(hero.gameObject);
                }

                var activeScene = UnitySceneManager.GetActiveScene();
                string activeBase = NormalizeScene(activeScene.name);
                bool arrived = activeScene.handle != originHandle &&
                               (string.Equals(activeScene.name, destinationScene, StringComparison.Ordinal) ||
                                string.Equals(activeBase, expectedBase, StringComparison.Ordinal)) &&
                               !gm.IsInSceneTransition &&
                               gm.HasFinishedEnteringScene &&
                               gm.GameState == GameState.PLAYING &&
                               hero != null &&
                               hero.isHeroInPosition;
                if (arrived)
                    break;

                if (Time.realtimeSinceStartup >= deadline)
                {
                    log($"[spectate] crossScene.timeout target={id} scene={destinationScene}");
                    Say(T("跨场景观战载入超时，正在返回最后重生点…"));
                    BeginUnwatch("cross-scene-timeout");
                    yield break;
                }

                yield return null;
            }

            if (phase != SpectatePhase.TransitioningToTarget || targetPlayerId != id)
                yield break;

            // Restore our captured personal respawn anchor immediately so loading into the teammate's scene
            // can never overwrite the observer's personal respawn point.
            EnforceSavedRespawnAnchor();

            if (HeroController.UnsafeInstance is { } arrivedHero)
                HoldObserverBody(arrivedHero);

            string arrivedScene = ResolveLocalBaseScene();
            targetScene = arrivedScene;
            lastObservedTargetScene = arrivedScene;
            targetSceneMismatchSince = -1f;
            lastSceneTransitionAt = Time.unscaledTime;
            cameraSnapped = false;
            phase = SpectatePhase.Observing;
            lastStatus = $"observing:{name}";

            getClient()?.PublishLocalState(observing: true, targetPlayerId, arrivedScene);
            log($"[spectate] crossScene.arrived target={id} name=\"{name}\" scene={arrivedScene} anchor={savedAnchor?.EffectiveScene ?? ""}");
            Say(Tf("已进入观战：{0}（输入 /unwatch 退出并返回最后重生点）", name));
        }
        finally
        {
            transitionRoutine = null;
        }
    }

    private void BeginUnwatch(string reason)
    {
        if (phase == SpectatePhase.ReturningToRespawn) return;

        StopTransitionRoutine();
        pendingQuery = null;

        var gm = GameManager.UnsafeInstance;
        if (gm == null || gm.GameState == GameState.MAIN_MENU || gm.GameState == GameState.INACTIVE)
        {
            AbortImmediately($"unwatch-menu:{reason}");
            return;
        }

        var anchor = savedAnchor ?? CaptureLocalRespawnAnchor();
        savedAnchor = anchor;
        phase = SpectatePhase.ReturningToRespawn;
        lastStatus = $"returning:{anchor.EffectiveScene}";

        log($"[spectate] unwatch.begin reason={reason} destScene={anchor.EffectiveScene} marker=\"{anchor.EffectiveMarker}\" type={anchor.RespawnType} hasTemp={anchor.HasTempRespawn}");
        if (reason == "command")
            Say(Tf("正在退出观战，返回最后重生点（{0}）…", FormatSceneLabel(anchor.EffectiveScene)));

        unwatchRoutine = coroutineHost.StartCoroutine(RunUnwatchReturn(anchor, reason));
    }

    private IEnumerator RunUnwatchReturn(SavedRespawnAnchor anchor, string reason)
    {
        try
        {
            // 1. Wait for any in-flight scene transition to settle before triggering ReadyForRespawn.
            float waitDeadline = Time.realtimeSinceStartup + 20f;
            while (GameManager.UnsafeInstance is { IsInSceneTransition: true })
            {
                if (Time.realtimeSinceStartup >= waitDeadline) break;
                yield return null;
            }

            var gm = GameManager.UnsafeInstance;
            var pd = PlayerData.instance;
            var hero = HeroController.UnsafeInstance;
            if (gm == null || pd == null || hero == null ||
                gm.GameState == GameState.MAIN_MENU || gm.GameState == GameState.INACTIVE)
            {
                AbortImmediately($"unwatch-aborted:{reason}");
                yield break;
            }

            // 2. Release body/camera/renderer locks before invoking Silksong's native respawn flow.
            ReleaseObserverBody(restoreControlNow: false);
            hero.gameObject.SetActive(true);
            hero.enabled = true;
            hero.SetHeroParent(null);
            if (hero.GetComponent<Rigidbody2D>() is { } body)
            {
                body.simulated = true;
                body.bodyType = RigidbodyType2D.Dynamic;
                body.linearVelocity = Vector2.zero;
            }
            localHide.Restore();

            // 3. Restore the observer's preserved personal last respawn point onto PlayerData.
            ApplyRespawnAnchor(pd, anchor);
            pd.atBench = false;
            pd.disablePause = false;
            gm.RespawningHero = false;

            // Query Silksong's own GetRespawnInfo so we match the exact destination Silksong chooses.
            string expectedScene = anchor.EffectiveScene;
            try
            {
                if (GmGetRespawnInfoMethod != null)
                {
                    object?[] invokeArgs = { "", "" };
                    GmGetRespawnInfoMethod.Invoke(gm, invokeArgs);
                    string nativeScene = invokeArgs[0] as string ?? "";
                    string nativeMarker = invokeArgs[1] as string ?? "";
                    if (!string.IsNullOrWhiteSpace(nativeScene))
                        expectedScene = NormalizeScene(nativeScene);
                    log($"[spectate] unwatch.readyForRespawn nativeScene={nativeScene} nativeMarker=\"{nativeMarker}\"");
                }
            }
            catch (Exception ex)
            {
                log($"[spectate] unwatch.getRespawnInfoWarn {ex.Message}");
            }

            int originHandle = UnitySceneManager.GetActiveScene().handle;
            gm.ReadyForRespawn(false);

            // 4. Wait until Silksong completes loading the respawn scene and places Hornet in position.
            float arrivalDeadline = Time.realtimeSinceStartup + 30f;
            bool arrived = false;
            while (Time.realtimeSinceStartup < arrivalDeadline)
            {
                gm = GameManager.UnsafeInstance;
                hero = HeroController.UnsafeInstance;
                if (gm == null || gm.GameState == GameState.MAIN_MENU || gm.GameState == GameState.INACTIVE)
                {
                    AbortImmediately("menu-during-unwatch");
                    yield break;
                }

                var scene = UnitySceneManager.GetActiveScene();
                string baseScene = NormalizeScene(scene.name);
                if (WatchGuard.EvaluateRespawnArrival(
                        scene.handle,
                        originHandle,
                        scene.name,
                        baseScene,
                        expectedScene,
                        gm.IsInSceneTransition,
                        gm.RespawningHero,
                        gm.HasFinishedEnteringScene,
                        gm.GameState == GameState.PLAYING,
                        hero != null && hero.isHeroInPosition))
                {
                    arrived = true;
                    break;
                }
                yield return null;
            }

            // Let Silksong finish one frame of Respawn() post-entry camera/hero setup.
            yield return null;

            // 5. Finalize: ensure hero is fully visible, physical, controllable, and camera follows hero.
            FinalizeLocalHeroAfterReturn();

            string finalScene = ResolveLocalBaseScene();
            phase = SpectatePhase.Inactive;
            targetPlayerId = null;
            targetPlayerName = "";
            targetScene = "";
            lastObservedTargetScene = "";
            targetSceneMismatchSince = -1f;
            savedAnchor = null;
            lastStatus = arrived ? $"returned:{finalScene}" : $"return-timeout:{finalScene}";

            getClient()?.PublishLocalState(observing: false, null, finalScene);

            var finalHero = HeroController.UnsafeInstance;
            log($"[spectate] unwatch.complete reason={reason} arrived={arrived} scene={finalScene} atBench={PlayerData.instance?.atBench == true} rosaries={PlayerData.instance?.geo ?? -1} canInput={finalHero?.CanInput() == true} heroInPos={finalHero?.isHeroInPosition == true} boxInactive={HeroBox.Inactive}");

            string doneMsg = Tf("已退出观战，回到最后重生点（{0}）", FormatSceneLabel(finalScene));
            Say(doneMsg);
            ShowToast(doneMsg, 4.5f);
        }
        finally
        {
            unwatchRoutine = null;
            if (phase == SpectatePhase.ReturningToRespawn)
            {
                FinalizeLocalHeroAfterReturn();
                phase = SpectatePhase.Inactive;
                targetPlayerId = null;
                targetPlayerName = "";
                targetScene = "";
                savedAnchor = null;
                getClient()?.PublishLocalState(observing: false, null, ResolveLocalBaseScene());
            }
        }
    }

    private void TickTargetTracking()
    {
        if (!targetPlayerId.HasValue) return;
        ushort watchedId = targetPlayerId.Value;

        // Check if target is still connected.
        if (!IsPeerConnected(watchedId))
        {
            string leftName = targetPlayerName;
            log($"[spectate] target.disconnected id={watchedId} name=\"{leftName}\"");
            Say(Tf("观战目标 {0} 已离开房间，正在返回最后重生点…", leftName));
            BeginUnwatch("target-disconnected");
            return;
        }

        // Check if target itself started voluntarily observing someone else.
        if (IsPeerObserving(watchedId))
        {
            string obsName = targetPlayerName;
            log($"[spectate] target.becameObserver id={watchedId} name=\"{obsName}\"");
            Say(Tf("观战目标 {0} 已进入观战状态，正在返回最后重生点…", obsName));
            BeginUnwatch("target-observing");
            return;
        }

        // Check if target transitioned to another scene -> auto-follow!
        string localBase = ResolveLocalBaseScene();
        string currentTargetScene = ResolvePeerScene(watchedId);
        string targetBase = NormalizeScene(currentTargetScene);

        if (!string.IsNullOrEmpty(targetBase) && !string.Equals(localBase, targetBase, StringComparison.Ordinal))
        {
            if (!string.Equals(lastObservedTargetScene, targetBase, StringComparison.Ordinal) || targetSceneMismatchSince < 0f)
            {
                lastObservedTargetScene = targetBase;
                targetSceneMismatchSince = Time.unscaledTime;
            }

            double mismatchSec = Time.unscaledTime - targetSceneMismatchSince;
            double sinceLastSec = Time.unscaledTime - lastSceneTransitionAt;
            bool reachable = ResolveEntryGate(currentTargetScene) != null;

            if (WatchGuard.ShouldFollowTargetSceneChange(
                    phase,
                    localBase,
                    targetBase,
                    targetConnected: true,
                    targetIsObserving: false,
                    targetSceneReachable: reachable,
                    sceneMismatchDurationSeconds: mismatchSec,
                    secondsSinceLastTransition: sinceLastSec))
            {
                log($"[spectate] follow.sceneChange target={watchedId} name=\"{targetPlayerName}\" from={localBase} to={currentTargetScene}");
                BeginCrossSceneObservation(watchedId, targetPlayerName, currentTargetScene);
            }
        }
        else
        {
            targetSceneMismatchSince = -1f;
            lastObservedTargetScene = localBase;
        }
    }

    private void OnTargetQueryReplied(SpectateTargetQueryPacket reply)
    {
        if (pendingQuery is not { } q || q.Serial != reply.Serial) return;
        pendingQuery = null;

        if (reply.Status == SpectateTargetQueryPacket.StatusTargetObserving)
        {
            lastStatus = "target:TargetIsObserving";
            if (phase == SpectatePhase.Inactive) savedAnchor = null;
            Say(Tf("目标队友 {0} 正在观战中，无法作为观战目标", q.TargetName));
            return;
        }

        if (reply.Status != SpectateTargetQueryPacket.StatusFound || string.IsNullOrWhiteSpace(reply.Scene))
        {
            lastStatus = "target:TargetSceneUnknown";
            if (phase == SpectatePhase.Inactive) savedAnchor = null;
            Say(Tf("无法获取队友 {0} 所在场景，请稍后重试", q.TargetName));
            return;
        }

        string localBase = ResolveLocalBaseScene();
        if (string.Equals(NormalizeScene(reply.Scene), localBase, StringComparison.Ordinal))
            StartSameSceneObservation(q.TargetId, q.TargetName, localBase);
        else
            BeginCrossSceneObservation(q.TargetId, q.TargetName, reply.Scene);
    }

    private void OnPeerDisconnected(ushort peerId)
    {
        RestoreRemoteObserver(peerId);
        if (phase is SpectatePhase.Observing or SpectatePhase.TransitioningToTarget && targetPlayerId == peerId)
        {
            string leftName = targetPlayerName;
            log($"[spectate] peerDisconnected.watched id={peerId} name=\"{leftName}\"");
            Say(Tf("观战目标 {0} 已离开房间，正在返回最后重生点…", leftName));
            BeginUnwatch("target-disconnected");
        }
    }

    private void OnDisconnected()
    {
        RestoreAllRemoteObservers();
        pendingQuery = null;
        if (phase is SpectatePhase.Observing or SpectatePhase.TransitioningToTarget)
        {
            log("[spectate] local.disconnected while watching -> returning to saved respawn");
            BeginUnwatch("local-disconnected");
        }
    }

    private void AbortImmediately(string reason)
    {
        StopRoutines();
        pendingQuery = null;
        ReleaseObserverBody(restoreControlNow: true);
        RestoreAllRemoteObservers();
        phase = SpectatePhase.Inactive;
        targetPlayerId = null;
        targetPlayerName = "";
        targetScene = "";
        lastObservedTargetScene = "";
        targetSceneMismatchSince = -1f;
        savedAnchor = null;
        lastStatus = $"aborted:{reason}";
        getClient()?.PublishLocalState(observing: false, null, ResolveLocalBaseScene());
        log($"[spectate] aborted reason={reason}");
    }

    // ---- Body Lock / Restore ----

    private void HoldObserverBody(HeroController hero)
    {
        if (lockedHero != null && lockedHero != hero)
            ReleaseObserverBody(restoreControlNow: false);

        lockedHero = hero;
        var rb = hero.GetComponent<Rigidbody2D>();
        savedSimulated = rb == null || rb.simulated;
        savedNoDamage = HeroTakeNoDamageField?.GetValue(hero) is bool b && b;
        savedHeroBoxInactive = HeroBox.Inactive;

        disabledHeroColliders.Clear();
        foreach (var col in hero.GetComponents<Collider2D>())
        {
            if (col != null && col.enabled)
            {
                col.enabled = false;
                disabledHeroColliders.Add(col);
            }
        }

        hero.SetHeroParent(null);
        hero.RelinquishControl();
        hero.IgnoreInput();
        hero.AffectedByGravity(false);
        HeroTakeNoDamageField?.SetValue(hero, true);
        HeroBox.Inactive = true;
        if (rb != null)
        {
            rb.linearVelocity = Vector2.zero;
            rb.simulated = false;
        }
        localHide.Hide(hero.gameObject);
    }

    private void ReinforceObserverBody(HeroController hero)
    {
        if (!hero.controlReqlinquished) hero.RelinquishControl();
        if (hero.acceptingInput) hero.IgnoreInput();
        HeroTakeNoDamageField?.SetValue(hero, true);
        HeroBox.Inactive = true;
        if (hero.GetComponent<Rigidbody2D>() is { } rb)
        {
            rb.linearVelocity = Vector2.zero;
            if (rb.simulated) rb.simulated = false;
        }
        localHide.Hide(hero.gameObject);
    }

    private void ReleaseObserverBody(bool restoreControlNow)
    {
        var hero = lockedHero ?? HeroController.UnsafeInstance;
        if (hero != null)
        {
            foreach (var col in disabledHeroColliders)
                if (col != null) col.enabled = true;
            disabledHeroColliders.Clear();

            HeroTakeNoDamageField?.SetValue(hero, savedNoDamage);
            HeroBox.Inactive = savedHeroBoxInactive;

            if (hero.GetComponent<Rigidbody2D>() is { } rb)
            {
                rb.simulated = savedSimulated;
                rb.linearVelocity = Vector2.zero;
            }
            hero.AffectedByGravity(true);

            if (restoreControlNow && !hero.cState.dead)
            {
                hero.RegainControl();
                hero.AcceptInput();
                hero.StartAnimationControl();
            }
        }
        else
        {
            disabledHeroColliders.Clear();
        }
        lockedHero = null;

        localHide.Restore();

        if (activeCamera != null && cameraCaptured)
        {
            try
            {
                activeCamera.StopFreeze(true);
                activeCamera.SetMode(savedCameraMode);
                activeCamera.PositionToHero(false);
            }
            catch { }
        }
        activeCamera = null;
        cameraCaptured = false;
        cameraSnapped = false;
    }

    private void FinalizeLocalHeroAfterReturn()
    {
        localHide.Restore();
        foreach (var col in disabledHeroColliders)
            if (col != null) col.enabled = true;
        disabledHeroColliders.Clear();
        lockedHero = null;

        var hero = HeroController.UnsafeInstance;
        if (hero != null)
        {
            hero.gameObject.SetActive(true);
            hero.enabled = true;
            HeroTakeNoDamageField?.SetValue(hero, false);
            HeroBox.Inactive = false;
            if (hero.GetComponent<Rigidbody2D>() is { } rb)
            {
                rb.simulated = true;
                rb.linearVelocity = Vector2.zero;
            }
            foreach (var col in hero.GetComponents<Collider2D>())
                if (col != null) col.enabled = true;
            foreach (var r in hero.GetComponentsInChildren<Renderer>(true))
                if (r != null) r.forceRenderingOff = false;

            if (!hero.CanInput() && hero.cState != null && !hero.cState.dead)
            {
                hero.RegainControl();
                hero.AcceptInput();
                hero.StartAnimationControl();
            }
        }

        var cam = GameCameras.instance != null ? GameCameras.instance.cameraController : null;
        if (cam != null)
        {
            try
            {
                if (cam.mode == CameraController.CameraMode.FROZEN)
                {
                    cam.StopFreeze(true);
                    cam.SetMode(CameraController.CameraMode.FOLLOWING);
                    cam.PositionToHero(false);
                }
            }
            catch { }
        }
        activeCamera = null;
        cameraCaptured = false;
        cameraSnapped = false;
    }

    // ---- Remote Observer Avatar Hiding ----

    private void SyncRemoteObserverHides()
    {
        var client = getClient();
        var api = client?.Api ?? RoomPlugin.Client?.Api;
        if (client == null || api == null || !client.IsConnected)
        {
            if (remoteObserverHides.Count > 0) RestoreAllRemoteObservers();
            return;
        }

        // Restore any peer who is no longer observing or left local scene.
        foreach (var id in remoteObserverHides.Keys.ToArray())
        {
            var player = api.ClientManager.GetPlayer(id);
            if (!client.IsPeerObserving(id) || player == null || !player.IsInLocalScene || player.PlayerContainer == null)
                RestoreRemoteObserver(id);
        }

        // Hide every remote peer currently observing in our scene.
        foreach (var kv in client.PeerStates)
        {
            if (!kv.Value.Observing) continue;
            var player = api.ClientManager.GetPlayer(kv.Key);
            if (player == null || !player.IsInLocalScene || player.PlayerContainer == null) continue;

            if (!remoteObserverHides.TryGetValue(kv.Key, out var hide))
                remoteObserverHides[kv.Key] = hide = new RescueVisualHide();
            hide.Hide(player.PlayerContainer);
        }
    }

    private void RestoreRemoteObserver(ushort peerId)
    {
        if (!remoteObserverHides.TryGetValue(peerId, out var hide)) return;
        hide.Restore();
        remoteObserverHides.Remove(peerId);
    }

    private void RestoreAllRemoteObservers()
    {
        foreach (var hide in remoteObserverHides.Values)
            hide.Restore();
        remoteObserverHides.Clear();
    }

    // ---- Camera Target Position Resolution ----

    private Vector3? TryResolveTargetWorldPosition()
    {
        if (!targetPlayerId.HasValue) return null;
        ushort watchedId = targetPlayerId.Value;

        var api = getClient()?.Api ?? RoomPlugin.Client?.Api;
        var player = api?.ClientManager.GetPlayer(watchedId);
        if (player != null && player.IsInLocalScene)
        {
            var obj = player.PlayerObject != null ? player.PlayerObject : player.PlayerContainer;
            if (obj != null && obj.activeInHierarchy)
                return obj.transform.position;
        }

        // Fallback 1: fresh Room presence coordinates
        if (RoomPlugin.Client is { IsConnected: true } room)
        {
            foreach (var row in room.Teammates())
            {
                if (row.Own || row.Offline || row.Presence is not { HasPosition: true } p) continue;
                if (p.Player == watchedId)
                    return new Vector3(p.X, p.Y, 0f);
            }
        }

        // Fallback 2: RescueClient peer coordinates
        if (RescuePlugin.Client is { Connected: true } rescue &&
            rescue.Peers.TryGetValue(watchedId, out var rp) &&
            RescueClient.Now - rp.Seen < 3.0)
        {
            return new Vector3(rp.X, rp.Y, 0f);
        }

        if (Time.unscaledTime - lastFallbackPosLogAt > 5f)
        {
            lastFallbackPosLogAt = Time.unscaledTime;
            log($"[spectate] camera.targetPosMissing target={watchedId} name=\"{targetPlayerName}\"");
        }
        return null;
    }

    // ---- Harmony Hooks ----

    private static bool BeforeTakeDamage() =>
        active is not { phase: not SpectatePhase.Inactive };

    private static bool BeforeDie(object __1, ref IEnumerator __result)
    {
        if (active is not { phase: not SpectatePhase.Inactive } ||
            !(PersonalDeathContext.IsNormalOrFrost(__1) || PersonalDeathContext.IsSalt(__1))) return true;
        __result = EmptyRoutine();
        return false;
    }

    private static bool BeforeRegainControl() =>
        active is not { phase: SpectatePhase.Observing };

    private static void AfterCanInput(ref bool __result)
    {
        if (active is { phase: SpectatePhase.Observing })
            __result = false;
    }

    private static void BeforeCameraLateUpdate(CameraController __instance)
    {
        if (active is not { phase: SpectatePhase.Observing } rt || __instance == null) return;
        if (!rt.cameraCaptured || !ReferenceEquals(rt.activeCamera, __instance))
        {
            rt.activeCamera = __instance;
            rt.savedCameraMode = __instance.mode;
            rt.cameraCaptured = true;
            rt.cameraSnapped = false;
        }
        __instance.SetMode(CameraController.CameraMode.FROZEN);
    }

    private static void AfterCameraLateUpdate(CameraController __instance)
    {
        if (active is not { phase: SpectatePhase.Observing } rt || !ReferenceEquals(__instance, rt.activeCamera))
            return;

        var targetPos = rt.TryResolveTargetWorldPosition();
        if (!targetPos.HasValue) return;

        var desired = __instance.KeepWithinSceneBounds(targetPos.Value);
        desired.z = __instance.transform.position.z;

        Vector3 current = __instance.transform.position;
        if (!rt.cameraSnapped || Vector2.Distance(current, desired) > 18f)
        {
            __instance.transform.position = desired;
            rt.cameraSnapped = true;
        }
        else
        {
            float t = Mathf.Clamp01(Time.unscaledDeltaTime * 10f);
            Vector3 next = Vector3.Lerp(current, desired, t);
            next.z = desired.z;
            __instance.transform.position = next;
        }
    }

    private static IEnumerator EmptyRoutine()
    {
        yield break;
    }

    // ---- Respawn Anchor & Peer Helpers ----

    private static SavedRespawnAnchor CaptureLocalRespawnAnchor()
    {
        var pd = PlayerData.instance;
        string currentScene = ResolveLocalBaseScene();
        if (pd == null)
            return SavedRespawnAnchor.Capture(null, null, 0, null, null, -1, currentScene);

        return SavedRespawnAnchor.Capture(
            pd.respawnScene,
            pd.respawnMarkerName,
            pd.respawnType,
            pd.tempRespawnScene,
            pd.tempRespawnMarker,
            pd.tempRespawnType,
            currentScene);
    }

    private void EnforceSavedRespawnAnchor()
    {
        if (!savedAnchor.HasValue || PlayerData.instance is not { } pd) return;
        var a = savedAnchor.Value;
        if (pd.respawnScene != a.RespawnScene || pd.respawnMarkerName != a.RespawnMarkerName || pd.respawnType != a.RespawnType)
        {
            ApplyRespawnAnchor(pd, a);
        }
    }

    private static void ApplyRespawnAnchor(PlayerData pd, SavedRespawnAnchor anchor)
    {
        pd.respawnScene = anchor.RespawnScene;
        pd.respawnMarkerName = anchor.RespawnMarkerName;
        pd.respawnType = anchor.RespawnType;
        if (anchor.HasTempRespawn)
        {
            pd.tempRespawnScene = anchor.TempRespawnScene;
            pd.tempRespawnMarker = anchor.TempRespawnMarker;
            pd.tempRespawnType = anchor.TempRespawnType;
        }
        else
        {
            pd.ResetTempRespawn();
        }
        pd.nonLethalRespawnScene = null;
        pd.nonLethalRespawnMarker = null;
        pd.nonLethalRespawnType = -1;
    }

    private List<WatchPeerCandidate> CollectOnlinePeers()
    {
        var byId = new Dictionary<ushort, WatchPeerCandidate>();
        var spectateClient = getClient();
        string localBase = ResolveLocalBaseScene();

        if (RoomPlugin.Client is { IsConnected: true } room)
        {
            var sceneById = new Dictionary<ushort, string>();
            foreach (var sample in room.SnapshotPresenceSamples())
                if (sample.Connected) sceneById[sample.Id] = sample.Scene ?? "";

            foreach (var (id, name) in room.OnlineTeammateNames())
            {
                string sc = sceneById.TryGetValue(id, out var s) ? s : "";
                bool obs = spectateClient?.IsPeerObserving(id) == true;
                byId[id] = new WatchPeerCandidate(id, name, sc, connected: true, isObserving: obs);
            }
        }

        var api = spectateClient?.Api ?? RoomPlugin.Client?.Api;
        if (api != null)
        {
            foreach (var p in api.ClientManager.Players)
            {
                if (p == null) continue;
                bool obs = spectateClient?.IsPeerObserving(p.Id) == true;
                if (byId.TryGetValue(p.Id, out var existing))
                {
                    string bestScene = !string.IsNullOrEmpty(existing.Scene)
                        ? existing.Scene
                        : (p.IsInLocalScene ? localBase : "");
                    string bestName = !string.IsNullOrEmpty(existing.Name) ? existing.Name : (p.Username ?? "");
                    byId[p.Id] = new WatchPeerCandidate(p.Id, bestName, bestScene, connected: true, isObserving: obs);
                }
                else
                {
                    byId[p.Id] = new WatchPeerCandidate(
                        p.Id,
                        p.Username ?? "",
                        p.IsInLocalScene ? localBase : "",
                        connected: true,
                        isObserving: obs);
                }
            }
        }

        if (RescuePlugin.Client is { Connected: true } rescue)
        {
            foreach (var kv in rescue.Peers)
            {
                var rp = kv.Value;
                if (rp == null) continue;
                if (byId.TryGetValue(kv.Key, out var existing) && string.IsNullOrEmpty(existing.Scene) && !string.IsNullOrEmpty(rp.Scene))
                {
                    byId[kv.Key] = new WatchPeerCandidate(existing.Id, existing.Name, rp.Scene, true, existing.IsObserving);
                }
            }
        }

        return byId.Values.ToList();
    }

    private bool IsPeerConnected(ushort peerId)
    {
        var api = getClient()?.Api ?? RoomPlugin.Client?.Api;
        if (api?.ClientManager.GetPlayer(peerId) != null) return true;
        if (RoomPlugin.Client is { IsConnected: true } room)
        {
            foreach (var sample in room.SnapshotPresenceSamples())
                if (sample.Id == peerId && sample.Connected) return true;
        }
        return false;
    }

    private bool IsPeerInLocalScene(ushort peerId, string reportedScene, string localBaseScene)
    {
        var api = getClient()?.Api ?? RoomPlugin.Client?.Api;
        if (api?.ClientManager.GetPlayer(peerId) is { IsInLocalScene: true })
            return true;
        if (!string.IsNullOrEmpty(reportedScene) && !string.IsNullOrEmpty(localBaseScene))
            return string.Equals(NormalizeScene(reportedScene), localBaseScene, StringComparison.Ordinal);
        return false;
    }

    private string ResolvePeerScene(ushort peerId)
    {
        if (RoomPlugin.Client is { IsConnected: true } room)
        {
            foreach (var sample in room.SnapshotPresenceSamples())
                if (sample.Id == peerId && sample.Connected && !string.IsNullOrEmpty(sample.Scene))
                    return sample.Scene;
        }
        if (RescuePlugin.Client is { Connected: true } rescue &&
            rescue.Peers.TryGetValue(peerId, out var rp) && !string.IsNullOrEmpty(rp.Scene))
        {
            return rp.Scene;
        }
        var api = getClient()?.Api ?? RoomPlugin.Client?.Api;
        if (api?.ClientManager.GetPlayer(peerId) is { IsInLocalScene: true })
            return ResolveLocalBaseScene();
        return "";
    }

    private static bool IsTargetDown(ushort peerId)
    {
        if (RescuePlugin.Client is { Connected: true } rescue &&
            rescue.Peers.TryGetValue(peerId, out var rp) &&
            rp.Life is RescueLife.Down or RescueLife.Spectating)
            return true;
        if (RoomPlugin.Client is { IsConnected: true } room)
        {
            foreach (var s in room.SnapshotPresenceSamples())
                if (s.Id == peerId && s.Connected && s.Dead) return true;
        }
        return false;
    }

    private static ushort? TryGetLocalPlayerId()
    {
        if (RoomPlugin.Client is { } room && room.TryGetLocalParticipant(out ushort id, out _))
            return id;
        if (RescuePlugin.Client is { Connected: true } rescue)
            return rescue.LocalId;
        return null;
    }

    private static string TryGetLocalPlayerName()
    {
        if (RoomPlugin.Client is { IsConnected: true } room)
        {
            foreach (var row in room.Teammates())
                if (row.Own && !string.IsNullOrWhiteSpace(row.Name)) return row.Name;
        }
        return "";
    }

    private static string? ResolveEntryGate(string sceneName)
    {
        if (string.IsNullOrWhiteSpace(sceneName)) return null;
        try
        {
            var map = SceneTeleportMap.GetTeleportMap();
            if (map == null || !map.TryGetValue(sceneName, out var info) || info == null) return null;
            if (info.TransitionGates != null && info.TransitionGates.Count > 0)
                return info.TransitionGates.FirstOrDefault(g => !string.IsNullOrEmpty(g)) ?? "left1";
            return "left1";
        }
        catch { return null; }
    }

    private static string ResolveLocalBaseScene()
    {
        try
        {
            string raw = UnitySceneManager.GetActiveScene().name;
            return string.IsNullOrEmpty(raw) ? "" : (GameManager.GetBaseSceneName(raw) ?? raw);
        }
        catch { return ""; }
    }

    private static string NormalizeScene(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        try { return GameManager.GetBaseSceneName(raw!) ?? raw!; }
        catch { return raw!; }
    }

    private void StopTransitionRoutine()
    {
        if (transitionRoutine != null)
        {
            coroutineHost.StopCoroutine(transitionRoutine);
            transitionRoutine = null;
        }
    }

    private void StopRoutines()
    {
        StopTransitionRoutine();
        if (unwatchRoutine != null)
        {
            coroutineHost.StopCoroutine(unwatchRoutine);
            unwatchRoutine = null;
        }
    }

    // ---- Localization, Chat, and HUD Styling ----

    private static string T(string zh) => UxPlugin.Instance?.Translate(zh) ?? zh;
    private static string Tf(string zh, params object[] args) =>
        UxPlugin.Instance?.TranslateFormat(zh, args) ?? string.Format(CultureInfo.InvariantCulture, zh, args);
    private static string FormatSceneLabel(string scene) =>
        UxPlugin.Instance?.FormatSceneLocation(scene) ?? scene;

    private string DescribeRejectReason(WatchRejectReason reason, string? targetName = null) => reason switch
    {
        WatchRejectReason.NotConnected => T("未连接到联机房间，无法使用观战"),
        WatchRejectReason.RescueActive => T("当前处于倒地救援或重置流程中，无法进入观战"),
        WatchRejectReason.EmergencyRecoveryActive => T("当前正在执行紧急回椅恢复，无法进入观战"),
        WatchRejectReason.AlreadyTransitioning => T("正在切换观战场景，请稍候…"),
        WatchRejectReason.AlreadyReturning => T("正在返回最后重生点，请稍候…"),
        WatchRejectReason.TargetIsObserving => Tf("目标队友 {0} 正在观战中，无法作为观战目标", targetName ?? ""),
        WatchRejectReason.AlreadyWatchingTarget => Tf("当前已在观战 {0}", targetName ?? ""),
        WatchRejectReason.NotWatching => T("当前未在观战中"),
        _ => T("当前状态无法进入观战")
    };

    private string DescribeResolveError(WatchResolveError err, string query, IReadOnlyList<string> ambiguous) => err switch
    {
        WatchResolveError.SelfTarget => T("不能观战自己"),
        WatchResolveError.NoTeammates => T("房间里没有其他在线队友"),
        WatchResolveError.DuplicateExact => Tf("存在同名队友：{0}", query),
        WatchResolveError.AmbiguousPrefix => Tf("匹配到多位队友：{0}", string.Join("、", ambiguous)),
        _ => Tf("找不到在线队友：{0}", query)
    };

    private void Say(string message)
    {
        var chat = getClient()?.Api?.UiManager?.ChatBox ?? RoomPlugin.Client?.Api?.UiManager?.ChatBox;
        if (chat == null) return;
        try
        {
            chat.AddMessage(message.StartsWith("SilkConnect", StringComparison.Ordinal)
                ? message
                : "SilkConnect: " + message);
        }
        catch { }
    }

    private void ShowToast(string message, float seconds)
    {
        toastText = message;
        toastUntil = Time.unscaledTime + seconds;
    }

    private void EnsureStyles()
    {
        var titleFont = UxPlugin.Instance?.ResolveUiFont(isTitle: true);
        var bodyFont = UxPlugin.Instance?.ResolveUiFont(isTitle: false);

        if (bannerBgTex == null)
        {
            bannerBgTex = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave };
            bannerBgTex.SetPixel(0, 0, new Color(0.05f, 0.04f, 0.06f, 0.84f));
            bannerBgTex.Apply();
        }
        if (toastBgTex == null)
        {
            toastBgTex = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave };
            toastBgTex.SetPixel(0, 0, new Color(0.08f, 0.05f, 0.07f, 0.88f));
            toastBgTex.Apply();
        }

        bannerBoxStyle ??= new GUIStyle(GUI.skin.box)
        {
            normal = { background = bannerBgTex }
        };
        bannerTitleStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 16,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            normal = { textColor = new Color(0.97f, 0.91f, 0.84f, 1f) }
        };
        bannerSubStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 13,
            alignment = TextAnchor.MiddleCenter,
            normal = { textColor = new Color(0.84f, 0.72f, 0.66f, 0.95f) }
        };
        toastStyle ??= new GUIStyle(GUI.skin.box)
        {
            fontSize = 14,
            alignment = TextAnchor.MiddleCenter,
            normal = { background = toastBgTex, textColor = new Color(0.96f, 0.92f, 0.86f, 1f) }
        };

        if (titleFont != null) bannerTitleStyle.font = titleFont;
        if (bodyFont != null)
        {
            bannerSubStyle.font = bodyFont;
            toastStyle.font = bodyFont;
        }
    }
}
#endif
