using System;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Progress;

internal readonly struct QuestSaveState
{
    internal bool IsAccepted { get; }
    internal bool IsCompleted { get; }
    internal bool HasSettlingMarker { get; }
    internal bool HasRewardReceipt { get; }
    internal bool HasEffectReceipt { get; }

    internal QuestSaveState(bool isAccepted, bool isCompleted, bool hasSettlingMarker = false,
        bool hasRewardReceipt = false, bool hasEffectReceipt = false)
    {
        IsAccepted = isAccepted;
        IsCompleted = isCompleted;
        HasSettlingMarker = hasSettlingMarker;
        HasRewardReceipt = hasRewardReceipt;
        HasEffectReceipt = hasEffectReceipt;
    }
}

internal enum QuestSettlementDecision
{
    None,
    WaitForAcceptance,
    BlockedByBranchConflict,
    BlockedByPrerequisite,
    ReadyToSettle,
    RecoverPartialEffects
}

internal static class QuestSyncRules
{
    internal static bool CanOfferCompletion(QuestSource quest, QuestSaveState local) =>
        quest.Id != ProgressId.None &&
        quest.Policy is QuestSyncPolicy.AcceptGatedSettle or QuestSyncPolicy.Dedicated or QuestSyncPolicy.LocalStoryGate &&
        local.IsCompleted;

    internal static QuestSettlementDecision Evaluate(
        QuestSource quest,
        bool inRoomCompleted,
        QuestSaveState local,
        Func<string, QuestSaveState> readByName)
    {
        if (!inRoomCompleted || quest.Policy != QuestSyncPolicy.AcceptGatedSettle)
            return QuestSettlementDecision.None;

        foreach (var conflictName in quest.ConflictingQuests)
        {
            var conflict = readByName(conflictName);
            if (conflict.IsAccepted || conflict.IsCompleted)
                return QuestSettlementDecision.BlockedByBranchConflict;
        }

        if (local.IsCompleted)
        {
            // Native completion (no settling marker) is preserved as-is.
            // If an earlier remote settlement was interrupted before effects finished, re-enter to recover.
            return local.HasSettlingMarker && !local.HasEffectReceipt
                ? QuestSettlementDecision.RecoverPartialEffects
                : QuestSettlementDecision.None;
        }

        if (!local.IsAccepted)
            return QuestSettlementDecision.WaitForAcceptance;

        foreach (var reqName in quest.RequiredCompleteQuests)
        {
            if (!readByName(reqName).IsCompleted)
                return QuestSettlementDecision.BlockedByPrerequisite;
        }

        return QuestSettlementDecision.ReadyToSettle;
    }

    internal static QuestSource[] OrderByDependencies(IEnumerable<QuestSource> quests)
    {
        var input = quests.ToArray();
        var byName = new Dictionary<string, QuestSource>(StringComparer.Ordinal);
        foreach (var q in input) byName[q.Name] = q;

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<QuestSource>(input.Length);

        void Visit(QuestSource q)
        {
            if (!visited.Add(q.Name)) return;
            active.Add(q.Name);
            if (q.PreviousStep != null && byName.TryGetValue(q.PreviousStep, out var prev) && !active.Contains(prev.Name))
                Visit(prev);
            foreach (var reqName in q.RequiredCompleteQuests)
                if (byName.TryGetValue(reqName, out var req) && !active.Contains(req.Name))
                    Visit(req);
            active.Remove(q.Name);
            ordered.Add(q);
        }

        foreach (var q in input) Visit(q);
        return ordered.ToArray();
    }
}

/// <summary>
/// Per-(saveSlot, questId) coalescing queue used to defer quest settlement while the player is
/// in dialogue, transitioning scenes, saving, or inside a native BeginQuest/TryEndQuest callback.
/// </summary>
internal sealed class QuestSettlementQueue
{
    private readonly Queue<(int Slot, ProgressId QuestId)> queue = new();
    private readonly HashSet<(int Slot, ProgressId QuestId)> pending = new();

    internal int Count => queue.Count;

    internal bool Contains(int slot, ProgressId questId) => pending.Contains((slot, questId));

    internal bool Enqueue(int slot, ProgressId questId)
    {
        if (slot <= 0 || questId == ProgressId.None) return false;
        var key = (slot, questId);
        if (!pending.Add(key)) return false;
        queue.Enqueue(key);
        return true;
    }

    internal int EnqueueEligible(
        int slot,
        IEnumerable<ProgressId> roomCompleted,
        Func<QuestSource, QuestSaveState> readQuest,
        Func<string, QuestSaveState> readByName)
    {
        if (slot <= 0) return 0;
        var candidates = new List<QuestSource>();
        foreach (var id in roomCompleted)
        {
            if (!QuestCatalog.TryGetById(id, out var source)) continue;
            if (source.Policy != QuestSyncPolicy.AcceptGatedSettle) continue;
            candidates.Add(source);
        }

        int added = 0;
        foreach (var source in QuestSyncRules.OrderByDependencies(candidates))
        {
            var decision = QuestSyncRules.Evaluate(source, true, readQuest(source), readByName);
            if (decision is QuestSettlementDecision.ReadyToSettle or QuestSettlementDecision.RecoverPartialEffects)
                if (Enqueue(slot, source.Id)) added++;
        }
        return added;
    }

    internal bool TryDequeueForSlot(int activeSlot, out ProgressId questId)
    {
        while (queue.Count > 0)
        {
            var item = queue.Dequeue();
            pending.Remove(item);
            if (item.Slot != activeSlot) continue;
            questId = item.QuestId;
            return true;
        }
        questId = ProgressId.None;
        return false;
    }

    internal void Clear()
    {
        queue.Clear();
        pending.Clear();
    }

    internal void ClearExceptSlot(int activeSlot)
    {
        if (queue.Count == 0) return;
        var kept = new List<(int Slot, ProgressId QuestId)>(queue.Count);
        while (queue.Count > 0)
        {
            var item = queue.Dequeue();
            if (item.Slot == activeSlot) kept.Add(item);
            else pending.Remove(item);
        }
        foreach (var item in kept) queue.Enqueue(item);
    }
}
