#if WITH_SSMP
// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// HollowConnect/ShadeService.cs & RescueFeedback.cs.
// Adapted for Hollow Knight: Silksong (1.0.30000, Steam build 22479045):
// Copies the visible silk and thread sprites from CustomSceneManager.heroCorpsePrefab.
// The rescue object owns its collider and never runs the native corpse FSM.

using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using HutongGames.PlayMaker.Actions;
using SilkConnect.Combat;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilkConnect.Rescue;

internal sealed class RescueCocoonService
{
    internal const int SilkReward = 3;

    private readonly RescueClient client;
    private readonly Dictionary<ushort, RescueCocoonView> views = new();
    private Sprite? fallbackSprite;
    private readonly List<ushort> obsolete = new();

    internal RescueCocoonService(RescueClient client) => this.client = client;

    internal RescueCocoonView? Get(ushort id) => views.TryGetValue(id, out var view) ? view : null;

    internal int ActiveCount => views.Count;

    internal void Synchronize()
    {
        if (!client.RescueEnabled || client.Resetting || !client.Playable)
        {
            Clear();
            return;
        }

        var hero = HeroController.UnsafeInstance;
        bool localCocoon = client.Down && !client.Spectating && client.RescueAvailable && hero != null;
        if (localCocoon && hero != null)
            Ensure(client.LocalId, client.DeathSerial, client.DeathPosition, hero.gameObject);

        string localScene = client.LocalScene;
        foreach (var pair in client.Peers)
        {
            var peer = pair.Value;
            if (!IsVisible(peer, localScene)) continue;
            Ensure(pair.Key, peer.DownSerial, new Vector3(peer.X, peer.Y, 0f), client.PlayerContainer(pair.Key));
        }

        foreach (var id in views.Keys)
            if (id == client.LocalId ? !localCocoon :
                !client.Peers.TryGetValue(id, out var peer) || !IsVisible(peer, localScene))
                obsolete.Add(id);
        foreach (var id in obsolete) Remove(id);
        obsolete.Clear();
    }

    private static bool IsVisible(RescuePeer peer, string scene) =>
        peer.Life == RescueLife.Down && peer.Scene == scene &&
        RescueClient.Now - peer.Seen < RescueParty.FreshnessSeconds;

    private void Ensure(ushort id, uint serial, Vector3 anchor, GameObject? avatar)
    {
        if (views.TryGetValue(id, out var existing) && (existing == null || existing.Serial != serial))
            Remove(id);

        if (!views.TryGetValue(id, out var view))
        {
            var go = new GameObject($"SilkConnectRescueCocoon_{id}");
            go.transform.position = new Vector3(anchor.x, anchor.y, 0f);
            // ENEMIES (11): Silksong's native NailSlash / DamageEnemies collider layer.
            go.layer = (int)PhysLayers.ENEMIES;
            view = go.AddComponent<RescueCocoonView>();
            view.Initialize(client, id, serial, ResolveVisualTemplate(), EnsureFallbackSprite);
            views[id] = view;
        }

        var position = new Vector3(anchor.x, anchor.y, 0f);
        if (view.transform.position != position) view.transform.position = position;
        view.HideAvatar(avatar);
    }

    internal void Remove(ushort id)
    {
        if (!views.TryGetValue(id, out var view)) return;
        views.Remove(id);
        if (view != null)
        {
            view.Retire();
            Object.Destroy(view.gameObject);
        }
    }

    internal void Clear()
    {
        if (views.Count == 0) return;
        foreach (var id in views.Keys.ToArray())
            Remove(id);
    }

    internal void PlayNeedleBreak(uint serial, Vector3 position)
    {
        var template = ResolveVisualTemplate();
        if (template == null) return;
        var (_, audio, audioPlayed) = PlayNativeCocoonState(template, "Break", position);
        // The authored Break state detaches and activates this particle-only child.
        var particles = VisualRoot(template.transform).Find("Particles");
        if (particles != null)
        {
            var effect = Object.Instantiate(particles.gameObject, position, particles.localRotation);
            effect.transform.localScale = particles.lossyScale;
            effect.SetActive(true);
            foreach (var system in effect.GetComponentsInChildren<ParticleSystem>()) system.Play(false);
            Object.Destroy(effect, 5f);
        }
        if (TestRuntime.IsRoomTest) client.Log($"[rescue] client.cocoonBreakFx serial={serial} particles={particles != null} audio={audio} audioPlayed={audioPlayed}");
    }

    internal static (string Effect, string Audio, bool AudioPlayed) PlayHitEffect(Vector3 position)
    {
        var template = ResolveVisualTemplate();
        return template != null ? PlayNativeCocoonState(template, "Hit", position) : ("", "", false);
    }

    private static (string Effect, string Audio, bool AudioPlayed) PlayNativeCocoonState(GameObject template, string stateName, Vector3 position)
    {
        // Read the original FX actions without running the corpse FSM, which also pays out the native death save.
        var fsm = template.GetComponent<PlayMakerFSM>()?.Fsm;
        var state = fsm?.GetState(stateName);
        if (state == null) return ("", "", false);
        // The source is an uninstantiated prefab. Bind the state to its variable table
        // before PlayMaker deserializes its actions; do not initialize or start the FSM.
        if (!state.ActionsLoaded) state.Fsm = fsm;
        string effect = "", audioClip = "";
        bool audioPlayed = false;
        foreach (var action in state.Actions)
        {
            // Break has a scene-dependent, unbound "Spawn On Break" slot. The native
            // particles are handled separately, and only the prefab-authored Hit FX is pooled.
            if (action is SpawnObjectFromGlobalPool spawn && spawn.gameObject is { UseVariable: false, Value: { } prefab } && prefab != null)
            {
                ObjectPool.Spawn(prefab, position, Quaternion.identity);
                effect = prefab.name;
            }
            else if (action is PlayAudioEvent audio && audio.audioClip?.Value is AudioClip clip && clip != null)
            {
                var sound = new AudioEvent { Clip = clip, PitchMin = audio.pitchMin?.Value ?? 1f,
                    PitchMax = audio.pitchMax?.Value ?? 1f, Volume = audio.volume?.Value ?? 1f };
                var source = audio.audioPlayerPrefab?.Value as AudioSource;
                var playing = source != null ? sound.SpawnAndPlayOneShot(source, position, null) : sound.SpawnAndPlayOneShot(position, null);
                if (TestRuntime.IsRoomTest) audioClip = clip.name;
                audioPlayed = playing != null;
            }
        }
        return (effect, audioClip, audioPlayed);
    }

    internal static void PlayRecoveryEffect(Vector3 position)
    {
        var go = new GameObject("SilkConnectRescueBreak");
        go.transform.position = position;
        go.AddComponent<RescueBreakEffect>();
    }

    private static GameObject? ResolveVisualTemplate()
    {
        var sceneManager = Object.FindFirstObjectByType<CustomSceneManager>();
        return sceneManager != null ? sceneManager.heroCorpsePrefab : null;
    }

    // The DLC moved the authored artwork and detached break particles below pivot.
    internal static Transform VisualRoot(Transform template) => template.Find("pivot") ?? template;

    private Sprite EnsureFallbackSprite()
    {
        if (fallbackSprite != null) return fallbackSprite;

        const int w = 48;
        const int h = 64;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color[w * h];
        float cx = (w - 1) * 0.5f;
        float cy = (h - 1) * 0.5f;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float nx = (x - cx) / (w * 0.36f);
                float ny = (y - cy) / (h * 0.42f);
                float d = Mathf.Sqrt(nx * nx + ny * ny);
                if (d <= 1.0f)
                {
                    float core = Mathf.Clamp01(1.0f - d * 0.65f);
                    float band = 0.85f + 0.15f * Mathf.Sin(y * 0.65f + nx * 2.5f);
                    float alpha = Mathf.Clamp01((1.0f - d) * 4.5f);
                    pixels[y * w + x] = new Color(0.95f * band, 0.97f * band, 1.0f, alpha * (0.75f + 0.25f * core));
                }
                else if (d <= 1.28f)
                {
                    float halo = Mathf.Clamp01(1.0f - (d - 1.0f) / 0.28f);
                    pixels[y * w + x] = new Color(0.82f, 0.92f, 1.0f, halo * halo * 0.45f);
                }
                else
                {
                    pixels[y * w + x] = Color.clear;
                }
            }
        }
        tex.SetPixels(pixels);
        tex.Apply();
        fallbackSprite = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 40f);
        return fallbackSprite;
    }
}

internal sealed class RescueCocoonView : MonoBehaviour, IHitResponder
{
    private RescueClient? client;
    private ushort playerId;
    internal uint Serial { get; private set; }
    private Transform? visual;
    private Collider2D? hitbox;
    private readonly RescueVisualHide hidden = new();
    private float nextHit;
    private bool broken, struck;

    public int HitPriority => 0;
    public bool HitRecurseUpwards => false;

    internal void Initialize(RescueClient owner, ushort id, uint serial, GameObject? corpseTemplate, Func<Sprite> fallback)
    {
        client = owner;
        playerId = id;
        Serial = serial;

        visual = BuildSafeVisual(corpseTemplate, fallback);
        var nativeBox = corpseTemplate != null ? corpseTemplate.GetComponent<BoxCollider2D>() : null;
        var box = gameObject.AddComponent<BoxCollider2D>();
        box.size = nativeBox != null ? nativeBox.size : new Vector2(1.2f, 1.8f);
        box.offset = nativeBox != null ? nativeBox.offset : Vector2.zero;
        box.isTrigger = true;
        hitbox = box;

        var body = gameObject.AddComponent<Rigidbody2D>();
        body.bodyType = RigidbodyType2D.Kinematic;
        body.gravityScale = 0f;
    }

    private Transform BuildSafeVisual(GameObject? corpseTemplate, Func<Sprite> fallback)
    {
        var art = new GameObject("RescueCocoonVisual").transform;
        art.SetParent(transform, false);
        if (corpseTemplate != null)
        {
            var templateRoot = corpseTemplate.transform;
            var nativeArt = RescueCocoonService.VisualRoot(templateRoot);
            if (nativeArt.Find("Appearances/Normal")?.GetComponent<SpriteRenderer>() is { sprite: not null } silk)
            {
                CopySprite(silk, templateRoot, art);
                if (nativeArt.Find("Back_Thread")?.GetComponent<SpriteRenderer>() is { sprite: not null } thread)
                    CopySprite(thread, templateRoot, art);
                return art;
            }
        }

        var renderer = art.gameObject.AddComponent<SpriteRenderer>();
        renderer.sprite = fallback();
        renderer.sortingOrder = 5;
        return art;
    }

    private static void CopySprite(SpriteRenderer source, Transform template, Transform parent)
    {
        var target = new GameObject(source.name).AddComponent<SpriteRenderer>();
        target.transform.SetParent(parent, false);
        var pose = Matrix4x4.identity;
        for (var node = source.transform; node != template; node = node.parent)
            pose = Matrix4x4.TRS(node.localPosition, node.localRotation, node.localScale) * pose;
        target.transform.SetLocalPositionAndRotation(pose.GetPosition(), pose.rotation);
        target.transform.localScale = pose.lossyScale;
        target.sprite = source.sprite;
        target.sharedMaterial = source.sharedMaterial;
        target.color = source.color;
        target.sortingLayerID = source.sortingLayerID;
        target.sortingOrder = source.sortingOrder;
        target.flipX = source.flipX;
        target.flipY = source.flipY;
    }

    private void Update()
    {
        if (!broken && visual != null)
            visual.localPosition = new Vector3(0f, 0.12f * Mathf.Sin(Time.time * 2.4f + playerId), 0f);
        hidden.Apply();
    }

    private void OnTriggerEnter2D(Collider2D other)
    {
        if (!TestRuntime.IsRoomTest || client == null || other == null) return;
        var dmg = other.GetComponent<DamageEnemies>();
        if (dmg != null || other.GetComponent<NailSlash>() != null)
        {
            client.Log($"[rescue] probe.cocoonTrigger other={other.name} layer={other.gameObject.layer} dmgOnlyEnemies={dmg?.OnlyDamageEnemies} attackType={dmg?.attackType} active={other.gameObject.activeInHierarchy}");
        }
    }

    public IHitResponder.HitResponse Hit(HitInstance damageInstance)
    {
        if (broken || client == null || Time.unscaledTime < nextHit)
            return IHitResponder.Response.None;

        bool isNail = damageInstance.AttackType == AttackTypes.Nail || damageInstance.IsNailDamage;
        if (!isNail || damageInstance.DamageDealt <= 0)
        {
            if (TestRuntime.IsRoomTest)
                client.Log($"[rescue] probe.cocoonHitReject reason=notNail attackType={damageInstance.AttackType} isNail={damageInstance.IsNailDamage} dmg={damageInstance.DamageDealt}");
            return IHitResponder.Response.None;
        }

        var source = damageInstance.Source;
        if (source == null || !LocalAttackOwnership.IsLocal(source))
        {
            if (TestRuntime.IsRoomTest)
                client.Log($"[rescue] probe.cocoonHitReject reason=sourceCheck source={source?.name ?? "null"}");
            return IHitResponder.Response.None;
        }

        if (client.RequestCocoonHit(playerId, Serial))
        {
            nextHit = Time.unscaledTime + 0.25f;
            return IHitResponder.Response.GenericHit;
        }
        if (TestRuntime.IsRoomTest)
            client.Log($"[rescue] probe.cocoonHitReject reason=requestRejected target={playerId} serial={Serial}");
        return IHitResponder.Response.None;
    }

    internal void PlayHit()
    {
        if (broken || struck) return;
        struck = true;
        var (effect, audio, audioPlayed) = RescueCocoonService.PlayHitEffect(transform.position);
        if (TestRuntime.IsRoomTest) client?.Log($"[rescue] client.cocoonHitFx serial={Serial} effect={effect} audio={audio} audioPlayed={audioPlayed}");
    }

    internal void HideAvatar(GameObject? avatar) => hidden.Hide(avatar);

    internal void RestoreAvatar() => hidden.Restore();

    internal void Retire()
    {
        broken = true;
        if (hitbox != null) hitbox.enabled = false;
        RestoreAvatar();
    }

    private void OnDestroy() => RestoreAvatar();
}

internal sealed class RescueBreakEffect : MonoBehaviour
{
    private float started;
    private SpriteRenderer? ring;

    private void Awake()
    {
        started = Time.realtimeSinceStartup;
        const int size = 32;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        float c = (size - 1) * 0.5f;
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c)) / (size * 0.48f);
                float a = d <= 1f ? Mathf.Clamp01(1f - Mathf.Abs(d - 0.72f) / 0.28f) : 0f;
                pixels[y * size + x] = new Color(0.92f, 0.98f, 1f, a * 0.85f);
            }
        }
        tex.SetPixels(pixels);
        tex.Apply();
        ring = gameObject.AddComponent<SpriteRenderer>();
        ring.sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 20f);
        ring.sortingOrder = 10;
    }

    private void Update()
    {
        float t = (Time.realtimeSinceStartup - started) / 0.45f;
        if (t >= 1f)
        {
            Object.Destroy(gameObject);
            return;
        }
        float scale = 0.6f + t * 2.2f;
        transform.localScale = new Vector3(scale, scale, 1f);
        if (ring != null) ring.color = new Color(0.92f, 0.98f, 1f, (1f - t) * 0.85f);
    }
}
#endif
