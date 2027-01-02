#if WITH_SSMP
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace SilkConnect.Combat;

// EnemyDeathEffects pre-instantiates inactive bodies under the living actor. They
// must not inherit its kinematic lease, frozen animator or detached FSM ownership.
internal static class NativeCorpseParts
{
    private static readonly ConditionalWeakTable<Transform, HashSet<Transform>> branches = new();
    private static readonly ConditionalWeakTable<HealthManager, GameObject> offspring = new();
    internal static HashSet<Transform>? Branches(Transform owner) => branches.TryGetValue(owner, out var parts) ? parts : null;
    internal static bool PreloadedEnemy(HealthManager health) => offspring.TryGetValue(health, out var body) &&
        body != null && health.transform.IsChildOf(body.transform);

    internal static void Prewarmed(EnemyDeathEffects __instance, GameObject __0)
    {
        if (__0 == null) return;
        // Even scripted endings can contain HealthManagers (e.g. an aftermath
        // NPC). They are not authored enemies under either of the body's paths.
        var children = __0.GetComponentsInChildren<HealthManager>(true);
        foreach (var child in children)
        {
            offspring.Remove(child);
            offspring.Add(child, __0);
        }
        if (!__instance.TryGetComponent<HealthManager>(out var owner) || owner.hasSpecialDeath) return;
        // DoFullInit adds runtime helpers to the clone. Classify the serialized
        // template, not those helpers. Alternate bodies must pass independently.
        var prefab = __instance.CorpsePrefab;
        var source = prefab != null && __0.name == prefab.name + "(Clone)" ? prefab : __0;
        if (!IsVisual(source)) return;
        if (children.Length != 0 && source == prefab) WorldCombat.IndexCorpseEnemies(source);
        var parts = branches.GetOrCreateValue(owner.transform);
        foreach (var node in __0.GetComponentsInChildren<Transform>(true))
        {
            parts.Add(node);
            NativeChildOwnership.Unlink(node);
        }
        WorldCombat.InvalidateDispatchCache();
    }

    private sealed class Template
    {
        internal readonly bool Visual;
        internal Template(GameObject body) => Visual = Inspect(body);
    }
    private static readonly ConditionalWeakTable<GameObject, Template> templates = new();
    internal static bool IsVisual(GameObject body) => body.scene.IsValid() ? Inspect(body) :
        templates.GetValue(body, source => new Template(source)).Visual;

    private static bool Inspect(GameObject body)
    {
        if (body.TryGetComponent<HealthManager>(out _)) return false;
        // Some small enemies have only a Mecanim splat and a child sprite.
        bool visual = body.TryGetComponent<Animator>(out _) && body.GetComponentInChildren<SpriteRenderer>(true) != null;
        foreach (var script in body.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (script == null) return false;
            // A nested enemy is a separate authority-owned actor. Its scripts
            // will never run as part of the local body.
            if (script.GetComponentInParent<HealthManager>(true) is { } health && health.transform.IsChildOf(body.transform)) continue;
            if (script is PlayMakerFSM fsm)
            {
                if (!CorpseRules.VisualMachine(fsm.FsmName)) return false;
                visual |= fsm.FsmName == "corpse_chunk_flinger";
                continue;
            }
            string name = script.GetType().Name;
            if (!CorpseRules.VisualScript(name)) return false;
            visual |= name is "CorpseRegular" or "ActiveCorpse" or "CorpseChunker" or "FlingChildrenOnStart" or "DeactivateAfter2dtkAnimation";
        }
        return visual;
    }
}
#endif
