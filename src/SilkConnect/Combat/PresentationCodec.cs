using System;
using System.IO;
using System.IO.Compression;
using System.Text;
namespace SilkConnect.Combat;

internal static class PresentationCodec
{
    internal const int MaximumBytes = 65536;
    internal const int MaximumCompressedBytes = MaximumBytes + 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal static byte[] Compress(string value)
    {
        if (value.Length == 0) return Array.Empty<byte>();
#if WITH_SSMP
        using var measurement = CombatTiming.Measure("PresentationCodec.Encode");
        using var trace = PerformanceTrace.BeginSync(18);
#endif
        var bytes = Utf8.GetBytes(value);
        if (bytes.Length > MaximumBytes) throw new ArgumentException("Presentation exceeds its byte budget.");
        using var output = new MemoryStream();
        using (var compressor = new DeflateStream(output, CompressionLevel.Fastest, true)) compressor.Write(bytes, 0, bytes.Length);
        return output.ToArray();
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
        using var output = new MemoryStream();
        var buffer = new byte[2048];
        int count;
        while ((count = decompressor.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (output.Length + count > MaximumBytes) throw new InvalidDataException("Expanded presentation exceeds its byte budget.");
            output.Write(buffer, 0, count);
        }
        return Utf8.GetString(output.ToArray());
    }
    // Text convenience for offline rule fixtures; the network uses raw bytes.
    internal static string Encode(string value) => Convert.ToBase64String(Compress(value));
    internal static string Decode(string value) => Expand(Convert.FromBase64String(value));
}
