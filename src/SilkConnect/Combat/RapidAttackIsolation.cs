#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
namespace SilkConnect.Combat;

// Adapted design: HC v0.3.3 IndependentHitEvasion, ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd.
// HC-owned changes GPL-3.0-only; HKMP upstream remains LGPL-2.1-or-later.
// Silksong's evasion timer is deliberately untouched: only the measured rapid
// bullet/bomb/storm counters are scoped to each validated attacking connection.
internal static class RapidAttackIsolation
{
    private static readonly FieldInfo[] Timers = { Field("rapidBulletTimer"), Field("rapidBombTimer"), Field("rapidStormTimer") };
    private static readonly FieldInfo[] Counts = { Field("rapidBulletCount"), Field("rapidBombCount"), Field("rapidStormCount") };
    private static ConditionalWeakTable<HealthManager, Dictionary<SceneParticipant, State>> states = new();
    [ThreadStatic] private static Scope? current;
    private sealed class State
    {
        internal readonly float[] Until = new float[3];
        internal readonly int[] Counts = new int[3];
    }
    private static FieldInfo Field(string name) => AccessTools.Field(typeof(HealthManager), name);
    internal static void Install(Harmony harmony)
    {
        foreach (string method in new[] { "Hit", "TakeDamage" })
            harmony.Patch(AccessTools.Method(typeof(HealthManager), method, new[] { typeof(HitInstance) }),
                prefix: new HarmonyMethod(typeof(RapidAttackIsolation), nameof(Before)) { priority = Priority.Last },
                finalizer: new HarmonyMethod(typeof(RapidAttackIsolation), nameof(After)));
    }
    internal static void Clear() => states = new ConditionalWeakTable<HealthManager, Dictionary<SceneParticipant, State>>();
    internal static void Forget(HealthManager target) => states.Remove(target);
    private static void Before(HealthManager __instance, HitInstance __0, bool __runOriginal, out IDisposable? __state)
    {
        __state = null;
        if (!__runOriginal || CombatRuntime.AttackOwner(__instance, __0) is not { } player ||
            current is { } active && active.Target == __instance && active.Player.Equals(player)) return;
        var players = states.GetOrCreateValue(__instance);
        if (!players.TryGetValue(player, out var state)) players.Add(player, state = new State());
        __state = new Scope(__instance, player, state);
    }
    private static void After(IDisposable? __state) => __state?.Dispose();
    private sealed class Scope : IDisposable
    {
        internal readonly HealthManager Target;
        internal readonly SceneParticipant Player;
        private readonly State state;
        private readonly float[] priorTimers = new float[3];
        private readonly int[] priorCounts = new int[3];
        private readonly Scope? previous;
        internal Scope(HealthManager target, SceneParticipant player, State state)
        {
            Target = target; Player = player; this.state = state; previous = current; current = this;
            for (int i = 0; i < 3; i++)
            {
                priorTimers[i] = (float)Timers[i].GetValue(target); priorCounts[i] = (int)Counts[i].GetValue(target);
                float remaining = Mathf.Max(0f, state.Until[i] - Time.time);
                Timers[i].SetValue(target, remaining);
                Counts[i].SetValue(target, remaining > 0f ? state.Counts[i] : 0);
            }
        }
        public void Dispose()
        {
            if (!ReferenceEquals(current, this)) return;
            current = previous;
            if (Target == null) return;
            for (int i = 0; i < 3; i++)
            {
                state.Until[i] = Time.time + Mathf.Max(0f, (float)Timers[i].GetValue(Target));
                state.Counts[i] = (int)Counts[i].GetValue(Target);
                Timers[i].SetValue(Target, priorTimers[i]); Counts[i].SetValue(Target, priorCounts[i]);
            }
        }
    }
}
#endif
