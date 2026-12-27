#if WITH_SSMP
// Frame-sliced, reversible TK2D + optional Texture2D skin engine for SilkConnect.
// - Never mutates original native Texture2D for TK2D atlases; restores cleanly on hot-swap/Default.
// - Strictly isolates remote teammates' SSMP-cloned tk2dSpriteCollectionData from local Hornet,
//   so local player and every teammate can wear different skins simultaneously without cross-bleed.
// - Shares one decode slot across local, remote and full-theme loaders.
// - Budgets estimated texture bytes and evicts idle atlases in LRU order.
//
// Design reference for native material backup/restore: hollowConnect v0.3.3
// (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// src/HKMP/Game/Client/Skin/LocalAtlasSkin.cs & SkinManager.cs.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using SSMP.Api.Client;
using UnityEngine;

namespace SilkConnect.Skins;

internal sealed partial class SkinRuntimeEngine : IDisposable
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

    private readonly MonoBehaviour coroutineHost;
    private readonly Action<string> log;
    private readonly Dictionary<int, CollectionBackup> backups = new();
    private readonly Dictionary<Material, Texture?> nativeLocalMaterials = new();
    private readonly HashSet<Material> changedMaterials = new();
    private readonly Dictionary<(string CollectionKey, int AtlasIndex), Texture> trueNativeTextures = new();
    private readonly Dictionary<SkinPackMetadata, Dictionary<string, SkinAtlas<Texture>>> packCache = new();
    private readonly HashSet<Texture> awaitingSpriteSync = new();
    private readonly Dictionary<int, Texture2D> localPending = new();
    private SkinPackMetadata? stagingPack;
    private SkinPackMetadata? previewFallback;
    private bool localDecodeFailed;
    private readonly SkinTextureBudget budget;
    private SkinAtlasLoad? atlasLoad;
    private Task draining = Task.CompletedTask;
    private readonly List<DeferredAtlas> deferred = new();
    private int retryCount;
    private sealed class DeferredAtlas(SkinPackMetadata pack, string key, int index, SkinAssetEntry entry,
        CollectionBackup backup, Dictionary<int, Texture2D> owner)
    {
        internal readonly SkinPackMetadata Pack = pack;
        internal readonly string Key = key;
        internal readonly int Index = index;
        internal readonly SkinAssetEntry Entry = entry;
        internal readonly CollectionBackup Backup = backup;
        internal readonly Dictionary<int, Texture2D> Owner = owner;
    }
    private long atlasBytes, useSequence, skippedDecodes;
    private readonly Dictionary<ushort, RemoteBinding> remoteBindings = new();
    private sealed class RemoteBinding
    {
        internal readonly GameObject Container;
        internal readonly GameObject Body;
        internal readonly tk2dSpriteAnimation? Library;
        internal readonly SkinPackMetadata Pack;
        internal readonly bool BodyOnly;
        internal readonly List<CollectionBackup> Collections = new();
        internal readonly Dictionary<int, Texture2D> Pending = new();
        internal readonly Dictionary<int, Texture2D> CrestPending = new();
        internal readonly HashSet<string> ActionKeys = new(StringComparer.OrdinalIgnoreCase);
        internal SSMP.Internals.CrestType? Crest;
        internal Coroutine? CrestRoutine;
        internal Coroutine? Routine;
        internal tk2dSpriteCollectionData? Knight;
        internal Material? KnightMaterial;
        internal Texture? KnightTexture;
        internal float RetryAt;

        internal RemoteBinding(GameObject container, GameObject body, tk2dSpriteAnimation? library, SkinPackMetadata pack, bool bodyOnly)
            => (Container, Body, Library, Pack, BodyOnly) = (container, body, library, pack, bodyOnly);
    }

    private sealed class TextureBackup
    {
        internal readonly Texture2D Texture;
        internal readonly string PackId;
        internal readonly int Width, Height;
        internal readonly TextureFormat Format;
        internal readonly bool MipChain;
        internal readonly byte[] Data;
        internal long ReplacementBytes;

        internal TextureBackup(Texture2D texture, string packId)
        {
            Texture = texture;
            PackId = packId;
            Width = texture.width;
            Height = texture.height;
            Format = texture.format;
            MipChain = texture.mipmapCount > 1;
            Data = texture.GetRawTextureData();
            ReplacementBytes = TextureBytes(texture);
        }
    }

    private readonly Dictionary<int, TextureBackup> textureBackups = new();

    private SkinPackMetadata? activeLocalPack;
    private bool fullThemeEnabled;
    private Coroutine? localApplyRoutine;

    private int loadingDone;
    private int loadingTotal;
    private int loadingFailures;
    private string loadingLabel = "";
    private string loadingFailureLabel = "";
    private int localAppliedCollections;
    private int localAppliedTexture2Ds;

    internal SkinPackMetadata? ActiveLocalPack => activeLocalPack;
    internal bool FullThemeEnabled => fullThemeEnabled;
    internal bool IsLoading => localApplyRoutine != null;
    internal bool IsStaging => stagingPack != null;
    internal bool LocalUsable => activeLocalPack == null || (!localDecodeFailed && (localAppliedCollections > 0 || localAppliedTexture2Ds > 0));
    internal int LocalLoads { get; private set; }
    internal int RemoteLoads { get; private set; }
    internal int Decodes { get; private set; }
    internal string LoadingStatus(string lang)
    {
        if (loadingTotal <= 0) return "";
        string progress = IsLoading ? $" ({loadingDone}/{loadingTotal})" : "";
        if (loadingFailures > 0)
            return loadingLabel + progress + " · " + Ux.UxLocalization.Format("部分加载 {0} 项", lang, loadingFailures) +
                " · " + Ux.UxLocalization.Get(loadingFailureLabel, lang);
        return loadingLabel + (IsLoading ? progress : " · " + Ux.UxLocalization.Get("已应用", lang));
    }
    internal int CachedPackCount => packCache.Count;
    internal int LocalAppliedCollections => localAppliedCollections;
    internal int LocalAppliedTexture2Ds => localAppliedTexture2Ds;

    internal SkinDisplayStatus RemoteDisplayStatus(ushort playerId, GameObject? container, SkinPackMetadata pack)
    {
        if (!remoteBindings.TryGetValue(playerId, out var binding) || binding.Routine != null || binding.CrestRoutine != null ||
            binding.Pack != pack || binding.Container != container || binding.Body == null ||
            binding.Body != FindAvatarBody(container)) return SkinDisplayStatus.Loading;
        if (!avatars.TryGetValue(playerId, out var avatar) || avatar.Body != binding.Body ||
            avatar.Player.CrestType != binding.Crest) return SkinDisplayStatus.Loading;
        if (!packCache.TryGetValue(pack, out var entries) || binding.Knight == null ||
            !pack.Collections.TryGetValue("Knight", out var slots)) return SkinDisplayStatus.Failed;

        // Check the bound materials, not the texture cached at the end of the coroutine.
        // Body-identical variants can have the same texture names, so compare instances.
        var collection = binding.Knight.inst;
        var materials = collection?.materialInsts ?? collection?.materials;
        var sprite = binding.Body.GetComponent<tk2dSprite>();
        if (materials == null || sprite == null || collection == null || sprite.Collection?.inst is not { } current ||
            current == null || (uint)sprite.spriteId >= current.spriteDefinitions.Length) return SkinDisplayStatus.Loading;
        int liveSlot = current.spriteDefinitions[sprite.spriteId].materialId;
        var live = binding.Body.GetComponent<Renderer>()?.sharedMaterial?.mainTexture;
        int verified = 0;
        foreach (int slot in slots.Keys)
        {
            if ((uint)slot >= materials.Length || materials[slot] == null ||
                !entries.TryGetValue($"Knight:{slot}", out var atlas) || atlas.Texture == null ||
                materials[slot].mainTexture != atlas.Texture) continue;
            verified++;
        }
        bool ready = avatar.ActionsReady;
        foreach (string key in binding.ActionKeys)
            if (!entries.TryGetValue(key, out var action) || action.Texture == null) ready = false;
        var expected = ActionTexture(binding, current, liveSlot, out bool available);
        return SkinActionRules.Display(verified, slots.Count, live != null, available && live == expected, ready);
    }

    internal SkinRuntimeEngine(MonoBehaviour coroutineHost, Action<string> log, int textureBudgetMiB)
    {
        this.coroutineHost = coroutineHost;
        this.log = log;
        budget = new SkinTextureBudget(textureBudgetMiB);
    }

    private void StopLocalLoad()
    {
        if (localApplyRoutine != null)
        {
            coroutineHost.StopCoroutine(localApplyRoutine);
            localApplyRoutine = null;
        }

        CancelApplication(localPending);
        stagingPack = null;
    }

    internal void CancelRescan()
    {
        if (stagingPack == null) return;
        StopLocalLoad();
        loadingTotal = 0;
        EvictUnusedPacks();
    }

    // Don't discard the last good body just because the selector briefly
    // passed through Default. Real decode pressure can still reclaim it.
    internal void KeepPreviewFallback(SkinPackMetadata? pack) => previewFallback = pack;

    internal void ReleasePreviewFallback()
    {
        if (previewFallback == null) return;
        previewFallback = null;
        EvictUnusedPacks();
    }

    // A replacement may have overwritten its own rollback source. Keep the
    // bound materials live and pin staged atlases until the entire pass succeeds.
    internal void StageRescan(SkinPackMetadata pack, bool fullTheme, Action<bool> verified)
    {
        StopLocalLoad();
        stagingPack = pack;
        localApplyRoutine = coroutineHost.StartCoroutine(ApplyLocalRoutine(pack, fullTheme, verified));
    }

    internal void SetLocalSkin(SkinPackMetadata? pack, bool fullTheme)
    {
        StopLocalLoad();
        activeLocalPack = pack;
        fullThemeEnabled = fullTheme;
        RestoreLocalTextures(fullTheme ? pack?.Id : null);
        if (pack == null)
        {
            RestoreAllLocalCollections();
            loadingDone = 0;
            loadingTotal = 0;
            loadingFailures = 0;
            loadingLabel = "";
            loadingFailureLabel = "";
            localAppliedCollections = 0;
            EvictUnusedPacks();
            log("[skins] local.restoredDefault");
            return;
        }

        localApplyRoutine = coroutineHost.StartCoroutine(ApplyLocalRoutine(pack, fullTheme));
    }

    internal void RefreshLocalForCurrentScene()
    {
        if (activeLocalPack == null || stagingPack != null) return;
        if (localApplyRoutine != null)
        {
            coroutineHost.StopCoroutine(localApplyRoutine);
            localApplyRoutine = null;
        }
        CancelApplication(localPending);
        localApplyRoutine = coroutineHost.StartCoroutine(ApplyLocalRoutine(activeLocalPack, fullThemeEnabled));
    }

    // A pool teardown can invalidate a local Knight material without replacing
    // the hero or changing scene. Inspect after Unity's queued destroys and use
    // only the current choice, even if the player changed it in the meantime.
    private int checkLocalFrame = -1;
    internal void CheckLocalAfterPoolChange() => checkLocalFrame = Time.frameCount + 1;

    private void CheckLocalBody()
    {
        if (checkLocalFrame < 0 || Time.frameCount < checkLocalFrame || IsLoading || IsStaging) return;
        checkLocalFrame = -1;
        var hero = HeroController.instance;
        if (hero == null || activeLocalPack is not { } pack || !pack.Collections.TryGetValue("Knight", out var slots) ||
            !packCache.TryGetValue(pack, out var entries)) return;
        var col = hero.GetComponent<tk2dSpriteAnimator>()?.Library?.GetClipByName("Idle")?.frames[0].spriteCollection?.inst;
        if (col == null || !backups.TryGetValue(col.GetInstanceID(), out var backup) ||
            backup.Collection != col || backup.IsRemote) return;
        bool repaired = false;
        foreach (var (material, slot, _) in backup.Materials)
        {
            if (material == null || !slots.ContainsKey(slot) || !entries.TryGetValue($"Knight:{slot}", out var atlas) ||
                atlas.Texture == null || material.mainTexture == atlas.Texture) continue;
            SetMaterialTexture(material, atlas.Texture);
            repaired = true;
            if (TestRuntime.IsRoomTest) log($"[skins] local.repair slot={slot} texture={atlas.Texture.GetInstanceID()}");
        }
        if (!repaired) return;
        SyncSpriteMaterialInstances();
        hero.GetComponent<tk2dSprite>()?.ForceBuild();
    }

    // SSMP expands its pool by copying the local animator and its materials.
    // A clone made after a local switch can therefore start with our skin on
    // every atlas, even when the peer has never had a custom binding.
    internal void PrepareRemoteAvatar(ushort playerId, GameObject? container)
    {
        if (trueNativeTextures.Count == 0 || FindAvatarBody(container) is not { } body || body == null) return;
        if (remoteBindings.TryGetValue(playerId, out var current) && current.Body == body) return;

        // Only this avatar's copies can be stale. Avoid scanning every TK2D
        // sprite in the scene or changing any shared local source material.
        void RestoreInherited(Material? material, Texture native)
        {
            if (material == null || nativeLocalMaterials.ContainsKey(material)) return;
            var texture = material.mainTexture;
            if (texture == null || IsSkinTexture(texture)) material.mainTexture = native;
        }

        var sprite = body.GetComponent<tk2dSprite>();
        var instances = sprite != null ? SpriteMaterialInstancesField.GetValue(sprite) as Dictionary<Material, Material> : null;
        var displayed = body.GetComponent<Renderer>()?.sharedMaterial;
        var definitions = sprite != null ? sprite.Collection?.inst?.spriteDefinitions : null;
        var source = sprite != null && definitions != null && (uint)sprite.spriteId < definitions.Length
            ? definitions[sprite.spriteId]?.materialInst : null;
        foreach (var col in body.GetComponents<tk2dSpriteCollectionData>())
        {
            var collection = col.inst;
            if (collection == null || RemoteAvatarBody(collection) != body) continue;
            // Include non-body collections from local full themes. They must
            // never become part of the remote player's native baseline.
            var baseline = CaptureCollection(collection, ResolveRemoteCollectionKey(collection), isRemote: true);
            foreach (var (material, _, native) in baseline.Materials)
            {
                if (native == null || IsSkinTexture(native)) continue;
                RestoreInherited(material, native);
                if (instances != null && instances.TryGetValue(material, out var copy)) RestoreInherited(copy, native);
                // The live renderer can have a separate copy, even after the
                // old local texture has been evicted. Match by definition.
                if (material == source) RestoreInherited(displayed, native);
            }
        }
    }

    internal void ApplyRemotePlayerSkin(ushort playerId, GameObject? container, SkinPackMetadata? pack, bool bodyOnly)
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
            old.Body == body && old.Library == library && old.Knight == knight && old.BodyOnly == bodyOnly && ReferenceEquals(old.Pack, pack) &&
            (old.Routine != null || (old.KnightMaterial == knightMaterial && old.KnightTexture == knightMaterial?.mainTexture &&
                (old.RetryAt == 0 || Time.unscaledTime < old.RetryAt)))) return;

        if (remoteBindings.Remove(playerId, out old)) RestoreRemoteBinding(old);
        var binding = new RemoteBinding(container, body, library, pack, bodyOnly) { Knight = knight };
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
        if (binding.CrestRoutine != null) coroutineHost.StopCoroutine(binding.CrestRoutine);
        CancelApplication(binding.Pending);
        CancelApplication(binding.CrestPending);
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

    private IEnumerator ApplyLocalRoutine(SkinPackMetadata pack, bool includeFullTheme, Action<bool>? verified = null)
    {
        LocalLoads++;
        var staged = verified == null ? null : new List<(CollectionBackup Backup, Dictionary<int, Texture2D> Slots)>();
        if (staged == null)
        {
            localAppliedCollections = 0;
            localDecodeFailed = false;
        }
        loadingTotal = 0;
        // Even a fully cached application must not leave a completed handle registered.
        yield return null;
        PruneDestroyedBackups();
        if (staged == null) RestoreLocalTextures(includeFullTheme ? pack.Id : null);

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
            if (col == null) continue;
            string colName = !string.IsNullOrEmpty(col.spriteCollectionName) ? col.spriteCollectionName : col.name;
            if (!SkinCatalogRules.TryResolveCollectionMatch(pack.Collections, colName, out var atlases, out var matchedKey) ||
                atlases == null)
            {
                continue;
            }

            var tier = SkinCatalogRules.ClassifyCollection(matchedKey);
            if (!includeFullTheme && tier != SkinCollectionTier.CoreCharacter) continue;
            if (IsRemotePlayerCollection(col)) continue;
            var runtimeCollection = col.inst;
            if (runtimeCollection == null || IsRemotePlayerCollection(runtimeCollection) ||
                !targetIds.Add(runtimeCollection.GetInstanceID())) continue;
            targets.Add((runtimeCollection, matchedKey, atlases));
        }

        // Restore any previously modified local collection not in this pass.
        void RestoreUnmatched()
        {
            foreach (var kv in backups.ToArray())
            {
                if (!kv.Value.IsRemote && kv.Value.Collection != null && !targetIds.Contains(kv.Key))
                    RestoreCollection(kv.Value);
            }
        }
        if (staged == null) RestoreUnmatched();

        // On a cold decoder, start with the small slash effect before the first
        // large upload. Keep the body first on swaps and on constrained budgets.
        bool cold = atlasBytes == 0 && budget.CanLoadSlashFirst(pack);
        int Priority(string key) => cold && key.Equals("Knight Slash Cln", StringComparison.OrdinalIgnoreCase) ? 0 :
            key.Equals("Knight", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
        targets.Sort((a, b) =>
        {
            int order = Priority(a.MatchedKey).CompareTo(Priority(b.MatchedKey));
            if (order != 0) return order;
            return StringComparer.OrdinalIgnoreCase.Compare(a.MatchedKey, b.MatchedKey);
        });

        int totalAtlases = 0;
        foreach (var t in targets) totalAtlases += t.Atlases.Count;
        loadingLabel = pack.DisplayName;
        loadingDone = 0;
        loadingTotal = totalAtlases;
        loadingFailures = 0;
        loadingFailureLabel = "";

        int appliedCols = 0;
        foreach (var (col, matchedKey, atlases) in targets)
        {
            if (col == null) continue;
            var backup = EnsureBackup(col, matchedKey, isRemote: false);
            foreach (var kv in atlases.OrderBy(a => a.Key))
            {
                while (col != null && !ResolveAtlas(pack, matchedKey, kv.Key, kv.Value, backup, localPending))
                    yield return null;
                loadingDone++;
            }

            if (col != null)
            {
                if (staged == null) ApplyAtlasesToCollection(backup, localPending);
                else staged.Add((backup, new Dictionary<int, Texture2D>(localPending)));
                if (localPending.Count > 0) appliedCols++;
            }
            ClearPending(localPending);
        }

        if (staged != null)
        {
            stagingPack = null;
            if (loadingFailures > 0 || staged.Count != targets.Count || staged.Any(t => t.Backup.Collection == null) ||
                (pack.HasHornetBody && !targets.Any(t => t.MatchedKey.Equals("Knight", StringComparison.OrdinalIgnoreCase))) ||
                appliedCols == 0)
            {
                localApplyRoutine = null;
                loadingTotal = 0;
                EvictUnusedPacks();
                verified!(false);
                yield break;
            }
            activeLocalPack = pack;
            localDecodeFailed = false;
            fullThemeEnabled = includeFullTheme;
            RestoreLocalTextures(null);
            RestoreUnmatched();
            foreach (var (backup, slots) in staged) ApplyAtlasesToCollection(backup, slots);
        }
        SyncSpriteMaterialInstances();
        localAppliedCollections = appliedCols;
        verified?.Invoke(true);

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
            if (textureBackups.TryGetValue(id, out var prior))
            {
                if (prior.Texture != null) continue;
                textureBackups.Remove(id);
            }
            while (tex != null && !ApplyThemeTexture(pack, entry, tex, id)) yield return null;
            localAppliedTexture2Ds = textureBackups.Count;
        }
    }

    private bool ApplyThemeTexture(SkinPackMetadata pack, SkinAssetEntry entry, Texture2D tex, int id)
    {
        if (!tex.isReadable || !CanRestoreTextureFormat(tex.format) || tex.width != entry.Width || tex.height != entry.Height)
            return true;
        long original = PixelBytes(tex);
        var admission = Admit(entry, original, tex.mipmapCount > 1);
        if (admission != SkinDecodeAdmission.Ready) return admission == SkinDecodeAdmission.Decline;
        var bytes = ReadPng(pack, entry);
        if (bytes == null)
        {
            MarkLoadFallback(pack, entry, "主题贴图读取失败");
            return true;
        }
        bool applied = false;
        try
        {
            // Keep the full original mip chain until restoration has actually succeeded.
            var backup = new TextureBackup(tex, pack.Id);
            if (backup.Data.LongLength != original)
            {
                log($"[skins] texture.applySkipped name={tex.name} unexpectedRawBytes={backup.Data.LongLength} expected={original}");
                return true;
            }
            textureBackups[id] = backup;
            applied = tex.LoadImage(bytes, markNonReadable: false);
            backup.ReplacementBytes = TextureBytes(tex);
        }
        catch (Exception ex)
        {
            log($"[skins] texture.applySkipped name={tex.name} reason={ex.Message}");
        }
        if (!applied) RestoreLocalTexture(id);
        return true;
    }

    private void MarkLoadFallback(SkinPackMetadata pack, SkinAssetEntry entry, string reason)
    {
        loadingFailures++;
        if (loadingFailureLabel.Length == 0) loadingFailureLabel = reason;
        log($"[skins] atlas.fallback pack=\"{pack.DisplayName}\" path=\"{entry.RelativePath}\" reason={reason}");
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
            budget.Released(Time.frameCount, backup.Data.LongLength + backup.ReplacementBytes);
        }
        catch (Exception ex)
        {
            log($"[skins] texture.restoreFailed id={id} reason={ex.Message}");
        }
    }

    private IEnumerator ApplyRemoteRoutine(ushort playerId, RemoteBinding binding)
    {
        RemoteLoads++;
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
            if (!SkinActionRules.UsePeerAtlas(matchedKey, binding.BodyOnly, true))
                continue;

            var backup = EnsureBackup(col, matchedKey, isRemote: true);
            binding.Collections.Add(backup);
            foreach (var kv in atlases.OrderBy(a => a.Key))
            {
                while (col != null && !ResolveAtlas(pack, matchedKey, kv.Key, kv.Value, backup, binding.Pending))
                    yield return null;
            }

            if (col != null)
            {
                ApplyAtlasesToCollection(backup, binding.Pending);
                applied++;
            }
            ClearPending(binding.Pending);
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
        return backups[id] = CaptureCollection(col, collectionKey, isRemote);
    }

    private static bool IsSkinTexture(Texture texture) => texture.name.StartsWith("scskin:", StringComparison.Ordinal);

    private CollectionBackup CaptureCollection(tk2dSpriteCollectionData col, string collectionKey, bool isRemote)
    {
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

                if (nativeTex != null && !IsSkinTexture(nativeTex) &&
                    (!trueNativeTextures.TryGetValue((collectionKey, atlasIdx), out var saved) || saved == null))
                    trueNativeTextures[(collectionKey, atlasIdx)] = nativeTex;
            }
            else if (trueNativeTextures.TryGetValue((collectionKey, atlasIdx), out var knownNative) && knownNative != null)
            {
                nativeTex = knownNative;
            }
            else if (nativeTex == null || IsSkinTexture(nativeTex))
            {
                // The TK2D texture array is copied unchanged even when the
                // material already contains a replacement from another scene.
                nativeTex = col.textures != null && (uint)atlasIdx < col.textures.Length ? col.textures[atlasIdx] : null;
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
        if (material.mainTexture is { } previous) awaitingSpriteSync.Add(previous);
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
        awaitingSpriteSync.Clear();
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

    private static long PixelBytes(Texture2D texture)
    {
        int bytesPerPixel = texture.format switch
        {
            TextureFormat.Alpha8 => 1,
            TextureFormat.RGB24 => 3,
            _ => 4
        };
        return SkinTextureBudget.PixelBytes(texture.width, texture.height, bytesPerPixel, texture.mipmapCount);
    }

    private static long TextureBytes(Texture2D texture) => PixelBytes(texture) * (texture.isReadable ? 2 : 1);

    private static byte[]? ReadPng(SkinPackMetadata pack, SkinAssetEntry entry)
    {
        if (entry.ByteLength <= 0 || entry.ByteLength > SkinCatalogRules.MaxAtlasBytes) return null;
        var bytes = pack.ReadBytes(entry, (int)entry.ByteLength);
        // Files may have changed since discovery. Do not decode against a stale estimate.
        return bytes != null && bytes.LongLength == entry.ByteLength &&
            SkinCatalogRules.TryReadPngDimensions(bytes, out int width, out int height) &&
            width == entry.Width && height == entry.Height ? bytes : null;
    }

    private (long Backups, long Readable) ThemeUsage()
    {
        long raw = 0, textures = 0;
        foreach (var backup in textureBackups.Values)
        {
            raw += backup.Data.LongLength;
            if (backup.Texture != null) textures += backup.ReplacementBytes;
        }
        return (raw, textures);
    }

    private SkinDecodeAdmission Admit(SkinAssetEntry entry, long original = 0, bool mipChain = false,
        CollectionBackup? replacing = null, Dictionary<int, Texture2D>? pending = null)
    {
        int frame = Time.frameCount;
        if (atlasLoad != null || !draining.IsCompleted || budget.Busy(frame)) return SkinDecodeAdmission.Wait;
        var theme = ThemeUsage();
        long resident = atlasBytes + theme.Backups + theme.Readable;
        long peak = SkinTextureBudget.PeakBytes(entry.Width, entry.Height, entry.ByteLength, original, mipChain);
        var plan = budget.Plan(frame, resident, peak, 0);
        if (plan == SkinDecodeAdmission.Decline)
        {
            // A hot swap may have changed a source material while a sprite still
            // holds its old copy. Synchronize those copies before choosing victims.
            if (peak <= budget.Limit - theme.Backups - theme.Readable) SyncSpriteMaterialInstances();
            var idle = IdleAtlases(out long idleBytes);
            // Publish only completed slots under pressure to release the old body.
            if (replacing != null && pending != null && pending.Count > 0 &&
                peak <= budget.Limit - theme.Backups - theme.Readable &&
                budget.Plan(frame, resident, peak, idleBytes) == SkinDecodeAdmission.Decline)
            {
                foreach (var (material, index, _) in replacing.Materials)
                    if (pending.TryGetValue(index, out var replacement)) SetMaterialTexture(material, replacement);
                SyncSpriteMaterialInstances();
                idle = IdleAtlases(out idleBytes);
            }
            plan = budget.Plan(frame, resident, peak, idleBytes, deferPinned: replacing != null);
            if (plan == SkinDecodeAdmission.Trim)
                Trim(idle, resident + peak - budget.Limit, false);
            else if (plan == SkinDecodeAdmission.Decline)
            {
                skippedDecodes++;
                log($"[skins] budget.skipped path=\"{entry.RelativePath}\" pinnedBytes={resident - idleBytes} peakBytes={peak} limitBytes={budget.Limit}");
            }
        }
        // A pressure scan or decline also consumes this frame's work slot.
        if (plan != SkinDecodeAdmission.Wait) budget.Started(frame);
        return plan;
    }

    private void ClearPending(Dictionary<int, Texture2D> pending)
    {
        if (atlasLoad?.Owner == pending) ReleaseLoad();
        pending.Clear();
    }

    private void CancelApplication(Dictionary<int, Texture2D> owner)
    {
        ClearPending(owner);
        if (deferred.Count == 0) return;
        if (atlasLoad?.Owner is DeferredAtlas retry && retry.Owner == owner) ReleaseLoad();
        deferred.RemoveAll(item => item.Owner == owner);
        retryCount = deferred.Count;
    }

    private void ReleaseLoad()
    {
        var load = atlasLoad!;
        atlasLoad = null;
        budget.Started(Time.frameCount);
        draining = load.Release();
    }

    // A local application and each remote binding have distinct pending maps.
    // An interrupted owner cannot publish into the next skin or a pooled avatar.
    private bool ResolveAtlas(SkinPackMetadata pack, string collectionKey, int atlasIndex, SkinAssetEntry assetEntry,
        CollectionBackup backup, Dictionary<int, Texture2D> pending, DeferredAtlas? retry = null)
    {
        object owner = (object?)retry ?? pending;
        if (atlasLoad == null)
        {
            string key = $"{collectionKey}:{atlasIndex}";
            if (packCache.TryGetValue(pack, out var entries) && entries.TryGetValue(key, out var existing))
            {
                if (existing.Texture is Texture2D texture && texture != null)
                {
                    existing.LastUse = ++useSequence;
                    pending[atlasIndex] = texture;
                    return true;
                }
                atlasBytes -= existing.Bytes;
                entries.Remove(key);
                if (entries.Count == 0) packCache.Remove(pack);
            }
            // Never publish individual slots or defer them past the validation
            // boundary of a rescan. Insufficient headroom keeps the old skin.
            var admission = stagingPack == pack && pending == localPending
                ? Admit(assetEntry) : Admit(assetEntry, replacing: backup, pending: pending);
            if (admission == SkinDecodeAdmission.Defer)
            {
                deferred.Add(retry ?? new DeferredAtlas(pack, collectionKey, atlasIndex, assetEntry, backup, pending));
                if (retry == null) log($"[skins] budget.deferred fp={pack.Fingerprint} key={key}");
                return true;
            }
            if (admission != SkinDecodeAdmission.Ready)
            {
                if (admission == SkinDecodeAdmission.Decline)
                {
                    if (!backup.IsRemote) MarkLoadFallback(pack, assetEntry, "纹理预算不足，暂用原版");
                }
                return admission == SkinDecodeAdmission.Decline;
            }
            Decodes++;
            atlasLoad = new SkinAtlasLoad(owner, key, pack, assetEntry);
            return false;
        }
        if (atlasLoad.Owner != owner) return false;

        var load = atlasLoad;
        Texture2D? tex = null;
        double start = TestRuntime.IsRoomTest ? Time.realtimeSinceStartupAsDouble : 0;
        try
        {
            if (!load.TryFinish(out tex)) return false;
            tex!.name = $"scskin:{pack.Fingerprint}:{collectionKey}:atlas{atlasIndex}";
            var nativeTemplate = FindNativeTexture(backup, atlasIndex);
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

            var atlas = new SkinAtlas<Texture>(tex, TextureBytes(tex), ++useSequence);
            if (!packCache.TryGetValue(pack, out var cached))
                packCache.Add(pack, cached = new Dictionary<string, SkinAtlas<Texture>>(StringComparer.OrdinalIgnoreCase));
            cached.Add(load.Key, atlas);
            atlasBytes += atlas.Bytes;
            pending[atlasIndex] = tex;
        }
        catch (Exception ex)
        {
            if (tex != null) UnityEngine.Object.Destroy(tex);
            log($"[skins] decode.failed pack=\"{pack.DisplayName}\" key={load.Key} error={ex.GetType().Name}:{ex.Message}");
            if (!backup.IsRemote)
            {
                if (stagingPack == null) localDecodeFailed = true;
                MarkLoadFallback(pack, assetEntry, "贴图加载失败，暂用原版");
            }
        }
        ReleaseLoad();
        if (TestRuntime.IsRoomTest && (collectionKey == "Knight" || collectionKey == "Knight Slash Cln"))
            log($"[skins] atlas.done fp={pack.Fingerprint} key={load.Key} requestFrame={load.RequestFrame} " +
                $"sendAt={load.SendAt:F3} sendMs={load.SendMs:F2} frame={Time.frameCount} finishMs={(Time.realtimeSinceStartupAsDouble - start) * 1000:F2}");
        return true;
    }

    // Revisit each deferred slot once after a binding changes. A still-pinned
    // atlas goes to the back and sleeps until another application or release.
    internal void RetryDeferred()
    {
        if (retryCount == 0) return;
        var item = deferred[0];
        if (atlasLoad == null)
        {
            if (localApplyRoutine != null || !draining.IsCompleted || budget.Busy(Time.frameCount)) return;
            foreach (var binding in remoteBindings.Values)
                if (binding.Routine != null || binding.CrestRoutine != null) return;
        }
        else if (atlasLoad.Owner != item) return;

        if (item.Backup.Collection == null)
        {
            if (atlasLoad != null) ReleaseLoad();
        }
        else if (!ResolveAtlas(item.Pack, item.Key, item.Index, item.Entry, item.Backup, item.Owner, item)) return;
        deferred.RemoveAt(0);
        retryCount--;
        if (!item.Owner.Remove(item.Index, out var texture)) return;
        foreach (var (material, index, _) in item.Backup.Materials)
            if (index == item.Index) SetMaterialTexture(material, texture);
        SyncSpriteMaterialInstances();
        foreach (var binding in remoteBindings.Values)
            if (binding.Pending == item.Owner) binding.KnightTexture = binding.KnightMaterial?.mainTexture;
        log($"[skins] budget.recovered fp={item.Pack.Fingerprint} key={item.Key}:{item.Index}");
    }

    private List<(SkinPackMetadata Pack, string Key, SkinAtlas<Texture> Atlas)> IdleAtlases(out long bytes, bool keepFallback = false)
    {
        var pinned = new HashSet<Texture>(awaitingSpriteSync);
        if (stagingPack != null && packCache.TryGetValue(stagingPack, out var staged))
            foreach (var atlas in staged.Values) pinned.Add(atlas.Texture);
        if (keepFallback && previewFallback != null && packCache.TryGetValue(previewFallback, out var fallback))
            foreach (var atlas in fallback.Values) pinned.Add(atlas.Texture);
        foreach (var tex in localPending.Values) pinned.Add(tex);
        foreach (var binding in remoteBindings.Values)
        {
            if (packCache.TryGetValue(binding.Pack, out var entries))
                foreach (string key in binding.ActionKeys)
                    if (entries.TryGetValue(key, out var action)) pinned.Add(action.Texture);
            foreach (var tex in binding.Pending.Values) pinned.Add(tex);
            if (binding.KnightTexture != null) pinned.Add(binding.KnightTexture);
            // Remote bindings can outlive a collection registry entry during a scene change.
            foreach (var backup in binding.Collections)
                foreach (var (material, _, original) in backup.Materials)
                {
                    if (original != null) pinned.Add(original);
                    if (material != null && material.mainTexture is { } bound) pinned.Add(bound);
                }
        }
        foreach (var (material, original) in nativeLocalMaterials)
        {
            if (original != null) pinned.Add(original);
            if (material != null && material.mainTexture is { } bound) pinned.Add(bound);
        }
        return SkinAtlas<Texture>.Idle(packCache, pinned, out bytes);
    }

    private void Trim(List<(SkinPackMetadata Pack, string Key, SkinAtlas<Texture> Atlas)> idle, long bytes, bool enforceCount)
    {
        foreach (var (pack, key, atlas) in idle)
        {
            if (bytes <= 0 && (!enforceCount || packCache.Count <= MaxCachedPacks)) break;
            var entries = packCache[pack];
            entries.Remove(key);
            if (entries.Count == 0) packCache.Remove(pack);
            if (atlas.Texture != null)
            {
                UnityEngine.Object.Destroy(atlas.Texture);
                budget.Released(Time.frameCount, atlas.Bytes);
            }
            atlasBytes -= atlas.Bytes;
            bytes -= atlas.Bytes;
        }
    }

    private void EvictUnusedPacks()
    {
        retryCount = deferred.Count;
        if (packCache.Count <= MaxCachedPacks && atlasBytes <= budget.IdleLimit) return;
        var idle = IdleAtlases(out long idleBytes, keepFallback: true);
        Trim(idle, idleBytes - budget.IdleLimit, true);
    }

    internal string TextureStatus()
    {
        IdleAtlases(out long idleBytes);
        var theme = ThemeUsage();
        return $"atlasPinnedBytes={atlasBytes - idleBytes} atlasIdleBytes={idleBytes} themeBytes={theme.Readable} " +
            $"backupBytes={theme.Backups} releasingBytes={budget.Releasing(Time.frameCount)} textureLimitBytes={budget.Limit} budgetSkips={skippedDecodes} " +
            $"atlasDeferred={deferred.Count} atlasLoading={atlasLoad != null || !draining.IsCompleted || retryCount > 0} loadFailures={loadingFailures}";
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
        CancelApplication(localPending);
        RestoreLocalTextures(null);
        RestoreAllLocalCollections();
        ReleaseAvatars();
        ClearAllRemotePlayers();

        foreach (var entry in packCache.Values)
        {
            foreach (var atlas in entry.Values)
            {
                if (atlas.Texture != null) UnityEngine.Object.Destroy(atlas.Texture);
            }
        }
        packCache.Clear();
        atlasBytes = 0;
        backups.Clear();
        nativeLocalMaterials.Clear();
    }
}
#endif
