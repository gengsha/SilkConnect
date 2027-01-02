using System;
using System.Collections.Generic;

namespace SilkConnect.Combat;

internal enum LocalAftermathAction : byte
{
    None = 0,
    CradleDeathSequence = 1,
    CoralKingHeartDeath = 2,
    WardConductorSilkHeart = 3,
    FirstWeaverSpireNpc = 4,
    LostLaceSuperjump = 5,
    PhantomFinalParry = 6
}

// Pure scene/event routing rules for per-player Boss aftermath (H5) and endings.
// Keeps memory-exit events (BOSS DEFEAT, END KING SCENE) strictly local so each
// teammate finishes their own Heart Death / Bind / NPC / Superjump sequence.
internal static class BossOutcomeRules
{
    // Pure-flag Boss defeat PlayerData bools (verified in completion_mechanisms.csv).
    // Explicitly EXCLUDES all 12 H5 per-player aftermath flags so teammates never lose
    // local Silk Heart / Memory Heart / Bind / Extract sequences.
    private static readonly HashSet<string> SyncableDefeatFlags = new(StringComparer.Ordinal)
    {
        // UnlockedFastTravelTeleport belongs to each player's Bell Eater NPC sequence.
        "skullKingKilled",
        "skullKingDefeated",
        "skullKingDefeatedBlackThreaded",
        BeastflyFlag,
        "defeatedCogworkDancers",
        "defeatedVampireGnatBoss",
        CombatCatalog.BlueAngelDefeated,
        "defeatedBoneFlyerGiant",
        "defeatedWhiteCloverstag",
        "defeatedCoralDrillers",
        "defeatedCoralDrillerSolo",
        "defeatedZapCoreEnemy",
        "garmondBlackThreadDefeated",
        "defeatedGreyWarrior",
        "defeatedLastJudge",
        "defeatedDockForemen",
        "defeatedTrobbio",
        "DefeatedSwampShaman",
        "defeatedSplinterQueen",
        "defeatedSeth",
        "defeatedBroodMother",
        "defeatedMossMother",
        // Phantom awards Cross Stitch and the defeat flag together in each local UI Msg.
        "defeatedCrowCourt",
        "defeatedRoachkeeperChef",
        "defeatedSongChevalierBoss",
        "defeatedLace1",
        "defeatedAntTrapper",
        "defeatedWispPyreEffigy",
        "roofCrabDefeated"
    };

    internal static bool IsSyncableDefeatFlag(string flag) => !string.IsNullOrEmpty(flag) && SyncableDefeatFlags.Contains(flag);

    internal const string PhantomScene = "Organ_01";
    internal const string PhantomPath = "Boss Scene[0]/Phantom[0]";
    // Private aftermath cue, never broadcast as a global PlayMaker event.
    internal const string PhantomFinale = "PHANTOM FINAL BLOCK";
    internal const string BeastflyScene = "Bone_East_08";
    internal const string BeastflyAdditive = "Bone_East_08_boss_beastfly";
    internal const string BeastflyRoot = "$scene:" + BeastflyAdditive + "/Boss Scene Beastfly[0]/";
    internal const string BeastflyPath = BeastflyRoot + "Beastfly States[0]/Active[0]/Bone Flyer Giant[0]";
    internal const string BeastflyFlag = "defeatedBoneFlyerGiantGolemScene";
    internal const string TormentedPath = "Grand Stage Scene[0]/Boss Scene TormentedTrobbio[0]/Tormented Trobbio[0]";
    internal const string TormentedEndEvent = "TORMENTED BATTLE END";
    internal const string MoorwingEndEvent = "VAMPIRE GNAT END";
    internal const string BellBeastPath = "$scene:Bone_05_boss/Boss Scene[0]/Bone Beast[0]";
    internal const string SplinterQueenPath = "Boss Scene Parent[0]/Boss Scene[0]/Splinter Queen[0]";
    internal const string MoorwingPath = "$scene:Greymoor_08_boss/Vampire Gnat Scene[0]/Vampire Gnat[0]";
    internal const string CradleClearEffectsEvent = "CLEAR EFFECTS";
    internal const string FirstWeaverSpireNpcEvent = "SPIRE NPC ACTIVATE";
    internal const string FirstWeaverBattleEndEvent = "BATTLE END";
    internal const string LostLaceDefeatedEvent = "LACE DEFEATED";
    internal const string LostLaceDeathStartEvent = "LACE DEATH START";
    internal const string LostLaceDeathBoomEvent = "LACE DEATH BOOM";
    internal const string LostLaceArenaMuffleEvent = "ARENA MUFFLE";
    internal const string CoralKingSpearEndEvent = "SPEAR ANTIC END";
    internal const string CoralKingExitEvent = "END KING SCENE";

    internal static readonly string[] GeneralAftermathEvents =
    {
        "SILK HEART APPEAR",
        "WARD TRAPDOOR OPEN",
        "GATE SPIKES DESTROY",
        "GATE SPIKES REMOVE",
        "BLACK THREAD GATE OPEN",
        "BLOCKER OFF",
        "ALL EXHAUST OFF",
        "HATCH OPEN",
        "FLAMES OFF",
        "WISPS END",
        "UPDRAFTS END",
        "NPC COWER END",
        "CLEAN UP PROJECTILES",
        "GOLEM DEATH",
        "LACE FIGHT END",
        "TROBBIO KILLED",
        "BOSS DEATH",
        "BOSS DEFEATED",
        "MOORWING LEFT",
        "CHAPEL MUSIC START",
        "FANFARE BOSS DEFEAT"
    };

    private static readonly HashSet<string> GeneralAftermathSet = new(GeneralAftermathEvents, StringComparer.Ordinal);

    internal static readonly string[] ScopedAftermathEvents =
    {
        MoorwingEndEvent,
        CradleClearEffectsEvent,
        FirstWeaverSpireNpcEvent,
        FirstWeaverBattleEndEvent,
        LostLaceDefeatedEvent,
        LostLaceDeathStartEvent,
        LostLaceDeathBoomEvent,
        LostLaceArenaMuffleEvent,
        CoralKingSpearEndEvent
    };

    internal const string CoralDrillerPath = "Battle Scene[0]/Wave 1[0]/Coral Conch Driller Giant Solo[0]";
    internal const string GiantConchflyScene = "Coral_11";
    internal const string GiantConchflyFlag = "defeatedCoralDrillers";
    internal const string GiantConchflyController = "Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0]";
    internal const string GiantConchflyA = GiantConchflyController + "/Driller A[0]";
    internal const string GiantConchflyB = GiantConchflyController + "/Driller B[0]";
    internal const string GiantConchflyMournPath = GiantConchflyController + "/Coral Conch Driller Giant Mourn[0]";

    internal static bool IsGiantConchfly(string scene, string path) =>
        scene == GiantConchflyScene && (path is GiantConchflyA or GiantConchflyB);

    internal sealed class CorpsePresentation(string? companionPath = null, bool useNativePose = false,
        bool hideActor = true, bool releaseGates = true, bool playOpeningEffects = false, bool memoryVictory = false)
    {
        internal readonly string? CompanionPath = companionPath;
        internal readonly bool UseNativePose = useNativePose, HideActor = hideActor, ReleaseGates = releaseGates,
            PlayOpeningEffects = playOpeningEffects, MemoryVictory = memoryVictory;
    }

    private static readonly Dictionary<(string Scene, string Path), CorpsePresentation> LocalCorpseBosses = new()
    {
        // The corpse owns the dialogue, wish turn-in, reward and gate release.
        [("Library_13", TormentedPath)] = new(useNativePose: true, releaseGates: false, playOpeningEffects: true),
        [(BeastflyScene, BeastflyPath)] = new(useNativePose: true, releaseGates: false, playOpeningEffects: true),
        [("Bone_05", BellBeastPath)] = new(releaseGates: false, playOpeningEffects: true),
        [("Greymoor_08", MoorwingPath)] = new(releaseGates: false),
        [(CombatCatalog.BlueAngelScene, CombatCatalog.BlueAngelPath)] = new(CombatCatalog.BlueAngelBubblePath,
            useNativePose: true, releaseGates: false, playOpeningEffects: true),
        [("Shellwood_18", SplinterQueenPath)] = new(useNativePose: true, playOpeningEffects: true),
        // The encounter separately owns the timed death and gate release.
        [("Coral_27", CoralDrillerPath)] = new(useNativePose: true, hideActor: false, releaseGates: false),
        [(EncounterCatalog.KelpPirateCrewScene, EncounterCatalog.KelpPirateCrewBossPath)] =
            new(useNativePose: true, hideActor: false, releaseGates: false),
        [(EncounterCatalog.FortHulkScene, EncounterCatalog.FortHulkPath)] = new(useNativePose: true, hideActor: false, releaseGates: false),
        [(EncounterCatalog.ArmadaScene, EncounterCatalog.ArmadaHulkPath)] = new(useNativePose: true, hideActor: false, releaseGates: false),
        [(EncounterCatalog.ArmadaScene, EncounterCatalog.ArmadaFreeHulkPath)] = new(useNativePose: true, releaseGates: false),
        [(GiantConchflyScene, GiantConchflyA)] = new(useNativePose: true, hideActor: false, releaseGates: false),
        [(GiantConchflyScene, GiantConchflyB)] = new(useNativePose: true, hideActor: false, releaseGates: false),
        [("Clover_10", "Boss Scene[0]/Dancer Control[0]/Dancer A[0]")] = new("Boss Scene[0]/Dancer Control[0]/Dancer B[0]"),
        [("Shellwood_11b_memory", "Boss Scene[0]/Flower Queen Boss[0]")] = new(memoryVictory: true),
        [("Memory_Ant_Queen", "Boss Scene[0]/Hunter Queen Boss[0]")] = new(memoryVictory: true),
        [("Song_Tower_01", "Boss Scene[0]/Lace Boss2 New[0]")] = new()
    };

    internal static bool PlaysOpeningDeathEffectsWithCorpse(string scene, string path) =>
        GetCorpsePresentation(scene, path)?.PlayOpeningEffects == true;

    internal static bool TryGetLocalCorpseAftermath(string scene, string objectPath, out string? companionPath)
    {
        var presentation = GetCorpsePresentation(scene, objectPath);
        companionPath = presentation?.CompanionPath;
        return presentation != null;
    }

    internal static CorpsePresentation? GetCorpsePresentation(string scene, string objectPath)
    {
        foreach (var pair in LocalCorpseBosses)
        {
            if (string.Equals(pair.Key.Scene, scene, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(pair.Key.Path, objectPath, StringComparison.Ordinal)) return pair.Value;
        }
        return null;
    }

    internal static bool ShouldRelayAftermathEvent(string scene, string eventName)
    {
        if (string.IsNullOrEmpty(scene) || string.IsNullOrEmpty(eventName)) return false;
        if (eventName == PhantomFinale) return scene == PhantomScene;
        if (GeneralAftermathSet.Contains(eventName))
        {
            // Song_Tower_01 spawns a local Corpse Lace2/NPC per player; that local
            // NPC fires SILK HEART APPEAR once each player finishes their own dialogue.
            if (eventName == "SILK HEART APPEAR" && string.Equals(scene, "Song_Tower_01", StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }
        if (eventName == MoorwingEndEvent)
            return string.Equals(scene, "Greymoor_08", StringComparison.OrdinalIgnoreCase);
        if (eventName == CradleClearEffectsEvent)
            return string.Equals(scene, "Cradle_03", StringComparison.OrdinalIgnoreCase);
        if (eventName is FirstWeaverSpireNpcEvent or FirstWeaverBattleEndEvent)
            return string.Equals(scene, "Slab_10b", StringComparison.OrdinalIgnoreCase);
        if (eventName is LostLaceDefeatedEvent or LostLaceDeathStartEvent or LostLaceDeathBoomEvent or LostLaceArenaMuffleEvent)
            return string.Equals(scene, "Abyss_Cocoon", StringComparison.OrdinalIgnoreCase);
        if (eventName == CoralKingSpearEndEvent)
            return string.Equals(scene, "Memory_Coral_Tower", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    internal static LocalAftermathAction GetSceneAftermathAction(string scene, string eventName)
    {
        if (string.IsNullOrEmpty(scene) || string.IsNullOrEmpty(eventName)) return LocalAftermathAction.None;
        if (scene == PhantomScene && eventName == PhantomFinale) return LocalAftermathAction.PhantomFinalParry;
        if (eventName == CradleClearEffectsEvent && string.Equals(scene, "Cradle_03", StringComparison.OrdinalIgnoreCase))
            return LocalAftermathAction.CradleDeathSequence;
        if (eventName == "BOSS DEFEATED" && string.Equals(scene, "Memory_Coral_Tower", StringComparison.OrdinalIgnoreCase))
            return LocalAftermathAction.CoralKingHeartDeath;
        if (eventName == "SILK HEART APPEAR" &&
            (string.Equals(scene, "Ward_02", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(scene, "Ward_02_boss", StringComparison.OrdinalIgnoreCase)))
            return LocalAftermathAction.WardConductorSilkHeart;
        if (eventName == FirstWeaverSpireNpcEvent && string.Equals(scene, "Slab_10b", StringComparison.OrdinalIgnoreCase))
            return LocalAftermathAction.FirstWeaverSpireNpc;
        if (eventName == LostLaceDefeatedEvent && string.Equals(scene, "Abyss_Cocoon", StringComparison.OrdinalIgnoreCase))
            return LocalAftermathAction.LostLaceSuperjump;
        return LocalAftermathAction.None;
    }
}
