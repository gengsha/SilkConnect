#if WITH_SSMP
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace SilkConnect.Progress;

internal static class SlabKeyProgress
{
    private const string BundleSuffix = "/fakecollectables.bundle";
    private static readonly FieldInfo LinkedPdBool = AccessTools.Field(typeof(PlayerDataCollectable), "linkedPDBool");
    private static AsyncOperationHandle<IResourceLocator>? initialization;
    private static IResourceLocation? bundleLocation;
    private static bool bundleUnavailable;
    private static readonly Dictionary<ProgressId, AsyncOperationHandle<PlayerDataCollectable>> Handles = new();
    private static readonly Dictionary<ProgressId, PlayerDataCollectable?> Resolved = new();

    internal static bool HasClaim(SlabKeySource source, PlayerData player) => player.GetBool(source.Flag);

    internal static bool Matches(SlabKeySource source, PlayerDataCollectable? item) =>
        item != null && LinkedPdBool.GetValue(item) as string == source.Flag;

    internal static bool TryMatchItem(SavedItem? item, out SlabKeySource source)
    {
        if (item is PlayerDataCollectable key && key != null &&
            LinkedPdBool.GetValue(key) is string flag && !string.IsNullOrEmpty(flag))
        {
            foreach (var candidate in ProgressCatalog.SlabKeys)
                if (candidate.Flag == flag)
                {
                    source = candidate;
                    return true;
                }
        }
        source = default;
        return false;
    }

    internal static PlayerDataCollectable? Resolve(SlabKeySource source)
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

    internal static bool TryGrant(SlabKeySource source, PlayerDataCollectable item, GameManager manager,
        PlayerData player, SceneData data, string scene, out ICollectableUIMsgItem popup)
    {
        popup = null!;
        if (!Matches(source, item) || item.GetPopupIcon() == null || HasClaim(source, player) ||
            !StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;

        manager.SetPlayerDataBool(source.Flag, true);
        if (!HasClaim(source, player)) return false;

        data.PersistentBools.SetValue(new PersistentItemData<bool>
        {
            SceneName = ProgressCatalog.ReceiptScene, ID = source.ReceiptKey, Value = true
        });
        CollectableItemManager.IncrementVersion();
        popup = item;
        return true;
    }
}
#endif
