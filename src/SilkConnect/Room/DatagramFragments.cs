using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace SilkConnect.Room;

// Explicit datagram framing, independent of the SSMP update/ACK sequence.
internal static class DatagramFragments
{
    internal const int HeaderSize = 32, MaximumFrame = 65537, MaximumFragments = 96;
    private const uint Magic = 0x53434632;
    internal static byte[][] Split(byte[] frame, Guid stream, uint sequence, int mtu)
    {
        int payload = mtu - HeaderSize;
        if (frame.Length < 1 || frame.Length > MaximumFrame || payload < 700 || sequence == 0)
            throw new ArgumentException("Invalid datagram frame.");
        int count = (frame.Length + payload - 1) / payload;
        var parts = new byte[count][];
        for (int index = 0; index < count; index++)
        {
            int offset = index * payload, length = Math.Min(payload, frame.Length - offset);
            var part = parts[index] = new byte[HeaderSize + length];
            BinaryPrimitives.WriteUInt32LittleEndian(part.AsSpan(0, 4), Magic);
            stream.ToByteArray().CopyTo(part, 4);
            BinaryPrimitives.WriteUInt32LittleEndian(part.AsSpan(20, 4), sequence);
            BinaryPrimitives.WriteUInt16LittleEndian(part.AsSpan(24, 2), (ushort)index);
            BinaryPrimitives.WriteUInt16LittleEndian(part.AsSpan(26, 2), (ushort)count);
            BinaryPrimitives.WriteInt32LittleEndian(part.AsSpan(28, 4), frame.Length);
            Buffer.BlockCopy(frame, offset, part, HeaderSize, length);
        }
        return parts;
    }
    internal static bool IsFragment(byte[] data, int length) => length >= 4 && length <= data.Length &&
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0, 4)) == Magic;

    internal sealed class Receiver
    {
        private sealed class Frame
        {
            internal readonly byte[]?[] Parts;
            internal readonly int Length;
            internal readonly double Created;
            internal int Bytes, Count;
            internal Frame(int count, int length, double now) { Parts = new byte[count][]; Length = length; Created = now; }
        }
        private readonly Dictionary<(Guid, uint), Frame> frames = new();
        private readonly Dictionary<(Guid, uint), double> completed = new();
        internal int Pending => frames.Count;
        internal byte[]? Accept(byte[] data, int length, double now)
        {
            foreach (var key in frames.Where(pair => now - pair.Value.Created > 2).Select(pair => pair.Key).ToArray()) frames.Remove(key);
            foreach (var key in completed.Where(pair => now - pair.Value > 2).Select(pair => pair.Key).ToArray()) completed.Remove(key);
            if (!IsFragment(data, length) || length <= HeaderSize || length > 1400) return null;
            var stream = new Guid(data.AsSpan(4, 16));
            uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(20, 4));
            int index = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(24, 2)), count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(26, 2));
            int total = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(28, 4));
            var keyOfFrame = (stream, sequence);
            if (sequence == 0 || count is < 2 or > MaximumFragments || index >= count || total is < 1 or > MaximumFrame || completed.ContainsKey(keyOfFrame)) return null;
            if (!frames.TryGetValue(keyOfFrame, out var frame))
            {
                // Admission is per authenticated connection. Never allocate from
                // an unbounded peer-declared size or retain arbitrarily old gaps.
                if (frames.Count >= 32 || completed.Count >= 512) return null;
                frames.Add(keyOfFrame, frame = new Frame(count, total, now));
            }
            if (frame.Length != total || frame.Parts.Length != count) { frames.Remove(keyOfFrame); return null; }
            var bytes = data.AsSpan(HeaderSize, length - HeaderSize);
            if (frame.Parts[index] is { } previous)
            {
                if (!bytes.SequenceEqual(previous)) { frames.Remove(keyOfFrame); completed[keyOfFrame] = now; }
                return null;
            }
            if (frame.Bytes + bytes.Length > total) { frames.Remove(keyOfFrame); return null; }
            frame.Parts[index] = bytes.ToArray(); frame.Bytes += bytes.Length; frame.Count++;
            if (frame.Count != count) return null;
            frames.Remove(keyOfFrame); completed[keyOfFrame] = now;
            if (frame.Bytes != total) return null;
            var result = new byte[total]; int offset = 0;
            foreach (var part in frame.Parts) { Buffer.BlockCopy(part!, 0, result, offset, part!.Length); offset += part.Length; }
            return result;
        }
    }
}
