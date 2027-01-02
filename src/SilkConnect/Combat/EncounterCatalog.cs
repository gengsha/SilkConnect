using System;
using System.Linq;

namespace SilkConnect.Combat;

internal sealed class EncounterEntryAlert
{
    internal readonly byte Wave;
    internal readonly string Enemy, RangeObject;
    internal readonly string? AlternateEnemy, WakeEvent;
    internal readonly bool ControllerOwnsRange;

    internal EncounterEntryAlert(byte wave, string enemy, string rangeObject = "", bool controllerOwnsRange = false,
        string? wakeEvent = null, string? alternateEnemy = null)
    {
        Wave = wave;
        Enemy = enemy;
        RangeObject = rangeObject;
        ControllerOwnsRange = controllerOwnsRange;
        WakeEvent = wakeEvent;
        AlternateEnemy = alternateEnemy;
    }

    internal bool IsEntryActor(byte wave, string name) => Wave == wave && (name == Enemy || name == AlternateEnemy);
}

internal sealed class EncounterDefinition
{
    internal const int MaxEnemies = 64;
    // Act 3 BlackThreadState.SetupThreaded multiplies enemy HP by 2.0 (default)
    // or customHPMultiplier (up to 4.0 across authored non-memory gauntlets).
    internal const int BlackThreadMaxHpMultiplier = 4;
    private static readonly System.Collections.Generic.HashSet<string> BlackThreadScenes = new(StringComparer.Ordinal)
    {
        "Ant_04_mid", "Ant_05b", "Ant_21", "Arborium_07", "Arborium_11",
        "Bone_01", "Bone_18", "Bone_East_25", "Bone_East_LavaChallenge", "Chapel_Wanderer",
        "Cog_05", "Cog_10_Destroyed", "Dock_03c", "Dock_08", "Dust_03", "Dust_11", "Dust_Chef",
        "Greymoor_04", "Greymoor_20c", "Hang_04", "Library_02", "Room_CrowCourt", "Room_Forge",
        "Shellgrave", "Shellwood_01b", "Slab_16", "Slab_16b", "Slab_23", "Song_04", "Song_07",
        "Under_07", "Under_10", "Under_18", "Weave_03"
    };
    internal readonly ushort Id;
    internal readonly string Scene, SimulationScene, ControllerPath, CompletionFlag;
    internal readonly bool NestedWaveActors, RequiresNativeEnd;
    internal readonly string? WakeObject;
    internal readonly EncounterEntryAlert? EntryAlert;
    internal readonly int GateCount;
    private readonly byte[] survivorLimits;
    private readonly (byte Wave, string Name, int Hp)[] enemies;
    private readonly string[]? enemyPaths;
    internal readonly bool ScannedLayout;
    internal readonly NativeBossDefinition? NativeBoss;
    internal int WaveCount => survivorLimits.Length;
    internal int EnemyCount => enemies.Length;

    internal EncounterDefinition(ushort id, string scene, string controllerPath, string completionFlag,
        string? wakeObject, int gateCount, byte[] survivorLimits, (byte Wave, string Name, int Hp)[] enemies,
        EncounterEntryAlert? entryAlert = null, string[]? enemyPaths = null, bool scannedLayout = false,
        NativeBossDefinition? nativeBoss = null, string? simulationScene = null,
        bool nestedWaveActors = false, bool requiresNativeEnd = false)
    {
        if (id == 0 || survivorLimits.Length is < 1 or > byte.MaxValue || survivorLimits[^1] != 0 ||
            enemies.Length is < 1 or > MaxEnemies || enemies.Any(enemy => enemy.Wave == 0 || enemy.Wave > survivorLimits.Length || enemy.Hp <= 0) ||
            enemyPaths == null && enemies.GroupBy(enemy => (enemy.Wave, enemy.Name)).Any(group => group.Count() != 1) ||
            entryAlert is { } alert && (!enemies.Any(enemy => enemy.Wave == alert.Wave && enemy.Name == alert.Enemy) ||
                alert.AlternateEnemy != null && !enemies.Any(enemy => enemy.Wave == alert.Wave && enemy.Name == alert.AlternateEnemy)))
            throw new ArgumentException("Invalid encounter definition.");
        Id = id;
        Scene = scene;
        SimulationScene = simulationScene ?? scene;
        NestedWaveActors = nestedWaveActors;
        RequiresNativeEnd = requiresNativeEnd;
        ControllerPath = controllerPath;
        CompletionFlag = completionFlag;
        WakeObject = wakeObject;
        EntryAlert = entryAlert;
        this.enemyPaths = enemyPaths;
        ScannedLayout = scannedLayout;
        NativeBoss = nativeBoss;
        if (enemyPaths != null && (enemyPaths.Length != enemies.Length || enemyPaths.Distinct(StringComparer.Ordinal).Count() != enemies.Length))
            throw new ArgumentException("Invalid enemy paths.");
        GateCount = gateCount;
        this.survivorLimits = (byte[])survivorLimits.Clone();
        this.enemies = ((byte Wave, string Name, int Hp)[])enemies.Clone();
    }

    internal (byte Wave, string Name, int Hp) Enemy(int index) => enemies[index];
    internal bool SupportsBlackThread => NativeBoss == null && BlackThreadScenes.Contains(Scene);
    internal int MaxEnemyHp(int index)
    {
        int baseHp = enemies[index].Hp;
        if (!SupportsBlackThread) return baseHp;
        long scaled = (long)baseHp * BlackThreadMaxHpMultiplier;
        return scaled > int.MaxValue ? int.MaxValue : (int)scaled;
    }
    internal string? EnemyPath(int index) => enemyPaths?[index];
    // Only the current visitors share these non-persistent memory waves, even during settlement.
    internal bool ResetWhenEmpty => CompletionFlag.Length == 0 && Scene is "Memory_Coral_Tower" or "Memory_Ant_Queen";

    // Chamber 4 opens the roof instead of sending BG OPEN to its entrance.
    // Its BG Control therefore stays in Close 2, unlike the first three rooms.
    internal bool HasRoofExit => Scene == "Memory_Coral_Tower" && Id == 135;
    internal bool IsSealedEntrance(string? fsm, bool stayClosed, string? state, bool roofOpen = false) =>
        Scene == "Memory_Coral_Tower" && fsm == "BG Control" && stayClosed &&
        (HasRoofExit ? roofOpen && state is "Close 2" or "Stay Closed" : state == "Stay Closed");

    // The native big jellyfish prewarms five swimmers inside its corpse. They are
    // not wave slots. Never discount a catalogued actor or an unrelated nested enemy.
    internal bool IsPreloadedSwimmer(int wave, string path)
    {
        const string branch = "/Corpse Coral Big Jellyfish(Clone)[0]/Jellyfish[0]/Coral Swimmer Small";
        int start = path.IndexOf(branch, StringComparison.Ordinal);
        if (start <= 0 || Scene != "Memory_Coral_Tower" || enemyPaths == null || Array.IndexOf(enemyPaths, path) >= 0) return false;
        string suffix = path.Substring(start + branch.Length);
        if (suffix is not ("[0]" or " (1)[0]" or " (2)[0]" or " (3)[0]" or " (5)[0]")) return false;
        int parent = Array.IndexOf(enemyPaths, path.Substring(0, start));
        return parent >= 0 && enemies[parent].Wave == wave && enemies[parent].Name.StartsWith("Coral Big Jellyfish", StringComparison.Ordinal);
    }

    internal int RemainingToAdvance(int wave) => survivorLimits[wave - 1];

    // These are alternative wave sets for one physical arena, not interchangeable clears.
    internal ushort OtherWorldId => (Scene, Id) switch
    {
        ("Greymoor_04", 126) => 127, ("Greymoor_04", 127) => 126,
        ("Ant_04_mid", 101) => 102, ("Ant_04_mid", 102) => 101,
        _ => 0
    };

    internal EncounterDefinition? WavesUnder(EncounterDefinition local)
    {
        if (OtherWorldId == 0 || OtherWorldId != local.Id || local.OtherWorldId != Id || Scene != local.Scene ||
            !ScannedLayout || !local.ScannedLayout || enemyPaths == null ||
            enemyPaths.Any(path => !path.StartsWith(ControllerPath + "/Wave ", StringComparison.Ordinal))) return null;
        return new EncounterDefinition(Id, Scene, local.ControllerPath, local.CompletionFlag, local.WakeObject, local.GateCount,
            survivorLimits, enemies, enemyPaths: enemyPaths.Select(path => local.ControllerPath + path.Substring(ControllerPath.Length)).ToArray(),
            scannedLayout: true);
    }

    // Only the two Bone_18 layouts share a native clear, trigger and ordered wave slots.
    // Never infer equivalence from similar enemy names in unrelated encounters.
    internal EncounterDefinition? PilgrimThreadVariant(EncounterDefinition threaded)
    {
        if (Scene != "Bone_18" || threaded.Scene != Scene || Id != 111 || threaded.Id != 110 ||
            !ScannedLayout || !threaded.ScannedLayout || CompletionFlag != "" || threaded.CompletionFlag != "" ||
            WakeObject != threaded.WakeObject || GateCount != threaded.GateCount ||
            !enemies.SequenceEqual(threaded.enemies) || !survivorLimits.SequenceEqual(threaded.survivorLimits))
            return null;
        return new EncounterDefinition(Id, Scene, threaded.ControllerPath, CompletionFlag, WakeObject, GateCount,
            survivorLimits, enemies, enemyPaths: threaded.enemyPaths, scannedLayout: true);
    }
}

internal static partial class EncounterCatalog
{
    // Controller and enemy IDs are stable within the wire protocol. Enemy IDs are 1-based catalogue slots.
    internal static readonly EncounterDefinition Song04 = new(1, "Song_04",
        "Black Thread States[0]/Normal World[0]/Scene States[0]/Battle Scene[0]", "song_04_battleCompleted", "Wake Scene", 2,
        new byte[] { 0, 0, 0, 1, 0 }, new (byte, string, int)[]
        {
            (1, "Song Reed", 55), (1, "Song Pilgrim 03", 55),
            (2, "Pilgrim 01 Song (1)", 30), (2, "Pilgrim 04 Song", 30), (2, "Song Handmaiden", 48),
            (3, "Song Pilgrim 03", 55), (3, "Pilgrim 03 Song", 35),
            (4, "Song Reed", 55), (4, "Song Reed (1)", 55), (5, "Song Handmaiden", 48)
        });

    internal static readonly EncounterDefinition Wanderer = new(2, "Chapel_Wanderer", "Battle Scene[0]", "", null, 2,
        new byte[] { 0, 0, 0, 0 }, new (byte, string, int)[]
        {
            (1, "Pilgrim Fly", 20), (1, "Pilgrim 01", 20), (1, "Pilgrim 03", 20),
            (2, "Pilgrim Fly", 20), (2, "Pilgrim 02", 30),
            (3, "Pilgrim 04", 20), (3, "Pilgrim StaffWielder", 30),
            (4, "Pilgrim 02", 30), (4, "Pilgrim 04", 20), (4, "Pilgrim Fly", 20)
        });

    internal static readonly EncounterDefinition LibraryEntry = new(3, "Library_02",
        "GameObject[0]/Battle Scene Control[0]/Battle Scene[0]", "completedLibraryEntryBattle", "Door Closer", 2,
        new byte[] { 0, 0, 0, 0, 0 }, new (byte, string, int)[]
        {
            (1, "Song Pilgrim 03", 55), (1, "Pilgrim 04 Song", 30), (1, "Pilgrim 02 Song", 45),
            (2, "Pilgrim Stomper Song (1)", 45), (2, "Pilgrim 01 Song", 30), (2, "Pilgrim 02 Song", 45),
            (3, "Song Reed", 55), (3, "Pilgrim 03 Song", 35), (3, "Pilgrim 04 Song", 30),
            (4, "Song Pilgrim 03 (1)", 55), (4, "Pilgrim 01 Song", 30), (4, "Pilgrim 04 Song", 30),
            (4, "Pilgrim 03 Song", 35), (5, "Scholar", 70)
        }, new EncounterEntryAlert(5, "Scholar", "Battle Start Range"));

    internal static readonly EncounterDefinition LibraryAcolyte = new(4, "Library_02",
        "GameObject[0]/Battle Scene Control[0]/Battle Scene Acolyte[0]", "completedLibraryAcolyteBattle", null, 2,
        new byte[] { 3, 3, 3, 3, 0, 0 }, new (byte, string, int)[]
        {
            // The singer is a native stage prop without HealthManager. Its FSM handles BATTLE START.
            (1, "Song Scholar Acolyte", 40), (1, "Song Scholar Acolyte (1)", 40),
            (1, "Song Scholar Acolyte (2)", 40), (1, "Song Scholar Acolyte (3)", 40),
            (2, "Song Scholar Acolyte", 40), (3, "Song Scholar Acolyte", 40),
            (4, "Song Scholar Acolyte", 40), (5, "Song Scholar Acolyte", 40),
            (6, "Scholar", 70), (6, "Scholar (1)", 70)
        });

    // DLC encounter, driven by the Inspect Region under the final-wave actor.
    internal const ushort KelpPirateCrewId = 153;
    internal const string KelpPirateCrewScene = "Bay_Cave_11";
    internal const string KelpPirateCrewBossPath = "Battle Scene[0]/Wave Final[0]/Bay Pirate Hulk Kelp Variant[0]";
    internal const string KelpPirateCrewEncountered = "encounteredKelpPirateCrew";
    internal const string KelpPirateCrewInspect = "Wave Final/Bay Pirate Hulk Kelp Variant/Inspect Region";
    private static readonly EncounterDefinition KelpPirateCrew = new(KelpPirateCrewId, KelpPirateCrewScene,
        "Battle Scene[0]", "defeatedKelpPirateCrew", null, 1, new byte[] { 0, 2, 0, 0 }, new (byte, string, int)[]
        {
            (1, "Bay Pirate Hookshot Kelp Variant", 85), (1, "Bay Pirate Cannon Kelp Variant", 60),
            (1, "Bay Pirate Hook Fly Kelp Variant (1)", 50), (2, "Bay Pirate Crab Kelp Variant", 100),
            (2, "Bay Pirate Hook Fly Kelp Variant", 50), (3, "Bay Pirate Cannon Kelp Variant", 60),
            (4, "Bay Pirate Hulk Kelp Variant", 1100)
        }, scannedLayout: true);

    internal static readonly EncounterDefinition[] Definitions = new[] { Song04, Wanderer, LibraryEntry, LibraryAcolyte, KelpPirateCrew }
        .Concat(ScannedDefinitions()).Concat(BayDefinitions()).Concat(NativeBossCatalog.Definitions.Select(profile => profile.Encounter)).ToArray();
    private static readonly System.Collections.Generic.Dictionary<string, EncounterDefinition[]> scenes = Definitions
        .GroupBy(definition => definition.Scene, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

    // Keep the scanned catalogue intact for native path lookups. The server and both worlds
    // use 111 on the wire, but only bind actors under the local world's authored root.
    private static readonly (EncounterDefinition[] Normal, EncounterDefinition[] Thread) Pilgrims = PilgrimLayouts();

    private static (EncounterDefinition[], EncounterDefinition[]) PilgrimLayouts()
    {
        var native = ForScene("Bone_18");
        if (native.Length == 2 && native.FirstOrDefault(d => d.Id == 111) is { } normal &&
            native.FirstOrDefault(d => d.Id == 110) is { } threaded && normal.PilgrimThreadVariant(threaded) is { } variant)
            return (new[] { normal }, new[] { variant });
        return (native, native);
    }

    internal static EncounterDefinition[] ForVisit(string scene, bool blackThreadWorld = false) =>
        scene == "Bone_18" ? (blackThreadWorld ? Pilgrims.Thread : Pilgrims.Normal) : ForScene(scene);

    internal static EncounterDefinition[] ForScene(string scene) =>
        scenes.TryGetValue(scene, out var result) ? result : Array.Empty<EncounterDefinition>();
}
