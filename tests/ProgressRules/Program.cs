using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SilkConnect.Progress;

int passed = 0;

void Check(string name, bool condition, string? detail = null)
{
    if (!condition)
        throw new InvalidOperationException(detail == null ? $"FAIL: {name}" : $"FAIL: {name} ({detail})");
    passed++;
}

// 1. ProgressId completeness and uniqueness
var allEnum = Enum.GetValues<ProgressId>().Where(id => id != ProgressId.None && !ProgressCatalog.RetiredIds.Contains(id)).ToArray();
var registered = ProgressCatalog.AllIds();
var registeredSet = new HashSet<ProgressId>(registered);
Check("AllRegisteredIds has no duplicates", registered.Length == registeredSet.Count,
    $"count={registered.Length} unique={registeredSet.Count}");
Check("Every active non-None ProgressId is registered",
    allEnum.All(ProgressCatalog.Contains) && allEnum.Length == registeredSet.Count,
    $"enum={allEnum.Length} registered={registeredSet.Count}");
Check("Retired orphan ProgressIds are explicitly rejected",
    ProgressCatalog.RetiredIds.Contains(ProgressId.ToolPouchBellhart) &&
    ProgressCatalog.RetiredIds.All(id => !ProgressCatalog.Contains(id)));
Check("ProgressId.None is rejected", !ProgressCatalog.Contains(ProgressId.None));
Check("Unknown ProgressId is rejected", !ProgressCatalog.Contains((ProgressId)65000));

// 2. The base game and Bay shop/world sources cover 34 independent map flags.
Check("ShopMaps count is 16", ProgressCatalog.ShopMaps.Length == 16);
Check("WorldMaps count is 18", ProgressCatalog.WorldMaps.Length == 18);
Check("Bay shop routes both maps to Bay stock", ProgressCatalog.ShopMaps.Where(m => m.FromBayShop)
    .Select(m => m.Id).ToHashSet().SetEquals(new[] { ProgressId.BayTownMap, ProgressId.BaySeaMap }));
var allMapFlags = ProgressCatalog.ShopMaps.Select(m => m.Flag)
    .Concat(ProgressCatalog.WorldMaps.Select(m => m.Flag)).ToArray();
Check("All 34 map flags are unique", allMapFlags.Length == 34 && allMapFlags.Distinct(StringComparer.Ordinal).Count() == 34);
Check("All map flags start with Has and end with Map",
    allMapFlags.All(f => f.StartsWith("Has", StringComparison.Ordinal) && f.EndsWith("Map", StringComparison.Ordinal)));
var expectedWorldMapFlags = new[]
{
    "HasCitadelUnderstoreMap", "HasAbyssMap", "HasCloverMap", "HasSongGateMap",
    "HasHangMap", "HasCogMap", "HasCradleMap", "HasWeavehomeMap",
    "HasAqueductMap", "HasArboriumMap", "HasSlabMap", "HasWardMap",
    "HasLibraryMap", "HasHallsMap", "HasBayKelpForestMap", "HasBayFortMap", "HasBayGalleonMap", "HasBlueIslandMap"
};
var actualWorldMapFlags = new HashSet<string>(ProgressCatalog.WorldMaps.Select(m => m.Flag), StringComparer.Ordinal);
Check("WorldMaps covers all non-shop Has*Map flags", actualWorldMapFlags.SetEquals(expectedWorldMapFlags));
Check("Galleon map variants use one map flag and progress ID", ProgressCatalog.WorldMaps
    .Single(m => m.Id == ProgressId.BayGalleonMap).Scenes.SequenceEqual(new[] { "Bay_Ship_01", "Bay_Ship_06", "Bay_Ship_08" }));
Check("Bay travel only shares durable access flags", ProgressCatalog.BayTravelAccess.Select(s => s.Flag).ToHashSet()
    .SetEquals(new[] { "UnlockedBaySubmersible", "SubmersibleInstalledShells", "DiscoveredLocation_Reef",
        "DiscoveredLocation_Raft", "DiscoveredLocation_Blue", "DiscoveredLocation_Fort", "DiscoveredLocation_Mansion" }));
Check("WorldMaps assets are unique and non-empty",
    ProgressCatalog.WorldMaps.All(m => !string.IsNullOrWhiteSpace(m.Asset) &&
        m.AssetPath == $"Assets/Data Assets/Collectables/Fake Collectables/{m.Asset}.asset") &&
    ProgressCatalog.WorldMaps.Select(m => m.Asset).Distinct(StringComparer.Ordinal).Count() == 18);
Check("WorldMaps every source has at least one scene",
    ProgressCatalog.WorldMaps.All(m => m.Scenes.Length >= 1 && m.Scenes.All(s => !string.IsNullOrWhiteSpace(s))));

var cradleMap = ProgressCatalog.WorldMaps.Single(m => m.Id == ProgressId.MapCradle);
Check("MapCradle matches both Cradle_02 and Tube_Hub",
    cradleMap.MatchesScene("Cradle_02") && cradleMap.MatchesScene("Tube_Hub") && !cradleMap.MatchesScene("Song_01b"));
var hallsMap = ProgressCatalog.WorldMaps.Single(m => m.Id == ProgressId.MapChoralChambers);
Check("MapChoralChambers matches both Bellway_City and Song_01b",
    hallsMap.MatchesScene("Bellway_City") && hallsMap.MatchesScene("Song_01b") && !hallsMap.MatchesScene("Tube_Hub"));
var cogMap = ProgressCatalog.WorldMaps.Single(m => m.Id == ProgressId.MapCogworkCore);
Check("MapCogworkCore uses exact Unity scene casing Cog_Bench",
    cogMap.MatchesScene("Cog_Bench") && !cogMap.MatchesScene("Cog_bench"));

// 3. Citadel Tube stations: 6/6 paid Unlocked*Tube stations (Tube_Hub excluded because open by default)
Check("Tubes count is 6", ProgressCatalog.Tubes.Length == 6);
var expectedTubeFlags = new[]
{
    "UnlockedSongTube", "UnlockedUnderTube", "UnlockedCityBellwayTube",
    "UnlockedHangTube", "UnlockedEnclaveTube", "UnlockedArboriumTube"
};
Check("Tubes covers all 6 Unlocked*Tube flags",
    ProgressCatalog.Tubes.Select(t => t.Flag).Distinct(StringComparer.Ordinal).Count() == 6 &&
    expectedTubeFlags.All(f => ProgressCatalog.Tubes.Any(t => t.Flag == f)));
Check("Tubes scenes are unique and exclude Tube_Hub",
    ProgressCatalog.Tubes.Select(t => t.Scene).Distinct(StringComparer.Ordinal).Count() == 6 &&
    ProgressCatalog.Tubes.All(t => t.Scene != "Tube_Hub"));

// 4. Fleas: 27 SavedFlea_* + 3 special pdBools = 30 total
Check("Fleas count is 30", ProgressCatalog.Fleas.Length == 30);
Check("Fleas flags are all unique",
    ProgressCatalog.Fleas.Select(f => f.Flag).Distinct(StringComparer.Ordinal).Count() == 30);
Check("27 ordinary fleas use SavedFlea_<Scene>",
    ProgressCatalog.Fleas.Count(f => f.Flag == "SavedFlea_" + f.Scene) == 27);
var specialFleaFlags = new[] { "CaravanLechSaved", "MetTroupeHunterWild", "tamedGiantFlea" };
Check("3 special fleas match FleasCollected Target pdBools",
    specialFleaFlags.All(flag => ProgressCatalog.Fleas.Any(f => f.Flag == flag)));
Check("Special flea scenes match native rescue scenes",
    ProgressCatalog.Fleas.Single(f => f.Id == ProgressId.FleaCaravanLech).Scene == "Greymoor_24" &&
    ProgressCatalog.Fleas.Single(f => f.Id == ProgressId.FleaTroupeHunterWild).Scene == "Bellway_Aqueduct" &&
    ProgressCatalog.Fleas.Single(f => f.Id == ProgressId.FleaGiantFlea).Scene == "Arborium_08");

// 5. Immediate action abilities and gated native rewards
Check("MovementAbilities count is 7 (immediate-sync action abilities)", ProgressCatalog.MovementAbilities.Length == 7);
Check("MovementAbilities native flags and icons are unique",
    ProgressCatalog.MovementAbilities.Select(a => a.Flag).Distinct(StringComparer.Ordinal).Count() == 7 &&
    ProgressCatalog.MovementAbilities.All(a => !string.IsNullOrWhiteSpace(a.NameKey) && !string.IsNullOrWhiteSpace(a.Icon)));
Check("GatedAbilities count is 3 (native story rewards and world-state switches)", ProgressCatalog.GatedAbilities.Length == 3);
Check("GatedAbilities native flags and receipts are unique",
    ProgressCatalog.GatedAbilities.Select(a => a.NativeFlag).Distinct(StringComparer.Ordinal).Count() == 3 &&
    ProgressCatalog.GatedAbilities.Select(a => a.Receipt).Distinct(StringComparer.Ordinal).Count() == 3);
var expectedImmediateRouteB = new (ProgressId Id, string Flag, string Receipt, bool GuardsTimePasses)[]
{
    (ProgressId.FaydownCloak, "hasDoubleJump", "Peak_08b/FaydownCloakEligibility", true),
    (ProgressId.Needolin, "hasNeedolin", "Belltown_Shrine/NeedolinEligibility", false),
    (ProgressId.SilkSoar, "hasSuperJump", "Abyss/SilkSoarEligibility", true)
};
foreach (var (id, flag, receipt, guardsTimePasses) in expectedImmediateRouteB)
{
    var ability = ProgressCatalog.MovementAbilities.Single(a => a.Id == id);
    Check($"Route B MovementAbility {id} maps to {flag} with receipt preserved",
        ability.Flag == flag && ability.RemoteReceipt == receipt && ability.GuardsTimePasses == guardsTimePasses);
}
var clawline = ProgressCatalog.MovementAbilities.Single(a => a.Id == ProgressId.Clawline);
Check("Clawline shares the native flag in any safe scene without an eligibility receipt or TimePasses mask",
    clawline.Flag == "hasHarpoonDash" && clawline.AllowNativeScene && !clawline.UsesWeaverAbilityShrine &&
    clawline.RemoteReceipt == null && !clawline.GuardsTimePasses);
var silkHeartLevels = new[] { ProgressId.SilkHeartLevel1, ProgressId.SilkHeartLevel2, ProgressId.SilkHeartLevel3 };
var silkHeartLedger = new ProgressLedger();
Check("Silk Heart levels can be offered by either client and duplicate facts are ignored",
    silkHeartLevels.All(silkHeartLedger.Merge) &&
    silkHeartLevels.Select(ProgressCatalog.GetSilkHeartLevel).SequenceEqual(new[] { 1, 2, 3 }) &&
    silkHeartLevels.All(id => !silkHeartLedger.Merge(id)) && ProgressCatalog.GetSilkHeartLevel(ProgressId.Clawline) == 0);
Check("Local Silk Heart gain respects the cap after a shared level",
    ProgressCatalog.LimitSilkHeartGain(0, 1) == 1 && ProgressCatalog.LimitSilkHeartGain(2, 2) == 1 &&
    ProgressCatalog.LimitSilkHeartGain(3, 1) == 0);
var brollyAbility = ProgressCatalog.MovementAbilities.Single(a => a.Id == ProgressId.DriftersCloak);
Check("Brolly is an immediate shared ability and may apply in its native scene",
    brollyAbility.Flag == "hasBrolly" && brollyAbility.AllowNativeScene &&
    brollyAbility.RemoteReceipt == "Bone_East_Umbrella/DriftersCloakEligibility" &&
    brollyAbility.NameKey == "INV_NAME_DRESS_BROLLY" && brollyAbility.Icon == "I_spine_cloak" &&
    !StoryGateRules.ForbiddenDirectRemoteFlags.Contains(brollyAbility.Flag));
var expectedGatedChapterKeys = new (ProgressId Id, string Flag)[]
{
    (ProgressId.NeedleStrike, "hasChargeSlash"),
    (ProgressId.ElegyOfTheDeep, "hasNeedolinMemoryPowerup"),
    (ProgressId.BeastlingCall, "UnlockedFastTravelTeleport")
};
foreach (var (id, flag) in expectedGatedChapterKeys)
{
    var ability = ProgressCatalog.GatedAbilities.Single(a => a.Id == id);
    Check($"GatedAbility {id} stays eligibility-only for {flag}",
        !ProgressCatalog.MovementAbilities.Any(source => source.Id == id || source.Flag == flag) &&
        ability.NativeFlag == flag && !string.IsNullOrWhiteSpace(ability.Receipt) &&
        StoryGateRules.ForbiddenDirectRemoteFlags.Contains(flag));
}

// 6. ProgressLedger merge & dedup for all 27 newly added IDs
var ledger = new ProgressLedger();
var newIds = ProgressCatalog.WorldMaps.Select(m => m.Id)
    .Concat(ProgressCatalog.Tubes.Select(t => t.Id))
    .Concat(new[]
    {
        ProgressId.FleaCaravanLech, ProgressId.FleaTroupeHunterWild, ProgressId.FleaGiantFlea,
        ProgressId.DriftersCloak, ProgressId.NeedleStrike, ProgressId.ElegyOfTheDeep, ProgressId.BeastlingCall
    }).ToArray();
Check("Exactly 31 map/tube/flea/ability ProgressIds added", newIds.Length == 31);
foreach (var id in newIds)
{
    Check($"Ledger merges {id} once", ledger.Merge(id));
    Check($"Ledger deduplicates {id}", !ledger.Merge(id));
    Check($"Ledger contains {id}", ledger.Contains(id));
}
Check("Ledger rejects ProgressId.None", !ledger.Merge(ProgressId.None));
Check("Ledger claim count matches 31", ledger.Claims.Count() == 31);
ledger.Clear();
Check("Ledger clear empties claims", !ledger.Claims.Any());

var applyQueue = new ProgressApplyQueue();
Check("Progress apply queue accepts every registered ID",
    ProgressCatalog.AllIds().All(applyQueue.Enqueue) && applyQueue.Count == ProgressCatalog.AllIds().Length);
Check("Progress apply queue deduplicates pending IDs",
    ProgressCatalog.AllIds().All(id => !applyQueue.Enqueue(id)));
for (int i = 0; i < ProgressCatalog.AllIds().Length; i++)
{
    Check("Progress apply queue takes queued ID", applyQueue.TryTake(out var queuedId));
    applyQueue.Retry(queuedId);
}
Check("Progress apply queue preserves retry IDs", applyQueue.Count == ProgressCatalog.AllIds().Length);
while (applyQueue.TryTake(out var completedId)) applyQueue.Complete(completedId);
Check("Progress apply queue removes completed IDs", applyQueue.Count == 0);
Check("Progress apply queue permits a completed ID to be queued again",
    applyQueue.Enqueue(ProgressId.FaydownCloak));
applyQueue.Clear();
Check("Progress apply queue clear removes pending IDs", applyQueue.Count == 0);

// 7. QuestCatalog coverage, uniqueness, links, and policies
Check("QuestCatalog covers 89 base and 19 DLC quests", QuestCatalog.AllQuests.Length == 108,
    $"actual={QuestCatalog.AllQuests.Length}");
Check("QuestCatalog names are all unique and non-empty",
    QuestCatalog.AllQuests.All(q => !string.IsNullOrWhiteSpace(q.Name)) &&
    QuestCatalog.AllQuests.Select(q => q.Name).Distinct(StringComparer.Ordinal).Count() == 108);
Check("QuestCatalog kind split is 78 Wish + 23 Main + 7 Sub",
    QuestCatalog.AllQuests.Count(q => q.Kind == QuestKind.Wish) == 78 &&
    QuestCatalog.AllQuests.Count(q => q.Kind == QuestKind.Main) == 23 &&
    QuestCatalog.AllQuests.Count(q => q.Kind == QuestKind.Sub) == 7);
Check("QuestCatalog policy split is 48 AcceptGatedSettle + 1 Dedicated + 44 LocalStoryGate + 8 ExcludedRepeatable + 7 DerivedSubQuest",
    QuestCatalog.AllQuests.Count(q => q.Policy == QuestSyncPolicy.AcceptGatedSettle) == 48 &&
    QuestCatalog.AllQuests.Count(q => q.Policy == QuestSyncPolicy.Dedicated) == 1 &&
    QuestCatalog.AllQuests.Count(q => q.Policy == QuestSyncPolicy.LocalStoryGate) == 44 &&
    QuestCatalog.AllQuests.Count(q => q.Policy == QuestSyncPolicy.ExcludedRepeatable) == 8 &&
    QuestCatalog.AllQuests.Count(q => q.Policy == QuestSyncPolicy.DerivedSubQuest) == 7);
Check("QuestCatalog.GenericQuests has 92 unique registered IDs", QuestCatalog.GenericQuests.Length == 92 &&
    QuestCatalog.GenericQuests.Select(q => q.Id).Distinct().Count() == 92 &&
    QuestCatalog.GenericQuests.All(q => ProgressCatalog.Contains(q.Id)));
Check("Great Gourmand keeps dedicated ProgressId.GreatGourmandCompleted (6)",
    QuestCatalog.TryGetByName("Great Gourmand", out var gourmand) &&
    gourmand.Id == ProgressId.GreatGourmandCompleted &&
    gourmand.Policy == QuestSyncPolicy.Dedicated &&
    gourmand.RewardId == ProgressId.GreatGourmandPaleOil);
Check("Courier Delivery quests are ExcludedRepeatable with ProgressId.None",
    QuestCatalog.AllQuests.Where(q => q.Name.StartsWith("Courier Delivery", StringComparison.Ordinal))
        .All(q => q.Id == ProgressId.None && q.Policy == QuestSyncPolicy.ExcludedRepeatable) &&
    QuestCatalog.AllQuests.Count(q => q.Name.StartsWith("Courier Delivery", StringComparison.Ordinal)) == 8);
Check("All MainQuests are LocalStoryGate so Act/story transitions stay local",
    QuestCatalog.AllQuests.Where(q => q.Kind == QuestKind.Main)
        .All(q => q.Policy == QuestSyncPolicy.LocalStoryGate && q.Id != ProgressId.None));
Check("All SubQuests are DerivedSubQuest with ProgressId.None",
    QuestCatalog.AllQuests.Where(q => q.Kind == QuestKind.Sub)
        .All(q => q.Policy == QuestSyncPolicy.DerivedSubQuest && q.Id == ProgressId.None));
Check("All SharedProgressId quest rewards reference valid ProgressCatalog IDs",
    QuestCatalog.AllQuests.Where(q => q.RewardMode == QuestRewardMode.SharedProgressId)
        .All(q => q.RewardId != ProgressId.None && ProgressCatalog.Contains(q.RewardId)));
Check("All PreviousStep, RequiredCompleteQuests, and ConflictingQuests point to real catalog quests",
    QuestCatalog.AllQuests.All(q =>
        (q.PreviousStep == null || QuestCatalog.TryGetByName(q.PreviousStep, out _)) &&
        q.RequiredCompleteQuests.All(r => QuestCatalog.TryGetByName(r, out _)) &&
        q.ConflictingQuests.All(c => QuestCatalog.TryGetByName(c, out _))));
Check("Branch conflicts are symmetric",
    QuestCatalog.AllQuests.All(q => q.ConflictingQuests.All(c =>
        QuestCatalog.TryGetByName(c, out var other) && other.ConflictingQuests.Contains(q.Name))));
Check("No Quest temp drop list ever includes currency, Pale_Oil, Extractor, or Mossberry",
    QuestCatalog.AllQuests.All(q => q.TempDropItems.All(item =>
        item is not ("Pale_Oil" or "Extractor" or "Mossberry" or "Rosary Quest Target" or "Shard Quest Target" or "Money Reward"))));

// 8. QuestSyncRules: acceptance gate, offer eligibility, branch conflict, prerequisites, re-entrancy
QuestSaveState EmptyState(string _) => new(false, false);

var antTrapper = QuestCatalog.AllQuests.Single(q => q.Id == ProgressId.QuestAntTrapper);
Check("Uncompleted quest cannot be offered", !QuestSyncRules.CanOfferCompletion(antTrapper, new QuestSaveState(true, false)));
Check("Completed AcceptGatedSettle quest can be offered", QuestSyncRules.CanOfferCompletion(antTrapper, new QuestSaveState(true, true)));
var brollyQuest = QuestCatalog.AllQuests.Single(q => q.Id == ProgressId.QuestBrollyGet);
Check("Brolly Get is accepted locally and settles from the room completion fact",
    brollyQuest.Policy == QuestSyncPolicy.AcceptGatedSettle &&
    brollyQuest.RewardId == ProgressId.DriftersCloak &&
    QuestSyncRules.Evaluate(brollyQuest, true, new QuestSaveState(false, false), EmptyState) == QuestSettlementDecision.WaitForAcceptance &&
    QuestSyncRules.Evaluate(brollyQuest, true, new QuestSaveState(true, false), EmptyState) == QuestSettlementDecision.ReadyToSettle &&
    QuestSyncRules.Evaluate(brollyQuest, true, new QuestSaveState(true, true), EmptyState) == QuestSettlementDecision.None);
var mainBlackThread = QuestCatalog.AllQuests.Single(q => q.Id == ProgressId.QuestMainBlackThreadPt1Shamans);
Check("Completed LocalStoryGate MainQuest can be offered to room union", QuestSyncRules.CanOfferCompletion(mainBlackThread, new QuestSaveState(true, true)));
Check("LocalStoryGate MainQuest never auto-settles remotely even if accepted",
    QuestSyncRules.Evaluate(mainBlackThread, true, new QuestSaveState(true, false), EmptyState) == QuestSettlementDecision.None);
var courierQuest = QuestCatalog.AllQuests.Single(q => q.Name == "Courier Delivery Bonebottom");
Check("ExcludedRepeatable Courier Delivery cannot be offered or settled",
    !QuestSyncRules.CanOfferCompletion(courierQuest, new QuestSaveState(true, true)) &&
    QuestSyncRules.Evaluate(courierQuest, true, new QuestSaveState(true, false), EmptyState) == QuestSettlementDecision.None);

// Trigger Order 1 & 2: not accepted -> WaitForAcceptance; accepted -> ReadyToSettle; already natively completed -> None
var acceptedStage = new QuestSaveState(true, false);
Check("Quest stage requires its prerequisite and an active unfinished wish",
    QuestSyncRules.CanHostQuestStage(true, false, acceptedStage) &&
    !QuestSyncRules.CanHostQuestStage(true, false, default) &&
    !QuestSyncRules.CanHostQuestStage(false, false, acceptedStage) &&
    !QuestSyncRules.CanHostQuestStage(true, true, acceptedStage) &&
    !QuestSyncRules.CanHostQuestStage(true, false, new QuestSaveState(true, true)));
Check("Beastfly Hunt ready for turn-in cannot advertise another rematch",
    !QuestSyncRules.CanHostQuestStage(true, false, acceptedStage, canComplete: true));
Check("Quest stage assistance only for an unaccepted local wish and eligible peer",
    QuestSyncRules.CanAssistQuestStage(true, false, default, true) &&
    !QuestSyncRules.CanAssistQuestStage(true, false, default, false) &&
    !QuestSyncRules.CanAssistQuestStage(true, false, acceptedStage, true) &&
    !QuestSyncRules.CanAssistQuestStage(false, false, default, true) &&
    !QuestSyncRules.CanAssistQuestStage(true, true, default, true) &&
    !QuestSyncRules.CanAssistQuestStage(true, false, new QuestSaveState(false, true), true));
Check("Unaccepted room-completed wish waits for acceptance",
    QuestSyncRules.Evaluate(antTrapper, true, new QuestSaveState(false, false), EmptyState) == QuestSettlementDecision.WaitForAcceptance);
Check("Accepted room-completed wish is ReadyToSettle",
    QuestSyncRules.Evaluate(antTrapper, true, new QuestSaveState(true, false), EmptyState) == QuestSettlementDecision.ReadyToSettle);
Check("Accepted wish not in room set does nothing",
    QuestSyncRules.Evaluate(antTrapper, false, new QuestSaveState(true, false), EmptyState) == QuestSettlementDecision.None);
Check("Natively completed wish (no settling marker) is preserved as-is",
    QuestSyncRules.Evaluate(antTrapper, true, new QuestSaveState(true, true, hasSettlingMarker: false), EmptyState) == QuestSettlementDecision.None);
Check("Completed wish with settling marker and effect receipt is fully done",
    QuestSyncRules.Evaluate(antTrapper, true, new QuestSaveState(true, true, hasSettlingMarker: true, hasEffectReceipt: true), EmptyState) == QuestSettlementDecision.None);
Check("Interrupted remote settlement (settling marker without effect receipt) triggers RecoverPartialEffects",
    QuestSyncRules.Evaluate(antTrapper, true, new QuestSaveState(true, true, hasSettlingMarker: true, hasEffectReceipt: false), EmptyState) == QuestSettlementDecision.RecoverPartialEffects);

// Mutual-exclusion branch conflict preservation (Huntress Quest <-> Huntress Quest Runt)
var huntress = QuestCatalog.AllQuests.Single(q => q.Id == ProgressId.QuestHuntress);
var huntressRunt = QuestCatalog.AllQuests.Single(q => q.Id == ProgressId.QuestHuntressRunt);
Check("Huntress Quest Runt blocked when local save accepted Huntress Quest",
    QuestSyncRules.Evaluate(huntressRunt, true, new QuestSaveState(true, false),
        name => name == "Huntress Quest" ? new QuestSaveState(true, false) : default) == QuestSettlementDecision.BlockedByBranchConflict);
Check("Huntress Quest blocked when local save completed Huntress Quest Runt",
    QuestSyncRules.Evaluate(huntress, true, new QuestSaveState(true, false),
        name => name == "Huntress Quest Runt" ? new QuestSaveState(true, true) : default) == QuestSettlementDecision.BlockedByBranchConflict);
Check("Huntress Quest settles cleanly when conflicting branch is untouched",
    QuestSyncRules.Evaluate(huntress, true, new QuestSaveState(true, false), EmptyState) == QuestSettlementDecision.ReadyToSettle);

// Prerequisite chain order & Act-3 guard (Destroy Thread Cores requires Black Thread Pt1 Shamans; Bridge requires Building Materials)
var destroyCores = QuestCatalog.AllQuests.Single(q => q.Id == ProgressId.QuestDestroyThreadCores);
Check("Act 3 wish blocked on Act 1 save missing prerequisite Black Thread Pt1 Shamans",
    QuestSyncRules.Evaluate(destroyCores, true, new QuestSaveState(true, false), EmptyState) == QuestSettlementDecision.BlockedByPrerequisite);
Check("Act 3 wish settles once prerequisite Black Thread Pt1 Shamans is completed",
    QuestSyncRules.Evaluate(destroyCores, true, new QuestSaveState(true, false),
        name => name == "Black Thread Pt1 Shamans" ? new QuestSaveState(true, true) : default) == QuestSettlementDecision.ReadyToSettle);

// 9. QuestSettlementQueue: coalescing and slot isolation
var qQueue = new QuestSettlementQueue();
Check("Queue accepts first enqueue for (slot 1, QuestAntTrapper)", qQueue.Enqueue(1, ProgressId.QuestAntTrapper));
Check("Queue coalesces duplicate enqueue for same (slot, quest)", !qQueue.Enqueue(1, ProgressId.QuestAntTrapper));
Check("Queue allows separate slot for same quest", qQueue.Enqueue(2, ProgressId.QuestAntTrapper));
Check("Queue rejects invalid slot 0 or ProgressId.None", !qQueue.Enqueue(0, ProgressId.QuestAntTrapper) && !qQueue.Enqueue(1, ProgressId.None));
Check("Queue has 2 items before slot-2 dequeue", qQueue.Count == 2);
Check("TryDequeueForSlot(2) skips slot-1 entry and returns slot-2 entry",
    qQueue.TryDequeueForSlot(2, out var dequeuedId) && dequeuedId == ProgressId.QuestAntTrapper && qQueue.Count == 0);

// ProgressLedger merges all 74 new quest ProgressIds cleanly
ledger.Clear();
foreach (var q in QuestCatalog.GenericQuests)
{
    Check($"Ledger merges quest {q.Id} once", ledger.Merge(q.Id));
    Check($"Ledger deduplicates quest {q.Id}", !ledger.Merge(q.Id));
}
Check("Ledger holds all 92 generic quest IDs", ledger.Claims.Count() == 92);

// 10. Slab Keys (3 independent HasSlabKeyA/B/C sources) & Three Melodies (direct ownership)
Check("SlabKeys count is 3", ProgressCatalog.SlabKeys.Length == 3);
Check("SlabKeys map to HasSlabKeyA/B/C and fakecollectables paths",
    ProgressCatalog.SlabKeys.Single(k => k.Id == ProgressId.SlabKeyA) is { Flag: "HasSlabKeyA", Scene: "Slab_14", AssetPath: "Assets/Data Assets/Collectables/Fake Collectables/Slab Key A.asset" } &&
    ProgressCatalog.SlabKeys.Single(k => k.Id == ProgressId.SlabKeyB) is { Flag: "HasSlabKeyB", Scene: "Slab_16", AssetPath: "Assets/Data Assets/Collectables/Fake Collectables/Slab Key B.asset" } &&
    ProgressCatalog.SlabKeys.Single(k => k.Id == ProgressId.SlabKeyC) is { Flag: "HasSlabKeyC", Scene: "Aqueduct_04", AssetPath: "Assets/Data Assets/Collectables/Fake Collectables/Slab Key C.asset" });
Check("Three Melodies directly share distinct native flags under the existing wire IDs",
    ProgressCatalog.Melodies.SequenceEqual(new[]
    {
        ((ProgressId)583, "HasMelodyArchitect", "Under_17/MelodyArchitectEligibility"),
        ((ProgressId)584, "HasMelodyConductor", "Hang_12/MelodyConductorEligibility"),
        ((ProgressId)585, "HasMelodyLibrarian", "Library_08/MelodyLibrarianEligibility")
    }) && ProgressCatalog.Melodies.All(melody => ProgressCatalog.Contains(melody.Id) &&
        !StoryGateRules.ForbiddenDirectRemoteFlags.Contains(melody.Flag) &&
        ProgressCatalog.GatedAbilities.All(gated => gated.Id != melody.Id)));
Check("The two Melody lift flags remain local",
    StoryGateRules.ForbiddenDirectRemoteFlags.Contains("UnlockedMelodyLift") &&
    StoryGateRules.ForbiddenDirectRemoteFlags.Contains("MelodyLiftCanReturn"));

// Global story-gate safety invariant: no direct-grant catalog entry writes any forbidden story-gate flag
Check("No MovementAbility writes a forbidden story-gate flag",
    ProgressCatalog.MovementAbilities.All(m => !StoryGateRules.ForbiddenDirectRemoteFlags.Contains(m.Flag)));
Check("No UnlockSource writes a forbidden story-gate flag",
    ProgressCatalog.Unlocks.All(u => u.Flag == null || !StoryGateRules.ForbiddenDirectRemoteFlags.Contains(u.Flag)));
Check("No PickupSource writes a forbidden story-gate flag",
    ProgressCatalog.Pickups.All(p => p.PlayerDataBool == null || !StoryGateRules.ForbiddenDirectRemoteFlags.Contains(p.PlayerDataBool)));
Check("No ShopCollectable writes a forbidden story-gate flag",
    ProgressCatalog.ShopCollectables.All(s => !StoryGateRules.ForbiddenDirectRemoteFlags.Contains(s.Flag) &&
        (s.WorldFlag == null || !StoryGateRules.ForbiddenDirectRemoteFlags.Contains(s.WorldFlag))));
Check("No AcceptGatedSettle quest writes a forbidden story-gate flag",
    QuestCatalog.SettleableQuests.All(q => q.PostBoolFlags.All(f => !StoryGateRules.ForbiddenDirectRemoteFlags.Contains(f))));

// 11. StoryGateRules: Diving Bell / Silk Soar skipped-save diagnosis & surgical redirect
var normalPreAbyss = StoryGateRules.DiagnoseDivingBell(new DivingBellSnapshot(
    hasSuperJump: false, hasSuperJumpEligibility: true, completedSuperJumpSequence: false,
    ballowMovedToDivingBell: false, ballowGivenKey: false, hasDockKeyItemOrReceipt: false,
    divingBellDoorOpened: false, abyssWakeUpCompleted: false, divingBellDoorBrokenInAbyss: false,
    ballowTalkedPostRepair: false, respawnScene: "Bone_01", respawnMarkerName: "",
    questDivingBellPt3Completed: false, questBlackThreadPt3Completed: false));
Check("Normal pre-Abyss save with eligibility receipt needs no redirect",
    normalPreAbyss.Status == DivingBellStageStatus.NormalPreAbyss && !normalPreAbyss.ShouldOverrideStoryChecks);

var normalDone = StoryGateRules.DiagnoseDivingBell(new DivingBellSnapshot(
    hasSuperJump: true, hasSuperJumpEligibility: true, completedSuperJumpSequence: true,
    ballowMovedToDivingBell: true, ballowGivenKey: true, hasDockKeyItemOrReceipt: true,
    divingBellDoorOpened: true, abyssWakeUpCompleted: true, divingBellDoorBrokenInAbyss: true,
    ballowTalkedPostRepair: true, respawnScene: "Abyss_08", respawnMarkerName: StoryGateRules.AbyssSequenceEndMarker,
    questDivingBellPt3Completed: true, questBlackThreadPt3Completed: true));
Check("Normal completed Abyss save needs no redirect",
    normalDone.Status == DivingBellStageStatus.NormalCompleted && !normalDone.ShouldOverrideStoryChecks);

var skippedNoBallow = StoryGateRules.DiagnoseDivingBell(new DivingBellSnapshot(
    hasSuperJump: true, hasSuperJumpEligibility: true, completedSuperJumpSequence: false,
    ballowMovedToDivingBell: false, ballowGivenKey: false, hasDockKeyItemOrReceipt: false,
    divingBellDoorOpened: false, abyssWakeUpCompleted: false, divingBellDoorBrokenInAbyss: false,
    ballowTalkedPostRepair: false, respawnScene: "Dock_12", respawnMarkerName: "",
    questDivingBellPt3Completed: false, questBlackThreadPt3Completed: false));
Check("Early hasSuperJump before Ballow move diagnoses MissingBallowMove + enables redirect",
    skippedNoBallow.Status == DivingBellStageStatus.SkippedByEarlySuperJump &&
    skippedNoBallow.EarliestMissingStage == DivingBellMissingStage.MissingBallowMove &&
    skippedNoBallow.ShouldOverrideStoryChecks);

var skippedNoDive = StoryGateRules.DiagnoseDivingBell(new DivingBellSnapshot(
    hasSuperJump: true, hasSuperJumpEligibility: false, completedSuperJumpSequence: false,
    ballowMovedToDivingBell: true, ballowGivenKey: true, hasDockKeyItemOrReceipt: true,
    divingBellDoorOpened: true, abyssWakeUpCompleted: false, divingBellDoorBrokenInAbyss: false,
    ballowTalkedPostRepair: false, respawnScene: "Dock_12", respawnMarkerName: "",
    questDivingBellPt3Completed: false, questBlackThreadPt3Completed: false));
Check("Early hasSuperJump after door open before first dive diagnoses MissingFirstDive + enables redirect",
    skippedNoDive.Status == DivingBellStageStatus.SkippedByEarlySuperJump &&
    skippedNoDive.EarliestMissingStage == DivingBellMissingStage.MissingFirstDive &&
    skippedNoDive.ShouldOverrideStoryChecks);

var skippedAtShrine = StoryGateRules.DiagnoseDivingBell(new DivingBellSnapshot(
    hasSuperJump: true, hasSuperJumpEligibility: true, completedSuperJumpSequence: false,
    ballowMovedToDivingBell: true, ballowGivenKey: true, hasDockKeyItemOrReceipt: true,
    divingBellDoorOpened: true, abyssWakeUpCompleted: true, divingBellDoorBrokenInAbyss: true,
    ballowTalkedPostRepair: false, respawnScene: "Room_Diving_Bell_Abyss", respawnMarkerName: "",
    questDivingBellPt3Completed: true, questBlackThreadPt3Completed: false));
Check("Early hasSuperJump after first dive before shrine/escape diagnoses MissingShrineAndEscape + enables redirect",
    skippedAtShrine.Status == DivingBellStageStatus.SkippedByEarlySuperJump &&
    skippedAtShrine.EarliestMissingStage == DivingBellMissingStage.MissingShrineAndEscape &&
    skippedAtShrine.ShouldOverrideStoryChecks);

var contradictoryDiving = StoryGateRules.DiagnoseDivingBell(new DivingBellSnapshot(
    hasSuperJump: true, hasSuperJumpEligibility: false, completedSuperJumpSequence: false,
    ballowMovedToDivingBell: true, ballowGivenKey: true, hasDockKeyItemOrReceipt: true,
    divingBellDoorOpened: true, abyssWakeUpCompleted: true, divingBellDoorBrokenInAbyss: true,
    ballowTalkedPostRepair: true, respawnScene: "Dock_12", respawnMarkerName: "",
    questDivingBellPt3Completed: true, questBlackThreadPt3Completed: true));
Check("Contradictory post-repair save reports InsufficientEvidence and refuses redirect",
    contradictoryDiving.Status == DivingBellStageStatus.InsufficientEvidence &&
    !contradictoryDiving.ShouldOverrideStoryChecks &&
    contradictoryDiving.MissingEvidence.Length > 0);

var missingSuperJumpAfterEscape = StoryGateRules.DiagnoseDivingBell(new DivingBellSnapshot(
    hasSuperJump: false, hasSuperJumpEligibility: false, completedSuperJumpSequence: true,
    ballowMovedToDivingBell: true, ballowGivenKey: true, hasDockKeyItemOrReceipt: true,
    divingBellDoorOpened: true, abyssWakeUpCompleted: true, divingBellDoorBrokenInAbyss: true,
    ballowTalkedPostRepair: false, respawnScene: "Abyss_08", respawnMarkerName: StoryGateRules.AbyssSequenceEndMarker,
    questDivingBellPt3Completed: true, questBlackThreadPt3Completed: true));
Check("completedSuperJumpSequence=true without hasSuperJump reports InsufficientEvidence without redirect",
    missingSuperJumpAfterEscape.Status == DivingBellStageStatus.InsufficientEvidence &&
    !missingSuperJumpAfterEscape.ShouldOverrideStoryChecks);

// 12. StoryGateRules: Needolin diagnosis & surgical FSM whitelist checks
var skippedNeedolin = StoryGateRules.DiagnoseNeedolin(new NeedolinSnapshot(
    hasNeedolin: true, hasNeedolinEligibility: true, spinnerDefeated: false, threadspunTownCompleted: false));
var normalNeedolin = StoryGateRules.DiagnoseNeedolin(new NeedolinSnapshot(
    hasNeedolin: true, hasNeedolinEligibility: true, spinnerDefeated: true, threadspunTownCompleted: true));
Check("Early hasNeedolin before Spinner defeat enables surgical Belltown_Shrine redirect",
    skippedNeedolin.Status == NeedolinStageStatus.SkippedByEarlyNeedolin && skippedNeedolin.ShouldOverrideStoryChecks);
Check("Normal Needolin after Spinner defeat disables redirect",
    normalNeedolin.Status == NeedolinStageStatus.NormalCompleted && !normalNeedolin.ShouldOverrideStoryChecks);

Check("ShouldRedirectFsmBool redirects ONLY verified Diving Bell / Abyss / Belltown story checks",
    StoryGateRules.ShouldRedirectFsmBool("Dock_12", "Ballow Diving Bell NPC", "Dialogue", "Post Ver?", "hasSuperJump", skippedNoDive, normalNeedolin) &&
    StoryGateRules.ShouldRedirectFsmBool("Room_Diving_Bell", "Travel Sequence Control", "Sequence", "Going Down", "hasSuperJump", skippedNoDive, normalNeedolin) &&
    StoryGateRules.ShouldRedirectFsmBool("Room_Diving_Bell_Abyss_Fixed", "Travel Sequence Control", "Sequence", "Going Down", "hasSuperJump", skippedNoDive, normalNeedolin) &&
    StoryGateRules.ShouldRedirectFsmBool("Room_Diving_Bell", "Gramaphone Interact", "Dialogue", "Travel Dlg", "hasSuperJump", skippedNoDive, normalNeedolin) &&
    StoryGateRules.ShouldRedirectFsmBool("Room_Diving_Bell_Abyss_Fixed", "Gramaphone Interact", "Dialogue", "First Post?", "hasSuperJump", skippedNoDive, normalNeedolin) &&
    StoryGateRules.ShouldRedirectFsmBool("Abyss_08", "weaver_spire_base control", "Control", "Idle", "hasSuperJump", skippedAtShrine, normalNeedolin) &&
    StoryGateRules.ShouldRedirectFsmBool("Abyss_08", "Shrine Weaver Ability", "Inspection", "Collected Check", "hasSuperJump", skippedAtShrine, normalNeedolin) &&
    StoryGateRules.ShouldRedirectFsmBool("Belltown_Shrine", "Boss Scene", "Control", "Has Needolin?", "hasNeedolin", normalDone, skippedNeedolin) &&
    !StoryGateRules.ShouldRedirectFsmBool("Dock_12", "Ballow Diving Bell NPC", "Dialogue", "Post Ver?", "hasSuperJump", normalDone, normalNeedolin) &&
    !StoryGateRules.ShouldRedirectFsmBool("Abyss_08", "weaver_spire_base control", "Control", "Idle", "hasSuperJump", contradictoryDiving, normalNeedolin) &&
    !StoryGateRules.ShouldRedirectFsmBool("Abyss_08", "Other Object", "Inspection", "Collected Check", "hasSuperJump", skippedAtShrine, normalNeedolin) &&
    !StoryGateRules.ShouldRedirectFsmBool("Dock_12", "Ballow Diving Bell NPC", "Dialogue", "Given Key?", "BallowGivenKey", skippedNoDive, normalNeedolin));

Check("ShouldRedirectSceneActivator redirects ONLY verified Diving Bell / Abyss non-FSM activators",
    StoryGateRules.ShouldRedirectSceneActivator("Dock_12", "States", "TestGameObjectActivator", "hasSuperJump", skippedNoDive) &&
    StoryGateRules.ShouldRedirectSceneActivator("Room_Diving_Bell", "Diving Bell Shielded", "DeactivateIfPlayerdataFalse", "hasSuperJump", skippedNoDive) &&
    StoryGateRules.ShouldRedirectSceneActivator("Room_Diving_Bell_Abyss_Fixed", "Diving Bell Shielded", "DeactivateIfPlayerdataFalse", "hasSuperJump", skippedNoDive) &&
    StoryGateRules.ShouldRedirectSceneActivator("Abyss_08", "Audio Loop Weaver Atmos", "DeactivateIfPlayerdataTrue", "hasSuperJump", skippedAtShrine) &&
    !StoryGateRules.ShouldRedirectSceneActivator("Dock_12", "States", "TestGameObjectActivator", "hasSuperJump", normalDone) &&
    !StoryGateRules.ShouldRedirectSceneActivator("Dock_12", "States", "TestGameObjectActivator", "hasSuperJump", contradictoryDiving) &&
    !StoryGateRules.ShouldRedirectSceneActivator("Dock_12", "Other", "TestGameObjectActivator", "hasSuperJump", skippedNoDive));

// 13. StoryGateRules: Slab capture & PlayerData.OnBeforeSave protection
var normalPlay = new SlabProtectionSnapshot(false, false, "Hunter", "", false, "Tut_02", false, false);
var slabCapturedCloakless = new SlabProtectionSnapshot(false, false, "Cloakless", "Hunter", false, "Slab_03", false, false);
var slab16MidBattle = new SlabProtectionSnapshot(false, false, "Hunter", "Cloakless", false, "Slab_16", false, false);
var slab16AfterWin = new SlabProtectionSnapshot(false, false, "Hunter", "Cloakless", true, "Slab_16", false, false);
var tempCrest = new SlabProtectionSnapshot(false, true, "Cursed", "Hunter", false, "Belltown", false, false);
var captureCutscene = new SlabProtectionSnapshot(false, false, "Hunter", "", false, "Greymoor_05", true, true);

Check("Normal play allows both remote apply and progress save",
    !StoryGateRules.IsSlabRemoteApplyBlocked(normalPlay) && !StoryGateRules.IsSlabSaveUnsafe(normalPlay));
Check("Cloakless in Slab_03 blocks remote apply without blocking unrelated bench safety",
    StoryGateRules.IsSlabRemoteApplyBlocked(slabCapturedCloakless) && !StoryGateRules.IsSlabSaveUnsafe(slabCapturedCloakless));
Check("Slab_16 mid-battle (PreviousCrest=Cloakless, !completed) blocks BOTH remote apply and OnBeforeSave crest swap",
    StoryGateRules.IsSlabRemoteApplyBlocked(slab16MidBattle) && StoryGateRules.IsSlabSaveUnsafe(slab16MidBattle));
Check("Slab_16 after battle win unlocks remote apply and save",
    !StoryGateRules.IsSlabRemoteApplyBlocked(slab16AfterWin) && !StoryGateRules.IsSlabSaveUnsafe(slab16AfterWin));
Check("Temp crest blocks both remote apply and OnBeforeSave wipe",
    StoryGateRules.IsSlabRemoteApplyBlocked(tempCrest) && StoryGateRules.IsSlabSaveUnsafe(tempCrest));
Check("Capture cutscene (disableSaveQuit/disableInventory) blocks both remote apply and save",
    StoryGateRules.IsSlabRemoteApplyBlocked(captureCutscene) && StoryGateRules.IsSlabSaveUnsafe(captureCutscene));

// 14. StoryGateRules: Act 3 consistency diagnostic
Check("Clean Act 1 save emits 0 Act 3 warnings",
    StoryGateRules.DiagnoseAct3Warnings(new Act3Snapshot(false, false, false, false, false, "Bonetown")).Length == 0);
Check("Inconsistent Act 3 save (soulSnareReady without quest, blackThreadWorld without wakeup) emits warnings",
    StoryGateRules.DiagnoseAct3Warnings(new Act3Snapshot(true, false, false, false, false, "Song_Enclave")).Length == 1 &&
    StoryGateRules.DiagnoseAct3Warnings(new Act3Snapshot(true, true, true, false, false, "Bonetown")).Length == 1);

// 15. Route B TimePasses side-effect masking & native arrival reconciliation
var maskAllRemote = StoryGateRules.ComputeTimePassesMask(
    hasDoubleJump: true, remoteOnlyDoubleJump: true,
    hasChargeSlash: true, remoteOnlyChargeSlash: true,
    hasSuperJump: true, remoteOnlySuperJump: true, completedSuperJumpSequence: false);
Check("Only protected remote-only abilities are masked during GameManager.TimePasses()",
    maskAllRemote.Any && maskAllRemote.MaskDoubleJump && maskAllRemote.MaskChargeSlash &&
    maskAllRemote.MaskSuperJump && maskAllRemote.FormatFlags() == "hasDoubleJump,hasChargeSlash,hasSuperJump");

var maskNativeOnly = StoryGateRules.ComputeTimePassesMask(
    hasDoubleJump: true, remoteOnlyDoubleJump: false,
    hasChargeSlash: true, remoteOnlyChargeSlash: false,
    hasSuperJump: true, remoteOnlySuperJump: false, completedSuperJumpSequence: true);
Check("Native-obtained abilities are never masked during GameManager.TimePasses()",
    !maskNativeOnly.Any && maskNativeOnly.FormatFlags() == "");

var maskSuperJumpUnescaped = StoryGateRules.ComputeTimePassesMask(
    hasDoubleJump: false, remoteOnlyDoubleJump: false,
    hasChargeSlash: false, remoteOnlyChargeSlash: false,
    hasSuperJump: true, remoteOnlySuperJump: false, completedSuperJumpSequence: false);
Check("hasSuperJump before completedSuperJumpSequence is always masked in TimePasses; unowned remote flag is ignored",
    maskSuperJumpUnescaped.Any && maskSuperJumpUnescaped.MaskSuperJump && !maskSuperJumpUnescaped.MaskDoubleJump);

Check("Remote-only markers clear only at their verified native milestones",
    !StoryGateRules.ShouldClearRemoteOnlyMarker(ProgressId.Clawline, "Under_18", false) &&
    StoryGateRules.ShouldClearRemoteOnlyMarker(ProgressId.FaydownCloak, "Peak_08b", false) &&
    !StoryGateRules.ShouldClearRemoteOnlyMarker(ProgressId.FaydownCloak, "Peak_01", false) &&
    StoryGateRules.ShouldClearRemoteOnlyMarker(ProgressId.NeedleStrike, "Room_Pinstress", false) &&
    !StoryGateRules.ShouldClearRemoteOnlyMarker(ProgressId.NeedleStrike, "Bone_East_Umbrella", false) &&
    StoryGateRules.ShouldClearRemoteOnlyMarker(ProgressId.SilkSoar, "Tut_02", true) &&
    !StoryGateRules.ShouldClearRemoteOnlyMarker(ProgressId.SilkSoar, "Abyss_08", false));

// 16. Boundary 2 & 3 catalog adjustments: Broken SilkShot, real Fleatopia Caravan Tool Pouch, Curve Claws unchained
var brokenSilkShot = ProgressCatalog.Pickups.Single(p => p.Id == ProgressId.BrokenSilkShot);
Check("Broken SilkShot pickup is registered in Shadow_Weavehome while WebShot variants stay local",
    brokenSilkShot.Scene == "Shadow_Weavehome" && brokenSilkShot.Path == "Collectable Item Pickup[0]" &&
    brokenSilkShot.Marker == "Collectable Item Pickup" && brokenSilkShot.Item == "Broken SilkShot" &&
    ProgressCatalog.Contains(ProgressId.BrokenSilkShot));
var caravanPouch = ProgressCatalog.Upgrades.Single(u => u.Id == ProgressId.ToolPouchCaravan);
Check("ToolPouchCaravan replaces unused orphan Belltown Tool Pouch with real Aqueduct_05_caravan source",
    caravanPouch.Kind == UpgradeKind.ToolPouch &&
    caravanPouch.SourceType == UpgradeSourceType.PersistentBool &&
    caravanPouch.Scene == "Aqueduct_05_caravan" &&
    caravanPouch.Key == "Caravan Troupe Leader Fleatopia NPC" &&
    ProgressCatalog.Upgrades.Count(u => u.Kind == UpgradeKind.ToolPouch) == 4 &&
    ProgressCatalog.Upgrades.All(u => u.Id != ProgressId.ToolPouchBellhart));
Check("A retired Bellhart purchase and its former coop receipt identify one consumed pouch level",
    FragmentRules.CountRetiredBellhartPouch(false, false) == 0 &&
    FragmentRules.CountRetiredBellhartPouch(true, false) == 1 &&
    FragmentRules.CountRetiredBellhartPouch(false, true) == 1 &&
    FragmentRules.CountRetiredBellhartPouch(true, true) == 1 &&
    FragmentRules.CanAddUpgrade(UpgradeKind.ToolPouch, 3, 2 + FragmentRules.CountRetiredBellhartPouch(true, true)) &&
    !FragmentRules.CanAddUpgrade(UpgradeKind.ToolPouch, 4, 3 + FragmentRules.CountRetiredBellhartPouch(true, true)));
Check("Capacity grant distinguishes inconsistent receipts from an invalid native state or a full capacity",
    FragmentRules.GrantBlock(FragmentKind.Mask, 5, 1, 0) == UnionGrantBlock.MissingReceipts &&
    FragmentRules.GrantBlock(FragmentKind.Mask, 5, 0, 1) == UnionGrantBlock.ExcessReceipts &&
    FragmentRules.GrantBlock(FragmentKind.Mask, 10, 1, 20) == UnionGrantBlock.InvalidNativeState &&
    FragmentRules.GrantBlock(FragmentKind.Mask, 10, 0, 19) == UnionGrantBlock.AtCap);
Check("Curve Claws has ReplacedBy=None mirroring native getReplaces=null while Dazzle Bind and Mosscreep keep locks",
    ProgressCatalog.Tools.Single(t => t.Id == ProgressId.ToolCurveClaws).ReplacedBy == ProgressId.None &&
    ProgressCatalog.Tools.Single(t => t.Id == ProgressId.ToolDazzleBind).ReplacedBy == ProgressId.ToolDazzleBindUpgraded &&
    ProgressCatalog.Tools.Single(t => t.Id == ProgressId.ToolMosscreep1).ReplacedBy == ProgressId.ToolMosscreep2);

// Ledger merges all new StoryGate & boundary-fix ProgressIds cleanly
ledger.Clear();
var storyGateIds = new[]
{
    ProgressId.SlabKeyA, ProgressId.SlabKeyB, ProgressId.SlabKeyC,
    ProgressId.MelodyArchitect, ProgressId.MelodyConductor, ProgressId.MelodyLibrarian,
    ProgressId.ToolPouchCaravan, ProgressId.BrokenSilkShot
};
foreach (var id in storyGateIds)
{
    Check($"Ledger merges id {id} once", ledger.Merge(id));
    Check($"Ledger deduplicates id {id}", !ledger.Merge(id));
}

// 17. Boss & BattleScene encounter-defeat catalog, guards, Tier 3 exclusion, and Host Room Rule ledger gating
Check("EncounterDefeatCatalog count is 80", EncounterDefeatCatalog.All.Length == 80,
    $"actual={EncounterDefeatCatalog.All.Length}");
Check("EncounterDefeatCatalog IDs are unique, registered, and all marked as encounter defeats",
    EncounterDefeatCatalog.All.Select(e => e.Id).Distinct().Count() == 80 &&
    EncounterDefeatCatalog.All.All(e => ProgressCatalog.Contains(e.Id) && EncounterDefeatCatalog.IsEncounterDefeat(e.Id)) &&
    EncounterDefeatCatalog.IsEncounterDefeat(ProgressId.LastJudgeGate) &&
    !EncounterDefeatCatalog.IsEncounterDefeat(ProgressId.Journal) &&
    !EncounterDefeatCatalog.IsEncounterDefeat(ProgressId.Clawline));
Check("Every EncounterDefeatSource has at least one persistence target and at least one guarded scene",
    EncounterDefeatCatalog.All.All(e => (e.HasPlayerDataBool || e.HasPersistentBool) &&
        e.Scenes.Length >= 1 && e.Scenes.All(s => !string.IsNullOrWhiteSpace(s))));

var excludedEncounterFlags = new HashSet<string>(StringComparer.Ordinal)
{
    "slab_cloak_battle_completed", "slab_cloak_gate_reopened", "UnlockedFastTravelTeleport",
    "UnlockedMelodyLift", "MelodyLiftCanReturn", "blackThreadWorld", "act3_wokeUp",
    "act3_enclaveWakeSceneCompleted", "soulSnareReady", "defeatedAntQueen", "defeatedCoralKing",
    "defeatedFlowerQueen", "defeatedCloverDancers", "defeatedWhiteCloverstag",
    "aspid06_battleComplete", "BlueAssistantBloodCount", "BaySubmersibleDidFirstTravel"
};
Check("No EncounterDefeatSource writes any Tier-3 excluded flag",
    EncounterDefeatCatalog.All.All(e => e.AllWrittenPlayerDataFlags().All(f => !excludedEncounterFlags.Contains(f))));

var excludedEncounterScenes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "Slab_16", "Memory_Ant_Queen", "Memory_Coral_Tower", "Shellwood_11b_memory",
    "Clover_10", "Clover_19", "Clover_04b", "Cradle_03", "Abyss_Cocoon",
    "Bone_Steel_Servant", "Bellway_Centipede_Arena", "Bay_Armada", "Bay_Island_Basement_boss",
    "Ant_08", "Arborium_11", "Song_07", "Ward_09", "Shadow_28", "Bay_Fort_12"
};
Check("No EncounterDefeatSource targets any Tier-3 or unpersisted excluded scene",
    EncounterDefeatCatalog.All.All(e => e.Scenes.All(s => !excludedEncounterScenes.Contains(s)) &&
        (e.PersistentScene == null || !excludedEncounterScenes.Contains(e.PersistentScene))));

var moss1 = EncounterDefeatCatalog.All.Single(e => e.Id == ProgressId.BossMossMother);
var moss2 = EncounterDefeatCatalog.All.Single(e => e.Id == ProgressId.BossTwinMossMothers);
Check("Tut_03 and Weave_03 Mossbone Mother encounters are separate and do not cross-contaminate",
    moss1.PlayerDataBool == "defeatedMossMother" && moss1.PersistentScene == "Tut_03" && moss1.PersistentId == "Battle Scene" &&
    moss2.PlayerDataBool == null && moss2.PersistentScene == "Weave_03" && moss2.PersistentId == "Boss Scene");

var slab23 = EncounterDefeatCatalog.All.Single(e => e.Id == ProgressId.ArenaSlab23);
Check("Slab_23 writes PersistentBool plus visitedUpperSlab companion flag",
    slab23.PersistentScene == "Slab_23" && slab23.PersistentId == "Battle Scene" &&
    slab23.CompanionTrueFlags.SequenceEqual(new[] { "visitedUpperSlab" }));

var bayAssault = EncounterDefeatCatalog.All.Single(e => e.Id == ProgressId.BossBayTownAssault);
Check("BayTownAssault clears BayTownAssaultIsActive when setting defeatedBayTownAssault",
    bayAssault.PlayerDataBool == "defeatedBayTownAssault" &&
    bayAssault.CompanionFalseFlags.SequenceEqual(new[] { "BayTownAssaultIsActive" }));

var cogDancers = EncounterDefeatCatalog.All.Single(e => e.Id == ProgressId.BossCogworkDancers);
Check("Cogwork Dancers defers in-scene and applies off-scene",
    !EncounterDefeatCatalog.CanApply(cogDancers, new EncounterDefeatSnapshot(false, false, true, true, true, true, false, false, "Cog_Dancers"), out bool cogDefer) && !cogDefer &&
    EncounterDefeatCatalog.CanApply(cogDancers, new EncounterDefeatSnapshot(false, false, true, true, true, true, false, false, "Song_25"), out _));

var widow = EncounterDefeatCatalog.All.Single(e => e.Id == ProgressId.BossWidow);
Check("Widow requires hasNeedolin for both offer and apply, and defers in Belltown_Shrine and Belltown",
    !EncounterDefeatCatalog.CanOffer(widow, new EncounterDefeatSnapshot(true, false, hasNeedolin: false, false, false, false, false, false, "Bone_01")) &&
    EncounterDefeatCatalog.CanOffer(widow, new EncounterDefeatSnapshot(true, false, hasNeedolin: true, false, false, false, false, false, "Bone_01")) &&
    !EncounterDefeatCatalog.CanApply(widow, new EncounterDefeatSnapshot(false, false, hasNeedolin: false, false, false, false, false, false, "Bone_01"), out _) &&
    !EncounterDefeatCatalog.CanApply(widow, new EncounterDefeatSnapshot(false, false, hasNeedolin: true, false, false, false, false, false, "Belltown_Shrine"), out _) &&
    !EncounterDefeatCatalog.CanApply(widow, new EncounterDefeatSnapshot(false, false, hasNeedolin: true, false, false, false, false, false, "Belltown"), out _) &&
    EncounterDefeatCatalog.CanApply(widow, new EncounterDefeatSnapshot(false, false, hasNeedolin: true, false, false, false, false, false, "Bone_01"), out _));

var phantom = EncounterDefeatCatalog.All.Single(e => e.Id == ProgressId.BossPhantom);
Check("Phantom requires hasParry for both offer and apply, and defers in Organ_01",
    !EncounterDefeatCatalog.CanOffer(phantom, new EncounterDefeatSnapshot(true, false, false, hasParry: false, false, false, false, false, "Dust_09")) &&
    EncounterDefeatCatalog.CanOffer(phantom, new EncounterDefeatSnapshot(true, false, false, hasParry: true, false, false, false, false, "Dust_09")) &&
    !EncounterDefeatCatalog.CanApply(phantom, new EncounterDefeatSnapshot(false, false, false, hasParry: false, false, false, false, false, "Dust_09"), out _) &&
    !EncounterDefeatCatalog.CanApply(phantom, new EncounterDefeatSnapshot(false, false, false, hasParry: true, false, false, false, false, "Organ_01"), out _) &&
    EncounterDefeatCatalog.CanApply(phantom, new EncounterDefeatSnapshot(false, false, false, hasParry: true, false, false, false, false, "Dust_09"), out _));

var bellBeast = EncounterDefeatCatalog.All.Single(e => e.Id == ProgressId.BossBellBeast);
Check("Bell Beast includes bonebottomQuestBoardFixed + UnlockedFastTravel and gates offer on UnlockedFastTravel",
    bellBeast.CompanionTrueFlags.SequenceEqual(new[] { "bonebottomQuestBoardFixed", "UnlockedFastTravel" }) &&
    !EncounterDefeatCatalog.CanOffer(bellBeast, new EncounterDefeatSnapshot(true, false, false, false, false, unlockedFastTravel: false, false, false, "Bone_04")) &&
    EncounterDefeatCatalog.CanOffer(bellBeast, new EncounterDefeatSnapshot(true, false, false, false, false, unlockedFastTravel: true, false, false, "Bone_04")) &&
    !EncounterDefeatCatalog.CanApply(bellBeast, new EncounterDefeatSnapshot(false, false, false, false, false, false, false, false, "Bone_05"), out _) &&
    EncounterDefeatCatalog.CanApply(bellBeast, new EncounterDefeatSnapshot(false, false, false, false, false, false, false, false, "Bone_04"), out _));

var trobbio = EncounterDefeatCatalog.All.Single(e => e.Id == ProgressId.BossTrobbio);
Check("Trobbio StartAct3 guard blocks Act 3 offer without Dazzle Bind reward",
    EncounterDefeatCatalog.CanOffer(trobbio, new EncounterDefeatSnapshot(true, blackThreadWorld: false, false, false, false, false, false, hasTrobbioReward: false, "Song_20")) &&
    !EncounterDefeatCatalog.CanOffer(trobbio, new EncounterDefeatSnapshot(true, blackThreadWorld: true, false, false, false, false, false, hasTrobbioReward: false, "Song_20")) &&
    EncounterDefeatCatalog.CanOffer(trobbio, new EncounterDefeatSnapshot(true, blackThreadWorld: true, false, false, false, false, false, hasTrobbioReward: true, "Song_20")));

var songGolem = EncounterDefeatCatalog.All.Single(e => e.Id == ProgressId.BossSongGolem);
Check("Song Golem StartAct3 guard blocks Act 3 offer without hasBrolly",
    EncounterDefeatCatalog.CanOffer(songGolem, new EncounterDefeatSnapshot(true, blackThreadWorld: false, false, false, hasBrolly: false, false, false, false, "Bone_East_07")) &&
    !EncounterDefeatCatalog.CanOffer(songGolem, new EncounterDefeatSnapshot(true, blackThreadWorld: true, false, false, hasBrolly: false, false, false, false, "Bone_East_07")) &&
    EncounterDefeatCatalog.CanOffer(songGolem, new EncounterDefeatSnapshot(true, blackThreadWorld: true, false, false, hasBrolly: true, false, false, false, "Bone_East_07")));

var plinney = EncounterDefeatCatalog.All.Single(e => e.Id == ProgressId.ArenaShellgravePlinney);
Check("Plinney StartAct3 guard blocks Act 3 offer without PinsmithMetBelltown",
    EncounterDefeatCatalog.CanOffer(plinney, new EncounterDefeatSnapshot(true, blackThreadWorld: false, false, false, false, false, pinsmithMetBelltown: false, false, "Belltown")) &&
    !EncounterDefeatCatalog.CanOffer(plinney, new EncounterDefeatSnapshot(true, blackThreadWorld: true, false, false, false, false, pinsmithMetBelltown: false, false, "Belltown")) &&
    EncounterDefeatCatalog.CanOffer(plinney, new EncounterDefeatSnapshot(true, blackThreadWorld: true, false, false, false, false, pinsmithMetBelltown: true, false, "Belltown")));

var act3Encounters = EncounterDefeatCatalog.All.Where(e => e.RequiresBlackThreadWorld).ToArray();
Check("Exactly 8 Act 3 overworld encounters require blackThreadWorld and long-term defer in Act 1/2",
    act3Encounters.Length == 8 &&
    act3Encounters.All(e =>
        !EncounterDefeatCatalog.CanOffer(e, new EncounterDefeatSnapshot(true, blackThreadWorld: false, true, true, true, true, true, true, "Bone_01")) &&
        EncounterDefeatCatalog.CanOffer(e, new EncounterDefeatSnapshot(true, blackThreadWorld: true, true, true, true, true, true, true, "Bone_01")) &&
        !EncounterDefeatCatalog.CanApply(e, new EncounterDefeatSnapshot(false, blackThreadWorld: false, true, true, true, true, true, true, "Bone_01"), out bool defer) && defer &&
        EncounterDefeatCatalog.CanApply(e, new EncounterDefeatSnapshot(false, blackThreadWorld: true, true, true, true, true, true, true, "Bone_01"), out bool noDefer) && !noDefer));

// Host Room Rule server ledger gating: allowEncounterDefeats=false blocks LastJudgeGate + all 80 encounter defeats
ledger.Clear();
Check("Ledger rejects encounter defeats when host rule is OFF",
    !ledger.Merge(ProgressId.LastJudgeGate, allowEncounterDefeats: false) &&
    !ledger.Merge(ProgressId.BossCogworkDancers, allowEncounterDefeats: false) &&
    !ledger.Merge(ProgressId.ArenaHang04Forum, allowEncounterDefeats: false) &&
    !ledger.Merge(ProgressId.ArenaSlab23, allowEncounterDefeats: false) &&
    ledger.Merge(ProgressId.Journal, allowEncounterDefeats: false) &&
    ledger.Merge(ProgressId.Clawline, allowEncounterDefeats: false));
ledger.Clear();
foreach (var e in EncounterDefeatCatalog.All)
{
    Check($"Ledger merges encounter {e.Id} when host rule is ON", ledger.Merge(e.Id, allowEncounterDefeats: true));
    Check($"Ledger deduplicates encounter {e.Id}", !ledger.Merge(e.Id, allowEncounterDefeats: true));
}
Check("Ledger merges LastJudgeGate when host rule is ON", ledger.Merge(ProgressId.LastJudgeGate, allowEncounterDefeats: true));

// A long read is not a freeze. Capture one snapshot per stage, not one per poll.
var watch = new WishWatch();
Check("Donation without BeginQuest observes one wait and recovery", watch.Enter(ProgressId.QuestBayDonation1, 7, 2, WishStep.Donate, 0) &&
    watch.Sample(7, 2, false, 15) == WishStep.Waiting && watch.Stage == WishStep.Donate &&
    watch.Sample(7, 2, false, 20) == WishStep.None && watch.Sample(7, 2, true, 21) == WishStep.InputReady);
const ProgressId flowers = ProgressId.QuestShellFlowers;
Check("Wish prompt deduplicates", watch.Enter(flowers, 8, 2, WishStep.Prompt, 0) &&
    !watch.Enter(flowers, 8, 2, WishStep.Prompt, 10));
Check("Reading a prompt only emits once", watch.Sample(8, 2, false, 14) == WishStep.None &&
    watch.Sample(8, 2, false, 15) == WishStep.Waiting && watch.Sample(8, 2, false, 90) == WishStep.None);
Check("Acceptance starts a fresh observation", watch.Enter(flowers, 8, 2, WishStep.Begin, 100) &&
    watch.Enter(flowers, 8, 2, WishStep.Result, 100) && !watch.Enter(flowers, 8, 2, WishStep.Result, 100) &&
    watch.Sample(8, 2, false, 110) == WishStep.None && watch.Sample(8, 2, false, 115) == WishStep.Waiting &&
    watch.Sample(8, 2, false, 200) == WishStep.None);
Check("Recovery only emits once", watch.Sample(8, 2, true, 201) == WishStep.InputReady &&
    watch.Sample(8, 2, true, 202) == WishStep.None);
Check("A direct acceptance is tracked without a prompt", watch.Enter(flowers, 8, 2, WishStep.Begin, 203) &&
    watch.Sample(8, 2, true, 204) == WishStep.InputReady);
Check("Visit and slot changes discard old observations", watch.Enter(flowers, 8, 2, WishStep.Begin, 205) &&
    watch.Sample(9, 2, false, 230) == WishStep.None && watch.Id == ProgressId.None &&
    watch.Enter(flowers, 9, 2, WishStep.Begin, 231) && watch.Sample(9, 1, true, 232) == WishStep.None && watch.Id == ProgressId.None);
watch.Enter(flowers, 9, 1, WishStep.Begin, 233);
watch.Clear();
Check("Disconnect cancels observation", !watch.Enter(flowers, 9, 1, WishStep.Result, 234) &&
    watch.Sample(9, 1, false, 260) == WishStep.None);

var journalDir = Directory.CreateTempSubdirectory("silkconnect-wishes-");
string journal = Path.Combine(journalDir.FullName, "SilkConnect-wishes.log");
try
{
    string block = new string('x', WishJournal.Limit - Environment.NewLine.Length);
    WishJournal.Append(journalDir.FullName, block);
    Check("Exact byte limit fits", new FileInfo(journal).Length == WishJournal.Limit && !File.Exists(journal + ".1"));
    WishJournal.Append(journalDir.FullName, "next");
    WishJournal.Append(journalDir.FullName, "last");
    Check("Journal rotates without losing the previous segment", File.ReadAllText(journal + ".1") == block + Environment.NewLine &&
        File.ReadAllLines(journal).SequenceEqual(new[] { "next", "last" }));
    WishJournal.Append(journalDir.FullName, block);
    WishJournal.Append(journalDir.FullName, new string('\u82b1', WishJournal.Limit / 2));
    Check("Only two bounded UTF-8 segments survive", journalDir.GetFiles().Length == 2 &&
        journalDir.GetFiles().All(f => f.Length <= WishJournal.Limit) && File.ReadAllLines(journal + ".1")[0] == "next" &&
        File.ReadAllText(journal) == block + Environment.NewLine);
}
finally
{
    File.Delete(journal);
    File.Delete(journal + ".1");
    journalDir.Delete();
}

Console.WriteLine($"ProgressRules: {passed} checks passed.");
