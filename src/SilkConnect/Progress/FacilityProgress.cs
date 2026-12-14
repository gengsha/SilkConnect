#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine.SceneManagement;

namespace SilkConnect.Progress;

internal sealed class FacilityProgress
{
    private static readonly FieldInfo RunningFsm = AccessTools.Field(typeof(RunFSMAction), "runFsm");
    private static readonly FieldInfo CurrentYes = AccessTools.Field(typeof(YesNoBox), "currentYes");
    private static FacilityProgress? installed;
    private readonly Func<ProgressId, bool> isShared;
    private readonly Action<ProgressId> onSharedConfirmation;
    private readonly Action<string> log;
    private readonly Dictionary<ProgressId, PlayMakerFSM[]> tolls = new();
    private readonly Dictionary<ProgressId, PlayMakerFSM[]> travelTubes = new();
    private Scene boundScene;

    internal FacilityProgress(Harmony harmony, Func<ProgressId, bool> isShared,
        Action<ProgressId> onSharedConfirmation, Action<string> log)
    {
        this.isShared = isShared;
        this.onSharedConfirmation = onSharedConfirmation;
        this.log = log;
        installed = this;
        harmony.Patch(AccessTools.Method(typeof(TakeCurrency), nameof(TakeCurrency.OnEnter)),
            prefix: new HarmonyMethod(typeof(FacilityProgress), nameof(BeforeTakeCurrency)));
        harmony.Patch(AccessTools.PropertyGetter(typeof(DialogueYesNoBox), "InactiveYesText"),
            postfix: new HarmonyMethod(typeof(FacilityProgress), nameof(AfterInactiveYesText)));
    }

    internal static bool HasClaim(BellwaySource source, PlayerData player) => player.GetBool(source.Flag);

    internal static IEnumerable<PlayMakerFSM> FindTolls(Scene scene, BellwaySource source) => scene.GetRootGameObjects()
        .SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
        .Where(fsm => fsm.FsmName == "Unlock Behaviour" &&
            fsm.name is "Bellway Toll Machine" or "Bellway Toll Machine (1)" &&
            fsm.FsmVariables.FindFsmString("Pickup PlayerData Bool")?.Value == source.Flag);

    internal static bool HasClaim(TubeSource source, PlayerData player) => player.GetBool(source.Flag);

    internal static IEnumerable<PlayMakerFSM> FindTravelTubes(Scene scene, TubeSource source) => scene.GetRootGameObjects()
        .SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
        .Where(fsm => fsm.FsmName == "Tube Travel" &&
            fsm.FsmVariables.FindFsmString("Unlocked PD Bool")?.Value == source.Flag);

    internal static IEnumerable<PlayMakerFSM> FindTolls(Scene scene, TubeSource source)
    {
        bool hasMatchingTravel = FindTravelTubes(scene, source).Any();
        return scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
            .Where(fsm => fsm.FsmName == "Unlock Behaviour" && fsm.name == "tube_toll_machine" &&
                (fsm.FsmVariables.FindFsmString("Unlocked PD Bool")?.Value == source.Flag ||
                    (hasMatchingTravel && string.IsNullOrEmpty(fsm.FsmVariables.FindFsmString("Unlocked PD Bool")?.Value))));
    }

    internal static IEnumerable<PlayMakerFSM> FindMapMachines(Scene scene, WorldMapSource source) => scene.GetRootGameObjects()
        .SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
        .Where(fsm => fsm.FsmName == "Unlock Behaviour" &&
            fsm.FsmVariables.FindFsmObject("Map")?.Value is PlayerDataCollectable map &&
            WorldMapProgress.Matches(source, map));

    internal static bool HasClaim(BenchSource source, SceneData data) =>
        data.PersistentBools.GetValueOrDefault(source.Scene, BenchSource.Marker);

    internal static IEnumerable<PlayMakerFSM> FindTolls(Scene scene, BenchSource source) => scene.GetRootGameObjects()
        .SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
        .Where(fsm => fsm.name == BenchSource.Marker && fsm.FsmName == "Unlock Behaviour" &&
            BenchOf(fsm) != null && fsm.GetComponent<PersistentBoolItem>() != null);

    internal static BellBench? BenchOf(PlayMakerFSM toll) =>
        toll.FsmVariables.FindFsmObject("Unlockable")?.Value is BellBench bench && bench != null &&
        toll.transform.IsChildOf(bench.transform) ? bench : null;

    private static PersistentBoolItem? BoundMarker(PlayMakerFSM toll, BenchSource source)
    {
        var marker = toll.GetComponent<PersistentBoolItem>();
        return marker != null && marker.GetSceneName() == source.Scene && marker.GetId() == BenchSource.Marker &&
            !marker.GetIsSemiPersistent() ? marker : null;
    }

    internal static Fsm? PromptOf(PlayMakerFSM toll)
    {
        if (toll.ActiveStateName != "Prompt") return null;
        foreach (var action in toll.Fsm.ActiveState.Actions)
            if (action is RunFSM run && RunningFsm.GetValue(run) is Fsm child)
                return child;
        return null;
    }

    private void Bind(Scene scene)
    {
        if (boundScene == scene) return;
        boundScene = scene;
        tolls.Clear();
        travelTubes.Clear();
        if (!scene.IsValid() || !scene.isLoaded) return;
        foreach (var source in ProgressCatalog.Bellways)
            if (source.Scene == scene.name) tolls.Add(source.Id, FindTolls(scene, source).ToArray());
        foreach (var source in ProgressCatalog.Benches)
            if (source.Scene == scene.name) tolls.Add(source.Id, FindTolls(scene, source).ToArray());
        foreach (var source in ProgressCatalog.Tubes)
            if (source.Scene == scene.name)
            {
                tolls.Add(source.Id, FindTolls(scene, source).ToArray());
                travelTubes.Add(source.Id, FindTravelTubes(scene, source).ToArray());
            }
        foreach (var source in ProgressCatalog.WorldMaps)
            if (source.MatchesScene(scene.name))
            {
                var machines = FindMapMachines(scene, source).ToArray();
                if (machines.Length > 0) tolls.Add(source.Id, machines);
            }
    }

    internal bool IsBuying()
    {
        Bind(SceneManager.GetActiveScene());
        foreach (var source in ProgressCatalog.Bellways)
            if (tolls.TryGetValue(source.Id, out var group) &&
                group.Any(toll => toll != null && toll.isActiveAndEnabled && toll.ActiveStateName == "Prompt"))
                return true;
        foreach (var source in ProgressCatalog.Benches)
            if (tolls.TryGetValue(source.Id, out var group) &&
                group.Any(toll => toll != null && toll.isActiveAndEnabled && toll.ActiveStateName == "Prompt"))
                return true;
        foreach (var source in ProgressCatalog.Tubes)
            if (tolls.TryGetValue(source.Id, out var group) &&
                group.Any(toll => toll != null && toll.isActiveAndEnabled &&
                    toll.ActiveStateName is "Prompt" or "Retract Animation" or "After Retract Pause" or "Stop"))
                return true;
        foreach (var source in ProgressCatalog.WorldMaps)
            if (tolls.TryGetValue(source.Id, out var group) &&
                group.Any(toll => toll != null && toll.isActiveAndEnabled &&
                    toll.ActiveStateName is "Inspect" or "Prompt" or "Drop Pause" or "Drop Item" or "Get Item"))
                return true;
        return false;
    }

    private bool TryGetFreePrompt(Predicate<Fsm> matches, out ProgressId id, out string facility)
    {
        id = ProgressId.None;
        facility = string.Empty;
        if (GameManager._instance is not { profileID: > 0 } || PlayerData.instance is not { } player ||
            SceneData.instance is not { } data) return false;
        Bind(SceneManager.GetActiveScene());
        foreach (var source in ProgressCatalog.Bellways)
        {
            if (!tolls.TryGetValue(source.Id, out var group) || (!HasClaim(source, player) && !isShared(source.Id)) ||
                !group.Any(toll => toll != null && toll.isActiveAndEnabled && PromptOf(toll) is { } prompt && matches(prompt))) continue;
            id = source.Id;
            facility = "Bellway";
            return true;
        }
        foreach (var source in ProgressCatalog.Benches)
        {
            if (!tolls.TryGetValue(source.Id, out var group) || group.Length != 1 ||
                (source.RepairFlag is { } repair && !player.GetBool(repair)) ||
                (!HasClaim(source, data) && !isShared(source.Id))) continue;
            var toll = group[0];
            if (toll == null || !toll.isActiveAndEnabled || BoundMarker(toll, source) == null ||
                BenchOf(toll) is not { IsBenchBroken: false } || PromptOf(toll) is not { } prompt || !matches(prompt)) continue;
            id = source.Id;
            facility = "bench";
            return true;
        }
        foreach (var source in ProgressCatalog.Tubes)
        {
            if (!tolls.TryGetValue(source.Id, out var group) || (!HasClaim(source, player) && !isShared(source.Id)) ||
                !group.Any(toll => toll != null && toll.isActiveAndEnabled && PromptOf(toll) is { } prompt && matches(prompt))) continue;
            id = source.Id;
            facility = "Tube";
            return true;
        }
        foreach (var source in ProgressCatalog.WorldMaps)
        {
            if (!tolls.TryGetValue(source.Id, out var group) ||
                (!WorldMapProgress.HasClaim(source, player) && !isShared(source.Id)) ||
                !group.Any(toll => toll != null && toll.isActiveAndEnabled && PromptOf(toll) is { } prompt && matches(prompt))) continue;
            id = source.Id;
            facility = "map machine";
            return true;
        }
        return false;
    }

    private static void AfterInactiveYesText(DialogueYesNoBox __instance, ref string __result)
    {
        if (string.IsNullOrEmpty(__result) || installed is not { } progress ||
            CurrentYes.GetValue(__instance) is not Action { Target: { } callback }) return;
        // The dialog wraps the PlayMaker callback to handle ordinary input and currency UI.
        var nativeYes = callback as DialogueYesNoV3 ??
            (AccessTools.Field(callback.GetType(), "yes")?.GetValue(callback) as Action)?.Target as DialogueYesNoV3;
        if (nativeYes == null || nativeYes.Fsm.ActiveStateName != "Confirm" || !nativeYes.UseCurrency.Value ||
            nativeYes.ConsumeCurrency.Value || nativeYes.CurrencyType.Value is not CurrencyType.Money ||
            nativeYes.WillGetItem.Value != null) return;
        if (progress.TryGetFreePrompt(prompt => ReferenceEquals(prompt, nativeYes.Fsm) &&
            Array.IndexOf(prompt.ActiveState.Actions, nativeYes) >= 0, out _, out _))
            __result = string.Empty;
    }

    private static bool BeforeTakeCurrency(TakeCurrency __instance)
    {
        if (installed is not { } progress || __instance.Fsm.ActiveStateName != "Wait For Currency Counter" ||
            __instance.CurrencyType.Value is not CurrencyType.Money || __instance.Amount.Value <= 0 ||
            !progress.TryGetFreePrompt(prompt => ReferenceEquals(prompt, __instance.Fsm) &&
                Array.IndexOf(prompt.ActiveState.Actions, __instance) >= 0, out var id, out var facility)) return true;
        // The native confirmation still owns the transaction and its unlock and control-return sequence.
        progress.onSharedConfirmation(id);
        __instance.Finish();
        progress.log($"[progress] skipped same-source {facility} fee slot={GameManager._instance.profileID} id={id} amount={__instance.Amount.Value}");
        return false;
    }

    internal void Apply(BellwaySource source, GameManager manager, PlayerData player)
    {
        bool newClaim = !HasClaim(source, player);
        if (newClaim)
        {
            manager.SetPlayerDataBool(source.Flag, true);
            if (!HasClaim(source, player)) return;
            manager.CheckBellwayAchievements();
            log($"[progress] applied Bellway slot={manager.profileID} id={source.Id}");
        }

        var scene = SceneManager.GetActiveScene();
        if (scene.name != source.Scene) return;
        Bind(scene);
        if (!tolls.TryGetValue(source.Id, out var group)) return;
        bool refreshed = false;
        foreach (var toll in group)
        {
            if (toll == null || !toll.isActiveAndEnabled || toll.ActiveStateName != "Inert") continue;
            // Re-run the native already-open branch for a station loaded before the room claim arrived.
            toll.SendEvent("ACTIVATED");
            refreshed |= toll.ActiveStateName == "Map Up";
        }
        if (!refreshed) return;
        if (player.UnlockedFastTravel) EventRegister.SendEvent("BELLWAY UNLOCKED", null);
        log($"[progress] refreshed Bellway slot={manager.profileID} id={source.Id} travel={player.UnlockedFastTravel}");
    }
    internal void Apply(BenchSource source, GameManager manager, PlayerData player, SceneData data)
    {
        if (source.RepairFlag is { } repair && !player.GetBool(repair)) return;
        var scene = SceneManager.GetActiveScene();
        PlayMakerFSM? toll = null;
        PersistentBoolItem? marker = null;
        if (scene.name == source.Scene)
        {
            Bind(scene);
            if (!tolls.TryGetValue(source.Id, out var group) || group.Length != 1 ||
                group[0] == null || !group[0].isActiveAndEnabled || group[0].ActiveStateName != "Inert" ||
                BenchOf(group[0]) is not { IsBenchBroken: false }) return;
            toll = group[0];
            marker = BoundMarker(toll, source);
            if (marker == null || toll.FsmVariables.FindFsmBool("Activated") == null) return;
        }

        if (!HasClaim(source, data))
        {
            // The scene marker is both the game's permanent ownership and the per-save receipt.
            data.PersistentBools.SetValue(new PersistentItemData<bool>
            {
                SceneName = source.Scene, ID = BenchSource.Marker, Value = true
            });
            log($"[progress] applied bench slot={manager.profileID} id={source.Id}");
        }
        if (toll == null || marker == null) return;
        marker.SetValueOverride(true);
        toll.FsmVariables.FindFsmBool("Activated").Value = true;
        // Disabled calls BellBench.Opened and disables this toll. The rest and rosary-string FSMs stay native.
        toll.SendEvent("ACTIVATED");
        if (!toll.isActiveAndEnabled) log($"[progress] refreshed bench slot={manager.profileID} id={source.Id} tollActive=False");
    }

    internal void Apply(TubeSource source, GameManager manager, PlayerData player)
    {
        if (!HasClaim(source, player))
        {
            manager.SetPlayerDataBool(source.Flag, true);
            if (!HasClaim(source, player)) return;
            manager.CheckTubeAchievements();
            log($"[progress] applied Tube slot={manager.profileID} id={source.Id}");
        }

        var scene = SceneManager.GetActiveScene();
        if (scene.name != source.Scene) return;
        Bind(scene);
        bool tollRefreshed = false;
        if (tolls.TryGetValue(source.Id, out var group))
        {
            foreach (var toll in group)
            {
                if (toll == null || !toll.isActiveAndEnabled || toll.ActiveStateName != "Inert") continue;
                toll.SendEvent("ACTIVATED");
                tollRefreshed |= !toll.isActiveAndEnabled || toll.ActiveStateName == "Disabled";
            }
        }
        bool tubeRefreshed = false;
        if (travelTubes.TryGetValue(source.Id, out var tubes))
        {
            foreach (var tube in tubes)
            {
                if (tube == null || !tube.isActiveAndEnabled || tube.ActiveStateName != "Wait For Unlock") continue;
                tube.SendEvent("UNLOCK");
                tubeRefreshed |= tube.ActiveStateName != "Wait For Unlock";
            }
        }
        if (tollRefreshed || tubeRefreshed)
            log($"[progress] refreshed Tube slot={manager.profileID} id={source.Id} tollDisabled={tollRefreshed} tubeUnlocked={tubeRefreshed}");
    }

    internal void RefreshWorldMap(WorldMapSource source, GameManager manager, PlayerData player)
    {
        if (!WorldMapProgress.HasClaim(source, player)) return;
        var scene = SceneManager.GetActiveScene();
        if (!source.MatchesScene(scene.name)) return;
        Bind(scene);
        if (!tolls.TryGetValue(source.Id, out var group)) return;
        bool refreshed = false;
        foreach (var toll in group)
        {
            if (toll == null || !toll.isActiveAndEnabled || toll.ActiveStateName != "Inert") continue;
            toll.SendEvent("ACTIVATED");
            refreshed |= !toll.isActiveAndEnabled || toll.ActiveStateName == "Disabled";
        }
        if (refreshed)
            log($"[progress] refreshed map machine slot={manager.profileID} id={source.Id}");
    }
}
#endif
