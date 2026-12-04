#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
namespace SilkConnect.Combat;

internal sealed class NativeDamageCapture : IDisposable
{
    [ThreadStatic] private static NativeDamageCapture? current;
    private readonly NativeDamageCapture? previous;
    private readonly HitInstance hit;
    private readonly DamageObservation<HealthManager> observation = new();
    internal readonly int BeforeHp;
    internal IEnumerable<(HealthManager Target, int Before, int Applied)> Debits() => observation.Debits();
    private static readonly System.Reflection.FieldInfo SendDamageTo = AccessTools.Field(typeof(HealthManager), "sendDamageTo");
    internal static HealthManager? RedirectedTarget(HealthManager health) => SendDamageTo.GetValue(health) as HealthManager;
    internal NativeDamageCapture(HealthManager health, HitInstance hit)
    { BeforeHp = health.hp; this.hit = hit; previous = current; current = this; }
    public void Dispose() { if (ReferenceEquals(current, this)) current = previous; }
    private static void WriteHp(HealthManager health, int value)
    {
        int before = health.hp;
        if (before > 0 && value < before)
        {
            int rawDebit = before - value;
            bool bypass = current != null && (current.hit.AttackType == AttackTypes.Generic || current.hit.DamageDealt >= 9999);
            if (!bypass && rawDebit < 9999)
            {
                int scaled = SilkConnect.Scaling.DynamicHealthRuntime.ScaleAuthorityDamage(health, rawDebit);
                if (scaled != rawDebit)
                    value = Math.Max(before - scaled, -1000);
            }
        }
        health.hp = value;
        current?.observation.Write(health, before, value);
    }
    internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
    {
        var hp = AccessTools.Field(typeof(HealthManager), nameof(HealthManager.hp));
        var write = AccessTools.Method(typeof(NativeDamageCapture), nameof(WriteHp));
        int count = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Stfld && Equals(instruction.operand, hp))
            { instruction.opcode = OpCodes.Call; instruction.operand = write; count++; }
            yield return instruction;
        }
        if (count != 3) throw new InvalidOperationException($"Unsupported native TakeDamage HP writes: {count}, expected 3 for 1.0.30000.");
    }
}
#endif
