#if WITH_SSMP
using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SilkConnect.Room;

internal static class SsmpPingDisplay
{
    private static readonly Guid SupportedSsmp = new("fe22fb50-e31d-4908-b219-74ddb9b086d0");
    private static float nextRefresh;

    internal static void Install(Assembly assembly, Action<string> warn)
    {
        var closure = assembly.GetType("SSMP.Ui.PingInterface")?
            .GetNestedType("<>c__DisplayClass8_0", BindingFlags.NonPublic);
        var update = closure == null ? null : AccessTools.DeclaredMethod(closure, "<.ctor>b__0", Type.EmptyTypes);
        if (assembly.ManifestModule.ModuleVersionId != SupportedSsmp || update == null)
        {
            warn("SSMP ping display throttle requires the verified SSMP 0.3.1 build.");
            return;
        }
        try
        {
            new Harmony("org.silkconnect.ping-display").Patch(update,
                prefix: new HarmonyMethod(typeof(SsmpPingDisplay), nameof(BeforeRefresh)));
        }
        catch (Exception error)
        {
            warn($"SSMP ping display throttle could not be installed: {error}");
        }
    }

    internal static void Reset() => nextRefresh = 0;

    private static bool BeforeRefresh()
    {
        if (RoomPlugin.Client?.IsConnected != true || Time.unscaledTime < nextRefresh) return false;
        nextRefresh = Time.unscaledTime + 1f;
        return true;
    }
}
#endif
