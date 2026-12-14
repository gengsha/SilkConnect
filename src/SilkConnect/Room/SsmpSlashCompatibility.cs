#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace SilkConnect.Room;

internal static class SsmpSlashCompatibility
{
    private const string Effects = "SSMP.Animation.Effects.";
    private const byte Rage = 1 << 0, Longclaw = 1 << 1, Fire = 1 << 2, Poison = 1 << 3;

    internal static void Install(Assembly assembly, Action<string> warn)
    {
        if (AccessTools.DeclaredMethod(typeof(HeroNailImbuement), "get_CurrentElement") != null) return;
        if (assembly.ManifestModule.ModuleVersionId != SsmpRuntimeIdentity.ModuleMvid)
        {
            warn("SSMP slash compatibility requires the verified SSMP 0.3.1 build.");
            return;
        }

        var harmony = new Harmony("org.silkconnect.ssmp-slash-compatibility");
        try
        {
            foreach (string name in new[] { "SlashBase", "NeedleStrike" })
            {
                var caller = AccessTools.DeclaredMethod(assembly.GetType(Effects + name, true)!, "GetEffectInfo", Type.EmptyTypes);
                if (caller == null || caller.ReturnType != typeof(byte[]))
                    throw new MissingMethodException(Effects + name, "GetEffectInfo");
                harmony.Patch(caller, transpiler: new HarmonyMethod(typeof(SsmpSlashCompatibility), nameof(ReplaceLegacyEncoder)));
            }
        }
        catch (Exception error)
        {
            harmony.UnpatchSelf();
            warn($"SSMP slash compatibility could not be installed: {error}");
        }
    }

    private static IEnumerable<CodeInstruction> ReplaceLegacyEncoder(IEnumerable<CodeInstruction> instructions)
    {
        // Harmony cannot decode the encoder's removed game method. Replace the call in both wrappers.
        int replacements = 0;
        var replacement = AccessTools.DeclaredMethod(typeof(SsmpSlashCompatibility), nameof(Encode));
        foreach (var instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Call && instruction.operand is MethodInfo method &&
                method.DeclaringType?.FullName == Effects + "SlashBase" && method.Name == "GetSlashEffectInfo")
            {
                instruction.operand = replacement;
                replacements++;
            }
            yield return instruction;
        }
        if (replacements != 1) throw new InvalidOperationException("Unexpected SSMP slash encoder call site.");
    }

    private static byte[] Encode()
    {
        var hero = HeroController.instance;
        byte flags = 0;
        // SSMP 0.3.1 writes one byte with these four bit positions. It has no salt effect bit.
        if (PlayerData.instance.CurrentCrestID == "Warrior" && hero.WarriorState.IsInRageMode) flags |= Rage;
        if (GlobalSettings.Gameplay.LongNeedleTool.IsEquipped) flags |= Longclaw;
        // Match NailAttackBase.OnSlashStarting's element selection on this game version.
        switch (hero.NailImbuement.GetCurrentElement(false))
        {
            case NailElements.Fire:
            case NailElements.FireSalt:
                flags |= Fire;
                break;
            case NailElements.Poison:
            case NailElements.PoisonSalt:
                flags |= Poison;
                break;
        }
        return new[] { flags };
    }
}
#endif
