using System;
using System.Collections.Generic;

namespace SilkConnect.Skins;

internal enum SkinDecodeAdmission { Ready, Wait, Trim, Defer, Decline }

internal sealed class SkinAtlas<T> where T : class
{
    internal readonly T Texture;
    internal readonly long Bytes;
    internal long LastUse;

    internal SkinAtlas(T texture, long bytes, long lastUse) =>
        (Texture, Bytes, LastUse) = (texture, bytes, lastUse);

    // A pack can contain both live character bindings and unused theme atlases.
    internal static List<(TPack Pack, string Key, SkinAtlas<T> Atlas)> Idle<TPack>(
        Dictionary<TPack, Dictionary<string, SkinAtlas<T>>> cache, HashSet<T> pinned, out long bytes)
        where TPack : notnull
    {
        var idle = new List<(TPack Pack, string Key, SkinAtlas<T> Atlas)>();
        bytes = 0;
        foreach (var (pack, entries) in cache)
            foreach (var (key, atlas) in entries)
            {
                if (pinned.Contains(atlas.Texture)) continue;
                idle.Add((pack, key, atlas));
                bytes += atlas.Bytes;
            }
        idle.Sort((a, b) => a.Atlas.LastUse.CompareTo(b.Atlas.LastUse));
        return idle;
    }
}

// Estimated skin-owned storage and temporary decode costs.
internal sealed class SkinTextureBudget
{
    internal const long MiB = 1024L * 1024;
    internal readonly long Limit, IdleLimit;
    private int workFrame = -1, releaseFrame = -1;
    private long releasing;

    internal SkinTextureBudget(int limitMiB)
    {
        Limit = Math.Max(1, limitMiB) * MiB;
        IdleLimit = Math.Min(128 * MiB, Limit / 4);
    }

    internal static long PixelBytes(int width, int height, int bytesPerPixel, int levels)
    {
        long total = 0;
        for (int i = 0; i < levels; i++)
        {
            total += (long)width * height * bytesPerPixel;
            if (width == 1 && height == 1) break;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }
        return total;
    }

    // Reserve upload plus decoded pixels. A readable theme keeps both copies,
    // and can overlap its old readable texture and a separate raw mip backup.
    internal static long PeakBytes(int width, int height, long pngBytes, long originalBytes = 0, bool mipChain = false)
    {
        long rgba = PixelBytes(width, height, 4, mipChain ? int.MaxValue : 1);
        return pngBytes + 2 * rgba + 3 * originalBytes;
    }

    // Let a small, useful texture initialize the decoder, without taking space
    // needed for the body. Allow for the largest transient copy going last.
    internal bool CanLoadSlashFirst(SkinPackMetadata pack)
    {
        if (!pack.Collections.TryGetValue("Knight Slash Cln", out var effects) || effects.Count != 1 ||
            !effects.TryGetValue(0, out var slash) || !pack.Collections.TryGetValue("Knight", out var body)) return false;
        long total = PixelBytes(slash.Width, slash.Height, 4, 1);
        if (total > 4 * MiB || PeakBytes(slash.Width, slash.Height, slash.ByteLength) > Limit) return false;
        long transient = 0;
        foreach (var entry in body.Values)
        {
            long bytes = PixelBytes(entry.Width, entry.Height, 4, 1);
            total += bytes;
            transient = Math.Max(transient, bytes + entry.ByteLength);
        }
        return total + transient <= Limit;
    }

    internal long Releasing(int frame) => frame == releaseFrame ? releasing : 0;

    internal void Released(int frame, long bytes)
    {
        releasing = Releasing(frame) + bytes;
        releaseFrame = frame;
    }

    internal void Started(int frame) => workFrame = frame;
    internal bool Busy(int frame) => frame == workFrame;

    internal SkinDecodeAdmission Plan(int frame, long resident, long peak, long idle, bool deferPinned = false)
    {
        if (Busy(frame)) return SkinDecodeAdmission.Wait;
        if (peak > Limit - (resident - idle))
            return deferPinned && peak <= Limit ? SkinDecodeAdmission.Defer : SkinDecodeAdmission.Decline;
        if (peak > Limit - resident) return SkinDecodeAdmission.Trim;
        if (peak > Limit - resident - Releasing(frame)) return SkinDecodeAdmission.Wait;
        return SkinDecodeAdmission.Ready;
    }
}
