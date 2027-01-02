using System;
using System.Collections.Generic;

namespace SilkConnect.Combat;

// A checkout has one identity for its whole lifetime, including authority changes.
// Neither a late frame nor a successor can resurrect a committed pickup or stop.
internal sealed class WorldAuxOrder
{
    internal const int MaxLiveVisuals = 2048;
    internal const int MaxDropIds = 2048;
    // 256 KiB of raw 128-bit visual IDs, excluding collection overhead. Each
    // accepted Spawn reserves its own stop proof until the scene empties.
    internal const int MaxVisualIds = 256 * 1024 / 16;
    private readonly Dictionary<Guid, (ulong Epoch, uint Sequence)> active = new();
    private readonly HashSet<Guid> stopped = new();
    internal int ActiveCount => active.Count;
    internal int TerminalCount => stopped.Count;
    private bool Full => active.Count + stopped.Count >= MaxVisualIds + MaxDropIds;

    internal bool Accept(string id, ulong epoch, uint sequence, bool terminal)
    {
        if (!Guid.TryParseExact(id, "N", out var key) || epoch == 0 || sequence == 0 || stopped.Contains(key)) return false;
        if (active.TryGetValue(key, out var prior))
        {
            if (epoch < prior.Epoch || epoch == prior.Epoch && sequence <= prior.Sequence) return false;
        }
        else if (Full) return false;
        if (terminal) { active.Remove(key); stopped.Add(key); }
        else active[key] = (epoch, sequence);
        return true;
    }

    // Committed grants can be replayed after a change of authority. Their
    // original epoch must not keep an already collected checkout alive.
    internal void CommitGrant(string id) => MarkTerminal(id);
    internal void MarkTerminal(string id)
    {
        if (Guid.TryParseExact(id, "N", out var key) && (active.Remove(key) || !Full)) stopped.Add(key);
    }
    internal void Clear() { active.Clear(); stopped.Clear(); }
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
