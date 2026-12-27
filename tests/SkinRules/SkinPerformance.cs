using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SilkConnect.Skins;

// dotnet run -c Release --project tests/SkinRules -- --perf
// No wall-clock limits in the normal rule suite. These are warm filesystem and managed CPU measurements.
internal static class SkinPerformance
{
    internal static void Run(string tempRoot, byte[] header, Action<bool, string> check)
    {
        const int count = 16, atlasSize = 128 * 1024;
        var roots = new[] { Directory.CreateDirectory(Path.Combine(tempRoot, "Skins")).FullName };
        var data = new byte[atlasSize];
        new Random(42).NextBytes(data);
        header.CopyTo(data, 0);
        for (int i = 0; i < count; i++)
        {
            string path = Path.Combine(roots[0], $"Pack{i:D2}");
            using var zip = i % 2 == 0 ? ZipFile.Open(path + ".zip", ZipArchiveMode.Create) : null;
            if (zip == null) Directory.CreateDirectory(Path.Combine(path, "Knight"));
            for (int index = 0; index < 2; index++)
            {
                string key = $"Knight/atlas{index}.png";
                data[^1] = (byte)(i * 2 + index);
                using var output = zip == null ? File.Create(Path.Combine(path, key)) : zip.CreateEntry(key, CompressionLevel.Fastest).Open();
                output.Write(data);
            }
        }

        var catalog = SkinCatalogRules.DiscoverFromRoots(roots);
        check(catalog.Count == count && catalog.Select(p => p.Fingerprint).Distinct().Count() == count, "benchmark has 16 distinct bodies");
        long scanBytes = Measure("scan 8 ZIP + 8 directories (4 MiB)", 1, () =>
        {
            var packs = SkinCatalogRules.DiscoverFromRoots(roots);
            if (packs.Count != count) return false;
            for (int i = 0; i < count; i++)
                if (packs[i].Id != catalog[i].Id || packs[i].Collections["Knight"].Count != 2) return false;
            return true;
        });
        check(scanBytes < count * 2 * atlasSize, "streaming scan allocates less than the aggregate atlas payload");

        var last = catalog[^1];
        long lookupBytes = Measure("peer fingerprint, last of 16", 20_000,
            () => ReferenceEquals(SkinCatalogRules.ResolveRemoteSkin(catalog, "other", last.Fingerprint), last));
        check(lookupBytes == 0, "exact fingerprint lookup allocates zero managed bytes after warmup");

        var budget = new SkinTextureBudget(1024);
        int frame = 0;
        long planBytes = Measure("decode admission + same-frame deferral", 100_000, () =>
        {
            long peak = SkinTextureBudget.PeakBytes(4096, 4096, atlasSize);
            if (budget.Plan(++frame, 512 * SkinTextureBudget.MiB, peak, 0) != SkinDecodeAdmission.Ready) return false;
            budget.Started(frame);
            return budget.Plan(frame, 0, peak, 0) == SkinDecodeAdmission.Wait;
        });
        check(planBytes == 0, "per-frame admission allocates zero managed bytes after warmup");
    }

    private static long Measure(string name, int iterations, Func<bool> operation)
    {
        const int samples = 21;
        var times = new double[samples];
        long maxBytes = 0;
        for (int sample = -3; sample < samples; sample++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < iterations; i++)
                if (!operation()) throw new InvalidOperationException($"Invalid result: {name}, sample {sample}, iteration {i}");
            var elapsed = Stopwatch.GetElapsedTime(start);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            if (sample < 0) continue;
            times[sample] = elapsed.TotalMilliseconds / iterations;
            maxBytes = Math.Max(maxBytes, bytes);
        }
        Array.Sort(times);
        double p95 = times[(int)Math.Ceiling(samples * .95) - 1];
        Console.WriteLine($"{name}: {samples} x {iterations}, median={times[samples / 2]:F7} ms/op p95={p95:F7} ms/op max={maxBytes / (double)iterations:F2} B/op");
        return maxBytes;
    }
}
