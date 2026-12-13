using System.Collections.Generic;

namespace SilkConnect.Combat;

// Membership belongs to the bound object, independent of its identity history.
internal class WorldSampleSlot
{
    internal int SampleIndex = -1;
    internal bool Parked;
}

internal sealed class WorldSampleSet<T> where T : WorldSampleSlot
{
    private readonly List<T> active = new(), parked = new();
    private int nextActive, nextParked;
    internal int ActiveCount => active.Count;
    internal int ParkedCount => parked.Count;

    internal void Track(T item, bool dormant = false)
    {
        if (item.SampleIndex >= 0)
        {
            if (item.Parked == dormant) return;
            Remove(item);
        }
        var list = dormant ? parked : active;
        item.Parked = dormant;
        item.SampleIndex = list.Count;
        list.Add(item);
    }

    internal void Remove(T item)
    {
        int index = item.SampleIndex;
        if (index < 0) return;
        var list = item.Parked ? parked : active;
        ref int cursor = ref (item.Parked ? ref nextParked : ref nextActive);
        int tail = list.Count - 1;
        if (index != tail)
        {
            list[index] = list[tail];
            list[index].SampleIndex = index;
            // Removing the current item must not skip its replacement.
            if (cursor == index + 1) cursor = index;
        }
        list.RemoveAt(tail);
        item.SampleIndex = -1;
        item.Parked = false;
    }

    internal T Next(bool dormant = false)
    {
        var list = dormant ? parked : active;
        ref int cursor = ref (dormant ? ref nextParked : ref nextActive);
        if (cursor >= list.Count) cursor = 0;
        return list[cursor++];
    }

    internal void Clear()
    {
        foreach (var item in active) item.SampleIndex = -1;
        foreach (var item in parked) { item.SampleIndex = -1; item.Parked = false; }
        active.Clear(); parked.Clear(); nextActive = nextParked = 0;
    }
}
