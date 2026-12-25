// Adapted from hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, GPL-3.0-only):
// src/HollowConnect/BossTargeting.cs, src/HKMP/Game/Client/Entity/BossTargetCommitment.cs & CoopMod.cs.
//
// Enhanced for Hollow Knight: Silksong's faster multiplayer combat pace ("more agile than HC", default ON):
// - Boss regular hold 2.2s (vs HC 4.0s) with 15% distance margin (<= 85% distance, vs HC 25% / 75%)
// - Close-range threat snap (within 5.5u and <= 65% distance after 1.0s anti-jitter floor)
// - Hit-Aggro Pull: damaging the Boss pulls its next decision-point focus after 1.0s floor (within 2.5s & 1.35x nearest)
// - Attack/combo commitment still strictly protected mid-attack; dead/downed/left/stale targets switch immediately
// - Ordinary enemies use agile nearest + immediate hit-aggro (0.45s anti-jitter debounce)
// - Pure C#, zero Unity/SSMP dependencies so every rule is standalone unit-testable.

using System;
using System.Collections.Generic;
using SilkConnect.Scaling;

namespace SilkConnect.Targeting;

public enum TargetingMode
{
    Flexible = 0,
    Vanilla = 1
}

public readonly struct TargetingSettings : IEquatable<TargetingSettings>
{
    public bool FlexibleTargeting { get; }

    public TargetingMode Mode => FlexibleTargeting ? TargetingMode.Flexible : TargetingMode.Vanilla;

    public static TargetingSettings Default => new(flexibleTargeting: true);

    public TargetingSettings(bool flexibleTargeting)
    {
        FlexibleTargeting = flexibleTargeting;
    }

    public bool Equals(TargetingSettings other) => FlexibleTargeting == other.FlexibleTargeting;
    public override bool Equals(object? obj) => obj is TargetingSettings other && Equals(other);
    public override int GetHashCode() => FlexibleTargeting.GetHashCode();
}

public readonly struct TargetCandidate
{
    public ushort PlayerId { get; }
    public string Scene { get; }
    public double SeenAgeSeconds { get; }
    public ParticipantLife Life { get; }
    public float X { get; }
    public float Y { get; }
    public bool AvatarActive { get; }
    public bool IsLocal { get; }

    public TargetCandidate(
        ushort playerId,
        string scene,
        double seenAgeSeconds,
        ParticipantLife life,
        float x,
        float y,
        bool avatarActive,
        bool isLocal)
    {
        PlayerId = playerId;
        Scene = scene ?? "";
        SeenAgeSeconds = seenAgeSeconds;
        Life = life;
        X = x;
        Y = y;
        AvatarActive = avatarActive;
        IsLocal = isLocal;
    }
}

public enum TargetSwitchReason
{
    None = 0,
    Kept = 1,
    Initial = 2,
    TargetInvalid = 3,
    Distance = 4,
    CloseSnap = 5,
    HitAggro = 6,
    Inherited = 7,
    RemoteSync = 8,
    VanillaFallback = 9
}

public sealed class EntityTargetState
{
    public int TargetPlayerId { get; internal set; } = -1;
    public double HoldUntil { get; internal set; }
    public double HardFloorUntil { get; internal set; }
    public int LastAggroPlayerId { get; internal set; } = -1;
    public double LastAggroAt { get; internal set; } = -1000.0;
    public bool Inherited { get; internal set; }
    public string Session { get; internal set; } = "";
    public int Visit { get; internal set; }
    public ulong Epoch { get; internal set; }

    public void Reset(string session, int visit, ulong epoch, bool inherited = false)
    {
        TargetPlayerId = -1;
        HoldUntil = 0.0;
        HardFloorUntil = 0.0;
        LastAggroPlayerId = -1;
        LastAggroAt = -1000.0;
        Inherited = inherited;
        Session = session ?? "";
        Visit = visit;
        Epoch = epoch;
    }

    public bool MatchesScope(string session, int visit, ulong epoch) =>
        Visit == visit && Epoch == epoch && string.Equals(Session, session ?? "", StringComparison.Ordinal);

    public void RecordHitAggro(int attackerPlayerId, double now)
    {
        if (attackerPlayerId < 0 || attackerPlayerId > ushort.MaxValue) return;
        LastAggroPlayerId = attackerPlayerId;
        LastAggroAt = now;
    }

    public void Commit(int playerId, double now, double holdSeconds, double hardFloorSeconds, string session, int visit, ulong epoch)
    {
        TargetPlayerId = playerId;
        HoldUntil = now + Math.Max(0.0, holdSeconds);
        HardFloorUntil = now + Math.Max(0.0, hardFloorSeconds);
        Session = session ?? "";
        Visit = visit;
        Epoch = epoch;
    }

    public void ApplyInherited(int parentTargetPlayerId, string session, int visit, ulong epoch)
    {
        Inherited = true;
        TargetPlayerId = parentTargetPlayerId;
        HoldUntil = double.MaxValue;
        HardFloorUntil = double.MaxValue;
        Session = session ?? "";
        Visit = visit;
        Epoch = epoch;
    }

    public bool ApplyRemoteSync(int targetPlayerId, double remainingHoldSeconds, double now, string session, int visit, ulong epoch)
    {
        if (targetPlayerId < 0 || targetPlayerId > ushort.MaxValue) return false;
        if (string.IsNullOrEmpty(session)) return false;
        if (double.IsNaN(remainingHoldSeconds) || double.IsInfinity(remainingHoldSeconds)) return false;

        double clampedHold = Math.Clamp(remainingHoldSeconds, 0.0, TargetingRules.MaxSyncedHoldSeconds);
        TargetPlayerId = targetPlayerId;
        HoldUntil = now + clampedHold;
        HardFloorUntil = now + Math.Min(clampedHold, TargetingRules.BossHardFloorSeconds);
        Session = session;
        Visit = visit;
        Epoch = epoch;
        return true;
    }
}

public static class TargetingRules
{
    // Freshness matches HC v0.3.3 (2 seconds).
    public const double PresenceFreshnessSeconds = 2.0;

    // Tuned more agile than HC v0.3.3 (HC uses 4.0s hold & 25% distance margin, no hit-aggro):
    public const double BossRegularHoldSeconds = 2.2;
    public const double BossHardFloorSeconds = 1.0;
    public const float BossDistanceMargin = 0.85f;            // 15% closer (vs HC 25%)
    public const float BossCloseSnapRadius = 5.5f;            // Threat closing into melee range
    public const float BossCloseSnapMargin = 0.65f;           // 35% closer than current target
    public const double BossAggroWindowSeconds = 2.5;         // Recent damage pulls Boss focus
    public const float BossAggroMaxDistanceRatio = 1.35f;     // Attacker must be reasonably engaged (not sniping from far edge)
    public const double MaxSyncedHoldSeconds = 6.0;

    // Ordinary enemies: crisp & responsive with lightweight anti-jitter debounce.
    public const double OrdinaryHoldSeconds = 0.45;
    public const float OrdinaryDistanceMargin = 0.85f;
    public const double OrdinaryAggroWindowSeconds = 2.0;
    public const float OrdinaryAggroMaxDistance = 24.0f;

    public static bool IsCandidateValid(
        in TargetCandidate candidate,
        string localScene,
        bool localResetting,
        bool localReturning)
    {
        if (localResetting || localReturning) return false;
        if (string.IsNullOrEmpty(localScene)) return false;
        if (!candidate.AvatarActive) return false;
        if (!string.Equals(candidate.Scene, localScene, StringComparison.Ordinal)) return false;

        if (candidate.IsLocal)
        {
            return candidate.Life == ParticipantLife.Alive;
        }

        if (candidate.SeenAgeSeconds < 0.0 || candidate.SeenAgeSeconds >= PresenceFreshnessSeconds)
            return false;

        // Matches HC: Alive and temporary Loading (recoil/dialogue/pause input lock) stay valid targets;
        // Down, Spectating, Returning, Resetting, Observing are strictly excluded.
        return candidate.Life == ParticipantLife.Alive || candidate.Life == ParticipantLife.Loading;
    }

    public static int EvaluateBossTarget(
        TargetingSettings settings,
        EntityTargetState state,
        float originX,
        float originY,
        string localScene,
        bool localResetting,
        bool localReturning,
        bool localAuthorityAlive,
        IReadOnlyList<TargetCandidate> candidates,
        bool decisionBoundary,
        double now,
        string session,
        int visit,
        ulong epoch,
        out TargetSwitchReason reason)
    {
        reason = TargetSwitchReason.None;
        if (localResetting || localReturning || string.IsNullOrEmpty(localScene) || candidates == null || candidates.Count == 0)
            return -1;

        if (!state.MatchesScope(session, visit, epoch))
            state.Reset(session, visit, epoch, state.Inherited);

        // Vanilla mode: keep native local target whenever authority is alive;
        // only fall back to a living teammate when local authority is downed/spectating/dead.
        if (!settings.FlexibleTargeting)
        {
            if (localAuthorityAlive) return -1;
            int fallback = ChooseFallbackLivingPeer(originX, originY, localScene, candidates);
            if (fallback >= 0) reason = TargetSwitchReason.VanillaFallback;
            return fallback;
        }

        bool hasCurrent = false;
        float currentDistSq = float.MaxValue;
        int nearestId = -1;
        float nearestDistSq = float.MaxValue;
        bool hasAggroCandidate = false;
        float aggroDistSq = float.MaxValue;

        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (!IsCandidateValid(in c, localScene, localResetting, localReturning))
                continue;

            float dSq = SqrDistance(originX, originY, c.X, c.Y);
            if (c.PlayerId == state.TargetPlayerId)
            {
                hasCurrent = true;
                currentDistSq = dSq;
            }
            if (c.PlayerId == state.LastAggroPlayerId)
            {
                hasAggroCandidate = true;
                aggroDistSq = dSq;
            }
            if (dSq < nearestDistSq || (dSq == nearestDistSq && (nearestId < 0 || c.PlayerId < nearestId)))
            {
                nearestDistSq = dSq;
                nearestId = c.PlayerId;
            }
        }

        if (nearestId < 0)
        {
            state.TargetPlayerId = -1;
            return -1;
        }

        // Inherited attack sub-objects / projectiles stay locked onto their parent's victim while valid.
        if (state.Inherited)
        {
            if (hasCurrent)
            {
                reason = TargetSwitchReason.Inherited;
                return state.TargetPlayerId;
            }
            state.TargetPlayerId = nearestId;
            reason = TargetSwitchReason.TargetInvalid;
            return nearestId;
        }

        // Initial target or current target became invalid (downed/dead/left/stale) -> switch immediately!
        if (!hasCurrent)
        {
            reason = state.TargetPlayerId >= 0 ? TargetSwitchReason.TargetInvalid : TargetSwitchReason.Initial;
            state.Commit(nearestId, now, BossRegularHoldSeconds, BossHardFloorSeconds, session, visit, epoch);
            return nearestId;
        }

        // Mid-attack / mid-combo: never switch while current target is still valid.
        if (!decisionBoundary)
        {
            reason = TargetSwitchReason.Kept;
            return state.TargetPlayerId;
        }

        // Anti-jitter hard floor: never oscillate faster than 1.0s while current target is alive.
        if (now < state.HardFloorUntil)
        {
            reason = TargetSwitchReason.Kept;
            return state.TargetPlayerId;
        }

        // 1. Hit-Aggro Pull: an actively damaging teammate pulls Boss attention at decision boundary!
        bool aggroFresh = hasAggroCandidate &&
                          state.LastAggroPlayerId != state.TargetPlayerId &&
                          (now - state.LastAggroAt) >= 0.0 &&
                          (now - state.LastAggroAt) <= BossAggroWindowSeconds;
        if (aggroFresh)
        {
            float maxAggroSq = Math.Max(nearestDistSq, 4.0f) * BossAggroMaxDistanceRatio * BossAggroMaxDistanceRatio;
            if (aggroDistSq <= maxAggroSq)
            {
                state.Commit(state.LastAggroPlayerId, now, BossRegularHoldSeconds, BossHardFloorSeconds, session, visit, epoch);
                reason = TargetSwitchReason.HitAggro;
                return state.TargetPlayerId;
            }
        }

        // 2. Close-Range Threat Snap: challenger pushes into melee range and is much closer than current target.
        if (nearestId != state.TargetPlayerId &&
            nearestDistSq <= BossCloseSnapRadius * BossCloseSnapRadius &&
            nearestDistSq <= currentDistSq * BossCloseSnapMargin * BossCloseSnapMargin)
        {
            state.Commit(nearestId, now, BossRegularHoldSeconds, BossHardFloorSeconds, session, visit, epoch);
            reason = TargetSwitchReason.CloseSnap;
            return state.TargetPlayerId;
        }

        // 3. Regular agile distance switch after 2.2s hold (15%+ closer).
        if (now >= state.HoldUntil &&
            nearestId != state.TargetPlayerId &&
            nearestDistSq <= currentDistSq * BossDistanceMargin * BossDistanceMargin)
        {
            state.Commit(nearestId, now, BossRegularHoldSeconds, BossHardFloorSeconds, session, visit, epoch);
            reason = TargetSwitchReason.Distance;
            return state.TargetPlayerId;
        }

        reason = TargetSwitchReason.Kept;
        return state.TargetPlayerId;
    }

    public static int EvaluateOrdinaryTarget(
        TargetingSettings settings,
        EntityTargetState state,
        float originX,
        float originY,
        string localScene,
        bool localResetting,
        bool localReturning,
        IReadOnlyList<TargetCandidate> candidates,
        double now,
        string session,
        int visit,
        ulong epoch,
        out TargetSwitchReason reason)
    {
        reason = TargetSwitchReason.None;
        if (!settings.FlexibleTargeting || localResetting || localReturning ||
            string.IsNullOrEmpty(localScene) || candidates == null || candidates.Count == 0)
            return -1;

        if (!state.MatchesScope(session, visit, epoch))
            state.Reset(session, visit, epoch);

        bool hasCurrent = false;
        float currentDistSq = float.MaxValue;
        int nearestId = -1;
        float nearestDistSq = float.MaxValue;
        bool hasAggro = false;
        float aggroDistSq = float.MaxValue;

        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (!IsCandidateValid(in c, localScene, localResetting, localReturning))
                continue;
            float dSq = SqrDistance(originX, originY, c.X, c.Y);
            if (c.PlayerId == state.TargetPlayerId)
            {
                hasCurrent = true;
                currentDistSq = dSq;
            }
            if (c.PlayerId == state.LastAggroPlayerId)
            {
                hasAggro = true;
                aggroDistSq = dSq;
            }
            if (dSq < nearestDistSq || (dSq == nearestDistSq && (nearestId < 0 || c.PlayerId < nearestId)))
            {
                nearestDistSq = dSq;
                nearestId = c.PlayerId;
            }
        }

        if (nearestId < 0)
        {
            state.TargetPlayerId = -1;
            return -1;
        }

        // Immediate hit-aggro for ordinary enemies if attacker is within engagement range.
        if (hasAggro &&
            state.LastAggroPlayerId != state.TargetPlayerId &&
            (now - state.LastAggroAt) >= 0.0 &&
            (now - state.LastAggroAt) <= OrdinaryAggroWindowSeconds &&
            aggroDistSq <= OrdinaryAggroMaxDistance * OrdinaryAggroMaxDistance)
        {
            state.Commit(state.LastAggroPlayerId, now, OrdinaryHoldSeconds, OrdinaryHoldSeconds, session, visit, epoch);
            reason = TargetSwitchReason.HitAggro;
            return state.TargetPlayerId;
        }

        if (!hasCurrent)
        {
            reason = state.TargetPlayerId >= 0 ? TargetSwitchReason.TargetInvalid : TargetSwitchReason.Initial;
            state.Commit(nearestId, now, OrdinaryHoldSeconds, OrdinaryHoldSeconds, session, visit, epoch);
            return nearestId;
        }

        if (now >= state.HoldUntil &&
            nearestId != state.TargetPlayerId &&
            nearestDistSq <= currentDistSq * OrdinaryDistanceMargin * OrdinaryDistanceMargin)
        {
            state.Commit(nearestId, now, OrdinaryHoldSeconds, OrdinaryHoldSeconds, session, visit, epoch);
            reason = TargetSwitchReason.Distance;
            return state.TargetPlayerId;
        }

        reason = TargetSwitchReason.Kept;
        return state.TargetPlayerId;
    }

    public static int ChooseFallbackLivingPeer(
        float originX,
        float originY,
        string localScene,
        IReadOnlyList<TargetCandidate> candidates)
    {
        if (string.IsNullOrEmpty(localScene) || candidates == null) return -1;
        int bestId = -1;
        float bestDistSq = float.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (c.IsLocal) continue;
            if (!IsCandidateValid(in c, localScene, localResetting: false, localReturning: false))
                continue;
            float dSq = SqrDistance(originX, originY, c.X, c.Y);
            if (dSq < bestDistSq || (dSq == bestDistSq && (bestId < 0 || c.PlayerId < bestId)))
            {
                bestDistSq = dSq;
                bestId = c.PlayerId;
            }
        }
        return bestId;
    }

    /// <summary>
    /// Recognizes main-AI decision states across HC v0.3.3 and Silksong Boss/Elite FSMs.
    /// Explicitly excludes attack windups, active attacks, combos, stuns, and death states
    /// so Bosses never snap mid-attack.
    /// </summary>
    public static bool IsBossDecisionState(string? stateName)
    {
        if (string.IsNullOrWhiteSpace(stateName)) return false;
        string s = stateName!.Trim();

        // Hard exclusions: never treat attack windup/execution/stun/death states as retarget boundaries.
        if (ContainsIgnoreCase(s, "Antic") ||
            ContainsIgnoreCase(s, "Slash") ||
            ContainsIgnoreCase(s, "Stab") ||
            ContainsIgnoreCase(s, "Dash") ||
            ContainsIgnoreCase(s, "Dive") ||
            ContainsIgnoreCase(s, "Lunge") ||
            ContainsIgnoreCase(s, "Throw") ||
            ContainsIgnoreCase(s, "Shoot") ||
            ContainsIgnoreCase(s, "Fire") ||
            ContainsIgnoreCase(s, "Cast") ||
            ContainsIgnoreCase(s, "Roar") ||
            ContainsIgnoreCase(s, "Stun") ||
            ContainsIgnoreCase(s, "Death") ||
            ContainsIgnoreCase(s, "Die") ||
            ContainsIgnoreCase(s, "Dead") ||
            ContainsIgnoreCase(s, "Defeat") ||
            ContainsIgnoreCase(s, "Kill") ||
            ContainsIgnoreCase(s, "Hit"))
            return false;

        // Exact matches (HC baseline + verified Silksong Boss/Elite control FSM states).
        switch (s)
        {
            case "Idle":
            case "Idle 2":
            case "Idle 3":
            case "Idle Pause":
            case "To Idle":
            case "Back To Idle":
            case "Chase":
            case "Chase Hero":
            case "Chase Air":
            case "Chase Ground":
            case "Choice":
            case "Move Choice":
            case "Attack Choice":
            case "Choose":
            case "Choose Attack":
            case "Distance Check":
            case "Alert":
            case "Alert Begin":
            case "Patrol":
            case "Patrol Point":
            case "Start Patrol":
            case "Walk":
            case "Run":
            case "Hover":
            case "Recover":
            case "Attack Or Evade":
            case "Follow":
            case "Pursue":
                return true;
        }

        // Prefix matches for numbered Silksong Idle / Chase / Choice / Hover states (e.g. "Idle 4", "Chase 2", "Choice P2").
        return s.StartsWith("Idle ", StringComparison.OrdinalIgnoreCase) ||
               s.StartsWith("Chase ", StringComparison.OrdinalIgnoreCase) ||
               s.StartsWith("Choice ", StringComparison.OrdinalIgnoreCase) ||
               s.StartsWith("Move Choice", StringComparison.OrdinalIgnoreCase) ||
               s.StartsWith("Hover ", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsMainBossControlFsm(string? fsmName)
    {
        if (string.IsNullOrWhiteSpace(fsmName)) return false;
        string n = fsmName!.Trim();
        // Exclude known auxiliary/non-AI FSMs.
        if (ContainsIgnoreCase(n, "Stun") ||
            ContainsIgnoreCase(n, "Effect") ||
            ContainsIgnoreCase(n, "Audio") ||
            ContainsIgnoreCase(n, "Sound") ||
            ContainsIgnoreCase(n, "Particle") ||
            ContainsIgnoreCase(n, "Camera") ||
            ContainsIgnoreCase(n, "Corpse") ||
            ContainsIgnoreCase(n, "Death") ||
            ContainsIgnoreCase(n, "Bench") ||
            ContainsIgnoreCase(n, "Dialogue") ||
            ContainsIgnoreCase(n, "Conversation") ||
            ContainsIgnoreCase(n, "Shop") ||
            ContainsIgnoreCase(n, "Quest") ||
            ContainsIgnoreCase(n, "Reward"))
            return false;

        return string.Equals(n, "Control", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(n, "FSM", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(n, "AI", StringComparison.OrdinalIgnoreCase) ||
               ContainsIgnoreCase(n, "Control") ||
               ContainsIgnoreCase(n, "Boss");
    }

    public static bool IsExcludedNonCombatObjectName(string? name, string? path)
    {
        string combined = ((name ?? "") + " " + (path ?? "")).Trim();
        if (combined.Length == 0) return false;
        return ContainsIgnoreCase(combined, "Bench") ||
               ContainsIgnoreCase(combined, "NPC") ||
               ContainsIgnoreCase(combined, "Shop") ||
               ContainsIgnoreCase(combined, "Quest") ||
               ContainsIgnoreCase(combined, "Dialogue") ||
               ContainsIgnoreCase(combined, "Cutscene") ||
               ContainsIgnoreCase(combined, "Bellway") ||
               ContainsIgnoreCase(combined, "Tube") ||
               ContainsIgnoreCase(combined, "Transition") ||
               ContainsIgnoreCase(combined, "Door") ||
               ContainsIgnoreCase(combined, "Gate") ||
               ContainsIgnoreCase(combined, "Camera") ||
               ContainsIgnoreCase(combined, "HUD");
    }

    /// <summary>
    /// Selects which player's transform <c>LineOfSightDetector.Update</c> should raycast toward.
    /// - Keeps the ray aligned with the combatant's chosen target when that target satisfies the
    ///   detector's alert ranges (or when the detector has no alert ranges) and has clear sight.
    /// - If the chosen target is occluded or outside an asymmetric alert volume, prefers the nearest
    ///   valid in-range player who actually has clear line of sight (so a closer teammate hiding
    ///   behind a wall cannot blind an enemy to a visible teammate right in front of it).
    /// - If no in-range player has clear line of sight, points the ray at an occluded in-range player
    ///   (never an out-of-range player with clear sight), preventing false-positive wall sight.
    /// </summary>
    public static int SelectLineOfSightTargetPlayerId(
        int chosenTargetPlayerId,
        bool hasAlertRanges,
        bool chosenInsideAlertRange,
        bool chosenHasClearLos,
        int nearestVisibleInRangePlayerId,
        int nearestInRangePlayerId)
    {
        if (chosenTargetPlayerId < 0) return -1;
        bool chosenEligible = !hasAlertRanges || chosenInsideAlertRange;
        if (chosenEligible && chosenHasClearLos) return chosenTargetPlayerId;
        if (nearestVisibleInRangePlayerId >= 0) return nearestVisibleInRangePlayerId;
        if (chosenEligible) return chosenTargetPlayerId;
        return nearestInRangePlayerId >= 0 ? nearestInRangePlayerId : chosenTargetPlayerId;
    }

    /// <summary>
    /// Computes the authoritative <c>AlertRange.unalertTimer</c> value when a remote teammate is
    /// still inside the alert range while the local authority hero has stepped out.
    /// </summary>
    public static float ResolveUnalertTimer(
        float currentTimer,
        bool countUnalertTime,
        bool flexibleTargeting,
        bool anyRemotePeerInRange)
    {
        if (!countUnalertTime || currentTimer <= 0f || !flexibleTargeting || !anyRemotePeerInRange)
            return currentTimer;
        return 0f;
    }

    public static float SqrDistance(float ax, float ay, float bx, float by) =>
        (ax - bx) * (ax - bx) + (ay - by) * (ay - by);

    private static bool ContainsIgnoreCase(string source, string token) =>
        source.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;
}
