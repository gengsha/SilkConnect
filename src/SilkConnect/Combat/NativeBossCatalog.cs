using System;

namespace SilkConnect.Combat;

// Native controller boundaries from delivered scan 05/20261130T160429Z-3c2ed91d.
// The single ledger slot is a terminal sentinel, never a Boss health proxy.
// Real actors, summons and projectiles use the controller's scoped world stream.
internal sealed class NativeBossDefinition
{
    internal readonly EncounterDefinition Encounter;
    internal readonly string FsmName, EntryState, TerminalState;
    internal readonly string SimulationScene, SimulationRoot;
    internal readonly string BarrierRoot, BarrierReleaseState, BarrierSignal;
    internal readonly string AftermathPath, AftermathFsm, AftermathState;
    internal readonly string AftermathOwnedFlag, AftermathGrantState, AftermathCounter;
    internal readonly int AftermathCounterInitial;
    internal readonly string EntryPositionState, EntryLeftGate, EntryRightGate;
    internal readonly string[] CompletedEntryStates, LocalSubtrees, IntroSubtrees;
    internal readonly bool CompletesThroughActorDeath, PlaysLocalTerminalSequence;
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
        bool completesThroughActorDeath = false, bool playsLocalTerminalSequence = false)
    {
        SimulationScene = simulationScene; SimulationRoot = simulationRoot;
        BarrierRoot = barrierRoot; BarrierReleaseState = barrierReleaseState; BarrierSignal = barrierSignal;
        AftermathPath = aftermathPath; AftermathFsm = aftermathFsm; AftermathState = aftermathState;
        AftermathOwnedFlag = aftermathOwnedFlag; AftermathGrantState = aftermathGrantState;
        AftermathCounter = aftermathCounter; AftermathCounterInitial = aftermathCounterInitial;
        EntryPositionState = entryPositionState; CompletedEntryStates = completedEntryStates ?? Array.Empty<string>();
        EntryLeftGate = entryLeftGate; EntryRightGate = entryRightGate; LocalSubtrees = localSubtrees ?? Array.Empty<string>();
        IntroSubtrees = introSubtrees ?? Array.Empty<string>();
        CompletesThroughActorDeath = completesThroughActorDeath;
        PlaysLocalTerminalSequence = playsLocalTerminalSequence;
        FsmName = fsm; EntryState = entry; TerminalState = terminal;
        Encounter = new EncounterDefinition(id, scene, path, flag, null, -1, new byte[] { 0 },
            new (byte, string, int)[] { (1, "$native-terminal", 1) }, nativeBoss: this);
    }
}

internal static class NativeBossCatalog
{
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
            completesThroughActorDeath: true)
    };
}
