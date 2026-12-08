#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using HutongGames.PlayMaker.Actions;
using UnityEngine.Audio;
using UnityEngine;

namespace SilkConnect.Combat;

// The native death receiver also records kills, writes progress and may recycle
// the actor. Replicas only invoke its FX emitter, with no corpse callbacks.
internal static class NativeDeathPresentation
{
    private static readonly AccessTools.FieldRef<HealthManager, EnemyDeathEffects> DeathEffects =
        AccessTools.FieldRefAccess<HealthManager, EnemyDeathEffects>("enemyDeathEffects");
    private static readonly Action<EnemyDeathEffects, GameObject?> Emit =
        AccessTools.MethodDelegate<Action<EnemyDeathEffects, GameObject?>>(AccessTools.Method(typeof(EnemyDeathEffects), "EmitEffects"));

    internal static void Install(Harmony harmony) => harmony.Patch(
        AccessTools.Method(typeof(EnemyDeathEffects), nameof(EnemyDeathEffects.ReceiveDeathEvent), new[]
        {
            typeof(float?), typeof(AttackTypes), typeof(NailElements), typeof(GameObject), typeof(float), typeof(bool),
            typeof(Action<Transform>), typeof(bool).MakeByRefType(), typeof(GameObject).MakeByRefType()
        }), transpiler: new HarmonyMethod(typeof(NativeDeathPresentation), nameof(ObserveEmitterCall)));

    private static IEnumerable<CodeInstruction> ObserveEmitterCall(IEnumerable<CodeInstruction> source)
    {
        var emit = AccessTools.Method(typeof(EnemyDeathEffects), "EmitEffects");
        int found = 0;
        foreach (var instruction in source)
        {
            if (instruction.Calls(emit))
            {
                found++;
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(NativeDeathPresentation), nameof(EmitLive));
            }
            yield return instruction;
        }
        if (found != 1) throw new InvalidOperationException("Unsupported native death emitter call.");
    }

    private static void EmitLive(EnemyDeathEffects effects, GameObject? corpse)
    {
        if (effects.GetComponent<HealthManager>() is { } health && health != null && DeathEffects(health) == effects)
        {
            CombatRuntime.ObserveDeathEffect(health, effects.SkipKillFreeze);
            BossOutcomeSync.ObserveAuthoritativeDeathEffects(effects, health);
        }
        Emit(effects, corpse);
    }

    internal static void Play(HealthManager target, Vector2 position, bool skipKillFreeze)
    {
        var effects = DeathEffects(target);
        if (effects == null) return;
        var prior = target.transform.position;
        bool skip = effects.SkipKillFreeze;
        try
        {
            target.transform.position = new Vector3(position.x, position.y, prior.z);
            effects.SkipKillFreeze = skipKillFreeze;
            Emit(effects, null);
        }
        finally
        {
            effects.SkipKillFreeze = skip;
            target.transform.position = prior;
        }
    }
    internal static void PlaySpinnerStagger(PlayMakerFSM machine, float x, float y)
    {
        var state = Array.Find(machine.FsmStates, item => item.Name == "Death Stagger F");
        if (state == null) return;
        var point = new Vector3(x, y, machine.transform.position.z);
        var health = machine.GetComponent<HealthManager>();
        if (health != null) Play(health, point, false);
        foreach (var action in state.Actions)
        {
            switch (action)
            {
                case CreateObject create when create.gameObject.Value is { } prefab && prefab != null && !prefab.scene.IsValid():
                    UnityEngine.Object.Instantiate(prefab, point, Quaternion.identity);
                    break;
                case PlayAudioEvent audio when audio.audioClip.Value is AudioClip clip:
                    var sound = new AudioEvent { Clip = clip, PitchMin = audio.pitchMin.Value,
                        PitchMax = audio.pitchMax.Value, Volume = audio.volume.Value };
                    sound.SpawnAndPlayOneShot(point, null);
                    break;
                case TransitionToAudioSnapshot transition when transition.snapshot.Value is AudioMixerSnapshot snapshot:
                    snapshot.TransitionTo(transition.transitionTime.Value);
                    break;
            }
        }
        GameCameras.instance?.cameraShakeFSM?.SendEvent("BigShake");
    }

}
#endif
