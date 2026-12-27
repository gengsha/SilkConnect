// Pure C# skin pack discovery, strict atlas/Texture2D filename parsing, ZIP/directory
// reading, content fingerprinting, and multiplayer peer skin matching (no Unity/SSMP deps).
//
// Design reference for safe data-only atlas pack discovery, PNG header validation, and
// peer-name/ID matching: hollowConnect v0.3.3 (commit ecb3c70f026f77a3619b5c3ad4cf46b06bef8fcd,
// GPL-3.0-only): src/HKMP/Game/Client/Skin/AtlasSkinPacks.cs.
// Adapted for Hollow Knight: Silksong community SSCustomizer / CustomizerT2D skin pack layout.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace SilkConnect.Skins;

public enum SkinSourceKind : byte
{
    Directory = 0,
    ZipArchive = 1
}

public enum SkinCollectionTier : byte
{
    CoreCharacter = 0,
    FullThemeHud = 1,
    FullThemeWorld = 2
}

public sealed class SkinAssetEntry
{
    public string RelativePath { get; }
    public long ByteLength { get; }
    public int Width { get; }
    public int Height { get; }
    internal byte[]? ContentHash { get; set; }

    public SkinAssetEntry(string relativePath, long byteLength, int width, int height)
    {
        RelativePath = relativePath;
        ByteLength = byteLength;
        Width = width;
        Height = height;
    }
}

public sealed class SkinPackMetadata
{
    public string Id { get; }
    public string DisplayName { get; }
    public SkinSourceKind SourceKind { get; }
    public string SourcePath { get; }
    public string InnerPrefix { get; }
    public string Fingerprint { get; }
    public string AppearanceFingerprint { get; }
    internal string LegacyId => $"{DisplayName}#{Fingerprint.Substring(0, Math.Min(6, Fingerprint.Length))}";
    public IReadOnlyDictionary<string, IReadOnlyDictionary<int, SkinAssetEntry>> Collections { get; }
    public IReadOnlyDictionary<string, SkinAssetEntry> Texture2Ds { get; }
    public int CoreCollectionCount { get; }
    public int CrestWeaponCount { get; }
    public int HudCollectionCount { get; }
    public int WorldCollectionCount { get; }
    public bool HasHornetBody { get; }

    public SkinPackMetadata(
        string id,
        string displayName,
        SkinSourceKind sourceKind,
        string sourcePath,
        string innerPrefix,
        string fingerprint,
        string appearanceFingerprint,
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, SkinAssetEntry>> collections,
        IReadOnlyDictionary<string, SkinAssetEntry> texture2Ds,
        int coreCollectionCount,
        int crestWeaponCount,
        int hudCollectionCount,
        int worldCollectionCount,
        bool hasHornetBody)
    {
        Id = id;
        DisplayName = displayName;
        SourceKind = sourceKind;
        SourcePath = sourcePath;
        InnerPrefix = innerPrefix;
        Fingerprint = fingerprint;
        AppearanceFingerprint = appearanceFingerprint;
        Collections = collections;
        Texture2Ds = texture2Ds;
        CoreCollectionCount = coreCollectionCount;
        CrestWeaponCount = crestWeaponCount;
        HudCollectionCount = hudCollectionCount;
        WorldCollectionCount = worldCollectionCount;
        HasHornetBody = hasHornetBody;
    }

    public byte[]? ReadBytes(SkinAssetEntry entry, int maxBytes = SkinCatalogRules.MaxAtlasBytes)
    {
        if (entry == null || entry.ByteLength <= 0 || entry.ByteLength > maxBytes) return null;
        try
        {
            if (SourceKind == SkinSourceKind.Directory)
            {
                string fullPath = Path.Combine(SourcePath, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(fullPath)) return null;
                using var file = File.OpenRead(fullPath);
                return ReadPngBuffer(file, file.Length, maxBytes);
            }

            using var archive = ZipFile.OpenRead(SourcePath);
            var zipEntry = archive.GetEntry(entry.RelativePath);
            if (zipEntry == null || zipEntry.Length <= 0 || zipEntry.Length > maxBytes) return null;
            using var stream = zipEntry.Open();
            return ReadPngBuffer(stream, zipEntry.Length, maxBytes);
        }
        catch
        {
            return null;
        }
    }

    internal static byte[]? ReadPngBuffer(Stream stream, long length, int maxBytes)
    {
        if (length <= 0 || length > maxBytes) return null;
        // Keep just one PNG buffer live for the decoder.
        var bytes = new byte[(int)length];
        int offset = 0;
        while (offset < bytes.Length)
        {
            int read = stream.Read(bytes, offset, bytes.Length - offset);
            if (read == 0) return null;
            offset += read;
        }
        return stream.ReadByte() == -1 ? bytes : null;
    }
}

internal sealed class SkinScan
{
    internal readonly List<SkinPackMetadata> Packs = new();
    internal string? Error { get; private set; }
    internal bool Complete => Error == null;
    internal void Fail(string path, Exception ex) => Error ??= $"{path}: {ex.GetType().Name}: {ex.Message}";
}

internal enum SkinRescanResult { Ready, Removed, Ambiguous, Incomplete }

public static class SkinCatalogRules
{
    public const int MaxAtlasDimension = 8192;
    public const long MaxAtlasPixels = 8192L * 8192L;
    public const int MaxAtlasBytes = 64 * 1024 * 1024;
    public const int MaxSkinNameLength = 96;
    public const int FingerprintHexLength = 16;
    public const int MaxFingerprintLength = 32;
    public const int MaxNestedScanDepth = 3;

    private static readonly HashSet<string> CoreCharacterCollections = new(StringComparer.OrdinalIgnoreCase)
    {
        "Knight",
        "Hornet Cln",
        "Hornet Cloakless Cln",
        "Hornet_Needolin_Windy",
        "Hornet CrestWeapon Dagger Cln",
        "Hornet CrestWeapon Drill Lance Cln",
        "Hornet CrestWeapon Scythe",
        "Hornet CrestWeapon Shaman Cln",
        "Hornet CrestWeapon Warrior Cln",
        "Hornet CrestWeapon Whip Cln",
        "Hornet Heart Grab Cln",
        "Hornet Revenge Crystal Cln",
        "Hornet Strung Up Cln",
        "Knight Slash Cln",
        "Knight Hatchling Cln",
        "Tools Cln",
        "EnemyHitEffects",
        "Ability Get Thread Cln",
        "Crest Get Cln",
        "Weaver WebShot Scene Cln"
    };

    private static readonly HashSet<string> HudCollections = new(StringComparer.OrdinalIgnoreCase)
    {
        "HUD Cln",
        "HUD Extras Cln",
        "HUD Frame Steel Soul Cln",
        "Compass Icon Cln",
        "UI Journal Cln Data",
        "UI Journal Cln"
    };

    private static readonly HashSet<string> IgnoredCollectionFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Texture2D",
        "layered_images",
        "Customizer",
        "CustomizerT2D",
        "BepInEx",
        "__MACOSX"
    };

    public static SkinCollectionTier ClassifyCollection(string collectionName)
    {
        string normalized = NormalizeCollectionKey(collectionName);
        if (CoreCharacterCollections.Contains(normalized) ||
            normalized.StartsWith("Hornet CrestWeapon", StringComparison.OrdinalIgnoreCase))
        {
            return SkinCollectionTier.CoreCharacter;
        }
        if (HudCollections.Contains(normalized))
        {
            return SkinCollectionTier.FullThemeHud;
        }
        return SkinCollectionTier.FullThemeWorld;
    }

    public static string NormalizeCollectionKey(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return "";
        string name = rawName!.Trim();
        if (name.EndsWith("(Clone)", StringComparison.OrdinalIgnoreCase))
            name = name.Substring(0, name.Length - 7).TrimEnd();
        return name;
    }

    public static bool TryResolveCollectionMatch(
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, SkinAssetEntry>> collections,
        string? runtimeCollectionName,
        out IReadOnlyDictionary<int, SkinAssetEntry>? atlases,
        out string matchedKey)
    {
        atlases = null;
        matchedKey = "";
        string normalized = NormalizeCollectionKey(runtimeCollectionName);
        if (normalized.Length == 0) return false;

        if (collections.TryGetValue(normalized, out atlases))
        {
            matchedKey = normalized;
            return true;
        }

        // Some Silksong runtime tk2dSpriteCollectionData objects have a trailing " Data" suffix
        // (or skin folders include " Data", e.g., "UI Journal Cln Data").
        if (normalized.EndsWith(" Data", StringComparison.OrdinalIgnoreCase))
        {
            string trimmed = normalized.Substring(0, normalized.Length - 5).TrimEnd();
            if (collections.TryGetValue(trimmed, out atlases))
            {
                matchedKey = trimmed;
                return true;
            }
        }
        else
        {
            string withData = normalized + " Data";
            if (collections.TryGetValue(withData, out atlases))
            {
                matchedKey = withData;
                return true;
            }
        }

        return false;
    }

    // Strict atlas filename matcher built from real Silksong community skin packs:
    // - Priority 2 (highest): exact "atlas{N}.png"
    // - Priority 1: "{CollectionName}_atlas{N}.png" (e.g., "First Weaver Cln_atlas0.png")
    // - Rejects author draft/backup names like "1atlas0.png", "2atlas0.png", "old_atlas0.png".
    public static bool TryParseAtlasFileName(
        string? collectionFolderName,
        string? fileName,
        out int atlasIndex,
        out int priority)
    {
        atlasIndex = -1;
        priority = 0;
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        string name = fileName!.Trim();
        if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return false;
        string stem = name.Substring(0, name.Length - 4);

        if (stem.StartsWith("atlas", StringComparison.OrdinalIgnoreCase) &&
            TryParseNonNegativeInt(stem.Substring(5), out int exactIdx) &&
            exactIdx <= 31)
        {
            atlasIndex = exactIdx;
            priority = 2;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(collectionFolderName))
        {
            string prefix = collectionFolderName!.Trim() + "_atlas";
            if (stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                TryParseNonNegativeInt(stem.Substring(prefix.Length), out int prefixedIdx) &&
                prefixedIdx <= 31)
            {
                atlasIndex = prefixedIdx;
                priority = 1;
                return true;
            }
        }

        return false;
    }

    // Normalizes Texture2D names across Silksong patch builds:
    // - Replaces '|' with '_'
    // - Strips trailing 8-hex-char Unity SpriteAtlas hash on "sactx-..." names
    //   so "sactx-0-4096x4096-BC7-Hornet-edc12abe" matches "sactx-0-4096x4096-BC7-Hornet-5bdf1644".
    public static string NormalizeTexture2DName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return "";
        string name = rawName!.Trim();
        if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            name = name.Substring(0, name.Length - 4);
        name = name.Replace('|', '_');

        if (name.StartsWith("sactx-", StringComparison.OrdinalIgnoreCase))
        {
            int lastDash = name.LastIndexOf('-');
            if (lastDash > 6)
            {
                string suffix = name.Substring(lastDash + 1);
                if (suffix.Length == 8 && IsAllHex(suffix))
                {
                    name = name.Substring(0, lastDash);
                }
            }
        }
        return name;
    }

    public static bool TryReadPngDimensions(Stream stream, out int width, out int height)
    {
        width = 0;
        height = 0;
        var header = new byte[24];
        int read = 0;
        while (read < header.Length)
        {
            int n = stream.Read(header, read, header.Length - read);
            if (n <= 0) return false;
            read += n;
        }
        return TryReadPngDimensions(header, out width, out height);
    }

    public static bool TryReadPngDimensions(byte[] bytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (bytes == null || bytes.Length < 24) return false;
        if (bytes[0] != 137 || bytes[1] != 80 || bytes[2] != 78 || bytes[3] != 71 ||
            bytes[4] != 13 || bytes[5] != 10 || bytes[6] != 26 || bytes[7] != 10 ||
            bytes[12] != 'I' || bytes[13] != 'H' || bytes[14] != 'D' || bytes[15] != 'R')
        {
            return false;
        }

        int w = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
        int h = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
        if (w < 1 || w > MaxAtlasDimension || h < 1 || h > MaxAtlasDimension || (long)w * h > MaxAtlasPixels)
            return false;

        width = w;
        height = h;
        return true;
    }

    private static readonly HashSet<string> GenericSkinRootNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Skins",
        "Skin",
        "Downloads",
        "plugins",
        "SilkConnect",
        "Customizer",
        "SSCustomizer",
        "SilksongCustomizer"
    };

    private static bool IsGenericSkinRootName(string? name) =>
        string.IsNullOrWhiteSpace(name) || GenericSkinRootNames.Contains(name!.Trim());

    // Keep the public best-effort listing for callers that only need metadata.
    // Only a complete scan can establish that a saved pack has disappeared.
    public static List<SkinPackMetadata> DiscoverFromRoots(IEnumerable<string> roots) => Discover(roots, null);

    internal static SkinScan Scan(IEnumerable<string> roots, SkinPackMetadata? prior = null)
    {
        var scan = new SkinScan();
        Discover(roots, scan);
        // A present but empty pack is not proof of deletion.
        if (prior != null && scan.Complete && !scan.Packs.Any(p => SameSource(p, prior)))
        {
            try
            {
                File.GetAttributes(prior.SourcePath);
                scan.Fail(prior.SourcePath, new InvalidDataException("Previously installed source has no usable pack."));
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) { scan.Fail(prior.SourcePath, ex); }
        }
        return scan;
    }

    private static bool SameSource(SkinPackMetadata a, SkinPackMetadata b) => a.SourceKind == b.SourceKind &&
        a.SourcePath.Equals(b.SourcePath, StringComparison.OrdinalIgnoreCase);

    private static List<SkinPackMetadata> Discover(IEnumerable<string> roots, SkinScan? scan)
    {
        var results = scan?.Packs ?? new List<SkinPackMetadata>();
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawRoot in roots ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(rawRoot)) continue;
            string root = rawRoot.Trim();

            try
            {
                // Exists() also returns false for access and I/O errors. Only the
                // optional, never-installed companion folders may be absent.
                if ((File.GetAttributes(root) & FileAttributes.Directory) == 0)
                {
                    if (!root.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Expected a directory or ZIP.");
                    if (TryInspectZipPack(root, out var zipPack, scan) && zipPack != null)
                        AddUniquePack(results, usedIds, zipPack);
                    continue;
                }

                string rootName = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

                // 1. Direct unpacked skin folder: root ITSELF directly contains collection folders
                //    (e.g. root\Knight\atlas0.png) at depth 0, without recursing into sibling skin folders.
                if (DirectoryHasSkinCollections(root) &&
                    TryInspectDirectoryPack(root, rootName, out var directPack, false, scan) &&
                    directPack != null)
                {
                    AddUniquePack(results, usedIds, directPack);
                    continue;
                }

                // 2. Library / container directory: scan all .zip archives and all child skin folders.
                var childPacks = new List<SkinPackMetadata>();
                foreach (var zipFile in Directory.GetFiles(root, "*.zip").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    if (TryInspectZipPack(zipFile, out var pack, scan) && pack != null)
                        childPacks.Add(pack);
                }

                bool hasCompanionModFolder = false;
                foreach (var dir in Directory.GetDirectories(root).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    string folderName = Path.GetFileName(dir);
                    if (string.IsNullOrWhiteSpace(folderName)) continue;
                    if (string.Equals(folderName, "Customizer", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(folderName, "CustomizerT2D", StringComparison.OrdinalIgnoreCase))
                    {
                        hasCompanionModFolder = true;
                        continue;
                    }
                    if (string.Equals(folderName, "Default", StringComparison.OrdinalIgnoreCase) ||
                        IgnoredCollectionFolders.Contains(folderName))
                    {
                        continue;
                    }

                    if (TryInspectDirectoryPack(dir, folderName, out var dirPack, true, scan) && dirPack != null)
                    {
                        childPacks.Add(dirPack);
                    }
                }

                // 3. Single wrapped release download passed directly as a scan root (e.g.
                //    a release folder containing Customizer/ + <SkinPackDir>/):
                //    preserve the outer release folder name when it is not a generic library folder like "Skins".
                if (childPacks.Count == 1 &&
                    childPacks[0].SourceKind == SkinSourceKind.Directory &&
                    hasCompanionModFolder &&
                    !IsGenericSkinRootName(rootName))
                {
                    if (TryInspectDirectoryPack(root, rootName, out var wrappedPack, true, scan) && wrappedPack != null)
                    {
                        AddUniquePack(results, usedIds, wrappedPack);
                        continue;
                    }
                }

                foreach (var pack in childPacks)
                {
                    AddUniquePack(results, usedIds, pack);
                }
            }
            catch (Exception ex)
            {
                scan?.Fail(root, ex);
            }
        }

        results.Sort((a, b) =>
        {
            int cmp = StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Id, b.Id);
        });
        return results;
    }

    public static bool TryInspectZipPack(string zipPath, out SkinPackMetadata? pack) => TryInspectZipPack(zipPath, out pack, null);

    private static bool TryInspectZipPack(string zipPath, out SkinPackMetadata? pack, SkinScan? scan)
    {
        pack = null;
        if (string.IsNullOrWhiteSpace(zipPath)) return false;

        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var pngEntries = new List<ZipArchiveEntry>();
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                    entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                    continue;
                if (entry.FullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!entry.FullName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    continue;
                pngEntries.Add(entry);
            }
            if (pngEntries.Count == 0) return false;

            string? skinRootPrefix = DetectZipSkinRootPrefix(pngEntries);
            if (skinRootPrefix == null) return false;

            var collections = new Dictionary<string, Dictionary<int, (SkinAssetEntry Entry, int Priority)>>(StringComparer.OrdinalIgnoreCase);
            var texture2Ds = new Dictionary<string, SkinAssetEntry>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in pngEntries)
            {
                string norm = entry.FullName.Replace('\\', '/');
                if (skinRootPrefix.Length > 0 && !norm.StartsWith(skinRootPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                string relFromRoot = norm.Substring(skinRootPrefix.Length);
                int slash = relFromRoot.IndexOf('/');
                if (slash <= 0) continue;
                string folder = relFromRoot.Substring(0, slash);
                string rest = relFromRoot.Substring(slash + 1);
                if (rest.IndexOf('/') >= 0) continue; // Only immediate files inside collection/Texture2D folder

                if (string.Equals(folder, "Texture2D", StringComparison.OrdinalIgnoreCase))
                {
                    using var s = entry.Open();
                    if (!InspectPng(s, entry.Length, entry.FullName, scan, out int w, out int h)) continue;
                    string texKey = NormalizeTexture2DName(rest);
                    if (texKey.Length > 0 && !texture2Ds.ContainsKey(texKey))
                        texture2Ds[texKey] = new SkinAssetEntry(entry.FullName, entry.Length, w, h);
                    continue;
                }

                if (IgnoredCollectionFolders.Contains(folder)) continue;
                if (!TryParseAtlasFileName(folder, rest, out int atlasIdx, out int priority)) continue;
                using (var s = entry.Open())
                {
                    if (!InspectPng(s, entry.Length, entry.FullName, scan, out int w, out int h)) continue;
                    AddAtlasCandidate(collections, folder, atlasIdx, priority, new SkinAssetEntry(entry.FullName, entry.Length, w, h));
                }
            }

            if (collections.Count == 0 && texture2Ds.Count == 0) return false;

            string displayName = Path.GetFileNameWithoutExtension(zipPath);
            var (fingerprint, appearanceFingerprint) = ComputeFingerprints(collections, entry =>
                archive.GetEntry(entry.RelativePath)?.Open() ?? throw new InvalidDataException(entry.RelativePath), scan);
            pack = BuildMetadata(displayName, SkinSourceKind.ZipArchive, zipPath, skinRootPrefix,
                fingerprint, appearanceFingerprint, collections, texture2Ds);
            return pack != null;
        }
        catch (Exception ex)
        {
            scan?.Fail(zipPath, ex);
            pack = null;
            return false;
        }
    }

    private static bool InspectPng(Stream stream, long length, string path, SkinScan? scan, out int width, out int height)
    {
        width = height = 0;
        if (length > 0 && length <= MaxAtlasBytes && TryReadPngDimensions(stream, out width, out height)) return true;
        if (scan != null) throw new InvalidDataException($"Invalid PNG: {path}");
        return false;
    }

    public static bool TryInspectDirectoryPack(string rootDir, string displayName, out SkinPackMetadata? pack, bool allowNestedSearch = true) =>
        TryInspectDirectoryPack(rootDir, displayName, out pack, allowNestedSearch, null);

    private static bool TryInspectDirectoryPack(string rootDir, string displayName, out SkinPackMetadata? pack, bool allowNestedSearch, SkinScan? scan)
    {
        pack = null;
        if (string.IsNullOrWhiteSpace(rootDir)) return false;

        try
        {
            string? resolvedRoot = allowNestedSearch
                ? FindSkinDirectoryRoot(rootDir, 0)
                : (DirectoryHasSkinCollections(rootDir) ? rootDir : null);
            if (resolvedRoot == null) return false;

            var collections = new Dictionary<string, Dictionary<int, (SkinAssetEntry Entry, int Priority)>>(StringComparer.OrdinalIgnoreCase);
            var texture2Ds = new Dictionary<string, SkinAssetEntry>(StringComparer.OrdinalIgnoreCase);

            foreach (var subDir in Directory.GetDirectories(resolvedRoot).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string folder = Path.GetFileName(subDir);
                if (string.IsNullOrWhiteSpace(folder)) continue;

                if (string.Equals(folder, "Texture2D", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var file in Directory.GetFiles(subDir, "*.png").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    {
                        using var fs = File.OpenRead(file);
                        if (!InspectPng(fs, fs.Length, file, scan, out int w, out int h)) continue;
                        string texKey = NormalizeTexture2DName(Path.GetFileName(file));
                        if (texKey.Length > 0 && !texture2Ds.ContainsKey(texKey))
                        {
                            string rel = MakeRelativePath(resolvedRoot, file);
                            texture2Ds[texKey] = new SkinAssetEntry(rel, fs.Length, w, h);
                        }
                    }
                    continue;
                }

                if (IgnoredCollectionFolders.Contains(folder)) continue;
                foreach (var file in Directory.GetFiles(subDir, "*.png").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    string fileName = Path.GetFileName(file);
                    if (!TryParseAtlasFileName(folder, fileName, out int atlasIdx, out int priority)) continue;
                    using var fs = File.OpenRead(file);
                    if (!InspectPng(fs, fs.Length, file, scan, out int w, out int h)) continue;
                    string rel = MakeRelativePath(resolvedRoot, file);
                    AddAtlasCandidate(collections, folder, atlasIdx, priority, new SkinAssetEntry(rel, fs.Length, w, h));
                }
            }

            if (collections.Count == 0 && texture2Ds.Count == 0) return false;

            string innerPrefix = string.Equals(resolvedRoot, rootDir, StringComparison.OrdinalIgnoreCase)
                ? ""
                : MakeRelativePath(rootDir, resolvedRoot);
            var (fingerprint, appearanceFingerprint) = ComputeFingerprints(collections,
                entry => File.OpenRead(Path.Combine(resolvedRoot, entry.RelativePath)), scan);
            pack = BuildMetadata(displayName, SkinSourceKind.Directory, resolvedRoot, innerPrefix,
                fingerprint, appearanceFingerprint, collections, texture2Ds);
            return pack != null;
        }
        catch (Exception ex)
        {
            scan?.Fail(rootDir, ex);
            pack = null;
            return false;
        }
    }

    // Old configs used name + six body digits. Never guess which variant an
    // ambiguous legacy value referred to, even for local chat commands.
    internal static SkinPackMetadata? ResolveLocalSelection(IReadOnlyList<SkinPackMetadata> packs, string? query, bool allowPartialName = false)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        string target = query!.Trim();
        var exact = packs.Where(p => p.Id.Equals(target, StringComparison.OrdinalIgnoreCase) ||
            p.LegacyId.Equals(target, StringComparison.OrdinalIgnoreCase) ||
            p.DisplayName.Equals(target, StringComparison.OrdinalIgnoreCase) ||
            p.Fingerprint.Equals(target, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length > 0 || !allowPartialName) return exact.Length == 1 ? exact[0] : null;

        string normalized = NormalizeSkinDisplayName(target);
        if (normalized.Length == 0) return null;
        var partial = packs.Where(p => NormalizeSkinDisplayName(p.DisplayName)
            .IndexOf(normalized, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();
        return partial.Length == 1 ? partial[0] : null;
    }

    internal static (SkinRescanResult Result, SkinPackMetadata? Pack) ResolveRescannedSelection(
        SkinPackMetadata? prior, string saved, SkinScan scan)
    {
        if (!scan.Complete) return (SkinRescanResult.Incomplete, null);
        string id = prior?.Id ?? saved.Trim();
        if (id.Length == 0) return (SkinRescanResult.Ready, null);
        if (prior != null)
        {
            var source = scan.Packs.FirstOrDefault(p => SameSource(p, prior));
            if (source != null)
            {
                // An interrupted folder copy can leave structurally valid PNGs
                // but only part of the previously installed body.
                if (prior.Collections.TryGetValue("Knight", out var oldSlots) &&
                    (!source.Collections.TryGetValue("Knight", out var slots) || oldSlots.Keys.Any(i => !slots.ContainsKey(i))))
                    return (SkinRescanResult.Incomplete, null);
                return (SkinRescanResult.Ready, source);
            }
        }
        else
        {
            var exact = ResolveLocalSelection(scan.Packs, id);
            if (exact != null) return (SkinRescanResult.Ready, exact);
            if (scan.Packs.Any(p => p.LegacyId.Equals(id, StringComparison.OrdinalIgnoreCase) ||
                p.DisplayName.Equals(id, StringComparison.OrdinalIgnoreCase) || p.Fingerprint.Equals(id, StringComparison.OrdinalIgnoreCase)))
                return (SkinRescanResult.Ambiguous, null);
        }

        // A saved full ID also permits a unique move while the game was closed.
        int split = id.LastIndexOf('#');
        if (split > 0 && TryDecodeNetworkFingerprint(id.Substring(split + 1), out string body, out string appearance, out bool full) && full)
        {
            var same = scan.Packs.Where(p => p.Fingerprint.Equals(body, StringComparison.OrdinalIgnoreCase) &&
                p.AppearanceFingerprint.Equals(appearance, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (same.Length > 1) return (SkinRescanResult.Ambiguous, null);
            if (same.Length == 1) return (SkinRescanResult.Ready, same[0]);
            // At startup a name alone cannot identify a changed source.
            if (prior == null && scan.Packs.Any(p => p.DisplayName.Equals(id.Substring(0, split), StringComparison.OrdinalIgnoreCase)))
                return (SkinRescanResult.Ambiguous, null);
        }
        return (SkinRescanResult.Removed, null);
    }

    public static SkinPackMetadata? ResolveRemoteSkin(
        IReadOnlyList<SkinPackMetadata> localPacks,
        string? remoteName,
        string? remoteFingerprint)
    {
        if (localPacks == null || localPacks.Count == 0) return null;

        // A non-empty fingerprint is an assertion about the exact advertised content.
        // Never fall through to a name match after it fails: two same-named packs with
        // different contents must render the native avatar instead of guessing.
        if (!string.IsNullOrWhiteSpace(remoteFingerprint))
        {
            if (!TryDecodeNetworkFingerprint(remoteFingerprint, out string bodyFingerprint,
                out string appearanceFingerprint, out bool hasAppearance)) return null;

            SkinPackMetadata? match = null;
            foreach (var pack in localPacks)
            {
                if (pack.CoreCollectionCount == 0 || !pack.Fingerprint.Equals(bodyFingerprint, StringComparison.OrdinalIgnoreCase)) continue;
                if (hasAppearance)
                {
                    if (pack.AppearanceFingerprint.Equals(appearanceFingerprint, StringComparison.OrdinalIgnoreCase)) return pack;
                    continue;
                }
                if (!pack.HasHornetBody) continue;
                if (match != null && match.AppearanceFingerprint != pack.AppearanceFingerprint) return null;
                match ??= pack;
            }
            return match;
        }

        // A legacy endpoint may provide only a name. Name matching is allowed only
        // when exactly one local candidate remains at each fallback level.
        if (!string.IsNullOrWhiteSpace(remoteName))
        {
            string target = remoteName!.Trim();
            var exact = localPacks.Where(p => p.CoreCollectionCount > 0 && (
                string.Equals(p.Id, target, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.LegacyId, target, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.DisplayName, target, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (exact.Length == 1) return exact[0];
            if (exact.Length > 1) return null;

            // Strip leading numeric order prefixes like "05.".
            string normTarget = NormalizeSkinDisplayName(target);
            if (normTarget.Length > 0)
            {
                var normalized = localPacks.Where(p => p.CoreCollectionCount > 0 &&
                    string.Equals(NormalizeSkinDisplayName(p.DisplayName), normTarget, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (normalized.Length == 1) return normalized[0];
            }
        }

        return null;
    }

    public static string NormalizeSkinDisplayName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        string trimmed = name!.Trim();
        int idx = 0;
        while (idx < trimmed.Length && char.IsDigit(trimmed[idx])) idx++;
        if (idx > 0 && idx < trimmed.Length && (trimmed[idx] == '.' || trimmed[idx] == '_' || trimmed[idx] == '-' || trimmed[idx] == ' '))
        {
            trimmed = trimmed.Substring(idx + 1).Trim();
        }
        return trimmed;
    }

    public static bool IsValidNetworkToken(string? value, int maxLen)
    {
        if (value == null) return false;
        if (value.Length > maxLen) return false;
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsControl(value[i])) return false;
        }
        return true;
    }

    // The legacy wire field carries one 16-hex-character body fingerprint. A
    // negotiated peer may carry body + appearance, each fixed at 16 characters,
    // without changing SkinPacket's field order or the old decoder's framing.
    public static bool TryDecodeNetworkFingerprint(
        string? value,
        out string bodyFingerprint,
        out string appearanceFingerprint,
        out bool hasAppearance)
    {
        bodyFingerprint = "";
        appearanceFingerprint = "";
        hasAppearance = false;
        if (string.IsNullOrWhiteSpace(value)) return false;
        string text = value!.Trim();
        if (text.Length == FingerprintHexLength && IsAllHex(text))
        {
            bodyFingerprint = text;
            return true;
        }
        if (text.Length == FingerprintHexLength * 2 && IsAllHex(text))
        {
            bodyFingerprint = text.Substring(0, FingerprintHexLength);
            appearanceFingerprint = text.Substring(FingerprintHexLength, FingerprintHexLength);
            hasAppearance = true;
            return true;
        }
        return false;
    }

    public static string EncodeNetworkFingerprint(SkinPackMetadata pack, bool includeAppearance)
    {
        if (pack == null) return "";
        return includeAppearance ? pack.Fingerprint + pack.AppearanceFingerprint : pack.Fingerprint;
    }

    private static string? DetectZipSkinRootPrefix(List<ZipArchiveEntry> pngEntries)
    {
        var prefixScores = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in pngEntries)
        {
            string norm = entry.FullName.Replace('\\', '/');
            var parts = norm.Split('/');
            if (parts.Length < 2) continue;

            string folder = parts[parts.Length - 2];
            string file = parts[parts.Length - 1];

            int score = 0;
            if (string.Equals(folder, "Knight", StringComparison.OrdinalIgnoreCase) &&
                TryParseAtlasFileName(folder, file, out _, out _))
            {
                score = 100;
            }
            else if (!IgnoredCollectionFolders.Contains(folder) &&
                     TryParseAtlasFileName(folder, file, out _, out _))
            {
                score = ClassifyCollection(folder) == SkinCollectionTier.CoreCharacter ? 20 : 5;
            }
            else if (string.Equals(folder, "Texture2D", StringComparison.OrdinalIgnoreCase))
            {
                score = 1;
            }

            if (score <= 0) continue;
            int prefixDepth = parts.Length - 2;
            if (prefixDepth > MaxNestedScanDepth) continue;
            string prefix = prefixDepth == 0 ? "" : string.Join("/", parts, 0, prefixDepth) + "/";
            prefixScores[prefix] = prefixScores.TryGetValue(prefix, out int prev) ? prev + score : score;
        }

        if (prefixScores.Count == 0) return null;
        return prefixScores
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key.Length)
            .First().Key;
    }

    private static string? FindSkinDirectoryRoot(string directory, int depth)
    {
        if (depth > MaxNestedScanDepth) return null;
        if (DirectoryHasSkinCollections(directory)) return directory;

        string? best = null;
        int bestScore = 0;
        foreach (var child in Directory.GetDirectories(directory).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(child);
            if (string.IsNullOrWhiteSpace(name) || IgnoredCollectionFolders.Contains(name)) continue;
            string? candidate = FindSkinDirectoryRoot(child, depth + 1);
            if (candidate == null) continue;
            int score = ScoreSkinDirectory(candidate);
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }
        return best;
    }

    private static bool DirectoryHasSkinCollections(string directory) => ScoreSkinDirectory(directory) > 0;

    private static int ScoreSkinDirectory(string directory)
    {
        int score = 0;
        foreach (var sub in Directory.GetDirectories(directory))
        {
            string folder = Path.GetFileName(sub);
            if (string.IsNullOrWhiteSpace(folder) || IgnoredCollectionFolders.Contains(folder)) continue;
            foreach (var file in Directory.GetFiles(sub, "*.png"))
            {
                if (!TryParseAtlasFileName(folder, Path.GetFileName(file), out _, out _)) continue;
                score += string.Equals(folder, "Knight", StringComparison.OrdinalIgnoreCase) ? 100 : 10;
                break;
            }
        }
        return score;
    }

    private static void AddAtlasCandidate(
        Dictionary<string, Dictionary<int, (SkinAssetEntry Entry, int Priority)>> collections,
        string folder,
        int atlasIdx,
        int priority,
        SkinAssetEntry entry)
    {
        string key = NormalizeCollectionKey(folder);
        if (!collections.TryGetValue(key, out var map))
        {
            map = new Dictionary<int, (SkinAssetEntry, int)>();
            collections[key] = map;
        }
        if (!map.TryGetValue(atlasIdx, out var existing) || priority > existing.Priority)
        {
            map[atlasIdx] = (entry, priority);
        }
    }

    private static (string Body, string Appearance) ComputeFingerprints(
        Dictionary<string, Dictionary<int, (SkinAssetEntry Entry, int Priority)>> collections,
        Func<SkinAssetEntry, Stream> open, SkinScan? scan)
    {
        // Body targets are an ordered subset. Feed both digests from the same
        // open stream so an in-place copy cannot mix two versions of an atlas.
        var bodyEntries = new HashSet<SkinAssetEntry>(SelectFingerprintTargets(collections).Select(t => t.Entry));
        using var body = SHA256.Create();
        using var appearance = SHA256.Create();
        var buffer = new byte[65536];
        foreach (var (name, index, entry) in SelectAppearanceFingerprintTargets(collections))
        {
            bool includeBody = bodyEntries.Contains(entry);
            if (includeBody) AppendLabel(body, name, index);
            AppendLabel(appearance, name, index);
            using var stream = open(entry);
            using var content = scan == null ? null : SHA256.Create();
            long left = entry.ByteLength;
            while (left > 0)
            {
                int size = (int)Math.Min(left, buffer.Length);
                // Keep the final PNG chunk together even on short ZIP reads.
                if (left > size && left - size < PngEnd.Length) size -= PngEnd.Length;
                for (int used = 0; used < size;)
                {
                    int n = stream.Read(buffer, used, size - used);
                    if (n == 0) throw new EndOfStreamException(entry.RelativePath);
                    used += n;
                }
                left -= size;
                if (scan != null && left == 0 && !buffer.AsSpan(size - PngEnd.Length, PngEnd.Length).SequenceEqual(PngEnd))
                    throw new InvalidDataException($"Incomplete PNG: {entry.RelativePath}");
                if (includeBody) body.TransformBlock(buffer, 0, size, null, 0);
                appearance.TransformBlock(buffer, 0, size, null, 0);
                content?.TransformBlock(buffer, 0, size, null, 0);
            }
            if (stream.ReadByte() != -1) throw new InvalidDataException(entry.RelativePath);
            content?.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            entry.ContentHash = content?.Hash;
        }
        body.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        appearance.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return (ToShortHex(body.Hash!), ToShortHex(appearance.Hash!));
    }

    private static readonly byte[] PngEnd = { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 };

    private static List<(string Collection, int Index, SkinAssetEntry Entry)> SelectFingerprintTargets(
        Dictionary<string, Dictionary<int, (SkinAssetEntry Entry, int Priority)>> collections)
    {
        var targets = new List<(string, int, SkinAssetEntry)>();
        if (collections.TryGetValue("Knight", out var knightAtlases) && knightAtlases.Count > 0)
        {
            foreach (var kv in knightAtlases.OrderBy(p => p.Key))
                targets.Add(("Knight", kv.Key, kv.Value.Entry));
            return targets;
        }

        foreach (var col in collections.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (ClassifyCollection(col.Key) != SkinCollectionTier.CoreCharacter) continue;
            foreach (var kv in col.Value.OrderBy(p => p.Key))
                targets.Add((col.Key, kv.Key, kv.Value.Entry));
            if (targets.Count >= 4) break;
        }
        if (targets.Count == 0)
        {
            foreach (var col in collections.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var kv in col.Value.OrderBy(p => p.Key))
                    targets.Add((col.Key, kv.Key, kv.Value.Entry));
                if (targets.Count >= 4) break;
            }
        }
        return targets;
    }

    private static List<(string Collection, int Index, SkinAssetEntry Entry)> SelectAppearanceFingerprintTargets(
        Dictionary<string, Dictionary<int, (SkinAssetEntry Entry, int Priority)>> collections)
    {
        var targets = new List<(string, int, SkinAssetEntry)>();
        foreach (var col in collections.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            // This deliberately includes the body, crest weapons, character
            // effects and action atlases, while excluding HUD/world/Boss tiers.
            if (ClassifyCollection(col.Key) != SkinCollectionTier.CoreCharacter) continue;
            foreach (var kv in col.Value.OrderBy(p => p.Key))
                targets.Add((col.Key, kv.Key, kv.Value.Entry));
        }
        return targets.Count > 0 ? targets : SelectFingerprintTargets(collections);
    }

    private static SkinPackMetadata? BuildMetadata(
        string displayName,
        SkinSourceKind sourceKind,
        string sourcePath,
        string innerPrefix,
        string fingerprint,
        string appearanceFingerprint,
        Dictionary<string, Dictionary<int, (SkinAssetEntry Entry, int Priority)>> rawCollections,
        Dictionary<string, SkinAssetEntry> texture2Ds)
    {
        var finalCollections = new Dictionary<string, IReadOnlyDictionary<int, SkinAssetEntry>>(StringComparer.OrdinalIgnoreCase);
        int coreCount = 0;
        int crestCount = 0;
        int hudCount = 0;
        int worldCount = 0;

        foreach (var kv in rawCollections)
        {
            var inner = new Dictionary<int, SkinAssetEntry>();
            foreach (var a in kv.Value) inner[a.Key] = a.Value.Entry;
            if (inner.Count == 0) continue;
            finalCollections[kv.Key] = inner;

            switch (ClassifyCollection(kv.Key))
            {
                case SkinCollectionTier.CoreCharacter:
                    coreCount++;
                    if (kv.Key.StartsWith("Hornet CrestWeapon", StringComparison.OrdinalIgnoreCase)) crestCount++;
                    break;
                case SkinCollectionTier.FullThemeHud:
                    hudCount++;
                    break;
                default:
                    worldCount++;
                    break;
            }
        }

        bool hasBody = finalCollections.ContainsKey("Knight");
        string cleanName = string.IsNullOrWhiteSpace(displayName) ? "Skin" : displayName.Trim();
        if (cleanName.Length > MaxSkinNameLength) cleanName = cleanName.Substring(0, MaxSkinNameLength);
        string id = $"{cleanName}#{fingerprint}{appearanceFingerprint}";

        return new SkinPackMetadata(
            id,
            cleanName,
            sourceKind,
            sourcePath,
            innerPrefix,
            fingerprint,
            appearanceFingerprint,
            finalCollections,
            texture2Ds,
            coreCount,
            crestCount,
            hudCount,
            worldCount,
            hasBody);
    }

    private static void AddUniquePack(List<SkinPackMetadata> list, HashSet<string> usedIds, SkinPackMetadata pack)
    {
        if (usedIds.Add(pack.Id))
        {
            list.Add(pack);
        }
    }

    private static void AppendLabel(HashAlgorithm sha, string colName, int atlasIdx)
    {
        var label = Encoding.UTF8.GetBytes($"{colName.ToLowerInvariant()}:{atlasIdx}|");
        sha.TransformBlock(label, 0, label.Length, null, 0);
    }

    private static string ToShortHex(byte[] hash)
    {
        var sb = new StringBuilder(16);
        for (int i = 0; i < 8 && i < hash.Length; i++)
            sb.Append(hash[i].ToString("x2"));
        return sb.ToString();
    }

    private static string MakeRelativePath(string rootDir, string filePath)
    {
        string normalizedRoot = rootDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (filePath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            return filePath.Substring(normalizedRoot.Length).Replace('\\', '/');
        return Path.GetFileName(filePath);
    }

    private static bool TryParseNonNegativeInt(string text, out int value)
    {
        value = -1;
        if (text.Length == 0 || text.Length > 3) return false;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] < '0' || text[i] > '9') return false;
        }
        return int.TryParse(text, out value) && value >= 0;
    }

    private static bool IsAllHex(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }
}
