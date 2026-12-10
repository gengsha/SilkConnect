#if WITH_SSMP
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HutongGames.PlayMaker;
using UnityEngine;

namespace SilkConnect.Combat;

internal static class SongGolemRocks
{
    internal const string Scene = "Bone_East_08";
    internal const byte Cue = 17;
    private const string Drop = "Drop", Blow = "Blow", Dormant = "Dormant";
    private const string PoolRoot = "Boss Scene[0]/Lava Rocks[0]/Rocks ";
    private static readonly ConditionalWeakTable<Transform, string> RockPaths = new();

    internal static void Install(Harmony harmony) => harmony.Patch(
        AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) }),
        prefix: new HarmonyMethod(typeof(SongGolemRocks), nameof(BeforeEnter)),
        postfix: new HarmonyMethod(typeof(SongGolemRocks), nameof(AfterEnter)));

    private static bool IsRock(PlayMakerFSM? machine) => machine != null && machine.FsmName == "Control" &&
        machine.gameObject.scene.name == Scene && machine.name is "SG Lava Rock" or "SG Lava Rock (1)" or "SG Lava Rock (2)" or "SG Lava Rock (3)";

    private static bool IsRockPath(string path)
    {
        if (!path.StartsWith(PoolRoot, StringComparison.Ordinal) || path.Length <= PoolRoot.Length ||
            path[PoolRoot.Length] is not ('L' or 'M' or 'R')) return false;
        return path.Substring(PoolRoot.Length + 1) is
            "[0]/Rock Pool[0]/SG Lava Rock[0]" or "[0]/Rock Pool[0]/SG Lava Rock (1)[0]" or
            "[0]/Rock Pool[0]/SG Lava Rock (2)[0]" or "[0]/Rock Pool[0]/SG Lava Rock (3)[0]";
    }

    private static void BeforeEnter(Fsm __instance, FsmState __0, out string? __state)
    {
        __state = null;
        if (__0.Name is not (Drop or Blow) || __instance.Owner is not PlayMakerFSM machine || !IsRock(machine)) return;
        var rock = machine.transform;
        // Drop temporarily unparents the rock. Retain its pool identity for Blow.
        if (!RockPaths.TryGetValue(rock, out var path))
        {
            path = CombatSceneObjects.PathOf(rock);
            if (!IsRockPath(path)) return;
            RockPaths.Add(rock, path);
        }
        __state = path;
    }

    private static void AfterEnter(Fsm __instance, FsmState __0, string? __state)
    {
        if (__state == null || __instance.Owner is not PlayMakerFSM machine || machine.ActiveStateName != __0.Name ||
            machine.GetComponent<Rigidbody2D>() is not { } body) return;
        BossCueSync.SendSongGolemRock(__state, __0.Name, body);
    }

    internal static void Replay(WorldAuxPacket packet, Action<string>? log)
    {
        if (packet.Scene != Scene || packet.Scope != 0 || packet.Item is not (Drop or Blow) || !IsRockPath(packet.Prefab)) return;
        var rock = BossStageSync.ResolveTarget(packet.Prefab);
        if (rock == null) return;
        var machine = rock.GetComponents<PlayMakerFSM>().FirstOrDefault(IsRock);
        if (machine == null || rock.GetComponent<Rigidbody2D>() is not { } body) return;
        if (packet.Item == Drop)
        {
            if (PlayerData.instance.defeatedSongGolem || machine.ActiveStateName != Dormant) return;
            body.position = new Vector2(packet.X, packet.Y);
        }
        else if (machine.ActiveStateName != Drop) return;
        machine.SetState(packet.Item);
        if (packet.Item == Drop && machine.ActiveStateName == Drop)
        {
            body.position = new Vector2(packet.X, packet.Y);
            body.rotation = packet.Angle;
            body.linearVelocity = new Vector2(packet.ScaleX, packet.ScaleY);
            body.angularVelocity = packet.Z;
        }
        if (TestRuntime.IsRoomTest && machine.ActiveStateName == packet.Item)
            log?.Invoke($"[song-golem-rock] replay action={packet.Item} path={packet.Prefab} x={packet.X:F2} y={packet.Y:F2}");
    }
}
#endif
