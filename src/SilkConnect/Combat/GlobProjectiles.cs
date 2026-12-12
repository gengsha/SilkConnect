#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HutongGames.PlayMaker.Actions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SilkConnect.Combat;

internal sealed class GlobProjectiles
{
    private static GlobProjectiles? instance;
    private static readonly bool IsProbe = TestRuntime.IsRoomTest;
    private readonly Action<CombatPacket> send;
    private readonly Action<string> log;
    private readonly Dictionary<uint, Shot> shots = new();
    private readonly List<uint> expired = new();
    private readonly List<GameObject> borrowed = new();
    private FlingObjectsFromGlobalPool? fling;
    private bool capturing;
    private bool authority;
    private bool receiving;
    private int visit;
    private ulong epoch;
    private uint sequence;
    private float nextPose;
    private ProjectileOrder order = new();
    private CombatPacket? probeLaunch;
    private bool probeContactNext;
    private bool probeTrajectory;
    private bool probeHoldNext;
    private readonly ConditionalWeakTable<HeroBox, Shot> bufferedDamage = new();

    private sealed class Shot
    {
        internal readonly GameObject Object;
        internal readonly Collider2D Collider;
        internal float Deadline;
        internal bool ImpactReported;
        internal bool Retired;
        internal bool PhysicsContactReported;
        internal uint Pose;

        internal Shot(GameObject item, Collider2D collider)
        {
            Object = item;
            Collider = collider;
            Deadline = Time.unscaledTime + 6f;
        }
    }

    internal GlobProjectiles(Harmony harmony, Action<CombatPacket> send, Action<string> log)
    {
        this.send = send;
        this.log = log;
        var pool = typeof(ObjectPoolExtensions);
        harmony.Patch(AccessTools.Method(typeof(FlingObjectsFromGlobalPool), nameof(FlingObjectsFromGlobalPool.OnEnter)),
            prefix: new HarmonyMethod(typeof(GlobProjectiles), nameof(BeforeFling)),
            finalizer: new HarmonyMethod(typeof(GlobProjectiles), nameof(AfterFling)));
        harmony.Patch(AccessTools.Method(pool, nameof(ObjectPoolExtensions.Spawn),
                new[] { typeof(GameObject), typeof(Vector3), typeof(Quaternion) }),
            postfix: new HarmonyMethod(typeof(GlobProjectiles), nameof(AfterBorrow)));
        harmony.Patch(AccessTools.Method(typeof(ObjectPool), nameof(ObjectPool.Recycle), new[] { typeof(GameObject) }),
            prefix: new HarmonyMethod(typeof(GlobProjectiles), nameof(BeforeRecycle)));
        harmony.Patch(AccessTools.Method(typeof(HeroBox), nameof(HeroBox.TakeDamageFromDamager)),
            postfix: new HarmonyMethod(typeof(GlobProjectiles), nameof(ObserveBufferedDamage)));
        harmony.Patch(AccessTools.Method(typeof(HeroBox), "ApplyBufferedHit"),
            prefix: new HarmonyMethod(typeof(GlobProjectiles), nameof(BeforeApplyBufferedDamage)));
        if (IsProbe)
        {
            harmony.Patch(AccessTools.Method(typeof(HeroController), nameof(HeroController.TakeDamage)),
                prefix: new HarmonyMethod(typeof(GlobProjectiles), nameof(ProbeBeforeHeroDamage)),
                postfix: new HarmonyMethod(typeof(GlobProjectiles), nameof(ProbeAfterHeroDamage)));
            var traceContact = new HarmonyMethod(typeof(GlobProjectiles), nameof(ProbePhysicsContact));
            harmony.Patch(AccessTools.Method(typeof(HeroBox), "OnTriggerEnter2D"), prefix: traceContact);
            harmony.Patch(AccessTools.Method(typeof(HeroBox), "OnTriggerStay2D"), prefix: traceContact);
        }
        instance = this;
    }

    internal void Bind(PlayMakerFSM control, int currentVisit)
    {
        fling = control.Fsm.GetState("Spit")?.Actions.OfType<FlingObjectsFromGlobalPool>().SingleOrDefault();
        if (fling?.gameObject?.Value is not { } prefab || prefab == null || prefab.scene.IsValid() ||
            prefab.name != CombatCatalog.GlobPrefab || prefab.GetComponent<EnemyBullet>() == null ||
            prefab.GetComponent<DamageHero>()?.damageDealt != 1)
            fling = null;
        visit = currentVisit;
        if (fling != null) Trace($"bound visit={visit}");
    }

    internal void Begin(ulong currentEpoch)
    {
        Clear("epoch");
        epoch = currentEpoch;
        receiving = true;
        authority = false;
        probeContactNext = false;
        sequence = 0;
        order = new ProjectileOrder();
    }

    internal void EnableAuthority() => authority = true;

    internal static bool OwnsSpawn(GameObject item) => instance is { } current &&
        (current.capturing && current.fling?.gameObject.Value is { } prefab && item.name == prefab.name + "(Clone)" ||
         current.shots.Values.Any(shot => shot.Object == item));

    internal void Reset()
    {
        Clear("visit");
        fling = null;
        probeContactNext = false;
        authority = false;
        epoch = 0;
        visit = 0;
    }

    internal void Clear(string reason)
    {
        authority = false;
        receiving = false;
        probeHoldNext = false;
        foreach (var id in shots.Keys.ToArray()) Remove(id, reason, recycle: true, notify: false);
    }

    private static bool BeforeFling(FlingObjectsFromGlobalPool __instance, out bool __state)
    {
        __state = false;
        if (instance is not { } current || !ReferenceEquals(current.fling, __instance)) return true;
        if (!current.authority || current.capturing) return false;
        current.capturing = __state = true;
        return true;
    }

    private static Exception? AfterFling(bool __state, Exception? __exception)
    {
        if (!__state || instance is not { } current) return __exception;
        current.capturing = false;
        try
        {
            foreach (var item in current.borrowed)
                if (__exception == null && current.authority) current.Publish(item);
                else if (item != null && ObjectPool.IsSpawned(item)) ObjectPool.Recycle(item);
        }
        finally { current.borrowed.Clear(); }
        return __exception;
    }

    private static void AfterBorrow(GameObject __0, GameObject __result)
    {
        if (instance is { capturing: true } current && __0 == current.fling?.gameObject.Value && __result != null)
            current.borrowed.Add(__result);
    }

    private static void BeforeRecycle(GameObject __0)
    {
        if (instance is not { } current || current.shots.Count == 0) return;
        uint id = 0;
        foreach (var pair in current.shots)
        {
            if (pair.Value.Object != __0) continue;
            id = pair.Key;
            break;
        }
        if (id != 0) current.Remove(id, "pool", recycle: false, notify: true);
    }

    private void Publish(GameObject item)
    {
        if (item == null || !item.activeInHierarchy || !ObjectPool.IsSpawned(item) ||
            !item.TryGetComponent<Rigidbody2D>(out var body) || !item.TryGetComponent<Collider2D>(out var collider)) return;
        if (sequence == uint.MaxValue || shots.Count >= 32)
        {
            ObjectPool.Recycle(item);
            return;
        }
        uint id = ++sequence;
        shots.Add(id, new Shot(item, collider));
        var packet = Create(CombatKind.ProjectileLaunch, id);
        packet.X = body.position.x;
        packet.Y = body.position.y;
        packet.VelocityX = body.linearVelocity.x;
        packet.VelocityY = body.linearVelocity.y;
        if (IsProbe) probeLaunch = packet;
        HoldProbeShot(body, id);
        Trace($"launch role=authority visit={visit} epoch={epoch} shot={id} instance={item.GetInstanceID()}");
        send(packet);
    }

    internal void Receive(CombatPacket packet)
    {
        if (!receiving || authority || packet.Epoch != epoch || epoch == 0 || packet.Entity != CombatCatalog.Collector || fling == null) return;
        if (packet.Kind == CombatKind.ProjectilePose)
        {
            if (!order.TryPose(packet.Revision, packet.AttackSequence) || !shots.TryGetValue(packet.Revision, out var live) || live.Object == null) return;
            ReplicaMotion.For(live.Object.transform).Push(new Vector3(packet.X, packet.Y, live.Object.transform.position.z));
            ReplicaPresentation.For(live.Object.transform).Apply(packet.Presentation);
            return;
        }
        bool retired = packet.Kind == CombatKind.ProjectileRetire;
        if (!order.TryApply(packet.Revision, retired)) return;
        if (retired)
        {
            Remove(packet.Revision, "remote", recycle: true, notify: false);
            return;
        }
        if (shots.Count >= 32 || fling.gameObject.Value == null) return;
        var item = ObjectPoolExtensions.Spawn(fling.gameObject.Value, new Vector3(packet.X, packet.Y, 0f), Quaternion.identity);
        if (item != null && item.TryGetComponent<Rigidbody2D>(out var body) && item.TryGetComponent<Collider2D>(out var collider))
        {
            body.linearVelocity = new Vector2(packet.VelocityX, packet.VelocityY);
            shots.Add(packet.Revision, new Shot(item, collider));
            ReplicaMotion.For(item.transform).Push(item.transform.position, true);
            HoldProbeShot(body, packet.Revision);
            Trace($"launch role=replica visit={visit} epoch={epoch} shot={packet.Revision} instance={item.GetInstanceID()}");
            if (probeContactNext && HeroController.instance is { } hero)
            {
                probeContactNext = false;
                if (probeTrajectory) PlaceHeroInTrajectory(hero, body, collider, packet.Revision);
                else AimProbeContact(hero, item, body, collider, packet.Revision);
            }
            NativeBodyLease.Suspend(body);
        }
        else if (item != null && ObjectPool.IsSpawned(item)) ObjectPool.Recycle(item);
    }

    internal void Tick()
    {
        if (shots.Count == 0) return;
        bool sample = authority && Time.unscaledTime >= nextPose;
        if (sample) nextPose = Time.unscaledTime + .05f;
        foreach (var pair in shots)
        {
            var shot = pair.Value;
            if (shot.Object == null || !shot.Object.activeInHierarchy || Time.unscaledTime >= shot.Deadline)
                expired.Add(pair.Key);
            else if (sample && !shot.ImpactReported && shot.Collider.enabled && shot.Object.TryGetComponent<Rigidbody2D>(out var body))
            {
                var pose = Create(CombatKind.ProjectilePose, pair.Key); pose.AttackSequence = ++shot.Pose;
                pose.X = body.position.x; pose.Y = body.position.y; pose.VelocityX = body.linearVelocity.x; pose.VelocityY = body.linearVelocity.y; pose.Facing = 1;
                pose.Presentation = ReplicaPresentation.For(shot.Object.transform).Capture(); send(pose);
            }
            else if (!shot.Collider.enabled && authority && !shot.ImpactReported)
            {
                // Keep the native impact animation and recycling coroutine.
                shot.ImpactReported = true;
                send(Create(CombatKind.ProjectileRetire, pair.Key));
            }
        }
        foreach (uint id in expired) Remove(id, "expired", recycle: true, notify: true);
        expired.Clear();
    }

    private void Remove(uint id, string reason, bool recycle, bool notify)
    {
        if (!shots.Remove(id, out var shot)) return;
        shot.Retired = true;
        if (notify && authority && !shot.ImpactReported) send(Create(CombatKind.ProjectileRetire, id));
        if (shot.Object != null)
        {
            ReplicaMotion.Release(shot.Object.transform); shot.Object.GetComponent<ReplicaPresentation>()?.Release();
            if (shot.Object.TryGetComponent<Rigidbody2D>(out var released)) NativeBodyLease.Release(released);
            int instanceId = shot.Object.GetInstanceID();
            bool hadHitbox = shot.Collider.enabled && shot.Object.activeInHierarchy;
            if (recycle && ObjectPool.IsSpawned(shot.Object)) ObjectPool.Recycle(shot.Object);
            Trace($"retire visit={visit} epoch={epoch} shot={id} instance={instanceId} reason={reason} hadHitbox={hadHitbox} active={shot.Object.activeInHierarchy} hitbox={shot.Collider.enabled && shot.Object.activeInHierarchy}");
        }
    }

    private CombatPacket Create(CombatKind kind, uint id) => new()
    {
        Kind = kind, Visit = visit, Epoch = epoch, Entity = CombatCatalog.Collector, Revision = id
    };

    private void Trace(string message)
    {
        if (IsProbe) log($"[projectile] {message}");
    }

    internal bool ProbeTraffic(string scenario)
    {
        if (!IsProbe || probeLaunch is not { } launch) return false;
        if (scenario is "stale-epoch" or "stale-visit" && launch.Epoch < epoch && launch.Visit != visit)
        {
            var stale = Create(CombatKind.ProjectileLaunch, launch.Revision);
            if (scenario == "stale-epoch") stale.Epoch = launch.Epoch;
            else stale.Visit = launch.Visit;
            stale.X = launch.X;
            stale.Y = launch.Y;
            send(stale);
            return true;
        }
        if (!authority || launch.Epoch != epoch) return false;
        switch (scenario)
        {
            case "repeat":
                send(launch);
                return true;
            case "retire-first":
                uint id = ++sequence;
                send(Create(CombatKind.ProjectileRetire, id));
                var late = Create(CombatKind.ProjectileLaunch, id);
                late.X = launch.X;
                late.Y = launch.Y;
                send(late);
                return true;
            default:
                return false;
        }
    }

    internal bool ProbeContact(bool trajectory)
    {
        if (!IsProbe || authority || epoch == 0 || fling == null) return false;
        probeContactNext = true;
        probeTrajectory = trajectory;
        return true;
    }

    private void PlaceHeroInTrajectory(HeroController hero, Rigidbody2D body, Collider2D collider, uint id)
    {
        var receiver = hero.heroBox;
        if (receiver == null || !receiver.TryGetComponent<BoxCollider2D>(out var heroCollider)) return;
        receiver.HeroBoxNormal();
        Physics2D.SyncTransforms();
        Vector2 velocity = body.linearVelocity;
        Vector2 target = (Vector2)collider.bounds.center + velocity.normalized * 1.25f;
        hero.transform.position += (Vector3)(target - (Vector2)heroCollider.bounds.center);
        if (hero.TryGetComponent<Rigidbody2D>(out var heroBody)) heroBody.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        Trace($"probe.trajectory shot={id} overlap={heroCollider.Distance(collider).isOverlapped} origin={body.position} target={target} velocity={velocity} " +
              $"boxInactive={HeroBox.Inactive} canTake={hero.CanTakeDamage()}");
    }

    private static void ProbePhysicsContact(Collider2D __0)
    {
        if (instance is not { receiving: true, authority: false, probeTrajectory: true } current) return;
        foreach (var shot in current.shots)
        {
            if (shot.Value.Collider != __0 || shot.Value.PhysicsContactReported) continue;
            shot.Value.PhysicsContactReported = true;
            current.Trace($"probe.physics shot={shot.Key}");
            break;
        }
    }

    private void AimProbeContact(HeroController hero, GameObject item, Rigidbody2D body, Collider2D collider, uint id)
    {
        var receiver = hero.heroBox;
        if (receiver == null || !receiver.TryGetComponent<BoxCollider2D>(out var heroCollider)) return;
        receiver.HeroBoxNormal();
        Physics2D.SyncTransforms();
        Vector2 offset = (Vector2)collider.bounds.center - body.position;
        Vector2 center = heroCollider.bounds.center;
        body.position = center - offset;
        item.transform.position = new Vector3(body.position.x, body.position.y, item.transform.position.z);
        body.linearVelocity = Vector2.zero;
        Physics2D.SyncTransforms();
        bool overlap = heroCollider.Distance(collider).isOverlapped;
        Trace($"probe.contact shot={id} overlap={overlap} " +
              $"boxInactive={HeroBox.Inactive} layerIgnored={Physics2D.GetIgnoreLayerCollision(heroCollider.gameObject.layer, collider.gameObject.layer)} " +
              $"canTake={hero.CanTakeDamage()} heroEnabled={heroCollider.enabled} bulletEnabled={collider.enabled}");
        if (overlap && !HeroBox.Inactive) receiver.CheckForDamage(item);
    }

    internal bool ProbeHold()
    {
        if (!IsProbe || !receiving || fling == null) return false;
        probeHoldNext = true;
        return true;
    }

    private void HoldProbeShot(Rigidbody2D body, uint id)
    {
        if (!probeHoldNext) return;
        probeHoldNext = false;
        // Hold the borrowed collider in empty air for this visit transition.
        shots[id].Deadline = Time.unscaledTime + 30f;
        var original = body.constraints;
        body.linearVelocity = Vector2.zero;
        body.position = new Vector2(110f, 70f);
        body.transform.position = new Vector3(110f, 70f, body.transform.position.z);
        body.constraints = RigidbodyConstraints2D.FreezeAll;
        Physics2D.SyncTransforms();
        RecycleResetHandler.Add(body.gameObject, () => body.constraints = original);
    }

    private static void ObserveBufferedDamage(HeroBox __instance, GameObject __1, bool ___isHitBuffered,
        GameObject ___lastDamagingObject)
    {
        if (instance is not { } current || !___isHitBuffered || ___lastDamagingObject != __1) return;
        current.bufferedDamage.Remove(__instance);
        foreach (var shot in current.shots.Values)
        {
            if (shot.Object != __1) continue;
            current.bufferedDamage.Add(__instance, shot);
            break;
        }
    }

    private static bool BeforeApplyBufferedDamage(HeroBox __instance, ref GameObject? ___lastDamagingObject,
        ref DamageHero? ___lastDamageHero, ref bool ___isHitBuffered)
    {
        if (instance is not { } current || !current.bufferedDamage.TryGetValue(__instance, out var shot)) return true;
        current.bufferedDamage.Remove(__instance);
        if (!shot.Retired || ___lastDamagingObject != shot.Object) return true;
        // The native box can defer settlement until after this object was put
        // back in a global pool. The buffered hit belongs to its former loan.
        ___lastDamagingObject = null;
        ___lastDamageHero = null;
        ___isHitBuffered = false;
        current.Trace("buffered.damage.discarded");
        return false;
    }

    private static void ProbeBeforeHeroDamage(GameObject __0, out (uint Id, int Hp) __state)
    {
        __state = default;
        if (__0 == null || instance is not { } current) return;
        foreach (var shot in current.shots)
        {
            if (shot.Value.Object != __0) continue;
            __state = (shot.Key, PlayerData.instance.health);
            break;
        }
    }

    private static void ProbeAfterHeroDamage((uint Id, int Hp) __state)
    {
        if (__state.Id != 0 && instance is { } current)
            current.Trace($"hero.damage visit={current.visit} epoch={current.epoch} shot={__state.Id} hpBefore={__state.Hp} hpAfter={PlayerData.instance.health}");
    }

    internal JObject ProbeState() => new()
    {
        ["epoch"] = epoch,
        ["authority"] = authority,
        ["hp"] = PlayerData.instance.health,
        ["bound"] = fling != null,
        ["shots"] = new JArray(shots.Select(pair => new JObject
        {
            ["id"] = pair.Key,
            ["instance"] = pair.Value.Object.GetInstanceID(),
            ["active"] = pair.Value.Object.activeInHierarchy,
            ["hitbox"] = pair.Value.Collider.enabled && pair.Value.Object.activeInHierarchy,
            ["x"] = pair.Value.Object.transform.position.x,
            ["y"] = pair.Value.Object.transform.position.y
        }))
    };
}
#endif
