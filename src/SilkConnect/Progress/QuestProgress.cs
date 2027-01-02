#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Progress;

internal sealed partial class QuestProgress
{
    internal delegate bool SharedRewardGranter(ProgressId rewardId, out ICollectableUIMsgItem? popup);

    private static readonly FieldInfo DialogueInstance = AccessTools.Field(typeof(DialogueBox), "_instance");
    private static readonly FieldInfo DialogueRunning = AccessTools.Field(typeof(DialogueBox), "isDialogueRunning");
    private static readonly FieldInfo DialogueBoxOpen = AccessTools.Field(typeof(DialogueBox), "isBoxOpen");
    private static readonly FieldInfo YesNoInstance = AccessTools.Field(typeof(QuestYesNoBox), "_instance");
    private static readonly FieldInfo YesNoPendingYes = AccessTools.Field(typeof(YesNoBox), "currentYes");
    private static readonly FieldInfo YesNoPendingNo = AccessTools.Field(typeof(YesNoBox), "currentNo");
    private static readonly FieldInfo BoardDonateQuest = AccessTools.Field(typeof(QuestBoardInteractable), "donateQuest");
    private static readonly FieldInfo BoardUi = AccessTools.Field(typeof(QuestBoardInteractable), "questBoard");
    private static readonly MethodInfo BoardHideCurrency = AccessTools.Method(typeof(QuestItemBoard), "HideCurrencyCounters", new[] { typeof(FullQuestBase) });
    private static readonly MethodInfo BoardUpdateDisplay = AccessTools.Method(typeof(QuestBoardInteractable), "UpdateQuestDisplay");

    private static QuestProgress? active;
    [ThreadStatic] private static int callbackDepth;

    private readonly Func<ProgressId, bool> isRoomCompleted;
    private readonly Action<string> log;
    private readonly QuestSettlementQueue queue = new();
    private sealed class BoardRevision { internal ulong Value; }
    private readonly ConditionalWeakTable<QuestBoardInteractable, BoardRevision> refreshedBoards = new();
    private ulong boardRevision;
    private readonly HashSet<(int Slot, ProgressId QuestId)> loggedConflicts = new();

    internal QuestProgress(Harmony harmony, Room.RoomClient room, Func<ProgressId, bool> isRoomCompleted, Action<string> log)
    {
        this.room = room;
        this.isRoomCompleted = isRoomCompleted;
        this.log = log;
        active = this;

        var prompt = AccessTools.Method(typeof(QuestYesNoBox), "Open",
            new[] { typeof(Action), typeof(Action), typeof(bool), typeof(FullQuestBase), typeof(bool) });
        if (prompt != null)
            harmony.Patch(prompt, prefix: new HarmonyMethod(typeof(QuestProgress), nameof(BeforeWishPrompt)));

        var beginQuest = AccessTools.Method(typeof(FullQuestBase), nameof(FullQuestBase.BeginQuest),
            new[] { typeof(Action), typeof(bool) });
        if (beginQuest != null)
        {
            harmony.Patch(beginQuest,
                prefix: new HarmonyMethod(typeof(QuestProgress), nameof(BeforeBeginQuest)),
                postfix: new HarmonyMethod(typeof(QuestProgress), nameof(AfterBeginQuest)),
                finalizer: new HarmonyMethod(typeof(QuestProgress), nameof(ExitQuestCallback)));
        }
        else
        {
            log("[progress] warning: FullQuestBase.BeginQuest was not found for quest sync");
        }

        var tryEndQuest = AccessTools.Method(typeof(FullQuestBase), nameof(FullQuestBase.TryEndQuest),
            new[] { typeof(Action), typeof(bool), typeof(bool), typeof(bool) });
        if (tryEndQuest != null)
        {
            harmony.Patch(tryEndQuest,
                prefix: new HarmonyMethod(typeof(QuestProgress), nameof(EnterQuestCallback)),
                finalizer: new HarmonyMethod(typeof(QuestProgress), nameof(ExitQuestCallback)));
        }
        else
        {
            log("[progress] warning: FullQuestBase.TryEndQuest was not found for quest sync");
        }

        harmony.Patch(AccessTools.PropertyGetter(typeof(FullQuestBase), nameof(FullQuestBase.CanComplete)),
            postfix: new HarmonyMethod(typeof(QuestProgress), nameof(AfterCanComplete)));

        if (BoardUpdateDisplay != null)
        {
            harmony.Patch(AccessTools.Method(typeof(QuestBoardInteractable), "Start"),
                postfix: new HarmonyMethod(typeof(QuestProgress), nameof(AfterBoardStart)));
            harmony.Patch(AccessTools.Method(typeof(QuestBoardInteractable), "OnStartDialogue"),
                prefix: new HarmonyMethod(typeof(QuestProgress), nameof(BeforeBoardDialogue)));
        }

        var donate = AccessTools.Method(typeof(QuestBoardInteractable), "OnDonateQuestAccepted", new[] { typeof(FullQuestBase) });
        if (donate != null)
            harmony.Patch(donate, prefix: new HarmonyMethod(typeof(QuestProgress), nameof(BeforeDonation)));

        var takeDonateCurrency = AccessTools.Method(typeof(QuestBoardInteractable), "TakeDonateCurrency");
        if (takeDonateCurrency != null)
        {
            harmony.Patch(takeDonateCurrency,
                prefix: new HarmonyMethod(typeof(QuestProgress), nameof(BeforeTakeDonateCurrency)));
        }
    }

    private static void AfterCanComplete(FullQuestBase __instance, ref bool __result)
    {
        if (__result || active is not { } self || __instance == null || __instance.name != "Brolly Get" ||
            !__instance.IsAccepted || __instance.IsCompleted) return;
        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != "Bone_East_Umbrella") return;
        // Keep the native tailor sequence. A trusted room completion supplies
        // the turn-in requirement while the local NPC still awards the cloak.
        __result = self.isRoomCompleted(ProgressId.QuestBrollyGet);
    }

    private static void EnterQuestCallback() => callbackDepth++;

    private static void ExitQuestCallback()
    {
        if (callbackDepth > 0) callbackDepth--;
    }

    private static void AfterBeginQuest(FullQuestBase __instance)
    {
        var self = active;
        self?.TraceWish(__instance, WishStep.Result);
        if (self == null || __instance == null || !__instance.IsAccepted || __instance.IsCompleted) return;
        if (!QuestCatalog.TryGetByName(__instance.name, out var source)) return;
        if (source.Policy != QuestSyncPolicy.AcceptGatedSettle || !self.isRoomCompleted(source.Id)) return;
        var manager = GameManager.instance;
        if (manager == null || manager.profileID <= 0) return;

        if (self.queue.Enqueue(manager.profileID, source.Id))
            self.log($"[progress] quest.queued trigger=accept slot={manager.profileID} id={source.Id} quest=\"{source.Name}\"");
    }

    private static bool BeforeTakeDonateCurrency(QuestBoardInteractable __instance)
    {
        var self = active;
        if (self == null || __instance == null || BoardDonateQuest == null) return true;
        if (BoardDonateQuest.GetValue(__instance) is not FullQuestBase donateQuest || donateQuest == null) return true;
        if (!QuestCatalog.TryGetByName(donateQuest.name, out var source)) return true;
        if (source.Policy != QuestSyncPolicy.AcceptGatedSettle || !self.isRoomCompleted(source.Id)) return true;

        if (BoardUi?.GetValue(__instance) is QuestItemBoard ui && ui != null && BoardHideCurrency != null)
            BoardHideCurrency.Invoke(ui, new object[] { donateQuest });
        self.log($"[progress] quest.skippedDonateCost id={source.Id} quest=\"{source.Name}\"");
        return false;
    }

    internal static bool HasNativeRewardClaim(string name, ProgressId rewardId, PlayerData player, SceneData data)
    {
        if (!player.QuestCompletionData.GetData(name).IsCompleted) return false;
        // TryEndQuest can mark completion without granting the item. A known
        // cooperative completion needs its item-specific receipt, counted by the caller.
        return !QuestCatalog.TryGetByName(name, out var quest) || quest.RewardId != rewardId ||
            !HasReceipt(data, quest.SettlingReceiptKey);
    }

    internal static bool HasClaim(QuestSource source, PlayerData player) =>
        source.Id != ProgressId.None && player.QuestCompletionData.GetData(source.Name).IsCompleted;

    internal static bool IsInteractiveBusy()
    {
        if (callbackDepth > 0) return true;
        if (StaticVariableList.GetValue("IsInQuestBoardDepositSequence", false)) return true;

        if (DialogueInstance?.GetValue(null) is DialogueBox box && box != null)
        {
            if (DialogueRunning?.GetValue(box) is true ||
                DialogueBoxOpen?.GetValue(box) is true)
                return true;
        }

        return HasPendingWishChoice();
    }

    private static bool HasPendingWishChoice() =>
        YesNoInstance?.GetValue(null) is QuestYesNoBox yesNo && yesNo != null &&
        (YesNoPendingYes?.GetValue(yesNo) != null || YesNoPendingNo?.GetValue(yesNo) != null);

    internal static QuestSaveState TormentedWish(PlayerData player)
    {
        var data = player.QuestCompletionData.GetData("Tormented Trobbio");
        return new QuestSaveState(data.IsAccepted, data.IsCompleted);
    }

    internal static bool CanHostQuestStage(string scene)
    {
        if (PlayerData.instance is not { } player) return false;
        return scene switch
        {
            Combat.NativeStageSync.TrobbioScene => QuestSyncRules.CanHostQuestStage(player.blackThreadWorld,
                player.defeatedTormentedTrobbio, TormentedWish(player)),
            Combat.BossOutcomeRules.BeastflyScene => QuestManager.GetQuest(Combat.BeastflyHunt.Wish) is { } quest &&
                QuestSyncRules.CanHostQuestStage(player.defeatedSongGolem, player.GetBool(Combat.BossOutcomeRules.BeastflyFlag),
                    new QuestSaveState(quest.IsAccepted, quest.IsCompleted), quest.CanComplete),
            _ => false
        };
    }

    internal static bool HasTormentedWish(PlayerData player) =>
        TormentedWish(player) is { IsAccepted: true } or { IsCompleted: true };

    private int stageVisit = -1;

    internal void CheckStageVisit(int visit, int slot, string scene)
    {
        if (stageVisit == visit || !room.HasSceneAudience || !room.IsConnected ||
            GameManager._instance is not { GameState: GlobalEnums.GameState.PLAYING } manager || manager.profileID != slot ||
            manager.IsInSceneTransition || PlayerData.instance is not { } player ||
            SceneManager.GetActiveScene().name != scene || !room.HasQuestStagePeer()) return;
        if (scene == Combat.BossOutcomeRules.BeastflyScene)
        {
            if (!QuestSyncRules.CanAssistQuestStage(player.defeatedSongGolem, player.GetBool(Combat.BossOutcomeRules.BeastflyFlag),
                    Combat.BeastflyHunt.LocalWish(player), true) || !Combat.BeastflyHunt.TryAssist()) return;
        }
        else if (scene != Combat.NativeStageSync.TrobbioScene ||
            !QuestSyncRules.CanAssistQuestStage(player.blackThreadWorld, player.defeatedTormentedTrobbio, TormentedWish(player), true) ||
            !Combat.BossOutcomeSync.TryAssistTormentedStage()) return;
        stageVisit = visit;
        log($"[progress] stage.assist visit={visit} slot={slot} scene={scene}");
    }

    internal void Clear()
    {
        stageVisit = -1;
        donationBoard = null;
        wishWatch.Clear();
        queue.Clear();
        loggedConflicts.Clear();
    }

    internal bool HasPending => queue.Count != 0;

    internal void OnRoomCompleted(ProgressId id)
    {
        if (!QuestCatalog.TryGetById(id, out var source) || source.Policy != QuestSyncPolicy.AcceptGatedSettle) return;
        var manager = GameManager.instance;
        var player = PlayerData.instance;
        var data = SceneData.instance;
        if (manager == null || player == null || data == null || manager.profileID <= 0) return;

        var decision = Evaluate(source, true, player, data);
        if (decision is QuestSettlementDecision.ReadyToSettle or QuestSettlementDecision.RecoverPartialEffects)
        {
            if (queue.Enqueue(manager.profileID, source.Id))
                log($"[progress] quest.queued trigger=room slot={manager.profileID} id={source.Id} quest=\"{source.Name}\"");
        }
        else if (decision == QuestSettlementDecision.BlockedByBranchConflict &&
                 loggedConflicts.Add((manager.profileID, source.Id)))
        {
            log($"[progress] quest.conflict slot={manager.profileID} id={source.Id} quest=\"{source.Name}\" preserved=local");
        }
    }

    internal bool NeedsRoomCompletionRetry(int slot, ProgressId id, PlayerData player, SceneData data)
    {
        if (!QuestCatalog.TryGetById(id, out var source) || source.Policy != QuestSyncPolicy.AcceptGatedSettle) return false;

        var decision = Evaluate(source, isRoomCompleted(source.Id), player, data);
        if (decision is QuestSettlementDecision.ReadyToSettle or QuestSettlementDecision.RecoverPartialEffects)
        {
            if (queue.Enqueue(slot, source.Id))
                log($"[progress] quest.queued trigger=progress slot={slot} id={source.Id} quest=\"{source.Name}\"");
            return true;
        }

        if (decision == QuestSettlementDecision.BlockedByPrerequisite) return true;
        if (decision == QuestSettlementDecision.BlockedByBranchConflict && loggedConflicts.Add((slot, source.Id)))
            log($"[progress] quest.conflict slot={slot} id={source.Id} quest=\"{source.Name}\" preserved=local");
        return false;
    }

    internal bool TrySettleNext(
        int slot,
        GameManager manager,
        PlayerData player,
        SceneData data,
        string scene,
        SharedRewardGranter grantSharedReward,
        out ProgressId settledQuestId,
        out ProgressId popupId,
        out ICollectableUIMsgItem? popupItem)
    {
        settledQuestId = ProgressId.None;
        popupId = ProgressId.None;
        popupItem = null;

        if (IsInteractiveBusy() || !SharedItemProgress.CanApplyRemote(manager, player)) return false;

        while (queue.TryDequeueForSlot(slot, out var questId))
        {
            if (!QuestCatalog.TryGetById(questId, out var source)) continue;
            var decision = Evaluate(source, isRoomCompleted(source.Id), player, data);
            if (decision == QuestSettlementDecision.BlockedByBranchConflict)
            {
                if (loggedConflicts.Add((slot, source.Id)))
                    log($"[progress] quest.conflict slot={slot} id={source.Id} quest=\"{source.Name}\" preserved=local");
                continue;
            }
            if (decision is not (QuestSettlementDecision.ReadyToSettle or QuestSettlementDecision.RecoverPartialEffects))
                continue;

            var quest = ResolveFullQuest(source.Name);
            if (quest == null)
            {
                log($"[progress] quest.unresolved slot={slot} id={source.Id} quest=\"{source.Name}\"");
                continue;
            }

            if (SettleQuest(slot, source, quest, decision, manager, player, data, scene,
                    grantSharedReward, out popupId, out popupItem))
            {
                settledQuestId = source.Id;
                return true;
            }
        }

        return false;
    }

    private bool SettleQuest(
        int slot,
        QuestSource source,
        FullQuestBase quest,
        QuestSettlementDecision decision,
        GameManager manager,
        PlayerData player,
        SceneData data,
        string scene,
        SharedRewardGranter grantSharedReward,
        out ProgressId popupId,
        out ICollectableUIMsgItem? popupItem)
    {
        popupId = ProgressId.None;
        popupItem = null;

        // Run the reward flow BEFORE TryEndQuest so QuestCompletion-keyed shared sources
        // accurately observe whether this save has already claimed the reward.
        bool rewardGranted = false;
        if (source.RewardMode == QuestRewardMode.SharedProgressId && source.RewardId != ProgressId.None)
        {
            if (grantSharedReward(source.RewardId, out var sharedPopup))
            {
                rewardGranted = true;
                if (sharedPopup != null)
                {
                    popupId = source.RewardId;
                    popupItem = sharedPopup;
                }
            }
            else if ((ProgressCatalog.Upgrades.Any(upgrade => upgrade.Id == source.RewardId) ||
                ProgressCatalog.Fragments.Any(fragment => fragment.Id == source.RewardId)) &&
                !ProgressRuntime.HasClaim(source.RewardId, player, data))
            {
                // Leave the accepted quest retryable if its capacity reward is
                // blocked. Completing it would hide the missing grant behind its native flag.
                return false;
            }
        }
        else if (source.RewardMode == QuestRewardMode.LocalAssetOnce && !HasReceipt(data, source.RewardReceiptKey))
        {
            if (TryGrantLocalReward(source, quest, data, out var localPopup))
            {
                rewardGranted = true;
                if (localPopup != null)
                {
                    popupId = source.Id;
                    popupItem = localPopup;
                }
            }
        }

        // Write the marker before native quest completion can queue its own save.
        // A blocked reward never marks an otherwise native quest as cooperative.
        RecordReceipt(data, source.SettlingReceiptKey);

        // Clean up explicitly whitelisted temporary quest-only drops and call native TryEndQuest.
        if (!quest.IsCompleted)
        {
            CleanupTempDrops(source);
            if (!quest.TryEndQuest(null, false, true, false) || !quest.IsCompleted)
            {
                log($"[progress] quest.settleFailed slot={slot} id={source.Id} quest=\"{source.Name}\"");
                return false;
            }
        }

        // Step 4: Apply verified persistent post-completion effects and record the completion-effect receipt.
        if (!HasReceipt(data, source.EffectReceiptKey))
        {
            foreach (var flag in source.PostBoolFlags)
                manager.SetPlayerDataBool(flag, true);
            RecordReceipt(data, source.EffectReceiptKey);
            boardRevision++;
        }

        log($"[progress] quest.settled slot={slot} id={source.Id} quest=\"{source.Name}\" mode={decision} rewardGranted={rewardGranted} scene={scene}");
        return true;
    }

    private static bool TryGrantLocalReward(QuestSource source, FullQuestBase quest, SceneData data,
        out ICollectableUIMsgItem? popup)
    {
        popup = null;
        var reward = quest.RewardItem;
        if (reward == null)
        {
            RecordReceipt(data, source.RewardReceiptKey);
            return false;
        }

        int count = Math.Max(1, quest.RewardCount);
        if (reward is CollectableItem collectable && count == 1)
        {
            if (!ProgressRuntime.TryGrantCollectable(collectable, data, ProgressCatalog.ReceiptScene,
                    source.RewardReceiptKey, false))
                return false;
            CollectableItemManager.IncrementVersion();
            popup = collectable;
            return true;
        }

        if (reward is ToolItem tool)
        {
            if (tool.IsUnlocked)
            {
                RecordReceipt(data, source.RewardReceiptKey);
                return false;
            }
            tool.Unlock(null, ToolItem.PopupFlags.None);
            if (!tool.IsUnlocked) return false;
            RecordReceipt(data, source.RewardReceiptKey);
            CollectableItemManager.IncrementVersion();
            popup = tool;
            return true;
        }

        if (!reward.CanGetMore())
        {
            RecordReceipt(data, source.RewardReceiptKey);
            return false;
        }

        RecordReceipt(data, source.RewardReceiptKey);
        reward.Get(count, false);
        CollectableItemManager.IncrementVersion();
        return true;
    }

    private static void CleanupTempDrops(QuestSource source)
    {
        foreach (var itemName in source.TempDropItems)
        {
            var item = CollectableItemManager.GetItemByName(itemName);
            if (item != null && item.CollectedAmount > 0)
                item.Consume(item.CollectedAmount, false);
        }
    }

    private static void AfterBoardStart(QuestBoardInteractable __instance)
    {
        if (active is { } self)
            self.refreshedBoards.GetOrCreateValue(__instance).Value = self.boardRevision;
    }

    private static void BeforeBoardDialogue(QuestBoardInteractable __instance)
    {
        if (active is not { } self || BoardUpdateDisplay == null || self.boardRevision == 0) return;
        var refreshed = self.refreshedBoards.GetOrCreateValue(__instance);
        if (refreshed.Value == self.boardRevision) return;
        try
        {
            BoardUpdateDisplay.Invoke(__instance, null);
            refreshed.Value = self.boardRevision;
            if (TestRuntime.IsRoomTest) self.log($"[progress] quest.boardRefreshed scene={__instance.gameObject.scene.name}");
        }
        catch (Exception error) { self.log($"[progress] quest.boardRefreshFailed reason={error.GetBaseException().Message}"); }
    }

    private static QuestSettlementDecision Evaluate(QuestSource source, bool inRoomCompleted,
        PlayerData player, SceneData data) =>
        QuestSyncRules.Evaluate(source, inRoomCompleted, ReadState(source, player, data),
            name => ReadStateByName(name, player, data));

    private static QuestSaveState ReadState(QuestSource source, PlayerData player, SceneData data)
    {
        var completion = player.QuestCompletionData.GetData(source.Name);
        return new QuestSaveState(
            completion.IsAccepted,
            completion.IsCompleted,
            HasReceipt(data, source.SettlingReceiptKey),
            HasReceipt(data, source.RewardReceiptKey),
            HasReceipt(data, source.EffectReceiptKey));
    }

    private static QuestSaveState ReadStateByName(string questName, PlayerData player, SceneData data)
    {
        if (QuestCatalog.TryGetByName(questName, out var source))
            return ReadState(source, player, data);
        var completion = player.QuestCompletionData.GetData(questName);
        return new QuestSaveState(completion.IsAccepted, completion.IsCompleted);
    }

    private static FullQuestBase? ResolveFullQuest(string questName)
    {
        foreach (var candidate in QuestManager.GetAllQuests())
            if (candidate is FullQuestBase full && full != null && full.name == questName)
                return full;
        return null;
    }

    private static bool HasReceipt(SceneData data, string key) =>
        data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, key);

    private static void RecordReceipt(SceneData data, string key) =>
        data.PersistentBools.SetValue(new PersistentItemData<bool>
        {
            SceneName = ProgressCatalog.ReceiptScene, ID = key, Value = true
        });
}
#endif
