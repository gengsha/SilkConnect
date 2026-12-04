using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

// Drives only the isolated smoke client. The doorway is selected by the game's
// own proximity and interaction logic and performs its own scene transition.
internal sealed class DebugBossExit : IDisposable
{
    private static DebugBossExit? active;
    private readonly Harmony harmony = new("org.silkconnect.debug-boss-exit");
    private readonly HeroController hero;
    private readonly TransitionPoint door;
    private readonly float deadline = Time.realtimeSinceStartup + 10;
    private bool pressed;
    private readonly Vector2 doorCenter;
    private readonly Action<string> log;
    private static readonly System.Reflection.FieldInfo Selected = AccessTools.Field(typeof(InteractManager), "currentInteractable");
    private static readonly System.Reflection.FieldInfo SelectedObject = AccessTools.Field(AccessTools.Inner(typeof(InteractManager), "InteractableReference"), "Interactable");

    internal string Destination => door.targetScene;
    internal string Entry => door.entryPoint;
    internal string Door => door.name;
    internal bool Finished => pressed || hero == null || door == null || Time.realtimeSinceStartup >= deadline;

    internal DebugBossExit(HeroController hero, Action<string> log)
    {
        this.hero = hero;
        this.log = log;
        door = SceneManager.GetActiveScene().GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<TransitionPoint>(false))
            .Single(gate => gate.isActiveAndEnabled && gate.isADoor && (gate.name is "door1" or "door1 firstExit") &&
                gate.targetScene == "Bonetown");
        var trigger = door.EnterDetector != null ? door.EnterDetector.GetComponent<Collider2D>() : door.GetComponent<Collider2D>();
        if (trigger == null) throw new InvalidOperationException("Native exit trigger unavailable.");
        doorCenter = trigger.bounds.center;
        try
        {
            harmony.Patch(AccessTools.Method(typeof(HeroController), nameof(HeroController.DoMovement)),
                prefix: new HarmonyMethod(typeof(DebugBossExit), nameof(Movement)));
            harmony.Patch(AccessTools.Method(typeof(InteractManager), "Update"),
                postfix: new HarmonyMethod(typeof(DebugBossExit), nameof(Interact)));
            int terrain = LayerMask.GetMask("Terrain");
            var start = new[] { 1.75f, -1.75f, 1.25f, -1.25f, 0.85f, -0.85f }
                .Select(offset => Physics2D.Raycast(doorCenter + new Vector2(offset, 1.5f), Vector2.down, 2.7f, terrain))
                .FirstOrDefault(hit => hit.collider != null && hit.normal.y > 0.5f);
            if (start.collider == null) throw new InvalidOperationException("No walkable terrain next to the native exit.");
            hero.transform.position = new Vector3(start.point.x, start.point.y + 0.72f, hero.transform.position.z);
            log($"center={doorCenter} triggerSize={trigger.bounds.size} hero={hero.transform.position}");
            Physics2D.SyncTransforms();
            active = this;
        }
        catch
        {
            harmony.UnpatchSelf();
            throw;
        }
    }

    private static void Movement(HeroController __instance)
    {
        if (active is not { Finished: false } probe || !ReferenceEquals(__instance, probe.hero)) return;
        float delta = probe.doorCenter.x - probe.hero.transform.position.x;
        __instance.move_input = Mathf.Abs(delta) < 0.25f ? 0 : Mathf.Sign(delta);
    }

    private static void Interact(InteractManager __instance)
    {
        if (active is not { Finished: false } probe || !probe.hero.CanInteract()) return;
        var selected = Selected.GetValue(__instance);
        if (selected == null || !ReferenceEquals(SelectedObject.GetValue(selected), probe.door)) return;
        if (Mathf.Abs(probe.doorCenter.x - probe.hero.transform.position.x) > 1.2f) return;
        probe.pressed = true;
        probe.door.QueueInteraction();
        probe.log($"interaction=true hero={probe.hero.transform.position}");
    }

    public void Dispose()
    {
        log($"pressed={pressed} hero={(hero != null ? hero.transform.position : default)} grounded={hero != null && hero.cState.onGround}");
        if (ReferenceEquals(active, this)) active = null;
        harmony.UnpatchSelf();
    }
}
