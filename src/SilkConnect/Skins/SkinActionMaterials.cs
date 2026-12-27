#if WITH_SSMP
using System;
using System.Collections;
using System.Collections.Generic;
using SilkConnect.Combat;
using SSMP.Api.Client;
using SSMP.Internals;
using UnityEngine;

namespace SilkConnect.Skins;

internal sealed partial class SkinRuntimeEngine
{
    // SSMP's Slash(Clone) and PlayerMotion's crest overrides can both point at
    // the local hero's collections. Only the rendering instance is ours here.
    private sealed class ActionMaterial(Renderer renderer)
    {
        internal readonly Renderer Renderer = renderer;
        internal Material? Source, Copy;
        internal int Frame;

        internal void Apply(Material source, Texture texture)
        {
            Source = source;
            Frame = Time.frameCount;
            if (Copy == null) Copy = new Material(source);
            else
            {
                if (Copy.shader != source.shader) Copy.shader = source.shader;
                Copy.CopyPropertiesFromMaterial(source);
            }
            Copy.mainTexture = texture;
            if (Renderer.sharedMaterial != Copy) Renderer.sharedMaterial = Copy;
        }

        internal void Restore()
        {
            if (Renderer != null && Renderer.sharedMaterial == Copy && Source != null) Renderer.sharedMaterial = Source;
            if (Copy != null) UnityEngine.Object.Destroy(Copy);
        }
    }

    private sealed class Avatar(IClientPlayer player, GameObject body, GameObject root)
    {
        internal readonly IClientPlayer Player = player;
        internal readonly GameObject Body = body, Root = root;
        internal readonly List<ActionMaterial> Overrides = new();
        internal bool ActionsReady = true;

        internal void Restore()
        {
            foreach (var item in Overrides) item.Restore();
            Overrides.Clear();
            ActionsReady = true;
        }
    }

    private readonly Dictionary<ushort, Avatar> avatars = new();
    private readonly List<tk2dSprite> actionSprites = new();

    internal void TrackAvatar(IClientPlayer player)
    {
        ReleaseAvatar(player.Id);
        if (player.PlayerContainer is { } root && FindAvatarBody(root) is { } body)
            avatars[player.Id] = new Avatar(player, body, root);
    }

    internal void ReleaseAvatar(ushort id)
    {
        if (avatars.Remove(id, out var avatar)) avatar.Restore();
    }

    internal void ReleaseAvatars()
    {
        foreach (var avatar in avatars.Values) avatar.Restore();
        avatars.Clear();
    }

    // Resolve the actual override used by motion playback, without keeping
    // every unequipped weapon in memory. A shared collection supplies only
    // the native texture settings; its materials are never written or pinned.
    private IEnumerator LoadCrest(RemoteBinding binding, CrestType crest)
    {
        binding.Crest = crest;
        CancelApplication(binding.CrestPending);
        binding.ActionKeys.Clear();
        yield return null;
        if (!binding.BodyOnly)
        {
            var pack = binding.Pack;
            var clip = PlayerMotion.TryResolveCrestClip(crest, "SlashAlt") ?? PlayerMotion.TryResolveCrestClip(crest, "Slash");
            foreach (var frame in clip?.frames ?? Array.Empty<tk2dSpriteAnimationFrame>())
            {
                var collection = frame?.spriteCollection?.inst;
                if (collection == null || IsRemotePlayerCollection(collection)) continue;
                string key = ResolveRemoteCollectionKey(collection);
                if (!key.StartsWith("Hornet CrestWeapon", StringComparison.OrdinalIgnoreCase) ||
                    !SkinCatalogRules.TryResolveCollectionMatch(pack.Collections, key, out var slots, out var matched) || slots == null) continue;
                foreach (var slot in slots)
                {
                    if (!binding.ActionKeys.Add($"{matched}:{slot.Key}")) continue;
                    if (collection == null) break;
                    var template = new CollectionBackup(collection, true);
                    while (collection != null && !ResolveAtlas(pack, matched, slot.Key, slot.Value, template, binding.CrestPending))
                        yield return null;
                    ClearPending(binding.CrestPending);
                }
            }
        }
        binding.CrestRoutine = null;
        EvictUnusedPacks();
    }

    private Texture? ActionTexture(RemoteBinding? binding, tk2dSpriteCollectionData collection, int slot, out bool available)
    {
        string key = ResolveRemoteCollectionKey(collection);
        available = true;
        if (binding != null && SkinCatalogRules.TryResolveCollectionMatch(binding.Pack.Collections, key, out var slots, out var matched) &&
            SkinActionRules.UsePeerAtlas(matched, binding.BodyOnly, slots?.ContainsKey(slot) == true))
        {
            if (packCache.TryGetValue(binding.Pack, out var cached) && cached.TryGetValue($"{matched}:{slot}", out var entry) &&
                entry.Texture != null) return entry.Texture;
            available = false;
        }
        if (trueNativeTextures.TryGetValue((key, slot), out var original) && original != null) return original;
        return collection.textures is { } textures && (uint)slot < textures.Length ? textures[slot] : null;
    }

    internal void UpdateAvatarActions()
    {
        CheckLocalBody();
        foreach (var (id, avatar) in avatars)
        {
            if (avatar.Root == null || avatar.Body == null || avatar.Player.PlayerContainer != avatar.Root) continue;
            remoteBindings.TryGetValue(id, out var binding);
            if (binding != null && binding.Body != avatar.Body) binding = null;
            if (binding != null && binding.Routine == null && binding.Crest != avatar.Player.CrestType)
            {
                if (binding.CrestRoutine != null) coroutineHost.StopCoroutine(binding.CrestRoutine);
                binding.CrestRoutine = coroutineHost.StartCoroutine(LoadCrest(binding, avatar.Player.CrestType));
            }
            if (binding == null && activeLocalPack == null && avatar.Overrides.Count == 0) continue;
            avatar.ActionsReady = true;
            avatar.Root.GetComponentsInChildren(false, actionSprites);
            foreach (var sprite in actionSprites)
            {
                if (sprite == null || sprite.Collection?.inst is not { } col || col == null || col == binding?.Knight ||
                    IsRemotePlayerCollection(col) || (uint)sprite.spriteId >= col.spriteDefinitions.Length ||
                    SkinCatalogRules.ClassifyCollection(ResolveRemoteCollectionKey(col)) != SkinCollectionTier.CoreCharacter) continue;
                var renderer = sprite.GetComponent<Renderer>();
                if (renderer == null || !renderer.enabled || renderer.sharedMaterial == null) continue;
                int slot = col.spriteDefinitions[sprite.spriteId].materialId;
                var texture = ActionTexture(binding, col, slot, out bool available);
                avatar.ActionsReady &= available && texture != null;
                ActionMaterial? item = null;
                foreach (var existing in avatar.Overrides)
                    if (existing.Renderer == renderer) { item = existing; break; }
                var source = renderer.sharedMaterial;
                if (item != null && source == item.Copy) source = item.Source;
                if (source == null || texture == null || source.mainTexture == texture) continue;
                if (item == null) avatar.Overrides.Add(item = new ActionMaterial(renderer));
                item.Apply(source, texture);
            }
            actionSprites.Clear();
            for (int i = avatar.Overrides.Count - 1; i >= 0; i--)
            {
                var item = avatar.Overrides[i];
                if (item.Frame == Time.frameCount) continue;
                item.Restore();
                avatar.Overrides.RemoveAt(i);
            }
        }
    }
}
#endif
