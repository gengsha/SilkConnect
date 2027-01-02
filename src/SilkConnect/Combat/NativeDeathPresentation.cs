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

// The killing blow selects alternate bodies and elemental burns. The native
// launcher has already rolled its arc; carry that velocity, not a second roll.
internal readonly struct DeathCue
{
    private readonly bool skipFreeze, hasBody;
    private readonly float? direction;
    private readonly AttackTypes attack;
    private readonly NailElements elements;
    private readonly Vector2 velocity;

    internal DeathCue(bool skipFreeze, GameObject? body, float? direction, AttackTypes attack, NailElements elements)
    {
        this.skipFreeze = skipFreeze;
        hasBody = body != null;
        this.direction = direction;
        this.attack = attack;
        this.elements = elements;
        velocity = body != null && body.TryGetComponent<Rigidbody2D>(out var rb) ? rb.linearVelocity : Vector2.zero;
    }

    internal void Write(CombatPacket packet, HealthManager target)
    {
        packet.FirstHit = skipFreeze;
        packet.HasDeathCorpse = hasBody;
        packet.Facing = target.transform.localScale.x < 0f ? -1f : 1f;
        packet.Direction = direction ?? (packet.Facing < 0f ? 180f : 0f);
        packet.AttackType = (int)attack;
        packet.SpecialType = (int)elements;
        packet.VelocityX = velocity.x;
        packet.VelocityY = velocity.y;
    }
}

// ReceiveDeathEvent also records kills, writes progress and recycles the actor.
// Replicas use only the native presentation steps, never the death receiver.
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
    private static readonly Func<EnemyDeathEffects, AttackTypes, GameObject> PreloadedBody =
        AccessTools.MethodDelegate<Func<EnemyDeathEffects, AttackTypes, GameObject>>(AccessTools.Method(typeof(EnemyDeathEffects), "GetInstantiatedCorpse"));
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
        harmony.Patch(AccessTools.DeclaredMethod(typeof(EnemyDeathEffects), "InitInstantiatedCorpse"),
            postfix: new HarmonyMethod(typeof(NativeCorpseParts), nameof(NativeCorpseParts.Prewarmed)));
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
                yield return new CodeInstruction(OpCodes.Ldarg_1); // direction
                yield return new CodeInstruction(OpCodes.Ldarg_2); // attack
                yield return new CodeInstruction(OpCodes.Ldarg_3); // nail elements
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(NativeDeathPresentation), nameof(EmitLive));
            }
            yield return instruction;
        }
        if (found != 1) throw new InvalidOperationException("Unsupported native death emitter call.");
    }

    private static void EmitLive(EnemyDeathEffects effects, GameObject? corpse, float? direction, AttackTypes attack, NailElements elements)
    {
        if (effects.GetComponent<HealthManager>() is { } health && health != null && DeathEffects(health) == effects)
        {
            CombatRuntime.ObserveDeathEffect(health, new DeathCue(effects.SkipKillFreeze, corpse, direction, attack, elements));
            if (corpse != null && NativeCorpseParts.Branches(health.transform)?.Contains(corpse.transform) == true)
                WorldCombat.ObserveCorpseEnemies(health, effects.CorpsePrefab, corpse);
            BossOutcomeSync.ObserveAuthoritativeDeathEffects(effects, health, corpse);
            ObserveLanding(health, effects, corpse);
        }
        Emit(effects, corpse);
    }

    private static readonly System.Reflection.FieldInfo? Explodes = AccessTools.Field(typeof(CorpseRegular), "explodeOnLand");
    private static void ObserveLanding(HealthManager health, EnemyDeathEffects effects, GameObject? corpse)
    {
        if (corpse == null || !corpse.activeInHierarchy || health.hasSpecialDeath || Room.RoomPlugin.Client?.IsConnected != true ||
            !corpse.TryGetComponent<CorpseRegular>(out var regular) || Explodes?.GetValue(regular) is not true ||
            effects.CorpsePrefab is not { } source || source == null || corpse.name != source.name + "(Clone)" ||
            !NativeCorpseParts.IsVisual(source) || corpse.GetComponentInChildren<HealthManager>(true) != null ||
            corpse.GetComponentInChildren<CorpseItems>(true) != null || corpse.GetComponentInChildren<CollectableItemPickup>(true) != null ||
            !corpse.TryGetComponent<tk2dSpriteAnimator>(out var animator) || !corpse.TryGetComponent<MeshRenderer>(out var mesh)) return;
        // Running on the corpse cancels the watch on pool return (SetActive(false)).
        regular.StartCoroutine(WatchLanding(animator, mesh));
    }

    private static System.Collections.IEnumerator WatchLanding(tk2dSpriteAnimator animator, MeshRenderer mesh)
    {
        int scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
        float until = Time.time + 5f;
        while (animator != null && mesh != null && Time.time < until && animator.CurrentClip?.name != "Death Land") yield return null;
        if (animator == null || animator.CurrentClip is not { name: "Death Land", wrapMode: tk2dSpriteAnimationClip.WrapMode.Once } clip ||
            clip.frames == null || clip.frames.Length == 0) yield break;
        uint play = ReplicaPresentation.PlaybackSerial(animator);
        float elapsed = 0f;
        while (animator != null && mesh != null && mesh.enabled && animator.CurrentClip == clip &&
            ReplicaPresentation.PlaybackSerial(animator) == play && Room.RoomPlugin.Client?.IsConnected == true &&
            UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle == scene && Time.time < until + 5f)
        {
            if (!animator.Paused && !tk2dSpriteAnimator.g_Paused) elapsed += Time.deltaTime;
            float fps = animator.ClipFps > 0f ? animator.ClipFps : clip.fps;
            if (CorpseRules.StalledLanding(elapsed, clip.frames.Length, fps))
            {
                // Match only the renderer step in DoLandEffects. Do not rerun the
                // explosion, touch physics, recycle the object or roll rewards.
                mesh.enabled = false;
                Debug.LogWarning($"[world-combat] corpse.landing-stalled body={mesh.name} instance={mesh.GetInstanceID()} play={play} elapsed={elapsed:F2}");
                yield break;
            }
            yield return null;
        }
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

    internal static GameObject? PlayBody(HealthManager target, CombatPacket packet)
    {
        if (!packet.HasDeathCorpse || target.hasSpecialDeath || target.TryGetComponent<RespawnEnemyInScene>(out _) ||
            !Enum.IsDefined(typeof(AttackTypes), packet.AttackType) || !Enum.IsDefined(typeof(NailElements), packet.SpecialType) ||
            !(Math.Abs(packet.Direction) <= 3600f) || DeathEffects(target) is not { } effects || effects == null) return null;
        var attack = (AttackTypes)packet.AttackType;
        if (effects.IsCorpseRecyclable)
        {
            var prefab = effects.CorpsePrefab;
            if (prefab == null || !NativeCorpseParts.IsVisual(prefab) || prefab.GetComponentInChildren<HealthManager>(true) != null) return null;
        }
        else
        {
            var body = PreloadedBody(effects, attack);
            if (body == null || body.activeSelf || !body.transform.IsChildOf(target.transform) ||
                NativeCorpseParts.Branches(target.transform)?.Contains(body.transform) != true) return null;
            // Keep the visual parent and its original animation. Children with HP
            // arrive independently via WorldPublish, including for late joiners.
            foreach (var child in body.GetComponentsInChildren<HealthManager>(true)) child.gameObject.SetActive(false);
        }
        var prior = effects.transform.position;
        var scale = effects.transform.localScale;
        try
        {
            var point = new Vector3(packet.X, packet.Y, prior.z);
            effects.transform.position = point;
            effects.transform.localScale = new Vector3(Mathf.Abs(scale.x) * packet.Facing, scale.y, scale.z);
            var corpse = EmitNativeCorpse(effects, packet.Direction, 1f, attack, (NailElements)packet.SpecialType, null, null, out _);
            if (corpse == null) return null;
            if (corpse.TryGetComponent<Rigidbody2D>(out var body) && body.bodyType == RigidbodyType2D.Dynamic)
                body.linearVelocity = new Vector2(packet.VelocityX, packet.VelocityY);
            Play(effects, point, packet.FirstHit, corpse);
            ObserveLanding(target, effects, corpse);
            return corpse;
        }
        finally
        {
            effects.transform.localScale = scale;
            effects.transform.position = prior;
        }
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
