#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace SilkConnect.Combat;

internal static class SpineFloaterVolley
{
    internal const byte Cue = 20;
    internal const string Spine = "Spine Floater Spine";
    internal const string Antic = "ANTIC";
    private static readonly string[] Patterns = { "Cross", "Bishop", "Fan Side", "Fan Top" };

    internal static bool IsSpine(string name) => name == Spine || name == Spine + "(Clone)";
    internal static bool IsLocalSpawn(string name) => IsSpine(name) || name is "Spine Pickup" or "Spine Pickup(Clone)";
    internal static bool IsFloater(string name) => name == "Spine Floater" ||
        name.StartsWith("Spine Floater ", StringComparison.Ordinal) && !IsSpine(name);

    internal static GameObject? Mount(Fsm fsm) => fsm.Variables.FindFsmGameObject("Spines")?.Value;

    internal static void Fire(GameObject floater)
    {
        var control = floater.GetComponents<PlayMakerFSM>().FirstOrDefault(machine => machine.FsmName == "Control");
        if (control == null || Mount(control.Fsm) is not { } mount || mount == null || !mount.activeInHierarchy) return;

        var spines = new List<PlayMakerFSM>();
        foreach (Transform child in mount.transform)
            if (child.gameObject.activeSelf && IsSpine(child.name) && child.TryGetComponent<PlayMakerFSM>(out var spine))
                spines.Add(spine);

        if (spines.Count == 0)
        {
            // Read the local enemy's authored pattern. Some variants have four spines,
            // others also have six-spine fans. The cue carries no pattern data.
            var pattern = control.Fsm.GetState(Patterns[UnityEngine.Random.Range(0, Patterns.Length)]);
            if (pattern == null) return;
            var actions = pattern.Actions;
            for (int i = 0; i + 2 < actions.Length; i += 3)
            {
                if (actions[i] is not SpawnObjectFromGlobalPool spawn || spawn.gameObject.Value is not { } prefab ||
                    prefab == null || !IsSpine(prefab.name) || actions[i + 1] is not SetParent ||
                    actions[i + 2] is not SetRotation rotation) continue;
                var angle = Quaternion.Euler(rotation.xAngle.Value, rotation.yAngle.Value, rotation.zAngle.Value);
                var parent = mount.transform;
                var obj = ObjectPool.Spawn(prefab, parent, parent.position,
                    rotation.space == Space.Self ? parent.rotation * angle : angle, true);
                if (obj != null && obj.TryGetComponent<PlayMakerFSM>(out var spine)) spines.Add(spine);
            }
        }

        foreach (var spine in spines)
        {
            if (!spine.Fsm.Started) spine.Fsm.Start();
            if (spine.Fsm.ActiveStateName == "Idle") spine.Fsm.Event(Antic);
        }
    }
}
#endif
