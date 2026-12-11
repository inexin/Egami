using System.Diagnostics;
using System.Text.Json;

using Egami.Compression;

namespace Egami.Benchmarks;

/// <summary>
/// The Deflate encoder against libdeflate 1.27: every file under a folder, raw Deflate at each level, on one thread, timed as
/// tools/make-deflate-references.py --native times libdeflate (one checked run, then the fastest of at least 3 runs and 0.2 s,
/// at most 50). Prints, per level, the total size (which must equal libdeflate's), the speed and its ratio to libdeflate's.
/// The plan's bars are at most 1.3 times libdeflate's time at levels 1-9 and 1.5 times at 10-12.
/// </summary>
internal static class DeflateTiming
{
    internal static void Run(string folder, string[] only)
    {
        using JsonDocument native = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "native.json")));
        int[] levels = only.Length > 0
            ? [.. only.Select(o => int.Parse(o, System.Globalization.CultureInfo.InvariantCulture))]
            : [.. Enumerable.Range(DeflateCompressor.MinLevel, DeflateCompressor.MaxLevel + 1)];
        Thread.CurrentThread.Priority = ThreadPriority.Highest;
        Console.WriteLine("level      bytes  libdeflate    MB/s  libdeflate   time x");
        foreach (int level in levels)
        {
            JsonElement results = native.RootElement.GetProperty(level.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var compressor = new DeflateCompressor(level);
            long inputBytes = 0, size = 0, nativeSize = 0;
            double seconds = 0, nativeSeconds = 0;
            var mismatched = new List<string>();
            foreach (JsonProperty file in results.EnumerateObject())
            {
                byte[] data = File.ReadAllBytes(Path.Combine(folder, file.Name));
                byte[] output = new byte[DeflateCompressor.GetMaxCompressedLength(data.Length, DeflateFormat.Raw)];
                int n = compressor.Compress(data, output, DeflateFormat.Raw);
                double best = double.MaxValue, spent = 0;
                for (int rep = 0; rep < 50 && (rep < 3 || spent < 0.2); rep++)
                {
                    long start = Stopwatch.GetTimestamp();
                    compressor.Compress(data, output, DeflateFormat.Raw);
                    double t = Stopwatch.GetElapsedTime(start).TotalSeconds;
                    spent += t;
                    best = Math.Min(best, t);
                }

                int expected = file.Value.GetProperty("size").GetInt32();
                if (n != expected)
                {
                    mismatched.Add(file.Name);
                }

                inputBytes += data.Length;
                size += n;
                nativeSize += expected;
                seconds += best;
                nativeSeconds += file.Value.GetProperty("ns").GetInt64() / 1e9;
            }

            double speed = inputBytes / seconds / 1e6;
            double nativeSpeed = inputBytes / nativeSeconds / 1e6;
            Console.WriteLine($"{level,5} {size,10} {nativeSize,11} {speed,7:F1} {nativeSpeed,11:F1} {seconds / nativeSeconds,8:F2}"
                + (mismatched.Count > 0 ? $"   SIZE DIFFERS: {string.Join(", ", mismatched.Take(3))}" : ""));
        }
    }
}
