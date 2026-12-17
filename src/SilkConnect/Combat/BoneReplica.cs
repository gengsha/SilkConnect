#if WITH_SSMP
using HutongGames.PlayMaker;
using UnityEngine;
namespace SilkConnect.Combat;

// Uses the verified authored instances in Bone_03. Spawned clones and other
// scenes keep their existing recovery path until their lifecycle is verified.
internal sealed class BoneReplica
{
    private readonly PlayMakerFSM machine;
    private readonly PlayMakerFixedUpdate fixedUpdate;
    private readonly Rigidbody2D body;
    private readonly DamageHero contact;
    private readonly Crawler? crawler;
    private readonly ObjectBounce? bounce;
    private readonly EnemySingDuration? sing;
    private readonly FsmBool? noTurn;
    private readonly tk2dSpriteAnimator animator;
    private readonly Renderer renderer;
    private readonly Collider2D[] colliders;
    private readonly PresentationCadence<BoneVisualState> visualCadence = new();
    private uint authoredColliders;
    private int authoredLayer, authoredDamage;
    private bool authoredContact, authoredSimulated, authoredVisible, hasVisual;
    private ReplicaPresentation? presentation;
    private bool machineEnabled, fixedUpdateEnabled, crawlerEnabled, bounceEnabled, singEnabled, wasCrawling;
    private bool IsCircler => bounce != null;

    private BoneReplica(PlayMakerFSM machine, PlayMakerFixedUpdate fixedUpdate, Rigidbody2D body, DamageHero contact,
        Crawler? crawler, ObjectBounce? bounce, EnemySingDuration? sing, FsmBool? noTurn,
        tk2dSpriteAnimator animator, Renderer renderer, Collider2D[] colliders)
    {
        this.machine = machine;
        this.fixedUpdate = fixedUpdate;
        this.body = body;
        this.contact = contact;
        this.crawler = crawler;
        this.bounce = bounce;
        this.sing = sing;
        this.noTurn = noTurn;
        this.animator = animator;
        this.renderer = renderer;
        this.colliders = colliders;
    }

    internal static BoneReplica? Bind(string scene, HealthManager? health, Rigidbody2D? body)
    {
        if (scene != "Bone_03" || health == null || health.hasSpecialDeath || body == null) return null;
        bool goomba = health.name is "Bone Goomba Large" or "Bone Goomba Large (1)" or "Bone Goomba Large (2)";
        bool circler = health.name is "Bone Circler (1)" or "Bone Circler (2)" or "Bone Circler (3)" or "Bone Circler (4)" or "Bone Circler (5)";
        if ((!goomba && !circler) || !health.TryGetComponent(out PlayMakerFSM machine) || machine.FsmName != "Control" ||
            !health.TryGetComponent(out PlayMakerFixedUpdate fixedUpdate) || !health.TryGetComponent(out DamageHero contact) ||
            !health.TryGetComponent(out tk2dSpriteAnimator animator) || !health.TryGetComponent(out Renderer renderer)) return null;
        var colliders = health.GetComponents<Collider2D>();
        if (colliders.Length > 16) return null;
        foreach (var state in machine.FsmStates)
            if ((circler ? BoneRecoveryState.CirclerEntry(state.Name) : BoneRecoveryState.GoombaEntry(state.Name)) == null) return null;

        var sing = health.GetComponent<EnemySingDuration>();
        if (goomba && machine.FsmStates.Length == 22 && machine.Fsm.GetState("Start Walker") != null &&
            health.TryGetComponent(out Crawler crawler) && machine.FsmVariables.FindFsmBool("No Turn") is { } noTurn)
            return new BoneReplica(machine, fixedUpdate, body, contact, crawler, null, sing, noTurn, animator, renderer, colliders);
        if (circler && machine.FsmStates.Length == 15 && machine.Fsm.GetState("Chase Start") != null &&
            health.TryGetComponent(out ObjectBounce bounce) && machine.FsmVariables.FindFsmGameObject("Home")?.Value != null &&
            machine.FsmVariables.FindFsmGameObject("Self") != null && machine.FsmVariables.FindFsmVector3("Start Pos") != null)
            return new BoneReplica(machine, fixedUpdate, body, contact, null, bounce, sing, null, animator, renderer, colliders);
        return null;
    }

    internal BoneRecoveryState? Observe()
    {
        string? entry = IsCircler ? BoneRecoveryState.CirclerEntry(machine.ActiveStateName) : BoneRecoveryState.GoombaEntry(machine.ActiveStateName);
        if (entry == null) return null;
        return new BoneRecoveryState(entry, noTurn?.Value ?? false, body.gameObject.layer, (int)body.bodyType, contact.damageDealt);
    }

    internal bool TryDecode(string data, out BoneRecoveryState state) => BoneRecoveryState.TryDecode(data, IsCircler, out state);

    internal string CaptureVisual(float now, bool refresh)
    {
        if (refresh) visualCadence.Reset();
        if (!visualCadence.CanSample(now)) return "";
        var clip = animator.CurrentClip;
        var state = new BoneVisualState(clip?.name ?? "", ReplicaPresentation.PlaybackSerial(animator),
            clip == null ? 0 : Mathf.Max(0, animator.ClipTimeSeconds), Mathf.Max(0, animator.ClipFps),
            (int)(clip?.wrapMode ?? tk2dSpriteAnimationClip.WrapMode.Once), contact.damageDealt,
            body.gameObject.layer, ReadColliders(), (byte)((ReplicaPresentation.IsAnimatorAdvancing(animator) ? 1 : 0) | (animator.enabled ? 2 : 0) |
            (contact.enabled ? 4 : 0) | (body.simulated ? 8 : 0) | (renderer.enabled ? 16 : 0)));
        return visualCadence.ShouldSend(state, now) ? state.Encode() : "";
    }

    internal void ApplyVisual(string payload)
    {
        if (!BoneVisualState.TryDecode(payload, out var state)) return;
        hasVisual = true;
        body.gameObject.layer = state.Layer;
        if (body.simulated != state.Simulated) body.simulated = state.Simulated;
        WriteColliders(state.Colliders);
        contact.SetDamageAmount(state.Damage);
        if (contact.enabled != state.ContactEnabled) contact.enabled = state.ContactEnabled;
        if (renderer.enabled != state.Visible) renderer.enabled = state.Visible;
        presentation ??= ReplicaPresentation.For(body.transform);
        presentation.ApplyCompactAnimation(animator, state);
    }

    internal void SuppressContact(bool unconfirmed)
    {
        if (!unconfirmed && hasVisual) return;
        if (contact.enabled) contact.enabled = false;
        if (unconfirmed)
        {
            hasVisual = false;
            foreach (var collider in colliders) collider.enabled = false;
        }
        else WriteColliders(authoredColliders);
    }

    private uint ReadColliders()
    {
        uint result = 0;
        for (int i = 0; i < colliders.Length; i++)
        {
            if (colliders[i].enabled) result |= 1u << (2*i);
            if (colliders[i].isTrigger) result |= 2u << (2*i);
        }
        return result;
    }

    private void WriteColliders(uint mask)
    {
        for (int i = 0; i < colliders.Length; i++)
        {
            uint flags = mask >> (2*i);
            bool trigger = (flags & 2) != 0, enabled = (flags & 1) != 0;
            if (colliders[i].isTrigger != trigger) colliders[i].isTrigger = trigger;
            if (colliders[i].enabled != enabled) colliders[i].enabled = enabled;
        }
    }

    internal void Freeze()
    {
        authoredColliders = ReadColliders();
        authoredLayer = body.gameObject.layer;
        authoredDamage = contact.damageDealt;
        authoredContact = contact.enabled;
        authoredSimulated = body.simulated;
        authoredVisible = renderer.enabled;
        hasVisual = false;
        NativeBodyLease.Suspend(body);
        machineEnabled = Disable(machine);
        fixedUpdateEnabled = Disable(fixedUpdate);
        wasCrawling = crawler != null && crawler.IsCrawling;
        crawlerEnabled = Disable(crawler);
        bounceEnabled = Disable(bounce);
        singEnabled = Disable(sing);
    }

    private static bool Disable(Behaviour? behaviour)
    {
        if (behaviour == null || !behaviour.enabled) return false;
        behaviour.enabled = false;
        return true;
    }

    internal void Release(BoneRecoveryState? recovery, Vector2 velocity)
    {
        NativeBodyLease.Release(body);
        visualCadence.Reset();
        if (recovery == null || !hasVisual)
        {
            body.gameObject.layer = authoredLayer;
            body.simulated = authoredSimulated;
            contact.SetDamageAmount(authoredDamage);
            contact.enabled = authoredContact;
            renderer.enabled = authoredVisible;
            WriteColliders(authoredColliders);
        }
        if (crawler != null) crawler.enabled = crawlerEnabled;
        if (bounce != null) bounce.enabled = bounceEnabled;
        if (sing != null) sing.enabled = singEnabled;
        fixedUpdate.enabled = fixedUpdateEnabled;
        machine.enabled = machineEnabled;
        if (recovery is not { } state)
        {
            if (wasCrawling && crawler != null && !crawler.IsCrawling && crawler.isActiveAndEnabled) crawler.StartCrawling();
            return;
        }

        body.gameObject.layer = state.Layer;
        body.bodyType = (RigidbodyType2D)state.BodyType;
        body.linearVelocity = velocity;
        contact.SetDamageAmount(state.Damage);
        if (noTurn != null) noTurn.Value = state.NoTurn;
        if (IsCircler)
        {
            // The native Init also parents and snaps the body to Home. Restore
            // its stable variables directly so the replicated pose survives.
            var variables = machine.FsmVariables;
            variables.FindFsmGameObject("Self").Value = machine.gameObject;
            var home = variables.FindFsmGameObject("Home").Value;
            variables.FindFsmVector3("Start Pos").Value = home != null ? home.transform.position : machine.transform.position;
        }
        if (machine.isActiveAndEnabled) machine.Fsm.SetState(state.Entry);
    }
}
#endif
