#if WITH_SSMP
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using SSMP.Networking.Packet;

namespace SilkConnect.Room;

// SSMP 0.3.1 validates each packet ID at enqueue, but the addon and the
// complete update each have a separate ushort length. Only entered from the
// server's CreateAndSendPacket catch, still under the connection's own lock.
internal static class SsmpUpdateOverflow
{
    private static readonly Assembly Assembly = typeof(IPacket).Assembly;
    private static readonly Type Update = Assembly.GetType("SSMP.Networking.Packet.Update.ClientUpdatePacket", true)!;
    private static readonly Type Addon = Assembly.GetType("SSMP.Networking.Packet.AddonPacketData", true)!;
    private static readonly FieldInfo Outgoing = Update.GetField("AddonPacketData", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly PropertyInfo Channels = Addon.GetProperty("PacketData")!;
    private static readonly PropertyInfo IdCount = Addon.GetProperty("PacketIdSize")!;
    private static readonly MethodInfo Create = Update.GetMethod("CreatePacket")!;
    private static readonly PropertyInfo Length = SsmpFragmentPackets.PacketType.GetProperty("Length")!;

    // Do not use GetAddonPacketData: that caches a merged view including
    // retransmissions. Those must stay on the original update with their IDs.
    private static IDictionary Addons(object update) => (IDictionary)Outgoing.GetValue(update)!;
    private static Dictionary<byte, IPacketData> Data(object addon) => (Dictionary<byte, IPacketData>)Channels.GetValue(addon)!;
    private static object Encode(object update)
    {
        var wire = Activator.CreateInstance(SsmpFragmentPackets.PacketType)!;
        Create.Invoke(update, new[] { wire });
        return wire;
    }

    internal static object? Recover(Exception failure, object update, out object? next)
    {
        next = null;
        if (failure is not InvalidOperationException || !failure.Message.StartsWith("Packet size (", StringComparison.Ordinal) ||
            Assembly.ManifestModule.ModuleVersionId != SsmpRuntimeIdentity.ModuleMvid || update.GetType() != Update) return null;

        var outgoing = Addons(update);
        if (outgoing.Count == 0) return null;
        var original = new List<DictionaryEntry>(outgoing.Count);
        foreach (DictionaryEntry entry in outgoing) original.Add(entry);
        try
        {
            outgoing.Clear();
            // Measure native headers, normal data and any pending resend blocks
            // with SSMP itself. The outer length excludes its own two bytes.
            int expected = (int)Length.GetValue(Encode(update))!;
            var tail = Activator.CreateInstance(Update)!;
            var deferred = Addons(tail);
            var counter = new LengthCountingPacket();
            bool full = false;
            foreach (var entry in original)
            {
                byte count = (byte)IdCount.GetValue(entry.Value)!;
                var data = Data(entry.Value!);
                if (count is 0 or > 64 || data.Count == 0) return null;
                int header = 3 + (count <= 8 ? 1 : count <= 16 ? 2 : count <= 32 ? 4 : 8);
                int visited = 0;
                // WritePacketData walks the ID bitmap in ascending order. Keep
                // entire collections together, including the world-ready barrier.
                for (byte id = 0; id < count; id++)
                {
                    if (!data.TryGetValue(id, out var channel)) continue;
                    visited++;
                    if (!full)
                    {
                        counter.Reset();
                        channel.WriteData(counter);
                        long bytes = (long)counter.Length + (outgoing.Contains(entry.Key) ? 0 : header);
                        full = expected + bytes > ushort.MaxValue + 2;
                        if (!full) expected += (int)bytes;
                    }
                    var target = full ? deferred : outgoing;
                    if (!target.Contains(entry.Key)) target.Add(entry.Key, Activator.CreateInstance(Addon, new object[] { count }));
                    Data(target[entry.Key]!).Add(id, channel);
                }
                if (visited != data.Count) return null;
            }
            if (deferred.Count == 0) return null;
            // An in-flight retry may leave no space for even the first channel.
            // Flush it alone, but never loop sending just an empty header.
            if (outgoing.Count == 0 && expected == (int)Length.GetValue(Encode(Activator.CreateInstance(Update)!))!) return null;
            var wire = Encode(update);
            // SSMP can skip an addon whose writer threw. Never commit that as a split.
            if ((int)Length.GetValue(wire)! != expected) return null;
            next = tail;
            return wire;
        }
        catch (Exception)
        {
            // Let the original catch log the failure and retain the entire update.
            return null;
        }
        finally
        {
            if (next == null)
            {
                outgoing.Clear();
                foreach (var entry in original) outgoing.Add(entry.Key, entry.Value);
            }
        }
    }
}
#endif
