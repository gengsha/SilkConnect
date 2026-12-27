#if WITH_SSMP
using UnityEngine;

namespace SilkConnect.Combat;

// Generalizes BoneReplica's ultra-compact ~40-byte BoneVisualState visual stream to
// any simple single-root ordinary enemy across all scenes (including Far Fields / Bone_East_*),
// eliminating per-enemy ReplicaPresentation.Build() + JObject/JArray JSON serialization GC
// while leaving NativeFsmCheckpoint untouched for safe authority handoff.
internal sealed class CompactVisualReplica
{
    private readonly Transform root;
    private readonly Rigidbody2D body;
    private readonly DamageHero contact;
    private readonly tk2dSpriteAnimator animator;
    private readonly Renderer renderer;
    private readonly Collider2D[] colliders;
    private readonly PresentationCadence<BoneVisualState> visualCadence = new();
    private uint authoredColliders;
    private bool hasVisual, capturedAuthored;
    private ReplicaPresentation? presentation;

    private CompactVisualReplica(Transform root, Rigidbody2D body, DamageHero contact,
        tk2dSpriteAnimator animator, Renderer renderer, Collider2D[] colliders)
    {
        this.root = root;
        this.body = body;
        this.contact = contact;
        this.animator = animator;
        this.renderer = renderer;
        this.colliders = colliders;
    }

    internal static CompactVisualReplica? TryBind(HealthManager? health, Rigidbody2D? body)
    {
        if (health == null || health.hasSpecialDeath || body == null) return null;
        var go = health.gameObject;
        if (PlayerData.instance?.blackThreadWorld == true && go.GetComponent<BlackThreadState>() != null) return null;
        if (!go.TryGetComponent(out tk2dSpriteAnimator animator) ||
            !go.TryGetComponent(out Renderer renderer) ||
            !go.TryGetComponent(out DamageHero contact)) return null;
        var colliders = go.GetComponents<Collider2D>();
        if (colliders.Length == 0 || colliders.Length > 16) return null;

        // Only qualify simple single-root enemies whose children carry no extra renderers,
        // animators, particles, or contact hazards (complex multi-part enemies stay on ReplicaPresentation).
        var root = go.transform;
        for (int i = 0; i < root.childCount; i++)
        {
            var child = root.GetChild(i);
            if (child.GetComponentInChildren<Renderer>(true) != null ||
                child.GetComponentInChildren<tk2dSpriteAnimator>(true) != null ||
                child.GetComponentInChildren<Animator>(true) != null ||
                child.GetComponentInChildren<ParticleSystem>(true) != null ||
                child.GetComponentInChildren<DamageHero>(true) != null)
                return null;
        }
        return new CompactVisualReplica(root, body, contact, animator, renderer, colliders);
    }

    internal string CaptureVisual(float now, bool refresh)
    {
        if (refresh) visualCadence.Reset();
        if (!visualCadence.CanSample(now)) return "";
        var clip = animator.CurrentClip;
        var state = new BoneVisualState(
            clip?.name ?? "",
            ReplicaPresentation.PlaybackSerial(animator),
            clip == null ? 0 : Mathf.Max(0, animator.ClipTimeSeconds),
            Mathf.Max(0, animator.ClipFps),
            (int)(clip?.wrapMode ?? tk2dSpriteAnimationClip.WrapMode.Once),
            contact.damageDealt,
            body.gameObject.layer,
            ReadColliders(),
            (byte)((ReplicaPresentation.IsAnimatorAdvancing(animator) ? 1 : 0) | (animator.enabled ? 2 : 0) |
                   (contact.enabled ? 4 : 0) | (body.simulated ? 8 : 0) | (renderer.enabled ? 16 : 0)));
        return visualCadence.ShouldSend(state, now) ? state.Encode() : "";
    }

    internal bool ApplyVisual(string payload)
    {
        if (!BoneVisualState.TryDecode(payload, out var state)) return false;
        hasVisual = true;
        body.gameObject.layer = state.Layer;
        if (body.simulated != state.Simulated) body.simulated = state.Simulated;
        WriteColliders(state.Colliders);
        contact.SetDamageAmount(state.Damage);
        if (contact.enabled != state.ContactEnabled) contact.enabled = state.ContactEnabled;
        if (renderer.enabled != state.Visible) renderer.enabled = state.Visible;
        presentation ??= ReplicaPresentation.For(root);
        presentation.ApplyCompactAnimation(animator, state);
        return true;
    }

    internal void SuppressContact(bool unconfirmed)
    {
        if (!capturedAuthored) { authoredColliders = ReadColliders(); capturedAuthored = true; }
        if (!unconfirmed && hasVisual) return;
        if (contact.enabled) contact.enabled = false;
        if (unconfirmed)
        {
            hasVisual = false;
            for (int i = 0; i < colliders.Length; i++)
                if (colliders[i] != null) colliders[i].enabled = false;
        }
        else WriteColliders(authoredColliders);
    }

    internal void ResetCadence() { visualCadence.Reset(); hasVisual = false; }

    private uint ReadColliders()
    {
        uint result = 0;
        for (int i = 0; i < colliders.Length; i++)
        {
            if (colliders[i] == null) continue;
            if (colliders[i].enabled) result |= 1u << (2 * i);
            if (colliders[i].isTrigger) result |= 2u << (2 * i);
        }
        return result;
    }

    private void WriteColliders(uint mask)
    {
        for (int i = 0; i < colliders.Length; i++)
        {
            if (colliders[i] == null) continue;
            uint flags = mask >> (2 * i);
            bool trigger = (flags & 2) != 0, enabled = (flags & 1) != 0;
            if (colliders[i].isTrigger != trigger) colliders[i].isTrigger = trigger;
            if (colliders[i].enabled != enabled) colliders[i].enabled = enabled;
        }
    }
}
#endif
