using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace SilkConnect.Combat;

internal enum EncounterPhase : byte { Idle, Opening, Fighting, Settling, Completed }

// Scene visitors can observe a running encounter without personally entering it.
// Entry still controls simulation, damage requests, and native completion logic.
internal static class EncounterViewRules
{
    internal static bool CanObserve(bool baselineReceived, ulong attempt, EncounterPhase phase) =>
        baselineReceived && attempt != 0 && phase >= EncounterPhase.Fighting;
}

internal static class EncounterEntryRules
{
    internal static bool CanAutoDetectEntryActor(bool hasExplicitEntryAlert, bool hasNativeTriggerCollider, byte wave,
        bool activeInHierarchy, bool hasBattleSceneEnemy, bool canTriggerNativeBattleStart) =>
        !hasExplicitEntryAlert && !hasNativeTriggerCollider && wave == 1 && activeInHierarchy &&
        !hasBattleSceneEnemy && canTriggerNativeBattleStart;

    internal static bool AllowsPreBattleSimulation(bool isEntryActor, byte enemyWave, byte appliedWave, bool hasRemoteActiveFight) =>
        isEntryActor && enemyWave > appliedWave && !hasRemoteActiveFight;

    internal static bool AcceptsNativeStartCall(bool heroReady, bool hasExplicitEntryAlert, bool hasOwnTriggerCollider,
        bool atNativeTrigger, bool scannedLayout, bool entryAlertSeen) =>
        heroReady && (atNativeTrigger || scannedLayout && (entryAlertSeen || !hasExplicitEntryAlert && !hasOwnTriggerCollider));

    internal const float EnclosingHorizontalGateSpan = 8f;
    internal const float EnclosingVerticalGateSpan = 8f;

    internal static bool CanAdmitLateJoin(bool atNativeTrigger, bool insideGateBounds, bool inEntryAlertRange,
        bool nearUnenclosedArena) =>
        atNativeTrigger || insideGateBounds || inEntryAlertRange || nearUnenclosedArena;

    internal static bool HasEnclosingHorizontalGates(int validGates, float minX, float maxX) =>
        validGates >= 2 && maxX - minX >= EnclosingHorizontalGateSpan;

    internal static bool HasEnclosingVerticalGates(int validGates, float minX, float maxX, float minY, float maxY) =>
        validGates >= 2 && maxX - minX < EnclosingHorizontalGateSpan && maxY - minY >= EnclosingVerticalGateSpan;

    internal static bool IsInsideGateEnclosure(int validGates, float minX, float maxX, float minY, float maxY,
        float heroX, float heroY)
    {
        if (HasEnclosingHorizontalGates(validGates, minX, maxX))
            return heroX > minX + 0.5f && heroX < maxX - 0.5f && heroY >= minY - 6f && heroY <= maxY + 12f;
        if (HasEnclosingVerticalGates(validGates, minX, maxX, minY, maxY))
            return heroY > minY + 0.5f && heroY < maxY - 0.5f && heroX >= minX - 14f && heroX <= maxX + 14f;
        return false;
    }

    internal static bool IsOnArenaSideOfSingleGate(int validGates, float minGateX, float maxGateX,
        float arenaAnchorX, float heroX)
    {
        if (validGates <= 0) return true;
        if (arenaAnchorX > maxGateX + 1f) return heroX > maxGateX + 0.5f;
        if (arenaAnchorX < minGateX - 1f) return heroX < minGateX - 0.5f;
        return true;
    }

    internal static bool IsNativeSettlementComplete(bool hasController, bool nativeCompleted, bool nativeEnding,
        bool nativeEndFinished, bool hasCompletionFlag, bool completionFlagSet, bool allGateCollidersDisabled) =>
        hasController && nativeCompleted && (!nativeEnding || nativeEndFinished) &&
        (hasCompletionFlag ? completionFlagSet : allGateCollidersDisabled);
}

// Published as a single reliable value. Zero HP is a terminal receipt, and -1 denotes
// a future slot. Every started wave remains represented when the next wave queues.
internal sealed class EncounterSnapshot
{
    internal readonly ulong Attempt;
    internal readonly uint Revision;
    internal readonly EncounterPhase Phase;
    internal readonly byte ActiveWave, QueuedWave;
    internal readonly int[] Hp;

    internal EncounterSnapshot(ulong attempt, uint revision, EncounterPhase phase, byte activeWave, byte queuedWave, int[] hp) =>
        (Attempt, Revision, Phase, ActiveWave, QueuedWave, Hp) = (attempt, revision, phase, activeWave, queuedWave, hp);

    internal static EncounterSnapshot Opening(EncounterDefinition definition, ulong attempt)
    {
        var hp = new int[definition.EnemyCount];
        Array.Fill(hp, (int)-1);
        return new EncounterSnapshot(attempt, 1, EncounterPhase.Opening, 0, 1, hp);
    }

    internal bool IsLive(ulong entity) => entity >= 1 && entity <= (ulong)Hp.Length && Hp[(int)entity - 1] > 0;

    internal bool TryDamage(ulong entity, EncounterSnapshot prior, out int before, out int after)
    {
        before = after = 0;
        if (Attempt != prior.Attempt || entity == 0 || entity > (ulong)Hp.Length || Hp.Length != prior.Hp.Length) return false;
        int index = (int)entity - 1;
        if (prior.Hp[index] <= 0 || Hp[index] < 0 || Hp[index] >= prior.Hp[index]) return false;
        before = prior.Hp[index]; after = Hp[index];
        return true;
    }

    internal bool IsValid(EncounterDefinition definition)
    {
        if (Attempt == 0 || Revision == 0 || Hp.Length != definition.EnemyCount || ActiveWave > definition.WaveCount ||
            Phase is < EncounterPhase.Opening or > EncounterPhase.Completed ||
            QueuedWave != 0 && (QueuedWave != ActiveWave + 1 || QueuedWave > definition.WaveCount) ||
            Phase == EncounterPhase.Opening && (ActiveWave != 0 || QueuedWave != 1) ||
            Phase == EncounterPhase.Fighting && ActiveWave == 0 ||
            Phase >= EncounterPhase.Settling && (ActiveWave != definition.WaveCount || QueuedWave != 0)) return false;

        var survivorsByWave = new int[definition.WaveCount + 1];
        for (int i = 0; i < Hp.Length; i++)
        {
            var enemy = definition.Enemy(i);
            int hp = Hp[i];
            if (enemy.Wave > ActiveWave ? hp != -1 : hp < 0 || hp > definition.MaxEnemyHp(i)) return false;
            if (hp > 0) survivorsByWave[enemy.Wave]++;
        }

        int survivors = 0;
        for (int wave = 1; wave <= ActiveWave; wave++)
        {
            survivors += survivorsByWave[wave];
            if ((wave < ActiveWave || QueuedWave != 0) && survivors > definition.RemainingToAdvance(wave)) return false;
        }
        return Phase < EncounterPhase.Settling || survivors == 0;
    }

    internal bool CanFollow(EncounterDefinition definition, EncounterSnapshot prior)
    {
        if (Attempt != prior.Attempt || Revision <= prior.Revision || prior.Hp.Length != definition.EnemyCount ||
            Phase < prior.Phase || ActiveWave < prior.ActiveWave || prior.Phase == EncounterPhase.Completed ||
            prior.QueuedWave != 0 && ActiveWave == prior.ActiveWave && QueuedWave != prior.QueuedWave || !IsValid(definition)) return false;
        for (int i = 0; i < Hp.Length; i++)
            if (prior.Hp[i] == 0 && Hp[i] != 0) return false;
        return true;
    }

}

internal enum EncounterAdmission { Rejected, Joined, NewAuthority }

// Scene presence, entry consent, authority readiness and attempt lifetime are independent.
// The room serializes calls under its existing state lock.
internal sealed class EncounterLedger
{
    private readonly List<SceneParticipant> visitors = new();
    private readonly List<SceneParticipant> entered = new();
    private readonly Dictionary<SceneParticipant, AttackSequenceWindow> hitSequences = new();
    private ulong lastAttempt;
    private uint bossPresentation;
    internal bool AcceptBossPresentation(SceneParticipant publisher, ulong epoch, ulong attempt, uint milestone)
    {
        if (Definition.NativeBoss is not { HasAftermath: true } || !Ready || !Owns(publisher, epoch, attempt) ||
            Snapshot?.Phase != EncounterPhase.Fighting || milestone is < 1 or > 2 || milestone <= bossPresentation) return false;
        bossPresentation = milestone;
        return true;
    }
    internal EncounterDefinition Definition { get; }
    internal DamageRanking Ranking { get; } = new();
    internal uint RankingRevision { get; private set; }
    internal ulong LastAttempt => lastAttempt;

    internal bool SettleDamage(DamageFrom hit, string name, int before, int after)
    {
        if (!Ranking.Settle(hit, name, before, after)) return false;
        RankingRevision = checked(RankingRevision + 1);
        return true;
    }

    internal EncounterLedger(EncounterDefinition definition) => Definition = definition;
    internal ulong Epoch { get; private set; }
    internal bool Ready { get; private set; }
    internal long AuthorityStartedAt { get; private set; }
    internal SceneParticipant? Authority => entered.Count == 0 ? null : entered[0];
    internal EncounterSnapshot? Snapshot { get; private set; }
    internal bool HasEntered(SceneParticipant member) => entered.Contains(member);
    internal bool Enter(SceneParticipant member)
    {
        if (member.Connection == 0 || member.Visit <= 0 || visitors.Exists(other => other.Player == member.Player)) return false;
        visitors.Add(member);
        return true;
    }

    // The first native trigger wins, including simultaneous entries before the peer saw the baseline.
    // Never redirect into an old completion or a different room in a multi-arena scene.
    internal EncounterLedger? ActiveAlternative(IReadOnlyDictionary<ushort, EncounterLedger> ledgers) =>
        Snapshot == null && Definition.OtherWorldId != 0 && ledgers.TryGetValue(Definition.OtherWorldId, out var other) &&
        other.Definition.OtherWorldId == Definition.Id && other.Authority != null &&
        other.Snapshot?.Phase is EncounterPhase.Opening or EncounterPhase.Fighting ? other : null;

    internal EncounterAdmission Admit(SceneParticipant member, ulong epoch, ulong attempt)
    {
        if (!visitors.Contains(member) || epoch != Epoch || attempt != (Snapshot?.Attempt ?? 0) || entered.Contains(member))
            return EncounterAdmission.Rejected;
        if (Snapshot?.Phase == EncounterPhase.Completed) return EncounterAdmission.Joined;
        entered.Add(member);
        if (entered.Count != 1) return EncounterAdmission.Joined;
        if (Snapshot == null)
        {
            Ranking.Clear();
            bossPresentation = 0;
            Snapshot = EncounterSnapshot.Opening(Definition, checked(++lastAttempt));
        }
        AdvanceEpoch();
        return EncounterAdmission.NewAuthority;
    }

    internal bool Leave(SceneParticipant member)
    {
        if (!visitors.Remove(member)) return false;
        bool authorityChanged = Authority is { } authority && authority.Equals(member);
        entered.Remove(member);
        hitSequences.Remove(member);
        if (visitors.Count == 0 && Snapshot != null && (Snapshot.Phase < EncounterPhase.Settling || Definition.ResetWhenEmpty))
        {
            Snapshot = null;
            Ranking.Clear();
        }
        if (authorityChanged) AdvanceEpoch();
        return authorityChanged;
    }

    internal bool Withdraw(SceneParticipant member, ulong epoch, ulong attempt)
    {
        if (Epoch != epoch || Snapshot?.Attempt != attempt || Snapshot.Phase >= EncounterPhase.Settling ||
            !entered.Contains(member)) return false;
        bool wasAuthority = Authority is { } authority && authority.Equals(member);
        entered.Remove(member);
        hitSequences.Remove(member);
        if (entered.Count == 0)
        {
            Snapshot = null;
            Ranking.Clear();
        }
        if (!wasAuthority) return false;
        AdvanceEpoch();
        return true;
    }

    internal bool RotateUnreadyAuthority()
    {
        if (Ready || entered.Count < 2 || Snapshot is not { Phase: < EncounterPhase.Completed }) return false;
        var previous = entered[0];
        entered.RemoveAt(0);
        entered.Add(previous);
        AdvanceEpoch();
        return true;
    }

    internal void Clear()
    {
        visitors.Clear();
        entered.Clear();
        hitSequences.Clear();
        Snapshot = null;
        Ranking.Clear();
        AdvanceEpoch();
    }

    internal bool Acknowledge(SceneParticipant member, ulong epoch, ulong attempt)
    {
        if (Ready || !Owns(member, epoch, attempt) || Snapshot?.Phase == EncounterPhase.Completed) return false;
        Ready = true;
        return true;
    }

    internal bool Publish(SceneParticipant member, ulong epoch, EncounterSnapshot next)
    {
        if (!Ready || !Owns(member, epoch, next.Attempt) || Snapshot is not { } prior || !next.CanFollow(Definition, prior)) return false;
        Snapshot = next;
        RankingRevision = checked(RankingRevision + 1);
        return true;
    }

    internal bool CanHit(SceneParticipant member, ulong epoch, ulong attempt, ulong entity) =>
        Ready && Epoch == epoch && entered.Contains(member) && Snapshot is { Phase: EncounterPhase.Fighting } state &&
        state.Attempt == attempt && state.IsLive(entity);

    internal bool AcceptHitSequence(SceneParticipant member, uint sequence)
    {
        if (!hitSequences.TryGetValue(member, out var window)) hitSequences.Add(member, window = new AttackSequenceWindow());
        return window.TryAccept(sequence);
    }

    internal bool HasHitSequence(SceneParticipant member, uint sequence) =>
        hitSequences.TryGetValue(member, out var window) && window.Contains(sequence);

    internal bool Owns(SceneParticipant member, ulong epoch, ulong attempt) =>
        Epoch == epoch && Snapshot?.Attempt == attempt && Authority is { } authority && authority.Equals(member);

    private void AdvanceEpoch()
    {
        Epoch = checked(Epoch + 1);
        AuthorityStartedAt = Stopwatch.GetTimestamp();
        Ready = false;
    }
}
