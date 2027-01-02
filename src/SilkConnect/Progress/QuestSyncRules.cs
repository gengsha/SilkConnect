using System;
using System.Collections.Generic;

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
    internal static bool CanHostQuestStage(bool prerequisite, bool defeated, QuestSaveState local, bool canComplete = false) =>
        prerequisite && !defeated && !canComplete && local.IsAccepted && !local.IsCompleted;

    internal static bool CanAssistQuestStage(bool prerequisite, bool defeated, QuestSaveState local, bool sameSceneHost) =>
        sameSceneHost && prerequisite && !defeated && !local.IsAccepted && !local.IsCompleted;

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

}
