#if WITH_SSMP
using System;
using System.Reflection;
using HarmonyLib;
using SilkConnect.Room;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect.Combat;

internal static class BayEnvironmentSync
{
    internal const byte SaltsporeCue = 40;
    internal const byte TouchBreakState = 41;
    internal const byte BenchRestCue = 42;
    private const string BenchRest = "BayBenchRest";
    private static readonly MethodInfo SaltsporeTrigger = AccessTools.Method(typeof(Saltspore), "TriggerExplode");
    private static readonly MethodInfo Break = AccessTools.Method(typeof(TouchBreak), "Break");
    private static readonly MethodInfo Respawn = AccessTools.Method(typeof(RespawnEnemyInScene), "Respawn");
    private static readonly FieldInfo SaltsporeTriggered = AccessTools.Field(typeof(Saltspore), "isTriggered");
    private static readonly FieldInfo TouchBroken = AccessTools.Field(typeof(TouchBreak), "isBroken");
    private static RoomClient? room;
    private static bool applying;
    private static int lastBenchFrame = -1;

    internal static void Install(Harmony harmony, RoomClient client)
    {
        room = client;
        harmony.Patch(SaltsporeTrigger, postfix: new HarmonyMethod(typeof(BayEnvironmentSync), nameof(AfterSaltspore)),
            prefix: new HarmonyMethod(typeof(BayEnvironmentSync), nameof(BeforeSaltspore)));
        harmony.Patch(Break, postfix: new HarmonyMethod(typeof(BayEnvironmentSync), nameof(AfterBreak)),
            prefix: new HarmonyMethod(typeof(BayEnvironmentSync), nameof(BeforeBreak)));
        harmony.Patch(Respawn, prefix: new HarmonyMethod(typeof(BayEnvironmentSync), nameof(BeforeRespawn)));
    }

    internal static bool IsBayScene(string scene) => scene.StartsWith("Bay_", StringComparison.Ordinal);

    internal static bool IsCue(WorldAuxPacket packet) =>
        packet.Kind == WorldAuxKind.SceneCue && packet.Outcome is SaltsporeCue or BenchRestCue ||
        packet.Kind == WorldAuxKind.StageState && packet.Outcome == TouchBreakState;

    internal static bool Valid(WorldAuxPacket packet) => packet.Scope == 0 && packet.Attempt == 0 &&
        IsBayScene(packet.Scene) && packet.Source == 0 && !packet.HasVisual && !packet.IsDrop &&
        !packet.PersistentDrop && !packet.SemiPersistent && (packet.Outcome switch
        {
            SaltsporeCue => (packet.Scene is "Bay_02" or "Bay_03" or "Bay_04" or "Bay_Fort_06" or "Bay_Fort_07" or
                "Bay_Island_Test" or "Bay_Island_Twins" or "Bay_Mansion_Basement") &&
                packet.Angle is >= 0 and <= 10 && packet.ScaleX is 0 or 1,
            TouchBreakState => packet.Scene.StartsWith("Bay_Cave_", StringComparison.Ordinal),
            BenchRestCue => packet.Prefab == BenchRest,
            _ => false
        });

    private static void BeforeSaltspore(Saltspore __instance, out bool __state) =>
        __state = !applying && __instance.isActiveAndEnabled && SaltsporeTriggered.GetValue(__instance) is false;

    private static void AfterSaltspore(Saltspore __instance, bool __0, float __1, bool __state)
    {
        if (__state && SaltsporeTriggered.GetValue(__instance) is true)
            Send(__instance, WorldAuxKind.SceneCue, SaltsporeCue, __1, __0);
    }

    private static void BeforeBreak(TouchBreak __instance, out bool __state) =>
        __state = !applying && TouchBroken.GetValue(__instance) is false;

    private static void AfterBreak(TouchBreak __instance, bool __state)
    {
        if (__state && __instance != null && TouchBroken.GetValue(__instance) is true)
            Send(__instance, WorldAuxKind.StageState, TouchBreakState);
    }

    private static bool BeforeRespawn(RespawnEnemyInScene __instance)
    {
        // The normal WorldCombat lifecycle replicates the authority's native respawn.
        if (applying || !IsBayScene(__instance.gameObject.scene.name) ||
            !WorldCombat.TryBayEnvironmentContext(__instance.gameObject.scene.name, out var packet) ||
            WorldCombat.RefreshAuxiliary(packet, true) ||
            !WorldCombat.IsAmbientActorRoot(__instance.gameObject)) return true;
        if (lastBenchFrame != Time.frameCount && HeroController.UnsafeInstance is { } hero)
        {
            lastBenchFrame = Time.frameCount;
            Send(packet, WorldAuxKind.SceneCue, BenchRestCue, BenchRest, hero.transform.position);
        }
        return false;
    }

    private static void Send(Component source, WorldAuxKind kind, byte id, float delay = 0f, bool triggeredByHero = false)
    {
        var scene = source.gameObject.scene.name;
        if (!IsBayScene(scene) || !WorldCombat.TryBayEnvironmentContext(scene, out var packet)) return;
        packet.Angle = delay;
        packet.ScaleX = triggeredByHero ? 1 : 0;
        Send(packet, kind, id, TransformPath.PathOf(source.transform), source.transform.position);
    }

    private static void Send(WorldAuxPacket packet, WorldAuxKind kind, byte id, string path, Vector3 position)
    {
        packet.Kind = kind;
        packet.Outcome = id;
        packet.Prefab = path;
        packet.Id = Guid.NewGuid().ToString("N");
        packet.Sequence = 1;
        (packet.X, packet.Y, packet.Z) = (position.x, position.y, position.z);
        if (packet.Valid && Valid(packet)) room?.SendAuxiliary(packet);
    }

    internal static void Apply(WorldAuxPacket packet)
    {
        var scene = SceneManager.GetActiveScene();
        if (!Valid(packet) || scene.name != packet.Scene) return;
        applying = true;
        try
        {
            if (packet.Outcome == BenchRestCue)
            {
                if (!WorldCombat.RefreshAuxiliary(packet, true)) return;
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var enemy in root.GetComponentsInChildren<RespawnEnemyInScene>(true))
                        if (WorldCombat.IsAmbientActorRoot(enemy.gameObject))
                            Respawn.Invoke(enemy, null);
                return;
            }
            var target = TransformPath.FindInScene(scene, packet.Prefab.AsSpan());
            if (target == null || Mathf.Abs(target.position.x - packet.X) > 1 || Mathf.Abs(target.position.y - packet.Y) > 1) return;
            if (packet.Outcome == SaltsporeCue && target.GetComponent<Saltspore>() is { } spore && spore != null &&
                spore.isActiveAndEnabled && SaltsporeTriggered.GetValue(spore) is false)
                SaltsporeTrigger.Invoke(spore, new object[] { packet.ScaleX == 1f, packet.Angle });
            if (packet.Outcome == TouchBreakState && target.GetComponent<TouchBreak>() is { } touch && touch != null &&
                TouchBroken.GetValue(touch) is false)
                Break.Invoke(touch, null);
        }
        finally { applying = false; }
    }
}
#endif
