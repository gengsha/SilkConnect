using System.Collections.Generic;

namespace SilkConnect.Combat;

internal static partial class EncounterCatalog
{
    internal const ushort FortHulkId = 155, ArmadaAId = 161, ArmadaBId = 162, TownAssaultId = 163;
    internal const string TownAssaultScene = "Bay_01", TownAssaultSimulationScene = "Bay_01_boss";
    internal const string TownAssaultBossPath = "Battle Scene[0]/Wave 4[0]/Bay Pirate Boss[0]";

    internal const string FortHulkScene = "Bay_Fort_08", ArmadaScene = "Bay_Armada";
    internal const string FortHulkPath = "Battle Scene[0]/Wave 3[0]/Bay Pirate Hulk[0]";
    internal const string ArmadaHulkPath = "Battle Scene B[0]/Wave 2[0]/Bay Pirate Hulk[0]";
    internal const string ArmadaFreeHulkPath = "Bay Pirate Hulk[0]";

    internal static bool IsHulkEncounter(ushort id) => id is KelpPirateCrewId or FortHulkId or ArmadaBId;

    internal static bool IsHulkParticle(string scene, ushort scope, string path) =>
        (scene, scope, path) is
            (KelpPirateCrewScene, KelpPirateCrewId, KelpPirateCrewBossPath + "/Pt Run[0]" or KelpPirateCrewBossPath + "/Pt Tele Antic[0]") or
            (FortHulkScene, FortHulkId, FortHulkPath + "/Pt Run[0]") or
            (ArmadaScene, ArmadaBId, ArmadaHulkPath + "/Pt Run[0]") or
            (ArmadaScene, 0, ArmadaFreeHulkPath + "/Pt Run[0]");

    // Authored BattleScene.waves order from the 1.1.33339 scene bundles.
    private static IEnumerable<EncounterDefinition> BayDefinitions()
    {
        yield return new EncounterDefinition(154, "Bay_Fort_04", "Battle Scene[0]", "Bay_Fort_04_completedBattle", null, 2,
            new byte[] { 0, 0, 0, 0 }, new (byte, string, int)[]
            {
                (1, "Bay Pirate Hook Fly Variant", 50),
                (1, "Bay Pirate Hookshot", 85),
                (2, "Bay Pirate Cannon", 60),
                (2, "Bay Pirate Cannon", 60),
                (3, "Bay Pirate Hook Fly Variant (1)", 50),
                (3, "Bay Pirate Hookshot (1)", 85),
                (3, "Bay Pirate Hookshot", 85),
                (4, "Bay Pirate Cannon", 60),
                (4, "Bay Pirate Hook Fly Variant (1)", 50),
                (4, "Bay Pirate Hookshot", 85),
            }, enemyPaths: new string[]
            {
                "Battle Scene[0]" + "/Wave 1[0]/barnacle_hammocks__0000_1 cannon[0]/Bay Pirate Hook Fly Variant[0]",
                "Battle Scene[0]" + "/Wave 1[0]/barnacle_hammocks__0000_1 pirate[0]/Bay Pirate Hookshot[0]",
                "Battle Scene[0]" + "/Wave 2[0]/barnacle_hammocks__0000_1 cannon (1)[0]/Bay Pirate Cannon[0]",
                "Battle Scene[0]" + "/Wave 2[0]/barnacle_hammocks__0000_1 cannon (2)[0]/Bay Pirate Cannon[0]",
                "Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Hook Fly Variant (1)[0]",
                "Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Hookshot (1)[0]",
                "Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Hookshot[0]",
                "Battle Scene[0]" + "/Wave 4[0]/Bay Pirate Cannon[0]",
                "Battle Scene[0]" + "/Wave 4[0]/Bay Pirate Hook Fly Variant (1)[0]",
                "Battle Scene[0]" + "/Wave 4[0]/Bay Pirate Hookshot[0]",
            }, scannedLayout: true, nestedWaveActors: true);

        yield return new EncounterDefinition(FortHulkId, FortHulkScene, "Battle Scene[0]", "bayFort08_battleCompleted", "Active Before Battle", 1,
            new byte[] { 0, 0, 0 }, new (byte, string, int)[]
            {
                (1, "Bay Pirate Hookshot (1)", 85),
                (1, "Bay Pirate Hookshot", 85),
                (2, "Bay Pirate Cannon", 60),
                (2, "Bay Pirate Hookshot (1)", 85),
                (3, "Bay Pirate Hulk", 170),
            }, enemyPaths: new string[]
            {
                "Battle Scene[0]" + "/Wave 1[0]/Bay Pirate Hookshot (1)[0]",
                "Battle Scene[0]" + "/Wave 1[0]/Bay Pirate Hookshot[0]",
                "Battle Scene[0]" + "/Wave 2[0]/Bay Pirate Cannon[0]",
                "Battle Scene[0]" + "/Wave 2[0]/Bay Pirate Hookshot (1)[0]",
                "Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Hulk[0]",
            }, scannedLayout: true);

        yield return new EncounterDefinition(156, "Bay_Fort_12", "Bay Smeebug Scene[0]/Alive[0]/Battle Scene[0]", "", null, 2,
            new byte[] { 0, 0, 1, 0, 1, 0 }, new (byte, string, int)[]
            {
                (1, "Bay Pirate Hookshot (1)", 85),
                (1, "Bay Pirate Hookshot", 85),
                (2, "Bay Pirate Bomber", 60),
                (3, "Bay Pirate Cannon", 60),
                (3, "Bay Pirate Hook Fly Variant (1)", 50),
                (4, "Bay Pirate Bomber", 60),
                (5, "Bay Pirate Cannon (1)", 60),
                (5, "Bay Pirate Cannon", 60),
                (5, "Bay Pirate Crab", 100),
                (6, "Bay Pirate Bomber", 60),
            }, enemyPaths: new string[]
            {
                "Bay Smeebug Scene[0]/Alive[0]/Battle Scene[0]" + "/Wave 1[0]/Bay Pirate Hookshot (1)[0]",
                "Bay Smeebug Scene[0]/Alive[0]/Battle Scene[0]" + "/Wave 1[0]/Bay Pirate Hookshot[0]",
                "Bay Smeebug Scene[0]/Alive[0]/Battle Scene[0]" + "/Wave 1a[0]/Bay Pirate Bomber[0]",
                "Bay Smeebug Scene[0]/Alive[0]/Battle Scene[0]" + "/Wave 2[0]/Bay Pirate Cannon[0]",
                "Bay Smeebug Scene[0]/Alive[0]/Battle Scene[0]" + "/Wave 2[0]/Bay Pirate Hook Fly Variant (1)[0]",
                "Bay Smeebug Scene[0]/Alive[0]/Battle Scene[0]" + "/Wave 2a[0]/Bay Pirate Bomber[0]",
                "Bay Smeebug Scene[0]/Alive[0]/Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Cannon (1)[0]",
                "Bay Smeebug Scene[0]/Alive[0]/Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Cannon[0]",
                "Bay Smeebug Scene[0]/Alive[0]/Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Crab[0]",
                "Bay Smeebug Scene[0]/Alive[0]/Battle Scene[0]" + "/Wave 3a[0]/Bay Pirate Bomber[0]",
            }, scannedLayout: true);

        yield return new EncounterDefinition(157, "Bay_Island_Test", "airship states[0]/present[0]/Battle Scene[0]", "bayCrashedAirshipBattleCompleted", null, 0,
            new byte[] { 1, 1, 1, 1, 1, 1, 1, 0 }, new (byte, string, int)[]
            {
                (1, "Bay Pirate Cannon", 60),
                (1, "Bay Pirate Hook Fly Variant", 50),
                (2, "Bay Pirate Bomber", 60),
                (3, "Bay Pirate Crab", 100),
                (4, "Bay Pirate Cannon", 60),
                (5, "Bay Pirate Bomber", 60),
                (6, "Bay Pirate Crab", 100),
                (7, "Bay Pirate Hook Fly Variant (1)", 50),
                (7, "Bay Pirate Hook Fly Variant", 50),
                (8, "Bay Pirate Bomber", 60),
            }, enemyPaths: new string[]
            {
                "airship states[0]/present[0]/Battle Scene[0]" + "/Wave 1[0]/Bay Pirate Cannon[0]",
                "airship states[0]/present[0]/Battle Scene[0]" + "/Wave 1[0]/Bay Pirate Hook Fly Variant[0]",
                "airship states[0]/present[0]/Battle Scene[0]" + "/Wave 2[0]/Bay Pirate Bomber[0]",
                "airship states[0]/present[0]/Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Crab[0]",
                "airship states[0]/present[0]/Battle Scene[0]" + "/Wave 4[0]/Bay Pirate Cannon[0]",
                "airship states[0]/present[0]/Battle Scene[0]" + "/Wave 5[0]/Bay Pirate Bomber[0]",
                "airship states[0]/present[0]/Battle Scene[0]" + "/Wave 6[0]/Bay Pirate Crab[0]",
                "airship states[0]/present[0]/Battle Scene[0]" + "/Wave 7[0]/Bay Pirate Hook Fly Variant (1)[0]",
                "airship states[0]/present[0]/Battle Scene[0]" + "/Wave 7[0]/Bay Pirate Hook Fly Variant[0]",
                "airship states[0]/present[0]/Battle Scene[0]" + "/Wave 8[0]/Bay Pirate Bomber[0]",
            }, scannedLayout: true);

        yield return new EncounterDefinition(158, "Bay_Raft", "Quest Folder[0]/Battle Scene[0]", "", "Audio Boss Tension", 0,
            new byte[] { 1, 1, 1, 1, 1, 2, 0 }, new (byte, string, int)[]
            {
                (1, "Bay Fisher Tall (1)", 64),
                (1, "Bay Fisher Tall (2)", 64),
                (2, "Bay Fisher Fly", 55),
                (3, "Bay Squid", 50),
                (4, "Bay Fisher Fly", 55),
                (4, "Bay Fisher Long", 64),
                (5, "Bay Squid", 50),
                (6, "Bay Fisher Fly", 55),
                (6, "Bay Fisher Tall (1)", 64),
                (7, "Bay Fisher Long", 64),
            }, enemyPaths: new string[]
            {
                "Quest Folder[0]/Battle Scene[0]" + "/Wave 1[0]/Bay Fisher Tall (1)[0]",
                "Quest Folder[0]/Battle Scene[0]" + "/Wave 1[0]/Bay Fisher Tall (2)[0]",
                "Quest Folder[0]/Battle Scene[0]" + "/Wave 2a[0]/Bay Fisher Fly[0]",
                "Quest Folder[0]/Battle Scene[0]" + "/Wave 2b[0]/Bay Squid[0]",
                "Quest Folder[0]/Battle Scene[0]" + "/Wave 3[0]/Bay Fisher Fly[0]",
                "Quest Folder[0]/Battle Scene[0]" + "/Wave 3[0]/Bay Fisher Long[0]",
                "Quest Folder[0]/Battle Scene[0]" + "/Wave 4[0]/Bay Squid[0]",
                "Quest Folder[0]/Battle Scene[0]" + "/Wave 5[0]/Bay Fisher Fly[0]",
                "Quest Folder[0]/Battle Scene[0]" + "/Wave 5[0]/Bay Fisher Tall (1)[0]",
                "Quest Folder[0]/Battle Scene[0]" + "/Wave 6[0]/Bay Fisher Long[0]",
            }, scannedLayout: true);

        yield return new EncounterDefinition(159, "Bay_Ship_06", "Battle Scene[0]", "", "CamLock Pre", 2,
            new byte[] { 0, 1, 1, 1, 0, 0 }, new (byte, string, int)[]
            {
                (1, "Bay Pirate Cannon", 60),
                (1, "Bay Pirate Hookshot", 85),
                (2, "Bay Pirate Crab", 100),
                (2, "Bay Pirate Hook Fly Variant", 50),
                (3, "Bay Pirate Bomber", 60),
                (4, "Bay Pirate Crab", 100),
                (4, "Bay Pirate Hookshot (1)", 85),
                (5, "Bay Pirate Bomber", 60),
                (6, "Bay Pirate Cannon", 60),
                (6, "Bay Pirate Hook Fly Variant", 50),
                (6, "Bay Pirate Hookshot", 85),
            }, enemyPaths: new string[]
            {
                "Battle Scene[0]" + "/Wave 1[0]/Bay Pirate Cannon[0]",
                "Battle Scene[0]" + "/Wave 1[0]/Bay Pirate Hookshot[0]",
                "Battle Scene[0]" + "/Wave 2[0]/Bay Pirate Crab[0]",
                "Battle Scene[0]" + "/Wave 2[0]/Bay Pirate Hook Fly Variant[0]",
                "Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Bomber[0]",
                "Battle Scene[0]" + "/Wave 4[0]/Bay Pirate Crab[0]",
                "Battle Scene[0]" + "/Wave 4[0]/Bay Pirate Hookshot (1)[0]",
                "Battle Scene[0]" + "/Wave 5[0]/Bay Pirate Bomber[0]",
                "Battle Scene[0]" + "/Wave 6[0]/Bay Pirate Cannon[0]",
                "Battle Scene[0]" + "/Wave 6[0]/Bay Pirate Hook Fly Variant[0]",
                "Battle Scene[0]" + "/Wave 6[0]/Bay Pirate Hookshot[0]",
            }, scannedLayout: true);

        yield return new EncounterDefinition(160, "Bay_Ship_08", "Scene Control[0]/Initial[0]/Battle Scene[0]", "", null, 4,
            new byte[] { 1, 0, 0, 0, 1, 0 }, new (byte, string, int)[]
            {
                (1, "Bay Pirate Cannon", 60),
                (1, "Bay Pirate Hook Fly Variant", 50),
                (2, "Bay Pirate Bomber", 60),
                (3, "Bay Pirate Hook Fly Variant", 50),
                (3, "Bay Pirate Hookshot (1)", 85),
                (4, "Bay Pirate Bomber (1)", 60),
                (4, "Bay Pirate Bomber", 60),
                (5, "Bay Pirate Cannon", 60),
                (5, "Bay Pirate Crab", 100),
                (6, "Bay Pirate Bomber", 60),
            }, enemyPaths: new string[]
            {
                "Scene Control[0]/Initial[0]/Battle Scene[0]" + "/Wave 1[0]/Bay Pirate Cannon[0]",
                "Scene Control[0]/Initial[0]/Battle Scene[0]" + "/Wave 1[0]/Bay Pirate Hook Fly Variant[0]",
                "Scene Control[0]/Initial[0]/Battle Scene[0]" + "/Wave 1a[0]/Bay Pirate Bomber[0]",
                "Scene Control[0]/Initial[0]/Battle Scene[0]" + "/Wave 2[0]/Bay Pirate Hook Fly Variant[0]",
                "Scene Control[0]/Initial[0]/Battle Scene[0]" + "/Wave 2[0]/Bay Pirate Hookshot (1)[0]",
                "Scene Control[0]/Initial[0]/Battle Scene[0]" + "/Wave 2a[0]/Bay Pirate Bomber (1)[0]",
                "Scene Control[0]/Initial[0]/Battle Scene[0]" + "/Wave 2a[0]/Bay Pirate Bomber[0]",
                "Scene Control[0]/Initial[0]/Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Cannon[0]",
                "Scene Control[0]/Initial[0]/Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Crab[0]",
                "Scene Control[0]/Initial[0]/Battle Scene[0]" + "/Wave 3a[0]/Bay Pirate Bomber[0]",
            }, scannedLayout: true);

        yield return new EncounterDefinition(ArmadaAId, ArmadaScene, "Battle Scene A[0]", "", "CamLocks Pre", 0,
            new byte[] { 0 }, new (byte, string, int)[]
            {
                (1, "Bay Pirate Hook Fly Variant", 50),
                (1, "Bay Pirate Hookshot", 85),
            }, enemyPaths: new string[]
            {
                "Battle Scene A[0]" + "/Wave 1[0]/Bay Pirate Hook Fly Variant[0]",
                "Battle Scene A[0]" + "/Wave 1[0]/Bay Pirate Hookshot[0]",
            }, scannedLayout: true, requiresNativeEnd: true);

        yield return new EncounterDefinition(ArmadaBId, ArmadaScene, "Battle Scene B[0]", "", "CamLocks Pre", 0,
            new byte[] { 1, 0, 1, 0 }, new (byte, string, int)[]
            {
                (1, "Bay Pirate Hookshot (3)", 85),
                (1, "Bay Pirate Hookshot (4)", 85),
                (2, "Bay Pirate Bomber", 60),
                (3, "Bay Pirate Cannon", 60),
                (3, "Bay Pirate Hulk", 170),
                (4, "Bay Pirate Bomber", 60),
            }, enemyPaths: new string[]
            {
                "Battle Scene B[0]" + "/Wave 1[0]/Bay Pirate Hookshot (3)[0]",
                "Battle Scene B[0]" + "/Wave 1[0]/Bay Pirate Hookshot (4)[0]",
                "Battle Scene B[0]" + "/Wave 1a[0]/Bay Pirate Bomber[0]",
                "Battle Scene B[0]" + "/Wave 2[0]/Bay Pirate Cannon[0]",
                "Battle Scene B[0]" + "/Wave 2[0]/Bay Pirate Hulk[0]",
                "Battle Scene B[0]" + "/Wave 2a[0]/Bay Pirate Bomber[0]",
            }, scannedLayout: true, requiresNativeEnd: true);

        yield return new EncounterDefinition(TownAssaultId, TownAssaultScene, "Battle Scene[0]", "", null, 0,
            new byte[] { 0, 0, 0, 0 }, new (byte, string, int)[]
            {
                (1, "Bay Pirate Hook Fly Variant", 50),
                (1, "Bay Pirate Hookshot", 85),
                (2, "Bay Pirate Cannon (1)", 60),
                (2, "Bay Pirate Cannon", 60),
                (3, "Bay Pirate Cannon", 60),
                (3, "Bay Pirate Hook Fly Variant", 50),
                (4, "Bay Pirate Boss", 1600),
            }, enemyPaths: new string[]
            {
                "Battle Scene[0]" + "/Wave 1[0]/Bay Pirate Hook Fly Variant[0]",
                "Battle Scene[0]" + "/Wave 1[0]/Bay Pirate Hookshot[0]",
                "Battle Scene[0]" + "/Wave 2[0]/Bay Pirate Cannon (1)[0]",
                "Battle Scene[0]" + "/Wave 2[0]/Bay Pirate Cannon[0]",
                "Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Cannon[0]",
                "Battle Scene[0]" + "/Wave 3[0]/Bay Pirate Hook Fly Variant[0]",
                "Battle Scene[0]" + "/Wave 4[0]/Bay Pirate Boss[0]",
            }, scannedLayout: true, simulationScene: TownAssaultSimulationScene);
    }
}
