#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using TMProOld;
using HarmonyLib;
using UnityEngine;

namespace SilkConnect.Room;

internal sealed class SsmpLocalNameplate : MonoBehaviour
{
    internal static void Install(Assembly assembly, Action<string> warn)
    {
        var manager = assembly.GetType("SSMP.Game.Client.PlayerManager");
        var create = manager == null ? null : AccessTools.DeclaredMethod(manager, "CreateUsername", new[] { typeof(GameObject) });
        if (assembly.ManifestModule.ModuleVersionId != SsmpRuntimeIdentity.ModuleMvid || create?.ReturnType != typeof(GameObject))
        {
            warn("SSMP local nameplate correction requires the verified SSMP 0.3.1 build.");
            return;
        }

        try
        {
            var harmony = new Harmony("org.silkconnect.local-nameplate");
            harmony.Patch(create, postfix: new HarmonyMethod(typeof(SsmpLocalNameplate), nameof(AfterCreate)));
            var add = AccessTools.DeclaredMethod(manager, "AddNameToPlayer");
            harmony.Patch(add, transpiler: new HarmonyMethod(typeof(SsmpLocalNameplate), nameof(StyleName)));
            harmony.Patch(create, transpiler: new HarmonyMethod(typeof(SsmpLocalNameplate), nameof(SkipInstanceOutline)));
        }
        catch (Exception error)
        {
            warn($"SSMP local nameplate correction could not be installed: {error}");
        }
    }

    // SSMP 0.3.1 calls ToUpper then TMP_Text.set_text on both new and pooled names.
    // Keep its team color and DisplayNames handling intact.
    private static IEnumerable<CodeInstruction> StyleName(IEnumerable<CodeInstruction> code)
    {
        var upper = AccessTools.Method(typeof(string), nameof(string.ToUpper), Type.EmptyTypes);
        var setter = AccessTools.PropertySetter(typeof(TMP_Text), nameof(TMP_Text.text));
        var setName = AccessTools.Method(typeof(SsmpLocalNameplate), nameof(SetName));
        foreach (var instruction in code)
        {
            if (instruction.Calls(upper)) { instruction.opcode = OpCodes.Nop; instruction.operand = null; }
            else if (instruction.Calls(setter)) { instruction.opcode = OpCodes.Call; instruction.operand = setName; }
            yield return instruction;
        }
    }

    // TMP's outline setters instantiate a renderer material for every player.
    // The verified CreateUsername method only sets these before AddNameToPlayer.
    private static IEnumerable<CodeInstruction> SkipInstanceOutline(IEnumerable<CodeInstruction> code)
    {
        var width = AccessTools.PropertySetter(typeof(TMP_Text), nameof(TMP_Text.outlineWidth));
        var color = AccessTools.PropertySetter(typeof(TMP_Text), nameof(TMP_Text.outlineColor));
        foreach (var instruction in code)
        {
            if (instruction.Calls(width) || instruction.Calls(color))
            {
                instruction.opcode = OpCodes.Pop; instruction.operand = null;
                yield return instruction;
                yield return new CodeInstruction(OpCodes.Pop);
            }
            else yield return instruction;
        }
    }

    // Presets adapted from HollowConnect OverheadNameFont, cea887f (GPL-3.0-only).
    private static Material? original, latin, cjk;

    internal static void ReleaseMaterials()
    {
        NameplateFallback.Release();
        if (latin != null) Destroy(latin);
        if (cjk != null) Destroy(cjk);
        original = latin = cjk = null;
    }

    private static void SetName(TMP_Text label, string name)
    {
        bool useCjk = NameplateRules.NeedsCjkPreset(name);
        string display = useCjk ? name : name.ToUpper();
        if (label.font != null && label.font.material != null)
        {
            var source = label.font.material;
            if (source != original) { ReleaseMaterials(); original = source; }
            var selected = NameplateFallback.Select(label.font, display);
            if (label.font != selected) label.font = selected;
            ref var preset = ref (useCjk ? ref cjk : ref latin);
            if (preset == null)
            {
                ShaderUtilities.GetShaderPropertyIDs();
                preset = new Material(source) { name = useCjk ? "SilkConnect CJK Name" : "SilkConnect Name",
                    hideFlags = HideFlags.HideAndDontSave };
                preset.SetColor(ShaderUtilities.ID_OutlineColor, Color.black);
                preset.SetFloat(ShaderUtilities.ID_OutlineWidth, useCjk ? .08f : .2f);
                if (useCjk) preset.SetFloat(ShaderUtilities.ID_FaceDilate, .16f);
            }
            label.fontSharedMaterial = preset;
        }
        label.text = display;
    }

    private static void AfterCreate(GameObject __0, GameObject __result)
    {
        // SSMP puts the local name under Hornet, whose X scale changes with facing.
        // A remote name is a sibling of the flipped sprite and needs no correction.
        if (__result != null && __0.GetComponent<HeroController>() != null)
            __result.AddComponent<SsmpLocalNameplate>();
    }

    private void LateUpdate()
    {
        var label = transform;
        if (label.lossyScale.x >= 0f) return;
        var scale = label.localScale;
        scale.x = -scale.x;
        label.localScale = scale;
    }
}
#endif
