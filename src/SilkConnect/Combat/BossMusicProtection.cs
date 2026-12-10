#if WITH_SSMP
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

// Protect only authored music writers known to conflict with a remote fight.
// Scene-world bosses have no separate phase ledger. A matching authoritative
// cue and music snapshot mark the fight; the outro snapshot ends protection.
internal static class BossMusicProtection
{
    private sealed class Profile
    {
        internal readonly string Scene, Cue, Mixer, FightSnapshot, OutroSnapshot, RegionPath;
        internal readonly ushort Scope;

        internal Profile(string scene, ushort scope, string cue, string mixer, string fightSnapshot, string outroSnapshot, string regionPath)
        {
            Scene = scene;
            Scope = scope;
            Cue = cue;
            Mixer = mixer;
            FightSnapshot = fightSnapshot;
            OutroSnapshot = outroSnapshot;
            RegionPath = regionPath;
        }
    }

    private static readonly Profile[] profiles =
    {
        new(SongGolemRocks.Scene, 0, "SongGolem", "Music", "Normal", "Silent", "Music Region[0]")
    };

    private static WorldAuxPacket? cuePacket, snapshotPacket;
    private static AudioMixerSnapshot? musicSnapshot;
    private static Profile? protectedFight;
    private static MusicRegion? protectedRegion;
    private static FieldInfo? regionFadeIn;
    private static Action<string>? log;

    internal static void Install(Harmony harmony, Action<string> logger)
    {
        log = logger;
        regionFadeIn = AccessTools.Field(typeof(MusicRegion), "fadeInRoutine");
        if (regionFadeIn != null && AccessTools.DeclaredMethod(typeof(MusicRegion), "OnInsideStateChanged") is { } change)
            harmony.Patch(change, prefix: new HarmonyMethod(typeof(BossMusicProtection), nameof(BeforeRegionChange)));
    }

    private static bool HasProfile(string scene) => profiles.Any(profile => profile.Scene == scene);

    internal static void Observe(WorldAuxPacket packet, AudioMixerSnapshot? snapshot = null)
    {
        if (regionFadeIn == null || !HasProfile(packet.Scene) || !WorldCombat.IsRemoteAudioContext(packet)) return;
        var prior = cuePacket ?? snapshotPacket;
        if (prior != null && !SameFightContext(prior, packet)) Reset();

        if (packet.Outcome == BossCueSync.CueMusic)
        {
            if (cuePacket != null && packet.Sequence <= cuePacket.Sequence) return;
            cuePacket = packet;
        }
        else
        {
            if (snapshot == null || !profiles.Any(profile => profile.Scene == packet.Scene && profile.Scope == packet.Scope &&
                    profile.Mixer == snapshot.audioMixer?.name)) return;
            if (snapshotPacket != null && packet.Sequence <= snapshotPacket.Sequence) return;
            snapshotPacket = packet;
            musicSnapshot = snapshot;
        }

        if (protectedFight is { } active)
        {
            if (cuePacket?.Prefab == active.Cue && snapshotPacket?.Prefab != active.OutroSnapshot) return;
            Release();
        }
        if (cuePacket == null || snapshotPacket == null || musicSnapshot == null) return;
        var fight = profiles.FirstOrDefault(profile => profile.Scene == packet.Scene && profile.Scope == packet.Scope &&
            profile.Cue == cuePacket.Prefab && profile.Mixer == musicSnapshot.audioMixer?.name &&
            profile.FightSnapshot == snapshotPacket.Prefab);
        if (fight == null) return;

        foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
        {
            var region = TransformPath.Find(root.transform, fight.RegionPath)?.GetComponent<MusicRegion>();
            if (region == null) continue;
            protectedFight = fight;
            protectedRegion = region;
            if (regionFadeIn.GetValue(region) is Coroutine fade)
            {
                region.StopCoroutine(fade);
                regionFadeIn.SetValue(region, null);
            }
            // Snapshot-first delivery needs to repair any region change between
            // the two packets. Snapshot-last delivery applies immediately after us.
            if (snapshot == null) musicSnapshot.TransitionTo(Mathf.Clamp(snapshotPacket.Y, 0f, 5f));
            log?.Invoke($"[boss-music] protect scene={fight.Scene} cue={fight.Cue} mixer={fight.Mixer} region={fight.RegionPath}");
            break;
        }
    }

    private static bool SameFightContext(WorldAuxPacket a, WorldAuxPacket b) =>
        a.Session == b.Session && a.Scene == b.Scene && a.Visit == b.Visit && a.Epoch == b.Epoch &&
        a.Scope == b.Scope && a.Attempt == b.Attempt;

    private static bool BeforeRegionChange(MusicRegion __instance, bool __0)
    {
        if (protectedRegion != __instance || protectedFight == null) return true;
        Tick();
        if (protectedFight is not { } fight) return true;
        log?.Invoke($"[boss-music] blocked scene={fight.Scene} cue={fight.Cue} region={fight.RegionPath} inside={__0}");
        return false;
    }

    internal static void Tick()
    {
        var context = cuePacket ?? snapshotPacket;
        if (context != null && !WorldCombat.IsRemoteAudioContext(context)) Reset();
    }

    internal static void Reset()
    {
        Release();
        cuePacket = snapshotPacket = null;
        musicSnapshot = null;
    }

    private static void Release()
    {
        if (protectedFight is { } fight)
            log?.Invoke($"[boss-music] release scene={fight.Scene} cue={fight.Cue}");
        protectedFight = null;
        protectedRegion = null;
    }
}
#endif
