#if WITH_SSMP
// Adapted design: HC v0.3.3 PresentationComponent / CombatStateComponent,
// ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd. Copyright the original HC authors.
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SilkConnect.Combat;

[Flags]
internal enum ReplicaRootPose { None = 0, Depth = 1, AngleAndFacing = 2 }

internal sealed class ReplicaPresentation : MonoBehaviour
{
    private static readonly ConditionalWeakTable<tk2dSpriteAnimator, Playback> plays = new();
    private static readonly HashSet<tk2dSpriteAnimator> controlled = new();
    private static readonly HashSet<Animator> controlledUnity = new();
    private static readonly FieldInfo completedEvent = AccessTools.Field(typeof(tk2dSpriteAnimator), "AnimationCompletedEvent");
    private static readonly FieldInfo triggeredEvent = AccessTools.Field(typeof(tk2dSpriteAnimator), "AnimationEventTriggeredEvent");
    private static readonly AccessTools.FieldRef<tk2dSpriteAnimator, bool>? realtimeField =
        AccessTools.Field(typeof(tk2dSpriteAnimator), "isRealtime") is { FieldType: var type } && type == typeof(bool)
            ? AccessTools.FieldRefAccess<tk2dSpriteAnimator, bool>("isRealtime")
            : null;
    private static readonly Type? NestedFadeType = AccessTools.TypeByName("TeamCherry.NestedFadeGroup.NestedFadeGroupBase");
    private static readonly PropertyInfo? NestedFadeAlpha = NestedFadeType?.GetProperty("AlphaSelf");
    private static readonly Action<BlackThreadState, float>? SetBlackThreadAmount =
        AccessTools.Method(typeof(BlackThreadState), "SetBlackThreadAmount", new[] { typeof(float) }) is { } setAmount
            ? AccessTools.MethodDelegate<Action<BlackThreadState, float>>(setAmount) : null;
    private static readonly Action<BlackThreadState, bool>? SetBlackThreadVisible =
        AccessTools.PropertySetter(typeof(BlackThreadState), nameof(BlackThreadState.IsVisiblyThreaded)) is { } setVisible
            ? AccessTools.MethodDelegate<Action<BlackThreadState, bool>>(setVisible) : null;
    private static readonly Action<BlackThreadState, bool>? UpdateBlackThreadEffects =
        AccessTools.Method(typeof(BlackThreadState), "UpdateBlackThreadEffects", new[] { typeof(bool) }) is { } updateEffects
            ? AccessTools.MethodDelegate<Action<BlackThreadState, bool>>(updateEffects) : null;
    private static readonly AccessTools.FieldRef<BlackThreadState, bool>? BlackThreadAwaken =
        AccessTools.Field(typeof(BlackThreadState), "hasAwaken") != null
            ? AccessTools.FieldRefAccess<BlackThreadState, bool>("hasAwaken") : null;
    private static readonly AccessTools.FieldRef<BlackThreadState, MeshRenderer[]?>? BlackThreadRenderers =
        AccessTools.Field(typeof(BlackThreadState), "tk2dSpriteRenderers") != null
            ? AccessTools.FieldRefAccess<BlackThreadState, MeshRenderer[]?>("tk2dSpriteRenderers") : null;
    private static bool applying;
    internal static bool IsApplying => applying;
    private sealed class Playback { internal uint Serial; }
    private readonly Dictionary<string, Transform> bindings = new(StringComparer.Ordinal);
    private readonly Dictionary<tk2dSpriteAnimator, (string Clip, uint Serial, tk2dSpriteAnimationFrame[]? Frames)> previous = new();
    private readonly Dictionary<tk2dSpriteAnimator, (Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip>? Complete, Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, int>? Trigger)> callbacks = new();
    private readonly Dictionary<Animator, (bool Events, bool RootMotion)> unityCallbacks = new();
    private readonly Dictionary<tk2dSpriteAnimator, (tk2dSpriteAnimator.AnimationCompletedDelegate? Complete, tk2dSpriteAnimator.AnimationEventDelegate? Trigger)> eventCallbacks = new();
    private ulong lastSignature;
    private bool hasSignature;
    internal uint Captures { get; private set; }
    internal uint Serializations { get; private set; }
    private readonly Dictionary<Transform, VisualFields> visualFields = new();
    private sealed class VisualFields
    {
        internal Renderer[] Renderers = Array.Empty<Renderer>();
        internal tk2dBaseSprite[] Sprites = Array.Empty<tk2dBaseSprite>();
        internal tk2dSpriteAnimator[] Animations = Array.Empty<tk2dSpriteAnimator>();
        internal Animator[] Unity = Array.Empty<Animator>();
        internal ParticleSystem[] Particles = Array.Empty<ParticleSystem>();
        internal DamageHero[] ContactDamage = Array.Empty<DamageHero>();
        internal Collider2D[] ContactColliders = Array.Empty<Collider2D>();
        internal Collider2D[] Colliders = Array.Empty<Collider2D>();
        internal Rigidbody2D? ContactBody;
        internal HealthManager? Health;
        internal BlackThreadState? BlackThread;
        internal Component? AuthoredFade;
        internal string? BoundPath;
        internal bool Present, Retained, ActivationOnly, LocalWarning;
        internal bool Visible => Renderers.Length + Sprites.Length + Animations.Length + Unity.Length + Particles.Length + ContactDamage.Length != 0;

        internal void Refresh(List<Component> components, bool particlesUseNativePulses)
        {
            Present = true;
            Retained = false;
            BoundPath = null;
            AuthoredFade = null;
            BlackThread = null;
            ContactBody = null;
            ContactColliders = Array.Empty<Collider2D>();
            Renderers = PresentationComponents.Refresh(components, Renderers);
            Sprites = PresentationComponents.Refresh(components, Sprites);
            Animations = PresentationComponents.Refresh(components, Animations);
            Unity = PresentationComponents.Refresh(components, Unity);
            // These emitters have ordered play/stop cues. A stopped snapshot can clear
            // particles still fading from the latest cue on the replica.
            Particles = particlesUseNativePulses ? Array.Empty<ParticleSystem>() : PresentationComponents.Refresh(components, Particles);
            ContactDamage = PresentationComponents.Refresh(components, ContactDamage);
            Colliders = PresentationComponents.Refresh(components, Colliders);
        }
    }
    private float nextRebuild, repair;
    private bool replica;
    private SpriteRenderer? bellRenderer;
    private Sprite?[]? bellSprites;
    private CircleCollider2D? bellCollider;
    private bool restoreBellRenderer, initialBellRenderer;
    private readonly Dictionary<ParticleSystem, (ParticleSystemCullingMode Culling, bool AutoSeed)> terrainAnticParticles = new();
    private readonly Dictionary<DamageHero, bool> suppressedDamage = new();
    private readonly Dictionary<Collider2D, bool> suppressedColliders = new();
    private readonly Dictionary<Collider2D, bool> unconfirmedColliders = new();
    internal bool Overflowed { get; private set; }
    // Preserve the existing angle field for mixed builds.
    private const string RootAngleField = "drillerAngle";
    private ReplicaRootPose rootPose, registeredRootPose;
    private string? projectileFadeChild;
    private Component? projectileFade;

    internal (ushort Angle, byte Alpha)? CaptureProjectileVisual()
    {
        if (Time.unscaledTime >= nextRebuild) Build();
        float alpha = 1f;
        if (projectileFadeChild != null)
        {
            if (projectileFade == null || NestedFadeAlpha?.GetValue(projectileFade) is not float opacity) return null;
            alpha = opacity;
        }
        return ((ushort)(Mathf.RoundToInt(transform.eulerAngles.z * 10f) % 3600),
            (byte)Mathf.RoundToInt(Mathf.Clamp01(alpha) * 255f));
    }

    internal void ApplyProjectileVisual((ushort Angle, byte Alpha) visual)
    {
        if (Time.unscaledTime >= nextRebuild) Build();
        ReplicaMotion.For(transform).SetVisualFacing(visual.Angle * .1f);
        float alpha = visual.Alpha / 255f;
        if (projectileFade != null && NestedFadeAlpha?.GetValue(projectileFade) is float prior && prior != alpha)
            NestedFadeAlpha.SetValue(projectileFade, alpha);
    }

    internal void ConfigureRootPose(ReplicaRootPose fields, string? fadeChild = null)
    {
        registeredRootPose = fields;
        projectileFadeChild = fadeChild;
        nextRebuild = 0;
        RequestKeyframe();
    }

    private ReplicaRootPose AuthoredRootPose()
    {
        if (IsCoralDriller || IsBellEaterPart || WorldCombat.IsGiantConchfly(gameObject.scene.name, transform))
            return ReplicaRootPose.Depth | ReplicaRootPose.AngleAndFacing;
        // Carmelita's authored Entry Pos brings her from the background onto the arena floor.
        if (CarmelitaPresentation.IsBoss(transform)) return ReplicaRootPose.Depth;
        // The dancers' attached beam warnings inherit their depth.
        if (gameObject.scene.name == "Cog_Dancers_boss" && transform.parent != null &&
            transform.parent.name == "Dancer Control" && name is "Dancer A" or "Dancer B") return ReplicaRootPose.Depth;
        return ReplicaRootPose.None;
    }

    private bool IsCoralDriller => gameObject.scene.name == "Coral_27" &&
        transform.parent is { } group && group.parent != null &&
        (group.name == "Wave 1" && name == "Coral Conch Driller Giant Solo" ||
         group.name == "Charge Drillers" && name is "Driller A" or "Driller B" or "Driller C" ||
         group.name == "Roar Drillers" && name.StartsWith("Coral Conch Driller Roar", StringComparison.Ordinal));
    private bool IsBellEaterPart => gameObject.scene.name == NativeStageSync.BellEaterScene &&
        transform.parent != null && transform.parent.name == "Boss Scene" && transform.parent.parent == null &&
        name is "Giant Centipede Head" or "Giant Centipede Butt";

    private bool SimulateWarningLocally(Transform target)
    {
        if (gameObject.scene.name == "Bone_05_boss" && name == "Bone Beast")
            return target.name is "Pt AnticDust" or "Pt AnticDust L" or "Pt AnticRock" or "Pt AnticRock L" or "Pt AnticBell";
        if (target.name == "Pt Dig" && IsBellEaterPart) return true;
        if (target.name is not ("Pt AnticDust" or "Pt AnticRock") || target.parent is not { } emitter)
            return false;
        if (emitter.name is "Pt Emerge Antic" or "Pt Emerge Burst" && IsCoralDriller)
            return true;
        return emitter.parent == transform && emitter.name is "Pt Emerge Antic" or "Pt Emerge Aim" or "Pt ShootPoke" &&
            WorldCombat.IsGiantConchfly(gameObject.scene.name, transform);
    }

    private bool OwnsChild(Transform child)
    {
        if (WorldCombat.IsLocalBossNode(child)) return false;
        for (var item = child; item != transform && item != null; item = item.parent)
            if (WorldCombat.IsBoundRoot(item) || item.GetComponent<HealthManager>() is { } health && !WorldCombat.IsActorHealthForRoot(transform, health)) return false;
        return true;
    }
    private static uint Serial(tk2dSpriteAnimator animator) => plays.GetOrCreateValue(animator).Serial;
    internal static void Install(Harmony harmony)
    {
        foreach (var type in typeof(HealthManager).Assembly.GetTypes().Where(type => typeof(StateMachineBehaviour).IsAssignableFrom(type)))
            foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(method => method.Name.StartsWith("OnState", StringComparison.Ordinal) && method.ReturnType == typeof(void) &&
                    method.GetParameters().FirstOrDefault()?.ParameterType == typeof(Animator)))
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(ReplicaPresentation), nameof(BeforeUnityStateEvent)));
        foreach (var method in typeof(tk2dSpriteAnimator).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(method => method.Name is "Play" or "PlayFromFrame"))
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(ReplicaPresentation), nameof(BeforePlay)), postfix: new HarmonyMethod(typeof(ReplicaPresentation), nameof(Played)));
        foreach (var method in typeof(tk2dSpriteAnimator).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(method => method.Name == "ProcessEvents"))
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(ReplicaPresentation), nameof(BeforeEvents)));
    }
    private static bool BeforeUnityStateEvent(Animator __0) => !controlledUnity.Contains(__0);
    private static void BeforePlay(tk2dSpriteAnimator __instance, out (tk2dSpriteAnimationClip? Clip, float Time, bool Playing) __state) =>
        __state = (__instance.CurrentClip, __instance.CurrentClip == null ? 0 : __instance.ClipTimeSeconds, __instance.Playing);
    private static void Played(tk2dSpriteAnimator __instance, (tk2dSpriteAnimationClip? Clip, float Time, bool Playing) __state)
    {
        if (!applying && !controlled.Contains(__instance) && (__instance.CurrentClip != __state.Clip || !__state.Playing && __instance.Playing ||
            __instance.CurrentClip != null && __instance.ClipTimeSeconds + .0001f < __state.Time)) plays.GetOrCreateValue(__instance).Serial++;
    }
    private static bool BeforeEvents(tk2dSpriteAnimator __instance) => !applying && !controlled.Contains(__instance);
    internal static ReplicaPresentation For(Transform target) => target.GetComponent<ReplicaPresentation>() ?? target.gameObject.AddComponent<ReplicaPresentation>();
    // This spawned prefab swaps SpriteRenderer assets in its native graph.
    // Pool placement can put the same prefab in either Unity scene.
    private bool IsSpinnerBellRenderer(SpriteRenderer renderer) =>
        gameObject.name is "Spinner AtkBell" or "Spinner AtkBell(Clone)" &&
        renderer.transform.parent == transform && renderer.name == "Sprite";
    private static readonly Dictionary<string, Sprite> spinnerSprites = new(StringComparer.Ordinal);
    private static float nextSpinnerSpriteScan;
    private static bool IsSpinnerSprite(string name) => name is
        "BB_flung_bells_0000_1" or "BB_flung_bells_0001_2" or "BB_flung_bells_0002_3";
    private static Sprite? SpinnerSprite(string name)
    {
        if (!IsSpinnerSprite(name)) return null;
        if (spinnerSprites.TryGetValue(name, out var sprite) && sprite != null) return sprite;
        if (Time.unscaledTime < nextSpinnerSpriteScan) return null;
        nextSpinnerSpriteScan = Time.unscaledTime + .5f;
        spinnerSprites.Clear();
        foreach (var group in Resources.FindObjectsOfTypeAll<Sprite>().Where(item => IsSpinnerSprite(item.name)).GroupBy(item => item.name))
            if (group.Count() == 1) spinnerSprites.Add(group.Key, group.First());
        return spinnerSprites.TryGetValue(name, out sprite) ? sprite : null;
    }
    private void WriteRenderer(JsonTextWriter writer, Renderer renderer)
    {
        writer.WriteStartObject();
        WriteField(writer, "enabled", renderer.enabled);
        var material = renderer.sharedMaterial;
        if (material != null && !VisualAssetIdentity.IsRuntimeInstance(material))
        {
            string key = VisualAssetIdentity.MaterialKey(material);
            if (ReferenceEquals(VisualAssetIdentity.Material(key), material)) WriteField(writer, "materialAsset", key);
        }
        if (renderer is SpriteRenderer sprite)
        {
            WriteColor(writer, sprite.color);
            var asset = sprite.sprite;
            if (asset == null) WriteField(writer, "spriteNull", true);
            else
            {
                string key = VisualAssetIdentity.SpriteKey(asset);
                if (ReferenceEquals(VisualAssetIdentity.Sprite(key), asset)) WriteField(writer, "spriteAsset", key);
            }
            if (IsSpinnerBellRenderer(sprite))
            {
                if (asset == null)
                {
                    writer.WritePropertyName("spinnerSprite");
                    writer.WriteNull();
                }
                else
                {
                    string assetName = asset.name;
                    if (IsSpinnerSprite(assetName)) WriteField(writer, "spinnerSprite", assetName);
                }
            }
        }
        writer.WriteEndObject();
    }
    private void DiscoverBell()
    {
        if (bellSprites != null || !BellBeastPresentation.IsBell(gameObject)) return;
        var control = GetComponents<PlayMakerFSM>().FirstOrDefault(fsm => fsm.FsmName == "Control");
        var sprites = control?.FsmVariables.FindFsmArray("Sprites")?.Values;
        bellRenderer = GetComponent<SpriteRenderer>();
        bellCollider = GetComponent<CircleCollider2D>();
        if (sprites == null || bellRenderer == null) return;
        bellSprites = sprites.Select(value => value as Sprite).ToArray();
    }
    internal void SuppressContact(bool unconfirmed = false)
    {
        if (Time.unscaledTime >= nextRebuild) Build();
        foreach (var fields in visualFields.Values)
        {
            if (unconfirmed)
                foreach (var collider in fields.Colliders)
                    if (collider != null && !suppressedColliders.ContainsKey(collider) && !unconfirmedColliders.ContainsKey(collider))
                    {
                        unconfirmedColliders.Add(collider, collider.enabled);
                        collider.enabled = false;
                    }
            foreach (var damage in fields.ContactDamage)
                if (damage != null && !suppressedDamage.ContainsKey(damage))
                { suppressedDamage.Add(damage, damage.enabled); damage.enabled = false; }
            // A shared enemy's root collider can also be its needle hurtbox.
            // DamageHero is sufficient to disarm contact on that GameObject.
            foreach (var collider in fields.ContactColliders)
                if (collider != null && collider.GetComponent<HealthManager>() == null && !suppressedColliders.ContainsKey(collider) && !unconfirmedColliders.ContainsKey(collider))
                { suppressedColliders.Add(collider, collider.enabled); collider.enabled = false; }
        }
        if (bellRenderer != null && !restoreBellRenderer)
        {
            initialBellRenderer = bellRenderer.enabled;
            bellRenderer.enabled = false;
            restoreBellRenderer = true;
        }
    }
    // Unity notifies the root of direct changes. The staggered scan below also
    // covers nested edits, detached children and component-only replacements.
    private void OnTransformChildrenChanged() => nextRebuild = 0;
    private void OnTransformParentChanged() => nextRebuild = 0;

    private void Build()
    {
        using var measurement = CombatTiming.MeasureWindow("ReplicaPresentation.Build");
        DiscoverBell();
        // The Song Golem is driven by an ancestor of the actual hurtbox.
        var actorHealth = GetComponent<HealthManager>() ?? WorldCombat.ActorHealthForRoot(transform);
        rootPose = registeredRootPose | AuthoredRootPose();
        // Stagger maps for objects initially published on the same frame.
        nextRebuild = Time.unscaledTime + 1.25f + (GetInstanceID() & 15) * .024f;
        using var paths = TransformPath.ReadSnapshot();
        var root = transform;
        var candidates = new List<Transform>(visualFields.Count);
        var components = new List<Component>(8);
        foreach (var fields in visualFields.Values) fields.Present = false;
        projectileFade = null;
        // These native fade parents can drive material properties or an entire subtree.
        // Renderer tint alone does not carry the Blue Angel glow or the dart telegraph.
        string? fadeChild = projectileFadeChild;
        if (fadeChild == null && gameObject.scene.name == CombatCatalog.BlueAngelScene && gameObject.name == "Blue Angel")
            fadeChild = "Glow";
        foreach (var child in NativeChildOwnership.Nodes(root))
        {
            if (child != root && !OwnsChild(child)) continue;
            candidates.Add(child);
            if (!visualFields.TryGetValue(child, out var fields)) visualFields.Add(child, fields = new VisualFields());
            child.GetComponents(components);
            fields.Refresh(components, BossStageSync.IsHulkParticle(child));
            if (fadeChild != null && child.name == fadeChild && child.parent == root && NestedFadeType != null)
            {
                fields.AuthoredFade = child.GetComponent(NestedFadeType);
                if (projectileFadeChild != null) projectileFade = fields.AuthoredFade;
            }
            fields.LocalWarning = fields.Particles.Length != 0 && SimulateWarningLocally(child);
            fields.ActivationOnly = child.name == "Antic Bell Shaker" &&
                child.gameObject.scene.name == "Bone_05_boss";
            fields.Health = actorHealth != null && actorHealth.transform == child ? actorHealth : null;
            fields.BlackThread = fields.Health != null ? child.GetComponent<BlackThreadState>() : null;
            if (fields.ContactDamage.Length != 0 || fields.Health != null || child == root && bellCollider != null)
            {
                fields.ContactColliders = fields.Colliders;
                fields.ContactBody = child.GetComponent<Rigidbody2D>();
            }
        }
        if (visualFields.Count != candidates.Count)
        {
            var missing = new List<Transform>();
            foreach (var pair in visualFields) if (!pair.Value.Present) missing.Add(pair.Key);
            foreach (var child in missing) visualFields.Remove(child);
        }
        foreach (var child in candidates)
        {
            var fields = visualFields[child];
            if (child != root && !fields.Visible && !fields.ActivationOnly && fields.AuthoredFade == null && fields.Health == null) continue;
            for (var parent = child; parent != null && visualFields.TryGetValue(parent, out var ancestor); parent = parent.parent)
            {
                if (ancestor.Retained) break;
                ancestor.Retained = true;
                if (parent == root) break;
            }
        }
        foreach (var child in candidates)
        {
            if (!visualFields[child].Retained) continue;
            string path = NativeChildOwnership.Relative(root, child);
            bindings[path] = child;
        }
        List<string>? removed = null;
        foreach (var pair in bindings)
        {
            if (pair.Value == null) continue; // Destroyed children still need a "gone" record.
            if (visualFields.TryGetValue(pair.Value, out var fields) && fields.Retained)
                fields.BoundPath ??= pair.Key; // Preserve the first alias in wire order.
            else (removed ??= new List<string>()).Add(pair.Key);
        }
        if (removed != null) foreach (var key in removed) bindings.Remove(key);
    }
    internal void RequestKeyframe() => repair = 0;

    internal string Capture(bool force = false, bool compactProjectile = false)
    {
        using var measurement = CombatTiming.Measure("ReplicaPresentation.Capture");
        if (Time.unscaledTime >= nextRebuild) Build();
        Overflowed = false;
        Captures++;
        ulong signature = force ? 0UL : Fingerprint(compactProjectile && (projectileFadeChild == null || projectileFade != null));
        if (!force && hasSignature && signature == lastSignature && Time.unscaledTime < repair) return "";
        Serializations++;
        // Stream the existing wire fields without building a temporary DOM for each update.
        using var text = new PresentationCodec.JsonBuffer();
        using var writer = text.OpenWriter();
        var root = transform;
        int nodeCount = 0;
        writer.WriteStartArray();
        foreach (var entry in bindings)
        {
            var target = entry.Value;
            if (target == null)
            {
                writer.WriteStartObject();
                WriteField(writer, "p", entry.Key);
                WriteField(writer, "gone", true);
                writer.WriteEndObject();
            }
            else
            {
                // An inactive ancestor already hides its entire subtree.
                var parent = target.parent;
                if (target != root && !target.gameObject.activeInHierarchy && parent != null && !parent.gameObject.activeInHierarchy) continue;
                if (!visualFields.TryGetValue(target, out var fields)) continue;
                WriteNode(writer, entry.Key, root, target, parent, fields);
            }
            if (++nodeCount > 256 || text.Length >= PresentationCodec.MaximumBytes)
            {
                Overflowed = true;
                return "";
            }
        }
        writer.WriteEndArray();
        string? encoded = text.Finish(checkpoint: false);
        if (encoded == null)
        {
            Overflowed = true;
            return "";
        }
        // A handoff checkpoint always carries a full frame; its signature is
        // irrelevant to the incremental presentation stream.
        if (force) return encoded;
        lastSignature = signature; hasSignature = true; repair = Time.unscaledTime + .85f;
        return encoded;
    }
    private static float? ReadAuthoredFade(VisualFields fields) => fields.AuthoredFade != null &&
        NestedFadeAlpha?.GetValue(fields.AuthoredFade) is float alpha ? alpha : null;

    private void WriteNode(JsonTextWriter writer, string path, Transform root, Transform target, Transform? parent, VisualFields fields)
    {
        writer.WriteStartObject();
        WriteField(writer, "p", path);
        WriteField(writer, "active", target.gameObject.activeSelf);
        if (target == root && bellRenderer != null && bellSprites != null)
        {
            WriteField(writer, "bellSprite", Array.IndexOf(bellSprites, bellRenderer.sprite));
            WriteField(writer, "bellRotation", root.eulerAngles.z);
            WriteField(writer, "bellSpin", GetComponent<Rigidbody2D>()?.angularVelocity ?? 0f);
        }
        if (fields.ContactDamage.Length != 0 || fields.ContactColliders.Length != 0)
        {
            WriteArray(writer, "contact");
            foreach (var damage in fields.ContactDamage) writer.WriteValue(damage != null && damage.enabled ? 1 : 0);
            writer.WriteEndArray();
            WriteArray(writer, "colliders");
            foreach (var collider in fields.ContactColliders) WriteContactCollider(writer, collider);
            writer.WriteEndArray();
            WriteArray(writer, "damageAmounts");
            foreach (var damage in fields.ContactDamage) writer.WriteValue(damage != null ? damage.damageDealt : 0);
            writer.WriteEndArray();
            WriteField(writer, "layer", target.gameObject.layer);
            if (fields.ContactBody != null) WriteField(writer, "simulated", fields.ContactBody.simulated);
        }
        if (target == root)
        {
            WriteVector(writer, "rootScale", root.localScale);
            WriteVector(writer, "rootWorldScale", root.lossyScale);
            if ((rootPose & ReplicaRootPose.Depth) != 0) WriteField(writer, "rootDepth", root.position.z);
            if ((rootPose & ReplicaRootPose.AngleAndFacing) != 0) WriteField(writer, RootAngleField, root.eulerAngles.z);
        }
        if (fields.Health is { } health && health != null)
        {
            WriteField(writer, "inv", health.IsInvincible);
            WriteField(writer, "invDir", health.InvincibleFromDirection);
        }
        if (fields.BlackThread is { } blackThread && blackThread != null)
            WriteField(writer, "blackThread", blackThread.IsVisiblyThreaded);
        if (target != root)
        {
            WriteVector(writer, "position", target.localPosition);
            WriteVector(writer, "rotation", target.localEulerAngles);
            WriteVector(writer, "scale", target.localScale);
            WriteField(writer, "parent", ParentPath(parent));
        }
        // Missing visual arrays and empty arrays both apply zero component records.
        // Contact arrays above are checked by length and must be sent even when empty.
        if (fields.Renderers.Length != 0)
        {
            WriteArray(writer, "render");
            foreach (var renderer in fields.Renderers)
                if (renderer != null) WriteRenderer(writer, renderer);
            writer.WriteEndArray();
        }
        if (fields.Sprites.Length != 0)
        {
            WriteArray(writer, "sprites");
            foreach (var sprite in fields.Sprites)
            {
                if (sprite == null) continue;
                writer.WriteStartObject();
                WriteField(writer, "frame", sprite.spriteId);
                WriteColor(writer, sprite.color);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        if (ReadAuthoredFade(fields) is float alpha) WriteField(writer, "authoredFade", alpha);
        if (fields.Animations.Length != 0)
        {
            WriteArray(writer, "animations");
            foreach (var animator in fields.Animations)
            {
                if (animator == null) continue;
                var clip = animator.CurrentClip;
                writer.WriteStartObject();
                WriteField(writer, "clip", clip?.name ?? "");
                WriteField(writer, "serial", Serial(animator));
                WriteField(writer, "time", clip == null ? 0 : Math.Max(0, animator.ClipTimeSeconds));
                WriteField(writer, "fps", clip == null ? 0 : Math.Max(0, animator.ClipFps));
                WriteField(writer, "wrap", (int)(clip?.wrapMode ?? tk2dSpriteAnimationClip.WrapMode.Once));
                WriteField(writer, "playing", IsAnimatorAdvancing(animator));
                WriteField(writer, "enabled", animator.enabled);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        if (fields.Unity.Length != 0)
        {
            WriteArray(writer, "unity");
            foreach (var animator in fields.Unity)
            {
                if (animator == null) continue;
                writer.WriteStartObject();
                WriteField(writer, "enabled", animator.enabled);
                WriteField(writer, "speed", animator.speed);
                WriteArray(writer, "layers");
                int layerCount = animator.layerCount;
                for (int layer = 0; layer < layerCount; layer++)
                {
                    var state = animator.GetCurrentAnimatorStateInfo(layer);
                    writer.WriteStartObject();
                    WriteField(writer, "state", state.fullPathHash);
                    WriteField(writer, "time", state.normalizedTime);
                    WriteField(writer, "weight", animator.GetLayerWeight(layer));
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        if (fields.Particles.Length != 0)
        {
            WriteArray(writer, "particles");
            foreach (var particle in fields.Particles)
            {
                if (particle == null) continue;
                writer.WriteStartObject();
                WriteField(writer, "playing", particle.isPlaying);
                WriteField(writer, "emitting", particle.isEmitting);
                WriteField(writer, "time", particle.time);
                WriteField(writer, "seed", particle.randomSeed);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }

    private string ParentPath(Transform? parent)
    {
        if (parent == null) return "scene:";
        if (visualFields.TryGetValue(parent, out var fields) && fields.BoundPath != null) return fields.BoundPath;
        return "scene:" + TransformPath.PathOf(parent);
    }

    private static void WriteArray(JsonTextWriter writer, string name)
    {
        writer.WritePropertyName(name, escape: false);
        writer.WriteStartArray();
    }

    // Use typed overloads to keep value types off the object/boxing path.
    private static void WriteField(JsonTextWriter writer, string name, bool value)
    { writer.WritePropertyName(name, escape: false); writer.WriteValue(value); }
    private static void WriteField(JsonTextWriter writer, string name, int value)
    { writer.WritePropertyName(name, escape: false); writer.WriteValue(value); }
    private static void WriteField(JsonTextWriter writer, string name, uint value)
    { writer.WritePropertyName(name, escape: false); writer.WriteValue(value); }
    private static void WriteField(JsonTextWriter writer, string name, float value)
    { writer.WritePropertyName(name, escape: false); writer.WriteValue(value); }
    private static void WriteField(JsonTextWriter writer, string name, string value)
    { writer.WritePropertyName(name, escape: false); writer.WriteValue(value); }

    // Ignore continuously advancing animation/particle clocks when deciding
    // whether to allocate JSON. A periodic keyframe repairs accumulated drift.
    private ulong Fingerprint(bool compactProjectile)
    {
        ulong hash = 14695981039346656037UL;
        void Add(int value) { hash = unchecked((hash ^ (uint)value) * 1099511628211UL); }
        void Color(Color value) { Add(value.r.GetHashCode()); Add(value.g.GetHashCode()); Add(value.b.GetHashCode()); Add(value.a.GetHashCode()); }
        foreach (var entry in bindings)
        {
            var target = entry.Value;
            Add(target == null ? 0 : target.GetInstanceID());
            if (target == null) continue;
            if (target != transform && !target.gameObject.activeInHierarchy && target.parent != null && !target.parent.gameObject.activeInHierarchy) continue;
            Add(target.gameObject.activeSelf ? 1 : 0);
            if (target == transform && bellRenderer != null)
            { Add(bellRenderer.sprite == null ? 0 : bellRenderer.sprite.GetInstanceID()); Add(transform.eulerAngles.z.GetHashCode()); }
            if (target == transform)
            {
                Add(target.localScale.GetHashCode());
                Add(target.lossyScale.GetHashCode());
                if ((rootPose & ReplicaRootPose.Depth) != 0) Add(target.position.z.GetHashCode());
                if (!compactProjectile && (rootPose & ReplicaRootPose.AngleAndFacing) != 0) Add(target.eulerAngles.z.GetHashCode());
            }
            if (target != transform) { Add(target.localPosition.GetHashCode()); Add(target.localRotation.GetHashCode()); Add(target.localScale.GetHashCode()); Add(target.parent == null ? 0 : target.parent.GetInstanceID()); }
            if (!visualFields.TryGetValue(target, out var fields)) continue;
            if (fields.Health is { } health && health != null) { Add(health.IsInvincible ? 1 : 0); Add(health.InvincibleFromDirection); }
            if (fields.BlackThread is { } blackThread && blackThread != null) Add(blackThread.IsVisiblyThreaded ? 1 : 0);
            // The projectile batch carries these clocks. Keep full values in
            // snapshots and repair frames without triggering a hierarchy resend for every turn/fade.
            if ((!compactProjectile || fields.AuthoredFade != projectileFade) && ReadAuthoredFade(fields) is float alpha)
                Add(alpha.GetHashCode());
            if (fields.ContactDamage.Length != 0 || fields.ContactColliders.Length != 0)
            {
                Add(target.gameObject.layer);
                Add(fields.ContactBody != null && fields.ContactBody.simulated ? 1 : 0);
                foreach (var damage in fields.ContactDamage) if (damage != null)
                { Add(damage.enabled ? 1 : 0); Add(damage.damageDealt); }
                foreach (var collider in fields.ContactColliders) if (collider != null)
                { Add(ContactState(collider)); Add(collider.offset.GetHashCode()); Add(ColliderSize(collider).GetHashCode()); }
            }
            foreach (var renderer in fields.Renderers)
            {
                if (renderer == null) continue;
                Add(renderer.enabled ? 1 : 0);
                if (renderer.sharedMaterial != null) Add(renderer.sharedMaterial.GetInstanceID());
                if (renderer is not SpriteRenderer sprite) continue;
                Color(sprite.color);
                Add(sprite.sprite == null ? 0 : sprite.sprite.GetInstanceID());
            }
            bool playing = false;
            foreach (var animator in fields.Animations) if (animator != null)
            {
                bool advancing = IsAnimatorAdvancing(animator);
                Add(animator.CurrentClip?.name.GetHashCode() ?? 0); Add((int)Serial(animator)); Add(advancing ? 1 : 0); Add(animator.enabled ? 1 : 0); Add(animator.ClipFps.GetHashCode()); Add((int)(animator.CurrentClip?.wrapMode ?? 0)); playing |= advancing;
            }
            foreach (var sprite in fields.Sprites) if (sprite != null) { Color(sprite.color); if (!playing) Add(sprite.spriteId); }
            foreach (var animator in fields.Unity) if (animator != null)
            { Add(animator.enabled ? 1 : 0); Add(animator.speed.GetHashCode()); for (int layer = 0; layer < animator.layerCount; layer++) { Add(animator.GetCurrentAnimatorStateInfo(layer).fullPathHash); Add(animator.GetLayerWeight(layer).GetHashCode()); } }
            foreach (var particle in fields.Particles) if (particle != null) { Add(particle.isPlaying ? 1 : 0); Add(particle.isEmitting ? 1 : 0); Add((int)particle.randomSeed); }
        }
        return hash;
    }
    internal static JArray? Decode(string encoded) => PresentationCodec.DecodeNodes(encoded);

    internal void Apply(string encoded, bool snapshot = false, JArray? parsed = null)
    {
        if (encoded.Length == 0 || encoded.Length > 65536) return;
        using var measurement = CombatTiming.Measure("ReplicaPresentation.Apply");
        if (Time.unscaledTime >= nextRebuild) Build();
        var nodes = parsed ?? Decode(encoded);
        if (nodes == null) return;
        replica = true; applying = true;
        List<(BlackThreadState State, bool Disabled)>? pendingBlackThreadEffects = null;
        try
        {
            for (JToken? nodeToken = nodes.First; nodeToken != null; nodeToken = nodeToken.Next)
            {
                if (nodeToken is not JObject node) continue;
                string path = node.Value<string>("p") ?? "";
                if (!bindings.TryGetValue(path, out var target) || target == null) continue;
                if (node.Value<bool>("gone")) { if (path.Length != 0) target.gameObject.SetActive(false); continue; }
                visualFields.TryGetValue(target, out var fields);
                var health = fields?.Health;
                if (health != null)
                {
                    if (node["inv"] is JValue { Type: JTokenType.Boolean } inv && health.IsInvincible != inv.Value<bool>())
                        health.IsInvincible = inv.Value<bool>();
                    if (node["invDir"] is JValue { Type: JTokenType.Integer } invDir && health.InvincibleFromDirection != invDir.Value<int>())
                        health.InvincibleFromDirection = invDir.Value<int>();
                }
                if (fields?.BlackThread is { } blackThread && blackThread != null &&
                    node["blackThread"] is JValue { Type: JTokenType.Boolean } threaded)
                {
                    bool wantThreaded = threaded.Value<bool>();
                    bool awakened = BlackThreadAwaken == null || BlackThreadAwaken(blackThread);
                    if (blackThread.IsVisiblyThreaded != wantThreaded)
                    {
                        SetBlackThreadVisible?.Invoke(blackThread, wantThreaded);
                        if (SetBlackThreadAmount != null && awakened && BlackThreadRenderers != null &&
                            BlackThreadRenderers(blackThread) != null)
                            SetBlackThreadAmount(blackThread, wantThreaded ? 1f : 0f);
                    }
                    if (awakened && UpdateBlackThreadEffects != null)
                        (pendingBlackThreadEffects ??= new List<(BlackThreadState, bool)>()).Add((blackThread, !wantThreaded));
                }
                if (target == transform)
                {
                    if ((rootPose & ReplicaRootPose.Depth) != 0 && node.Value<float?>("rootDepth") is float depth && Mathf.Abs(depth) < 1000f)
                        ReplicaMotion.For(target).SetVisualDepth(depth);
                    float? angle = (rootPose & ReplicaRootPose.AngleAndFacing) != 0 ? node.Value<float?>(RootAngleField) : null;
                    bool detachedClone = target.parent == null && target.GetComponent<RemoteCombatObject>() != null;
                    if (node[detachedClone ? "rootWorldScale" : "rootScale"] is JArray { Count: 3 } scale)
                    {
                        var value = ReadVector(scale);
                        if (FiniteScale(value.x) && FiniteScale(value.y) && FiniteScale(value.z))
                        {
                            if (angle is >= 0f and <= 360f)
                                ReplicaMotion.For(target).SetVisualFacing(angle.Value);
                            else
                                value.x = Mathf.Abs(value.x) * (target.localScale.x < 0f ? -1f : 1f);
                            if (target.localScale != value) target.localScale = value;
                        }
                    }
                }
                else
                {
                    string parentId = node.Value<string>("parent") ?? "";
                    Transform? parent = null;
                    bool resolved = bindings.TryGetValue(parentId, out parent);
                    if (parentId.StartsWith("scene:", StringComparison.Ordinal))
                    {
                        using var resolve = CombatTiming.MeasureWindow("ReplicaPresentation.ResolveSceneParent");
                        var wanted = parentId.AsSpan(6);
                        parent = wanted.IsEmpty ? null : TransformPath.FindInScene(UnityEngine.SceneManagement.SceneManager.GetActiveScene(), wanted);
                        resolved = wanted.IsEmpty || parent != null;
                    }
                    bool changed = resolved && target.parent != parent && parent != target && (parent == null || !parent.IsChildOf(target));
                    if (changed) { ReplicaMotion.Release(target); target.SetParent(parent, false); }
                    var motion = ReplicaMotion.For(target); motion.WorldSpace = false;
                    motion.Push(ReadVector(node["position"]), snapshot || changed || !node.Value<bool>("active"));
                    target.localEulerAngles = ReadVector(node["rotation"]); target.localScale = ReadVector(node["scale"]);
                    bool active = node.Value<bool>("active");
                    if (target.gameObject.activeSelf != active) target.gameObject.SetActive(active);
                }
                if (fields == null) continue;
                if (fields.AuthoredFade != null && node.Value<float?>("authoredFade") is float alpha &&
                    alpha >= 0f && alpha <= 1f && ReadAuthoredFade(fields) != alpha)
                    NestedFadeAlpha?.SetValue(fields.AuthoredFade, alpha);
                bool visibleBell = true;
                if (target == transform && bellRenderer != null && bellSprites != null)
                {
                    restoreBellRenderer = false;
                    int frame = node.Value<int?>("bellSprite") ?? -1;
                    bellRenderer.sprite = frame >= 0 && frame < bellSprites.Length ? bellSprites[frame] : null;
                    visibleBell = bellRenderer.sprite != null;
                    var motion = ReplicaMotion.For(transform);
                    if (visibleBell && node.Value<float?>("bellRotation") is float angle && !float.IsNaN(angle) && !float.IsInfinity(angle))
                    {
                        float spin = node.Value<float?>("bellSpin") ?? 0f;
                        motion.PushBellAngle(angle, Mathf.Abs(spin) <= 3600f ? spin : 0f);
                    }
                    else motion.StopBellSpin();
                }
                var renderers = fields.Renderers;
                int index = 0;
                for (JToken? token = (node["render"] as JArray)?.First; token != null; token = token.Next)
                {
                    if (token is not JObject renderer) continue;
                    if (index >= renderers.Length) break;
                    var item = renderers[index++];
                    if (item == null) continue;
                    bool rendererEnabled = renderer.Value<bool>("enabled") && (item != bellRenderer || visibleBell);
                    if (item.enabled != rendererEnabled)
                    {
                        // Do not interpolate the invisible part of a teleport through the player.
                        if (rendererEnabled && item is MeshRenderer && target == transform && fields.Health != null)
                            target.GetComponent<ReplicaMotion>()?.Flush();
                        item.enabled = rendererEnabled;
                    }
                    if (renderer["materialAsset"]?.Type == JTokenType.String)
                    {
                        string materialKey = renderer.Value<string>("materialAsset")!;
                        if (item.sharedMaterial == null || VisualAssetIdentity.IsRuntimeInstance(item.sharedMaterial) ||
                            !string.Equals(VisualAssetIdentity.MaterialKey(item.sharedMaterial), materialKey, StringComparison.Ordinal))
                        {
                            if (VisualAssetIdentity.Material(materialKey) is { } material && item.sharedMaterial != material)
                                item.sharedMaterial = material;
                        }
                    }
                    if (item is not SpriteRenderer sprite) continue;
                    if (renderer["color"] is JArray color)
                    {
                        var tint = ReadColor(color);
                        if (!sprite.color.Equals(tint)) sprite.color = tint;
                    }
                    if (renderer.Value<bool?>("spriteNull") == true) sprite.sprite = null;
                    else if (renderer["spriteAsset"]?.Type == JTokenType.String)
                    {
                        string spriteKey = renderer.Value<string>("spriteAsset")!;
                        if (sprite.sprite == null || !string.Equals(VisualAssetIdentity.SpriteKey(sprite.sprite), spriteKey, StringComparison.Ordinal))
                        {
                            if (VisualAssetIdentity.Sprite(spriteKey) is { } sharedSprite && sprite.sprite != sharedSprite)
                                sprite.sprite = sharedSprite;
                        }
                    }
                    if (!IsSpinnerBellRenderer(sprite) || renderer["spinnerSprite"] is not { } identity) continue;
                    if (identity.Type == JTokenType.Null) sprite.sprite = null;
                    else if (identity.Type == JTokenType.String && SpinnerSprite(identity.Value<string>()!) is { } asset) sprite.sprite = asset;
                }
                var sprites = fields.Sprites; index = 0;
                for (JToken? token = (node["sprites"] as JArray)?.First; token != null; token = token.Next)
                {
                    if (token is not JObject sprite) continue;
                    if (index >= sprites.Length) break;
                    var item = sprites[index++];
                    if (item == null) continue;
                    var tint = ReadColor(sprite["color"]);
                    if (!item.color.Equals(tint)) item.color = tint;
                    if (fields.Animations.FirstOrDefault() is not { Playing: true } && item.Collection != null &&
                        sprite.Value<int>("frame") is var frame && frame >= 0 && frame < item.Collection.spriteDefinitions.Length) item.spriteId = frame;
                }
                var animators = fields.Animations; index = 0;
                for (JToken? token = (node["animations"] as JArray)?.First; token != null; token = token.Next)
                {
                    if (token is not JObject state) continue;
                    if (index >= animators.Length) break;
                    var animator = animators[index++];
                    if (animator != null) ApplyAnimation(animator, state);
                }
                var unity = fields.Unity; index = 0;
                for (JToken? token = (node["unity"] as JArray)?.First; token != null; token = token.Next)
                {
                    if (token is not JObject state) continue;
                    if (index >= unity.Length) break;
                    var animator = unity[index++];
                    if (animator == null) continue;
                    controlledUnity.Add(animator);
                    if (!unityCallbacks.ContainsKey(animator)) unityCallbacks[animator] = (animator.fireEvents, animator.applyRootMotion);
                    animator.fireEvents = false; animator.applyRootMotion = false;
                    animator.enabled = state.Value<bool>("enabled"); animator.speed = state.Value<float>("speed");
                    int layer = 0;
                    for (JToken? layerToken = (state["layers"] as JArray)?.First; layerToken != null; layerToken = layerToken.Next)
                    {
                        if (layerToken is not JObject item) continue;
                        if (layer >= animator.layerCount) break;
                        var current = animator.GetCurrentAnimatorStateInfo(layer);
                        int id = item.Value<int>("state"); float time = item.Value<float>("time");
                        if (id != 0 && (current.fullPathHash != id || Math.Abs(current.normalizedTime - time) > .2f)) animator.Play(id, layer, time);
                        animator.SetLayerWeight(layer++, item.Value<float>("weight"));
                    }
                }
                var particles = fields.Particles; index = 0;
                for (JToken? token = (node["particles"] as JArray)?.First; token != null; token = token.Next)
                {
                    if (token is not JObject state) continue;
                    if (index >= particles.Length) break;
                    var particle = particles[index++];
                    if (particle == null) continue;
                    bool playing = state.Value<bool>("playing"), emitting = state.Value<bool>("emitting");
                    uint seed = state.Value<uint>("seed");
                    float remoteTime = state.Value<float>("time");
                    if (fields.LocalWarning)
                    {
                        ApplyTerrainAntic(particle, emitting, seed, remoteTime);
                        continue;
                    }
                    bool restarted = playing && (!particle.isPlaying || emitting && particle.randomSeed != seed);
                    if (restarted)
                    {
                        particle.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                        particle.useAutoRandomSeed = false;
                        particle.randomSeed = seed;
                        particle.Play(false);
                    }
                    else if (!playing && particle.isPlaying) particle.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                    else if (playing && emitting && !particle.isEmitting) particle.Play(false);
                    if (playing && !emitting && particle.isEmitting) particle.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                    if (playing && (snapshot || restarted || Math.Abs(particle.time - remoteTime) > .3f)) particle.time = remoteTime;
                }
                ApplyContact(node, target, fields, target != transform || bellRenderer == null || bellRenderer.enabled);
            }
        }
        finally { applying = false; }
        if (pendingBlackThreadEffects != null)
            for (int i = 0; i < pendingBlackThreadEffects.Count; i++)
                UpdateBlackThreadEffects?.Invoke(pendingBlackThreadEffects[i].State, pendingBlackThreadEffects[i].Disabled);
    }
    private static int ContactState(Collider2D? collider) => collider == null ? 0 :
        (collider.enabled ? 1 : 0) | (collider.isTrigger ? 2 : 0);

    private static Vector2 ColliderSize(Collider2D collider) => collider switch
    {
        BoxCollider2D box => box.size, CircleCollider2D circle => new Vector2(circle.radius, 0),
        CapsuleCollider2D capsule => capsule.size, _ => Vector2.zero
    };
    private static void WriteContactCollider(JsonTextWriter writer, Collider2D collider)
    {
        var offset = collider != null ? collider.offset : Vector2.zero;
        var size = collider != null ? ColliderSize(collider) : Vector2.zero;
        writer.WriteStartArray();
        writer.WriteValue(ContactState(collider));
        writer.WriteValue(offset.x);
        writer.WriteValue(offset.y);
        writer.WriteValue(size.x);
        writer.WriteValue(size.y);
        writer.WriteEndArray();
    }

    private void ApplyContact(JObject node, Transform target, VisualFields fields, bool visible)
    {
        if (node["contact"] is not JArray damage || damage.Count != fields.ContactDamage.Length ||
            node["colliders"] is not JArray colliders || colliders.Count != fields.ContactColliders.Length) return;
        int layer = node.Value<int>("layer");
        if (layer is >= 0 and <= 31 && target.gameObject.layer != layer) target.gameObject.layer = layer;
        if (fields.ContactBody != null && node["simulated"] is JValue { Type: JTokenType.Boolean } simulated &&
            fields.ContactBody.simulated != simulated.Value<bool>()) fields.ContactBody.simulated = simulated.Value<bool>();
        for (int i = 0; i < colliders.Count; i++)
        {
            var collider = fields.ContactColliders[i];
            if (collider == null || colliders[i] is not JArray { Count: 5 } data) continue;
            int state = (int)data[0];
            bool trigger = (state & 2) != 0, enabled = visible && (state & 1) != 0;
            suppressedColliders.Remove(collider);
            collider.offset = new Vector2((float)data[1], (float)data[2]);
            var size = new Vector2((float)data[3], (float)data[4]);
            if (collider is BoxCollider2D box) box.size = size;
            else if (collider is CircleCollider2D circle) circle.radius = size.x;
            else if (collider is CapsuleCollider2D capsule) capsule.size = size;
            if (collider.isTrigger != trigger) collider.isTrigger = trigger;
            if (collider.enabled != enabled) collider.enabled = enabled;
        }
        for (int i = 0; i < damage.Count; i++)
        {
            var contact = fields.ContactDamage[i];
            if (contact == null) continue;
            suppressedDamage.Remove(contact);
            bool enabled = visible && (int)damage[i] != 0;
            if (node["damageAmounts"] is JArray amounts && amounts.Count == damage.Count)
                contact.damageDealt = (int)amounts[i];
            if (contact.enabled != enabled) contact.enabled = enabled;
        }
    }
    internal static uint PlaybackSerial(tk2dSpriteAnimator animator) => Serial(animator);

    internal static bool IsAnimatorAdvancing(tk2dSpriteAnimator animator) =>
        AnimationPlaybackRules.IsAdvancing(animator.Playing, animator.Paused || tk2dSpriteAnimator.g_Paused,
            realtimeField != null && realtimeField(animator), Time.timeScale);

    internal uint AnimationCorrections { get; private set; }
    private void ApplyAnimation(tk2dSpriteAnimator animator, JObject state) => ApplyAnimation(animator,
        state.Value<string>("clip") ?? "", state.Value<uint>("serial"), state.Value<float>("time"),
        Mathf.Max(0f, state.Value<float>("fps")), state.Value<int>("wrap"), state.Value<bool>("playing"), state.Value<bool>("enabled"));

    internal void ApplyCompactAnimation(tk2dSpriteAnimator animator, BoneVisualState state) =>
        ApplyCompactAnimation(animator, state.Clip, state.Serial, state.Time, state.Fps, state.Wrap, state.Playing, state.AnimationEnabled);

    internal void ApplyCompactAnimation(tk2dSpriteAnimator animator, string clip, uint serial, float time, float fps, int wrap, bool playing, bool enabled, tk2dSpriteAnimationClip? resolvedClip = null)
    {
        replica = true;
        bool wasApplying = applying;
        applying = true;
        try { ApplyAnimation(animator, clip, serial, time, fps, wrap, playing, enabled, resolvedClip); }
        finally { applying = wasApplying; }
    }

    private void ApplyAnimation(tk2dSpriteAnimator animator, string name, uint serial, float time, float fps, int wrap, bool playing, bool enabled, tk2dSpriteAnimationClip? resolvedClip = null)
    {
        if (!callbacks.ContainsKey(animator)) callbacks[animator] = (animator.AnimationCompleted, animator.AnimationEventTriggered);
        controlled.Add(animator); animator.AnimationCompleted = null; animator.AnimationEventTriggered = null; animator.playAutomatically = false;
        if (!eventCallbacks.ContainsKey(animator)) eventCallbacks[animator] =
            ((tk2dSpriteAnimator.AnimationCompletedDelegate?)completedEvent.GetValue(animator),
             (tk2dSpriteAnimator.AnimationEventDelegate?)triggeredEvent.GetValue(animator));
        completedEvent.SetValue(animator, null); triggeredEvent.SetValue(animator, null);
        var sourceClip = resolvedClip ?? (name.Length == 0 ? null : animator.GetClipByName(name));
        if (sourceClip == null) { animator.Stop(); animator.enabled = enabled; return; }
        var clip = sourceClip;
        if ((int)clip.wrapMode != wrap && Enum.IsDefined(typeof(tk2dSpriteAnimationClip.WrapMode), wrap))
            clip = new tk2dSpriteAnimationClip { name = clip.name, fps = clip.fps, frames = clip.frames, loopStart = clip.loopStart, wrapMode = (tk2dSpriteAnimationClip.WrapMode)wrap };
        var current = animator.CurrentClip;
        bool clipMismatch = current == null || current.name != name || !ReferenceEquals(current.frames, sourceClip.frames);
        bool changed = !previous.TryGetValue(animator, out var prior) || prior.Clip != name || prior.Serial != serial || !ReferenceEquals(prior.Frames, sourceClip.frames);
        float effectiveFps = fps > 0f ? fps : clip.fps;
        int frameCount = clip.frames?.Length ?? 0;
        int wrapMode = (int)clip.wrapMode;
        float safeTime = AnimationPlaybackRules.NormalizeTime(time, effectiveFps, frameCount, clip.loopStart, wrapMode, playing);
        float drift = clipMismatch ? float.MaxValue : AnimationPlaybackRules.Drift(
            animator.ClipTimeSeconds, safeTime, effectiveFps, frameCount, clip.loopStart, wrapMode, playing);
        if (playing && (changed || clipMismatch || !animator.Playing || drift > .18f))
        { AnimationCorrections++; animator.enabled = true; animator.Stop(); animator.Play(clip, safeTime, fps); }
        else if (!playing)
        {
            if (changed || clipMismatch || drift > .18f)
            {
                // TK2D Play(clip, 0, fps) returns early without seeking when the same clip is still playing.
                animator.enabled = true;
                animator.Stop();
                animator.Play(clip, safeTime, fps);
            }
            animator.Stop();
        }
        animator.ClipFps = fps; animator.enabled = enabled; previous[animator] = (name, serial, sourceClip.frames);
    }
    internal void ReleaseUnconfirmedColliders()
    {
        foreach (var item in unconfirmedColliders) if (item.Key != null) item.Key.enabled = item.Value;
        unconfirmedColliders.Clear();
    }
    private void ApplyTerrainAntic(ParticleSystem particle, bool emitting, uint seed, float remoteTime)
    {
        if (!terrainAnticParticles.ContainsKey(particle))
        {
            var main = particle.main;
            terrainAnticParticles.Add(particle, (main.cullingMode, particle.useAutoRandomSeed));
            // These emitters warn at floor level while their animated parent is underground.
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
        }
        if (!emitting)
        {
            if (particle.isEmitting) particle.Stop(false, ParticleSystemStopBehavior.StopEmitting);
            return;
        }
        if (!particle.isPlaying || particle.randomSeed != seed)
        {
            // Seed once per start and allow the simulation to run through regular pose repairs.
            particle.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            particle.useAutoRandomSeed = false;
            particle.randomSeed = seed;
            if (remoteTime > 0f) particle.Simulate(Mathf.Min(remoteTime, .15f), false, true, false);
            particle.Play(false);
        }
        else if (!particle.isEmitting) particle.Play(false);
    }

    internal void Release()
    {
        nextRebuild = 0;
        ReleaseUnconfirmedColliders();
        foreach (var entry in terrainAnticParticles)
        {
            if (entry.Key == null) continue;
            var main = entry.Key.main;
            main.cullingMode = entry.Value.Culling;
            entry.Key.useAutoRandomSeed = entry.Value.AutoSeed;
        }
        terrainAnticParticles.Clear();
        foreach (var item in suppressedColliders) if (item.Key != null) item.Key.enabled = item.Value;
        foreach (var item in suppressedDamage) if (item.Key != null) item.Key.enabled = item.Value;
        suppressedColliders.Clear(); suppressedDamage.Clear();
        if (restoreBellRenderer)
        {
            if (bellRenderer != null) bellRenderer.enabled = initialBellRenderer;
            restoreBellRenderer = false;
        }
        if (!replica) { hasSignature = false; repair = 0; return; }
        replica = false;
        foreach (var entry in callbacks)
        {
            if (ReferenceEquals(entry.Key, null)) continue;
            controlled.Remove(entry.Key);
            if (entry.Key == null) continue;
            entry.Key.AnimationCompleted = entry.Value.Complete; entry.Key.AnimationEventTriggered = entry.Value.Trigger;
        }
        foreach (var entry in unityCallbacks)
        {
            controlledUnity.Remove(entry.Key!);
            if (entry.Key != null) { entry.Key.fireEvents = entry.Value.Events; entry.Key.applyRootMotion = entry.Value.RootMotion; }
        }
        foreach (var entry in eventCallbacks)
            if (entry.Key != null) { completedEvent.SetValue(entry.Key, entry.Value.Complete); triggeredEvent.SetValue(entry.Key, entry.Value.Trigger); }
        foreach (var target in bindings.Values) if (target != null) ReplicaMotion.Release(target);
        callbacks.Clear(); unityCallbacks.Clear(); eventCallbacks.Clear(); previous.Clear(); hasSignature = false; repair = 0;
    }
    private void OnDestroy() => Release();
    private static bool FiniteScale(float value) => !float.IsNaN(value) && Mathf.Abs(value) < 1024f;
    private static void WriteVector(JsonTextWriter writer, string name, Vector3 value)
    {
        WriteArray(writer, name);
        writer.WriteValue(value.x);
        writer.WriteValue(value.y);
        writer.WriteValue(value.z);
        writer.WriteEndArray();
    }
    private static Vector3 ReadVector(JToken? value) => value is JArray { Count: 3 } vector ? new Vector3((float)vector[0], (float)vector[1], (float)vector[2]) : Vector3.zero;
    private static void WriteColor(JsonTextWriter writer, Color value)
    {
        WriteArray(writer, "color");
        writer.WriteValue(value.r);
        writer.WriteValue(value.g);
        writer.WriteValue(value.b);
        writer.WriteValue(value.a);
        writer.WriteEndArray();
    }
    private static Color ReadColor(JToken? value) => value is JArray { Count: 4 } color ? new Color((float)color[0], (float)color[1], (float)color[2], (float)color[3]) : Color.white;
}
#endif
