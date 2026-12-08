#if WITH_SSMP
using System;
using System.Collections.Generic;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using UnityEngine.Audio;

namespace SilkConnect.Combat;

// Lightweight Boss BGM, AudioSnapshot, AudioStop, CameraShake, and ScreenFlash
// event synchronization (Protocol 62). Stateful cues (MusicCue / AudioSnapshot)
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

    private static Action<WorldAuxPacket>? sendPacket;
    private static bool installed, replaying;
    private static uint sequence;
    private static float lastShakeSent, lastFlashSent;
    private static string lastMusicCue = "", lastSnapshot = "";

    private static readonly Dictionary<string, MusicCue?> musicCues = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, AudioMixerSnapshot?> snapshots = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, CameraShakeProfile?> shakeProfiles = new(StringComparer.Ordinal);
    private static bool musicScanned, snapshotScanned, shakeScanned;
    private static float nextMusicScan, nextSnapshotScan, nextShakeScan;

    internal static void Install(Harmony harmony, Action<WorldAuxPacket> send)
    {
        sendPacket = send;
        if (installed) return;
        installed = true;

        PatchOnEnter(harmony, typeof(ApplyMusicCue), nameof(AfterApplyMusicCue));
        PatchOnEnter(harmony, typeof(TransitionToAudioSnapshot), nameof(AfterTransitionSnapshot));
        PatchOnEnter(harmony, typeof(ScreenFlash), nameof(AfterScreenFlash));
        PatchOnEnter(harmony, typeof(ScreenFlashTrobbio), nameof(AfterScreenFlashTrobbio));
        PatchOnEnter(harmony, typeof(AudioStop), nameof(AfterAudioStop));
        PatchOnEnter(harmony, typeof(AudioStopV2), nameof(AfterAudioStopV2));

        foreach (var type in new[]
        {
            typeof(DoCameraShake), typeof(DoCameraShakeV2), typeof(DoCameraShakeV3),
            typeof(DoCameraShakeV4), typeof(DoCameraShakeRepeating), typeof(DoCameraShakeRepeatingV2)
        })
        {
            if (AccessTools.Method(type, "DoShake", Type.EmptyTypes) is { } doShake)
                harmony.Patch(doShake, prefix: new HarmonyMethod(typeof(BossCueSync), nameof(BeforeDoCameraShake)));
        }
    }

    private static void PatchOnEnter(Harmony harmony, Type type, string postfixName)
    {
        if (AccessTools.Method(type, "OnEnter", Type.EmptyTypes) is { } method)
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(BossCueSync), postfixName));
    }

    internal static void Reset()
    {
        lastMusicCue = "";
        lastSnapshot = "";
        lastShakeSent = lastFlashSent = 0;
        musicCues.Clear(); snapshots.Clear(); shakeProfiles.Clear();
        musicScanned = snapshotScanned = shakeScanned = false;
        nextMusicScan = nextSnapshotScan = nextShakeScan = 0;
    }

    private static void Publish(GameObject? source, byte subtype, string assetName, float x = 0, float y = 0, float z = 0, float angle = 0, bool flag = false)
    {
        if (replaying || sendPacket == null || string.IsNullOrEmpty(assetName) || assetName.Length > 256) return;
        if (!WorldCombat.TrySceneCueContext(source, out var packet)) return;
        packet.Kind = WorldAuxKind.SceneCue;
        packet.Outcome = subtype;
        packet.Prefab = assetName;
        packet.X = x; packet.Y = y; packet.Z = z; packet.Angle = angle;
        packet.PersistentDrop = flag;
        packet.Sequence = checked(++sequence);
        packet.Id = Guid.NewGuid().ToString("N");
        sendPacket(packet);
    }

    private static void AfterApplyMusicCue(ApplyMusicCue __instance)
    {
        if (replaying || __instance.musicCue?.Value is not MusicCue cue || cue == null) return;
        string name = cue.name;
        if (string.IsNullOrEmpty(name)) return;
        lastMusicCue = name;
        Publish(__instance.Owner, CueMusic, name, __instance.delayTime?.Value ?? 0f, __instance.transitionTime?.Value ?? 0f);
    }

    private static void AfterTransitionSnapshot(TransitionToAudioSnapshot __instance)
    {
        if (replaying || __instance.snapshot?.Value is not AudioMixerSnapshot snap || snap == null) return;
        string name = snap.name;
        if (string.IsNullOrEmpty(name)) return;
        lastSnapshot = name;
        Publish(__instance.Owner, CueSnapshot, name, 0f, __instance.transitionTime?.Value ?? 0f);
    }

    private static void BeforeDoCameraShake(FsmStateAction __instance)
    {
        if (replaying || Time.unscaledTime - lastShakeSent < .08f) return;
        var profileField = AccessTools.Field(__instance.GetType(), "Profile");
        if (profileField?.GetValue(__instance) is not FsmObject obj || obj.Value is not CameraShakeProfile profile || profile == null) return;
        var freezeField = AccessTools.Field(__instance.GetType(), "DoFreeze");
        bool doFreeze = freezeField?.GetValue(__instance) is FsmBool fb && fb.Value;
        lastShakeSent = Time.unscaledTime;
        Publish(__instance.Owner, CueCameraShake, profile.name, 0f, 0f, 0f, 0f, doFreeze);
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

    private static void AfterAudioStop(AudioStop __instance)
    {
        if (replaying) return;
        var go = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        var src = go != null ? go.GetComponent<AudioSource>() : null;
        if (src != null && src.clip != null && !string.IsNullOrEmpty(src.clip.name))
            Publish(__instance.Owner, CueAudioStop, src.clip.name);
    }

    private static void AfterAudioStopV2(AudioStopV2 __instance)
    {
        if (replaying) return;
        var go = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
        var src = go != null ? go.GetComponent<AudioSource>() : null;
        if (src != null && src.clip != null && !string.IsNullOrEmpty(src.clip.name))
            Publish(__instance.Owner, CueAudioStop, src.clip.name);
    }

    internal static void Replay(WorldAuxPacket packet)
    {
        if (packet.Kind != WorldAuxKind.SceneCue || string.IsNullOrEmpty(packet.Prefab)) return;
        replaying = true;
        try
        {
            switch (packet.Outcome)
            {
                case CueMusic:
                    if (lastMusicCue == packet.Prefab) return;
                    if (FindMusicCue(packet.Prefab) is { } cue && GameManager.instance?.AudioManager is { } audio)
                    {
                        lastMusicCue = packet.Prefab;
                        audio.ApplyMusicCue(cue, Mathf.Clamp(packet.X, 0f, 5f), Mathf.Clamp(packet.Y, 0f, 5f), false);
                    }
                    break;
                case CueSnapshot:
                    if (lastSnapshot == packet.Prefab) return;
                    if (FindSnapshot(packet.Prefab) is { } snap)
                    {
                        lastSnapshot = packet.Prefab;
                        snap.TransitionTo(Mathf.Clamp(packet.Y, 0f, 5f));
                    }
                    break;
                case CueCameraShake:
                    if (FindShakeProfile(packet.Prefab) is { } profile &&
                        GlobalSettings.Camera.MainCameraShakeManager is { } camManager)
                    {
                        camManager.DoShake(profile, GameManager.instance, packet.PersistentDrop, true, true);
                    }
                    break;
                case CueScreenFlash:
                    GameManager.instance?.cameraCtrl?.ScreenFlash(new Color(
                        Mathf.Clamp01(packet.X), Mathf.Clamp01(packet.Y), Mathf.Clamp01(packet.Z), Mathf.Clamp01(packet.Angle)));
                    break;
                case CueScreenFlashBomb:
                    GameManager.instance?.cameraCtrl?.ScreenFlashBomb();
                    break;
                case CueAudioStop:
                    NativeCombatActions.StopClip(packet.Prefab);
                    break;
            }
        }
        finally { replaying = false; }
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

    private static AudioMixerSnapshot? FindSnapshot(string name)
    {
        if (snapshots.TryGetValue(name, out var cached))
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
                if (item != null && !snapshots.ContainsKey(item.name)) snapshots[item.name] = item;
        }
        if (!snapshots.TryGetValue(name, out cached)) snapshots[name] = null;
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
