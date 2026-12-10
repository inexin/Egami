using System.Diagnostics;
using System.Security.Cryptography;

using Egami.Video.Codecs.Vp9;
using Egami.Video.Containers;

namespace Egami.Video.Benchmarks;

/// <summary>
/// The V3 speed gate: decode time per packet of VP9 IVF files (tools/video/make-vp9-corpus.py --large), the best of five runs, at one
/// thread and at all cores, for comparison with vpxdec's times in timing.json. Like vpxdec --noblit, frames are decoded and not
/// copied out. --one-thread times one thread only, for profiling; --threads=N times N threads only; --runs=N runs N times.
/// --frame-threads decodes with frame threads (as Egami.Video does, up to 16 frames in flight) on more than one thread, waiting for
/// the last frame; --max-in-flight=N bounds them. --repeat=N decodes the clip N times over in each run (its first packet is a
/// keyframe), so --repeat=1 and --repeat=5 give the marginal time a packet as (t5 - t1) / (4 packets). --md5 instead
/// prints the MD5 of every shown 8-bit frame's planes one after the other, as <c>ffmpeg -i clip.ivf -f md5 -</c> gives it.
/// </summary>
internal static class Vp9Timing
{
    internal static void Run(string[] files)
    {
        if (files.Contains("--md5"))
        {
            Md5(files);
            return;
        }

        int runs = files.Contains("--once") ? 1 : files.FirstOrDefault(f => f.StartsWith("--runs=", StringComparison.Ordinal)) is { } r
            ? int.Parse(r["--runs=".Length..], System.Globalization.CultureInfo.InvariantCulture) : 5;
        int[] counts = files.Contains("--one-thread") ? [1] : files.FirstOrDefault(f => f.StartsWith("--threads=", StringComparison.Ordinal)) is { } t
            ? [int.Parse(t["--threads=".Length..], System.Globalization.CultureInfo.InvariantCulture)]
            : [1, Environment.ProcessorCount];
        bool frameThreads = files.Contains("--frame-threads");
        int maxInFlight = files.FirstOrDefault(f => f.StartsWith("--max-in-flight=", StringComparison.Ordinal)) is { } m
            ? int.Parse(m["--max-in-flight=".Length..], System.Globalization.CultureInfo.InvariantCulture) : 0;
        int repeat = files.FirstOrDefault(f => f.StartsWith("--repeat=", StringComparison.Ordinal)) is { } rp
            ? int.Parse(rp["--repeat=".Length..], System.Globalization.CultureInfo.InvariantCulture) : 1;
        foreach (string file in files.Where(f => !f.StartsWith("--", StringComparison.Ordinal)))
        {
            List<byte[]> clip = ReadPackets(file);
            List<byte[]> packets = [.. Enumerable.Repeat(clip, repeat).SelectMany(p => p)];
            foreach (int threads in counts)
            {
                double best = double.MaxValue;
                long allocated = 0;
                for (int run = 0; run < runs; run++)
                {
                    using Vp9StreamDecoder decoder = new(EgamiContext.Default.Memory)
                    {
                        MaxParallelism = threads,
                        FrameThreads = frameThreads ? Math.Min(16, threads) : 0,
                        MaxFramesInFlight = maxInFlight,
                    };
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    foreach (byte[] packet in packets)
                    {
                        decoder.Decode(packet);
                    }

                    decoder.WaitForFrames();
                    best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalMilliseconds / packets.Count);
                    allocated = (GC.GetAllocatedBytesForCurrentThread() - before) / packets.Count;
                }

                Console.WriteLine($"{Path.GetFileName(file)}: {best:F2} ms a packet on {threads} thread{(threads == 1 ? "" : "s")}{(frameThreads && threads > 1 ? " with frame threads" : "")}, {allocated} bytes allocated a packet, {packets.Count} packets, peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB");
            }
        }
    }

    private static void Md5(string[] files)
    {
        foreach (string file in files.Where(f => !f.StartsWith("--", StringComparison.Ordinal)))
        {
            using IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            using Vp9StreamDecoder decoder = new(EgamiContext.Default.Memory) { MaxParallelism = 1 };
            foreach (byte[] packet in ReadPackets(file))
            {
                decoder.Decode(packet);
                if (decoder.Shown8 is { } frame)
                {
                    for (int plane = 0; plane < 3; plane++)
                    {
                        Span<byte> data = frame.Plane(plane);
                        for (int y = 0; y < frame.CropHeight(plane); y++)
                        {
                            md5.AppendData(data.Slice(y * frame.Strides[plane], frame.CropWidth(plane)));
                        }
                    }
                }
            }

            Console.WriteLine($"{Path.GetFileName(file)}: MD5={Convert.ToHexStringLower(md5.GetHashAndReset())}");
        }
    }

    private static List<byte[]> ReadPackets(string file)
    {
        List<byte[]> packets = [];
        using IDemuxer demuxer = MediaFile.OpenDemuxer(file);
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                packets.Add(packet.Data.ToArray());
            }
        }

        return packets;
    }
}
