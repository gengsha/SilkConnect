#if WITH_SSMP
using System;
using System.IO;
using System.Linq;
using BepInEx.Bootstrap;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using TMProOld;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilkConnect.Room;

// Offline title-screen comparison, adapted from HollowConnect NameFontProbe
// (cea887fdc88f9a132ce1bad31a38a73061316de2, GPL-3.0-only).
internal static class NameplateProbe
{
    internal static JObject Run()
    {
        if (!TestRuntime.IsRoomTest) throw new InvalidOperationException();
        var assembly = Chainloader.PluginInfos["ssmp"].Instance.GetType().Assembly;
        var type = assembly.GetType("SSMP.Game.Client.PlayerManager", true);
        var constructor = AccessTools.GetDeclaredConstructors(type).Single(c => c.GetParameters().Length == 3);
        var args = constructor.GetParameters();
        var settings = Activator.CreateInstance(args[0].ParameterType);
        AccessTools.Property(args[0].ParameterType, "DisplayNames").SetValue(settings, true);
        var manager = constructor.Invoke(new[] { settings, null, Activator.CreateInstance(args[2].ParameterType) });
        var add = AccessTools.DeclaredMethod(type, "AddNameToPlayer");
        var team = add.GetParameters()[2].ParameterType;
        var font = (TMP_FontAsset)AccessTools.Field(assembly.GetType("SSMP.Ui.Resources.FontManager"), "InGameNameFont").GetValue(null);
        if (font == null) throw new InvalidOperationException("SSMP name font missing");
        ShaderUtilities.GetShaderPropertyIDs();
        int width = ShaderUtilities.ID_OutlineWidth, fill = ShaderUtilities.ID_FaceDilate;
        var originalFallbacks = font.fallbackFontAssets?.ToArray() ?? Array.Empty<TMP_FontAsset>();
        var originalGlobal = TMP_Settings.fallbackFontAssets?.ToArray() ?? Array.Empty<TMP_FontAsset>();
        var originals = (font.fallbackFontAssets ?? new()).Concat(TMP_Settings.fallbackFontAssets ?? new()).Prepend(font)
            .Where(f => f != null).Distinct().Select(f => (m: f.material, w: f.material.GetFloat(width), d: f.material.GetFloat(fill))).ToArray();
        var root = new GameObject("Nameplate preview");
        var previous = RenderTexture.active;
        var target = RenderTexture.GetTemporary(1280, 540, 24);
        var image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);

        try
        {
            var camera = root.AddComponent<Camera>();
            camera.enabled = false; camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color32(24, 94, 172, 255);
            camera.orthographic = true; camera.orthographicSize = 4.5f;
            camera.cullingMask = 1 << 30; camera.targetTexture = target;
            root.transform.position = new Vector3(0, 0, -10);
            var samples = new[] { "樱羽艾玛", "さくらの騎士", "Sora桜", "小骑士Knight", "Knight" };
            var rows = new JArray();
            Material? cjk = null, latin = null;
            TextMeshPro? recycled = null;
            for (int i = 0; i < samples.Length; i++)
            {
                var name = samples[i];
                var tint = Enum.ToObject(team, i == 2 ? 3 : 0);
                Color prior = Color.white;
                for (int column = 0; column < 2; column++)
                {
                    var parent = new GameObject("Name sample");
                    parent.transform.SetParent(root.transform, false);
                    parent.transform.position = new Vector3(column == 0 ? -4.5f : 4.5f, 1.5f - 1.5f * i, 0);
                    add.Invoke(manager, new object[] { parent, name, tint });
                    var label = parent.GetComponentInChildren<TextMeshPro>();
                    if (column == 0)
                    {
                        // Same preset and team color; only disable the new font fallback on the left.
                        var preset = label.fontSharedMaterial;
                        label.font = font;
                        label.fontSharedMaterial = preset;
                        prior = label.color;
                    }
                    label.ForceMeshUpdate();
                    foreach (var t in parent.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = 30;
                    if (column == 0) continue;
                    bool east = i < 4;
                    var glyphs = label.textInfo.characterInfo.Take(label.textInfo.characterCount).Where(g => g.isVisible).ToArray();
                    var material = label.fontSharedMaterial;
                    string rendered = new string(glyphs.Select(g => g.character).ToArray());
                    if (east) cjk ??= material; else latin = material;
                    recycled = label;
                    rows.Add(new JObject { ["name"] = label.text, ["fonts"] = string.Join(",", glyphs.Select(g => g.fontAsset.name).Distinct()),
                        ["rendered"] = rendered, ["ok"] = label.text == (east ? name : "KNIGHT") && rendered == label.text &&
                            label.color == prior && label.font.atlas == font.atlas &&
                            material == (east ? cjk : latin) && glyphs.Length == name.Length &&
                            glyphs.All(g => g.material.mainTexture == g.fontAsset.atlas && Mathf.Approximately(g.material.GetFloat(width), east ? .08f : .2f) &&
                                (!east || Mathf.Approximately(g.material.GetFloat(fill), .16f))) });
                }
            }
            Canvas.ForceUpdateCanvases();
            camera.Render(); RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); image.Apply();
            var path = Path.Combine(Path.GetDirectoryName(TestRuntime.GetArgumentValue("--silkconnect-event-log")), "names.png");
            File.WriteAllBytes(path, image.EncodeToPNG());
            var owner = recycled!.transform.parent.gameObject;
            add.Invoke(manager, new object[] { owner, "Sora桜", Enum.ToObject(team, 0) });
            recycled.ForceMeshUpdate();
            bool reused = recycled.fontSharedMaterial == cjk && recycled.text == "Sora桜" &&
                recycled.textInfo.characterInfo[4].character == '桜';
            add.Invoke(manager, new object[] { owner, "□", Enum.ToObject(team, 0) });
            recycled.ForceMeshUpdate();
            bool literalSquare = recycled.text == "□" && recycled.textInfo.characterInfo[0].character == '□';
            add.Invoke(manager, new object[] { owner, "Knight", Enum.ToObject(team, 0) });
            return new JObject { ["path"] = path, ["rows"] = rows, ["matched"] = TMP_Settings.matchMaterialPreset,
                ["literalSquare"] = literalSquare, ["reuse"] = literalSquare && reused && recycled.fontSharedMaterial == latin && recycled.text == "KNIGHT" && recycled.font == font,
                ["unchanged"] = originalFallbacks.SequenceEqual(font.fallbackFontAssets ?? new()) &&
                    originalGlobal.SequenceEqual(TMP_Settings.fallbackFontAssets ?? new()) && originals.All(x => x.m.GetFloat(width) == x.w && x.m.GetFloat(fill) == x.d) };
        }
        finally
        {
            root.GetComponent<Camera>().targetTexture = null;
            RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target);
            Object.Destroy(image); Object.Destroy(root);
        }
    }
}
#endif
