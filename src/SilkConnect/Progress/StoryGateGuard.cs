#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace SilkConnect.Progress;

internal static class StoryGateGuard
{
    private const string DivingBellDoorScene = "Dock_12";
    private const string DivingBellDoorMarker = "Diving Bell Door";
    private const string AbyssWakeScene = "Room_Diving_Bell_Abyss";
    private const string AbyssWakeMarker = "Wake Up Scene";
    private const string AbyssBreakableDoorMarker = "diving_bell_door_breakable";
    private const string SilkSoarReceipt = "Abyss/SilkSoarEligibility";
    private const string NeedolinReceipt = "Belltown_Shrine/NeedolinEligibility";
    private const string DockKeyReceipt = "Ballow/DivingBellKey";
    private const string RemoteOnlyClawlineKey = "RemoteAbility/Clawline";
    private const string RemoteOnlyFaydownCloakKey = "RemoteAbility/FaydownCloak";
    private const string RemoteOnlyNeedleStrikeKey = "RemoteAbility/NeedleStrike";
    private const string RemoteOnlySilkSoarKey = "RemoteAbility/SilkSoar";

    private static readonly FieldInfo? PlayerDataBoolTestBoolCheckField =
        AccessTools.Field(typeof(PlayerDataBoolTest), "boolCheck");
    private static readonly FieldInfo? ActivatorPlayerDataTestField =
        AccessTools.Field(typeof(TestGameObjectActivator), "playerDataTest");
    private static readonly FieldInfo? ActivatorActivateGoField =
        AccessTools.Field(typeof(TestGameObjectActivator), "activateGameObject");
    private static readonly FieldInfo? ActivatorDeactivateGoField =
        AccessTools.Field(typeof(TestGameObjectActivator), "deactivateGameObject");
    private static readonly FieldInfo? ActivatorDeactivateEventField =
        AccessTools.Field(typeof(TestGameObjectActivator), "deactivateEventRegister");

    private static Action<string>? log;
    private static readonly Dictionary<int, string> LastDivingBellSignature = new();
    private static readonly Dictionary<int, string> LastNeedolinSignature = new();
    private static readonly Dictionary<int, string> LastAct3Signature = new();

    internal static void Install(Harmony harmony, Action<string> logger)
    {
        log = logger;

        PatchAction(harmony, logger, typeof(GetPlayerDataBool), nameof(GetPlayerDataBool.OnEnter), nameof(BeforeGetPlayerDataBool));
        PatchAction(harmony, logger, typeof(GetPlayerDataVariable), nameof(GetPlayerDataVariable.OnEnter), nameof(BeforeGetPlayerDataVariable));
        PatchAction(harmony, logger, typeof(PlayerDataVariableTest), nameof(PlayerDataVariableTest.OnEnter), nameof(BeforePlayerDataVariableTest));
        PatchAction(harmony, logger, typeof(PlayerDataBoolTest), nameof(PlayerDataBoolTest.OnEnter), nameof(BeforePlayerDataBoolTest));
        PatchAction(harmony, logger, typeof(TestGameObjectActivator), "Evaluate", nameof(BeforeTestGameObjectActivatorEvaluate));
        PatchAction(harmony, logger, typeof(DeactivateIfPlayerdataFalse), "ForceEvaluate", nameof(BeforeDeactivateIfPlayerdataFalse));
        PatchAction(harmony, logger, typeof(DeactivateIfPlayerdataTrue), "ForceEvaluate", nameof(BeforeDeactivateIfPlayerdataTrue));

        var timePasses = AccessTools.Method(typeof(GameManager), nameof(GameManager.TimePasses), Type.EmptyTypes);
        if (timePasses != null)
        {
            harmony.Patch(timePasses,
                prefix: new HarmonyMethod(typeof(StoryGateGuard), nameof(BeforeTimePasses)),
                finalizer: new HarmonyMethod(typeof(StoryGateGuard), nameof(AfterTimePasses)));
        }
        else
        {
            logger("[progress] warning: GameManager.TimePasses() was not found for remote-ability side-effect guard");
        }
    }

    private static void PatchAction(Harmony harmony, Action<string> logger, Type targetType, string methodName, string prefixName)
    {
        var target = AccessTools.Method(targetType, methodName);
        if (target != null)
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(StoryGateGuard), prefixName));
        else
            logger($"[progress] warning: {targetType.Name}.{methodName} was not found for story-gate guard");
    }

    internal static void ResetSessionLogs()
    {
        LastDivingBellSignature.Clear();
        LastNeedolinSignature.Clear();
        LastAct3Signature.Clear();
    }

    internal static SlabProtectionSnapshot ReadSlabProtection(GameManager manager, PlayerData player, string scene) =>
        new(
            manager.IsMemoryScene(),
            player.IsCurrentCrestTemp,
            player.CurrentCrestID,
            player.PreviousCrestID,
            player.slab_cloak_battle_completed,
            GameManager.GetBaseSceneName(scene),
            player.disableSaveQuit,
            player.disableInventory);

    internal static bool CanApplyRemote(GameManager manager, PlayerData player, string scene) =>
        !StoryGateRules.IsSlabRemoteApplyBlocked(ReadSlabProtection(manager, player, scene));

    internal static bool CanSaveProgress(GameManager manager, PlayerData player, string scene) =>
        !StoryGateRules.IsSlabSaveUnsafe(ReadSlabProtection(manager, player, scene));

    internal static DivingBellDiagnosis DiagnoseDivingBell(PlayerData player, SceneData data)
    {
        var markers = data.PersistentBools;
        bool hasDockKey = (CollectableItemManager.GetItemByName(DivingBellKeyProgress.ItemName)?.CollectedAmount ?? 0) > 0 ||
            markers.GetValueOrDefault(ProgressCatalog.ReceiptScene, DockKeyReceipt);
        var snapshot = new DivingBellSnapshot(
            hasSuperJump: player.hasSuperJump,
            hasSuperJumpEligibility: markers.GetValueOrDefault(ProgressCatalog.ReceiptScene, SilkSoarReceipt),
            completedSuperJumpSequence: player.completedSuperJumpSequence,
            ballowMovedToDivingBell: player.BallowMovedToDivingBell,
            ballowGivenKey: player.BallowGivenKey,
            hasDockKeyItemOrReceipt: hasDockKey,
            divingBellDoorOpened: markers.GetValueOrDefault(DivingBellDoorScene, DivingBellDoorMarker),
            abyssWakeUpCompleted: markers.GetValueOrDefault(AbyssWakeScene, AbyssWakeMarker),
            divingBellDoorBrokenInAbyss: markers.GetValueOrDefault(AbyssWakeScene, AbyssBreakableDoorMarker),
            ballowTalkedPostRepair: player.BallowTalkedPostRepair,
            respawnScene: player.respawnScene,
            respawnMarkerName: player.respawnMarkerName,
            questDivingBellPt3Completed: player.QuestCompletionData.GetData("Diving Bell Pt3 Descend").IsCompleted,
            questBlackThreadPt3Completed: player.QuestCompletionData.GetData("Black Thread Pt3 Escape").IsCompleted);
        return StoryGateRules.DiagnoseDivingBell(snapshot);
    }

    internal static NeedolinDiagnosis DiagnoseNeedolin(PlayerData player, SceneData data)
    {
        var snapshot = new NeedolinSnapshot(
            hasNeedolin: player.hasNeedolin,
            hasNeedolinEligibility: data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, NeedolinReceipt),
            spinnerDefeated: player.spinnerDefeated,
            threadspunTownCompleted: player.QuestCompletionData.GetData("The Threadspun Town").IsCompleted);
        return StoryGateRules.DiagnoseNeedolin(snapshot);
    }

    internal static void ObserveSave(int slot, string scene, PlayerData player, SceneData data)
    {
        var diving = DiagnoseDivingBell(player, data);
        string divingSig = $"{diving.Status}:{diving.EarliestMissingStage}:{diving.ShouldOverrideStoryChecks}:{string.Join("|", diving.MissingEvidence)}";
        if (!LastDivingBellSignature.TryGetValue(slot, out var prevDiving) || prevDiving != divingSig)
        {
            LastDivingBellSignature[slot] = divingSig;
            if (diving.Status is DivingBellStageStatus.SkippedByEarlySuperJump or DivingBellStageStatus.InsufficientEvidence)
                log?.Invoke($"[progress] storyGate.divingBell slot={slot} scene={scene} status={diving.Status} earliestMissing={diving.EarliestMissingStage} redirect={diving.ShouldOverrideStoryChecks} details=\"{string.Join("; ", diving.MissingEvidence)}\"");
            else if (prevDiving != null)
                log?.Invoke($"[progress] storyGate.divingBell slot={slot} scene={scene} status={diving.Status} redirect=False");
        }

        var needolin = DiagnoseNeedolin(player, data);
        string needolinSig = $"{needolin.Status}:{needolin.ShouldOverrideStoryChecks}:{string.Join("|", needolin.MissingEvidence)}";
        if (!LastNeedolinSignature.TryGetValue(slot, out var prevNeedolin) || prevNeedolin != needolinSig)
        {
            LastNeedolinSignature[slot] = needolinSig;
            if (needolin.Status is NeedolinStageStatus.SkippedByEarlyNeedolin or NeedolinStageStatus.InsufficientEvidence)
                log?.Invoke($"[progress] storyGate.needolin slot={slot} scene={scene} status={needolin.Status} redirect={needolin.ShouldOverrideStoryChecks} details=\"{string.Join("; ", needolin.MissingEvidence)}\"");
            else if (prevNeedolin != null)
                log?.Invoke($"[progress] storyGate.needolin slot={slot} scene={scene} status={needolin.Status} redirect=False");
        }

        var act3Warnings = StoryGateRules.DiagnoseAct3Warnings(new Act3Snapshot(
            player.soulSnareReady,
            player.QuestCompletionData.GetData("Soul Snare").IsCompleted,
            player.blackThreadWorld,
            player.act3_wokeUp,
            player.act3_enclaveWakeSceneCompleted,
            player.respawnScene));
        string act3Sig = string.Join("|", act3Warnings);
        if (!LastAct3Signature.TryGetValue(slot, out var prevAct3) || prevAct3 != act3Sig)
        {
            LastAct3Signature[slot] = act3Sig;
            if (act3Warnings.Length > 0)
                log?.Invoke($"[progress] storyGate.act3Diagnostic slot={slot} scene={scene} details=\"{string.Join("; ", act3Warnings)}\"");
        }
    }

    private static bool TryShouldRedirect(HutongGames.PlayMaker.FsmStateAction action, string? variableName,
        out string baseScene, out string ownerName, out string stateName, out string reason)
    {
        baseScene = "";
        ownerName = "";
        stateName = "";
        reason = "";

        if (variableName is not ("hasSuperJump" or "hasNeedolin")) return false;
        if (action.Owner == null || action.Fsm == null || action.State == null) return false;
        if (PlayerData.instance is not { } player || SceneData.instance is not { } data) return false;

        baseScene = GameManager.GetBaseSceneName(action.Owner.scene.name);
        ownerName = action.Owner.name;
        string fsmName = action.Fsm.Name ?? "";
        stateName = action.State.Name ?? "";

        var diving = variableName == "hasSuperJump" ? DiagnoseDivingBell(player, data) : default;
        var needolin = variableName == "hasNeedolin" ? DiagnoseNeedolin(player, data) : default;

        if (!StoryGateRules.ShouldRedirectFsmBool(baseScene, ownerName, fsmName, stateName, variableName, diving, needolin))
            return false;

        reason = variableName == "hasSuperJump"
            ? $"{diving.Status}/{diving.EarliestMissingStage}"
            : $"{needolin.Status}";
        return true;
    }

    private static bool BeforeGetPlayerDataBool(GetPlayerDataBool __instance)
    {
        if (__instance == null || __instance.boolName == null || __instance.boolName.IsNone ||
            __instance.storeValue == null || __instance.storeValue.IsNone) return true;

        string varName = __instance.boolName.Value;
        if (!TryShouldRedirect(__instance, varName, out var baseScene, out var ownerName, out var stateName, out var reason))
            return true;

        __instance.storeValue.Value = false;
        log?.Invoke($"[progress] storyGate.redirect action=GetPlayerDataBool scene={baseScene} owner=\"{ownerName}\" state=\"{stateName}\" flag={varName} redirected=False reason={reason}");
        __instance.Finish();
        return false;
    }

    private static bool BeforeGetPlayerDataVariable(GetPlayerDataVariable __instance)
    {
        if (__instance == null || __instance.VariableName == null || __instance.VariableName.IsNone ||
            __instance.StoreValue == null || __instance.StoreValue.IsNone) return true;

        string varName = __instance.VariableName.Value;
        if (!TryShouldRedirect(__instance, varName, out var baseScene, out var ownerName, out var stateName, out var reason))
            return true;

        __instance.StoreValue.SetValue(false);
        log?.Invoke($"[progress] storyGate.redirect action=GetPlayerDataVariable scene={baseScene} owner=\"{ownerName}\" state=\"{stateName}\" flag={varName} redirected=False reason={reason}");
        __instance.Finish();
        return false;
    }

    private static bool BeforePlayerDataVariableTest(PlayerDataVariableTest __instance)
    {
        if (__instance == null || __instance.VariableName == null || __instance.VariableName.IsNone ||
            __instance.ExpectedValue == null || __instance.ExpectedValue.IsNone) return true;

        string varName = __instance.VariableName.Value;
        if (!TryShouldRedirect(__instance, varName, out var baseScene, out var ownerName, out var stateName, out var reason))
            return true;

        bool matchesExpected = Equals(false, __instance.ExpectedValue.GetValue());
        log?.Invoke($"[progress] storyGate.redirect action=PlayerDataVariableTest scene={baseScene} owner=\"{ownerName}\" state=\"{stateName}\" flag={varName} redirected=False matchesExpected={matchesExpected} reason={reason}");
        __instance.Fsm.Event(matchesExpected ? __instance.IsExpectedEvent : __instance.IsNotExpectedEvent);
        __instance.Finish();
        return false;
    }

    private static bool BeforePlayerDataBoolTest(PlayerDataBoolTest __instance)
    {
        if (__instance == null || __instance.boolName == null || __instance.boolName.IsNone) return true;

        string varName = __instance.boolName.Value;
        if (!TryShouldRedirect(__instance, varName, out var baseScene, out var ownerName, out var stateName, out var reason))
            return true;

        PlayerDataBoolTestBoolCheckField?.SetValue(__instance, false);
        log?.Invoke($"[progress] storyGate.redirect action=PlayerDataBoolTest scene={baseScene} owner=\"{ownerName}\" state=\"{stateName}\" flag={varName} redirected=False reason={reason}");
        __instance.Fsm.Event(__instance.isFalse);
        __instance.Finish();
        return false;
    }

    private static bool TestsPlayerDataBool(PlayerDataTest? test, string fieldName, bool expectedValue)
    {
        if (test?.TestGroups == null || test.TestGroups.Length == 0) return false;
        bool matched = false;
        foreach (var group in test.TestGroups)
        {
            if (group.Tests == null) continue;
            foreach (var item in group.Tests)
            {
                if (item.Type == PlayerDataTest.TestType.Bool && item.FieldName == fieldName && item.BoolValue == expectedValue)
                    matched = true;
            }
        }
        return matched;
    }

    private static bool BeforeTestGameObjectActivatorEvaluate(TestGameObjectActivator __instance)
    {
        if (__instance == null || __instance.gameObject == null) return true;
        if (PlayerData.instance is not { } player || SceneData.instance is not { } data) return true;

        string baseScene = GameManager.GetBaseSceneName(__instance.gameObject.scene.name);
        string ownerName = __instance.gameObject.name;
        var diving = DiagnoseDivingBell(player, data);
        if (!StoryGateRules.ShouldRedirectSceneActivator(baseScene, ownerName, nameof(TestGameObjectActivator), "hasSuperJump", diving))
            return true;

        var test = ActivatorPlayerDataTestField?.GetValue(__instance) as PlayerDataTest;
        if (!TestsPlayerDataBool(test, "hasSuperJump", expectedValue: true))
            return true;

        if (ActivatorActivateGoField?.GetValue(__instance) is GameObject activateGo && activateGo != null)
            activateGo.SetActive(false);
        if (ActivatorDeactivateGoField?.GetValue(__instance) is GameObject deactivateGo && deactivateGo != null)
            deactivateGo.SetActive(true);
        if (ActivatorDeactivateEventField?.GetValue(__instance) is string deactivateEvent && !string.IsNullOrEmpty(deactivateEvent))
            EventRegister.SendEvent(deactivateEvent, null);

        log?.Invoke($"[progress] storyGate.redirect action=TestGameObjectActivator scene={baseScene} owner=\"{ownerName}\" flag=hasSuperJump redirected=False reason={diving.Status}/{diving.EarliestMissingStage}");
        return false;
    }

    private static bool BeforeDeactivateIfPlayerdataFalse(DeactivateIfPlayerdataFalse __instance)
    {
        if (__instance == null || __instance.gameObject == null || __instance.boolName != "hasSuperJump") return true;
        if (PlayerData.instance is not { } player || SceneData.instance is not { } data) return true;

        string baseScene = GameManager.GetBaseSceneName(__instance.gameObject.scene.name);
        string ownerName = __instance.gameObject.name;
        var diving = DiagnoseDivingBell(player, data);
        if (!StoryGateRules.ShouldRedirectSceneActivator(baseScene, ownerName, nameof(DeactivateIfPlayerdataFalse), "hasSuperJump", diving))
            return true;

        var target = __instance.objectToDeactivate ? __instance.objectToDeactivate : __instance.gameObject;
        target.SetActive(false);
        log?.Invoke($"[progress] storyGate.redirect action=DeactivateIfPlayerdataFalse scene={baseScene} owner=\"{ownerName}\" flag=hasSuperJump redirected=False reason={diving.Status}/{diving.EarliestMissingStage}");
        return false;
    }

    private static bool BeforeDeactivateIfPlayerdataTrue(DeactivateIfPlayerdataTrue __instance)
    {
        if (__instance == null || __instance.gameObject == null || __instance.boolName != "hasSuperJump") return true;
        if (PlayerData.instance is not { } player || SceneData.instance is not { } data) return true;

        string baseScene = GameManager.GetBaseSceneName(__instance.gameObject.scene.name);
        string ownerName = __instance.gameObject.name;
        var diving = DiagnoseDivingBell(player, data);
        if (!StoryGateRules.ShouldRedirectSceneActivator(baseScene, ownerName, nameof(DeactivateIfPlayerdataTrue), "hasSuperJump", diving))
            return true;

        log?.Invoke($"[progress] storyGate.redirect action=DeactivateIfPlayerdataTrue scene={baseScene} owner=\"{ownerName}\" flag=hasSuperJump redirected=False reason={diving.Status}/{diving.EarliestMissingStage}");
        return false;
    }

    private static void BeforeTimePasses(out (PlayerData? Player, TimePassesAbilityMask Mask) __state)
    {
        __state = default;
        if (PlayerData.instance is not { } player || SceneData.instance is not { } data) return;

        var markers = data.PersistentBools;
        var mask = StoryGateRules.ComputeTimePassesMask(
            hasHarpoonDash: player.hasHarpoonDash,
            remoteOnlyHarpoonDash: markers.GetValueOrDefault(ProgressCatalog.ReceiptScene, RemoteOnlyClawlineKey),
            hasDoubleJump: player.hasDoubleJump,
            remoteOnlyDoubleJump: markers.GetValueOrDefault(ProgressCatalog.ReceiptScene, RemoteOnlyFaydownCloakKey),
            hasChargeSlash: player.hasChargeSlash,
            remoteOnlyChargeSlash: markers.GetValueOrDefault(ProgressCatalog.ReceiptScene, RemoteOnlyNeedleStrikeKey),
            hasSuperJump: player.hasSuperJump,
            remoteOnlySuperJump: markers.GetValueOrDefault(ProgressCatalog.ReceiptScene, RemoteOnlySilkSoarKey),
            completedSuperJumpSequence: player.completedSuperJumpSequence);

        if (!mask.Any) return;
        __state = (player, mask);

        if (mask.MaskHarpoonDash) player.hasHarpoonDash = false;
        if (mask.MaskDoubleJump) player.hasDoubleJump = false;
        if (mask.MaskChargeSlash) player.hasChargeSlash = false;
        if (mask.MaskSuperJump) player.hasSuperJump = false;
        log?.Invoke($"[progress] storyGate.timePassesMasked flags={mask.FormatFlags()}");
    }

    private static void AfterTimePasses((PlayerData? Player, TimePassesAbilityMask Mask) __state)
    {
        var (player, mask) = __state;
        if (player == null || !mask.Any) return;
        if (mask.MaskHarpoonDash) player.hasHarpoonDash = true;
        if (mask.MaskDoubleJump) player.hasDoubleJump = true;
        if (mask.MaskChargeSlash) player.hasChargeSlash = true;
        if (mask.MaskSuperJump) player.hasSuperJump = true;
    }
}
#endif
