#if WITH_SSMP
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
namespace SilkConnect.Combat;

// The installed native method remains the authority for Reaper payout, spread,
// effects and local equipment. Only its attacker-resource section is callable
// after a validated one-shot receipt; HP, enemy events and deaths are excluded.
internal static class NativeAttackerEffects
{
    private static readonly Func<HealthManager, HitInstance, bool, bool> Immune =
        AccessTools.MethodDelegate<Func<HealthManager, HitInstance, bool, bool>>(
            AccessTools.Method(typeof(HealthManager), "IsImmuneTo", new[] { typeof(HitInstance), typeof(bool) }));
    private static readonly AccessTools.FieldRef<HealthManager, BlackThreadState> BlackThread =
        AccessTools.FieldRefAccess<HealthManager, BlackThreadState>("blackThreadState");

    [ThreadStatic] private static bool cosmetic;
    internal static bool IsCosmetic => cosmetic;
    internal static void PlayImpact(HealthManager target, HitInstance hit)
    {
        bool previous = cosmetic;
        cosmetic = true;
        try
        {
            // TakeDamage freezes on a critical hit just before the impact section.
            if (hit.CriticalHit) GameManager.instance?.FreezeMoment(GlobalEnums.FreezeMomentTypes.HeroDamageShort, null);
            Impact(target, hit);
        }
        finally { cosmetic = previous; }
    }

    internal static void Install(Harmony harmony)
    {
        var original = AccessTools.Method(typeof(HealthManager), "TakeDamage", new[] { typeof(HitInstance) });
        Harmony.ReversePatch(original, new HarmonyMethod(typeof(NativeAttackerEffects), nameof(Reaper)),
            AccessTools.Method(typeof(NativeAttackerEffects), nameof(ReaperSection)), null);
        Harmony.ReversePatch(original, new HarmonyMethod(typeof(NativeAttackerEffects), nameof(Impact)),
            AccessTools.Method(typeof(NativeAttackerEffects), nameof(ImpactSection)), null);
        harmony.Patch(AccessTools.Method(typeof(HealthManager), "Invincible", new[] { typeof(HitInstance) }),
            transpiler: new HarmonyMethod(typeof(NativeAttackerEffects), nameof(IsolateBlockedHit)));
        harmony.Patch(original, transpiler: new HarmonyMethod(typeof(NativeAttackerEffects), nameof(IsolateAttacker)));
        harmony.Patch(AccessTools.Method(typeof(EnemyHitEffectsRegular), nameof(EnemyHitEffectsRegular.ReceiveHitEffect),
            new[] { typeof(HitInstance), typeof(Vector2) }),
            transpiler: new HarmonyMethod(typeof(NativeAttackerEffects), nameof(IsolateHitEffects)));
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Reaper(HealthManager target, HitInstance hit) => throw new InvalidOperationException("Native Reaper section is not installed.");
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Impact(HealthManager target, HitInstance hit) => throw new InvalidOperationException("Native impact section is not installed.");

    // HealthManager.Hit has already made its native evasion and directional
    // block decisions. Only the cosmetic section of TakeDamage is callable here.
    internal static void AcceptedHit(HealthManager target, HitInstance hit)
    {
        if (Immune(target, hit, false)) return;
        if (hit.HitEffectsType == EnemyHitEffectsProfile.EffectsTypes.Full && BlackThread(target) is { IsVisiblyThreaded: true })
            hit.HitEffectsType = EnemyHitEffectsProfile.EffectsTypes.Minimal;
        if (target.GetComponent<NonBouncer>() is not { active: true })
            FSMUtility.SendEventToGameObject(hit.Source, "HIT LANDED", false);
        PlayImpact(target, hit);
        NativeHitSettlement.NotePreview();
        PreviewSeafarerHook(target, hit);
    }

    private static readonly AccessTools.FieldRef<HealthManager, bool> DamageOverride =
        AccessTools.FieldRefAccess<HealthManager, bool>("damageOverride");

    private static void PreviewSeafarerHook(HealthManager target, HitInstance hit)
    {
        // seafarer_slash_hook consumes these signals while DamageEnemies still has
        // this swing's hook targets. A network receipt can arrive after they clear.
        // Predict only the attacker's branch; never debit HP or award resources here.
        if (hit.Source == null || target == null || target.isDead || target.hp <= 0 ||
            hit.Source.transform.parent is not { name: "Seafarer" } attacks ||
            HeroController.UnsafeInstance is not { } hero || !attacks.IsChildOf(hero.transform)) return;
        int damage = DamageOverride(target) ? 1 : Mathf.RoundToInt(hit.DamageDealt * hit.Multiplier);
        bool lethal = !hit.NonLethal && NativeDamageCapture.RedirectedTarget(target) == null && damage >= target.hp;
        FSMUtility.SendEventToGameObject(hit.Source, lethal ? "DEALT LETHAL DAMAGE" : "DEALT NONLETHAL DAMAGE", false);
    }

    private static IEnumerable<CodeInstruction> IsolateHitEffects(IEnumerable<CodeInstruction> source)
    {
        var send = AccessTools.Method(typeof(FSMUtility), nameof(FSMUtility.SendEventToGameObject),
            new[] { typeof(GameObject), typeof(string), typeof(bool) });
        var received = AccessTools.Method(typeof(EnemyHitEffectsRegular.ReceivedHitEffectDelegate), "Invoke");
        foreach (var instruction in source)
        {
            string? method = instruction.Calls(send) ? nameof(HitEffectEvent) :
                instruction.Calls(received) ? nameof(HitEffectCallback) : null;
            if (method != null)
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(NativeAttackerEffects), method);
            }
            yield return instruction;
        }
    }
    private static void HitEffectEvent(GameObject target, string signal, bool children)
    { if (!cosmetic) FSMUtility.SendEventToGameObject(target, signal, children); }
    private static void HitEffectCallback(EnemyHitEffectsRegular.ReceivedHitEffectDelegate callback, HitInstance hit, Vector2 point)
    { if (!cosmetic) callback(hit, point); }

    // Preserve the native block sound, spark and player bounce. Enemy FSM
    // events, recoil and the last-hit fields belong to the authority.
    private static IEnumerable<CodeInstruction> IsolateBlockedHit(IEnumerable<CodeInstruction> source)
    {
        var events = AccessTools.Method(typeof(FSMUtility), nameof(FSMUtility.SendEventToGameObject),
            new[] { typeof(GameObject), typeof(string), typeof(bool) });
        var recoil = AccessTools.Method(typeof(Recoil), nameof(Recoil.RecoilByDirection), new[] { typeof(int), typeof(float) });
        var left = AccessTools.Method(typeof(HeroController), nameof(HeroController.RecoilLeft));
        var right = AccessTools.Method(typeof(HeroController), nameof(HeroController.RecoilRight));
        int calls = 0;
        var stores = new[] { "lastHitInstance", "directionOfLastAttack", "lastAttackType", "evasionByHitRemaining" };
        int fields = 0;
        foreach (var instruction in source)
        {
            string? wrapper = instruction.Calls(events) ? nameof(BlockEvent) : instruction.Calls(recoil) ? nameof(EnemyRecoil) :
                instruction.Calls(left) ? nameof(HeroRecoilLeft) : instruction.Calls(right) ? nameof(HeroRecoilRight) : null;
            if (instruction.opcode == OpCodes.Stfld && instruction.operand is System.Reflection.FieldInfo field && stores.Contains(field.Name))
            {
                wrapper = field.Name switch
                {
                    "lastHitInstance" => nameof(SetLastHit), "directionOfLastAttack" => nameof(SetLastDirection),
                    "lastAttackType" => nameof(SetLastAttack), _ => nameof(SetEvasion)
                };
                fields++;
            }
            else if (wrapper != null) calls++;
            if (wrapper == null) { yield return instruction; continue; }
            var target = new CodeInstruction(OpCodes.Ldarg_0);
            target.MoveLabelsFrom(instruction);
            yield return target;
            yield return new CodeInstruction(OpCodes.Ldarg_1);
            yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NativeAttackerEffects), wrapper));
        }
        if (calls != 11 || fields != 4) throw new InvalidOperationException($"Unsupported native block layout ({calls} calls, {fields} stores).");
    }

    private static void BlockEvent(GameObject recipient, string name, bool recurse, HealthManager target, HitInstance hit)
    {
        if (recipient == hit.Source ? NativeHitSettlement.AttackFor(hit.Source) == null : !NativeHitSettlement.IsPreview(target, hit))
            FSMUtility.SendEventToGameObject(recipient, name, recurse);
    }
    private static void EnemyRecoil(Recoil recoil, int direction, float magnitude, HealthManager target, HitInstance hit)
    { if (!NativeHitSettlement.IsPreview(target, hit)) recoil.RecoilByDirection(direction, magnitude); }
    private static void HeroRecoilLeft(HeroController hero, HealthManager target, HitInstance hit)
    { if (NativeHitSettlement.AttackFor(hit.Source) == null) hero.RecoilLeft(); }
    private static void HeroRecoilRight(HeroController hero, HealthManager target, HitInstance hit)
    { if (NativeHitSettlement.AttackFor(hit.Source) == null) hero.RecoilRight(); }

    private static readonly AccessTools.FieldRef<HealthManager, HitInstance> LastHit =
        AccessTools.FieldRefAccess<HealthManager, HitInstance>("lastHitInstance");
    private static readonly AccessTools.FieldRef<HealthManager, int> LastDirection =
        AccessTools.FieldRefAccess<HealthManager, int>("directionOfLastAttack");
    private static readonly AccessTools.FieldRef<HealthManager, AttackTypes> LastAttack =
        AccessTools.FieldRefAccess<HealthManager, AttackTypes>("lastAttackType");
    private static readonly AccessTools.FieldRef<HealthManager, float> Evasion =
        AccessTools.FieldRefAccess<HealthManager, float>("evasionByHitRemaining");
    private static void SetLastHit(HealthManager target, HitInstance value, HealthManager _, HitInstance hit)
    { if (!NativeHitSettlement.IsPreview(target, hit)) LastHit(target) = value; }
    private static void SetLastDirection(HealthManager target, int value, HealthManager _, HitInstance hit)
    { if (!NativeHitSettlement.IsPreview(target, hit)) LastDirection(target) = value; }
    private static void SetLastAttack(HealthManager target, AttackTypes value, HealthManager _, HitInstance hit)
    { if (!NativeHitSettlement.IsPreview(target, hit)) LastAttack(target) = value; }
    private static void SetEvasion(HealthManager target, float value, HealthManager _, HitInstance hit)
    { if (!NativeHitSettlement.IsPreview(target, hit)) Evasion(target) = value; }

    // Match the installed game's native impact block, starting before either slash path.
    // Its only input locals are direction and the three flags initialized below.
    internal static (int Start, int End) LocateImpact(List<CodeInstruction> code)
    {
        var slashOverrides = AccessTools.Field(typeof(HitInstance), nameof(HitInstance.SlashEffectOverrides));
        var receiver = AccessTools.Method(typeof(IHitEffectReciever), nameof(IHitEffectReciever.ReceiveHitEffect));
        int slash = code.FindIndex(i => Equals(i.operand, slashOverrides));
        int finish = code.FindIndex(i => i.Calls(receiver)) + 1;
        var effect = AccessTools.Field(typeof(HitInstance), nameof(HitInstance.HitEffectsType));
        int start = slash > 0 ? code.FindLastIndex(slash, i => Equals(i.operand, effect)) - 3 : -1;
        if (start < 0 || finish <= slash || finish + 1 >= code.Count || start + 9 >= finish ||
            code[start].opcode != OpCodes.Ldloc_2 || code[start + 7].opcode != OpCodes.Stloc_S ||
            code[start + 9].opcode != OpCodes.Stloc_S ||
            code[finish].opcode != OpCodes.Ldarg_1 ||
            !Equals(code[finish + 1].operand, AccessTools.Field(typeof(HitInstance), nameof(HitInstance.DamageDealt))))
            throw new InvalidOperationException("Unsupported native impact section.");
        return (start, finish);
    }

    private static IEnumerable<CodeInstruction> ImpactSection(IEnumerable<CodeInstruction> source)
    {
        var code = source.ToList();
        var (start, finish) = LocateImpact(code);
        yield return new CodeInstruction(OpCodes.Ldarg_0);
        yield return new CodeInstruction(OpCodes.Ldarg_1);
        yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NativeAttackerEffects), nameof(Direction)));
        yield return new CodeInstruction(OpCodes.Stloc_1);
        yield return new CodeInstruction(OpCodes.Ldarg_1);
        yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NativeAttackerEffects), nameof(IsEffectOnly)));
        yield return new CodeInstruction(OpCodes.Stloc_2);
        yield return new CodeInstruction(OpCodes.Ldc_I4_0);
        yield return new CodeInstruction(OpCodes.Stloc_S, code[start + 7].operand);
        yield return new CodeInstruction(OpCodes.Ldarg_1);
        yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NativeAttackerEffects), nameof(AllowsSlash)));
        yield return new CodeInstruction(OpCodes.Stloc_S, code[start + 9].operand);
        for (int i = start; i < finish; i++) yield return code[i];
        var ret = new CodeInstruction(OpCodes.Ret);
        foreach (var label in Labels(code[finish])) Labels(ret).Add(label);
        yield return ret;
    }
    private static bool AllowsSlash(HitInstance hit) => hit.AttackType is AttackTypes.Nail or AttackTypes.Generic or
        AttackTypes.Spell or AttackTypes.NailBeam or AttackTypes.Heavy;
    private static bool IsEffectOnly(HitInstance hit) => hit.DamageDealt <= 0 && (int)hit.HitEffectsType != 2;

    private static int Direction(HealthManager target, HitInstance hit) => DirectionUtils.GetCardinalDirection(hit.GetActualDirection(target.transform, (HitInstance.TargetType)0));
    private static IList Labels(CodeInstruction instruction) => (IList)AccessTools.Field(typeof(CodeInstruction), "labels").GetValue(instruction);
    private static IEnumerable<CodeInstruction> ReaperSection(IEnumerable<CodeInstruction> source)
    {
        var code = source.ToList();
        var crest = AccessTools.Field(typeof(PlayerData), "CurrentCrestID");
        int field = code.FindIndex(i => i.opcode == OpCodes.Ldfld && Equals(i.operand, crest));
        if (field < 1 || code[field + 1].operand as string != "Reaper" || code[field + 3].operand is not { } end)
            throw new InvalidOperationException("Unsupported native Reaper entry.");
        int finish = code.FindIndex(field + 4, i => Labels(i).Contains(end));
        if (finish < 0 || !code.Skip(field).Take(finish - field).Any(i => i.operand?.ToString()?.Contains("SpawnAndFling") == true))
            throw new InvalidOperationException("Unsupported native Reaper end.");
        yield return new CodeInstruction(OpCodes.Ldarg_0);
        yield return new CodeInstruction(OpCodes.Ldarg_1);
        yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NativeAttackerEffects), nameof(Direction)));
        yield return new CodeInstruction(OpCodes.Stloc_1);
        for (int i = field - 1; i < finish; i++) yield return code[i];
        var ret = new CodeInstruction(OpCodes.Ret);
        foreach (var label in Labels(code[finish])) Labels(ret).Add(label);
        yield return ret;
    }
    private static IEnumerable<CodeInstruction> IsolateAttacker(IEnumerable<CodeInstruction> source)
    {
        var crest = AccessTools.Field(typeof(PlayerData), "CurrentCrestID");
        int count = 0;
        var code = source.ToList();
        var (_, finish) = LocateImpact(code);
        for (int i = 0; i < code.Count; i++)
        {
            var instruction = code[i];
            if (i == finish)
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(CombatRuntime), nameof(CombatRuntime.ObserveImpact)));
            }
            if (instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, crest))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(NativeHitSettlement), nameof(NativeHitSettlement.CrestId));
                count++;
            }
            yield return instruction;
        }
        if (count != 1) throw new InvalidOperationException("Unsupported native attacker crest read.");
    }
}
#endif
