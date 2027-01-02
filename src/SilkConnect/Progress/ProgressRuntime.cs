#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using SilkConnect.Room;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Progress;

internal sealed class ProgressRuntime
{
    private sealed class LoadedSave
    {
        internal readonly SceneData Data;
        internal readonly int Slot;
        internal readonly HashSet<ProgressId> Committed = new();
        internal readonly HashSet<ProgressId> CommittedNativeAbilities = new();
        internal readonly ProgressOfferRetry Offers = new();
        internal readonly List<ProgressId> CandidateBuffer = new(ProgressCatalog.AllIds().Length);
        internal readonly HashSet<ProgressId> CandidateSet = new();
        internal readonly List<ProgressId> NativeAbilityBuffer = new(ProgressCatalog.GatedAbilities.Length);
        internal readonly Dictionary<string, string> ReportedUnionBlocks = new(StringComparer.Ordinal);
        internal readonly Dictionary<ProgressId, ICollectableUIMsgItem> PendingPopups = new();
        internal readonly Queue<(ProgressId Id, ICollectableUIMsgItem Item)> Popups = new();
        internal readonly Queue<(ShopMapSource Source, ShopItem Item, Scene Scene, Action? Complete)> MapPurchases = new();
        internal readonly Queue<(ProgressId Id, ShopItem Item, Scene Scene, Action? Complete)> SharedShopPurchases = new();
        internal bool Saving;
        internal float NextSave;
        internal float NextPopup;
        internal int ClaimWarmupCursor;

        internal LoadedSave(SceneData data, int slot) => (Data, Slot) = (data, slot);
    }

    private const string DeepPearlScene = Combat.CombatCatalog.BlueAngelScene;
    private const string DeepPearlItem = "Deep Pearl";
    private const string DeepPearlMarker = "Pickup Return";
    private const string DeepPearlReturnPath = "Boss Scene[0]/Pickup Return[0]";

    private readonly struct PickupMatch
    {
        internal readonly PersistentBoolItem Marker;
        internal readonly string? PlayerDataBool;
        internal readonly string? ReceiptKey;

        internal PickupMatch(PersistentBoolItem marker, string? playerDataBool, string? receiptKey) =>
            (Marker, PlayerDataBool, ReceiptKey) = (marker, playerDataBool, receiptKey);
    }

    private const string BayDustpiloScene = "Bay_Fort_11";
    private static readonly FieldInfo Persistent = AccessTools.Field(typeof(CollectableItemPickup), "persistent");
    private static readonly FieldInfo Activated = AccessTools.Field(typeof(CollectableItemPickup), "activatedSave");
    private static readonly FieldInfo PickupInteraction = AccessTools.Field(typeof(CollectableItemPickup), "interactEvents");
    private static readonly FieldInfo PickupRoutine = AccessTools.Field(typeof(CollectableItemPickup), "pickupRoutine");
    private static readonly FieldInfo SaveTask = AccessTools.Field(typeof(SaveDataUtility), "_runningSaveTask");
    private static readonly FieldInfo PickupShowsPopup = AccessTools.Field(typeof(CollectableItemPickup), "showPopup");
    private static readonly MethodInfo PickupInstant = AccessTools.Method(typeof(CollectableItemPickup), "DoPickupInstant");
    private static readonly MethodInfo UpdatePickup = AccessTools.Method(typeof(CollectableItemPickup), "OnSetSaveState");
    private static readonly Dictionary<ProgressId, GatedAbilitySource> GatedAbilityById = Index(ProgressCatalog.GatedAbilities, source => source.Id);
    private static readonly Dictionary<ProgressId, PickupSource> PickupById = Index(ProgressCatalog.Pickups, source => source.Id);
    private static readonly Dictionary<ProgressId, ShopCollectableSource> ShopCollectableById = Index(ProgressCatalog.ShopCollectables, source => source.Id);
    private static readonly Dictionary<ProgressId, UpgradeSource> UpgradeById = Index(ProgressCatalog.Upgrades, source => source.Id);
    private static readonly Dictionary<ProgressId, FragmentSource> FragmentById = Index(ProgressCatalog.Fragments, source => source.Id);
    private static readonly Dictionary<ProgressId, ToolSource> ToolById = Index(ProgressCatalog.Tools, source => source.Id);
    private static readonly Dictionary<ProgressId, FleaSource> FleaById = Index(ProgressCatalog.Fleas, source => source.Id);
    private static readonly Dictionary<ProgressId, UnlockSource> UnlockById = Index(ProgressCatalog.Unlocks, source => source.Id);
    private static readonly Dictionary<ProgressId, MovementSource> MovementById = Index(ProgressCatalog.MovementAbilities, source => source.Id);
    private static readonly Dictionary<ProgressId, string> ReelbugById =
        ProgressCatalog.ReelbugDeposits.ToDictionary(source => source.Id, source => source.Asset);
    private static readonly Dictionary<ProgressId, string> BayTravelAccessById =
        ProgressCatalog.BayTravelAccess.ToDictionary(source => source.Id, source => source.Flag);
    private static readonly Dictionary<ProgressId, (ProgressId Id, string Flag, string LegacyReceipt)> MelodyById =
        Index(ProgressCatalog.Melodies, source => source.Id);
    private static readonly Dictionary<ProgressId, ShopMapSource> ShopMapById = Index(ProgressCatalog.ShopMaps, source => source.Id);
    private static readonly Dictionary<ProgressId, WorldMapSource> WorldMapById = Index(ProgressCatalog.WorldMaps, source => source.Id);
    private static readonly Dictionary<ProgressId, BellwaySource> BellwayById = Index(ProgressCatalog.Bellways, source => source.Id);
    private static readonly Dictionary<ProgressId, TubeSource> TubeById = Index(ProgressCatalog.Tubes, source => source.Id);
    private static readonly Dictionary<ProgressId, BenchSource> BenchById = Index(ProgressCatalog.Benches, source => source.Id);
    private static readonly Dictionary<ProgressId, SlabKeySource> SlabKeyById = Index(ProgressCatalog.SlabKeys, source => source.Id);
    private const int MaxSharedProgressPerSample = 1;
    private const float SharedProgressRetrySeconds = 0.25f;
    private const float LongTermEncounterRetrySeconds = 2f;
    private readonly ProgressApplyQueue pendingProgress = new();
    private readonly Dictionary<ProgressId, float> retryProgressAt = new();
    private readonly Dictionary<ProgressId, long> tracedReceipts = new();
    private readonly RoomClient room;
    private readonly Action<string> log;
    private readonly ProgressLedger shared = new();
    private readonly FacilityProgress facility;
    private readonly QuestProgress questProgress;
    private readonly Dictionary<ProgressId, (CollectableItemPickup Pickup, PersistentBoolItem Marker)> bindings = new();
    private readonly Dictionary<ProgressId, (CollectableItemPickup Pickup, PersistentBoolItem? Marker)[]> worldMapPickups = new();
    private (CollectableItemPickup Pickup, PersistentBoolItem? Marker)? bayDustpiloPickup;
    private readonly Dictionary<ProgressId, (CollectableItemPickup Pickup, PersistentBoolItem? Marker)> slabKeyPickups = new();
    private LoadedSave? loaded;
    private SceneData? interruptKeyCommitFor;
    private float nextOffer;
    private float nextProgressApply;
    private float nextCommitScan;
    private int boundVisit;
    private bool refreshSceneBindings;
    private bool ready;

    internal ProgressRuntime(RoomClient room, Action<string> log)
    {
        this.room = room;
        this.log = log;
        var harmony = new Harmony("org.silkconnect.progress");
        GourmandProgress.Install(harmony);
        DivingBellKeyProgress.Install(harmony);
        ShopMapProgress.Install(harmony, DeferSharedMapPurchase);
        SharedItemProgress.Install(harmony, DeferSharedShopPurchase, log);
        facility = new FacilityProgress(harmony, id => ready && room.IsConnected && shared.Contains(id),
            QueueSharedStationPopup, log);
        questProgress = new QuestProgress(harmony, room, id => ready && room.IsConnected && shared.Contains(id), log);
        StoryGateGuard.Install(harmony, log);
        harmony.Patch(AccessTools.Method(typeof(HeroController), nameof(HeroController.AddToMaxSilkRegen)),
            prefix: new HarmonyMethod(typeof(ProgressRuntime), nameof(BeforeNativeSilkHeartGain)));
        harmony.Patch(AccessTools.Method(typeof(CollectableItemPickup), "DoPickupAction"),
            prefix: new HarmonyMethod(typeof(ProgressRuntime), nameof(BeforeNativePickup)),
            postfix: new HarmonyMethod(typeof(ProgressRuntime), nameof(AfterNativePickup)));
    }

    private static void BeforeNativeSilkHeartGain(ref int __0)
    {
        // The local Heart sequence can still finish after its player received a shared level.
        if (PlayerData.instance is { } player)
            __0 = ProgressCatalog.LimitSilkHeartGain(player.silkRegenMax, __0);
    }

    private static bool BeforeNativePickup(CollectableItemPickup __instance, ref bool __result,
        out (PickupMatch? Match, int Amount, bool DeepPearl) __state)
    {
        __state = default;
        if (PlayerData.instance is { } player)
        {
            if (WorldMapProgress.TryMatchItem(__instance.Item, out var worldMap) && WorldMapProgress.HasClaim(worldMap, player))
            {
                __result = true; // The native caller still closes its interaction.
                return false;
            }
            if (SlabKeyProgress.TryMatchItem(__instance.Item, out var slabKey) && SlabKeyProgress.HasClaim(slabKey, player))
            {
                __result = true;
                return false;
            }
        }
        if (IsBayDustpiloPickup(__instance) && __instance.Item is ToolItem { IsUnlocked: true })
        {
            __result = true;
            return false;
        }
        if (SceneData.instance is { } pearlData && IsDeepPearlPickup(__instance) && __instance.Item is ToolItem pearl)
        {
            __state.DeepPearl = true;
            if (pearl.IsUnlocked || pearlData.PersistentBools.GetValueOrDefault(DeepPearlScene, DeepPearlMarker))
            {
                __result = true;
                return false;
            }
            return true;
        }
        if (SceneData.instance is not { } data || !TryMatchPickup(__instance, out var match) ||
            __instance.Item is not CollectableItem item) return true;
        var marker = match.Marker;
        bool alreadyClaimed = (TryMatchKelpStone(__instance, out _) && HasKelpStoneReceipt(data)) ||
            data.PersistentBools.GetValueOrDefault(marker.GetSceneName(), marker.GetId()) ||
            (match.PlayerDataBool != null && PlayerData.instance != null && PlayerData.instance.GetBool(match.PlayerDataBool)) ||
            (match.ReceiptKey != null && data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, match.ReceiptKey));
        if (alreadyClaimed)
        {
            __result = true; // The native caller still closes its interaction.
            return false;
        }
        __state = (match, item.CollectedAmount, false);
        return true;
    }

    private static void AfterNativePickup(CollectableItemPickup __instance, bool __result,
        (PickupMatch? Match, int Amount, bool DeepPearl) __state)
    {
        if (!__result || SceneData.instance is not { } data) return;
        if (__state.DeepPearl)
        {
            if (__instance.Item is ToolItem { IsUnlocked: true }) RecordDeepPearlReceipt(data);
            return;
        }
        if (__state.Match is not { } match || __instance.Item is not CollectableItem item ||
            item.CollectedAmount != __state.Amount + 1) return;
        var marker = match.Marker;
        marker.SetValueOverride(true);
        data.PersistentBools.SetValue(new PersistentItemData<bool>
        {
            SceneName = marker.GetSceneName(), ID = marker.GetId(), Value = true
        });
        if (TryMatchKelpStone(__instance, out _))
        {
            RecordKelpStone(data);
            HideKelpStonePrompt(__instance);
        }
        if (match.PlayerDataBool != null && PlayerData.instance != null)
            PlayerData.instance.SetBool(match.PlayerDataBool, true);
        if (match.ReceiptKey != null)
        {
            data.PersistentBools.SetValue(new PersistentItemData<bool>
            {
                SceneName = ProgressCatalog.ReceiptScene, ID = match.ReceiptKey, Value = true
            });
        }
    }

    private static bool IsDeepPearlPickup(CollectableItemPickup pickup)
    {
        if (pickup.gameObject.scene.name != DeepPearlScene || pickup.Item is not ToolItem tool || tool.name != DeepPearlItem)
            return false;
        // CollectableItemPickup.Awake removes the marker for native unique items.
        if (TransformPath.PathOf(pickup.transform) == DeepPearlReturnPath) return true;
        if (pickup.name != "Pickup") return false;
        if (Persistent.GetValue(pickup) is PersistentBoolItem marker && marker != null && marker.GetId() == "Pickup") return true;
        if (pickup.transform.parent is not { name: "Bubble" } bubble) return false;
        // Death:Blow detaches the reward Bubble to the Bay_Cave_10 scene root.
        return bubble.parent == null || bubble.parent.name is "Corpse Blue Angel" or "Corpse Blue Angel(Clone)";
    }

    private static void RecordDeepPearlReceipt(SceneData data)
    {
        if (data.PersistentBools.GetValueOrDefault(DeepPearlScene, DeepPearlMarker)) return;
        data.PersistentBools.SetValue(new PersistentItemData<bool>
        {
            SceneName = DeepPearlScene, ID = DeepPearlMarker, Value = true
        });
    }

    private static void RefreshDeepPearlReturn()
    {
        if (SceneManager.GetActiveScene().name == DeepPearlScene &&
            Combat.CombatSceneObjects.Find(DeepPearlReturnPath) is { } source &&
            source.GetComponent<CollectableItemPickup>() is { } pickup && IsDeepPearlPickup(pickup))
        {
            if (Persistent.GetValue(pickup) is PersistentBoolItem marker && marker != null) marker.SetValueOverride(true);
            if (pickup.isActiveAndEnabled) UpdatePickup.Invoke(pickup, new object[] { true });
        }
    }

    private static bool TryMatchKelpStone(CollectableItemPickup pickup, out PersistentBoolItem marker)
    {
        marker = null!;
        if (pickup.gameObject.scene.name != ProgressCatalog.KelpStoneScene || pickup.Item?.name != ProgressCatalog.KelpStoneItem ||
            Persistent.GetValue(pickup) is not PersistentBoolItem localMarker || localMarker == null) return false;
        string path = TransformPath.PathOf(pickup.transform);
        string expected = path switch
        {
            "Battle Return Scene[0]/Collectable Item Pickup Return[0]" => ProgressCatalog.KelpStoneReturn,
            // The native corpse detaches its reward while throwing it.
            "Corpse Bay Pirate Hulk Kelp[0]/Pickup[0]" or "Corpse Bay Pirate Hulk Kelp(Clone)[0]/Pickup[0]" or
            "Pickup[0]" => ProgressCatalog.KelpStoneCorpse,
            _ => ""
        };
        if (expected.Length == 0) return false;
        _ = localMarker.ItemData;
        if (localMarker.GetId() != expected || localMarker.GetSceneName() != ProgressCatalog.KelpStoneScene ||
            localMarker.GetIsSemiPersistent()) return false;
        marker = localMarker;
        return true;
    }

    private static bool HasKelpStoneReceipt(SceneData data) =>
        data.PersistentBools.GetValueOrDefault(ProgressCatalog.KelpStoneScene, ProgressCatalog.KelpStoneReturn) ||
        data.PersistentBools.GetValueOrDefault(ProgressCatalog.KelpStoneScene, ProgressCatalog.KelpStoneCorpse) ||
        CollectableItemManager.GetItemByName(ProgressCatalog.KelpStoneItem)?.CollectedAmount > 0;

    private static void HideKelpStonePrompt(CollectableItemPickup pickup)
    {
        if (PickupInteraction.GetValue(pickup) is InteractEvents interaction && interaction != null)
            interaction.Deactivate(false);
    }

    private static void RecordKelpStone(SceneData data)
    {
        foreach (string id in new[] { ProgressCatalog.KelpStoneReturn, ProgressCatalog.KelpStoneCorpse })
            if (!data.PersistentBools.GetValueOrDefault(ProgressCatalog.KelpStoneScene, id))
                data.PersistentBools.SetValue(new PersistentItemData<bool> { SceneName = ProgressCatalog.KelpStoneScene, ID = id, Value = true });
        var scene = SceneManager.GetActiveScene();
        if (scene.name != ProgressCatalog.KelpStoneScene) return;
        // SaveLevelState also reads the inactive return pickup. Preserve the shared
        // receipt on the scene object before the save serializes it again.
        var returnRoot = scene.GetRootGameObjects().FirstOrDefault(root => root.name == "Battle Return Scene");
        var pickup = returnRoot != null ? returnRoot.transform.Find(ProgressCatalog.KelpStoneReturn)?.GetComponent<CollectableItemPickup>() : null;
        if (pickup != null && TryMatchKelpStone(pickup, out var marker))
        {
            marker.SetValueOverride(true);
            HideKelpStonePrompt(pickup);
            // Also cover a return pickup whose parent is still inactive during this visit.
            if (pickup.gameObject.activeSelf) UpdatePickup.Invoke(pickup, new object[] { true });
        }
    }

    private static bool IsBayDustpiloPickup(CollectableItemPickup pickup) =>
        pickup.gameObject.scene.name == BayDustpiloScene && pickup.name == "Collectable Item Pickup" &&
        pickup.Item is ToolItem tool && tool.name == "Dustpilo";

    private void RefreshBayDustpiloPickup(SceneData data)
    {
        if (bayDustpiloPickup is { } binding)
            RefreshBoundFakeCollectablePickup(binding, data, "Bay Dustpilo");
    }

    private static bool TryMatchPickup(CollectableItemPickup pickup, out PickupMatch match)
    {
        match = default;
        if (TryMatchKelpStone(pickup, out var kelpMarker))
        {
            match = new PickupMatch(kelpMarker, null, null);
            return true;
        }
        var scene = pickup.gameObject.scene.name;
        string path = TransformPath.PathOf(pickup.transform);
        foreach (var definition in ProgressCatalog.Pickups)
        {
            if (scene != definition.Scene || pickup.Item == null || pickup.Item.name != definition.Item ||
                !definition.MatchesPath(path)) continue;
            if (Persistent.GetValue(pickup) is not PersistentBoolItem candidate || candidate == null) return false;
            // EnsureSetup fills scene/name for markers whose GameObject starts inactive.
            _ = candidate.ItemData;
            if (candidate.GetId() != definition.Marker || candidate.GetSceneName() != scene || candidate.GetIsSemiPersistent()) return false;
            match = new PickupMatch(candidate, definition.PlayerDataBool,
                definition.LinkedQuest != null ? definition.ReceiptKey : null);
            return true;
        }
        foreach (var shop in ProgressCatalog.ShopCollectables)
        {
            if (shop.WorldScene == null || shop.WorldPath == null || shop.WorldMarker == null) continue;
            if (scene != shop.WorldScene || pickup.Item == null || pickup.Item.name != shop.Item ||
                path != shop.WorldPath) continue;
            if (Persistent.GetValue(pickup) is not PersistentBoolItem candidate || candidate == null) return false;
            _ = candidate.ItemData;
            if (candidate.GetId() != shop.WorldMarker || candidate.GetSceneName() != scene || candidate.GetIsSemiPersistent()) return false;
            match = new PickupMatch(candidate, shop.WorldFlag, shop.ReceiptKey);
            return true;
        }
        return false;
    }

    internal void ResetConnection()
    {
        ready = false;
        interruptKeyCommitFor = null;
        shared.Clear();
        loaded?.Offers.Clear();
        tracedReceipts.Clear();
        pendingProgress.Clear();
        retryProgressAt.Clear();
        nextOffer = 0;
        nextProgressApply = 0;
        nextCommitScan = 0;
        boundVisit = 0;
        refreshSceneBindings = false;
        bindings.Clear();
        worldMapPickups.Clear();
        slabKeyPickups.Clear();
        questProgress.Clear();
        StoryGateGuard.ResetSessionLogs();
    }

    internal bool ProbeInterruptNextKeyCommit()
    {
        if (SceneData.instance is not { } data || PlayerData.instance is not { } player ||
            HasClaim(ProgressId.CoralBellshrineKey, player, data))
            return false;
        interruptKeyCommitFor = data;
        return true;
    }

    internal void OnRoomRulesUpdated()
    {
        nextOffer = 0;
        nextProgressApply = 0;
    }

    internal void Receive(ProgressPacket packet)
    {
        if (packet.Id == ProgressId.None)
        {
            if (!ready) log("[progress] sharing enabled=True");
            ready = true;
            QueueSharedProgress();
        }
        else if (shared.Merge(packet.Id))
        {
            loaded?.Offers.Acknowledge(packet.Id);
            if (PerformanceTrace.Enabled) tracedReceipts[packet.Id] = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!IsDirectProgress(packet.Id)) pendingProgress.Enqueue(packet.Id);
            log($"[progress] received id={packet.Id}");
            questProgress.OnRoomCompleted(packet.Id);
        }
    }

    internal void Sample(int visit, string scene, int slot)
    {
        // A stuck native interaction may never pass the gameplay/input gates below.
        questProgress.SampleWish(visit, slot, ready);
        if (MemberVisit.SupportsQuestStage(scene)) questProgress.CheckStageVisit(visit, slot, scene);
        if (!ready || scene.Length == 0 || !room.IsConnected) return;
        var manager = GameManager.instance;
        var player = PlayerData.instance;
        var data = SceneData.instance;
        var hero = HeroController.instance;
        if (manager == null || player == null || data == null || hero == null || manager.profileID != slot ||
            manager.GameState != GameState.PLAYING || manager.IsInSceneTransition || manager.isPaused ||
            SceneManager.GetActiveScene().name != scene) return;

        var sampleTrace = PerformanceTrace.BeginProgress();
        var save = GetLoadedSave(data, slot);
        if (boundVisit != visit)
        {
            boundVisit = visit;
            nextOffer = 0;
            nextProgressApply = 0;
            nextCommitScan = 0;
            refreshSceneBindings = true;
            using (PerformanceTrace.BeginSync(40)) BindSources(scene);
        }

        try
        {
            float now = Time.unscaledTime;
            SyncDirectProgress(save, manager, hero, player, scene, now);
            foreach (var movement in ProgressCatalog.MovementAbilities)
                if (MovementProgress.TryRecordNativeClaim(movement, player, save.Data, out bool receiptChanged) && receiptChanged)
                {
                    log($"[progress] nativeMovement.receipt slot={slot} id={movement.Id}");
                    if (!save.Committed.Contains(movement.Id) && save.Offers.IsDue(shared, movement.Id, now))
                        OfferClaim(save, movement.Id, now, nativeMovement: true);
                }

            if (!save.Saving && CanSave(manager) && StoryGateGuard.CanSaveProgress(manager, player, scene))
            {
                var markers = data.PersistentBools;
                foreach (var pair in bindings)
                {
                    var (pickup, marker) = pair.Value;
                    if (pickup != null && marker != null && Activated.GetValue(pickup) is true &&
                        !markers.GetValueOrDefault(marker.GetSceneName(), marker.GetId()))
                    {
                        marker.SaveState();
                        if (markers.GetValueOrDefault(marker.GetSceneName(), marker.GetId()))
                            log($"[progress] claim native slot={slot} source={pair.Key}");
                    }
                }
                MovementProgress.ReconcileNativeArrival(scene, player, save.Data, log);
            }

            if (now >= nextOffer)
            {
                nextOffer = now + 1;
                foreach (var id in save.Committed)
                    if (save.Offers.IsDue(shared, id, now) && CanOfferClaim(id, player, save))
                        OfferClaim(save, id, now);
                foreach (var movement in ProgressCatalog.MovementAbilities)
                    if (!save.Committed.Contains(movement.Id) && save.Offers.IsDue(shared, movement.Id, now) &&
                        MovementProgress.HasNativeClaimReceipt(movement, player, save.Data))
                        OfferClaim(save, movement.Id, now, nativeMovement: true);
            }

            StoryGateGuard.ObserveSave(slot, scene, player, data);

            if (hero.cState.dead || !hero.CanInput() || hero.controlReqlinquished || CollectableItemPickup.IsPickupPaused || GenericMessageCanvas.IsActive ||
                ShopMapProgress.IsShopOpen() || facility.IsBuying() || QuestProgress.IsInteractiveBusy() ||
                bindings.Values.Any(binding => binding.Pickup != null && PickupRoutine.GetValue(binding.Pickup) != null) ||
                worldMapPickups.Values.Any(group => group.Any(binding =>
                    binding.Pickup != null && PickupRoutine.GetValue(binding.Pickup) != null)) ||
                slabKeyPickups.Values.Any(binding => binding.Pickup != null && PickupRoutine.GetValue(binding.Pickup) != null)) return;

            ShowNextPopup(save);
            if (save.Saving || Time.unscaledTime < save.NextSave || !CanSave(manager) ||
                !StoryGateGuard.CanSaveProgress(manager, player, scene)) return;
            if (refreshSceneBindings && SharedItemProgress.CanApplyRemote(manager, player))
            {
                RefreshSceneBoundProgress(manager, player, data, scene);
                refreshSceneBindings = false;
            }
            if (pendingProgress.Count > 0 && Time.unscaledTime >= nextProgressApply)
            {
                nextProgressApply = Time.unscaledTime + 0.05f;
                using (PerformanceTrace.BeginSync(13))
                    ProcessPendingProgress(save, manager, hero, player, scene);
            }
            if (save.ClaimWarmupCursor < ProgressCatalog.AllIds().Length)
            {
                WarmClaimChecks(save, player);
                return;
            }
            if (Time.unscaledTime < nextCommitScan) return;
            nextCommitScan = Time.unscaledTime + 0.1f;

            foreach (var fragment in ProgressCatalog.Fragments)
                if (fragment.SourceType == FragmentSourceType.WorldPickup && fragment.Scene == scene)
                    FragmentProgress.CaptureNativeClaim(fragment, player, data);
            var forceCommitQuest = ProgressId.None;
            if (questProgress.HasPending && questProgress.TrySettleNext(slot, manager, player, data, scene,
                    (ProgressId rewardId, out ICollectableUIMsgItem? rewardPopup) =>
                        TryGrantSharedRewardFromQuest(save, rewardId, manager, hero, player, scene, out rewardPopup),
                    out var settledQuestId, out var questPopupId, out var questPopupItem))
            {
                forceCommitQuest = settledQuestId;
                if (questPopupId != ProgressId.None && questPopupItem != null)
                    save.PendingPopups[questPopupId] = questPopupItem;
                save.PendingPopups.TryAdd(settledQuestId, SharedProgressPopup.Create(settledQuestId));
            }

            var nativeAbilities = save.NativeAbilityBuffer;
            nativeAbilities.Clear();
            foreach (var ability in ProgressCatalog.GatedAbilities)
            {
                // A later native grant needs its own successful save even when eligibility is committed.
                if (!save.CommittedNativeAbilities.Contains(ability.Id) && GatedAbilityProgress.HasNativeGrant(ability, player, data))
                    nativeAbilities.Add(ability.Id);
            }

            var candidateSet = save.CandidateSet;
            var candidateBuffer = save.CandidateBuffer;
            candidateSet.Clear();
            candidateBuffer.Clear();
            using (PerformanceTrace.BeginSync(41))
            {
                foreach (var id in ProgressCatalog.AllIds())
                    if (!save.Committed.Contains(id) && HasClaim(id, player, data) && candidateSet.Add(id))
                    {
                        if (id == ProgressId.ToolDeepPearl)
                        {
                            // Also canonicalize older native saves with the unique tool unlocked.
                            RecordDeepPearlReceipt(data);
                            RefreshDeepPearlReturn();
                        }
                        if (id == ProgressId.KelpWayfinderStone) RecordKelpStone(data);
                        candidateBuffer.Add(id);
                    }
            }
            foreach (var id in nativeAbilities)
                if (candidateSet.Add(id)) candidateBuffer.Add(id);
            if (forceCommitQuest != ProgressId.None && candidateSet.Add(forceCommitQuest))
                candidateBuffer.Add(forceCommitQuest);
            if (candidateBuffer.Count != 0)
                SubmitSave(manager, save, candidateBuffer.ToArray(), nativeAbilities);
        }
        catch (Exception error)
        {
            save.NextSave = Time.unscaledTime + 1;
            nextProgressApply = Time.unscaledTime + 1;
            nextCommitScan = Time.unscaledTime + 1;
            log($"[progress] deferred slot={slot} reason={error.GetBaseException().Message}");
        }
        finally { sampleTrace.End(); }
    }

    private static bool IsDirectProgress(ProgressId id) =>
        id == ProgressId.Clawline || ProgressCatalog.GetSilkHeartLevel(id) > 0;

    private void SyncDirectProgress(LoadedSave save, GameManager manager, HeroController hero,
        PlayerData player, string scene, float now)
    {
        if (hero.cState.dead || !StoryGateGuard.CanApplyRemote(manager, player, scene)) return;

        // Advertise native fields as soon as the room is ready. A busy save, cutscene, or
        // a backlog of other rewards must not hold up these two unlocks for a new player.
        if (player.hasHarpoonDash && save.Offers.IsDue(shared, ProgressId.Clawline, now))
            OfferClaim(save, ProgressId.Clawline, now);
        foreach (var id in ProgressCatalog.SilkHeartLevels)
            if (player.silkRegenMax >= ProgressCatalog.GetSilkHeartLevel(id) && save.Offers.IsDue(shared, id, now))
                OfferClaim(save, id, now);

        if (shared.Contains(ProgressId.Clawline) && !player.hasHarpoonDash &&
            MovementProgress.TryGrant(MovementById[ProgressId.Clawline], manager, player, save.Data, scene, out var popup))
        {
            save.PendingPopups[ProgressId.Clawline] = popup;
            log($"[progress] applied sharedMovement slot={save.Slot} id={ProgressId.Clawline}");
        }

        foreach (var id in ProgressCatalog.SilkHeartLevels)
        {
            if (!shared.Contains(id)) continue;
            int level = ProgressCatalog.GetSilkHeartLevel(id);
            if (player.silkRegenMax < level)
            {
                player.SetInt(nameof(PlayerData.silkRegenMax), level);
                hero.RefreshSilk();
                log($"[progress] applied shared slot={save.Slot} id={id}");
            }
            break;
        }
    }

    private void QueueSharedProgress()
    {
        foreach (var id in shared.Claims)
            if (!IsDirectProgress(id)) pendingProgress.Enqueue(id);
        if (SceneData.instance is not { } data || PlayerData.instance is not { } player) return;
        // Older saves may only have an eligibility receipt for a Melody the room already shared.
        foreach (var melody in ProgressCatalog.Melodies)
            if (!player.GetBool(melody.Flag) && data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, melody.LegacyReceipt))
                pendingProgress.Enqueue(melody.Id);
    }

    private void ProcessPendingProgress(LoadedSave save, GameManager manager, HeroController hero,
        PlayerData player, string scene)
    {
        int inspected = 0;
        int limit = pendingProgress.Count;
        int attempted = 0;
        while (attempted < MaxSharedProgressPerSample && inspected < limit && pendingProgress.TryTake(out var id))
        {
            inspected++;
            if (retryProgressAt.TryGetValue(id, out float retryAt) && Time.unscaledTime < retryAt)
            {
                pendingProgress.Retry(id);
                continue;
            }

            attempted++;
            bool wasClaimed = HasClaim(id, player, save.Data);
            try
            {
                if (!TryApplySharedProgress(id, save, manager, hero, player, scene, out bool nativePopup, out float retryDelay))
                {
                    retryProgressAt[id] = Time.unscaledTime + retryDelay;
                    pendingProgress.Retry(id);
                    continue;
                }

                pendingProgress.Complete(id);
                retryProgressAt.Remove(id);
                if (wasClaimed || !HasClaim(id, player, save.Data)) continue;
                if (!nativePopup && !save.PendingPopups.ContainsKey(id))
                    save.PendingPopups.Add(id, SharedProgressPopup.Create(id));
                if (MovementById.ContainsKey(id))
                    log($"[progress] applied sharedMovement slot={save.Slot} id={id}");
                else if (EncounterDefeatCatalog.IsEncounterDefeat(id))
                    log($"[progress] applied encounter defeat slot={save.Slot} id={id}");
                else
                    log($"[progress] applied shared slot={save.Slot} id={id}");
            }
            catch
            {
                retryProgressAt[id] = Time.unscaledTime + SharedProgressRetrySeconds;
                pendingProgress.Retry(id);
                throw;
            }
        }
    }

    private void QueueSharedStationPopup(ProgressId id)
    {
        if (!BellwayById.ContainsKey(id) && !TubeById.ContainsKey(id)) return;
        if (!ready || !room.IsConnected || !shared.Contains(id) ||
            GameManager.instance is not { profileID: > 0 } manager || SceneData.instance is not { } data ||
            PlayerData.instance is not { } player || HasClaim(id, player, data)) return;

        GetLoadedSave(data, manager.profileID).PendingPopups.TryAdd(id, SharedProgressPopup.Create(id));
    }

    private bool TryApplySharedProgress(ProgressId id, LoadedSave save, GameManager manager,
        HeroController hero, PlayerData player, string scene, out bool nativePopup, out float retryDelay)
    {
        nativePopup = false;
        retryDelay = SharedProgressRetrySeconds;
        var data = save.Data;
        bool isMelody = MelodyById.TryGetValue(id, out var melody);
        if (!shared.Contains(id) &&
            !(isMelody && data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, melody.LegacyReceipt))) return true;

        // The room ledger outlives the stage visit. Do not grant a helper's
        // kill or upgrade via the progress retry path before they take the wish.
        if (id is ProgressId.BossTormentedTrobbio or ProgressId.ToolDazzleBindUpgraded &&
            !QuestProgress.HasTormentedWish(player) ||
            id is ProgressId.BossSavageBeastflyRematch or ProgressId.MaskQuestBeastflyHunt &&
            !Combat.BeastflyHunt.HasWish(player))
        {
            retryDelay = LongTermEncounterRetrySeconds;
            return false;
        }

        if (id is ProgressId.GreatGourmandCompleted or ProgressId.GreatGourmandPaleOil)
        {
            if (!StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;
            SampleGourmand(save, player, scene);
            return HasClaim(id, player, data);
        }

        if (QuestCatalog.TryGetById(id, out var quest))
        {
            if (quest.Policy != QuestSyncPolicy.AcceptGatedSettle) return true;
            return !questProgress.NeedsRoomCompletionRetry(save.Slot, id, player, data);
        }

        if (WorldMapById.TryGetValue(id, out var worldMap))
        {
            if (WorldMapProgress.HasClaim(worldMap, player))
            {
                facility.RefreshWorldMap(worldMap, manager, player);
                RefreshBoundWorldMapPickup(id, data);
                return true;
            }
            if (!StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;
            var item = WorldMapProgress.Resolve(worldMap);
            if (item == null || !WorldMapProgress.TryGrant(worldMap, item, manager, player, out var popup)) return false;
            save.PendingPopups[id] = popup;
            facility.RefreshWorldMap(worldMap, manager, player);
            RefreshBoundWorldMapPickup(id, data);
            return true;
        }

        if (SlabKeyById.TryGetValue(id, out var slabKey))
        {
            if (SlabKeyProgress.HasClaim(slabKey, player))
            {
                RefreshBoundFakeCollectablePickup(slabKeyPickups, id, data, "slab key");
                return true;
            }
            if (!StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;
            var item = SlabKeyProgress.Resolve(slabKey);
            if (item == null || !SlabKeyProgress.TryGrant(slabKey, item, manager, player, data, scene, out var popup)) return false;
            save.PendingPopups[id] = popup;
            RefreshBoundFakeCollectablePickup(slabKeyPickups, id, data, "slab key");
            return true;
        }

        if (ReelbugById.TryGetValue(id, out var reelbug))
        {
            if (ReelbugDepositProgress.HasClaim(reelbug, player)) return true;
            if (!StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;
            return ReelbugDepositProgress.TryApply(reelbug, player, scene);
        }

        if (id == ProgressId.LastJudgeGate)
        {
            if (room.RoomSyncEncounterDefeats == false) return true;
            if (room.RoomSyncEncounterDefeats != true) return false;
            if (LastJudgeGateProgress.HasClaim(player)) return true;
            if (!StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;
            nativePopup = true; // The shared state is a passage, with no collectable popup.
            return LastJudgeGateProgress.TryApply(manager, player, scene);
        }

        if (EncounterDefeatCatalog.TryGetById(id, out var encounter))
        {
            if (room.RoomSyncEncounterDefeats == false) return true;
            if (room.RoomSyncEncounterDefeats != true) return false;
            if (EncounterDefeatProgress.HasClaim(encounter, player, data)) return true;
            if (!StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;
            nativePopup = true; // Silent defeat state; no collectable popup storm.
            bool applied = EncounterDefeatProgress.TryApply(encounter, manager, player, data, scene, out bool longTermDefer);
            if (!applied && longTermDefer) retryDelay = LongTermEncounterRetrySeconds;
            return applied;
        }

        if (id == ProgressId.BayReturnWall)
        {
            if (BayReturnWallProgress.HasClaim(player, data)) return true;
            if (!StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;
            return BayReturnWallProgress.TryApply(manager, player, data, scene);
        }

        if (BayTravelAccessById.TryGetValue(id, out var travelFlag))
        {
            if (player.GetBool(travelFlag)) return true;
            if (!StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;
            if (id == ProgressId.BaySubmersibleShells && !player.GetBool("UnlockedBaySubmersible")) return false;
            manager.SetPlayerDataBool(travelFlag, true);
            return player.GetBool(travelFlag);
        }

        if (BellwayById.TryGetValue(id, out var station))
        {
            if (!SharedItemProgress.CanApplyRemote(manager, player)) return false;
            facility.Apply(station, manager, player);
            return HasClaim(id, player, data);
        }
        if (TubeById.TryGetValue(id, out var tube))
        {
            if (!SharedItemProgress.CanApplyRemote(manager, player)) return false;
            facility.Apply(tube, manager, player);
            return HasClaim(id, player, data);
        }
        if (BenchById.TryGetValue(id, out var bench))
        {
            if (!SharedItemProgress.CanApplyRemote(manager, player)) return false;
            facility.Apply(bench, manager, player, data);
            return HasClaim(id, player, data);
        }

        if (HasClaim(id, player, data))
        {
            if (id == ProgressId.KelpWayfinderStone) RecordKelpStone(data);
            if (id == ProgressId.ToolDeepPearl)
            {
                RecordDeepPearlReceipt(data);
                RefreshDeepPearlReturn();
            }
            if (id == ProgressId.ToolDustpilo) RefreshBayDustpiloPickup(data);
            return true;
        }

        if (GatedAbilityById.TryGetValue(id, out var gatedAbility))
        {
            GatedAbilityProgress.RecordEligibility(gatedAbility, player, data);
            return GatedAbilityProgress.HasEligibility(gatedAbility, data) ||
                GatedAbilityProgress.HasNativeGrant(gatedAbility, player, data);
        }

        if (isMelody)
        {
            if (!StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;
            manager.SetPlayerDataBool(melody.Flag, true);
            return player.GetBool(melody.Flag);
        }

        if (id == ProgressId.Journal)
        {
            if (!StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;
            player.SetBool(nameof(PlayerData.hasJournal), true);
            return player.hasJournal;
        }

        if (PickupById.TryGetValue(id, out var pickup))
        {
            if (id == ProgressId.KelpWayfinderStone && scene == pickup.Scene)
                return ReplayKelpStonePickup(save, pickup, manager, player, out nativePopup);
            if (scene == pickup.Scene && !bindings.ContainsKey(id)) return false;
            return GrantPickup(save, pickup, manager, player);
        }

        if (ShopCollectableById.TryGetValue(id, out var shopCollectable))
        {
            if (shopCollectable.WorldScene == scene && !bindings.ContainsKey(id)) return false;
            if (id == ProgressId.MansionBedroomKey && !player.GetBool("MetBayMansionAttendant")) return false;
            if (!SharedItemProgress.TryGrantShopCollectable(shopCollectable, manager, player, data, out var popup)) return false;
            save.PendingPopups[id] = popup;
            UpdateBoundPickupVisual(id);
            return true;
        }

        if (UpgradeById.TryGetValue(id, out var upgrade))
        {
            if (SharedItemProgress.TryGrantUpgrade(upgrade, manager, player, data, out var popup, out var block))
            {
                save.ReportedUnionBlocks.Remove("Upgrade:" + upgrade.Kind);
                save.PendingPopups[id] = popup;
                return true;
            }
            ReportUpgradeBlock(save, upgrade, player, block);
            return false;
        }

        if (FragmentById.TryGetValue(id, out var fragment))
        {
            if (FragmentProgress.TryGrant(fragment, manager, hero, player, data, scene, out bool upgraded, out var block))
            {
                save.ReportedUnionBlocks.Remove("Fragment:" + fragment.Kind);
                save.PendingPopups[id] = new FragmentPopup(fragment.Kind, upgraded);
                return true;
            }
            ReportFragmentBlock(save, fragment, player, block);
            return false;
        }

        if (ToolById.TryGetValue(id, out var tool))
        {
            if (id == ProgressId.ToolDeepPearl && scene == DeepPearlScene && Combat.BossOutcomeSync.BlueAngelLocalRewardPending)
                return false;
            if (tool.ReplacedBy != ProgressId.None && shared.Contains(tool.ReplacedBy) &&
                (tool.ReplacedBy != ProgressId.ToolDazzleBindUpgraded || QuestProgress.HasTormentedWish(player))) return false;
            if (!SharedItemProgress.TryGrantTool(tool, manager, player, out var popup)) return false;
            if (id == ProgressId.ToolDeepPearl)
            {
                RecordDeepPearlReceipt(data);
                RefreshDeepPearlReturn();
            }
            if (id == ProgressId.ToolDustpilo) RefreshBayDustpiloPickup(data);
            save.PendingPopups[id] = popup;
            return true;
        }

        if (FleaById.TryGetValue(id, out var flea))
        {
            bool granted = FleaProgress.TryGrant(flea, manager, player, scene);
            if (granted) log($"[progress] granted flea slot={save.Slot} id={id} scene={scene}");
            return granted;
        }

        if (UnlockById.TryGetValue(id, out var unlock))
        {
            if (!UnlockProgress.TryGrant(unlock, manager, player, scene, out var popup)) return false;
            save.PendingPopups[id] = popup;
            return true;
        }

        if (MovementById.TryGetValue(id, out var movement))
        {
            if (!MovementProgress.TryGrant(movement, manager, player, data, scene, out var popup)) return false;
            if (id == ProgressId.ClingGrip && scene == "Bone_18") Combat.BattleEncounter.OnSharedClingGrip(player, data);
            save.PendingPopups[id] = popup;
            return true;
        }

        if (id == ProgressId.DivingBellKey)
        {
            if (!StoryGateGuard.CanApplyRemote(manager, player, scene) ||
                !DivingBellKeyProgress.TryGrantRemote(player, data, scene, out var key)) return false;
            save.PendingPopups[id] = key;
            return true;
        }

        if (ShopMapById.TryGetValue(id, out var shopMap))
        {
            if (!StoryGateGuard.CanApplyRemote(manager, player, scene)) return false;
            var item = ShopMapProgress.Resolve(shopMap);
            if (item == null || !ShopMapProgress.TryGrant(shopMap, item, manager, player, out var popup)) return false;
            save.PendingPopups[id] = popup;
            return true;
        }

        log($"[progress] no shared grant route id={id}");
        return true;
    }

    private void RefreshSceneBoundProgress(GameManager manager, PlayerData player, SceneData data, string scene)
    {
        if (scene == ProgressCatalog.KelpStoneScene && HasKelpStoneReceipt(data)) RecordKelpStone(data);
        string baseScene = GameManager.GetBaseSceneName(scene);
        foreach (var source in ProgressCatalog.Bellways)
            if (source.Scene == scene && shared.Contains(source.Id) && FacilityProgress.HasClaim(source, player))
                facility.Apply(source, manager, player);
        foreach (var source in ProgressCatalog.Tubes)
            if (source.Scene == scene && shared.Contains(source.Id) && FacilityProgress.HasClaim(source, player))
                facility.Apply(source, manager, player);
        foreach (var source in ProgressCatalog.Benches)
            if (source.Scene == baseScene && shared.Contains(source.Id) && FacilityProgress.HasClaim(source, data))
                facility.Apply(source, manager, player, data);
        foreach (var source in ProgressCatalog.WorldMaps)
            if (source.MatchesScene(scene) && shared.Contains(source.Id) && WorldMapProgress.HasClaim(source, player))
            {
                facility.RefreshWorldMap(source, manager, player);
                RefreshBoundWorldMapPickup(source.Id, data);
            }
        foreach (var source in ProgressCatalog.SlabKeys)
            if (source.Scene == baseScene && shared.Contains(source.Id) && SlabKeyProgress.HasClaim(source, player))
                RefreshBoundFakeCollectablePickup(slabKeyPickups, source.Id, data, "slab key");
        if (scene == BayDustpiloScene && SharedItemProgress.HasToolClaim(ToolById[ProgressId.ToolDustpilo]))
            RefreshBayDustpiloPickup(data);
    }

    private void ReportUpgradeBlock(LoadedSave save, UpgradeSource upgrade, PlayerData player, UnionGrantBlock block)
    {
        if (block == UnionGrantBlock.None) return;
        var claims = ProgressCatalog.Upgrades.Where(u => u.Kind == upgrade.Kind && SharedItemProgress.HasUpgradeClaim(u, player, save.Data))
            .Select(u => u.Id.ToString());
        if (upgrade.Kind == UpgradeKind.ToolPouch && SharedItemProgress.RetiredPouchCount(player, save.Data) != 0)
            claims = claims.Append($"{ProgressId.ToolPouchBellhart}(retired)");
        ReportUnionBlock(save, "Upgrade:" + upgrade.Kind, upgrade.Id, block, $"level={player.GetInt(upgrade.PlayerDataInt)}",
            FragmentRules.UpgradeCap(upgrade.Kind), claims);
    }

    private void ReportFragmentBlock(LoadedSave save, FragmentSource fragment, PlayerData player, UnionGrantBlock block)
    {
        if (block == UnionGrantBlock.None) return;
        bool mask = fragment.Kind == FragmentKind.Mask;
        var claims = ProgressCatalog.Fragments.Where(f => f.Kind == fragment.Kind && FragmentProgress.HasClaim(f, player, save.Data))
            .Select(f => f.Id.ToString());
        ReportUnionBlock(save, "Fragment:" + fragment.Kind, fragment.Id, block,
            $"limit={(mask ? player.maxHealthBase : player.silkMax)} remainder={(mask ? player.heartPieces : player.silkSpoolParts)}",
            FragmentRules.SourceLimit(fragment.Kind), claims);
    }

    private void ReportUnionBlock(LoadedSave save, string group, ProgressId pending, UnionGrantBlock block,
        string nativeState, int cap, IEnumerable<string> sources)
    {
        var claims = sources.ToArray();
        string state = $"reason={block} {nativeState} cap={cap} known={claims.Length} receipts=[{string.Join(",", claims)}]";
        if (save.ReportedUnionBlocks.TryGetValue(group, out var previous) && previous == state) return;
        save.ReportedUnionBlocks[group] = state;
        log($"[progress] union-blocked slot={save.Slot} kind={group} pending={pending} {state}");
        if (block != UnionGrantBlock.AtCap)
            room.Api?.UiManager.ChatBox?.AddMessage($"SilkConnect 存档 {save.Slot} 的 {group} 来源无法核对。该类共享奖励暂缓，请保留存档并查看 BepInEx 日志中的 union-blocked。");
    }

    private static void WarmClaimChecks(LoadedSave save, PlayerData player)
    {
        // Spread first use of the native claim readers across clean gameplay frames.
        // This does not delay event-triggered grants; it only prepares the later save scan.
        using var trace = PerformanceTrace.BeginSync(42);
        long started = Stopwatch.GetTimestamp();
        long budget = Math.Max(1, Stopwatch.Frequency / 1000);
        var ids = ProgressCatalog.AllIds();
        do
        {
            var id = ids[save.ClaimWarmupCursor++];
            _ = HasClaim(id, player, save.Data);
        }
        while (save.ClaimWarmupCursor < ids.Length && Stopwatch.GetTimestamp() - started < budget);
    }

    private LoadedSave GetLoadedSave(SceneData data, int slot)
    {
        if (loaded == null || !ReferenceEquals(loaded.Data, data) || loaded.Slot != slot)
        {
            loaded = new LoadedSave(data, slot);
            boundVisit = 0;
            nextOffer = 0;
            nextProgressApply = 0;
            nextCommitScan = 0;
            refreshSceneBindings = true;
            QueueSharedProgress();
        }
        return loaded;
    }

    private bool DeferSharedMapPurchase(ShopMapSource source, ShopItem item, Action? complete)
    {
        if (!ready || !room.IsConnected || !shared.Contains(source.Id) ||
            GameManager.instance is not { profileID: > 0 } manager || SceneData.instance is not { } data) return false;
        var save = GetLoadedSave(data, manager.profileID);
        // The native confirmation waits on this callback. Do not charge while an earlier
        // save is still serializing, and do not mutate the save until that writer releases it.
        save.MapPurchases.Enqueue((source, item, SceneManager.GetActiveScene(), complete));
        log($"[progress] queued map confirmation slot={save.Slot} id={source.Id} saveBusy={save.Saving || !CanSave(manager)}");
        return true;
    }

    private bool DeferSharedShopPurchase(ProgressId id, ShopItem item, Action? complete)
    {
        if (!ready || !room.IsConnected || !shared.Contains(id) ||
            GameManager.instance is not { profileID: > 0 } manager || SceneData.instance is not { } data) return false;
        var save = GetLoadedSave(data, manager.profileID);
        save.SharedShopPurchases.Enqueue((id, item, SceneManager.GetActiveScene(), complete));
        log($"[progress] queued shop confirmation slot={save.Slot} id={id} saveBusy={save.Saving || !CanSave(manager)}");
        return true;
    }

    internal void TickMapPurchase()
    {
        if (loaded is not { } save || (save.MapPurchases.Count == 0 && save.SharedShopPurchases.Count == 0) ||
            GameManager._instance is not { } manager) return;
        if (!ReferenceEquals(save.Data, SceneData.instance) || manager.profileID != save.Slot)
        {
            save.MapPurchases.Clear();
            save.SharedShopPurchases.Clear();
            return;
        }
        if (manager.GameState != GameState.PLAYING || manager.IsInSceneTransition || manager.isPaused ||
            PlayerData.instance is not { } player) return;

        string scene = SceneManager.GetActiveScene().name;
        if (!StoryGateGuard.CanApplyRemote(manager, player, scene) ||
            !StoryGateGuard.CanSaveProgress(manager, player, scene)) return;

        if (save.MapPurchases.Count > 0)
        {
            var purchase = save.MapPurchases.Peek();
            var source = purchase.Source;
            if (!ShopMapProgress.HasClaim(source, player))
            {
                if (save.Saving || Time.unscaledTime < save.NextSave || !CanSave(manager)) return;
                var item = purchase.Item != null ? purchase.Item : ShopMapProgress.Resolve(source);
                if (item == null || !ShopMapProgress.TryGrant(source, item, manager, player, out var popup)) return;
                save.PendingPopups.Add(source.Id, popup);
            }
            save.MapPurchases.Dequeue();
            // A native dialog is scoped to its original scene instance.
            if (purchase.Scene == SceneManager.GetActiveScene()) purchase.Complete?.Invoke();
            log($"[progress] completed map confirmation slot={save.Slot} id={source.Id}");
            TryCommitDeferredPurchase(manager, save, source.Id);
            return;
        }

        if (save.SharedShopPurchases.Count > 0 && HeroController.instance is { } hero)
        {
            var purchase = save.SharedShopPurchases.Peek();
            bool claimed = SharedItemProgress.HasShopItemClaim(purchase.Id, player, save.Data);
            if (!claimed)
            {
                if (save.Saving || Time.unscaledTime < save.NextSave || !CanSave(manager)) return;
                claimed = SharedItemProgress.TryGrantShopItem(purchase.Id, purchase.Item, manager, hero, player, save.Data,
                    scene, out var popup, out var block);
                if (claimed)
                {
                    save.PendingPopups.Add(purchase.Id, popup);
                    UpdateBoundPickupVisual(purchase.Id);
                }
                else if (block != UnionGrantBlock.None)
                {
                    foreach (var upgrade in ProgressCatalog.Upgrades)
                        if (upgrade.Id == purchase.Id) ReportUpgradeBlock(save, upgrade, player, block);
                    foreach (var fragment in ProgressCatalog.Fragments)
                        if (fragment.Id == purchase.Id) ReportFragmentBlock(save, fragment, player, block);
                }
            }
            save.SharedShopPurchases.Dequeue();
            if (purchase.Scene == SceneManager.GetActiveScene()) purchase.Complete?.Invoke();
            if (!claimed) return;
            log($"[progress] completed shop confirmation slot={save.Slot} id={purchase.Id}");
            TryCommitDeferredPurchase(manager, save, purchase.Id);
        }
    }

    private void TryCommitDeferredPurchase(GameManager manager, LoadedSave save, ProgressId id)
    {
        if (save.Saving || !CanSave(manager) || save.Committed.Contains(id) ||
            (PlayerData.instance is { } player && !StoryGateGuard.CanSaveProgress(manager, player, SceneManager.GetActiveScene().name)))
            return;
        try
        {
            SubmitSave(manager, save, new[] { id }, new List<ProgressId>());
        }
        catch (Exception error)
        {
            save.NextSave = Time.unscaledTime + 1;
            log($"[progress] deferred slot={save.Slot} reason={error.GetBaseException().Message}");
        }
    }

    private static bool CanSave(GameManager manager) => manager.profileID > 0 && CheatManager.AllowSaving &&
        !DemoHelper.IsDemoMode && !manager.gameConfig.disableSaveGame && Platform.Current != null &&
        Platform.Current.IsSaveStoreMounted && SaveTask.GetValue(null) == null;

    private void OfferClaim(LoadedSave save, ProgressId id, float now, bool nativeMovement = false)
    {
        save.Offers.Offered(id, now);
        room.OfferProgress(id);
        if (nativeMovement) log($"[progress] offered nativeMovement slot={save.Slot} id={id}");
    }

    private bool CanOfferClaim(ProgressId id, PlayerData player, LoadedSave save)
    {
        if (EncounterDefeatCatalog.IsEncounterDefeat(id))
        {
            if (room.RoomSyncEncounterDefeats != true) return false;
            if (id == ProgressId.LastJudgeGate) return LastJudgeGateProgress.CanOffer(player);
            return EncounterDefeatCatalog.TryGetById(id, out var encounter) &&
                EncounterDefeatProgress.CanOffer(encounter, player, save.Data);
        }
        foreach (var ability in ProgressCatalog.GatedAbilities)
            if (ability.Id == id)
                return save.CommittedNativeAbilities.Contains(id) && GatedAbilityProgress.HasNativeGrant(ability, player, save.Data);
        return HasClaim(id, player, save.Data);
    }

    internal static bool HasClaim(ProgressId id, PlayerData player, SceneData scene)
    {
        if (id == ProgressId.Journal) return player.hasJournal;
        if (id == ProgressId.DivingBellKey) return DivingBellKeyProgress.HasClaim(player, scene);
        int silkHeartLevel = ProgressCatalog.GetSilkHeartLevel(id);
        if (silkHeartLevel > 0) return player.silkRegenMax >= silkHeartLevel;
        if (GatedAbilityById.TryGetValue(id, out var ability))
            return GatedAbilityProgress.HasNativeGrant(ability, player, scene) || GatedAbilityProgress.HasEligibility(ability, scene);
        if (MelodyById.TryGetValue(id, out var melody)) return player.GetBool(melody.Flag);
        if (id == ProgressId.GreatGourmandCompleted) return player.QuestCompletionData.GetData(GourmandProgress.QuestName).IsCompleted;
        if (id == ProgressId.GreatGourmandPaleOil) return GourmandProgress.HasOil(player, scene);
        if (id == ProgressId.KelpWayfinderStone) return HasKelpStoneReceipt(scene);
        if (PickupById.TryGetValue(id, out var pickup))
            return scene.PersistentBools.GetValueOrDefault(pickup.Scene, pickup.Marker) ||
                (pickup.PlayerDataBool != null && player.GetBool(pickup.PlayerDataBool)) ||
                (pickup.LinkedQuest != null && player.QuestCompletionData.GetData(pickup.LinkedQuest).IsCompleted) ||
                scene.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, pickup.ReceiptKey);
        if (ShopCollectableById.TryGetValue(id, out var shop)) return SharedItemProgress.HasShopCollectableClaim(shop, player, scene);
        if (UpgradeById.TryGetValue(id, out var upgrade)) return SharedItemProgress.HasUpgradeClaim(upgrade, player, scene);
        if (FragmentById.TryGetValue(id, out var fragment)) return FragmentProgress.HasClaim(fragment, player, scene);
        if (ToolById.TryGetValue(id, out var tool)) return SharedItemProgress.HasToolClaim(tool);
        if (FleaById.TryGetValue(id, out var flea)) return player.GetBool(flea.Flag);
        if (UnlockById.TryGetValue(id, out var unlock)) return UnlockProgress.HasClaim(unlock, player);
        if (MovementById.TryGetValue(id, out var movement)) return MovementProgress.HasClaim(movement, player);
        if (ShopMapById.TryGetValue(id, out var shopMap)) return ShopMapProgress.HasClaim(shopMap, player);
        if (WorldMapById.TryGetValue(id, out var worldMap)) return WorldMapProgress.HasClaim(worldMap, player);
        if (ReelbugById.TryGetValue(id, out var reelbug)) return ReelbugDepositProgress.HasClaim(reelbug, player);
        if (id == ProgressId.LastJudgeGate) return LastJudgeGateProgress.HasClaim(player);
        if (EncounterDefeatCatalog.TryGetById(id, out var encounter)) return EncounterDefeatProgress.HasClaim(encounter, player, scene);
        if (id == ProgressId.BayReturnWall) return BayReturnWallProgress.HasClaim(player, scene);
        if (BayTravelAccessById.TryGetValue(id, out var travelFlag)) return player.GetBool(travelFlag);
        if (BellwayById.TryGetValue(id, out var station)) return FacilityProgress.HasClaim(station, player);
        if (TubeById.TryGetValue(id, out var tube)) return FacilityProgress.HasClaim(tube, player);
        if (BenchById.TryGetValue(id, out var bench)) return FacilityProgress.HasClaim(bench, scene);
        if (SlabKeyById.TryGetValue(id, out var slabKey)) return SlabKeyProgress.HasClaim(slabKey, player);
        return QuestCatalog.TryGetById(id, out var quest) && QuestProgress.HasClaim(quest, player);
    }

    private static Dictionary<ProgressId, TSource> Index<TSource>(IEnumerable<TSource> sources, Func<TSource, ProgressId> getId)
    {
        var index = new Dictionary<ProgressId, TSource>();
        foreach (var source in sources) index.Add(getId(source), source);
        return index;
    }

    private bool TryGrantSharedRewardFromQuest(LoadedSave save, ProgressId rewardId, GameManager manager,
        HeroController hero, PlayerData player, string scene, out ICollectableUIMsgItem? popup)
    {
        popup = null;
        if (HasClaim(rewardId, player, save.Data)) return false;

        if (MovementById.TryGetValue(rewardId, out var movement))
            return MovementProgress.TryGrant(movement, manager, player, save.Data, scene, out popup);

        if (PickupById.TryGetValue(rewardId, out var pickup))
            return GrantPickup(save, pickup, manager, player);

        if (UpgradeById.TryGetValue(rewardId, out var upgrade))
        {
            if (!SharedItemProgress.TryGrantUpgrade(upgrade, manager, player, save.Data, out var upgradePopup, out var block))
            {
                ReportUpgradeBlock(save, upgrade, player, block);
                return false;
            }
            popup = upgradePopup;
            return true;
        }

        if (FragmentById.TryGetValue(rewardId, out var fragment))
        {
            if (!FragmentProgress.TryGrant(fragment, manager, hero, player, save.Data, scene, out bool upgraded, out var block))
            {
                ReportFragmentBlock(save, fragment, player, block);
                return false;
            }
            popup = new FragmentPopup(fragment.Kind, upgraded);
            return true;
        }

        if (ToolById.TryGetValue(rewardId, out var tool))
        {
            if (tool.ReplacedBy != ProgressId.None && shared.Contains(tool.ReplacedBy)) return false;
            if (!SharedItemProgress.TryGrantTool(tool, manager, player, out var toolPopup)) return false;
            popup = toolPopup;
            return true;
        }

        return false;
    }

    private void SampleGourmand(LoadedSave save, PlayerData player, string scene)
    {
        var quest = GourmandProgress.Resolve();
        if (quest == null || quest.RewardItem is not CollectableItem oil) return;
        bool receivedCompletion = shared.Contains(ProgressId.GreatGourmandCompleted);
        bool wantsReward = shared.Contains(ProgressId.GreatGourmandPaleOil) ||
            (receivedCompletion && quest.IsAccepted && !quest.IsCompleted);
        if (wantsReward && !GourmandProgress.HasOil(player, save.Data) && GourmandProgress.TryGrantOil(oil, save.Data, false))
            save.PendingPopups.Add(ProgressId.GreatGourmandPaleOil, oil);

        if (receivedCompletion && GourmandProgress.HasOil(player, save.Data) && GourmandProgress.TryComplete(quest, player))
        {
            log($"[progress] completed remotely slot={save.Slot} quest={GourmandProgress.QuestName} scene={scene}");
            GourmandProgress.MarkRewardCollected(player, scene);
            save.PendingPopups.TryAdd(ProgressId.GreatGourmandCompleted,
                SharedProgressPopup.Create(ProgressId.GreatGourmandCompleted));
        }
    }

    // Both shared sources and scoped quest rewards use the same one-unit mutation.
    // Source identity lives in the native scene data saved alongside the inventory.
    internal static bool TryGrantCollectable(CollectableItem item, SceneData data, string scene, string marker, bool nativePopup)
    {
        var markers = data.PersistentBools;
        if (markers.GetValueOrDefault(scene, marker) || !item.CanGetMore()) return false;
        var receipt = new PersistentItemData<bool> { SceneName = scene, ID = marker, Value = true };
        bool hadEntry = markers.TryGetValue(scene, marker, out var previous);
        var before = item.SaveData;
        int amount = item.CollectedAmount;
        try
        {
            markers.SetValue(receipt);
            item.Get(nativePopup);
            if (item.CollectedAmount == amount + 1) return true;
        }
        catch
        {
            Restore();
            throw;
        }
        Restore();
        return false;

        void Restore()
        {
            item.SaveData = before;
            if (hadEntry) markers.SetValue(previous);
            else markers.Remove(scene, marker);
        }
    }

    private bool ReplayKelpStonePickup(LoadedSave save, PickupSource source, GameManager manager, PlayerData player,
        out bool nativePopup)
    {
        nativePopup = false;
        if (!SharedItemProgress.CanApplyRemote(manager, player) || !player.GetBool("defeatedKelpPirateCrew")) return false;
        var pickup = UnityEngine.Object.FindObjectsByType<CollectableItemPickup>(FindObjectsSortMode.None)
            .FirstOrDefault(candidate => candidate.isActiveAndEnabled && TryMatchKelpStone(candidate, out _));
        if (pickup == null || PickupRoutine.GetValue(pickup) != null) return false;
        PickupInstant.Invoke(pickup, null);
        if (!HasKelpStoneReceipt(save.Data)) return false;
        nativePopup = PickupShowsPopup.GetValue(pickup) is true;
        if (!nativePopup && CollectableItemManager.GetItemByName(source.Item) is { } item)
            save.PendingPopups[source.Id] = item;
        log("[progress] replayed native Bay Wayfinder Stone pickup");
        return true;
    }

    private bool GrantPickup(LoadedSave save, PickupSource definition, GameManager manager, PlayerData player)
    {
        if (!SharedItemProgress.CanApplyRemote(manager, player)) return false;
        var item = CollectableItemManager.GetItemByName(definition.Item);
        if (item == null || !TryGrantCollectable(item, save.Data, definition.Scene, definition.Marker, false)) return false;

        if (definition.PlayerDataBool != null)
            manager.SetPlayerDataBool(definition.PlayerDataBool, true);
        if (definition.LinkedQuest != null)
        {
            save.Data.PersistentBools.SetValue(new PersistentItemData<bool>
            {
                SceneName = ProgressCatalog.ReceiptScene, ID = definition.ReceiptKey, Value = true
            });
        }
        if (definition.Id == ProgressId.KelpWayfinderStone) RecordKelpStone(save.Data);
        CollectableItemManager.IncrementVersion();
        save.PendingPopups[definition.Id] = item;
        UpdateBoundPickupVisual(definition.Id);
        return true;
    }

    private void UpdateBoundPickupVisual(ProgressId id)
    {
        if (!bindings.TryGetValue(id, out var binding)) return;
        // Update the loaded object's native marker before SaveLevelState can read it again.
        binding.Marker.SetValueOverride(true);
        try { UpdatePickup.Invoke(binding.Pickup, new object[] { true }); }
        catch (Exception error) { log($"[progress] pickup visual callback failed: {error.GetBaseException().Message}"); }
    }

    private void RefreshBoundWorldMapPickup(ProgressId id, SceneData data)
    {
        if (!worldMapPickups.TryGetValue(id, out var pickups)) return;
        foreach (var binding in pickups)
            RefreshBoundFakeCollectablePickup(binding, data, "world map");
    }

    private void RefreshBoundFakeCollectablePickup(
        Dictionary<ProgressId, (CollectableItemPickup Pickup, PersistentBoolItem? Marker)> map,
        ProgressId id, SceneData data, string kind)
    {
        if (map.TryGetValue(id, out var binding)) RefreshBoundFakeCollectablePickup(binding, data, kind);
    }

    private void RefreshBoundFakeCollectablePickup(
        (CollectableItemPickup Pickup, PersistentBoolItem? Marker) binding, SceneData data, string kind)
    {
        if (binding.Pickup == null || !binding.Pickup.gameObject.activeInHierarchy) return;
        if (binding.Marker != null)
        {
            _ = binding.Marker.ItemData;
            binding.Marker.SetValueOverride(true);
            if (!binding.Marker.GetIsSemiPersistent())
            {
                data.PersistentBools.SetValue(new PersistentItemData<bool>
                {
                    SceneName = binding.Marker.GetSceneName(), ID = binding.Marker.GetId(), Value = true
                });
            }
        }
        try { UpdatePickup.Invoke(binding.Pickup, new object[] { true }); }
        catch (Exception error) { log($"[progress] {kind} pickup visual callback failed: {error.GetBaseException().Message}"); }
    }

    private void SubmitSave(GameManager manager, LoadedSave save, ProgressId[] candidates, List<ProgressId> nativeAbilities)
    {
        save.Saving = true;
        try
        {
            manager.SaveGame(success =>
            {
                if (success && ReferenceEquals(interruptKeyCommitFor, save.Data) &&
                    save.PendingPopups.ContainsKey(ProgressId.CoralBellshrineKey) &&
                    candidates.Contains(ProgressId.CoralBellshrineKey))
                {
                    interruptKeyCommitFor = null;
                    log($"[progress] probe.nativeWriteComplete slot={save.Slot} id={ProgressId.CoralBellshrineKey}");
                    // Keep this test save suspended before local acknowledgement until QA ends the process.
                    return;
                }
                save.Saving = false;
                if (!ReferenceEquals(loaded, save) || !ReferenceEquals(SceneData.instance, save.Data) ||
                    manager.profileID != save.Slot) return;
                if (!success)
                {
                    save.NextSave = Time.unscaledTime + 1;
                    log($"[progress] save failed slot={save.Slot}");
                    return;
                }
                foreach (var id in candidates)
                {
                    if (!HasClaim(id, PlayerData.instance, save.Data)) continue;
                    save.Committed.Add(id);
                    if (tracedReceipts.TryGetValue(id, out long receipt))
                    {
                        tracedReceipts.Remove(id);
                        PerformanceTrace.Mark(17, 10, (long)id);
                        PerformanceTrace.Mark(17, 11, System.Diagnostics.Stopwatch.GetTimestamp() - receipt);
                    }
                    if (save.PendingPopups.TryGetValue(id, out var item))
                    {
                        save.PendingPopups.Remove(id);
                        save.Popups.Enqueue((id, item));
                        if (item is CollectableItem collectable)
                        {
                            string unit = id == ProgressId.CoralBellshrineKey ? "keys" : "amount";
                            log($"[progress] applied slot={save.Slot} fact={id} {unit}={collectable.CollectedAmount}");
                        }
                        else if (item is FragmentPopup) log($"[progress] applied fragment slot={save.Slot} fact={id}");
                        else if (item is ToolItem) log($"[progress] applied tool slot={save.Slot} fact={id}");
                        else log($"[progress] applied unlock slot={save.Slot} fact={id}");
                    }
                }
                foreach (var ability in ProgressCatalog.GatedAbilities)
                    if (nativeAbilities.Contains(ability.Id) && GatedAbilityProgress.HasNativeGrant(ability, PlayerData.instance, save.Data))
                        save.CommittedNativeAbilities.Add(ability.Id);
                log($"[progress] committed slot={save.Slot} ids={string.Join(",", candidates)}");
            });
        }
        catch
        {
            save.Saving = false;
            throw;
        }
    }

    private void ShowNextPopup(LoadedSave save)
    {
        if (save.Popups.Count == 0 || Time.unscaledTime < save.NextPopup) return;
        var (id, item) = save.Popups.Peek();
        save.NextPopup = Time.unscaledTime + 0.75f;
        if (item is IInventoryAtlasPopup atlasPopup && !atlasPopup.TryPrepare(out string? failure) && failure == null)
            return;
        if (item is not SharedProgressPopup && item.GetUIMsgSprite() == null)
        {
            var fallback = SharedProgressPopup.Create(id, item.GetUIMsgName());
            if (!((IInventoryAtlasPopup)fallback).TryPrepare(out _)) return;
            item = fallback;
        }
        var popup = CollectableUIMsg.Spawn(item, null, false);
        if (popup == null) return; // Keep the item queued until the native popup spawns.
        save.Popups.Dequeue();
        log($"[progress] popup slot={save.Slot} id={id} name=\"{item.GetUIMsgName()}\" sprite={item.GetUIMsgSprite()?.name ?? "<missing>"}");
    }

    private void BindSources(string scene)
    {
        bindings.Clear();
        worldMapPickups.Clear();
        slabKeyPickups.Clear();
        bayDustpiloPickup = null;
        // Inspect the hierarchy only in scenes with a catalogued native pickup.
        string baseScene = GameManager.GetBaseSceneName(scene);
        if (scene != BayDustpiloScene && !ProgressCatalog.Pickups.Any(source => scene == source.Scene) &&
            !ProgressCatalog.ShopCollectables.Any(source => scene == source.WorldScene && source.WorldPath != null) &&
            !ProgressCatalog.WorldMaps.Any(source => source.MatchesScene(scene)) &&
            !ProgressCatalog.SlabKeys.Any(source => baseScene == source.Scene)) return;

        var pickups = SceneManager.GetActiveScene().GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<CollectableItemPickup>(true)).ToArray();

        if (scene == BayDustpiloScene && pickups.FirstOrDefault(IsBayDustpiloPickup) is { } dustpilo)
            bayDustpiloPickup = (dustpilo, Persistent.GetValue(dustpilo) as PersistentBoolItem);

        foreach (var definition in ProgressCatalog.Pickups)
        {
            if (scene != definition.Scene) continue;
            var pickup = pickups.FirstOrDefault(candidate => candidate.Item != null &&
                candidate.Item.name == definition.Item && definition.MatchesPath(TransformPath.PathOf(candidate.transform)));
            if (pickup != null && TryMatchPickup(pickup, out var match))
                bindings.Add(definition.Id, (pickup, match.Marker));
            else
                log($"[progress] native source unresolved id={definition.Id}");
        }

        foreach (var shop in ProgressCatalog.ShopCollectables)
        {
            if (shop.WorldScene == null || shop.WorldPath == null || scene != shop.WorldScene) continue;
            var pickup = pickups.FirstOrDefault(candidate => candidate.Item != null &&
                candidate.Item.name == shop.Item && TransformPath.PathOf(candidate.transform) == shop.WorldPath);
            if (pickup != null && TryMatchPickup(pickup, out var match))
                bindings.Add(shop.Id, (pickup, match.Marker));
        }

        foreach (var map in ProgressCatalog.WorldMaps)
        {
            if (!map.MatchesScene(scene)) continue;
            var mapPickups = pickups.Where(candidate => WorldMapProgress.Matches(map, candidate.Item as PlayerDataCollectable))
                .Select(pickup => (pickup, Persistent.GetValue(pickup) as PersistentBoolItem)).ToArray();
            if (mapPickups.Length != 0) worldMapPickups.Add(map.Id, mapPickups);
        }

        foreach (var slabKey in ProgressCatalog.SlabKeys)
        {
            if (baseScene != slabKey.Scene) continue;
            var pickup = pickups.FirstOrDefault(candidate => SlabKeyProgress.TryMatchItem(candidate.Item, out var matched) &&
                matched.Id == slabKey.Id);
            if (pickup == null) continue;
            var marker = Persistent.GetValue(pickup) as PersistentBoolItem;
            slabKeyPickups.Add(slabKey.Id, (pickup, marker != null ? marker : null));
        }
    }
}
#endif
