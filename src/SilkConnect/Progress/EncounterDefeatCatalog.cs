using System;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Progress;

internal enum EncounterDefeatGuard
{
    None,
    RequireNeedolin,
    RequireParry,
    RequireBellBeastFastTravel,
    GuardTrobbioStartAct3,
    GuardSongGolemStartAct3,
    GuardPlinneyStartAct3
}

internal readonly struct EncounterDefeatSource
{
    internal ProgressId Id { get; }
    internal string? PlayerDataBool { get; }
    internal string? PersistentScene { get; }
    internal string? PersistentId { get; }
    internal string[] Scenes { get; }
    internal string[] CompanionTrueFlags { get; }
    internal string[] CompanionFalseFlags { get; }
    internal bool RequiresBlackThreadWorld { get; }
    internal EncounterDefeatGuard Guard { get; }

    internal EncounterDefeatSource(
        ProgressId id,
        string? playerDataBool,
        string[] scenes,
        string? persistentScene = null,
        string? persistentId = null,
        string[]? companionTrueFlags = null,
        string[]? companionFalseFlags = null,
        bool requiresBlackThreadWorld = false,
        EncounterDefeatGuard guard = EncounterDefeatGuard.None)
    {
        Id = id;
        PlayerDataBool = playerDataBool;
        PersistentScene = persistentScene;
        PersistentId = persistentId;
        Scenes = scenes;
        CompanionTrueFlags = companionTrueFlags ?? Array.Empty<string>();
        CompanionFalseFlags = companionFalseFlags ?? Array.Empty<string>();
        RequiresBlackThreadWorld = requiresBlackThreadWorld;
        Guard = guard;
    }

    internal bool HasPlayerDataBool => !string.IsNullOrEmpty(PlayerDataBool);
    internal bool HasPersistentBool => !string.IsNullOrEmpty(PersistentScene) && !string.IsNullOrEmpty(PersistentId);

    internal bool BlocksScene(string scene)
    {
        if (string.IsNullOrEmpty(scene)) return false;
        foreach (string blocked in Scenes)
            if (string.Equals(blocked, scene, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal IEnumerable<string> AllWrittenPlayerDataFlags()
    {
        if (PlayerDataBool != null) yield return PlayerDataBool;
        foreach (string flag in CompanionTrueFlags) yield return flag;
        foreach (string flag in CompanionFalseFlags) yield return flag;
    }
}

internal readonly struct EncounterDefeatSnapshot
{
    internal bool HasPrimaryClaim { get; }
    internal bool BlackThreadWorld { get; }
    internal bool HasNeedolin { get; }
    internal bool HasParry { get; }
    internal bool HasBrolly { get; }
    internal bool UnlockedFastTravel { get; }
    internal bool PinsmithMetBelltown { get; }
    internal bool HasTrobbioReward { get; }
    internal string CurrentScene { get; }

    internal EncounterDefeatSnapshot(
        bool hasPrimaryClaim,
        bool blackThreadWorld,
        bool hasNeedolin,
        bool hasParry,
        bool hasBrolly,
        bool unlockedFastTravel,
        bool pinsmithMetBelltown,
        bool hasTrobbioReward,
        string currentScene)
    {
        HasPrimaryClaim = hasPrimaryClaim;
        BlackThreadWorld = blackThreadWorld;
        HasNeedolin = hasNeedolin;
        HasParry = hasParry;
        HasBrolly = hasBrolly;
        UnlockedFastTravel = unlockedFastTravel;
        PinsmithMetBelltown = pinsmithMetBelltown;
        HasTrobbioReward = hasTrobbioReward;
        CurrentScene = currentScene ?? string.Empty;
    }
}

/// <summary>
/// Declarative catalog of Boss and BattleScene (arena/gauntlet) defeat states verified against
/// Silksong 1.1.33404 (Steam build 27374781). Excludes Act 3 memory hearts/arenas, endings,
/// Slab_16 cloakless capture, Bell Eater (UnlockedFastTravelTeleport), Steel Soul, and quest/extractor counters.
/// </summary>
internal static class EncounterDefeatCatalog
{
    internal static readonly EncounterDefeatSource[] All =
    {
        // --- Tier 1: Direct safe Bosses (700..729) ---
        new(ProgressId.BossMossMother, "defeatedMossMother", new[] { "Tut_03" },
            persistentScene: "Tut_03", persistentId: "Battle Scene"),
        new(ProgressId.BossTwinMossMothers, null, new[] { "Weave_03" },
            persistentScene: "Weave_03", persistentId: "Boss Scene"),
        new(ProgressId.BossLaceGrotto, "defeatedLace1", new[] { "Bone_East_12" }),
        new(ProgressId.BossSkullKing, "skullKingDefeated", new[] { "Bone_15" }),
        new(ProgressId.BossMoorwing, "defeatedVampireGnatBoss", new[] { "Greymoor_05", "Greymoor_05_boss", "Greymoor_08", "Greymoor_08_boss" }),
        new(ProgressId.BossSplinterQueen, "defeatedSplinterQueen", new[] { "Shellwood_18" }),
        new(ProgressId.BossSavageBeastfly, "defeatedBoneFlyerGiant", new[] { "Ant_19" }),
        new(ProgressId.BossSavageBeastflyRematch, "defeatedBoneFlyerGiantGolemScene", new[] { "Bone_East_08", "Bone_East_08_boss_beastfly" }),
        new(ProgressId.BossAntTrapper, "defeatedAntTrapper", new[] { "Bone_East_18b" }),
        new(ProgressId.BossDockForemen, "defeatedDockForemen", new[] { "Dock_09" }),
        new(ProgressId.BossPhantom, "defeatedPhantom", new[] { "Organ_01" },
            guard: EncounterDefeatGuard.RequireParry),
        new(ProgressId.BossCoralDrillers, "defeatedCoralDrillers", new[] { "Coral_11" }),
        new(ProgressId.BossCoralDrillerSolo, "defeatedCoralDrillerSolo", new[] { "Coral_27" }),
        new(ProgressId.BossVoltvyrm, "defeatedZapCoreEnemy", new[] { "Coral_29" }),
        new(ProgressId.BossGreyWarrior, "defeatedGreyWarrior", new[] { "Coral_39" }),
        new(ProgressId.BossLostGarmond, "garmondBlackThreadDefeated", new[] { "Coral_33" },
            requiresBlackThreadWorld: true),
        new(ProgressId.BossTrobbio, "defeatedTrobbio", new[] { "Library_13" },
            guard: EncounterDefeatGuard.GuardTrobbioStartAct3),
        new(ProgressId.BossTormentedTrobbio, "defeatedTormentedTrobbio", new[] { "Library_13" },
            requiresBlackThreadWorld: true),
        new(ProgressId.BossSwampShaman, "DefeatedSwampShaman", new[] { "Shadow_18" }),
        new(ProgressId.BossRoachkeeperChef, "defeatedRoachkeeperChef", new[] { "Dust_Chef" }),
        new(ProgressId.BossBroodmother, "defeatedBroodMother", new[] { "Slab_16b" }),
        new(ProgressId.BossCrawfather, "defeatedCrowCourt", new[] { "Room_CrowCourt_02" }),
        new(ProgressId.BossSecondSentinel, "defeatedSongChevalierBoss", new[] { "Hang_07", "Hang_17b" }),
        new(ProgressId.BossWispPyreEffigy, "defeatedWispPyreEffigy", new[] { "Belltown_08" }),
        new(ProgressId.BossSeth, "defeatedSeth", new[] { "Shellwood_22" },
            requiresBlackThreadWorld: true),
        new(ProgressId.BossRoofCrab, "roofCrabDefeated", new[] { "Crawl_04" }),
        new(ProgressId.BossBlueAngel, "defeatedBlueAngel", new[] { "Bay_Cave_10" }),
        new(ProgressId.BossKelpPirateCrew, "defeatedKelpPirateCrew", new[] { "Bay_Cave_11" }),
        new(ProgressId.BossBayFort08KelpPirate, "bayFort08_battleCompleted", new[] { "Bay_Fort_08" }),
        new(ProgressId.BossBayGull, "defeatedBayGull", new[] { "Bay_Island_Pillars" }),

        // --- Tier 2: Guarded roadblock story / world-state Bosses (730..737) ---
        new(ProgressId.BossCogworkDancers, "defeatedCogworkDancers", new[] { "Cog_Dancers", "Cog_Dancers_boss" }),
        new(ProgressId.BossWidow, "spinnerDefeated", new[] { "Belltown_Shrine", "Belltown" },
            guard: EncounterDefeatGuard.RequireNeedolin),
        new(ProgressId.BossBellBeast, "defeatedBellBeast", new[] { "Bone_05", "Bone_05_boss", "Bone_05_bellway" },
            companionTrueFlags: new[] { "bonebottomQuestBoardFixed", "UnlockedFastTravel" },
            guard: EncounterDefeatGuard.RequireBellBeastFastTravel),
        new(ProgressId.BossSongGolem, "defeatedSongGolem", new[] { "Bone_East_08", "Bone_East_08_boss_golem" },
            guard: EncounterDefeatGuard.GuardSongGolemStartAct3),
        new(ProgressId.BossWardConductor, "wardBossDefeated", new[] { "Ward_02", "Ward_02_boss" }),
        new(ProgressId.BossLaceTower, "defeatedLaceTower", new[] { "Song_Tower_01" }),
        new(ProgressId.BossBayTownAssault, "defeatedBayTownAssault", new[] { "Bay_01", "Bay_01_boss" },
            companionFalseFlags: new[] { "BayTownAssaultIsActive" }),
        new(ProgressId.BossBonetownSkullKing, "skullKingKilled", new[] { "Bonetown", "Bonetown_boss" }),

        // --- Standalone PlayerData-bool BattleScene arenas (740..754) ---
        new(ProgressId.ArenaAnt04, "ant04_battleCompleted", new[] { "Ant_04_mid" }),
        new(ProgressId.ArenaAnt21Init, "ant21_InitBattleCompleted", new[] { "Ant_21" }),
        new(ProgressId.ArenaBayFort04, "Bay_Fort_04_completedBattle", new[] { "Bay_Fort_04" }),
        new(ProgressId.ArenaBayCrashedAirship, "bayCrashedAirshipBattleCompleted", new[] { "Bay_Island_Test" }),
        new(ProgressId.ArenaCog10Abyss, "completedCog10_abyssBattle", new[] { "Cog_10_Destroyed" },
            requiresBlackThreadWorld: true),
        new(ProgressId.ArenaDust03, "dust03_battleCompleted", new[] { "Dust_03" }),
        new(ProgressId.ArenaDust11SilkFarm, "silkFarmBattle1_complete", new[] { "Dust_11" }),
        new(ProgressId.ArenaDust11AbyssCores, "silkFarmAbyssCoresCleared", new[] { "Dust_11" },
            requiresBlackThreadWorld: true),
        new(ProgressId.ArenaGreymoor04, "greymoor_04_battleCompleted", new[] { "Greymoor_04" }),
        new(ProgressId.ArenaHang04Forum, "hang04Battle", new[] { "Hang_04", "Hang_04_boss" }),
        new(ProgressId.ArenaLibrary02Entry, "completedLibraryEntryBattle", new[] { "Library_02" }),
        new(ProgressId.ArenaLibrary02Acolyte, "completedLibraryAcolyteBattle", new[] { "Library_02" }),
        new(ProgressId.ArenaShellgravePlinney, "savedPlinney", new[] { "Shellgrave" },
            guard: EncounterDefeatGuard.GuardPlinneyStartAct3),
        new(ProgressId.ArenaSong04, "song_04_battleCompleted", new[] { "Song_04" }),
        new(ProgressId.ArenaUnder07, "under07_battleCompleted", new[] { "Under_07" }),

        // --- Standalone PersistentBoolItem BattleScene arenas (760..785) ---
        new(ProgressId.ArenaAnt02, null, new[] { "Ant_02" },
            persistentScene: "Ant_02", persistentId: "Battle Scene"),
        new(ProgressId.ArenaAnt04BlackThread, null, new[] { "Ant_04_mid" },
            persistentScene: "Ant_04_mid", persistentId: "Battle Scene Black Thread",
            requiresBlackThreadWorld: true),
        new(ProgressId.ArenaAnt05b, null, new[] { "Ant_05b" },
            persistentScene: "Ant_05b", persistentId: "Battle Scene"),
        new(ProgressId.ArenaAnt21Extra, null, new[] { "Ant_21" },
            persistentScene: "Ant_21", persistentId: "Battle Scene Extra"),
        new(ProgressId.ArenaArborium07, null, new[] { "Arborium_07" },
            persistentScene: "Arborium_07", persistentId: "Battle Scene"),
        new(ProgressId.ArenaBayShip06, null, new[] { "Bay_Ship_06" },
            persistentScene: "Bay_Ship_06", persistentId: "Battle Scene"),
        new(ProgressId.ArenaBayShip08, null, new[] { "Bay_Ship_08" },
            persistentScene: "Bay_Ship_08", persistentId: "Battle Scene"),
        new(ProgressId.ArenaBone01, null, new[] { "Bone_01" },
            persistentScene: "Bone_01", persistentId: "Battle Scene"),
        new(ProgressId.ArenaBoneEast25, null, new[] { "Bone_East_25" },
            persistentScene: "Bone_East_25", persistentId: "Battle Scene"),
        new(ProgressId.ArenaChapelWanderer, null, new[] { "Chapel_Wanderer" },
            persistentScene: "Chapel_Wanderer", persistentId: "Battle Scene"),
        new(ProgressId.ArenaCog05, null, new[] { "Cog_05" },
            persistentScene: "Cog_05", persistentId: "Battle Scene"),
        new(ProgressId.ArenaCog07, null, new[] { "Cog_07" },
            persistentScene: "Cog_07", persistentId: "Battle Scene"),
        new(ProgressId.ArenaDock03c, null, new[] { "Dock_03c" },
            persistentScene: "Dock_03c", persistentId: "Battle Scene"),
        new(ProgressId.ArenaDock08, null, new[] { "Dock_08" },
            persistentScene: "Dock_08", persistentId: "Battle Scene"),
        new(ProgressId.ArenaGreymoor04BlackThread, null, new[] { "Greymoor_04" },
            persistentScene: "Greymoor_04", persistentId: "Black Thread Battle Scene",
            requiresBlackThreadWorld: true),
        new(ProgressId.ArenaGreymoor20c, null, new[] { "Greymoor_20c" },
            persistentScene: "Greymoor_20c", persistentId: "Battle Scene"),
        new(ProgressId.ArenaHang04Act3, null, new[] { "Hang_04" },
            persistentScene: "Hang_04", persistentId: "Battle Scene Act3",
            requiresBlackThreadWorld: true),
        new(ProgressId.ArenaRoomCrowCourt, null, new[] { "Room_CrowCourt" },
            persistentScene: "Room_CrowCourt", persistentId: "Battle Scene"),
        new(ProgressId.ArenaRoomForge, null, new[] { "Room_Forge" },
            persistentScene: "Room_Forge", persistentId: "Battle Scene"),
        new(ProgressId.ArenaShellwood01b, null, new[] { "Shellwood_01b" },
            persistentScene: "Shellwood_01b", persistentId: "Battle Scene"),
        new(ProgressId.ArenaSlab23, null, new[] { "Slab_23" },
            persistentScene: "Slab_23", persistentId: "Battle Scene",
            companionTrueFlags: new[] { "visitedUpperSlab" }),
        new(ProgressId.ArenaUnder07c, null, new[] { "Under_07c" },
            persistentScene: "Under_07c", persistentId: "Battle Scene"),
        new(ProgressId.ArenaUnder10, null, new[] { "Under_10" },
            persistentScene: "Under_10", persistentId: "Battle Scene"),
        new(ProgressId.ArenaUnder18, null, new[] { "Under_18" },
            persistentScene: "Under_18", persistentId: "Battle Scene"),
        new(ProgressId.ArenaBayRaft, null, new[] { "Bay_Raft" },
            persistentScene: "Bay_Raft", persistentId: "Battle Scene"),
        new(ProgressId.ArenaBone18, null, new[] { "Bone_18" },
            persistentScene: "Bone_18", persistentId: "Battle Scene"),

        // --- Standalone external-FSM-flag arena (790) ---
        new(ProgressId.ArenaLavaChallenge, "completedLavaChallenge", new[] { "Bone_East_LavaChallenge" })
    };

    private static readonly Dictionary<ProgressId, EncounterDefeatSource> ById =
        All.ToDictionary(source => source.Id);

    /// <summary>
    /// Returns true for every Boss/arena defeat ProgressId governed by the SyncEncounterDefeats
    /// Host Room Rule, including LastJudgeGate.
    /// </summary>
    internal static bool IsEncounterDefeat(ProgressId id) =>
        id == ProgressId.LastJudgeGate || ById.ContainsKey(id);

    internal static bool TryGetById(ProgressId id, out EncounterDefeatSource source) =>
        ById.TryGetValue(id, out source);

    internal static bool CanOffer(EncounterDefeatSource source, EncounterDefeatSnapshot snapshot)
    {
        if (!snapshot.HasPrimaryClaim) return false;
        if (source.RequiresBlackThreadWorld && !snapshot.BlackThreadWorld) return false;
        return source.Guard switch
        {
            EncounterDefeatGuard.RequireNeedolin => snapshot.HasNeedolin,
            EncounterDefeatGuard.RequireParry => snapshot.HasParry,
            EncounterDefeatGuard.RequireBellBeastFastTravel => snapshot.UnlockedFastTravel,
            EncounterDefeatGuard.GuardTrobbioStartAct3 => !snapshot.BlackThreadWorld || snapshot.HasTrobbioReward,
            EncounterDefeatGuard.GuardSongGolemStartAct3 => !snapshot.BlackThreadWorld || snapshot.HasBrolly,
            EncounterDefeatGuard.GuardPlinneyStartAct3 => !snapshot.BlackThreadWorld || snapshot.PinsmithMetBelltown,
            _ => true
        };
    }

    internal static bool CanApply(EncounterDefeatSource source, EncounterDefeatSnapshot snapshot, out bool longTermDefer)
    {
        longTermDefer = false;
        if (source.RequiresBlackThreadWorld && !snapshot.BlackThreadWorld)
        {
            longTermDefer = true;
            return false;
        }
        if (source.BlocksScene(snapshot.CurrentScene)) return false;
        return source.Guard switch
        {
            EncounterDefeatGuard.RequireNeedolin => snapshot.HasNeedolin,
            EncounterDefeatGuard.RequireParry => snapshot.HasParry,
            _ => true
        };
    }
}
