#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.U2D;

namespace SilkConnect.Progress;

internal static class NativeInventoryAtlas
{
    private const string AtlasPath = "Assets/Sprites/_Atlases/Inventory.spriteatlas";
    private const string AtlasBundleFile = "/inventory.spriteatlas.bundle";
    private static AsyncOperationHandle<SpriteAtlas> atlas;
    private static AsyncOperationHandle<IResourceLocator>? initialization;
    private static string? loadFailure;
    private static readonly Dictionary<string, Sprite?> Icons = new(StringComparer.Ordinal);

    internal static bool TryGetSprite(string spriteName, out Sprite? icon, out string? failure)
    {
        icon = null;
        failure = loadFailure;
        if (failure != null) return false;
        if (!atlas.IsValid())
        {
            initialization ??= Addressables.InitializeAsync(false);
            var init = initialization.Value;
            if (!init.IsDone) return false;
            bool initialized = init.Status == AsyncOperationStatus.Succeeded;
            Addressables.Release(init);
            initialization = null;
            var location = initialized ? FindBundle(AtlasBundleFile) : null;
            if (location == null)
            {
                failure = loadFailure = "native inventory atlas bundle was not found";
                return false;
            }
            var asset = new ResourceLocationBase(AtlasPath, AtlasPath, typeof(BundledAssetProvider).FullName,
                typeof(SpriteAtlas), location);
            atlas = Addressables.LoadAssetAsync<SpriteAtlas>(asset);
        }
        if (!atlas.IsDone) return false;
        if (atlas.Status != AsyncOperationStatus.Succeeded || atlas.Result == null)
        {
            failure = loadFailure = atlas.OperationException?.GetBaseException().Message ?? "native inventory atlas was not loaded";
            return false;
        }
        if (!Icons.TryGetValue(spriteName, out icon))
        {
            icon = atlas.Result.GetSprite(spriteName);
            Icons[spriteName] = icon;
        }
        if (icon != null) return true;
        failure = $"native inventory sprite {spriteName} is missing";
        return false;
    }

    internal static IResourceLocation? FindBundle(string bundleSuffix)
    {
        foreach (var locator in Addressables.ResourceLocators)
            foreach (var key in locator.Keys)
            {
                if (!locator.Locate(key, typeof(IAssetBundleResource), out var locations)) continue;
                var match = locations.FirstOrDefault(location => location.InternalId.Replace('\\', '/')
                    .EndsWith(bundleSuffix, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
        return null;
    }
}
#endif
