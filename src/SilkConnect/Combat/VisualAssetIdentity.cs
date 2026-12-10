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
    private static readonly Dictionary<string, object> spritesByName = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, object> materialsByName = new(StringComparer.Ordinal);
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

    private static bool TryExtractSpriteName(string key, out string name)
    {
        int pipes = 0;
        for (int i = key.Length - 1; i >= 0; i--)
        {
            if (key[i] == '|' && ++pipes == 7)
            {
                name = key.Substring(0, i);
                return true;
            }
        }
        name = "";
        return false;
    }

    private static void ScanSprites()
    {
        if (spritesScanned && Time.unscaledTime < nextSpriteScan) return;
        spritesScanned = true;
        nextSpriteScan = Time.unscaledTime + 5f;
        sprites.Clear();
        spritesByName.Clear();
        foreach (var sprite in Resources.FindObjectsOfTypeAll<Sprite>())
        {
            if (sprite == null) continue;
            string name = sprite.name;
            if (!spritesByName.TryGetValue(name, out var existing))
                spritesByName.Add(name, sprite);
            else if (existing is Sprite first)
            {
                if (first != sprite) spritesByName[name] = new List<Sprite>(2) { first, sprite };
            }
            else if (existing is List<Sprite> list)
                list.Add(sprite);
        }
    }

    private static void ScanMaterials()
    {
        if (materialsScanned && Time.unscaledTime < nextMaterialScan) return;
        materialsScanned = true;
        nextMaterialScan = Time.unscaledTime + 5f;
        materials.Clear();
        materialsByName.Clear();
        foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
        {
            if (material == null || IsRuntimeInstance(material)) continue;
            string name = material.name;
            if (!materialsByName.TryGetValue(name, out var existing))
                materialsByName.Add(name, material);
            else if (existing is Material first)
            {
                if (first != material) materialsByName[name] = new List<Material>(2) { first, material };
            }
            else if (existing is List<Material> list)
                list.Add(material);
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
        if (sprites.TryGetValue(key, out result)) return result;
        Sprite? matched = null;
        if (TryExtractSpriteName(key, out string name) && spritesByName.TryGetValue(name, out var bucket))
        {
            if (bucket is Sprite single)
            {
                if (single != null && string.Equals(SpriteKey(single), key, StringComparison.Ordinal))
                    matched = single;
            }
            else if (bucket is List<Sprite> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var candidate = list[i];
                    if (candidate == null || !string.Equals(SpriteKey(candidate), key, StringComparison.Ordinal)) continue;
                    if (matched == null) matched = candidate;
                    else if (matched != candidate) { matched = null; break; }
                }
            }
        }
        sprites[key] = matched;
        return matched;
    }

    internal static Material? Material(string key)
    {
        if (materials.TryGetValue(key, out var result))
        {
            if (result != null) return result;
            if (ReferenceEquals(result, null) && materialsScanned && Time.unscaledTime < nextMaterialScan) return null;
        }
        ScanMaterials();
        if (materials.TryGetValue(key, out result)) return result;
        Material? matched = null;
        int pipe = key.LastIndexOf('|');
        if (pipe >= 0 && materialsByName.TryGetValue(key.Substring(0, pipe), out var bucket))
        {
            if (bucket is Material single)
            {
                if (single != null && string.Equals(MaterialKey(single), key, StringComparison.Ordinal))
                    matched = single;
            }
            else if (bucket is List<Material> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var candidate = list[i];
                    if (candidate == null || !string.Equals(MaterialKey(candidate), key, StringComparison.Ordinal)) continue;
                    if (matched == null) matched = candidate;
                    else if (matched != candidate) { matched = null; break; }
                }
            }
        }
        materials[key] = matched;
        return matched;
    }

    internal static void Reset()
    {
        sprites.Clear();
        materials.Clear();
        spritesByName.Clear();
        materialsByName.Clear();
        spritesScanned = materialsScanned = false;
        nextSpriteScan = nextMaterialScan = 0;
    }
}
#endif
