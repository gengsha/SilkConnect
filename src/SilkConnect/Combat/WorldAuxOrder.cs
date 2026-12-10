using System;
using System.Collections.Generic;

namespace SilkConnect.Combat;

// A checkout has one identity for its whole lifetime, including authority changes.
// Neither a late frame nor a successor can resurrect a committed pickup or stop.
internal sealed class WorldAuxOrder
{
    private readonly Dictionary<string, (ulong Epoch, uint Sequence, bool Terminal)> states = new(StringComparer.Ordinal);
    internal const int Capacity = 2048;
    internal bool Accept(string id, ulong epoch, uint sequence, bool terminal)
    {
        if (!Guid.TryParseExact(id, "N", out _) || epoch == 0 || sequence == 0) return false;
        if (states.TryGetValue(id, out var prior))
        {
            if (epoch < prior.Epoch || prior.Terminal && !terminal ||
                epoch == prior.Epoch && sequence <= prior.Sequence) return false;
        }
        else if (states.Count >= Capacity) return false;
        states[id] = (epoch, sequence, terminal); return true;
    }
    internal void Clear() => states.Clear();
}

// Per-scene bounded cache for stateful stage mutations so one large Boss arena
// cannot starve another scene and vacating a scene releases all its entries cleanly.
internal sealed class StageStateCache<T>
{
    internal const int PerSceneCapacity = 512;
    internal const int MaxScenes = 32;
    private readonly Dictionary<string, Dictionary<(string StageKey, byte Subtype), T>> scenes = new(StringComparer.Ordinal);

    internal int SceneCount => scenes.Count;
    internal int CountForScene(string scene) => scenes.TryGetValue(scene, out var entries) ? entries.Count : 0;

    internal bool Store(string scene, string stageKey, byte subtype, T value)
    {
        if (string.IsNullOrEmpty(scene) || string.IsNullOrEmpty(stageKey)) return false;
        if (!scenes.TryGetValue(scene, out var entries))
        {
            if (scenes.Count >= MaxScenes) return false;
            entries = new Dictionary<(string StageKey, byte Subtype), T>();
            scenes.Add(scene, entries);
        }
        var key = (stageKey, subtype);
        if (entries.Count >= PerSceneCapacity && !entries.ContainsKey(key)) return false;
        entries[key] = value;
        return true;
    }

    internal bool TryGet(string scene, string stageKey, byte subtype, out T value)
    {
        if (scenes.TryGetValue(scene, out var entries) && entries.TryGetValue((stageKey, subtype), out var found))
        {
            value = found;
            return true;
        }
        value = default!;
        return false;
    }

    internal IEnumerable<T> ForScene(string scene) =>
        scenes.TryGetValue(scene, out var entries) ? entries.Values : Array.Empty<T>();

    internal bool ClearScene(string scene) => scenes.Remove(scene);
    internal void Clear() => scenes.Clear();
}
