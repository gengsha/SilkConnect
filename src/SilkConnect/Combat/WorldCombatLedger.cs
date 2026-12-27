using System;
using System.Collections.Generic;
using System.Linq;
namespace SilkConnect.Combat;

internal static class PromotionBarrierRules
{
    internal const float MissingCheckpointGraceSeconds = 1.5f;
    internal const float RestoreFailureGraceSeconds = 2.0f;

    // Reliable baseline snapshots are delivered before WorldBaseline/EncounterBaseline.
    // Wait briefly for any in-flight chunked checkpoints, then fall back to synced pose+HP
    // so a sole successor never deadlocks when the departed authority left before capturing
    // every enemy (for example during solo cadence).
    internal static bool CanFallbackMissingCheckpoint(float elapsedSeconds, bool hasPendingWork) =>
        !hasPendingWork && elapsedSeconds >= MissingCheckpointGraceSeconds;

    internal static bool CanFallbackRestoreFailure(float elapsedSeconds) =>
        elapsedSeconds >= RestoreFailureGraceSeconds;

    internal static bool CanDropStuckPending(float elapsedSeconds) =>
        elapsedSeconds >= RestoreFailureGraceSeconds;
}

internal static class AbsentAuthoredEnemyRules
{
    // Wait two frames after readiness/binding so native Start() and one-frame
    // DelayEvaluate() activators finish before deciding an authored enemy is absent.
    internal const int AuthoritySettleFrames = 2;
    internal const float UnconfirmedHideGraceSeconds = 2.5f;
    internal const float UnconfirmedEmptyRoomGraceSeconds = 4.0f;

    internal static bool ShouldDeferInitialAbsentCheck(ushort scopeId, bool owns, bool ready, bool spawned,
        bool hasSpecialDeath, bool isBossActor, bool isAuthoredBell, uint revision, bool activeInHierarchy,
        int framesSinceReady, int framesSinceBound) =>
        scopeId == 0 && owns && ready && !spawned && !hasSpecialDeath && !isBossActor && !isAuthoredBell &&
        revision == 0 && !activeInHierarchy &&
        (framesSinceReady < AuthoritySettleFrames || framesSinceBound < AuthoritySettleFrames);

    internal static bool CanPublishInitialAbsent(ushort scopeId, bool owns, bool ready, bool spawned,
        bool hasSpecialDeath, bool isBossActor, bool isAuthoredBell, uint revision, bool isDead,
        bool activeInHierarchy, bool hasSaveOrWorldGate, int framesSinceReady, int framesSinceBound) =>
        scopeId == 0 && owns && ready && !spawned && !hasSpecialDeath && !isBossActor && !isAuthoredBell &&
        revision == 0 && framesSinceReady >= AuthoritySettleFrames && framesSinceBound >= AuthoritySettleFrames &&
        (isDead || !activeInHierarchy && hasSaveOrWorldGate);

    // Retired tombstones hide an enemy visible on a replica without mutating
    // HealthManager.isDead (protecting PersistentBoolItem saves) and without
    // clearing activeSelf on children already hidden under an inactive parent.
    internal static bool ShouldDeactivateOnTerminal(EnemyLife life, bool activeInHierarchy) =>
        life == EnemyLife.Dead || life == EnemyLife.Retired && activeInHierarchy;

    internal static bool ShouldHideUnconfirmedReplica(ushort scopeId, bool owns, bool ready, ulong epoch,
        bool spawned, bool hasHealth, bool hasSpecialDeath, bool isBossActor, bool isAuthoredBell,
        bool frozen, uint revision, ulong snapshotEpoch, bool hasPendingSnapshot,
        bool activeInHierarchy, bool alreadyHidden, float secondsSinceEpochReady, float secondsSinceBound,
        bool hasAnyConfirmedActorInEpoch) =>
        scopeId == 0 && !owns && ready && epoch != 0 && !spawned && hasHealth && !hasSpecialDeath &&
        !isBossActor && !isAuthoredBell && frozen && revision == 0 && snapshotEpoch != epoch &&
        !hasPendingSnapshot && activeInHierarchy && !alreadyHidden &&
        secondsSinceBound >= UnconfirmedHideGraceSeconds &&
        secondsSinceEpochReady >= (hasAnyConfirmedActorInEpoch ? UnconfirmedHideGraceSeconds : UnconfirmedEmptyRoomGraceSeconds);

    internal static bool ShouldRestoreUnconfirmedHidden(bool unconfirmedHidden, uint revision) =>
        unconfirmedHidden && revision == 0;

    // Keep an initially absent pre-dead actor parked as Retired rather than letting
    // ReadLife upgrade it to Dead on the next WakeParked tick (which would mark isDead on replicas).
    internal static EnemyLife NormalizeInitialAbsentLife(bool initialAbsent, EnemyLife life) =>
        initialAbsent && life != EnemyLife.Alive ? EnemyLife.Retired : life;
}

// A scene contains independent entity incarnations. A phase HP refill is not a
// victory; only the native controller can complete an encounter.
internal sealed class WorldCombatLedger
{
    internal ushort ScopeId { get; }
    private readonly Func<ulong>? allocateEpoch;
    internal WorldCombatLedger(ushort scopeId = 0, Func<ulong>? allocateEpoch = null)
    {
        ScopeId = scopeId;
        this.allocateEpoch = allocateEpoch;
    }
    private void AdvanceEpoch() => Epoch = allocateEpoch?.Invoke() ?? checked(Epoch + 1);
    private readonly List<SceneParticipant> members = new();
    private readonly Dictionary<ulong, WorldEntityState> entities = new();
    private readonly Dictionary<ulong, uint> poses = new();
    internal SceneParticipant? Authority => members.Count == 0 ? null : members[0];
    internal ulong Epoch { get; private set; }
    internal bool Ready { get; private set; }
    internal ulong Attempt { get; private set; }
    internal void FollowEncounter(SceneParticipant? authority, ulong epoch, ulong attempt, bool ready)
    {
        if (Attempt != attempt) entities.Clear();
        if (Epoch != epoch || Attempt != attempt) poses.Clear();
        members.Clear();
        if (authority is { } owner) members.Add(owner);
        Epoch = epoch;
        Attempt = attempt;
        Ready = ready && authority.HasValue;
    }
    internal bool Owns(SceneParticipant member, ulong epoch) => epoch == Epoch && Authority is { } owner && owner.Equals(member);
    internal bool Enter(SceneParticipant member)
    {
        if (member.Connection == 0 || member.Visit <= 0 || members.Any(item => item.Player == member.Player)) return false;
        if (members.Count == 0) { AdvanceEpoch(); Ready = false; }
        members.Add(member); return true;
    }
    internal bool Leave(SceneParticipant member)
    {
        int index = members.IndexOf(member); if (index < 0) return false;
        members.RemoveAt(index);
        if (members.Count == 0) entities.Clear();
        if (index != 0) return false;
        poses.Clear();
        Ready = false; if (members.Count != 0) AdvanceEpoch();
        return true;
    }
    internal bool RotateUnreadyAuthority()
    {
        if (ScopeId != 0 || Ready || members.Count < 2) return false;
        var previous = members[0];
        members.RemoveAt(0);
        members.Add(previous);
        poses.Clear();
        AdvanceEpoch();
        return true;
    }
    internal bool Acknowledge(SceneParticipant member, ulong epoch)
    { if (!Owns(member, epoch)) return false; Ready = true; return true; }
    internal WorldEntityState[] Snapshot() => entities.Values.ToArray();
    internal bool TryGet(ulong id, out WorldEntityState state) => entities.TryGetValue(id, out state!);
    internal bool Publish(SceneParticipant member, ulong epoch, WorldEntityState state)
    {
        if (!Ready || !Owns(member, epoch) || state.Id == 0 || state.Lifecycle == 0 || state.Revision == 0 ||
            state.Hp < 0 || state.Hp > 100000000 || state.Path.Length is 0 or > 1024 || state.Prefab.Length > 256 ||
            !Enum.IsDefined(typeof(EnemyLife), state.Life)) return false;
        if (entities.TryGetValue(state.Id, out var prior))
        {
            if (state.Path != prior.Path || state.Prefab != prior.Prefab || state.Spawned != prior.Spawned ||
                state.Lifecycle < prior.Lifecycle || state.Lifecycle == prior.Lifecycle &&
                (state.Revision <= prior.Revision || prior.Life != EnemyLife.Alive && state.Life == EnemyLife.Alive) ||
                state.Lifecycle > prior.Lifecycle && (state.Lifecycle != prior.Lifecycle + 1 || state.Revision != 1 || state.Life != EnemyLife.Alive)) return false;
        }
        else if (state.Lifecycle != 1 || state.Revision != 1 ||
            state.Life != EnemyLife.Alive && !(ScopeId == 0 && !state.Spawned && state.Life == EnemyLife.Retired)) return false;
        if (prior == null || prior.Lifecycle != state.Lifecycle || state.Life != EnemyLife.Alive) poses.Remove(state.Id);
        entities[state.Id] = state; return true;
    }
    internal bool AcceptPose(SceneParticipant member, ulong epoch, ulong entity, uint lifecycle, uint sequence)
    {
        if (!Ready || !Owns(member, epoch) || sequence == 0 || !IsLive(entity, lifecycle) ||
            poses.TryGetValue(entity, out var prior) && sequence <= prior) return false;
        poses[entity] = sequence; return true;
    }
    internal bool IsCurrentPose(ulong entity, uint lifecycle, uint revision) =>
        IsLive(entity, lifecycle) && poses.TryGetValue(entity, out var latest) && latest == revision;
    internal bool IsLive(ulong entity, uint lifecycle) => entities.TryGetValue(entity, out var item) &&
        item.Lifecycle == lifecycle && item.Life == EnemyLife.Alive;
}

#if WITH_SSMP
// A terminal snapshot still carries the final position, identity and incarnation.
// Only a live checkout consumes presentation, contact or recovery payloads.
internal static class WorldFrameRetention
{
    internal static void Capture(CombatPacket retained, CombatPacket source, CombatPacket? previous)
    {
        retained.X = source.X; retained.Y = source.Y;
        retained.VelocityX = source.VelocityX; retained.VelocityY = source.VelocityY; retained.Facing = source.Facing;
        if (retained.Life != EnemyLife.Alive) return;
        bool sameLife = previous != null && previous.Entity == retained.Entity && previous.Lifecycle == retained.Lifecycle;
        retained.CopyPresentationFrom(!source.HasPresentation && sameLife ? previous! : source);
        retained.CopyNativeFrom(!source.HasNativeState && sameLife ? previous! : source);
        retained.ProjectileVisual = source.ProjectileVisual;
    }

    internal static bool EvidenceOnly(CombatPacket snapshot, bool bound, bool pending, bool hasEffects, bool hasAdoptableNative = false) =>
        snapshot.Spawned && snapshot.Life != EnemyLife.Alive && !bound && !pending && !hasEffects && !hasAdoptableNative;
}
#endif

internal sealed class WorldEntityState
{
    internal readonly ulong Id;
    internal readonly uint Lifecycle, Revision;
    internal readonly string Path, Prefab;
    internal readonly bool Spawned;
    internal readonly int Hp;
    internal readonly EnemyLife Life;
    internal WorldEntityState(ulong id, uint lifecycle, uint revision, string path, string prefab, bool spawned, int hp, EnemyLife life) =>
        (Id, Lifecycle, Revision, Path, Prefab, Spawned, Hp, Life) = (id, lifecycle, revision, path, prefab, spawned, hp, life);
}
