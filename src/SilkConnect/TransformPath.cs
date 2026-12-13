using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

internal static class TransformPath
{
    // A snapshot is deliberately bounded to one synchronous, read-only capture.
    // Root and sibling indices must never be cached across native reparenting.
    private sealed class Snapshot
    {
        private readonly Dictionary<Transform, string> paths = new();
        private readonly Dictionary<Transform, string> frames = new();
        private readonly HashSet<Transform> parents = new();
        private readonly HashSet<int> scenes = new();
        internal string PathOf(Transform node)
        {
            if (paths.TryGetValue(node, out var path)) return path;
            var parent = node.parent;
            if (parent != null)
            {
                if (parents.Add(parent))
                {
                    var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (int index = 0; index < parent.childCount; index++)
                    {
                        var child = parent.GetChild(index); string name = child.name;
                        counts.TryGetValue(name, out int occurrence); counts[name] = occurrence + 1;
                        frames[child] = $"{name}[{occurrence}]";
                    }
                }
                return paths[node] = PathOf(parent) + "/" + frames[node];
            }
            var scene = node.gameObject.scene;
            if (scene.IsValid() && scenes.Add(scene.handle))
            {
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var root in scene.GetRootGameObjects())
                {
                    string name = root.name; counts.TryGetValue(name, out int occurrence); counts[name] = occurrence + 1;
                    frames[root.transform] = $"{name}[{occurrence}]";
                }
            }
            return paths[node] = frames.TryGetValue(node, out var frame) ? frame : node.name + "[0]";
        }
    }
    private static Snapshot? snapshot;
    internal readonly struct ReadScope : IDisposable
    {
        private readonly Snapshot? previous;
        internal ReadScope(bool begin) { previous = snapshot; snapshot ??= new Snapshot(); }
        public void Dispose() { snapshot = previous; }
    }
    internal static ReadScope ReadSnapshot() => new(true);
    // Resolve the indexed authored path inside one known scene root. Never use
    // Transform.Find: duplicate sibling names are part of the wire identity.
    internal static Transform? Find(Transform root, string path)
    {
        var cursor = new IndexedPath(path.AsSpan());
        if (!cursor.Read() || !cursor.SameName(root.name) || !cursor.Segment.SequenceEqual(PathOf(root).AsSpan())) return null;
        return FindChildren(root, cursor);
    }

    // Synchronous Unity main-thread reads only. Never retain roots across a reparent.
    private static readonly List<GameObject> lookupRoots = new();
    internal static Transform? FindInScene(Scene scene, ReadOnlySpan<char> path) => FindInScene(scene, path, out _);
    internal static Transform? FindInScene(Scene scene, ReadOnlySpan<char> path, out bool foundRoot)
    {
        foundRoot = false;
        var cursor = new IndexedPath(path);
        if (!cursor.Read()) return null;
        try
        {
            scene.GetRootGameObjects(lookupRoots);
            foreach (var root in lookupRoots)
            {
                if (root == null || !cursor.MatchNext(root.name)) continue;
                foundRoot = true;
                return FindChildren(root.transform, cursor);
            }
            return null;
        }
        finally { lookupRoots.Clear(); }
    }

    private static Transform? FindChildren(Transform current, IndexedPath cursor)
    {
        while (cursor.HasNext)
        {
            if (!cursor.Read()) return null;
            Transform? next = null;
            int count = current.childCount;
            for (int child = 0; child < count; child++)
            {
                var candidate = current.GetChild(child);
                if (cursor.MatchNext(candidate.name)) { next = candidate; break; }
            }
            if (next == null) return null;
            current = next;
        }
        return current;
    }
    internal static string PathOf(Transform transform)
    {
        if (snapshot != null) return snapshot.PathOf(transform);
        var frames = new Stack<string>();
        for (Transform? node = transform; node != null; node = node.parent)
        {
            int occurrence = 0;
            string name = node.name;
            var parent = node.parent;
            if (parent != null)
            {
                int sibling = node.GetSiblingIndex();
                for (int index = 0; index < sibling; index++)
                    if (parent.GetChild(index).name == name) occurrence++;
            }
            else if (node.gameObject.scene.IsValid())
            {
                foreach (var root in node.gameObject.scene.GetRootGameObjects())
                {
                    if (root == node.gameObject) break;
                    if (root.name == name) occurrence++;
                }
            }
            frames.Push($"{name}[{occurrence}]");
        }
        return string.Join("/", frames);
    }
}
