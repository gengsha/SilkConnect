#if WITH_SSMP
// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only)
// and v0.3.5 (commit bd4f6ef17b15a97fc954708886c00f513ed57d3c, GPL-3.0-only):
// src/HKMP/Game/Client/Entity/BossTargeting.cs & SharedEnemyTargeting.cs.
//
// Silksong Flexible Targeting runtime hook engine:
// - Uses Harmony Transpilers on 45+ verified Silksong PlayMaker AI actions (FsmGameObject.get_Value /
//   Fsm.GetOwnerDefaultTarget) + Walker / WalkerV2 ground AI without mutating FSM Hero variables or
//   moving the local hero, camera, or rescue anchor.
// - Extends AlertRange (IsHeroInRange + Update/GetUnalertTime unalert timer) and transpiles
//   LineOfSightDetector.Update() on authority combat entities so remote teammates naturally wake,
//   keep aggro, and match accurate line-of-sight without false positives or local story triggers.
// - Tracks main Boss FSM decision boundaries via Fsm.EnterState, applies Hit-Aggro Pull from
//   CombatRuntime.AfterDamage, inherits committed targets onto spawned attack projectiles, and
//   syncs Boss target commitments across authority handoffs and late joins.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilkConnect.Combat;
using SilkConnect.Rescue;
using SilkConnect.Room;
using SilkConnect.Scaling;
using UnityEngine;
using UnitySceneManager = UnityEngine.SceneManagement.SceneManager;

namespace SilkConnect.Targeting;

internal static class TargetingRuntime
{
    private sealed class TrackedTarget
    {
        internal readonly EntityTargetState State = new();
        internal bool IsBoss;
        internal string EntityKey = "";
        internal string LastName = "";
        internal double LastBroadcastAt;
        internal int LastBroadcastPlayer = -1;
    }

    private sealed class RemoteCommitment
    {
        internal string Scene = "";
        internal ulong Epoch;
        internal int TargetPlayerId = -1;
        internal double RemainingHoldSeconds;
        internal double ReceivedAt;
    }

    private static readonly Dictionary<MethodBase, string?> TargetFieldFilters = new();
    private static readonly Dictionary<int, TrackedTarget> TrackedByInstanceId = new();
    private static readonly Dictionary<string, RemoteCommitment> RemoteCommitments = new(StringComparer.Ordinal);
    private static readonly List<TargetCandidate> CandidateScratch = new(8);
    private static readonly Dictionary<ushort, GameObject> AvatarScratch = new();
    private static readonly Dictionary<ushort, (string Scene, double SeenAge, ParticipantLife Life)> PeerMetaScratch = new();
    private static readonly List<string> HookedActionNames = new();
    private static readonly List<string> SkippedActionNames = new();

    private static readonly MethodInfo ResolveActionTargetMethod =
        AccessTools.Method(typeof(TargetingRuntime), nameof(ResolveActionTarget))!;
    private static readonly MethodInfo ResolveComponentTargetTransformMethod =
        AccessTools.Method(typeof(TargetingRuntime), nameof(ResolveComponentTargetTransform))!;
    private static readonly MethodInfo ResolveLineOfSightTargetTransformMethod =
        AccessTools.Method(typeof(TargetingRuntime), nameof(ResolveLineOfSightTargetTransform))!;
    private static readonly FieldInfo? AlertRangeInitialParentField = AccessTools.Field(typeof(AlertRange), "initialParent");
    private static readonly FieldInfo? AlertRangeLineOfSightField = AccessTools.Field(typeof(AlertRange), "lineOfSight");
    private static readonly AccessTools.FieldRef<AlertRange, bool>? AlertRangeCountUnalertTimeRef =
        CreateFieldRef<AlertRange, bool>("countUnalertTime");
    private static readonly AccessTools.FieldRef<AlertRange, float>? AlertRangeUnalertTimerRef =
        CreateFieldRef<AlertRange, float>("unalertTimer");
    private static readonly AccessTools.FieldRef<AlertRange, bool>? AlertRangeIsHeroInRangeRef =
        CreateFieldRef<AlertRange, bool>("isHeroInRange");
    private static readonly AccessTools.FieldRef<AlertRange, bool>? AlertRangeHaveLineOfSightRef =
        CreateFieldRef<AlertRange, bool>("haveLineOfSight");
    private static readonly FieldInfo? LosAlertRangesField = AccessTools.Field(typeof(LineOfSightDetector), "alertRanges");
    private static readonly FieldInfo? InitHpField = AccessTools.Field(typeof(HealthManager), "initHp");
    private static readonly FieldInfo? SendDamageToField = AccessTools.Field(typeof(HealthManager), "sendDamageTo");

    private static AccessTools.FieldRef<T, TField>? CreateFieldRef<T, TField>(string fieldName)
    {
        try
        {
            return AccessTools.Field(typeof(T), fieldName) != null
                ? AccessTools.FieldRefAccess<T, TField>(fieldName)
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static readonly DateTime EpochUtc = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static double Now => (DateTime.UtcNow - EpochUtc).TotalSeconds;

    private sealed class ObjectMetaCache
    {
        internal int SceneHandle;
        internal string Path = "";
        internal bool ExcludedNonCombat;
        internal bool HasBossFlag;
        internal bool IsBoss;
    }

    private static readonly ConditionalWeakTable<GameObject, ObjectMetaCache> ObjectMeta = new();
    private static readonly ConditionalWeakTable<AlertRange, Collider2D[]> AlertColliders = new();
    private static int cachedSceneFrame = -1;
    private static string cachedBaseScene = "";
    private static int cachedCandidateFrame = -1;
    private static string cachedCandidateScene = "";
    private static bool cachedCandidateResult, cachedLocalResetting, cachedLocalReturning, cachedLocalAlive;

    private static Harmony? harmony;
    private static Action<string>? logger;
    private static string lastTrackedScene = "";
    private static int lastTrackedVisit;

    // Runtime telemetry for /sctargeting and isolated room tests
    internal static int HookedActionCount => HookedActionNames.Count;
    internal static int SkippedActionCount => SkippedActionNames.Count;
    internal static IReadOnlyList<string> HookedActions => HookedActionNames;
    internal static IReadOnlyList<string> SkippedActions => SkippedActionNames;
    internal static int TotalTargetSwitches { get; private set; }
    internal static int TotalAggroSwitches { get; private set; }
    internal static int TotalCloseSnapSwitches { get; private set; }
    internal static int TotalAlertRangeRemoteHits { get; private set; }
    internal static int TotalUnalertRemoteResets { get; private set; }
    internal static int TotalLineOfSightRedirects { get; private set; }
    internal static int TotalSpawnInheritances { get; private set; }
    internal static int TotalActionRedirects { get; private set; }
    internal static int TotalRemoteRedirects { get; private set; }
    internal static int LineOfSightTranspilerPatches { get; private set; }
    internal static int LastCandidateCount { get; private set; }
    internal static int LastTargetPlayerId { get; private set; } = -1;
    internal static string LastEntityName { get; private set; } = "";
    internal static TargetSwitchReason LastSwitchReason { get; private set; } = TargetSwitchReason.None;

    internal static void Install(Action<string> log)
    {
        if (harmony != null) return;
        logger = log;
        HookedActionNames.Clear();
        SkippedActionNames.Clear();
        TargetFieldFilters.Clear();

        try
        {
            harmony = new Harmony("org.silkconnect.targeting");

            // 1. Main Boss FSM decision boundary observer
            var enterState = AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) });
            if (enterState != null)
            {
                harmony.Patch(enterState, prefix: new HarmonyMethod(typeof(TargetingRuntime), nameof(BeforeFsmEnterState)));
            }

            // 2. Silksong PlayMaker AI target-reading actions (verified against Silksong 1.0.30000 Assembly-CSharp.dll)
            var actionSpecs = new (string TypeName, string MethodName, string? FieldName)[]
            {
                // Position & Distance (read Hero via FsmOwnerDefault or FsmGameObject)
                ("HutongGames.PlayMaker.Actions.GetPosition", "DoGetPosition", null),
                ("HutongGames.PlayMaker.Actions.GetPosition2d", "DoGetPosition", null),
                ("HutongGames.PlayMaker.Actions.GetPosition2D", "DoGetPosition", null),
                ("HutongGames.PlayMaker.Actions.RigidBody2DGetPosition", "DoGet", null),
                ("HutongGames.PlayMaker.Actions.CheckXPosition", "DoCompare", null),
                ("HutongGames.PlayMaker.Actions.CheckYPosition", "DoCompare", null),
                ("HutongGames.PlayMaker.Actions.CheckYPositionV2", "DoCompare", null),
                ("HutongGames.PlayMaker.Actions.GetDistance", "DoGetDistance", "target"),
                ("HutongGames.PlayMaker.Actions.GetDistanceV2", "DoGetDistance", "target"),
                ("HutongGames.PlayMaker.Actions.GetDistanceXYZ", "DoGetDistanceXYZ", "target"),
                ("HutongGames.PlayMaker.Actions.GetXDistance", "DoGetDistance", "target"),
                ("HutongGames.PlayMaker.Actions.GetYDistance", "DoGetDistance", "target"),
                ("HutongGames.PlayMaker.Actions.GetClosestTargetDistanceX", "DoAction", "FromGameObject"),

                // Direction, Facing, LOS & Aiming
                ("HutongGames.PlayMaker.Actions.CheckTargetDirection", "DoCheckDirection", "target"),
                ("HutongGames.PlayMaker.Actions.CheckFacingTarget", "CheckFacing", "target"),
                ("HutongGames.PlayMaker.Actions.CheckPassedTarget", "DoAction", "Target"),
                ("HutongGames.PlayMaker.Actions.MovedPastTargetEvent", "DoAction", "Target"),
                ("CheckLineOfSight", "DoCheck", "To"),
                ("HutongGames.PlayMaker.Actions.FaceObject", "DoFace", "objectB"),
                ("HutongGames.PlayMaker.Actions.FaceObjectV2", "DoFace", "objectB"),
                ("HutongGames.PlayMaker.Actions.FaceObjectV3", "DoFace", "ObjectB"),
                ("HutongGames.PlayMaker.Actions.FaceObjectV4", "DoFace", "ObjectB"),
                ("HutongGames.PlayMaker.Actions.FaceObjectV5", "DoFace", "ObjectB"),
                ("HutongGames.PlayMaker.Actions.FaceObjectAnim", "DoFace", "target"),
                ("HutongGames.PlayMaker.Actions.FaceObjectTk2dSpriteScale", "DoFace", "ObjectB"),
                ("HutongGames.PlayMaker.Actions.GetAngleToTarget", "DoGetAngleToTarget", "targetObject"),
                ("HutongGames.PlayMaker.Actions.GetAngleToTarget2D", "DoGetAngle", "target"),
                ("HutongGames.PlayMaker.Actions.LookAt", "UpdateLookAtPosition", "targetObject"),
                ("HutongGames.PlayMaker.Actions.LookAt2dGameObject", "DoLookAt", "targetObject"),
                ("HutongGames.PlayMaker.Actions.LookAt2dGameObjectSmooth", "DoLookAt", "targetObject"),
                ("HutongGames.PlayMaker.Actions.SmoothLookAt", "DoSmoothLookAt", "targetObject"),
                ("HutongGames.PlayMaker.Actions.SmoothLookAt2d", "DoSmoothLookAt", "targetObject"),
                ("HutongGames.PlayMaker.Actions.FireAtTarget", "DoSetVelocity", "target"),

                // Chasing, Flying, Walking, Fleeing & Buzzing
                ("HutongGames.PlayMaker.Actions.ChaseObject", "DoBuzz", "target"),
                ("HutongGames.PlayMaker.Actions.ChaseObjectV2", "DoChase", "target"),
                ("HutongGames.PlayMaker.Actions.ChaseObjectV3", "DoChase", "target"),
                ("HutongGames.PlayMaker.Actions.ChaseObjectGround", "DoChase", "target"),
                ("HutongGames.PlayMaker.Actions.ChaseObjectVertical", "DoChase", "target"),
                ("HutongGames.PlayMaker.Actions.ChaseObjectSpread", "DoBuzz", "target"),
                ("HutongGames.PlayMaker.Actions.ChaseObjectWisp", "DoChase", "target"),
                ("HutongGames.PlayMaker.Actions.DistanceFly", "DoBuzz", "target"),
                ("HutongGames.PlayMaker.Actions.DistanceFlyV2", "DoBuzz", "target"),
                ("HutongGames.PlayMaker.Actions.DistanceFlyV3", "DoBuzz", "target"),
                ("HutongGames.PlayMaker.Actions.DistanceFlyHorizontal", "DoBuzz", "target"),
                ("HutongGames.PlayMaker.Actions.DistanceFlySmooth", "DoChase", "target"),
                ("HutongGames.PlayMaker.Actions.DistanceWalk", "DoWalk", "target"),
                ("HutongGames.PlayMaker.Actions.DistanceWalkVertical", "DoWalk", "target"),
                ("HutongGames.PlayMaker.Actions.DistanceWalkServitor", "DoWalk", "target"),
                ("HutongGames.PlayMaker.Actions.DistanceWalkServitorV", "DoWalk", "target"),
                ("HutongGames.PlayMaker.Actions.RunAway", "DoChase", "target"),
                ("HutongGames.PlayMaker.Actions.SmoothFlyTo", "DoChase", "target"),
                ("HutongGames.PlayMaker.Actions.FollowTargetPosition", "OnUpdate", "Target"),
                ("HutongGames.PlayMaker.Actions.FollowTargetPositionV2", "OnUpdate", "Target"),
                ("HutongGames.PlayMaker.Actions.SmoothFollowTarget2D", "OnUpdate", "targetObject"),
                ("HutongGames.PlayMaker.Actions.IdleBuzz", "OnEnter", "target"),
                ("HutongGames.PlayMaker.Actions.IdleBuzz", "DoBuzz", "target"),
                ("HutongGames.PlayMaker.Actions.IdleBuzzV2", "OnEnter", "target"),
                ("HutongGames.PlayMaker.Actions.IdleBuzzV2", "DoBuzz", "target"),
                ("HutongGames.PlayMaker.Actions.IdleBuzzV3", "OnEnter", "target"),
                ("HutongGames.PlayMaker.Actions.IdleBuzzV3", "DoBuzz", "target"),
                ("HutongGames.PlayMaker.Actions.IdleBuzzV4", "OnEnter", "target"),
                ("HutongGames.PlayMaker.Actions.IdleBuzzV4", "DoBuzz", "target"),

                // Attack Spawn-At-Target & Target Positioning
                ("HutongGames.PlayMaker.Actions.SpawnObjectFromGlobalPool", "OnEnter", "spawnPoint"),
                ("HutongGames.PlayMaker.Actions.SpawnObjectFromGlobalPoolV2", "OnEnter", "spawnPoint"),
                ("HutongGames.PlayMaker.Actions.SpawnObjectFromGlobalPoolDelay", "OnUpdate", "spawnPoint"),
                ("HutongGames.PlayMaker.Actions.SpawnObjectFromGlobalPoolOverTime", "OnUpdate", "spawnPoint"),
                ("HutongGames.PlayMaker.Actions.SpawnObjectFromGlobalPoolOverTimeV2", "OnUpdate", "spawnPoint"),
                ("HutongGames.PlayMaker.Actions.CreateObject", "OnEnter", "spawnPoint"),
                ("HutongGames.PlayMaker.Actions.CreateObjectV2", "OnEnter", "spawnPoint"),
                ("HutongGames.PlayMaker.Actions.CreateObjectsRandom", "OnEnter", "SpawnPoint"),
                ("HutongGames.PlayMaker.Actions.SetPositionToObject", "DoSetPosition", "targetObject"),
                ("HutongGames.PlayMaker.Actions.SetPositionToObject2D", "DoSetPosition", "targetObject")
            };

            var transpiler = new HarmonyMethod(typeof(TargetingRuntime), nameof(TranspileActionTargetReads));
            foreach (var (typeName, methodName, fieldName) in actionSpecs)
            {
                PatchActionMethod(typeName, methodName, fieldName, transpiler);
            }

            // 3. Silksong native C# perception: AlertRange (range + unalert timer) & LineOfSightDetector
            var alertMethod = AccessTools.Method(typeof(AlertRange), nameof(AlertRange.IsHeroInRange));
            if (alertMethod != null)
            {
                harmony.Patch(alertMethod, postfix: new HarmonyMethod(typeof(TargetingRuntime), nameof(AfterAlertRangeIsHeroInRange)));
                HookedActionNames.Add("AlertRange.IsHeroInRange");
            }
            var alertUpdateMethod = AccessTools.Method(typeof(AlertRange), "Update");
            if (alertUpdateMethod != null && AlertRangeCountUnalertTimeRef != null && AlertRangeUnalertTimerRef != null)
            {
                harmony.Patch(alertUpdateMethod, postfix: new HarmonyMethod(typeof(TargetingRuntime), nameof(AfterAlertRangeUpdate)));
                HookedActionNames.Add("AlertRange.Update");
            }
            var alertUnalertMethod = AccessTools.Method(typeof(AlertRange), nameof(AlertRange.GetUnalertTime));
            if (alertUnalertMethod != null && AlertRangeCountUnalertTimeRef != null && AlertRangeUnalertTimerRef != null)
            {
                harmony.Patch(alertUnalertMethod, postfix: new HarmonyMethod(typeof(TargetingRuntime), nameof(AfterAlertRangeGetUnalertTime)));
                HookedActionNames.Add("AlertRange.GetUnalertTime");
            }
            LineOfSightTranspilerPatches = 0;
            var losMethod = AccessTools.Method(typeof(LineOfSightDetector), "Update");
            if (losMethod != null)
            {
                harmony.Patch(losMethod, transpiler: new HarmonyMethod(typeof(TargetingRuntime), nameof(TranspileLineOfSightHeroTransform)));
                if (LineOfSightTranspilerPatches > 0)
                {
                    HookedActionNames.Add("LineOfSightDetector.Update");
                }
                else
                {
                    SkippedActionNames.Add("LineOfSightDetector.Update (no HeroController.transform read matched)");
                    log("[targeting] los.transpilerMismatch no HeroController.transform read found in LineOfSightDetector.Update");
                }
            }

            // 4. Silksong native C# ground walkers: Walker & WalkerV2
            PatchWalkerTargets();

            // 5. Additional targeting actions verified in 47-Boss static scan:
            //    FindClosest (23.4%), GetHeroCState/GetHeroCStateEvent (53.2%).
            //    Note: GetHero / FindGameObject intentionally retain local HeroController so
            //    all 46 downstream transpiled actions dynamically resolve per-action targets.
            if (AccessTools.Method(typeof(HutongGames.PlayMaker.Actions.FindClosest), "DoFindClosest") is { } findClosest)
            {
                harmony.Patch(findClosest, postfix: new HarmonyMethod(typeof(TargetingRuntime), nameof(AfterFindClosest)));
                HookedActionNames.Add("FindClosest.DoFindClosest");
            }
            if (AccessTools.Method(typeof(HutongGames.PlayMaker.Actions.GetHeroCState), "DoAction") is { } getHeroCState)
            {
                harmony.Patch(getHeroCState, postfix: new HarmonyMethod(typeof(TargetingRuntime), nameof(AfterGetHeroCState)));
                HookedActionNames.Add("GetHeroCState.DoAction");
            }
            if (AccessTools.Method(typeof(HutongGames.PlayMaker.Actions.GetHeroCStateEvent), "DoAction") is { } getHeroCStateEvent)
            {
                harmony.Patch(getHeroCStateEvent, prefix: new HarmonyMethod(typeof(TargetingRuntime), nameof(BeforeGetHeroCStateEvent)));
                HookedActionNames.Add("GetHeroCStateEvent.DoAction");
            }

            log($"[targeting] runtime.installed hooked={HookedActionNames.Count} skipped={SkippedActionNames.Count}");
        }
        catch (Exception ex)
        {
            log($"[targeting] runtime.installError {ex.GetType().Name}:{ex.Message}");
            Uninstall();
        }
    }

    internal static void Uninstall()
    {
        harmony?.UnpatchSelf();
        harmony = null;
        TargetFieldFilters.Clear();
        ResetAll();
    }

    internal static void ResetAll()
    {
        TrackedByInstanceId.Clear();
        RemoteCommitments.Clear();
        cachedSceneFrame = cachedCandidateFrame = -1;
        cachedBaseScene = cachedCandidateScene = "";
        ResetTelemetry();
    }

    internal static void ResetTelemetry()
    {
        TotalTargetSwitches = 0;
        TotalAggroSwitches = 0;
        TotalCloseSnapSwitches = 0;
        TotalAlertRangeRemoteHits = 0;
        TotalUnalertRemoteResets = 0;
        TotalLineOfSightRedirects = 0;
        TotalSpawnInheritances = 0;
        TotalActionRedirects = 0;
        TotalRemoteRedirects = 0;
        LastTargetPlayerId = -1;
        LastEntityName = "";
        LastSwitchReason = TargetSwitchReason.None;
    }

    internal static void NotifyAuthorityHit(HealthManager health, ushort attackerPlayerId)
    {
        if (health == null) return;
        var client = TargetingPlugin.Client;
        if (client == null || !client.IsConnected) return;
        if (CombatRuntime.IsManagedReplica(health)) return;

        var target = ResolveDamageOwner(health);
        if (target == null || target.isDead) return;

        string localScene = ResolveLocalBaseScene();
        var room = RoomPlugin.Client;
        string session = room?.SessionId ?? "";
        int visit = room?.CurrentVisit ?? 0;
        if (string.IsNullOrEmpty(localScene)) return;

        EnsureSceneScope(localScene, visit);
        ulong epoch = CombatRuntime.ResolveCombatEpoch(target.gameObject);

        int id = target.gameObject.GetInstanceID();
        if (!TrackedByInstanceId.TryGetValue(id, out var tracked))
        {
            tracked = CreateTracked(target.gameObject, target);
            tracked.State.Reset(session, visit, epoch);
            TrackedByInstanceId[id] = tracked;
        }
        else if (!tracked.State.MatchesScope(session, visit, epoch))
        {
            tracked.State.Reset(session, visit, epoch, tracked.State.Inherited);
        }
        tracked.State.RecordHitAggro(attackerPlayerId, Now);
        if (TestRuntime.IsRoomTest)
            logger?.Invoke($"[targeting] aggro.hit entity=\"{target.gameObject.name}\" attacker={attackerPlayerId} isBoss={tracked.IsBoss}");
    }

    private static void EnsureSceneScope(string localScene, int visit)
    {
        if (visit != lastTrackedVisit || !string.Equals(localScene, lastTrackedScene, StringComparison.Ordinal))
        {
            TrackedByInstanceId.Clear();
            lastTrackedVisit = visit;
            lastTrackedScene = localScene;
        }
    }

    internal static void NotifyAuthoritySpawn(GameObject? parent, GameObject? spawned)
    {
        if (parent == null || spawned == null || ReferenceEquals(parent, spawned)) return;
        var client = TargetingPlugin.Client;
        if (client == null || !client.IsConnected || !client.ActiveSettings.FlexibleTargeting) return;

        int parentId = parent.GetInstanceID();
        if (!TrackedByInstanceId.TryGetValue(parentId, out var parentTracked)) return;
        if (!parentTracked.IsBoss || parentTracked.State.TargetPlayerId < 0) return;

        // Only inherit onto non-Boss attack sub-objects / projectiles.
        var spawnedHm = spawned.GetComponent<HealthManager>();
        if (spawnedHm != null && IsBossObject(spawned, spawnedHm)) return;

        int childId = spawned.GetInstanceID();
        if (!TrackedByInstanceId.TryGetValue(childId, out var childTracked))
        {
            childTracked = new TrackedTarget
            {
                IsBoss = true,
                EntityKey = BuildHierarchyPath(spawned.transform),
                LastName = spawned.name
            };
            TrackedByInstanceId[childId] = childTracked;
        }
        childTracked.State.ApplyInherited(
            parentTracked.State.TargetPlayerId,
            parentTracked.State.Session,
            parentTracked.State.Visit,
            parentTracked.State.Epoch);
        TotalSpawnInheritances++;
    }

    internal static void ReceiveRemoteCommitment(TargetCommitmentPacket packet)
    {
        if (packet == null || string.IsNullOrEmpty(packet.Scene) || string.IsNullOrEmpty(packet.EntityKey)) return;
        string key = packet.Scene + "|" + packet.EntityKey;
        if (packet.TargetPlayerId < 0)
        {
            RemoteCommitments.Remove(key);
            return;
        }
        if (!RemoteCommitments.ContainsKey(key) && RemoteCommitments.Count >= TargetingServer.CommitmentCapacity)
        {
            double now = Now;
            foreach (var expired in RemoteCommitments.Where(pair =>
                pair.Value.ReceivedAt + pair.Value.RemainingHoldSeconds <= now).Select(pair => pair.Key).ToArray())
                RemoteCommitments.Remove(expired);
            if (RemoteCommitments.Count >= TargetingServer.CommitmentCapacity) return;
        }
        RemoteCommitments[key] = new RemoteCommitment
        {
            Scene = packet.Scene,
            Epoch = packet.Epoch,
            TargetPlayerId = packet.TargetPlayerId,
            RemainingHoldSeconds = packet.RemainingHoldMs / 1000.0,
            ReceivedAt = Now
        };
    }

    internal static string DescribeTrackedEntities()
    {
        if (TrackedByInstanceId.Count == 0) return "none";
        var sb = new StringBuilder();
        int shown = 0;
        foreach (var kv in TrackedByInstanceId)
        {
            var t = kv.Value;
            if (t.State.TargetPlayerId < 0) continue;
            if (shown > 0) sb.Append(';');
            sb.Append(t.LastName).Append(t.IsBoss ? "(B)" : "(O)").Append("->P").Append(t.State.TargetPlayerId);
            shown++;
            if (shown >= 6) break;
        }
        return shown == 0 ? "none" : sb.ToString();
    }

    internal static int ResolveDebugTargetFor(GameObject obj, bool decisionBoundary, out TargetSwitchReason reason, out bool isBoss)
    {
        reason = TargetSwitchReason.None;
        isBoss = false;
        if (obj == null) return -1;
        var resolved = EvaluateForObject(obj, decisionBoundary, out int chosenId, out reason, out isBoss);
        return resolved != null ? chosenId : -1;
    }

    internal static string DescribePerceptionForTest(GameObject obj)
    {
        if (!TestRuntime.IsRoomTest || obj == null) return "unavailable";
        bool eligible = IsEligibleAuthorityCombatant(obj, out var combatRoot);
        var hm = (combatRoot ?? obj).GetComponent<HealthManager>();
        bool isBoss = IsBossObject(combatRoot ?? obj, hm);

        var sb = new StringBuilder(256);
        sb.Append("eligible=").Append(eligible).Append(" isBoss=").Append(isBoss);

        var los = obj.GetComponent<LineOfSightDetector>() ?? obj.GetComponentInChildren<LineOfSightDetector>(true);
        if (los != null)
        {
            var losRanges = LosAlertRangesField?.GetValue(los) as AlertRange[];
            var hero = HeroController.UnsafeInstance;
            int losTargetId = -1;
            bool localClearLos = false;
            bool remoteClearLos = false;
            Vector2 rayOrigin = los.transform.position;
            if (hero != null)
            {
                localClearLos = !Physics2D.Linecast(rayOrigin, hero.transform.position, 1 << 8);
                var tr = ResolveLineOfSightTargetTransformCore(hero.transform, los, countTelemetry: false);
                if (tr != null)
                {
                    foreach (var kv in AvatarScratch)
                    {
                        if (kv.Value != null && ReferenceEquals(kv.Value.transform, tr))
                        {
                            losTargetId = kv.Key;
                            break;
                        }
                    }
                }
                for (int i = 0; i < CandidateScratch.Count; i++)
                {
                    var c = CandidateScratch[i];
                    if (c.IsLocal) continue;
                    if (!Physics2D.Linecast(rayOrigin, new Vector2(c.X, c.Y), 1 << 8))
                    {
                        remoteClearLos = true;
                        break;
                    }
                }
            }
            sb.Append(" hasLos=True canSeeHero=").Append(los.CanSeeHero)
              .Append(" losRanges=").Append(losRanges?.Length ?? 0)
              .Append(" losTarget=").Append(losTargetId)
              .Append(" localClearLos=").Append(localClearLos)
              .Append(" remoteClearLos=").Append(remoteClearLos);
        }
        else
        {
            sb.Append(" hasLos=False");
        }

        var ranges = obj.GetComponentsInChildren<AlertRange>(true);
        sb.Append(" rangeCount=").Append(ranges.Length).Append(" ranges=\"");
        for (int i = 0; i < ranges.Length; i++)
        {
            var r = ranges[i];
            if (r == null) continue;
            if (i > 0) sb.Append(';');
            bool inRange = r.IsHeroInRange();
            bool nativeIn = AlertRangeIsHeroInRangeRef != null && AlertRangeIsHeroInRangeRef(r);
            bool cnt = AlertRangeCountUnalertTimeRef != null && AlertRangeCountUnalertTimeRef(r);
            float rawTimer = AlertRangeUnalertTimerRef != null ? AlertRangeUnalertTimerRef(r) : -1f;
            float apiTimer = r.GetUnalertTime();
            sb.Append(r.gameObject.name)
              .Append("(in=").Append(inRange)
              .Append(",native=").Append(nativeIn)
              .Append(",cnt=").Append(cnt)
              .Append(",u=").Append(apiTimer.ToString("F2", System.Globalization.CultureInfo.InvariantCulture))
              .Append(",raw=").Append(rawTimer.ToString("F2", System.Globalization.CultureInfo.InvariantCulture))
              .Append(",los=").Append(r.ChecksLineOfSight)
              .Append(')');
        }
        sb.Append('"');
        return sb.ToString();
    }

    // --- Harmony Transpilers & Hooks ---

    private static void PatchActionMethod(string typeName, string methodName, string? fieldName, HarmonyMethod transpiler)
    {
        try
        {
            var type = AccessTools.TypeByName(typeName);
            if (type == null)
            {
                SkippedActionNames.Add($"{typeName} (missing type)");
                return;
            }
            var method = AccessTools.Method(type, methodName);
            if (method == null || method.GetMethodBody() == null)
            {
                SkippedActionNames.Add($"{type.Name}.{methodName} (missing method)");
                return;
            }
            TargetFieldFilters[method] = fieldName;
            harmony!.Patch(method, transpiler: transpiler);
            HookedActionNames.Add($"{type.Name}.{methodName}");
        }
        catch (Exception ex)
        {
            SkippedActionNames.Add($"{typeName}.{methodName} ({ex.GetType().Name})");
        }
    }

    private static IEnumerable<CodeInstruction> TranspileActionTargetReads(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        TargetFieldFilters.TryGetValue(original, out var fieldFilter);
        var list = new List<CodeInstruction>(instructions);
        var output = new List<CodeInstruction>(list.Count + 8);

        for (int i = 0; i < list.Count; i++)
        {
            var inst = list[i];
            output.Add(inst);

            if ((inst.opcode == OpCodes.Call || inst.opcode == OpCodes.Callvirt) && inst.operand is MethodInfo mi)
            {
                bool isFsmGoValue = mi.DeclaringType == typeof(FsmGameObject) && mi.Name == "get_Value" &&
                    (fieldFilter == null || (i > 0 && list[i - 1].operand is FieldInfo fi && string.Equals(fi.Name, fieldFilter, StringComparison.Ordinal)));
                bool isOwnerDefault = fieldFilter == null && mi.DeclaringType == typeof(Fsm) && mi.Name == "GetOwnerDefaultTarget";

                if (isFsmGoValue || isOwnerDefault)
                {
                    output.Add(new CodeInstruction(OpCodes.Ldarg_0));
                    output.Add(new CodeInstruction(OpCodes.Call, ResolveActionTargetMethod));
                }
            }
        }
        return output;
    }

    private static void PatchWalkerTargets()
    {
        try
        {
            var walkerUpdate = AccessTools.Method(typeof(Walker), "UpdateWalking");
            if (walkerUpdate != null)
            {
                harmony!.Patch(walkerUpdate, transpiler: new HarmonyMethod(typeof(TargetingRuntime), nameof(TranspileWalkerHeroTransform)));
                HookedActionNames.Add("Walker.UpdateWalking");
            }
        }
        catch (Exception ex)
        {
            SkippedActionNames.Add($"Walker.UpdateWalking ({ex.GetType().Name})");
        }

        try
        {
            Type? iterType = null;
            foreach (var nt in typeof(WalkerV2).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (nt.Name.Contains("Walking")) { iterType = nt; break; }
            }
            var moveNext = iterType != null ? AccessTools.Method(iterType, "MoveNext") : null;
            if (moveNext != null)
            {
                harmony!.Patch(moveNext, transpiler: new HarmonyMethod(typeof(TargetingRuntime), nameof(TranspileWalkerV2HeroTransform)));
                HookedActionNames.Add("WalkerV2.Walking");
            }
        }
        catch (Exception ex)
        {
            SkippedActionNames.Add($"WalkerV2.Walking ({ex.GetType().Name})");
        }
    }

    private static IEnumerable<CodeInstruction> TranspileWalkerHeroTransform(IEnumerable<CodeInstruction> instructions)
    {
        var heroField = AccessTools.Field(typeof(Walker), "hero");
        var getTransform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
        var list = new List<CodeInstruction>(instructions);
        var output = new List<CodeInstruction>(list.Count + 4);
        for (int i = 0; i < list.Count; i++)
        {
            var inst = list[i];
            output.Add(inst);
            if (heroField != null && getTransform != null &&
                i > 0 && list[i - 1].opcode == OpCodes.Ldfld && ReferenceEquals(list[i - 1].operand, heroField) &&
                (inst.opcode == OpCodes.Callvirt || inst.opcode == OpCodes.Call) && ReferenceEquals(inst.operand, getTransform))
            {
                output.Add(new CodeInstruction(OpCodes.Ldarg_0));
                output.Add(new CodeInstruction(OpCodes.Call, ResolveComponentTargetTransformMethod));
            }
        }
        return output;
    }

    private static IEnumerable<CodeInstruction> TranspileWalkerV2HeroTransform(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var heroField = AccessTools.Field(typeof(WalkerV2), "hero");
        var thisField = original.DeclaringType != null ? AccessTools.Field(original.DeclaringType, "<>4__this") : null;
        var list = new List<CodeInstruction>(instructions);
        var output = new List<CodeInstruction>(list.Count + 4);
        for (int i = 0; i < list.Count; i++)
        {
            var inst = list[i];
            output.Add(inst);
            if (heroField != null && thisField != null &&
                inst.opcode == OpCodes.Ldfld && ReferenceEquals(inst.operand, heroField))
            {
                output.Add(new CodeInstruction(OpCodes.Ldarg_0));
                output.Add(new CodeInstruction(OpCodes.Ldfld, thisField));
                output.Add(new CodeInstruction(OpCodes.Call, ResolveComponentTargetTransformMethod));
            }
        }
        return output;
    }

    private static void BeforeFsmEnterState(Fsm __instance, FsmState state)
    {
        if (__instance == null || state == null || __instance.GameObject == null) return;
        var client = TargetingPlugin.Client;
        if (client == null || !client.IsConnected || !client.ActiveSettings.FlexibleTargeting) return;
        if (!TargetingRules.IsMainBossControlFsm(__instance.Name)) return;
        if (!TargetingRules.IsBossDecisionState(state.Name)) return;

        var owner = __instance.GameObject;
        if (CombatRuntime.IsAnyReplicaObject(owner)) return;
        var hm = owner.GetComponent<HealthManager>() ?? owner.GetComponentInParent<HealthManager>();
        if (hm == null || hm.isDead) return;
        if (!IsBossObject(owner, hm)) return;
        if (!CombatRuntime.IsManagedAuthorityObject(owner)) return;

        EvaluateForObject(hm.gameObject, decisionBoundary: true, out _, out _, out _);
    }

    private static void AfterAlertRangeIsHeroInRange(AlertRange __instance, ref bool __result)
    {
        if (__result || __instance == null) return;
        var client = TargetingPlugin.Client;
        if (client == null || !client.IsConnected || !client.ActiveSettings.FlexibleTargeting) return;

        var owner = ResolveAlertRangeOwner(__instance);
        if (owner == null || !IsEligibleAuthorityCombatant(owner, out _)) return;

        if (AnyRemotePeerInsideAlertRange(__instance))
        {
            __result = true;
            TotalAlertRangeRemoteHits++;
        }
    }

    private static void AfterAlertRangeUpdate(AlertRange __instance)
    {
        if (__instance == null || AlertRangeCountUnalertTimeRef == null || AlertRangeUnalertTimerRef == null) return;
        bool countUnalert = AlertRangeCountUnalertTimeRef(__instance);
        if (!countUnalert) return;
        float current = AlertRangeUnalertTimerRef(__instance);
        if (current <= 0f) return;

        var client = TargetingPlugin.Client;
        if (client == null || !client.IsConnected || !client.ActiveSettings.FlexibleTargeting) return;

        var owner = ResolveAlertRangeOwner(__instance);
        if (owner == null || !IsEligibleAuthorityCombatant(owner, out _)) return;

        bool remoteInRange = AnyRemotePeerInsideAlertRange(__instance);
        float resolved = TargetingRules.ResolveUnalertTimer(current, countUnalert, client.ActiveSettings.FlexibleTargeting, remoteInRange);
        if (resolved != current)
        {
            AlertRangeUnalertTimerRef(__instance) = resolved;
            TotalUnalertRemoteResets++;
        }
    }

    private static void AfterAlertRangeGetUnalertTime(AlertRange __instance, ref float __result)
    {
        if (__instance == null || __result <= 0f || AlertRangeCountUnalertTimeRef == null || AlertRangeUnalertTimerRef == null) return;
        bool countUnalert = AlertRangeCountUnalertTimeRef(__instance);
        if (!countUnalert) return;

        var client = TargetingPlugin.Client;
        if (client == null || !client.IsConnected || !client.ActiveSettings.FlexibleTargeting) return;

        var owner = ResolveAlertRangeOwner(__instance);
        if (owner == null || !IsEligibleAuthorityCombatant(owner, out _)) return;

        bool remoteInRange = AnyRemotePeerInsideAlertRange(__instance);
        float resolved = TargetingRules.ResolveUnalertTimer(__result, countUnalert, client.ActiveSettings.FlexibleTargeting, remoteInRange);
        if (resolved != __result)
        {
            AlertRangeUnalertTimerRef(__instance) = resolved;
            __result = resolved;
            TotalUnalertRemoteResets++;
        }
    }

    private static IEnumerable<CodeInstruction> TranspileLineOfSightHeroTransform(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var getTransform = AccessTools.PropertyGetter(typeof(Component), nameof(Component.transform));
        var getHeroInstance = AccessTools.PropertyGetter(typeof(HeroController), nameof(HeroController.instance));
        var locals = original.GetMethodBody()?.LocalVariables;
        var list = new List<CodeInstruction>(instructions);
        var output = new List<CodeInstruction>(list.Count + 4);
        int injected = 0;

        for (int i = 0; i < list.Count; i++)
        {
            var inst = list[i];
            output.Add(inst);

            if (getTransform != null && i > 0 &&
                (inst.opcode == OpCodes.Callvirt || inst.opcode == OpCodes.Call) &&
                ReferenceEquals(inst.operand, getTransform))
            {
                var prev = list[i - 1];
                bool isHeroLocal = TryGetLocalIndex(prev, out int localIdx) &&
                                   locals != null && localIdx >= 0 && localIdx < locals.Count &&
                                   locals[localIdx].LocalType == typeof(HeroController);
                bool isDirectHeroCall = getHeroInstance != null &&
                                        (prev.opcode == OpCodes.Call || prev.opcode == OpCodes.Callvirt) &&
                                        ReferenceEquals(prev.operand, getHeroInstance);
                if (isHeroLocal || isDirectHeroCall)
                {
                    output.Add(new CodeInstruction(OpCodes.Ldarg_0));
                    output.Add(new CodeInstruction(OpCodes.Call, ResolveLineOfSightTargetTransformMethod));
                    injected++;
                }
            }
        }

        LineOfSightTranspilerPatches = injected;
        return output;
    }

    private static bool TryGetLocalIndex(CodeInstruction inst, out int index)
    {
        if (inst.opcode == OpCodes.Ldloc_0) { index = 0; return true; }
        if (inst.opcode == OpCodes.Ldloc_1) { index = 1; return true; }
        if (inst.opcode == OpCodes.Ldloc_2) { index = 2; return true; }
        if (inst.opcode == OpCodes.Ldloc_3) { index = 3; return true; }
        if (inst.opcode == OpCodes.Ldloc_S || inst.opcode == OpCodes.Ldloc)
        {
            if (inst.operand is LocalBuilder lb) { index = lb.LocalIndex; return true; }
            if (inst.operand is LocalVariableInfo lvi) { index = lvi.LocalIndex; return true; }
            if (inst.operand is int i) { index = i; return true; }
            if (inst.operand is byte b) { index = b; return true; }
            if (inst.operand is sbyte sb) { index = sb; return true; }
        }
        index = -1;
        return false;
    }

    public static Transform? ResolveLineOfSightTargetTransform(Transform? original, LineOfSightDetector? detector) =>
        ResolveLineOfSightTargetTransformCore(original, detector, countTelemetry: true);

    private static Transform? ResolveLineOfSightTargetTransformCore(Transform? original, LineOfSightDetector? detector, bool countTelemetry)
    {
        if (original == null || detector == null) return original;
        var hero = HeroController.UnsafeInstance;
        if (hero == null || !ReferenceEquals(original, hero.transform)) return original;

        var client = TargetingPlugin.Client;
        if (client == null || !client.IsConnected) return original;

        var owner = ResolveLineOfSightOwner(detector);
        if (owner == null) return original;

        var resolved = EvaluateForObject(owner, decisionBoundary: false, out int chosenId, out _, out _);
        if (resolved == null || chosenId < 0) return original;

        AlertRange[]? ranges = LosAlertRangesField?.GetValue(detector) as AlertRange[];
        bool hasAlertRanges = ranges != null && ranges.Length > 0;
        Vector2 rayOrigin = detector.transform.position;
        Vector2 chosenPos = resolved.transform.position;

        bool chosenInside = !hasAlertRanges;
        bool chosenHasClearLos = !Physics2D.Linecast(rayOrigin, chosenPos, 1 << 8);
        int nearestVisibleInRangeId = -1;
        int nearestInRangeId = -1;

        string localScene = ResolveLocalBaseScene();
        if (!string.IsNullOrEmpty(localScene) && CollectCandidates(localScene, hero, out bool localResetting, out bool localReturning, out _))
        {
            if (hasAlertRanges)
            {
                for (int i = 0; i < CandidateScratch.Count; i++)
                {
                    var c = CandidateScratch[i];
                    if (c.PlayerId != chosenId) continue;
                    if (TargetingRules.IsCandidateValid(in c, localScene, localResetting, localReturning) &&
                        IsCandidateInsideAnyAlertRange(ranges!, in c))
                    {
                        chosenInside = true;
                    }
                    break;
                }
            }

            // Only scan alternative candidates when the chosen target is occluded or outside asymmetric alert ranges.
            if (!chosenInside || !chosenHasClearLos)
            {
                Vector3 originPos = owner.transform.position;
                float nearestVisibleDistSq = float.MaxValue;
                float nearestInRangeDistSq = float.MaxValue;

                for (int i = 0; i < CandidateScratch.Count; i++)
                {
                    var c = CandidateScratch[i];
                    if (!TargetingRules.IsCandidateValid(in c, localScene, localResetting, localReturning)) continue;
                    if (hasAlertRanges && !IsCandidateInsideAnyAlertRange(ranges!, in c)) continue;

                    float dSq = TargetingRules.SqrDistance(originPos.x, originPos.y, c.X, c.Y);
                    if (dSq < nearestInRangeDistSq || (dSq == nearestInRangeDistSq && (nearestInRangeId < 0 || c.PlayerId < nearestInRangeId)))
                    {
                        nearestInRangeDistSq = dSq;
                        nearestInRangeId = c.PlayerId;
                    }

                    bool clearLos = c.PlayerId == chosenId
                        ? chosenHasClearLos
                        : !Physics2D.Linecast(rayOrigin, new Vector2(c.X, c.Y), 1 << 8);
                    if (clearLos &&
                        (dSq < nearestVisibleDistSq || (dSq == nearestVisibleDistSq && (nearestVisibleInRangeId < 0 || c.PlayerId < nearestVisibleInRangeId))))
                    {
                        nearestVisibleDistSq = dSq;
                        nearestVisibleInRangeId = c.PlayerId;
                    }
                }
            }
        }

        int finalId = TargetingRules.SelectLineOfSightTargetPlayerId(
            chosenId, hasAlertRanges, chosenInside, chosenHasClearLos, nearestVisibleInRangeId, nearestInRangeId);
        if (finalId < 0) return original;

        GameObject? targetObj = finalId == chosenId
            ? resolved
            : (AvatarScratch.TryGetValue((ushort)finalId, out var avatar) && avatar != null && avatar.activeInHierarchy ? avatar : resolved);
        if (targetObj == null) return original;

        if (countTelemetry && !ReferenceEquals(targetObj.transform, original)) TotalLineOfSightRedirects++;
        return targetObj.transform;
    }

    private static void AfterFindClosest(HutongGames.PlayMaker.Actions.FindClosest __instance)
    {
        if (__instance?.storeObject == null || __instance.storeObject.IsNone) return;
        var current = __instance.storeObject.Value;
        var hero = HeroController.UnsafeInstance;
        if (hero == null || current == null || !ReferenceEquals(current, hero.gameObject)) return;
        var redirected = ResolveActionTarget(current, __instance);
        if (redirected == null || ReferenceEquals(redirected, current)) return;
        __instance.storeObject.Value = redirected;
        if (__instance.storeDistance != null && !__instance.storeDistance.IsNone)
        {
            var origin = __instance.Fsm?.GetOwnerDefaultTarget(__instance.gameObject);
            if (origin != null)
                __instance.storeDistance.Value = Vector3.Distance(origin.transform.position, redirected.transform.position);
        }
    }

    private static bool IsRemoteTargetAliveOverride(FsmStateAction action, string? varName)
    {
        if (string.IsNullOrEmpty(varName)) return false;
        if (varName is not ("dead" or "hazardDeath" or "hazardRespawning")) return false;
        var owner = action.Fsm?.GameObject;
        var hero = HeroController.UnsafeInstance;
        if (owner == null || hero == null) return false;
        var resolved = EvaluateForObject(owner, decisionBoundary: false, out _, out _, out _);
        return resolved != null && !ReferenceEquals(resolved, hero.gameObject);
    }

    private static void AfterGetHeroCState(HutongGames.PlayMaker.Actions.GetHeroCState __instance)
    {
        if (__instance?.StoreValue == null || __instance.StoreValue.IsNone || !__instance.StoreValue.Value) return;
        if (IsRemoteTargetAliveOverride(__instance, __instance.VariableName?.Value))
            __instance.StoreValue.Value = false;
    }

    private static bool BeforeGetHeroCStateEvent(HutongGames.PlayMaker.Actions.GetHeroCStateEvent __instance)
    {
        if (__instance == null || !IsRemoteTargetAliveOverride(__instance, __instance.VariableName?.Value)) return true;
        if (__instance.StoreValue != null && !__instance.StoreValue.IsNone)
            __instance.StoreValue.Value = false;
        if (__instance.FalseEvent != null)
            __instance.Fsm?.Event(__instance.FalseEvent);
        return false;
    }

    // --- Core Resolution Helpers (invoked from transpiled IL) ---

    public static GameObject? ResolveActionTarget(GameObject? original, FsmStateAction? action)
    {
        if (original == null || action == null) return original;
        var hero = HeroController.UnsafeInstance;
        if (hero == null || !ReferenceEquals(original, hero.gameObject)) return original;

        var owner = action.Fsm?.GameObject;
        if (owner == null) return original;

        var resolved = EvaluateForObject(owner, decisionBoundary: false, out _, out _, out _);
        if (resolved != null)
        {
            TotalActionRedirects++;
            if (!ReferenceEquals(resolved, original)) TotalRemoteRedirects++;
            return resolved;
        }
        return original;
    }

    public static Transform? ResolveComponentTargetTransform(Transform? original, Component? owner)
    {
        if (original == null || owner == null) return original;
        var hero = HeroController.UnsafeInstance;
        if (hero == null || !ReferenceEquals(original, hero.transform)) return original;

        var resolved = EvaluateForObject(owner.gameObject, decisionBoundary: false, out _, out _, out _);
        if (resolved != null)
        {
            TotalActionRedirects++;
            if (!ReferenceEquals(resolved.transform, original)) TotalRemoteRedirects++;
            return resolved.transform;
        }
        return original;
    }

    private static GameObject? EvaluateForObject(
        GameObject owner,
        bool decisionBoundary,
        out int chosenPlayerId,
        out TargetSwitchReason reason,
        out bool isBoss)
    {
        chosenPlayerId = -1;
        reason = TargetSwitchReason.None;
        isBoss = false;

        var client = TargetingPlugin.Client;
        if (client == null || !client.IsConnected) return null;

        if (!IsEligibleAuthorityCombatant(owner, out var combatRoot))
            return null;

        var hero = HeroController.UnsafeInstance;
        string localScene = ResolveLocalBaseScene();
        if (string.IsNullOrEmpty(localScene)) return null;

        var room = RoomPlugin.Client;
        string session = room?.SessionId ?? "";
        int visit = room?.CurrentVisit ?? 0;
        EnsureSceneScope(localScene, visit);

        if (!CollectCandidates(localScene, hero, out bool localResetting, out bool localReturning, out bool localAlive))
            return null;
        LastCandidateCount = CandidateScratch.Count;

        var hm = combatRoot.GetComponent<HealthManager>();
        isBoss = IsBossObject(combatRoot, hm);
        int instanceId = combatRoot.GetInstanceID();

        if (!TrackedByInstanceId.TryGetValue(instanceId, out var tracked))
        {
            tracked = CreateTracked(combatRoot, hm);
            tracked.IsBoss = isBoss;
            TrackedByInstanceId[instanceId] = tracked;
        }
        else
        {
            tracked.IsBoss = isBoss;
        }

        ulong epoch = CombatRuntime.ResolveCombatEpoch(combatRoot);
        double now = Now;

        // Apply any synced remote commitment (from previous authority / late join) if our state is fresh.
        if (isBoss && tracked.State.TargetPlayerId < 0 && !tracked.State.Inherited)
        {
            string remoteKey = localScene + "|" + tracked.EntityKey;
            if (RemoteCommitments.TryGetValue(remoteKey, out var rc) && rc.Epoch == epoch)
            {
                double elapsed = Math.Max(0.0, now - rc.ReceivedAt);
                double rem = Math.Max(0.0, rc.RemainingHoldSeconds - elapsed);
                if (tracked.State.ApplyRemoteSync(rc.TargetPlayerId, rem, now, session, visit, epoch))
                {
                    LastSwitchReason = TargetSwitchReason.RemoteSync;
                }
            }
        }

        Vector3 pos = combatRoot.transform.position;
        int prevPlayer = tracked.State.TargetPlayerId;

        if (isBoss)
        {
            chosenPlayerId = TargetingRules.EvaluateBossTarget(
                client.ActiveSettings,
                tracked.State,
                pos.x,
                pos.y,
                localScene,
                localResetting,
                localReturning,
                localAlive,
                CandidateScratch,
                decisionBoundary,
                now,
                session,
                visit,
                epoch,
                out reason);
        }
        else
        {
            chosenPlayerId = TargetingRules.EvaluateOrdinaryTarget(
                client.ActiveSettings,
                tracked.State,
                pos.x,
                pos.y,
                localScene,
                localResetting,
                localReturning,
                CandidateScratch,
                now,
                session,
                visit,
                epoch,
                out reason);
        }

        if (chosenPlayerId < 0) return null;

        bool changed = chosenPlayerId != prevPlayer;
        if (changed)
        {
            TotalTargetSwitches++;
            if (reason == TargetSwitchReason.HitAggro) TotalAggroSwitches++;
            else if (reason == TargetSwitchReason.CloseSnap) TotalCloseSnapSwitches++;
            LastTargetPlayerId = chosenPlayerId;
            LastEntityName = tracked.LastName;
            LastSwitchReason = reason;
        }

        // Sync Boss target commitment on change or periodic refresh so authority handoff preserves mid-fight target.
        if (isBoss && !tracked.State.Inherited &&
            (changed || tracked.LastBroadcastPlayer != chosenPlayerId || now - tracked.LastBroadcastAt >= 1.2))
        {
            tracked.LastBroadcastAt = now;
            tracked.LastBroadcastPlayer = chosenPlayerId;
            double remaining = Math.Max(0.0, tracked.State.HoldUntil - now);
            client.SendCommitment(localScene, tracked.EntityKey, epoch, chosenPlayerId, remaining);
        }

        return AvatarScratch.TryGetValue((ushort)chosenPlayerId, out var avatar) && avatar != null && avatar.activeInHierarchy
            ? avatar
            : null;
    }

    private static ObjectMetaCache GetObjectMeta(GameObject owner)
    {
        int sceneHandle = owner.scene.handle;
        if (ObjectMeta.TryGetValue(owner, out var meta) && meta.SceneHandle == sceneHandle) return meta;
        string path = BuildHierarchyPath(owner.transform);
        bool excluded = TargetingRules.IsExcludedNonCombatObjectName(owner.name, path);
        if (meta == null)
        {
            meta = new ObjectMetaCache();
            ObjectMeta.Add(owner, meta);
        }
        meta.SceneHandle = sceneHandle;
        meta.Path = path;
        meta.ExcludedNonCombat = excluded;
        meta.HasBossFlag = false;
        return meta;
    }

    private static bool IsEligibleAuthorityCombatant(GameObject owner, out GameObject combatRoot)
    {
        combatRoot = owner;
        if (owner == null) return false;
        if (CombatRuntime.IsAnyReplicaObject(owner)) return false;

        // Exclude known story/bench/shop/NPC/door/camera objects (cached per GameObject + scene).
        if (GetObjectMeta(owner).ExcludedNonCombat) return false;

        // Check HealthManager (on self or parent) first.
        var hm = owner.GetComponent<HealthManager>() ?? owner.GetComponentInParent<HealthManager>();
        if (hm != null)
        {
            if (hm.isDead || CombatRuntime.IsManagedReplica(hm)) return false;
            var damageOwner = ResolveDamageOwner(hm);
            combatRoot = damageOwner != null ? damageOwner.gameObject : hm.gameObject;
            return CombatRuntime.IsManagedAuthorityObject(combatRoot);
        }

        // Attack child / spawned projectile without HealthManager: allowed only if owned by authority WorldCombat or already inherited.
        if (TrackedByInstanceId.ContainsKey(owner.GetInstanceID()) || CombatRuntime.IsManagedAuthorityObject(owner))
            return true;

        return false;
    }

    internal static bool IsBossHealth(HealthManager? hm) => hm != null && IsBossObject(hm.gameObject, hm);

    private static bool IsBossObject(GameObject obj, HealthManager? hm)
    {
        if (hm != null)
        {
            var meta = GetObjectMeta(obj);
            if (meta.HasBossFlag) return meta.IsBoss;
            bool result;
            if (CombatRuntime.IsDedicatedBoss(hm) || CombatRuntime.IsInNativeBossScope(hm))
                result = true;
            else
            {
                int initHp = ReadInitHp(hm);
                string scene = obj.scene.name ?? "";
                result = HealthScalingRules.ClassifyEnemy(scene, obj.name, meta.Path, initHp, false, false) == EnemyScalingKind.Boss;
            }
            meta.IsBoss = result;
            meta.HasBossFlag = true;
            return result;
        }
        // Spawned projectile/sub-object inherited from Boss
        return TrackedByInstanceId.TryGetValue(obj.GetInstanceID(), out var tracked) && tracked.IsBoss;
    }

    private static bool AnyRemotePeerInsideAlertRange(AlertRange range)
    {
        var hero = HeroController.UnsafeInstance;
        string localScene = ResolveLocalBaseScene();
        if (string.IsNullOrEmpty(localScene) || !CollectCandidates(localScene, hero, out bool localResetting, out bool localReturning, out _))
            return false;
        if (localResetting || localReturning) return false;

        if (!AlertColliders.TryGetValue(range, out var colliders))
        {
            colliders = range.GetComponents<Collider2D>();
            AlertColliders.Add(range, colliders);
        }
        if (colliders == null || colliders.Length == 0) return false;

        bool checkLos = range.ChecksLineOfSight;
        Vector2 losOrigin = ResolveAlertRangeLosOrigin(range, checkLos);

        for (int i = 0; i < CandidateScratch.Count; i++)
        {
            var c = CandidateScratch[i];
            if (c.IsLocal) continue;
            if (!TargetingRules.IsCandidateValid(in c, localScene, localResetting, localReturning)) continue;
            if (IsPointInsideAlertRange(colliders, checkLos, losOrigin, new Vector2(c.X, c.Y)))
                return true;
        }
        return false;
    }

    private static bool IsCandidateInsideAnyAlertRange(AlertRange[] ranges, in TargetCandidate candidate)
    {
        for (int i = 0; i < ranges.Length; i++)
        {
            var range = ranges[i];
            if (range == null || !range.gameObject.activeInHierarchy) continue;

            if (candidate.IsLocal)
            {
                bool nativeInRange = AlertRangeIsHeroInRangeRef != null && AlertRangeIsHeroInRangeRef(range);
                if (!nativeInRange) continue;
                if (!range.ChecksLineOfSight || (AlertRangeHaveLineOfSightRef != null && AlertRangeHaveLineOfSightRef(range)))
                    return true;
                continue;
            }

            if (!AlertColliders.TryGetValue(range, out var colliders))
            {
                colliders = range.GetComponents<Collider2D>();
                AlertColliders.Add(range, colliders);
            }
            if (colliders == null || colliders.Length == 0) continue;

            bool checkLos = range.ChecksLineOfSight;
            Vector2 losOrigin = ResolveAlertRangeLosOrigin(range, checkLos);
            if (IsPointInsideAlertRange(colliders, checkLos, losOrigin, new Vector2(candidate.X, candidate.Y)))
                return true;
        }
        return false;
    }

    private static Vector2 ResolveAlertRangeLosOrigin(AlertRange range, bool checkLos)
    {
        Vector2 losOrigin = range.transform.position;
        if (checkLos && AlertRangeLineOfSightField?.GetValue(range) is int losMode && losMode == 2)
        {
            var parent = range.transform.parent ?? (AlertRangeInitialParentField?.GetValue(range) as Transform);
            if (parent != null) losOrigin = parent.position;
        }
        return losOrigin;
    }

    private static bool IsPointInsideAlertRange(Collider2D[] colliders, bool checkLos, Vector2 losOrigin, Vector2 pt)
    {
        bool overlapped = false;
        for (int k = 0; k < colliders.Length; k++)
        {
            var col = colliders[k];
            if (col != null && col.enabled && col.OverlapPoint(pt))
            {
                overlapped = true;
                break;
            }
        }
        if (!overlapped) return false;
        return !checkLos || !Physics2D.Linecast(losOrigin, pt, 1 << 8);
    }

    private static GameObject? ResolveLineOfSightOwner(LineOfSightDetector detector)
    {
        if (detector == null) return null;
        if (IsEligibleAuthorityCombatant(detector.gameObject, out var combatRoot)) return combatRoot;
        if (LosAlertRangesField?.GetValue(detector) is AlertRange[] ranges)
        {
            for (int i = 0; i < ranges.Length; i++)
            {
                var owner = ResolveAlertRangeOwner(ranges[i]);
                if (owner != null && IsEligibleAuthorityCombatant(owner, out var rangeRoot))
                    return rangeRoot;
            }
        }
        return null;
    }

    private static GameObject? ResolveAlertRangeOwner(AlertRange range)
    {
        if (range == null) return null;
        var hm = range.GetComponentInParent<HealthManager>();
        if (hm != null) return hm.gameObject;
        if (range.transform.parent != null) return range.transform.parent.gameObject;
        if (AlertRangeInitialParentField?.GetValue(range) is Transform init && init != null) return init.gameObject;
        return range.gameObject;
    }

    private static bool CollectCandidates(
        string localScene,
        HeroController? hero,
        out bool localResetting,
        out bool localReturning,
        out bool localAlive)
    {
        int frame = Time.frameCount;
        if (frame == cachedCandidateFrame && string.Equals(cachedCandidateScene, localScene, StringComparison.Ordinal))
        {
            localResetting = cachedLocalResetting;
            localReturning = cachedLocalReturning;
            localAlive = cachedLocalAlive;
            return cachedCandidateResult;
        }

        CandidateScratch.Clear();
        AvatarScratch.Clear();
        PeerMetaScratch.Clear();

        var rescue = RescuePlugin.Client;
        localResetting = rescue?.Resetting == true;
        localReturning = rescue?.Returning == true;
        bool localDown = rescue?.Down == true;
        bool localSpectating = rescue?.Spectating == true;
        bool localObserving = Spectate.SpectateRuntime.IsObservingOrTransitioning;

        localAlive = hero != null && hero.gameObject.activeInHierarchy &&
                     !localDown && !localSpectating && !localObserving && !localResetting && !localReturning &&
                     !hero.cState.dead && !hero.cState.hazardDeath && !hero.cState.hazardRespawning;

        var room = RoomPlugin.Client;
        var targetingClient = TargetingPlugin.Client;

        // 1. Add local player candidate
        if (hero != null && room != null && room.TryGetLocalParticipant(out ushort localId, out _))
        {
            var hp = hero.transform.position;
            var life = localObserving ? ParticipantLife.Observing
                : localDown ? ParticipantLife.Down
                : localSpectating ? ParticipantLife.Spectating
                : localReturning ? ParticipantLife.Returning
                : localResetting ? ParticipantLife.Resetting
                : localAlive ? ParticipantLife.Alive
                : ParticipantLife.Down;

            CandidateScratch.Add(new TargetCandidate(
                localId, localScene, 0.0, life, hp.x, hp.y,
                avatarActive: hero.gameObject.activeInHierarchy,
                isLocal: true));
            AvatarScratch[localId] = hero.gameObject;
        }

        // 2. Collect remote peer metadata (Room presence + Rescue life states)
        if (room != null)
        {
            foreach (var p in room.SnapshotPresenceSamples())
            {
                if (!p.Connected) continue;
                string baseScene = NormalizeScene(p.Scene);
                var life = p.Dead ? ParticipantLife.Down : ParticipantLife.Alive;
                PeerMetaScratch[p.Id] = (baseScene, p.SeenAgeSeconds, life);
            }
        }
        if (rescue != null && rescue.Connected)
        {
            double now = RescueClient.Now;
            foreach (var kv in rescue.Peers)
            {
                var rp = kv.Value;
                if (rp == null) continue;
                string baseScene = NormalizeScene(rp.Scene);
                double age = Math.Max(0.0, now - rp.Seen);
                var life = MapRescueLife(rp.Life);
                if (PeerMetaScratch.TryGetValue(kv.Key, out var existing))
                {
                    PeerMetaScratch[kv.Key] = (
                        !string.IsNullOrEmpty(baseScene) ? baseScene : existing.Scene,
                        Math.Min(existing.SeenAge, age),
                        life);
                }
                else
                {
                    PeerMetaScratch[kv.Key] = (baseScene, age, life);
                }
            }
        }

        // 3. Pair metadata with actual live SSMP remote avatar GameObjects (never fakes or moves local hero!)
        var ssmpApi = targetingClient?.Api ?? room?.Api;
        if (ssmpApi != null)
        {
            foreach (var player in ssmpApi.ClientManager.Players)
            {
                if (player == null) continue;
                var container = player.PlayerContainer;
                if (container == null || !container.activeInHierarchy) continue;

                string scene = localScene;
                double age = 0.0;
                var life = ParticipantLife.Alive;
                if (PeerMetaScratch.TryGetValue(player.Id, out var meta))
                {
                    scene = !string.IsNullOrEmpty(meta.Scene) ? meta.Scene : (player.IsInLocalScene ? localScene : "");
                    age = meta.SeenAge;
                    life = meta.Life;
                }
                else if (!player.IsInLocalScene)
                {
                    continue;
                }

                if (Spectate.SpectateRuntime.IsPeerObserving(player.Id))
                    life = ParticipantLife.Observing;

                Vector3 pPos = container.transform.position;
                CandidateScratch.Add(new TargetCandidate(
                    player.Id, scene, age, life, pPos.x, pPos.y,
                    avatarActive: container.activeInHierarchy,
                    isLocal: false));
                AvatarScratch[player.Id] = container;
            }
        }

        cachedCandidateFrame = frame;
        cachedCandidateScene = localScene;
        cachedLocalResetting = localResetting;
        cachedLocalReturning = localReturning;
        cachedLocalAlive = localAlive;
        cachedCandidateResult = CandidateScratch.Count > 0;
        return cachedCandidateResult;
    }

    private static TrackedTarget CreateTracked(GameObject obj, HealthManager? hm) => new()
    {
        IsBoss = IsBossObject(obj, hm),
        EntityKey = GetObjectMeta(obj).Path,
        LastName = obj.name
    };

    private static HealthManager? ResolveDamageOwner(HealthManager health)
    {
        try
        {
            if (SendDamageToField?.GetValue(health) is HealthManager forwarded && forwarded != null)
                return forwarded;
        }
        catch { }
        return health;
    }

    private static int ReadInitHp(HealthManager health)
    {
        try
        {
            if (InitHpField?.GetValue(health) is int init && init > 0) return init;
        }
        catch { }
        return Math.Max(health.hp, 0);
    }

    private static string BuildHierarchyPath(Transform? t)
    {
        if (t == null) return "";
        var parts = new List<string>(6);
        int depth = 0;
        while (t != null && depth < 12)
        {
            parts.Add(t.name);
            t = t.parent;
            depth++;
        }
        parts.Reverse();
        var sb = new StringBuilder(64);
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0) sb.Append('/');
            sb.Append(parts[i]);
        }
        return sb.ToString();
    }

    private static string ResolveLocalBaseScene()
    {
        int frame = Time.frameCount;
        if (frame == cachedSceneFrame) return cachedBaseScene;
        try
        {
            string raw = UnitySceneManager.GetActiveScene().name;
            cachedBaseScene = string.IsNullOrEmpty(raw) ? "" : (GameManager.GetBaseSceneName(raw) ?? raw);
        }
        catch { cachedBaseScene = ""; }
        cachedSceneFrame = frame;
        return cachedBaseScene;
    }

    private static string NormalizeScene(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        try { return GameManager.GetBaseSceneName(raw!) ?? raw!; }
        catch { return raw!; }
    }

    private static ParticipantLife MapRescueLife(RescueLife life) => life switch
    {
        RescueLife.Alive => ParticipantLife.Alive,
        RescueLife.Down => ParticipantLife.Down,
        RescueLife.Resetting => ParticipantLife.Resetting,
        RescueLife.Returning => ParticipantLife.Returning,
        RescueLife.Spectating => ParticipantLife.Spectating,
        _ => ParticipantLife.Loading
    };
}
#endif
