using System;

namespace SilkConnect.Combat;

// Native controller boundaries from delivered scan 05/20261130T160429Z-3c2ed91d.
// The single ledger slot is a terminal sentinel, never a Boss health proxy.
// Real actors, summons and projectiles use the controller's scoped world stream.
internal sealed class NativeBossDefinition
{
    internal readonly EncounterDefinition Encounter;
    internal readonly string FsmName, EntryState, TerminalState, TerminalObservedState;
    internal readonly string SimulationScene, SimulationRoot, DeathActorPath, SharedIntroDialoguePath, SharedIntroDialogueFsm;
    internal readonly string BarrierRoot, BarrierReleaseState, BarrierSignal;
    internal readonly string AftermathPath, AftermathFsm, AftermathState;
    internal readonly string AftermathOwnedFlag, AftermathGrantState, AftermathCounter;
    internal readonly string CompletedSceneRoot;
    internal readonly string[] AttackEmitterPaths;
    internal readonly int AftermathCounterInitial;
    internal readonly string EntryPositionState, EntryLeftGate, EntryRightGate;
    internal readonly string[] CompletedEntryStates, LocalSubtrees, IntroSubtrees, SharedIntroControlStates, SharedIntroDialogueStates;
    internal readonly bool CompletesThroughActorDeath, PlaysLocalTerminalSequence;
    internal readonly float LateEntryRadius;
    // Configure only a native journal action that runs on every admitted visitor,
    // including any visitor admitted after the attempt has settled.
    private readonly (string State, string Record)? localJournalKill;
    internal bool HasAftermath => AftermathPath.Length != 0;
    internal NativeBossDefinition(ushort id, string scene, string path, string fsm, string entry, string terminal, string flag,
        string simulationScene = "", string simulationRoot = "",
        string barrierRoot = "", string barrierReleaseState = "", string barrierSignal = "",
        string aftermathPath = "", string aftermathFsm = "", string aftermathState = "",
        string aftermathOwnedFlag = "", string aftermathGrantState = "",
        string aftermathCounter = "", int aftermathCounterInitial = 0,
        string entryPositionState = "", string[]? completedEntryStates = null,
        string entryLeftGate = "", string entryRightGate = "", string[]? localSubtrees = null,
        string[]? introSubtrees = null,
        bool completesThroughActorDeath = false, bool playsLocalTerminalSequence = false,
        string? controllerScene = null, string terminalObservedState = "", float lateEntryRadius = 0,
        string[]? sharedIntroControlStates = null, string deathActorPath = "",
        string sharedIntroDialoguePath = "", string[]? sharedIntroDialogueStates = null, string sharedIntroDialogueFsm = "Dialogue",
        string completedSceneRoot = "", string[]? attackEmitterPaths = null,
        (string State, string Record)? localJournalKill = null)
    {
        CompletedSceneRoot = completedSceneRoot;
        AttackEmitterPaths = attackEmitterPaths ?? Array.Empty<string>();
        SimulationScene = simulationScene; SimulationRoot = simulationRoot;
        BarrierRoot = barrierRoot; BarrierReleaseState = barrierReleaseState; BarrierSignal = barrierSignal;
        AftermathPath = aftermathPath; AftermathFsm = aftermathFsm; AftermathState = aftermathState;
        AftermathOwnedFlag = aftermathOwnedFlag; AftermathGrantState = aftermathGrantState;
        AftermathCounter = aftermathCounter; AftermathCounterInitial = aftermathCounterInitial;
        EntryPositionState = entryPositionState; CompletedEntryStates = completedEntryStates ?? Array.Empty<string>();
        EntryLeftGate = entryLeftGate; EntryRightGate = entryRightGate; LocalSubtrees = localSubtrees ?? Array.Empty<string>();
        IntroSubtrees = introSubtrees ?? Array.Empty<string>();
        SharedIntroControlStates = sharedIntroControlStates ?? Array.Empty<string>();
        SharedIntroDialoguePath = sharedIntroDialoguePath;
        SharedIntroDialogueFsm = sharedIntroDialogueFsm;
        SharedIntroDialogueStates = sharedIntroDialogueStates ?? Array.Empty<string>();
        DeathActorPath = deathActorPath.Length == 0 ? path : deathActorPath;
        CompletesThroughActorDeath = completesThroughActorDeath;
        PlaysLocalTerminalSequence = playsLocalTerminalSequence;
        FsmName = fsm; EntryState = entry; TerminalState = terminal;
        TerminalObservedState = terminalObservedState;
        LateEntryRadius = lateEntryRadius;
        this.localJournalKill = localJournalKill;
        Encounter = new EncounterDefinition(id, scene, path, flag, null, -1, new byte[] { 0 },
            new (byte, string, int)[] { (1, "$native-terminal", 1) }, nativeBoss: this, simulationScene: controllerScene);
    }

    internal bool MatchesControllerObject(string scene, string path) =>
        scene == Encounter.SimulationScene && path == Encounter.ControllerPath;

    internal bool ContainsSimulationObject(string scene, string path) =>
        SimulationRoot.Length != 0 && scene == SimulationScene &&
        (path == SimulationRoot || path.StartsWith(SimulationRoot + "/", StringComparison.Ordinal));

    internal bool MatchesLocalJournalKill(string scene, string path, string fsm, string state, string record) =>
        localJournalKill is { } local && state == local.State && record == local.Record &&
        fsm == FsmName && MatchesControllerObject(scene, path);
}

internal static class NativeBossCatalog
{
    internal const string TreasureScene = "Bay_Treasure_Island";
    internal const ushort BluebloodId = 503;
    internal const string TreasureBossPath = "Boss Scene Control[0]/Boss Scene[0]/Bay Pirate Boss[0]";
    internal const string TreasureFlareDropper = "Boss Scene Control[0]/Boss Scene[0]/Flare Dropper[0]";
    internal const ushort WhaleId = 504;
    internal const string WhaleScene = "Bay_Island_Basement", WhaleSimulation = "Bay_Island_Basement_boss";
    internal const string WhaleRoot = "Boss Scene[0]/Blue Whale Boss[0]";
    internal const string WhaleHead = WhaleRoot + "/Sorting Group[0]/Head[0]";
    internal const ushort LastJudgeId = 506;
    internal const string LastJudgeScene = "Coral_Judge_Arena", LastJudgePath = "Boss Scene[0]/Last Judge[0]";
    internal const string GullScene = "Bay_Island_Pillars", GullPath = "Boss Scene[0]/Bay Gull Huge[0]";

    internal static readonly NativeBossDefinition[] Definitions =
    {
        new(500, "Cog_Dancers", "Boss Scene[0]", "Sequence", "Gates Close", "Wait", "defeatedCogworkDancers",
            "Cog_Dancers_boss", "Dancer Control[0]",
            "Boss Scene[0]/Battle Gates[0]", "Lock Inspect Idle", "BG OPEN",
            entryLeftGate: "Boss Scene[0]/Battle Gates[0]/Battle Gate Cog (2)[0]",
            entryRightGate: "Boss Scene[0]/Battle Gates[0]/Battle Gate Cog (3)[0]",
            localSubtrees: new[] { "Core_rotator[0]", "Room Dust[0]", "cogwork_lift_lighting[0]", "central_spotlight[0]", "pendulum_pivot[0]" },
            playsLocalTerminalSequence: true),
        // Shrine has no additive Boss scene: the nested controller owns Spinner,
        // HarpShots and Ground Bells. Resolve this exact subtree, not Spinner alone
        // or the entire Black Thread variant. See SHRINE-BOSS-ADAPTER-20261201.md.
        // FAKE DEATH / Rage Start 1 refill HP; only spinnerDefeated is terminal.
        new(501, "Belltown_Shrine", "Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0]",
            "Control", "Battle Start", "Sequence End", "spinnerDefeated",
            simulationScene: "Belltown_Shrine",
            simulationRoot: "Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0]",
            barrierRoot: "Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0]/Gates[0]",
            barrierReleaseState: "Sequence End", barrierSignal: "BG OPEN",
            aftermathPath: "Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0]/Spinner Boss[0]",
            aftermathFsm: "Control", aftermathState: "Death Stagger",
            aftermathOwnedFlag: "hasNeedolin", aftermathGrantState: "Final Bind Burst",
            aftermathCounter: "Binds", aftermathCounterInitial: 3,
            // Reuse Encountered's native Hero CheckYPosition (y < 9.8) on
            // the completed branch; side gate bounds keep right1 outside local admission.
            entryPositionState: "Encountered", completedEntryStates: new[] { "Defeated", "Bellshrine Activated" },
            entryLeftGate: "Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0]/Gates[0]/Battle Gate[0]",
            entryRightGate: "Black Thread States Thread Only Variant[0]/Normal World[0]/Boss Scene[0]/Gates[0]/Battle Gate (1)[0]",
            // Native visitor-specific cinematics, benches and reward machinery
            // are not the controller's combat simulation or projectile graph.
            localSubtrees: new[] { "Intro Spinner[0]", "Speak Region[0]", "Bell Bench[0]",
                "Bellshrine Sequence Bellhart[0]", "Challenge Region[0]" },
            introSubtrees: new[] { "Intro Spinner[0]", "Speak Region[0]", "Challenge Region[0]" }),
        // Lace's Control runs the local intro and the shared combat AI.
        // Native death spawns the corpse that releases both battle gates.
        new(502, "Bone_East_12", "Boss Scene[0]/Lace Boss1[0]", "Control", "Start Battle", "", "defeatedLace1",
            simulationScene: "Bone_East_12", simulationRoot: "Boss Scene[0]/Lace Boss1[0]",
            barrierRoot: "Boss Scene[0]/Battle Gates[0]", barrierSignal: "BG OPEN",
            entryLeftGate: "Boss Scene[0]/Battle Gates[0]/Battle Gate Left[0]",
            entryRightGate: "Boss Scene[0]/Battle Gates[0]/Battle Gate[0]",
            completesThroughActorDeath: true,
            sharedIntroControlStates: new[] { "Take Control", "Take Control 2", "Take Control New",
                "Convo 1", "Convo 2", "Convo 3", "Convo 4", "Grotto Meet 1", "Grotto Meet 2", "Grotto Meet 3",
                "Grotto Remeet 1", "Grotto Remeet 2", "Grotto Remeet 3" }),
        // The treasure captain's final HP is loaded by Final Idle. His NPC and
        // the crest shrine run locally after the authored final defeat sequence.
        new(BluebloodId, TreasureScene, TreasureBossPath, "Control", "Final Roar", "Death Type", "upgradedSeafarerCrest",
            simulationScene: TreasureScene, simulationRoot: TreasureBossPath,
            completedSceneRoot: "Boss Scene Control[0]/Boss Scene[0]", attackEmitterPaths: new[] { TreasureFlareDropper },
            introSubtrees: new[] { "Final Intro NPC[0]" }, localSubtrees: new[] { "Final Intro NPC[0]" },
            terminalObservedState: "Final Death Stagger", lateEntryRadius: 18f,
            sharedIntroDialoguePath: "Final Intro NPC[0]", sharedIntroDialogueFsm: "Control",
            sharedIntroDialogueStates: new[] { "Catch Hero", "Convo", "Hornet Replies", "Pirate Looks Back",
                "Boss Turn", "Encountered", "Encountered 2" }),
        // The first voyage loading condition belongs to the parent scene. On
        // death the Head runs the journal/escape sequence on each visitor.
        new(WhaleId, WhaleScene, WhaleHead, "Control", "Roar", "Death Hit", "",
            simulationScene: WhaleSimulation, simulationRoot: WhaleRoot,
            controllerScene: WhaleSimulation, terminalObservedState: "Death Explode", lateEntryRadius: 24f,
            localJournalKill: ("Death Explode", "Blueblood Whale")),
        // The gull's own corpse writes defeatedBayGull during New Death/Blow.
        new(505, GullScene, GullPath, "Control", "Roar", "", "defeatedBayGull",
            simulationScene: GullScene, simulationRoot: GullPath,
            completesThroughActorDeath: true, lateEntryRadius: 20f),
        // Each visitor plays the native entrance when the shared attempt opens.
        // The Judge actor becomes a replica once that visitor's entrance ends.
        new(LastJudgeId, LastJudgeScene, "Boss Scene[0]", "Control", "Battle", "", "defeatedLastJudge",
            simulationScene: LastJudgeScene, simulationRoot: LastJudgePath,
            completesThroughActorDeath: true, deathActorPath: LastJudgePath,
            localSubtrees: new[] { "Pilgrims[0]" },
            sharedIntroControlStates: new[] { "Needolin Scene", "NPCs Start Singing", "Start Refight" },
            sharedIntroDialoguePath: "Pilgrims[0]/Gate NPC[0]",
            sharedIntroDialogueStates: new[] { "Meet", "Meet Shrines", "Meet Shrines Incomplete",
                "Remeet Got Shrines", "Remeet Shrines Incomplete", "Remeet Shrines Complete" })
    };
}
