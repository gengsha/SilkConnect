#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilkConnect.Combat;

// Forward native combat audio at the shared Unity playback boundary instead of
// replaying action states, which would rerun their waits and branching.
internal static class NativeCombatActions
{
    private static readonly Dictionary<string, AudioClip?> clips = new(StringComparer.Ordinal);
    private static readonly HashSet<MethodBase> patchedAudioMethods = new();
    private static readonly Dictionary<string, AudioSource> sourceTemplates = new(StringComparer.Ordinal);
    private const string SourceTemplatePrefix = "audio:";
    private static float nextTemplateScan;
    internal static GameObject? StageAudioOrigin { get; private set; }
    private static Action<string>? log;
    private static bool clipsScanned;
    private static float nextClipScan;
    private const int AudioPoolSize = 16;
    private static GameObject? audioPoolRoot;
    private static readonly AudioSource[] audioPool = new AudioSource[AudioPoolSize];
    private static int audioPoolCursor;
    private static readonly (CombatPacket Packet, AudioSource Source)?[] audioPlayback = new (CombatPacket, AudioSource)?[AudioPoolSize];

    internal static void Install(Harmony harmony, Action<string> logger)
    {
        log = logger;
        var spawn = new HarmonyMethod(typeof(NativeCombatActions), nameof(ObserveCreates));
        foreach (var type in new[] { typeof(CreateObject), typeof(CreateObjectV2), typeof(CreateObjectsRandom) })
            harmony.Patch(AccessTools.DeclaredMethod(type, "OnEnter"), transpiler: spawn);

        harmony.Patch(AccessTools.DeclaredMethod(typeof(PlayAudioEventBase), "OnEnter"),
            prefix: new HarmonyMethod(typeof(NativeCombatActions), nameof(BeginStageAudio)),
            finalizer: new HarmonyMethod(typeof(NativeCombatActions), nameof(EndStageAudio)));
        var audio = new HarmonyMethod(typeof(NativeCombatActions), nameof(ObserveAudio));
        foreach (var assembly in new[] { typeof(AudioPlaySimple).Assembly, typeof(AudioManager).Assembly }.Distinct())
        foreach (var type in AccessTools.GetTypesFromAssembly(assembly))
        {
            bool playMakerAudio = typeof(FsmStateAction).IsAssignableFrom(type) && IsAudioTypeName(type.Name);
            bool sharedAudioHelper = typeof(AudioEvent).IsAssignableFrom(type) ||
                type.Name.Contains("AudioEvent", StringComparison.OrdinalIgnoreCase) ||
                type.Name.Contains("RandomAudioClipTable", StringComparison.OrdinalIgnoreCase) ||
                type.Name is "PlayRandomAudioEvent" or "PlayChainSound";
            if (playMakerAudio || sharedAudioHelper) PatchAudioMethods(harmony, type, audio);
        }
    }

    private static void BeginStageAudio(PlayAudioEventBase __instance, out GameObject? __state)
    {
        __state = StageAudioOrigin;
        StageAudioOrigin = __instance.Owner;
    }

    private static void EndStageAudio(GameObject? __state) => StageAudioOrigin = __state;

    private static IEnumerable<CodeInstruction> ObserveCreates(IEnumerable<CodeInstruction> instructions)
    {
        var activate = AccessTools.Method(typeof(GameObject), nameof(GameObject.SetActive), new[] { typeof(bool) });
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(activate))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(NativeCombatActions), nameof(ActivateCheckout));
            }
            yield return instruction;
            if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(Object) &&
                method.Name == nameof(Object.Instantiate) && method.ReturnType == typeof(GameObject))
            {
                yield return new CodeInstruction(OpCodes.Dup);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(WorldCombat), nameof(WorldCombat.ObserveSpawn)));
            }
        }
    }

    private static void ActivateCheckout(GameObject target, bool enabled)
    {
        target.SetActive(enabled);
        if (enabled) WorldCombat.ObserveSpawn(target);
    }

    private static IEnumerable<CodeInstruction> ObserveAudio(IEnumerable<CodeInstruction> instructions)
    {
        var play = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.Play), Type.EmptyTypes);
        var stop = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.Stop), Type.EmptyTypes);
        var shot = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.PlayOneShot), new[] { typeof(AudioClip) });
        var volume = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.PlayOneShot), new[] { typeof(AudioClip), typeof(float) });
        var pointDefault = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.PlayClipAtPoint),
            new[] { typeof(AudioClip), typeof(Vector3) });
        var point = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.PlayClipAtPoint),
            new[] { typeof(AudioClip), typeof(Vector3), typeof(float) });
        foreach (var instruction in instructions)
        {
            string? wrapper = instruction.Calls(play) ? nameof(Play) : instruction.Calls(stop) ? nameof(Stop) : instruction.Calls(shot) ? nameof(PlayOneShot) :
                instruction.Calls(volume) ? nameof(PlayScaled) : instruction.Calls(pointDefault) ? nameof(PlayAtPointDefault) :
                instruction.Calls(point) ? nameof(PlayAtPoint) : null;
            if (wrapper != null)
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(NativeCombatActions), wrapper);
            }
            yield return instruction;
        }
    }

    private static void Play(AudioSource source)
    {
        if (source.loop && WorldCombat.IsFrozenReplica(source.transform)) return;
        bool loop = source.loop;
        bool wasPlaying = source.isPlaying;
        source.Play();
        if (!loop || !wasPlaying) WorldCombat.ObserveAudio(source, source.clip, source.volume, loop);
    }
    private static void Stop(AudioSource source)
    {
        if (source == null) return;
        string clipName = source.clip != null ? source.clip.name : "";
        source.Stop();
        if (clipName.Length != 0) BossCueSync.SendAudioStop(source.gameObject, clipName);
    }
    private static void PlayOneShot(AudioSource source, AudioClip clip) => PlayScaled(source, clip, 1);
    private static void PlayScaled(AudioSource source, AudioClip clip, float volume)
    {
        source.PlayOneShot(clip, volume);
        WorldCombat.ObserveAudio(source, clip, volume * source.volume, false);
    }

    private static void PlayAtPoint(AudioClip clip, Vector3 position, float volume)
    {
        AudioSource.PlayClipAtPoint(clip, position, volume);
        WorldCombat.ObserveAudio(clip, position, volume, 1f);
    }

    private static void PlayAtPointDefault(AudioClip clip, Vector3 position)
    {
        AudioSource.PlayClipAtPoint(clip, position);
        WorldCombat.ObserveAudio(clip, position, 1f, 1f);
    }

    private static bool IsAudioTypeName(string name) =>
        name.IndexOf("audio", StringComparison.OrdinalIgnoreCase) >= 0 ||
        name.IndexOf("sound", StringComparison.OrdinalIgnoreCase) >= 0 ||
        name.IndexOf("voice", StringComparison.OrdinalIgnoreCase) >= 0 ||
        name.IndexOf("sing", StringComparison.OrdinalIgnoreCase) >= 0 ||
        name.IndexOf("oneshot", StringComparison.OrdinalIgnoreCase) >= 0;

    private static void PatchAudioMethods(Harmony harmony, Type type, HarmonyMethod transpiler)
    {
        foreach (var method in AccessTools.GetDeclaredMethods(type))
        {
            if (method.IsAbstract || method.ContainsGenericParameters || !patchedAudioMethods.Add(method)) continue;
            try { if (method.GetMethodBody() == null) continue; }
            catch (InvalidOperationException) { continue; }
            harmony.Patch(method, transpiler: transpiler);
        }
    }

    internal static string AssetKey(AudioClip clip) => string.Concat(clip.name, '\u001f',
        clip.samples.ToString(CultureInfo.InvariantCulture), '\u001f',
        clip.channels.ToString(CultureInfo.InvariantCulture), '\u001f',
        clip.frequency.ToString(CultureInfo.InvariantCulture));

    internal static bool ValidAudio(CombatPacket packet) => packet.HitData.Length is > 0 and <= 256 &&
        packet.VelocityX is > 0 and <= 3 && packet.VelocityY is > 0 and <= 1 &&
        !float.IsNaN(packet.Facing) && !float.IsInfinity(packet.Facing) && packet.Facing is >= 0 and <= 3;

    private static float SpatialBlend(float encodedMode) => encodedMode % 2f;
    private static bool IsLooping(float encodedMode) => encodedMode >= 2f;

    internal static string SourceTemplateKey(AudioSource? source)
    {
        if (source == null) return "";
        string name = source.name;
        const string clone = "(Clone)";
        if (name.EndsWith(clone, StringComparison.Ordinal)) name = name.Substring(0, name.Length - clone.Length).TrimEnd();
        var group = source.outputAudioMixerGroup;
        string key = FormattableString.Invariant($"{SourceTemplatePrefix}{name}|{(int)source.rolloffMode}|{source.minDistance:G9}|{source.maxDistance:G9}|{group?.audioMixer?.name}|{group?.name}");
        return key.Length <= 128 ? key : "";
    }

    private static AudioSource? FindSourceTemplate(string key)
    {
        if (key.Length > 128 || !key.StartsWith(SourceTemplatePrefix, StringComparison.Ordinal)) return null;
        if (sourceTemplates.TryGetValue(key, out var template) && template != null) return template;
        if (Time.unscaledTime < nextTemplateScan) return null;
        nextTemplateScan = Time.unscaledTime + 3f;
        sourceTemplates.Clear();
        foreach (var source in Resources.FindObjectsOfTypeAll<AudioSource>())
        {
            if (source == null || audioPoolRoot != null && source.transform.IsChildOf(audioPoolRoot.transform)) continue;
            string candidate = SourceTemplateKey(source);
            if (candidate.Length != 0 && (!sourceTemplates.ContainsKey(candidate) || !source.gameObject.scene.IsValid()))
                sourceTemplates[candidate] = source;
        }
        return sourceTemplates.TryGetValue(key, out template) ? template : null;
    }

    private static void ApplySourceTemplate(AudioSource target, AudioSource? template)
    {
        target.outputAudioMixerGroup = template != null ? template.outputAudioMixerGroup : null;
        target.minDistance = template != null ? template.minDistance : 1f;
        target.maxDistance = template != null ? template.maxDistance : 500f;
        target.dopplerLevel = template != null ? template.dopplerLevel : 1f;
        target.spread = template != null ? template.spread : 0f;
        target.reverbZoneMix = template != null ? template.reverbZoneMix : 1f;
        if (template != null && template.rolloffMode == AudioRolloffMode.Custom &&
            template.GetCustomCurve(AudioSourceCurveType.CustomRolloff) is { } curve)
            target.SetCustomCurve(AudioSourceCurveType.CustomRolloff, curve);
        target.rolloffMode = template != null ? template.rolloffMode : AudioRolloffMode.Logarithmic;
    }

    private static AudioSource RentAudioSource(float x, float y)
    {
        if (audioPoolRoot == null)
        {
            audioPoolRoot = new GameObject("SilkConnect combat audio pool") { hideFlags = HideFlags.HideAndDontSave };
            Object.DontDestroyOnLoad(audioPoolRoot);
            Array.Clear(audioPool, 0, audioPool.Length);
        }
        for (int i = 0; i < AudioPoolSize; i++)
        {
            int slot = (audioPoolCursor + i) % AudioPoolSize;
            var existing = audioPool[slot];
            if (existing == null)
            {
                var child = new GameObject("AudioSlot_" + slot) { hideFlags = HideFlags.HideAndDontSave };
                child.transform.SetParent(audioPoolRoot.transform, false);
                existing = child.AddComponent<AudioSource>();
                existing.spatialBlend = 1;
                audioPool[slot] = existing;
            }
            if (!existing.isPlaying)
            {
                audioPoolCursor = (slot + 1) % AudioPoolSize;
                existing.transform.position = new Vector3(x, y);
                return existing;
            }
        }
        int steal = audioPoolCursor;
        audioPoolCursor = (audioPoolCursor + 1) % AudioPoolSize;
        var stolen = audioPool[steal];
        stolen.transform.position = new Vector3(x, y);
        return stolen;
    }

    internal static void Replay(CombatPacket packet)
    {
        if (!ValidAudio(packet))
        {
            TraceAudio($"drop invalid key={packet.HitData}");
            return;
        }
        if (AudioListener.volume == 0)
        {
            TraceAudio($"drop muted key={packet.HitData}");
            return;
        }
        if (!clips.TryGetValue(packet.HitData, out var clip))
        {
            if (clipsScanned && Time.unscaledTime < nextClipScan)
            {
                TraceAudio($"drop scan-cooldown key={packet.HitData}");
                return;
            }
            clipsScanned = true;
            nextClipScan = Time.unscaledTime + 5f;
            clips.Clear();
            foreach (var candidate in Resources.FindObjectsOfTypeAll<AudioClip>())
            {
                if (candidate == null) continue;
                string key = AssetKey(candidate);
                if (!clips.ContainsKey(key)) clips.Add(key, candidate);
            }
            if (!clips.TryGetValue(packet.HitData, out clip)) clips[packet.HitData] = null;
        }
        if (clip == null)
        {
            TraceAudio($"drop asset-miss key={packet.HitData}");
            return;
        }
        var source = RentAudioSource(packet.X, packet.Y);
        source.Stop();
        int slot = Array.IndexOf(audioPool, source);
        audioPlayback[slot] = (packet, source);
        var template = FindSourceTemplate(packet.Prefab);
        ApplySourceTemplate(source, template);
        source.spatialBlend = SpatialBlend(packet.Facing);
        source.loop = IsLooping(packet.Facing);
        source.pitch = packet.VelocityX;
        source.volume = packet.VelocityY;
        if (source.loop)
        {
            source.clip = clip;
            source.Play();
        }
        else
        {
            source.clip = null;
            source.PlayOneShot(clip);
        }
        TraceAudio($"replay clip={clip.name} key={packet.HitData} pitch={source.pitch:F2} volume={source.volume:F2} spatial={source.spatialBlend:F2} loop={source.loop} x={packet.X:F2} y={packet.Y:F2} template={template != null} rolloff={source.rolloffMode} min={source.minDistance:F2} route={source.outputAudioMixerGroup?.name ?? "default"}");
    }

    internal static void Replay(WorldAuxPacket packet) => Replay(new CombatPacket
    {
        Kind = CombatKind.WorldAudio,
        Epoch = packet.Epoch,
        EncounterId = packet.Scope,
        Entity = packet.Source,
        Lifecycle = packet.SourceLife,
        HitData = packet.Prefab,
        Prefab = packet.Item,
        X = packet.X,
        Y = packet.Y,
        VelocityY = packet.ScaleX,
        VelocityX = packet.ScaleY,
        Facing = packet.Angle
    });

    private static void TraceAudio(string message)
    {
        if (TestRuntime.IsRoomTest) log?.Invoke($"[world-audio] {message}");
    }

    internal static void StopClip(WorldAuxPacket packet)
    {
        if (packet.Source == 0) return;
        for (int i = 0; i < audioPlayback.Length; i++)
        {
            if (audioPlayback[i] is not { } playback || playback.Packet.Epoch != packet.Epoch ||
                playback.Packet.EncounterId != packet.Scope || playback.Packet.Entity != packet.Source ||
                playback.Packet.Lifecycle != packet.SourceLife || !MatchesClip(playback.Packet.HitData, packet.Prefab)) continue;
            playback.Source.Stop();
            audioPlayback[i] = null;
        }
        WorldCombat.StopReplicaLoop(packet);
    }

    internal static void StopActorLoops(ulong epoch, ushort scope, ulong entity, uint lifecycle)
    {
        for (int i = 0; i < audioPlayback.Length; i++)
        {
            if (audioPlayback[i] is not { } playback || !playback.Source.loop ||
                playback.Packet.Epoch != epoch || playback.Packet.EncounterId != scope ||
                playback.Packet.Entity != entity || playback.Packet.Lifecycle != lifecycle) continue;
            playback.Source.Stop();
            audioPlayback[i] = null;
        }
    }

    private static bool MatchesClip(string assetKey, string clipName) =>
        assetKey == clipName || assetKey.StartsWith(clipName + '\u001f', StringComparison.Ordinal);

    internal static void Clear()
    {
        foreach (var source in audioPool)
            if (source != null) source.Stop();
        Array.Clear(audioPlayback, 0, audioPlayback.Length);
        clips.Clear();
        sourceTemplates.Clear();
        nextTemplateScan = 0;
        clipsScanned = false;
        nextClipScan = 0;
    }
}
#endif
