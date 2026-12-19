#if WITH_SSMP
// Local F9 Diagnostics Panel, Two-Step Transient Lock Recovery, and Ctrl+Alt+F12 Emergency Bench Recovery.
// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// src/HollowConnect/CoopRuntime.cs (F9 panel & export), CoopDebugCommand.cs, and EmergencyBenchRecovery.cs.
// Adapted for Hollow Knight: Silksong 1.0.30000 (Steam build 22479045):
// - Clears tempRespawnScene/nonLethalRespawnScene so GameManager.GetRespawnInfo routes to the safe bench.
// - Resolves Bonetown/RestBench when intact, falling back to Bone_04/RestBench during Skull King invasion or Act 3.
// - Uses Unity 6 Rigidbody2D.linearVelocity and Silksong HeroBox.Inactive.

using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using SilkConnect.Rescue;
using SilkConnect.Room;
using SSMP.Api.Client;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilkConnect.Ux;

internal sealed class DiagnosticsAndRecovery
{
    private const string PatchId = "org.silkconnect.ux.recovery";

    private static readonly FieldInfo? NativeSceneLoad = NativeField("sceneLoad");
    private static readonly FieldInfo? NativeLoading = NativeField("isLoading");
    private static readonly FieldInfo? NativeManualStart = NativeField("waitForManualLevelStart");
    private static readonly FieldInfo? NativeTransition = NativeField("<IsInSceneTransition>k__BackingField");
    private static readonly FieldInfo? NativeTimeSlowed = NativeField("timeSlowedCount");

    private static DiagnosticsAndRecovery? active;

    private readonly MonoBehaviour coroutineHost;
    private readonly UxLocalizationRuntime localization;
    private readonly Func<IClientApi?> getApi;
    private readonly Func<TeammateLocatorOverlay?> getLocator;
    private readonly Func<bool> emergencyEnabled;
    private readonly Func<bool> isChatOpen;
    private readonly Action<string> log;

    private readonly UxDebugEventRing events = new(128);
    private Harmony? harmony;
    private SilkSafetySnapshot? sampled;
    private string lastSignature = "";
    private float nextSample;
    private bool panelOpen;
    private bool recoveryArmed;
    private bool emergencyArmed;
    private Vector2 scroll;
    private string lastExportPath = "";

    private bool emergencyActive;
    private bool emergencyAllowsNativeLoad;
    private IEnumerator? trackedTransition;
    private SceneLoad? trackedLoader;
    private string bannerText = "";
    private float bannerUntil;

    private GUIStyle? windowStyle;
    private GUIStyle? labelStyle;
    private GUIStyle? headerStyle;
    private GUIStyle? riskStyle;
    private GUIStyle? buttonStyle;
    private GUIStyle? bannerStyle;
    private Texture2D? darkBg;
    private Texture2D? btnBg;
    private Texture2D? btnHoverBg;
    private Texture2D? bannerBg;

    internal bool PanelOpen => panelOpen;
    internal bool EmergencyActive => emergencyActive;
    internal string LastExportPath => lastExportPath;
    internal int EventCount => events.Count;
    internal string LastEmergencyResult { get; private set; } = "";

    internal DiagnosticsAndRecovery(
        MonoBehaviour coroutineHost,
        UxLocalizationRuntime localization,
        Func<IClientApi?> getApi,
        Func<TeammateLocatorOverlay?> getLocator,
        Func<bool> emergencyEnabled,
        Func<bool> isChatOpen,
        Action<string> log)
    {
        this.coroutineHost = coroutineHost;
        this.localization = localization;
        this.getApi = getApi;
        this.getLocator = getLocator;
        this.emergencyEnabled = emergencyEnabled;
        this.isChatOpen = isChatOpen;
        this.log = log;
    }

    internal void Install()
    {
        active = this;
        try
        {
            harmony = new Harmony(PatchId);
            var transitionRoutine = AccessTools.Method(typeof(GameManager), "BeginSceneTransitionRoutine",
                new[] { typeof(GameManager.SceneLoadInfo) });
            if (transitionRoutine != null)
            {
                harmony.Patch(transitionRoutine,
                    prefix: new HarmonyMethod(typeof(DiagnosticsAndRecovery), nameof(BeforeSceneTransitionRoutine)),
                    postfix: new HarmonyMethod(typeof(DiagnosticsAndRecovery), nameof(AfterSceneTransitionRoutine)));
            }
            GameManager.SceneTransitionBegan += OnNativeSceneTransitionBegan;
            RecordEvent("ux-diagnostics-ready");
        }
        catch (Exception ex)
        {
            log($"[ux] diagnostics.installFailed error={ex.GetType().Name}: {ex.Message}");
        }
    }

    internal void Dispose()
    {
        GameManager.SceneTransitionBegan -= OnNativeSceneTransitionBegan;
        harmony?.UnpatchSelf();
        harmony = null;
        if (darkBg != null) UnityEngine.Object.Destroy(darkBg);
        if (btnBg != null) UnityEngine.Object.Destroy(btnBg);
        if (btnHoverBg != null) UnityEngine.Object.Destroy(btnHoverBg);
        if (bannerBg != null) UnityEngine.Object.Destroy(bannerBg);
        darkBg = btnBg = btnHoverBg = bannerBg = null;
        if (ReferenceEquals(active, this)) active = null;
    }

    internal void RecordEvent(string code, UxDebugSeverity severity = UxDebugSeverity.Info, string detail = "")
    {
        string scene = "";
        try { scene = UnitySceneManager.GetActiveScene().name; } catch { }
        events.Add(Time.realtimeSinceStartup, severity, code, scene, detail);
    }

    internal void TogglePanel() => SetPanelOpen(!panelOpen);

    internal void SetPanelOpen(bool open)
    {
        panelOpen = open;
        recoveryArmed = false;
        emergencyArmed = false;
        if (panelOpen)
        {
            sampled = BuildSnapshot();
            RecordEvent("debug-panel-opened");
        }
        log($"[ux] diag.panel open={panelOpen}");
    }

    internal void Tick()
    {
        // Emergency shortcut checked BEFORE pause, gameplay, chat, and connection guards.
        if (EmergencyShortcutPressed())
        {
            if (emergencyEnabled())
                RequestEmergencyBenchRecovery();
            else
                ShowBanner(localization.T("紧急回椅已禁用；可在 F8 设置中开启"), 6f);
        }

        if (Time.unscaledTime < nextSample) return;
        nextSample = Time.unscaledTime + 0.5f;
        var snap = BuildSnapshot();
        sampled = snap;

        string sig = string.Join("|",
            snap.SceneName, snap.IsInSceneTransition, snap.HasActiveSceneLoad, snap.HasFinishedEnteringScene,
            snap.HeroAcceptingInput, snap.HeroControlRelinquished, snap.HeroBoxInactive, snap.BodySimulated,
            snap.HeroInPosition, snap.HeroTransitioning, snap.TransitionState,
            snap.RescueDown, snap.RescueSpectating, snap.RescueReturning, snap.RescueResetting, snap.EmergencyBenchActive);
        if (sig != lastSignature)
        {
            lastSignature = sig;
            var risks = snap.RiskCodes();
            if (risks.Count > 0)
                RecordEvent("state-risk", UxDebugSeverity.Warning, string.Join(",", risks));
        }
    }

    internal bool HandleInput(Event evt, KeyCode toggleKey)
    {
        if (evt.type != EventType.KeyDown) return false;
        if (isChatOpen()) return false;

        if (toggleKey != KeyCode.None && evt.keyCode == toggleKey && !evt.control && !evt.alt && !evt.shift)
        {
            TogglePanel();
            evt.Use();
            return true;
        }
        return false;
    }

    internal SilkSafetySnapshot BuildSnapshot()
    {
        var gm = GameManager.UnsafeInstance;
        var hero = HeroController.UnsafeInstance;
        var cam = GameCameras.SilentInstance?.cameraController;
        var pd = PlayerData.instance;
        var body = hero != null ? hero.GetComponent<Rigidbody2D>() : null;
        var api = getApi();
        var room = RoomPlugin.Client;
        var rescue = RescuePlugin.Client;
        var locator = getLocator();

        var snap = new SilkSafetySnapshot
        {
            SceneName = SafeActiveSceneName(),
            GameManagerScene = gm != null ? gm.sceneName ?? "" : "",
            EntryGateName = gm != null ? gm.entryGateName ?? "" : "",
            GameStateName = gm != null ? gm.GameState.ToString() : "",
            ProfileId = gm != null ? gm.profileID : 0,
            IsInSceneTransition = gm != null && gm.IsInSceneTransition,
            HasActiveSceneLoad = gm != null && NativeSceneLoad?.GetValue(gm) != null,
            HasFinishedEnteringScene = gm != null && gm.HasFinishedEnteringScene,
            RespawningHero = gm != null && gm.RespawningHero,
            IsPaused = gm != null && gm.isPaused,
            HeroInPosition = hero != null && hero.isHeroInPosition,
            HeroCanInput = hero != null && hero.CanInput(),
            HeroAcceptingInput = hero != null && hero.acceptingInput,
            HeroControlRelinquished = hero != null && hero.controlReqlinquished,
            HeroDead = hero != null && hero.cState != null && hero.cState.dead,
            HeroHazardDeath = hero != null && hero.cState != null && hero.cState.hazardDeath,
            HeroHazardRespawning = hero != null && hero.cState != null && hero.cState.hazardRespawning,
            HeroTransitioning = hero != null && hero.cState != null && hero.cState.transitioning,
            TransitionState = hero != null ? hero.transitionState.ToString() : "",
            HeroBoxInactive = HeroBox.Inactive,
            BodySimulated = body == null || body.simulated,
            CameraMode = cam != null ? cam.mode.ToString() : "",
            CameraFrozen = cam != null && cam.mode == CameraController.CameraMode.FROZEN,
            Connected = api?.NetClient.IsConnected == true || room?.IsConnected == true,
            PeerCount = api?.ClientManager?.Players?.Count ?? 0,
            LocalRttMs = room?.LocalRttMs ?? -1,
            LanguageCode = localization.ActiveLanguage,
            OffscreenVisibleCount = locator?.LastOffscreenCount ?? 0,
            RescueEnabled = rescue != null && rescue.RescueEnabled,
            RescueDown = rescue != null && rescue.Down,
            RescueSpectating = rescue != null && rescue.Spectating,
            RescueReturning = rescue != null && rescue.Returning,
            RescueResetting = rescue != null && rescue.Resetting,
            RescueChangingScene = rescue != null && rescue.ChangingScene,
            RescueRound = rescue?.Round ?? 0,
            EmergencyBenchActive = emergencyActive
        };

        if (pd != null)
        {
            snap.RespawnScene = pd.respawnScene ?? "";
            snap.RespawnMarkerName = pd.respawnMarkerName ?? "";
            snap.RespawnType = pd.respawnType;
            snap.TempRespawnScene = pd.tempRespawnScene ?? "";
            snap.DreamReturnScene = pd.dreamReturnScene ?? "";
            snap.AtBench = pd.atBench;
            snap.DisablePause = pd.disablePause;
            snap.BlackThreadWorld = pd.blackThreadWorld;
            snap.SkullKingInvaded = pd.skullKingInvaded;
            snap.SkullKingBenchMended = pd.skullKingBenchMended;
        }

        return snap;
    }

    internal string ExportReport()
    {
        try
        {
            string directory = Path.Combine(Application.persistentDataPath, "SilkConnect", "diagnostics");
            Directory.CreateDirectory(directory);
            string fileName = "diagnostic-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".json";
            string path = Path.Combine(directory, fileName);
            string payload = SafeDiagnosticsFormatter.Format(BuildSnapshot(), events.Snapshot(), DateTime.UtcNow.ToString("o"));
            File.WriteAllText(path, payload);
            lastExportPath = path;
            RecordEvent("diagnostic-exported");
            log($"[ux] diag.exported path={path} bytes={payload.Length}");
            return path;
        }
        catch (Exception ex)
        {
            RecordEvent("diagnostic-export-failed", UxDebugSeverity.Critical, ex.GetType().Name);
            log($"[ux] diag.exportFailed error={ex.GetType().Name}: {ex.Message}");
            return "";
        }
    }

    // Two-step controlled recovery: releases ONLY transient local input/control/physics locks.
    // Never calls SaveGame, ReadyForRespawn, or modifies progress/respawn fields.
    internal bool RecoverTransientState()
    {
        var gm = GameManager.UnsafeInstance;
        if (gm != null && (gm.IsInSceneTransition || NativeSceneLoad?.GetValue(gm) != null || gm.RespawningHero))
        {
            RecordEvent("recovery-skipped-transition", UxDebugSeverity.Warning);
            log("[ux] diag.recoverSkipped reason=scene-transition");
            return false;
        }

        RecordEvent("recovery-requested", UxDebugSeverity.Warning);
        var rescue = RescuePlugin.Client;
        bool inRescueLock = rescue != null && (rescue.Down || rescue.Spectating || rescue.Returning || rescue.Resetting);
        var hero = HeroController.UnsafeInstance;
        if (!inRescueLock && hero != null && hero.cState != null && !hero.cState.dead)
        {
            Room.TeammateTeleportRuntime.ReleaseEnvironmentalTraversalLocks(hero, log);
            HeroBox.Inactive = false;
            if (hero.GetComponent<Rigidbody2D>() is { } rb)
            {
                rb.simulated = true;
                rb.bodyType = RigidbodyType2D.Dynamic;
                rb.linearVelocity = Vector2.zero;
            }
            if (hero.controlReqlinquished) hero.RegainControl();
            if (!hero.acceptingInput) hero.AcceptInput();
            hero.StartAnimationControl();
            if (PlayerData.instance is { } pd && !pd.atBench) pd.disablePause = false;
            gm?.inputHandler?.AllowPause();
            gm?.inputHandler?.StartAcceptingInput();
        }
        RecordEvent("recovery-complete");
        log($"[ux] diag.recoverComplete inRescueLock={inRescueLock}");
        return true;
    }

    internal bool RequestEmergencyBenchRecovery()
    {
        if (emergencyActive) return false;
        var gm = GameManager.UnsafeInstance;
        var pd = PlayerData.instance;
        // Never operate on a title-screen singleton whose PlayerData belongs to a closed slot.
        if (gm == null || pd == null || gm.profileID <= 0 ||
            gm.GameState == GameState.MAIN_MENU || gm.GameState == GameState.INACTIVE)
        {
            log("[ux] emergency.rejected reason=no-active-slot");
            return false;
        }

        var target = EmergencyBenchTargetResolver.Resolve(pd.blackThreadWorld, pd.skullKingInvaded, pd.skullKingBenchMended);
        emergencyActive = true;
        LastEmergencyResult = "running";
        RecordEvent("emergency-bench-requested", UxDebugSeverity.Warning, target.Scene + "/" + target.Marker);
        ShowBanner(localization.Tf("紧急脱离：正在断开联机并返回安全长椅（{0}）…", target.Scene), 20f);
        log($"[ux] emergency.requested slot={gm.profileID} target={target.Scene}/{target.Marker}");
        coroutineHost.StartCoroutine(RunEmergencyRecovery(ExecuteEmergencyBenchRecovery(gm, pd, gm.profileID, target)));
        return true;
    }

    private IEnumerator RunEmergencyRecovery(IEnumerator routine)
    {
        try
        {
            while (true)
            {
                object? current;
                try
                {
                    if (!routine.MoveNext()) break;
                    current = routine.Current;
                }
                catch (Exception ex)
                {
                    LastEmergencyResult = "failed:" + ex.GetType().Name;
                    RecordEvent("emergency-bench-failed", UxDebugSeverity.Critical, ex.GetType().Name);
                    ShowBanner(localization.T("紧急回椅未完成；可按 F9 导出诊断后重试"), 15f);
                    log($"[ux] emergency.failed error={ex.GetType().Name}: {ex.Message}");
                    break;
                }
                yield return current;
            }
        }
        finally
        {
            (routine as IDisposable)?.Dispose();
            emergencyActive = false;
            emergencyAllowsNativeLoad = false;
        }
    }

    private IEnumerator ExecuteEmergencyBenchRecovery(GameManager gm, PlayerData pd, int slot, EmergencyBenchTarget target)
    {
        // Always yield one frame so repeated key presses cannot overlap.
        yield return null;
        RequireEmergencySlot(gm, pd, slot);

        // 0. Abort any voluntary spectating state so its camera/body hooks do not fight bench recovery.
        Spectate.SpectateRuntime.ForceCancelForExternalRecovery("emergency-bench");

        // 1. Disconnect multiplayer cleanly (cancels active sessions or in-flight handshakes).
        var api = getApi();
        if (api != null)
        {
            api.ClientManager.Disconnect();
            if (api.NetClient.IsConnected)
                throw new InvalidOperationException("Client did not disconnect");
        }
        ResumeGameForEmergency(gm);

        // 2. Never discard a live Unity SceneLoad AsyncOperation; allow it to finish cleanly.
        if (NativeSceneLoad?.GetValue(gm) is SceneLoad loading)
        {
            RecordEvent("emergency-bench-wait-native-load", UxDebugSeverity.Warning);
            if (ReferenceEquals(loading, trackedLoader) && trackedTransition != null)
            {
                gm.StopCoroutine(trackedTransition);
                loading.IsFetchAllowed = true;
                loading.IsActivationAllowed = true;
            }
            float loadDeadline = Time.realtimeSinceStartup + 45f;
            while (NativeSceneLoad.GetValue(gm) != null)
            {
                RequireEmergencySlot(gm, pd, slot);
                if (Time.realtimeSinceStartup >= loadDeadline)
                    throw new TimeoutException("Native scene loading did not finish");
                yield return null;
            }
        }

        RequireEmergencySlot(gm, pd, slot);
        float heroDeadline = Time.realtimeSinceStartup + 15f;
        while (HeroController.UnsafeInstance == null && Time.realtimeSinceStartup < heroDeadline)
            yield return null;
        RequireEmergencySlot(gm, pd, slot);
        var hero = HeroController.UnsafeInstance ?? throw new InvalidOperationException("No loaded hero");

        // 3. Clear stale transition/loading coroutines and flags before requesting respawn.
        gm.StopAllCoroutines();
        hero.StopAllCoroutines();
        NativeLoading?.SetValue(gm, false);
        NativeManualStart?.SetValue(gm, false);
        NativeTransition?.SetValue(gm, false);
        NativeTimeSlowed?.SetValue(gm, 0);
        gm.RespawningHero = false;
        ResumeGameForEmergency(gm);

        hero.gameObject.SetActive(true);
        hero.enabled = true;
        Room.TeammateTeleportRuntime.ReleaseEnvironmentalTraversalLocks(hero, log);
        hero.ResetState();
        hero.SetHeroParent(null);
        hero.transitionState = HeroTransitionState.WAITING_TO_TRANSITION;
        hero.RegainControl();
        hero.StartAnimationControl();
        hero.AcceptInput();
        AccessTools.Field(typeof(HeroController), "takeNoDamage").SetValue(hero, false);
        HeroBox.Inactive = false;
        if (hero.GetComponent<Rigidbody2D>() is { } body)
        {
            body.simulated = true;
            body.bodyType = RigidbodyType2D.Dynamic;
            body.linearVelocity = Vector2.zero;
        }
        foreach (var renderer in hero.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null) continue;
            renderer.enabled = true;
            renderer.forceRenderingOff = false;
        }
        pd.disablePause = false;
        pd.atBench = false;

        // 4. Write Silksong respawn target and clear temp/non-lethal overrides using native ResetTempRespawn
        // (Silksong HeroController.Respawn skips bench sitting if tempRespawnType == 0; ResetTempRespawn sets -1).
        pd.respawnScene = target.Scene;
        pd.respawnMarkerName = target.Marker;
        pd.respawnType = target.RespawnType;
        pd.ResetTempRespawn();
        pd.nonLethalRespawnScene = null;
        pd.nonLethalRespawnMarker = null;
        pd.nonLethalRespawnType = -1;
        pd.dreamReturnScene = "";
        pd.bossReturnEntryGate = "";

        int originHandle = UnitySceneManager.GetActiveScene().handle;
        emergencyAllowsNativeLoad = true;
        try { gm.ReadyForRespawn(false); }
        finally { emergencyAllowsNativeLoad = false; }
        RecordEvent("emergency-bench-native-load-requested", UxDebugSeverity.Info, target.Scene);

        // 5. Wait for verified native bench arrival before saving.
        float arrivalDeadline = Time.realtimeSinceStartup + 45f;
        while (!AtEmergencyBench(gm, pd, originHandle, target.Scene))
        {
            RequireEmergencySlot(gm, pd, slot);
            if (Time.realtimeSinceStartup >= arrivalDeadline)
                throw new TimeoutException($"Safe bench arrival ({target.Scene}) was not confirmed");
            yield return null;
        }

        // 6. Save via native GameManager.SaveGame only after verified arrival.
        RequireEmergencySlot(gm, pd, slot);
        bool? saved = null;
        gm.SaveGame(ok => saved = ok);
        float saveDeadline = Time.realtimeSinceStartup + 10f;
        while (!saved.HasValue && Time.realtimeSinceStartup < saveDeadline)
        {
            RequireEmergencySlot(gm, pd, slot);
            yield return null;
        }

        LastEmergencyResult = saved == true ? $"saved:{target.Scene}" : $"unconfirmed:{target.Scene}";
        RecordEvent(saved == true ? "emergency-bench-complete" : "emergency-bench-save-unconfirmed",
            saved == true ? UxDebugSeverity.Info : UxDebugSeverity.Warning, target.Scene);
        ShowBanner(saved == true
            ? localization.Tf("已回到安全长椅（{0}）并保存；可重新联机", target.Scene)
            : localization.Tf("已回到安全长椅（{0}）；保存尚未确认，请正常退出保存", target.Scene), 15f);
        log($"[ux] emergency.complete target={target.Scene} saved={saved == true} atBench={pd.atBench} heroInPos={HeroController.UnsafeInstance?.isHeroInPosition == true} heroCanInput={HeroController.UnsafeInstance?.CanInput() == true}");
    }

    internal void Draw()
    {
        if (panelOpen) DrawPanel();
        if (Time.unscaledTime < bannerUntil && bannerText.Length > 0) DrawBanner();
    }

    private void DrawPanel()
    {
        EnsureStyles();
        var snap = sampled ?? BuildSnapshot();
        float width = Mathf.Min(600f, Screen.width - 20f);
        float height = Mathf.Min(680f, Screen.height - 20f);

        GUI.Box(new Rect(10f, 10f, width, height), GUIContent.none, windowStyle);
        GUILayout.BeginArea(new Rect(22f, 20f, width - 24f, height - 20f));

        GUILayout.Label(localization.T("SilkConnect 诊断（只读；F9 开关）"), headerStyle);
        scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(Mathf.Max(180f, height - 124f)));

        GUILayout.Label(localization.Tf("场景：{0} / GM：{1} / 入口：{2}", snap.SceneName, snap.GameManagerScene, snap.EntryGateName), labelStyle);
        GUILayout.Label(localization.Tf("状态：{0} · 档位：{1} · 转场：{2} · 入场完成：{3}", snap.GameStateName, snap.ProfileId, snap.IsInSceneTransition, snap.HasFinishedEnteringScene), labelStyle);
        GUILayout.Label(localization.Tf("角色：就位={0} 可输入={1} 控制锁={2} 受击盒禁用={3} 刚体={4}", snap.HeroInPosition, snap.HeroCanInput, snap.HeroControlRelinquished, snap.HeroBoxInactive, snap.BodySimulated), labelStyle);
        string rttText = snap.LocalRttMs >= 0 ? snap.LocalRttMs + "ms" : "—";
        GUILayout.Label(localization.Tf("联机：已连={0} · 队友={1} · 延迟={2} · 语言={3}", snap.Connected, snap.PeerCount, rttText, snap.LanguageCode), labelStyle);
        GUILayout.Label(localization.Tf("救援：启用={0} 倒地={1} 观战={2} 返回={3} 重置={4} 轮次={5}", snap.RescueEnabled, snap.RescueDown, snap.RescueSpectating, snap.RescueReturning, snap.RescueResetting, snap.RescueRound), labelStyle);
        GUILayout.Label(localization.Tf("复活点：{0} / {1} (type={2}) · 临时={3}", snap.RespawnScene, snap.RespawnMarkerName, snap.RespawnType, snap.TempRespawnScene), labelStyle);
        GUILayout.Label(localization.Tf("定位：屏外箭头={0}", snap.OffscreenVisibleCount), labelStyle);

        var risks = snap.RiskCodes();
        if (risks.Count == 0)
            GUILayout.Label(localization.T("风险：未发现临时锁异常"), labelStyle);
        else
            GUILayout.Label(localization.Tf("风险：{0}", string.Join(", ", risks)), riskStyle);

        GUILayout.Space(4f);
        GUILayout.Label(localization.Tf("事件记录（最近 {0}/{1}）", events.Count, events.Capacity), headerStyle);
        foreach (var e in events.Snapshot().Reverse().Take(20))
        {
            string line = $"{e.Sequence} [{e.Severity}] {e.Code}" + (e.Detail.Length > 0 ? " · " + SafeDiagnosticsFormatter.Redact(e.Detail) : "");
            GUILayout.Label(line, labelStyle);
        }

        GUILayout.EndScrollView();
        GUILayout.Space(6f);

        GUILayout.BeginHorizontal();
        if (GUILayout.Button(localization.T("导出诊断"), buttonStyle, GUILayout.Height(28f)))
            ExportReport();

        if (!recoveryArmed)
        {
            if (GUILayout.Button(localization.T("准备恢复临时状态"), buttonStyle, GUILayout.Height(28f)))
            {
                recoveryArmed = true;
                emergencyArmed = false;
            }
        }
        else if (GUILayout.Button(localization.T("确认恢复（不改存档）"), buttonStyle, GUILayout.Height(28f)))
        {
            RecoverTransientState();
            recoveryArmed = false;
        }

        if (!emergencyArmed)
        {
            if (GUILayout.Button(localization.T("准备紧急回椅"), buttonStyle, GUILayout.Height(28f)))
            {
                emergencyArmed = true;
                recoveryArmed = false;
            }
        }
        else if (GUILayout.Button(localization.T("确认断开并回椅保存"), buttonStyle, GUILayout.Height(28f)))
        {
            emergencyArmed = false;
            RequestEmergencyBenchRecovery();
        }

        if (GUILayout.Button(localization.T("关闭窗口"), buttonStyle, GUILayout.Width(74f), GUILayout.Height(28f)))
            SetPanelOpen(false);
        GUILayout.EndHorizontal();

        if (lastExportPath.Length > 0)
            GUILayout.Label(localization.Tf("最近导出：{0}", lastExportPath), labelStyle);

        GUILayout.EndArea();
    }

    private void DrawBanner()
    {
        EnsureStyles();
        float w = Mathf.Min(640f, Screen.width - 40f);
        var rect = new Rect((Screen.width - w) * 0.5f, 18f, w, 34f);
        GUI.Box(rect, bannerText, bannerStyle);
    }

    private void ShowBanner(string message, float seconds)
    {
        bannerText = message;
        bannerUntil = Time.unscaledTime + seconds;
        var chat = getApi()?.UiManager?.ChatBox;
        if (chat != null)
        {
            try { chat.AddMessage(message); } catch { }
        }
    }

    private static bool EmergencyShortcutPressed() =>
        Input.GetKeyDown(KeyCode.F12) &&
        (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) &&
        (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt));

    private static bool BeforeSceneTransitionRoutine(ref IEnumerator __result)
    {
        if (active is { emergencyActive: true, emergencyAllowsNativeLoad: false })
        {
            active.RecordEvent("emergency-bench-obsolete-transition-suppressed", UxDebugSeverity.Warning);
            __result = EmptyRoutine();
            return false;
        }
        return true;
    }

    private static void AfterSceneTransitionRoutine(GameManager __instance, IEnumerator __result)
    {
        if (active == null) return;
        if (NativeSceneLoad?.GetValue(__instance) == null)
            active.trackedTransition = __result;
    }

    private static void OnNativeSceneTransitionBegan(SceneLoad loader)
    {
        if (active != null) active.trackedLoader = loader;
    }

    private static IEnumerator EmptyRoutine()
    {
        yield break;
    }

    private static void RequireEmergencySlot(GameManager gm, PlayerData pd, int slot)
    {
        if (gm == null || !ReferenceEquals(PlayerData.instance, pd) || gm.profileID != slot ||
            gm.GameState == GameState.MAIN_MENU || gm.GameState == GameState.INACTIVE)
            throw new InvalidOperationException("Loaded save slot changed during emergency recovery");
    }

    private static bool AtEmergencyBench(GameManager gm, PlayerData pd, int originHandle, string expectedScene)
    {
        var scene = UnitySceneManager.GetActiveScene();
        var hero = HeroController.UnsafeInstance;
        if (scene.handle == originHandle || gm.IsInSceneTransition || gm.RespawningHero ||
            !gm.HasFinishedEnteringScene || gm.GameState != GameState.PLAYING ||
            hero == null || !hero.isHeroInPosition || !pd.atBench || HeroBox.Inactive)
            return false;

        string baseScene = GameManager.GetBaseSceneName(scene.name);
        if (!string.Equals(baseScene, expectedScene, StringComparison.Ordinal) &&
            !string.Equals(scene.name, expectedScene, StringComparison.Ordinal))
            return false;

        if (hero.GetComponent<Rigidbody2D>() is { } rb && !rb.simulated) return false;
        var cam = GameCameras.SilentInstance?.cameraController;
        if (cam == null || cam.mode == CameraController.CameraMode.FROZEN) return false;

        var bench = scene.GetRootGameObjects()
            .SelectMany(g => g.GetComponentsInChildren<PlayMakerFSM>(true))
            .FirstOrDefault(f => f.FsmName == "Bench Control" &&
                                 (f.ActiveStateName == "Resting" || f.ActiveStateName == "Idle Anim") &&
                                 Vector2.Distance(hero.transform.position, f.transform.position) < 6f);
        return bench != null;
    }

    private static void ResumeGameForEmergency(GameManager gm)
    {
        Time.timeScale = 1f;
        gm.isPaused = false;
        gm.SetState(GameState.PLAYING);
        HeroController.UnsafeInstance?.UnPause();
        gm.inputHandler?.AllowPause();
        gm.inputHandler?.StartAcceptingInput();
        if (gm.ui != null && gm.ui.uiState != UIState.PLAYING)
        {
            gm.ui.UIClosePauseMenu();
            gm.ui.SetState(UIState.PLAYING);
            gm.ui.AudioGoToGameplay(0.1f);
        }
    }

    private static string SafeActiveSceneName()
    {
        try { return UnitySceneManager.GetActiveScene().name ?? ""; }
        catch { return ""; }
    }

    private static FieldInfo? NativeField(string name) =>
        typeof(GameManager).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

    private void EnsureStyles()
    {
        var font = localization.ResolveUiFont();
        if (darkBg == null) darkBg = MakeSolid(new Color(0.04f, 0.05f, 0.08f, 0.92f));
        if (btnBg == null) btnBg = MakeSolid(new Color(0.10f, 0.13f, 0.18f, 0.90f));
        if (btnHoverBg == null) btnHoverBg = MakeSolid(new Color(0.18f, 0.26f, 0.36f, 0.95f));
        if (bannerBg == null) bannerBg = MakeSolid(new Color(0.06f, 0.09f, 0.14f, 0.90f));

        windowStyle ??= new GUIStyle(GUI.skin.box) { normal = { background = darkBg } };
        headerStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 15,
            fontStyle = FontStyle.Bold,
            normal = { textColor = new Color(0.66f, 0.82f, 0.96f, 1f) }
        };
        labelStyle ??= new GUIStyle(GUI.skin.label)
        {
            fontSize = 13,
            wordWrap = true,
            normal = { textColor = new Color(0.90f, 0.91f, 0.92f, 1f) }
        };
        riskStyle ??= new GUIStyle(labelStyle)
        {
            fontStyle = FontStyle.Bold,
            normal = { textColor = new Color(0.96f, 0.65f, 0.45f, 1f) }
        };
        buttonStyle ??= new GUIStyle(GUI.skin.button)
        {
            fontSize = 12,
            normal = { background = btnBg, textColor = Color.white },
            hover = { background = btnHoverBg, textColor = Color.white },
            active = { background = btnHoverBg, textColor = Color.white }
        };
        bannerStyle ??= new GUIStyle(GUI.skin.box)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            normal = { background = bannerBg, textColor = new Color(0.96f, 0.93f, 0.86f, 1f) }
        };

        if (font != null)
        {
            headerStyle.font = labelStyle.font = riskStyle.font = buttonStyle.font = bannerStyle.font = font;
        }
    }

    private static Texture2D MakeSolid(Color color)
    {
        var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave };
        tex.SetPixel(0, 0, color);
        tex.Apply();
        return tex;
    }
}
#endif
