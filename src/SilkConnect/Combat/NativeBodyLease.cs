#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using HutongGames.PlayMaker;
using UnityEngine;

namespace SilkConnect.Combat;

// Native activation can change motion while network ownership is suspended.
// Keep those writes as simulation intent; the physical replica stays kinematic.
// No native FSM state or action is restarted when the ownership barrier opens.
internal static class NativeBodyLease
{
    private sealed class Motion
    {
        internal RigidbodyType2D Type;
        internal Vector2 Velocity;
        internal float Angular;
    }
    private static readonly ConditionalWeakTable<Rigidbody2D, Motion> suspended = new();
    private static readonly Dictionary<MethodBase, MethodInfo> writers = new();
    private static readonly HashSet<MethodBase> parentWriters = new();
    private static readonly Dictionary<short, OpCode> opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode)).Select(field => (OpCode)field.GetValue(null)).ToDictionary(code => code.Value);

    internal static void Install(Harmony harmony)
    {
        AddWriter("bodyType", nameof(SetType));
        AddWriter("isKinematic", nameof(SetKinematic));
        AddWriter("linearVelocity", nameof(SetVelocity));
        AddWriter("velocity", nameof(SetVelocity));
        AddWriter("angularVelocity", nameof(SetAngular));
        AddReader("bodyType", nameof(GetBodyType));
        AddReader("isKinematic", nameof(GetKinematic));
        AddReader("linearVelocity", nameof(GetVelocity));
        AddReader("velocity", nameof(GetVelocity));
        AddReader("angularVelocity", nameof(GetAngular));
        AddParentWriter(AccessTools.PropertySetter(typeof(Transform), "parent"), nameof(SetParentProperty));
        AddParentWriter(AccessTools.Method(typeof(Transform), "SetParent", new[] { typeof(Transform) }), nameof(SetParent));
        AddParentWriter(AccessTools.Method(typeof(Transform), "SetParent", new[] { typeof(Transform), typeof(bool) }), nameof(SetParentWithSpace));
        var transpiler = new HarmonyMethod(typeof(NativeBodyLease), nameof(Transpile));
        foreach (var type in typeof(HealthManager).Assembly.GetTypes())
        foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Cast<MethodBase>()
            .Concat(type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)))
        {
            if (method.ContainsGenericParameters || method.IsAbstract) continue;
            var il = method.GetMethodBody()?.GetILAsByteArray();
            if (il != null && CallsWriter(method, il)) harmony.Patch(method, transpiler: transpiler);
        }
        // PlayMaker actions live in PlayMaker.dll, outside Assembly-CSharp. Their
        // SetTransformParent action otherwise bypasses the game-assembly scan and
        // can detach an authored child before its stable owner/path is recorded.
        foreach (var type in typeof(Fsm).Assembly.GetTypes())
        foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Cast<MethodBase>()
            .Concat(type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)))
        {
            if (method.ContainsGenericParameters || method.IsAbstract) continue;
            var il = method.GetMethodBody()?.GetILAsByteArray();
            if (il != null && CallsWriter(method, il, parentOnly: true)) harmony.Patch(method, transpiler: transpiler);
        }
    }
    private static void AddParentWriter(MethodBase? writer, string replacement)
    {
        if (writer == null) return;
        writers[writer] = AccessTools.Method(typeof(NativeBodyLease), replacement);
        parentWriters.Add(writer);
    }
    private static void AddWriter(string property, string replacement)
    {
        var setter = AccessTools.PropertySetter(typeof(Rigidbody2D), property);
        if (setter != null) writers[setter] = AccessTools.Method(typeof(NativeBodyLease), replacement);
    }
    private static void AddReader(string property, string replacement)
    {
        var getter = AccessTools.PropertyGetter(typeof(Rigidbody2D), property);
        if (getter != null) writers[getter] = AccessTools.Method(typeof(NativeBodyLease), replacement);
    }
    private static RigidbodyType2D GetBodyType(Rigidbody2D body) => suspended.TryGetValue(body, out var motion) ? motion.Type : body.bodyType;
    private static bool GetKinematic(Rigidbody2D body) => GetBodyType(body) == RigidbodyType2D.Kinematic;
    private static Vector2 GetVelocity(Rigidbody2D body) => suspended.TryGetValue(body, out var motion) ? motion.Velocity : body.linearVelocity;
    private static float GetAngular(Rigidbody2D body) => suspended.TryGetValue(body, out var motion) ? motion.Angular : body.angularVelocity;
    private static bool CallsWriter(MethodBase method, byte[] il, bool parentOnly = false)
    {
        for (int offset = 0; offset < il.Length;)
        {
            short value = il[offset++];
            if (value == 0xfe) value = unchecked((short)(0xfe00 | il[offset++]));
            if (!opcodes.TryGetValue(value, out var opcode)) throw new InvalidOperationException("Invalid native opcode in " + method);
            if (opcode.OperandType == OperandType.InlineMethod && (opcode == OpCodes.Call || opcode == OpCodes.Callvirt))
            {
                var target = method.Module.ResolveMethod(BitConverter.ToInt32(il, offset));
                if (target != null && (parentOnly ? parentWriters.Contains(target) : writers.ContainsKey(target))) return true;
            }
            offset += opcode.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, offset),
                _ => 4
            };
        }
        return false;
    }
    private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if ((instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) &&
                instruction.operand is MethodBase method && writers.TryGetValue(method, out var replacement))
            { instruction.opcode = OpCodes.Call; instruction.operand = replacement; }
            yield return instruction;
        }
    }
    private static void SetParentProperty(Transform child, Transform parent) { NativeChildOwnership.BeforeParentChange(child); child.parent = parent; }
    private static void SetParent(Transform child, Transform parent) { NativeChildOwnership.BeforeParentChange(child); child.SetParent(parent); }
    private static void SetParentWithSpace(Transform child, Transform parent, bool worldPositionStays) { NativeChildOwnership.BeforeParentChange(child); child.SetParent(parent, worldPositionStays); }
    private static void SetType(Rigidbody2D body, RigidbodyType2D value)
    {
        if (suspended.TryGetValue(body, out var motion)) motion.Type = value;
        else body.bodyType = value;
    }
    private static void SetKinematic(Rigidbody2D body, bool value) => SetType(body, value ? RigidbodyType2D.Kinematic : RigidbodyType2D.Dynamic);
    private static void SetVelocity(Rigidbody2D body, Vector2 value)
    {
        if (suspended.TryGetValue(body, out var motion)) motion.Velocity = value;
        else body.linearVelocity = value;
    }
    private static void SetAngular(Rigidbody2D body, float value)
    {
        if (suspended.TryGetValue(body, out var motion)) motion.Angular = value;
        else body.angularVelocity = value;
    }
    internal static void Suspend(Rigidbody2D body)
    {
        if (suspended.TryGetValue(body, out _)) return;
        suspended.Add(body, new Motion { Type = body.bodyType, Velocity = body.linearVelocity, Angular = body.angularVelocity });
        body.bodyType = RigidbodyType2D.Kinematic; body.linearVelocity = Vector2.zero; body.angularVelocity = 0;
    }
    internal static void Restore(Rigidbody2D body, RigidbodyType2D type, Vector2 velocity, float angular)
    {
        if (suspended.TryGetValue(body, out var motion))
        { motion.Type = type; motion.Velocity = velocity; motion.Angular = angular; }
        else { body.bodyType = type; body.linearVelocity = velocity; body.angularVelocity = angular; }
    }
    internal static void Release(Rigidbody2D body)
    {
        if (!suspended.TryGetValue(body, out var motion)) return;
        suspended.Remove(body);
        body.bodyType = motion.Type; body.linearVelocity = motion.Velocity; body.angularVelocity = motion.Angular;
    }
}
#endif
