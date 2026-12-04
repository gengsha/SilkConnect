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
        internal readonly Dictionary<Transform, string> Paths = new();
        internal Graph(Transform root) { Root = root; }
    }
    private sealed class Link
    {
        internal readonly Graph Graph;
        internal Link(Graph graph) { Graph = graph; }
    }
    private static readonly ConditionalWeakTable<Transform, Graph> graphs = new();
    private static readonly ConditionalWeakTable<Transform, Link> links = new();
    internal static Transform? DetachedOwner(Transform child)
    {
        for (var current = child; current != null; current = current.parent)
            if (links.TryGetValue(current, out var link) && link.Graph.Root != null &&
                child != link.Graph.Root && !child.IsChildOf(link.Graph.Root)) return link.Graph.Root;
        return null;
    }
    internal static HealthManager? HealthOf(Transform child) =>
        (DetachedOwner(child) ?? child).GetComponentInParent<HealthManager>(true);
    internal static void BeforeParentChange(Transform child)
    {
        if (child == null || Room.RoomPlugin.Client?.IsConnected != true) return;
        Transform? owner = null;
        for (var current = child.parent; current != null; current = current.parent)
        {
            if (current.GetComponent<HeroController>() != null) return;
            if (current.GetComponent<HealthManager>() != null || WorldCombat.IsBoundRoot(current)) { owner = current; break; }
        }
        if (owner == null || WorldCombat.IsLocalBossNode(child)) return;
        Register(owner, child);
    }
    private static void Register(Transform root, Transform child)
    {
        if (!graphs.TryGetValue(root, out var graph)) graphs.Add(root, graph = new Graph(root));
        string origin = TransformPath.PathOf(root);
        foreach (var item in child.GetComponentsInChildren<Transform>(true))
        {
            // Independent nested enemies/projectiles keep their own stream.
            bool nested = false;
            for (var current = item; current != root && current != null; current = current.parent)
                if (current.GetComponent<HealthManager>() != null || WorldCombat.IsBoundRoot(current)) { nested = true; break; }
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
        foreach (var item in root.GetComponentsInChildren<Transform>(true))
            if (seen.Add(item)) yield return item;
        if (!graphs.TryGetValue(root, out var graph)) yield break;
        foreach (var item in graph.Paths.Keys.ToArray())
        {
            if (item == null) { graph.Paths.Remove(item!); continue; }
            if (!seen.Add(item)) continue;
            yield return item;
            foreach (var child in item.GetComponentsInChildren<Transform>(true))
                if (seen.Add(child)) yield return child;
        }
    }
    // Attack contacts below an independently synchronized actor may be discarded
    // at promotion. They are not authority checkpoints of their own.
    internal static bool IsTransient(Transform root, Transform child)
    {
        if (child == root) return false;
        for (var current = child; current != null && current != root; current = current.parent)
        {
            if (current.GetComponent<HealthManager>() != null || WorldCombat.IsBoundRoot(current)) return false;
            if (current.GetComponent<DamageHero>() != null) return true;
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
        return root == null ? CombatSceneObjects.PathOf(child) : CombatSceneObjects.PathOf(root) + "/" + Relative(root, child);
    }
    internal static void AddAliases(Transform root, Dictionary<string, GameObject> objects)
    {
        foreach (var child in Nodes(root)) objects[PathOf(child)] = child.gameObject;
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
