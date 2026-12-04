#if WITH_SSMP
// Ultra-lightweight pooled visual renderer for teammate tools omitted by SSMP 0.3.1.
// Strictly non-damaging & anti-lag:
// - 0 Collider2D, 0 Rigidbody2D, 0 PlayMakerFSM, 0 DamageEnemies/DamageHero, 0 ParticleSystem storms
// - Never calls ObjectPool.Spawn (zero interference with WorldCombat)
// - Tagged RemoteCombatObject so LocalAttackOwnership.IsRemote is always true
// - Reuses pooled GameObjects with strict per-player (10) & global (28) active caps
// - Alpha strictly tracks TeammateOpacityManager.CurrentOpacity every frame (0% skips spawn)

using System;
using System.Collections.Generic;
using GlobalEnums;
using GlobalSettings;
using SilkConnect.Combat;
using UnityEngine;

namespace SilkConnect.Visuals;

internal sealed class CachedToolAsset
{
    internal tk2dSpriteCollectionData? Tk2dCollection;
    internal int Tk2dSpriteId = -1;
    internal Sprite? UnitySprite;
    internal Color BaseColor = Color.white;
    internal Vector3 BaseScale = Vector3.one;
    internal bool UsesProcedural;
}

internal sealed class LiteToolVisual : MonoBehaviour
{
    internal ushort OwnerId;
    internal string ToolName = "";
    internal float SpawnOrder;
    internal float LastEffectiveAlpha;

    private LiteToolEffectPool? pool;
    private SpriteRenderer? primarySprite;
    private GameObject? tk2dHolder;
    private tk2dSprite? tk2dVisual;
    private SpriteRenderer? burstSprite;

    private ToolVisualSpec spec;
    private Transform? followTarget;
    private Vector3 origin;
    private float dirX = 1f;
    private float vx;
    private float vy;
    private float wallDistance;
    private float elapsed;
    private float duration = 0.6f;
    private Vector3 baseScale = Vector3.one;
    private Color tintColor = Color.white;
    private Color burstColor = Color.white;
    private bool usingTk2d;
    private bool showBurst;
    private bool isAura;

    internal void Initialize(LiteToolEffectPool ownerPool, SpriteRenderer primary, SpriteRenderer burst)
    {
        pool = ownerPool;
        primarySprite = primary;
        burstSprite = burst;
    }

    internal void Activate(
        ushort ownerId,
        string toolName,
        ToolVisualSpec visualSpec,
        CachedToolAsset asset,
        Transform? attachFollow,
        Vector3 startPos,
        float facingX,
        float velocityX,
        float velocityY,
        float precomputedWallDist,
        Color effectiveTint,
        Color effectiveBurstColor,
        Sprite burstTexture,
        float order)
    {
        OwnerId = ownerId;
        ToolName = toolName;
        SpawnOrder = order;
        spec = visualSpec;
        followTarget = visualSpec.Archetype == ToolVisualArchetype.SelfBuffAura ? attachFollow : null;
        origin = startPos;
        dirX = facingX >= 0f ? 1f : -1f;
        vx = velocityX;
        vy = velocityY;
        wallDistance = precomputedWallDist;
        elapsed = 0f;
        duration = Mathf.Clamp(visualSpec.LifetimeSec, 0.12f, ToolEffectRules.MaxLifetimeSec);
        tintColor = effectiveTint;
        burstColor = effectiveBurstColor;
        showBurst = visualSpec.ShowEndBurst;
        isAura = visualSpec.Archetype == ToolVisualArchetype.SelfBuffAura;

        float scaleMag = Mathf.Clamp(visualSpec.VisualScale, 0.35f, 1.5f);
        baseScale = new Vector3(
            Mathf.Clamp(Mathf.Abs(asset.BaseScale.x), 0.3f, 2.2f) * scaleMag,
            Mathf.Clamp(Mathf.Abs(asset.BaseScale.y), 0.3f, 2.2f) * scaleMag,
            1f);

        transform.position = startPos;
        transform.localRotation = Quaternion.identity;
        transform.localScale = Vector3.one;

        usingTk2d = false;
        if (!asset.UsesProcedural && asset.Tk2dCollection != null && asset.Tk2dSpriteId >= 0)
        {
            if (EnsureTk2d(asset.Tk2dCollection, asset.Tk2dSpriteId))
            {
                usingTk2d = true;
                if (primarySprite != null) primarySprite.enabled = false;
                if (tk2dHolder != null)
                {
                    tk2dHolder.SetActive(true);
                    tk2dHolder.transform.localScale = new Vector3(baseScale.x * dirX, baseScale.y, 1f);
                    tk2dHolder.transform.localRotation = Quaternion.identity;
                }
            }
        }

        if (!usingTk2d)
        {
            if (tk2dHolder != null) tk2dHolder.SetActive(false);
            if (primarySprite != null)
            {
                primarySprite.enabled = true;
                primarySprite.sprite = asset.UnitySprite;
                primarySprite.transform.localScale = new Vector3(baseScale.x * dirX, baseScale.y, 1f);
                primarySprite.transform.localRotation = Quaternion.identity;
            }
        }

        if (burstSprite != null)
        {
            burstSprite.sprite = burstTexture;
            burstSprite.enabled = showBurst || isAura;
            burstSprite.transform.localScale = Vector3.one * (isAura ? 1.15f : 0.25f);
        }

        gameObject.SetActive(true);
        ApplySample(0f);
    }

    private bool EnsureTk2d(tk2dSpriteCollectionData collection, int spriteId)
    {
        try
        {
            if (tk2dHolder == null)
            {
                tk2dHolder = new GameObject("Tk2d");
                tk2dHolder.transform.SetParent(transform, false);
                tk2dVisual = tk2dSprite.AddComponent(tk2dHolder, collection, spriteId);
                if (tk2dVisual != null)
                {
                    var mr = tk2dHolder.GetComponent<MeshRenderer>();
                    if (mr != null)
                    {
                        mr.sortingLayerName = "Default";
                        mr.sortingOrder = 18;
                    }
                }
            }
            else if (tk2dVisual != null)
            {
                tk2dVisual.SetSprite(collection, spriteId);
            }
            return tk2dVisual != null;
        }
        catch
        {
            return false;
        }
    }

    private void Update()
    {
        elapsed += Time.deltaTime;
        if (elapsed >= duration)
        {
            Finish();
            return;
        }
        ApplySample(elapsed);
    }

    private void ApplySample(float timeSec)
    {
        float opacity = TeammateOpacityManager.CurrentOpacity;
        if (opacity <= ToolEffectRules.MinOpacityThreshold)
        {
            LastEffectiveAlpha = 0f;
            Finish();
            return;
        }

        if (followTarget != null)
        {
            origin = followTarget.position;
        }

        var sample = ToolEffectRules.EvaluateKinematics(
            spec,
            origin.x,
            origin.y,
            dirX,
            vx,
            vy,
            timeSec,
            wallDistance);

        transform.position = new Vector3(sample.X, sample.Y, origin.z - 0.05f);

        float alpha = ToolEffectRules.ComputeEffectiveAlpha(tintColor.a, sample.FadeAlpha, opacity);
        LastEffectiveAlpha = alpha;

        var c = new Color(tintColor.r, tintColor.g, tintColor.b, alpha);
        if (usingTk2d && tk2dVisual != null && tk2dHolder != null)
        {
            tk2dVisual.color = c;
            tk2dHolder.transform.localEulerAngles = new Vector3(0f, 0f, sample.AngleDeg);
        }
        else if (primarySprite != null)
        {
            primarySprite.color = c;
            primarySprite.transform.localEulerAngles = new Vector3(0f, 0f, sample.AngleDeg);
        }

        if (burstSprite != null && (showBurst || isAura))
        {
            if (isAura)
            {
                float pulse = 0.9f + 0.35f * Mathf.Sin(sample.BurstProgress * Mathf.PI);
                burstSprite.enabled = true;
                burstSprite.transform.localScale = Vector3.one * (spec.ReachOrDrift * pulse);
                burstSprite.transform.localEulerAngles = new Vector3(0f, 0f, sample.AngleDeg * 0.5f);
                float ringAlpha = ToolEffectRules.ComputeEffectiveAlpha(0.65f, sample.FadeAlpha, opacity);
                burstSprite.color = new Color(burstColor.r, burstColor.g, burstColor.b, ringAlpha);
            }
            else if (sample.BurstProgress > 0.001f)
            {
                burstSprite.enabled = true;
                float radius = Mathf.Lerp(0.4f, 2.3f, sample.BurstProgress);
                burstSprite.transform.localScale = Vector3.one * radius;
                float burstAlpha = ToolEffectRules.ComputeEffectiveAlpha(0.85f, 1f - sample.BurstProgress, opacity);
                burstSprite.color = new Color(burstColor.r, burstColor.g, burstColor.b, burstAlpha);
            }
            else
            {
                burstSprite.enabled = false;
            }
        }
    }

    internal void Finish()
    {
        followTarget = null;
        if (gameObject.activeSelf) gameObject.SetActive(false);
        pool?.NotifyDeactivated(this);
    }
}

internal sealed class LiteToolEffectPool : IDisposable
{
    private readonly Action<string> log;
    private readonly List<LiteToolVisual> allSlots = new();
    private readonly List<LiteToolVisual> activeSlots = new();
    private readonly Dictionary<string, CachedToolAsset> assetCache = new(StringComparer.OrdinalIgnoreCase);

    private GameObject? poolRoot;
    private Sprite? dartSprite;
    private Sprite? discSprite;
    private Sprite? ringSprite;
    private Sprite? glowSprite;
    private Texture2D? dartTex;
    private Texture2D? discTex;
    private Texture2D? ringTex;
    private Texture2D? glowTex;

    private float spawnCounter;
    private int totalSpawned;
    private int totalCulled;
    private string lastToolName = "";
    private float lastSpawnedAlpha;

    internal int ActiveCount => activeSlots.Count;
    internal int PoolSize => allSlots.Count;
    internal int TotalSpawned => totalSpawned;
    internal int TotalCulled => totalCulled;
    internal string LastToolName => lastToolName;
    internal float LastSpawnedAlpha => lastSpawnedAlpha;

    internal LiteToolEffectPool(Action<string> log)
    {
        this.log = log;
    }

    internal bool TrySpawn(
        ushort ownerId,
        string toolName,
        Vector3 worldOrigin,
        float facingX,
        float velocityX,
        float velocityY,
        ToolEffectFlags flags,
        Transform? followTarget,
        bool featureEnabled)
    {
        float opacity = TeammateOpacityManager.CurrentOpacity;
        var hero = HeroController.instance;
        float dx = hero != null ? worldOrigin.x - hero.transform.position.x : 0f;
        float dy = hero != null ? worldOrigin.y - hero.transform.position.y : 0f;

        if (!ToolEffectRules.ShouldSpawnRemoteVisual(featureEnabled, opacity, dx, dy))
        {
            totalCulled++;
            return false;
        }

        EnsureInitialized();
        var spec = ToolEffectRules.ResolveSpec(toolName, velocityY);
        var asset = ResolveAsset(toolName, spec);
        var slot = AcquireSlot(ownerId);
        if (slot == null)
        {
            totalCulled++;
            return false;
        }

        float dir = facingX >= 0f ? 1f : -1f;
        float wallDist = ComputeWallDistance(spec, worldOrigin, dir, velocityX, velocityY);

        Color baseTint = ResolveTint(spec, asset, flags);
        Color burstTint = ResolveBurstColor(spec, flags);
        Sprite burstTex = spec.Archetype == ToolVisualArchetype.SelfBuffAura || toolName.IndexOf("Snare", StringComparison.OrdinalIgnoreCase) >= 0
            ? ringSprite!
            : glowSprite!;

        spawnCounter += 1f;
        slot.Activate(
            ownerId,
            toolName,
            spec,
            asset,
            followTarget,
            worldOrigin,
            dir,
            velocityX,
            velocityY,
            wallDist,
            baseTint,
            burstTint,
            burstTex,
            spawnCounter);

        if (!activeSlots.Contains(slot)) activeSlots.Add(slot);
        totalSpawned++;
        lastToolName = toolName;
        lastSpawnedAlpha = slot.LastEffectiveAlpha;
        return true;
    }

    internal void ClearActive()
    {
        for (int i = activeSlots.Count - 1; i >= 0; i--)
        {
            var slot = activeSlots[i];
            if (slot != null) slot.Finish();
        }
        activeSlots.Clear();
    }

    internal void NotifyDeactivated(LiteToolVisual visual)
    {
        activeSlots.Remove(visual);
    }

    internal bool VerifyAllSlotsNonDamaging(out int colliderCount, out int bodyCount, out int fsmCount, out int damageCount)
    {
        colliderCount = 0;
        bodyCount = 0;
        fsmCount = 0;
        damageCount = 0;
        foreach (var slot in allSlots)
        {
            if (slot == null) continue;
            colliderCount += slot.GetComponentsInChildren<Collider2D>(true).Length;
            bodyCount += slot.GetComponentsInChildren<Rigidbody2D>(true).Length;
            fsmCount += slot.GetComponentsInChildren<PlayMakerFSM>(true).Length;
            damageCount += slot.GetComponentsInChildren<DamageEnemies>(true).Length;
            damageCount += slot.GetComponentsInChildren<DamageHero>(true).Length;
        }
        return colliderCount == 0 && bodyCount == 0 && fsmCount == 0 && damageCount == 0;
    }

    private LiteToolVisual? AcquireSlot(ushort ownerId)
    {
        // Enforce strict per-player cap by recycling oldest visual owned by this teammate.
        int ownerActive = 0;
        LiteToolVisual? oldestOwner = null;
        for (int i = 0; i < activeSlots.Count; i++)
        {
            var item = activeSlots[i];
            if (item == null || !item.gameObject.activeSelf) continue;
            if (item.OwnerId == ownerId)
            {
                ownerActive++;
                if (oldestOwner == null || item.SpawnOrder < oldestOwner.SpawnOrder) oldestOwner = item;
            }
        }
        if (ownerActive >= ToolEffectRules.MaxActivePerPlayer && oldestOwner != null)
        {
            oldestOwner.Finish();
            return oldestOwner;
        }

        // Reuse an inactive pooled slot if available.
        for (int i = 0; i < allSlots.Count; i++)
        {
            var candidate = allSlots[i];
            if (candidate != null && !candidate.gameObject.activeSelf) return candidate;
        }

        // Grow pool up to hard global ceiling.
        if (allSlots.Count < ToolEffectRules.MaxActiveGlobal)
        {
            return CreateSlot();
        }

        // Recycle globally oldest active visual.
        LiteToolVisual? oldestGlobal = null;
        for (int i = 0; i < activeSlots.Count; i++)
        {
            var item = activeSlots[i];
            if (item != null && (oldestGlobal == null || item.SpawnOrder < oldestGlobal.SpawnOrder))
                oldestGlobal = item;
        }
        if (oldestGlobal != null)
        {
            oldestGlobal.Finish();
            return oldestGlobal;
        }
        return null;
    }

    private LiteToolVisual CreateSlot()
    {
        var go = new GameObject($"LiteToolVisual_{allSlots.Count}");
        go.transform.SetParent(poolRoot!.transform, false);
        go.AddComponent<RemoteCombatObject>();
        var visual = go.AddComponent<LiteToolVisual>();

        var spriteObj = new GameObject("Sprite");
        spriteObj.transform.SetParent(go.transform, false);
        var sr = spriteObj.AddComponent<SpriteRenderer>();
        sr.sortingLayerName = "Default";
        sr.sortingOrder = 18;

        var burstObj = new GameObject("Burst");
        burstObj.transform.SetParent(go.transform, false);
        var burstSr = burstObj.AddComponent<SpriteRenderer>();
        burstSr.sortingLayerName = "Default";
        burstSr.sortingOrder = 17;
        burstSr.enabled = false;

        visual.Initialize(this, sr, burstSr);
        go.SetActive(false);
        allSlots.Add(visual);
        return visual;
    }

    private CachedToolAsset ResolveAsset(string toolName, ToolVisualSpec spec)
    {
        if (assetCache.TryGetValue(toolName, out var cached)) return cached;

        var asset = new CachedToolAsset();
        bool preferProcedural = spec.Archetype == ToolVisualArchetype.SelfBuffAura ||
                                toolName.StartsWith("WebShot", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(toolName, "Silk Snare", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(toolName, "Lightning Rod", StringComparison.OrdinalIgnoreCase);

        if (!preferProcedural)
        {
            try
            {
                var tool = ToolItemManager.GetToolByName(toolName);
                var prefab = tool?.Usage.ThrowPrefab;
                if (prefab != null)
                {
                    var tk = prefab.GetComponentInChildren<tk2dBaseSprite>(true);
                    if (tk != null && tk.Collection != null && tk.spriteId >= 0)
                    {
                        asset.Tk2dCollection = tk.Collection;
                        asset.Tk2dSpriteId = tk.spriteId;
                        asset.BaseColor = tk.color;
                        asset.BaseScale = tk.transform.localScale;
                        asset.UsesProcedural = false;
                        assetCache[toolName] = asset;
                        return asset;
                    }

                    var sr = prefab.GetComponentInChildren<SpriteRenderer>(true);
                    if (sr != null && sr.sprite != null)
                    {
                        asset.UnitySprite = sr.sprite;
                        asset.BaseColor = sr.color;
                        asset.BaseScale = sr.transform.localScale;
                        asset.UsesProcedural = false;
                        assetCache[toolName] = asset;
                        return asset;
                    }
                }
            }
            catch (Exception ex)
            {
                log($"[visuals] tool.assetFallback tool={toolName} error={ex.GetType().Name}");
            }
        }

        asset.UsesProcedural = true;
        asset.UnitySprite = spec.Archetype switch
        {
            ToolVisualArchetype.LinearDart => dartSprite,
            ToolVisualArchetype.RollingDisc or ToolVisualArchetype.BoomerangArc => discSprite,
            ToolVisualArchetype.HoverDeployable => ringSprite,
            ToolVisualArchetype.SelfBuffAura => glowSprite,
            _ => discSprite
        };
        asset.BaseColor = ColorFromRgb(spec.AccentRgb);
        asset.BaseScale = spec.Archetype switch
        {
            ToolVisualArchetype.LinearDart => new Vector3(1.45f, 0.55f, 1f),
            ToolVisualArchetype.SelfBuffAura => new Vector3(0.95f, 0.95f, 1f),
            _ => new Vector3(0.9f, 0.9f, 1f)
        };
        assetCache[toolName] = asset;
        return asset;
    }

    private static float ComputeWallDistance(ToolVisualSpec spec, Vector3 origin, float dirX, float vx, float vy)
    {
        if (spec.Archetype == ToolVisualArchetype.SelfBuffAura) return 0f;
        float range = Mathf.Clamp(spec.ReachOrDrift, 1f, 24f);
        var direction = Math.Abs(vx) > 0.5f || Math.Abs(vy) > 0.5f
            ? new Vector2(vx, vy).normalized
            : new Vector2(dirX, 0f);
        if (direction.sqrMagnitude < 0.001f) direction = new Vector2(dirX, 0f);

        int terrainMask = 1 << (int)PhysLayers.TERRAIN;
        var hit = Physics2D.Raycast(new Vector2(origin.x, origin.y), direction, range, terrainMask);
        return hit.collider != null ? Mathf.Max(0.4f, hit.distance) : 0f;
    }

    private static Color ResolveTint(ToolVisualSpec spec, CachedToolAsset asset, ToolEffectFlags flags)
    {
        if ((flags & ToolEffectFlags.Poisoned) != 0)
        {
            var poison = Gameplay.PoisonPouchTintColour;
            return poison.a > 0.01f ? new Color(poison.r, poison.g, poison.b, 0.95f) : new Color(0.68f, 0.36f, 0.92f, 0.95f);
        }
        if ((flags & ToolEffectFlags.ZapImbued) != 0)
        {
            var zap = Gameplay.ZapDamageTintColour;
            return zap.a > 0.01f ? new Color(zap.r, zap.g, zap.b, 0.95f) : new Color(0.45f, 0.88f, 1f, 0.95f);
        }
        return asset.UsesProcedural ? ColorFromRgb(spec.AccentRgb) : asset.BaseColor;
    }

    private static Color ResolveBurstColor(ToolVisualSpec spec, ToolEffectFlags flags)
    {
        if ((flags & ToolEffectFlags.Poisoned) != 0)
        {
            var poison = Gameplay.PoisonPouchTintColour;
            return poison.a > 0.01f ? poison : new Color(0.68f, 0.36f, 0.92f, 1f);
        }
        if ((flags & ToolEffectFlags.ZapImbued) != 0)
        {
            var zap = Gameplay.ZapDamageTintColour;
            return zap.a > 0.01f ? zap : new Color(0.45f, 0.88f, 1f, 1f);
        }
        return ColorFromRgb(spec.AccentRgb);
    }

    private static Color ColorFromRgb(uint rgb) => new(
        ((rgb >> 16) & 0xFF) / 255f,
        ((rgb >> 8) & 0xFF) / 255f,
        (rgb & 0xFF) / 255f,
        0.95f);

    private void EnsureInitialized()
    {
        if (poolRoot == null)
        {
            poolRoot = new GameObject("SilkConnect Lite Tool Pool");
            UnityEngine.Object.DontDestroyOnLoad(poolRoot);
        }
        if (dartSprite == null)
        {
            dartTex = BuildDartTexture();
            dartSprite = Sprite.Create(dartTex, new Rect(0, 0, dartTex.width, dartTex.height), new Vector2(0.5f, 0.5f), 32f);
        }
        if (discSprite == null)
        {
            discTex = BuildDiscTexture();
            discSprite = Sprite.Create(discTex, new Rect(0, 0, discTex.width, discTex.height), new Vector2(0.5f, 0.5f), 32f);
        }
        if (ringSprite == null)
        {
            ringTex = BuildRingTexture();
            ringSprite = Sprite.Create(ringTex, new Rect(0, 0, ringTex.width, ringTex.height), new Vector2(0.5f, 0.5f), 32f);
        }
        if (glowSprite == null)
        {
            glowTex = BuildGlowTexture();
            glowSprite = Sprite.Create(glowTex, new Rect(0, 0, glowTex.width, glowTex.height), new Vector2(0.5f, 0.5f), 32f);
        }
    }

    private static Texture2D BuildDartTexture()
    {
        const int w = 32;
        const int h = 16;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
        var pixels = new Color[w * h];
        for (int y = 0; y < h; y++)
        {
            float ny = (y + 0.5f) / h * 2f - 1f;
            for (int x = 0; x < w; x++)
            {
                float nx = (x + 0.5f) / w;
                float halfWidth = nx < 0.7f ? Mathf.Lerp(0.18f, 0.85f, nx / 0.7f) : Mathf.Lerp(0.85f, 0.05f, (nx - 0.7f) / 0.3f);
                float d = Mathf.Abs(ny) / Mathf.Max(0.05f, halfWidth);
                float alpha = Mathf.Clamp01((1f - d) * 2.2f) * Mathf.Clamp01(nx * 2.5f);
                pixels[y * w + x] = new Color(1f, 1f, 1f, alpha);
            }
        }
        tex.SetPixels(pixels);
        tex.Apply(false, true);
        return tex;
    }

    private static Texture2D BuildDiscTexture()
    {
        const int s = 32;
        var tex = new Texture2D(s, s, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
        var pixels = new Color[s * s];
        for (int y = 0; y < s; y++)
        {
            float ny = (y + 0.5f) / s * 2f - 1f;
            for (int x = 0; x < s; x++)
            {
                float nx = (x + 0.5f) / s * 2f - 1f;
                float r = Mathf.Sqrt(nx * nx + ny * ny);
                float angle = Mathf.Atan2(ny, nx);
                float notch = 0.72f + 0.18f * Mathf.Sin(angle * 4f);
                float body = Mathf.Clamp01((notch - r) * 5f);
                float core = Mathf.Clamp01((0.30f - r) * 5f);
                pixels[y * s + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(body - core * 0.45f));
            }
        }
        tex.SetPixels(pixels);
        tex.Apply(false, true);
        return tex;
    }

    private static Texture2D BuildRingTexture()
    {
        const int s = 32;
        var tex = new Texture2D(s, s, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
        var pixels = new Color[s * s];
        for (int y = 0; y < s; y++)
        {
            float ny = (y + 0.5f) / s * 2f - 1f;
            for (int x = 0; x < s; x++)
            {
                float nx = (x + 0.5f) / s * 2f - 1f;
                float r = Mathf.Sqrt(nx * nx + ny * ny);
                float ring = Mathf.Clamp01(1f - Mathf.Abs(r - 0.72f) * 6.5f);
                float inner = Mathf.Clamp01((0.28f - r) * 3.5f) * 0.45f;
                pixels[y * s + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(ring + inner));
            }
        }
        tex.SetPixels(pixels);
        tex.Apply(false, true);
        return tex;
    }

    private static Texture2D BuildGlowTexture()
    {
        const int s = 32;
        var tex = new Texture2D(s, s, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
        var pixels = new Color[s * s];
        for (int y = 0; y < s; y++)
        {
            float ny = (y + 0.5f) / s * 2f - 1f;
            for (int x = 0; x < s; x++)
            {
                float nx = (x + 0.5f) / s * 2f - 1f;
                float r = Mathf.Sqrt(nx * nx + ny * ny);
                float alpha = Mathf.Clamp01(1f - r);
                alpha *= alpha;
                pixels[y * s + x] = new Color(1f, 1f, 1f, alpha);
            }
        }
        tex.SetPixels(pixels);
        tex.Apply(false, true);
        return tex;
    }

    public void Dispose()
    {
        ClearActive();
        if (poolRoot != null) UnityEngine.Object.Destroy(poolRoot);
        poolRoot = null;
        allSlots.Clear();
        assetCache.Clear();
        if (dartSprite != null) UnityEngine.Object.Destroy(dartSprite);
        if (discSprite != null) UnityEngine.Object.Destroy(discSprite);
        if (ringSprite != null) UnityEngine.Object.Destroy(ringSprite);
        if (glowSprite != null) UnityEngine.Object.Destroy(glowSprite);
        if (dartTex != null) UnityEngine.Object.Destroy(dartTex);
        if (discTex != null) UnityEngine.Object.Destroy(discTex);
        if (ringTex != null) UnityEngine.Object.Destroy(ringTex);
        if (glowTex != null) UnityEngine.Object.Destroy(glowTex);
    }
}
#endif
