#if WITH_SSMP
// Runtime localization & native Silksong area/font lookup for SilkConnect.Ux.
// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only).
// Uses verified Silksong 1.0.30000 APIs: TeamCherry.Localization.Language.CurrentLanguage(),
// GameMap.GetMapZoneFromSceneName(string), and GameManager.GetFormattedMapZoneString(MapZone).

using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using HarmonyLib;
using TeamCherry.Localization;
using UnityEngine;

namespace SilkConnect.Ux;

internal sealed class UxLocalizationRuntime
{
    private static readonly Func<GameMap, string, MapZone> MapZoneForScene = AccessTools.MethodDelegate<Func<GameMap, string, MapZone>>(
        AccessTools.Method(typeof(GameMap), "GetMapZoneFromSceneName", new[] { typeof(string) }));
    private readonly Func<LanguagePreference> getPreference;
    private readonly Dictionary<string, (string Language, string Display)> sceneLabelCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Font?> fontCache = new(StringComparer.Ordinal);
    private float nextFontLookup;

    internal UxLocalizationRuntime(Func<LanguagePreference> getPreference) => this.getPreference = getPreference;

    internal string ActiveLanguage
    {
        get
        {
            string gameLang = "EN";
            try
            {
                gameLang = Language.CurrentLanguage().ToString();
            }
            catch
            {
                gameLang = Application.systemLanguage switch
                {
                    SystemLanguage.Chinese or SystemLanguage.ChineseSimplified or SystemLanguage.ChineseTraditional => "ZH",
                    SystemLanguage.Japanese => "JA",
                    _ => "EN"
                };
            }
            return UxLocalization.ResolveLanguage(getPreference(), gameLang);
        }
    }

    internal string T(string source) => UxLocalization.Get(source, ActiveLanguage);

    internal string Tf(string template, params object[] args) => UxLocalization.Format(template, ActiveLanguage, args);

    internal Font? ResolveUiFont() => ResolveUiFont(isTitle: false);

    internal Font? ResolveUiFont(bool isTitle)
    {
        string lang = ActiveLanguage;
        string key = lang + (isTitle ? ":T" : ":B");
        if (fontCache.TryGetValue(key, out var cached) && cached != null)
            return cached;

        if (Time.unscaledTime < nextFontLookup)
            return fontCache.TryGetValue(key, out var prev) ? prev : null;

        try
        {
            var fonts = Resources.FindObjectsOfTypeAll<Font>();
            Font? Find(params string[] prefixes)
            {
                foreach (var p in prefixes)
                {
                    var exact = fonts.FirstOrDefault(f => f != null && f.name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                    if (exact != null) return exact;
                }
                foreach (var p in prefixes)
                {
                    var contains = fonts.FirstOrDefault(f => f != null && f.name.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (contains != null) return contains;
                }
                return null;
            }

            Font? titleResolved;
            Font? bodyResolved;
            switch (lang)
            {
                case "ZH":
                    titleResolved = bodyResolved = Find("NotoSerifCJKsc", "NotoSerifCJK", "NotoSerifTC", "SweiSpringSugarCJK", "CJK", "Perpetua");
                    break;
                case "JA":
                    titleResolved = bodyResolved = Find("Hannari", "UtsukushiFONT", "NotoSerifCJK", "CJK", "Perpetua");
                    break;
                default:
                    titleResolved = Find("TrajanPro-Bold", "TrajanPro-Regular", "TrajanPro", "Perpetua", "NotoSerifCJK");
                    bodyResolved = Find("Perpetua", "TrajanPro-Regular", "NotoSerifCJK", "CJK");
                    break;
            }

            if (titleResolved != null) fontCache[lang + ":T"] = titleResolved;
            if (bodyResolved != null) fontCache[lang + ":B"] = bodyResolved;

            var cjk = Find("NotoSerifCJKsc", "NotoSerifCJK", "NotoSerifTC", "SweiSpringSugarCJK", "CJK");
            if (cjk != null) fontCache["CJK"] = cjk;

            var chosen = isTitle ? titleResolved : bodyResolved;
            if (chosen == null) nextFontLookup = Time.unscaledTime + 1f;
            return chosen;
        }
        catch
        {
            nextFontLookup = Time.unscaledTime + 1f;
            return null;
        }
    }

    internal Font? ResolveCjkFallbackFont()
    {
        if (fontCache.TryGetValue("CJK", out var cached) && cached != null)
            return cached;
        try
        {
            var fonts = Resources.FindObjectsOfTypeAll<Font>();
            var f = fonts.FirstOrDefault(x => x != null && x.name.StartsWith("NotoSerifCJK", StringComparison.OrdinalIgnoreCase))
                ?? fonts.FirstOrDefault(x => x != null && x.name.IndexOf("CJK", StringComparison.OrdinalIgnoreCase) >= 0);
            if (f != null) fontCache["CJK"] = f;
            return f;
        }
        catch
        {
            return null;
        }
    }

    internal string FormatSceneLocation(string? rawScene)
    {
        if (string.IsNullOrWhiteSpace(rawScene)) return T("定位更新中");
        string scene = rawScene.Trim();
        string lang = ActiveLanguage;
        if (sceneLabelCache.TryGetValue(scene, out var cached) && cached.Language == lang)
            return cached.Display;

        string display = scene;
        try
        {
            var gm = GameManager.instance;
            var map = gm != null ? gm.gameMap : null;
            string baseScene = GameManager.GetBaseSceneName(scene);
            if (map != null && gm != null && !string.IsNullOrEmpty(baseScene))
            {
                var zone = MapZoneForScene(map, baseScene);
                if (zone != MapZone.NONE)
                {
                    string formatted = gm.GetFormattedMapZoneString(zone);
                    if (!string.IsNullOrWhiteSpace(formatted) &&
                        !formatted.StartsWith("!!", StringComparison.Ordinal) &&
                        !string.Equals(formatted, zone.ToString(), StringComparison.OrdinalIgnoreCase))
                    {
                        display = formatted.Trim() + " (" + baseScene + ")";
                    }
                    else
                    {
                        display = baseScene;
                    }
                }
                else
                {
                    display = baseScene;
                }
            }
        }
        catch
        {
            display = scene;
        }

        if (sceneLabelCache.Count > 256) sceneLabelCache.Clear();
        sceneLabelCache[scene] = (lang, display);
        return display;
    }
}
#endif
