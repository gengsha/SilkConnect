#if WITH_SSMP
using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using SilkConnect.Progress;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

internal static class BeastflyHunt
{
    internal const string Wish = "Beastfly Hunt";
    private static SceneAdditiveLoadConditional? helperLoader;
    internal static bool Assisting => helperLoader != null && helperLoader.gameObject.scene == SceneManager.GetActiveScene();

    internal static QuestSaveState LocalWish(PlayerData player)
    {
        var data = player.QuestCompletionData.GetData(Wish);
        return new QuestSaveState(data.IsAccepted, data.IsCompleted);
    }

    internal static bool HasWish(PlayerData player) => LocalWish(player) is { IsAccepted: true } or { IsCompleted: true };

    // Reuse the scene's own loader so its door, player-data, mutual exclusion and unload rules still run.
    internal static bool TryAssist()
    {
        if (Assisting || SceneManager.GetSceneByName(BossOutcomeRules.BeastflyAdditive).isLoaded ||
            SceneManager.GetSceneByName("Bone_East_08_boss_golem").isLoaded ||
            SceneManager.GetSceneByName("Bone_East_08_boss_golem_rest").isLoaded ||
            CombatSceneObjects.Find("Boss Beastfly Loader[0]")?.GetComponent<SceneAdditiveLoadConditional>() is not { isActiveAndEnabled: true } loader ||
            CombatSceneObjects.Find("Boss Scene[0]/Lava Plats[0]") is not { } normal) return false;

        var type = typeof(SceneAdditiveLoadConditional);
        var tests = AccessTools.Field(type, "questTests");
        var alternate = AccessTools.Field(type, "loadAlt");
        if (AccessTools.Field(type, "sceneNameToLoad")?.GetValue(loader) is not BossOutcomeRules.BeastflyAdditive ||
            AccessTools.Field(type, "sceneLoaded")?.GetValue(loader) is not false ||
            AccessTools.Field(type, "loadOp")?.GetValue(loader) != null ||
            AccessTools.Field(type, "_additiveSceneLoads")?.GetValue(null) is not List<SceneAdditiveLoadConditional> loads ||
            loads.Contains(loader) ||
            tests?.GetValue(loader) is not QuestTest[] { Length: 1 } original || alternate == null ||
            AccessTools.Method(type, "TryTestLoad", Type.EmptyTypes) is not { } check ||
            AccessTools.Method(type, "LoadRoutine") is not { } load) return false;

        // The failed entry check latched the empty alternate. The async load still reads this selector.
        alternate.SetValue(loader, false);
        tests.SetValue(loader, Array.Empty<QuestTest>());
        try { if (check.Invoke(loader, null) is not true) return false; }
        finally { tests.SetValue(loader, original); }

        // A visit with no native boss skips LoadAll, leaving LoadInSequence set. Start would
        // silently return. Register only this loader and run its usual late-load coroutine.
        if (load.Invoke(loader, new object[] { true, loader }) is not IEnumerator routine) return false;
        loads.Add(loader);
        helperLoader = loader;
        loader.StartCoroutine(LoadAndSwap(routine, normal));
        return true;
    }

    private static IEnumerator LoadAndSwap(IEnumerator routine, Transform normal)
    {
        yield return routine;
        // The combat scene cache may have sampled the additive handle before activation.
        var arena = SceneManager.GetSceneByName(BossOutcomeRules.BeastflyAdditive);
        if (normal != null && Assisting && arena.isLoaded &&
            TransformPath.FindInScene(arena, "Boss Scene Beastfly[0]/Lava Plats[0]")?.gameObject.activeInHierarchy == true)
            normal.gameObject.SetActive(false);
    }
}
#endif
