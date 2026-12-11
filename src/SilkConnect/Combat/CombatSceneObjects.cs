#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

// Authored Boss loaders keep their actors in additive scenes. Follow only the
// selected scene's explicit loader references, including nested loaders.
internal static class CombatSceneObjects
{
    private static readonly Dictionary<Type, FieldInfo[]> loaders = new();
    private static readonly List<Scene> cachedScenes = new();
    private static readonly List<GameObject> rootBuffer = new();
    private static readonly List<MonoBehaviour> behaviourBuffer = new();
    private static int cachedActiveHandle;
    private static int cachedSceneCount;
    private static float nextAdditiveRescan;

    private static Scene[] ResolveScenes()
    {
        var active = SceneManager.GetActiveScene();
        int sceneCount = SceneManager.sceneCount;
        bool stale = active.handle != cachedActiveHandle || sceneCount != cachedSceneCount || cachedScenes.Count == 0;
        if (!stale && sceneCount > cachedScenes.Count && Time.unscaledTime >= nextAdditiveRescan)
            stale = true;
        if (!stale)
        {
            for (int i = 0; i < cachedScenes.Count; i++)
                if (!cachedScenes[i].IsValid() || !cachedScenes[i].isLoaded) { stale = true; break; }
        }
        if (stale)
        {
            cachedActiveHandle = active.handle;
            cachedSceneCount = sceneCount;
            nextAdditiveRescan = Time.unscaledTime + 2f;
            cachedScenes.Clear();
            var queued = new Queue<Scene>();
            var seen = new HashSet<int>();
            queued.Enqueue(active);
            while (queued.Count != 0)
            {
                var scene = queued.Dequeue();
                if (!scene.IsValid() || !scene.isLoaded || !seen.Add(scene.handle)) continue;
                cachedScenes.Add(scene);
                if (sceneCount <= 1) continue;
                rootBuffer.Clear();
                scene.GetRootGameObjects(rootBuffer);
                for (int r = 0; r < rootBuffer.Count; r++)
                {
                    var root = rootBuffer[r];
                    if (root == null) continue;
                    behaviourBuffer.Clear();
                    root.GetComponentsInChildren(true, behaviourBuffer);
                    for (int b = 0; b < behaviourBuffer.Count; b++)
                    {
                        var component = behaviourBuffer[b];
                        if (component == null) continue;
                        var type = component.GetType();
                        if (type.Assembly != typeof(HealthManager).Assembly) continue;
                        if (!loaders.TryGetValue(type, out var fields))
                        {
                            var matches = new List<FieldInfo>();
                            foreach (string name in new[] { "sceneNameToLoad", "altSceneNameToLoad" })
                            {
                                var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                                if (field?.FieldType == typeof(string)) matches.Add(field);
                            }
                            loaders[type] = fields = matches.ToArray();
                        }
                        for (int f = 0; f < fields.Length; f++)
                            if (fields[f].GetValue(component) is string name && name.Length != 0)
                                queued.Enqueue(SceneManager.GetSceneByName(name));
                    }
                }
                behaviourBuffer.Clear();
                rootBuffer.Clear();
            }
        }
        return cachedScenes.ToArray();
    }

    internal static IEnumerable<GameObject> Roots()
    {
        var scenes = ResolveScenes();
        for (int s = 0; s < scenes.Length; s++)
        {
            var scene = scenes[s];
            if (!scene.IsValid() || !scene.isLoaded) continue;
            foreach (var root in scene.GetRootGameObjects())
                yield return root;
        }
    }
    internal static Transform? Find(string path)
    {
        foreach (var root in Roots())
        {
            if (root == null) continue;
            string rootPath = PathOf(root.transform);
            if (path != rootPath && !path.StartsWith(rootPath + "/", StringComparison.Ordinal)) continue;
            int prefixLength = rootPath.Length - TransformPath.PathOf(root.transform).Length;
            if (TransformPath.Find(root.transform, path.Substring(prefixLength)) is { } found) return found;
        }
        return null;
    }

    internal static string PathOf(Transform target) => target.gameObject.scene == SceneManager.GetActiveScene() ?
        TransformPath.PathOf(target) : "$scene:" + target.gameObject.scene.name + "/" + TransformPath.PathOf(target);
}
#endif
