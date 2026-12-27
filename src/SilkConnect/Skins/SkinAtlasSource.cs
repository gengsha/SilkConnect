using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace SilkConnect.Skins;

// Unity's threaded texture decoder takes a URI. Keep the checked file open for
// reading until the request finishes so another writer cannot replace it on Windows.
internal sealed class SkinAtlasSource : IDisposable
{
    internal readonly Uri Uri;
    private readonly FileStream file;
    private readonly bool temporary;

    private SkinAtlasSource(Uri uri, FileStream file, bool temporary) =>
        (Uri, this.file, this.temporary) = (uri, file, temporary);

    private static bool Matches(Stream input, SkinAssetEntry entry) =>
        SkinCatalogRules.TryReadPngDimensions(input, out int width, out int height) &&
        width == entry.Width && height == entry.Height;

    // Selector preflight reads only the header. Leave bulk reads and ZIP
    // extraction to the admitted load, even when cycling through many packs.
    internal static bool HasCurrentHeader(SkinPackMetadata pack, SkinAssetEntry entry)
    {
        if (entry.ByteLength <= 0 || entry.ByteLength > SkinCatalogRules.MaxAtlasBytes) return false;
        if (pack.SourceKind == SkinSourceKind.Directory)
        {
            using var file = File.OpenRead(Path.Combine(pack.SourcePath, entry.RelativePath));
            return file.Length == entry.ByteLength && Matches(file, entry);
        }
        using var zip = ZipFile.OpenRead(pack.SourcePath);
        var member = zip.GetEntry(entry.RelativePath);
        if (member == null || member.Length != entry.ByteLength) return false;
        using var input = member.Open();
        return Matches(input, entry);
    }

    internal static SkinAtlasSource Open(SkinPackMetadata pack, SkinAssetEntry entry)
    {
        if (entry.ByteLength <= 0 || entry.ByteLength > SkinCatalogRules.MaxAtlasBytes)
            throw new InvalidDataException("Invalid atlas byte length.");

        string path = pack.SourceKind == SkinSourceKind.Directory
            ? Path.GetFullPath(Path.Combine(pack.SourcePath, entry.RelativePath))
            : Path.Combine(Path.GetTempPath(), $"SilkConnect-{Guid.NewGuid():N}.png");
        var uri = new Uri(path, UriKind.Absolute);
        if (!uri.IsFile || !uri.IsLoopback || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidDataException("Expected a local atlas file.");

        bool temporary = false;
        FileStream? file = null;
        try
        {
            if (pack.SourceKind == SkinSourceKind.ZipArchive)
            {
                // Never use archive paths as filesystem destinations. Bound the actual
                // output as well as the declared size, without allocating a full PNG buffer.
                using var zip = ZipFile.OpenRead(pack.SourcePath);
                var member = zip.GetEntry(entry.RelativePath);
                if (member == null || member.Length != entry.ByteLength) throw new InvalidDataException("ZIP entry changed.");
                using var input = member.Open();
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                temporary = true;
                var buffer = new byte[65536];
                long left = entry.ByteLength;
                while (left > 0)
                {
                    int read = input.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
                    if (read <= 0) throw new EndOfStreamException();
                    output.Write(buffer, 0, read);
                    left -= read;
                }
                if (input.ReadByte() != -1) throw new InvalidDataException("ZIP entry exceeds its declared size.");
            }

            file = File.OpenRead(path);
            if (file.Length != entry.ByteLength || !Matches(file, entry))
                throw new InvalidDataException("Atlas changed after discovery.");
            if (entry.ContentHash != null)
            {
                // A replacement can have the same size and dimensions. Check the
                // bytes on the I/O worker while holding the decoder's read lock.
                file.Position = 0;
                using var hash = SHA256.Create();
                if (!hash.ComputeHash(file).AsSpan().SequenceEqual(entry.ContentHash))
                    throw new InvalidDataException("Atlas content changed after discovery.");
            }
            return new SkinAtlasSource(uri, file, temporary);
        }
        catch
        {
            file?.Dispose();
            if (temporary) DeleteTemporary(path);
            throw;
        }
    }

    public void Dispose()
    {
        file.Dispose();
        if (temporary) DeleteTemporary(file.Name);
    }

    private static void DeleteTemporary(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
