#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SilkConnect.Room;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace SilkConnect.Combat;

// Local entrance/barrier and terminal-continuation design: HC v0.3.3,
// ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd, LocalBarrierEvents/BossGateCompletion
// (GPL-3.0-only). No HC source copied. Native boundaries come from delivered
// scans 05/06 and the selected Steam build; see SHRINE-BOSS-ADAPTER-20261201.md.
// Actor deaths and intermediate phases never settle this ledger.
internal sealed class NativeBossEncounter
{
    private static EncounterRuntime? runtime;
    internal readonly NativeBossDefinition Profile;
    private readonly RoomClient room;
    private readonly Action<string> log;
    private PlayMakerFSM? control, aftermath;
    private Transform? localGates, entryLeftGate, entryRightGate;
    private CheckYPosition? entryPosition;
    private readonly Dictionary<Fsm, LocalGate> gates = new();
    private readonly List<Transform> localBranches = new();
    private readonly List<Transform> introBranches = new();
    private readonly HashSet<string> aftermathStates = new(StringComparer.Ordinal);
    private readonly HashSet<string> grantStates = new(StringComparer.Ordinal);
    private EncounterSnapshot? state;
    private ulong epoch;
    private int visit;
    private bool baseline, entryRequested, admitted, serverAdmitted, dead, authority, pendingOwner, sentReady, continued;
    private bool barriersReleased, controlContinued, nativeAftermathEntered, nativeGrantReached, localAftermath, ownedOnArrival;
    private bool localIntroSuppressed, controlSuppressed, joinedLiveFight, defeatedOnArrival;
    private float nextRequest;
    private uint receivedPresentation;
    private CombatPacket? pendingStagger;
    private FsmEventTarget? pendingShrineStart;
    private bool quietAftermath;
    internal static bool HasLocalSpinnerAudio(PlayMakerFSM machine) => machine.name == "Spinner Boss" &&
        machine.gameObject.scene.name == "Belltown_Shrine" && machine.FsmName == "Control" &&
        (machine.ActiveStateName == "Death Stagger F" || runtime?.UsesLocalAftermathAudio(machine) == true);
    internal bool OwnsAftermathAudio(PlayMakerFSM machine) => aftermath == machine && nativeAftermathEntered;
    private string continuationWait = "";

    private sealed class LocalGate
    {
        internal readonly PlayMakerFSM Machine;
        internal readonly bool StartsClosed;
        internal string? DeferredClose;
        internal LocalGate(PlayMakerFSM machine)
        { Machine = machine; StartsClosed = machine.FsmVariables.FindFsmBool("Start Closed")?.Value == true; }
    }

    internal ushort Id => Profile.Encounter.Id;
    internal ulong Epoch => epoch;
    internal ulong Attempt => state?.Attempt ?? 0;
    internal EncounterPhase Phase => state?.Phase ?? EncounterPhase.Idle;
    internal bool HasEntered => admitted && !dead;
    private bool HasRemoteActiveFight => baseline && state is { Attempt: > 0, Phase: >= EncounterPhase.Fighting } && !authority;
    internal bool AwaitingNativeEntry => !entryRequested && !HasRemoteActiveFight;
    // Final Bind Burst writes the terminal flag before Fade/Get Needolin/Memory.
    // Keep the authority's native ending alive across Settling/Completed. The
    // explicitly admitted local aftermath lease also survives an authority change.
    internal bool CanSimulate => authority && HasEntered &&
        (state?.Phase < EncounterPhase.Settling || Profile.HasAftermath && nativeAftermathEntered);
    private bool Terminal => state?.Phase >= EncounterPhase.Settling;
    internal static JArray ProbeInventory() => TestRuntime.IsRoomTest && runtime != null ? runtime.BossInventory() : new JArray();
    // Unity destroyed components are not CLR null; probes may run during unload.
    private static string? StateName(PlayMakerFSM? machine) => machine == null ? null : machine.Fsm?.ActiveState?.Name;
    internal JObject Inventory() => new()
    {
        ["id"] = Id, ["epoch"] = epoch, ["attempt"] = Attempt, ["entryRequested"] = entryRequested,
        ["entered"] = HasEntered, ["authority"] = authority, ["phase"] = state?.Phase.ToString(),
        ["state"] = StateName(control), ["continued"] = continued, ["barriersReleased"] = barriersReleased,
        ["aftermathState"] = StateName(aftermath), ["nativeAftermathEntered"] = nativeAftermathEntered,
        ["localAftermath"] = localAftermath, ["nativeGrantReached"] = nativeGrantReached,
        ["ownedOnArrival"] = ownedOnArrival, ["controlContinued"] = controlContinued,
        ["deferredGates"] = gates.Values.Count(gate => gate.DeferredClose != null), ["continuationWait"] = continuationWait
    };
    internal NativeBossEncounter(NativeBossDefinition profile, RoomClient room, Action<string> log)
    { Profile = profile; this.room = room; this.log = log; }
    internal static void Install(Harmony harmony, EncounterRuntime owner)
    {
        runtime = owner;
        // Normal native transitions call EnterState directly, bypassing SetState.
        harmony.Patch(AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) }),
            prefix: new HarmonyMethod(typeof(NativeBossEncounter), nameof(EnteringState)));
        harmony.Patch(AccessTools.Method(typeof(Fsm), "Event", new[] { typeof(FsmEvent) }),
            prefix: new HarmonyMethod(typeof(NativeBossEncounter), nameof(BeforeGateEvent)));
        foreach (var action in new[] { typeof(EnemyDeathEffectsRegular.SimulateDeath), typeof(CreateObject),
            typeof(PlayAudioEventBase), typeof(AudioPlayRandomVoiceFromTable), typeof(TransitionToAudioSnapshot), typeof(SendEventByName) })
            harmony.Patch(AccessTools.DeclaredMethod(action, "OnEnter"),
                prefix: new HarmonyMethod(typeof(NativeBossEncounter), nameof(BeforeNativeBossAction)));
    }
    private static bool BeforeNativeBossAction(FsmStateAction __instance)
    {
        if (__instance is SendEventByName signal && signal.sendEvent.Value != "BigShake")
        {
            if (signal.sendEvent.Value != "BATTLE START" || runtime?.ForBossMachine(signal.Fsm) is not { Id: 501 } shrine ||
                !shrine.DeferShrineStart(signal)) return true;
            signal.Finish();
            return false;
        }
        if (runtime?.BossWithQuietAftermath(__instance.Fsm) != true) return true;
        __instance.Finish();
        return false;
    }
    private bool DeferShrineStart(SendEventByName signal)
    {
        if (!room.IsConnected || dead || Terminal || signal.State.Name != Profile.EntryState ||
            aftermath == null || signal.eventTarget?.gameObject is not { } target ||
            signal.Fsm.GetOwnerDefaultTarget(target) != aftermath.gameObject) return false;
        if (HasRemoteActiveFight) return true;
        if (CanSimulate && WorldCombat.CanDispatchBossActor(Id, aftermath.gameObject)) return false;
        // The Shrine controller sends this only once, on entry to Battle Start.
        // Its actor is still suspended until the encounter authority is ready.
        pendingShrineStart = signal.eventTarget;
        log($"[native-boss] shrine-start deferred visit={visit}");
        return true;
    }

    private void ReleaseShrineStart()
    {
        if (pendingShrineStart is not { } target) return;
        if (HasRemoteActiveFight || Terminal || dead)
        {
            pendingShrineStart = null;
            return;
        }
        if (!CanSimulate || control == null || control.ActiveStateName != Profile.EntryState || aftermath == null ||
            !aftermath.isActiveAndEnabled || !WorldCombat.CanDispatchBossActor(Id, aftermath.gameObject)) return;
        string current = aftermath.ActiveStateName;
        if (string.IsNullOrEmpty(current) || current == "Init") return;
        pendingShrineStart = null;
        if (current != "Dormant") return;
        control.Fsm.Event(target, "BATTLE START");
        log($"[native-boss] shrine-start dispatched visit={visit} epoch={epoch} attempt={Attempt} spinner={aftermath.ActiveStateName}");
    }

    internal bool QuietAftermath(Fsm machine) => quietAftermath && aftermath != null &&
        ReferenceEquals(machine, aftermath.Fsm) && aftermath.ActiveStateName == Profile.AftermathState;
    private static void EnteringState(Fsm __instance, FsmState __0)
    {
        if (__0 == null || runtime?.ForBossMachine(__instance) is not { } boss) return;
        if (TestRuntime.IsRoomTest && boss.Profile.PlaysLocalTerminalSequence && boss.HasEntered &&
            __0.Name is "Wait" or "Rotation Sequence" or "Lift Inspect Wait" or "Lock Inspect Start" or "Lock Inspect Idle")
            boss.log($"[native-boss] local-sequence visit={boss.visit} id={boss.Id} state={__0.Name}");
        boss.Entering(__0.Name);
    }
    private static bool BeforeGateEvent(Fsm __instance, FsmEvent __0)
    {
        if (__0?.Name is not ("BG CLOSE" or "BG QUICK CLOSE" or "BG OPEN" or "BG QUICK OPEN" or "BG DESTROY") ||
            runtime?.ForBossGate(__instance) is not { } boss) return true;
        return boss.GateEvent(__instance, __0.Name);
    }
    internal bool IsLocalNode(Transform target)
    {
        if (Id == 500 && target.gameObject.scene.name == "Cog_Dancers_boss" && CogDancerStage.IsDeathDebris(target)) return true;
        if (control == null) return false;
        if (!KeepsControllerInCheckpoint && target == control.transform) return true;
        if (localGates != null && (target == localGates || target.IsChildOf(localGates))) return true;
        foreach (var branch in localBranches)
            if (branch != null && (target == branch || target.IsChildOf(branch))) return true;
        return false;
    }
    internal bool OwnsGate(Fsm machine)
    {
        if (gates.ContainsKey(machine)) return true;
        // Gate Init can precede the controller's first Sample. Match only the
        // registered subtree, and only receivers of native combat gate signals.
        if (Profile.BarrierRoot.Length == 0 || machine.Owner is not PlayMakerFSM receiver ||
            receiver.gameObject.scene.name != Profile.Encounter.Scene) return false;
        string path = TransformPath.PathOf(receiver.transform);
        if (path != Profile.BarrierRoot && !path.StartsWith(Profile.BarrierRoot + "/", StringComparison.Ordinal)) return false;
        // Cog's authored floor OpenClose only receives open events. It still
        // belongs to this exact local barrier subtree and must receive its
        // native release after Lock Inspect Idle, like the closing side gates.
        if (!receiver.FsmStates.Any(item => item.Transitions.Any(edge =>
            edge.EventName is "BG CLOSE" or "BG QUICK CLOSE" || edge.EventName == Profile.BarrierSignal))) return false;
        gates.Add(machine, new LocalGate(receiver));
        return true;
    }
    private bool GateEvent(Fsm machine, string signal)
    {
        if (!gates.TryGetValue(machine, out var gate)) return true;
        if (signal is "BG OPEN" or "BG QUICK OPEN" or "BG DESTROY")
        { gate.DeferredClose = null; return true; }
        // Lace closes the local gates during its native intro, before Start Battle.
        if (Profile.CompletesThroughActorDeath) return !dead && !continued;
        // Preserve authored Start Closed initialization (including right1), not
        // later combat broadcasts. Opened is the gate's native initial state.
        if (!entryRequested && gate.StartsClosed && signal == "BG QUICK CLOSE" && gate.Machine.ActiveStateName == "Opened") return true;
        if (!dead && HasEntered && baseline && state?.Phase < EncounterPhase.Settling) return true;
        if (!dead && !Terminal) gate.DeferredClose = signal;
        else gate.DeferredClose = null;
        return false;
    }
    internal bool KeepsControllerInCheckpoint => Profile.CompletesThroughActorDeath;
    internal bool NeedsController => control == null;
    internal bool Owns(Fsm machine) => control != null && ReferenceEquals(control.Fsm, machine);
    internal void Sample(int currentVisit, IEnumerable<PlayMakerFSM> machines)
    {
        visit = currentVisit;
        if (control == null)
        {
            control = machines.FirstOrDefault(machine => machine.FsmName == Profile.FsmName &&
                TransformPath.PathOf(machine.transform) == Profile.Encounter.ControllerPath);
            if (control == null) return;
            if (!control.FsmStates.Any(item => item.Name == Profile.EntryState) ||
                (!Profile.CompletesThroughActorDeath && !control.FsmStates.Any(item => item.Name == Profile.TerminalState)))
            { log($"[native-boss] incompatible scene={Profile.Encounter.Scene} id={Id}"); control = null; return; }
            var root = control.transform;
            while (root.parent != null) root = root.parent;
            if (Profile.BarrierRoot.Length != 0) localGates = TransformPath.Find(root, Profile.BarrierRoot);
            localBranches.Clear();
            foreach (string path in Profile.LocalSubtrees)
                if (TransformPath.Find(root, Profile.Encounter.ControllerPath + "/" + path) is { } branch) localBranches.Add(branch);
            introBranches.Clear();
            foreach (string path in Profile.IntroSubtrees)
                if (TransformPath.Find(root, Profile.Encounter.ControllerPath + "/" + path) is { } introBranch) introBranches.Add(introBranch);
            if (Profile.EntryLeftGate.Length != 0) entryLeftGate = TransformPath.Find(root, Profile.EntryLeftGate);
            if (Profile.EntryRightGate.Length != 0) entryRightGate = TransformPath.Find(root, Profile.EntryRightGate);
            entryPosition = control.FsmStates.FirstOrDefault(item => item.Name == Profile.EntryPositionState)?.Actions.OfType<CheckYPosition>().SingleOrDefault();
            defeatedOnArrival = PlayerData.instance.GetBool(Profile.Encounter.CompletionFlag);
            ownedOnArrival = Profile.HasAftermath && Profile.AftermathOwnedFlag.Length != 0 &&
                PlayerData.instance.GetBool(Profile.Encounter.CompletionFlag) && PlayerData.instance.GetBool(Profile.AftermathOwnedFlag);
            log($"[native-boss] bound visit={visit} id={Id} controller={Profile.Encounter.ControllerPath} ownedOnArrival={ownedOnArrival}");
        }
        if (localGates != null)
            foreach (var gate in localGates.GetComponentsInChildren<PlayMakerFSM>(true)) OwnsGate(gate.Fsm);
        BindAftermath();
        Entering(control.ActiveStateName);
    }
    private void BindAftermath()
    {
        if (!Profile.HasAftermath || aftermath != null || control == null) return;
        var root = control.transform;
        while (root.parent != null) root = root.parent;
        aftermath = TransformPath.Find(root, Profile.AftermathPath)?.GetComponents<PlayMakerFSM>()
            .SingleOrDefault(machine => machine.FsmName == Profile.AftermathFsm);
        if (aftermath == null) return;
        CollectStates(aftermath, Profile.AftermathState, aftermathStates);
        CollectStates(aftermath, Profile.AftermathGrantState, grantStates);
        // StateChanged is emitted by EnterState immediately before real OnEnter.
        // Passive checkpoint installation does not emit it, so it cannot prove
        // this visitor already ran native Hero control, grants or scene changes.
        aftermath.Fsm.StateChanged += AftermathEntered;
    }
    private static void CollectStates(PlayMakerFSM machine, string first, HashSet<string> names)
    {
        if (first.Length == 0) return;
        var pending = new Stack<string>(); pending.Push(first);
        while (pending.Count != 0)
        {
            string name = pending.Pop();
            var state = machine.FsmStates.FirstOrDefault(item => item.Name == name);
            if (state == null || !names.Add(name)) continue;
            foreach (var edge in state.Transitions) if (edge.ToState.Length != 0) pending.Push(edge.ToState);
        }
    }
    private void AftermathEntered(FsmState entered)
    {
        if (!HasEntered || !(authority || localAftermath)) return;
        if (authority && state?.Phase == EncounterPhase.Fighting && aftermath != null &&
            (entered.Name == "Death Stagger F" || entered.Name == Profile.AftermathState))
        {
            var position = aftermath.transform.position;
            room.SendCombat(new CombatPacket
            {
                Kind = CombatKind.BossPresentation, Visit = visit, Epoch = epoch, Attempt = Attempt,
                EncounterId = Id, Entity = 1, Revision = entered.Name == Profile.AftermathState ? 2u : 1u,
                X = position.x, Y = position.y, Facing = 1
            });
        }
        if (!aftermathStates.Contains(entered.Name)) return;
        nativeAftermathEntered = true;
        if (grantStates.Contains(entered.Name)) nativeGrantReached = true;
    }
    private void Entering(string name)
    {
        if (name != Profile.EntryState || entryRequested || !LocalHeroReady()) return;
        RequestEntry(name);
    }
    private bool LocalHeroReady() => !dead && control != null &&
        (control.isActiveAndEnabled || controlSuppressed || HasRemoteActiveFight) &&
        HeroController.instance is { isHeroInPosition: true } hero &&
        !hero.cState.dead && !GameManager.instance.IsInSceneTransition;
    private void RequestEntry(string source)
    {
        entryRequested = true;
        log($"[native-boss] native-entry visit={visit} id={Id} state={source}");
    }
    private void SuppressLateJoinIntro()
    {
        if (control == null || !HasRemoteActiveFight || localIntroSuppressed || entryRequested) return;
        localIntroSuppressed = true;
        foreach (var branch in introBranches)
            if (branch != null && branch.gameObject.activeSelf) branch.gameObject.SetActive(false);
        if (!Profile.CompletesThroughActorDeath && control != null && control.enabled)
        {
            control.enabled = false;
            controlSuppressed = true;
        }
        log($"[native-boss] suppress-intro visit={visit} id={Id} attempt={Attempt} phase={state?.Phase} controlSuppressed={controlSuppressed}");
    }
    private void RestoreSuppressedControl()
    {
        if (!controlSuppressed) return;
        controlSuppressed = false;
        if (control != null && !control.enabled) control.enabled = true;
    }
    private void ObserveLateJoinEntry(HeroController hero)
    {
        if (!HasRemoteActiveFight || entryRequested || !LocalHeroReady() || entryLeftGate == null || entryRightGate == null) return;
        float leftX = Math.Min(entryLeftGate.position.x, entryRightGate.position.x);
        float rightX = Math.Max(entryLeftGate.position.x, entryRightGate.position.x);
        float x = hero.transform.position.x;
        if (x <= leftX + 0.5f || x >= rightX - 0.5f) return;
        if (Profile.EntryPositionState.Length != 0)
        {
            if (entryPosition is not { } check || check.lessThan?.Name != "NEXT" || check.space != Space.World ||
                !check.activeBool.IsNone && !check.activeBool.Value) return;
            float y = hero.transform.position.y, threshold = check.compareTo.Value + check.compareToOffset.Value;
            if (Mathf.Abs(y - threshold) <= check.tolerance.Value || y >= threshold) return;
        }
        RequestEntry("late-join-arena");
    }
    private void ObserveCompletedEntry(HeroController hero)
    {
        if (entryRequested || !LocalHeroReady() || control == null || entryPosition is not { } check ||
            !Profile.CompletedEntryStates.Contains(control.ActiveStateName) || check.lessThan?.Name != "NEXT" ||
            check.space != Space.World || control.Fsm.GetOwnerDefaultTarget(check.gameObject) != hero.gameObject ||
            !check.activeBool.IsNone && !check.activeBool.Value || entryLeftGate == null || entryRightGate == null) return;
        // The completed branch omits CheckYPosition. Reuse its authored Hero
        // test without firing NEXT or re-running the intro. Side gates exclude
        // the still-outside right1 spawn, even though its y already passes.
        float y = hero.transform.position.y, threshold = check.compareTo.Value + check.compareToOffset.Value;
        float x = hero.transform.position.x;
        if (Mathf.Abs(y - threshold) <= check.tolerance.Value || y >= threshold ||
            x <= entryLeftGate.position.x || x >= entryRightGate.position.x) return;
        RequestEntry(control.ActiveStateName + "/" + Profile.EntryPositionState);
    }
    internal void Receive(CombatPacket packet)
    {
        if (packet.Visit != visit || packet.EncounterId != Id || packet.Epoch < epoch || packet.InvalidEncounter ||
            packet.Encounter is { } invalid && !invalid.IsValid(Profile.Encounter)) return;
        if (packet.Kind == CombatKind.EncounterBaseline)
        {
            var next = packet.Encounter;
            // A never-entered room has an epoch/visitor baseline but no attempt
            // yet. Accept that baseline so the native entrant can request one.
            // A delayed empty frame must not erase an existing same-epoch run.
            if (baseline && packet.Epoch == epoch && state is { } prior && (next == null || next.Revision < prior.Revision)) return;
            if (state is { } old && (next == null || next.Attempt != old.Attempt))
            {
                ClearDeferredGates();
                RestoreSuppressedControl();
                if (localIntroSuppressed && next == null)
                    foreach (var branch in introBranches)
                        if (branch != null && !branch.gameObject.activeSelf) branch.gameObject.SetActive(true);
                localIntroSuppressed = joinedLiveFight = false;
                continued = controlContinued = barriersReleased = false;
                nativeAftermathEntered = nativeGrantReached = localAftermath = false;
                receivedPresentation = 0;
                pendingStagger = null;
                continuationWait = "";
            }
            if (!baseline || packet.Epoch != epoch) { authority = sentReady = false; pendingOwner = packet.Authority; }
            baseline = true; epoch = packet.Epoch; state = next; serverAdmitted = packet.Entered;
            admitted = serverAdmitted && entryRequested && !dead;
            if (Terminal) ClearDeferredGates();
            return;
        }
        if (!baseline || packet.Epoch != epoch || packet.Attempt != Attempt) return;
        if (packet.Kind == CombatKind.BossPresentation && HasEntered && !authority &&
            state?.Phase == EncounterPhase.Fighting && packet.Revision is 1 or 2 && packet.Revision > receivedPresentation)
        {
            receivedPresentation = packet.Revision;
            BindAftermath();
            if (packet.Revision == 1 && aftermath != null)
                NativeDeathPresentation.PlaySpinnerStagger(aftermath, packet.X, packet.Y);
            else if (packet.Revision == 2) pendingStagger = packet;
            log($"[native-boss] presentation visit={visit} id={Id} epoch={epoch} attempt={Attempt} milestone={packet.Revision}");
            return;
        }
        if (packet.Kind == CombatKind.EncounterReady && pendingOwner && sentReady && HasEntered)
        { authority = true; pendingOwner = false; log($"[native-boss] authority visit={visit} id={Id} epoch={epoch} attempt={Attempt}"); }
        else if (packet.Kind == CombatKind.EncounterSnapshot && packet.Encounter is { } snapshot && state is { } previous && snapshot.CanFollow(Profile.Encounter, previous))
        { state = snapshot; if (Terminal) ClearDeferredGates(); }
    }
    private void Send(CombatKind kind) => room.SendCombat(new CombatPacket
    { Kind = kind, Visit = visit, Epoch = epoch, Attempt = Attempt, EncounterId = Id });
    private void Publish(EncounterPhase phase)
    {
        if (state is not { } prior) return;
        var next = new EncounterSnapshot(prior.Attempt, checked(prior.Revision + 1), phase, 1, 0,
            new[] { phase >= EncounterPhase.Settling ? 0 : 1 });
        if (!next.CanFollow(Profile.Encounter, prior)) return;
        state = next;
        room.SendCombat(new CombatPacket { Kind = CombatKind.EncounterPublish, Visit = visit, Epoch = epoch,
            Attempt = next.Attempt, EncounterId = Id, Encounter = next });
    }
    internal void Tick()
    {
        if (!baseline || HeroController.instance is not { } hero) return;
        if (hero.cState.dead && !dead)
        {
            if (entryRequested || admitted) Send(CombatKind.EncounterWithdraw);
            dead = true; authority = admitted = false; ClearDeferredGates();
        }
        // Outside visitors may use an authored open entrance even if a delayed
        // local rule tried to quick-close it. Do not open Start Closed gates yet.
        if (Terminal && (Profile.HasAftermath || state?.Phase == EncounterPhase.Completed && Profile.CompletesThroughActorDeath))
            ReleaseTerminalGates();
        if (HasEntered && Profile.CompletesThroughActorDeath && state?.Phase >= EncounterPhase.Fighting)
            TickActorDeath();
        SuppressLateJoinIntro();
        if (control == null || !LocalHeroReady()) return;
        Entering(control.ActiveStateName);
        ObserveLateJoinEntry(hero);
        ObserveCompletedEntry(hero);
        if (entryRequested && !admitted)
        {
            if (serverAdmitted || state?.Phase == EncounterPhase.Completed) admitted = true;
            else if (Time.unscaledTime >= nextRequest) { nextRequest = Time.unscaledTime + .4f; Send(CombatKind.EncounterEnter); }
        }
        if (!HasEntered || state == null) return;
        if (!Terminal)
        {
            ReplayDeferredGates();
            if (Profile.PlaysLocalTerminalSequence && state.Phase == EncounterPhase.Fighting && !joinedLiveFight)
            {
                joinedLiveFight = true;
                if (!authority && controlSuppressed && !defeatedOnArrival)
                {
                    RestoreSuppressedControl();
                    // The admitted visitor skipped the intro. Enter the authored gate
                    // state now that local BG CLOSE is allowed and the hero is inside.
                    control.Fsm.SetState(Profile.EntryState);
                }
            }
        }
        if (pendingOwner && !sentReady && WorldCombat.ScopePrepared(Id)) { sentReady = true; Send(CombatKind.EncounterReady); }
        if (authority && state.Phase == EncounterPhase.Opening) Publish(EncounterPhase.Fighting);
        ReleaseShrineStart();
        if (!Profile.CompletesThroughActorDeath && authority && state.Phase == EncounterPhase.Fighting && PlayerData.instance.GetBool(Profile.Encounter.CompletionFlag) &&
            (!Profile.HasAftermath || nativeGrantReached))
        { WorldCombat.FlushScope(Id); Publish(EncounterPhase.Settling); Publish(EncounterPhase.Completed); ClearDeferredGates(); }
        if (pendingStagger != null && !continued) ContinueAftermath(live: true);
        if (state.Phase != EncounterPhase.Completed || Profile.CompletesThroughActorDeath) return;
        if (Profile.HasAftermath)
        {
            ContinueAftermath(live: false);
            ReleaseTerminalGates();
        }
        else
        {
            if (!continued)
            {
                continued = true;
                RestoreSuppressedControl();
                bool playLocalEnding = Profile.PlaysLocalTerminalSequence && joinedLiveFight && !authority && !defeatedOnArrival &&
                    control.ActiveStateName == Profile.EntryState;
                if (playLocalEnding || !PlayerData.instance.GetBool(Profile.Encounter.CompletionFlag))
                    control.Fsm.SetState(Profile.TerminalState);
                log($"[native-boss] continued visit={visit} id={Id} epoch={epoch} attempt={Attempt} state={control.ActiveStateName}");
            }
            ReleaseBarriers();
        }
    }
    private void TickActorDeath()
    {
        var data = PlayerData.instance;
        if (authority && state?.Phase == EncounterPhase.Fighting && data.GetBool(Profile.Encounter.CompletionFlag))
        {
            WorldCombat.FlushScope(Id);
            Publish(EncounterPhase.Settling);
            Publish(EncounterPhase.Completed);
            ClearDeferredGates();
        }
        if (state?.Phase != EncounterPhase.Completed) return;
        if (!continued)
        {
            if (!data.GetBool(Profile.Encounter.CompletionFlag))
            {
                // Wait for the terminal actor snapshot. Its pose is the origin of the local corpse.
                var health = WorldCombat.BeginLocalAftermath(Id, Profile.Encounter.ControllerPath, Profile.FsmName,
                    requireDeadSnapshot: true)?.GetComponent<HealthManager>();
                if (health == null) { WaitForContinuation("native-death-actor"); return; }
                health.SetIsDead(false);
                health.Die(null, AttackTypes.Nail, false);
            }
            continued = true;
            continuationWait = "";
            log($"[native-boss] continued-death visit={visit} id={Id} epoch={epoch} attempt={Attempt} flag={data.GetBool(Profile.Encounter.CompletionFlag)}");
        }
        if (barriersReleased || !data.GetBool(Profile.Encounter.CompletionFlag) || gates.Count == 0 ||
            gates.Values.Any(gate => gate.Machine != null && gate.Machine.isActiveAndEnabled &&
                gate.Machine.ActiveStateName != "Finish Open")) return;
        barriersReleased = true;
        log($"[native-boss] barriers-released visit={visit} id={Id} count={gates.Count}");
    }
    private void ContinueAftermath(bool live)
    {
        if (!continued)
        {
            BindAftermath();
            if (ownedOnArrival && !nativeAftermathEntered)
            {
                // A prior save's native grant is already owned. Room completion
                // alone never sets this arrival marker or awards an ability.
                continued = controlContinued = true;
                log($"[native-boss] aftermath-owned visit={visit} id={Id} epoch={epoch} attempt={Attempt}");
            }
            else
            {
                if (aftermath == null || !aftermathStates.Contains(Profile.AftermathState) || grantStates.Count == 0)
                { WaitForContinuation("native-aftermath-graph"); return; }
                var counters = AftermathCounters();
                if (!nativeAftermathEntered && Profile.AftermathCounter.Length != 0 && counters.Length == 0)
                { WaitForContinuation("native-aftermath-counter"); return; }
                var machine = WorldCombat.BeginLocalAftermath(Id, Profile.AftermathPath, Profile.AftermathFsm);
                if (machine == null) { WaitForContinuation("native-aftermath-actor"); return; }
                localAftermath = continued = true;
                continuationWait = "";
                machine.enabled = true;
                if (!nativeAftermathEntered)
                {
                    // A passive replica checkpoint can already be in Bind or
                    // Fade. Its Hero side effects never ran locally. Restart the
                    // authored ending, with its original three-bind counter.
                    foreach (var counter in counters) counter.Value = Profile.AftermathCounterInitial;
                    if (live && pendingStagger is { } stagger)
                    {
                        var position = machine.transform.position;
                        machine.transform.position = new Vector3(stagger.X, stagger.Y, position.z);
                    }
                    // Scope suppression to this FSM state, including deferred action entry.
                    quietAftermath = !live;
                    machine.Fsm.SetState(Profile.AftermathState);
                    pendingStagger = null;
                }
                log($"[native-boss] aftermath-local visit={visit} id={Id} epoch={epoch} attempt={Attempt} state={machine.ActiveStateName}");
            }
        }
        // Sequence End is only the quest/gate continuation. Run it after this
        // visitor's actual native grant, never instead of the Spinner sequence.
        if (state?.Phase == EncounterPhase.Completed && !controlContinued && nativeGrantReached && PlayerData.instance.GetBool(Profile.AftermathOwnedFlag) && control != null)
        {
            controlContinued = true;
            RestoreSuppressedControl();
            control.Fsm.SetState(Profile.TerminalState);
            log($"[native-boss] aftermath-granted visit={visit} id={Id} epoch={epoch} attempt={Attempt} state={StateName(aftermath)}");
        }
    }
    private FsmInt[] AftermathCounters()
    {
        if (aftermath == null || Profile.AftermathCounter.Length == 0) return Array.Empty<FsmInt>();
        // Hidden native variables can be retained only on their action wrappers.
        // Reset every authored reference, including IntCompare, after releasing
        // the passive checkpoint and before entering the local ending.
        var variables = new List<FsmInt>();
        if (aftermath.FsmVariables.FindFsmInt(Profile.AftermathCounter) is { } declared) variables.Add(declared);
        foreach (var action in aftermath.FsmStates.SelectMany(item => item.Actions))
        {
            if (action is IntAdd add && add.intVariable.Name == Profile.AftermathCounter) variables.Add(add.intVariable);
            if (action is IntCompare compare && compare.integer1.Name == Profile.AftermathCounter) variables.Add(compare.integer1);
        }
        return variables.Distinct().ToArray();
    }
    private void WaitForContinuation(string reason)
    {
        if (continuationWait == reason) return;
        continuationWait = reason;
        log($"[native-boss] aftermath-wait visit={visit} id={Id} epoch={epoch} attempt={Attempt} reason={reason}");
    }
    private void ClearDeferredGates()
    { foreach (var gate in gates.Values) gate.DeferredClose = null; }
    private void ReplayDeferredGates()
    {
        foreach (var gate in gates.Values.ToArray())
        {
            if (gate.DeferredClose is not { } signal || gate.Machine == null || !gate.Machine.isActiveAndEnabled) continue;
            gate.DeferredClose = null;
            gate.Machine.SendEvent(signal);
        }
    }
    private void ReleaseTerminalGates()
    {
        ClearDeferredGates();
        bool completed = state?.Phase == EncounterPhase.Completed;
        foreach (var gate in gates.Values.ToArray())
        {
            var machine = gate.Machine;
            if (machine == null || !machine.isActiveAndEnabled || !HasEntered && gate.StartsClosed && !completed) continue;
            // A completed shared attempt opens this visitor's local gates too,
            // even when this visitor never ran the local intro or enemy death.
            // Retry at the receiver's native open transition across close states.
            if (machine.Fsm.ActiveState?.Transitions.Any(edge => edge.EventName == Profile.BarrierSignal) == true)
                machine.SendEvent(Profile.BarrierSignal);
        }
        if ((!HasEntered && !completed) || barriersReleased || gates.Count == 0 || gates.Values.Any(gate => gate.Machine != null &&
            gate.Machine.GetComponentsInChildren<Collider2D>(true).Any(collider => collider.isActiveAndEnabled && !collider.isTrigger))) return;
        barriersReleased = true;
        log($"[native-boss] barriers-released visit={visit} id={Id} count={gates.Count} state={StateName(control)}");
    }
    private void ReleaseBarriers()
    {
        // Cog retains its local quest inspection after the fight. Keep that
        // native aftermath running and release only its authored recipients.
        if (barriersReleased || Profile.BarrierRoot.Length == 0 ||
            control == null || control.ActiveStateName != Profile.BarrierReleaseState) return;
        foreach (var gate in gates.Values.ToArray())
            if (gate.Machine != null) gate.Machine.SendEvent(Profile.BarrierSignal);
        if (gates.Count == 0) return;
        barriersReleased = true;
        log($"[native-boss] barriers-released visit={visit} id={Id} count={gates.Count} state={control.ActiveStateName}");
    }
}
#endif
