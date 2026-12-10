#if WITH_SSMP
using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using SilkConnect.Rescue;
using SilkConnect.Room;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

internal static class SilkMotherPresentation
{
    private const string RubbleRoot = "Boss Scene[0]/Rubble Fields[0]/";
    private const string BossScene = "Boss Scene";
    private const string DeathSequence = "Death Sequence";
    private const string ShortAttack = "Set Attack", LongAttack = "Set Attack Long";
    private static readonly Dictionary<string, PlayMakerFSM> activeRubble = new(StringComparer.Ordinal);
    private static readonly Dictionary<ushort, RescueVisualHide> aftermathAvatars = new();
    private static readonly Dictionary<PlayMakerFSM, RescueVisualHide> idleRubble = new();
    private static bool inAftermath;

    private static bool IsRubbleField(string name) => name is "Rubble Field L" or "Rubble Field M" or "Rubble Field R";

    internal static bool OwnsRubble(string scene, string path) => scene == SilkMotherIntro.Scene &&
        (path.StartsWith(RubbleRoot + "Rubble Field L[0]/", StringComparison.Ordinal) ||
         path.StartsWith(RubbleRoot + "Rubble Field M[0]/", StringComparison.Ordinal) ||
         path.StartsWith(RubbleRoot + "Rubble Field R[0]/", StringComparison.Ordinal));

    internal static void ObserveStateEntry(Fsm machine, string state)
    {
        if (machine.Owner is not PlayMakerFSM owner || owner.gameObject.scene.name != SilkMotherIntro.Scene) return;
        if (state is ShortAttack or LongAttack or "Idle" && owner.FsmName == "FSM" && IsRubbleField(owner.name) &&
            CombatSceneObjects.PathOf(owner.transform) == RubbleRoot + owner.name + "[0]")
        {
            if (state == "Idle")
            {
                if (activeRubble.TryGetValue(owner.name, out var replay) && replay == owner)
                    ClearIdleRubble(owner);
                return;
            }
            if (idleRubble.Remove(owner, out var hidden)) hidden.Restore();
            // Let the authored controller animate, damage, fade and stop its own field on each machine.
            BossCueSync.SendSilkRubble(owner.name, state == LongAttack);
        }
        else if (owner.name == DeathSequence && owner.FsmName == "Control" &&
            owner.transform.parent is { name: BossScene } root)
        {
            if (state is "Death Slashes Up" or "Death Slashes Up E") inAftermath = true;
            if (state is "Death Start" or "Death Start E" && inAftermath &&
                RoomPlugin.Client?.IsConnected == true && root.Find("Silk Boss") is { } boss)
                RetireFingerBlades(boss);
        }
    }

    internal static void ReplayRubble(WorldAuxPacket packet, Action<string>? log)
    {
        if (packet.Scene != SilkMotherIntro.Scene || packet.Scope != 0 || !IsRubbleField(packet.Prefab)) return;
        if (!activeRubble.TryGetValue(packet.Prefab, out var field) || field == null)
        {
            field = null;
            foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
            {
                if (root.name != BossScene || root.transform.Find("Rubble Fields/" + packet.Prefab) is not { } node) continue;
                field = node.GetComponent<PlayMakerFSM>();
                if (field != null && field.FsmName == "FSM") activeRubble[packet.Prefab] = field;
                break;
            }
        }
        if (field == null || field.ActiveStateName != "Idle") return;
        field.SendEvent(packet.PersistentDrop ? "ATTACK LONG" : "ATTACK");
        if (TestRuntime.IsRoomTest) log?.Invoke($"[native-stage] silk rubble replay field={field.name} state={field.ActiveStateName}");
    }

    private static void ClearIdleRubble(PlayMakerFSM field)
    {
        // Native End stops the warning group and fades Boulder Field. Its child
        // emitters can still leave visible particles on a replaying client.
        foreach (var particle in field.GetComponentsInChildren<ParticleSystem>(true))
            particle.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
        if (field.transform.Find("Boulder Field") is { } boulders && !idleRubble.ContainsKey(field))
        {
            var hide = new RescueVisualHide();
            hide.Hide(boulders.gameObject);
            idleRubble.Add(field, hide);
        }
    }

    private static void RetireFingerBlades(Transform boss)
    {
        // Phase Control only hides the boss's own mesh. The six independently
        // rendered combat blades have no role once the local death scene starts.
        foreach (var node in NativeChildOwnership.Nodes(boss))
            if (node.name is "Finger Blade L" or "Finger Blade M" or "Finger Blade R")
                node.gameObject.SetActive(false);
    }

    internal static void ClearRubble()
    {
        foreach (var field in activeRubble.Values)
            if (field != null && field.ActiveStateName is "Silk Yank" or "Antic" or "Rock Spawn")
                field.SendEvent("ATTACK CLEAR");
    }

    internal static void RefreshAftermathAvatars(RoomClient room, Action<string>? log)
    {
        if (!inAftermath || room.Api?.ClientManager is not { } manager) return;
        // The native death sequence stages one Hornet. The remote avatar may still
        // be in its arena pose while each player runs the sequence at their own pace.
        foreach (var player in manager.Players)
        {
            if (!player.IsInLocalScene || player.PlayerContainer is not { } avatar || avatar == null) continue;
            if (!aftermathAvatars.TryGetValue(player.Id, out var hide))
            {
                aftermathAvatars[player.Id] = hide = new RescueVisualHide();
                if (TestRuntime.IsRoomTest) log?.Invoke($"[boss-outcome] hid silk aftermath avatar player={player.Id}");
            }
            hide.Hide(avatar);
        }
    }

    internal static void Reset()
    {
        inAftermath = false;
        foreach (var hide in aftermathAvatars.Values) hide.Restore();
        aftermathAvatars.Clear();
        foreach (var hide in idleRubble.Values) hide.Restore();
        idleRubble.Clear();
        activeRubble.Clear();
    }
}
#endif
