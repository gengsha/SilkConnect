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
    internal string? EnemyPath(int index) => enemyPaths?[index];
    internal int RemainingToAdvance(int wave) => survivorLimits[wave - 1];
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

    internal static EncounterDefinition[] ForScene(string scene) =>
        scenes.TryGetValue(scene, out var result) ? result : Array.Empty<EncounterDefinition>();
}
