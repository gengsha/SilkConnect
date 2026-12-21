#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using TMProOld;
using UnityEngine;
using UnityEngine.TextCore;
using UnityEngine.TextCore.LowLevel;
using Object = UnityEngine.Object;

namespace SilkConnect.Room;

// Only the private copy of SSMP's primary font gets the extended fallback list.
// TMP Old searches that list before TMP_Settings, so preserve the global order first.
internal static class NameplateFallback
{
    private static TMP_FontAsset? native, extended, system;
    private static readonly HashSet<int> misses = new();
    private static readonly List<GlyphRect> free = new(), used = new();
    private const int Size = 1024, Em = 64, Padding = 7;
    private static bool disabled;

    internal static TMP_FontAsset Select(TMP_FontAsset font, string text)
    {
        var primary = font == extended && native != null ? native : font;
        if (disabled) return primary;
        try
        {
            bool needsFallback = false;
            int loadedFace = -1; // TextCore's current face is shared; only reuse within this assignment.
            for (int i = 0; i < text.Length; i++)
            {
                int code = NameplateRules.ReadScalar(text, ref i);
                if (code < 32 || primary.characterDictionary.ContainsKey(code) ||
                    Covers(primary.fallbackFontAssets, code) || Covers(TMP_Settings.fallbackFontAssets, code)) continue;
                if (extended == null) BuildPrivateFont(primary);
                if (Covers(extended!.fallbackFontAssets, code)) { needsFallback = true; continue; }
                if (misses.Contains(code)) continue;
                if (TryAdd(code, primary, ref loadedFace)) needsFallback = true;
                else if (misses.Count < 512) misses.Add(code);
            }
            return needsFallback ? extended! : primary;
        }
        catch (Exception error)
        {
            disabled = true;
            Debug.LogWarning($"[nameplate] using native font only: {error}");
            return primary;
        }
    }

    private static bool Covers(List<TMP_FontAsset>? fonts, int code)
    {
        if (fonts != null)
            foreach (var font in fonts)
                if (font != null && font.characterDictionary?.ContainsKey(code) == true) return true;
        return false;
    }

    private static void BuildPrivateFont(TMP_FontAsset primary)
    {
        native = primary;
        extended = Object.Instantiate(primary);
        extended.name = "SilkConnect Name Fallback";
        extended.hideFlags = HideFlags.HideAndDontSave;
        var list = extended.fallbackFontAssets = new List<TMP_FontAsset>();
        void Append(TMP_FontAsset font)
        {
            if (font != null && font != primary && font != extended && font.atlas != null && font.material != null &&
                !list.Contains(font)) list.Add(font);
        }
        if (primary.fallbackFontAssets != null) primary.fallbackFontAssets.ForEach(Append);
        TMP_Settings.fallbackFontAssets?.ForEach(Append);
        foreach (var font in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            if (font.fontAssetType == TMP_FontAsset.FontAssetTypes.SDF && font.fontInfo != null &&
                font.material != null && font.material.shader == primary.material.shader) Append(font);
    }

    // TextCore's atlas packer is internal on the installed Unity build. Use a single
    // bounded texture, with stable glyph UVs even when another player's name arrives.
    private delegate bool Pack(uint index, int padding, GlyphPackingMode mode, List<GlyphRect> freeRects,
        List<GlyphRect> usedRects, GlyphRenderMode renderMode, Texture2D texture, out Glyph glyph);
    private static Pack? pack;
    private static readonly (string Family, string File)[] Faces = {
        ("Microsoft YaHei", "msyh.ttc"), ("Yu Gothic", "YuGothM.ttc"), ("MS Gothic", "msgothic.ttc"),
        ("SimSun", "simsun.ttc"), ("Noto Sans CJK SC", ""), ("Noto Sans CJK JP", ""),
        ("PingFang SC", ""), ("Hiragino Sans", ""), ("Malgun Gothic", "malgun.ttf") };

    private static bool TryAdd(int code, TMP_FontAsset primary, ref int loadedFace)
    {
        if (used.Count >= 192) return false;
        if (pack == null)
        {
            FontEngine.InitializeFontEngine();
            pack = AccessTools.MethodDelegate<Pack>(AccessTools.Method(typeof(FontEngine), "TryAddGlyphToTexture"));
        }
        for (int i = 0; i < Faces.Length; i++)
        {
            if (loadedFace != i)
            {
                var face = Faces[i];
                var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), face.File);
                var result = Path.IsPathRooted(file) && File.Exists(file) ? FontEngine.LoadFontFace(file, Em) :
                    FontEngine.LoadFontFace(face.Family, "Regular", Em);
                loadedFace = result == FontEngineError.Success ? i : -1;
                if (loadedFace < 0) continue;
            }
            if (!FontEngine.TryGetGlyphIndex((uint)code, out uint index) || index == 0) continue;
            if (system == null) CreateAtlas(primary);
            if (!pack(index, Padding, GlyphPackingMode.BestShortSideFit, free, used, GlyphRenderMode.SDFAA,
                system!.atlas, out var glyph)) return false;
            var rect = glyph.glyphRect;
            var metrics = glyph.metrics;
            // Legacy TMP stores the top edge relative to the top of the atlas.
            system.characterDictionary[code] = new TMP_Glyph { id = code, x = rect.x, y = Size - rect.y - rect.height,
                width = rect.width, height = rect.height, scale = 1, xOffset = metrics.horizontalBearingX,
                yOffset = metrics.horizontalBearingY, xAdvance = metrics.horizontalAdvance };
            return true;
        }
        return false;
    }

    private static void CreateAtlas(TMP_FontAsset primary)
    {
        system = ScriptableObject.CreateInstance<TMP_FontAsset>();
        system.name = "SilkConnect System Glyphs";
        system.hideFlags = HideFlags.HideAndDontSave;
        system.fontAssetType = TMP_FontAsset.FontAssetTypes.SDF;
        system.atlas = new Texture2D(Size, Size, TextureFormat.Alpha8, false) { hideFlags = HideFlags.HideAndDontSave };
        system.material = new Material(primary.material) { name = system.name, mainTexture = system.atlas, hideFlags = HideFlags.HideAndDontSave };
        system.material.SetFloat(ShaderUtilities.ID_TextureWidth, Size);
        system.material.SetFloat(ShaderUtilities.ID_TextureHeight, Size);
        system.material.SetFloat(ShaderUtilities.ID_GradientScale, Padding + 1);
        system.AddFaceInfo(new TMProOld.FaceInfo { Name = system.name, PointSize = Em, Scale = .88f, LineHeight = Em, // Match the native chinese_body ink height.
            Ascender = Em * .88f, Descender = -Em * .12f, CapHeight = Em * .75f, Padding = Padding,
            AtlasWidth = Size, AtlasHeight = Size });
        system.AddKerningInfo(new KerningTable());
        system.AddGlyphInfo(Array.Empty<TMP_Glyph>());
        system.ReadFontDefinition();
        free.Add(new GlyphRect(0, 0, Size - 1, Size - 1));
        extended!.fallbackFontAssets.Add(system);
    }

    internal static void Release()
    {
        if (extended != null) Object.Destroy(extended);
        if (system != null)
        {
            Object.Destroy(system.material); Object.Destroy(system.atlas); Object.Destroy(system);
        }
        extended = system = native = null;
        free.Clear(); used.Clear(); misses.Clear(); disabled = false;
    }
}
#endif
