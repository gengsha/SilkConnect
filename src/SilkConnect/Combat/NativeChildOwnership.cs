#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace SilkConnect.Combat;

// Native effects such as Spinner's Aimer detach during Init. Their authored
// identity and simulation owner survive that parent change for this actor life.
// A registry contains only descendants observed before detachment; a target or
// Hero referenced by an action never becomes an owned child.
internal static class NativeChildOwnership
{
    private sealed class Graph
    {
        internal readonly Transform Root;
        internal readonly string RootPath;
        internal WorldCombat? Runtime;
        internal ulong OwnerId;
        internal uint OwnerLifecycle;
        internal readonly Dictionary<Transform, string> Paths = new();
        internal Graph(Transform root) { Root = root; RootPath = CombatSceneObjects.PathOf(root); }
    }
    private sealed class Link
    {
        internal readonly Graph Graph;
        internal Link(Graph graph) { Graph = graph; }
    }
    private static readonly ConditionalWeakTable<Transform, Graph> graphs = new();
    private static readonly ConditionalWeakTable<Transform, Link> links = new();
    private static readonly ConditionalWeakTable<Transform, string> detachedStagePaths = new();
    // These checkouts have their own WorldAux lifetime. They can be reparented
    // under a boss after Spawn; an Appear FSM is not part of the boss's layout.
    private sealed class EffectTemplate
    {
        internal readonly bool Disposable;
        internal EffectTemplate(GameObject source)
        {
            if (source.GetComponent<tk2dSpriteAnimator>() == null ||
                source.GetComponentInChildren<Collider2D>(true) != null ||
                source.GetComponentInChildren<Rigidbody2D>(true) != null) return;
            bool recycles = false;
            foreach (var script in source.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (script == null) return;
                if (script is PlayMakerFSM fsm)
                {
                    // Serialized prefab actions may not be initialized. Match the inspected
                    // lifecycle without running PlayMaker initialization on an asset.
                    if (fsm.FsmName != "Appear" || fsm.FsmStates is not { Length: 4 } states ||
                        !states.Select(state => state.Name).SequenceEqual(new[] { "Init", "Detect Y", "Play", "End" })) return;
                    continue;
                }
                string name = script.GetType().Name;
                if (name == "RecycleAfter2dtkAnimation") recycles = true;
                else if (name is not ("tk2dSprite" or "tk2dSpriteAnimator" or "BasicSpriteAnimator" or
                    "AutoRecycleSelf" or "EventRegister")) return;
            }
            Disposable = recycles;
        }
    }
    private static readonly ConditionalWeakTable<GameObject, EffectTemplate> templates = new();
    private static readonly ConditionalWeakTable<Transform, Transform> effects = new();
    internal static void ObserveCheckout(GameObject source, GameObject instance)
    {
        if (source == null || source.scene.IsValid() || !templates.GetValue(source, item => new EffectTemplate(item)).Disposable) return;
        var root = instance.transform;
        if (effects.TryGetValue(root, out _)) return;
        foreach (var node in root.GetComponentsInChildren<Transform>(true))
        {
            Unlink(node);
            effects.Remove(node);
            effects.Add(node, root);
        }
        WorldCombat.InvalidateDispatchCache();
    }
    internal static bool IsEffect(Transform child, Transform? owner = null) =>
        effects.TryGetValue(child, out var effect) && effect != null && effect != owner &&
        (effect == child || child.IsChildOf(effect));

    private static bool IsIndependentBoundary(Transform current) =>
        WorldCombat.IsBoundRoot(current) || current.GetComponent<HealthManager>() != null;
    internal static Transform? DetachedOwner(Transform child)
    {
        for (var current = child; current != null; current = current.parent)
        {
            if (links.TryGetValue(current, out var link) && IsDetached(child, link.Graph))
                return link.Graph.Root != null ? link.Graph.Root : null;
            if (IsIndependentBoundary(current)) return null;
        }
        return null;
    }
    internal static bool TryDetachedIdentity(Transform child, out WorldCombat runtime, out ulong ownerId, out uint lifecycle, out string rootPath, out string relative)
    {
        for (var current = child; current != null; current = current.parent)
        {
            if (links.TryGetValue(current, out var link) && IsDetached(child, link.Graph) && link.Graph.Runtime != null)
            {
                runtime = link.Graph.Runtime; ownerId = link.Graph.OwnerId; lifecycle = link.Graph.OwnerLifecycle;
                rootPath = link.Graph.RootPath; relative = link.Graph.Paths.TryGetValue(child, out var path) ? path : "";
                return true;
            }
            if (IsIndependentBoundary(current)) break;
        }
        runtime = null!; ownerId = 0; lifecycle = 0; rootPath = relative = ""; return false;
    }
    private static bool IsDetached(Transform child, Graph graph) =>
        graph.Root == null || child != graph.Root && !child.IsChildOf(graph.Root);
    internal static HealthManager? HealthOf(Transform child) =>
        (DetachedOwner(child) ?? child).GetComponentInParent<HealthManager>(true);
    internal static void BeforeParentChange(Transform child)
    {
        if (child == null || SpineFloaterVolley.IsSpine(child.name) || Room.RoomPlugin.Client?.IsConnected != true) return;
        // Preserve authored scene paths for pre-placed reward pickups (or their wrapper chunks)
        // before FlingSelf / SetParent(null) detaches them to scene root, even when there is no
        // ancestor HealthManager (e.g. Boss Scene Trobbio / Item Spawn / Item Chunk).
        if (child.parent != null && child.GetComponentInParent<HeroController>(true) == null)
        {
            if (child.GetComponentInChildren<CollectableItemPickup>(true) != null)
            {
                if (!detachedStagePaths.TryGetValue(child, out _))
                    detachedStagePaths.Add(child, CombatSceneObjects.PathOf(child));
                foreach (var pickup in child.GetComponentsInChildren<CollectableItemPickup>(true))
                {
                    if (pickup != null && !detachedStagePaths.TryGetValue(pickup.transform, out _))
                        detachedStagePaths.Add(pickup.transform, CombatSceneObjects.PathOf(pickup.transform));
                }
            }
        }
        Transform? owner = null;
        for (var current = child.parent; current != null; current = current.parent)
        {
            if (current.GetComponent<HeroController>() != null) return;
            if (current.GetComponent<HealthManager>() != null || WorldCombat.IsBoundRoot(current)) { owner = current; break; }
        }
        if (owner == null || WorldCombat.IsLocalBossNode(child) || NativeCorpseParts.Branches(owner)?.Contains(child) == true) return;
        Register(owner, child);
        WorldCombat.InvalidateDispatchCache();
    }
    internal static string AuthoredStagePathOf(Transform child)
    {
        if (child != null && detachedStagePaths.TryGetValue(child, out string? saved) && !string.IsNullOrEmpty(saved))
            return saved;
        return child != null ? PathOf(child) : "";
    }
    internal static void ObserveTree(Transform root)
    {
        if (root == null || Room.RoomPlugin.Client?.IsConnected != true) return;
        // Seed identities when an actor is admitted, including inactive authored
        // children that may detach later without a managed parent-change call.
        Register(root, root);
    }
    private static void Register(Transform root, Transform child)
    {
        using var paths = TransformPath.ReadSnapshot();
        if (!graphs.TryGetValue(root, out var graph)) graphs.Add(root, graph = new Graph(root));
        if (WorldCombat.TryGetBoundIdentity(root.gameObject, out var runtime, out var ownerId, out var lifecycle))
        { graph.Runtime = runtime; graph.OwnerId = ownerId; graph.OwnerLifecycle = lifecycle; }
        string origin = graph.RootPath;
        bool floater = SpineFloaterVolley.IsFloater(root.name);
        var corpses = NativeCorpseParts.Branches(root);
        foreach (var item in child.GetComponentsInChildren<Transform>(true))
        {
            if (corpses?.Contains(item) == true || IsEffect(item, root)) continue;
            // Independent nested enemies/projectiles keep their own stream.
            bool nested = false;
            for (var current = item; current != root && current != null; current = current.parent)
                if ((current.GetComponent<HealthManager>() is { } health && !WorldCombat.IsActorHealthForRoot(root, health)) ||
                    WorldCombat.IsBoundRoot(current) || floater && SpineFloaterVolley.IsSpine(current.name)) { nested = true; break; }
            if (nested) continue;
            if (links.TryGetValue(item, out var previous))
            {
                if (ReferenceEquals(previous.Graph, graph)) continue;
                previous.Graph.Paths.Remove(item); links.Remove(item);
            }
            string path = TransformPath.PathOf(item);
            if (!path.StartsWith(origin + "/", StringComparison.Ordinal)) continue;
            graph.Paths[item] = path.Substring(origin.Length + 1);
            links.Add(item, new Link(graph));
        }
    }
    internal static IEnumerable<Transform> Nodes(Transform root)
    {
        var seen = new HashSet<Transform>();
        bool floater = SpineFloaterVolley.IsFloater(root.name);
        var corpses = NativeCorpseParts.Branches(root);
        foreach (var item in root.GetComponentsInChildren<Transform>(true))
            if (corpses?.Contains(item) != true && !IsEffect(item, root) && (!floater || !IsLocalSpinePart(item, root)) && seen.Add(item)) yield return item;
        if (!graphs.TryGetValue(root, out var graph)) yield break;
        foreach (var item in graph.Paths.Keys.ToArray())
        {
            if (item == null) { graph.Paths.Remove(item!); continue; }
            if (corpses?.Contains(item) == true || IsEffect(item, root) || !seen.Add(item)) continue;
            yield return item;
            foreach (var child in item.GetComponentsInChildren<Transform>(true))
            {
                if (child == item || corpses?.Contains(child) == true || IsEffect(child, root) || !seen.Add(child)) continue;
                bool nested = false;
                for (var current = child; current != item && current != null; current = current.parent)
                    if ((current.GetComponent<HealthManager>() is { } health && !WorldCombat.IsActorHealthForRoot(root, health)) ||
                        WorldCombat.IsBoundRoot(current) || floater && SpineFloaterVolley.IsSpine(current.name))
                    { nested = true; break; }
                if (!nested) yield return child;
            }
        }
    }
    internal static bool IsLocalSpinePart(Transform child, Transform? root = null)
    {
        for (var current = child; current != null && current != root; current = current.parent)
            if (SpineFloaterVolley.IsSpine(current.name)) return true;
        return false;
    }

    // Attack contacts below an independently synchronized actor may be discarded
    // at promotion. They are not authority checkpoints of their own.
    internal static bool IsTransient(Transform root, Transform child)
    {
        if (child == root) return false;
        for (var current = child; current != null && current != root; current = current.parent)
        {
            if ((current.GetComponent<HealthManager>() is { } health && !WorldCombat.IsActorHealthForRoot(root, health)) ||
                    WorldCombat.IsBoundRoot(current)) return false;
            // The persistent launcher's checkpoint owns the current damage window;
            // releasing it must not deactivate all of its authored slots.
            if (current.GetComponent<DamageHero>() != null) return !WorldCombat.IsAttackGroup(root);
        }
        return false;
    }
    internal static bool IsTransient(Transform child) => HealthOf(child) is { } health && IsTransient(health.transform, child);
    internal static string Relative(Transform root, Transform child)
    {
        if (root == child) return "";
        if (graphs.TryGetValue(root, out var graph))
            for (var current = child; current != null; current = current.parent)
                if (graph.Paths.TryGetValue(current, out var prefix))
                    return current == child ? prefix : prefix + "/" + TransformPath.PathOf(child).Substring(TransformPath.PathOf(current).Length + 1);
        string origin = TransformPath.PathOf(root), path = TransformPath.PathOf(child);
        if (!path.StartsWith(origin + "/", StringComparison.Ordinal)) throw new InvalidOperationException("Unowned detached native child: " + path);
        return path.Substring(origin.Length + 1);
    }
    internal static string PathOf(Transform child)
    {
        var root = DetachedOwner(child);
        if (root != null) return CombatSceneObjects.PathOf(root) + "/" + Relative(root, child);
        if (TryDetachedIdentity(child, out _, out _, out _, out var rootPath, out var relative))
            return rootPath + (relative.Length == 0 ? "" : "/" + relative);
        return CombatSceneObjects.PathOf(child);
    }
    internal static void AddAliases(Transform root, Dictionary<string, GameObject> objects)
    {
        foreach (var child in Nodes(root)) objects[PathOf(child)] = child.gameObject;
    }
    internal static void Unlink(Transform child)
    {
        if (!links.TryGetValue(child, out var link)) return;
        link.Graph.Paths.Remove(child);
        links.Remove(child);
    }
    internal static void Forget(Transform root)
    {
        if (!graphs.TryGetValue(root, out var graph)) return;
        foreach (var child in graph.Paths.Keys)
            if (links.TryGetValue(child, out var link) && ReferenceEquals(link.Graph, graph)) links.Remove(child);
        graphs.Remove(root);
    }
}
#endif
