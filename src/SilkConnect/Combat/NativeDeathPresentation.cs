#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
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

    private delegate GameObject EmitCorpse(EnemyDeathEffects effects, float? direction, float flingMultiplier,
        AttackTypes attack, NailElements elements, GameObject? attacker, Action<Transform>? onBegin, out bool didBegin);
    private static readonly EmitCorpse EmitNativeCorpse =
        AccessTools.MethodDelegate<EmitCorpse>(AccessTools.Method(typeof(EnemyDeathEffects), "EmitCorpse"));
    private static readonly HashSet<string> LocalQuestCorpsePrefabs = new(StringComparer.Ordinal)
    {
        "Corpse Pilgrim 01", "Corpse Pilgrim 02", "Corpse Pilgrim 03", "Corpse Pilgrim 04",
        "Corpse Pilgrim Fly", "Corpse Pilgrim BellThrower", "Corpse Pilgrim BellThrower Fly",
        "Corpse Pilgrim StaffWielder", "Corpse Pilgrim Hiker", "Corpse Rosary Pilgrim New"
    };
    private static ConditionalWeakTable<CreateObject, GameObject> localFinalHits = new();

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(EnemyDeathEffects), nameof(EnemyDeathEffects.ReceiveDeathEvent), new[]
        {
            typeof(float?), typeof(AttackTypes), typeof(NailElements), typeof(GameObject), typeof(float), typeof(bool),
            typeof(Action<Transform>), typeof(bool).MakeByRefType(), typeof(GameObject).MakeByRefType()
        }), transpiler: new HarmonyMethod(typeof(NativeDeathPresentation), nameof(ObserveEmitterCall)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(CreateObject), nameof(CreateObject.OnEnter)),
            prefix: new HarmonyMethod(typeof(NativeDeathPresentation), nameof(ReuseLocalFinalHit)),
            postfix: new HarmonyMethod(typeof(NativeDeathPresentation), nameof(ObserveAuthoredFinalHit)));
    }

    private static void ObserveAuthoredFinalHit(CreateObject __instance, bool __runOriginal)
    {
        if (!__runOriginal || __instance.State.Name != "Death Stagger" ||
            __instance.gameObject.Value is not { } prefab || prefab == null || prefab.name != "Boss Death FinalHit" ||
            __instance.storeObject.Value is not { } effect || effect == null) return;
        BossCueSync.TryPublishCogDeathEffect(__instance.Owner, effect);
    }

    internal static void ResetLocalFinalHits() => localFinalHits = new();

    internal static GameObject? PlayLocalFinalHit(GameObject corpse, float? floorY)
    {
        var actions = corpse.GetComponents<PlayMakerFSM>()
            .Where(machine => machine.FsmName is "Death" or "Control")
            .SelectMany(machine => machine.FsmStates)
            .Where(state => state.Name == "Stagger")
            .SelectMany(state => state.Actions.OfType<CreateObject>())
            .Where(action => action.Enabled && action.gameObject?.Value is { } prefab && prefab != null && prefab.name == "Boss Death FinalHit")
            .Take(2).ToArray();
        if (actions.Length != 1) return null;
        var create = actions[0];
        // The early burst can resolve the corpse's Self variable before GetOwner runs.
        var spawnPoint = create.spawnPoint?.Value;
        if (spawnPoint == null)
        {
            if (create.spawnPoint?.Name != "Self") return null;
            spawnPoint = corpse;
        }
        if (create.position is { IsNone: false, UseVariable: true } || create.rotation is { IsNone: false, UseVariable: true })
            return null;
        var origin = spawnPoint.transform.position + (create.position is { IsNone: false } offset ? offset.Value : Vector3.zero);
        if (floorY.HasValue) origin.y = Mathf.Max(origin.y, floorY.Value);
        var rotation = create.rotation is { IsNone: false } angles ? Quaternion.Euler(angles.Value) : spawnPoint.transform.rotation;
        var burst = UnityEngine.Object.Instantiate(create.gameObject.Value, origin, rotation);
        if (burst == null) return null;
        localFinalHits.Remove(create);
        localFinalHits.Add(create, burst);
        return burst;
    }

    private static bool ReuseLocalFinalHit(CreateObject __instance)
    {
        if (!localFinalHits.TryGetValue(__instance, out var burst)) return true;
        localFinalHits.Remove(__instance);
        __instance.storeObject.Value = burst;
        __instance.Finish();
        return false;
    }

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
            BossOutcomeSync.ObserveAuthoritativeDeathEffects(effects, health, corpse);
        }
        Emit(effects, corpse);
    }

    internal static bool PlayLocalQuestCorpse(HealthManager target, Vector2 position)
    {
        if (target.hasSpecialDeath || target.HasClearedItemDrops || DeathEffects(target) is not { } effects || effects == null ||
            effects.CorpsePrefab is not { } prefab || prefab == null || !LocalQuestCorpsePrefabs.Contains(prefab.name) ||
            !prefab.TryGetComponent<CorpseItems>(out _)) return false;
        // WorldDeathEffect already identifies one live death. Spawn only the corpse so its
        // native pickup rolls and awards against this save without replaying enemy death.
        var prior = effects.transform.position;
        try
        {
            effects.transform.position = new Vector3(position.x, position.y, prior.z);
            return EmitNativeCorpse(effects, null, 1f, AttackTypes.Nail, default, null, null, out _) != null;
        }
        finally { effects.transform.position = prior; }
    }

    internal static bool PlayCarmelitaWaveDeath(HealthManager target, Vector2 position, bool skipKillFreeze)
    {
        if (DeathEffects(target) is not { } effects || effects == null || effects.CorpsePrefab is not { } prefab || prefab == null ||
            prefab.name is not ("Corpse Bone Hunter TransientAllPieces" or "Corpse Bone Hunter Fly TransientAllPieces" or
                "Corpse Bone Hunter Child TransientAllPieces" or "Corpse Bone Hunter Fly Chief")) return false;

        // These authored corpses contain the falling body and chunks, with no pickup or progress actions.
        // EmitCorpse supplies the native setup and fling without invoking ReceiveDeathEvent.
        var prior = effects.transform.position;
        try
        {
            var point = new Vector3(position.x, position.y, prior.z);
            effects.transform.position = point;
            float direction = target.transform.localScale.x < 0f ? 180f : 0f;
            var corpse = EmitNativeCorpse(effects, direction, 1f, AttackTypes.Nail, default, null, null, out _);
            if (corpse == null) return false;
            Play(effects, point, skipKillFreeze, corpse);
            return true;
        }
        finally { effects.transform.position = prior; }
    }

    internal static void Play(HealthManager target, Vector2 position, bool skipKillFreeze)
    {
        var effects = DeathEffects(target);
        if (effects != null) Play(effects, new Vector3(position.x, position.y, target.transform.position.z), skipKillFreeze, null);
    }

    internal static void Play(EnemyDeathEffects effects, Vector3 position, bool skipKillFreeze, GameObject? corpse)
    {
        var prior = effects.transform.position;
        bool skip = effects.SkipKillFreeze;
        try
        {
            effects.transform.position = position;
            effects.SkipKillFreeze = skipKillFreeze;
            Emit(effects, corpse);
        }
        finally
        {
            effects.SkipKillFreeze = skip;
            effects.transform.position = prior;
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
