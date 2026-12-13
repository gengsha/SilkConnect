using System;
using System.Buffers.Binary;
using System.Collections.Generic;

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
            stream.TryWriteBytes(part.AsSpan(4, 16));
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
            internal readonly (Guid, uint) Key;
            internal readonly ArraySegment<byte>[] Parts;
            internal readonly int Length;
            internal readonly double Created;
            internal int Bytes, Count;
            private int first, stride;
            private byte[]? contiguous;

            internal Frame((Guid, uint) key, int count, int length, double now)
            {
                Key = key; Parts = new ArraySegment<byte>[count]; Length = length; Created = now;
            }

            private bool Fits(int index, int size) =>
                size == (index == Parts.Length - 1 ? Length - index * stride : stride);

            internal void Store(int index, ReadOnlySpan<byte> bytes)
            {
                // Keep a lone fragment small. Two distinct indices always include a non-tail
                // fragment, even when the tail arrived first. Split uses a fixed stride.
                if (Count == 0) first = index;
                else if (Count == 1)
                {
                    stride = first == Parts.Length - 1 ? bytes.Length : Parts[first].Count;
                    if ((Length - 1) / stride + 1 == Parts.Length && Fits(first, Parts[first].Count) && Fits(index, bytes.Length))
                    {
                        contiguous = new byte[Length];
                        Parts[first].AsSpan().CopyTo(contiguous.AsSpan(first * stride));
                        Parts[first] = new ArraySegment<byte>(contiguous, first * stride, Parts[first].Count);
                    }
                }
                // SCF2 does not encode a stride. On a size change revert once to sparse
                // storage so a frame with gaps cannot retain two full payloads.
                else if (contiguous != null && !Fits(index, bytes.Length))
                {
                    for (int i = 0; i < Parts.Length; i++)
                        if (Parts[i].Array != null) Parts[i] = new ArraySegment<byte>(Parts[i].AsSpan().ToArray());
                    contiguous = null;
                }

                if (contiguous == null) Parts[index] = new ArraySegment<byte>(bytes.ToArray());
                else
                {
                    bytes.CopyTo(contiguous.AsSpan(index * stride));
                    Parts[index] = new ArraySegment<byte>(contiguous, index * stride, bytes.Length);
                }
                Bytes += bytes.Length; Count++;
            }

            internal byte[] Assemble()
            {
                if (contiguous != null) return contiguous;
                var result = new byte[Length]; int offset = 0;
                foreach (var part in Parts) { part.AsSpan().CopyTo(result.AsSpan(offset)); offset += part.Count; }
                return result;
            }
        }
        private readonly Dictionary<(Guid, uint), LinkedListNode<Frame>> frames = new();
        private readonly LinkedList<Frame> pendingOrder = new();
        private readonly HashSet<(Guid, uint)> completed = new();
        private readonly Queue<((Guid, uint) Key, double At)> completedOrder = new();
        internal int Pending => frames.Count;

        private void Remove(LinkedListNode<Frame> node)
        {
            pendingOrder.Remove(node);
            frames.Remove(node.Value.Key);
        }

        private void Complete(LinkedListNode<Frame> node, double now)
        {
            Remove(node);
            completed.Add(node.Value.Key);
            completedOrder.Enqueue((node.Value.Key, now));
        }

        internal byte[]? Accept(byte[] data, int length, double now)
        {
            // Stopwatch time is monotonic. Neither duplicates nor subsequent pieces renew a deadline.
            while (pendingOrder.First is { } oldest && now - oldest.Value.Created > 2) Remove(oldest);
            while (completedOrder.TryPeek(out var head) && now - head.At > 2) completed.Remove(completedOrder.Dequeue().Key);
            if (!IsFragment(data, length) || length <= HeaderSize || length > 1400) return null;
            var stream = new Guid(data.AsSpan(4, 16));
            uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(20, 4));
            int index = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(24, 2)), count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(26, 2));
            int total = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(28, 4));
            var keyOfFrame = (stream, sequence);
            if (sequence == 0 || count is < 2 or > MaximumFragments || index >= count || total is < 1 or > MaximumFrame || completed.Contains(keyOfFrame)) return null;
            if (!frames.TryGetValue(keyOfFrame, out var node))
            {
                // Admission is per authenticated connection. Never allocate from
                // an unbounded peer-declared size or retain arbitrarily old gaps.
                if (frames.Count >= 32 || completed.Count >= 512) return null;
                node = pendingOrder.AddLast(new Frame(keyOfFrame, count, total, now));
                frames.Add(keyOfFrame, node);
            }
            var frame = node.Value;
            if (frame.Length != total || frame.Parts.Length != count) { Remove(node); return null; }
            var bytes = data.AsSpan(HeaderSize, length - HeaderSize);
            var previous = frame.Parts[index];
            if (previous.Array != null)
            {
                if (!bytes.SequenceEqual(previous.AsSpan())) Complete(node, now);
                return null;
            }
            if (frame.Bytes + bytes.Length > total) { Remove(node); return null; }
            frame.Store(index, bytes);
            if (frame.Count != count) return null;
            Complete(node, now);
            return frame.Bytes == total ? frame.Assemble() : null;
        }
    }
}
