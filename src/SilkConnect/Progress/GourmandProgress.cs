#if WITH_SSMP
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Progress;

internal static class GourmandProgress
{
    internal const string QuestName = "Great Gourmand";
    private const string Scene = "Song_09b";
    private const string Holder = "pale_oil_holder";
    internal const string ReceiptScene = "SilkConnect";
    internal const string OilReceipt = "GreatGourmand/PaleOil";
    private const string Oil = "Pale_Oil";
    private static readonly FieldInfo HolderQuest = AccessTools.Field(typeof(QuestRewardHolder), "quest");
    private static readonly FieldInfo HolderFlag = AccessTools.Field(typeof(QuestRewardHolder), "pickupPdBool");
    private static readonly MethodInfo RefreshHolder = AccessTools.Method(typeof(QuestRewardHolder), "UpdateState");
    private static readonly (string Item, string Given)[] Ingredients =
    {
        ("Mossberry Stew", nameof(PlayerData.GourmandGivenStew)),
        ("Vintage Nectar", nameof(PlayerData.GourmandGivenNectar)),
        ("Courier Supplies Gourmand", nameof(PlayerData.GourmandGivenMeat)),
        ("Coral Ingredient", nameof(PlayerData.GourmandGivenCoral)),
        ("Pickled Roach Egg", nameof(PlayerData.GourmandGivenEgg))
    };

    [ThreadStatic] private static CollectableItem? nativeReward;

    internal static void Install(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(QuestRewardHolder), "OnItemPickup"),
            prefix: new HarmonyMethod(typeof(GourmandProgress), nameof(BeginReward)),
            finalizer: new HarmonyMethod(typeof(GourmandProgress), nameof(EndReward)));
        harmony.Patch(AccessTools.Method(typeof(SavedItem), nameof(SavedItem.TryGet)),
            prefix: new HarmonyMethod(typeof(GourmandProgress), nameof(TryGetReward)));
    }

    private static bool IsHolder(QuestRewardHolder holder) => holder != null && holder.gameObject.scene.name == Scene &&
        holder.name == Holder && HolderFlag.GetValue(holder) is string flag && flag == nameof(PlayerData.GotGourmandReward) &&
        HolderQuest.GetValue(holder) is FullQuestBase quest && quest != null && quest.name == QuestName;

    private static void BeginReward(QuestRewardHolder __instance, out CollectableItem? __state)
    {
        __state = nativeReward;
        if (IsHolder(__instance) && QuestManager.GetQuest(QuestName)?.RewardItem is CollectableItem item && item.name == Oil)
            nativeReward = item;
    }

    private static void EndReward(CollectableItem? __state) => nativeReward = __state;

    private static bool TryGetReward(SavedItem __instance, ref bool __result)
    {
        if (nativeReward == null || !ReferenceEquals(__instance, nativeReward) || SceneData.instance is not { } scene)
            return true;
        // Consume the context before calling the inventory API, which broadcasts item events.
        var item = nativeReward;
        nativeReward = null;
        __result = HasOil(PlayerData.instance, scene) || TryGrantOil(item, scene, true);
        return false;
    }

    internal static bool HasOil(PlayerData player, SceneData scene) => player.GotGourmandReward ||
        scene.PersistentBools.GetValueOrDefault(ReceiptScene, OilReceipt);

    internal static bool TryGrantOil(CollectableItem item, SceneData scene, bool nativePopup)
    {
        if (item.name != Oil) return false;
        return ProgressRuntime.TryGrantCollectable(item, scene, ReceiptScene, OilReceipt, nativePopup);
    }

    internal static FullQuestBase? Resolve() => QuestManager.GetQuest(QuestName);

    internal static bool TryComplete(FullQuestBase quest, PlayerData player)
    {
        if (!quest.IsAccepted || quest.IsCompleted || !quest.IsAvailable ||
            quest.RewardItem is not CollectableItem oil || oil.name != Oil || quest.RewardCount != 1) return false;
        var items = Ingredients.Select(source => (Item: CollectableItemManager.GetItemByName(source.Item), source.Given)).ToArray();
        if (items.Any(source => source.Item == null)) return false;

        // The native servant applies each ingredient's delivery flag and consumes
        // the matching item there, before EndQuest runs with consumeCurrency=false.
        foreach (var source in items)
        {
            if (player.GetBool(source.Given)) continue;
            if (source.Item!.CollectedAmount > 0) source.Item.Consume(1, false);
            player.SetBool(source.Given, true);
        }
        if (!quest.TryEndQuest(null, false, true, false)) return false;
        return true;
    }

    internal static void MarkRewardCollected(PlayerData player, string scene)
    {
        player.SetBool(nameof(PlayerData.GotGourmandReward), true);
        if (scene != Scene) return;
        foreach (var holder in SceneManager.GetActiveScene().GetRootGameObjects()
                     .SelectMany(root => root.GetComponentsInChildren<QuestRewardHolder>(true)).Where(IsHolder))
            if (holder.isActiveAndEnabled) RefreshHolder.Invoke(holder, new object[] { true });
    }
}
#endif
