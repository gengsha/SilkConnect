#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilkConnect.Combat;

// Observe concrete native action results. Replaying an action state would also
// rerun its waits, variables, branching and callbacks on the visitor.
internal static class NativeCombatActions
{
    private static readonly Dictionary<string, AudioClip> clips = new(StringComparer.Ordinal);
    private static float nextClipScan;

    internal static void Install(Harmony harmony)
    {
        var spawn = new HarmonyMethod(typeof(NativeCombatActions), nameof(ObserveCreates));
        foreach (var type in new[] { typeof(CreateObject), typeof(CreateObjectV2), typeof(CreateObjectsRandom) })
            harmony.Patch(AccessTools.DeclaredMethod(type, "OnEnter"), transpiler: spawn);

        var audio = new HarmonyMethod(typeof(NativeCombatActions), nameof(ObserveAudio));
        foreach (var type in new[] { typeof(AudioPlayerOneShot), typeof(AudioPlayerOneShotSingle), typeof(AudioPlayerOneShotSingleV2) })
            harmony.Patch(AccessTools.DeclaredMethod(type, "DoPlayRandomClip"), transpiler: audio);
        foreach (var type in new[] { typeof(AudioPlaySimple), typeof(AudioPlaySimpleV2), typeof(AudioPlayInState) })
            harmony.Patch(AccessTools.DeclaredMethod(type, "OnEnter"), transpiler: audio);
        foreach (var method in AccessTools.GetDeclaredMethods(typeof(AudioEvent)))
            if (method.Name is nameof(AudioEvent.PlayOnSource) or nameof(AudioEvent.SpawnAndPlayOneShot))
                harmony.Patch(method, transpiler: audio);
    }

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
        var shot = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.PlayOneShot), new[] { typeof(AudioClip) });
        var volume = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.PlayOneShot), new[] { typeof(AudioClip), typeof(float) });
        foreach (var instruction in instructions)
        {
            string? wrapper = instruction.Calls(play) ? nameof(Play) : instruction.Calls(shot) ? nameof(PlayOneShot) :
                instruction.Calls(volume) ? nameof(PlayScaled) : null;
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
        source.Play();
        if (!source.loop) WorldCombat.ObserveAudio(source, source.clip, source.volume);
    }
    private static void PlayOneShot(AudioSource source, AudioClip clip) => PlayScaled(source, clip, 1);
    private static void PlayScaled(AudioSource source, AudioClip clip, float volume)
    {
        source.PlayOneShot(clip, volume);
        WorldCombat.ObserveAudio(source, clip, volume * source.volume);
    }

    internal static bool ValidAudio(CombatPacket packet) => packet.HitData.Length is > 0 and <= 256 &&
        packet.VelocityX is > 0 and <= 3 && packet.VelocityY is > 0 and <= 1;

    internal static void Replay(CombatPacket packet)
    {
        if (!ValidAudio(packet) || AudioListener.volume == 0) return;
        if (!clips.TryGetValue(packet.HitData, out var clip) || clip == null)
        {
            if (Time.unscaledTime < nextClipScan) return;
            nextClipScan = Time.unscaledTime + .5f;
            clips.Clear();
            foreach (var group in Resources.FindObjectsOfTypeAll<AudioClip>().GroupBy(candidate => candidate.name))
                if (group.Count() == 1) clips.Add(group.Key, group.First());
            if (!clips.TryGetValue(packet.HitData, out clip)) return;
        }
        var obj = new GameObject("SilkConnect combat audio") { hideFlags = HideFlags.DontSave };
        obj.transform.position = new Vector3(packet.X, packet.Y);
        var source = obj.AddComponent<AudioSource>();
        source.spatialBlend = 1;
        source.pitch = packet.VelocityX;
        source.volume = packet.VelocityY;
        source.PlayOneShot(clip);
        Object.Destroy(obj, clip.length / source.pitch + .1f);
    }

    internal static void Clear()
    {
        clips.Clear();
        nextClipScan = 0;
    }
}
#endif
