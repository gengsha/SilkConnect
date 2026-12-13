using System;
using System.Collections.Generic;

namespace SilkConnect.Combat;

internal static class PresentationComponents
{
    // Component indices are part of the wire format. Reuse an array only if
    // every matching instance is still present in exactly the same order.
    internal static T[] Refresh<TSource, T>(List<TSource> components, T[] previous)
        where TSource : class where T : class
    {
        int count = 0;
        bool unchanged = true;
        foreach (var component in components)
        {
            if (component is not T item) continue;
            if (count >= previous.Length || !ReferenceEquals(previous[count], item)) unchanged = false;
            count++;
        }
        if (unchanged && count == previous.Length) return previous;
        if (count == 0) return Array.Empty<T>();
        var result = new T[count];
        int index = 0;
        foreach (var component in components)
            if (component is T item) result[index++] = item;
        return result;
    }
}
