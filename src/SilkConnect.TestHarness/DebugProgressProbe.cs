using System;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

internal static class DebugProgressProbe
{
    private static CollectableItemPickup[] Pickups() => SceneManager.GetActiveScene().GetRootGameObjects()
        .SelectMany(root => root.GetComponentsInChildren<CollectableItemPickup>(true)).ToArray();

    private static CollectableItem Metal() => CollectableItemManager.GetItemByName("Tool Metal")
        ?? throw new InvalidOperationException("Native Tool Metal was not resolved.");

    private static CollectableItem Key() => CollectableItemManager.GetItemByName("Simple Key")
        ?? throw new InvalidOperationException("Native Simple Key was not resolved.");

    private static CollectableItem Locket() => CollectableItemManager.GetItemByName("Crest Socket Unlocker")
        ?? throw new InvalidOperationException("Native Memory Locket was not resolved.");

    private static CollectableItem PaleOil() => CollectableItemManager.GetItemByName("Pale_Oil")
        ?? throw new InvalidOperationException("Native Pale Oil was not resolved.");

    private static PlayMakerFSM? MetalChest() => SceneManager.GetActiveScene().GetRootGameObjects()
        .Where(root => root.name == DeepDocksChest).SelectMany(root => root.GetComponents<PlayMakerFSM>())
        .SingleOrDefault(fsm => fsm.FsmName == "Chest Control");

    private const string DeepDocksScene = "Dock_03";
    private const string DeepDocksChest = "City Shard Chest";

    internal static JObject Read() => new()
    {
        ["scene"] = SceneManager.GetActiveScene().name,
        ["heroCanInput"] = HeroController.instance?.CanInput(),
        ["heroControlRelinquished"] = HeroController.instance?.controlReqlinquished,
        ["pickupPaused"] = CollectableItemPickup.IsPickupPaused,
        ["messageActive"] = GenericMessageCanvas.IsActive,
        ["journal"] = PlayerData.instance.hasJournal,
        ["simpleKeys"] = Key().CollectedAmount,
        ["craftmetal"] = Metal().CollectedAmount,
        ["memoryLockets"] = Locket().CollectedAmount,
        ["metalAndLocketReceipts"] = ReadMetalAndLocketReceipts(),
        ["docksMetalReceipt"] = SceneData.instance.PersistentBools.GetValueOrDefault("Dock_03", "Collectable Item Pickup"),
        ["docksChestOpened"] = SceneData.instance.PersistentBools.GetValueOrDefault(DeepDocksScene, DeepDocksChest),
        ["chestState"] = SceneManager.GetActiveScene().name == DeepDocksScene ? MetalChest()?.ActiveStateName : null,
        ["liveChestOpened"] = SceneManager.GetActiveScene().name == DeepDocksScene
            ? MetalChest()?.GetComponent<PersistentBoolItem>()?.GetCurrentValue() : null,
        ["paleOil"] = PaleOil().CollectedAmount,
        ["vaultsOilReceipt"] = SceneData.instance.PersistentBools.GetValueOrDefault("Library_03", "Collectable Item Pickup"),
        ["stepsMetalReceipt"] = SceneData.instance.PersistentBools.GetValueOrDefault("Coral_32", "Collectable Item Pickup - Tool Metal"),
        ["underworksMetalReceipt"] = SceneData.instance.PersistentBools.GetValueOrDefault("Under_19b", "Collectable Item Pickup - Tool Metal"),
        ["coralKeyReceipt"] = SceneData.instance.PersistentBools.GetValueOrDefault("Bellshrine_Coral", "Collectable Item Pickup"),
        ["pickups"] = new JArray(Pickups().Select(pickup =>
        {
            var marker = Traverse.Create(pickup).Field<PersistentBoolItem>("persistent").Value;
            return new JObject
            {
                ["path"] = DebugCombatProbe.PathOf(pickup.transform),
                ["item"] = pickup.Item?.name,
                ["active"] = pickup.isActiveAndEnabled,
                ["markerScene"] = marker != null ? marker.GetSceneName() : null,
                ["markerId"] = marker != null ? marker.GetId() : null,
                ["semiPersistent"] = marker != null && marker.GetIsSemiPersistent(),
                ["saved"] = marker != null && SceneData.instance.PersistentBools.GetValueOrDefault(marker.GetSceneName(), marker.GetId())
            };
        }))
    };

#if WITH_SSMP
    internal static JObject PopupClaims(string ids)
    {
        var claims = new JObject();
        foreach (string name in ids.Split(','))
        {
            if (!Enum.TryParse<Progress.ProgressId>(name, out var id) || !Progress.ProgressCatalog.Contains(id))
                throw new ArgumentException($"Unknown shared progress ID '{name}'.");
            claims.Add(name, Progress.ProgressRuntime.HasClaim(id, PlayerData.instance, SceneData.instance));
        }
        return claims;
    }

    internal static JObject DepositPopupTestReelbug()
    {
        var player = PlayerData.instance;
        if (!Progress.ReelbugDepositProgress.TryApply("Reelbug Angel", player, SceneManager.GetActiveScene().name))
            throw new InvalidOperationException("The mansion's native reelbug board is not ready.");
        return PopupClaims("ReelbugAngel");
    }

    internal static JObject Bellways(string command)
    {
        var scene = SceneManager.GetActiveScene();
        var player = PlayerData.instance;
        var station = Progress.ProgressCatalog.Bellways.SingleOrDefault(source => source.Scene == scene.name);
        var tolls = station.Id != Progress.ProgressId.None
            ? Progress.FacilityProgress.FindTolls(scene, station).Where(toll => toll.isActiveAndEnabled).ToArray()
            : Array.Empty<PlayMakerFSM>();
        if (command == "@progress-bellway-open")
        {
            var toll = tolls.FirstOrDefault(t => t.ActiveStateName == "Inert");
            if (toll == null || Progress.FacilityProgress.HasClaim(station, player))
                throw new InvalidOperationException("Station has no locked native toll.");
            toll.SendEvent("INTERACT");
        }
        var prompt = tolls.Select(Progress.FacilityProgress.PromptOf).FirstOrDefault(fsm => fsm != null);
        var dialogue = AccessTools.Field(typeof(DialogueYesNoBox), "_instance").GetValue(null) as DialogueYesNoBox;
        var pendingYes = dialogue != null && AccessTools.Field(typeof(YesNoBox), "currentYes").GetValue(dialogue) is Action;
        string? inactiveYes = dialogue != null && pendingYes
            ? AccessTools.PropertyGetter(typeof(DialogueYesNoBox), "InactiveYesText").Invoke(dialogue, null) as string : null;
        if (command is "@progress-bellway-confirm" or "@progress-bellway-cancel")
        {
            if (prompt?.ActiveStateName != "Confirm" || dialogue == null || !pendingYes)
                throw new InvalidOperationException("Station has no native confirmation.");
            if (command == "@progress-bellway-confirm" && !string.IsNullOrEmpty(inactiveYes))
                throw new InvalidOperationException("Native confirmation cannot accept the current price.");
            AccessTools.Method(typeof(YesNoBox), command == "@progress-bellway-confirm" ? "SelectYes" : "SelectNo")
                .Invoke(dialogue, null);
        }

        return new JObject
        {
            ["scene"] = scene.name,
            ["rosaries"] = player.geo,
            ["unlockedFastTravel"] = player.UnlockedFastTravel,
            ["unlockedFastTravelTeleport"] = player.UnlockedFastTravelTeleport,
            ["defeatedBellBeast"] = player.defeatedBellBeast,
            ["travelling"] = player.travelling,
            ["heroCanInput"] = HeroController.instance.CanInput(),
            ["heroControlRelinquished"] = HeroController.instance.controlReqlinquished,
            ["nativeYesReady"] = pendingYes && string.IsNullOrEmpty(inactiveYes),
            ["childState"] = prompt?.ActiveStateName,
            ["tolls"] = new JArray(tolls.Select(toll =>
            {
                var gate = toll.FsmVariables.FindFsmGameObject("Floor Gate")?.Value;
                var cost = toll.FsmVariables.FindFsmObject("Cost Reference")?.Value as CostReference;
                var floor = gate != null ? gate.GetComponent<Gate>() : null;
                var floorCollision = gate != null ? gate.transform.Find("No_clamber_collider")?.GetComponent<BoxCollider2D>() : null;
                return new JObject { ["name"] = toll.name, ["state"] = toll.ActiveStateName,
                    ["cost"] = cost != null ? cost.Value : null,
                    ["floorClosed"] = floor != null ? AccessTools.Field(typeof(Gate), "isClosed").GetValue(floor) as bool? : null,
                    ["floorColliderY"] = floorCollision != null && floorCollision.isActiveAndEnabled ? floorCollision.bounds.center.y : null };
            })),
            ["owned"] = new JArray(Progress.ProgressCatalog.Bellways.Where(source => Progress.FacilityProgress.HasClaim(source, player))
                .Select(source => source.Id.ToString()))
        };
    }

    internal static JObject Benches(string command)
    {
        var scene = SceneManager.GetActiveScene();
        var player = PlayerData.instance;
        var data = SceneData.instance;
        var source = Progress.ProgressCatalog.Benches.SingleOrDefault(bench => bench.Scene == scene.name);
        var toll = source.Id != Progress.ProgressId.None ? Progress.FacilityProgress.FindTolls(scene, source).SingleOrDefault() : null;
        var bench = toll != null ? Progress.FacilityProgress.BenchOf(toll) : null;
        var rest = bench != null ? bench.GetComponentsInChildren<PlayMakerFSM>(true).SingleOrDefault(fsm =>
            fsm.name == "RestBench" && fsm.FsmName == "Bench Control") : null;
        if (command == "@progress-bench-open")
        {
            if (toll == null || !toll.isActiveAndEnabled || toll.ActiveStateName != "Inert" || bench == null || bench.IsBenchBroken)
                throw new InvalidOperationException("No usable locked bench toll.");
            toll.SendEvent("INTERACT");
        }
        var prompt = toll != null ? Progress.FacilityProgress.PromptOf(toll) : null;
        var dialogue = AccessTools.Field(typeof(DialogueYesNoBox), "_instance").GetValue(null) as DialogueYesNoBox;
        var pendingYes = dialogue != null && AccessTools.Field(typeof(YesNoBox), "currentYes").GetValue(dialogue) is Action;
        string? inactiveYes = dialogue != null && pendingYes
            ? AccessTools.PropertyGetter(typeof(DialogueYesNoBox), "InactiveYesText").Invoke(dialogue, null) as string : null;
        if (command is "@progress-bench-confirm" or "@progress-bench-cancel")
        {
            if (prompt?.ActiveStateName != "Confirm" || dialogue == null || !pendingYes)
                throw new InvalidOperationException("Bench has no native confirmation.");
            if (command == "@progress-bench-confirm" && !string.IsNullOrEmpty(inactiveYes))
                throw new InvalidOperationException("Native confirmation cannot accept the current price.");
            AccessTools.Method(typeof(YesNoBox), command == "@progress-bench-confirm" ? "SelectYes" : "SelectNo")
                .Invoke(dialogue, null);
        }
        else if (command is "@progress-bench-sit" or "@progress-bench-stand")
        {
            bool sit = command == "@progress-bench-sit";
            if (rest == null || !rest.isActiveAndEnabled || rest.ActiveStateName != (sit ? "Idle" : "Resting"))
                throw new InvalidOperationException("Bench cannot perform the requested native interaction.");
            rest.SendEvent(sit ? "UP PRESSED" : "GET UP");
        }

        var marker = toll != null ? toll.GetComponent<PersistentBoolItem>() : null;
        var cost = toll != null ? toll.FsmVariables.FindFsmObject("Cost Reference")?.Value as CostReference : null;
        return new JObject
        {
            ["scene"] = scene.name,
            ["rosaries"] = player.geo,
            ["atBench"] = player.atBench,
            ["respawnScene"] = player.respawnScene,
            ["respawnMarker"] = player.respawnMarkerName,
            ["respawnType"] = player.respawnType,
            ["heroControlRelinquished"] = HeroController.instance.controlReqlinquished,
            ["nativeYesReady"] = pendingYes && string.IsNullOrEmpty(inactiveYes),
            ["childState"] = prompt?.ActiveStateName,
            ["tollState"] = toll != null ? toll.ActiveStateName : null,
            ["tollActive"] = toll != null && toll.isActiveAndEnabled,
            ["benchBroken"] = bench != null ? bench.IsBenchBroken : null,
            ["restActive"] = rest != null && rest.isActiveAndEnabled,
            ["restState"] = rest != null ? rest.ActiveStateName : null,
            ["markerScene"] = marker != null ? marker.GetSceneName() : null,
            ["markerId"] = marker != null ? marker.GetId() : null,
            ["cost"] = cost != null ? cost.Value : null,
            ["owned"] = new JArray(Progress.ProgressCatalog.Benches.Where(item => Progress.FacilityProgress.HasClaim(item, data))
                .Select(item => item.Id.ToString()))
        };
    }

    internal static JObject Maps(string command)
    {
        var scene = SceneManager.GetActiveScene();
        var player = PlayerData.instance;
        var moss = Progress.ProgressCatalog.ShopMaps.Single(source => source.Id == Progress.ProgressId.MapMossGrotto);
        var owner = scene.name == "Bone_04" ? scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<ShopOwner>(true))
            .SingleOrDefault(npc => npc.name == "Mapper NPC") : null;
        var dialogue = owner != null ? owner.GetComponents<PlayMakerFSM>().Single(fsm => fsm.FsmName == "Dialogue") : null;
        var shop = owner != null ? AccessTools.Field(typeof(ShopOwnerBase), "_spawnedShop").GetValue(null) is ShopMenuStock active
            && active != null ? active.gameObject : null : null;
        var fsms = shop != null ? shop.GetComponentsInChildren<PlayMakerFSM>(true) : Array.Empty<PlayMakerFSM>();
        var shopControl = fsms.SingleOrDefault(fsm => fsm.isActiveAndEnabled && fsm.FsmName == "shop_control");
        var list = fsms.SingleOrDefault(fsm => fsm.isActiveAndEnabled && fsm.FsmName == "Item List Control");
        var confirm = fsms.SingleOrDefault(fsm => fsm.isActiveAndEnabled && fsm.FsmName == "Confirm Control" &&
            fsm.FsmVariables.FindFsmGameObject("Item GameObject") != null);
        var stock = list != null ? list.GetComponent<ShopMenuStock>() : null;
        if (command == "@progress-map-open")
        {
            if (owner == null || !owner.isActiveAndEnabled || dialogue == null || !dialogue.isActiveAndEnabled ||
                !owner.Stock.Any(item => Progress.ShopMapProgress.Matches(moss, item) && item.IsAvailable))
                throw new InvalidOperationException("The active Bone_04 Shakra must have the Moss Grotto map in stock.");
            if (player.geo < 40) CurrencyManager.AddGeoQuietly(40 - player.geo); // Disposable test fixture only.
            dialogue.Fsm.SetState("Shop Up");
        }
        if (command == "@progress-map-select")
        {
            if (list?.ActiveStateName != "Idle" || stock == null) throw new InvalidOperationException("Native shop is not ready.");
            int index = Enumerable.Range(0, stock.GetItemCount()).Single(i => Progress.ShopMapProgress.Matches(moss,
                stock.GetItemGameObject(i).GetComponent<ShopItemStats>().Item));
            if (!stock.CanBuy(index)) throw new InvalidOperationException("Native shop reports that the map cannot be bought.");
            list.FsmVariables.FindFsmInt("Current Item").Value = index;
            list.SendEvent("UI CONFIRM");
        }
        var selection = confirm?.FsmVariables.FindFsmGameObject("Item GameObject")?.Value;
        var itemSelected = selection != null ? selection.GetComponent<ShopItemStats>()?.Item : null;
        if (command == "@progress-map-confirm")
        {
            if (confirm?.ActiveStateName != "Listen" || list?.ActiveStateName != "Activate Yes No" ||
                !Progress.ShopMapProgress.Matches(moss, itemSelected!))
                throw new InvalidOperationException("Native Moss Grotto confirmation is not active.");
            // Inject the affirmative choice at its own FSM state, then run the native purchase path.
            confirm.Fsm.SetState("Yes");
        }
        if (command == "@progress-map-close")
        {
            if (shopControl?.ActiveStateName != "Open" || list?.ActiveStateName != "Idle")
                throw new InvalidOperationException("Native shop is not ready to close.");
            shopControl.SendEvent("CLOSE");
        }
        return new JObject
        {
            ["scene"] = scene.name,
            ["rosaries"] = player.geo,
            ["scenesMapped"] = new JArray(player.scenesMapped.OrderBy(name => name, StringComparer.Ordinal)),
            ["assets"] = new JArray(Progress.ProgressCatalog.ShopMaps.Select(source =>
            {
                var asset = Progress.ShopMapProgress.Resolve(source);
                return new JObject { ["id"] = source.Id.ToString(), ["owned"] = Progress.ShopMapProgress.HasClaim(source, player),
                    ["sprite"] = asset?.ItemSprite?.name, ["name"] = asset?.DisplayName, ["cost"] = asset?.Cost };
            })),
            ["dialogue"] = dialogue?.ActiveStateName,
            ["shopOpenGuard"] = Progress.ShopMapProgress.IsShopOpen(),
            ["shopControl"] = shopControl?.ActiveStateName,
            ["itemCount"] = stock?.GetItemCount(),
            ["visibleItems"] = new JArray(stock == null ? Array.Empty<string>() : Enumerable.Range(0, stock.GetItemCount())
                .Select(i => stock.GetItemGameObject(i)?.GetComponent<ShopItemStats>()?.Item?.name ?? "")),
            ["list"] = list?.ActiveStateName,
            ["confirm"] = confirm?.ActiveStateName,
            ["selection"] = itemSelected?.name,
            ["canInput"] = HeroController.instance.CanInput(),
            ["mossInMerchantStock"] = owner != null && owner.Stock.Any(item =>
                Progress.ShopMapProgress.Matches(moss, item) && item.IsAvailable),
            ["mossInMenu"] = list != null && stock != null && Enumerable.Range(0, stock.GetItemCount()).Any(i =>
                Progress.ShopMapProgress.Matches(moss, stock.GetItemGameObject(i).GetComponent<ShopItemStats>().Item))
        };
    }
#endif

    private static JArray ReadMetalAndLocketReceipts()
    {
        var receipts = new JArray();
        foreach (var source in Progress.ProgressCatalog.Pickups)
        {
            if ((source.Item is "Tool Metal" or "Crest Socket Unlocker") &&
                SceneData.instance.PersistentBools.GetValueOrDefault(source.Scene, source.Marker))
                receipts.Add(source.Id.ToString());
        }
        return receipts;
    }

    internal static void PickupLocket()
    {
        string scene = SceneManager.GetActiveScene().name;
        if (!Progress.ProgressCatalog.Pickups.Any(source => source.Scene == scene && source.Item == "Crest Socket Unlocker"))
            throw new InvalidOperationException("Wrong Memory Locket scene.");
        var pickup = Pickups().Single(p => ReferenceEquals(p.Item, Locket()) && p.isActiveAndEnabled);
        AccessTools.Method(typeof(CollectableItemPickup), "DoPickupInstant").Invoke(pickup, Array.Empty<object>());
    }

#if WITH_SSMP
    internal static JObject DivingBellKey(string command)
    {
        var scene = SceneManager.GetActiveScene();
        var player = PlayerData.instance;
        var key = CollectableItemManager.GetItemByName(Progress.DivingBellKeyProgress.ItemName)
            ?? throw new InvalidOperationException("Native Dock Key was not resolved.");
        var npc = scene.name == Progress.DivingBellKeyProgress.Scene ? scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
            .SingleOrDefault(fsm => fsm.isActiveAndEnabled && fsm.FsmName == "Dialogue" &&
                fsm.name == Progress.DivingBellKeyProgress.NpcName) : null;
        var lockObject = scene.name == Progress.DivingBellKeyProgress.Scene ? scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<ItemReceptacle>(true))
            .SingleOrDefault(item => DebugCombatProbe.PathOf(item.transform) == "Diving Bell[0]/States[0]/Standard[0]/Diving Bell Door[0]/lock[0]") : null;
        var lockMarker = lockObject != null ? Traverse.Create(lockObject).Field<PersistentBoolItem>("persistent").Value : null;
        if (command == "@progress-dock-key-open")
        {
            if (lockObject == null || !lockObject.isActiveAndEnabled || lockMarker == null || lockMarker.GetCurrentValue() ||
                key.CollectedAmount != 1 || !player.BallowMovedToDivingBell)
                throw new InvalidOperationException("Native diving bell lock fixture unavailable.");
            // Drive the lock's affirmative callback, the same path used by the native prompt.
            AccessTools.Method(typeof(ItemReceptacle), "AcceptedPrompt").Invoke(lockObject, Array.Empty<object>());
        }
        if (command == "@progress-dock-key-grant")
        {
            if (npc == null || npc.ActiveStateName != "Idle" || player.BallowGivenKey)
                throw new InvalidOperationException("Native Ballow grant fixture unavailable.");
            // Enter the original reward state, including its delay and flag write.
            npc.SetState("Give Key");
        }
        return new JObject
        {
            ["scene"] = scene.name,
            ["keys"] = key.CollectedAmount,
            ["claim"] = Progress.DivingBellKeyProgress.HasClaim(player, SceneData.instance),
            ["givenKey"] = player.BallowGivenKey,
            ["ballowMoved"] = player.BallowMovedToDivingBell,
            ["hasSuperJump"] = player.hasSuperJump,
            ["ballowState"] = npc?.ActiveStateName,
            ["doorUnlocked"] = lockMarker != null ? lockMarker.GetCurrentValue() : null
        };
    }

    internal static JObject SilkSoar(string command)
    {
        var scene = SceneManager.GetActiveScene();
        var player = PlayerData.instance;
        var controls = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true));
        var fsm = scene.name switch
        {
            "Room_Diving_Bell" => controls.SingleOrDefault(control => control.name == "Travel Sequence Control" && control.FsmName == "Sequence"),
            "Abyss_08" => controls.SingleOrDefault(control => control.name == "Shrine Weaver Ability" && control.FsmName == "Inspection"),
            _ => null
        };
        if (command == "@progress-soar-grant")
        {
            if (scene.name != "Abyss_08" || fsm == null || !fsm.isActiveAndEnabled || fsm.ActiveStateName != "Idle" || player.hasSuperJump)
                throw new InvalidOperationException("Native Silk Soar grant fixture unavailable.");
            fsm.SetState("End");
        }
        else if (command == "@progress-soar-skip-dive-film")
        {
            if (scene.name != "Room_Diving_Bell" || fsm == null || !fsm.isActiveAndEnabled || fsm.ActiveStateName != "Cut To Cinematic" ||
                fsm.FsmVariables.FindFsmBool("Is Fixed")?.Value != false)
                throw new InvalidOperationException("The first-dive film state is unavailable.");
            // The hidden run cannot play the movie. Continue through the FSM's own skip branch.
            fsm.SendEvent("CINEMATIC SKIPPED");
        }
        else if (command == "@progress-soar-sit")
        {
            if (scene.name != "Room_Diving_Bell" || fsm == null || !fsm.isActiveAndEnabled || fsm.ActiveStateName != "Idle")
                throw new InvalidOperationException("The diving bell is not in travel mode.");
            fsm.SendEvent("FAKE BENCH SIT");
        }
        else if (command == "@progress-soar-travel")
        {
            if (scene.name != "Room_Diving_Bell" || fsm == null || !fsm.isActiveAndEnabled || fsm.ActiveStateName != "Regular Bench")
                throw new InvalidOperationException("The diving bell bench is not ready.");
            fsm.SendEvent("ACTIVATE TRAVEL");
        }
        var silkSoar = Progress.ProgressCatalog.MovementAbilities.Single(source => source.Id == Progress.ProgressId.SilkSoar);
        return new JObject
        {
            ["scene"] = scene.name,
            ["eligibility"] = Progress.MovementProgress.HasRemoteReceipt(silkSoar, SceneData.instance),
            ["remoteOnly"] = Progress.MovementProgress.HasRemoteOnlyMarker(silkSoar, SceneData.instance),
            ["hasSuperJump"] = player.hasSuperJump,
            ["escapeCompleted"] = player.completedSuperJumpSequence,
            ["nativeState"] = fsm?.ActiveStateName,
            ["fixedBellRoute"] = scene.name == "Room_Diving_Bell" ? fsm?.FsmVariables.FindFsmBool("Is Fixed")?.Value : null
        };
    }

    internal static JObject GatedAbilities(bool grantClawline)
    {
        var scene = SceneManager.GetActiveScene();
        var player = PlayerData.instance;
        var shrine = scene.name == "Under_18"
            ? scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
                .SingleOrDefault(fsm => fsm.name == "Shrine Weaver Ability" && fsm.FsmName == "Inspection" && fsm.isActiveAndEnabled)
            : null;
        if (grantClawline)
        {
            if (shrine == null || !shrine.isActiveAndEnabled || shrine.ActiveStateName != "Idle" || player.hasHarpoonDash)
                throw new InvalidOperationException("Native Clawline grant fixture unavailable.");
            shrine.SetState("End");
        }
        var facts = new JObject();
        foreach (var ability in Progress.ProgressCatalog.MovementAbilities)
        {
            if (ability.RemoteReceipt == null) continue;
            facts[ability.Id.ToString()] = new JObject
            {
                ["eligibility"] = Progress.MovementProgress.HasRemoteReceipt(ability, SceneData.instance),
                ["remoteOnly"] = Progress.MovementProgress.HasRemoteOnlyMarker(ability, SceneData.instance),
                ["native"] = Progress.MovementProgress.HasClaim(ability, player)
            };
        }
        foreach (var ability in Progress.ProgressCatalog.GatedAbilities)
        {
            facts[ability.Id.ToString()] = new JObject
            {
                ["eligibility"] = Progress.GatedAbilityProgress.HasEligibility(ability, SceneData.instance),
                ["native"] = Progress.GatedAbilityProgress.HasNativeGrant(ability, player, SceneData.instance)
            };
        }
        return new JObject { ["scene"] = scene.name, ["nativeState"] = shrine?.ActiveStateName, ["abilities"] = facts };
    }

    internal static JObject Unlocks(bool award)
    {
        var scene = SceneManager.GetActiveScene();
        var player = PlayerData.instance;
        var fixture = scene.name switch
        {
            "Mosstown_02" => ("Shrine Weaver Ability", "Inspection", "Idle", "End", Progress.ProgressId.Silkspear),
            "Greymoor_20c" => ("Crest Get Shrine", "Control", "Idle", "Crest Change", Progress.ProgressId.CrestReaper),
            "Bone_East_05" => ("Shrine Weaver Ability", "Inspection", "Idle", "End", Progress.ProgressId.SwiftStep),
            "Shellwood_10" => ("Shrine Weaver Ability", "Inspection", "Idle", "End", Progress.ProgressId.ClingGrip),
            _ => default
        };
        var shrine = fixture.Item1 == null ? null : scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
            .SingleOrDefault(fsm => fsm.name == fixture.Item1 && fsm.FsmName == fixture.Item2);
        if (award)
        {
            if (shrine == null || !shrine.isActiveAndEnabled || shrine.ActiveStateName != fixture.Item3 ||
                UnlockReceipts(player).Contains(fixture.Item5))
                throw new InvalidOperationException("Native unlock fixture unavailable.");
            // Enter only the identified native grant state. The normal intro and Bind sequence are outside this probe.
            shrine.SetState(fixture.Item4);
        }
        var inventory = DebugState.Inventory();
        return new JObject
        {
            ["scene"] = scene.name,
            ["shrineState"] = shrine?.ActiveStateName,
            ["shrineActive"] = shrine?.isActiveAndEnabled,
            ["heroCanInput"] = HeroController.instance?.CanInput(),
            ["hasSilkSpecial"] = player.hasSilkSpecial,
            ["receipts"] = new JArray(UnlockReceipts(player).Select(id => id.ToString())),
            ["crest"] = inventory["crest"],
            ["slots"] = inventory["slots"],
            ["vesticrest"] = inventory["vesticrest"],
            ["toolAmmo"] = inventory["toolAmmo"],
            ["equippedSilkSkills"] = new JArray(ToolItemManager.GetAllTools().Where(tool =>
                tool != null && tool.Type == ToolItemType.Skill && tool.IsEquipped).Select(tool => tool.name).Distinct())
        };
    }

    private static System.Collections.Generic.IEnumerable<Progress.ProgressId> UnlockReceipts(PlayerData player) =>
        Progress.ProgressCatalog.Unlocks.Where(source => Progress.UnlockProgress.HasClaim(source, player)).Select(source => source.Id)
            .Concat(Progress.ProgressCatalog.MovementAbilities.Where(source => Progress.MovementProgress.HasClaim(source, player)).Select(source => source.Id));

    internal static JObject Fleas(bool rescue)
    {
        string scene = SceneManager.GetActiveScene().name;
        var player = PlayerData.instance;
        var counter = Progress.FleaProgress.ResolveCounter();
        var branch = scene == "Bone_06" ? SceneManager.GetActiveScene().GetRootGameObjects()
            .Where(root => root.name == "Flea Rescue Branches").SelectMany(root => root.GetComponents<PlayMakerFSM>())
            .SingleOrDefault(fsm => fsm.FsmName == "Control") : null;
        if (rescue)
        {
            if (branch == null || branch.ActiveStateName != "Idle" || !branch.isActiveAndEnabled)
                throw new InvalidOperationException("The native Bone_06 rescue trigger is unavailable.");
            branch.SendEvent("BREAK");
        }
        return new JObject
        {
            ["scene"] = scene,
            ["branchState"] = branch?.ActiveStateName,
            ["branchPresent"] = branch != null,
            ["branchActive"] = branch != null && branch.isActiveAndEnabled,
            ["count"] = player.SavedFleasCount,
            ["counter"] = counter?.CompletedCount,
            ["order"] = new JArray(player.FleasCollectedTargetOrder ?? Enumerable.Empty<int>()),
            ["receipts"] = new JArray(Progress.ProgressCatalog.Fleas.Where(source => player.GetBool(source.Flag))
                .Select(source => source.Id.ToString()))
        };
    }

    private static readonly string[] GourmandFixtureIngredients =
        { "Mossberry Stew", "Vintage Nectar", "Courier Supplies Gourmand", "Coral Ingredient", "Pickled Roach Egg" };
    internal static JObject Fragments(bool nativePickup)
    {
        var scene = SceneManager.GetActiveScene().name;
        var player = PlayerData.instance;
        var data = SceneData.instance;
        var sources = Progress.ProgressCatalog.Fragments;
        var source = sources.SingleOrDefault(candidate => candidate.SourceType == Progress.FragmentSourceType.WorldPickup && candidate.Scene == scene);
        var local = source.Id == Progress.ProgressId.None ? null : Progress.FragmentProgress.Resolve(source);
        if (nativePickup)
        {
            if (local is not { } pickup || !pickup.Fsm.isActiveAndEnabled || pickup.Fsm.ActiveStateName != "Idle" ||
                Progress.FragmentProgress.HasClaim(source, player, data)) throw new InvalidOperationException("Native fragment is not available.");
            var hero = HeroController.instance;
            var position = pickup.Fsm.transform.position;
            hero.transform.position = new Vector3(position.x, position.y, hero.transform.position.z);
            Physics2D.SyncTransforms();
            pickup.Fsm.SendEvent("GET");
        }
        return new JObject
        {
            ["scene"] = scene,
            ["limit"] = player.maxHealthBase,
            ["maskParts"] = player.heartPieces,
            ["silkMax"] = player.silkMax,
            ["spoolParts"] = player.silkSpoolParts,
            ["canInput"] = HeroController.instance.CanInput(),
            ["localPickupState"] = local?.Fsm.ActiveStateName,
            ["localNativeMarker"] = local?.Marker.GetCurrentValue(),
            ["receipts"] = new JArray(sources.Where(definition => Progress.FragmentProgress.HasClaim(definition, player, data))
                .Select(definition => definition.Id.ToString()))
        };
    }

    private static JObject BayDonation(Scene scene, string action)
    {
        var board = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<QuestBoardInteractable>())
            .Single(candidate => candidate.name == "Quest_Board Bay Variant" && candidate.isActiveAndEnabled);
        var ui = (QuestItemBoard)AccessTools.Field(typeof(QuestBoardInteractable), "questBoard").GetValue(board);
        var machine = (PlayMakerFSM)AccessTools.Field(typeof(QuestBoardInteractable), "handInSequenceFsm").GetValue(board);
        var quest = QuestManager.GetQuest("Bay Donation 1");
        string State() => AccessTools.Field(typeof(QuestItemBoard), "currentState").GetValue(ui).ToString();
        bool Fading() => AccessTools.Field(typeof(QuestItemBoard), "fadeStateRoutine").GetValue(ui) != null;
        switch (action)
        {
            case "donate-open":
                AccessTools.Method(typeof(QuestBoardInteractable), "OnStartDialogue").Invoke(board, null);
                break;
            case "donate-select" when State() == "DisplayQuests" && !Fading() && !quest.IsCompleted && quest.CanComplete:
                AccessTools.Method(typeof(QuestItemBoard), "SubmitQuestSelection").Invoke(ui, new object[] { quest });
                break;
            case "donate-confirm" when State() == "YesNo" && !Fading() &&
                AccessTools.Field(typeof(QuestItemBoard), "yesNoQuest").GetValue(ui) as FullQuestBase == quest:
                AccessTools.Method(typeof(QuestItemBoard), "AcceptDonation").Invoke(ui, null);
                break;
            case "donate-close" when State() == "DisplayQuests" && !Fading() && quest.IsCompleted:
                AccessTools.Method(typeof(QuestItemBoard), "CloseBoard").Invoke(ui, null);
                break;
            case "donate-state": break;
            default: throw new InvalidOperationException($"Invalid Bay donation action {action} in {State()}.");
        }
        var manager = AccessTools.Field(typeof(QuestManager), "instance").GetValue(null);
        var prompt = AccessTools.Field(typeof(QuestManager), "spawnedQuestFinishedSequence").GetValue(manager) as GameObject;
        return new JObject
        {
            ["ui"] = State(), ["fading"] = Fading(), ["fsm"] = machine.ActiveStateName,
            ["clip"] = HeroController.instance.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name,
            ["actions"] = new JArray(((System.Collections.IEnumerable)AccessTools.Field(typeof(HutongGames.PlayMaker.FsmState), "activeActions")
                .GetValue(machine.Fsm.ActiveState)).Cast<object>().Select(a => a.GetType().Name)),
            ["prompt"] = new JArray(prompt == null ? Array.Empty<string>() : prompt.GetComponentsInChildren<PlayMakerFSM>()
                .Where(fsm => fsm.isActiveAndEnabled).Select(fsm => fsm.ActiveStateName).ToArray()),
            ["cost"] = quest.Targets.Single(t => t.Counter is QuestTargetCurrency currency && currency.CurrencyType == CurrencyType.Money).Count,
            ["canComplete"] = quest.CanComplete, ["completed"] = quest.IsCompleted, ["rosaries"] = PlayerData.instance.geo,
            ["pending"] = AccessTools.Field(typeof(QuestBoardInteractable), "donateQuest").GetValue(board) != null,
            ["canInput"] = HeroController.instance.CanInput(), ["locked"] = HeroController.instance.controlReqlinquished,
            ["rolling"] = CurrencyCounterBase.IsAnyCounterRolling
        };
    }

    internal static JObject LocalQuest(string action)
    {
        var scene = SceneManager.GetActiveScene();
        if (scene.name == "Bay_01" && action.StartsWith("donate-", StringComparison.Ordinal)) return BayDonation(scene, action);
        var rag = CollectableItemManager.GetItemByName("Pilgrim Rag");
        var quest = QuestManager.GetQuest("Pilgrim Rags");
        if (scene.name == "Bonetown" && action == "open")
        {
            var board = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<QuestBoardInteractable>())
                .Single(candidate => candidate.name == "Quest_Board" && candidate.isActiveAndEnabled);
            AccessTools.Method(typeof(QuestBoardInteractable), "OnStartDialogue").Invoke(board, null);
            return new JObject { ["completed"] = quest.IsCompleted };
        }
        if (scene.name != "Bone_04" || action is not ("state" or "collect"))
            throw new InvalidOperationException("Expected the local quest-drop or board test scene.");
        var corpses = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<CorpseItems>())
            .Where(corpse => corpse.name.StartsWith("Corpse Pilgrim 01", StringComparison.Ordinal)).ToArray();
        var pickupField = AccessTools.Field(typeof(CorpseItems), "pickupObject");
        var pickup = corpses.Select(corpse => pickupField.GetValue(corpse) as GenericPickup)
            .FirstOrDefault(candidate => candidate != null && candidate.isActiveAndEnabled);
        if (action == "collect")
        {
            if (pickup == null) throw new InvalidOperationException("The native corpse pickup is not ready.");
            AccessTools.Method(typeof(GenericPickup), "DoPickupAction").Invoke(pickup, new object[] { false });
        }
        return new JObject { ["corpses"] = corpses.Length, ["pickup"] = pickup != null, ["count"] = rag.CollectedAmount,
            ["accepted"] = quest.IsAccepted, ["completed"] = quest.IsCompleted };
    }

    internal static JObject SharedItems()
    {
        var player = PlayerData.instance;
        var data = SceneData.instance;
        int ItemCount(string name) => CollectableItemManager.GetItemByName(name)?.CollectedAmount ?? 0;
        return new JObject
        {
            ["scene"] = SceneManager.GetActiveScene().name,
            ["simpleKeys"] = ItemCount("Simple Key"),
            ["craftmetal"] = ItemCount("Tool Metal"),
            ["paleOil"] = ItemCount("Pale_Oil"),
            ["memoryLockets"] = ItemCount("Crest Socket Unlocker"),
            ["architectKey"] = ItemCount("Architect Key"),
            ["wardKey"] = ItemCount("Ward Key"),
            ["collectedWardKey"] = player.GetBool("collectedWardKey"),
            ["merchantEnclaveWardKey"] = player.GetBool("MerchantEnclaveWardKey"),
            ["collectedDustCageKey"] = player.GetBool("CollectedDustCageKey"),
            ["metCaravanJudge"] = player.GetBool("MetCaravanTroupeLeaderJudge"),
            ["antTrapperCompleted"] = player.QuestCompletionData.GetData("Ant Trapper").IsCompleted,
            ["saveShermaCompleted"] = player.QuestCompletionData.GetData("Save Sherma").IsCompleted,
            ["toolPouchUpgrades"] = player.ToolPouchUpgrades,
            ["toolKitUpgrades"] = player.ToolKitUpgrades,
            ["needleUpgrades"] = player.nailUpgrades,
            ["masks"] = player.maxHealthBase,
            ["maskShards"] = player.heartPieces,
            ["silkMax"] = player.silkMax,
            ["spoolParts"] = player.silkSpoolParts,
            ["crest"] = player.CurrentCrestID,
            ["shopCollectableClaims"] = new JArray(Progress.ProgressCatalog.ShopCollectables
                .Where(s => Progress.SharedItemProgress.HasShopCollectableClaim(s, player, data))
                .Select(s => s.Id.ToString())),
            ["upgradeClaims"] = new JArray(Progress.ProgressCatalog.Upgrades
                .Where(u => Progress.SharedItemProgress.HasUpgradeClaim(u, player, data))
                .Select(u => u.Id.ToString())),
            ["fragmentClaims"] = new JArray(Progress.ProgressCatalog.Fragments
                .Where(f => Progress.FragmentProgress.HasClaim(f, player, data))
                .Select(f => f.Id.ToString())),
            ["fragmentCoopReceipts"] = new JArray(Progress.ProgressCatalog.Fragments
                .Where(f => Progress.FragmentProgress.HasReceipt(f, data))
                .Select(f => f.Id.ToString())),
            ["upgradeCoopReceipts"] = new JArray(Progress.ProgressCatalog.Upgrades
                .Where(u => Progress.SharedItemProgress.HasUpgradeReceipt(u, data))
                .Select(u => u.Id.ToString())),
            ["toolClaims"] = new JArray(Progress.ProgressCatalog.Tools
                .Where(Progress.SharedItemProgress.HasToolClaim)
                .Select(t => t.Id.ToString())),
            ["pickupClaims"] = new JArray(Progress.ProgressCatalog.Pickups
                .Where(p => data.PersistentBools.GetValueOrDefault(p.Scene, p.Marker) ||
                    (p.PlayerDataBool != null && player.GetBool(p.PlayerDataBool)) ||
                    (p.LinkedQuest != null && player.QuestCompletionData.GetData(p.LinkedQuest).IsCompleted) ||
                    data.PersistentBools.GetValueOrDefault(Progress.ProgressCatalog.ReceiptScene, p.ReceiptKey))
                .Select(p => p.Id.ToString()))
        };
    }

    private static readonly System.Reflection.FieldInfo DialogueInstance = AccessTools.Field(typeof(DialogueBox), "_instance");
    private static readonly System.Reflection.FieldInfo PendingYes = AccessTools.Field(typeof(YesNoBox), "currentYes");
    private static readonly System.Reflection.MethodInfo QuestManagerInstance = AccessTools.PropertyGetter(typeof(QuestManager), "Instance");

    internal static JObject Gourmand(string action)
    {
        var quest = Progress.GourmandProgress.Resolve() ?? throw new InvalidOperationException("Great Gourmand quest unresolved.");
        var player = PlayerData.instance;
        string scene = SceneManager.GetActiveScene().name;
        if (action == "@progress-gourmand-accept")
        {
            if (quest.IsAccepted || quest.IsCompleted || !quest.IsAvailable)
                throw new InvalidOperationException("Native quest is not available to accept.");
            quest.BeginQuest(null, false);
        }
        var roots = SceneManager.GetActiveScene().GetRootGameObjects();
        var holder = scene == "Song_09b" ? roots.SelectMany(root => root.GetComponentsInChildren<QuestRewardHolder>(true))
            .SingleOrDefault(candidate => candidate.name == "pale_oil_holder") : null;
        var dialogue = scene == "Song_09b" ? roots.SelectMany(root => root.GetComponentsInChildren<PlayMakerFSM>(true))
            .SingleOrDefault(candidate => candidate.name == "Gourmand Servant" && candidate.FsmName == "Dialogue") : null;
        var servant = dialogue != null ? dialogue.GetComponent<PlayMakerNPC>() : null;
        var ingredients = GourmandFixtureIngredients.Select(name => CollectableItemManager.GetItemByName(name) ??
            throw new InvalidOperationException($"Native ingredient {name} was not resolved.")).ToArray();
        string? step = null;
        if (action == "@progress-gourmand-supply")
        {
            if (servant == null || !quest.IsAccepted || quest.IsCompleted || !HeroController.instance.CanInput())
                throw new InvalidOperationException("Accept the native quest before seeding the delivery fixture.");
            foreach (var ingredient in ingredients)
                if (ingredient.CollectedAmount == 0) ingredient.Get(false);
        }
        if (action == "@progress-gourmand-talk")
        {
            if (servant == null || !servant.isActiveAndEnabled || !HeroController.instance.CanInput())
                throw new InvalidOperationException($"The native servant is not ready to talk ({dialogue?.ActiveStateName}).");
            string stateName = dialogue!.ActiveStateName;
            if (stateName is not ("Rest" or "Idle" or "Rest Active") ||
                (stateName != "Rest" && (servant.IsDisabled || servant.IsBlocked)))
                throw new InvalidOperationException($"The native servant cannot interact in {stateName}.");
            var hero = HeroController.instance;
            var position = servant.transform.position;
            var ground = UnityEngine.Physics2D.Raycast(new UnityEngine.Vector2(position.x - 2f, position.y + 1f),
                UnityEngine.Vector2.down, 5f, UnityEngine.LayerMask.GetMask("Terrain"));
            if (ground.collider == null) throw new InvalidOperationException("No ground near the native servant.");
            hero.transform.position = new UnityEngine.Vector3(ground.point.x, ground.point.y + 1.2f, hero.transform.position.z);
            UnityEngine.Physics2D.SyncTransforms();
            if (stateName == "Rest")
            {
                // The save fixture has no Needolin. Deliver the wake event to the shipped FSM.
                dialogue.SendEvent("SERVANT WAKE");
                step = "wake";
            }
            else
            {
                servant.StartDialogueImmediately();
                step = "talk";
            }
        }
        if (action == "@progress-gourmand-advance")
        {
            if (servant == null) throw new InvalidOperationException("The native servant was not resolved.");
            var choice = UnityEngine.Object.FindObjectsByType<YesNoBox>(UnityEngine.FindObjectsSortMode.None)
                .SingleOrDefault(box => box.isActiveAndEnabled && PendingYes.GetValue(box) is Action &&
                    Traverse.Create(box).Field<UISelectionList>("uiList").Value is { } list &&
                    Traverse.Create(list).Field<bool>("isActive").Value);
            if (choice != null)
            {
                choice.SelectYes();
                step = "yes";
            }
            else if (AdvanceGourmandQuestPrompt(dialogue!.ActiveStateName, quest))
            {
                step = "questPrompt";
            }
            else if (DialogueInstance.GetValue(null) is DialogueBox box && box != null)
            {
                var state = Traverse.Create(box);
                if (state.Field<bool>("isDialogueRunning").Value &&
                    (state.Field<bool>("waitingToAdvance").Value || state.Field<bool>("isPrintingText").Value))
                {
                    AccessTools.Method(typeof(DialogueBox), "AdvanceConversation").Invoke(box, Array.Empty<object>());
                    step = "dialogue";
                }
            }
        }
        if (action == "@progress-gourmand-host-finish")
        {
            if (!quest.IsAccepted || quest.IsCompleted || holder == null || dialogue == null)
                throw new InvalidOperationException("Load the native servant scene with the quest accepted.");
            // Fixture represents five separate native hand-ins. EndQuest and the
            // world reward holder below still run their shipped quest code.
            player.SetBool(nameof(PlayerData.GourmandGivenStew), true);
            player.SetBool(nameof(PlayerData.GourmandGivenNectar), true);
            player.SetBool(nameof(PlayerData.GourmandGivenMeat), true);
            player.SetBool(nameof(PlayerData.GourmandGivenCoral), true);
            player.SetBool(nameof(PlayerData.GourmandGivenEgg), true);
            if (!quest.TryEndQuest(null, false, false, false)) throw new InvalidOperationException("Native completion failed.");
        }
        var nativePickup = holder != null ? Traverse.Create(holder).Field<GenericPickup>("pickup").Value : null;
        var interact = nativePickup != null ? Traverse.Create(nativePickup).Field<InteractEvents>("interactEvents").Value : null;
        bool canInteract = interact != null && interact.isActiveAndEnabled && !interact.IsDisabled && !interact.IsBlocked;
        bool? pickupAccepted = null;
        if (action == "@progress-gourmand-pickup")
        {
            if (!quest.IsCompleted || !canInteract || player.GotGourmandReward)
                throw new InvalidOperationException("Native Great Gourmand reward is not available.");
            pickupAccepted = AccessTools.Method(typeof(GenericPickup), "DoPickupAction")
                .Invoke(nativePickup, new object[] { false }) is true;
            if (pickupAccepted != true) throw new InvalidOperationException("Native reward acquisition failed.");
        }
        if (action == "@progress-gourmand-repeat-pickup")
        {
            if (!quest.IsCompleted || nativePickup == null || canInteract || !player.GotGourmandReward)
                throw new InvalidOperationException("Expected a native reward holder with interaction disabled.");
            pickupAccepted = AccessTools.Method(typeof(GenericPickup), "DoPickupAction")
                .Invoke(nativePickup, new object[] { false }) is true;
        }
        if (action == "@progress-gourmand-spend")
        {
            if (!Progress.GourmandProgress.HasOil(player, SceneData.instance) || PaleOil().CollectedAmount == 0)
                throw new InvalidOperationException("No settled Pale Oil to consume.");
            PaleOil().Take(1, false);
        }
        return new JObject
        {
            ["scene"] = scene,
            ["accepted"] = quest.IsAccepted,
            ["completed"] = quest.IsCompleted,
            ["everCompleted"] = quest.WasEverCompleted,
            ["amount"] = PaleOil().CollectedAmount,
            ["rewardReceipt"] = Progress.GourmandProgress.HasOil(player, SceneData.instance),
            ["nativeRewardCollected"] = player.GotGourmandReward,
            ["given"] = new JArray(player.GourmandGivenStew, player.GourmandGivenNectar, player.GourmandGivenMeat,
                player.GourmandGivenCoral, player.GourmandGivenEgg),
            ["holderPresent"] = holder != null,
            ["holderInteractionEnabled"] = canInteract,
            ["holderPickupAccepted"] = pickupAccepted,
            ["servantState"] = dialogue != null ? dialogue.ActiveStateName : null,
            ["servantMet"] = player.MetGourmandServant,
            ["servantOffered"] = player.GourmandServantOfferedQuest,
            ["step"] = step,
            ["ingredients"] = new JArray(ingredients.Select(item => item.CollectedAmount)),
            ["heroCanInput"] = HeroController.instance?.CanInput()
        };
    }

    private static bool AdvanceGourmandQuestPrompt(string state, FullQuestBase quest)
    {
        string? sequenceField = state == "Offer Quest" && quest.IsAccepted ? "spawnedQuestAcceptedSequence" :
            state == "End Quest" && quest.IsCompleted ? "spawnedQuestFinishedSequence" : null;
        if (sequenceField == null || QuestManagerInstance.Invoke(null, Array.Empty<object>()) is not QuestManager manager)
            return false;
        var fields = Traverse.Create(manager);
        var sequence = fields.Field<UnityEngine.GameObject>(sequenceField).Value;
        var sequenceEnd = fields.Field<EventRegister>("sequenceEndEvent").Value;
        if (sequence == null || !sequence.activeInHierarchy || sequenceEnd == null) return false;
        // Drive the shipped prompt's completion callback in the isolated fixture.
        sequenceEnd.ReceiveEvent();
        sequence.SetActive(false);
        return true;
    }
#endif

    internal static void Pickup()
    {
        if (SceneManager.GetActiveScene().name != "Bellshrine_Coral") throw new InvalidOperationException("Wrong pickup scene.");
        var pickup = Pickups().Single(p => ReferenceEquals(p.Item, Key()) && p.isActiveAndEnabled);
        AccessTools.Method(typeof(CollectableItemPickup), "DoPickupInstant").Invoke(pickup, Array.Empty<object>());
    }

    internal static void PickupOil()
    {
        if (SceneManager.GetActiveScene().name != "Library_03") throw new InvalidOperationException("Wrong Pale Oil scene.");
        var pickup = Pickups().Single(p => ReferenceEquals(p.Item, PaleOil()) && p.isActiveAndEnabled);
        AccessTools.Method(typeof(CollectableItemPickup), "DoPickupInstant").Invoke(pickup, Array.Empty<object>());
    }

    internal static void OpenMetalDeposit()
    {
        var pickup = MetalPickup();
        if (SceneManager.GetActiveScene().name == DeepDocksScene)
        {
            var chest = MetalChest() ?? throw new InvalidOperationException("Native metal chest was not resolved.");
            if (chest.ActiveStateName != "Idle") throw new InvalidOperationException($"Chest in {chest.ActiveStateName}, expected Idle.");
            var hero = HeroController.instance ?? throw new InvalidOperationException("Native hero was not resolved.");
            var position = chest.transform.position;
            hero.transform.position = new Vector3(position.x - 0.8f, position.y + 0.4f, hero.transform.position.z);
            Physics2D.SyncTransforms();
            chest.SendEvent("NAIL HIT");
            return;
        }
        var deposit = pickup.transform.parent;
        if (SceneManager.GetActiveScene().name == "Bone_07" && !deposit.gameObject.activeInHierarchy)
        {
            // Drive the scene's own ceiling-clear trigger in this isolated fixture.
            var activation = deposit.parent.Find("tool_metal_activate").GetComponents<PlayMakerFSM>()
                .Single(fsm => fsm.FsmName == "FSM");
            if (activation.ActiveStateName != "State 1")
                throw new InvalidOperationException($"Metal activation in {activation.ActiveStateName}, expected State 1.");
            activation.SendEvent("ACTIVATE");
            return;
        }
        var fsm = deposit.GetComponents<PlayMakerFSM>().Single(f => f.FsmName == "Control");
        if (fsm.ActiveStateName != "Idle") throw new InvalidOperationException($"Deposit in {fsm.ActiveStateName}, expected Idle.");
        fsm.SendEvent("BREAK");
    }

    internal static void PickupMetal()
    {
        var pickup = MetalPickup();
        if (!pickup.isActiveAndEnabled) throw new InvalidOperationException("Native ore pickup is inactive.");
        AccessTools.Method(typeof(CollectableItemPickup), "DoPickupInstant").Invoke(pickup, Array.Empty<object>());
    }

    private static CollectableItemPickup MetalPickup()
    {
        string scene = SceneManager.GetActiveScene().name;
        if (!Progress.ProgressCatalog.Pickups.Any(source => source.Scene == scene && source.Item == "Tool Metal"))
            throw new InvalidOperationException("Wrong metal pickup scene.");
        return Pickups().Single(p => ReferenceEquals(p.Item, Metal()));
    }

    internal static void AcknowledgeSaveFailure()
    {
        if (!GenericMessageCanvas.IsActive || AccessTools.Field(typeof(GenericMessageCanvas), "_instance").GetValue(null)
                is not GenericMessageCanvas dialog)
            throw new InvalidOperationException("The native save-error dialog is not active.");
        dialog.OkButtonClicked();
    }

    internal static void Spend()
    {
        var key = Key();
        if (key.CollectedAmount < 1) throw new InvalidOperationException("No Simple Key to consume.");
        key.Take(1, false);
    }
}
