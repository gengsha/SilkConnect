using System;
using System.Collections.Generic;

namespace SilkConnect.Progress;

internal enum DivingBellStageStatus
{
    NormalPreAbyss,
    NormalCompleted,
    SkippedByEarlySuperJump,
    InsufficientEvidence
}

internal enum DivingBellMissingStage
{
    None,
    MissingBallowMove,
    MissingDockKey,
    MissingBellDoorUnlock,
    MissingFirstDive,
    MissingShrineAndEscape
}

internal readonly struct DivingBellSnapshot
{
    internal bool HasSuperJump { get; }
    internal bool HasSuperJumpEligibility { get; }
    internal bool CompletedSuperJumpSequence { get; }
    internal bool BallowMovedToDivingBell { get; }
    internal bool BallowGivenKey { get; }
    internal bool HasDockKeyItemOrReceipt { get; }
    internal bool DivingBellDoorOpened { get; }
    internal bool AbyssWakeUpCompleted { get; }
    internal bool DivingBellDoorBrokenInAbyss { get; }
    internal bool BallowTalkedPostRepair { get; }
    internal string RespawnScene { get; }
    internal string RespawnMarkerName { get; }
    internal bool QuestDivingBellPt3Completed { get; }
    internal bool QuestBlackThreadPt3Completed { get; }

    internal DivingBellSnapshot(
        bool hasSuperJump,
        bool hasSuperJumpEligibility,
        bool completedSuperJumpSequence,
        bool ballowMovedToDivingBell,
        bool ballowGivenKey,
        bool hasDockKeyItemOrReceipt,
        bool divingBellDoorOpened,
        bool abyssWakeUpCompleted,
        bool divingBellDoorBrokenInAbyss,
        bool ballowTalkedPostRepair,
        string? respawnScene,
        string? respawnMarkerName,
        bool questDivingBellPt3Completed,
        bool questBlackThreadPt3Completed)
    {
        HasSuperJump = hasSuperJump;
        HasSuperJumpEligibility = hasSuperJumpEligibility;
        CompletedSuperJumpSequence = completedSuperJumpSequence;
        BallowMovedToDivingBell = ballowMovedToDivingBell;
        BallowGivenKey = ballowGivenKey;
        HasDockKeyItemOrReceipt = hasDockKeyItemOrReceipt;
        DivingBellDoorOpened = divingBellDoorOpened;
        AbyssWakeUpCompleted = abyssWakeUpCompleted;
        DivingBellDoorBrokenInAbyss = divingBellDoorBrokenInAbyss;
        BallowTalkedPostRepair = ballowTalkedPostRepair;
        RespawnScene = respawnScene ?? "";
        RespawnMarkerName = respawnMarkerName ?? "";
        QuestDivingBellPt3Completed = questDivingBellPt3Completed;
        QuestBlackThreadPt3Completed = questBlackThreadPt3Completed;
    }
}

internal readonly struct DivingBellDiagnosis
{
    internal DivingBellStageStatus Status { get; }
    internal DivingBellMissingStage EarliestMissingStage { get; }
    internal bool ShouldOverrideStoryChecks { get; }
    internal string[] MissingEvidence { get; }

    internal DivingBellDiagnosis(
        DivingBellStageStatus status,
        DivingBellMissingStage earliestMissingStage,
        bool shouldOverrideStoryChecks,
        string[]? missingEvidence = null)
    {
        Status = status;
        EarliestMissingStage = earliestMissingStage;
        ShouldOverrideStoryChecks = shouldOverrideStoryChecks;
        MissingEvidence = missingEvidence ?? Array.Empty<string>();
    }
}

internal enum NeedolinStageStatus
{
    NormalPreSpinner,
    NormalCompleted,
    SkippedByEarlyNeedolin,
    InsufficientEvidence
}

internal readonly struct NeedolinSnapshot
{
    internal bool HasNeedolin { get; }
    internal bool HasNeedolinEligibility { get; }
    internal bool SpinnerDefeated { get; }
    internal bool ThreadspunTownCompleted { get; }

    internal NeedolinSnapshot(bool hasNeedolin, bool hasNeedolinEligibility, bool spinnerDefeated, bool threadspunTownCompleted)
    {
        HasNeedolin = hasNeedolin;
        HasNeedolinEligibility = hasNeedolinEligibility;
        SpinnerDefeated = spinnerDefeated;
        ThreadspunTownCompleted = threadspunTownCompleted;
    }
}

internal readonly struct NeedolinDiagnosis
{
    internal NeedolinStageStatus Status { get; }
    internal bool ShouldOverrideStoryChecks { get; }
    internal string[] MissingEvidence { get; }

    internal NeedolinDiagnosis(NeedolinStageStatus status, bool shouldOverrideStoryChecks, string[]? missingEvidence = null)
    {
        Status = status;
        ShouldOverrideStoryChecks = shouldOverrideStoryChecks;
        MissingEvidence = missingEvidence ?? Array.Empty<string>();
    }
}

internal readonly struct SlabProtectionSnapshot
{
    internal bool IsMemoryScene { get; }
    internal bool IsCurrentCrestTemp { get; }
    internal string CurrentCrestId { get; }
    internal string PreviousCrestId { get; }
    internal bool SlabCloakBattleCompleted { get; }
    internal string BaseScene { get; }
    internal bool DisableSaveQuit { get; }
    internal bool DisableInventory { get; }

    internal SlabProtectionSnapshot(
        bool isMemoryScene,
        bool isCurrentCrestTemp,
        string? currentCrestId,
        string? previousCrestId,
        bool slabCloakBattleCompleted,
        string? baseScene,
        bool disableSaveQuit,
        bool disableInventory)
    {
        IsMemoryScene = isMemoryScene;
        IsCurrentCrestTemp = isCurrentCrestTemp;
        CurrentCrestId = currentCrestId ?? "";
        PreviousCrestId = previousCrestId ?? "";
        SlabCloakBattleCompleted = slabCloakBattleCompleted;
        BaseScene = baseScene ?? "";
        DisableSaveQuit = disableSaveQuit;
        DisableInventory = disableInventory;
    }
}

internal readonly struct Act3Snapshot
{
    internal bool SoulSnareReady { get; }
    internal bool SoulSnareQuestCompleted { get; }
    internal bool BlackThreadWorld { get; }
    internal bool Act3WokeUp { get; }
    internal bool Act3EnclaveWakeCompleted { get; }
    internal string RespawnScene { get; }

    internal Act3Snapshot(bool soulSnareReady, bool soulSnareQuestCompleted, bool blackThreadWorld,
        bool act3WokeUp, bool act3EnclaveWakeCompleted, string? respawnScene)
    {
        SoulSnareReady = soulSnareReady;
        SoulSnareQuestCompleted = soulSnareQuestCompleted;
        BlackThreadWorld = blackThreadWorld;
        Act3WokeUp = act3WokeUp;
        Act3EnclaveWakeCompleted = act3EnclaveWakeCompleted;
        RespawnScene = respawnScene ?? "";
    }
}

internal readonly struct TimePassesAbilityMask
{
    internal bool MaskHarpoonDash { get; }
    internal bool MaskDoubleJump { get; }
    internal bool MaskChargeSlash { get; }
    internal bool MaskSuperJump { get; }
    internal bool Any => MaskHarpoonDash || MaskDoubleJump || MaskChargeSlash || MaskSuperJump;

    internal TimePassesAbilityMask(bool maskHarpoonDash, bool maskDoubleJump, bool maskChargeSlash, bool maskSuperJump)
    {
        MaskHarpoonDash = maskHarpoonDash;
        MaskDoubleJump = maskDoubleJump;
        MaskChargeSlash = maskChargeSlash;
        MaskSuperJump = maskSuperJump;
    }

    internal string FormatFlags()
    {
        var flags = new List<string>(4);
        if (MaskHarpoonDash) flags.Add("hasHarpoonDash");
        if (MaskDoubleJump) flags.Add("hasDoubleJump");
        if (MaskChargeSlash) flags.Add("hasChargeSlash");
        if (MaskSuperJump) flags.Add("hasSuperJump");
        return string.Join(",", flags);
    }
}

internal static class StoryGateRules
{
    internal const string AbyssSequenceEndMarker = "Death Respawn Marker SequenceEnd";

    /// <summary>
    /// Story-gate and world-version PlayerData flags that must never be written directly by remote sync.
    /// Route B action abilities (hasSuperJump, hasNeedolin, hasHarpoonDash, hasDoubleJump)
    /// sync immediately via MovementProgress with surgical StoryGateGuard + TimePasses masking protection.
    /// Verified against docs/game-scan-prompts/results/06-story-gates (build 22479045).
    /// </summary>
    internal static readonly HashSet<string> ForbiddenDirectRemoteFlags = new(StringComparer.Ordinal)
    {
        "hasBrolly",
        "hasChargeSlash",
        "hasNeedolinMemoryPowerup",
        "UnlockedFastTravelTeleport",
        "HasMelodyArchitect",
        "HasMelodyConductor",
        "HasMelodyLibrarian",
        "UnlockedMelodyLift",
        "MelodyLiftCanReturn",
        "soulSnareReady",
        "blackThreadWorld",
        "act3_wokeUp",
        "act3_enclaveWakeSceneCompleted",
        "defeatedBellBeast",
        "bonebottomQuestBoardFixed",
        "defeatedLastJudge",
        "SeenLastJudgeGateOpen",
        "CaravanTroupeLocation",
        "slab_cloak_battle_completed",
        "slab_cloak_gate_reopened",
        "BallowMovedToDivingBell",
        "completedSuperJumpSequence",
        "spinnerDefeated"
    };

    /// <summary>
    /// Determines which Route-B remotely-granted abilities should be temporarily hidden during
    /// GameManager.TimePasses() so remote unlocks do not prematurely kill Ant Merchant (antMerchantKilled),
    /// advance Dice Pilgrim / Garmond / Pilby / City Merchant, or alter Pinstress / Act-3 NPC state.
    /// </summary>
    internal static TimePassesAbilityMask ComputeTimePassesMask(
        bool hasHarpoonDash, bool remoteOnlyHarpoonDash,
        bool hasDoubleJump, bool remoteOnlyDoubleJump,
        bool hasChargeSlash, bool remoteOnlyChargeSlash,
        bool hasSuperJump, bool remoteOnlySuperJump, bool completedSuperJumpSequence) =>
        new(
            maskHarpoonDash: hasHarpoonDash && remoteOnlyHarpoonDash,
            maskDoubleJump: hasDoubleJump && remoteOnlyDoubleJump,
            maskChargeSlash: hasChargeSlash && remoteOnlyChargeSlash,
            maskSuperJump: hasSuperJump && (remoteOnlySuperJump || !completedSuperJumpSequence));

    /// <summary>
    /// Returns true once the local save has reached the native milestone for a remotely-granted ability
    /// and may safely resume normal GameManager.TimePasses() progression for that ability.
    /// </summary>
    internal static bool ShouldClearRemoteOnlyMarker(ProgressId id, string baseScene, bool completedSuperJumpSequence) => id switch
    {
        ProgressId.SilkSoar => completedSuperJumpSequence,
        ProgressId.Clawline => baseScene == "Under_18",
        ProgressId.FaydownCloak => baseScene == "Peak_08b",
        ProgressId.NeedleStrike => baseScene == "Room_Pinstress",
        _ => false
    };

    internal static DivingBellDiagnosis DiagnoseDivingBell(DivingBellSnapshot s)
    {
        if (!s.HasSuperJump && !s.CompletedSuperJumpSequence)
            return new DivingBellDiagnosis(DivingBellStageStatus.NormalPreAbyss, DivingBellMissingStage.None, false);

        if (s.HasSuperJump && s.CompletedSuperJumpSequence)
            return new DivingBellDiagnosis(DivingBellStageStatus.NormalCompleted, DivingBellMissingStage.None, false);

        if (!s.HasSuperJump && s.CompletedSuperJumpSequence)
            return new DivingBellDiagnosis(
                DivingBellStageStatus.InsufficientEvidence,
                DivingBellMissingStage.MissingShrineAndEscape,
                false,
                new[] { "hasSuperJump=false while completedSuperJumpSequence=true" });

        // Here: HasSuperJump == true && CompletedSuperJumpSequence == false.
        // Check for contradictory post-escape evidence before allowing any story-branch redirect.
        var contradictions = new List<string>();
        if (s.BallowTalkedPostRepair) contradictions.Add("BallowTalkedPostRepair=true");
        if (s.QuestBlackThreadPt3Completed) contradictions.Add("Quest(Black Thread Pt3 Escape)=completed");
        if (s.RespawnMarkerName == AbyssSequenceEndMarker) contradictions.Add($"respawnMarkerName={AbyssSequenceEndMarker}");

        if (contradictions.Count > 0)
        {
            contradictions.Add("completedSuperJumpSequence=false");
            return new DivingBellDiagnosis(
                DivingBellStageStatus.InsufficientEvidence,
                DivingBellMissingStage.None,
                false,
                contradictions.ToArray());
        }

        // Confirmed early-superjump skip: identify earliest missing native stage without mutating hasSuperJump.
        DivingBellMissingStage earliest;
        if (!s.BallowMovedToDivingBell)
            earliest = DivingBellMissingStage.MissingBallowMove;
        else if (!s.BallowGivenKey && !s.HasDockKeyItemOrReceipt && !s.DivingBellDoorOpened)
            earliest = DivingBellMissingStage.MissingDockKey;
        else if (!s.DivingBellDoorOpened)
            earliest = DivingBellMissingStage.MissingBellDoorUnlock;
        else if (!s.AbyssWakeUpCompleted)
            earliest = DivingBellMissingStage.MissingFirstDive;
        else
            earliest = DivingBellMissingStage.MissingShrineAndEscape;

        // Require positive proof that either coop eligibility exists OR native first-dive / shrine escape was never done.
        bool confirmedSkip = s.HasSuperJumpEligibility ||
            (!s.AbyssWakeUpCompleted && !s.DivingBellDoorBrokenInAbyss) ||
            (s.AbyssWakeUpCompleted && !s.QuestBlackThreadPt3Completed);

        if (!confirmedSkip)
        {
            return new DivingBellDiagnosis(
                DivingBellStageStatus.InsufficientEvidence,
                earliest,
                false,
                new[] { "hasSuperJump=true", "completedSuperJumpSequence=false", "noConfirmingSkipEvidence" });
        }

        var missing = new List<string> { "completedSuperJumpSequence=false" };
        if (!s.BallowMovedToDivingBell) missing.Add("BallowMovedToDivingBell=false");
        if (!s.BallowGivenKey && !s.HasDockKeyItemOrReceipt) missing.Add("BallowGivenKey/DockKey=false");
        if (!s.DivingBellDoorOpened) missing.Add("Dock_12:Diving Bell Door=false");
        if (!s.AbyssWakeUpCompleted) missing.Add("Room_Diving_Bell_Abyss:Wake Up Scene=false");

        return new DivingBellDiagnosis(
            DivingBellStageStatus.SkippedByEarlySuperJump,
            earliest,
            shouldOverrideStoryChecks: true,
            missing.ToArray());
    }

    internal static NeedolinDiagnosis DiagnoseNeedolin(NeedolinSnapshot s)
    {
        if (!s.HasNeedolin && !s.SpinnerDefeated)
            return new NeedolinDiagnosis(NeedolinStageStatus.NormalPreSpinner, false);

        if (s.HasNeedolin && s.SpinnerDefeated)
            return new NeedolinDiagnosis(NeedolinStageStatus.NormalCompleted, false);

        if (!s.HasNeedolin && s.SpinnerDefeated)
            return new NeedolinDiagnosis(
                NeedolinStageStatus.InsufficientEvidence,
                false,
                new[] { "hasNeedolin=false while spinnerDefeated=true" });

        // HasNeedolin == true && SpinnerDefeated == false.
        if (s.ThreadspunTownCompleted)
        {
            return new NeedolinDiagnosis(
                NeedolinStageStatus.InsufficientEvidence,
                false,
                new[] { "hasNeedolin=true", "spinnerDefeated=false", "Quest(The Threadspun Town)=completed" });
        }

        return new NeedolinDiagnosis(
            NeedolinStageStatus.SkippedByEarlyNeedolin,
            shouldOverrideStoryChecks: true,
            new[] { "spinnerDefeated=false", s.HasNeedolinEligibility ? "NeedolinEligibility=true" : "earlyHasNeedolin" });
    }

    /// <summary>
    /// True when remote progress grants must be deferred to protect temporary crest states,
    /// Slab capture / Cloakless recovery, or non-interruptible cutscene/capture sequences.
    /// </summary>
    internal static bool IsSlabRemoteApplyBlocked(SlabProtectionSnapshot s)
    {
        if (s.IsMemoryScene || s.IsCurrentCrestTemp) return true;
        if (s.CurrentCrestId is "Cloakless" or "Cursed") return true;
        if (!s.SlabCloakBattleCompleted && s.BaseScene == "Slab_16" && s.PreviousCrestId == "Cloakless") return true;
        if (s.DisableSaveQuit || s.DisableInventory) return true;
        return false;
    }

    /// <summary>
    /// True when calling GameManager.SaveGame() would trigger PlayerData.OnBeforeSave() crest swap/wipe
    /// during Slab_16 cloak-recovery battle or temporary crest states, or violate disableSaveQuit.
    /// </summary>
    internal static bool IsSlabSaveUnsafe(SlabProtectionSnapshot s)
    {
        if (s.IsCurrentCrestTemp || s.DisableSaveQuit) return true;
        if (!s.SlabCloakBattleCompleted && s.BaseScene == "Slab_16" &&
            s.CurrentCrestId != "Cloakless" && s.PreviousCrestId == "Cloakless")
            return true;
        return false;
    }

    /// <summary>
    /// Read-only Act 3 / Cradle consistency diagnostic; reports mismatches without mutating saves.
    /// </summary>
    internal static string[] DiagnoseAct3Warnings(Act3Snapshot s)
    {
        var warnings = new List<string>();
        if (s.SoulSnareReady && !s.SoulSnareQuestCompleted && !s.BlackThreadWorld)
            warnings.Add("soulSnareReady=true without Soul Snare quest completed");
        if (s.BlackThreadWorld && !s.Act3WokeUp && s.RespawnScene != "Song_Tower_Destroyed")
            warnings.Add($"blackThreadWorld=true with act3_wokeUp=false and respawnScene={s.RespawnScene}");
        if (s.Act3EnclaveWakeCompleted && !s.BlackThreadWorld)
            warnings.Add("act3_enclaveWakeSceneCompleted=true while blackThreadWorld=false");
        return warnings.ToArray();
    }

    /// <summary>
    /// Exact surgical whitelist of story-gate FSM PlayerData bool checks that should evaluate as false
    /// when a save is confirmed skipped by early-shared hasSuperJump or hasNeedolin.
    /// Preserves the player's actual PlayerData ability flags and receipts untouched.
    /// </summary>
    internal static bool ShouldRedirectFsmBool(
        string baseScene,
        string ownerName,
        string fsmName,
        string stateName,
        string variableName,
        DivingBellDiagnosis divingBell,
        NeedolinDiagnosis needolin)
    {
        if (variableName == "hasSuperJump" && divingBell.ShouldOverrideStoryChecks)
        {
            if (baseScene == "Dock_12" && ownerName == "Ballow Diving Bell NPC" &&
                fsmName == "Dialogue" && stateName == "Post Ver?")
                return true;

            if (baseScene is "Room_Diving_Bell" or "Room_Diving_Bell_Abyss_Fixed" &&
                fsmName == "Sequence" && stateName == "Going Down")
                return true;

            if (baseScene is "Room_Diving_Bell" or "Room_Diving_Bell_Abyss_Fixed" &&
                ownerName == "Gramaphone Interact" && fsmName == "Dialogue" &&
                stateName is "Travel Dlg" or "Bench Dlg" or "First Post?")
                return true;

            if (baseScene == "Abyss_08" && ownerName == "weaver_spire_base control" &&
                fsmName == "Control" && stateName == "Idle")
                return true;

            if (baseScene == "Abyss_08" && ownerName == "Shrine Weaver Ability" &&
                fsmName == "Inspection" && stateName == "Collected Check")
                return true;
        }

        if (variableName == "hasNeedolin" && needolin.ShouldOverrideStoryChecks)
        {
            if (baseScene == "Belltown_Shrine" && ownerName == "Boss Scene" &&
                fsmName == "Control" && stateName == "Has Needolin?")
                return true;
        }

        return false;
    }

    /// <summary>
    /// Exact surgical whitelist of non-FSM scene activators gated by hasSuperJump that must also
    /// evaluate as false on a confirmed skipped Diving Bell / Abyss save.
    /// </summary>
    internal static bool ShouldRedirectSceneActivator(
        string baseScene,
        string ownerName,
        string componentType,
        string variableName,
        DivingBellDiagnosis divingBell)
    {
        if (variableName != "hasSuperJump" || !divingBell.ShouldOverrideStoryChecks) return false;

        if (componentType == "TestGameObjectActivator" && baseScene == "Dock_12" && ownerName == "States")
            return true;

        if (componentType == "DeactivateIfPlayerdataFalse" &&
            baseScene is "Room_Diving_Bell" or "Room_Diving_Bell_Abyss_Fixed" &&
            ownerName == "Diving Bell Shielded")
            return true;

        if (componentType == "DeactivateIfPlayerdataTrue" &&
            baseScene == "Abyss_08" && ownerName == "Audio Loop Weaver Atmos")
            return true;

        return false;
    }
}
