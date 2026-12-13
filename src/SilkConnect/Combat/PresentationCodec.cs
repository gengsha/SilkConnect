using System;
using System.Buffers;
using System.IO;
using System.IO.Compression;
using System.Text;
#if WITH_SSMP
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
#endif
namespace SilkConnect.Combat;

internal static class PresentationCodec
{
    internal const int MaximumBytes = 65536;
    internal const int MaximumCompressedBytes = MaximumBytes + 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal static readonly string NativeOverflow = "[{\"unavailable\":\"Native checkpoint exceeds " + MaximumBytes +
        " UTF-8 bytes. Promotion requires an adapter.\"}]";

    // At most three UTF-8 bytes per UTF-16 code unit, including surrogate pairs.
    internal static bool FitsByteBudget(string value) => value.Length <= MaximumBytes &&
        (value.Length <= MaximumBytes / 3 || Utf8.GetByteCount(value) <= MaximumBytes);

    // Keep the existing fail-closed restore marker. An empty or truncated
    // checkpoint must never stand in for a complete authority handoff.
    internal static string BoundNativeCheckpoint(string value) => FitsByteBudget(value) ? value : NativeOverflow;

    internal static byte[] Compress(string value)
    {
        if (value.Length == 0) return Array.Empty<byte>();
#if WITH_SSMP
        using var measurement = CombatTiming.Measure("PresentationCodec.Encode");
        using var trace = PerformanceTrace.BeginSync(18);
#endif
        int length = Utf8.GetByteCount(value);
        if (length > MaximumBytes) throw new ArgumentException("Presentation exceeds its byte budget.");
        byte[] bytes = ArrayPool<byte>.Shared.Rent(length);
        byte[]? scratch = null;
        try
        {
            int written = Utf8.GetBytes(value, 0, value.Length, bytes, 0);
            scratch = ArrayPool<byte>.Shared.Rent(MaximumCompressedBytes);
            using var output = new MemoryStream(scratch, 0, MaximumCompressedBytes, writable: true);
            output.SetLength(0); // A stream over an existing array starts full.
            using (var compressor = new DeflateStream(output, CompressionLevel.Fastest, true))
                compressor.Write(bytes, 0, written);
            // SSMP and recovery baselines can retain the result across subsequent encodes.
            return output.ToArray();
        }
        finally
        {
            if (scratch != null) ArrayPool<byte>.Shared.Return(scratch);
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }
    internal static string Expand(byte[] value)
    {
        if (value.Length == 0) return "";
#if WITH_SSMP
        using var measurement = CombatTiming.Measure("PresentationCodec.Decode");
        using var trace = PerformanceTrace.BeginSync(19);
#endif
        if (value.Length > MaximumCompressedBytes) throw new InvalidDataException("Compressed presentation exceeds its byte budget.");
        using var input = new MemoryStream(value, false);
        using var decompressor = new DeflateStream(input, CompressionMode.Decompress);
        // Read directly into reusable storage, with one extra byte to detect overflow.
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MaximumBytes + 1);
        try
        {
            int length = 0;
            while (length <= MaximumBytes)
            {
                int count = decompressor.Read(buffer, length, MaximumBytes + 1 - length);
                if (count == 0) return Utf8.GetString(buffer, 0, length);
                length += count;
            }
            throw new InvalidDataException("Expanded presentation exceeds its byte budget.");
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
#if WITH_SSMP
    private sealed class JsonCharPool : IArrayPool<char>
    {
        public char[] Rent(int minimumLength) => ArrayPool<char>.Shared.Rent(minimumLength);
        public void Return(char[]? array)
        {
            if (array != null) ArrayPool<char>.Shared.Return(array);
        }
    }

    private static readonly JsonCharPool JsonPool = new();

    // The wire limit is in UTF-8 bytes, so even all-ASCII JSON cannot use more
    // than MaximumBytes UTF-16 code units. Keep only one scratch array per thread.
    // Nested captures rent independent storage. No packet retains this array.
    internal sealed class JsonBuffer : TextWriter
    {
        [ThreadStatic] private static char[]? spare;
        private char[]? buffer;
        private readonly bool reused;
        internal long Length { get; private set; }
        public override Encoding Encoding => System.Text.Encoding.Unicode;

        internal JsonBuffer() : base(System.Globalization.CultureInfo.InvariantCulture)
        {
            reused = spare != null;
            buffer = spare ?? new char[MaximumBytes];
            spare = null;
        }

        internal JsonTextWriter OpenWriter() => new(this)
        {
            ArrayPool = JsonPool, CloseOutput = false, AutoCompleteOnClose = false, Formatting = Formatting.None
        };

        public override void Write(char value)
        {
            if (Length < MaximumBytes) buffer![(int)Length] = value;
            Length++;
        }

        public override void Write(string? value)
        {
            if (value == null) return;
            if (Length + value.Length <= MaximumBytes) value.CopyTo(0, buffer!, (int)Length, value.Length);
            Length += value.Length;
        }

        public override void Write(char[] source, int index, int count)
        {
            if (Length + count <= MaximumBytes) Array.Copy(source, index, buffer!, (int)Length, count);
            Length += count;
        }

        // No prefix may escape on overflow. Check multibyte output before allocating
        // a final string, using the same strict UTF-8 encoder as the packet codec.
        internal string? Finish(bool checkpoint)
        {
            bool overflow = Length > MaximumBytes || Length > MaximumBytes / 3 &&
                Utf8.GetByteCount(buffer!, 0, (int)Length) > MaximumBytes;
            CombatTiming.RecordJsonWrite(checkpoint, Length, reused, overflow);
            return overflow ? null : new string(buffer!, 0, (int)Length);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && buffer != null)
            {
                spare ??= buffer;
                buffer = null;
            }
            base.Dispose(disposing);
        }
    }

    internal static string WriteWorldCheckpoint(JArray data)
    {
        if (data.Count == 0) return "";
        using var text = new JsonBuffer();
        using (var writer = text.OpenWriter()) data.WriteTo(writer);
        return text.Finish(checkpoint: true) ?? NativeOverflow;
    }

    private static readonly JsonLoadSettings NodeSettings = new() { LineInfoHandling = LineInfoHandling.Ignore };
    private static readonly JsonNameTable NodeNames = CreateNodeNames();

    private static JsonNameTable CreateNodeNames()
    {
        // JsonTextReader only looks up names. Never add names or values supplied by peers.
        var names = new DefaultJsonNameTable();
        foreach (string name in new[]
        {
            "p", "active", "gone", "parent", "position", "rotation", "scale", "rootScale", "rootWorldScale",
            "rootDepth", "drillerAngle", "authoredFade", "inv", "invDir", "contact", "colliders", "damageAmounts",
            "layer", "simulated", "bellSprite", "bellRotation", "bellSpin", "render", "enabled", "materialAsset",
            "color", "spriteNull", "spriteAsset", "spinnerSprite", "sprites", "frame", "animations", "clip", "serial",
            "time", "fps", "wrap", "playing", "unity", "speed", "layers", "state", "weight", "particles", "emitting", "seed"
        }) names.Add(name);
        return names;
    }

    internal static JArray? DecodeNodes(string encoded)
    {
        if (encoded.Length == 0 || encoded.Length > MaximumBytes) return null;
        using var measurement = CombatTiming.MeasureWindow("ReplicaPresentation.Decode");
        try
        {
            using var reader = new JsonTextReader(new StringReader(encoded))
            {
                ArrayPool = JsonPool, PropertyNameTable = NodeNames
            };
            var nodes = JArray.Load(reader, NodeSettings);
            // Match JArray.Parse's end-of-input check before any node can be applied.
            while (reader.Read()) { }
            if (nodes.Count > 256) return null;
            CombatTiming.RecordVisualRead(encoded.Length, nodes.Count);
            return nodes;
        }
        catch (JsonException) { return null; }
    }
#endif
    // Text convenience for offline rule fixtures; the network uses raw bytes.
    internal static string Encode(string value) => Convert.ToBase64String(Compress(value));
    internal static string Decode(string value) => Expand(Convert.FromBase64String(value));
}
