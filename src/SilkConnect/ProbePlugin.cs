using System;
using System.Globalization;
using System.IO;
using BepInEx;
using GlobalEnums;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

[BepInPlugin("org.silkconnect.probe", "SilkConnect", PluginVersion.Current)]
public sealed class ProbePlugin : BaseUnityPlugin
{
    private const int SilentTargetFps = 60;
    private static volatile bool applicationQuitting;
    private GameManager? manager;
    private HeroController? hero;
    private Visit? currentVisit;
    private string run = "";
    private int nextVisit;
    private int nextEvent;
    private float nextSample;
    private int? lastSlot;
    private bool? lastReady;
    private bool observing;
    private bool silent;
    private bool testAudioControl;
    private bool roomTestAudio;
    private bool userAudioEnabled;
    private KeyCode audioToggleKey = KeyCode.None;
    private float audioToastUntil;
    private GUIStyle? audioToastStyle;
    private DeferredNativeGc? deferredGc;
    private PerformanceTrace.Scope frameTrace;
    private string performanceTracePath = "";
    private bool traceExported;

    internal static ProbePlugin? Instance { get; private set; }
    internal int CurrentVisitNumber => currentVisit?.Number ?? 0;
    internal string CurrentSceneName => currentVisit?.Scene ?? "";
    internal int? CurrentSlot => ActiveSlot();
    internal bool UserAudioEnabled => userAudioEnabled;
    internal string AudioToggleKeyName => testAudioControl ? audioToggleKey.ToString() : "None";

    private void Awake()
    {
        Instance = this;
        if (AccessTools.Method(typeof(TimeManager), "UpdateTimeScale", Type.EmptyTypes) is { } updateTimeScale)
        {
            var harmony = new Harmony("org.silkconnect.time-control-shutdown");
            harmony.Patch(updateTimeScale, prefix: new HarmonyMethod(typeof(ProbePlugin), nameof(BeforeUpdateTimeScale)));
        }
        run = Guid.NewGuid().ToString("N");
        TestRuntime.OpenEventLog(run);
        var pluginModule = typeof(ProbePlugin).Module.ModuleVersionId;
        var gameModule = typeof(GameManager).Module.ModuleVersionId;
        Emit("probe.start", $"plugin={Info.Metadata.Version} pluginMvid={pluginModule} game={Application.version} " +
             $"gameMvid={gameModule} unity={Application.unityVersion} bepinex={typeof(BaseUnityPlugin).Assembly.GetName().Version}");
        Emit("probe.storage", $"company=\"{Application.companyName}\" persistentPath=\"{Application.persistentDataPath}\"");
        TestRuntime.AttachProbe(run, Emit);
        bool traceEnabled = Config.Bind("Performance", "EnableLowOverheadEventTrace", false,
            "Collect preallocated frame, GC, combat, and progress timing events; export when the plugin stops.").Value;
        double traceThresholdUs = Config.Bind("Performance", "TraceSlowSpanThresholdMicroseconds", 100d,
            "Combat/progress spans below this duration are summarized but not retained individually.").Value;
        performanceTracePath = Config.Bind("Performance", "TraceOutputPath",
            Path.Combine(Paths.BepInExRootPath, "SilkConnect-performance-trace.csv"),
            "Output path for the preallocated performance event ring.").Value;
        PerformanceTrace.Configure(traceEnabled, traceThresholdUs);
        if (Config.Bind("Performance", "DeferNativeAutomaticGc", true,
                "Move the reviewed Silksong automatic collection to an opaque native scene transition when possible.").Value)
        {
            double headroomMiB = Config.Bind("Performance", "NativeGcEmergencyHeadroomMiB", NativeGcSchedule.MaxExtraMiB,
                "Base headroom capped at 512 MiB, half the native threshold and 1536 MiB total used. Values below 512 disable adaptive increases.").Value;
            bool adaptive = Config.Bind("Performance", "AdaptiveNativeGcHeadroom", true,
                "On Windows, allow up to 512 MiB more on a pending automatic GC when physical and commit headroom permit. Disable for the fixed base limit.").Value;
            double fallbackAfterSeconds = Config.Bind("Performance", "NativeGcFallbackAfterSeconds", NativeGcSchedule.MaxWaitSeconds,
                "Maximum wait for an opaque transition in seconds. Older settings above 60 are capped at 60.").Value;
            deferredGc = DeferredNativeGc.Install(this, message => Logger.LogInfo(message), headroomMiB, fallbackAfterSeconds, adaptive);
        }
        silent = (TestRuntime.IsDebugWarp || TestRuntime.IsRoomTest) && TestRuntime.IsSilent;
        roomTestAudio = TestRuntime.IsRoomTest && TestRuntime.HasArgument("--silkconnect-room-test-audio");
        bool envMuted = string.Equals(Environment.GetEnvironmentVariable("SILKCONNECT_MUTE_AUDIO"), "1", StringComparison.Ordinal);
        testAudioControl = silent || TestRuntime.IsDebugWarp || TestRuntime.IsRoomTest || envMuted;
        if (testAudioControl)
        {
            audioToggleKey = ResolveAudioToggleKey();
            userAudioEnabled = roomTestAudio;
            // Preserve the explicit RoomTestAudio startup opt-in while the window is opening.
            EnforceTestRuntime(focused: true);
            // The native first-run language prompt reads this profile-local PlayerPrefs key.
            if (silent || TestRuntime.IsDebugWarp || TestRuntime.IsRoomTest)
                PlayerPrefs.SetInt("GameLangSet", 1);
            Emit("debug.silent", $"visible=true batch={Flag(Application.isBatchMode)} muted={Flag(AudioListener.volume == 0)} " +
                 $"audioToggleKey={audioToggleKey} vSync={QualitySettings.vSyncCount} targetFps={Application.targetFrameRate} " +
                 $"graphics={SystemInfo.graphicsDeviceType}");
        }
    }

    private KeyCode ResolveAudioToggleKey()
    {
        var configured = Config.Bind("TestRuntime", "AudioToggleKey", KeyCode.F7,
            "Hotkey to toggle audio when this focused isolated test game window is active.").Value;
        string? arg = TestRuntime.GetArgumentValue("--silkconnect-audio-toggle-key");
        if (!string.IsNullOrWhiteSpace(arg) && Enum.TryParse(arg, true, out KeyCode parsed))
            return parsed;
        return configured;
    }

    private void EnforceTestRuntime(bool focused)
    {
        if (!Application.runInBackground)
            Application.runInBackground = true;
        // Keep test windows smooth and deterministic without pinning GPU at uncapped refresh rates.
        if (silent || TestRuntime.IsRoomTest)
        {
            if (QualitySettings.vSyncCount != 0)
                QualitySettings.vSyncCount = 0;
            if (Application.targetFrameRate != SilentTargetFps)
                Application.targetFrameRate = SilentTargetFps;
        }
        ApplyTestAudioVolume(focused);
    }

    private void ApplyTestAudioVolume(bool focused)
    {
        float desiredVolume = userAudioEnabled && focused ? 1f : 0f;
        if (!Mathf.Approximately(AudioListener.volume, desiredVolume))
            AudioListener.volume = desiredVolume;
    }

    private void OnApplicationFocus(bool focused)
    {
        if (testAudioControl)
            ApplyTestAudioVolume(focused);
    }

    private void TickTestAudioToggle()
    {
        if (!testAudioControl || audioToggleKey == KeyCode.None || !Application.isFocused)
            return;
        if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
            Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt) ||
            Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            return;
        if (!Input.GetKeyDown(audioToggleKey))
            return;

        userAudioEnabled = !userAudioEnabled;
        ApplyTestAudioVolume(focused: true);
        if (userAudioEnabled && (manager == null || !manager.isPaused))
            AudioListener.pause = false;
        audioToastUntil = Time.unscaledTime + 2.5f;
        Emit("debug.audioToggle", $"enabled={Flag(userAudioEnabled)} volume={AudioListener.volume:F2} focused=true key={audioToggleKey}");
    }

    private void OnGUI()
    {
        if (!testAudioControl || Time.unscaledTime >= audioToastUntil)
            return;
        audioToastStyle ??= new GUIStyle(GUI.skin.box)
        {
            fontSize = 14,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter
        };
        audioToastStyle.normal.textColor = userAudioEnabled ? new Color(0.55f, 1f, 0.65f) : new Color(1f, 0.82f, 0.45f);
        string text = userAudioEnabled
            ? $"[{audioToggleKey}] Test Audio: ON (Focused Window)"
            : $"[{audioToggleKey}] Test Audio: MUTED";
        float width = 320f;
        GUI.Box(new Rect((Screen.width - width) * 0.5f, 14f, width, 30f), text, audioToastStyle);
    }

    private void OnEnable()
    {
        observing = true;
        SceneManager.sceneLoaded += SceneLoaded;
        SceneManager.sceneUnloaded += SceneUnloaded;
        SceneManager.activeSceneChanged += ActiveSceneChanged;
        GameManager.SceneTransitionBegan += TransitionBegan;
        HeroController.OnHeroInstanceSet += HeroInstanceSet;
        EnterVisit(SceneManager.GetActiveScene(), "attach");
        RefreshBindings();
        var slot = ActiveSlot();
        Sample(slot, ComputeReady(slot));
    }

    private void LateUpdate()
    {
        var trace = frameTrace;
        frameTrace = default;
        try
        {
            TestRuntime.LateUpdateFrame(currentVisit?.Number ?? 0, currentVisit?.Scene ?? "", ActiveSlot());
            if (testAudioControl)
                EnforceTestRuntime(Application.isFocused);
        }
        finally { trace.End(always: true); }
    }

    private void Update()
    {
        frameTrace = PerformanceTrace.BeginFrame();
        TickTestAudioToggle();
        bool sampleDue = Time.unscaledTime >= nextSample;
        if (sampleDue) RefreshBindings();

        var slot = ActiveSlot();
        bool ready = ComputeReady(slot);
        // Commit scene and readiness changes before the ordinary polling interval expires.
        if (sampleDue || lastReady != ready || lastSlot != slot)
            Sample(slot, ready);

        // Tick the test harness every frame so RPC/file commands and waits have sub-frame latency.
        TestRuntime.TickFrame(manager, hero, slot, currentVisit?.Number ?? 0, currentVisit?.Scene ?? "", ready);
    }

    private void RefreshBindings()
    {
        var instance = GameManager._instance;
        if (!ReferenceEquals(instance, manager))
        {
            BindManager(instance);
            Emit("native.manager", $"present={Flag(manager != null)}");
        }

        // The native singleton getters can initialize objects. Find an existing hero only.
        if (hero == null)
            BindHero(FindFirstObjectByType<HeroController>());
    }

    private void BindManager(GameManager? instance)
    {
        if (!ReferenceEquals(manager, null))
        {
            manager.GameStateChange -= StateChanged;
            manager.UnloadingLevel -= UnloadingLevel;
            manager.OnFinishedEnteringScene -= FinishedEnteringScene;
        }

        manager = instance;
        if (manager != null)
        {
            manager.GameStateChange += StateChanged;
            manager.UnloadingLevel += UnloadingLevel;
            manager.OnFinishedEnteringScene += FinishedEnteringScene;
        }
    }

    private void BindHero(HeroController? instance)
    {
        if (ReferenceEquals(hero, instance))
            return;

        if (!ReferenceEquals(hero, null))
            hero.HeroLeavingScene -= HeroLeavingScene;

        hero = instance;
        if (hero != null)
            hero.HeroLeavingScene += HeroLeavingScene;
    }

    private int? ActiveSlot() => manager != null && manager.GameState != GameState.MAIN_MENU &&
                                 manager.profileID > 0 ? manager.profileID : null;

    private bool ComputeReady(int? slot) =>
        currentVisit.HasValue && manager != null && hero != null && hero.isActiveAndEnabled &&
        slot.HasValue && manager.IsGameplayScene() && manager.HasFinishedEnteringScene &&
        !manager.IsInSceneTransition;

    private void Sample(int? slot, bool ready)
    {
        nextSample = Time.unscaledTime + 0.25f;
        if (slot != lastSlot)
        {
            lastSlot = slot;
            Emit("save.slot", "active=" + SlotText(slot));
        }

        RecordReady(ready);
#if WITH_SSMP
        Room.RoomPlugin.Client?.Sample(currentVisit?.Number ?? 0, ready ? currentVisit?.Scene ?? "" : "", slot ?? 0);
#endif
    }

    private void RecordReady(bool ready)
    {
        if (ready == lastReady)
            return;

        lastReady = ready;
        string pose = "";
        if (ready && hero != null)
        {
            var position = hero.transform.position;
            pose = FormattableString.Invariant($" x={position.x:F3} y={position.y:F3} facingRight={Flag(hero.cState.facingRight)}");
        }

        Emit("hero.ready", $"ready={Flag(ready)}{pose}");
    }

    private void SceneLoaded(Scene scene, LoadSceneMode mode) =>
        Emit("unity.sceneLoaded", $"loaded=\"{scene.name}\" handle={scene.handle} mode={mode}");

    private void SceneUnloaded(Scene scene) =>
        Emit("unity.sceneUnloaded", $"unloaded=\"{scene.name}\" handle={scene.handle}");

    private void ActiveSceneChanged(Scene prior, Scene next)
    {
        ExitVisit("activeSceneChanged");
        EnterVisit(next, "activeSceneChanged");
        Emit("unity.activeSceneChanged", $"prior=\"{prior.name}\" next=\"{next.name}\"");
    }

    private void EnterVisit(Scene scene, string reason)
    {
        if (!scene.IsValid())
            return;

        currentVisit = new Visit(++nextVisit, scene.name);
        lastReady = null;
        Emit("visit.enter", $"handle={scene.handle} reason={reason}");
    }

    private void ExitVisit(string reason)
    {
        if (!currentVisit.HasValue)
            return;

        Emit("visit.exit", $"reason={reason}");
        currentVisit = null;
        lastReady = null;
    }

    private void TransitionBegan(SceneLoad _)
    {
#if WITH_SSMP
        Room.RoomPlugin.Client?.EndProjectileVisit();
#endif
        Emit("native.transitionBegan");
    }
    private void StateChanged(GameState state) => Emit("native.gameState", $"state={state}");
    private void UnloadingLevel() => Emit("native.unloadingLevel");
    private void FinishedEnteringScene() => Emit("native.finishedEnteringScene");
    private void HeroLeavingScene() => Emit("native.heroLeavingScene");

    private void HeroInstanceSet(HeroController instance)
    {
        BindHero(instance);
        Emit("native.heroInstanceSet", $"present={Flag(instance != null)}");
    }

    // TimeControlInstance.Finalize can release a control after Unity has torn down its time system.
    private static bool BeforeUpdateTimeScale() => !applicationQuitting;

    private void OnApplicationQuit()
    {
        applicationQuitting = true;
        if (TestRuntime.IsRoomTest)
            Emit("native.quit", $"pendingTimeControls={TimeManager.TimeControlCount}");
        Stop("applicationQuit");
    }
    private void OnDisable() => Stop("disabled");
    private void OnDestroy() => Stop("destroyed");

    private void Stop(string reason)
    {
        if (!observing)
        {
            ExportPerformanceTrace();
            return;
        }

        observing = false;
        SceneManager.sceneLoaded -= SceneLoaded;
        SceneManager.sceneUnloaded -= SceneUnloaded;
        SceneManager.activeSceneChanged -= ActiveSceneChanged;
        GameManager.SceneTransitionBegan -= TransitionBegan;
        HeroController.OnHeroInstanceSet -= HeroInstanceSet;
        ExitVisit(reason);
        BindManager(null);
        BindHero(null);
        lastSlot = null;
        deferredGc?.Dispose();
        deferredGc = null;
        Emit("probe.stop", $"reason={reason}");
        TestRuntime.StopHarness();
        ExportPerformanceTrace();
    }

    private void ExportPerformanceTrace()
    {
        if (traceExported || performanceTracePath.Length == 0) return;
        traceExported = true;
        if (PerformanceTrace.Export(performanceTracePath, out string failure))
            Logger.LogInfo($"[perf-trace] exported path=\"{performanceTracePath}\"");
        else
            Logger.LogWarning($"[perf-trace] export failed reason=\"{failure}\"");
    }

    internal void RecordExternalLog(string source, string message)
    {
        TestRuntime.WriteJsonEvent(source, "log", ++nextEvent, currentVisit?.Number ?? 0,
            currentVisit?.Scene ?? "", ActiveSlot(), message);
    }

    private string Emit(string name, string fields = "")
    {
        int seq = ++nextEvent;
        int visit = currentVisit?.Number ?? 0;
        string scene = currentVisit?.Scene ?? "";
        int? slot = ActiveSlot();
        var context = $"[probe] event={name} run={run} seq={seq} {TestRuntime.LogPrefix()} frame={Time.frameCount} " +
                      $"visit={visit} scene=\"{scene}\" slot={SlotText(slot)}";
        string line = fields.Length == 0 ? context : $"{context} {fields}";
        Logger.LogInfo(line);
        TestRuntime.WriteJsonEvent("probe", name, seq, visit, scene, slot, line);
        return line;
    }

    private static string SlotText(int? slot) => slot?.ToString(CultureInfo.InvariantCulture) ?? "none";
    private static string Flag(bool value) => value ? "true" : "false";

    private readonly struct Visit
    {
        internal Visit(int number, string scene) => (Number, Scene) = (number, scene);
        internal int Number { get; }
        internal string Scene { get; }
    }
}
