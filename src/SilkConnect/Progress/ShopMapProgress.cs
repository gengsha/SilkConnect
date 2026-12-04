#if WITH_SSMP
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace SilkConnect.Progress;

internal static class ShopMapProgress
{
    private const string StockPath = "Assets/Data Assets/Shop Items/Mapper Stock.asset";
    private const string StockBundle = "/mapperstock.asset.bundle";
    private static readonly FieldInfo SpawnedShop = AccessTools.Field(typeof(ShopOwnerBase), "_spawnedShop");
    private static readonly FieldInfo FlagField = AccessTools.Field(typeof(ShopItem), "playerDataBoolName");
    private static Func<ShopMapSource, ShopItem, Action?, bool>? deferSharedPurchase;
    private static AsyncOperationHandle<ShopItemList> stock;
    private static AsyncOperationHandle<IResourceLocator>? initialization;
    private static bool stockUnavailable;

    internal static void Install(Harmony harmony, Func<ShopMapSource, ShopItem, Action?, bool> deferPurchase)
    {
        deferSharedPurchase = deferPurchase;
        harmony.Patch(AccessTools.Method(typeof(ShopItem), nameof(ShopItem.SetPurchased)),
            prefix: new HarmonyMethod(typeof(ShopMapProgress), nameof(BeforePurchase)));
    }

    internal static bool IsShopOpen()
    {
        if (SpawnedShop.GetValue(null) is not ShopMenuStock shop || shop == null || !shop.isActiveAndEnabled) return false;
        return shop.GetComponents<PlayMakerFSM>().Any(fsm => fsm.isActiveAndEnabled && fsm.FsmName == "shop_control" &&
            fsm.ActiveStateName is not ("Init" or "Idle"));
    }

    internal static bool HasClaim(ShopMapSource source, PlayerData player) => player.GetBool(source.Flag);

    internal static bool Matches(ShopMapSource source, ShopItem item) =>
        item != null && item.name == source.Asset && FlagField.GetValue(item) as string == source.Flag;

    private static bool BeforePurchase(ShopItem __instance, Action? __0)
    {
        if (PlayerData.instance is not { } player) return true;
        foreach (var source in ProgressCatalog.ShopMaps)
        {
            if (!Matches(source, __instance)) continue;
            if (!HasClaim(source, player)) return deferSharedPurchase?.Invoke(source, __instance, __0) != true;
            // This exact map may already be owned when a still-open confirmation executes.
            // Continue the caller's UI callback without charging or invoking acquisition again.
            __0?.Invoke();
            return false;
        }
        return true;
    }

    internal static ShopItem? Resolve(ShopMapSource source)
    {
        if (stockUnavailable) return null;
        if (!stock.IsValid())
        {
            initialization ??= Addressables.InitializeAsync(false);
            var init = initialization.Value;
            if (!init.IsDone) return null;
            bool initialized = init.Status == AsyncOperationStatus.Succeeded;
            Addressables.Release(init);
            initialization = null;
            var location = initialized ? NativeInventoryAtlas.FindBundle(StockBundle) : null;
            if (location == null)
            {
                stockUnavailable = true;
                return null;
            }
            stock = Addressables.LoadAssetAsync<ShopItemList>(new ResourceLocationBase(StockPath, StockPath,
                typeof(BundledAssetProvider).FullName, typeof(ShopItemList), location));
        }
        return stock.IsDone && stock.Status == AsyncOperationStatus.Succeeded && stock.Result != null
            ? stock.Result.ShopItems.SingleOrDefault(item => Matches(source, item))
            : null;
    }

    internal static bool TryGrant(ShopMapSource source, ShopItem item, GameManager manager, PlayerData player,
        out ICollectableUIMsgItem popup)
    {
        popup = null!;
        if (!Matches(source, item) || item.ItemSprite == null || HasClaim(source, player) || manager.IsMemoryScene() ||
            player.IsCurrentCrestTemp || player.CurrentCrestID is "Cloakless" or "Cursed") return false;
        manager.SetPlayerDataBool(source.Flag, true);
        if (!HasClaim(source, player)) return false;
        // Setup updates map availability. UpdateGameMap also inks visited rooms and is left to local play.
        if (manager.gameMap != null) manager.gameMap.SetupMap(false);
        manager.CheckMapAchievements();
        CollectableItemManager.IncrementVersion();
        popup = new MapPopup(item);
        return true;
    }

    private sealed class MapPopup : ICollectableUIMsgItem
    {
        private readonly ShopItem item;
        internal MapPopup(ShopItem item) => this.item = item;

        public Sprite GetUIMsgSprite() => item.ItemSprite;
        public string GetUIMsgName() => item.DisplayName;
        public float GetUIMsgIconScale() => item.ItemSpriteScale;
        public bool HasUpgradeIcon() => false;
        public UnityEngine.Object GetRepresentingObject() => item;
    }
}
#endif
