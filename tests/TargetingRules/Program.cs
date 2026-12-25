using System;
using System.Collections.Generic;
using SilkConnect.Scaling;
using SilkConnect.Targeting;

int passed = 0;

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException("FAILED: " + label);
    passed++;
}

void CheckEq<T>(T actual, T expected, string label)
{
    if (!EqualityComparer<T>.Default.Equals(actual, expected))
        throw new InvalidOperationException($"FAILED [{label}]: expected '{expected}', actual '{actual}'");
    passed++;
}

TargetCandidate Local(ushort id, float x, float y, ParticipantLife life = ParticipantLife.Alive, string scene = "Tut_03", bool active = true) =>
    new(id, scene, 0.0, life, x, y, active, isLocal: true);

TargetCandidate Peer(ushort id, float x, float y, ParticipantLife life = ParticipantLife.Alive, double age = 0.1, string scene = "Tut_03", bool active = true) =>
    new(id, scene, age, life, x, y, active, isLocal: false);

// 1. Defaults: Flexible Targeting is ON by default
Check(TargetingSettings.Default.FlexibleTargeting, "default flexible targeting is ON");
CheckEq(TargetingSettings.Default.Mode, TargetingMode.Flexible, "default mode is Flexible");

// 2. Candidate validity rules
var aliveLocal = Local(1, 0, 0);
Check(TargetingRules.IsCandidateValid(in aliveLocal, "Tut_03", false, false), "alive local valid");
Check(!TargetingRules.IsCandidateValid(in aliveLocal, "Tut_03", true, false), "local resetting invalidates all");
Check(!TargetingRules.IsCandidateValid(in aliveLocal, "Tut_03", false, true), "local returning invalidates all");
var downLocal = Local(1, 0, 0, ParticipantLife.Down);
Check(!TargetingRules.IsCandidateValid(in downLocal, "Tut_03", false, false), "down local invalid");
var specLocal = Local(1, 0, 0, ParticipantLife.Spectating);
Check(!TargetingRules.IsCandidateValid(in specLocal, "Tut_03", false, false), "spectating local invalid");

var alivePeer = Peer(2, 5, 0, ParticipantLife.Alive, age: 0.2);
var loadingPeer = Peer(2, 5, 0, ParticipantLife.Loading, age: 0.5);
var stalePeer = Peer(2, 5, 0, ParticipantLife.Alive, age: 2.0);
var negativeAgePeer = Peer(2, 5, 0, ParticipantLife.Alive, age: -0.1);
var otherScenePeer = Peer(2, 5, 0, ParticipantLife.Alive, age: 0.1, scene: "Tut_02");
var inactivePeer = Peer(2, 5, 0, ParticipantLife.Alive, age: 0.1, active: false);
var downPeer = Peer(2, 5, 0, ParticipantLife.Down, age: 0.1);
var spectatePeer = Peer(2, 5, 0, ParticipantLife.Spectating, age: 0.1);
var returningPeer = Peer(2, 5, 0, ParticipantLife.Returning, age: 0.1);
var observingPeer = Peer(2, 5, 0, ParticipantLife.Observing, age: 0.1);

Check(TargetingRules.IsCandidateValid(in alivePeer, "Tut_03", false, false), "fresh alive peer valid");
Check(TargetingRules.IsCandidateValid(in loadingPeer, "Tut_03", false, false), "loading (recoil/input-lock) peer still valid");
Check(!TargetingRules.IsCandidateValid(in stalePeer, "Tut_03", false, false), "stale peer (>=2s) excluded");
Check(!TargetingRules.IsCandidateValid(in negativeAgePeer, "Tut_03", false, false), "negative age peer excluded");
Check(!TargetingRules.IsCandidateValid(in otherScenePeer, "Tut_03", false, false), "other scene peer excluded");
Check(!TargetingRules.IsCandidateValid(in inactivePeer, "Tut_03", false, false), "inactive avatar excluded");
Check(!TargetingRules.IsCandidateValid(in downPeer, "Tut_03", false, false), "down peer excluded");
Check(!TargetingRules.IsCandidateValid(in spectatePeer, "Tut_03", false, false), "spectating peer excluded");
Check(!TargetingRules.IsCandidateValid(in returningPeer, "Tut_03", false, false), "returning peer excluded");
Check(!TargetingRules.IsCandidateValid(in observingPeer, "Tut_03", false, false), "observing peer excluded");

// 3. Boss targeting: initial pick, mid-attack hold, agile 2.2s + 15% distance switch
var flex = TargetingSettings.Default;
var state = new EntityTargetState();
var cands = new[] { Local(1, 10, 0), Peer(2, 6, 0) };
int t0 = TargetingRules.EvaluateBossTarget(flex, state, 0, 0, "Tut_03", false, false, true, cands, false, 10.0, "S1", 1, 1, out var r0);
CheckEq(t0, 2, "initial pick chooses closer peer");
CheckEq(r0, TargetSwitchReason.Initial, "initial reason");

// Mid-attack (decisionBoundary=false): even if player 1 walks right next to Boss at t=20s, do NOT switch mid-attack!
var candsCloser1 = new[] { Local(1, 2, 0), Peer(2, 12, 0) };
int tMid = TargetingRules.EvaluateBossTarget(flex, state, 0, 0, "Tut_03", false, false, true, candsCloser1, false, 20.0, "S1", 1, 1, out var rMid);
CheckEq(tMid, 2, "mid-attack preserves current target");
CheckEq(rMid, TargetSwitchReason.Kept, "mid-attack reason Kept");

// Anti-jitter hard floor (< 1.0s): even at decision boundary and melee range, hold for 1.0s
int tFloor = TargetingRules.EvaluateBossTarget(flex, state, 0, 0, "Tut_03", false, false, true, candsCloser1, true, 10.5, "S1", 1, 1, out var rFloor);
CheckEq(tFloor, 2, "hard floor holds target < 1.0s");
CheckEq(rFloor, TargetSwitchReason.Kept, "hard floor reason Kept");

// Close-Range Snap (>= 1.0s, challenger within 5.5u and <= 65% dist): snaps earlier than 2.2s!
int tSnap = TargetingRules.EvaluateBossTarget(flex, state, 0, 0, "Tut_03", false, false, true, candsCloser1, true, 11.1, "S1", 1, 1, out var rSnap);
CheckEq(tSnap, 1, "close-range melee threat snaps at 1.1s");
CheckEq(rSnap, TargetSwitchReason.CloseSnap, "reason CloseSnap");

// Regular agile distance margin (15% closer => <= 85% distance) after 2.2s hold:
// Current target 1 at 10u; challenger 2 at 8.8u (88%, too close to tie) -> stays on 1.
var cands88 = new[] { Local(1, 10f, 0), Peer(2, 8.8f, 0) };
int tStay = TargetingRules.EvaluateBossTarget(flex, state, 0, 0, "Tut_03", false, false, true, cands88, true, 14.0, "S1", 1, 1, out var rStay);
CheckEq(tStay, 1, "12% closer does not oscillate");
CheckEq(rStay, TargetSwitchReason.Kept, "reason Kept for 88%");

// Challenger 2 at 8.2u (82% <= 85%) after 2.2s -> switches cleanly (more agile than HC's 75% / 4.0s!)
var cands82 = new[] { Local(1, 10f, 0), Peer(2, 8.2f, 0) };
int tSwitch = TargetingRules.EvaluateBossTarget(flex, state, 0, 0, "Tut_03", false, false, true, cands82, true, 14.0, "S1", 1, 1, out var rSwitch);
CheckEq(tSwitch, 2, "18% closer switches at 2.2s hold");
CheckEq(rSwitch, TargetSwitchReason.Distance, "reason Distance");

// 4. Hit-Aggro Pull (SilkConnect signature agility!)
// Target is 2 (at 6u); player 1 (at 7.5u, <= 1.35x of 6u = 8.1u) hits the Boss!
var candsAggro = new[] { Local(1, 7.5f, 0), Peer(2, 6.0f, 0) };
state.RecordHitAggro(1, now: 14.8);
// Still within 1.0s hard floor (committed at 14.0 -> floor until 15.0) -> waits until 15.0
int tAggroEarly = TargetingRules.EvaluateBossTarget(flex, state, 0, 0, "Tut_03", false, false, true, candsAggro, true, 14.9, "S1", 1, 1, out _);
CheckEq(tAggroEarly, 2, "aggro respects 1.0s hard floor");
// At 15.1s (>= hard floor, within 2.5s aggro window), Boss turns to punish attacker 1!
int tAggro = TargetingRules.EvaluateBossTarget(flex, state, 0, 0, "Tut_03", false, false, true, candsAggro, true, 15.1, "S1", 1, 1, out var rAggro);
CheckEq(tAggro, 1, "hit-aggro pulls Boss focus to attacker at decision boundary");
CheckEq(rAggro, TargetSwitchReason.HitAggro, "reason HitAggro");

// Far sniper (> 1.35x nearest) cannot pull Boss away from melee teammate
var candsSniper = new[] { Local(1, 4.0f, 0), Peer(2, 20.0f, 0) };
state.RecordHitAggro(2, now: 16.5);
int tSniper = TargetingRules.EvaluateBossTarget(flex, state, 0, 0, "Tut_03", false, false, true, candsSniper, true, 16.6, "S1", 1, 1, out var rSniper);
CheckEq(tSniper, 1, "far sniper does not pull Boss past melee player");
CheckEq(rSniper, TargetSwitchReason.Kept, "far sniper kept");

// 5. Target becomes invalid (downed) -> immediate switch EVEN mid-attack & inside hard floor!
var candsDown1 = new[] { Local(1, 4.0f, 0, ParticipantLife.Down), Peer(2, 20.0f, 0, ParticipantLife.Alive) };
int tDown = TargetingRules.EvaluateBossTarget(flex, state, 0, 0, "Tut_03", false, false, false, candsDown1, false, 15.2, "S1", 1, 1, out var rDown);
CheckEq(tDown, 2, "downed target switches immediately even mid-attack");
CheckEq(rDown, TargetSwitchReason.TargetInvalid, "reason TargetInvalid");

// 6. Inherited projectile locks onto parent target until invalid
var projState = new EntityTargetState();
projState.ApplyInherited(2, "S1", 1, 1);
int tProj = TargetingRules.EvaluateBossTarget(flex, projState, 0, 0, "Tut_03", false, false, true, candsCloser1, true, 99.0, "S1", 1, 1, out var rProj);
CheckEq(tProj, 2, "inherited projectile stays locked onto parent target");
CheckEq(rProj, TargetSwitchReason.Inherited, "reason Inherited");
var candsPeer2Gone = new[] { Local(1, 2.0f, 0, ParticipantLife.Alive) };
int tProjFall = TargetingRules.EvaluateBossTarget(flex, projState, 0, 0, "Tut_03", false, false, true, candsPeer2Gone, false, 99.1, "S1", 1, 1, out var rProjFall);
CheckEq(tProjFall, 1, "inherited projectile falls back when original target vanishes");
CheckEq(rProjFall, TargetSwitchReason.TargetInvalid, "inherited fallback reason");

// 7. Remote commitment sync (authority handoff) & scope isolation (epoch/visit/session)
var handoffState = new EntityTargetState();
Check(handoffState.ApplyRemoteSync(2, remainingHoldSeconds: 1.5, now: 50.0, session: "S1", visit: 3, epoch: 7), "apply valid remote sync");
int tHandoff = TargetingRules.EvaluateBossTarget(flex, handoffState, 0, 0, "Tut_03", false, false, true, cands82, true, 50.5, "S1", 3, 7, out var rHandoff);
CheckEq(tHandoff, 2, "handoff preserves synced target during remaining hold");
CheckEq(rHandoff, TargetSwitchReason.Kept, "handoff kept");

// Stale epoch resets state cleanly
int tNewEpoch = TargetingRules.EvaluateBossTarget(flex, handoffState, 0, 0, "Tut_03", false, false, true, candsCloser1, false, 50.6, "S1", 3, 8, out var rNewEpoch);
CheckEq(tNewEpoch, 1, "new combat epoch resets prior commitment");
CheckEq(rNewEpoch, TargetSwitchReason.Initial, "new epoch reason Initial");

// 8. Vanilla mode behavior & downed authority fallback
var vanilla = new TargetingSettings(flexibleTargeting: false);
var vState = new EntityTargetState();
int tVanAlive = TargetingRules.EvaluateBossTarget(vanilla, vState, 0, 0, "Tut_03", false, false, true, cands, true, 10.0, "S1", 1, 1, out var rVanAlive);
CheckEq(tVanAlive, -1, "vanilla mode returns -1 when authority alive");
CheckEq(rVanAlive, TargetSwitchReason.None, "vanilla alive reason None");
int tVanDown = TargetingRules.EvaluateBossTarget(vanilla, vState, 0, 0, "Tut_03", false, false, false, candsDown1, false, 10.0, "S1", 1, 1, out var rVanDown);
CheckEq(tVanDown, 2, "vanilla mode falls back to living peer when local authority downed");
CheckEq(rVanDown, TargetSwitchReason.VanillaFallback, "vanilla fallback reason");

// 9. Ordinary enemy agile targeting + immediate hit-aggro
var ordState = new EntityTargetState();
int o1 = TargetingRules.EvaluateOrdinaryTarget(flex, ordState, 0, 0, "Tut_02", false, false, new[] { Local(1, 10, 0, scene: "Tut_02"), Peer(2, 6, 0, scene: "Tut_02") }, 1.0, "S1", 2, 1, out var or1);
CheckEq(o1, 2, "ordinary enemy picks closer peer");
CheckEq(or1, TargetSwitchReason.Initial, "ordinary initial");
// Hit by player 1 -> immediately switches even before 0.45s debounce!
ordState.RecordHitAggro(1, now: 1.1);
int o2 = TargetingRules.EvaluateOrdinaryTarget(flex, ordState, 0, 0, "Tut_02", false, false, new[] { Local(1, 10, 0, scene: "Tut_02"), Peer(2, 6, 0, scene: "Tut_02") }, 1.15, "S1", 2, 1, out var or2);
CheckEq(o2, 1, "ordinary enemy immediately turns to attacker on hit");
CheckEq(or2, TargetSwitchReason.HitAggro, "ordinary hit-aggro");
// Vanilla disables ordinary retargeting
int oVan = TargetingRules.EvaluateOrdinaryTarget(vanilla, ordState, 0, 0, "Tut_02", false, false, new[] { Local(1, 10, 0, scene: "Tut_02"), Peer(2, 6, 0, scene: "Tut_02") }, 2.0, "S1", 2, 1, out _);
CheckEq(oVan, -1, "vanilla mode leaves ordinary enemies native");

// 10. Decision states & exclusions
foreach (var dec in new[] { "Idle", "Idle 2", "Chase", "Chase Hero", "Choice", "Move Choice", "Attack Choice", "Distance Check", "Alert", "Patrol Point", "Back To Idle", "Hover", "Recover", "Walk", "Run" })
    Check(TargetingRules.IsBossDecisionState(dec), "decision state accepted: " + dec);

foreach (var nonDec in new[] { "Attack Antic", "Stab 1", "Dive", "Dive Slash", "Forward Dash", "Lunge", "Throw", "Fire", "Roar", "Stunned", "Death", "Die", "Init", "Dormant", "Idle Hit" })
    Check(!TargetingRules.IsBossDecisionState(nonDec), "non-decision state rejected: " + nonDec);

Check(TargetingRules.IsMainBossControlFsm("Control"), "Control is main FSM");
Check(TargetingRules.IsMainBossControlFsm("Boss Control"), "Boss Control is main FSM");
Check(!TargetingRules.IsMainBossControlFsm("Stun Control"), "Stun Control excluded");
Check(!TargetingRules.IsMainBossControlFsm("Bench Control"), "Bench Control excluded");
Check(TargetingRules.IsExcludedNonCombatObjectName("Rest Bench", "Tut_03/Bench"), "bench excluded");
Check(!TargetingRules.IsExcludedNonCombatObjectName("Mossbone Mother", "Battle Scene/Wave 1/Mossbone Mother"), "Boss not excluded");

// 11. LineOfSightDetector target alignment (anti-false-positive, wall occlusion, asymmetric alert range)
CheckEq(TargetingRules.SelectLineOfSightTargetPlayerId(-1, true, false, true, 2, 2), -1, "LOS keeps native when no redirected target");
CheckEq(TargetingRules.SelectLineOfSightTargetPlayerId(2, false, false, true, 2, 2), 2, "LOS without alert ranges uses visible chosen target");
CheckEq(TargetingRules.SelectLineOfSightTargetPlayerId(2, true, true, true, 1, 1), 2, "LOS keeps chosen target when chosen is inside alert range and visible");
CheckEq(TargetingRules.SelectLineOfSightTargetPlayerId(2, true, true, false, -1, 2), 2, "LOS points to occluded in-range peer so native raycast returns false (no false positive from out-of-range host)");
CheckEq(TargetingRules.SelectLineOfSightTargetPlayerId(1, true, false, true, -1, 2), 2, "LOS rejects out-of-range visible chosen host and points to occluded in-range peer (asymmetric false-positive trap)");
CheckEq(TargetingRules.SelectLineOfSightTargetPlayerId(1, true, true, false, 2, 1), 2, "LOS switches to visible in-range teammate when closer chosen target is behind a wall");
CheckEq(TargetingRules.SelectLineOfSightTargetPlayerId(1, true, false, true, 2, 2), 2, "LOS switches to visible in-range peer for asymmetric alert range");
CheckEq(TargetingRules.SelectLineOfSightTargetPlayerId(1, false, false, false, 2, 1), 2, "LOS without alert ranges picks visible peer when chosen is occluded");
CheckEq(TargetingRules.SelectLineOfSightTargetPlayerId(1, false, false, false, -1, 1), 1, "LOS without alert ranges keeps occluded chosen when nobody visible");
CheckEq(TargetingRules.SelectLineOfSightTargetPlayerId(1, true, false, false, -1, -1), 1, "LOS falls back to chosen target when no candidate flagged in range");

// 12. AlertRange unalert timer retention while remote peer stays in range
CheckEq(TargetingRules.ResolveUnalertTimer(3.5f, countUnalertTime: true, flexibleTargeting: true, anyRemotePeerInRange: true), 0f, "unalertTimer resets to 0 while remote peer in range");
CheckEq(TargetingRules.ResolveUnalertTimer(3.5f, countUnalertTime: true, flexibleTargeting: true, anyRemotePeerInRange: false), 3.5f, "unalertTimer keeps counting when remote peer leaves");
CheckEq(TargetingRules.ResolveUnalertTimer(3.5f, countUnalertTime: false, flexibleTargeting: true, anyRemotePeerInRange: true), 3.5f, "unalertTimer untouched when countUnalertTime is false");
CheckEq(TargetingRules.ResolveUnalertTimer(3.5f, countUnalertTime: true, flexibleTargeting: false, anyRemotePeerInRange: true), 3.5f, "unalertTimer untouched in vanilla mode");
CheckEq(TargetingRules.ResolveUnalertTimer(0f, countUnalertTime: true, flexibleTargeting: true, anyRemotePeerInRange: true), 0f, "zero unalertTimer stays zero");
CheckEq(TargetingRules.ResolveUnalertTimer(-0.5f, countUnalertTime: true, flexibleTargeting: true, anyRemotePeerInRange: true), -0.5f, "negative unalertTimer untouched");

Console.WriteLine($"TargetingRules passed {passed} checks.");
