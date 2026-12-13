#if WITH_SSMP
using System;
using System.Reflection;
using HarmonyLib;

namespace SilkConnect.Room;

internal static class SsmpCrestCompatibility
{
    internal static void Install(Assembly assembly, Action<string> warn)
    {
        var converter = assembly.GetType("SSMP.Internals.CrestTypeExt");
        var crestType = assembly.GetType("SSMP.Internals.CrestType");
        var fromInternal = converter == null ? null : AccessTools.DeclaredMethod(converter, "FromInternal", new[] { typeof(string) });
        if (assembly.ManifestModule.ModuleVersionId != SsmpRuntimeIdentity.ModuleMvid ||
            fromInternal == null || crestType == null || fromInternal.ReturnType != crestType)
        {
            warn("SSMP Seafarer compatibility requires the verified SSMP 0.3.1 build.");
            return;
        }

        try
        {
            new Harmony("org.silkconnect.ssmp-crest-compatibility").Patch(fromInternal,
                prefix: new HarmonyMethod(typeof(SsmpCrestCompatibility), nameof(UseSupportedCrest)));
        }
        catch (Exception error)
        {
            warn($"SSMP Seafarer compatibility could not be installed: {error}");
        }
    }

    private static void UseSupportedCrest(ref string __0)
    {
        // SSMP 0.3.1 uses the same legacy enum for avatar settings, joining, and slash effects.
        // Only translate at that conversion boundary so native equips and save data keep Seafarer.
        if (__0 is "Seafarer" or "Seafarer_v2") __0 = "Hunter";
    }
}
#endif
