using System;
using System.Collections.Generic;
using UnityEngine;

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
        var parts = path.Split('/');
        if (parts.Length == 0 || PathOf(root) != parts[0]) return null;
        var current = root;
        for (int i = 1; i < parts.Length; i++)
        {
            string part = parts[i]; int bracket = part.LastIndexOf('[');
            if (bracket < 0 || !part.EndsWith("]", System.StringComparison.Ordinal) ||
                !int.TryParse(part.Substring(bracket + 1, part.Length - bracket - 2), out int occurrence) || occurrence < 0) return null;
            string name = part.Substring(0, bracket); Transform? next = null;
            for (int child = 0; child < current.childCount; child++)
            {
                var candidate = current.GetChild(child);
                if (candidate.name == name && occurrence-- == 0) { next = candidate; break; }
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
            var parent = node.parent;
            if (parent != null)
            {
                for (int index = 0; index < node.GetSiblingIndex(); index++)
                    if (parent.GetChild(index).name == node.name) occurrence++;
            }
            else if (node.gameObject.scene.IsValid())
            {
                foreach (var root in node.gameObject.scene.GetRootGameObjects())
                {
                    if (root == node.gameObject) break;
                    if (root.name == node.name) occurrence++;
                }
            }
            frames.Push($"{node.name}[{occurrence}]");
        }
        return string.Join("/", frames);
    }
}
