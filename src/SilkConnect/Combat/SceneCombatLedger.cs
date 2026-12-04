using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace SilkConnect.Combat;

internal readonly struct SceneParticipant : IEquatable<SceneParticipant>
{
    internal readonly ushort Player;
    internal readonly ulong Connection;
    internal readonly int Visit;

    internal SceneParticipant(ushort player, ulong connection, int visit) =>
        (Player, Connection, Visit) = (player, connection, visit);

    public bool Equals(SceneParticipant other) => Player == other.Player && Connection == other.Connection && Visit == other.Visit;
    public override bool Equals(object? obj) => obj is SceneParticipant other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Player, Connection, Visit);
}

internal enum EnemyLife : byte { Alive, Dead, Retired }

internal readonly struct EnemyState
{
    internal readonly uint Revision;
    internal readonly int Hp;
    internal readonly EnemyLife Life;
    internal EnemyState(uint revision, int hp, EnemyLife life) => (Revision, Hp, Life) = (revision, hp, life);

    internal bool IsLive => Revision != 0 && Life == EnemyLife.Alive;

    internal bool CanFollow(EnemyState prior) => Revision > prior.Revision && (Life switch
    {
        EnemyLife.Alive => Hp > 0 && prior.Life == EnemyLife.Alive,
        EnemyLife.Dead => Hp == 0 && prior.Life == EnemyLife.Alive,
        EnemyLife.Retired => Hp == 0 && prior.Life != EnemyLife.Retired,
        _ => false
    });
}

// One server-side scene timeline. Callers serialize changes on the room's state lock.
// Full snapshots are copied before sending and commit before a successor can publish.
internal sealed class SceneCombatLedger
{
    private readonly List<SceneParticipant> members = new();
    private readonly Dictionary<ulong, EnemyState> states = new();
    internal DamageRanking Ranking { get; } = new();
    private ProjectileOrder projectiles = new();
    internal ulong Epoch { get; private set; }
    internal SceneParticipant? Authority => members.Count > 0 ? members[0] : null;
    internal bool Ready { get; private set; }
    internal long AuthorityStartedAt { get; private set; }

    internal bool Enter(SceneParticipant member)
    {
        if (member.Connection == 0 || member.Visit <= 0) return false;
        foreach (var existing in members)
            if (existing.Player == member.Player) return false;
        if (members.Count == 0) BeginAuthority();
        members.Add(member);
        return true;
    }

    internal bool Leave(SceneParticipant member)
    {
        int index = members.IndexOf(member);
        if (index < 0) return false;
        members.RemoveAt(index);
        if (index == 0)
        {
            Ready = false;
            if (members.Count == 0)
            {
                states.Clear();
                Ranking.Clear();
            }
            else BeginAuthority();
        }
        return true;
    }

    internal bool RotateUnreadyAuthority()
    {
        if (Ready || members.Count < 2) return false;
        var previous = members[0];
        members.RemoveAt(0);
        members.Add(previous);
        BeginAuthority();
        return true;
    }

    internal void Clear()
    {
        members.Clear();
        states.Clear();
        Ranking.Clear();
        Ready = false;
    }

    private void BeginAuthority()
    {
        projectiles = new ProjectileOrder();
        Epoch = checked(Epoch + 1);
        AuthorityStartedAt = Stopwatch.GetTimestamp();
        Ready = false;
    }

    internal bool AcknowledgeBaseline(SceneParticipant member, ulong epoch)
    {
        if (!IsAuthority(member, epoch)) return false;
        Ready = true;
        return true;
    }

    internal bool TryGetState(ulong entity, out EnemyState state) => states.TryGetValue(entity, out state);

    internal Dictionary<ulong, EnemyState> Snapshot() => new(states);

    internal bool IsLive(ulong entity) => states.TryGetValue(entity, out var state) && state.IsLive;

    internal bool Publish(SceneParticipant member, ulong epoch, ulong entity, EnemyState state)
    {
        if (!Ready || !IsAuthority(member, epoch) || entity == 0) return false;
        bool hadPrior = states.TryGetValue(entity, out var prior);
        if (!state.CanFollow(prior) || !hadPrior && (state.Life != EnemyLife.Alive || state.Revision != 1)) return false;
        states[entity] = state;
        return true;
    }

    internal bool ApplyProjectile(SceneParticipant member, ulong epoch, ulong source, uint id, bool retired) =>
        Ready && IsAuthority(member, epoch) && IsLive(source) && projectiles.TryApply(id, retired);

    internal bool ApplyProjectilePose(SceneParticipant member, ulong epoch, ulong source, uint id, uint revision) =>
        Ready && IsAuthority(member, epoch) && IsLive(source) && projectiles.TryPose(id, revision);

    private bool IsAuthority(SceneParticipant member, ulong epoch) =>
        epoch == Epoch && Authority is { } authority && authority.Equals(member);
}
