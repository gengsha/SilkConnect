#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using SilkConnect.Rescue;
using SilkConnect.Spectate;
using UnityEngine;

namespace SilkConnect.Room;

// Optional, local integrations only. Never load a third-party assembly ourselves.
internal static class ModPackCompatibility
{
    private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly Harmony Hooks = new("org.silkconnect.room.optional");
    private static readonly List<Func<bool>> Windows = new();
    private static readonly List<MethodInfo> Bars = new();
    private static ConfigEntry<KeyboardShortcut>? managerKey;
    private static Action<string>? log;

    internal static KeyCode RankingKey => managerKey?.Value.MainKey == KeyCode.F1 ? KeyCode.F4 : KeyCode.F1;

    internal static bool MenuOpen
    {
        get
        {
            for (int i = Windows.Count - 1; i >= 0; i--)
            {
                try { if (Windows[i]()) return true; }
                catch (Exception ex) { Windows.RemoveAt(i); log?.Invoke($"[compat] window disabled: {ex.Message}"); }
            }
            return false;
        }
    }

    internal static void Install(Action<string> logger)
    {
        if (!RoomPlugin.SupportedGameBuild) return;
        log = logger;
        Bind("com.bepis.bepinex.configurationmanager", "18.3", plugin =>
        {
            plugin.Config.TryGetEntry("General", "Show config manager", out managerKey);
            Watch(plugin.GetType(), "DisplayingWindow", () => plugin);
        });
        Bind("buildyourownbench", "1.2.0", plugin =>
            BuildYourOwnBenchCompatibility.Install(Hooks, plugin.GetType(), logger));
        Bind("100hps.QuickTeleport", "1.1.1", plugin =>
        {
            var type = plugin.GetType();
            var ui = type.GetField("uiManager", Members) ?? throw new MissingFieldException("uiManager");
            Watch(ui.FieldType, "IsUIVisible", () => ui.GetValue(null));
            Guard(type, "CanPerformTeleportOperations");
        });
        Bind("silksong.mod.BonfireTeleport", "1.0.5", _ => Guard(typeof(MapMarkerMenu), "PlaceMarker"));
        Bind("com.xiaohai.HealthBarPro", "1.0.1", plugin =>
        {
            foreach (string name in new[] { "BossHealthBar", "HealthBar" })
            {
                var type = plugin.GetType().Assembly.GetType("Silk_HpBar_PRO." + name, true)!;
                Bars.Add(type.GetMethod("OnTakeDamage", Members, null, Type.EmptyTypes, null)
                    ?? throw new MissingMethodException(name, "OnTakeDamage"));
            }
        });
        logger($"[compat] windows={Windows.Count} bars={Bars.Count} ranking={RankingKey}");
    }

    private static void Bind(string id, string version, Action<BaseUnityPlugin> bind)
    {
        if (!Chainloader.PluginInfos.TryGetValue(id, out var info) || info.Instance == null) return;
        if (info.Metadata.Version.ToString() != version) { log?.Invoke($"[compat] skip {id} {info.Metadata.Version}"); return; }
        try { bind(info.Instance); }
        catch (Exception ex) { log?.Invoke($"[compat] {id} unavailable: {ex}"); }
    }

    private static void Watch(Type type, string name, Func<object?> target)
    {
        var getter = type.GetProperty(name, Members)?.GetGetMethod(true) ?? throw new MissingMemberException(type.Name, name);
        Windows.Add(() => getter.IsStatic ? getter.Invoke(null, null) is true :
            target() is { } instance && getter.Invoke(instance, null) is true);
    }

    private static void Guard(Type type, string name)
    {
        var method = type.GetMethod(name, Members) ?? throw new MissingMethodException(type.Name, name);
        Hooks.Patch(method, prefix: new HarmonyMethod(typeof(ModPackCompatibility), nameof(AllowTravel)) { priority = Priority.First });
    }

    private static bool AllowTravel() => ModPackRules.AllowTravel(RoomPlugin.Client?.IsConnected == true,
        RescueClient.IsLocalHeroUnavailableForDeathCocoon, RescuePlugin.Client?.Spectating == true, SpectateRuntime.IsActive);

    // Replicas receive HP snapshots instead of native TakeDamage. Wake the bar only, never replay a hit.
    internal static void ApplyHp(HealthManager health, int hp, bool replica)
    {
        int previous = health.hp;
        health.hp = hp;
        if (Bars.Count == 0 || !ModPackRules.WakeHealthBar(replica, previous, hp)) return;
        for (int i = Bars.Count - 1; i >= 0; i--)
        {
            try
            {
                var bar = health.GetComponent(Bars[i].DeclaringType);
                if (bar != null) Bars[i].Invoke(bar, null);
            }
            catch (Exception ex) { Bars.RemoveAt(i); log?.Invoke($"[compat] bar disabled: {ex.Message}"); }
        }
    }

    internal static void Release()
    {
        Hooks.UnpatchSelf();
        BuildYourOwnBenchCompatibility.Release();
        Windows.Clear();
        Bars.Clear();
        managerKey = null;
        log = null;
    }
}
#endif
