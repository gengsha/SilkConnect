#if WITH_SSMP
// Unified teammate visual opacity manager for SilkConnect.
// Design reference: hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// src/HKMP/Animation/RemotePlayerVisuals.cs & src/HollowConnect/CoopMod.cs.
//
// Fades:
// 1. Remote teammate bodies ("Player Prefab" inside SSMP "Player Container") and all their attached
//    SSMP attacks, bind bursts, silk skills, Flea Brew, and Sawtooth Circlet effects, while keeping
//    the "Username" label crisp and readable.
// 2. Detached world-space SSMP effects spawned during AnimationManager.OnPlayerAnimationUpdate
//    (Straight Pin, Tri Pin, Longpin, Tacks, Silk Skills, etc.) via lightweight creation-scope hooks.
// 3. SilkConnect's own lightweight tool visuals (which directly read CurrentOpacity).
//
// Zero per-frame cost when TeammateOpacity >= 1.0 (components disable themselves cleanly).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SSMP.Api.Client;
using UnityEngine;

namespace SilkConnect.Visuals;

[DefaultExecutionOrder(-10000)]
internal sealed class RemoteOpacityPreUpdate : MonoBehaviour
{
    internal RemoteVisualOpacity? Owner;

    private void Update()
    {
        Owner?.RestoreSprites();
    }
}

[DefaultExecutionOrder(10000)]
internal sealed class RemoteVisualOpacity : MonoBehaviour
{
    internal bool DynamicChildren { get; private set; }
    internal bool Owned { get; private set; }
    private int lastCheckoutFrame = -1;
    internal float LastRenderedAlpha { get; private set; } = 1f;
    internal int LateUpdateTicks { get; private set; }

    private RemoteOpacityPreUpdate? preUpdate;
    private tk2dBaseSprite[] sprites = Array.Empty<tk2dBaseSprite>();
    private SpriteRenderer[] images = Array.Empty<SpriteRenderer>();
    private ParticleSystem[] particles = Array.Empty<ParticleSystem>();
    private Color[] spriteColors = Array.Empty<Color>();
    private Color[] imageColors = Array.Empty<Color>();
    private ParticleSystem.MinMaxGradient[] particleColors = Array.Empty<ParticleSystem.MinMaxGradient>();

    private bool tinted;
    private bool particlesFaded;
    private bool dirty = true;
    private float nextChildCheck;
    private float appliedParticleOpacity = 1f;
    private int lastChildHash;

    private void Awake()
    {
        preUpdate = gameObject.GetComponent<RemoteOpacityPreUpdate>() ?? gameObject.AddComponent<RemoteOpacityPreUpdate>();
        preUpdate.Owner = this;
        TeammateOpacityManager.Register(this);
    }

    internal void Checkout(bool dynamicChildren)
    {
        if (Owned && DynamicChildren == dynamicChildren && lastCheckoutFrame == Time.frameCount) return;
        lastCheckoutFrame = Time.frameCount;
        bool needsEnable = !Owned || DynamicChildren != dynamicChildren;
        Owned = true;
        DynamicChildren = dynamicChildren;
        MarkDirty();
        if (needsEnable) RefreshEnabled();
    }

    internal void Release()
    {
        if (!Owned) return;
        Owned = false;
        RefreshEnabled();
    }

    internal void MarkDirty()
    {
        dirty = true;
        nextChildCheck = 0f;
    }

    internal void RefreshEnabled()
    {
        float opacity = TeammateOpacityManager.CurrentOpacity;
        bool shouldRun = Owned && opacity < 0.999f;
        if (!shouldRun)
        {
            RestoreAll();
            enabled = false;
            if (preUpdate != null) preUpdate.enabled = false;
            return;
        }

        enabled = true;
        if (preUpdate != null) preUpdate.enabled = true;
    }

    private void OnTransformChildrenChanged() => MarkDirty();

    private void OnTransformParentChanged()
    {
        if (Owned && !DynamicChildren &&
            transform.parent?.GetComponentInParent<RemoteVisualOpacity>(true) is { Owned: true, DynamicChildren: true } parent)
        {
            Release();
            parent.MarkDirty();
        }
    }

    private void OnEnable()
    {
        dirty = true;
        RefreshEnabled();
    }

    private void LateUpdate()
    {
        float opacity = TeammateOpacityManager.CurrentOpacity;
        if (opacity >= 0.999f)
        {
            RefreshEnabled();
            return;
        }

        if (dirty || (DynamicChildren && Time.unscaledTime >= nextChildCheck))
        {
            nextChildCheck = Time.unscaledTime + 1f;
            if (dirty || ComputeChildHash() != lastChildHash)
            {
                RefreshChildren();
                ApplyParticles(opacity);
            }
        }
        else if (Math.Abs(appliedParticleOpacity - opacity) > 0.001f)
        {
            ApplyParticles(opacity);
        }

        for (int i = 0; i < sprites.Length; i++)
        {
            var s = sprites[i];
            if (s == null) continue;
            spriteColors[i] = s.color;
            s.color = Fade(spriteColors[i], opacity);
        }

        for (int i = 0; i < images.Length; i++)
        {
            var img = images[i];
            if (img == null) continue;
            imageColors[i] = img.color;
            img.color = Fade(imageColors[i], opacity);
        }

        tinted = true;
        LateUpdateTicks++;
        LastRenderedAlpha = sprites.Length > 0 && sprites[0] != null
            ? sprites[0].color.a
            : (images.Length > 0 && images[0] != null ? images[0].color.a : opacity);
    }

    internal void RestoreSprites()
    {
        if (!tinted) return;
        for (int i = 0; i < sprites.Length; i++)
        {
            if (sprites[i] != null) sprites[i].color = spriteColors[i];
        }
        for (int i = 0; i < images.Length; i++)
        {
            if (images[i] != null) images[i].color = imageColors[i];
        }
        tinted = false;
    }

    private void RestoreParticles()
    {
        if (!particlesFaded) return;
        for (int i = 0; i < particles.Length; i++)
        {
            if (particles[i] == null) continue;
            var main = particles[i].main;
            main.startColor = particleColors[i];
        }
        particlesFaded = false;
        appliedParticleOpacity = 1f;
    }

    private void RestoreAll()
    {
        RestoreSprites();
        RestoreParticles();
        LastRenderedAlpha = sprites.Length > 0 && sprites[0] != null
            ? sprites[0].color.a
            : (images.Length > 0 && images[0] != null ? images[0].color.a : 1f);
    }

    private void RefreshChildren()
    {
        RestoreAll();

        var foundSprites = new List<tk2dBaseSprite>();
        foreach (var s in GetComponentsInChildren<tk2dBaseSprite>(true))
        {
            if (s != null && !IsUsernameDescendant(s.transform)) foundSprites.Add(s);
        }

        var foundImages = new List<SpriteRenderer>();
        foreach (var img in GetComponentsInChildren<SpriteRenderer>(true))
        {
            if (img != null && !IsUsernameDescendant(img.transform)) foundImages.Add(img);
        }

        var foundParticles = new List<ParticleSystem>();
        foreach (var ps in GetComponentsInChildren<ParticleSystem>(true))
        {
            if (ps != null && !IsUsernameDescendant(ps.transform)) foundParticles.Add(ps);
        }

        sprites = foundSprites.ToArray();
        images = foundImages.ToArray();
        particles = foundParticles.ToArray();
        spriteColors = new Color[sprites.Length];
        imageColors = new Color[images.Length];
        particleColors = new ParticleSystem.MinMaxGradient[particles.Length];
        for (int i = 0; i < particles.Length; i++)
        {
            particleColors[i] = particles[i].main.startColor;
        }

        lastChildHash = ComputeChildHash();
        dirty = false;
    }

    private void ApplyParticles(float opacity)
    {
        for (int i = 0; i < particles.Length; i++)
        {
            var ps = particles[i];
            if (ps == null) continue;
            var main = ps.main;
            main.startColor = Fade(particleColors[i], opacity);
        }
        particlesFaded = true;
        appliedParticleOpacity = opacity;
    }

    private int ComputeChildHash()
    {
        int hash = 17;
        int count = transform.childCount;
        hash = hash * 31 + count;
        for (int i = 0; i < count; i++)
        {
            var child = transform.GetChild(i);
            hash = (hash * 31 + child.GetInstanceID()) * 31 + child.childCount;
            if (child.gameObject.activeSelf) hash ^= (i + 1) * 7919;
        }
        return hash;
    }

    private bool IsUsernameDescendant(Transform target)
    {
        for (var cur = target; cur != null && cur != transform; cur = cur.parent)
        {
            if (string.Equals(cur.name, "Username", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private void OnDisable()
    {
        RestoreAll();
        if (!DynamicChildren && !gameObject.activeInHierarchy) Release();
    }

    private void OnDestroy()
    {
        RestoreAll();
        TeammateOpacityManager.Forget(this);
    }

    private static Color Fade(Color color, float opacity)
    {
        color.a *= opacity;
        return color;
    }

    private static Gradient Fade(Gradient source, float opacity)
    {
        var gradient = new Gradient { mode = source.mode };
        var alpha = source.alphaKeys;
        for (int i = 0; i < alpha.Length; i++) alpha[i].alpha *= opacity;
        gradient.SetKeys(source.colorKeys, alpha);
        return gradient;
    }

    private static ParticleSystem.MinMaxGradient Fade(ParticleSystem.MinMaxGradient value, float opacity)
    {
        switch (value.mode)
        {
            case ParticleSystemGradientMode.Color:
                value.color = Fade(value.color, opacity);
                break;
            case ParticleSystemGradientMode.TwoColors:
                value.colorMin = Fade(value.colorMin, opacity);
                value.colorMax = Fade(value.colorMax, opacity);
                break;
            case ParticleSystemGradientMode.TwoGradients:
                value.gradientMin = Fade(value.gradientMin, opacity);
                value.gradientMax = Fade(value.gradientMax, opacity);
                break;
            default:
                if (value.gradient != null) value.gradient = Fade(value.gradient, opacity);
                break;
        }
        return value;
    }
}

internal sealed class TeammateOpacityManager : IDisposable
{
    private static readonly HashSet<RemoteVisualOpacity> Tracked = new();
    private static float currentOpacity = 1.0f;
    private static int remoteEffectDepth;
    private static int trackedDetachedSpawns;

    internal static float CurrentOpacity => currentOpacity;
    internal static int TrackedCount => Tracked.Count;
    internal static int TrackedDetachedSpawns => trackedDetachedSpawns;
    internal static event Action<float>? OpacityChanged;

    private readonly Action<string> log;
    private readonly Harmony harmony = new("org.silkconnect.visuals.opacity");
    private IClientApi? api;
    private bool patched;
    private float nextPlayerScan;
    private readonly Dictionary<ushort, RemoteVisualOpacity> avatarBodies = new();

    internal TeammateOpacityManager(Action<string> log)
    {
        this.log = log;
    }

    internal static void SetOpacity(float value)
    {
        float clamped = ToolEffectRules.ClampOpacity(value);
        if (Math.Abs(clamped - currentOpacity) < 0.0005f) return;
        currentOpacity = clamped;
        RefreshAll();
        OpacityChanged?.Invoke(clamped);
    }

    internal static void Register(RemoteVisualOpacity visual) => Tracked.Add(visual);
    internal static void Forget(RemoteVisualOpacity visual) => Tracked.Remove(visual);

    internal static void RefreshAll()
    {
        foreach (var visual in Tracked.ToArray())
        {
            if (visual == null)
            {
                Tracked.Remove(visual!);
                continue;
            }
            visual.RefreshEnabled();
        }
    }

    internal static RemoteVisualOpacity? Track(GameObject? obj, bool dynamicChildren = false)
    {
        if (obj == null) return null;
        var visual = obj.GetComponent<RemoteVisualOpacity>() ?? obj.AddComponent<RemoteVisualOpacity>();
        visual.Checkout(dynamicChildren);
        return visual;
    }

    internal void BindApi(IClientApi clientApi)
    {
        api = clientApi;
        OpacityChanged += OnOpacityChanged;
        RemoteAvatarLifecycle.Ready += OnAvatarReady;
        RemoteAvatarLifecycle.Released += OnAvatarReleased;
        clientApi.ClientManager.DisconnectEvent += ClearAvatarBodies;
    }

    internal void Install(Assembly ssmpAssembly)
    {
        if (patched) return;
        patched = true;
        RemoteAvatarLifecycle.Install(log);
        int hooks = 0;

        try
        {
            var animMgrType = ssmpAssembly.GetType("SSMP.Animation.AnimationManager");
            var onUpdate = animMgrType != null ? AccessTools.Method(animMgrType, "OnPlayerAnimationUpdate") : null;
            if (onUpdate != null)
            {
                harmony.Patch(
                    onUpdate,
                    prefix: new HarmonyMethod(typeof(TeammateOpacityManager), nameof(BeforeRemoteAnimationUpdate)),
                    finalizer: new HarmonyMethod(typeof(TeammateOpacityManager), nameof(AfterRemoteAnimationUpdate)));
                hooks++;
            }

            var effectUtilsType = ssmpAssembly.GetType("SSMP.Animation.Effects.EffectUtils");
            if (effectUtilsType != null)
            {
                foreach (var method in effectUtilsType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                {
                    if (method.Name == "SpawnGlobalPoolObject" && method.ReturnType == typeof(GameObject))
                    {
                        harmony.Patch(method, postfix: new HarmonyMethod(typeof(TeammateOpacityManager), nameof(AfterRemoteEffectSpawn)));
                        hooks++;
                    }
                }
            }

            // Capture detached pooled SSMP tool/skill spawns (Straight Pin, Tacks, Longpin, Threefold Pin, etc.)
            // strictly while inside AnimationManager.OnPlayerAnimationUpdate.
            foreach (var method in typeof(ObjectPoolExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (method.Name == "Spawn" && !method.IsGenericMethod && method.ReturnType == typeof(GameObject))
                {
                    harmony.Patch(method, postfix: new HarmonyMethod(typeof(TeammateOpacityManager), nameof(AfterRemoteEffectSpawn)));
                    hooks++;
                }
            }
        }
        catch (Exception ex)
        {
            log($"[visuals] opacity.patchFailed error={ex.GetType().Name}:{ex.Message}");
        }

        log($"[visuals] opacity.hooksInstalled count={hooks}");
    }

    internal void Tick()
    {
        if (currentOpacity >= 0.999f || api?.NetClient.IsConnected != true || Time.unscaledTime < nextPlayerScan) return;
        nextPlayerScan = Time.unscaledTime + 2f;
        // Bounded repair for a body replaced without a fresh SSMP checkout.
        foreach (var player in api.ClientManager.Players)
        {
            if (player == null || !player.IsInLocalScene || player.PlayerContainer == null) continue;
            var body = player.PlayerContainer.transform.Find("Player Prefab")?.gameObject ?? player.PlayerContainer;
            TrackAvatarBody(player.Id, body);
        }
    }

    private void OnOpacityChanged(float opacity)
    {
        nextPlayerScan = 0f;
        Tick();
    }

    private void OnAvatarReady(IClientPlayer player)
    {
        if (currentOpacity >= 0.999f || player.PlayerContainer is not { } container || container == null) return;
        var body = container.transform.Find("Player Prefab")?.gameObject ?? container;
        TrackAvatarBody(player.Id, body);
    }

    private void TrackAvatarBody(ushort id, GameObject body)
    {
        if (avatarBodies.TryGetValue(id, out var old) && old != null)
        {
            if (old.gameObject == body) return;
            old.Release();
        }
        avatarBodies[id] = Track(body, dynamicChildren: true)!;
    }

    private void OnAvatarReleased(IClientPlayer player)
    {
        if (avatarBodies.Remove(player.Id, out var visual) && visual != null) visual.Release();
    }

    private void ClearAvatarBodies()
    {
        foreach (var visual in avatarBodies.Values)
            if (visual != null) visual.Release();
        avatarBodies.Clear();
    }

    internal bool TryReadFirstRemoteSpriteAlpha(out float spriteAlpha, out bool componentEnabled, out string playerName)
    {
        spriteAlpha = -1f;
        componentEnabled = false;
        playerName = "";
        if (api == null || !api.NetClient.IsConnected) return false;

        foreach (var player in api.ClientManager.Players)
        {
            if (player == null || !player.IsInLocalScene || player.PlayerContainer == null) continue;
            var body = player.PlayerContainer.transform.Find("Player Prefab")?.gameObject ?? player.PlayerContainer;
            var sprite = body.GetComponent<tk2dBaseSprite>();
            if (sprite == null) continue;
            var comp = body.GetComponent<RemoteVisualOpacity>();
            spriteAlpha = comp != null && comp.enabled && comp.LateUpdateTicks > 0 ? comp.LastRenderedAlpha : sprite.color.a;
            componentEnabled = comp != null && comp.enabled;
            playerName = player.Username ?? "";
            return true;
        }
        return false;
    }

    private static void BeforeRemoteAnimationUpdate()
    {
        remoteEffectDepth++;
    }

    private static Exception? AfterRemoteAnimationUpdate(Exception? __exception)
    {
        if (remoteEffectDepth > 0) remoteEffectDepth--;
        return __exception;
    }

    private static void AfterRemoteEffectSpawn(GameObject? __result)
    {
        if (remoteEffectDepth <= 0 || __result == null) return;
        var parentOpacity = __result.transform.parent?.GetComponentInParent<RemoteVisualOpacity>(true);
        if (parentOpacity is { Owned: true, DynamicChildren: true })
        {
            if (__result.GetComponent<RemoteVisualOpacity>() is { Owned: true, DynamicChildren: false } old)
                old.Release();
            parentOpacity.MarkDirty();
        }
        else
        {
            trackedDetachedSpawns++;
            Track(__result, dynamicChildren: false);
        }
    }

    public void Dispose()
    {
        OpacityChanged -= OnOpacityChanged;
        RemoteAvatarLifecycle.Ready -= OnAvatarReady;
        RemoteAvatarLifecycle.Released -= OnAvatarReleased;
        if (api != null) api.ClientManager.DisconnectEvent -= ClearAvatarBodies;
        ClearAvatarBodies();
        foreach (var visual in Tracked)
            if (visual != null) visual.Release();
        try
        {
            harmony.UnpatchSelf();
        }
        catch
        {
            // Ignore shutdown unpatch issues.
        }
        remoteEffectDepth = 0;
        SetOpacity(1.0f);
    }
}
#endif
