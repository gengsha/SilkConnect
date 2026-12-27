#if WITH_SSMP
using System;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SilkConnect.Room;

// The fixture places the beast and hero before interaction. Selection, equipment and
// travel must all go through native input; snapshots read both UI and save data.
internal static class GuestInteractionProbe
{
    internal static JObject Run(string scene, string action)
    {
        var player = PlayerData.instance;
        var hero = HeroController.instance;
        if (action == "station" && (scene is "Tut_01" or "Tut_02"))
            player.FastTravelNPCLocation = GlobalEnums.FastTravelLocations.City;
        else if ((action is "bench" or "bell" or "tube") && scene == "Bellway_City" && hero.CanInput())
        {
            var marker = GameObject.Find(action switch
            {
                "bench" => "RestBench", "bell" => "Bone Beast NPC/Travel Interaction",
                _ => "City Travel Tube/Hero Detector"
            }) ?? throw new InvalidOperationException("No interaction marker for " + action);
            var centre = marker.GetComponent<Collider2D>().bounds.center;
            var ground = Physics2D.Raycast((Vector2)centre + Vector2.up, Vector2.down, 3f, LayerMask.GetMask("Terrain"));
            if (!ground.collider || ground.collider.isTrigger || ground.normal.y < 0.95f)
                throw new InvalidOperationException($"Missing level ground at {centre}");
            var landing = new Vector3(centre.x, ground.point.y + 1.65f, hero.transform.position.z);
            var body = hero.GetComponent<Rigidbody2D>();
            hero.transform.position = landing;
            body.position = landing;
            body.linearVelocity = Vector2.zero;
            Physics2D.SyncTransforms();
        }
        else if (action != "read") throw new InvalidOperationException($"Invalid interaction setup {scene}/{action}");

        var result = new JObject
        {
            ["scene"] = scene, ["x"] = hero.transform.position.x, ["y"] = hero.transform.position.y,
            ["prompt"] = InteractManager.CanInteract && InteractManager.IsPromptVisible,
            ["station"] = player.FastTravelNPCLocation.ToString(), ["atBench"] = player.atBench,
            ["canInput"] = hero.CanInput(), ["inventory"] = player.isInventoryOpen,
            ["crest"] = player.CurrentCrestID,
            ["saved"] = new JArray(player.ToolEquips.GetData(player.CurrentCrestID).Slots.Select(s => s.EquippedTool ?? ""))
        };
        foreach (var f in PlayMakerFSM.FsmList)
            if (f != null && (f.FsmName is "Bench Control" or "Tube Travel" or "Inventory Control" ||
                f.FsmName == "Interaction" && f.gameObject.name == "Bone Beast NPC")) result[f.FsmName] = f.ActiveStateName;
        var tools = UnityEngine.Object.FindAnyObjectByType<InventoryItemToolManager>();
        if (tools != null)
        {
            var selected = tools.CurrentSelected;
            result["selected"] = selected != null ? selected.name : "";
            result["tool"] = (selected as InventoryItemTool)?.ItemData?.name;
            result["picked"] = tools.PickedUpTool?.name;
            result["mode"] = tools.EquipState.ToString();
            if (selected is InventoryToolCrestSlot slot)
            {
                result["slot"] = slot.SlotIndex;
                result["color"] = slot.Type.ToString();
            }
            result["slots"] = new JArray(tools.GetComponentsInChildren<InventoryToolCrestSlot>().Select(s => new JObject
            {
                ["index"] = s.SlotIndex, ["color"] = s.Type.ToString(), ["locked"] = s.IsLocked,
                ["item"] = s.EquippedItem?.name
            }));
        }
        Component? map = UnityEngine.Object.FindAnyObjectByType<FastTravelMap>();
        if (!map) map = UnityEngine.Object.FindAnyObjectByType<TubeTravelMap>();
        if (map != null && AccessTools.Field(map.GetType(), "list").GetValue(map) is UISelectionList list)
        {
            result["map"] = map.GetType().Name;
            bool active = (bool)AccessTools.Field(typeof(UISelectionList), "isActive").GetValue(list);
            result["active"] = active;
            if (!active) return result;
            result["cooldown"] = (float)AccessTools.Field(typeof(UISelectionList), "activeCooldown").GetValue(list);
            result["index"] = (int)AccessTools.Field(typeof(UISelectionList), "selectedIndex").GetValue(list);
            result["choices"] = new JArray(list.ListItems.Select(item =>
            {
                var button = item.GetComponent<FastTravelMapButtonBase>();
                return button ? AccessTools.Property(button.GetType(), "TargetLocation").GetValue(button).ToString() : item.name;
            }));
        }
        return result;
    }
}
#endif
