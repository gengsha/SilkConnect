#if WITH_SSMP
using System;
using System.Collections.Generic;
using HarmonyLib;
using SSMP.Api.Client;
using UnityEngine;

namespace SilkConnect.Visuals;

// SSMP 0.3.1 assigns the live container after checkout, and clears it before
// returning the slot to the pool. The public scene event is not the checkout.
internal static class RemoteAvatarLifecycle
{
    private static bool installed;
    internal static event Action<IClientPlayer>? Ready;
    internal static event Action<IClientPlayer>? Released;

    internal static void Install(Action<string> log)
    {
        if (installed) return;
        var type = typeof(IClientPlayer).Assembly.GetType("SSMP.Game.Client.ClientPlayerData");
        var target = type == null ? null : AccessTools.PropertySetter(type, nameof(IClientPlayer.PlayerContainer));
        if (target == null)
        {
            log("[avatar] SSMP container setter unavailable");
            return;
        }
        new Harmony("org.silkconnect.avatar").Patch(target,
            prefix: new HarmonyMethod(typeof(RemoteAvatarLifecycle), nameof(BeforeAssignment)),
            postfix: new HarmonyMethod(typeof(RemoteAvatarLifecycle), nameof(AfterAssignment)));
        installed = true;
    }

    private static void BeforeAssignment(IClientPlayer __instance, GameObject? __0)
    {
        if (__instance.PlayerContainer != null && __instance.PlayerContainer != __0)
            Released?.Invoke(__instance);
    }

    private static void AfterAssignment(IClientPlayer __instance)
    {
        if (__instance.PlayerContainer is not { } container) return;
        RepairSpriteMaterials(container);
        Ready?.Invoke(__instance);
    }

    // SSMP can clone a TK2D collection before its source collection has created
    // per-definition material instances. Its copied materialInsts array then
    // makes TK2D.Init() return early, leaving some definitions without a material.
    internal static void RepairSpriteMaterials(GameObject container)
    {
        var seen = new HashSet<tk2dSpriteCollectionData>();
        var collections = new List<tk2dSpriteCollectionData>();

        void Add(tk2dSpriteCollectionData? source)
        {
            if (source == null) return;
            var instance = source.inst;
            if (instance != null && seen.Add(instance)) collections.Add(instance);
        }

        foreach (var collection in container.GetComponentsInChildren<tk2dSpriteCollectionData>(true)) Add(collection);
        foreach (var animator in container.GetComponentsInChildren<tk2dSpriteAnimator>(true))
        {
            var clips = animator.Library?.clips;
            if (clips == null) continue;
            foreach (var clip in clips)
            {
                if (clip?.frames == null) continue;
                foreach (var frame in clip.frames) Add(frame?.spriteCollection);
            }
        }

        foreach (var collection in collections) RepairCollection(collection);
    }

    internal static void RepairClipMaterials(tk2dSpriteAnimationClip? clip)
    {
        if (clip?.frames == null) return;
        tk2dSpriteCollectionData? lastRepaired = null;
        foreach (var frame in clip.frames)
        {
            if (frame == null) continue;
            var source = frame.spriteCollection;
            if (source == null || ReferenceEquals(source, lastRepaired)) continue;
            var instance = source.inst;
            if (instance == null) continue;
            var definitions = instance.spriteDefinitions;
            if (definitions != null && (uint)frame.spriteId < (uint)definitions.Length)
            {
                var def = definitions[frame.spriteId];
                // Use Unity's overloaded != operator so destroyed Material instances still trigger repair.
                if (def != null && def.materialInst != null) continue;
            }
            lastRepaired = source;
            RepairCollection(instance);
        }
    }

    private static void RepairCollection(tk2dSpriteCollectionData? collection)
    {
        if (collection == null) return;
        var definitions = collection.spriteDefinitions;
        if (definitions == null) return;
        var instances = collection.materialInsts;
        bool hasInstances = instances != null && instances.Length > 0;
        foreach (var definition in definitions)
        {
            if (definition == null || definition.materialInst != null) continue;
            Material? resolved = null;
            if (hasInstances && collection.materialIdsValid && definition.materialId >= 0 && definition.materialId < instances!.Length)
                resolved = instances[definition.materialId];
            resolved ??= definition.material;
            if (resolved == null && hasInstances)
            {
                int fallbackId = definition.materialId >= 0 && definition.materialId < instances!.Length ? definition.materialId : 0;
                resolved = instances![fallbackId] ?? instances[0];
            }
            if (resolved != null) definition.materialInst = resolved;
        }
    }
}
#endif
