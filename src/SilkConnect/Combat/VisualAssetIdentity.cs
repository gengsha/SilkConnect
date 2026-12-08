#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace SilkConnect.Combat;

// Resource identities are local asset descriptors, never remote file paths or code.
// Ambiguous names fail closed. Cached scans are shared across every renderer and
// negative hits are memoized until scene reset or cooldown expiry to avoid periodic
// full-heap Resources.FindObjectsOfTypeAll spikes.
internal static class VisualAssetIdentity
{
    private static readonly Dictionary<string, Sprite?> sprites = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Material?> materials = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<Sprite, string> spriteKeyCache = new();
    private static readonly ConditionalWeakTable<Material, string> materialKeyCache = new();
    private static bool spritesScanned, materialsScanned;
    private static float nextSpriteScan, nextMaterialScan;

    internal static bool IsRuntimeInstance(Material material) =>
        material.name.EndsWith(" (Instance)", StringComparison.Ordinal);

    internal static string SpriteKey(Sprite sprite)
    {
        if (spriteKeyCache.TryGetValue(sprite, out var cached)) return cached;
        var r = sprite.rect;
        var tex = sprite.texture;
        string key = string.Join("|", sprite.name, tex != null ? tex.name : "", tex != null ? tex.width : 0, tex != null ? tex.height : 0,
            r.x.ToString("R", CultureInfo.InvariantCulture), r.y.ToString("R", CultureInfo.InvariantCulture),
            r.width.ToString("R", CultureInfo.InvariantCulture), r.height.ToString("R", CultureInfo.InvariantCulture));
        spriteKeyCache.Add(sprite, key);
        return key;
    }

    internal static string MaterialKey(Material material)
    {
        if (materialKeyCache.TryGetValue(material, out var cached)) return cached;
        string baseName = IsRuntimeInstance(material) ? material.name.Substring(0, material.name.Length - 11) : material.name;
        string key = baseName + "|" + (material.shader != null ? material.shader.name : "");
        materialKeyCache.Add(material, key);
        return key;
    }

    private static void ScanSprites()
    {
        if (spritesScanned && Time.unscaledTime < nextSpriteScan) return;
        spritesScanned = true;
        nextSpriteScan = Time.unscaledTime + 5f;
        sprites.Clear();
        foreach (var sprite in Resources.FindObjectsOfTypeAll<Sprite>())
        {
            if (sprite == null) continue;
            var key = SpriteKey(sprite);
            if (!sprites.TryGetValue(key, out var prior)) sprites.Add(key, sprite);
            else if (prior != sprite) sprites[key] = null;
        }
    }

    private static void ScanMaterials()
    {
        if (materialsScanned && Time.unscaledTime < nextMaterialScan) return;
        materialsScanned = true;
        nextMaterialScan = Time.unscaledTime + 5f;
        materials.Clear();
        foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
        {
            if (material == null || IsRuntimeInstance(material)) continue;
            var key = MaterialKey(material);
            if (!materials.TryGetValue(key, out var prior)) materials.Add(key, material);
            else if (prior != material) materials[key] = null;
        }
    }

    internal static Sprite? Sprite(string key)
    {
        if (sprites.TryGetValue(key, out var result))
        {
            if (result != null) return result;
            if (ReferenceEquals(result, null) && spritesScanned && Time.unscaledTime < nextSpriteScan) return null;
        }
        ScanSprites();
        if (!sprites.TryGetValue(key, out result)) sprites[key] = null;
        return result;
    }

    internal static Material? Material(string key)
    {
        if (materials.TryGetValue(key, out var result))
        {
            if (result != null) return result;
            if (ReferenceEquals(result, null) && materialsScanned && Time.unscaledTime < nextMaterialScan) return null;
        }
        ScanMaterials();
        if (!materials.TryGetValue(key, out result)) materials[key] = null;
        return result;
    }

    internal static void Reset()
    {
        sprites.Clear();
        materials.Clear();
        spritesScanned = materialsScanned = false;
        nextSpriteScan = nextMaterialScan = 0;
    }
}
#endif
