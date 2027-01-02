#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

// Lightweight Boss BGM, AudioSnapshot, AudioStop, CameraShake, and ScreenFlash
// event synchronization (Protocol 64). Stateful cues (MusicCue / AudioSnapshot)
// are retained per scene on RoomServer for late-join replay; transient FX cues
// forward live only. All Unity asset lookups are cached per scene with negative-hit
// cooldowns to avoid per-event Resources.FindObjectsOfTypeAll spikes.
internal static class BossCueSync
{
    internal const byte CueMusic = 1;
    internal const byte CueSnapshot = 2;
    internal const byte CueCameraShake = 3;
    internal const byte CueScreenFlash = 4;
    internal const byte CueScreenFlashBomb = 5;
    internal const byte CueAudioStop = 6;
    internal const byte CueCameraShakeCancel = 7;
    internal const byte CueAtmos = 10;
    internal const byte CueCogStage = 12;
    internal const byte CueOneShotAudio = 16;
    private const byte CueRoarStart = 8, CueRoarEnd = 9, CueCogDeathEffect = 11, CueBossTitle = 13;
    private const byte CueSilkWeb = 14, CueSilkRubble = 15;
    private const byte CueBellEaterDrop = 18, CueBlueAngelEvent = 19, CueStunEffect = 21;
    private const string StunEffect = "Stun Effect";
    private const string BellEaterRoofDrop = NativeStageSync.BellEaterRoot + "Coil Charge Roof[0]/Drop Bells[0]";
    private const string BellEaterGroundDrop = NativeStageSync.BellEaterRoot + "Coil Charge Ground[0]/Drop Bells[0]";
    private const string CogTitle = "COGWORK_DANCERS";
    private static readonly HashSet<(ushort Scope, ulong Attempt, string Key)> shownTitles = new();
    private const string RoarWave = "Roar Wave Emitter", SmallRoarWave = "Roar Wave Emitter Small";
    private static readonly Dictionary<string, WorldAuxPacket> publishedRoars = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (GameObject Emitter, WorldAuxPacket Start, float Until)> remoteRoars = new(StringComparer.Ordinal);

    private static (WorldAuxPacket? Start, HeroController? Hero, int Version) introRoar;

    private const string ExtraRoarWave = "Roar Wave Emitter Extra", ExtraRoarEnd = "ROAR WAVE END";
    private static readonly Dictionary<GameObject, WorldAuxPacket> publishedExtraRoars = new();
    private static readonly Dictionary<string, (GameObject Emitter, WorldAuxPacket Start, float Until)> remoteExtraRoars = new(StringComparer.Ordinal);
    private static readonly Dictionary<GameObject, (string Scene, string State, float Until)> extraRoarProbes = new();
    private static (GameObject? Emitter, float Until) cogRoarProbe;
    private static float nextRoarProbe;
    private const string CannonChargeLoop = "rock_roller_about_to_explode_loop";
    private static readonly Dictionary<AudioSource, (HealthManager Owner, WorldAuxPacket Start)> cannonChargeLoops = new();
    private static readonly List<(AudioSource Source, string Reason)> endedCannonCharges = new();
    private static Action<WorldAuxPacket>? sendPacket;
    private static Action<string>? log;
    private static bool installed, replaying;
    private static GameObject? shakeCancelSource;
    private static GameObject? audioActionOwner;
    private static uint sequence;
    private static float lastShakeSent, lastFlashSent;
    private static string lastMusicCue = "", lastSnapshot = "";
    private static int localAudioSceneHandle = int.MinValue;
    private static string lastAtmosCue = "", lastMusicCuePacket = "", lastSnapshotPacket = "", lastAtmosCuePacket = "";
    private static float nextMusicSample, nextMusicOutputSample;
    private static string lastMusicOutput = "";

    private sealed class AudioState
    {
        internal readonly byte Outcome;
        internal readonly string Scene, Name, Mixer;
        internal readonly float Delay, Transition;
        internal AudioState(byte outcome, string scene, string name, float delay, float transition, string mixer) =>
            (Outcome, Scene, Name, Delay, Transition, Mixer) = (outcome, scene, name, delay, transition, mixer);
    }
    private static readonly Dictionary<byte, AudioState> pendingAudioStates = new();
    private static readonly System.Reflection.FieldInfo? NativeMusicCueRoutine =
        AccessTools.Field(typeof(AudioManager), "applyMusicCueRoutine");
    private static readonly System.Reflection.FieldInfo? NativeMusicSnapshotRoutine =
        AccessTools.Field(typeof(AudioManager), "applyMusicSnapshotRoutine");
    private static readonly System.Reflection.MethodInfo? NativeStopAndClearMusic =
        AccessTools.Method(typeof(AudioManager), "StopAndClearMusic");

    private static readonly Dictionary<string, MusicCue?> musicCues = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, AtmosCue?> atmosCues = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, AudioMixerSnapshot?> snapshots = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, CameraShakeProfile?> shakeProfiles = new(StringComparer.Ordinal);
    private static bool musicScanned, atmosScanned, snapshotScanned, shakeScanned;
    private static float nextMusicScan, nextAtmosScan, nextSnapshotScan, nextShakeScan;
    private static readonly Dictionary<(ushort Scope, ulong Epoch, ulong Source, uint Life, string Profile), CameraShakeProfile>
        remoteRumbles = new();
    private const string AllShakeProfiles = "*";

    internal static void Install(Harmony harmony, Action<WorldAuxPacket> send, Action<string> logger)
    {
        sendPacket = send; log = logger;
        if (installed) return;
        installed = true;
        GameManager.SceneTransitionBegan += BeforeNativeSceneTransition;
        SceneManager.activeSceneChanged += OnActiveSceneChanged;

        CogDancerStage.Install(harmony);
        SongGolemRocks.Install(harmony);
        BossMusicProtection.Install(harmony, logger);
        if (AccessTools.Method(typeof(MusicCue), nameof(MusicCue.ResolveAlternatives), Type.EmptyTypes) is { } resolveMusic)
            harmony.Patch(resolveMusic, prefix: new HarmonyMethod(typeof(BossCueSync), nameof(BeforeResolveMusicAlternatives)));
        if (AccessTools.Method(typeof(AudioManager), nameof(AudioManager.ApplyMusicCue),
                new[] { typeof(MusicCue), typeof(float), typeof(float), typeof(bool) }) is { } applyMusicCue)
            harmony.Patch(applyMusicCue, prefix: new HarmonyMethod(typeof(BossCueSync), nameof(BeforeApplyMusicCue)),
                postfix: new HarmonyMethod(typeof(BossCueSync), nameof(AfterApplyMusicCue)));
        TrackAudioActionOwner(harmony, typeof(ApplyMusicCue));
        TrackAudioActionOwner(harmony, typeof(TransitionToAudioSnapshot));
        if (AccessTools.Method(typeof(AudioManager), nameof(AudioManager.ApplyAtmosCue),
                new[] { typeof(AtmosCue), typeof(float), typeof(bool) }) is { } applyAtmosCue)
            harmony.Patch(applyAtmosCue, postfix: new HarmonyMethod(typeof(BossCueSync), nameof(AfterApplyAtmosCue)));
        if (AccessTools.Method(typeof(AudioManager), nameof(AudioManager.ApplyMusicSnapshot),
                new[] { typeof(AudioMixerSnapshot), typeof(float), typeof(float), typeof(bool) }) is { } applyMusicSnapshot)
            harmony.Patch(applyMusicSnapshot, postfix: new HarmonyMethod(typeof(BossCueSync), nameof(AfterApplyMusicSnapshot)));
        PatchOnEnter(harmony, typeof(TransitionToAudioSnapshot), nameof(AfterTransitionSnapshot));
        PatchOnEnter(harmony, typeof(ScreenFlash), nameof(AfterScreenFlash));
        PatchOnEnter(harmony, typeof(ScreenFlashTrobbio), nameof(AfterScreenFlashTrobbio));
        harmony.Patch(AccessTools.Method(typeof(StartRoarEmitter), "StartRoar"),
            prefix: new HarmonyMethod(typeof(BossCueSync), nameof(BeforeRoarStart)));
        harmony.Patch(AccessTools.Method(typeof(StartRoarEmitter), nameof(StartRoarEmitter.OnExit)),
            prefix: new HarmonyMethod(typeof(BossCueSync), nameof(BeforeRoarExit)));
        harmony.Patch(AccessTools.Method(typeof(StopRoarEmitter), "StopEmitter"),
            prefix: new HarmonyMethod(typeof(BossCueSync), nameof(BeforeRoarStop)));
        PatchOnEnter(harmony, typeof(CreateObject), nameof(AfterExtraRoarStart));
        PatchOnEnter(harmony, typeof(DisplayBossTitle), nameof(AfterDisplayBossTitle));
        harmony.Patch(AccessTools.Method(typeof(Fsm), "Event", new[] { typeof(FsmEventTarget), typeof(FsmEvent) }),
            prefix: new HarmonyMethod(typeof(BossCueSync), nameof(BeforeExtraRoarEnd)));

        harmony.Patch(AccessTools.Method(typeof(CameraManagerReference), nameof(CameraManagerReference.CancelShake)),
            prefix: new HarmonyMethod(typeof(BossCueSync), nameof(BeforeCancelCameraShake)));
        TrackShakeCancelSource(harmony, AccessTools.DeclaredMethod(typeof(CancelCameraShake), "OnEnter", Type.EmptyTypes));

        foreach (var type in new[]
        {
            typeof(DoCameraShake), typeof(DoCameraShakeV2), typeof(DoCameraShakeV3),
            typeof(DoCameraShakeV4), typeof(DoCameraShakeRepeating), typeof(DoCameraShakeRepeatingV2)
        })
        {
            if (AccessTools.Method(type, "DoShake", Type.EmptyTypes) is { } doShake)
                harmony.Patch(doShake, prefix: new HarmonyMethod(typeof(BossCueSync), nameof(BeforeDoCameraShake)));
            if (AccessTools.DeclaredMethod(type, "OnExit", Type.EmptyTypes) is { } onExit)
                TrackShakeCancelSource(harmony, onExit);
        }
    }

    private static void TrackShakeCancelSource(Harmony harmony, System.Reflection.MethodInfo method)
    {
        harmony.Patch(method,
            prefix: new HarmonyMethod(typeof(BossCueSync), nameof(PushShakeCancelSource)),
            finalizer: new HarmonyMethod(typeof(BossCueSync), nameof(PopShakeCancelSource)));
    }

    private static void PushShakeCancelSource(FsmStateAction __instance, out GameObject? __state)
    {
        __state = shakeCancelSource;
        shakeCancelSource = __instance.Owner;
    }

    private static void PopShakeCancelSource(GameObject? __state) => shakeCancelSource = __state;

    private static void TrackAudioActionOwner(Harmony harmony, Type actionType)
    {
        if (AccessTools.Method(actionType, "OnEnter", Type.EmptyTypes) is not { } method) return;
        harmony.Patch(method,
            prefix: new HarmonyMethod(typeof(BossCueSync), nameof(PushAudioActionOwner)),
            finalizer: new HarmonyMethod(typeof(BossCueSync), nameof(PopAudioActionOwner)));
    }

    private static void PushAudioActionOwner(FsmStateAction __instance, out GameObject? __state)
    {
        __state = audioActionOwner;
        audioActionOwner = __instance.Owner;
    }

    private static Exception? PopAudioActionOwner(GameObject? __state, Exception? __exception)
    {
        audioActionOwner = __state;
        return __exception;
    }

    private static void PatchOnEnter(Harmony harmony, Type type, string postfixName)
    {
        if (AccessTools.Method(type, "OnEnter", Type.EmptyTypes) is { } method)
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(BossCueSync), postfixName));
    }

    private static void BeforeNativeSceneTransition(SceneLoad _) => ResetForSceneChange("transition-began");

    private static void OnActiveSceneChanged(Scene prior, Scene next)
    {
        if (!prior.IsValid() || !next.IsValid() || prior.handle == next.handle) return;
        ResetForSceneChange($"active-scene-changed:{prior.name}->{next.name}");
    }

    private static void ResetForSceneChange(string reason)
    {
        StopNativeAudioRoutines(reason);
        ClearNativeMusic(reason);
        localAudioSceneHandle = int.MinValue;
        pendingAudioStates.Clear();
        lastMusicCue = lastSnapshot = lastAtmosCue = "";
        lastMusicCuePacket = lastSnapshotPacket = lastAtmosCuePacket = "";
        nextMusicSample = nextMusicOutputSample = 0;
        lastMusicOutput = "";
        audioActionOwner = null;
        BossMusicProtection.Reset();
        if (TestRuntime.IsRoomTest)
            log?.Invoke($"[audio-state] scene-reset reason={reason} prior={SceneManager.GetActiveScene().name}");
    }

    private static void ClearNativeMusic(string reason)
    {
        var audio = GameManager.instance?.AudioManager;
        if (audio == null || NativeStopAndClearMusic == null) return;
        try
        {
            NativeStopAndClearMusic.Invoke(audio, null);
            if (TestRuntime.IsRoomTest)
                log?.Invoke($"[audio-state] scene-reset-cleared-music reason={reason}");
        }
        catch (Exception error)
        {
            log?.Invoke($"[audio-state] scene-reset-clear-failed reason={reason} error={error.GetBaseException().Message}");
        }
    }
    private static void StopNativeAudioRoutines(string reason)
    {
        var audio = GameManager.instance?.AudioManager;
        if (audio == null) return;
        int stopped = 0;
        foreach (var field in new[] { NativeMusicCueRoutine, NativeMusicSnapshotRoutine })
        {
            if (field?.GetValue(audio) is not Coroutine routine || routine == null) continue;
            try
            {
                audio.StopCoroutine(routine);
                field.SetValue(audio, null);
                stopped++;
            }
            catch (Exception error)
            {
                log?.Invoke($"[audio-state] scene-reset-stop-failed reason={reason} field={field.Name} error={error.GetBaseException().Message}");
            }
        }
        if (stopped > 0 && TestRuntime.IsRoomTest)
            log?.Invoke($"[audio-state] scene-reset-stopped reason={reason} routines={stopped}");
    }

    internal static void Reset()
    {
        CancelRemoteRumbles();
        StopRemoteRoars();
        publishedRoars.Clear();
        publishedExtraRoars.Clear();
        cannonChargeLoops.Clear();
        extraRoarProbes.Clear();
        cogRoarProbe = default;
        nextRoarProbe = 0;
        shownTitles.Clear();
        BossMusicProtection.Reset();
        SilkMotherWeb.Reset();
        SilkMotherPresentation.Reset();
        lastMusicCue = "";
        lastSnapshot = "";
        // A reconnect resets room packets, but the native personal finale keeps
        // running in the same scene. Its ownership ends when that scene unloads.
        lastAtmosCue = "";
        audioActionOwner = null;
        lastMusicCuePacket = lastSnapshotPacket = lastAtmosCuePacket = "";
        lastShakeSent = lastFlashSent = 0;
        nextMusicSample = 0;
        nextMusicOutputSample = 0;
        lastMusicOutput = "";
        musicCues.Clear(); atmosCues.Clear(); snapshots.Clear(); shakeProfiles.Clear();
        musicScanned = atmosScanned = snapshotScanned = shakeScanned = false;
        nextMusicScan = nextAtmosScan = nextSnapshotScan = nextShakeScan = 0;
    }

    internal static void ClearPendingAudioStates() => pendingAudioStates.Clear();

    private static void Publish(GameObject? source, byte subtype, string assetName, float x = 0, float y = 0,
        float z = 0, float angle = 0, bool flag = false)
    {
        if (replaying || sendPacket == null || string.IsNullOrEmpty(assetName) || assetName.Length > 256) return;
        if (LocalAttackOwnership.IsHeroCorpse(source)) return;
        if (subtype is CueCameraShake or CueCameraShakeCancel or CueScreenFlash or CueScreenFlashBomb &&
            BossOutcomeSync.IsLocalAftermathEffect(source)) return;
        if (WorldCombat.TrySceneCueContext(source, out var packet))
            Publish(packet, subtype, assetName, x, y, z, angle, flag);
    }

    private static void Publish(WorldAuxPacket packet, byte subtype, string assetName, float x = 0, float y = 0,
        float z = 0, float angle = 0, bool flag = false, string actionState = "")
    {
        if (sendPacket == null) return;
        packet.Kind = WorldAuxKind.SceneCue;
        packet.Outcome = subtype;
        packet.Prefab = assetName;
        packet.Item = actionState;
        packet.X = x; packet.Y = y; packet.Z = z; packet.Angle = angle;
        packet.PersistentDrop = flag;
        packet.Sequence = checked(++sequence);
        packet.Id = Guid.NewGuid().ToString("N");
        sendPacket(packet);
        if (TestRuntime.IsRoomTest && subtype is CueMusic or CueSnapshot or CueAtmos)
            log?.Invoke($"[audio-state] send subtype={subtype} cue={assetName} scene={packet.Scene} scope={packet.Scope} mixer={packet.Item}");
        if (TestRuntime.IsRoomTest && subtype is CueRoarStart or CueRoarEnd)
            log?.Invoke($"[boss-cue] roar send state={actionState} event={RoarEvent(packet)} sequence={packet.Sequence}");
    }

    internal static void SendSongGolemRock(string path, string action, Rigidbody2D body)
    {
        if (replaying || sendPacket == null || !WorldCombat.TryNativeStageContext(SongGolemRocks.Scene, 0, out var packet)) return;
        var position = body.position;
        var velocity = body.linearVelocity;
        packet.ScaleX = velocity.x;
        packet.ScaleY = velocity.y;
        Publish(packet, SongGolemRocks.Cue, path, position.x, position.y, body.angularVelocity, body.rotation, actionState: action);
        if (TestRuntime.IsRoomTest)
            log?.Invoke($"[song-golem-rock] send action={action} path={path} x={position.x:F2} y={position.y:F2}");
    }

    internal static void ObserveBellEaterDrop(Fsm machine)
    {
        if (replaying || sendPacket == null || machine.Owner is not PlayMakerFSM owner ||
            owner.name != "Drop Bells" || owner.FsmName != "Drop" ||
            owner.gameObject.scene.name != NativeStageSync.BellEaterScene) return;
        string path = CombatSceneObjects.PathOf(owner.transform);
        if (path is not (BellEaterRoofDrop or BellEaterGroundDrop) ||
            !WorldCombat.TryNativeStageContext(NativeStageSync.BellEaterScene, 0, out var packet)) return;
        var position = owner.transform.position;
        Publish(packet, CueBellEaterDrop, path, position.x, position.y, position.z);
        if (TestRuntime.IsRoomTest) log?.Invoke($"[boss-cue] Bell Eater drop send path={path} sequence={packet.Sequence}");
    }

    private static void ReplayBellEaterDrop(WorldAuxPacket packet)
    {
        if (packet.Scene != NativeStageSync.BellEaterScene || packet.Scope != 0 ||
            packet.Prefab is not (BellEaterRoofDrop or BellEaterGroundDrop) ||
            BossStageSync.ResolveTarget(packet.Prefab) is not { } target) return;
        var controller = Array.Find(target.GetComponents<PlayMakerFSM>(), fsm => fsm.FsmName == "Drop");
        if (controller == null || !controller.isActiveAndEnabled || controller.ActiveStateName != "Idle") return;

        // The live cue starts the authored sequence of staggered warnings and drops.
        target.position = new Vector3(packet.X, packet.Y, packet.Z);
        controller.SendEvent("DROP");
        if (TestRuntime.IsRoomTest) log?.Invoke($"[boss-cue] Bell Eater drop replay path={packet.Prefab} sequence={packet.Sequence}");
    }

    internal static void SendSilkWeb(string pattern, Transform? layout)
    {
        if (replaying || sendPacket == null || !WorldCombat.TryNativeStageContext(SilkMotherIntro.Scene, 0, out var packet)) return;
        var point = layout != null ? layout.position : Vector3.zero;
        if (layout != null)
        {
            packet.ScaleX = layout.localScale.x;
            packet.ScaleY = layout.localScale.y;
        }
        Publish(packet, CueSilkWeb, pattern, point.x, point.y, point.z);
        if (TestRuntime.IsRoomTest) log?.Invoke($"[boss-cue] silk web sent pattern={pattern}");
    }

    internal static void SendOneShotAudio(WorldAuxPacket packet, AudioClip clip, Vector3 position,
        float volume, float pitch, float spatialBlend, bool loop, AudioSource? source)
    {
        if (replaying || sendPacket == null || clip == null || volume <= 0) return;
        string key = NativeCombatActions.AssetKey(clip);
        if (key.Length > 256) return;
        packet.Kind = WorldAuxKind.SceneCue;
        packet.Outcome = CueOneShotAudio;
        packet.Prefab = key;
        packet.Item = NativeCombatActions.SourceTemplateKey(source);
        if (loop && packet.Source == 0) packet.SourcePath = NativeCombatActions.SceneLoopEmitter(source);
        if (loop && packet.Scope == EncounterCatalog.KelpPirateCrewId && clip.name == CannonChargeLoop &&
            source != null && CannonChargeOwner(source) is { } cannon)
        {
            cannonChargeLoops[source] = (cannon, packet);
            if (TestRuntime.IsRoomTest)
                log?.Invoke($"[world-audio] cannon charge-start actor={CombatSceneObjects.PathOf(cannon.transform)} emitter={packet.SourcePath}");
        }
        packet.X = position.x; packet.Y = position.y; packet.Z = position.z;
        packet.ScaleX = Mathf.Clamp01(volume); packet.ScaleY = Mathf.Clamp(pitch, .01f, 3f);
        packet.Angle = Mathf.Clamp01(spatialBlend) + (loop ? 2f : 0f);
        packet.Sequence = checked(++sequence);
        packet.Id = Guid.NewGuid().ToString("N");
        sendPacket(packet);
        if (TestRuntime.IsRoomTest)
            log?.Invoke($"[world-audio] send scene-cue clip={clip.name} key={key} scope={packet.Scope} sequence={packet.Sequence} emitter={packet.SourcePath}");
    }

    internal static void SendSilkRubble(string field, bool longAttack)
    {
        if (!replaying && sendPacket != null && WorldCombat.TryNativeStageContext(SilkMotherIntro.Scene, 0, out var packet))
            Publish(packet, CueSilkRubble, field, flag: longAttack);
    }

    internal static bool TryPublishStunEffect(GameObject source, GameObject prefab, GameObject effect)
    {
        if (prefab == null || prefab.name != StunEffect || prefab.scene.IsValid()) return false;
        if (!replaying && sendPacket != null && WorldCombat.TrySceneCueContext(source, out var packet) && packet.Source != 0)
        {
            var point = effect.transform.position;
            Publish(packet, CueStunEffect, StunEffect, point.x, point.y, point.z, effect.transform.eulerAngles.z);
            if (TestRuntime.IsRoomTest) log?.Invoke($"[boss-cue] stun flash send actor={source.name} sequence={packet.Sequence}");
            return true;
        }
        return replaying;
    }

    private static void ReplayStunEffect(WorldAuxPacket packet)
    {
        if (packet.Prefab != StunEffect || !WorldCombat.IsRemoteSceneCueContext(packet) ||
            WorldCombat.ResolveCueActor(packet) is not { } source || source == null) return;
        // Resolve the effect from this Boss's authored spawn action. The effect's
        // own FSM handles the animation, impact sound and recycle on this client.
        GameObject? prefab = null;
        foreach (var machine in source.GetComponentsInChildren<PlayMakerFSM>(true))
        foreach (var state in machine.FsmStates)
        foreach (var action in state.Actions)
        {
            if (action is not SpawnObjectFromGlobalPool { Enabled: true } spawn ||
                spawn.gameObject?.Value is not { } candidate || candidate == null || candidate.scene.IsValid() ||
                candidate.name != StunEffect) continue;
            if (prefab != null && prefab != candidate) return;
            prefab = candidate;
        }
        if (prefab == null) return;
        var effect = ObjectPool.Spawn(prefab, null, new Vector3(packet.X, packet.Y, packet.Z),
            Quaternion.Euler(0, 0, packet.Angle), true);
        if (TestRuntime.IsRoomTest && effect != null)
        {
            var renderer = effect.GetComponent<SpriteRenderer>();
            log?.Invoke($"[boss-cue] stun flash replay actor={source.name} sequence={packet.Sequence} active={effect.activeInHierarchy} renderer={renderer != null && renderer.enabled && !renderer.forceRenderingOff}");
        }
    }

    private static string? CogDeathState(string prefab) => prefab switch
    {
        "Boss Death FinalHit" => "Death Stagger",
        "Boss Death Antic" => "Death Steam",
        "Boss Death Explosion" => "Death Blow",
        _ => null
    };

    internal static bool IsCogDancer(GameObject? source) => source != null &&
        source.scene.name == "Cog_Dancers_boss" && source.name is "Dancer A" or "Dancer B" &&
        source.transform.parent is { } parent && parent.name == "Dancer Control";

    internal static bool TryPublishCogDeathEffect(GameObject source, GameObject effect)
    {
        if (!IsCogDancer(source)) return false;
        string prefab = effect.name.EndsWith("(Clone)", StringComparison.Ordinal) ? effect.name.Substring(0, effect.name.Length - 7) : effect.name;
        if (CogDeathState(prefab) == null) return false;
        // These effects already animate and finish or recycle through their native components.
        // Keep the generic visual replica from also mirroring the same pool checkout.
        if (!replaying && sendPacket != null && WorldCombat.TrySceneCueContext(source, out var packet) &&
            packet.Scope == 500 && packet.Source != 0)
        {
            var point = effect.transform.position;
            Publish(packet, CueCogDeathEffect, prefab, point.x, point.y, point.z, effect.transform.eulerAngles.z);
            if (TestRuntime.IsRoomTest) log?.Invoke($"[boss-cue] cog death send actor={source.name} effect={prefab}");
        }
        return true;
    }

    internal static void PublishCogStage(string subject, string signal, Vector3 position, bool flag = false)
    {
        if (!replaying && sendPacket != null && WorldCombat.TryCogStageContext(out var packet))
            Publish(packet, CueCogStage, subject, position.x, position.y, position.z, flag: flag, actionState: signal);
    }

    internal static void SendCogGear(WorldAuxPacket packet, string gear, bool moving)
    {
        if (!replaying)
            Publish(packet, CueCogStage, gear, actionState: moving ? NativeStageSync.StartGears : NativeStageSync.StopGears);
    }

    private static void ReplayCogDeathEffect(WorldAuxPacket packet)
    {
        if (packet.Scope != 500 || CogDeathState(packet.Prefab) is not { } state ||
            WorldCombat.ResolveCueActor(packet) is not { } source || !IsCogDancer(source)) return;
        var control = source.GetComponents<PlayMakerFSM>().FirstOrDefault(fsm => fsm.FsmName == "Control");
        var actions = control?.Fsm.GetState(state)?.Actions;
        if (actions == null) return;
        bool pooled = state != "Death Stagger";
        var prefab = actions.Where(action => action.Enabled).Select(action => action switch
        {
            CreateObject create when !pooled => create.gameObject.Value,
            SpawnObjectFromGlobalPool spawn when pooled => spawn.gameObject.Value,
            _ => null
        }).FirstOrDefault(candidate => candidate != null && !candidate.scene.IsValid() && candidate.name == packet.Prefab);
        if (prefab == null) return;
        var point = new Vector3(packet.X, packet.Y, packet.Z);
        var rotation = Quaternion.Euler(0, 0, packet.Angle);
        if (pooled) ObjectPool.Spawn(prefab, null, point, rotation, true);
        else UnityEngine.Object.Instantiate(prefab, point, rotation);
        if (TestRuntime.IsRoomTest) log?.Invoke($"[boss-cue] cog death replay actor={source.name} effect={packet.Prefab}");
    }

    private static bool BeforeResolveMusicAlternatives(MusicCue __instance, ref MusicCue __result)
    {
        if (!replaying) return true;
        __result = __instance;
        return false;
    }

    private static void BeforeApplyMusicCue(ref MusicCue __0)
    {
        if (replaying || __0 == null) return;
        if (__0.ResolveAlternatives() is { } resolved) __0 = resolved;
    }

    private static void AfterApplyMusicCue(MusicCue __0, float __1, float __2) =>
        CaptureAudioState(CueMusic, __0 != null ? __0.name : "", __1, __2, source: audioActionOwner);

    private static void AfterApplyAtmosCue(AudioManager __instance, float __1)
    {
        var cue = __instance != null ? __instance.CurrentAtmosCue : null;
        CaptureAudioState(CueAtmos, cue != null ? cue.name : "", 0f, __1);
    }

    private static void AfterApplyMusicSnapshot(AudioMixerSnapshot __0, float __1, float __2) =>
        CaptureAudioState(CueSnapshot, __0 != null ? __0.name : "", 0f, __2,
            __0 != null ? __0.audioMixer?.name : null, audioActionOwner);

    private static void AfterTransitionSnapshot(TransitionToAudioSnapshot __instance)
    {
        if (replaying || __instance.snapshot?.Value is not AudioMixerSnapshot snap || snap == null) return;
        CaptureAudioState(CueSnapshot, snap.name, 0f, __instance.transitionTime?.Value ?? 0f,
            snap.audioMixer?.name, __instance.Owner);
    }

    private static void CaptureAudioState(byte outcome, string name, float delay, float transition,
        string? mixer = null, GameObject? source = null)
    {
        if (replaying || sendPacket == null || outcome is not (CueMusic or CueSnapshot or CueAtmos) ||
            string.IsNullOrEmpty(name) || name.Length > 256) return;
        string scene = SceneManager.GetActiveScene().name;
        if (string.IsNullOrEmpty(scene)) return;
        if (source != null && source.scene.name == scene)
        {
            using var pathSnapshot = TransformPath.ReadSnapshot();
            string sourcePath = CombatSceneObjects.PathOf(source.transform);
            if (BossAudioScopeRules.IsLocalAudioSource(scene, sourcePath))
            {
                localAudioSceneHandle = SceneManager.GetActiveScene().handle;
                pendingAudioStates.Remove(CueMusic);
                pendingAudioStates.Remove(CueSnapshot);
                if (TestRuntime.IsRoomTest)
                    log?.Invoke($"[audio-state] suppressed local scene={scene} source={sourcePath} cue={name}");
                return;
            }
        }
        // MusicCue applies its channels after a delay. Once a personal finale
        // owns audio, neither that deferred callback nor sampling may publish it.
        if (LocalFinaleOwnsAudio && outcome is CueMusic or CueSnapshot) return;
        if (outcome == CueMusic)
        {
            lastMusicCue = name;
        }
        else if (outcome == CueSnapshot)
        {
            lastSnapshot = name;
        }
        else lastAtmosCue = name;
        // Snapshot names are local to a mixer. Preserve the owner wherever the game applies a snapshot.
        string mixerKey = mixer is { Length: > 0 and <= 128 } ? mixer : "";
        pendingAudioStates[outcome] = new AudioState(outcome, scene, name, delay, transition, mixerKey);
        FlushPendingAudioStates();
    }

    private static bool LocalFinaleOwnsAudio => localAudioSceneHandle == SceneManager.GetActiveScene().handle;

    private static void SampleCurrentAudioCues()
    {
        if (Time.unscaledTime < nextMusicSample) return;
        nextMusicSample = Time.unscaledTime + .5f;
        if (GameManager.instance?.AudioManager is not { } audio) return;
        TraceMusicOutput(audio);
        if (!LocalFinaleOwnsAudio && audio.CurrentMusicCue is { } music && music != null && music.name != lastMusicCue)
            CaptureAudioState(CueMusic, music.name, 0f, .25f);
        if (audio.CurrentAtmosCue is { } atmos && atmos != null && atmos.name != lastAtmosCue)
            CaptureAudioState(CueAtmos, atmos.name, 0f, .25f);
    }

    private static void TraceMusicOutput(AudioManager audio)
    {
        if (!TestRuntime.IsRoomTest || Time.unscaledTime < nextMusicOutputSample) return;
        nextMusicOutputSample = Time.unscaledTime + .5f;
        var sources = AccessTools.Field(typeof(AudioManager), "musicSources")?.GetValue(audio) as AudioSource[];
        string channels = sources == null ? "unavailable" : string.Join(",", sources.Select(source => source == null
            ? "null" : $"{source.clip?.name ?? "-"}:{(source.isPlaying ? "playing" : "stopped")}"));
        string cue = audio.CurrentMusicCue != null ? audio.CurrentMusicCue.name : "none";
        string state = $"{cue}|{channels}|{AudioListener.volume:F2}|{AudioListener.pause}";
        if (state == lastMusicOutput) return;
        lastMusicOutput = state;
        log?.Invoke($"[audio-state] output cue={cue} originalEvent={audio.CurrentMusicCue?.OriginalMusicEventName ?? ""} channels={channels} listenerVolume={AudioListener.volume:F2} paused={AudioListener.pause}");
    }

    private static void FlushPendingAudioStates()
    {
        foreach (var pair in pendingAudioStates.ToArray())
        {
            var state = pair.Value;
            if (state.Scene != SceneManager.GetActiveScene().name)
            {
                pendingAudioStates.Remove(pair.Key);
                continue;
            }
            if (!WorldCombat.TryGlobalSceneCueContext(out var packet) || packet.Scene != state.Scene) continue;
            Publish(packet, state.Outcome, state.Name, state.Delay, state.Transition, actionState: state.Mixer);
            pendingAudioStates.Remove(pair.Key);
        }
    }

    private static void BeforeDoCameraShake(FsmStateAction __instance)
    {
        if (replaying) return;
        var profileField = AccessTools.Field(__instance.GetType(), "Profile");
        if (profileField?.GetValue(__instance) is not FsmObject obj || obj.Value is not CameraShakeProfile profile || profile == null) return;
        var freezeField = AccessTools.Field(__instance.GetType(), "DoFreeze");
        bool doFreeze = freezeField?.GetValue(__instance) is FsmBool fb && fb.Value;
        if (profile.CanFinish && Time.unscaledTime - lastShakeSent < .08f) return;
        if (profile.CanFinish) lastShakeSent = Time.unscaledTime;
        Publish(__instance.Owner, CueCameraShake, profile.name, 0f, 0f, 0f, 0f, doFreeze);
    }

    // Covers explicit CancelCameraShake and every native action that cancels on exit.
    private static void BeforeCancelCameraShake(ICameraShake? __0)
    {
        if (replaying) return;
        if (__0 is CameraShakeProfile profile)
        {
            // A destroyed Unity object can still be held by the native teardown callback.
            if (profile != null) Publish(shakeCancelSource, CueCameraShakeCancel, profile.name);
        }
        else if (__0 == null)
        {
            Publish(shakeCancelSource, CueCameraShakeCancel, AllShakeProfiles);
        }
    }

    internal static void CancelRemoteRumbles(ushort? scope = null, ulong? source = null, uint? life = null,
        string profile = AllShakeProfiles, ulong? epoch = null)
    {
        if (remoteRumbles.Count == 0) return;
        var camera = GlobalSettings.Camera.MainCameraShakeManager;
        foreach (var pair in new List<KeyValuePair<(ushort Scope, ulong Epoch, ulong Source, uint Life, string Profile), CameraShakeProfile>>(remoteRumbles))
        {
            var key = pair.Key;
            if (scope.HasValue && key.Scope != scope.Value || source.HasValue && key.Source != source.Value ||
                life.HasValue && key.Life != life.Value || epoch.HasValue && key.Epoch != epoch.Value ||
                profile != AllShakeProfiles && key.Profile != profile) continue;
            remoteRumbles.Remove(key);
            if (pair.Value == null) continue;
            camera?.CancelShake(pair.Value);
            UnityEngine.Object.Destroy(pair.Value);
        }
    }

    private static void AfterScreenFlash(ScreenFlash __instance)
    {
        if (replaying || Time.unscaledTime - lastFlashSent < .08f) return;
        var c = __instance.flashColour != null ? __instance.flashColour.Value : Color.white;
        lastFlashSent = Time.unscaledTime;
        Publish(__instance.Owner, CueScreenFlash, "flash", c.r, c.g, c.b, c.a);
    }

    private static void AfterScreenFlashTrobbio(FsmStateAction __instance)
    {
        if (replaying || Time.unscaledTime - lastFlashSent < .08f) return;
        lastFlashSent = Time.unscaledTime;
        Publish(__instance?.Owner, CueScreenFlashBomb, "flash_bomb");
    }

    private static HealthManager? CannonChargeOwner(AudioSource source) =>
        source.name == "Audio Loop Sizzle" && source.transform.parent is { name: "Bay Pirate Cannon Kelp Variant" } parent &&
        parent.gameObject.scene.name == EncounterCatalog.KelpPirateCrewScene ? parent.GetComponent<HealthManager>() : null;

    private static bool FinishCannonCharge(AudioSource source, string reason)
    {
        if (!cannonChargeLoops.Remove(source, out var charge)) return false;
        if (WorldCombat.RefreshAuxiliary(charge.Start, true))
        {
            Publish(charge.Start.Copy(), CueAudioStop, CannonChargeLoop);
            if (TestRuntime.IsRoomTest)
                log?.Invoke($"[world-audio] cannon charge-stop emitter={charge.Start.SourcePath} reason={reason}");
        }
        return true;
    }

    internal static void SendAudioStop(AudioSource source, string clipName, bool loop)
    {
        if (replaying || sendPacket == null || clipName.Length is 0 or > 256) return;
        if (loop && clipName == CannonChargeLoop && FinishCannonCharge(source, "native-stop")) return;
        if (!WorldCombat.TrySceneCueContext(source.gameObject, out var packet)) return;
        if (loop && packet.Source == 0) packet.SourcePath = NativeCombatActions.SceneLoopEmitter(source);
        Publish(packet, CueAudioStop, clipName);
    }

    internal static bool UsesExtraRoarCue(GameObject source, GameObject effect) =>
        (effect.name == ExtraRoarWave || effect.name == ExtraRoarWave + "(Clone)") &&
        TryRoarContext(source, out var context) && context.Source != 0;

    private static bool IsRoarEmitter(string name) => name is RoarWave or SmallRoarWave;

    private static void AfterExtraRoarStart(CreateObject __instance, bool __runOriginal)
    {
        if (!__runOriginal || !IsExtraRoarPrefab(__instance.gameObject?.Value) ||
            __instance.storeObject?.Value is not { } emitter || emitter == null ||
            !TryRoarContext(__instance.Owner, out var packet) || packet.Source == 0) return;
        var point = emitter.transform.position;
        Publish(packet, CueRoarStart, ExtraRoarWave, point.x, point.y, point.z, emitter.transform.eulerAngles.z,
            actionState: __instance.State.Name);
        publishedExtraRoars[emitter] = packet;
        BeginRoarProbe(packet, emitter);
    }

    private static bool IsExtraRoarPrefab(GameObject? candidate) =>
        candidate != null && !candidate.scene.IsValid() && candidate.name == ExtraRoarWave;

    private static void BeforeExtraRoarEnd(Fsm __instance, FsmEventTarget __0, FsmEvent __1)
    {
        if (!replaying && __1?.Name is "DROP" or "SINK" or "LIFT" or "ATTACK")
            ObserveBlueAngelEvent(__instance, __0, __1.Name);
        if (__1?.Name != ExtraRoarEnd || __0?.gameObject is not { } target ||
            __instance.GetOwnerDefaultTarget(target) is not { } emitter || emitter == null ||
            !publishedExtraRoars.TryGetValue(emitter, out var start) ||
            !TryRoarContext(__instance.Owner?.gameObject, out var context) || !SameRoarScope(start, context)) return;
        publishedExtraRoars.Remove(emitter);
        var end = start.Copy();
        // Link to the exact clone even if two emitters from the same FSM state overlap.
        end.Persistence = start.Id;
        Publish(end, CueRoarEnd, ExtraRoarWave, actionState: start.Item);
    }

    private static bool IsBlueAngelPlatformEvent(string path, string signal) =>
        signal is "DROP" or "SINK" or "LIFT" && path is
            (CombatCatalog.BlueAngelPlatforms + "/Drop Plat A[0]" or CombatCatalog.BlueAngelPlatforms + "/Drop Plat B[0]" or
             CombatCatalog.BlueAngelPlatforms + "/Drop Plat C[0]" or CombatCatalog.BlueAngelPlatforms + "/Drop Plat D[0]" or
             CombatCatalog.BlueAngelPlatforms + "/Drop Plat E[0]");

    private static bool IsBlueAngelGrabEvent(string path, string signal) => signal == "ATTACK" && path is
        (CombatCatalog.BlueAngelRoot + "/Angel_Lense_Grab[0]" or CombatCatalog.BlueAngelRoot + "/Angel_Lense_Grab B[0]" or
         CombatCatalog.BlueAngelRoot + "/Angel_Lense_Grab C[0]");

    private static void ObserveBlueAngelEvent(Fsm machine, FsmEventTarget eventTarget, string signal)
    {
        if (sendPacket == null || machine.Owner is not PlayMakerFSM owner || owner.FsmName != "Control" ||
            owner.gameObject.scene.name != CombatCatalog.BlueAngelScene || eventTarget?.gameObject is not { } authoredTarget ||
            machine.GetOwnerDefaultTarget(authoredTarget) is not { } target || target == null ||
            !WorldCombat.TryNativeStageContext(CombatCatalog.BlueAngelScene, 0, out var packet)) return;
        string sourcePath = CombatSceneObjects.PathOf(owner.transform);
        string targetPath = CombatSceneObjects.PathOf(target.transform);
        if (sourcePath == CombatCatalog.BlueAngelPlatforms && IsBlueAngelPlatformEvent(targetPath, signal) ||
            sourcePath == CombatCatalog.BlueAngelPath && IsBlueAngelGrabEvent(targetPath, signal))
            Publish(packet, CueBlueAngelEvent, targetPath, actionState: signal);
    }

    private static void ReplayBlueAngelEvent(WorldAuxPacket packet)
    {
        if (packet.Scene != CombatCatalog.BlueAngelScene || packet.Scope != 0 ||
            PlayerData.instance?.GetBool(CombatCatalog.BlueAngelDefeated) == true || !WorldCombat.IsRemoteSceneCueContext(packet) ||
            !(IsBlueAngelPlatformEvent(packet.Prefab, packet.Item) || IsBlueAngelGrabEvent(packet.Prefab, packet.Item)) ||
            BossStageSync.ResolveTarget(packet.Prefab) is not { } target) return;
        var controller = Array.Find(target.GetComponents<PlayMakerFSM>(), fsm => fsm.FsmName == "Control");
        if (controller == null || !controller.isActiveAndEnabled) return;
        controller.SendEvent(packet.Item);
        if (TestRuntime.IsRoomTest)
            log?.Invoke($"[blue-angel] native event target={target.name} signal={packet.Item} state={controller.ActiveStateName}");
    }

    private static bool TryRoarContext(GameObject? owner, out WorldAuxPacket packet)
    {
        packet = null!;
        if (replaying || sendPacket == null || owner == null || WorldCombat.IsLocalBossNode(owner.transform) ||
            WorldCombat.IsPerPlayerAftermathNode(owner.transform) || BossOutcomeSync.IsLocalAftermathEffect(owner)) return false;
        return WorldCombat.TrySceneCueContext(owner, out packet) &&
            (BossOutcomeSync.IsBossScene(packet.Scene) || IsKelpCombatRoar(packet));
    }

    private static bool IsKelpCombatRoar(WorldAuxPacket packet) =>
        packet.Scene == EncounterCatalog.KelpPirateCrewScene && packet.Scope == EncounterCatalog.KelpPirateCrewId;

    private static void AfterDisplayBossTitle(DisplayBossTitle __instance, bool __runOriginal)
    {
        if (replaying || sendPacket == null || !__runOriginal || __instance.bossTitle?.Value is not { Length: > 0 and <= 256 } key ||
            __instance.Owner is not { } owner || owner == null || WorldCombat.IsPerPlayerAftermathNode(owner.transform) ||
            BossOutcomeSync.IsLocalAftermathEffect(owner) || !WorldCombat.TrySceneCueContext(owner, out var packet, authoredTitle: true)) return;
        bool right = __instance.displayRight.Value;
        // Keep the authored state on the Cog cue for peers using the stage-specific receiver.
        string state = key == CogTitle && IsCogDancer(owner) ? "Do Roar" : "";
        Publish(packet, CueBossTitle, key, flag: right, actionState: state);
        if (TestRuntime.IsRoomTest)
            log?.Invoke($"[boss-cue] title send key={key} right={right} scene={packet.Scene} scope={packet.Scope}");
    }

    private static void ReplayBossTitle(WorldAuxPacket packet)
    {
        if (!WorldCombat.IsRemoteSceneCueContext(packet) || AreaTitle.Instance is not { } display || display == null) return;
        bool cogTitle = packet.Scope == NativeStageSync.CogScope && packet.Prefab == CogTitle;
        if (cogTitle && !WorldCombat.IsCogStageViewer(packet)) return;
        var title = (packet.Scope, packet.Attempt, packet.Prefab);
        if (shownTitles.Contains(title)) return;
        var fsm = ActionHelpers.GetGameObjectFsm(display.gameObject, "Area Title Control");
        if (fsm == null || fsm.FsmVariables.FindFsmBool("Visited") is not { } visited ||
            fsm.FsmVariables.FindFsmBool("Display Right") is not { } right ||
            fsm.FsmVariables.FindFsmBool("NPC Title") is not { } npc ||
            fsm.FsmVariables.FindFsmString("Area Event") is not { } area) return;

        // Use the same local title controller as DisplayBossTitle. Its Area Event
        // resolves in the viewer's language without advancing the replica FSM.
        display.gameObject.SetActive(false);
        visited.Value = true;
        right.Value = packet.PersistentDrop;
        area.Value = packet.Prefab;
        npc.Value = false;
        display.gameObject.SetActive(true);
        shownTitles.Add(title);
        if (TestRuntime.IsRoomTest)
        {
            string prefix = cogTitle ? "cog title" : "title";
            log?.Invoke($"[boss-cue] {prefix} replay key={area.Value} active={display.gameObject.activeInHierarchy} right={right.Value}");
        }
    }

    private static void BeforeRoarStart(StartRoarEmitter __instance, GameObject ___roarEmitter, GameObject ___spawnPointGo)
    {
        if (__instance.noVisualEffect.Value || ___roarEmitter == null || ___spawnPointGo == null) return;
        string emitter = ___roarEmitter.name;
        if (!IsRoarEmitter(emitter) || !TryRoarContext(__instance.Owner, out var packet)) return;
        string state = __instance.State.Name;
        bool bellPhaseTwo = packet.Scene == "Bone_05" &&
            BellBeastPresentation.IsBoss(__instance.Owner) && state == "Rage Roar";
        string cue = bellPhaseTwo ? BossOutcomeRules.BellBeastPath : emitter;
        var point = ___spawnPointGo.transform.position;
        Publish(packet, CueRoarStart, cue, point.x, point.y, flag: __instance.roarBurst.Value, actionState: state);
        publishedRoars[emitter] = packet;
        BeginRoarProbe(packet, ___roarEmitter);
    }

    private static void BeforeRoarExit(StartRoarEmitter __instance, GameObject ___roarEmitter)
    {
        if (__instance.stopOnExit && ___roarEmitter != null)
            PublishRoarEnd(__instance, ___roarEmitter.name);
    }

    private static void BeforeRoarStop(StopRoarEmitter __instance, string __0) => PublishRoarEnd(__instance, __0);

    private static void PublishRoarEnd(FsmStateAction action, string emitter)
    {
        if (!publishedRoars.TryGetValue(emitter, out var start) || !TryRoarContext(action.Owner, out var context) ||
            !SameRoarScope(start, context)) return;
        // Native StopRoarEmitter can be on a separate controller from the start.
        // Keep the identity of the wave it actually stops in this authority scope.
        publishedRoars.Remove(emitter);
        Publish(start.Copy(), CueRoarEnd, start.Prefab, actionState: action.State.Name);
    }

    private static bool SameRoarScope(WorldAuxPacket a, WorldAuxPacket b) =>
        a.Scene == b.Scene && a.Visit == b.Visit && a.Scope == b.Scope && a.Attempt == b.Attempt &&
        a.Epoch == b.Epoch && a.Session == b.Session;

    private static string? RoarEmitter(WorldAuxPacket packet)
    {
        if (!BossOutcomeSync.IsBossScene(packet.Scene) && !IsKelpCombatRoar(packet)) return null;
        if (packet.Scene == "Bone_05" && packet.Prefab == BossOutcomeRules.BellBeastPath) return RoarWave;
        return IsRoarEmitter(packet.Prefab) ? packet.Prefab : null;
    }

    private static void ReplayExtraRoar(WorldAuxPacket packet)
    {
        if (!BossOutcomeSync.IsBossScene(packet.Scene) || !WorldCombat.IsRemoteSceneCueContext(packet) ||
            packet.Scope == NativeStageSync.CogScope && !WorldCombat.IsCogStageViewer(packet)) return;
        if (packet.Outcome == CueRoarEnd)
        {
            string startId = packet.Persistence;
            // Older Cog Dancers packets did not carry a link to the start.
            if (startId.Length == 0 && packet.Scene == "Cog_Dancers" && packet.Item == "Sub Roar")
            {
                var matches = remoteExtraRoars.Values.Where(roar => MatchesExtraRoar(roar.Start, packet)).Take(2).ToArray();
                if (matches.Length == 1) startId = matches[0].Start.Id;
            }
            if (remoteExtraRoars.TryGetValue(startId, out var roar) && MatchesExtraRoar(roar.Start, packet) &&
                StopExtraRoar(startId)) TraceRoar(packet, roar.Emitter);
            return;
        }

        if (remoteExtraRoars.ContainsKey(packet.Id) || WorldCombat.ResolveCueActor(packet) is not { } source || source == null) return;
        var prefab = source.GetComponents<PlayMakerFSM>()
            .SelectMany(fsm => fsm.Fsm.GetState(packet.Item)?.Actions ?? Array.Empty<FsmStateAction>())
            .OfType<CreateObject>().Where(action => action.Enabled).Select(action => action.gameObject?.Value)
            .FirstOrDefault(IsExtraRoarPrefab);
        if (prefab == null) return;
        // The authored FSM starts the wave and handles the final burst after its targeted end event.
        var emitter = UnityEngine.Object.Instantiate(prefab, new Vector3(packet.X, packet.Y, packet.Z),
            Quaternion.Euler(0, 0, packet.Angle));
        remoteExtraRoars.Add(packet.Id, (emitter, packet, Time.time + 8f));
        TraceRoar(packet, emitter);
        BeginRoarProbe(packet, emitter);
    }

    private static bool MatchesExtraRoar(WorldAuxPacket start, WorldAuxPacket end) =>
        SameRoarScope(start, end) && start.Source == end.Source && start.SourceLife == end.SourceLife &&
        start.Item == end.Item && start.Sequence < end.Sequence;

    private static bool StopExtraRoar(string startId)
    {
        if (!remoteExtraRoars.Remove(startId, out var roar) || roar.Emitter == null) return false;
        FSMUtility.SendEventToGameObject(roar.Emitter, ExtraRoarEnd, false);
        return true;
    }

    private static string RoarEvent(WorldAuxPacket packet) => packet.Outcome == CueRoarEnd ? "END" : packet.PersistentDrop ? "BURST" : "START";

    private static void ReplayRoar(WorldAuxPacket packet, string name)
    {
        if (packet.Outcome == CueRoarEnd)
        {
            if (remoteRoars.TryGetValue(name, out var roar) && roar.Start.Prefab == packet.Prefab &&
                roar.Start.Scope == packet.Scope && roar.Start.Epoch == packet.Epoch && roar.Start.Source == packet.Source &&
                roar.Start.SourceLife == packet.SourceLife && roar.Start.Sequence < packet.Sequence && StopRoarWave(name))
                TraceRoar(packet, roar.Emitter);
            return;
        }
        if (packet.Scene == CarmelitaPresentation.Scene && packet.Item == "Battle Roar" &&
            WorldCombat.IsRemoteSceneCueContext(packet))
            CarmelitaPresentation.ReplayOpeningRoar(log);
        var emitter = GameCameras.instance?.transform.Find(name);
        if (emitter == null) return;
        if (packet.Scene is CombatCatalog.BlueAngelScene or "Slab_10b") BeginIntroRoar(packet);
        emitter.position = new Vector3(packet.X, packet.Y, 0f);
        remoteRoars[name] = (emitter.gameObject, packet, Time.time + (packet.Prefab == BossOutcomeRules.BellBeastPath ? 2.5f : 8f));
        FSMUtility.SendEventToGameObject(emitter.gameObject, RoarEvent(packet), false);
        TraceRoar(packet, emitter.gameObject);
        BeginRoarProbe(packet, emitter.gameObject);

        if (packet.Prefab != BossOutcomeRules.BellBeastPath) return;
        if (WorldCombat.ResolveCheckpointObject(BossOutcomeRules.BellBeastPath) is { } boss &&
            BellBeastPresentation.RoarAudio(boss) is { } action && action.oneShotClip?.Value is AudioClip clip &&
            action.Fsm.GetOwnerDefaultTarget(action.gameObject) is { } source && source.GetComponent<AudioSource>() is { } audio)
            audio.PlayOneShot(clip, action.volume == null || action.volume.IsNone ? 1f : action.volume.Value);
        if (TestRuntime.IsRoomTest) log?.Invoke($"[boss-cue] Bell Beast phase-two roar replay position={emitter.position}");
    }

    internal static void EnterBlueAngelLocalIntro(PlayMakerFSM intro)
    {
        if (remoteRoars.TryGetValue(RoarWave, out var roar) && roar.Start.Scene == CombatCatalog.BlueAngelScene &&
            Time.time < roar.Until) BeginIntroRoar(roar.Start, intro);
    }

    private static void BeginIntroRoar(WorldAuxPacket packet, PlayMakerFSM? entering = null)
    {
        if (packet.Item != "Roar" || introRoar.Start?.Id == packet.Id || !WorldCombat.IsRemoteSceneCueContext(packet) ||
            WorldCombat.ResolveCueActor(packet) is not { } actor || actor == null ||
            HeroController.UnsafeInstance is not { } hero || hero.cState.dead) return;
        if (packet.Scene == "Slab_10b")
        {
            // The local shrine leaves the hero in the collect pose. Only the
            // simulator runs the boss's StartRoarEmitter that takes it over.
            if (CombatSceneObjects.PathOf(actor.transform) != "Boss Scene[0]/First Weaver[0]" || !hero.controlReqlinquished ||
                CombatSceneObjects.Find("Shrine First Weaver[0]")?.GetComponent<PlayMakerFSM>() is not { FsmName: "Inspection" } shrine) return;
            var pose = hero.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name;
            if (TestRuntime.IsRoomTest) log?.Invoke($"[first-weaver] shrine={shrine.ActiveStateName} pose={pose}");
            // The opening roar confirms the bind and landing. A remote pose
            // may skip the Y threshold; keep the shrine's own cleanup actions.
            if (shrine.ActiveStateName == "Bind" && pose == "Weaver Pray") shrine.SendEvent("FINISHED");
            else if (pose != "Collect Normal 1 Q") return;
            if (shrine.ActiveStateName == "Break Out") shrine.SendEvent("FINISHED");
            if (shrine.ActiveStateName == "Shoot Down") shrine.SendEvent("LAND");
            if (shrine.ActiveStateName is not ("Intro Land" or "Set Respawn")) return;
        }
        else if (CombatSceneObjects.PathOf(actor.transform) != CombatCatalog.BlueAngelPath ||
            PlayerData.instance?.GetBool(CombatCatalog.BlueAngelDefeated) == true ||
            Array.Find(actor.transform.parent.GetComponents<PlayMakerFSM>(), fsm => fsm.FsmName == "Intro Sequence")
                is not { } intro || (intro != entering && intro.ActiveStateName != "Boss Entry")) return;
        FSMUtility.SendEventToGameObject(hero.gameObject, "ROAR ENTER", false);
        introRoar = (packet, hero, HeroController.ControlVersion);
        if (TestRuntime.IsRoomTest) log?.Invoke(packet.Scene == "Slab_10b" ? "[first-weaver] hero event=ROAR ENTER" : "[blue-angel] hero event=ROAR ENTER");
    }

    private static void EndIntroRoar(WorldAuxPacket start)
    {
        if (introRoar.Start?.Id != start.Id) return;
        var (_, hero, version) = introRoar;
        introRoar = default;
        if (SceneManager.GetActiveScene().name != start.Scene || hero == null ||
            HeroController.UnsafeInstance != hero || hero.cState.dead) return;
        // The shrine hands off control to the hero's Roar Lock after ROAR ENTER.
        // Only that handoff can finish this roar across a control version change.
        if (HeroController.ControlVersion != version)
        {
            if (start.Scene != "Slab_10b" || !hero.controlReqlinquished ||
                hero.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name != "Roar Lock" ||
                CombatSceneObjects.Find("Shrine First Weaver[0]")?.GetComponent<PlayMakerFSM>()
                    is not { FsmName: "Inspection", ActiveStateName: "Set Respawn" }) return;
            if (TestRuntime.IsRoomTest) log?.Invoke($"[first-weaver] Roar Lock control={version}->{HeroController.ControlVersion}");
        }
        FSMUtility.SendEventToGameObject(hero.gameObject, "ROAR EXIT", false);
        if (TestRuntime.IsRoomTest) log?.Invoke(start.Scene == "Slab_10b" ? "[first-weaver] hero event=ROAR EXIT" : "[blue-angel] hero event=ROAR EXIT");
    }

    private static void TraceRoar(WorldAuxPacket packet, GameObject emitter)
    {
        if (!TestRuntime.IsRoomTest) return;
        log?.Invoke($"[boss-cue] roar replay state={packet.Item} event={RoarEvent(packet)} sequence={packet.Sequence} emitterState={emitter.GetComponent<PlayMakerFSM>()?.ActiveStateName}");
    }

    private static void BeginRoarProbe(WorldAuxPacket packet, GameObject emitter)
    {
        if (!TestRuntime.IsRoomTest) return;
        if (packet.Prefab == ExtraRoarWave)
            extraRoarProbes[emitter] = (packet.Scene, packet.Item, Time.unscaledTime + 9f);
        else if (packet.Scene == "Cog_Dancers" && packet.Item == "Do Roar")
            cogRoarProbe = (emitter, Time.unscaledTime + 2.5f);
    }

    internal static void SampleRoars()
    {
        float now = Time.unscaledTime;
        if (now < nextRoarProbe) return;
        nextRoarProbe = now + .04f;
        var main = cogRoarProbe.Emitter;
        if (main != null && (now >= cogRoarProbe.Until || !SampleRoar(main, "Cog_Dancers", "Do Roar"))) cogRoarProbe = default;
        foreach (var (emitter, probe) in extraRoarProbes.ToArray())
            if (emitter == null || now >= probe.Until || !SampleRoar(emitter, probe.Scene, probe.State)) extraRoarProbes.Remove(emitter!);
    }

    private static bool SampleRoar(GameObject emitter, string scene, string roar)
    {
        var first = emitter.transform.Find("wave 1");
        var second = emitter.transform.Find("wave 2");
        var last = emitter.transform.Find("wave final");
        if (first == null || second == null || last == null) return false;
        string prefix = scene == "Cog_Dancers" ? "cog" : "extra";
        log?.Invoke(FormattableString.Invariant($"[boss-cue] {prefix} roar-motion frame={Time.frameCount} roar={roar} state={emitter.GetComponent<PlayMakerFSM>()?.ActiveStateName} wave1={first.GetComponent<SpriteRenderer>()?.enabled}:{first.localScale.x:F3} wave2={second.GetComponent<SpriteRenderer>()?.enabled}:{second.localScale.x:F3} final={last.GetComponent<SpriteRenderer>()?.enabled}:{last.localScale.x:F3} active={emitter.activeInHierarchy}"));
        return emitter.activeInHierarchy;
    }

    internal static void Tick()
    {
        BossMusicProtection.Tick();
        SampleCurrentAudioCues();
        FlushPendingAudioStates();
        // A killed cannon can lose its native emitter without executing the firing state's Stop action.
        foreach (var (source, charge) in cannonChargeLoops)
        {
            if (charge.Owner == null || charge.Owner.isDead)
                endedCannonCharges.Add((source, "owner-died"));
            else if (source == null || !source.isActiveAndEnabled || !source.isPlaying || source.clip?.name != CannonChargeLoop)
                endedCannonCharges.Add((source!, "emitter-stopped"));
            else if (!WorldCombat.RefreshAuxiliary(charge.Start, true))
                endedCannonCharges.Add((source, "authority-lost"));
        }
        foreach (var (source, reason) in endedCannonCharges) FinishCannonCharge(source, reason);
        endedCannonCharges.Clear();
        ExpireRoarWave(RoarWave);
        ExpireRoarWave(SmallRoarWave);
        foreach (var (emitter, start) in publishedExtraRoars.ToArray())
            if (emitter == null || !emitter.activeInHierarchy || !WorldCombat.RefreshAuxiliary(start, true)) publishedExtraRoars.Remove(emitter!);
        foreach (var (id, roar) in remoteExtraRoars.ToArray())
            if (roar.Emitter == null || Time.time >= roar.Until || !WorldCombat.IsRemoteSceneCueContext(roar.Start)) StopExtraRoar(id);
    }

    private static void ExpireRoarWave(string name)
    {
        if (remoteRoars.TryGetValue(name, out var roar) && Time.time >= roar.Until) StopRoarWave(name);
    }

    private static bool StopRoarWave(string name)
    {
        if (!remoteRoars.Remove(name, out var roar)) return false;
        EndIntroRoar(roar.Start);
        if (roar.Emitter == null) return false;
        FSMUtility.SendEventToGameObject(roar.Emitter, "END", false);
        return true;
    }

    internal static void StopRemoteRoars(ushort? scope = null, ulong? source = null, uint? life = null)
    {
        StopMatchingRoarWave(RoarWave, scope, source, life);
        StopMatchingRoarWave(SmallRoarWave, scope, source, life);
        foreach (var (id, roar) in remoteExtraRoars.ToArray())
            if ((!scope.HasValue || roar.Start.Scope == scope) && (!source.HasValue || roar.Start.Source == source) &&
                (!life.HasValue || roar.Start.SourceLife == life)) StopExtraRoar(id);
    }

    private static void StopMatchingRoarWave(string name, ushort? scope, ulong? source, uint? life)
    {
        if (remoteRoars.TryGetValue(name, out var roar) && (!scope.HasValue || roar.Start.Scope == scope) &&
            (!source.HasValue || roar.Start.Source == source) && (!life.HasValue || roar.Start.SourceLife == life))
            StopRoarWave(name);
    }

    internal static bool Replay(WorldAuxPacket packet)
    {
        if (packet.Kind != WorldAuxKind.SceneCue || string.IsNullOrEmpty(packet.Prefab)) return true;
        if (LocalFinaleOwnsAudio && packet.Scene == SceneManager.GetActiveScene().name &&
            packet.Outcome is CueMusic or CueSnapshot)
        {
            if (TestRuntime.IsRoomTest)
                log?.Invoke($"[audio-state] skipped during local finale scene={packet.Scene} cue={packet.Prefab}");
            return true;
        }
        bool applied = true;
        replaying = true;
        try
        {
            switch (packet.Outcome)
            {
                case CueMusic:
                    if (lastMusicCuePacket == packet.Id) break;
                    if (AudioManager.BlockAudioChange)
                    {
                        applied = false;
                        break;
                    }
                    if (FindMusicCue(packet.Prefab) is { } cue && GameManager.instance?.AudioManager is { } audio)
                    {
                        audio.ApplyMusicCue(cue, Mathf.Clamp(packet.X, 0f, 5f), Mathf.Clamp(packet.Y, 0f, 5f), false);
                        lastMusicCue = packet.Prefab;
                        lastMusicCuePacket = packet.Id;
                        BossMusicProtection.Observe(packet);
                        TraceAudioReplay(packet);
                    }
                    else applied = false;
                    break;
                case CueSnapshot:
                    if (lastSnapshotPacket == packet.Id) break;
                    if (FindSnapshot(packet.Prefab, packet.Item) is { } snap)
                    {
                        lastSnapshot = packet.Prefab;
                        lastSnapshotPacket = packet.Id;
                        BossMusicProtection.Observe(packet, snap);
                        snap.TransitionTo(Mathf.Clamp(packet.Y, 0f, 5f));
                        TraceAudioReplay(packet, snap.audioMixer?.name);
                    }
                    else applied = false;
                    break;
                case CueAtmos:
                    if (lastAtmosCuePacket == packet.Id) break;
                    if (FindAtmosCue(packet.Prefab) is { } atmos && GameManager.instance?.AudioManager is { } atmosphereAudio)
                    {
                        lastAtmosCue = packet.Prefab;
                        lastAtmosCuePacket = packet.Id;
                        atmosphereAudio.ApplyAtmosCue(atmos, Mathf.Clamp(packet.Y, 0f, 5f), false);
                        TraceAudioReplay(packet);
                    }
                    else applied = false;
                    break;
                case CueCameraShake:
                    if (FindShakeProfile(packet.Prefab) is { } profile &&
                        GlobalSettings.Camera.MainCameraShakeManager is { } camManager)
                    {
                        if (!profile.CanFinish)
                        {
                            var key = (packet.Scope, packet.Epoch, packet.Source, packet.SourceLife, packet.Prefab);
                            if (remoteRumbles.ContainsKey(key)) break;
                            profile = UnityEngine.Object.Instantiate(profile);
                            remoteRumbles.Add(key, profile);
                        }
                        camManager.DoShake(profile, GameManager.instance, packet.PersistentDrop, sendWorldForce: true, vibrate: false);
                    }
                    break;
                case CueScreenFlash:
                    GameManager.instance?.cameraCtrl?.ScreenFlash(new Color(
                        Mathf.Clamp01(packet.X), Mathf.Clamp01(packet.Y), Mathf.Clamp01(packet.Z), Mathf.Clamp01(packet.Angle)));
                    break;
                case CueScreenFlashBomb:
                    GameManager.instance?.cameraCtrl?.ScreenFlashBomb();
                    break;
                case CueCameraShakeCancel:
                    CancelRemoteRumbles(packet.Scope, profile: packet.Prefab, epoch: packet.Epoch);
                    break;
                case CueAudioStop:
                    NativeCombatActions.StopClip(packet);
                    break;
                case CueOneShotAudio:
                    NativeCombatActions.Replay(packet);
                    break;
                case CueRoarStart or CueRoarEnd when packet.Prefab == ExtraRoarWave:
                    ReplayExtraRoar(packet);
                    break;
                case CueRoarStart or CueRoarEnd when RoarEmitter(packet) is { } emitter:
                    ReplayRoar(packet, emitter);
                    break;
                case CueBossTitle:
                    ReplayBossTitle(packet);
                    break;
                case CueSilkWeb:
                    SilkMotherWeb.Replay(packet, log);
                    break;
                case SongGolemRocks.Cue:
                    SongGolemRocks.Replay(packet, log);
                    break;
                case CueBellEaterDrop:
                    ReplayBellEaterDrop(packet);
                    break;
                case CueBlueAngelEvent:
                    ReplayBlueAngelEvent(packet);
                    break;
                case CueSilkRubble:
                    SilkMotherPresentation.ReplayRubble(packet, log);
                    break;
                case CueCogDeathEffect:
                    ReplayCogDeathEffect(packet);
                    break;
                case CueStunEffect:
                    ReplayStunEffect(packet);
                    break;
                case CueCogStage:
                    if (NativeStageSync.CogGearState(packet) is { } gear) BossStageSync.Apply(gear);
                    else CogDancerStage.Replay(packet, log);
                    break;
            }
        }
        finally { replaying = false; }
        return applied;
    }

    private static void TraceAudioReplay(WorldAuxPacket packet, string? resolvedMixer = null)
    {
        if (TestRuntime.IsRoomTest)
            log?.Invoke($"[audio-state] replay subtype={packet.Outcome} cue={packet.Prefab} mixer={packet.Item} scene={packet.Scene} scope={packet.Scope} visit={packet.Visit} blockAudioChange={AudioManager.BlockAudioChange} resolvedMixer={resolvedMixer}");
    }

    private static MusicCue? FindMusicCue(string name)
    {
        if (musicCues.TryGetValue(name, out var cached))
        {
            if (cached != null) return cached;
            if (musicScanned && Time.unscaledTime < nextMusicScan) return null;
        }
        if (!musicScanned || Time.unscaledTime >= nextMusicScan)
        {
            musicScanned = true;
            nextMusicScan = Time.unscaledTime + 5f;
            musicCues.Clear();
            foreach (var item in Resources.FindObjectsOfTypeAll<MusicCue>())
                if (item != null && !musicCues.ContainsKey(item.name)) musicCues[item.name] = item;
        }
        if (!musicCues.TryGetValue(name, out cached)) musicCues[name] = null;
        return cached;
    }

    private static AtmosCue? FindAtmosCue(string name)
    {
        if (atmosCues.TryGetValue(name, out var cached))
        {
            if (cached != null) return cached;
            if (atmosScanned && Time.unscaledTime < nextAtmosScan) return null;
        }
        if (!atmosScanned || Time.unscaledTime >= nextAtmosScan)
        {
            atmosScanned = true;
            nextAtmosScan = Time.unscaledTime + 5f;
            atmosCues.Clear();
            foreach (var item in Resources.FindObjectsOfTypeAll<AtmosCue>())
                if (item != null && !atmosCues.ContainsKey(item.name)) atmosCues[item.name] = item;
        }
        if (!atmosCues.TryGetValue(name, out cached)) atmosCues[name] = null;
        return cached;
    }

    private static AudioMixerSnapshot? FindSnapshot(string name, string mixer)
    {
        string key = mixer.Length == 0 ? name : mixer + "\u001f" + name;
        if (snapshots.TryGetValue(key, out var cached))
        {
            if (cached != null) return cached;
            if (snapshotScanned && Time.unscaledTime < nextSnapshotScan) return null;
        }
        if (!snapshotScanned || Time.unscaledTime >= nextSnapshotScan)
        {
            snapshotScanned = true;
            nextSnapshotScan = Time.unscaledTime + 5f;
            snapshots.Clear();
            foreach (var item in Resources.FindObjectsOfTypeAll<AudioMixerSnapshot>())
            {
                if (item == null) continue;
                if (!snapshots.ContainsKey(item.name)) snapshots[item.name] = item;
                if (item.audioMixer is { } owner && owner != null)
                    snapshots[owner.name + "\u001f" + item.name] = item;
            }
        }
        if (!snapshots.TryGetValue(key, out cached)) snapshots[key] = null;
        return cached;
    }

    private static CameraShakeProfile? FindShakeProfile(string name)
    {
        if (shakeProfiles.TryGetValue(name, out var cached))
        {
            if (cached != null) return cached;
            if (shakeScanned && Time.unscaledTime < nextShakeScan) return null;
        }
        if (!shakeScanned || Time.unscaledTime >= nextShakeScan)
        {
            shakeScanned = true;
            nextShakeScan = Time.unscaledTime + 5f;
            shakeProfiles.Clear();
            foreach (var item in Resources.FindObjectsOfTypeAll<CameraShakeProfile>())
                if (item != null && !shakeProfiles.ContainsKey(item.name)) shakeProfiles[item.name] = item;
        }
        if (!shakeProfiles.TryGetValue(name, out cached)) shakeProfiles[name] = null;
        return cached;
    }
}
#endif
