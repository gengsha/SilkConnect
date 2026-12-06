#if WITH_SSMP
using System;
using System.Collections.Generic;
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
        internal int ReconcilePhase, FacilityCursor;

        internal LoadedSave(SceneData data, int slot) => (Data, Slot) = (data, slot);
    }

    private readonly struct PickupMatch
    {
        internal readonly PersistentBoolItem Marker;
        internal readonly string? PlayerDataBool;
        internal readonly string? ReceiptKey;

        internal PickupMatch(PersistentBoolItem marker, string? playerDataBool, string? receiptKey) =>
            (Marker, PlayerDataBool, ReceiptKey) = (marker, playerDataBool, receiptKey);
    }

    private static readonly FieldInfo Persistent = AccessTools.Field(typeof(CollectableItemPickup), "persistent");
    private static readonly FieldInfo Activated = AccessTools.Field(typeof(CollectableItemPickup), "activatedSave");
    private static readonly FieldInfo PickupRoutine = AccessTools.Field(typeof(CollectableItemPickup), "pickupRoutine");
    private static readonly FieldInfo SaveTask = AccessTools.Field(typeof(SaveDataUtility), "_runningSaveTask");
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
    private static readonly Dictionary<ProgressId, ShopMapSource> ShopMapById = Index(ProgressCatalog.ShopMaps, source => source.Id);
    private static readonly Dictionary<ProgressId, WorldMapSource> WorldMapById = Index(ProgressCatalog.WorldMaps, source => source.Id);
    private static readonly Dictionary<ProgressId, BellwaySource> BellwayById = Index(ProgressCatalog.Bellways, source => source.Id);
    private static readonly Dictionary<ProgressId, TubeSource> TubeById = Index(ProgressCatalog.Tubes, source => source.Id);
    private static readonly Dictionary<ProgressId, BenchSource> BenchById = Index(ProgressCatalog.Benches, source => source.Id);
    private static readonly Dictionary<ProgressId, SlabKeySource> SlabKeyById = Index(ProgressCatalog.SlabKeys, source => source.Id);
    private readonly Queue<ProgressId> reconcileQueue = new();
    private readonly HashSet<ProgressId> queuedReconcile = new();
    private readonly Dictionary<ProgressId, long> tracedReceipts = new();
    private readonly RoomClient room;
    private readonly Action<string> log;
    private readonly ProgressLedger shared = new();
    private readonly FacilityProgress facility;
    private readonly QuestProgress questProgress;
    private readonly Dictionary<ProgressId, (CollectableItemPickup Pickup, PersistentBoolItem Marker)> bindings = new();
    private readonly Dictionary<ProgressId, (CollectableItemPickup Pickup, PersistentBoolItem? Marker)> worldMapPickups = new();
    private readonly Dictionary<ProgressId, (CollectableItemPickup Pickup, PersistentBoolItem? Marker)> slabKeyPickups = new();
    private LoadedSave? loaded;
    private SceneData? interruptKeyCommitFor;
    private float nextOffer;
    private float nextReconcile;
    private int boundVisit;
    private bool reconcileAll = true;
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
        facility = new FacilityProgress(harmony, id => ready && room.IsConnected && shared.Contains(id), log);
        questProgress = new QuestProgress(harmony, id => ready && room.IsConnected && shared.Contains(id), log);
        StoryGateGuard.Install(harmony, log);
        harmony.Patch(AccessTools.Method(typeof(CollectableItemPickup), "DoPickupAction"),
            prefix: new HarmonyMethod(typeof(ProgressRuntime), nameof(BeforeNativePickup)),
            postfix: new HarmonyMethod(typeof(ProgressRuntime), nameof(AfterNativePickup)));
    }

    private static bool BeforeNativePickup(CollectableItemPickup __instance, ref bool __result,
        out (PickupMatch? Match, int Amount) __state)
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
        if (SceneData.instance is not { } data || !TryMatchPickup(__instance, out var match) ||
            __instance.Item is not CollectableItem item) return true;
        var marker = match.Marker;
        bool alreadyClaimed = data.PersistentBools.GetValueOrDefault(marker.GetSceneName(), marker.GetId()) ||
            (match.PlayerDataBool != null && PlayerData.instance != null && PlayerData.instance.GetBool(match.PlayerDataBool)) ||
            (match.ReceiptKey != null && data.PersistentBools.GetValueOrDefault(ProgressCatalog.ReceiptScene, match.ReceiptKey));
        if (alreadyClaimed)
        {
            __result = true; // The native caller still closes its interaction.
            return false;
        }
        __state = (match, item.CollectedAmount);
        return true;
    }

    private static void AfterNativePickup(CollectableItemPickup __instance, bool __result,
        (PickupMatch? Match, int Amount) __state)
    {
        if (!__result || __state.Match is not { } match || __instance.Item is not CollectableItem item ||
            item.CollectedAmount != __state.Amount + 1 || SceneData.instance is not { } data) return;
        var marker = match.Marker;
        marker.SetValueOverride(true);
        data.PersistentBools.SetValue(new PersistentItemData<bool>
        {
            SceneName = marker.GetSceneName(), ID = marker.GetId(), Value = true
        });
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

    private static bool TryMatchPickup(CollectableItemPickup pickup, out PickupMatch match)
    {
        match = default;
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
        tracedReceipts.Clear();
        reconcileQueue.Clear();
        queuedReconcile.Clear();
        reconcileAll = false;
        nextOffer = 0;
        nextReconcile = 0;
        boundVisit = 0;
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

    internal void Receive(ProgressPacket packet)
    {
        if (packet.Id == ProgressId.None)
        {
            if (!ready) log("[progress] sharing enabled=True");
            ready = true;
            reconcileAll = true;
        }
        else if (shared.Merge(packet.Id))
        {
            if (PerformanceTrace.Enabled) tracedReceipts[packet.Id] = System.Diagnostics.Stopwatch.GetTimestamp();
            if (queuedReconcile.Add(packet.Id)) reconcileQueue.Enqueue(packet.Id);
            log($"[progress] received id={packet.Id}");
            questProgress.OnRoomCompleted(packet.Id);
        }
    }

    internal void Sample(int visit, string scene, int slot)
    {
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
            reconcileAll = true;
            nextReconcile = 0;
            BindSources(scene);
        }

        try
        {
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

            if (Time.unscaledTime >= nextOffer)
            {
                nextOffer = Time.unscaledTime + 1;
                foreach (var id in save.Committed)
                    if (!shared.Contains(id) && CanOfferClaim(id, player, save)) room.OfferProgress(id);
            }

            StoryGateGuard.ObserveSave(slot, scene, player, data);

            if (hero.cState.dead || !hero.CanInput() || hero.controlReqlinquished || CollectableItemPickup.IsPickupPaused || GenericMessageCanvas.IsActive ||
                ShopMapProgress.IsShopOpen() || facility.IsBuying() || QuestProgress.IsInteractiveBusy() ||
                bindings.Values.Any(binding => binding.Pickup != null && PickupRoutine.GetValue(binding.Pickup) != null) ||
                worldMapPickups.Values.Any(binding => binding.Pickup != null && PickupRoutine.GetValue(binding.Pickup) != null) ||
                slabKeyPickups.Values.Any(binding => binding.Pickup != null && PickupRoutine.GetValue(binding.Pickup) != null)) return;

            ShowNextPopup(save);
            if (save.Saving || Time.unscaledTime < save.NextSave || !CanSave(manager) ||
                !StoryGateGuard.CanSaveProgress(manager, player, scene)) return;
            if (!reconcileAll && reconcileQueue.Count == 0 && Time.unscaledTime < nextReconcile) return;
            reconcileAll = false;
            reconcileQueue.Clear();
            queuedReconcile.Clear();
            nextReconcile = Time.unscaledTime + 0.1f;

            bool canApplyRemote = StoryGateGuard.CanApplyRemote(manager, player, scene);

            // The native save worker serializes live PlayerData and SceneData references. Start
            // the entire mutation on the game thread between saves, before submitting a new one.
            using var reconcileTrace = PerformanceTrace.BeginSync(13);
            // Revisit every category; claims stay in the room ledger until saved.
            // One category per pass avoids granting every reward class in one frame.
            int phase = save.ReconcilePhase;
            save.ReconcilePhase = (phase + 1) % 17;
            var forceCommitQuest = ProgressId.None;
            if (phase == 0)
            {
                if (canApplyRemote && !player.hasJournal && shared.Contains(ProgressId.Journal))
                    player.SetBool(nameof(PlayerData.hasJournal), true);
            }

            if (phase == 1)
            {
                foreach (var definition in ProgressCatalog.Pickups)
                {
                    if (!shared.Contains(definition.Id) || HasClaim(definition.Id, player, data)) continue;
                    bool here = scene == definition.Scene;
                    if (here && !bindings.ContainsKey(definition.Id)) continue;
                    if (GrantPickup(save, definition, manager, player)) break;
                }
            }

            if (phase == 2)
            {
                foreach (var shop in ProgressCatalog.ShopCollectables)
                {
                    if (!shared.Contains(shop.Id) || SharedItemProgress.HasShopCollectableClaim(shop, player, data)) continue;
                    bool here = shop.WorldScene != null && scene == shop.WorldScene;
                    if (here && !bindings.ContainsKey(shop.Id)) continue;
                    if (!SharedItemProgress.TryGrantShopCollectable(shop, manager, player, data, out var popup)) continue;
                    save.PendingPopups.Add(shop.Id, popup);
                    UpdateBoundPickupVisual(shop.Id);
                    break;
                }
            }

            if (phase == 3)
            {
                foreach (var upgrade in ProgressCatalog.Upgrades)
                {
                    if (!shared.Contains(upgrade.Id)) continue;
                    if (SharedItemProgress.TryGrantUpgrade(upgrade, manager, player, data, out var popup, out var block))
                    {
                        save.ReportedUnionBlocks.Remove("Upgrade:" + upgrade.Kind);
                        save.PendingPopups.Add(upgrade.Id, popup);
                        break;
                    }
                    ReportUpgradeBlock(save, upgrade, player, block);
                }
            }

            if (phase == 4)
            {
                if (canApplyRemote && (shared.Contains(ProgressId.GreatGourmandCompleted) || shared.Contains(ProgressId.GreatGourmandPaleOil)))
                    SampleGourmand(save, player, scene);
            }

            if (phase == 5)
            {
                questProgress.SyncRoomCompletions(slot, shared, player, data);
                if (questProgress.TrySettleNext(slot, manager, player, data, scene,
                        (ProgressId rewardId, out ICollectableUIMsgItem? rewardPopup) =>
                            TryGrantSharedRewardFromQuest(save, rewardId, manager, hero, player, scene, out rewardPopup),
                        out var settledQuestId, out var questPopupId, out var questPopupItem))
                {
                    forceCommitQuest = settledQuestId;
                    if (questPopupId != ProgressId.None && questPopupItem != null)
                        save.PendingPopups[questPopupId] = questPopupItem;
                }
            }

            if (phase == 6)
            {
                foreach (var fragment in ProgressCatalog.Fragments)
                {
                    if (fragment.SourceType == FragmentSourceType.WorldPickup && fragment.Scene == scene)
                        FragmentProgress.CaptureNativeClaim(fragment, player, data);
                }

                foreach (var fragment in ProgressCatalog.Fragments)
                {
                    if (!shared.Contains(fragment.Id)) continue;
                    if (FragmentProgress.TryGrant(fragment, manager, hero, player, data, scene, out bool upgraded, out var block))
                    {
                        save.ReportedUnionBlocks.Remove("Fragment:" + fragment.Kind);
                        save.PendingPopups.Add(fragment.Id, new FragmentPopup(fragment.Kind, upgraded));
                        break;
                    }
                    ReportFragmentBlock(save, fragment, player, block);
                }
            }

            if (phase == 7)
            {
                foreach (var tool in ProgressCatalog.Tools)
                {
                    if (!shared.Contains(tool.Id)) continue;
                    if (tool.ReplacedBy != ProgressId.None && shared.Contains(tool.ReplacedBy)) continue;
                    if (!SharedItemProgress.TryGrantTool(tool, manager, player, out var popup)) continue;
                    save.PendingPopups.Add(tool.Id, popup);
                    break;
                }
            }

            if (phase == 8)
            {
                foreach (var flea in ProgressCatalog.Fleas)
                {
                    if (!shared.Contains(flea.Id) || !FleaProgress.TryGrant(flea, manager, player, scene)) continue;
                    log($"[progress] granted flea slot={slot} id={flea.Id} scene={scene}");
                    break;
                }
            }

            if (phase == 9)
            {
                foreach (var unlock in ProgressCatalog.Unlocks)
                {
                    if (!shared.Contains(unlock.Id) || !UnlockProgress.TryGrant(unlock, manager, player, scene, out var popup)) continue;
                    save.PendingPopups.Add(unlock.Id, popup);
                    break;
                }
            }

            if (phase == 10)
            {
                foreach (var movement in ProgressCatalog.MovementAbilities)
                {
                    if (!shared.Contains(movement.Id) || !MovementProgress.TryGrant(movement, manager, player, save.Data, scene, out var popup)) continue;
                    save.PendingPopups.Add(movement.Id, popup);
                    break;
                }
            }

            if (phase == 11)
            {
                if (canApplyRemote && shared.Contains(ProgressId.DivingBellKey) && DivingBellKeyProgress.TryGrantRemote(player, data, scene, out var dockKey))
                    save.PendingPopups[ProgressId.DivingBellKey] = dockKey;
            }

            if (phase == 12)
            {
                if (canApplyRemote)
                {
                    foreach (var map in ProgressCatalog.ShopMaps)
                    {
                        if (!shared.Contains(map.Id) || ShopMapProgress.HasClaim(map, player)) continue;
                        var item = ShopMapProgress.Resolve(map);
                        if (item == null || !ShopMapProgress.TryGrant(map, item, manager, player, out var popup)) continue;
                        save.PendingPopups[map.Id] = popup;
                        break;
                    }

                    foreach (var slabKey in ProgressCatalog.SlabKeys)
                    {
                        if (!shared.Contains(slabKey.Id) || SlabKeyProgress.HasClaim(slabKey, player)) continue;
                        var item = SlabKeyProgress.Resolve(slabKey);
                        if (item == null || !SlabKeyProgress.TryGrant(slabKey, item, manager, player, data, scene, out var popup)) continue;
                        save.PendingPopups[slabKey.Id] = popup;
                        RefreshBoundFakeCollectablePickup(slabKeyPickups, slabKey.Id, data, "slab key");
                        break;
                    }
                }
            }

            if (phase == 13)
            {
                foreach (var slabKey in ProgressCatalog.SlabKeys)
                {
                    if (!shared.Contains(slabKey.Id) || !SlabKeyProgress.HasClaim(slabKey, player)) continue;
                    RefreshBoundFakeCollectablePickup(slabKeyPickups, slabKey.Id, data, "slab key");
                }
            }

            if (phase == 14)
            {
                foreach (var map in ProgressCatalog.WorldMaps)
                {
                    if (!shared.Contains(map.Id) || WorldMapProgress.HasClaim(map, player)) continue;
                    var item = WorldMapProgress.Resolve(map);
                    if (item == null || !WorldMapProgress.TryGrant(map, item, manager, player, out var popup)) continue;
                    save.PendingPopups.Add(map.Id, popup);
                    facility.RefreshWorldMap(map, manager, player);
                    RefreshBoundWorldMapPickup(map.Id, data);
                    break;
                }
            }

            if (phase == 15)
            {
                foreach (var map in ProgressCatalog.WorldMaps)
                {
                    if (!shared.Contains(map.Id) || !WorldMapProgress.HasClaim(map, player)) continue;
                    facility.RefreshWorldMap(map, manager, player);
                    RefreshBoundWorldMapPickup(map.Id, data);
                }
            }

            if (phase == 16)
            {
                if (SharedItemProgress.CanApplyRemote(manager, player))
                {
                    int total = ProgressCatalog.Bellways.Length + ProgressCatalog.Tubes.Length + ProgressCatalog.Benches.Length;
                    for (int checkedCount = 0; checkedCount < total; checkedCount++)
                    {
                        int index = save.FacilityCursor;
                        save.FacilityCursor = (index + 1) % total;
                        if (index < ProgressCatalog.Bellways.Length)
                        {
                            var source = ProgressCatalog.Bellways[index];
                            if (!shared.Contains(source.Id)) continue;
                            facility.Apply(source, manager, player);
                        }
                        else if ((index -= ProgressCatalog.Bellways.Length) < ProgressCatalog.Tubes.Length)
                        {
                            var source = ProgressCatalog.Tubes[index];
                            if (!shared.Contains(source.Id)) continue;
                            facility.Apply(source, manager, player);
                        }
                        else
                        {
                            var source = ProgressCatalog.Benches[index - ProgressCatalog.Tubes.Length];
                            if (!shared.Contains(source.Id)) continue;
                            facility.Apply(source, manager, player, data);
                        }
                        break;
                    }
                }
            }

            var nativeAbilities = save.NativeAbilityBuffer;
            nativeAbilities.Clear();
            foreach (var ability in ProgressCatalog.GatedAbilities)
            {
                if (shared.Contains(ability.Id)) GatedAbilityProgress.RecordEligibility(ability, player, data);
                // A later native grant needs its own successful save even when eligibility is committed.
                if (!save.CommittedNativeAbilities.Contains(ability.Id) && GatedAbilityProgress.HasNativeGrant(ability, player, data))
                    nativeAbilities.Add(ability.Id);
            }

            var candidateSet = save.CandidateSet;
            var candidateBuffer = save.CandidateBuffer;
            candidateSet.Clear();
            candidateBuffer.Clear();
            foreach (var id in ProgressCatalog.AllIds())
                if (!save.Committed.Contains(id) && HasClaim(id, player, data) && candidateSet.Add(id))
                    candidateBuffer.Add(id);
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
            nextReconcile = Time.unscaledTime + 1;
            log($"[progress] deferred slot={slot} reason={error.GetBaseException().Message}");
        }
        finally { sampleTrace.End(); }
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

    private LoadedSave GetLoadedSave(SceneData data, int slot)
    {
        if (loaded == null || !ReferenceEquals(loaded.Data, data) || loaded.Slot != slot)
        {
            loaded = new LoadedSave(data, slot);
            boundVisit = 0;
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

    private static bool CanOfferClaim(ProgressId id, PlayerData player, LoadedSave save)
    {
        foreach (var ability in ProgressCatalog.GatedAbilities)
            if (ability.Id == id)
                return save.CommittedNativeAbilities.Contains(id) && GatedAbilityProgress.HasNativeGrant(ability, player, save.Data);
        return HasClaim(id, player, save.Data);
    }

    internal static bool HasClaim(ProgressId id, PlayerData player, SceneData scene)
    {
        if (id == ProgressId.Journal) return player.hasJournal;
        if (id == ProgressId.DivingBellKey) return DivingBellKeyProgress.HasClaim(player, scene);
        if (GatedAbilityById.TryGetValue(id, out var ability))
            return GatedAbilityProgress.HasNativeGrant(ability, player, scene) || GatedAbilityProgress.HasEligibility(ability, scene);
        if (id == ProgressId.GreatGourmandCompleted) return player.QuestCompletionData.GetData(GourmandProgress.QuestName).IsCompleted;
        if (id == ProgressId.GreatGourmandPaleOil) return GourmandProgress.HasOil(player, scene);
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

    private void RefreshBoundWorldMapPickup(ProgressId id, SceneData data) =>
        RefreshBoundFakeCollectablePickup(worldMapPickups, id, data, "world map");

    private void RefreshBoundFakeCollectablePickup(
        Dictionary<ProgressId, (CollectableItemPickup Pickup, PersistentBoolItem? Marker)> map,
        ProgressId id, SceneData data, string kind)
    {
        if (!map.TryGetValue(id, out var binding) || binding.Pickup == null ||
            !binding.Pickup.gameObject.activeInHierarchy) return;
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
        if (item is IInventoryAtlasPopup nativeAtlasPopup && !nativeAtlasPopup.TryPrepare(out string? failure))
        {
            if (failure != null)
            {
                save.Popups.Dequeue();
                log($"[progress] popup unavailable slot={save.Slot} id={id} reason={failure}");
            }
            return;
        }
        var popup = CollectableUIMsg.Spawn(item, null, false);
        if (popup == null) return; // The native stack is temporarily full.
        save.Popups.Dequeue();
        log(item is IInventoryAtlasPopup || item is ToolItem ||
            ProgressCatalog.Unlocks.Any(source => source.Id == id) ||
            ProgressCatalog.ShopMaps.Any(source => source.Id == id) ||
            ProgressCatalog.WorldMaps.Any(source => source.Id == id) ||
            ProgressCatalog.SlabKeys.Any(source => source.Id == id)
            ? $"[progress] popup slot={save.Slot} id={id} name=\"{popup.DisplayingItem.GetUIMsgName()}\" sprite={popup.DisplayingItem.GetUIMsgSprite()?.name ?? "<missing>"}"
            : $"[progress] popup slot={save.Slot} id={id}");
    }

    private void BindSources(string scene)
    {
        bindings.Clear();
        worldMapPickups.Clear();
        slabKeyPickups.Clear();
        var pickups = SceneManager.GetActiveScene().GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<CollectableItemPickup>(true)).ToArray();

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
            var pickup = pickups.FirstOrDefault(candidate => WorldMapProgress.TryMatchItem(candidate.Item, out var matched) &&
                matched.Id == map.Id);
            if (pickup == null) continue;
            var marker = Persistent.GetValue(pickup) as PersistentBoolItem;
            worldMapPickups.Add(map.Id, (pickup, marker != null ? marker : null));
        }

        foreach (var slabKey in ProgressCatalog.SlabKeys)
        {
            if (GameManager.GetBaseSceneName(scene) != slabKey.Scene) continue;
            var pickup = pickups.FirstOrDefault(candidate => SlabKeyProgress.TryMatchItem(candidate.Item, out var matched) &&
                matched.Id == slabKey.Id);
            if (pickup == null) continue;
            var marker = Persistent.GetValue(pickup) as PersistentBoolItem;
            slabKeyPickups.Add(slabKey.Id, (pickup, marker != null ? marker : null));
        }
    }
}
#endif
