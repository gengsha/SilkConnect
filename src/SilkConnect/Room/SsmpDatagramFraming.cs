#if WITH_SSMP
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using SSMP.Networking.Packet;

namespace SilkConnect.Room;

// SSMP 0.3.1 slices an update into raw UDP segments without a fragment ID.
// Scope this runtime adapter to the pinned build and preserve SSMP's ACK/retry.
internal static class SsmpDatagramFraming
{
    private sealed class Sender
    {
        internal static readonly PropertyInfo PacketLength = AccessTools.Property(SsmpFragmentPackets.PacketType, "Length");
        internal static readonly MethodInfo PacketBytes = AccessTools.Method(SsmpFragmentPackets.PacketType, "ToArray");
        internal readonly Guid Stream = Guid.NewGuid();
        internal uint Sequence;
        internal readonly FieldInfo Mtu;
        internal readonly MethodInfo SendPacket;

        internal Sender(Type manager)
        {
            Mtu = AccessTools.Field(manager, "PacketMtu");
            SendPacket = AccessTools.Method(manager, "SendPacket");
        }
    }
    private sealed class Channel
    {
        internal readonly byte[] Marker = new byte[0];
        internal readonly DatagramFragments.Receiver Receiver = new();
        internal byte[]? NativeLeftover;
    }
    private static readonly ConditionalWeakTable<object, Sender> senders = new();
    private static readonly ConditionalWeakTable<byte[], Channel> channels = new();
    private static readonly BepInEx.Logging.ManualLogSource? testLog = TestRuntime.IsRoomTest
        ? BepInEx.Logging.Logger.CreateLogSource("SilkConnect SSMP") : null;

    internal static void Install(Harmony harmony)
    {
        if (typeof(IPacket).Assembly.ManifestModule.ModuleVersionId != SsmpRuntimeIdentity.ModuleMvid)
            throw new NotSupportedException("The datagram adapter requires the pinned SSMP 0.3.1 build.");
        foreach (string name in new[] { "SSMP.Networking.Client.ClientUpdateManager", "SSMP.Networking.Server.ServerUpdateManager" })
        {
            var type = typeof(IPacket).Assembly.GetType(name, true)!;
            harmony.Patch(AccessTools.Method(type, "SendWithFragmentation"), prefix: new HarmonyMethod(typeof(SsmpDatagramFraming), nameof(Send)));
        }
        var server = typeof(IPacket).Assembly.GetType("SSMP.Networking.Server.ServerUpdateManager", true)!;
        harmony.Patch(AccessTools.Method(server, "CreateAndSendPacket"),
            transpiler: new HarmonyMethod(typeof(SsmpDatagramFraming), nameof(RecoverServerUpdate)));
        var parser = typeof(IPacket).Assembly.GetType("SSMP.Networking.Packet.PacketManager", true)!;
        harmony.Patch(AccessTools.Method(parser, "HandleReceivedData"), prefix: new HarmonyMethod(typeof(SsmpDatagramFraming), nameof(Receive)),
            finalizer: new HarmonyMethod(typeof(SsmpDatagramFraming), nameof(Received)));
        testLog?.LogInfo($"ts={TestRuntime.UtcStamp()} [ssmp-update] server recovery installed");
    }

    // The sender runs off the Unity thread. Record the rejected size and the
    // accepted frame only in isolated tests, without reading Unity state.
    private static object? TraceRecovery(Exception failure, object update, out object? next)
    {
        var wire = SsmpUpdateOverflow.Recover(failure, update, out next);
        if (wire != null)
        {
            try { testLog?.LogInfo($"ts={TestRuntime.UtcStamp()} [ssmp-update] split firstFrameBytes={Sender.PacketLength.GetValue(wire)} reason={failure.Message}"); }
            catch (Exception) { } // Diagnostics must not interrupt the handoff to the next tick.
        }
        return wire;
    }

    // Keep the normal serializer, sequence/ACK accounting and send loop intact.
    // A successful recovery rejoins the native success path inside the lock.
    // Its tail replaces only the empty update normally created for the next tick.
    private static IEnumerable<CodeInstruction> RecoverServerUpdate(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = new List<CodeInstruction>(instructions);
        int error = code.FindIndex(i => i.opcode == OpCodes.Ldstr && Equals(i.operand, "Failed to create packet: {0}"));
        int reset = code.FindIndex(i => i.operand is MethodInfo m && m.Name == "set_CurrentUpdatePacket");
        if (error < 4 || reset <= error || (code[error - 1].opcode != OpCodes.Stloc_S && code[error - 1].opcode != OpCodes.Stloc) ||
            code[error - 2].operand is not Label success || code[error - 3].operand is not MethodInfo { Name: "CreatePacket" } ||
            code[error - 4].opcode != OpCodes.Ldloc_0 || code[reset - 4].operand is not MethodInfo { Name: "get_CurrentUpdatePacket" } get ||
            code[reset - 1].operand is not MethodInfo { Name: "CreateInstance" } || get.ReturnType.Name != "ClientUpdatePacket")
            throw new NotSupportedException("Unexpected SSMP server update layout.");
        var tail = generator.DeclareLocal(typeof(object));
        var recovered = generator.DeclareLocal(SsmpFragmentPackets.PacketType);
        var log = generator.DefineLabel();
        var create = generator.DefineLabel();
        var assign = generator.DefineLabel();
        // BepInEx's Harmony targets mscorlib. Its List<Label> signature is
        // unavailable to netstandard2.1 at compile time. Use the IList surface
        // only while installing the patch, never while sending an update.
        var labels = AccessTools.Field(typeof(CodeInstruction), "labels");
        void Mark(int index, Label target) => ((System.Collections.IList)labels.GetValue(code[index])).Add(target);
        Mark(error, log);
        Mark(reset - 1, create);
        Mark(reset, assign);
        code.InsertRange(reset - 1, new[]
        {
            new CodeInstruction(OpCodes.Ldloc, tail), new CodeInstruction(OpCodes.Brfalse, create),
            new CodeInstruction(OpCodes.Ldloc, tail), new CodeInstruction(OpCodes.Castclass, get.ReturnType),
            new CodeInstruction(OpCodes.Br, assign)
        });
        code.InsertRange(error, new[]
        {
            new CodeInstruction(OpCodes.Ldloc, code[error - 1].operand),
            new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, get),
            new CodeInstruction(OpCodes.Ldloca, tail),
            new CodeInstruction(OpCodes.Call, TestRuntime.IsRoomTest
                ? AccessTools.Method(typeof(SsmpDatagramFraming), nameof(TraceRecovery))
                : AccessTools.Method(typeof(SsmpUpdateOverflow), nameof(SsmpUpdateOverflow.Recover))),
            new CodeInstruction(OpCodes.Castclass, SsmpFragmentPackets.PacketType), new CodeInstruction(OpCodes.Stloc, recovered),
            new CodeInstruction(OpCodes.Ldloc, recovered), new CodeInstruction(OpCodes.Brfalse, log),
            new CodeInstruction(OpCodes.Ldloc, recovered), new CodeInstruction(OpCodes.Stloc_0),
            new CodeInstruction(OpCodes.Leave, success)
        });
        return code;
    }

    private static bool Send(object __instance, object __0, bool __1)
    {
        if (__0 == null) return false;
        var sender = senders.GetValue(__instance, static manager => new Sender(manager.GetType()));
        // Read the connection's current MTU on each send.
        int mtu = (int)sender.Mtu.GetValue(__instance);
        int length = (int)Sender.PacketLength.GetValue(__0);
        if (length <= mtu) return true;
        var data = (byte[])Sender.PacketBytes.Invoke(__0, null);
        // One sender thread owns a connection; the lock also covers shutdown flush.
        lock (sender)
        {
            var parts = DatagramFragments.Split(data, sender.Stream, checked(++sender.Sequence), Math.Min(mtu, 1200));
            SsmpFragmentPackets.Send(__instance, sender.SendPacket, parts, __1);
        }
        return false;
    }
    private static void Receive(ref byte[] __0, ref int __1, ref byte[]? __2, out Channel __state)
    {
        if (__2 == null || !channels.TryGetValue(__2, out var channel))
        {
            channel = new Channel { NativeLeftover = __2 };
            channels.Add(channel.Marker, channel);
        }
        __state = channel;
        __2 = channel.NativeLeftover;
        if (!DatagramFragments.IsFragment(__0, __1)) return;
        __0 = channel.Receiver.Accept(__0, __1, System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency) ?? Array.Empty<byte>();
        __1 = __0.Length;
    }
    private static void Received(ref byte[]? __2, Channel? __state)
    {
        if (__state == null) return;
        __state.NativeLeftover = __2;
        __2 = __state.Marker;
    }
}
#endif
