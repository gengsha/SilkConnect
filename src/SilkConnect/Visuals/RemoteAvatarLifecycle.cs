#if WITH_SSMP
using System;
using HarmonyLib;
using SSMP.Api.Client;
using UnityEngine;

namespace SilkConnect.Visuals;

// SSMP 0.3.1 assigns the live container after checkout, and clears it before
// returning the slot to the pool. The public scene event is not the checkout.
internal static class RemoteAvatarLifecycle
{
    private static bool installed;
    internal static event Action<IClientPlayer>? Ready;
    internal static event Action<IClientPlayer>? Released;

    internal static void Install(Action<string> log)
    {
        if (installed) return;
        var type = typeof(IClientPlayer).Assembly.GetType("SSMP.Game.Client.ClientPlayerData");
        var target = type == null ? null : AccessTools.PropertySetter(type, nameof(IClientPlayer.PlayerContainer));
        if (target == null)
        {
            log("[avatar] SSMP container setter unavailable");
            return;
        }
        new Harmony("org.silkconnect.avatar").Patch(target,
            prefix: new HarmonyMethod(typeof(RemoteAvatarLifecycle), nameof(BeforeAssignment)),
            postfix: new HarmonyMethod(typeof(RemoteAvatarLifecycle), nameof(AfterAssignment)));
        installed = true;
    }

    private static void BeforeAssignment(IClientPlayer __instance, GameObject? __0)
    {
        if (__instance.PlayerContainer != null && __instance.PlayerContainer != __0)
            Released?.Invoke(__instance);
    }

    private static void AfterAssignment(IClientPlayer __instance)
    {
        if (__instance.PlayerContainer != null) Ready?.Invoke(__instance);
    }
}
#endif
