#if WITH_SSMP
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using TeamCherry.Localization;
using UnityEngine;

namespace SilkConnect.Progress;

internal static class SharedItemProgress
{
    private const string PouchSprite = "Inv_tool_pouch_upgrade";
    private const string KitSprite = "icon_tool_kit_upgrade";
    private static readonly FieldInfo ShopFlagField = AccessTools.Field(typeof(ShopItem), "playerDataBoolName");
    private static readonly FieldInfo ShopSavedItemField = AccessTools.Field(typeof(ShopItem), "savedItem");
    private static readonly MethodInfo ProcessQueuedCompletionsMethod =
        AccessTools.Method(typeof(QuestBoardInteractable), "ProcessQueuedCompletions");
    private static FieldInfo? questBoardThisField;
    private static FieldInfo? questBoardQuestField;
    private static FieldInfo? getQuestRewardStoreField;
    private static FieldInfo? getQuestRewardV2StoreField;
    private static Func<ProgressId, ShopItem, Action?, bool>? deferSharedShopPurchase;
    private static Action<string>? log;

    internal static void Install(Harmony harmony, Func<ProgressId, ShopItem, Action?, bool> deferPurchase,
        Action<string> logger)
    {
        deferSharedShopPurchase = deferPurchase;
        log = logger;

        harmony.Patch(AccessTools.Method(typeof(ShopItem), nameof(ShopItem.SetPurchased)),
            prefix: new HarmonyMethod(typeof(SharedItemProgress), nameof(BeforeShopPurchase)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(ShopItem), nameof(ShopItem.IsPurchased)),
            postfix: new HarmonyMethod(typeof(SharedItemProgress), nameof(AfterShopIsPurchased)));

        PatchQuestBoardReward(harmony);
        PatchGetQuestReward(harmony);

        harmony.Patch(AccessTools.Method(typeof(SavedItemGet), nameof(SavedItemGet.OnEnter)),
            prefix: new HarmonyMethod(typeof(SharedItemProgress), nameof(BeforeSavedItemGet)));
        harmony.Patch(AccessTools.Method(typeof(CreateObject), nameof(CreateObject.OnEnter)),
            prefix: new HarmonyMethod(typeof(SharedItemProgress), nameof(BeforeCreateObject)));
    }

    private static void PatchQuestBoardReward(Harmony harmony)
    {
        foreach (var nested in typeof(QuestBoardInteractable).GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
        {
            var method = nested.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .FirstOrDefault(candidate => candidate.Name.Contains("ProcessQueuedCompletions", StringComparison.Ordinal));
            if (method == null) continue;
            var thisField = nested.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .FirstOrDefault(field => field.FieldType == typeof(QuestBoardInteractable));
            var questField = nested.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .FirstOrDefault(field => field.FieldType == typeof(FullQuestBase));
            if (thisField == null || questField == null) continue;
            questBoardThisField = thisField;
            questBoardQuestField = questField;
            harmony.Patch(method,
                prefix: new HarmonyMethod(typeof(SharedItemProgress), nameof(BeforeQuestBoardReward)));
            return;
        }
        log?.Invoke("[progress] warning: QuestBoardInteractable reward callback was not found for deduplication");
    }

    private static void PatchGetQuestReward(Harmony harmony)
    {
        var rewardType = AccessTools.TypeByName("QuestPlaymakerActions.GetQuestReward");
        if (rewardType != null)
        {
            getQuestRewardStoreField = AccessTools.Field(rewardType, "StoreReward");
            var method = AccessTools.Method(rewardType, "DoQuestAction", new[] { typeof(FullQuestBase) });
            if (method != null && getQuestRewardStoreField != null)
                harmony.Patch(method,
                    postfix: new HarmonyMethod(typeof(SharedItemProgress), nameof(AfterGetQuestReward)));
        }

        var rewardV2Type = AccessTools.TypeByName("QuestPlaymakerActions.GetQuestRewardV2");
        if (rewardV2Type != null)
        {
            getQuestRewardV2StoreField = AccessTools.Field(rewardV2Type, "StoreReward");
            var method = AccessTools.Method(rewardV2Type, "DoQuestAction", new[] { typeof(FullQuestBase) });
            if (method != null && getQuestRewardV2StoreField != null)
                harmony.Patch(method,
                    postfix: new HarmonyMethod(typeof(SharedItemProgress), nameof(AfterGetQuestRewardV2)));
        }
    }

    internal static bool HasShopCollectableReceipt(ShopCollectableSource source, SceneData data) =>
        data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, source.ReceiptKey);

    internal static bool HasShopCollectableClaim(ShopCollectableSource source, PlayerData player, SceneData data)
    {
        if (player.GetBool(source.Flag) || HasShopCollectableReceipt(source, data)) return true;
        if (source.WorldFlag != null && player.GetBool(source.WorldFlag)) return true;
        if (source.WorldScene != null && source.WorldMarker != null &&
            data.PersistentBools.GetValueOrDefault(source.WorldScene, source.WorldMarker)) return true;
        return false;
    }

    internal static bool HasUpgradeReceipt(UpgradeSource source, SceneData data) =>
        data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, source.ReceiptKey);

    internal static void RecordUpgradeReceipt(UpgradeSource source, SceneData data) =>
        data.PersistentBools.SetValue(new PersistentItemData<bool>
        {
            SceneName = ProgressCatalog.ReceiptScene, ID = source.ReceiptKey, Value = true
        });

    internal static bool HasUpgradeClaim(UpgradeSource source, PlayerData player, SceneData data) => source.SourceType switch
    {
        UpgradeSourceType.ShopBool => player.GetBool(source.Key) || HasUpgradeReceipt(source, data),
        UpgradeSourceType.QuestCompletion =>
            QuestProgress.HasNativeRewardClaim(source.Key, source.Id, player, data) || HasUpgradeReceipt(source, data),
        UpgradeSourceType.PlayerDataIntMin =>
            player.GetInt(source.Key) >= source.MinValue || HasUpgradeReceipt(source, data),
        UpgradeSourceType.PersistentBool =>
            data.PersistentBools.GetValueOrDefault(source.Scene, source.Key) || HasUpgradeReceipt(source, data),
        _ => false
    };

    // Removed from the room catalog, but earlier releases could actually grant
    // this slot and save both flags. They identify the same historical upgrade.
    internal static int RetiredPouchCount(PlayerData player, SceneData data) =>
        FragmentRules.CountRetiredBellhartPouch(player.PurchasedBelltownToolPouch,
            data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, "Upgrade/ToolPouchBellhart"));

    internal static bool HasToolClaim(ToolSource source)
    {
        if (ToolItemManager.GetToolByName(source.Asset)?.IsUnlocked == true) return true;
        if (source.ReplacedBy != ProgressId.None && TryFindTool(source.ReplacedBy, out var replacement) &&
            ToolItemManager.GetToolByName(replacement.Asset)?.IsUnlocked == true) return true;
        return false;
    }

    internal static bool IsToolSuperseded(string assetName)
    {
        foreach (var source in ProgressCatalog.Tools)
        {
            if (source.Asset != assetName || source.ReplacedBy == ProgressId.None) continue;
            if (TryFindTool(source.ReplacedBy, out var replacement) &&
                ToolItemManager.GetToolByName(replacement.Asset)?.IsUnlocked == true)
                return true;
        }
        return false;
    }

    internal static bool TryFindTool(ProgressId id, out ToolSource found)
    {
        foreach (var source in ProgressCatalog.Tools)
            if (source.Id == id)
            {
                found = source;
                return true;
            }
        found = default;
        return false;
    }

    internal static bool CanApplyRemote(GameManager manager, PlayerData player) =>
        StoryGateGuard.CanApplyRemote(manager, player, UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);

    internal static bool TryGrantShopCollectable(ShopCollectableSource source, GameManager manager, PlayerData player,
        SceneData data, out ICollectableUIMsgItem popup)
    {
        popup = null!;
        if (!CanApplyRemote(manager, player) || HasShopCollectableClaim(source, player, data)) return false;
        var item = CollectableItemManager.GetItemByName(source.Item);
        if (item == null || !ProgressRuntime.TryGrantCollectable(item, data, ProgressCatalog.ReceiptScene,
                source.ReceiptKey, false)) return false;

        manager.SetPlayerDataBool(source.Flag, true);
        if (source.WorldFlag != null) manager.SetPlayerDataBool(source.WorldFlag, true);
        if (source.WorldScene != null && source.WorldMarker != null)
        {
            data.PersistentBools.SetValue(new PersistentItemData<bool>
            {
                SceneName = source.WorldScene, ID = source.WorldMarker, Value = true
            });
        }
        CollectableItemManager.IncrementVersion();
        popup = item;
        return true;
    }

    internal static int KnownUpgradeCount(UpgradeKind kind, PlayerData player, SceneData data) =>
        ProgressCatalog.Upgrades.Count(source => source.Kind == kind && HasUpgradeClaim(source, player, data)) +
        (kind == UpgradeKind.ToolPouch ? RetiredPouchCount(player, data) : 0);

    internal static bool TryGrantUpgrade(UpgradeSource source, GameManager manager, PlayerData player, SceneData data,
        out ICollectableUIMsgItem popup, out UnionGrantBlock block)
    {
        popup = null!;
        block = UnionGrantBlock.None;
        if (!CanApplyRemote(manager, player) || HasUpgradeClaim(source, player, data)) return false;

        int current = player.GetInt(source.PlayerDataInt);
        int known = KnownUpgradeCount(source.Kind, player, data);
        block = FragmentRules.UpgradeBlock(source.Kind, current, known);
        if (block != UnionGrantBlock.None) return false;

        player.SetInt(source.PlayerDataInt, current + 1);
        if (source.SourceType == UpgradeSourceType.ShopBool) manager.SetPlayerDataBool(source.Key, true);
        RecordUpgradeReceipt(source, data);
        CollectableItemManager.IncrementVersion();
        if (source.Kind == UpgradeKind.ToolPouch) ToolItemManager.SendEquippedChangedEvent(true);
        popup = new UpgradePopup(source.Kind);
        return true;
    }

    internal static bool TryGrantTool(ToolSource source, GameManager manager, PlayerData player,
        out ICollectableUIMsgItem popup)
    {
        popup = null!;
        if (!CanApplyRemote(manager, player) || HasToolClaim(source)) return false;
        var tool = ToolItemManager.GetToolByName(source.Asset);
        if (tool == null || tool.Type == ToolItemType.Skill || tool.IsUnlocked) return false;
        tool.Unlock(null, ToolItem.PopupFlags.None);
        if (!tool.IsUnlocked) return false;
        CollectableItemManager.IncrementVersion();
        popup = tool;
        return true;
    }

    internal static bool TryMatchShopItem(ShopItem item, out ProgressId id)
    {
        id = ProgressId.None;
        if (item == null) return false;
        string name = item.name;
        string? pdBool = ShopFlagField.GetValue(item) as string;

        foreach (var source in ProgressCatalog.ShopCollectables)
            if (source.MatchesShopAsset(name, pdBool))
            {
                id = source.Id;
                return true;
            }
        foreach (var fragment in ProgressCatalog.Fragments)
            if (fragment.MatchesShopAsset(name, pdBool))
            {
                id = fragment.Id;
                return true;
            }
        foreach (var upgrade in ProgressCatalog.Upgrades)
            if (upgrade.MatchesShopAsset(name, pdBool))
            {
                id = upgrade.Id;
                return true;
            }
        if (ShopSavedItemField.GetValue(item) is ToolItem tool && tool != null && tool.Type != ToolItemType.Skill)
        {
            foreach (var source in ProgressCatalog.Tools)
                if (source.Asset == tool.name)
                {
                    id = source.Id;
                    return true;
                }
        }
        return false;
    }

    internal static bool HasShopItemClaim(ProgressId id, PlayerData player, SceneData data)
    {
        foreach (var source in ProgressCatalog.ShopCollectables)
            if (source.Id == id) return HasShopCollectableClaim(source, player, data);
        foreach (var fragment in ProgressCatalog.Fragments)
            if (fragment.Id == id) return FragmentProgress.HasClaim(fragment, player, data);
        foreach (var upgrade in ProgressCatalog.Upgrades)
            if (upgrade.Id == id) return HasUpgradeClaim(upgrade, player, data);
        foreach (var tool in ProgressCatalog.Tools)
            if (tool.Id == id) return HasToolClaim(tool);
        return false;
    }

    internal static bool TryGrantShopItem(ProgressId id, ShopItem? shopItem, GameManager manager, HeroController hero,
        PlayerData player, SceneData data, string scene, out ICollectableUIMsgItem popup, out UnionGrantBlock block)
    {
        popup = null!;
        block = UnionGrantBlock.None;
        foreach (var source in ProgressCatalog.ShopCollectables)
            if (source.Id == id)
                return TryGrantShopCollectable(source, manager, player, data, out popup);

        foreach (var fragment in ProgressCatalog.Fragments)
            if (fragment.Id == id)
            {
                if (!FragmentProgress.TryGrant(fragment, manager, hero, player, data, scene, out bool upgraded, out block))
                    return false;
                popup = new FragmentPopup(fragment.Kind, upgraded);
                return true;
            }

        foreach (var upgrade in ProgressCatalog.Upgrades)
            if (upgrade.Id == id)
                return TryGrantUpgrade(upgrade, manager, player, data, out popup, out block);

        foreach (var tool in ProgressCatalog.Tools)
            if (tool.Id == id)
            {
                if (!TryGrantTool(tool, manager, player, out popup)) return false;
                EnsureShopBool(shopItem, manager);
                return true;
            }

        return false;
    }

    private static void EnsureShopBool(ShopItem? item, GameManager? manager)
    {
        if (item == null || manager == null) return;
        if (ShopFlagField.GetValue(item) is string flag && !string.IsNullOrEmpty(flag))
            manager.SetPlayerDataBool(flag, true);
    }

    private static bool BeforeShopPurchase(ShopItem __instance, Action? __0)
    {
        if (PlayerData.instance is not { } player || SceneData.instance is not { } data) return true;
        if (!TryMatchShopItem(__instance, out var id)) return true;

        if (!HasShopItemClaim(id, player, data))
            return deferSharedShopPurchase?.Invoke(id, __instance, __0) != true;

        // Already claimed (either locally or remotely while the confirmation dialog stayed open).
        // Finish the UI callback without charging currency or required items again.
        EnsureShopBool(__instance, GameManager.instance);
        __0?.Invoke();
        return false;
    }

    private static void AfterShopIsPurchased(ShopItem __instance, ref bool __result)
    {
        if (__result || __instance == null) return;
        if (ShopSavedItemField.GetValue(__instance) is ToolItem tool && tool != null && IsToolSuperseded(tool.name))
        {
            __result = true;
            return;
        }
        if (PlayerData.instance is not { } player || SceneData.instance is not { } data) return;
        string name = __instance.name;
        string? pdBool = ShopFlagField.GetValue(__instance) as string;
        foreach (var source in ProgressCatalog.ShopCollectables)
            if (source.MatchesShopAsset(name, pdBool) && HasShopCollectableClaim(source, player, data))
            {
                __result = true;
                return;
            }
    }

    private static bool HasCoopQuestRewardReceipt(string questName, SceneData data)
    {
        foreach (var fragment in ProgressCatalog.Fragments)
            if (fragment.SourceType == FragmentSourceType.QuestCompletion && fragment.Key == questName)
                return FragmentProgress.HasReceipt(fragment, data);
        foreach (var upgrade in ProgressCatalog.Upgrades)
            if (upgrade.SourceType == UpgradeSourceType.QuestCompletion && upgrade.Key == questName)
                return HasUpgradeReceipt(upgrade, data);
        foreach (var pickup in ProgressCatalog.Pickups)
            if (pickup.LinkedQuest == questName)
                return data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, pickup.ReceiptKey) ||
                    data.PersistentBools.GetValueOrDefault(pickup.Scene, pickup.Marker);
        return false;
    }

    private static bool BeforeQuestBoardReward(object __instance)
    {
        if (questBoardThisField == null || questBoardQuestField == null || ProcessQueuedCompletionsMethod == null ||
            SceneData.instance is not { } data) return true;
        if (questBoardQuestField.GetValue(__instance) is not FullQuestBase quest || quest == null) return true;
        if (!HasCoopQuestRewardReceipt(quest.name, data)) return true;

        if (questBoardThisField.GetValue(__instance) is QuestBoardInteractable board && board != null)
        {
            log?.Invoke($"[progress] skipped duplicate quest board reward quest={quest.name}");
            board.ExecuteDelayed(1f, () => ProcessQueuedCompletionsMethod.Invoke(board, null));
            return false;
        }
        return true;
    }

    private static void AfterGetQuestReward(object __instance, FullQuestBase? __0)
    {
        if (__0 == null || getQuestRewardStoreField == null || SceneData.instance is not { } data) return;
        if (!HasCoopQuestRewardReceipt(__0.name, data)) return;
        if (getQuestRewardStoreField.GetValue(__instance) is FsmObject store)
        {
            store.Value = null;
            log?.Invoke($"[progress] skipped duplicate fsm quest reward quest={__0.name}");
        }
    }

    private static void AfterGetQuestRewardV2(object __instance, FullQuestBase? __0)
    {
        if (__0 == null || getQuestRewardV2StoreField == null || SceneData.instance is not { } data) return;
        if (!HasCoopQuestRewardReceipt(__0.name, data)) return;
        if (getQuestRewardV2StoreField.GetValue(__instance) is FsmObject store)
        {
            store.Value = null;
            log?.Invoke($"[progress] skipped duplicate fsm quest reward quest={__0.name}");
        }
    }

    private static bool BeforeSavedItemGet(SavedItemGet __instance)
    {
        if (__instance == null || __instance.Owner == null || SceneData.instance is not { } data) return true;
        if (__instance.Item?.Value is not SavedItem saved || saved == null) return true;
        if (saved.name != "Tool Pouch Pickup") return true;

        string scene = GameManager.GetBaseSceneName(__instance.Owner.scene.name);
        ProgressId targetId = scene switch
        {
            "Bone_12" => ProgressId.ToolPouchPinGallery,
            "Aqueduct_05_caravan" => ProgressId.ToolPouchCaravan,
            _ => ProgressId.None
        };
        if (targetId == ProgressId.None) return true;

        foreach (var upgrade in ProgressCatalog.Upgrades)
        {
            if (upgrade.Id != targetId) continue;
            if (!HasUpgradeReceipt(upgrade, data)) return true;
            log?.Invoke($"[progress] skipped duplicate tool pouch id={targetId} scene={scene}");
            __instance.Finish();
            return false;
        }
        return true;
    }

    private static bool BeforeCreateObject(CreateObject __instance)
    {
        if (__instance == null || __instance.Owner == null || SceneData.instance is not { } data) return true;
        if (__instance.gameObject?.Value is not GameObject prefab || prefab == null ||
            prefab.name.IndexOf("Silk Spool", StringComparison.OrdinalIgnoreCase) < 0) return true;

        string scene = GameManager.GetBaseSceneName(__instance.Owner.scene.name);
        string state = __instance.State?.Name ?? "";
        if (scene == "Coral_Judge_Arena" && state == "Award Spool Piece")
        {
            foreach (var fragment in ProgressCatalog.Fragments)
            {
                if (fragment.Id != ProgressId.SpoolCaravanJudge) continue;
                if (!FragmentProgress.HasReceipt(fragment, data)) return true;
                log?.Invoke("[progress] skipped duplicate npc spool id=SpoolCaravanJudge");
                if (GameManager.instance != null)
                    GameManager.instance.ExecuteDelayed(0.2f, () => EventRegister.SendEvent("SILK SPOOL UI END"));
                else
                    EventRegister.SendEvent("SILK SPOOL UI END");
                __instance.Finish();
                return false;
            }
        }
        else if (scene == "Ward_09" && state == "Get Spool Piece")
        {
            foreach (var fragment in ProgressCatalog.Fragments)
            {
                if (fragment.Id != ProgressId.SpoolQuestSaveSherma) continue;
                if (!FragmentProgress.HasReceipt(fragment, data)) return true;
                log?.Invoke("[progress] skipped duplicate quest spool id=SpoolQuestSaveSherma");
                __instance.Finish();
                return false;
            }
        }
        return true;
    }

    private sealed class UpgradePopup : ICollectableUIMsgItem, IInventoryAtlasPopup
    {
        private readonly UpgradeKind kind;
        private Sprite? icon;

        internal UpgradePopup(UpgradeKind kind) => this.kind = kind;

        bool IInventoryAtlasPopup.TryPrepare(out string? failure) =>
            NativeInventoryAtlas.TryGetSprite(kind == UpgradeKind.ToolPouch ? PouchSprite : KitSprite,
                out icon, out failure);

        public Sprite GetUIMsgSprite() => icon!;

        public string GetUIMsgName() => new LocalisedString("UI",
            kind == UpgradeKind.ToolPouch ? "INV_MSG_TOOLPOUCH_UPGRADE" : "INV_MSG_TOOLKIT");

        public float GetUIMsgIconScale() => 1f;
        public bool HasUpgradeIcon() => true;
        public UnityEngine.Object GetRepresentingObject() => null!;
    }
}
#endif
