#if WITH_SSMP
using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SilkConnect.Room;

internal sealed class SsmpLocalNameplate : MonoBehaviour
{
    internal static void Install(Assembly assembly, Action<string> warn)
    {
        var manager = assembly.GetType("SSMP.Game.Client.PlayerManager");
        var create = manager == null ? null : AccessTools.DeclaredMethod(manager, "CreateUsername", new[] { typeof(GameObject) });
        if (assembly.ManifestModule.ModuleVersionId != SsmpRuntimeIdentity.ModuleMvid || create?.ReturnType != typeof(GameObject))
        {
            warn("SSMP local nameplate correction requires the verified SSMP 0.3.1 build.");
            return;
        }

        try
        {
            new Harmony("org.silkconnect.local-nameplate").Patch(create,
                postfix: new HarmonyMethod(typeof(SsmpLocalNameplate), nameof(AfterCreate)));
        }
        catch (Exception error)
        {
            warn($"SSMP local nameplate correction could not be installed: {error}");
        }
    }

    private static void AfterCreate(GameObject __0, GameObject __result)
    {
        // SSMP puts the local name under Hornet, whose X scale changes with facing.
        // A remote name is a sibling of the flipped sprite and needs no correction.
        if (__result != null && __0.GetComponent<HeroController>() != null)
            __result.AddComponent<SsmpLocalNameplate>();
    }

    private void LateUpdate()
    {
        var label = transform;
        if (label.lossyScale.x >= 0f) return;
        var scale = label.localScale;
        scale.x = -scale.x;
        label.localScale = scale;
    }
}
#endif
