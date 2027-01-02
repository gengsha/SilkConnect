#if WITH_SSMP
// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// HollowConnect/CoopRuntime.cs, RescueOptions.cs, BossVictoryRescue.cs.
// Adapted for Hollow Knight: Silksong (1.0.30000, Steam build 22479045) native APIs verified in
// docs/game-scan-prompts/results/07-death-rescue-primitives/20261130T161311Z-9c4b7e28/report.md.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using GlobalEnums;
using HarmonyLib;
using SilkConnect.Api;
using SilkConnect.Combat;
using SilkConnect.Progress;
using SilkConnect.Scaling;
using SilkConnect.Ux;
using SSMP.Api.Client;
using SSMP.Api.Client.Networking;
using SSMP.Api.Command.Client;
using SSMP.Networking.Packet.Data;
using UnityEngine;
using Scene = UnityEngine.SceneManagement.Scene;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilkConnect.Rescue;

internal sealed class RescuePeer
{
    internal ushort Id;
    internal string Name = "";
    internal string Scene = "";
    internal uint Visit;
    internal RescueLife Life;
    internal uint Sequence;
    internal uint DownSerial;
    internal uint LifeVersion;
    internal uint RescueFeedbackSerial;
    internal float X;
    internal float Y;
    internal double Seen;
}

internal sealed class RescueClient : ClientAddon, IClientCommand
{
    private static readonly DateTime EpochUtc = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly FieldInfo? HeroTakeNoDamageField = AccessTools.Field(typeof(HeroController), "takeNoDamage");
    private static readonly FieldInfo? HeroOnHazardRespawnField = AccessTools.Field(typeof(HeroController), "OnHazardRespawn");
    private static readonly MethodInfo? CogMultiHitterOnHazardRespawnMethod =
        AccessTools.Method(typeof(CogMultiHitter), "OnHeroHazardRespawn", Type.EmptyTypes);
    private static readonly FieldInfo? CogMultiHitterAnimatorField = AccessTools.Field(typeof(CogMultiHitter), "cogAnimator");
    private static readonly FieldInfo? CogMultiHitterDamagingHeroField = AccessTools.Field(typeof(CogMultiHitter), "damagingHc");
    private static readonly PropertyInfo? CogAnimatorFreezePositionProp =
        AccessTools.Property(CogMultiHitterAnimatorField?.FieldType, "FreezePosition");
    private static readonly FieldInfo? BattleSceneCompletedField = AccessTools.Field(typeof(BattleScene), "completed");
    private static readonly FieldInfo? HealthInitHpField = AccessTools.Field(typeof(HealthManager), "initHp");
    private static readonly MethodInfo? HeroStartInvulnerableMethod =
        AccessTools.Method(typeof(HeroController), "StartInvulnerable", new[] { typeof(float) });
    private static readonly MethodInfo? HeroDoAttackMethod =
        AccessTools.Method(typeof(HeroController), "DoAttack", Type.EmptyTypes);

    private enum ReviveReason : byte
    {
        Needle = 0,
        BossVictory = 1,
        BenchExhaustion = 2
    }

    private static RescueClient? current;
    private PersonalDeathContext? disconnectDeath;

    internal static bool DisconnectDeathPending => current?.disconnectDeath is { } death && death.IsPending;
    internal static bool IsLocalHeroUnavailableForDeathCocoon => current is { } rt && (rt.Down || rt.Returning || rt.Resetting);

    private readonly Action<string> log;
    private readonly MonoBehaviour coroutineHost;
    private readonly Func<KeyCode> getAbandonKey;
    private readonly Func<RescueServer?> getLocalServer;
    private readonly RescueCocoonService cocoons;
    private readonly RescuePlacement placement;
    private readonly EntryProtectionWindow entryProtection = new();
    private readonly RescueVisualHide spectatorHide = new();
    private readonly Dictionary<ushort, RescueVisualHide> spectatorPeers = new();
    private readonly List<ushort> obsoleteSpectatorPeers = new();
    private readonly Dictionary<int, bool> battleSceneCompleted = new();
    private readonly HashSet<int> reportedBossDefeats = new();

    private IClientApi? api;
    private IClientAddonNetworkSender<RescueChannel>? sender;
    private bool patched;
    private bool bypassDieHook;
    private bool takingDamage;
    private int damageHazard;
    private bool selfChangingControl;
    private bool externalCutsceneControlHeld;
    private bool deferPostCutsceneControlWatch;
    private float postCutsceneClearSince = -1f;

    private string session = "";
    private uint sequence;
    private uint localVisit;
    private int localSceneHandle = int.MinValue;
    private uint releasedRound;
    private uint downSerial;
    private uint localDownLifeVersion;
    private float downAcknowledgementDeadline;
    private float nextDownRetryAt;
    private Vector3 downPresencePosition;
    private bool downPresenceReady;
    private bool downInBoss;
    private uint downVisit;
    private float nextHelloRetry;
    private int helloAttempts;
    private uint restSerial;
    private uint rescueStatusSerial;
    private uint rescueStatusRest;
    private bool benchOccupied;
    private bool encounterEnded;
    private uint bossReportSerial;
    private uint lastBossVictory;
    private uint settlementToken;
    private uint settlementVisit;
    private string settlementScene = "";
    private double settlementUntil;

    private float nextPresence;
    private float nextBossCompletionScan;
    private bool bossIndexDirty = true;
    private int indexedSceneCount = -1;
    private readonly HashSet<BattleScene> battleCandidates = new();
    // HealthManager.OnEnable/OnDisable maintain this list in Silksong 1.0.30000.
    private static readonly FieldInfo? ActiveHealthManagers = AccessTools.Field(typeof(HealthManager), "_activeHealthManagers");
    private bool bossActiveForPresence;
    private float lastEntryBlockLog;

    private HeroController? lockedHero;
    private bool savedSimulated;
    private bool savedNoDamage;
    private bool savedHeroBoxInactive;
    private bool restoreControl;
    private bool restoreInput;
    private bool restoreAnimation;
    private CameraController? deathCamera;
    private CameraController.CameraMode savedCameraMode;
    private Vector3 savedCameraPosition;

    private PersonalDeathContext? personalDeath;
    private Coroutine? benchReturnRoutine;
    private Coroutine? checkpointReloadRoutine;
    private string? retryScene;
    private bool readySent;
    private ushort selectedPeer;
    private float controllerHoldSeconds;
    private bool controllerHoldConsumed;

    internal RescueClient(
        Action<string> log,
        MonoBehaviour coroutineHost,
        Func<KeyCode> getAbandonKey,
        Func<RescueServer?> getLocalServer)
    {
        this.log = log;
        this.coroutineHost = coroutineHost;
        this.getAbandonKey = getAbandonKey;
        this.getLocalServer = getLocalServer;
        cocoons = new RescueCocoonService(this);
        placement = new RescuePlacement(this);
    }

    protected override string Name => RescuePacket.AddonId;
    protected override string Version => RescuePacket.Protocol;
    public override bool NeedsNetwork => true;
    public override uint ApiVersion => 1;

    public string Trigger => "/screscue";
    public string[] Aliases => Array.Empty<string>();

    internal static double Now => (DateTime.UtcNow - EpochUtc).TotalSeconds;
    internal bool Connected => session.Length != 0 && api?.NetClient.IsConnected == true;
    internal ushort LocalId { get; private set; }
    internal uint Round { get; private set; }
    internal bool RescueEnabled { get; private set; } = true;
    internal int RescueLimit { get; private set; }
    internal int RescuesUsed { get; private set; }
    internal bool BossVictoryRescue { get; private set; } = true;
    internal bool SpectateAfterExhaustion { get; private set; }
    internal bool EntryProtectionEnabled { get; private set; }
    internal bool Down { get; private set; }
    internal bool Spectating { get; private set; }
    internal bool Returning { get; private set; }
    internal bool Resetting { get; private set; }
    internal bool ChangingScene { get; private set; }
    internal bool GiveUpRequested { get; private set; }
    internal uint DeathSerial => downSerial;
    internal string DeathScene { get; private set; } = "";
    internal Vector3 DeathPosition { get; private set; }
    internal string LocalScene => GameManager.GetBaseSceneName(UnitySceneManager.GetActiveScene().name);
    internal bool RescueAvailable => RescueEnabled && (RescueLimit <= 0 || RescuesUsed < RescueLimit);
    internal Dictionary<ushort, RescuePeer> Peers { get; } = new();

    internal bool Playable
    {
        get
        {
            var gm = GameManager.instance;
            var hero = HeroController.instance;
            if (gm == null || hero == null || PlayerData.instance == null) return false;
            string scene = LocalScene;
            if (string.IsNullOrEmpty(scene) || scene.StartsWith("Menu_", StringComparison.Ordinal) ||
                scene == "Pre_Menu_Loader" || scene == "Pre_Menu_Intro" ||
                scene == "Quit_To_Menu" || scene == "Opening_Sequence" || scene == "PermaDeath")
                return false;
            return !gm.IsInSceneTransition && gm.HasFinishedEnteringScene;
        }
    }

    internal bool EntryProtected => Connected && EntryProtectionEnabled &&
        entryProtection.Update(UnitySceneManager.GetActiveScene().handle, Time.unscaledTimeAsDouble);

    internal void Log(string message) => log(message);

    public override void Initialize(IClientApi clientApi)
    {
        current = this;
        api = clientApi;
        sender = clientApi.NetClient.GetNetworkSender<RescueChannel>(this);
        var receiver = clientApi.NetClient.GetNetworkReceiver<RescueChannel>(this, id => id switch
        {
            RescueChannel.Presence => new PacketDataCollection<RescuePacket>(),
            _ => new PacketDataCollection<RescuePacket>()
        });
        receiver.RegisterPacketHandler<RescuePacket>(RescueChannel.Presence, Receive);
        receiver.RegisterPacketHandler<RescuePacket>(RescueChannel.Event, Receive);
        clientApi.ClientManager.ConnectEvent += OnConnect;
        clientApi.ClientManager.DisconnectEvent += OnDisconnect;
        clientApi.CommandManager.RegisterCommand(this);
        InstallPatches();
        UnitySceneManager.sceneLoaded += OnSceneLoaded;
        UnitySceneManager.sceneUnloaded += OnSceneUnloaded;
        log("[rescue] client.ready");
    }

    internal void UnhookSceneEvents()
    {
        UnitySceneManager.sceneLoaded -= OnSceneLoaded;
        UnitySceneManager.sceneUnloaded -= OnSceneUnloaded;
    }

    private void OnSceneLoaded(Scene _, UnityEngine.SceneManagement.LoadSceneMode __) => bossIndexDirty = true;
    private void OnSceneUnloaded(Scene _) => bossIndexDirty = true;

    private void InstallPatches()
    {
        if (patched) return;
        if (!SilkConnect.Room.RoomPlugin.SupportedGameBuild)
        {
            log($"[rescue] native rescue disabled for unsupported build {Application.version}");
            return;
        }

        var harmony = new Harmony("org.silkconnect.rescue");

        var takeDamage = AccessTools.Method(typeof(HeroController), nameof(HeroController.TakeDamage),
            new[] { typeof(GameObject), typeof(CollisionSide), typeof(int), typeof(HazardType), typeof(DamagePropertyFlags), typeof(bool) });
        if (takeDamage != null)
        {
            harmony.Patch(takeDamage,
                prefix: new HarmonyMethod(typeof(RescueClient), nameof(BeforeTakeDamage)),
                finalizer: new HarmonyMethod(typeof(RescueClient), nameof(AfterTakeDamage)));
        }
        else
        {
            log("[rescue] warning: HeroController.TakeDamage was not found");
        }

        // SwimBegin tests cState.dead *after* DoSpecialDamage returns. A rescued hero
        // is down, not natively dead. Take the same early exit before the tumble
        // changes excludeLayers, suppresses hazard triggers and schedules a respawn.
        var swim = AccessTools.Method(typeof(HeroWaterController), "SwimBegin")?
            .GetCustomAttribute<IteratorStateMachineAttribute>()?.StateMachineType;
        if (swim != null)
            harmony.Patch(AccessTools.Method(swim, "MoveNext"),
                transpiler: new HarmonyMethod(typeof(RescueClient), nameof(GuardRushingWater)));
        else log("[rescue] warning: SwimBegin iterator not found");

        var die = PersonalDeathContext.DieMethod;
        if (die != null)
            harmony.Patch(die, prefix: new HarmonyMethod(typeof(RescueClient), nameof(BeforeDie)));
        else
            log("[rescue] warning: HeroController.Die was not found");

        var currencyOnDeath = AccessTools.Method(typeof(CurrencyObjectBase), "OnHeroDeath", Type.EmptyTypes);
        if (currencyOnDeath != null)
            harmony.Patch(currencyOnDeath, prefix: new HarmonyMethod(typeof(RescueClient), nameof(BeforeCurrencyOnHeroDeath)));

        var camLate = AccessTools.Method(typeof(CameraController), "LateUpdate", Type.EmptyTypes);
        if (camLate != null)
        {
            harmony.Patch(camLate,
                prefix: new HarmonyMethod(typeof(RescueClient), nameof(BeforeCameraLateUpdate)),
                postfix: new HarmonyMethod(typeof(RescueClient), nameof(AfterCameraLateUpdate)));
        }
        else
        {
            log("[rescue] warning: CameraController.LateUpdate was not found");
        }

        // Boss death event hooks (covers both normal HealthManager.Die/SendDeathEvent and special-death / PlayMaker Bosses).
        var sendDeathEvent = AccessTools.Method(typeof(HealthManager), "SendDeathEvent", Type.EmptyTypes);
        if (sendDeathEvent != null)
            harmony.Patch(sendDeathEvent, postfix: new HarmonyMethod(typeof(RescueClient), nameof(AfterHealthManagerSendDeathEvent)));

        var receiveDeathEvent = AccessTools.Method(typeof(EnemyDeathEffects), nameof(EnemyDeathEffects.ReceiveDeathEvent),
            new[]
            {
                typeof(float?), typeof(AttackTypes), typeof(NailElements), typeof(GameObject),
                typeof(float), typeof(bool), typeof(Action<Transform>), typeof(bool).MakeByRefType(), typeof(GameObject).MakeByRefType()
            });
        if (receiveDeathEvent != null)
            harmony.Patch(receiveDeathEvent, postfix: new HarmonyMethod(typeof(RescueClient), nameof(AfterEnemyDeathEffectsReceiveDeathEvent)));

        // Native cutscene control tracker: distinguishes Silksong Boss-death cutscenes from RescueClient's own Lock()/Unlock().
        var relinquish = AccessTools.Method(typeof(HeroController), nameof(HeroController.RelinquishControl), Type.EmptyTypes);
        if (relinquish != null)
            harmony.Patch(relinquish, postfix: new HarmonyMethod(typeof(RescueClient), nameof(AfterHeroRelinquishControl)));

        var regain = AccessTools.Method(typeof(HeroController), nameof(HeroController.RegainControl), Type.EmptyTypes);
        if (regain != null)
            harmony.Patch(regain, postfix: new HarmonyMethod(typeof(RescueClient), nameof(AfterHeroRegainControl)));

        harmony.Patch(AccessTools.Method(typeof(BattleScene), "Awake"),
            postfix: new HarmonyMethod(typeof(RescueClient), nameof(AfterBattleAwake)));
        patched = true;
        if (takeDamage != null && die != null) log("[rescue] runtime.heroHooksInstalled");
    }

    private void OnConnect()
    {
        session = "";
        if (!patched)
        {
            api?.UiManager.ChatBox?.AddMessage("SilkConnect 原生救援已停用。当前游戏构建不兼容。");
            return;
        }
        LocalId = 0;
        Round = 0;
        releasedRound = 0;
        sequence = 0;
        downSerial = 0;
        localDownLifeVersion = 0;
        downAcknowledgementDeadline = 0f;
        nextDownRetryAt = 0f;
        restSerial = 0;
        rescueStatusSerial = 0;
        rescueStatusRest = 0;
        RescuesUsed = 0;
        bossReportSerial = 0;
        lastBossVictory = 0;
        settlementToken = 0;
        settlementVisit = 0;
        settlementScene = "";
        settlementUntil = 0;
        reportedBossDefeats.Clear();
        battleSceneCompleted.Clear();
        nextBossCompletionScan = 0f;
        battleCandidates.Clear();
        bossIndexDirty = true;
        bossActiveForPresence = false;
        externalCutsceneControlHeld = false;
        deferPostCutsceneControlWatch = false;
        postCutsceneClearSince = -1f;
        Peers.Clear();
        placement.Reset();
        benchOccupied = PlayerData.instance != null && PlayerData.instance.atBench;
        nextPresence = 0f;
        helloAttempts = 1;
        nextHelloRetry = Time.unscaledTime + RescueRetryPolicy.ComputeHelloDelay(helloAttempts);
        SendRaw(new RescuePacket { Kind = RescueKind.Hello });
        log("[rescue] client.connected");
    }

    private void OnDisconnect()
    {
        var death = Down || Returning || Resetting ? personalDeath : null;
        CancelBenchReturn();
        CancelCheckpointReload();
        StopSpectating();
        RestoreSpectatorPeers();
        cocoons.Clear();
        Unlock(restoreHeroControl: death == null || death.Arrived);
        Down = false;
        Resetting = false;
        Returning = false;
        ChangingScene = false;
        GiveUpRequested = false;
        readySent = false;
        retryScene = null;
        personalDeath = null;
        session = "";
        helloAttempts = 0;
        nextHelloRetry = 0f;
        downAcknowledgementDeadline = 0f;
        nextDownRetryAt = 0f;
        Peers.Clear();
        placement.Reset();
        reportedBossDefeats.Clear();
        battleSceneCompleted.Clear();
        nextBossCompletionScan = 0f;
        battleCandidates.Clear();
        bossIndexDirty = true;
        bossActiveForPresence = false;
        externalCutsceneControlHeld = false;
        deferPostCutsceneControlWatch = false;
        postCutsceneClearSince = -1f;
        if (death is { Arrived: false })
        {
            disconnectDeath = death;
            death.Start();
            log("[rescue] client.disconnectDeath");
        }
        log("[rescue] client.disconnected");
    }

    internal void Tick()
    {
        if (disconnectDeath is { IsPending: false }) disconnectDeath = null;
        var activeScene = UnitySceneManager.GetActiveScene();
        // Track scene entry while disconnected too, so joining cannot restart the window.
        entryProtection.Update(activeScene.handle, Time.unscaledTimeAsDouble);
        if (activeScene.handle != localSceneHandle)
        {
            localSceneHandle = activeScene.handle;
            localVisit++;
            battleSceneCompleted.Clear();
            nextBossCompletionScan = 0f;
            bossIndexDirty = true;
            bossActiveForPresence = false;
            reportedBossDefeats.Clear();
        }

        if (!Connected)
        {
            if (patched && api?.NetClient.IsConnected == true && session.Length == 0 &&
                nextHelloRetry > 0f && Time.unscaledTime >= nextHelloRetry)
            {
                helloAttempts++;
                nextHelloRetry = Time.unscaledTime + RescueRetryPolicy.ComputeHelloDelay(helloAttempts);
                SendRaw(new RescuePacket { Kind = RescueKind.Hello });
                if (helloAttempts <= 3 || helloAttempts % 5 == 0)
                    log($"[rescue] client.helloRetry attempt={helloAttempts}");
            }
            return;
        }
        if (Down && localDownLifeVersion == 0 && downAcknowledgementDeadline != 0f)
        {
            float now = Time.unscaledTime;
            if (now >= downAcknowledgementDeadline)
            {
                downAcknowledgementDeadline = 0f;
                nextDownRetryAt = 0f;
                log("[rescue] Down could not be confirmed, continuing with native death");
                api?.ClientManager.Disconnect();
                return;
            }
            if (nextDownRetryAt > 0f && now >= nextDownRetryAt)
            {
                nextDownRetryAt = now + RescueRetryPolicy.DownRetryIntervalSeconds;
                if (personalDeath != null && LocalScene == DeathScene && localVisit == downVisit)
                {
                    SendPresence(reliablePresence: true, positionOverride: downPresencePosition,
                        readyOverride: downPresenceReady, visitOverride: downVisit);
                    Send(new RescuePacket
                    {
                        Kind = RescueKind.Down,
                        Serial = downSerial,
                        Visit = downVisit,
                        Scene = DeathScene,
                        X = DeathPosition.x,
                        Y = DeathPosition.y,
                        Key = personalDeath.Destination,
                        Name = personalDeath.Marker,
                        Value = personalDeath.RespawnType,
                        Flag = downInBoss
                    });
                    log($"[rescue] client.downRetry serial={downSerial} scene={DeathScene}");
                }
            }
        }

        using var measureTick = CombatTiming.MeasureWindow("RescueClient.Tick");
        TickBenchAndSpectators();
        placement.Tick();
        if (Time.unscaledTime >= nextBossCompletionScan)
        {
            // Read the latched completion flag on cached, active BattleScene components.
            nextBossCompletionScan = Time.unscaledTime + .25f;
            ObserveBossCompletions();
        }

        if (lockedHero != null && (Down || Resetting || Returning))
        {
            selfChangingControl = true;
            try
            {
                if (restoreControl || Down) lockedHero.RelinquishControl();
                else lockedHero.IgnoreInput();
            }
            finally { selfChangingControl = false; }
            if (lockedHero.GetComponent<Rigidbody2D>() is { } rb)
                rb.linearVelocity = Vector2.zero;
            HeroTakeNoDamageField?.SetValue(lockedHero, true);
            HeroBox.Inactive = true;
            if (Down) lockedHero.transform.position = Spectating ? SpectatorPosition() : DeathPosition;
        }

        // Post-cutscene safety watchdog: if Boss death revival deferred control restoration while a native
        // Boss death cutscene/dialogue was active, confirm Hornet regains control once the cutscene exits.
        if (deferPostCutsceneControlWatch && !Down && !Returning && !Resetting && !ChangingScene)
        {
            var hero = HeroController.UnsafeInstance;
            var gm = GameManager.UnsafeInstance;
            if (hero == null || gm == null || gm.GameState == GameState.MAIN_MENU)
            {
                deferPostCutsceneControlWatch = false;
                postCutsceneClearSince = -1f;
            }
            else if (!hero.controlReqlinquished && hero.acceptingInput)
            {
                deferPostCutsceneControlWatch = false;
                postCutsceneClearSince = -1f;
            }
            else if (Playable && gm.GameState == GameState.PLAYING && !IsStoryCutsceneActive(hero))
            {
                if (postCutsceneClearSince < 0f) postCutsceneClearSince = Time.unscaledTime;
                else if (Time.unscaledTime - postCutsceneClearSince >= 0.6f && !hero.cState.dead)
                {
                    deferPostCutsceneControlWatch = false;
                    postCutsceneClearSince = -1f;
                    selfChangingControl = true;
                    try
                    {
                        hero.RegainControl();
                        hero.AcceptInput();
                        hero.StartAnimationControl();
                    }
                    finally { selfChangingControl = false; }
                    log("[rescue] client.postCutsceneControlRestored");
                }
            }
            else
            {
                postCutsceneClearSince = -1f;
            }
        }

        cocoons.Synchronize();

        if (Time.unscaledTime >= nextPresence)
        {
            nextPresence = Time.unscaledTime + 0.1f;
            SendPresence();
        }

        if (Resetting && !readySent && !ChangingScene && Playable &&
            !string.IsNullOrEmpty(retryScene) && LocalScene == retryScene)
        {
            // Native bench respawn owns input, animation and gravity until Hornet gets up.
            // While waiting for Release, Resetting already blocks damage.
            if (PlayerData.instance?.atBench != true)
                Lock(preserveNativeControl: true);
            readySent = true;
            Send(new RescuePacket { Kind = RescueKind.Ready, Scene = retryScene, Visit = localVisit });
            log($"[rescue] client.readySent round={Round} scene={retryScene}");
        }

        TickNativePrompts();
    }

    internal void LateTick()
    {
        if (Down && lockedHero != null)
            lockedHero.transform.position = Spectating ? SpectatorPosition() : DeathPosition;
    }

    internal void HandleGui(Event? e)
    {
        if (e is { type: EventType.KeyDown } && e.keyCode != KeyCode.None && e.keyCode == getAbandonKey())
        {
            if (Connected && Playable && Down && !Resetting && !Returning && !ChangingScene && !GiveUpRequested)
            {
                RequestGiveUp();
                e.Use();
            }
            else if (Connected && Playable && !Down && Spectate.SpectateRuntime.TryExitFromHotkey())
            {
                e.Use();
            }
        }
    }

    private void TickNativePrompts()
    {
        bool paused = GameManager.UnsafeInstance?.isPaused == true;
        bool usingController = NativeHudPromptHost.IsControllerActive();

        bool canRescueAbandon = Connected && Playable && !paused && Down &&
                                !Resetting && !Returning && !ChangingScene && !GiveUpRequested &&
                                (Spectating || RescueAvailable);
        var volMode = Spectate.SpectateRuntime.CurrentDisplayMode;
        bool canVoluntaryExit = Connected && Playable && !paused && !Down &&
                                volMode is VoluntarySpectateDisplayMode.Observing
                                    or VoluntarySpectateDisplayMode.ObservingTargetDown
                                    or VoluntarySpectateDisplayMode.TransitioningToTarget;

        // 1. Gamepad hold-to-abandon / exit spectating (works alongside keyboard AbandonKey)
        float holdProgress = 0f;
        if (usingController && (canRescueAbandon || canVoluntaryExit))
        {
            bool held = NativeHudPromptHost.IsNativeButtonHeld(CocoonPromptRules.NativeHoldAbandonButtonId);
            if (!held)
            {
                controllerHoldSeconds = 0f;
                controllerHoldConsumed = false;
            }
            else if (!controllerHoldConsumed)
            {
                controllerHoldSeconds += Time.unscaledDeltaTime;
                holdProgress = CocoonPromptRules.ComputeHoldProgress(controllerHoldSeconds);
                if (CocoonPromptRules.ShouldCompleteHold(controllerHoldSeconds))
                {
                    controllerHoldConsumed = true;
                    controllerHoldSeconds = 0f;
                    if (canRescueAbandon) RequestGiveUp();
                    else Spectate.SpectateRuntime.TryExitFromHotkey();
                }
            }
        }
        else
        {
            controllerHoldSeconds = 0f;
            controllerHoldConsumed = false;
        }

        // 2. Switch death-spectate teammate via native Right action when 2+ living teammates are in the scene
        int livingTeammates = Down ? CountSameSceneLivingTeammates() : 0;
        if (canRescueAbandon && Spectating && livingTeammates >= 2 &&
            NativeHudPromptHost.WasNativeButtonPressed(CocoonPromptRules.NativeSwitchTargetButtonId))
        {
            SelectNextSpectateTarget();
        }

        string watchedName = Down && Spectating ? ResolveWatchedTeammateName() : "";
        var snap = new CocoonPromptSnapshot(
            connected: Connected || Spectate.SpectateRuntime.IsActive,
            playable: Playable || Spectate.SpectateRuntime.IsActive,
            paused: paused,
            down: Down,
            spectating: Spectating,
            rescueAvailable: RescueAvailable,
            rescueLimit: RescueLimit,
            rescuesUsed: RescuesUsed,
            spectateAfterExhaustion: SpectateAfterExhaustion,
            sameSceneLivingTeammateCount: livingTeammates,
            watchedTeammateName: watchedName,
            giveUpRequested: GiveUpRequested,
            returning: Returning,
            resetting: Resetting,
            changingScene: ChangingScene,
            voluntarySpectateMode: volMode,
            voluntaryTargetName: Spectate.SpectateRuntime.CurrentTargetName,
            voluntaryReturnSceneLabel: Spectate.SpectateRuntime.CurrentReturnSceneLabel,
            usingController: usingController,
            abandonKeyName: getAbandonKey().ToString());

        var plan = CocoonPromptRules.Evaluate(in snap, RT, RTf);
        NativeHudPromptHost.Shared.UpdatePrompt(in plan, holdProgress);
    }

    private int CountSameSceneLivingTeammates()
    {
        if (!Connected) return 0;
        string scene = !string.IsNullOrEmpty(DeathScene) ? DeathScene : LocalScene;
        if (string.IsNullOrEmpty(scene)) return 0;

        double now = Now;
        int count = 0;
        foreach (var pair in Peers)
        {
            var peer = pair.Value;
            if (peer == null || peer.Id == LocalId) continue;
            if (peer.Scene == scene &&
                peer.Life is RescueLife.Alive or RescueLife.Loading &&
                now - peer.Seen < RescueParty.FreshnessSeconds &&
                !Spectate.SpectateRuntime.IsPeerObserving(peer.Id))
            {
                count++;
            }
        }
        return count;
    }

    private string ResolveWatchedTeammateName()
    {
        string scene = !string.IsNullOrEmpty(DeathScene) ? DeathScene : LocalScene;
        if (string.IsNullOrEmpty(scene)) return "";
        double now = Now;
        var target = Peers.Values
            .OrderBy(p => p.Id == selectedPeer ? 0 : 1)
            .ThenBy(p => p.Id)
            .FirstOrDefault(p => p != null && p.Id != LocalId && p.Scene == scene &&
                p.Life is RescueLife.Alive or RescueLife.Loading &&
                now - p.Seen < RescueParty.FreshnessSeconds &&
                !Spectate.SpectateRuntime.IsPeerObserving(p.Id));
        return target?.Name ?? "";
    }

    private void SelectNextSpectateTarget()
    {
        string scene = !string.IsNullOrEmpty(DeathScene) ? DeathScene : LocalScene;
        double now = Now;
        var ids = Peers.Values
            .Where(p => p != null && p.Id != LocalId &&
                        (string.IsNullOrEmpty(scene) || p.Scene == scene) &&
                        p.Life is RescueLife.Alive or RescueLife.Loading &&
                        now - p.Seen < RescueParty.FreshnessSeconds &&
                        !Spectate.SpectateRuntime.IsPeerObserving(p.Id))
            .OrderBy(p => p.Id)
            .Select(p => p.Id)
            .ToArray();
        if (ids.Length == 0) ids = Peers.Keys.OrderBy(i => i).ToArray();
        if (ids.Length == 0) return;

        int idx = Array.IndexOf(ids, selectedPeer);
        selectedPeer = ids[(idx + 1) % ids.Length];
        if (Peers.TryGetValue(selectedPeer, out var chosen) && !string.IsNullOrWhiteSpace(chosen.Name))
            ShowNotice(RTf("已选观战队友：{0}", chosen.Name));
    }

    private static string RT(string source) => UxPlugin.Instance?.Translate(source) ?? source;
    private static string RTf(string template, params object[] args) =>
        UxPlugin.Instance?.TranslateFormat(template, args) ?? string.Format(CultureInfo.InvariantCulture, template, args);

    private void TickBenchAndSpectators()
    {
        bool occupied = PlayerData.instance != null && PlayerData.instance.atBench;
        // Observe rising edge only while alive & playable so native bench respawn does NOT refill budget.
        if (occupied && !benchOccupied && Playable && !Down && !Returning && !Resetting &&
            !ChangingScene && personalDeath == null)
        {
            Send(new RescuePacket
            {
                Kind = RescueKind.BenchRest,
                Serial = ++restSerial,
                Scene = LocalScene,
                Visit = localVisit
            });
            log($"[rescue] client.benchRestSent serial={restSerial} scene={LocalScene}");
        }
        benchOccupied = occupied;

        if (Spectating && Down) HideLocalSpectator();

        if (spectatorPeers.Count > 0)
        {
            obsoleteSpectatorPeers.Clear();
            foreach (var id in spectatorPeers.Keys)
            {
                if (!Peers.TryGetValue(id, out var peer) || peer.Life != RescueLife.Spectating || peer.Scene != LocalScene)
                    obsoleteSpectatorPeers.Add(id);
            }
            for (int i = 0; i < obsoleteSpectatorPeers.Count; i++)
                RestoreSpectatorPeer(obsoleteSpectatorPeers[i]);
            obsoleteSpectatorPeers.Clear();
        }

        foreach (var pair in Peers)
        {
            if (pair.Value.Life != RescueLife.Spectating || pair.Value.Scene != LocalScene) continue;
            var avatar = PlayerContainer(pair.Key);
            if (avatar == null)
            {
                if (spectatorPeers.ContainsKey(pair.Key)) RestoreSpectatorPeer(pair.Key);
                continue;
            }
            if (!spectatorPeers.TryGetValue(pair.Key, out var hide))
                spectatorPeers[pair.Key] = hide = new RescueVisualHide();
            hide.Hide(avatar);
        }
    }

    private static bool IsBattleSceneCompleted(BattleScene bs) =>
        BattleSceneCompletedField?.GetValue(bs) is bool done && done;

    private void ObserveBossCompletions()
    {
        if (!Playable || Resetting || Returning || ChangingScene) { bossActiveForPresence = false; return; }

        using var measurement = CombatTiming.MeasureWindow("RescueClient.ObserveBossCompletions");
        bool reportCompletion = RescueEnabled && BossVictoryRescue || SpectateAfterExhaustion;
        RefreshBossIndex();
        bool activeBattle = false;
        foreach (var scene in battleCandidates)
        {
            if (scene == null || !scene.gameObject.activeInHierarchy) continue;
            int instanceId = scene.GetInstanceID();
            bool wasCompleted = battleSceneCompleted.TryGetValue(instanceId, out var prev) && prev;
            bool isCompleted = IsBattleSceneCompleted(scene);
            activeBattle |= !isCompleted;
            battleSceneCompleted[instanceId] = isCompleted;
            if (reportCompletion && !wasCompleted && isCompleted && reportedBossDefeats.Add(instanceId))
                ReportBossDefeated($"BattleScene:{scene.name}");
        }
        bossActiveForPresence = activeBattle || HasOtherLivingBossInScene(null);
    }

    private IEnumerable<T> FindLoadedSceneComponents<T>(bool includeInactive = false) where T : Component
    {
        // Include additive Boss scenes and the persistent scene containing the plugin host.
        // The root walk stays scoped to scene objects and sees new spawns on the next query.
        var persistentScene = coroutineHost.gameObject.scene;
        var roots = new List<GameObject>();
        var components = new List<T>();
        int sceneCount = UnitySceneManager.sceneCount;
        for (int i = 0; i <= sceneCount; i++)
        {
            Scene scene = i == sceneCount ? persistentScene : UnitySceneManager.GetSceneAt(i);
            if (!scene.IsValid() || !scene.isLoaded || (i < sceneCount && scene == persistentScene)) continue;

            scene.GetRootGameObjects(roots);
            foreach (var root in roots)
            {
                if (root == null || (!includeInactive && !root.activeInHierarchy)) continue;
                root.GetComponentsInChildren(includeInactive, components);
                foreach (var component in components)
                    if (component != null) yield return component;
            }
        }
    }

    private void RefreshBossIndex()
    {
        int count = UnitySceneManager.sceneCount;
        if (bossIndexDirty || indexedSceneCount != count)
        {
            bossIndexDirty = false;
            indexedSceneCount = count;
            using var measurement = CombatTiming.MeasureWindow("RescueClient.RefreshBossIndex");
            battleCandidates.Clear();
            foreach (var battle in FindLoadedSceneComponents<BattleScene>(includeInactive: true)) battleCandidates.Add(battle);
        }
        else battleCandidates.RemoveWhere(static battle => battle == null);
    }

    private static void AfterBattleAwake(BattleScene __instance) => current?.battleCandidates.Add(__instance);
    internal bool InBossEncounter()
    {
        using var measurement = CombatTiming.MeasureWindow("RescueClient.InBossEncounter");
        RefreshBossIndex();
        foreach (var bs in battleCandidates)
            if (bs != null && bs.gameObject.activeInHierarchy && !IsBattleSceneCompleted(bs)) return true;
        return HasOtherLivingBossInScene(null);
    }

    internal bool ContinuesAfterPersonalDeath(string scene)
    {
        if (!Connected || !Returning || scene != DeathScene || LocalScene != scene) return false;
        double now = Now;
        foreach (var peer in Peers.Values)
            if (peer.Id != LocalId && PersonalDeathRules.KeepCombat(Returning, Resetting, encounterEnded,
                localVisit == downVisit, peer.Scene == scene, peer.Life, now - peer.Seen,
                Spectate.SpectateRuntime.IsPeerObserving(peer.Id))) return true;
        return false;
    }

    internal bool HasSameSceneLivingTeammate()
    {
        if (!Connected) return false;
        string scene = LocalScene;
        if (string.IsNullOrEmpty(scene)) return false;

        double now = Now;
        foreach (var pair in Peers)
        {
            var peer = pair.Value;
            if (peer == null || peer.Id == LocalId) continue;
            if (peer.Scene == scene &&
                peer.Life is RescueLife.Alive or RescueLife.Loading &&
                now - peer.Seen < RescueParty.FreshnessSeconds &&
                !Spectate.SpectateRuntime.IsPeerObserving(peer.Id))
                return true;
        }

        if (api != null)
        {
            foreach (var p in api.ClientManager.Players)
            {
                if (p == null || !p.IsInLocalScene) continue;
                if (Spectate.SpectateRuntime.IsPeerObserving(p.Id)) continue;
                if (Peers.TryGetValue(p.Id, out var rp) && RescueParty.IsDefeated(rp.Life)) continue;
                return true;
            }
        }
        return false;
    }

    private bool IsBossHealthObject(GameObject? obj, HealthManager? hm)
    {
        if (obj == null) return false;
        if (hm != null)
        {
            if (CombatRuntime.IsDedicatedBoss(hm) || CombatRuntime.IsInNativeBossScope(hm))
                return true;
            int initHp = ReadInitHp(hm);
            string path = initHp >= 120 ? BuildHierarchyPath(obj.transform) : "";
            return HealthScalingRules.ClassifyEnemy(LocalScene, obj.name, path, initHp, false, false) == EnemyScalingKind.Boss;
        }
        string objPath = BuildHierarchyPath(obj.transform);
        return HealthScalingRules.ClassifyEnemy(LocalScene, obj.name, objPath, 0, false, false) == EnemyScalingKind.Boss;
    }

    private bool HasOtherLivingBossInScene(HealthManager? dyingBoss)
    {
        var candidates = (ActiveHealthManagers?.GetValue(null) as List<HealthManager>) ?? FindLoadedSceneComponents<HealthManager>();
        foreach (var hm in candidates)
        {
            if (hm == null || !hm.gameObject.activeInHierarchy || ReferenceEquals(hm, dyingBoss) || hm.isDead || hm.hp <= 0)
                continue;
            if (IsBossHealthObject(hm.gameObject, hm))
                return true;
        }
        return false;
    }

    private void TryReportBossDeathFromObject(GameObject? obj, HealthManager? hm, string sourceTag)
    {
        if (obj == null || !Connected || Resetting || Returning || Down || ChangingScene) return;
        if (!(RescueEnabled && BossVictoryRescue || SpectateAfterExhaustion)) return;
        if (!IsInGameplayOrCutscene()) return;
        if (!IsBossHealthObject(obj, hm)) return;
        if (HasOtherLivingBossInScene(hm)) return;

        int id = obj.GetInstanceID();
        if (!reportedBossDefeats.Add(id)) return;
        ReportBossDefeated($"BossDeath:{sourceTag}:{obj.name}");
    }

    private bool IsInGameplayOrCutscene()
    {
        var gm = GameManager.UnsafeInstance;
        var hero = HeroController.UnsafeInstance;
        if (gm == null || hero == null || PlayerData.instance == null) return false;
        string scene = LocalScene;
        if (string.IsNullOrEmpty(scene) || scene.StartsWith("Menu_", StringComparison.Ordinal) ||
            scene == "Pre_Menu_Loader" || scene == "Pre_Menu_Intro" ||
            scene == "Quit_To_Menu" || scene == "Opening_Sequence" || scene == "PermaDeath")
            return false;
        return !gm.IsInSceneTransition && (gm.GameState == GameState.PLAYING || gm.GameState == GameState.CUTSCENE);
    }

    private bool IsStoryCutsceneActive(HeroController? hero)
    {
        var gm = GameManager.UnsafeInstance;
        if (gm != null && gm.GameState == GameState.CUTSCENE) return true;
        if (hero?.cState != null && hero.cState.isInCutsceneMovement) return true;
        if (QuestProgress.IsInteractiveBusy()) return true;
        return externalCutsceneControlHeld;
    }

    private static int ReadInitHp(HealthManager health)
    {
        try
        {
            if (HealthInitHpField?.GetValue(health) is int init && init > 0) return init;
        }
        catch { }
        return Math.Max(health.hp, 0);
    }

    private static string BuildHierarchyPath(Transform? t)
    {
        if (t == null) return "";
        var parts = new List<string>(6);
        int depth = 0;
        while (t != null && depth < 12)
        {
            parts.Add(t.name);
            t = t.parent;
            depth++;
        }
        parts.Reverse();
        var sb = new StringBuilder(64);
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0) sb.Append('/');
            sb.Append(parts[i]);
        }
        return sb.ToString();
    }

    // A downed simulation owner cannot report a victory. A living peer can
    // witness the validated final outcome even when its replica never runs Die.
    internal static void ObserveMemoryVictory(string scene)
    {
        if (current is not { } client || !client.Connected || client.Down || client.Spectating || client.ChangingScene ||
            client.Resetting || client.Returning || !(client.RescueEnabled && client.BossVictoryRescue || client.SpectateAfterExhaustion) ||
            client.localSceneHandle != UnitySceneManager.GetActiveScene().handle || client.LocalScene != scene || !client.IsInGameplayOrCutscene()) return;
        // Zero is not a live Unity instance ID. Reserve it for one final cue per visit, independent of wave controllers.
        if (client.reportedBossDefeats.Add(0)) client.ReportBossDefeated("MemoryOutcome");
    }

    private void ReportBossDefeated(string source)
    {
        if (!Connected || !(RescueEnabled && BossVictoryRescue || SpectateAfterExhaustion) ||
            Resetting || Returning || Down)
            return;

        settlementScene = LocalScene;
        settlementVisit = localVisit;
        settlementToken = 0;
        settlementUntil = Now + 17.0;
        log($"[rescue] client.bossDefeated scene={LocalScene} visit={localVisit} source=\"{source}\"");
        Send(new RescuePacket
        {
            Kind = RescueKind.BossDefeated,
            Serial = ++bossReportSerial,
            Visit = localVisit,
            Scene = LocalScene
        });
    }

    private void SendPresence(
        bool reliablePresence = false,
        Vector3? positionOverride = null,
        bool? readyOverride = null,
        uint? visitOverride = null)
    {
        var hero = HeroController.instance;
        var pd = PlayerData.instance;
        if (hero == null || pd == null) return;

        var pos = positionOverride ?? hero.transform.position;
        bool ready = readyOverride ?? (Playable && !ChangingScene && !Down && !Resetting && !Returning &&
            hero.acceptingInput && !hero.controlReqlinquished && !hero.cState.dead &&
            !hero.cState.hazardDeath && !hero.cState.hazardRespawning && !hero.cState.transitioning);

        bool memory = GameManager.instance != null && GameManager.instance.IsMemoryScene();
        RescueCheckpointRules.ResolveCheckpoint(
            memory,
            pd.dreamReturnScene,
            pd.tempRespawnScene,
            pd.tempRespawnMarker,
            pd.tempRespawnType,
            pd.respawnScene,
            pd.respawnMarkerName,
            pd.respawnType,
            out string cpScene,
            out string cpMarker,
            out int cpType);

        Send(new RescuePacket
        {
            Kind = RescueKind.Presence,
            ForceReliable = reliablePresence,
            Serial = ++sequence,
            Aux = bossActiveForPresence ? 1u : 0u,
            Visit = visitOverride ?? localVisit,
            Scene = LocalScene,
            X = pos.x,
            Y = pos.y,
            Flag = ready,
            Key = cpScene,
            Name = cpMarker,
            Value = cpType
        }, reliablePresence);
    }

    private void Receive(RescuePacket m)
    {
        if (m.Kind == RescueKind.Welcome)
        {
            if (session.Length != 0 && session != m.Session) return;
            session = m.Session;
            LocalId = m.Id;
            Round = m.Round;
            helloAttempts = 0;
            nextHelloRetry = 0f;
            var settings = RescueSettings.Unpack(m.Value, (int)m.Aux);
            RescueEnabled = settings.RescueEnabled;
            RescueLimit = settings.RescueLimit;
            BossVictoryRescue = settings.BossVictoryRescue;
            SpectateAfterExhaustion = settings.SpectateAfterExhaustion;
            EntryProtectionEnabled = settings.EntryProtection;
            nextPresence = 0f;
            log($"[rescue] client.welcome id={LocalId} round={Round} enabled={RescueEnabled} limit={RescueLimit} boss={BossVictoryRescue} spectate={SpectateAfterExhaustion} entry={EntryProtectionEnabled}");
            return;
        }

        if (session.Length == 0 || m.Session != session) return;

        if (m.Kind == RescueKind.Wipe)
        {
            if (m.Round <= releasedRound || (m.Round <= Round && Resetting) || m.Round < Round) return;
            Round = m.Round;
            CancelBenchReturn();
            CancelCheckpointReload();
            StopSpectating();
            RestoreSpectatorPeers();
            cocoons.Clear();
            Resetting = true;
            Down = false;
            Returning = false;
            GiveUpRequested = false;
            downAcknowledgementDeadline = 0f;
            nextDownRetryAt = 0f;
            readySent = false;
            Peers.Clear();
            log($"[rescue] client.wipe round={Round}");
            ShowNotice("全队倒下，正在返回各自复活点重新开始…");
            checkpointReloadRoutine = coroutineHost.StartCoroutine(ReloadCheckpoint(session, m.Round));
            return;
        }

        if (m.Round != Round) return;

        switch (m.Kind)
        {
            case RescueKind.RescueStatus:
                ReceiveRescueStatus(m);
                break;

            case RescueKind.Roster:
                if (m.Id == LocalId) break;
                if (!Peers.TryGetValue(m.Id, out var p)) Peers[m.Id] = p = new RescuePeer { Id = m.Id };
                if (m.Serial < p.Sequence || m.Aux < p.LifeVersion) break;
                p.Sequence = m.Serial;
                p.LifeVersion = m.Aux;
                p.Life = (RescueLife)m.Value;
                p.Name = m.Name;
                p.Scene = m.Scene;
                p.Visit = m.Visit;
                p.X = m.X;
                p.Y = m.Y;
                if (m.Flag) p.Seen = Now;
                else p.Seen = double.NegativeInfinity;
                if (p.Life == RescueLife.Down && uint.TryParse(m.Key, out var incomingDown) && incomingDown >= p.DownSerial)
                    p.DownSerial = incomingDown;
                break;

            case RescueKind.Left:
                cocoons.Remove(m.Id);
                RestoreSpectatorPeer(m.Id);
                Peers.Remove(m.Id);
                break;

            case RescueKind.Down:
                ReceiveDown(m);
                break;

            case RescueKind.RescueAnchor:
                placement.ReceiveAnchor(m);
                if (m.Id != LocalId && m.Value > 0 && Peers.TryGetValue(m.Id, out var moved) &&
                    moved.Life == RescueLife.Down && moved.DownSerial == m.Serial &&
                    moved.Scene == m.Scene && m.Aux >= moved.LifeVersion)
                {
                    moved.LifeVersion = m.Aux;
                    moved.X = m.X;
                    moved.Y = m.Y;
                    moved.Seen = Now;
                    cocoons.Synchronize();
                }
                break;

            case RescueKind.Spectating:
                ReceiveSpectating(m);
                break;

            case RescueKind.CocoonStruck:
                if (m.Scene == LocalScene && cocoons.Get(m.Id) is { } cocoon && cocoon.Serial == m.Serial)
                {
                    cocoon.PlayHit();
                    SilkConnectApiBridge.NotifyCocoonStruck(m.Id, m.Serial);
                }
                break;

            case RescueKind.Revived:
                ReceiveRevived(m, ReviveReason.Needle);
                break;

            case RescueKind.BossRevived:
                ReceiveRevived(m, ReviveReason.BossVictory);
                break;

            case RescueKind.BenchRevived:
                ReceiveRevived(m, ReviveReason.BenchExhaustion);
                break;

            case RescueKind.BossVictory:
                ReceiveBossVictory(m);
                break;

            case RescueKind.BossSettlementReady:
                if (m.Target == LocalId && m.Serial == settlementToken && m.Aux == settlementVisit && m.Scene == settlementScene)
                    settlementUntil = 0;
                break;

            case RescueKind.Returning:
                ReceiveReturning(m);
                break;

            case RescueKind.Returned:
                ReceiveReturned(m);
                break;

            case RescueKind.GiveUpDenied:
                if (m.Id == LocalId && m.Serial == downSerial)
                {
                    GiveUpRequested = false;
                    if (Down) ShowNotice("当前无法放弃或观战：没有可用队友／复活点，或团灭重置已开始");
                }
                break;

            case RescueKind.Release:
                if (!Resetting) break;
                releasedRound = m.Round;
                Resetting = false;
                readySent = false;
                Unlock();
                personalDeath = null;
                log($"[rescue] client.released round={m.Round}");
                ShowNotice("全队加载完成，重新出发");
                break;
        }
    }

    private void ReceiveRescueStatus(RescuePacket m)
    {
        if (m.Id != LocalId || m.Serial < rescueStatusSerial || m.Aux < rescueStatusRest) return;
        RescuesUsed = m.Aux > rescueStatusRest
            ? Math.Max(0, m.Value)
            : Math.Max(RescuesUsed, m.Value);
        rescueStatusSerial = m.Serial;
        rescueStatusRest = m.Aux;
        log($"[rescue] client.status used={RescuesUsed} limit={RescueLimit} restSerial={rescueStatusRest}");
    }

    private void ReceiveDown(RescuePacket m)
    {
        var downLife = m.Value == (int)RescueLife.Spectating ? RescueLife.Spectating : RescueLife.Down;
        if (m.Id == LocalId)
        {
            if (Down && m.Serial == downSerial && m.Aux >= localDownLifeVersion)
            {
                localDownLifeVersion = m.Aux;
                downAcknowledgementDeadline = 0f;
                nextDownRetryAt = 0f;
                if (Spectating && downLife != RescueLife.Spectating) StopSpectating();
                Spectating = downLife == RescueLife.Spectating;
                if (Spectating)
                {
                    cocoons.Remove(LocalId);
                    HideLocalSpectator();
                    NativeHudPromptHost.Shared.ClearEventNotice();
                }
            }
            return;
        }

        if (!Peers.TryGetValue(m.Id, out var peer)) Peers[m.Id] = peer = new RescuePeer { Id = m.Id };
        if (m.Aux < peer.LifeVersion || m.Serial < peer.DownSerial ||
            (m.Aux == peer.LifeVersion && peer.Life != downLife))
            return;

        peer.DownSerial = m.Serial;
        peer.LifeVersion = m.Aux;
        peer.Life = downLife;
        peer.Name = m.Name;
        peer.Scene = m.Scene;
        peer.Visit = m.Visit;
        peer.X = m.X;
        peer.Y = m.Y;
        peer.Seen = Now;
        cocoons.Synchronize();
    }

    private void ReceiveSpectating(RescuePacket m)
    {
        if (Resetting || m.Serial == 0) return;
        if (m.Id == LocalId)
        {
            if (!Down || Returning || m.Serial != downSerial || m.Scene != DeathScene || m.Aux <= localDownLifeVersion)
                return;
            localDownLifeVersion = m.Aux;
            downAcknowledgementDeadline = 0f;
            nextDownRetryAt = 0f;
            GiveUpRequested = false;
            Spectating = true;
            cocoons.Remove(LocalId);
            HideLocalSpectator();
            log($"[rescue] client.spectating serial={m.Serial} scene={m.Scene}");
            NativeHudPromptHost.Shared.ClearEventNotice();
        }
        else if (Peers.TryGetValue(m.Id, out var peer) && m.Serial == peer.DownSerial && m.Aux > peer.LifeVersion)
        {
            peer.Life = RescueLife.Spectating;
            peer.LifeVersion = m.Aux;
            cocoons.Remove(m.Id);
        }
    }

    private void ReceiveRevived(RescuePacket m, ReviveReason reason)
    {
        bool bossRecovery = reason == ReviveReason.BossVictory;
        bool benchRecovery = reason == ReviveReason.BenchExhaustion;
        bool bypassSpectateGuard = bossRecovery || benchRecovery;
        if (Resetting || m.Serial == 0 || (reason == ReviveReason.Needle && m.Target == m.Id)) return;

        if (m.Id == LocalId && Down && (!Spectating || bypassSpectateGuard) &&
            m.Serial == downSerial && m.Scene == DeathScene &&
            m.Aux > localDownLifeVersion && !Returning && !ChangingScene)
        {
            var hero = HeroController.UnsafeInstance;
            if (hero == null) return;

            Vector3? landing;
            if (bossRecovery)
            {
                var survivorAnchor = new Vector3(m.X, m.Y, DeathPosition.z);
                landing = placement.FindSafeNearPosition(hero, survivorAnchor) ?? survivorAnchor;
            }
            else if (benchRecovery)
            {
                // Bench rest revives exhaustion-spectating teammates right in place in their current scene.
                landing = placement.FindRescuePosition(hero) ?? DeathPosition;
            }
            else
            {
                landing = placement.FindNeedleRevivePosition(hero);
            }

            if (!landing.HasValue)
            {
                GiveUpRequested = true;
                Send(new RescuePacket
                {
                    Kind = RescueKind.RescueUnavailable,
                    Serial = downSerial,
                    Aux = m.Aux,
                    Scene = DeathScene
                });
                log($"[rescue] client.unsafeRescue serial={downSerial} acceptedVersion={m.Aux}");
                ShowNotice("地形已无法承载复活，正在返回自己的复活点…");
                return;
            }

            // Cutscene safety: for Boss death revival, inspect whether Silksong's Boss death cutscene / dialogue
            // currently owns Hornet's control or camera so reviving never steals cutscene control or breaks framing.
            var restorePlan = bossRecovery
                ? RescueCutsceneRules.EvaluateBossReviveRestore(
                    gameStateCutscene: GameManager.UnsafeInstance?.GameState == GameState.CUTSCENE,
                    heroCutsceneMovement: hero.cState != null && hero.cState.isInCutsceneMovement,
                    dialogueBusy: QuestProgress.IsInteractiveBusy(),
                    externalControlLock: externalCutsceneControlHeld,
                    cameraExternallyControlled: deathCamera != null && deathCamera.mode != CameraController.CameraMode.FROZEN)
                : new BossReviveRestorePlan(restoreHeroControlNow: true, restoreCameraToHeroNow: true, deferPostCutsceneControlWatch: false);

            hero.transform.position = landing.Value;
            Physics2D.SyncTransforms();
            localDownLifeVersion = m.Aux;
            downAcknowledgementDeadline = 0f;
            nextDownRetryAt = 0f;
            GiveUpRequested = false;
            StopSpectating();
            cocoons.Remove(LocalId);
            Down = false;
            Unlock(restoreHeroControl: restorePlan.RestoreHeroControlNow, restoreCamera: restorePlan.RestoreCameraToHeroNow);

            deferPostCutsceneControlWatch = restorePlan.DeferPostCutsceneControlWatch;
            postCutsceneClearSince = -1f;
            externalCutsceneControlHeld = false;

            if (bossRecovery || benchRecovery || placement.AirAnchor || placement.InPlaceAnchor)
            {
                hero.ResetAirMoves();
                hero.AffectedByGravity(true);
            }
            if ((bossRecovery || benchRecovery) && restorePlan.RestoreCameraToHeroNow)
            {
                var cam = GameCameras.instance?.cameraController;
                if (cam != null && cam.mode != CameraController.CameraMode.FROZEN)
                    cam.PositionToHero(false);
            }

            // Intercepting Die skips the native frost reset. A full meter can
            // otherwise kill a 1 HP revive on the next 1.75 s tick, even on land.
            if (personalDeath?.WasFrostDeath == true) hero.SetFrostAmount(0f);
            personalDeath = null;
            SetReviveHealth(hero);
            HeroStartInvulnerableMethod?.Invoke(hero, new object[] { hero.INVUL_TIME });
            if (reason == ReviveReason.Needle) PlayNeedleBreak(m);
            else RescueCocoonService.PlayRecoveryEffect(landing.Value);

            string kindTag = reason switch
            {
                ReviveReason.BossVictory => "boss",
                ReviveReason.BenchExhaustion => "bench",
                _ => "needle"
            };
            log($"[rescue] client.revived kind={kindTag} serial={m.Serial} rescuer={m.Target} hp={PlayerData.instance?.health ?? -1} pos=({landing.Value.x:F2},{landing.Value.y:F2}) restoreControl={restorePlan.RestoreHeroControlNow} restoreCam={restorePlan.RestoreCameraToHeroNow} deferWatch={restorePlan.DeferPostCutsceneControlWatch}");
            SilkConnectApiBridge.NotifyRescueRevived(
                LocalId, isLocal: true, m.Serial, landing.Value, (SilkReviveReason)(byte)reason);
            NativeHudPromptHost.Shared.ClearEventNotice();
            if (reason == ReviveReason.BenchExhaustion)
            {
                ShowNotice(string.IsNullOrWhiteSpace(m.Name)
                    ? RT("队友坐下了长椅，你已原地复活")
                    : RTf("队友 {0} 坐下了长椅，你已原地复活", m.Name));
            }
        }

        if (Peers.TryGetValue(m.Id, out var revived) &&
            m.Serial >= revived.DownSerial && m.Serial > revived.RescueFeedbackSerial &&
            m.Aux >= revived.LifeVersion &&
            (m.Aux > revived.LifeVersion || revived.Life is RescueLife.Alive or RescueLife.Loading))
        {
            revived.RescueFeedbackSerial = m.Serial;
            cocoons.Remove(m.Id);
            RestoreSpectatorPeer(m.Id);
            revived.LifeVersion = m.Aux;
            revived.Life = RescueLife.Alive;
            if (reason == ReviveReason.Needle && m.Target == LocalId && Connected && Playable &&
                !Down && !Returning && !ChangingScene && HeroController.instance != null)
            {
                HeroController.instance.AddSilk(RescueCocoonService.SilkReward, true, SilkSpool.SilkAddSource.Normal);
                log($"[rescue] client.rescuerReward target={m.Id} serial={m.Serial} silk={PlayerData.instance?.silk ?? -1}");
            }
            if (IsInGameplayOrCutscene() && m.Scene == LocalScene)
            {
                if (reason == ReviveReason.Needle) PlayNeedleBreak(m);
                else RescueCocoonService.PlayRecoveryEffect(new Vector3(m.X, m.Y, 0f));
                SilkConnectApiBridge.NotifyRescueRevived(
                    m.Id, isLocal: false, m.Serial, new Vector3(m.X, m.Y, 0f), (SilkReviveReason)(byte)reason);
            }
        }
    }

    private void PlayNeedleBreak(RescuePacket m)
    {
        try { cocoons.PlayNeedleBreak(m.Serial, new Vector3(m.X, m.Y, 0f)); }
        catch (Exception ex) { log($"[rescue] warning: native cocoon break effect serial={m.Serial}: {ex}"); }
    }

    private void ReceiveBossVictory(RescuePacket m)
    {
        if (m.Serial == 0 || m.Serial <= lastBossVictory || m.Target != LocalId ||
            m.Aux != localVisit || m.Scene != LocalScene)
            return;

        lastBossVictory = m.Serial;
        settlementScene = m.Scene;
        settlementVisit = m.Aux;
        settlementToken = m.Serial;
        settlementUntil = Now + 17.0;

        bool recover = ((BossVictoryRescue && RescueEnabled) || Spectating) &&
            Down && !Resetting && !Returning && !ChangingScene && DeathScene == m.Scene;

        Send(new RescuePacket
        {
            Kind = RescueKind.BossRecoveryRequest,
            Serial = downSerial,
            Aux = m.Serial,
            Visit = localVisit,
            Scene = m.Scene,
            Flag = !recover
        });
        log($"[rescue] client.bossRecoverySent token={m.Serial} recover={recover} downSerial={downSerial}");
    }

    private void ReceiveReturning(RescuePacket m)
    {
        if (m.Id == LocalId && (Down || (!Returning && personalDeath != null)) &&
            m.Serial == downSerial && !Resetting && !Returning)
        {
            StopSpectating();
            encounterEnded = m.Name is "boss-failed" or "boss-victory";
            GiveUpRequested = false;
            downAcknowledgementDeadline = 0f;
            nextDownRetryAt = 0f;
            Returning = true;
            Down = false;
            cocoons.Remove(LocalId);
            log($"[rescue] client.returning serial={m.Serial} reason={m.Name} dest={m.Scene}");
            if (m.Name == "boss-failed")
                ShowNotice("Boss 房内无人能继续战斗，本场失败，返回自己的复活点…");
            benchReturnRoutine = coroutineHost.StartCoroutine(ReturnToBench(m));
        }

        if (Peers.TryGetValue(m.Id, out var leaving) && m.Aux > leaving.LifeVersion)
        {
            cocoons.Remove(m.Id);
            RestoreSpectatorPeer(m.Id);
            leaving.LifeVersion = m.Aux;
            leaving.Life = RescueLife.Returning;
        }
    }

    private void ReceiveReturned(RescuePacket m)
    {
        if (m.Id == LocalId && Returning && m.Serial == downSerial && !Resetting)
        {
            Returning = false;
            GiveUpRequested = false;
            Unlock();
            personalDeath = null;
            log($"[rescue] client.returned serial={m.Serial} scene={m.Scene}");
            ShowNotice(encounterEnded ? "本场已结束，已回到自己的复活点" : "已回到自己的复活点，队友继续当前战斗");
        }

        if (Peers.TryGetValue(m.Id, out var returned) && m.Aux > returned.LifeVersion)
        {
            returned.LifeVersion = m.Aux;
            returned.Life = RescueLife.Alive;
            returned.Scene = m.Scene;
            returned.Visit = m.Visit;
            returned.X = m.X;
            returned.Y = m.Y;
        }
    }

    private void HandleInterceptedDeath(HeroController hero, bool nonLethal, bool frostDeath)
    {
        // Rushing water bypasses TakeDamage. Leave the native swimming state before
        // Lock captures control and physics; ordinary swimming is not a hazard.
        var water = hero.GetComponent<HeroWaterController>();
        bool rushingWater = water != null && water.IsInWater && FlowHazard(water);
        // A rescuer entering the same ice water or slide loses the ability to
        // strike again. Reuse safe trail placement, not a global input reset.
        bool frostTraversal = RescueHazardRules.IsFrostTraversal(frostDeath,
            water != null && water.IsInWater, SlideSurface.IsHeroSliding);
        bool isTerrainHazard = rushingWater || frostTraversal || takingDamage && RescueHazardRules.IsTerrainHazard(damageHazard);
        var preDeathPos = hero.transform.position;
        bool preDeathReady = Playable && !ChangingScene && !Down && !Resetting && !Returning &&
            hero.acceptingInput && !hero.controlReqlinquished && !hero.cState.dead &&
            !hero.cState.hazardDeath && !hero.cState.hazardRespawning && !hero.cState.transitioning;
        personalDeath = new PersonalDeathContext(hero, nonLethal, frostDeath, v => bypassDieHook = v);
        DeathScene = LocalScene;
        bool inBoss = InBossEncounter();
        placement.BeginDown(hero, isTerrainHazard, inBoss, rushingWater, frostTraversal);
        var landing = placement.FindInitialRescuePosition(hero);
        DeathPosition = landing ?? preDeathPos;
        if (rushingWater) water!.ExitWaterRegionIfInside();

        hero.SetHeroParent(null);
        hero.transform.position = DeathPosition;
        Physics2D.SyncTransforms();
        ReleaseLocalHazardInteractions(hero);

        deathCamera = GameCameras.instance?.cameraController;
        if (deathCamera != null)
        {
            savedCameraMode = deathCamera.mode;
            if (deathCamera.cam != null)
            {
                var vp = deathCamera.cam.WorldToViewportPoint(DeathPosition);
                if (vp.z <= 0f || vp.x <= 0f || vp.x >= 1f || vp.y <= 0f || vp.y >= 1f)
                {
                    var view = deathCamera.KeepWithinSceneBounds(DeathPosition);
                    deathCamera.SnapTo(view.x, view.y);
                }
            }
            savedCameraPosition = deathCamera.transform.position;
            deathCamera.FreezeInPlace(false);
        }

        Down = true;
        bool sameRoomPeer = HasSameSceneLivingTeammate();
        Spectating = !RescueAvailable && SpectateAfterExhaustion && (inBoss || sameRoomPeer);
        downSerial++;
        localDownLifeVersion = 0;
        float now = Time.unscaledTime;
        downAcknowledgementDeadline = now + RescueRetryPolicy.DownAckTimeoutSeconds;
        nextDownRetryAt = now + RescueRetryPolicy.DownFirstRetrySeconds;
        downPresencePosition = preDeathPos;
        downPresenceReady = preDeathReady;
        downInBoss = inBoss;
        downVisit = localVisit;
        GiveUpRequested = false;
        externalCutsceneControlHeld = false;
        deferPostCutsceneControlWatch = false;
        postCutsceneClearSince = -1f;

        Lock();
        SetReviveHealth(hero);
        if (Spectating) HideLocalSpectator();
        cocoons.Synchronize();

        // Send pre-relocation Presence (forced reliable) back-to-back with Down on the
        // ordered event channel so SSMP's background SendLoop packs them together cleanly.
        SendPresence(reliablePresence: true, positionOverride: preDeathPos, readyOverride: preDeathReady, visitOverride: localVisit);
        Send(new RescuePacket
        {
            Kind = RescueKind.Down,
            Serial = downSerial,
            Visit = localVisit,
            Scene = DeathScene,
            X = DeathPosition.x,
            Y = DeathPosition.y,
            Key = personalDeath.Destination,
            Name = personalDeath.Marker,
            Value = personalDeath.RespawnType,
            Flag = inBoss
        });

        log($"[rescue] client.down serial={downSerial} scene={DeathScene} pos=({DeathPosition.x:F2},{DeathPosition.y:F2}) origin=({preDeathPos.x:F2},{preDeathPos.y:F2}) source={placement.Source} landing={landing.HasValue} spectating={Spectating} inBoss={inBoss} sameRoomPeer={sameRoomPeer} terrainHazard={isTerrainHazard} inPlace={placement.InPlaceAnchor} rushingWater={rushingWater} frostTraversal={frostTraversal}");

        if (Spectating || (landing.HasValue && RescueAvailable))
        {
            NativeHudPromptHost.Shared.ClearEventNotice();
        }
        else
        {
            RequestPersonalReturn(RT("当前位置无法安全救援，正在按原版死亡规则返回…"));
        }
    }

    internal void ApplyConfirmedAnchor(float x, float y)
    {
        DeathPosition = new Vector3(x, y, DeathPosition.z);
        if (HeroController.instance != null)
        {
            HeroController.instance.transform.position = DeathPosition;
            Physics2D.SyncTransforms();
        }
        if (deathCamera != null)
        {
            var view = deathCamera.KeepWithinSceneBounds(DeathPosition);
            deathCamera.SnapTo(view.x, view.y);
            savedCameraPosition = deathCamera.transform.position;
        }
        cocoons.Synchronize();
        log($"[rescue] client.anchorConfirmed serial={downSerial} pos=({x:F2},{y:F2})");
    }

    internal bool TryGetCocoonPosition(ushort playerId, out Vector3 position)
    {
        position = default;
        if (!Connected || !RescueEnabled) return false;
        if (cocoons.Get(playerId) is { } view && view != null)
        {
            position = view.transform.position;
            return true;
        }
        if (playerId == LocalId && Down && !Spectating && RescueAvailable)
        {
            position = DeathPosition;
            return true;
        }
        if (Peers.TryGetValue(playerId, out var peer) && peer.Life == RescueLife.Down &&
            peer.Scene == LocalScene && Now - peer.Seen < RescueParty.FreshnessSeconds)
        {
            position = new Vector3(peer.X, peer.Y, 0f);
            return true;
        }
        return false;
    }

    internal bool TryProposeExternalCocoonMove(Vector2 targetPosition)
    {
        if (!Connected || !Playable || !Down || Spectating || Returning || Resetting || ChangingScene ||
            !RescueEnabled || !RescueAvailable || downSerial == 0 || LocalScene != DeathScene)
            return false;
        var hero = HeroController.UnsafeInstance;
        return hero != null && placement.TryProposeExternalAnchor(hero, targetPosition);
    }

    internal void SendAnchorProposal(uint revision, float x, float y)
    {
        Send(new RescuePacket
        {
            Kind = RescueKind.RescueAnchorRequest,
            Serial = downSerial,
            Aux = revision,
            Scene = DeathScene,
            X = x,
            Y = y
        });
    }

    internal bool RequestCocoonHit(ushort target, uint serial)
    {
        if (!Connected || !Playable || Down || Resetting || Returning || ChangingScene || !RescueEnabled ||
            !Peers.TryGetValue(target, out var peer) || peer.Life != RescueLife.Down ||
            peer.DownSerial != serial || peer.Scene != LocalScene ||
            Now - peer.Seen >= RescueParty.FreshnessSeconds)
            return false;

        // Use the heartbeat sequence to identify this strike on the reliable channel.
        SendPresence(reliablePresence: true);
        Send(new RescuePacket
        {
            Kind = RescueKind.CocoonHit,
            Target = target,
            Serial = serial,
            Aux = sequence,
            Visit = localVisit,
            Scene = LocalScene
        });
        log($"[rescue] client.cocoonHit target={target} serial={serial} scene={LocalScene}");
        return true;
    }

    internal void RequestGiveUp()
    {
        if (!Connected || !Down || Returning || Resetting || GiveUpRequested) return;
        if (!SpectateAfterExhaustion || Spectating)
        {
            RequestPersonalReturn("正在按原版死亡规则返回自己的复活点…");
            return;
        }
        GiveUpRequested = true;
        Send(new RescuePacket
        {
            Kind = RescueKind.SpectateRequest,
            Serial = downSerial,
            Scene = DeathScene
        });
        ShowNotice("正在放弃救援；无同场队友时返回自己的复活点…");
    }

    internal void RequestPersonalReturn(string notice)
    {
        if (!Connected || !Down || Returning || Resetting) return;
        GiveUpRequested = true;
        Send(new RescuePacket
        {
            Kind = RescueKind.GiveUpRequest,
            Serial = downSerial,
            Scene = personalDeath?.Destination ?? "",
            Key = personalDeath?.Marker ?? "",
            Value = personalDeath?.RespawnType ?? 0
        });
        ShowNotice(notice);
    }

    private IEnumerator ReturnToBench(RescuePacket m)
    {
        var death = personalDeath;
        if (death == null || (death.Destination.Length != 0 && m.Scene.Length != 0 && death.Destination != m.Scene))
        {
            api?.ClientManager.Disconnect();
            death?.Start();
            ShowNotice("个人死亡上下文不匹配，已断开联机并保留本机死亡流程");
            benchReturnRoutine = null;
            yield break;
        }

        ChangingScene = true;
        Unlock();
        death.Start();

        float deadline = Time.realtimeSinceStartup + 30f;
        bool warned = false;
        yield return null;
        while (Connected && Returning && !death.Arrived)
        {
            if (!warned && Time.realtimeSinceStartup >= deadline)
            {
                warned = true;
                log("[rescue] warning: personal return exceeded 30s");
            }
            yield return null;
        }

        if (Connected && Returning && !Resetting && HeroController.instance != null)
        {
            ChangingScene = false;
            // Let the native bench FSM finish waking Hornet while the room acknowledges arrival.
            if (PlayerData.instance?.atBench != true)
                Lock(preserveNativeControl: true);
            var pos = HeroController.instance.transform.position;
            Send(new RescuePacket
            {
                Kind = RescueKind.BenchReady,
                Serial = downSerial,
                Aux = sequence,
                Visit = localVisit,
                Scene = LocalScene,
                X = pos.x,
                Y = pos.y
            });
            log($"[rescue] client.benchReady serial={downSerial} scene={LocalScene}");
        }
        benchReturnRoutine = null;
    }

    private IEnumerator ReloadCheckpoint(string activeSession, uint wipeRound)
    {
        ChangingScene = true;
        Unlock();
        var death = personalDeath;
        if (death != null)
        {
            retryScene = death.Destination;
            death.Start();
        }
        else
        {
            while (Connected && session == activeSession && !Playable) yield return null;
            if (!Connected || session != activeSession) yield break;
            if (PlayerData.instance is { } pd)
            {
                RescueCheckpointRules.ResolveCheckpoint(
                    GameManager.instance != null && GameManager.instance.IsMemoryScene(),
                    pd.dreamReturnScene,
                    pd.tempRespawnScene,
                    pd.tempRespawnMarker,
                    pd.tempRespawnType,
                    pd.respawnScene,
                    pd.respawnMarkerName,
                    pd.respawnType,
                    out string dest,
                    out _,
                    out _);
                retryScene = dest;
            }
            else
            {
                retryScene = "";
            }
            GameManager.instance?.ReadyForRespawn(false);
        }

        float deadline = Time.realtimeSinceStartup + 30f;
        bool warned = false;
        yield return null;
        while (Connected && session == activeSession && Resetting && Round == wipeRound &&
               (death != null ? !death.Arrived : (LocalScene != retryScene || !Playable)))
        {
            if (!warned && Time.realtimeSinceStartup >= deadline)
            {
                warned = true;
                log("[rescue] warning: wipe reload exceeded 30s");
            }
            yield return null;
        }

        checkpointReloadRoutine = null;
        if (!Connected || session != activeSession || !Resetting || Round != wipeRound) yield break;
        ChangingScene = false;
        retryScene = LocalScene;
    }

    private void CancelBenchReturn()
    {
        if (benchReturnRoutine != null) coroutineHost.StopCoroutine(benchReturnRoutine);
        benchReturnRoutine = null;
        Returning = false;
        GiveUpRequested = false;
    }

    private void CancelCheckpointReload()
    {
        if (checkpointReloadRoutine != null) coroutineHost.StopCoroutine(checkpointReloadRoutine);
        checkpointReloadRoutine = null;
        ChangingScene = false;
    }

    private void Lock(bool preserveNativeControl = false)
    {
        var hero = HeroController.instance;
        if (hero == null || lockedHero == hero) return;

        lockedHero = hero;
        var rb = hero.GetComponent<Rigidbody2D>();
        savedSimulated = rb == null || rb.simulated;
        savedNoDamage = HeroTakeNoDamageField?.GetValue(hero) is bool b && b;
        savedHeroBoxInactive = HeroBox.Inactive;

        var anim = hero.GetComponent<HeroAnimationController>();
        restoreControl = !preserveNativeControl || !hero.controlReqlinquished;
        restoreInput = !preserveNativeControl || hero.acceptingInput;
        restoreAnimation = !preserveNativeControl || (anim != null && anim.controlEnabled);

        selfChangingControl = true;
        try
        {
            if (restoreControl) hero.RelinquishControl();
            else hero.IgnoreInput();
        }
        finally { selfChangingControl = false; }
        HeroTakeNoDamageField?.SetValue(hero, true);
        if (rb != null)
        {
            rb.linearVelocity = Vector2.zero;
            rb.simulated = false;
        }
        hero.AffectedByGravity(false);
        HeroBox.Inactive = true;
    }

    private void Unlock(bool restoreHeroControl = true, bool restoreCamera = true)
    {
        if (lockedHero != null)
        {
            HeroTakeNoDamageField?.SetValue(lockedHero, savedNoDamage);
            HeroBox.Inactive = savedHeroBoxInactive;
            if (lockedHero.GetComponent<Rigidbody2D>() is { } rb)
            {
                rb.simulated = savedSimulated;
                rb.linearVelocity = Vector2.zero;
            }
            lockedHero.AffectedByGravity(true);
            if (restoreHeroControl)
            {
                selfChangingControl = true;
                try
                {
                    if (restoreControl) lockedHero.RegainControl();
                    else if (restoreInput) lockedHero.AcceptInput();
                    if (restoreAnimation) lockedHero.StartAnimationControl();
                }
                finally { selfChangingControl = false; }
            }
            ReleaseLocalHazardInteractions(lockedHero);
        }
        lockedHero = null;

        if (deathCamera != null && LocalScene == DeathScene)
        {
            if (restoreCamera)
            {
                deathCamera.StopFreeze(true);
                deathCamera.SetMode(savedCameraMode);
                deathCamera.PositionToHero(false);
            }
        }
        deathCamera = null;
    }

    private void ReleaseLocalHazardInteractions(HeroController? hero)
    {
        if (hero != null && HeroOnHazardRespawnField?.GetValue(hero) is Action onHazardRespawn)
        {
            foreach (var entry in onHazardRespawn.GetInvocationList())
            {
                try { ((Action)entry)(); }
                catch (Exception ex) { log($"[rescue] hazard-release callback failed: {ex.GetType().Name}: {ex.Message}"); }
            }
        }
        try
        {
            foreach (var cog in UnityEngine.Object.FindObjectsByType<CogMultiHitter>(FindObjectsSortMode.None))
            {
                if (cog == null) continue;
                var damaging = CogMultiHitterDamagingHeroField?.GetValue(cog) as HeroController;
                var animator = CogMultiHitterAnimatorField?.GetValue(cog) as UnityEngine.Object;
                bool frozen = animator != null && CogAnimatorFreezePositionProp?.GetValue(animator) is true;
                if (damaging == hero && hero != null || frozen)
                    CogMultiHitterOnHazardRespawnMethod?.Invoke(cog, null);
            }
        }
        catch (Exception ex)
        {
            log($"[rescue] cog-release sweep failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void SetReviveHealth(HeroController hero)
    {
        if (PlayerData.instance is not { } pd) return;
        pd.health = 0;
        pd.healthBlue = 0;
        hero.AddHealth(1);
    }

    private void HideLocalSpectator()
    {
        if (HeroController.instance != null)
            spectatorHide.Hide(HeroController.instance.gameObject);
    }

    private void StopSpectating()
    {
        Spectating = false;
        spectatorHide.Restore();
    }

    private void RestoreSpectatorPeer(ushort id)
    {
        if (!spectatorPeers.TryGetValue(id, out var hide)) return;
        hide.Restore();
        spectatorPeers.Remove(id);
    }

    private void RestoreSpectatorPeers()
    {
        foreach (var hide in spectatorPeers.Values) hide.Restore();
        spectatorPeers.Clear();
    }

    private Vector3 SpectatorPosition()
    {
        var target = Peers.Values
            .OrderBy(p => p.Id == selectedPeer ? 0 : 1)
            .ThenBy(p => p.Id)
            .FirstOrDefault(p => p.Scene == DeathScene &&
                p.Life is RescueLife.Alive or RescueLife.Loading &&
                Now - p.Seen < RescueParty.FreshnessSeconds);
        if (target == null) return DeathPosition;

        var avatar = PlayerObject(target.Id);
        return avatar != null
            ? avatar.transform.position
            : new Vector3(target.X, target.Y, DeathPosition.z);
    }

    internal GameObject? PlayerObject(ushort id) => api?.ClientManager.GetPlayer(id)?.PlayerObject;

    internal GameObject? PlayerContainer(ushort id) => api?.ClientManager.GetPlayer(id)?.PlayerContainer;

    internal Vector3? FindSafeTeleportLanding(HeroController hero, Vector3 nearPosition) =>
        placement.FindSafeNearPosition(hero, nearPosition);

    internal bool IsRemoteAvatar(Transform target)
    {
        if (api == null) return false;
        foreach (var player in api.ClientManager.Players)
        {
            if (player.PlayerContainer != null && target.IsChildOf(player.PlayerContainer.transform))
                return true;
            if (player.PlayerObject != null && target.IsChildOf(player.PlayerObject.transform))
                return true;
        }
        return false;
    }

    private void ShowNotice(string text)
    {
        NativeHudPromptHost.Shared.ShowEventNotice(RT(text), 5.0f);
    }

    private void Send(RescuePacket packet, bool reliablePresence = false)
    {
        if (!Connected) return;
        packet.Session = session;
        packet.Round = Round;
        SendRaw(packet, reliablePresence);
    }

    private void SendRaw(RescuePacket packet, bool reliablePresence = false)
    {
        if (api?.NetClient.IsConnected != true || sender == null) return;
        try
        {
            if (packet.IsReliable || reliablePresence)
                sender.SendCollectionData(RescueChannel.Event, packet);
            else
                sender.SendSingleData(RescueChannel.Presence, packet);
        }
        catch (Exception ex)
        {
            log($"[rescue] warning: client send failed kind={packet.Kind}: {ex.Message}");
        }
    }

    // ---- Client chat command (/screscue) ----

    public void Execute(string[] arguments)
    {
        string sub = arguments.Length > 1 ? arguments[1].ToLowerInvariant() : "status";
        if (sub == "status")
        {
            string summary = $"[rescue] status connected={Connected} id={LocalId} round={Round} enabled={RescueEnabled} " +
                $"limit={RescueLimit} used={RescuesUsed} boss={BossVictoryRescue} spectate={SpectateAfterExhaustion} " +
                $"entry={EntryProtectionEnabled} entryActive={EntryProtected} down={Down} spectating={Spectating} " +
                $"returning={Returning} resetting={Resetting} cocoons={cocoons.ActiveCount}";
            log(summary);
            api?.UiManager.ChatBox.AddMessage(summary);
            return;
        }

        if (sub == "giveup")
        {
            RequestGiveUp();
            return;
        }

        if (sub == "next")
        {
            SelectNextSpectateTarget();
            return;
        }

        if (sub == "probe" && TestRuntime.IsRoomTest)
        {
            ExecuteTestProbe(arguments);
            return;
        }

        api?.UiManager.ChatBox.AddMessage("用法: /screscue [status|giveup]");
    }

    private void ExecuteTestProbe(string[] arguments)
    {
        if (arguments.Length < 3) return;
        string action = arguments[2].ToLowerInvariant();
        switch (action)
        {
            case "prompt":
            {
                string state = NativeHudPromptHost.Shared.DescribeState();
                log($"[rescue] probe.prompt {state}");
                break;
            }

            case "damage":
            {
                var hero = HeroController.instance;
                if (hero == null) return;
                int amount = arguments.Length >= 4 && int.TryParse(arguments[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var dmg) ? dmg : 1;
                int hazardInt = arguments.Length >= 5 && int.TryParse(arguments[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hz) ? hz : (int)HazardType.ENEMY;
                hero.TakeDamage(hero.gameObject, CollisionSide.left, amount, (HazardType)hazardInt, DamagePropertyFlags.None);
                log($"[rescue] probe.damage amount={amount} hazard={(HazardType)hazardInt} hp={PlayerData.instance?.health ?? -1} down={Down}");
                break;
            }

            case "slash":
            {
                coroutineHost.StartCoroutine(ProbeSlashRoutine());
                break;
            }

            case "boss-victory":
                ReportBossDefeated("probe");
                break;

            case "bench-rest":
                if (Connected && Playable && !Down && !Returning && !Resetting && !ChangingScene)
                {
                    Send(new RescuePacket
                    {
                        Kind = RescueKind.BenchRest,
                        Serial = ++restSerial,
                        Scene = LocalScene,
                        Visit = localVisit
                    });
                    log($"[rescue] probe.benchRestSent serial={restSerial} scene={LocalScene}");
                }
                break;

            case "cutscene-lock":
                if (HeroController.UnsafeInstance is { } cHero)
                {
                    bool lockOn = arguments.Length < 4 || arguments[3] is "1" or "true" or "on";
                    if (lockOn) cHero.RelinquishControl();
                    else cHero.RegainControl();
                    log($"[rescue] probe.cutsceneLock lockOn={lockOn} externalHeld={externalCutsceneControlHeld} relinquished={cHero.controlReqlinquished}");
                }
                break;

            case "steelsoul":
                if (PlayerData.instance != null)
                {
                    PlayerData.instance.permadeathMode = PermadeathModes.On;
                    log($"[rescue] probe.steelsoul mode={PlayerData.instance.permadeathMode}");
                }
                break;

            case "stale-replay":
            {
                uint staleRound = Round > 0 ? Round - 1 : 9999u;
                SendRaw(new RescuePacket
                {
                    Kind = RescueKind.Down,
                    Session = session,
                    Round = staleRound,
                    Serial = downSerial + 100,
                    Visit = localVisit,
                    Scene = LocalScene,
                    X = 1f,
                    Y = 1f,
                    Key = PlayerData.instance?.respawnScene ?? "",
                    Name = PlayerData.instance?.respawnMarkerName ?? "",
                    Value = PlayerData.instance?.respawnType ?? 0
                });
                log($"[rescue] probe.staleReplaySent staleRound={staleRound} activeRound={Round}");
                break;
            }

            case "config":
            {
                var server = getLocalServer();
                if (server == null) return;
                var cur = server.ActiveSettings;
                bool enabled = cur.RescueEnabled;
                int limit = cur.RescueLimit;
                bool boss = cur.BossVictoryRescue;
                bool spectate = cur.SpectateAfterExhaustion;
                bool entry = cur.EntryProtection;
                for (int i = 3; i < arguments.Length; i++)
                {
                    var parts = arguments[i].Split('=');
                    if (parts.Length != 2) continue;
                    string k = parts[0].ToLowerInvariant();
                    string v = parts[1];
                    if (k == "enabled") enabled = v is "1" or "true";
                    else if (k == "limit" && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) limit = parsed;
                    else if (k == "boss") boss = v is "1" or "true";
                    else if (k == "spectate") spectate = v is "1" or "true";
                    else if (k == "entry") entry = v is "1" or "true";
                }
                server.ApplyTestSettings(new RescueSettings(enabled, limit, boss, spectate, entry));
                break;
            }
        }
    }

    private IEnumerator ProbeSlashRoutine()
    {
        // Trigger after all Update() ticks (HeroController / tk2dSpriteAnimator) have finished so
        // the next FixedUpdate + Physics2D step always runs while the slash polygon collider is active,
        // even under low-FPS background multi-instance test runs.
        yield return new WaitForEndOfFrame();

        var hero = HeroController.instance;
        if (hero == null) yield break;

        var targetPeer = Peers.Values.FirstOrDefault(p => p.Life == RescueLife.Down && p.Scene == LocalScene);
        if (targetPeer == null || cocoons.Get(targetPeer.Id) is not { } cocoon)
        {
            log("[rescue] probe.slash no-cocoon");
            yield break;
        }

        var pos = cocoon.transform.position;
        if (hero.GetComponent<Rigidbody2D>() is { } rb) rb.linearVelocity = Vector2.zero;
        hero.transform.position = new Vector3(pos.x - 1.1f, pos.y, hero.transform.position.z);
        hero.FaceRight();
        Physics2D.SyncTransforms();
        HeroDoAttackMethod?.Invoke(hero, null);
        Physics2D.SyncTransforms();

        var slashComp = AccessTools.PropertyGetter(typeof(HeroController), "SlashComponent")?.Invoke(hero, null) as NailSlash;
        var slashDmg = slashComp != null ? slashComp.GetComponent<DamageEnemies>() : null;
        var slashPoly = slashComp != null ? slashComp.GetComponent<Collider2D>() : null;
        var cocoonCol = cocoon.GetComponent<Collider2D>();
        log($"[rescue] probe.slash target={targetPeer.Id} cocoon=({pos.x:F2},{pos.y:F2}) hero=({hero.transform.position.x:F2},{hero.transform.position.y:F2}) " +
            $"scaleX={hero.transform.localScale.x:F2} facingRight={hero.cState.facingRight} dt={Time.deltaTime:F3} " +
            $"polyEnabled={slashPoly?.enabled} slashBounds={slashPoly?.bounds} cocoonBounds={cocoonCol?.bounds} onlyEnemies={slashDmg?.OnlyDamageEnemies}");
    }

    // ---- Harmony Hooks ----

    private static bool BeforeCurrencyOnHeroDeath(CurrencyObjectBase __instance, Collider2D ___collider, Rigidbody2D ___body)
    {
        // One invalid registered drop otherwise aborts ProcessHeroDeath, including the return to bench.
        if (__instance != null && ___collider != null && ___body != null) return true;
        current?.log("[rescue] skipped currency death callback with missing physics components");
        return false;
    }

    private static readonly AccessTools.FieldRef<HeroWaterController, bool> FlowHazard =
        AccessTools.FieldRefAccess<HeroWaterController, bool>("isFlowHazard");

    private static IEnumerable<CodeInstruction> GuardRushingWater(IEnumerable<CodeInstruction> source)
    {
        var code = source.ToList();
        var rushingDamage = AccessTools.Method(typeof(HeroController), "TakeRushingWaterDamage");
        int damage = code.FindIndex(i => i.Calls(rushingDamage));
        var dead = AccessTools.Field(typeof(HeroControllerStates), nameof(HeroControllerStates.dead));
        int check = code.FindIndex(damage + 1, i => i.LoadsField(dead));
        if (damage < 0 || check < 0 || check - damage > 14)
            throw new InvalidOperationException("Unexpected SwimBegin rushing water death check");
        code.Insert(check + 1, new CodeInstruction(OpCodes.Call,
            AccessTools.Method(typeof(RescueClient), nameof(DeadOrRescued))));
        return code;
    }

    private static bool DeadOrRescued(bool dead) => dead || current is { Connected: true, Down: true };

    private static bool BeforeTakeDamage(HeroController __instance, HazardType hazardType, int damageAmount)
    {
        if (current is not { } rt || !rt.Connected) return true;
        if (rt.Down || rt.Resetting || rt.Returning) return false;
        if (rt.EntryProtected && RescueHazardRules.BlockedByEntryProtection((int)hazardType))
        {
            if (Time.unscaledTime - rt.lastEntryBlockLog > 0.2f)
            {
                rt.lastEntryBlockLog = Time.unscaledTime;
                rt.log($"[rescue] entryProtection.blocked hazard={hazardType} damage={damageAmount}");
            }
            return false;
        }
        rt.takingDamage = true;
        rt.damageHazard = (int)hazardType;
        return true;
    }

    private static void AfterTakeDamage()
    {
        if (current is not { } rt) return;
        rt.takingDamage = false;
        rt.damageHazard = 0;
    }

    private static bool BeforeDie(HeroController __instance, bool nonLethal, object __1, ref IEnumerator __result)
    {
        // Salt has its own native death and cocoon handling.
        if (current is not { } rt || rt.bypassDieHook || !PersonalDeathContext.IsNormalOrFrost(__1)) return true;
        int permadeath = (int)(PlayerData.instance?.permadeathMode ?? PermadeathModes.Off);
        bool intercept = RescueHazardRules.ShouldInterceptDie(
            rt.Connected,
            rt.RescueEnabled,
            rt.SpectateAfterExhaustion,
            rt.InBossEncounter(),
            permadeath,
            nonLethal,
            rt.Down || rt.Resetting || rt.Returning,
            hasSameRoomLivingTeammate: rt.HasSameSceneLivingTeammate());

        if (!intercept)
        {
            if (rt.Connected && !nonLethal && permadeath != 0)
                rt.log($"[rescue] steelSoul.passthrough permadeathMode={(PermadeathModes)permadeath}");
            return true;
        }

        rt.HandleInterceptedDeath(__instance, nonLethal, PersonalDeathContext.IsFrost(__1));
        __result = EmptyCoroutine();
        return false;
    }

    private static void AfterHealthManagerSendDeathEvent(HealthManager __instance)
    {
        if (current is not { } rt || __instance == null) return;
        rt.TryReportBossDeathFromObject(__instance.gameObject, __instance, "HealthManager.SendDeathEvent");
    }

    private static void AfterEnemyDeathEffectsReceiveDeathEvent(EnemyDeathEffects __instance)
    {
        if (current is not { } rt || __instance == null) return;
        var hm = __instance.GetComponent<HealthManager>() ?? __instance.GetComponentInParent<HealthManager>();
        var owner = hm != null ? hm.gameObject : __instance.gameObject;
        rt.TryReportBossDeathFromObject(owner, hm, "EnemyDeathEffects.ReceiveDeathEvent");
    }

    private static void AfterHeroRelinquishControl(HeroController __instance)
    {
        if (current is not { } rt || rt.selfChangingControl || !rt.Down) return;
        if (HeroController.UnsafeInstance != null && ReferenceEquals(__instance, HeroController.UnsafeInstance))
        {
            rt.externalCutsceneControlHeld = true;
            rt.log("[rescue] client.externalCutsceneControlDetected state=relinquished");
        }
    }

    private static void AfterHeroRegainControl(HeroController __instance)
    {
        if (current is not { } rt || rt.selfChangingControl) return;
        if (HeroController.UnsafeInstance != null && ReferenceEquals(__instance, HeroController.UnsafeInstance))
        {
            rt.externalCutsceneControlHeld = false;
            rt.deferPostCutsceneControlWatch = false;
            rt.postCutsceneClearSince = -1f;
        }
    }

    private static IEnumerator EmptyCoroutine()
    {
        yield break;
    }

    private static void BeforeCameraLateUpdate(CameraController __instance)
    {
        if (current is { Down: true } rt && __instance == rt.deathCamera)
            __instance.SetMode(CameraController.CameraMode.FROZEN);
    }

    private static void AfterCameraLateUpdate(CameraController __instance)
    {
        if (current is { Down: true } rt && __instance == rt.deathCamera)
        {
            if (rt.Spectating)
            {
                var pos = __instance.KeepWithinSceneBounds(rt.SpectatorPosition());
                pos.z = rt.savedCameraPosition.z;
                __instance.transform.position = pos;
            }
            else
            {
                __instance.transform.position = rt.savedCameraPosition;
            }
        }
    }
}
#endif
