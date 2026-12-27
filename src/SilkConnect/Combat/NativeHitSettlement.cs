#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using SilkConnect.Room;
using UnityEngine;
namespace SilkConnect.Combat;

// Native TakeDamage decides whether SilkGain is reached. The authority intercepts
// that exact call, and the attacker's own original HitInstance settles locally.
internal sealed class NativeHitSettlement
{
    [ThreadStatic] private static Scope? replay;
    [ThreadStatic] private static bool suppressPresentationVibration;
    [ThreadStatic] private static PreviewHit? preview;

    private sealed class PreviewHit : IDisposable
    {
        internal readonly HealthManager Target;
        internal readonly GameObject Source;
        internal readonly NativeHitSettlement Owner;
        internal readonly HitReceiptKey Receipt;
        private readonly PreviewHit? previous;

        internal PreviewHit(NativeHitSettlement owner, HitReceiptKey receipt, HealthManager target, GameObject source)
        {
            Owner = owner; Receipt = receipt; Target = target; Source = source; previous = preview; preview = this;
        }

        public void Dispose() => preview = previous;
    }

    internal static bool IsPreview(HealthManager target, HitInstance hit) =>
        preview is { } context && ReferenceEquals(context.Target, target) && ReferenceEquals(context.Source, hit.Source);

    internal bool Preview(CombatPacket? request, HealthManager target, HitInstance hit, out IDisposable? scope)
    {
        scope = null;
        if (request == null || hit.Source == null || IsPreview(target, hit)) return false;
        Remember(request, hit, target);
        room.SendCombat(request);
        scope = new PreviewHit(this, request.Receipt, target, hit.Source);
        if (TestRuntime.IsRoomTest)
            log($"[combat] hit.preview entity={request.Entity} sequence={request.AttackSequence}");
        return true;
    }
    private readonly RoomClient room;
    private readonly Action<string> log;
    private readonly HitReceiptWindow<PendingHit> pending = new();
    private readonly HitReceiptWindow<bool> previews = new();
    private readonly Dictionary<ulong, AttackSequenceWindow> presentations = new();
    private uint presentationSequence;
    private GameObject? impactSource;

    internal static void NotePreview()
    {
        if (preview is { } hit) hit.Owner.previews.Add(hit.Receipt, true);
    }

    internal void SendPresentation(CombatPacket packet, HealthManager target, HitInstance? impact, DeathCue death)
    {
        if (!room.IsConnected) return;
        var point = target.transform.position;
        if (impact is { } hit)
        {
            if (hit.Source == null) return;
            if (AttackFor(hit.Source) is { } original && original.Entity == packet.Entity &&
                original.EncounterId == packet.EncounterId && original.Lifecycle == packet.Lifecycle)
            {
                packet.Attacker = original.Attacker;
                packet.AttackerConnection = original.AttackerConnection;
                packet.AttackerVisit = original.AttackerVisit;
                packet.AttackSequence = original.AttackSequence;
            }
            point = hit.Source.transform.position;
            hit.Direction = hit.GetActualDirection(target.transform, (HitInstance.TargetType)0);
            hit.CircleDirection = hit.MoveDirection = false;
            packet.Direction = hit.Direction;
            packet.Damage = Mathf.RoundToInt(hit.DamageDealt * hit.Multiplier);
            packet.AttackType = (int)hit.AttackType;
            packet.SpecialType = (int)hit.SpecialType;
            packet.FirstHit = hit.IsFirstHit;
            packet.SilkGeneration = (byte)hit.SilkGeneration;
            packet.HitData = NativeHitMetadata.Capture(hit);
        }
        packet.X = point.x; packet.Y = point.y;
        packet.Revision = checked(++presentationSequence);
        packet.Facing = 1;
        if (packet.IsDeathEffect) death.Write(packet, target);
        room.SendCombat(packet);
        if (TestRuntime.IsRoomTest)
            log($"[combat] presentation.send kind={packet.Kind} entity={packet.Entity} epoch={packet.Epoch} serial={packet.Revision}");
    }

    internal bool AcceptPresentation(CombatPacket packet)
    {
        if (packet.Visit != visit || packet.PresentationPublisher == 0) return false;
        if (!presentations.TryGetValue(packet.PresentationPublisher, out var window))
            presentations.Add(packet.PresentationPublisher, window = new AttackSequenceWindow());
        return window.TryAccept(packet.Revision);
    }

    internal void PlayPresentation(CombatPacket packet, HealthManager target)
    {
        using var measurement = CombatTiming.Measure("NativeHitSettlement.PlayPresentation");
        if (target == null || !target.gameObject.activeInHierarchy) return;
        bool localImpact = packet.IsImpact && packet.AttackerVisit == visit &&
            room.TryGetLocalParticipant(out _, out var connection) && packet.AttackerConnection == connection;
        if (localImpact && previews.Take(packet.Receipt, out _)) return;

        bool previous = suppressPresentationVibration;
        suppressPresentationVibration |= !localImpact;
        try
        {
            if (packet.IsImpact)
            {
                if (impactSource == null) impactSource = new GameObject("SilkConnect impact source") { hideFlags = HideFlags.DontSave };
                impactSource.transform.position = new Vector3(packet.X, packet.Y, target.transform.position.z);
                NativeAttackerEffects.PlayImpact(target, Restore(packet, impactSource));
            }
            else
            {
                var position = new Vector2(packet.X, packet.Y);
                bool quest = packet.Kind == CombatKind.WorldDeathEffect && NativeDeathPresentation.PlayLocalQuestCorpse(target, position);
                if (quest && TestRuntime.IsRoomTest) log($"[combat] quest-corpse.local entity={packet.Entity} life={packet.Lifecycle}");
                var body = quest ? null : NativeDeathPresentation.PlayBody(target, packet);
                if (body == null)
                {
                    NativeDeathPresentation.Play(target, position, packet.FirstHit);
                }
                else if (TestRuntime.IsRoomTest && HeroController.instance != null)
                    HeroController.instance.StartCoroutine(TraceBody(body, packet.Entity, packet.EncounterId));
            }
            if (TestRuntime.IsRoomTest)
                log($"[combat] presentation.play kind={packet.Kind} entity={packet.Entity} epoch={packet.Epoch} serial={packet.Revision}");
        }
        catch (ArgumentException error) { log($"[combat] presentation skipped entity={packet.Entity} reason={error.Message}"); }
        finally { suppressPresentationVibration = previous; }
    }
    private System.Collections.IEnumerator TraceBody(GameObject body, ulong entity, ushort encounter)
    {
        var pieces = body.GetComponentsInChildren<Rigidbody2D>(true);
        string name = body.name;
        yield return null; // FlingChildrenOnStart detaches chunks in Start, after EmitCorpse returns.
        int flying = 0;
        foreach (var piece in pieces)
            if (piece != null && piece.gameObject != body && piece.gameObject.activeInHierarchy &&
                piece.bodyType == RigidbodyType2D.Dynamic && piece.linearVelocity.sqrMagnitude > .01f &&
                piece.TryGetComponent<Renderer>(out var renderer) && renderer.enabled) flying++;
        bool visible = body != null && body.activeInHierarchy && Array.Exists(body.GetComponentsInChildren<Renderer>(),
            mesh => mesh.enabled && (mesh is MeshRenderer || mesh is SpriteRenderer sprite && sprite.sprite != null));
        log($"[combat] corpse.frame encounter={encounter} entity={entity} body={name} renderer={visible} flying={flying}");
    }

    private readonly struct PendingHit
    {
        internal readonly HitInstance Hit;
        internal readonly HealthManager Target;
        internal readonly int AttackCount;
        internal PendingHit(HitInstance hit, HealthManager target)
        { Hit = hit; Target = target; AttackCount = HeroController.instance?.cState.attackCount ?? 0; }
    }
    private int visit;
    private uint sequence;
    internal uint NextSequence() => checked(++sequence);
    internal static HitInstance Restore(CombatPacket packet, GameObject source) => NativeHitMetadata.Restore(packet, source);

    internal static void ReplayEnemyHit(HealthManager target, CombatPacket packet, GameObject source)
    {
        using var measurement = CombatTiming.Measure("NativeHitSettlement.ReplayEnemyHit");
        HitInstance hit;
        using (CombatTiming.Measure("NativeHitSettlement.RestoreMetadata")) hit = Restore(packet, source);
        IHitResponder.Response response;
        using (CombatTiming.Measure("NativeHitSettlement.HealthManagerHit")) response = target.Hit(hit);
        if (response == IHitResponder.Response.DamageEnemy && target != null && !target.isDead &&
            hit.IsFirstHit && hit.NailImbuement != null)
        {
            // The native damage buffer runs this after Hit. Its shipped implementation
            // uses the target and hit arguments only, so the reverse patch needs no attack component.
            ApplyNailImbuement(null!, target, hit);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ApplyNailImbuement(DamageEnemies instance, HealthManager target, HitInstance hit) =>
        throw new InvalidOperationException("Native nail imbuement is not installed.");
    internal NativeHitSettlement(Harmony harmony, RoomClient room, Action<string> log)
    {
        this.room = room; this.log = log;
        harmony.Patch(AccessTools.Method(typeof(HeroController), nameof(HeroController.SilkGain), new[] { typeof(HitInstance) }),
            prefix: new HarmonyMethod(typeof(NativeHitSettlement), nameof(BeforeSilkGain)));
        harmony.Patch(AccessTools.Method(typeof(DamageEnemies), "IsNailAttackObject"),
            prefix: new HarmonyMethod(typeof(NativeHitSettlement), nameof(IsNailSource)));
        harmony.Patch(AccessTools.Method(typeof(HeroController), "NailHitEnemy"),
            prefix: new HarmonyMethod(typeof(NativeHitSettlement), nameof(BeforeNailHit)));
        Harmony.ReversePatch(AccessTools.DeclaredMethod(typeof(DamageEnemies), "DoEnemyDamageNailImbuement",
            new[] { typeof(HealthManager), typeof(HitInstance) }),
            new HarmonyMethod(typeof(NativeHitSettlement), nameof(ApplyNailImbuement)));
        var beforeVibration = new HarmonyMethod(typeof(NativeHitSettlement), nameof(BeforeVibration));
        harmony.Patch(AccessTools.Method(typeof(VibrationManager), nameof(VibrationManager.PlayVibrationClipOneShot),
            new[] { typeof(VibrationData), typeof(VibrationTarget?), typeof(bool), typeof(string), typeof(bool) }),
            prefix: beforeVibration);
        harmony.Patch(AccessTools.Method(typeof(VibrationManager), nameof(VibrationManager.PlayVibrationClipOneShot),
            new[] { typeof(VibrationEmission) }), prefix: beforeVibration);
        NativeAttackerEffects.Install(harmony);
        ClashPresentationSync.Install(harmony);
    }

    // Both the authority's remote hit and replica impact can start native haptics.
    // Returning no emission follows the game's own vibration-off path.
    private static bool BeforeVibration(ref VibrationEmission? __result)
    {
        if (replay == null && !suppressPresentationVibration) return true;
        __result = null;
        return false;
    }

    internal static SceneParticipant? RemoteAttacker => replay is { } scope ?
        new SceneParticipant(scope.Attack.Attacker, scope.Attack.AttackerConnection, scope.Attack.AttackerVisit) : null;
    internal static CombatPacket? AttackFor(GameObject source) => replay is { } scope && scope.Source == source ? scope.Attack : null;
    internal void BeginVisit(int next)
    {
        if (visit == next) return;
        Clear(); visit = next;
    }
    internal void Clear()
    {
        pending.Clear(); previews.Clear(); presentations.Clear(); visit = 0;
        if (impactSource != null) UnityEngine.Object.Destroy(impactSource);
        impactSource = null;
    }
    internal void Synchronize(bool world, ushort encounter, ulong epoch, ulong attempt = 0, ulong entity = 0, uint lifecycle = 0)
    {
        pending.Synchronize(world, encounter, epoch, attempt, entity, lifecycle);
        previews.Synchronize(world, encounter, epoch, attempt, entity, lifecycle);
    }
    internal bool Remember(CombatPacket packet, HitInstance hit, HealthManager target)
    {
        packet.AttackType = (int)hit.AttackType; packet.SpecialType = (int)hit.SpecialType;
        packet.FirstHit = hit.IsFirstHit; packet.SilkGeneration = (byte)hit.SilkGeneration;
        packet.HitData = NativeHitMetadata.Capture(hit);
        packet.NailSource = hit.Source != null && DamageEnemies.IsNailAttackObject(hit.Source);
        if (packet.Visit != visit || !room.TryGetLocalParticipant(out _, out var connection)) return false;
        packet.AttackerConnection = connection; packet.AttackerVisit = visit;
        // Bound storage to the active visit. Never grant an attack whose original
        // native hit is no longer retained.
        return pending.Add(packet.Receipt, new PendingHit(hit, target));
    }
    internal void ForgetUnsent(CombatPacket packet) => pending.Take(packet.Receipt, out _);
    internal void Receive(CombatPacket packet)
    {
        if (packet.AttackerVisit != visit || !room.TryGetLocalParticipant(out _, out var connection) ||
            packet.AttackerConnection != connection || !pending.Take(packet.Receipt, out var original)) return;
        var hit = original.Hit;
        if (HeroController.instance is not { } hero) return;
        int currentAttack = hero.cState.attackCount;
        try
        {
            hero.cState.attackCount = original.AttackCount;
            if (packet.NailAllowed && original.Target != null) hero.NailHitEnemy(original.Target, hit);
            if (packet.ReaperAllowed && original.Target != null) NativeAttackerEffects.Reaper(original.Target, hit);
        }
        finally { hero.cState.attackCount = currentAttack; }
        if (!packet.SilkAllowed) return;
        // AddSilk applies this save's crest, equipment and capacity as in a native hit.
        hero.SilkGain(hit);
        log($"[combat] silk.receipt encounter={packet.EncounterId} epoch={packet.Epoch} attempt={packet.Attempt} entity={packet.Entity} lifecycle={packet.Lifecycle} connection={connection} visit={visit} sequence={packet.AttackSequence} mode={hit.SilkGeneration} first={hit.IsFirstHit}");
    }
    internal Scope Replay(CombatPacket packet, GameObject source) => new Scope(this, packet, source);
    private static bool IsNailSource(GameObject __0, ref bool __result)
    {
        if (replay is not { } scope || __0 != scope.Source) return true;
        __result = scope.Attack.NailSource; return false;
    }
    private static bool BeforeNailHit(HealthManager __0, HitInstance __1)
    {
        if (replay is not { } scope || __1.Source != scope.Source) return true;
        scope.Nail = true; return false;
    }
    internal static string CrestId(PlayerData data)
    {
        if (replay is not { } scope) return data.CurrentCrestID;
        scope.Reaper = true; return "";
    }
    private static bool BeforeSilkGain(HitInstance __0)
    {
        if (replay is not { } scope || __0.Source != scope.Source) return true;
        scope.Silk |= __0.SilkGeneration == HitSilkGeneration.Full ||
            __0.SilkGeneration == HitSilkGeneration.FirstHit && __0.IsFirstHit;
        return false;
    }
    internal sealed class Scope : IDisposable
    {
        private readonly NativeHitSettlement owner;
        internal readonly CombatPacket Attack;
        internal readonly GameObject Source;
        private readonly Scope? previous;
        internal bool Silk, Nail, Reaper;
        private bool completed;
        internal void Complete() => completed = true;
        internal Scope(NativeHitSettlement owner, CombatPacket attack, GameObject source)
        {
            this.owner = owner; Attack = attack; Source = source; previous = replay; replay = this;
        }
        public void Dispose()
        {
            if (!ReferenceEquals(replay, this)) return;
            replay = previous;
            if (!completed) return;
            owner.room.SendCombat(new CombatPacket
            {
                Kind = Attack.IsWorld ? CombatKind.WorldHitResult : Attack.IsEncounter ? CombatKind.EncounterHitResult : CombatKind.HitResult,
                Visit = Attack.Visit, Epoch = Attack.Epoch, Attempt = Attack.Attempt, EncounterId = Attack.EncounterId,
                Entity = Attack.Entity, Lifecycle = Attack.Lifecycle, Attacker = Attack.Attacker,
                AttackerConnection = Attack.AttackerConnection, AttackerVisit = Attack.AttackerVisit,
                AttackSequence = Attack.AttackSequence, SilkAllowed = Silk, NailAllowed = Nail, ReaperAllowed = Reaper
            });
        }
    }
}
#endif
