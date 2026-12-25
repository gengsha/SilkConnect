#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using HutongGames.PlayMaker.Actions;
using SilkConnect.Api;
using SilkConnect.Room;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

internal sealed class CombatRuntime
{
    private static CombatRuntime? active;
    private static readonly Action<HealthManager, bool> SetJournalAward = AccessTools.MethodDelegate<Action<HealthManager, bool>>(
        AccessTools.PropertySetter(typeof(HealthManager), nameof(HealthManager.WillAwardJournalKill)));
    private static readonly System.Reflection.FieldInfo MotherBattleStarted = AccessTools.Field(typeof(BattleScene), "started");
    private static readonly System.Reflection.FieldInfo MotherBattleGates = AccessTools.Field(typeof(BattleScene), "gates");
    private readonly RoomClient room;
    private readonly Action<string> log;
    private readonly Harmony harmony = new("org.silkconnect.combat");
    private readonly GlobProjectiles projectiles;
    private readonly NativeHitSettlement settlement;
    private readonly EncounterRuntime encounter;
    private readonly WorldCombat world;
    private readonly BarnacleGrab barnacle = new();
    private WorldAuxRuntime? auxiliary;
    private HealthManager? enemy;
    private PlayMakerFSM? cocoon;
    private PlayMakerFSM? motherControl;
    private BattleScene? motherBattle;
    private Collider2D[] motherGateColliders = Array.Empty<Collider2D>();
    private bool motherOpened;
    private bool motherFinished;
    private bool motherLateObserved;
    private bool reportedMotherDefeat;
    private EnemyState? pendingMotherState;
    private bool IsMother => entity == CombatCatalog.Mother;
    private ulong entity;
    private EnemyLife Life => timeline.State.Life;
    private bool IsCollector => entity == CombatCatalog.Collector;
    private bool IsGloomfly => entity == CombatCatalog.Gloomfly;
    private Crawler? crawler;
    private Rigidbody2D? body;
    private RigidbodyType2D originalBodyType;
    private bool crawlerEnabled;
    private bool aiPaused;
    private float nextPose;
    private uint? poseAudience;
    private uint poseRevision;
    private Vector2 replicaVelocity;
    private PlayMakerFSM[] pausedMachines = Array.Empty<PlayMakerFSM>();
    private readonly HashSet<HutongGames.PlayMaker.Fsm> pausedMotherMachines = new();
    private int visit;
    private int presentationVisit;
    private CombatReplicaTimeline timeline = new();
    private readonly ClashPresentationSync clashes = new();
    private readonly Dictionary<(ulong Connection, int Visit), AttackSequenceWindow> forwardedHits = new();
    private ulong Epoch => timeline.Epoch;
    private uint Revision => timeline.State.Revision;
    private uint attackSequence;
    private bool pendingAuthority;
    private bool sentMotherReady;
    private bool authority;
    private bool replaying;
    private GameObject? forwardedHitSource;
    private (ushort Player, DamageFrom Hit)? remoteDamage;

    internal CombatRuntime(RoomClient room, Action<string> log)
    {
        this.room = room;
        this.log = log;
        try
        {
            SsmpDatagramFraming.Install(harmony);
            harmony.Patch(AccessTools.Method(typeof(HealthManager), nameof(HealthManager.Hit), new[] { typeof(HitInstance) }),
                prefix: new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeHit)),
                finalizer: new HarmonyMethod(typeof(CombatRuntime), nameof(FinishHit)));
            harmony.Patch(AccessTools.Method(typeof(HealthManager), "TakeDamage", new[] { typeof(HitInstance) }),
                prefix: new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeDamage)),
                postfix: new HarmonyMethod(typeof(CombatRuntime), nameof(AfterDamage)),
                transpiler: new HarmonyMethod(typeof(NativeDamageCapture), nameof(NativeDamageCapture.Transpile)),
                finalizer: new HarmonyMethod(typeof(CombatRuntime), nameof(FinishDamage)), ilmanipulator: null);
            var extraDamage = new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeExtraDamage)) { priority = Priority.First };
            var publishExtraDamage = new HarmonyMethod(typeof(CombatRuntime), nameof(AfterExtraDamage));
            harmony.Patch(AccessTools.Method(typeof(HealthManager), nameof(HealthManager.ApplyExtraDamage), new[] { typeof(int) }),
                prefix: extraDamage, postfix: publishExtraDamage);
            harmony.Patch(AccessTools.Method(typeof(HealthManager), nameof(HealthManager.ApplyExtraDamage), new[] { typeof(HitInstance) }),
                prefix: extraDamage, postfix: publishExtraDamage);
            harmony.Patch(AccessTools.Method(typeof(CheckAlertRangeByName), "Apply"),
                prefix: new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeCocoonAlert)));
            // Disabling PlayMakerFSM calls Fsm.Stop and restarts Mother in
            // Return Ready on re-enable. Suspend runtime dispatch in place.
            var fsmType = typeof(HutongGames.PlayMaker.Fsm);
            var suspend = new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeMotherFsmDispatch));
            foreach (string method in new[] { "Update", "FixedUpdate", "LateUpdate" })
                harmony.Patch(AccessTools.Method(fsmType, method, Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeFsmUpdate)));
            harmony.Patch(AccessTools.Method(fsmType, "ProcessEvent", new[] { typeof(HutongGames.PlayMaker.FsmEvent), typeof(HutongGames.PlayMaker.FsmEventData) }),
                prefix: new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeFsmUpdate)));
            var transition = AccessTools.Method(fsmType, "Event", new[] { typeof(HutongGames.PlayMaker.FsmEvent) });
            harmony.Patch(transition, prefix: suspend);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(DamageEnemies), "DoEnemyDamageNailImbuement",
                new[] { typeof(HealthManager), typeof(HitInstance) }),
                prefix: new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeNailImbuement)));
            var remoteDamageGate = new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeRemoteDamageEnemies)) { priority = Priority.First };
            var remoteDamageColliderGate = new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeRemoteDamageCollider)) { priority = Priority.First };
            harmony.Patch(AccessTools.DeclaredMethod(typeof(DamageEnemies), "OnTriggerEnter2D",
                new[] { typeof(Collider2D) }), prefix: remoteDamageColliderGate);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(DamageEnemies), "OnCollisionEnter2D",
                new[] { typeof(Collision2D) }), prefix: remoteDamageColliderGate);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(DamageEnemies), nameof(DamageEnemies.DoDamage),
                new[] { typeof(Collider2D), typeof(bool) }), prefix: remoteDamageGate);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(DamageEnemies), nameof(DamageEnemies.DoDamage),
                new[] { typeof(GameObject), typeof(bool) }), prefix: remoteDamageGate);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(HitTaker), nameof(HitTaker.Hit),
                new[] { typeof(GameObject), typeof(HitInstance), typeof(int), typeof(HashSet<IHitResponder>) }),
                prefix: new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeRemoteHitTaker)) { priority = Priority.First });
            if (AccessTools.DeclaredMethod(typeof(HitResponse), nameof(HitResponse.Hit), new[] { typeof(HitInstance) }) is { } hitResponseHit)
                harmony.Patch(hitResponseHit,
                    prefix: new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeHitResponseHit)) { priority = Priority.First });
            InstallSsmpRemoteEffectIsolation(harmony, log);
            var remoteTriggerGate = new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeLocalTriggerCollider)) { priority = Priority.First };
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TriggerEvent), "OnTriggerEnter2D", new[] { typeof(Collider2D) }), prefix: remoteTriggerGate);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TriggerEvent), "OnTriggerExit2D", new[] { typeof(Collider2D) }), prefix: remoteTriggerGate);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TrackTriggerObjects), "IsIgnored", new[] { typeof(GameObject) }),
                prefix: new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeTrackTriggerIsIgnored)) { priority = Priority.First });
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TrackTriggerObjects), "OnTriggerExit2D", new[] { typeof(Collider2D) }), prefix: remoteTriggerGate);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Remasker), "OnTriggerEnter2D", new[] { typeof(Collider2D) }), prefix: remoteTriggerGate);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Remasker), "OnTriggerExit2D", new[] { typeof(Collider2D) }), prefix: remoteTriggerGate);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(DarknessRegion), nameof(DarknessRegion.SetDarknessLevel), new[] { typeof(int) }),
                prefix: new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeSetDarknessLevel)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(HealthManager), "ApplyTagDamage"), prefix: extraDamage);
            settlement = new NativeHitSettlement(harmony, room, log);
            NativeDeathPresentation.Install(harmony);
            NativeBodyLease.Install(harmony);
            ReplicaPresentation.Install(harmony);
            SilkConnect.Visuals.RemoteAvatarLifecycle.Install(log);
            PlayerMotion.Install(harmony);
            RapidAttackIsolation.Install(harmony);
            harmony.Patch(AccessTools.DeclaredMethod(typeof(CallMethodProper), nameof(CallMethodProper.OnEnter)),
                prefix: new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeBarnacleChomp)));
            projectiles = new GlobProjectiles(harmony, room.SendCombat, log);
            encounter = new EncounterRuntime(harmony, room, log, settlement);
            world = new WorldCombat(harmony, room, settlement, IsReserved, log, encounter);
            auxiliary = new WorldAuxRuntime(room, harmony, log);
            active = this;
        }
        catch
        {
            harmony.UnpatchSelf();
            throw;
        }
    }

    internal void PrewarmNativeCombat(Action<string> logger) => world.PrewarmNativeTypes(logger);

    internal void Sample(int currentVisit, string scene)
    {
        // Unity changes its active scene before the scene-visit observer commits
        // the next visit. Never bind the new actors into the outgoing ledger.
        if (SceneManager.GetActiveScene().name != scene) return;
        CombatTiming.BeginVisit(currentVisit);
        using var measurement = CombatTiming.MeasureSyncFrame("CombatRuntime.Sample", TestRuntime.IsRoomTest ? Time.frameCount : -1);
        settlement.BeginVisit(currentVisit);
        presentationVisit = currentVisit;
        encounter.Sample(currentVisit, scene);
        world.Sample(currentVisit, scene);
        ulong sceneEntity = CombatCatalog.Entity(scene);
        if (visit == currentVisit && sceneEntity != 0 && entity == sceneEntity) return;
        ResetSingleEnemy();
        if (sceneEntity == 0 || !room.IsConnected) return;
        var roots = SceneManager.GetActiveScene().GetRootGameObjects();
        if (sceneEntity == CombatCatalog.Gloomfly)
        {
            cocoon = roots.SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
                .SingleOrDefault(machine => machine.FsmName == "Control" &&
                    TransformPath.PathOf(machine.transform) == CombatCatalog.CocoonPath);
            if (cocoon == null) return;
            enemy = FindGloomfly();
        }
        else
        {
            string path = sceneEntity switch
            {
                CombatCatalog.Mother => CombatCatalog.MotherPath,
                CombatCatalog.Collector => CombatCatalog.CollectorPath,
                _ => CombatCatalog.CrawlerPath
            };
            enemy = roots.SelectMany(root => root.GetComponentsInChildren<HealthManager>(true))
                .SingleOrDefault(candidate => TransformPath.PathOf(candidate.transform) == path);
        }
        if (sceneEntity != CombatCatalog.Gloomfly &&
            (enemy == null || enemy.isDead || enemy.hp < 1 || sceneEntity == CombatCatalog.Crawler && enemy.hasSpecialDeath)) return;
        visit = currentVisit;
        entity = sceneEntity;
        if (enemy != null)
        {
            BindEnemy(enemy);
            if (IsCollector && enemy.GetComponents<PlayMakerFSM>().SingleOrDefault(fsm => fsm.FsmName == "Control") is { } control)
                projectiles.Bind(control, visit);
        }
        else log($"[combat] waiting for Gloomfly state visit={visit}");
    }

    private void BindEnemy(HealthManager target)
    {
        enemy = target;
        crawler = target.GetComponent<Crawler>();
        body = target.GetComponent<Rigidbody2D>();
        if (IsMother)
        {
            motherControl = target.GetComponents<PlayMakerFSM>().SingleOrDefault(fsm => fsm.FsmName == "Control");
            motherBattle = target.GetComponentInParent<BattleScene>(true);
            var gatesObj = motherBattle != null ? MotherBattleGates?.GetValue(motherBattle) as GameObject : null;
            motherGateColliders = gatesObj != null
                ? gatesObj.GetComponentsInChildren<Collider2D>(true).Where(c => c != null && !c.isTrigger).ToArray()
                : Array.Empty<Collider2D>();
        }
        else if (!target.isDead && target.hp > 0) PauseAi();
        log($"[combat] bound visit={visit} hp={target.hp} entity={entity} active={target.gameObject.activeSelf}");
    }

    private HealthManager? FindGloomfly()
    {
        var fly = cocoon?.FsmVariables.FindFsmGameObject(CombatCatalog.GloomflyVariable)?.Value;
        return fly != null && fly.name == "Gloomfly(Clone)" && fly.scene == SceneManager.GetActiveScene()
            ? fly.GetComponent<HealthManager>() : null;
    }

    private bool RestoreGloomfly()
    {
        if (cocoon == null) return false;
        var slot = cocoon.FsmVariables.FindFsmGameObject(CombatCatalog.GloomflyVariable);
        if (slot == null) return false;
        var previous = slot.Value;
        if (previous != null && (enemy == null || previous != enemy.gameObject)) return false;
        var sources = cocoon.FsmStates.SelectMany(state => state.Actions).OfType<CreateObject>()
            .Where(action => action.storeObject?.Name == slot.Name).Take(2).ToArray();
        if (sources.Length != 1 || sources[0].gameObject?.Value is not { } prefab || prefab == null ||
            prefab.name != "Gloomfly" || prefab.scene.IsValid()) return false;

        // Instantiate under an inactive parent so native AI cannot run before binding.
        var staging = new GameObject("SilkConnect Gloomfly staging");
        staging.SetActive(false);
        GameObject replacement;
        try
        {
            replacement = UnityEngine.Object.Instantiate(prefab, cocoon.transform.position, prefab.transform.rotation, staging.transform);
            var target = replacement.GetComponent<HealthManager>();
            if (target == null || target.isDead || target.hp < 1) return false;
            replacement.SetActive(false);
            replacement.transform.SetParent(null, true);
            ResumeAi();
            if (previous != null)
            {
                previous.SetActive(false);
                UnityEngine.Object.Destroy(previous);
            }
            slot.Value = replacement;
            BindEnemy(target);
        }
        finally { UnityEngine.Object.Destroy(staging); }
        log($"[combat] gloomfly.restored visit={visit} epoch={Epoch} rev={Revision} instance={replacement.GetInstanceID()}");
        return true;
    }

    internal bool ProbeRetireGloomfly()
    {
        if (!IsGloomfly || !authority || !timeline.State.IsLive || enemy == null || !enemy.gameObject.activeInHierarchy)
            return false;
        enemy.gameObject.SetActive(false);
        return true;
    }

    internal bool ProbeSendRetiredTraffic()
    {
        if (!IsGloomfly || Life != EnemyLife.Retired || Epoch == 0) return false;
        var packet = new CombatPacket { Visit = visit, Epoch = Epoch, Entity = entity };
        if (authority)
        {
            room.SendCombat(new CombatPacket
            {
                Kind = CombatKind.Publish, Visit = visit, Epoch = Epoch, Entity = entity,
                Revision = checked(Revision + 1), Hp = CombatCatalog.MaxHp(entity), Life = EnemyLife.Alive
            });
            packet.Kind = CombatKind.Pose;
            packet.Revision = ++poseRevision;
            packet.X = 12;
            packet.Y = 12;
            packet.Facing = 1;
        }
        else
        {
            packet.Kind = CombatKind.HitRequest;
            packet.AttackSequence = ++attackSequence;
            packet.Damage = 5;
        }
        room.SendCombat(packet);
        return true;
    }

    internal bool ProbeSong04Bell() => encounter.ProbeSong04Bell();
    internal bool ProbeSong04StaleTraffic() => encounter.ProbeSong04StaleTraffic();

    internal bool ProbeProjectileTraffic(string scenario) => IsCollector && projectiles.ProbeTraffic(scenario);
    internal bool ProbeProjectileHold() => IsCollector && projectiles.ProbeHold();
    internal bool ProbeProjectileContact(bool trajectory) => IsCollector && projectiles.ProbeContact(trajectory);
    internal Newtonsoft.Json.Linq.JObject ProbeProjectiles() => projectiles.ProbeState();

    internal bool ProbeCollectorSpit(bool openAir)
    {
        if (!TestRuntime.IsRoomTest || !IsCollector || !authority || enemy == null || !timeline.State.IsLive)
            return false;
        var control = enemy.GetComponents<PlayMakerFSM>().Single(fsm => fsm.FsmName == "Control");
        if (openAir)
        {
            enemy.transform.position = new Vector3(110f, 70f, enemy.transform.position.z);
            Physics2D.SyncTransforms();
        }
        control.SetState("Spit");
        return true;
    }

    internal void EndProjectileVisit() => projectiles.Clear("transition");

    private bool IsReserved(HealthManager health) => ReferenceEquals(enemy, health) ||
        health.gameObject.scene.name == CombatCatalog.CrawlerScene && TransformPath.PathOf(health.transform) == CombatCatalog.CrawlerPath ||
        health.gameObject.scene.name == CombatCatalog.MotherScene && TransformPath.PathOf(health.transform) == CombatCatalog.MotherPath ||
        health.gameObject.scene.name == CombatCatalog.CollectorScene && TransformPath.PathOf(health.transform) == CombatCatalog.CollectorPath ||
        health.name == "Gloomfly(Clone)" && health.gameObject.scene.name == CombatCatalog.GloomflyScene;

    internal void ReceiveAuxiliary(WorldAuxPacket packet) => auxiliary?.Receive(packet);

    internal void Reset()
    {
        auxiliary?.Reset();
        world.Reset();
        settlement.Clear();
        RapidAttackIsolation.Clear();
        encounter.Reset();
        ResetSingleEnemy();
    }

    private void ResetSingleEnemy()
    {
        projectiles.Reset();
        ResumeAi();
        if (forwardedHitSource != null) UnityEngine.Object.Destroy(forwardedHitSource);
        forwardedHitSource = null;
        enemy = null;
        cocoon = null;
        motherControl = null;
        motherBattle = null;
        motherGateColliders = Array.Empty<Collider2D>();
        pendingMotherState = null;
        motherOpened = false;
        motherFinished = false;
        motherLateObserved = false;
        reportedMotherDefeat = false;
        entity = 0;
        body = null;
        crawler = null;
        poseRevision = 0;
        replicaVelocity = default;
        nextPose = 0;
        poseAudience = null;
        authority = false;
        pendingAuthority = false;
        visit = 0;
        timeline = new CombatReplicaTimeline();
        forwardedHits.Clear();
        attackSequence = 0;
    }

    internal void Receive(CombatPacket packet)
    {
        if (packet.Kind == CombatKind.PlayerClash) { clashes.Receive(room, packet); return; }
        if (packet.Kind == CombatKind.PlayerPresentation) { PlayerMotion.Receive(room, packet); return; }
        if (packet.Kind is CombatKind.HitResult or CombatKind.EncounterHitResult or CombatKind.WorldHitResult)
        {
            settlement.Receive(packet);
            return;
        }
        if (packet.IsWorld) { world.Receive(packet); return; }
        if (packet.IsEncounter)
        {
            encounter.Receive(packet);
            world.ReceiveEncounter(packet);
            return;
        }
        if (entity == 0 || packet.Visit != visit || packet.Epoch < Epoch) return;
        switch (packet.Kind)
        {
            case CombatKind.Baseline:
                if (!timeline.Begin(packet.Epoch)) return;
                settlement.Synchronize(false, 0, packet.Epoch);
                if (IsCollector) projectiles.Begin(packet.Epoch);
                forwardedHits.Clear();
                poseRevision = 0;
                nextPose = 0;
                poseAudience = null;
                authority = false;
                pendingAuthority = packet.Authority;
                sentMotherReady = false;
                var baseline = StateOf(packet);
                bool hasState = packet.Entity == entity && timeline.Advance(baseline);
                if (timeline.Drain(out var buffered)) Apply(buffered);
                else if (hasState) Apply(baseline);
                if (pendingAuthority)
                {
                    if (IsMother)
                    {
                        if (Revision == 0) { sentMotherReady = true; SendReady(); }
                        else if (motherOpened) AcknowledgeMotherBaseline();
                    }
                    else if (!IsGloomfly || Revision == 0 || Life != EnemyLife.Alive || enemy != null && !enemy.isDead && enemy.hp > 0)
                        SendReady();
                }
                break;
            case CombatKind.Ready when packet.Epoch == Epoch && pendingAuthority:
                pendingAuthority = false;
                authority = true;
                if (IsCollector) projectiles.EnableAuthority();
                if (Revision == 0 || Life == EnemyLife.Alive)
                {
                    ResumeAi();
                    if (IsMother && Revision != 0 && Life == EnemyLife.Alive && enemy != null &&
                        motherControl != null && motherControl.ActiveStateName is "Dormant" or "Init" or "Return Ready" or "Return Ready 2")
                    {
                        enemy.IsInvincible = false;
                        motherControl.Fsm.SetState("Idle");
                        log($"[boss] mossbone.resume-idle visit={visit} epoch={Epoch} hp={enemy.hp}");
                    }
                }
                if (Revision == 0 && !IsGloomfly && !IsMother) PublishCurrent();
                log($"[combat] authority visit={visit} epoch={Epoch} hp={(enemy != null ? enemy.hp : 0)}");
                break;
            case CombatKind.ProjectileLaunch when IsCollector && timeline.AcceptsLiveTraffic(packet.Epoch):
            case CombatKind.ProjectilePose when IsCollector && packet.Epoch == Epoch:
            case CombatKind.ProjectileRetire when IsCollector && packet.Epoch == Epoch:
                projectiles.Receive(packet);
                break;
            case CombatKind.Impact or CombatKind.DeathEffect when !authority && packet.Entity == entity &&
                enemy != null && timeline.AcceptsLiveTraffic(packet.Epoch) && settlement.AcceptPresentation(packet):
                settlement.PlayPresentation(packet, enemy);
                break;
            case CombatKind.Snapshot when packet.Entity == entity:
                var state = StateOf(packet);
                if (timeline.AcceptSnapshot(packet.Epoch, state)) Apply(state);
                break;
            case CombatKind.Pose when !authority && timeline.AcceptsLiveTraffic(packet.Epoch) && packet.Entity == entity &&
                packet.Revision > poseRevision && enemy != null && body != null && enemy.gameObject.activeInHierarchy &&
                !enemy.isDead && (!IsMother || (motherOpened || motherLateObserved) && !motherFinished):
                poseRevision = packet.Revision;
                replicaVelocity = new Vector2(packet.VelocityX, packet.VelocityY);
                ReplicaMotion.For(enemy.transform).Push(new Vector3(packet.X, packet.Y, enemy.transform.position.z));
                ReplicaPresentation.For(enemy.transform).Apply(packet.Presentation);
                Vector3 scale = enemy.transform.localScale;
                scale.x = Mathf.Abs(scale.x) * packet.Facing;
                enemy.transform.localScale = scale;
                break;
            case CombatKind.Hit when timeline.AcceptsLiveTraffic(packet.Epoch) && packet.Entity == entity && authority &&
                enemy != null && enemy.gameObject.activeInHierarchy && !enemy.isDead && packet.AttackerConnection != 0:
                var source = room.Api?.ClientManager.GetPlayer(packet.Attacker)?.PlayerObject;
                // SSMP avatars can be absent while both validated visits already
                // share the encounter. The forwarded hit has its own room identity.
                if (source == null)
                {
                    if (forwardedHitSource == null)
                        forwardedHitSource = new GameObject("SilkConnect Forwarded Hit") { hideFlags = HideFlags.DontSave };
                    source = forwardedHitSource;
                }
                var attackKey = (packet.AttackerConnection, packet.AttackerVisit);
                if (!forwardedHits.TryGetValue(attackKey, out var attacks))
                    forwardedHits.Add(attackKey, attacks = new AttackSequenceWindow());
                if (!attacks.TryAccept(packet.AttackSequence)) return;
                if (IsMother) log($"[boss] hit.replay seq={packet.AttackSequence} damage={packet.Damage} hp={enemy.hp} source={source.name}");
                var hitSettlement = settlement.Replay(packet, source);
                replaying = true;
                remoteDamage = (packet.Attacker, new DamageFrom(packet.AttackerConnection, packet.AttackerVisit, packet.AttackSequence));
                try
                {
                    // Forwarded hits use an avatar or a neutral source without the native Needle's journal flag.
                    if (IsMother) SetJournalAward(enemy, true);
                    NativeHitSettlement.ReplayEnemyHit(enemy, packet, source);
                    hitSettlement.Complete();
                }
                finally
                {
                    replaying = false;
                    remoteDamage = null;
                    hitSettlement.Dispose();
                }
                break;
        }
    }

    private static EnemyState StateOf(CombatPacket packet) => new(packet.Revision, packet.Hp, packet.Life);

    private void Apply(EnemyState state)
    {
        if (IsMother)
        {
            pendingMotherState = state;
            if (!authority && !motherOpened && !motherFinished && enemy != null)
            {
                // Host already started Mossbone Mother. Freeze local Dormant intro immediately
                // so a latecomer spectating outside sees the live fight instead of the sleeping cocoon.
                motherLateObserved = true;
                if (state.Life == EnemyLife.Alive)
                {
                    PauseAi();
                    Room.ModPackCompatibility.ApplyHp(enemy, state.Hp, !authority);
                }
            }
            ApplyMotherState();
            return;
        }
        if (IsGloomfly && cocoon != null)
        {
            if (enemy == null && FindGloomfly() is { } target && target != null) BindEnemy(target);
            if (state.Life == EnemyLife.Alive && (enemy == null || enemy.isDead || enemy.hp < 1) && !RestoreGloomfly())
            {
                log($"[combat] gloomfly.unavailable visit={visit} epoch={Epoch} rev={state.Revision}");
                return;
            }
            var cocoonVisual = cocoon.FsmVariables.FindFsmGameObject("Active")?.Value;
            if (cocoonVisual != null) cocoonVisual.SetActive(false);
        }
        if (IsCollector && !state.IsLive) projectiles.Clear("enemy-terminal");
        if (enemy != null)
        {
            Room.ModPackCompatibility.ApplyHp(enemy, state.Hp, !authority);
            if (state.Life != EnemyLife.Alive)
            {
                enemy.SetDead();
                enemy.gameObject.SetActive(false);
            }
            else if (IsGloomfly && !enemy.gameObject.activeSelf)
            {
                enemy.gameObject.SetActive(true);
                Room.ModPackCompatibility.ApplyHp(enemy, state.Hp, !authority);
            }
        }
        log($"[combat] snapshot visit={visit} epoch={Epoch} rev={state.Revision} hp={state.Hp} life={state.Life}");
    }

    private void ApplyMotherState()
    {
        if (!motherOpened || motherFinished || enemy == null || pendingMotherState is not { } state) return;
        pendingMotherState = null;
        if (state.Life == EnemyLife.Alive)
        {
            Room.ModPackCompatibility.ApplyHp(enemy, state.Hp, !authority);
            if (!authority && !pendingAuthority) PauseAi();
        }
        else
        {
            motherFinished = true;
            ResumeAi();
            enemy.hp = 0;
            if (!enemy.isDead && !PlayerData.instance.defeatedMossMother)
            {
                // A replica never took native Needle damage. Enable its local journal award before running the native death.
                SetJournalAward(enemy, true);
                enemy.Die(null, AttackTypes.Nail, false);
            }
            if (motherBattle != null && MotherBattleStarted?.GetValue(motherBattle) is false)
                ReleaseMotherGates();
        }
        log($"[combat] snapshot visit={visit} epoch={Epoch} rev={state.Revision} hp={state.Hp} life={state.Life}");
    }

    private void ReleaseMotherGates()
    {
        if (motherBattle == null || MotherBattleGates?.GetValue(motherBattle) is not GameObject gatesObj || gatesObj == null) return;
        foreach (var fsm in gatesObj.GetComponentsInChildren<PlayMakerFSM>(true))
            if (fsm != null && fsm.FsmName == "BG Control" && fsm.ActiveStateName is "Close" or "Closed" or "Quick Close" or "Tinked")
                fsm.SendEvent("BG OPEN");
    }

    private bool IsHeroInsideMotherGates(HeroController hero)
    {
        if (motherGateColliders.Length < 2) return false;
        float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
        int valid = 0;
        for (int i = 0; i < motherGateColliders.Length; i++)
        {
            var gate = motherGateColliders[i];
            if (gate == null) continue;
            float gx = gate.transform.position.x;
            if (gx < minX) minX = gx;
            if (gx > maxX) maxX = gx;
            valid++;
        }
        if (valid < 2 || maxX - minX < 3f) return false;
        float hx = hero.transform.position.x;
        return hx > minX + 0.5f && hx < maxX - 0.5f;
    }

    private void SendReady() => room.SendCombat(new CombatPacket { Kind = CombatKind.Ready, Visit = visit, Epoch = Epoch });

    private void AcknowledgeMotherBaseline()
    {
        if (sentMotherReady) return;
        ApplyMotherState();
        sentMotherReady = true;
        SendReady();
    }

    private void TickMother()
    {
        if (!motherOpened && motherControl != null && motherControl.ActiveStateName == "Idle" &&
            PlayerData.instance.encounteredMossMother)
        {
            motherOpened = true;
            log($"[boss] mossbone.opened visit={visit} authority={authority}");
        }
        else if (!motherOpened && !authority && (motherLateObserved || pendingMotherState != null || Revision != 0) &&
            HeroController.instance is { isHeroInPosition: true } hero && !hero.cState.dead &&
            !GameManager.instance.IsInSceneTransition && IsHeroInsideMotherGates(hero))
        {
            motherOpened = true;
            motherLateObserved = true;
            PlayerData.instance.encounteredMossMother = true;
            if (enemy != null && Life == EnemyLife.Alive) PauseAi();
            if (motherBattle != null && Life == EnemyLife.Alive &&
                MotherBattleStarted?.GetValue(motherBattle) is false)
                motherBattle.StartBattle();
            log($"[boss] mossbone.late-entry visit={visit} hero={hero.transform.position} hp={(pendingMotherState?.Hp ?? timeline.State.Hp)}");
        }
        if (!motherOpened) return;
        // A pending baseline is applied only after the native opening. While a
        // joiner is still opening, it must not acknowledge live authority.
        if (pendingAuthority) AcknowledgeMotherBaseline();
        ApplyMotherState();
        if (authority && Revision == 0 && !motherFinished) PublishCurrent();
        if (PlayerData.instance.defeatedMossMother && !reportedMotherDefeat)
        {
            reportedMotherDefeat = true;
            log($"[boss] mossbone.defeated visit={visit} authority={authority}");
        }
    }

    private void PublishCurrent((ushort Player, DamageFrom Hit)? credit = null, int applied = 0)
    {
        if (enemy == null) return;
        if (enemy.isDead) Publish(0, EnemyLife.Dead, credit, applied);
        else if (enemy.hp > 0) Publish(enemy.hp, EnemyLife.Alive, credit, applied);
    }

    private void Publish(int hp, EnemyLife state, (ushort Player, DamageFrom Hit)? credit = null, int applied = 0)
    {
        if (!timeline.Advance(new EnemyState(checked(Revision + 1), hp, state))) return;
        if (IsCollector && state != EnemyLife.Alive) projectiles.Clear("enemy-terminal");
        room.SendCombat(new CombatPacket
        {
            Kind = CombatKind.Publish, Visit = visit, Epoch = Epoch, Entity = entity,
            Revision = Revision, Hp = hp, Life = state,
            Attacker = credit?.Player ?? 0, AttackerConnection = credit?.Hit.Connection ?? 0,
            AttackerVisit = credit?.Hit.Visit ?? 0, AttackSequence = credit?.Hit.Sequence ?? 0, Damage = applied
        });
        log($"[combat] publish visit={visit} epoch={Epoch} rev={Revision} hp={hp} dead={state == EnemyLife.Dead} entity={entity} life={state}");
    }

    internal void Tick()
    {
        barnacle.FinishChomp();
        using var measurement = CombatTiming.MeasureSyncFrame("CombatRuntime.Tick", TestRuntime.IsRoomTest ? Time.frameCount : -1);
        using (PerformanceTrace.BeginSync(22)) PlayerMotion.Tick(room, presentationVisit);
        using (PerformanceTrace.BeginSync(23)) encounter.Tick();
        using (PerformanceTrace.BeginSync(24)) world.Tick();
        auxiliary?.Tick(world);
        if (!room.IsConnected) return;
        if (IsMother) TickMother();
        if (IsCollector) projectiles.Tick();
        if (IsGloomfly && enemy == null && Revision == 0 && FindGloomfly() is { } target && target != null)
        {
            BindEnemy(target);
            if (authority) ResumeAi();
        }
        if (!authority) return;
        if (IsGloomfly && Life != EnemyLife.Retired)
        {
            bool spawned = enemy != null && enemy.gameObject.activeInHierarchy;
            if (Revision == 0 && spawned && !enemy!.isDead && enemy.hp > 0) PublishCurrent();
            else if (Revision != 0 && !spawned) Publish(0, EnemyLife.Retired);
        }
        PublishNativeHpChanges();
        // The server forwards this stream to same-scene peers without a replay cache.
        if (!room.HasSceneAudience) { poseAudience = null; return; }
        if (!timeline.State.IsLive || body == null || enemy == null || enemy.isDead) return;
        uint audience = room.PresentationAudienceRevision;
        bool refresh = poseAudience != audience;
        float now = Time.unscaledTime;
        if (!refresh && now < nextPose) return;
        poseAudience = audience;
        nextPose = now + .05f;
        Vector2 point = body.position;
        Vector2 velocity = body.linearVelocity;
        room.SendCombat(new CombatPacket
        {
            Kind = CombatKind.Pose, Visit = visit, Epoch = Epoch, Entity = entity,
            Revision = ++poseRevision, X = point.x, Y = point.y,
            VelocityX = velocity.x, VelocityY = velocity.y, Facing = Mathf.Sign(enemy.transform.localScale.x),
            Presentation = ReplicaPresentation.For(enemy.transform).Capture(force: refresh)
        });
    }

    private void PauseAi()
    {
        if (enemy == null || aiPaused) return;
        aiPaused = true;
        if (crawler != null)
        {
            crawlerEnabled = crawler.enabled;
            crawler.enabled = false;
        }
        if (body != null)
        {
            originalBodyType = body.bodyType;
            body.bodyType = RigidbodyType2D.Kinematic;
            body.linearVelocity = Vector2.zero;
            body.angularVelocity = 0;
        }
        pausedMachines = enemy.GetComponentsInChildren<PlayMakerFSM>(true).Where(fsm => fsm.enabled).ToArray();
        if (IsMother || IsCollector)
        {
            foreach (var fsm in pausedMachines) pausedMotherMachines.Add(fsm.Fsm);
        }
        else foreach (var fsm in pausedMachines) fsm.enabled = false;
    }

    private void ResumeAi()
    {
        if (!aiPaused) return;
        aiPaused = false;
        if (enemy != null) { ReplicaMotion.Release(enemy.transform); enemy.GetComponent<ReplicaPresentation>()?.Release(); }
        if (body != null)
        {
            body.bodyType = originalBodyType;
            body.linearVelocity = replicaVelocity;
        }
        if (crawler != null) crawler.enabled = crawlerEnabled;
        if (IsMother || IsCollector) pausedMotherMachines.Clear();
        else foreach (var fsm in pausedMachines)
            if (fsm != null) fsm.enabled = true;
        pausedMachines = Array.Empty<PlayMakerFSM>();
    }

    private static bool BeforeFsmUpdate(HutongGames.PlayMaker.Fsm __instance) =>
        BeforeMotherFsmDispatch(__instance) && (active?.encounter.AllowsEnemyUpdate(__instance) ?? true);

    private static bool BeforeMotherFsmDispatch(HutongGames.PlayMaker.Fsm __instance) =>
        active is not { } runtime || !runtime.pausedMotherMachines.Contains(__instance);

    // Keep the authored FSM and its dynamically created object reference intact.
    // Only the authority evaluates the local proximity action that hatches it.
    private static bool BeforeCocoonAlert(CheckAlertRangeByName __instance) =>
        active is not { } runtime || runtime.cocoon == null ||
        !ReferenceEquals(runtime.cocoon.Fsm, __instance.Fsm) || runtime.authority && runtime.Revision == 0;

    [ThreadStatic] private static SceneParticipant? coopHitContributor;

    internal static SceneParticipant? AttackOwner(HealthManager target, HitInstance hit)
    {
        if (active is not { } runtime || !(ReferenceEquals(runtime.enemy, target) && runtime.authority || runtime.encounter.OwnsAuthority(target) || runtime.world.OwnsAuthority(target))) return null;
        if (coopHitContributor is { } coop) return coop;
        if (NativeHitSettlement.RemoteAttacker is { } remote) return remote;
        var hero = HeroController.instance;
        if (hero == null || !LocalAttackOwnership.IsLocal(hit.Source) ||
            !runtime.room.TryGetLocalParticipant(out var player, out var connection)) return null;
        return new SceneParticipant(player, connection, runtime.visit != 0 ? runtime.visit : runtime.encounter.Visit);
    }

    private bool AwaitingDamageBinding(HealthManager health)
    {
        if (!room.IsConnected || LocalTraversalRules.IsLocal(health)) return false;
        var activeScene = SceneManager.GetActiveScene();
        if (health.gameObject.scene != activeScene) return false;
        if (presentationVisit != ProbePlugin.Instance?.CurrentVisitNumber || !room.HasLocalGameplay)
            return GameManager._instance is { } manager && manager.IsGameplayScene() &&
                (manager.HasFinishedEnteringScene || HeroController.UnsafeInstance?.CanInput() == true);
        if (!ReferenceEquals(enemy, health))
        {
            if (!IsReserved(health) || activeScene.name == CombatCatalog.CrawlerScene && health.hasSpecialDeath)
                return false;
            if (!IsGloomfly || enemy != null || FindGloomfly() != health) return true;
            BindEnemy(health);
            if (authority) ResumeAi();
        }
        // The cocoon can spawn the fly and receive a hit before the next combat tick.
        if (IsGloomfly && authority && Revision == 0 && health.gameObject.activeInHierarchy)
            PublishCurrent();
        return false;
    }

    private static void BeforeBarnacleChomp(CallMethodProper __instance)
    {
        if (active is { } runtime && runtime.room.IsConnected)
            runtime.barnacle.BeforeChomp(__instance, runtime.log);
    }

    private static void InstallSsmpRemoteEffectIsolation(Harmony harmony, Action<string> log)
    {
        try
        {
            var ssmpAssembly = typeof(SSMP.Api.Client.IClientApi).Assembly;
            int hooks = 0;

            var effectUtils = ssmpAssembly.GetType("SSMP.Animation.Effects.EffectUtils");
            if (effectUtils != null)
            {
                var beforeSpawn = new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeSsmpEffectSpawn));
                var afterSpawn = new HarmonyMethod(typeof(CombatRuntime), nameof(AfterSsmpEffectSpawn));
                var finishSpawn = new HarmonyMethod(typeof(CombatRuntime), nameof(FinishSsmpEffectSpawn));
                foreach (var method in effectUtils.GetMethods(
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static))
                {
                    if (method.Name == "SpawnGlobalPoolObject" && method.ReturnType == typeof(GameObject))
                    {
                        harmony.Patch(method, prefix: beforeSpawn, postfix: afterSpawn, finalizer: finishSpawn);
                        hooks++;
                    }
                }
            }

            var damageEffect = ssmpAssembly.GetType("SSMP.Animation.DamageAnimationEffect");
            if (damageEffect != null)
            {
                var tagParam = new HarmonyMethod(typeof(CombatRuntime), nameof(AfterSsmpDamageEffect));
                var fixDamage = AccessTools.DeclaredMethod(damageEffect, "FixDamageEnemies", new[] { typeof(GameObject) });
                if (fixDamage != null) { harmony.Patch(fixDamage, postfix: tagParam); hooks++; }
                var setDamage = AccessTools.DeclaredMethod(damageEffect, "SetDamageHeroState",
                    new[] { typeof(GameObject), typeof(bool), typeof(int) });
                if (setDamage != null) { harmony.Patch(setDamage, postfix: tagParam); hooks++; }
                var addDamage = AccessTools.DeclaredMethod(damageEffect, "AddDamageHeroComponent",
                    new[] { typeof(GameObject), typeof(int) });
                if (addDamage != null) { harmony.Patch(addDamage, postfix: tagParam); hooks++; }
            }

            var deathEffect = ssmpAssembly.GetType("SSMP.Animation.Effects.Death");
            var spawnCocoonParticles = deathEffect != null
                ? AccessTools.DeclaredMethod(deathEffect, "SpawnCocoonParticles", new[] { typeof(GameObject) })
                : null;
            if (spawnCocoonParticles != null)
            {
                harmony.Patch(spawnCocoonParticles,
                    prefix: new HarmonyMethod(typeof(CombatRuntime), nameof(BeforeSsmpDeathCocoonParticles)));
                hooks++;
            }

            if (TestRuntime.IsRoomTest)
                log($"[combat] ssmp-remote-effect-isolation hooks={hooks}");
        }
        catch (Exception ex)
        {
            log($"[combat] ssmp-remote-effect-isolation.failed error={ex.GetType().Name}:{ex.Message}");
        }
    }

    private static void BeforeSsmpEffectSpawn() => LocalAttackOwnership.EnterRemoteEffectSpawn();

    private static void AfterSsmpEffectSpawn(GameObject? __result) => LocalAttackOwnership.TagRemoteEffect(__result);

    private static Exception? FinishSsmpEffectSpawn(Exception? __exception)
    {
        LocalAttackOwnership.ExitRemoteEffectSpawn();
        return __exception;
    }

    private static void AfterSsmpDamageEffect(GameObject? __0) => LocalAttackOwnership.TagRemoteEffect(__0);

    // Keep native death cocoons and their cocoon-specific formation particles purely local.
    private static bool BeforeSsmpDeathCocoonParticles() => false;

    private static bool BeforeRemoteDamageCollider(DamageEnemies __instance) =>
        NativeHitSettlement.RemoteAttacker != null || !LocalAttackOwnership.IsRemote(__instance.gameObject);

    private static bool BeforeRemoteDamageEnemies(DamageEnemies __instance, ref bool __result)
    {
        if (NativeHitSettlement.RemoteAttacker == null && LocalAttackOwnership.IsRemote(__instance.gameObject))
        {
            __result = false;
            return false;
        }
        return true;
    }

    private static bool BeforeRemoteHitTaker(HitInstance __1) =>
        NativeHitSettlement.RemoteAttacker != null || !LocalAttackOwnership.IsRemote(__1.Source);

    private static bool BeforeHitResponseHit(HitResponse __instance, HitInstance __0, ref IHitResponder.HitResponse __result)
    {
        if (__instance == null || !LocalAttackOwnership.IsHeroCorpse(__instance.gameObject)) return true;
        var hero = HeroController.UnsafeInstance;
        bool allowed = LocalTraversalRules.CanLocalHeroHitDeathCocoon(
            isHeroCorpse: true,
            isRemoteReplay: NativeHitSettlement.RemoteAttacker != null,
            isLocalHeroAttack: LocalAttackOwnership.IsLocal(__0.Source),
            localHeroDead: hero == null || hero.cState == null || hero.cState.dead,
            localRescueInactive: SilkConnect.Rescue.RescueClient.IsLocalHeroUnavailableForDeathCocoon,
            localSpectating: Spectate.SpectateRuntime.IsActive);
        if (allowed) return true;
        __result = IHitResponder.Response.None;
        if (TestRuntime.IsRoomTest)
            active?.log($"[death-cocoon] blocked hit target={__instance.name} source={__0.Source?.name ?? "null"} remote={LocalAttackOwnership.IsRemote(__0.Source)} local={LocalAttackOwnership.IsLocal(__0.Source)} dead={hero?.cState?.dead} rescueInactive={SilkConnect.Rescue.RescueClient.IsLocalHeroUnavailableForDeathCocoon} spectating={Spectate.SpectateRuntime.IsActive}");
        return false;
    }

    private static bool BeforeLocalTriggerCollider(Collider2D __0) =>
        active is not { room.IsConnected: true } || !LocalAttackOwnership.IsRemotePlayerAvatar(__0?.gameObject);

    private static bool BeforeTrackTriggerIsIgnored(GameObject __0, ref bool __result)
    {
        if (active is { room.IsConnected: true } && LocalAttackOwnership.IsRemotePlayerAvatar(__0))
        {
            __result = true;
            return false;
        }
        return true;
    }

    private static void BeforeSetDarknessLevel(ref int __0)
    {
        if (active is { room.IsConnected: true })
            NativeStageSync.TryOverrideWardDarkness(ref __0);
    }

    private static bool BeforeHit(HealthManager __instance, HitInstance __0, out IDisposable? __state)
    {
        __state = null;
        if (Spectate.SpectateRuntime.IsActive && LocalAttackOwnership.IsLocal(__0.Source)) return false;
        if (active is not { } runtime) return true;
        if (runtime.room.IsConnected && LocalTraversalRules.IsLocal(__instance))
            return NativeHitSettlement.RemoteAttacker == null && !LocalAttackOwnership.IsRemote(__0.Source);
        if (runtime.AwaitingDamageBinding(__instance)) return false;
        if (LocalAttackOwnership.IsRemote(__0.Source) && NativeHitSettlement.RemoteAttacker == null &&
            (runtime.IsReserved(__instance) || runtime.world.Contains(__instance) || runtime.encounter.Contains(__instance))) return false;
        if (!runtime.encounter.BeforeHit(__instance, __0, out var forwarded) ||
            !runtime.world.BeforeHit(__instance, __0, out forwarded))
            return runtime.settlement.Preview(forwarded, __instance, __0, out __state);
        if (!ReferenceEquals(runtime.enemy, __instance)) return true;
        if (runtime.replaying) return true;
        var source = __0.Source;
        var hero = HeroController.instance;
        if (source == null || hero == null || !LocalAttackOwnership.IsLocal(source)) return false;
        if (runtime.IsMother && (!runtime.motherOpened || runtime.motherFinished)) return true;
        if (runtime.Revision != 0 && !runtime.timeline.State.IsLive) return false;
        if (runtime.authority) return true;
        if (runtime.timeline.State.IsLive && !__instance.isDead)
        {
            int damage = Mathf.RoundToInt(__0.DamageDealt * __0.Multiplier);
            if (damage is >= 0 and <= 100000)
            {
                var request = new CombatPacket
                {
                    Kind = CombatKind.HitRequest, Visit = runtime.visit, Epoch = runtime.Epoch,
                    Entity = runtime.entity, AttackSequence = runtime.settlement.NextSequence(),
                    Damage = damage, Direction = __0.Direction
                };
                return runtime.settlement.Preview(request, __instance, __0, out __state);
            }
        }
        return false;
    }

    private static void FinishHit(IDisposable? __state) => __state?.Dispose();

    internal static bool IsManagedReplica(HealthManager health) =>
        active != null && (active.world.IsReplica(health) || !active.encounter.BeforeDamage(health) ||
            (ReferenceEquals(active.enemy, health) && !active.authority));
    internal static bool IsDedicatedBoss(HealthManager health) =>
        active != null && active.IsMother && ReferenceEquals(active.enemy, health);
    internal static bool IsInNativeBossScope(HealthManager health) =>
        active != null && active.world.IsInNativeBossScope(health);
    internal static bool IsManagedAuthorityObject(GameObject obj)
    {
        if (active is not { } runtime || obj == null) return false;
        var hm = obj.GetComponent<HealthManager>() ?? obj.GetComponentInParent<HealthManager>();
        if (hm != null)
            return (ReferenceEquals(runtime.enemy, hm) && runtime.authority) ||
                   runtime.encounter.OwnsAuthority(hm) ||
                   runtime.world.OwnsAuthority(hm);
        return runtime.world.OwnsAuthorityObject(obj);
    }
    internal static bool IsManagedAuthorityHealth(HealthManager? target)
    {
        if (target == null || active is not { } runtime || !runtime.room.IsConnected) return false;
        if (LocalTraversalRules.IsLocal(target)) return true;
        if (ReferenceEquals(runtime.enemy, target)) return runtime.authority;
        if (runtime.encounter.Contains(target)) return runtime.encounter.OwnsAuthority(target);
        if (runtime.world.Contains(target)) return runtime.world.OwnsAuthority(target);
        return false;
    }
    internal static HealthManager? ResolvePrimaryEnemy(Collider2D? collider)
    {
        if (collider == null) return null;
        var part = collider.GetComponentInParent<HealthManager>();
        if (part == null || !part.isActiveAndEnabled || part.isDead) return null;
        var redirected = NativeDamageCapture.RedirectedTarget(part);
        return redirected != null ? redirected : part;
    }
    internal static bool IsBossOrLockedEncounterActive()
    {
        if (active is not { } runtime || !runtime.room.IsConnected) return false;
        if (runtime.IsMother && runtime.motherOpened && !runtime.motherFinished) return true;
        if (runtime.encounter.HasActiveEncounter()) return true;
        return runtime.world.IsBossOrBellContext && runtime.encounter.BossScope != 0;
    }
    internal static bool IsBossEnemy(HealthManager? target)
    {
        if (target == null) return false;
        if (IsDedicatedBoss(target) || IsInNativeBossScope(target)) return true;
        return SilkConnect.Targeting.TargetingRuntime.IsBossHealth(target) ||
            target.GetComponentInParent<BossSceneController>() != null;
    }
    internal static bool TryApplyAuthoritativeCoopHit(HealthManager target, HitInstance hit, ushort? contributorPlayerId, out int appliedDamage)
    {
        appliedDamage = 0;
        if (active is not { } runtime || !runtime.room.IsConnected || target == null ||
            !target.isActiveAndEnabled || target.isDead || target.IsInvincible)
            return false;
        var primary = NativeDamageCapture.RedirectedTarget(target) ?? target;
        if (!IsManagedAuthorityHealth(primary) && !IsManagedAuthorityHealth(target))
            return false;
        if (!SilkCoopDamageSanitizer.TryNormalizeBonusDamage(hit.DamageDealt, hit.Multiplier, out int normalized))
            return false;

        var hero = HeroController.UnsafeInstance;
        if (hero == null) return false;
        if (hit.Source == null || !LocalAttackOwnership.IsLocal(hit.Source))
            hit.Source = hero.gameObject;
        hit.DamageDealt = normalized;
        hit.Multiplier = 1f;
        hit.IsHeroDamage = true;
        const SpecialTypes rapidMask = SpecialTypes.RapidBullet | SpecialTypes.RapidBomb | SpecialTypes.RapidStorm;
        hit.SpecialType = (SpecialTypes)SilkCoopDamageSanitizer.StripRapidMask((int)hit.SpecialType, (int)rapidMask);

        SceneParticipant? contributor = null;
        if (contributorPlayerId.HasValue && runtime.room.TryResolveParticipant(contributorPlayerId.Value, out var resolved))
            contributor = resolved;

        int beforeHp = primary.hp;
        var previousContributor = coopHitContributor;
        coopHitContributor = contributor;
        try
        {
            var response = target.Hit(hit);
            if (response == IHitResponder.Response.None) return false;
            int afterHp = primary.isDead ? 0 : Math.Max(0, primary.hp);
            appliedDamage = Math.Max(0, beforeHp - afterHp);
            return appliedDamage > 0 || primary.isDead;
        }
        finally
        {
            coopHitContributor = previousContributor;
        }
    }
    internal static bool IsAnyReplicaObject(GameObject obj)
    {
        if (active is not { } runtime || obj == null) return false;
        var hm = obj.GetComponent<HealthManager>() ?? obj.GetComponentInParent<HealthManager>();
        return hm != null ? IsManagedReplica(hm) : runtime.world.IsReplicaObject(obj);
    }
    internal static ulong ResolveCombatEpoch(GameObject obj)
    {
        if (active is not { } runtime) return 0;
        if (runtime.Epoch != 0) return runtime.Epoch;
        return (ulong)Math.Max(runtime.visit, 1);
    }

    private static bool BeforeDamage(HealthManager __instance, HitInstance __0, out NativeDamageCapture? __state)
    {
        __state = null;
        if (NativeHitSettlement.IsPreview(__instance, __0))
        {
            NativeAttackerEffects.AcceptedHit(__instance, __0);
            return false;
        }
        if (!BeforeExtraDamage(__instance)) return false;
        var redirected = NativeDamageCapture.RedirectedTarget(__instance);
        if (redirected != null && redirected != __instance && !BeforeExtraDamage(redirected)) return false;
        __state = new NativeDamageCapture(__instance, __0);
        return true;
    }

    private static bool BeforeNailImbuement(HealthManager __0) => __0 == null || BeforeExtraDamage(__0);

    private static bool BeforeExtraDamage(HealthManager __instance)
    {
        if (active is not { } runtime || !runtime.room.IsConnected) return true;
        if (runtime.AwaitingDamageBinding(__instance) || !runtime.encounter.BeforeDamage(__instance) ||
            !runtime.world.BeforeDamage(__instance)) return false;
        return !ReferenceEquals(runtime.enemy, __instance) || runtime.IsMother && runtime.motherFinished ||
            runtime.authority && (runtime.Revision == 0 || runtime.timeline.State.IsLive);
    }

    private static void AfterExtraDamage(HealthManager __instance, bool __runOriginal)
    {
        if (!__runOriginal || active is not { authority: true } runtime || !runtime.room.IsConnected ||
            !ReferenceEquals(runtime.enemy, __instance) || !runtime.timeline.State.IsLive) return;
        // Native death may destroy the Unity object before the following tick.
        // Managed fields remain readable on this wrapper for the current call.
        if (__instance.isDead) runtime.Publish(0, EnemyLife.Dead);
        else runtime.PublishNativeHpChanges();
    }

    private void PublishNativeHpChanges()
    {
        if (timeline.State.IsLive && enemy != null && (enemy.isDead || enemy.hp > 0 && enemy.hp != timeline.State.Hp))
            PublishCurrent();
    }

    internal static void ObserveImpact(HealthManager target, HitInstance hit) => active?.SendPresentation(target, hit, false);
    internal static void ObserveDeathEffect(HealthManager target, bool skipKillFreeze) => active?.SendPresentation(target, null, skipKillFreeze);

    private void SendPresentation(HealthManager target, HitInstance? hit, bool skipKillFreeze)
    {
        if (!room.IsConnected || NativeAttackerEffects.IsCosmetic) return;
        if (encounter.ForEnemy(target) is { } battle)
        {
            battle.SendPresentation(target, hit, skipKillFreeze);
            return;
        }
        if (world.SendPresentation(target, hit, skipKillFreeze)) return;
        // Moss Mother has an existing local Die continuation that emits these native effects.
        if (authority && ReferenceEquals(enemy, target) && Revision != 0 && Life == EnemyLife.Alive && (hit.HasValue || !IsMother))
            settlement.SendPresentation(new CombatPacket
            {
                Kind = hit.HasValue ? CombatKind.Impact : CombatKind.DeathEffect, Entity = entity,
                Visit = visit, Epoch = Epoch, FirstHit = skipKillFreeze
            }, target, hit);
    }

    private static void FinishDamage(NativeDamageCapture? __state) => __state?.Dispose();
    private static void AfterDamage(HealthManager __instance, HitInstance __0, NativeDamageCapture? __state)
    {
        if (__state == null || active is not { } runtime) return;
        bool observedOriginal = false;
        foreach (var (target, before, applied) in __state.Debits())
        {
            if (target == null) continue;
            observedOriginal |= ReferenceEquals(target, __instance);
            runtime.PublishDamage(target, __0, before, applied);
        }
        if (!observedOriginal) runtime.PublishDamage(__instance, __0, __state.BeforeHp, 0);
    }

    private void PublishDamage(HealthManager target, HitInstance hit, int before, int applied)
    {
        if (AttackOwner(target, hit) is { } attacker)
            SilkConnect.Targeting.TargetingRuntime.NotifyAuthorityHit(target, attacker.Player);
        encounter.AfterDamage(target, hit, before, applied);
        world.AfterDamage(target, hit, before, applied);
        if (!authority || Life != EnemyLife.Alive || !ReferenceEquals(enemy, target) ||
            Revision == 0 || (applied == 0 && target.hp >= before && !target.isDead)) return;
        var credit = remoteDamage;
        var hero = HeroController.instance;
        if (IsMother && credit == null && hero != null && LocalAttackOwnership.IsLocal(hit.Source) &&
            room.TryGetLocalParticipant(out var player, out var connection))
            credit = (player, new DamageFrom(connection, visit, settlement.NextSequence()));
        PublishCurrent(IsMother ? credit : null, applied);
    }
}
#endif
