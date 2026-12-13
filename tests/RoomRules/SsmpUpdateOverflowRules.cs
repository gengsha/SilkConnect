#if WITH_SSMP
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SilkConnect.Room;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;

namespace SilkConnect.Tests;

internal static class SsmpUpdateOverflowRules
{
    private static readonly Type Wire = SsmpFragmentPackets.PacketType;
    private static readonly Type Update = Wire.Assembly.GetType("SSMP.Networking.Packet.Update.ClientUpdatePacket", true)!;
    private static readonly Type Addon = Wire.Assembly.GetType("SSMP.Networking.Packet.AddonPacketData", true)!;
    private const byte AddonId = 7, IdCount = 9;

    private sealed class Item : IPacketData
    {
        internal int Number;
        internal byte[] Body = Array.Empty<byte>();
        public bool IsReliable => true;
        public bool DropReliableDataIfNewerExists => false;
        public void WriteData(IPacket p) { p.Write(Number); p.Write((ushort)Body.Length); p.Write(Body); }
        public void ReadData(IPacket p) { Number = p.ReadInt(); Body = p.ReadBytes(p.ReadUShort()); }
    }

    private static PacketDataCollection<Item> Group(int first, int bytes)
    {
        var group = new PacketDataCollection<Item>();
        // Two-byte count, then 8 messages with a 6-byte header each.
        for (int i = 0; i < 8; i++)
        {
            int length = (bytes - 50) / 8 + (i == 7 ? (bytes - 50) % 8 : 0);
            var body = new byte[length];
            new Random(first + i).NextBytes(body);
            group.DataInstances.Add(new Item { Number = first + i, Body = body });
        }
        return group;
    }

    private static object NewUpdate(ushort sequence)
    {
        var update = Activator.CreateInstance(Update)!;
        Update.GetProperty("Sequence")!.SetValue(update, sequence);
        Update.GetProperty("Ack")!.SetValue(update, (ushort)71);
        return update;
    }
    private static Dictionary<byte, IPacketData> Data(object addon) =>
        (Dictionary<byte, IPacketData>)Addon.GetProperty("PacketData")!.GetValue(addon)!;
    private static object Prepare(int firstBytes, int secondBytes)
    {
        var update = NewUpdate(42);
        var addon = Activator.CreateInstance(Addon, new object[] { IdCount })!;
        // Insert in reverse. SSMP writes the bitmap from low IDs to high IDs.
        if (secondBytes > 0) Data(addon).Add(8, Group(9, secondBytes));
        Data(addon).Add(2, Group(1, firstBytes));
        Update.GetMethod("SetSendingAddonPacketData")!.Invoke(update, new[] { (object)AddonId, addon });
        return update;
    }
    private static object Encode(object update)
    {
        object wire = Activator.CreateInstance(Wire)!;
        Update.GetMethod("CreatePacket")!.Invoke(update, new[] { wire });
        return wire;
    }
    private static byte[] Bytes(object wire) => (byte[])Wire.GetMethod("ToArray")!.Invoke(wire, null)!;
    private static Exception Overflow(object update)
    {
        try { Encode(update); }
        catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException) { return e.InnerException!; }
        throw new Exception("Expected a native SSMP WriteLength failure");
    }
    private static Item[] Decode(object wire, ushort sequence, Action<bool, string> expect)
    {
        var bytes = Bytes(wire);
        expect(bytes.Length <= ushort.MaxValue + 2 && BitConverter.ToUInt16(bytes) == bytes.Length - 2, "valid SSMP outer length");
        var update = Activator.CreateInstance(Update)!;
        var reader = Activator.CreateInstance(Wire, new object[] { bytes, 2, bytes.Length - 2 })!;
        expect((bool)Update.GetMethod("ReadPacket")!.Invoke(update, new[] { reader })!, "native SSMP reader accepts update");
        expect((ushort)Update.GetProperty("Sequence")!.GetValue(update)! == sequence &&
            (ushort)Update.GetProperty("Ack")!.GetValue(update)! == 71, "original sequence and acknowledgement");
        var addons = (IDictionary)Update.GetMethod("GetAddonPacketData")!.Invoke(update, null)!;
        return Data(addons[AddonId]!).OrderBy(pair => pair.Key)
            .SelectMany(pair => ((PacketDataCollection<Item>)pair.Value).DataInstances.Cast<Item>()).ToArray();
    }
    private static bool Same(Item[] actual, IEnumerable<Item> expected)
    {
        int index = 0;
        foreach (var item in expected)
        {
            if (index >= actual.Length || actual[index].Number != item.Number || !actual[index].Body.SequenceEqual(item.Body)) return false;
            index++;
        }
        return index == actual.Length;
    }

    internal static void Run(Action<bool, string> expect)
    {
        expect(Wire.Module.ModuleVersionId == SsmpRuntimeIdentity.ModuleMvid, "pinned SSMP 0.3.1");
        var info = Wire.Assembly.GetType("SSMP.Networking.Packet.AddonPacketInfo", true)!;
        var registry = (IDictionary)Update.GetProperty("AddonPacketInfoDict", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy)!.GetValue(null)!;
        Func<byte, IPacketData> factory = _ => new PacketDataCollection<Item>();
        registry.Add(AddonId, Activator.CreateInstance(info, new object[] { factory, IdCount }));
        try
        {
            object small = Prepare(80, 80);
            var reference = Bytes(Encode(small));
            expect(SsmpUpdateOverflow.Recover(new InvalidOperationException("other"), small, out var empty) == null &&
                empty == null && Bytes(Encode(small)).SequenceEqual(reference), "unrelated errors retain original bytes");
            int limit = ushort.MaxValue + 2 - (reference.Length - 160);
            expect(Bytes(Encode(Prepare(40000, limit - 40000))).Length == ushort.MaxValue + 2, "exact outer limit fits");
            foreach (int size in new[] { limit + 3, 68814, 68913, 69681, 69800 })
            {
                int second = size - 40000 - 2; // addon includes a two-byte packet ID mask
                var update = Prepare(40000, second);
                var error = Overflow(update);
                expect(error.Message.StartsWith($"Packet size ({(size == limit + 3 ? 65536 : size)} bytes)"), "reproduce original outer or addon overflow");
                var head = SsmpUpdateOverflow.Recover(error, update, out var tail);
                expect(head != null && tail != null, "recover complete collections into separate native updates");
                Update.GetProperty("Sequence")!.SetValue(tail, (ushort)43);
                Update.GetProperty("Ack")!.SetValue(tail, (ushort)71);
                var one = Decode(head!, 42, expect);
                var two = Decode(Encode(tail!), 43, expect);
                expect(Same(one, Group(1, 40000).DataInstances.Cast<Item>()) && Same(two, Group(9, second).DataInstances.Cast<Item>()),
                    "all 16 payloads delivered once in bitmap and collection order");
                foreach (var sent in new[] { update, tail! })
                {
                    expect((bool)Update.GetProperty("ContainsReliableData")!.GetValue(sent)!, "native reliability retained");
                    object resend = NewUpdate(44);
                    Update.GetMethod("SetLostReliableData")!.Invoke(resend, new[] { sent });
                    expect(Same(Decode(Encode(resend), 44, expect), sent == update ? one : two), "retry contains only its sequence's payloads");
                }
            }
            // A retry can consume the available budget before the first new channel.
            object lost = Prepare(40000, 0), current = Prepare(30000, 0);
            Update.GetProperty("Sequence")!.SetValue(lost, (ushort)41);
            Update.GetMethod("SetLostReliableData")!.Invoke(current, new[] { lost });
            var retryWire = SsmpUpdateOverflow.Recover(Overflow(current), current, out var next);
            expect(retryWire != null && next != null, "a pending retry can be flushed alone");
            Update.GetProperty("Sequence")!.SetValue(next, (ushort)43);
            Update.GetProperty("Ack")!.SetValue(next, (ushort)71);
            expect(Same(Decode(retryWire!, 42, expect), Group(1, 40000).DataInstances.Cast<Item>()) &&
                Same(Decode(Encode(next!), 43, expect), Group(1, 30000).DataInstances.Cast<Item>()),
                "original resend block and new collection survive independently");
            object single = Prepare(limit + 1, 0);
            var failure = Overflow(single);
            expect(SsmpUpdateOverflow.Recover(failure, single, out var pending) == null && pending == null &&
                Overflow(single).Message == failure.Message, "indivisible group remains intact for the native error path");
        }
        finally { registry.Remove(AddonId); }
    }
}
#endif
