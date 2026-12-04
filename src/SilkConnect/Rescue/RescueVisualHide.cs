#if WITH_SSMP
// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// HollowConnect/PlayerVisualHide.cs.
// Reference-counted renderer visibility hide so overlapping rescue cocoon and spectator hiding
// restore each renderer's original forceRenderingOff flag cleanly.

using System.Collections.Generic;
using UnityEngine;

namespace SilkConnect.Rescue;

internal sealed class RescueVisualHide
{
    private sealed class HiddenRenderer
    {
        internal bool Original;
        internal int Owners;
    }

    private static readonly Dictionary<Renderer, HiddenRenderer> Shared = new();
    private readonly HashSet<Renderer> renderers = new();
    private GameObject? root;
    private float nextRefresh;

    internal void Hide(GameObject? target)
    {
        if (!ReferenceEquals(root, target)) Restore();
        root = target;
        if (target == null || Time.unscaledTime < nextRefresh) return;
        // Skins can add renderers to the same avatar while it stays hidden.
        nextRefresh = Time.unscaledTime + .25f;

        foreach (var renderer in target.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null) continue;
            if (renderers.Add(renderer))
            {
                if (!Shared.TryGetValue(renderer, out var hidden))
                    Shared[renderer] = hidden = new HiddenRenderer { Original = renderer.forceRenderingOff };
                hidden.Owners++;
            }
        }
        Apply();
    }

    internal void Apply()
    {
        foreach (var renderer in renderers)
            if (renderer != null) renderer.forceRenderingOff = true;
    }

    internal void Restore()
    {
        foreach (var renderer in renderers)
        {
            if (renderer is null || !Shared.TryGetValue(renderer, out var hidden)) continue;
            if (--hidden.Owners <= 0)
            {
                if (renderer != null) renderer.forceRenderingOff = hidden.Original;
                Shared.Remove(renderer!);
            }
            else if (renderer != null)
            {
                renderer.forceRenderingOff = true;
            }
        }
        renderers.Clear();
        root = null;
        nextRefresh = 0;
    }
}
#endif
