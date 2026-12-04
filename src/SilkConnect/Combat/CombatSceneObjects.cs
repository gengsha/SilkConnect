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
    internal static IEnumerable<GameObject> Roots()
    {
        var queued = new Queue<Scene>();
        var seen = new HashSet<int>();
        queued.Enqueue(SceneManager.GetActiveScene());
        while (queued.Count != 0)
        {
            var scene = queued.Dequeue();
            if (!scene.IsValid() || !scene.isLoaded || !seen.Add(scene.handle)) continue;
            foreach (var root in scene.GetRootGameObjects())
            {
                yield return root;
                if (SceneManager.sceneCount <= 1) continue;
                foreach (var component in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (component == null || component.GetType().Assembly != typeof(HealthManager).Assembly) continue;
                    var type = component.GetType();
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
                    foreach (var field in fields)
                        if (field.GetValue(component) is string name && name.Length != 0)
                            queued.Enqueue(SceneManager.GetSceneByName(name));
                }
            }
        }
    }
    internal static string PathOf(Transform target) => target.gameObject.scene == SceneManager.GetActiveScene() ?
        TransformPath.PathOf(target) : "$scene:" + target.gameObject.scene.name + "/" + TransformPath.PathOf(target);
}
#endif
