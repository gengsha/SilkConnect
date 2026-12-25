#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilkConnect.Room;

internal static class BuildYourOwnBenchCompatibility
{
    private static Action<string>? log;
    private static Type tweenType = null!;

    internal static void Install(Harmony hooks, Type plugin, Action<string> logger)
    {
        var acquire = AccessTools.DeclaredMethod(plugin, "AcquireBenchPrefabFromSceneBundle");
        var iterator = acquire?.GetCustomAttribute<IteratorStateMachineAttribute>()?.StateMachineType
            ?? throw new MissingMethodException(plugin.FullName, "AcquireBenchPrefabFromSceneBundle iterator");
        tweenType = Type.GetType("iTween, Assembly-CSharp-firstpass", true)!;
        hooks.Patch(AccessTools.DeclaredMethod(iterator, "MoveNext"),
            transpiler: new HarmonyMethod(typeof(BuildYourOwnBenchCompatibility), nameof(ReplaceClone)));
        log = logger;
    }

    internal static void Release() => log = null;

    private static IEnumerable<CodeInstruction> ReplaceClone(IEnumerable<CodeInstruction> instructions)
    {
        var code = new List<CodeInstruction>(instructions);
        int match = -1;
        for (int i = 0; i + 1 < code.Count; i++)
        {
            if (code[i].opcode != OpCodes.Call || code[i].operand is not MethodInfo call ||
                call.DeclaringType != typeof(Object) || call.Name != nameof(Object.Instantiate) ||
                call.ReturnType != typeof(GameObject) || call.GetParameters().Length != 1 ||
                code[i + 1].opcode != OpCodes.Stsfld || code[i + 1].operand is not FieldInfo field ||
                field.DeclaringType?.FullName != "BenchPrefabHolder" || field.Name != "BenchPrefab") continue;
            if (match >= 0) throw new AmbiguousMatchException("Multiple bench template clones");
            match = i;
        }
        if (match < 0) throw new MissingMethodException("Bench template clone not found");
        // Keep the original instruction's labels and exception blocks.
        code[match].operand = AccessTools.DeclaredMethod(typeof(BuildYourOwnBenchCompatibility), nameof(CloneTemplate));
        return code;
    }

    private static GameObject CloneTemplate(GameObject source)
    {
        // Runtime tweens reference argument tables keyed to the original object. A clone
        // cannot reuse those entries, and disabling it *after* Instantiate is too late.
        var staging = new GameObject("SilkConnect.BenchStaging");
        try
        {
            staging.SetActive(false);
            var clone = Object.Instantiate(source, staging.transform, true);
            clone.SetActive(false);
            var tweens = clone.GetComponentsInChildren(tweenType, true);
            foreach (var tween in tweens) Object.DestroyImmediate(tween);
            clone.transform.SetParent(null, true);
            log?.Invoke($"[compat] bench.template removedTweens={tweens.Length} inactive={!clone.activeSelf} restBench={clone.GetComponentInChildren<RestBench>(true) != null}");
            return clone;
        }
        finally { Object.Destroy(staging); }
    }
}
#endif
