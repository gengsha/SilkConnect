#if WITH_SSMP
// Frame-sliced, reversible TK2D + optional Texture2D skin engine for SilkConnect.
// - Never mutates original native Texture2D for TK2D atlases; restores cleanly on hot-swap/Default.
// - Strictly isolates remote teammates' SSMP-cloned tk2dSpriteCollectionData from local Hornet,
//   so local player and every teammate can wear different skins simultaneously without cross-bleed.
// - Decodes at most 1 PNG per frame with markNonReadable=true (cuts CPU RAM in half, prevents hitches).
// - Enforces LRU VRAM eviction (max 4 cached skin packs outside active local/remote bindings).
//
// Design reference for native material backup/restore: hollowConnect v0.3.3
// (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// src/HKMP/Game/Client/Skin/LocalAtlasSkin.cs & SkinManager.cs.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SSMP.Api.Client;
using UnityEngine;

namespace SilkConnect.Skins;

internal sealed class SkinRuntimeEngine : IDisposable
{
    private const int MaxCachedPacks = 4;
    // SSMP adds this component before creating the avatar pool and attaches
    // each avatar's cloned sprite collections to that same body.
    private static readonly Type? AvatarBodyMarker = typeof(IClientPlayer).Assembly.GetType("SSMP.Util.CoroutineCancelComponent");
    private static readonly System.Reflection.FieldInfo SpriteMaterialInstancesField =
        AccessTools.Field(typeof(tk2dSprite), "instancedMaterials");

    private sealed class CollectionBackup
    {
        internal readonly tk2dSpriteCollectionData Collection;
        internal readonly bool IsRemote;
        internal readonly List<(Material Material, int AtlasIndex, Texture? NativeTexture)> Materials = new();

        internal CollectionBackup(tk2dSpriteCollectionData col, bool isRemote)
        {
            Collection = col;
            IsRemote = isRemote;
        }
    }

    private sealed class CachedPackTextures
    {
        internal readonly SkinPackMetadata Pack;
        internal readonly Dictionary<string, Texture2D?> Atlases = new(StringComparer.OrdinalIgnoreCase);
        internal float LastUsedTime;

        internal CachedPackTextures(SkinPackMetadata pack)
        {
            Pack = pack;
            LastUsedTime = Time.unscaledTime;
        }
    }

    private readonly MonoBehaviour coroutineHost;
    private readonly Action<string> log;
    private readonly Dictionary<int, CollectionBackup> backups = new();
    private readonly Dictionary<Material, Texture?> nativeLocalMaterials = new();
    private readonly HashSet<Material> changedMaterials = new();
    private readonly Dictionary<(string CollectionKey, int AtlasIndex), Texture> trueNativeTextures = new();
    private readonly Dictionary<SkinPackMetadata, CachedPackTextures> packCache = new();
    private readonly Dictionary<ushort, RemoteBinding> remoteBindings = new();
    private sealed class RemoteBinding
    {
        internal readonly GameObject Container;
        internal readonly GameObject Body;
        internal readonly tk2dSpriteAnimation? Library;
        internal readonly SkinPackMetadata Pack;
        internal readonly List<CollectionBackup> Collections = new();
        internal Coroutine? Routine;
        internal tk2dSpriteCollectionData? Knight;
        internal Material? KnightMaterial;
        internal Texture? KnightTexture;
        internal float RetryAt;

        internal RemoteBinding(GameObject container, GameObject body, tk2dSpriteAnimation? library, SkinPackMetadata pack)
            => (Container, Body, Library, Pack) = (container, body, library, pack);
    }

    private sealed class TextureBackup
    {
        internal readonly Texture2D Texture;
        internal readonly string PackId;
        internal readonly int Width, Height;
        internal readonly TextureFormat Format;
        internal readonly bool MipChain;
        internal readonly byte[] Data;

        internal TextureBackup(Texture2D texture, string packId)
        {
            Texture = texture;
            PackId = packId;
            Width = texture.width;
            Height = texture.height;
            Format = texture.format;
            MipChain = texture.mipmapCount > 1;
            Data = texture.GetRawTextureData();
        }
    }

    private readonly Dictionary<int, TextureBackup> textureBackups = new();

    private SkinPackMetadata? activeLocalPack;
    private bool fullThemeEnabled;
    private Coroutine? localApplyRoutine;

    private int loadingDone;
    private int loadingTotal;
    private string loadingLabel = "";
    private int localAppliedCollections;
    private int localAppliedTexture2Ds;

    internal SkinPackMetadata? ActiveLocalPack => activeLocalPack;
    internal bool FullThemeEnabled => fullThemeEnabled;
    internal bool IsLoading => loadingTotal > 0 && loadingDone < loadingTotal;
    internal string LoadingStatus => IsLoading ? $"{loadingLabel} ({loadingDone}/{loadingTotal})" : "";
    internal int CachedPackCount => packCache.Count;
    internal int LocalAppliedCollections => localAppliedCollections;
    internal int LocalAppliedTexture2Ds => localAppliedTexture2Ds;

    internal SkinRuntimeEngine(MonoBehaviour coroutineHost, Action<string> log)
    {
        this.coroutineHost = coroutineHost;
        this.log = log;
    }

    internal void SetLocalSkin(SkinPackMetadata? pack, bool fullTheme)
    {
        activeLocalPack = pack;
        fullThemeEnabled = fullTheme;

        if (localApplyRoutine != null)
        {
            coroutineHost.StopCoroutine(localApplyRoutine);
            localApplyRoutine = null;
        }

        RestoreLocalTextures(fullTheme ? pack?.Id : null);
        if (pack == null)
        {
            RestoreAllLocalCollections();
            loadingDone = 0;
            loadingTotal = 0;
            loadingLabel = "";
            localAppliedCollections = 0;
            EvictUnusedPacks();
            log("[skins] local.restoredDefault");
            return;
        }

        localApplyRoutine = coroutineHost.StartCoroutine(ApplyLocalRoutine(pack, fullTheme));
    }

    internal void RefreshLocalForCurrentScene()
    {
        if (activeLocalPack == null) return;
        if (localApplyRoutine != null)
        {
            coroutineHost.StopCoroutine(localApplyRoutine);
            localApplyRoutine = null;
        }
        localApplyRoutine = coroutineHost.StartCoroutine(ApplyLocalRoutine(activeLocalPack, fullThemeEnabled));
    }

    internal void ApplyRemotePlayerSkin(ushort playerId, GameObject? container, SkinPackMetadata? pack)
    {
        var body = FindAvatarBody(container);
        if (container == null || body == null || pack == null)
        {
            ClearRemotePlayer(playerId);
            return;
        }

        var library = body.GetComponent<tk2dSpriteAnimator>()?.Library;
        var knight = library?.GetClipByName("Idle")?.frames?.FirstOrDefault()?.spriteCollection;
        var knightMaterial = GetKnightMaterial(knight, body);
        if (remoteBindings.TryGetValue(playerId, out var old) && old.Container == container &&
            old.Body == body && old.Library == library && old.Knight == knight && ReferenceEquals(old.Pack, pack) &&
            (old.Routine != null || (old.KnightMaterial == knightMaterial && old.KnightTexture == knightMaterial?.mainTexture &&
                (old.RetryAt == 0 || Time.unscaledTime < old.RetryAt)))) return;

        if (remoteBindings.Remove(playerId, out old)) RestoreRemoteBinding(old);
        var binding = new RemoteBinding(container, body, library, pack) { Knight = knight };
        remoteBindings.Add(playerId, binding);
        binding.Routine = coroutineHost.StartCoroutine(ApplyRemoteRoutine(playerId, binding));
    }

    internal void ClearRemotePlayer(ushort playerId)
    {
        if (!remoteBindings.Remove(playerId, out var binding)) return;
        RestoreRemoteBinding(binding);
        EvictUnusedPacks();
        log($"[skins] remote.restoredDefault player={playerId} cols={binding.Collections.Count}");
    }

    internal void ClearAllRemotePlayers()
    {
        if (remoteBindings.Count == 0) return;
        foreach (var binding in remoteBindings.Values) RestoreRemoteBinding(binding);
        remoteBindings.Clear();
        PruneDestroyedBackups();
        EvictUnusedPacks();
    }

    private void RestoreRemoteBinding(RemoteBinding binding)
    {
        if (binding.Routine != null) coroutineHost.StopCoroutine(binding.Routine);
        foreach (var backup in binding.Collections)
        {
            RestoreCollection(backup);
            if (backup.Collection != null) backups.Remove(backup.Collection.GetInstanceID());
        }
        SyncSpriteMaterialInstances();
    }

    internal bool TryReadLocalKnightTextureName(out string textureName)
    {
        textureName = "";
        var hero = HeroController.instance;
        if (hero == null) return false;
        var anim = hero.GetComponent<tk2dSpriteAnimator>();
        var col = anim?.GetClipByName("Idle")?.frames?.FirstOrDefault()?.spriteCollection;
        if (col == null) return false;
        col = col.inst;
        var tex = col.materials != null && col.materials.Length > 0 && col.materials[0] != null
            ? col.materials[0].mainTexture
            : col.material?.mainTexture;
        if (tex == null) return false;
        textureName = tex.name ?? "";
        return true;
    }

    internal bool TryReadRemoteKnightTextureName(GameObject? playerContainer, out string textureName)
    {
        textureName = "";
        if (playerContainer == null) return false;
        var body = playerContainer.transform.Find("Player Prefab")?.gameObject ?? playerContainer;
        var anim = body.GetComponent<tk2dSpriteAnimator>();
        var col = anim?.Library?.GetClipByName("Idle")?.frames?.FirstOrDefault()?.spriteCollection
                  ?? body.GetComponent<tk2dSpriteCollectionData>();
        if (col == null) return false;
        col = col.inst;
        var tex = col.materials != null && col.materials.Length > 0 && col.materials[0] != null
            ? col.materials[0].mainTexture
            : col.material?.mainTexture;
        if (tex == null) return false;
        textureName = tex.name ?? "";
        return true;
    }

    private IEnumerator ApplyLocalRoutine(SkinPackMetadata pack, bool includeFullTheme)
    {
        PruneDestroyedBackups();
        RestoreLocalTextures(includeFullTheme ? pack.Id : null);

        // First restore any previously touched local collections not covered by the new pack/tier.
        var allLoaded = AvatarBodyMarker != null
            ? Resources.FindObjectsOfTypeAll<tk2dSpriteCollectionData>()
            : Array.Empty<tk2dSpriteCollectionData>();
        var targets = new List<(tk2dSpriteCollectionData Collection, string MatchedKey, IReadOnlyDictionary<int, SkinAssetEntry> Atlases)>();
        var targetIds = new HashSet<int>();

        // Ensure HeroController's primary collections are always captured first into TrueNativeTextures.
        CaptureHeroNativeBaseline();

        foreach (var col in allLoaded)
        {
            if (col == null || IsRemotePlayerCollection(col)) continue;
            string colName = !string.IsNullOrEmpty(col.spriteCollectionName) ? col.spriteCollectionName : col.name;
            if (!SkinCatalogRules.TryResolveCollectionMatch(pack.Collections, colName, out var atlases, out var matchedKey) ||
                atlases == null)
            {
                continue;
            }

            var tier = SkinCatalogRules.ClassifyCollection(matchedKey);
            if (!includeFullTheme && tier != SkinCollectionTier.CoreCharacter) continue;
            var runtimeCollection = col.inst;
            if (runtimeCollection == null || IsRemotePlayerCollection(runtimeCollection) ||
                !targetIds.Add(runtimeCollection.GetInstanceID())) continue;
            targets.Add((runtimeCollection, matchedKey, atlases));
        }

        // Restore any previously modified local collection not in this pass.
        foreach (var kv in backups.ToArray())
        {
            if (!kv.Value.IsRemote && kv.Value.Collection != null && !targetIds.Contains(kv.Key))
            {
                RestoreCollection(kv.Value);
            }
        }

        // Prioritize Knight (Hornet body) first so the player sees immediate visual response.
        targets.Sort((a, b) =>
        {
            bool aKnight = string.Equals(a.MatchedKey, "Knight", StringComparison.OrdinalIgnoreCase);
            bool bKnight = string.Equals(b.MatchedKey, "Knight", StringComparison.OrdinalIgnoreCase);
            if (aKnight != bKnight) return aKnight ? -1 : 1;
            return StringComparer.OrdinalIgnoreCase.Compare(a.MatchedKey, b.MatchedKey);
        });

        int totalAtlases = 0;
        foreach (var t in targets) totalAtlases += t.Atlases.Count;
        loadingLabel = pack.DisplayName;
        loadingDone = 0;
        loadingTotal = totalAtlases;

        int appliedCols = 0;
        foreach (var (col, matchedKey, atlases) in targets)
        {
            if (col == null) continue;
            var backup = EnsureBackup(col, matchedKey, isRemote: false);
            var resolved = new Dictionary<int, Texture2D>();

            foreach (var kv in atlases.OrderBy(a => a.Key))
            {
                bool wasCached = HasCachedTexture(pack, matchedKey, kv.Key);
                var nativeTex = FindNativeTexture(backup, kv.Key);
                var tex = GetOrDecodeTexture(pack, matchedKey, kv.Key, kv.Value, nativeTex);
                if (tex != null) resolved[kv.Key] = tex;
                loadingDone++;
                if (!wasCached) yield return null; // Frame-slice decoding: max 1 PNG per frame.
            }

            if (col != null)
            {
                ApplyAtlasesToCollection(backup, resolved);
                appliedCols++;
            }
        }

        SyncSpriteMaterialInstances();
        localAppliedCollections = appliedCols;

        // Optional local-only Texture2D/ full-theme pass (strictly off unless FullThemeEnabled).
        if (includeFullTheme && pack.Texture2Ds.Count > 0)
        {
            yield return ApplyLocalTexture2DsRoutine(pack);
        }

        loadingDone = loadingTotal;
        localApplyRoutine = null;
        EvictUnusedPacks();
        log($"[skins] local.applied pack=\"{pack.DisplayName}\" fp={pack.Fingerprint} cols={localAppliedCollections} fullTheme={includeFullTheme} tex2d={localAppliedTexture2Ds}");
    }

    private IEnumerator ApplyLocalTexture2DsRoutine(SkinPackMetadata pack)
    {
        foreach (var tex in Resources.FindObjectsOfTypeAll<Texture2D>())
        {
            if (tex == null || string.IsNullOrEmpty(tex.name) || tex.name.StartsWith("scskin:", StringComparison.Ordinal)) continue;
            if (!tex.isReadable || !CanRestoreTextureFormat(tex.format)) continue;
            string norm = SkinCatalogRules.NormalizeTexture2DName(tex.name);
            if (!pack.Texture2Ds.TryGetValue(norm, out var entry) || tex.width != entry.Width || tex.height != entry.Height) continue;
            int id = tex.GetInstanceID();
            if (textureBackups.TryGetValue(id, out var prior) && prior.Texture == tex) continue;
            var bytes = pack.ReadBytes(entry);
            if (bytes == null) continue;

            bool applied = false;
            try
            {
                // Capture the original format and every mip before LoadImage replaces the texture data.
                var backup = new TextureBackup(tex, pack.Id);
                if (backup.Data.Length == 0) continue;
                textureBackups[id] = backup;
                applied = tex.LoadImage(bytes, markNonReadable: false);
            }
            catch (Exception ex)
            {
                log($"[skins] texture.applySkipped name={tex.name} reason={ex.Message}");
            }
            if (!applied) RestoreLocalTexture(id);
            localAppliedTexture2Ds = textureBackups.Count;
            yield return null;
        }
    }

    private static bool CanRestoreTextureFormat(TextureFormat format) =>
        format is TextureFormat.RGBA32 or TextureFormat.ARGB32 or TextureFormat.BGRA32 or TextureFormat.RGB24 or TextureFormat.Alpha8;

    private void RestoreLocalTextures(string? keepPack)
    {
        foreach (var entry in textureBackups.ToArray())
        {
            if (entry.Value.Texture == null) textureBackups.Remove(entry.Key);
            else if (keepPack == null || !string.Equals(keepPack, entry.Value.PackId, StringComparison.OrdinalIgnoreCase))
                RestoreLocalTexture(entry.Key);
        }
        localAppliedTexture2Ds = textureBackups.Count;
    }

    private void RestoreLocalTexture(int id)
    {
        if (!textureBackups.TryGetValue(id, out var backup)) return;
        var texture = backup.Texture;
        try
        {
            if (texture != null)
            {
                if ((texture.width != backup.Width || texture.height != backup.Height || texture.format != backup.Format ||
                     (texture.mipmapCount > 1) != backup.MipChain) &&
                    !texture.Reinitialize(backup.Width, backup.Height, backup.Format, backup.MipChain))
                    throw new InvalidOperationException("Could not restore the original texture format.");
                texture.LoadRawTextureData(backup.Data);
                texture.Apply(updateMipmaps: false);
            }
            textureBackups.Remove(id);
        }
        catch (Exception ex)
        {
            log($"[skins] texture.restoreFailed id={id} reason={ex.Message}");
        }
    }

    private IEnumerator ApplyRemoteRoutine(ushort playerId, RemoteBinding binding)
    {
        // Register the coroutine before Unity can complete a cached application.
        yield return null;
        if (binding.Container == null || binding.Body == null)
        {
            binding.Routine = null;
            yield break;
        }
        CaptureHeroNativeBaseline();
        var pack = binding.Pack;
        var remoteCols = CollectRemoteCollections(binding.Body);
        int applied = 0;
        foreach (var col in remoteCols)
        {
            if (col == null) continue;
            string colName = ResolveRemoteCollectionKey(col);
            if (!SkinCatalogRules.TryResolveCollectionMatch(pack.Collections, colName, out var atlases, out var matchedKey) ||
                atlases == null)
            {
                continue;
            }
            if (SkinCatalogRules.ClassifyCollection(matchedKey) != SkinCollectionTier.CoreCharacter)
                continue;

            var backup = EnsureBackup(col, matchedKey, isRemote: true);
            binding.Collections.Add(backup);
            var resolved = new Dictionary<int, Texture2D>();

            foreach (var kv in atlases.OrderBy(a => a.Key))
            {
                bool wasCached = HasCachedTexture(pack, matchedKey, kv.Key);
                var nativeTex = FindNativeTexture(backup, kv.Key);
                var tex = GetOrDecodeTexture(pack, matchedKey, kv.Key, kv.Value, nativeTex);
                if (tex != null) resolved[kv.Key] = tex;
                if (!wasCached) yield return null;
            }

            if (col != null)
            {
                ApplyAtlasesToCollection(backup, resolved);
                applied++;
            }
        }

        SyncSpriteMaterialInstances();
        binding.KnightMaterial = GetKnightMaterial(binding.Knight, binding.Body);
        binding.KnightTexture = binding.KnightMaterial?.mainTexture;
        binding.Routine = null;
        if (remoteCols.Count == 0) binding.RetryAt = Time.unscaledTime + 5f;
        EvictUnusedPacks();
        log($"[skins] remote.applied player={playerId} pack=\"{pack.DisplayName}\" fp={pack.Fingerprint} cols={applied}");
    }

    private void CaptureHeroNativeBaseline()
    {
        var hero = HeroController.instance;
        if (hero == null) return;
        var anim = hero.GetComponent<tk2dSpriteAnimator>();
        if (anim?.Library?.clips == null) return;

        var seen = new HashSet<tk2dSpriteCollectionData>();
        foreach (var clip in anim.Library.clips)
        {
            if (clip?.frames == null) continue;
            foreach (var frame in clip.frames)
            {
                var col = frame?.spriteCollection;
                if (col == null || !seen.Add(col)) continue;
                string key = SkinCatalogRules.NormalizeCollectionKey(
                    !string.IsNullOrEmpty(col.spriteCollectionName) ? col.spriteCollectionName : col.name);
                if (key.Length == 0) continue;
                var runtimeCollection = col.inst;
                if (runtimeCollection != null && !IsRemotePlayerCollection(runtimeCollection))
                    EnsureBackup(runtimeCollection, key, isRemote: false);
            }
        }
    }

    private CollectionBackup EnsureBackup(tk2dSpriteCollectionData col, string collectionKey, bool isRemote)
    {
        int id = col.GetInstanceID();
        if (backups.TryGetValue(id, out var existing) && existing.Collection == col)
            return existing;

        var backup = new CollectionBackup(col, isRemote);
        var seenMats = new HashSet<Material>();

        void RecordMat(Material? mat, int atlasIdx)
        {
            if (mat == null || !seenMats.Add(mat)) return;
            Texture? nativeTex = mat.mainTexture;
            if (!isRemote)
            {
                // Collections can share a material. Its first original texture remains authoritative
                // even if we discover another collection using it while a skin is active.
                if (nativeLocalMaterials.TryGetValue(mat, out var original)) nativeTex = original;
                else nativeLocalMaterials.Add(mat, nativeTex);

                if (nativeTex != null && !nativeTex.name.StartsWith("scskin:", StringComparison.Ordinal))
                    trueNativeTextures.TryAdd((collectionKey, atlasIdx), nativeTex);
            }
            else if (trueNativeTextures.TryGetValue((collectionKey, atlasIdx), out var knownNative) && knownNative != null)
            {
                nativeTex = knownNative;
            }
            backup.Materials.Add((mat, atlasIdx, nativeTex));
        }

        if (col.materials != null)
        {
            for (int i = 0; i < col.materials.Length; i++) RecordMat(col.materials[i], i);
        }
        if (col.materialInsts != null)
        {
            for (int i = 0; i < col.materialInsts.Length; i++) RecordMat(col.materialInsts[i], i);
        }
        RecordMat(col.material, 0);

        if (col.spriteDefinitions != null)
        {
            foreach (var def in col.spriteDefinitions)
            {
                if (def == null) continue;
                int matIdx = def.materialId >= 0 ? def.materialId : 0;
                RecordMat(def.material, matIdx);
                RecordMat(def.materialInst, matIdx);
            }
        }

        backups[id] = backup;
        return backup;
    }

    private void ApplyAtlasesToCollection(CollectionBackup backup, Dictionary<int, Texture2D> replacements)
    {
        // TK2D owns its texture arrays and can destroy their contents on unload. Only bind the
        // replacement to materials, which are what TK2D reads for rendering.
        foreach (var (material, atlasIndex, nativeTexture) in backup.Materials)
        {
            SetMaterialTexture(material, replacements.TryGetValue(atlasIndex, out var replacement)
                ? replacement : nativeTexture);
        }
    }

    private void RestoreCollection(CollectionBackup backup)
    {
        foreach (var (material, _, nativeTexture) in backup.Materials)
            SetMaterialTexture(material, nativeTexture);
    }

    private void SetMaterialTexture(Material material, Texture? texture)
    {
        if (material == null || material.mainTexture == texture) return;
        material.mainTexture = texture;
        changedMaterials.Add(material);
    }

    private void SyncSpriteMaterialInstances()
    {
        if (changedMaterials.Count == 0) return;

        // TK2D caches per-sprite copies of each material it has rendered with extra shader
        // properties. The cached copy can reappear on a later animation after a skin swap.
        foreach (var sprite in Resources.FindObjectsOfTypeAll<tk2dSprite>())
        {
            if (sprite == null || SpriteMaterialInstancesField.GetValue(sprite) is not Dictionary<Material, Material> instances)
                continue;
            foreach (var pair in instances)
            {
                if (pair.Key != null && pair.Value != null && changedMaterials.Contains(pair.Key))
                    pair.Value.mainTexture = pair.Key.mainTexture;
            }
        }
        changedMaterials.Clear();
    }

    private void RestoreAllLocalCollections()
    {
        foreach (var backup in backups.Values.ToArray())
        {
            if (!backup.IsRemote) RestoreCollection(backup);
        }
        foreach (var (material, texture) in nativeLocalMaterials)
            SetMaterialTexture(material, texture);
        SyncSpriteMaterialInstances();
    }

    private static Material? GetKnightMaterial(tk2dSpriteCollectionData? knight, GameObject body)
    {
        if (knight == null || RemoteAvatarBody(knight) != body ||
            knight.inst is not { } collection || collection == null || RemoteAvatarBody(collection) != body)
            return null;
        return collection.materialInsts is { Length: > 0 } instances && instances[0] != null ? instances[0] :
            collection.materials is { Length: > 0 } source && source[0] != null ? source[0] : collection.material;
    }

    private static List<tk2dSpriteCollectionData> CollectRemoteCollections(GameObject body)
    {
        var list = new List<tk2dSpriteCollectionData>();
        var seen = new HashSet<tk2dSpriteCollectionData>();

        void AddRemote(tk2dSpriteCollectionData? collection)
        {
            if (collection == null || RemoteAvatarBody(collection) != body) return;
            var runtimeCollection = collection.inst;
            if (runtimeCollection != null && RemoteAvatarBody(runtimeCollection) == body && seen.Add(runtimeCollection))
                list.Add(runtimeCollection);
        }

        foreach (var col in body.GetComponentsInChildren<tk2dSpriteCollectionData>(true)) AddRemote(col);

        var anim = body.GetComponent<tk2dSpriteAnimator>();
        if (anim?.Library?.clips != null)
        {
            foreach (var clip in anim.Library.clips)
            {
                if (clip?.frames == null) continue;
                foreach (var frame in clip.frames)
                {
                    AddRemote(frame?.spriteCollection);
                }
            }
        }
        return list;
    }

    private static string ResolveRemoteCollectionKey(tk2dSpriteCollectionData col)
    {
        string raw = !string.IsNullOrEmpty(col.spriteCollectionName) ? col.spriteCollectionName : col.name;
        string normalized = SkinCatalogRules.NormalizeCollectionKey(raw);
        return string.Equals(normalized, "Player Prefab", StringComparison.OrdinalIgnoreCase) ? "Knight" : normalized;
    }

    private static GameObject? FindAvatarBody(GameObject? container) => container != null && AvatarBodyMarker != null
        ? container.GetComponentInChildren(AvatarBodyMarker, true)?.gameObject
        : null;

    private static bool IsRemotePlayerCollection(tk2dSpriteCollectionData col) => RemoteAvatarBody(col) != null;

    private static GameObject? RemoteAvatarBody(tk2dSpriteCollectionData collection) => AvatarBodyMarker == null
        ? null
        : collection.GetComponentInParent(AvatarBodyMarker, true)?.gameObject;

    private static Texture? FindNativeTexture(CollectionBackup backup, int atlasIdx)
    {
        foreach (var item in backup.Materials)
        {
            if (item.AtlasIndex == atlasIdx) return item.NativeTexture;
        }
        var textures = backup.Collection.textures;
        return textures != null && atlasIdx >= 0 && atlasIdx < textures.Length ? textures[atlasIdx] : null;
    }

    private bool HasCachedTexture(SkinPackMetadata pack, string collectionKey, int atlasIndex)
    {
        return packCache.TryGetValue(pack, out var entry) &&
               entry.Atlases.ContainsKey($"{collectionKey}:{atlasIndex}");
    }

    private Texture2D? GetOrDecodeTexture(
        SkinPackMetadata pack,
        string collectionKey,
        int atlasIndex,
        SkinAssetEntry assetEntry,
        Texture? nativeTemplate)
    {
        if (!packCache.TryGetValue(pack, out var cached))
        {
            cached = new CachedPackTextures(pack);
            packCache[pack] = cached;
        }
        cached.LastUsedTime = Time.unscaledTime;

        string key = $"{collectionKey}:{atlasIndex}";
        if (cached.Atlases.TryGetValue(key, out var existing))
        {
            if (existing != null) return existing;
        }

        var bytes = pack.ReadBytes(assetEntry);
        if (bytes == null || !SkinCatalogRules.TryReadPngDimensions(bytes, out _, out _))
        {
            cached.Atlases[key] = null;
            return null;
        }

        Texture2D? tex = null;
        try
        {
            tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false)
            {
                name = $"scskin:{pack.Fingerprint}:{collectionKey}:atlas{atlasIndex}"
            };
            if (!tex.LoadImage(bytes, markNonReadable: true))
            {
                UnityEngine.Object.Destroy(tex);
                cached.Atlases[key] = null;
                return null;
            }

            if (nativeTemplate != null)
            {
                tex.filterMode = nativeTemplate.filterMode;
                tex.wrapMode = nativeTemplate.wrapMode;
            }
            else
            {
                tex.filterMode = FilterMode.Bilinear;
                tex.wrapMode = TextureWrapMode.Clamp;
            }

            cached.Atlases[key] = tex;
            return tex;
        }
        catch (Exception ex)
        {
            if (tex != null) UnityEngine.Object.Destroy(tex);
            cached.Atlases[key] = null;
            log($"[skins] decode.failed pack=\"{pack.DisplayName}\" key={key} error={ex.GetType().Name}");
            return null;
        }
    }

    private void EvictUnusedPacks()
    {
        if (packCache.Count <= MaxCachedPacks) return;

        var inUse = new HashSet<SkinPackMetadata>();
        if (activeLocalPack != null) inUse.Add(activeLocalPack);
        foreach (var binding in remoteBindings.Values) inUse.Add(binding.Pack);

        var victims = packCache.Values
            .Where(c => !inUse.Contains(c.Pack))
            .OrderBy(c => c.LastUsedTime)
            .ToList();

        foreach (var victim in victims)
        {
            if (packCache.Count <= MaxCachedPacks) break;
            foreach (var tex in victim.Atlases.Values)
            {
                if (tex != null) UnityEngine.Object.Destroy(tex);
            }
            packCache.Remove(victim.Pack);
        }
    }

    private void PruneDestroyedBackups()
    {
        foreach (var key in backups.Where(kv => kv.Value.Collection == null).Select(kv => kv.Key).ToArray())
        {
            backups.Remove(key);
        }
        foreach (var material in nativeLocalMaterials.Keys.Where(material => material == null).ToArray())
            nativeLocalMaterials.Remove(material);
    }

    public void Dispose()
    {
        if (localApplyRoutine != null) coroutineHost.StopCoroutine(localApplyRoutine);
        RestoreLocalTextures(null);
        RestoreAllLocalCollections();
        ClearAllRemotePlayers();

        foreach (var entry in packCache.Values)
        {
            foreach (var tex in entry.Atlases.Values)
            {
                if (tex != null) UnityEngine.Object.Destroy(tex);
            }
        }
        packCache.Clear();
        backups.Clear();
        nativeLocalMaterials.Clear();
    }
}
#endif
