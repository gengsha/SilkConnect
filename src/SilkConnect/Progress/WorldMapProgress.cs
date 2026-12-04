#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace SilkConnect.Progress;

internal static class WorldMapProgress
{
    private const string BundleSuffix = "/fakecollectables.bundle";
    private static readonly FieldInfo LinkedPdBool = AccessTools.Field(typeof(PlayerDataCollectable), "linkedPDBool");
    private static AsyncOperationHandle<IResourceLocator>? initialization;
    private static IResourceLocation? bundleLocation;
    private static bool bundleUnavailable;
    private static readonly Dictionary<ProgressId, AsyncOperationHandle<PlayerDataCollectable>> Handles = new();
    private static readonly Dictionary<ProgressId, PlayerDataCollectable?> Resolved = new();

    internal static bool HasClaim(WorldMapSource source, PlayerData player) => player.GetBool(source.Flag);

    internal static bool Matches(WorldMapSource source, PlayerDataCollectable? item) =>
        item != null && LinkedPdBool.GetValue(item) as string == source.Flag;

    internal static bool TryMatchItem(SavedItem? item, out WorldMapSource source)
    {
        if (item is PlayerDataCollectable map && map != null &&
            LinkedPdBool.GetValue(map) is string flag && !string.IsNullOrEmpty(flag))
        {
            foreach (var candidate in ProgressCatalog.WorldMaps)
                if (candidate.Flag == flag)
                {
                    source = candidate;
                    return true;
                }
        }
        source = default;
        return false;
    }

    internal static PlayerDataCollectable? Resolve(WorldMapSource source)
    {
        if (Resolved.TryGetValue(source.Id, out var cached)) return cached;
        if (bundleUnavailable) return null;

        if (bundleLocation == null)
        {
            initialization ??= Addressables.InitializeAsync(false);
            var init = initialization.Value;
            if (!init.IsDone) return null;
            bool initialized = init.Status == AsyncOperationStatus.Succeeded;
            Addressables.Release(init);
            initialization = null;
            bundleLocation = initialized ? NativeInventoryAtlas.FindBundle(BundleSuffix) : null;
            if (bundleLocation == null)
            {
                bundleUnavailable = true;
                return null;
            }
        }

        if (!Handles.TryGetValue(source.Id, out var handle) || !handle.IsValid())
        {
            var location = new ResourceLocationBase(source.AssetPath, source.AssetPath,
                typeof(BundledAssetProvider).FullName, typeof(PlayerDataCollectable), bundleLocation);
            handle = Addressables.LoadAssetAsync<PlayerDataCollectable>(location);
            Handles[source.Id] = handle;
        }
        if (!handle.IsDone) return null;

        PlayerDataCollectable? asset = handle.Status == AsyncOperationStatus.Succeeded && Matches(source, handle.Result)
            ? handle.Result
            : null;
        Resolved[source.Id] = asset;
        return asset;
    }

    internal static bool TryGrant(WorldMapSource source, PlayerDataCollectable item, GameManager manager, PlayerData player,
        out ICollectableUIMsgItem popup)
    {
        popup = null!;
        if (!Matches(source, item) || item.GetPopupIcon() == null || HasClaim(source, player) ||
            !SharedItemProgress.CanApplyRemote(manager, player)) return false;

        manager.SetPlayerDataBool(source.Flag, true);
        if (!HasClaim(source, player)) return false;

        // Setup updates map availability. UpdateGameMap also inks visited rooms and is left to local play.
        if (manager.gameMap != null) manager.gameMap.SetupMap(false);
        manager.CheckMapAchievements();
        CollectableItemManager.IncrementVersion();
        popup = item;
        return true;
    }
}
#endif
