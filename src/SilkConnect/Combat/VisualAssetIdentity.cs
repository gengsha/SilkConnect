#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace SilkConnect.Combat;

// Resource identities are local asset descriptors, never remote file paths or code.
// Ambiguous names fail closed. Cached scans are shared across every renderer.
internal static class VisualAssetIdentity
{
    private static readonly Dictionary<string, Sprite?> sprites = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Material?> materials = new(StringComparer.Ordinal);
    private static float nextScan;
    internal static string SpriteKey(Sprite sprite)
    {
        var r = sprite.rect;
        return string.Join("|", sprite.name, sprite.texture.name, sprite.texture.width, sprite.texture.height,
            r.x.ToString("R", CultureInfo.InvariantCulture), r.y.ToString("R", CultureInfo.InvariantCulture),
            r.width.ToString("R", CultureInfo.InvariantCulture), r.height.ToString("R", CultureInfo.InvariantCulture));
    }
    internal static string MaterialKey(Material material) => material.name.Replace(" (Instance)", "") + "|" + material.shader.name;
    private static void Scan()
    {
        if (Time.unscaledTime < nextScan) return;
        nextScan = Time.unscaledTime + 1f;
        sprites.Clear(); materials.Clear();
        foreach (var sprite in Resources.FindObjectsOfTypeAll<Sprite>())
        {
            var key = SpriteKey(sprite);
            if (!sprites.TryGetValue(key, out var prior)) sprites.Add(key, sprite);
            else if (prior != sprite) sprites[key] = null;
        }
        foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
        {
            var key = MaterialKey(material);
            // Runtime instances may share the same shader/texture. Only an exact
            // shared asset is eligible; renderer-specific instances stay local.
            if (material.name.EndsWith(" (Instance)", StringComparison.Ordinal)) continue;
            if (!materials.TryGetValue(key, out var prior)) materials.Add(key, material);
            else if (prior != material) materials[key] = null;
        }
    }
    internal static Sprite? Sprite(string key) { if (!sprites.TryGetValue(key, out var result) || result == null) { Scan(); sprites.TryGetValue(key, out result); } return result; }
    internal static Material? Material(string key) { if (!materials.TryGetValue(key, out var result) || result == null) { Scan(); materials.TryGetValue(key, out result); } return result; }
}
#endif
