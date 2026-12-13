using System;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Progress;

internal enum QuestKind
{
    Wish,
    Main,
    Sub
}

internal enum QuestSyncPolicy
{
    /// <summary>
    /// Sync completion in the room set and settle remotely once the local save accepts the quest.
    /// </summary>
    AcceptGatedSettle,

    /// <summary>
    /// Handled by a dedicated custom module (Great Gourmand via GourmandProgress).
    /// </summary>
    Dedicated,

    /// <summary>
    /// Record completion in the room set for union/conflict visibility, but keep settlement local
    /// because native completion is coupled to story gates, act transitions, bosses, curses, or upgrades.
    /// </summary>
    LocalStoryGate,

    /// <summary>
    /// Repeatable or fail-resettable local errand (Courier Delivery*); excluded from room sync.
    /// </summary>
    ExcludedRepeatable,

    /// <summary>
    /// Derived SubQuest projection (not a FullQuestBase); tracked in catalog for complete 89/89 coverage.
    /// </summary>
    DerivedSubQuest
}

internal enum QuestRewardMode
{
    None,
    SharedProgressId,
    LocalAssetOnce
}

internal readonly struct QuestSource
{
    internal ProgressId Id { get; }
    internal string Name { get; }
    internal QuestKind Kind { get; }
    internal QuestSyncPolicy Policy { get; }
    internal QuestRewardMode RewardMode { get; }
    internal ProgressId RewardId { get; }
    internal string? PreviousStep { get; }
    internal string[] RequiredCompleteQuests { get; }
    internal string[] ConflictingQuests { get; }
    internal string[] TempDropItems { get; }
    internal string[] PostBoolFlags { get; }

    internal QuestSource(
        ProgressId id,
        string name,
        QuestKind kind,
        QuestSyncPolicy policy,
        QuestRewardMode rewardMode = QuestRewardMode.None,
        ProgressId rewardId = ProgressId.None,
        string? previousStep = null,
        string[]? requiredCompleteQuests = null,
        string[]? conflictingQuests = null,
        string[]? tempDropItems = null,
        string[]? postBoolFlags = null)
    {
        Id = id;
        Name = name;
        Kind = kind;
        Policy = policy;
        RewardMode = rewardMode;
        RewardId = rewardId;
        PreviousStep = previousStep;
        RequiredCompleteQuests = requiredCompleteQuests ?? Array.Empty<string>();
        ConflictingQuests = conflictingQuests ?? Array.Empty<string>();
        TempDropItems = tempDropItems ?? Array.Empty<string>();
        PostBoolFlags = postBoolFlags ?? Array.Empty<string>();
    }

    internal string SettlingReceiptKey => $"QuestSettling/{Id}";
    internal string RewardReceiptKey => $"QuestReward/{Id}";
    internal string EffectReceiptKey => $"QuestEffect/{Id}";
}

/// <summary>
/// Base-game and Sea of Sorrow quest assets, excluding quest boards and target assets.
/// </summary>
internal static class QuestCatalog
{
    internal static readonly QuestSource[] AllQuests =
    {
        new(ProgressId.QuestBayCrest, "Bay Crest", QuestKind.Main, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestBayCrestPt2, "Bay Crest Pt2", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Bay Crest"),
        new(ProgressId.QuestBayCrestPt3, "Bay Crest Pt3", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Bay Crest Pt2"),
        new(ProgressId.QuestBayFinalTreasurePre, "Bay Final Treasure Pre", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestBayFinalTreasure, "Bay Final Treasure", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Bay Final Treasure Pre"),
        new(ProgressId.QuestBayFinalTreasure2, "Bay Final Treasure 2", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Bay Final Treasure"),
        new(ProgressId.QuestBayFinalTreasureFinal, "Bay Final Treasure Final", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Bay Final Treasure 2"),
        new(ProgressId.QuestGiantGullHuntPre, "Giant Gull Hunt Pre", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate,
            requiredCompleteQuests: new[] { "Bay Donation 1" }),
        new(ProgressId.QuestGiantGullHunt, "Giant Gull Hunt", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Giant Gull Hunt Pre"),
        new(ProgressId.QuestCourierBayAccessPre, "Courier Bay Access Pre", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestCourierBayAccess, "Courier Bay Access", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Courier Bay Access Pre"),
        new(ProgressId.QuestCourierBayAccessPt2, "Courier Bay Access Pt2", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Courier Bay Access"),
        new(ProgressId.QuestBayGullEggs, "Bay Gull Eggs", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestBayDonation1, "Bay Donation 1", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestBayDonation2, "Bay Donation 2", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate,
            requiredCompleteQuests: new[] { "Bay Donation 1" }),
        new(ProgressId.QuestRetrieveFishingHooks, "Retrieve Fishing Hooks", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.ToolSaltSatchel, tempDropItems: new[] { "Fishing Hook" }),
        new(ProgressId.QuestObtainLightningShield, "Obtain Lightning Shield", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestBayLinecaster, "Bay Linecaster", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.None, "Courier Delivery Bay", QuestKind.Wish, QuestSyncPolicy.ExcludedRepeatable),

        // --- 46 AcceptGatedSettle wishes (ProgressId 500..545) ---
        new(ProgressId.QuestAntTrapper, "Ant Trapper", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.MaskQuestAntTrapper,
            tempDropItems: new[] { "Ant Trapper Item" }),
        new(ProgressId.QuestBeastflyHunt, "Beastfly Hunt", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.MaskQuestBeastflyHunt,
            tempDropItems: new[] { "Beastfly Remains" }),
        new(ProgressId.QuestBelltownHouseStart, "Belltown House Start", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestBelltownHouseMid, "Belltown House Mid", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            requiredCompleteQuests: new[] { "Belltown House Start" }),
        new(ProgressId.QuestBroodmotherHunt, "Broodmother Hunt", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.LocalAssetOnce,
            tempDropItems: new[] { "Broodmother Remains" }),
        new(ProgressId.QuestBuildingMaterials, "Building Materials", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestBuildingMaterialsBridge, "Building Materials (Bridge)", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            requiredCompleteQuests: new[] { "Building Materials" }),
        new(ProgressId.QuestBuildingMaterialsStatue, "Building Materials (Statue)", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            requiredCompleteQuests: new[] { "Building Materials (Bridge)" }),
        new(ProgressId.QuestCrowFeathersPre, "Crow Feathers Pre", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestCrowFeathers, "Crow Feathers", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.ToolKitCrowFeathers,
            previousStep: "Crow Feathers Pre",
            tempDropItems: new[] { "Crow Feather" }),
        new(ProgressId.QuestDestroyThreadCores, "Destroy Thread Cores", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.MaskQuestDestroyThreadCores,
            requiredCompleteQuests: new[] { "Black Thread Pt1 Shamans" }),
        new(ProgressId.QuestExtractorBlue, "Extractor Blue", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.ToolLifebloodSyringe),
        new(ProgressId.QuestExtractorBlueWorms, "Extractor Blue Worms", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.LocalAssetOnce),
        new(ProgressId.QuestFinePins, "Fine Pins", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.LocalAssetOnce,
            tempDropItems: new[] { "Fine Pin" }),
        new(ProgressId.QuestGarmondBlackThreaded, "Garmond Black Threaded", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestHuntress, "Huntress Quest", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.ToolLongneedle,
            conflictingQuests: new[] { "Huntress Quest Runt" },
            tempDropItems: new[] { "Enemy Morsel Seared", "Enemy Morsel Shredded", "Enemy Morsel Speared" }),
        new(ProgressId.QuestHuntressRunt, "Huntress Quest Runt", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.ToolLongneedle,
            conflictingQuests: new[] { "Huntress Quest" },
            tempDropItems: new[] { "Enemy Morsel Seared", "Enemy Morsel Shredded", "Enemy Morsel Speared" }),
        new(ProgressId.QuestJournal, "Journal", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.ToolPouchJournal),
        new(ProgressId.QuestMossberryCollectionPre, "Mossberry Collection Pre", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestMossberryCollection1, "Mossberry Collection 1", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.ToolMosscreep1,
            previousStep: "Mossberry Collection Pre"),
        new(ProgressId.QuestMrMushroom, "Mr Mushroom", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestPilgrimRags, "Pilgrim Rags", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.LocalAssetOnce,
            tempDropItems: new[] { "Pilgrim Rag" }),
        new(ProgressId.QuestPinstressBattlePre, "Pinstress Battle Pre", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            requiredCompleteQuests: new[] { "Black Thread Pt1 Shamans" }),
        new(ProgressId.QuestPinstressBattle, "Pinstress Battle", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.ToolPinstress,
            previousStep: "Pinstress Battle Pre"),
        new(ProgressId.QuestRoachKilling, "Roach Killing", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.ToolTack,
            tempDropItems: new[] { "Roach Corpse Item" }),
        new(ProgressId.QuestRockRollers, "Rock Rollers", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.Bone10MemoryLocket,
            tempDropItems: new[] { "Rock Roller Item" }),
        new(ProgressId.QuestSaveCityMerchant, "Save City Merchant", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestSaveCityMerchantBridge, "Save City Merchant Bridge", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            requiredCompleteQuests: new[] { "Save City Merchant" }),
        new(ProgressId.QuestSaveCourierShort, "Save Courier Short", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestSaveCourierTall, "Save Courier Tall", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            requiredCompleteQuests: new[] { "Save Courier Short" }),
        new(ProgressId.QuestSaveSherma, "Save Sherma", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.SpoolQuestSaveSherma),
        new(ProgressId.QuestSaveTheFleasPre, "Save the Fleas Pre", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestSaveTheFleas, "Save the Fleas", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.ToolFleaBrew,
            previousStep: "Save the Fleas Pre"),
        new(ProgressId.QuestShakraFinal, "Shakra Final Quest", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.ToolShakraRing,
            postBoolFlags: new[] { "shakraAidForumBattle" }),
        new(ProgressId.QuestShellFlowers, "Shell Flowers", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.ToolPoisonPouch,
            tempDropItems: new[] { "Shell Flower" }),
        new(ProgressId.QuestShinyBellGoomba, "Shiny Bell Goomba", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.LocalAssetOnce,
            tempDropItems: new[] { "Silver Bellclapper" }),
        new(ProgressId.QuestSkullKing, "Skull King", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.LocalAssetOnce,
            tempDropItems: new[] { "Skull King Fragment" }),
        new(ProgressId.QuestSongKnight, "Song Knight", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestSongPilgrimCloaks, "Song Pilgrim Cloaks", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.LocalAssetOnce,
            requiredCompleteQuests: new[] { "Fine Pins" },
            tempDropItems: new[] { "Song Pilgrim Cloak" }),
        new(ProgressId.QuestSongclaveDonation1, "Songclave Donation 1", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestSongclaveDonation2, "Songclave Donation 2", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            requiredCompleteQuests: new[] { "Songclave Donation 1" }),
        new(ProgressId.QuestSprintmasterPre, "Sprintmaster Pre", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestSprintmasterRace, "Sprintmaster Race", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.MaskQuestSprintmasterRace,
            previousStep: "Sprintmaster Pre"),
        new(ProgressId.QuestSteelSentinel, "Steel Sentinel", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),
        new(ProgressId.QuestSteelSentinelPt2, "Steel Sentinel Pt2", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.LocalAssetOnce,
            previousStep: "Steel Sentinel"),
        new(ProgressId.QuestTormentedTrobbio, "Tormented Trobbio", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle),

        // --- 1 Dedicated custom wish (existing ProgressId.GreatGourmandCompleted = 6) ---
        new(ProgressId.GreatGourmandCompleted, "Great Gourmand", QuestKind.Wish, QuestSyncPolicy.Dedicated,
            QuestRewardMode.SharedProgressId, ProgressId.GreatGourmandPaleOil),

        // --- 8 LocalStoryGate wishes (ProgressId 546..553; recorded in room set, never auto-settled) ---
        new(ProgressId.QuestPinsmithsTools, "A Pinsmiths Tools", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestBrollyGet, "Brolly Get", QuestKind.Wish, QuestSyncPolicy.AcceptGatedSettle,
            QuestRewardMode.SharedProgressId, ProgressId.DriftersCloak),
        new(ProgressId.QuestDoctorCurseCure, "Doctor Curse Cure", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestFleaGamesPre, "Flea Games Pre", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestFleaGames, "Flea Games", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Flea Games Pre"),
        new(ProgressId.QuestSoulSnarePre, "Soul Snare Pre", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestSoulSnare, "Soul Snare", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Soul Snare Pre"),
        new(ProgressId.QuestWoodWitchCurse, "Wood Witch Curse", QuestKind.Wish, QuestSyncPolicy.LocalStoryGate),

        // --- 20 LocalStoryGate MainQuests (ProgressId 554..573; recorded in room set, native story gates stay local) ---
        new(ProgressId.QuestMainBellbeastRescue, "Bellbeast Rescue", QuestKind.Main, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestMainBlackThreadPt0, "Black Thread Pt0", QuestKind.Main, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestMainBlackThreadPt1Shamans, "Black Thread Pt1 Shamans", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Black Thread Pt0"),
        new(ProgressId.QuestMainDivingBellPt1Inspect, "Diving Bell Pt1 Inspect", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Black Thread Pt1 Shamans"),
        new(ProgressId.QuestMainDivingBellPt2Ballow, "Diving Bell Pt2 Ballow", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Diving Bell Pt1 Inspect"),
        new(ProgressId.QuestMainDivingBellPt3Descend, "Diving Bell Pt3 Descend", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Diving Bell Pt2 Ballow"),
        new(ProgressId.QuestMainBlackThreadPt2Abyss, "Black Thread Pt2 Abyss", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Diving Bell Pt3 Descend"),
        new(ProgressId.QuestMainBlackThreadPt3Escape, "Black Thread Pt3 Escape", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Black Thread Pt2 Abyss"),
        new(ProgressId.QuestMainBlackThreadPt4Return, "Black Thread Pt4 Return", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Black Thread Pt3 Escape"),
        new(ProgressId.QuestMainBlackThreadPt5Heart, "Black Thread Pt5 Heart", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Black Thread Pt4 Return"),
        new(ProgressId.QuestMainBlackThreadPt6Flower, "Black Thread Pt6 Flower", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Black Thread Pt5 Heart"),
        new(ProgressId.QuestMainCitadelSeeker, "Citadel Seeker", QuestKind.Main, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestMainCitadelInvestigate, "Citadel Investigate", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Citadel Seeker"),
        new(ProgressId.QuestMainCitadelAscent, "Citadel Ascent", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Citadel Investigate"),
        new(ProgressId.QuestMainCitadelAscentMelodies, "Citadel Ascent Melodies", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Citadel Ascent"),
        new(ProgressId.QuestMainCitadelAscentLift, "Citadel Ascent Lift", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Citadel Ascent Melodies"),
        new(ProgressId.QuestMainCitadelAscentSilkDefeat, "Citadel Ascent Silk Defeat", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            previousStep: "Citadel Ascent Lift",
            conflictingQuests: new[] { "Silk Defeat Snare" }),
        new(ProgressId.QuestMainGrandGateBellshrines, "Grand Gate Bellshrines", QuestKind.Main, QuestSyncPolicy.LocalStoryGate),
        new(ProgressId.QuestMainSilkDefeatSnare, "Silk Defeat Snare", QuestKind.Main, QuestSyncPolicy.LocalStoryGate,
            conflictingQuests: new[] { "Citadel Ascent Silk Defeat" }),
        new(ProgressId.QuestMainTheThreadspunTown, "The Threadspun Town", QuestKind.Main, QuestSyncPolicy.LocalStoryGate),

        // --- 7 ExcludedRepeatable Courier Delivery wishes (no ProgressId; local-only repeatable currency errands) ---
        new(ProgressId.None, "Courier Delivery Bonebottom", QuestKind.Wish, QuestSyncPolicy.ExcludedRepeatable),
        new(ProgressId.None, "Courier Delivery Dustpens Slave", QuestKind.Wish, QuestSyncPolicy.ExcludedRepeatable),
        new(ProgressId.None, "Courier Delivery Fixer", QuestKind.Wish, QuestSyncPolicy.ExcludedRepeatable),
        new(ProgressId.None, "Courier Delivery Fleatopia", QuestKind.Wish, QuestSyncPolicy.ExcludedRepeatable),
        new(ProgressId.None, "Courier Delivery Mask Maker", QuestKind.Wish, QuestSyncPolicy.ExcludedRepeatable),
        new(ProgressId.None, "Courier Delivery Pilgrims Rest", QuestKind.Wish, QuestSyncPolicy.ExcludedRepeatable),
        new(ProgressId.None, "Courier Delivery Songclave", QuestKind.Wish, QuestSyncPolicy.ExcludedRepeatable),

        // --- 7 DerivedSubQuest projections (not FullQuestBase; tracked for complete 89/89 inventory) ---
        new(ProgressId.None, "Black Thread Pt5 Heart Ant", QuestKind.Sub, QuestSyncPolicy.DerivedSubQuest),
        new(ProgressId.None, "Black Thread Pt5 Heart Coral", QuestKind.Sub, QuestSyncPolicy.DerivedSubQuest),
        new(ProgressId.None, "Black Thread Pt5 Heart Flower", QuestKind.Sub, QuestSyncPolicy.DerivedSubQuest),
        new(ProgressId.None, "Citadel Ascent Melody Architect", QuestKind.Sub, QuestSyncPolicy.DerivedSubQuest),
        new(ProgressId.None, "Citadel Ascent Melody Conductor", QuestKind.Sub, QuestSyncPolicy.DerivedSubQuest),
        new(ProgressId.None, "Citadel Ascent Melody Librarian", QuestKind.Sub, QuestSyncPolicy.DerivedSubQuest),
        new(ProgressId.None, "Citadel Ascent Melody Librarian Return", QuestKind.Sub, QuestSyncPolicy.DerivedSubQuest)
    };

    /// <summary>
    /// All 74 quests newly registered in ProgressCatalog (500..573), excluding GreatGourmandCompleted (6)
    /// which is already registered separately.
    /// </summary>
    internal static readonly QuestSource[] GenericQuests =
        AllQuests.Where(q => q.Id != ProgressId.None && q.Policy != QuestSyncPolicy.Dedicated).ToArray();

    internal static readonly QuestSource[] SettleableQuests =
        AllQuests.Where(q => q.Policy == QuestSyncPolicy.AcceptGatedSettle).ToArray();

    private static readonly Dictionary<ProgressId, QuestSource> ById =
        AllQuests.Where(q => q.Id != ProgressId.None).ToDictionary(q => q.Id);

    private static readonly Dictionary<string, QuestSource> ByName =
        AllQuests.ToDictionary(q => q.Name, StringComparer.Ordinal);

    internal static bool TryGetById(ProgressId id, out QuestSource source) => ById.TryGetValue(id, out source);
    internal static bool TryGetByName(string name, out QuestSource source) => ByName.TryGetValue(name, out source);
}
