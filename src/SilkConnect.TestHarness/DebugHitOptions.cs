using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SilkConnect;

// Changes only the metadata of real local needle contacts in disposable probes.
internal sealed class DebugHitOptions : IDisposable
{
    private static DebugHitOptions? active;
    private readonly Harmony harmony = new("org.silkconnect.debug-hit-options");
    private readonly Dictionary<HealthManager, bool> originalSilk = new();
    private readonly string path;
    private readonly HitSilkGeneration generation;
    private readonly bool first, zeroDamage;
    private int contacts;
    internal DebugHitOptions(JObject args)
    {
        if (!TestRuntime.IsRoomTest || !TestRuntime.IsSilent) throw new InvalidOperationException("An isolated room test is required.");
        path = args.Value<string>("path") ?? throw new ArgumentException("An exact enemy path is required.");
        if (!Enum.TryParse(args.Value<string>("mode") ?? "Full", out generation) || !Enum.IsDefined(typeof(HitSilkGeneration), generation))
            throw new ArgumentException("Unknown native silk mode.");
        first = args.Value<bool?>("first") ?? true;
        zeroDamage = args.Value<bool?>("zeroDamage") == true;
        var target = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<HealthManager>(true))
            .Single(item => DebugCombatProbe.PathOf(item.transform) == path);
        var field = AccessTools.Field(typeof(HealthManager), "doNotGiveSilk");
        originalSilk.Add(target, (bool)field.GetValue(target));
        field.SetValue(target, args.Value<bool?>("forbidden") ?? false);
        harmony.Patch(AccessTools.Method(typeof(HealthManager), nameof(HealthManager.Hit), new[] { typeof(HitInstance) }),
            prefix: new HarmonyMethod(typeof(DebugHitOptions), nameof(Contact)) { priority = Priority.First });
        active = this;
    }
    private static void Contact(HealthManager __instance, ref HitInstance __0)
    {
        if (active is not { } options || __0.AttackType != AttackTypes.Nail ||
            !options.originalSilk.ContainsKey(__instance) || __0.Source == null || HeroController.instance is not { } hero ||
            !__0.Source.transform.IsChildOf(hero.transform)) return;
        if (options.zeroDamage) __0.Multiplier = 0f;
        __0.SilkGeneration = options.generation; __0.IsFirstHit = options.first; options.contacts++;
    }
    internal JObject Status() => new() { ["path"] = path, ["mode"] = generation.ToString(), ["first"] = first, ["zeroDamage"] = zeroDamage, ["nativeContacts"] = contacts };
    public void Dispose()
    {
        if (ReferenceEquals(active, this)) active = null;
        harmony.UnpatchSelf();
        foreach (var item in originalSilk) if (item.Key != null) AccessTools.Field(typeof(HealthManager), "doNotGiveSilk").SetValue(item.Key, item.Value);
        originalSilk.Clear();
    }
}
