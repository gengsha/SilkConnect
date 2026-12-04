#if WITH_SSMP
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using SSMP.Networking.Packet;

namespace SilkConnect.Room;

// SSMP 0.3.1 slices an update into raw UDP segments without a fragment ID.
// Scope this runtime adapter to the pinned build and preserve SSMP's ACK/retry.
internal static class SsmpDatagramFraming
{
    private sealed class Sender { internal readonly Guid Stream = Guid.NewGuid(); internal uint Sequence; }
    private sealed class Channel
    {
        internal readonly byte[] Marker = new byte[0];
        internal readonly DatagramFragments.Receiver Receiver = new();
        internal byte[]? NativeLeftover;
    }
    private static readonly ConditionalWeakTable<object, Sender> senders = new();
    private static readonly ConditionalWeakTable<byte[], Channel> channels = new();
    private static readonly Type PacketType = typeof(IPacket).Assembly.GetType("SSMP.Networking.Packet.Packet", true)!;
    internal static void Install(Harmony harmony)
    {
        if (typeof(IPacket).Assembly.ManifestModule.ModuleVersionId != new Guid("fe22fb50-e31d-4908-b219-74ddb9b086d0"))
            throw new NotSupportedException("The datagram adapter requires the pinned SSMP 0.3.1 build.");
        foreach (string name in new[] { "SSMP.Networking.Client.ClientUpdateManager", "SSMP.Networking.Server.ServerUpdateManager" })
        {
            var type = typeof(IPacket).Assembly.GetType(name, true)!;
            harmony.Patch(AccessTools.Method(type, "SendWithFragmentation"), prefix: new HarmonyMethod(typeof(SsmpDatagramFraming), nameof(Send)));
        }
        var parser = typeof(IPacket).Assembly.GetType("SSMP.Networking.Packet.PacketManager", true)!;
        harmony.Patch(AccessTools.Method(parser, "HandleReceivedData"), prefix: new HarmonyMethod(typeof(SsmpDatagramFraming), nameof(Receive)),
            finalizer: new HarmonyMethod(typeof(SsmpDatagramFraming), nameof(Received)));
    }
    private static bool Send(object __instance, object __0, bool __1)
    {
        int mtu = (int)AccessTools.Field(__instance.GetType(), "PacketMtu").GetValue(__instance);
        int length = (int)AccessTools.Property(PacketType, "Length").GetValue(__0);
        if (length <= mtu) return true;
        var data = (byte[])AccessTools.Method(PacketType, "ToArray").Invoke(__0, null);
        var sender = senders.GetOrCreateValue(__instance);
        var method = AccessTools.Method(__instance.GetType(), "SendPacket");
        // One sender thread owns a connection; the lock also covers shutdown flush.
        lock (sender)
            foreach (var part in DatagramFragments.Split(data, sender.Stream, checked(++sender.Sequence), Math.Min(mtu, 1200)))
                method.Invoke(__instance, new[] { Activator.CreateInstance(PacketType, new object[] { part }), (object)__1 });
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
