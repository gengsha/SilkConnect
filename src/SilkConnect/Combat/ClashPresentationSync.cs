#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using SilkConnect.Api;
using SilkConnect.Room;
using UnityEngine;

namespace SilkConnect.Combat;

internal sealed class ClashPresentationSync
{
    private static uint sequence;
    private readonly Dictionary<ushort, (ulong Connection, int Visit, AttackSequenceWindow Seen)> received = new();
    private int localVisit;

    internal static void Install(Harmony harmony)
    {
        var coroutine = AccessTools.Method(typeof(DamageHero), "NailClash");
        var iterator = coroutine.GetCustomAttribute<IteratorStateMachineAttribute>()?.StateMachineType ??
            Array.Find(typeof(DamageHero).GetNestedTypes(BindingFlags.NonPublic),
                type => type.Name.StartsWith("<NailClash>", StringComparison.Ordinal));
        if (iterator == null) { Debug.LogWarning("[clash] NailClash iterator not found"); return; }
        harmony.Patch(AccessTools.Method(iterator, "MoveNext"),
            transpiler: new HarmonyMethod(typeof(ClashPresentationSync), nameof(CaptureSparks)));
    }

    // Only the native coroutine's spark calls. The game has already chosen the
    // direction offset and prefab; replay never enters this coroutine again.
    private static IEnumerable<CodeInstruction> CaptureSparks(IEnumerable<CodeInstruction> code)
    {
        var spawn = AccessTools.Method(typeof(ObjectPoolExtensions), nameof(ObjectPoolExtensions.Spawn),
            new[] { typeof(GameObject), typeof(Vector3) });
        var observe = AccessTools.Method(typeof(ClashPresentationSync), nameof(SpawnAndPublish));
        foreach (var instruction in code)
        {
            if (instruction.Calls(spawn)) instruction.operand = observe;
            yield return instruction;
        }
    }

    private static bool InGameplay => GameManager.UnsafeInstance is { IsInSceneTransition: false } game &&
        game.GameState != GlobalEnums.GameState.CUTSCENE && !BossOutcomeSync.InPhantomFinale;

    private static GameObject? SpawnAndPublish(GameObject prefab, Vector3 point)
    {
        var spark = ObjectPoolExtensions.Spawn(prefab, point);
        try
        {
            if (spark == null || RoomPlugin.Client is not { IsConnected: true, HasSceneAudience: true } room ||
                room.CurrentVisit == 0 || !InGameplay) return spark;
            bool small = prefab == GlobalSettings.Effects.NailClashParryEffectSmall;
            if (!small && prefab != GlobalSettings.Effects.NailClashParryEffect) return spark;
            room.SendCombat(new CombatPacket { Kind = CombatKind.PlayerClash, Visit = room.CurrentVisit,
                Revision = ++sequence, X = point.x, Y = point.y, SmallClash = small });
            ushort localId = room.TryGetLocalParticipant(out var id, out _) ? id : (ushort)0;
            SilkConnectApiBridge.NotifyLocalClash(localId, point.x, point.y, small);
            if (TestRuntime.IsRoomTest) Debug.Log($"[clash] sent seq={sequence} small={small} point={point}");
        }
        catch (Exception error) { Debug.LogWarning($"[clash] publish failed: {error}"); }
        return spark;
    }

    internal void Receive(RoomClient room, CombatPacket packet)
    {
        if (!packet.ValidClash || !room.MatchesPresentation(packet) || !InGameplay ||
            room.Api?.ClientManager.GetPlayer(packet.Attacker) is not { IsInLocalScene: true }) return;
        if (localVisit != packet.Visit) { received.Clear(); localVisit = packet.Visit; }
        if (!received.TryGetValue(packet.Attacker, out var from) || from.Connection != packet.AttackerConnection ||
            from.Visit != packet.AttackerVisit)
            received[packet.Attacker] = from = (packet.AttackerConnection, packet.AttackerVisit, new AttackSequenceWindow());
        if (!from.Seen.TryAccept(packet.Revision)) return;

        // Never run NailParry, FreezeMoment, shake, recoil or the PARRIED FSM event on a spectator.
        var point = new Vector3(packet.X, packet.Y, 0f);
        var prefab = packet.SmallClash ? GlobalSettings.Effects.NailClashParryEffectSmall : GlobalSettings.Effects.NailClashParryEffect;
        var spark = ObjectPoolExtensions.Spawn(prefab, point);
        var sound = GlobalSettings.Effects.NailClashParrySound.SpawnAndPlayOneShot(point, null);
        SilkConnectApiBridge.NotifyRemoteClash(packet.Attacker, packet.X, packet.Y, packet.SmallClash);
        if (TestRuntime.IsRoomTest) Debug.Log($"[clash] replay seq={packet.Revision} small={packet.SmallClash} point={point} spark={spark != null && spark.activeInHierarchy} audio={sound != null}");
    }
}
#endif
