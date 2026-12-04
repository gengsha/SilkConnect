#if WITH_SSMP
// Shared Hollow Knight: Silksong native UI visual & audio helper for SilkConnect overlays.
// Reuses Silksong's runtime resident UI assets (UIManager TopFleur/BottomFleur, main_menu_pointer /
// CursorLeft filigree pointers, Button_flash highlight, MenuAudioController sounds) with crisp
// procedural void-black vignette, crimson-silk gradient, and diamond-filigree fallbacks.

using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace SilkConnect.Ux;

internal static class SilksongUiTheme
{
    private static bool texturesCreated;
    private static Texture2D? voidPanelBg;
    private static Texture2D? hoverStripTex;
    private static Texture2D? crimsonBannerTex;
    private static Texture2D? crimsonBannerHoverTex;
    private static Texture2D? hairlineTex;
    private static Texture2D? subtleCardTex;
    private static Texture2D? authorBannerTex;
    private static Texture2D? clearTex;
    private static Texture2D? proceduralFleurTex;
    private static Texture2D? proceduralPointerTex;
    private static Texture2D? githubIconTex;

    private static Sprite? nativeFleurSprite;
    private static Sprite? nativeCursorSprite;
    private static Sprite? nativeFlashSprite;
    private static MenuAudioController? audioPlayer;
    private static float nextAssetLookup;
    private static string lastHoveredKey = "";

    internal static Texture2D VoidPanelBg { get { EnsureTextures(); return voidPanelBg!; } }
    internal static Texture2D HoverStripTex { get { EnsureTextures(); return hoverStripTex!; } }
    internal static Texture2D CrimsonBannerTex { get { EnsureTextures(); return crimsonBannerTex!; } }
    internal static Texture2D CrimsonBannerHoverTex { get { EnsureTextures(); return crimsonBannerHoverTex!; } }
    internal static Texture2D HairlineTex { get { EnsureTextures(); return hairlineTex!; } }
    internal static Texture2D SubtleCardTex { get { EnsureTextures(); return subtleCardTex!; } }
    internal static Texture2D AuthorBannerTex { get { EnsureTextures(); return authorBannerTex!; } }
    internal static Texture2D ClearTex { get { EnsureTextures(); return clearTex!; } }
    internal static Texture2D GithubIconTex { get { EnsureTextures(); return githubIconTex!; } }

    internal static bool HasNativeFleur => nativeFleurSprite != null && nativeFleurSprite.texture != null;
    internal static bool HasNativeCursor => nativeCursorSprite != null && nativeCursorSprite.texture != null;
    internal static bool HasAudioPlayer => audioPlayer != null;

    internal static void RefreshNativeAssets()
    {
        EnsureTextures();
        if (nativeFleurSprite != null && nativeCursorSprite != null && audioPlayer != null)
            return;
        if (Time.unscaledTime < nextAssetLookup)
            return;
        nextAssetLookup = Time.unscaledTime + 1.5f;

        try
        {
            var ui = UIManager.instance;
            if (ui != null)
            {
                if (audioPlayer == null)
                    audioPlayer = ui.GetComponentInChildren<MenuAudioController>(true);

                if (nativeFleurSprite == null || nativeCursorSprite == null)
                {
                    foreach (var img in ui.GetComponentsInChildren<Image>(true))
                    {
                        if (img == null || img.sprite == null) continue;
                        string n = img.gameObject.name;
                        if (nativeFleurSprite == null &&
                            (string.Equals(n, "TopFleur", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(n, "BottomFleur", StringComparison.OrdinalIgnoreCase)) &&
                            IsDrawableSprite(img.sprite))
                        {
                            nativeFleurSprite = img.sprite;
                        }
                        else if (nativeCursorSprite == null &&
                            (string.Equals(n, "CursorLeft", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(n, "CursorRight", StringComparison.OrdinalIgnoreCase)) &&
                            IsDrawableSprite(img.sprite))
                        {
                            nativeCursorSprite = img.sprite;
                        }
                    }
                }
            }

            if (nativeFleurSprite == null || nativeCursorSprite == null || nativeFlashSprite == null)
            {
                var sprites = Resources.FindObjectsOfTypeAll<Sprite>();
                if (nativeFleurSprite == null)
                {
                    nativeFleurSprite = sprites.FirstOrDefault(s =>
                        IsDrawableSprite(s) &&
                        string.Equals(s.name, "credits fleur", StringComparison.OrdinalIgnoreCase));
                }
                if (nativeCursorSprite == null)
                {
                    nativeCursorSprite =
                        sprites.FirstOrDefault(s => IsDrawableSprite(s) && string.Equals(s.name, "main_menu_pointer", StringComparison.OrdinalIgnoreCase)) ??
                        sprites.FirstOrDefault(s => IsDrawableSprite(s) && string.Equals(s.name, "main_menu_cursor_small0005", StringComparison.OrdinalIgnoreCase)) ??
                        sprites.FirstOrDefault(s => IsDrawableSprite(s) && s.name.StartsWith("main_menu_cursor_small", StringComparison.OrdinalIgnoreCase));
                }
                if (nativeFlashSprite == null)
                {
                    nativeFlashSprite =
                        sprites.FirstOrDefault(s => IsDrawableSprite(s) && string.Equals(s.name, "Button_flash0005", StringComparison.OrdinalIgnoreCase)) ??
                        sprites.FirstOrDefault(s => IsDrawableSprite(s) && s.name.StartsWith("Button_flash", StringComparison.OrdinalIgnoreCase));
                }
            }

            if (audioPlayer == null)
                audioPlayer = UnityEngine.Object.FindFirstObjectByType<MenuAudioController>();
        }
        catch
        {
            // Keep procedural fallbacks cleanly.
        }
    }

    internal static void ResetHoverTracking() => lastHoveredKey = "";

    internal static void NotifyHover(string key)
    {
        if (string.Equals(lastHoveredKey, key, StringComparison.Ordinal)) return;
        lastHoveredKey = key;
        if (!string.IsNullOrEmpty(key)) PlaySelect();
    }

    internal static void PlaySelect()
    {
        if (TestRuntime.IsRoomTest) return;
        try { audioPlayer?.PlaySelect(); } catch { }
    }

    internal static void PlaySubmit()
    {
        if (TestRuntime.IsRoomTest) return;
        try { audioPlayer?.PlaySubmit(); } catch { }
    }

    internal static void PlayCancel()
    {
        if (TestRuntime.IsRoomTest) return;
        try { audioPlayer?.PlayCancel(); } catch { }
    }

    internal static void PlaySlider()
    {
        if (TestRuntime.IsRoomTest) return;
        try { audioPlayer?.PlaySlider(); } catch { }
    }

    internal static void DrawTitleFleur(Rect rect, float alpha = 0.86f)
    {
        RefreshNativeAssets();
        var prev = GUI.color;
        GUI.color = new Color(0.97f, 0.95f, 0.90f, alpha);
        if (nativeFleurSprite != null && DrawSpriteAspectFit(rect, nativeFleurSprite, flipX: false))
        {
            GUI.color = prev;
            return;
        }
        GUI.DrawTexture(rect, proceduralFleurTex!, ScaleMode.StretchToFill);
        GUI.color = prev;
    }

    internal static void DrawHairline(Rect rect, float alpha = 0.42f)
    {
        EnsureTextures();
        var prev = GUI.color;
        GUI.color = new Color(0.96f, 0.93f, 0.86f, alpha);
        GUI.DrawTexture(rect, hairlineTex!, ScaleMode.StretchToFill);
        GUI.color = prev;
    }

    internal static void DrawHoverSheen(Rect rect, bool crimson, float alpha = 1f)
    {
        EnsureTextures();
        var prev = GUI.color;
        if (!crimson && nativeFlashSprite != null && nativeFlashSprite.texture != null)
        {
            GUI.color = new Color(1f, 0.99f, 0.96f, 0.14f * alpha);
            DrawSpriteFill(rect, nativeFlashSprite, flipX: false);
            GUI.color = prev;
            return;
        }
        GUI.color = new Color(1f, 1f, 1f, alpha);
        GUI.DrawTexture(rect, crimson ? crimsonBannerHoverTex! : hoverStripTex!, ScaleMode.StretchToFill);
        GUI.color = prev;
    }

    internal static void DrawPairCursors(Rect rowRect, float size = 20f, float inset = 4f, float alpha = 0.94f)
    {
        RefreshNativeAssets();
        float h = Mathf.Min(size, rowRect.height - 2f);
        float w = h * 1.15f;
        float cy = rowRect.y + (rowRect.height - h) * 0.5f;
        var leftRect = new Rect(rowRect.x + inset, cy, w, h);
        var rightRect = new Rect(rowRect.xMax - inset - w, cy, w, h);

        var prev = GUI.color;
        GUI.color = new Color(1f, 0.98f, 0.94f, alpha);
        if (nativeCursorSprite != null && nativeCursorSprite.texture != null)
        {
            DrawSpriteAspectFit(leftRect, nativeCursorSprite, flipX: false);
            DrawSpriteAspectFit(rightRect, nativeCursorSprite, flipX: true);
        }
        else
        {
            GUI.DrawTexture(leftRect, proceduralPointerTex!, ScaleMode.ScaleToFit);
            GUI.DrawTextureWithTexCoords(rightRect, proceduralPointerTex!, new Rect(1f, 0f, -1f, 1f));
        }
        GUI.color = prev;
    }

    internal static void DrawGithubIcon(Rect rect, Color tint)
    {
        EnsureTextures();
        var prev = GUI.color;
        GUI.color = tint;
        GUI.DrawTexture(rect, githubIconTex!, ScaleMode.ScaleToFit);
        GUI.color = prev;
    }

    internal static bool ContainsCjk(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (char c in text!)
        {
            if ((c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3040 && c <= 0x30FF) || (c >= 0x3400 && c <= 0x4DBF))
                return true;
        }
        return false;
    }

    internal static void Dispose()
    {
        DestroyTex(ref voidPanelBg);
        DestroyTex(ref hoverStripTex);
        DestroyTex(ref crimsonBannerTex);
        DestroyTex(ref crimsonBannerHoverTex);
        DestroyTex(ref hairlineTex);
        DestroyTex(ref subtleCardTex);
        DestroyTex(ref authorBannerTex);
        DestroyTex(ref clearTex);
        DestroyTex(ref proceduralFleurTex);
        DestroyTex(ref proceduralPointerTex);
        DestroyTex(ref githubIconTex);
        texturesCreated = false;
        nativeFleurSprite = null;
        nativeCursorSprite = null;
        nativeFlashSprite = null;
        audioPlayer = null;
    }

    private static bool IsDrawableSprite(Sprite? s)
    {
        if (s == null || s.texture == null) return false;
        if (s.packed && s.packingMode != SpritePackingMode.Rectangle) return false;
        return s.textureRect.width > 4f && s.textureRect.height > 4f;
    }

    private static bool DrawSpriteAspectFit(Rect dest, Sprite sprite, bool flipX)
    {
        var tex = sprite.texture;
        if (tex == null || tex.width <= 0 || tex.height <= 0) return false;
        var tr = sprite.textureRect;
        if (tr.width <= 1f || tr.height <= 1f) return false;

        float aspect = tr.width / tr.height;
        float w = dest.width;
        float h = w / aspect;
        if (h > dest.height)
        {
            h = dest.height;
            w = h * aspect;
        }
        var fit = new Rect(dest.x + (dest.width - w) * 0.5f, dest.y + (dest.height - h) * 0.5f, w, h);
        return DrawSpriteFill(fit, sprite, flipX);
    }

    private static bool DrawSpriteFill(Rect dest, Sprite sprite, bool flipX)
    {
        var tex = sprite.texture;
        if (tex == null || tex.width <= 0 || tex.height <= 0) return false;
        var tr = sprite.textureRect;
        float u = tr.x / tex.width;
        float v = tr.y / tex.height;
        float uw = tr.width / tex.width;
        float vh = tr.height / tex.height;
        var uv = flipX ? new Rect(u + uw, v, -uw, vh) : new Rect(u, v, uw, vh);
        GUI.DrawTextureWithTexCoords(dest, tex, uv, true);
        return true;
    }

    private static void EnsureTextures()
    {
        if (texturesCreated && voidPanelBg != null) return;
        texturesCreated = true;

        voidPanelBg = MakeVoidPanelTexture(256, 256);
        hoverStripTex = MakeHorizontalGradient(128, new Color(1f, 0.99f, 0.96f, 0f), new Color(1f, 0.99f, 0.96f, 0.11f));
        crimsonBannerTex = MakeHorizontalGradient(128, new Color(0.48f, 0.09f, 0.14f, 0.06f), new Color(0.60f, 0.12f, 0.18f, 0.42f));
        crimsonBannerHoverTex = MakeHorizontalGradient(128, new Color(0.56f, 0.11f, 0.16f, 0.12f), new Color(0.75f, 0.16f, 0.23f, 0.56f));
        hairlineTex = MakeHorizontalGradient(128, new Color(1f, 0.98f, 0.94f, 0f), new Color(1f, 0.98f, 0.94f, 0.85f));
        subtleCardTex = MakeSolid(new Color(0.05f, 0.045f, 0.055f, 0.72f));
        authorBannerTex = MakeHorizontalGradient(128, new Color(0.055f, 0.048f, 0.060f, 0.70f), new Color(0.24f, 0.072f, 0.105f, 0.54f));
        clearTex = MakeSolid(new Color(0f, 0f, 0f, 0f));
        proceduralFleurTex = MakeProceduralFleur(256, 18);
        proceduralPointerTex = MakeProceduralPointer(32, 22);
        githubIconTex = MakeGithubMark(48);
    }

    private static Texture2D MakeSolid(Color color)
    {
        var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave };
        tex.SetPixel(0, 0, color);
        tex.Apply();
        return tex;
    }

    private static Texture2D MakeVoidPanelTexture(int w, int h)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            hideFlags = HideFlags.DontSave,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color[w * h];
        for (int y = 0; y < h; y++)
        {
            float ny = (y / (float)(h - 1) - 0.68f) * 1.45f;
            for (int x = 0; x < w; x++)
            {
                float nx = (x / (float)(w - 1) - 0.5f) * 1.85f;
                float dist = Mathf.Clamp01(Mathf.Sqrt(nx * nx + ny * ny));
                float r = Mathf.Lerp(0.075f, 0.012f, dist);
                float g = Mathf.Lerp(0.068f, 0.012f, dist);
                float b = Mathf.Lerp(0.082f, 0.018f, dist);
                float a = Mathf.Lerp(0.93f, 0.98f, dist);

                bool isBorder = x == 0 || y == 0 || x == w - 1 || y == h - 1;
                if (isBorder)
                {
                    pixels[y * w + x] = new Color(0.95f, 0.92f, 0.86f, 0.16f);
                }
                else
                {
                    pixels[y * w + x] = new Color(r, g, b, a);
                }
            }
        }
        tex.SetPixels(pixels);
        tex.Apply();
        return tex;
    }

    private static Texture2D MakeHorizontalGradient(int w, Color edge, Color center)
    {
        var tex = new Texture2D(w, 1, TextureFormat.RGBA32, false)
        {
            hideFlags = HideFlags.DontSave,
            wrapMode = TextureWrapMode.Clamp
        };
        for (int x = 0; x < w; x++)
        {
            float u = x / (float)(w - 1);
            float t = Mathf.Clamp01(1f - Mathf.Abs(u - 0.5f) * 2f);
            float smooth = Mathf.SmoothStep(0f, 1f, Mathf.Pow(t, 0.65f));
            tex.SetPixel(x, 0, Color.Lerp(edge, center, smooth));
        }
        tex.Apply();
        return tex;
    }

    private static Texture2D MakeProceduralFleur(int w, int h)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            hideFlags = HideFlags.DontSave,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color[w * h];
        float cx = (w - 1) * 0.5f;
        float cy = (h - 1) * 0.5f;
        for (int y = 0; y < h; y++)
        {
            float dy = Mathf.Abs(y - cy);
            for (int x = 0; x < w; x++)
            {
                float dx = Mathf.Abs(x - cx);
                float nx = dx / cx;
                float alpha = 0f;

                // Tapered central silk hairline
                if (dy <= 1.0f && nx < 0.96f)
                {
                    float lineFade = Mathf.Clamp01(1f - nx);
                    alpha = Mathf.Max(alpha, (1f - dy) * 0.72f * Mathf.Pow(lineFade, 0.55f));
                }

                // Central filigree diamond crest
                float dOuter = Mathf.Abs(dx / 22f + dy / 6.5f - 1f);
                if (dx <= 23f && dOuter < 0.18f)
                {
                    alpha = Mathf.Max(alpha, (1f - dOuter / 0.18f) * 0.92f);
                }

                // Inner luminous bead
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                if (r < 3.2f)
                {
                    alpha = Mathf.Max(alpha, 1f - r / 3.2f);
                }

                // Side accent petals
                float sideDist = Mathf.Abs(dx - 34f) / 10f + dy / 3.5f;
                if (sideDist < 1f)
                {
                    alpha = Mathf.Max(alpha, (1f - sideDist) * 0.55f);
                }

                pixels[y * w + x] = new Color(1f, 0.98f, 0.93f, Mathf.Clamp01(alpha));
            }
        }
        tex.SetPixels(pixels);
        tex.Apply();
        return tex;
    }

    private static Texture2D MakeProceduralPointer(int w, int h)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            hideFlags = HideFlags.DontSave,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color[w * h];
        float cy = (h - 1) * 0.5f;
        for (int y = 0; y < h; y++)
        {
            float dy = Mathf.Abs(y - cy);
            for (int x = 0; x < w; x++)
            {
                // Sleek needle-diamond pointing right (towards the label)
                float tipX = w - 3f;
                float midX = w * 0.45f;
                float alpha = 0f;

                if (x >= 2 && x <= tipX)
                {
                    float halfH = x < midX
                        ? Mathf.Lerp(0.5f, h * 0.36f, (x - 2f) / Mathf.Max(1f, midX - 2f))
                        : Mathf.Lerp(h * 0.36f, 0.4f, (x - midX) / Mathf.Max(1f, tipX - midX));
                    float edge = Mathf.Abs(dy - halfH);
                    if (edge < 1.35f) alpha = Mathf.Max(alpha, (1f - edge / 1.35f) * 0.95f);
                    if (dy < halfH) alpha = Mathf.Max(alpha, 0.24f * (1f - dy / Mathf.Max(1f, halfH)));
                }

                float core = Mathf.Sqrt((x - midX) * (x - midX) + dy * dy);
                if (core < 2.6f) alpha = Mathf.Max(alpha, 1f - core / 2.6f);

                pixels[y * w + x] = new Color(1f, 0.98f, 0.94f, Mathf.Clamp01(alpha));
            }
        }
        tex.SetPixels(pixels);
        tex.Apply();
        return tex;
    }

    private static Texture2D MakeGithubMark(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            hideFlags = HideFlags.DontSave,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        var pixels = new Color[size * size];
        float center = (size - 1) * 0.5f;
        float radius = size * 0.43f;
        float aa = 1.35f / radius;

        for (int y = 0; y < size; y++)
        {
            float v = (y - center) / radius;
            for (int x = 0; x < size; x++)
            {
                float u = (x - center) / radius;
                float au = Mathf.Abs(u);

                // Outer medallion disk
                float circleAlpha = SmoothCoverage(1f - Mathf.Sqrt(u * u + v * v), aa);
                if (circleAlpha <= 0f)
                {
                    pixels[y * size + x] = Color.clear;
                    continue;
                }

                // Classic Invertocat silhouette cutout:
                // 1) Rounded cat head
                float headSdf = 1f - Mathf.Sqrt((u / 0.50f) * (u / 0.50f) + ((v - 0.13f) / 0.36f) * ((v - 0.13f) / 0.36f));
                float cat = SmoothCoverage(headSdf * 0.42f, aa);

                // 2) Symmetric pointed ears
                float earDist = SignedDistanceToTriangle(
                    new Vector2(au, v),
                    new Vector2(0.17f, 0.40f),
                    new Vector2(0.47f, 0.24f),
                    new Vector2(0.42f, 0.64f));
                cat = Mathf.Max(cat, SmoothCoverage(-earDist + 0.025f, aa));

                // 3) Shoulders and torso down to bottom rim
                float torsoHalfW = v > -0.34f
                    ? Mathf.Lerp(0.19f, 0.27f, Mathf.Clamp01((-0.14f - v) / 0.20f))
                    : 0.27f;
                float torsoX = torsoHalfW - au;
                float torsoTop = -0.14f - v;
                float torsoSdf = Mathf.Min(torsoX, torsoTop);
                cat = Mathf.Max(cat, SmoothCoverage(torsoSdf, aa));

                // 4) Iconic curved left tail
                float tailDist = Mathf.Min(
                    DistanceToSegment(new Vector2(u, v), new Vector2(-0.22f, -0.57f), new Vector2(-0.42f, -0.55f)),
                    Mathf.Min(
                        DistanceToSegment(new Vector2(u, v), new Vector2(-0.42f, -0.55f), new Vector2(-0.56f, -0.43f)),
                        DistanceToSegment(new Vector2(u, v), new Vector2(-0.56f, -0.43f), new Vector2(-0.67f, -0.39f))));
                cat = Mathf.Max(cat, SmoothCoverage(0.072f - tailDist, aa));

                float alpha = circleAlpha * (1f - cat);
                pixels[y * size + x] = new Color(1f, 0.98f, 0.94f, Mathf.Clamp01(alpha));
            }
        }
        tex.SetPixels(pixels);
        tex.Apply();
        return tex;
    }

    private static float SmoothCoverage(float signedInside, float aa)
    {
        float t = Mathf.Clamp01((signedInside + aa * 0.5f) / aa);
        return t * t * (3f - 2f * t);
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float lenSq = Vector2.Dot(ab, ab);
        if (lenSq <= 1e-6f) return Vector2.Distance(p, a);
        float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
        return Vector2.Distance(p, a + ab * t);
    }

    private static float SignedDistanceToTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float d0 = DistanceToSegment(p, a, b);
        float d1 = DistanceToSegment(p, b, c);
        float d2 = DistanceToSegment(p, c, a);
        float minD = Mathf.Min(d0, Mathf.Min(d1, d2));

        float c0 = Cross2(b - a, p - a);
        float c1 = Cross2(c - b, p - b);
        float c2 = Cross2(a - c, p - c);
        bool inside = (c0 >= 0f && c1 >= 0f && c2 >= 0f) || (c0 <= 0f && c1 <= 0f && c2 <= 0f);
        return inside ? -minD : minD;
    }

    private static float Cross2(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

    private static void DestroyTex(ref Texture2D? tex)
    {
        if (tex != null) UnityEngine.Object.Destroy(tex);
        tex = null;
    }
}
#endif
