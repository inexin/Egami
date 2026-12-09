using System.Diagnostics;

using Egami.Pixels;
using Egami.Video.Codecs;
using Egami.Video.Codecs.Ffv1;
using Egami.Video.Containers;

namespace Egami.Video.Benchmarks;

/// <summary>
/// The V6 speed gate: decode time per frame of FFV1 files, the best of five runs, at one thread and at all cores, for comparison
/// with FFmpeg's (tools/video/time-ffv1.py). Frames are decoded into planes and dropped. --one-thread times one thread only, for
/// profiling; --threads=N times N threads only; --runs=N runs N times. --verify times Ffv1Codec.Verify instead. --video decodes through
/// the codec adapter, with frame threads where they apply, counting allocation on every thread.
/// </summary>
internal static class Ffv1Timing
{
    internal static void Run(string[] args)
    {
        int runs = args.FirstOrDefault(f => f.StartsWith("--runs=", StringComparison.Ordinal)) is { } r
            ? int.Parse(r["--runs=".Length..], System.Globalization.CultureInfo.InvariantCulture) : 5;
        int[] counts = args.Contains("--one-thread") ? [1] : args.FirstOrDefault(f => f.StartsWith("--threads=", StringComparison.Ordinal)) is { } t
            ? [int.Parse(t["--threads=".Length..], System.Globalization.CultureInfo.InvariantCulture)]
            : [1, Environment.ProcessorCount];
        foreach (string file in args.Where(f => !f.StartsWith("--", StringComparison.Ordinal)))
        {
            if (args.Contains("--verify"))
            {
                double fastest = double.MaxValue;
                Ffv1VerifyResult? result = null;
                for (int run = 0; run < runs; run++)
                {
                    long start = Stopwatch.GetTimestamp();
                    result = Ffv1Codec.Verify(file);
                    fastest = Math.Min(fastest, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }

                Console.WriteLine($"{Path.GetFileName(file)}: verified {result!.Frames} frames, {result.Slices} slices in {fastest:F1} ms ({fastest / result.Frames:F2} ms a frame), intact: {result.IsIntact}");
                continue;
            }

            (VideoTrackInfo track, List<byte[]> packets) = ReadPackets(file);
            foreach (int threads in counts)
            {
                EgamiContext context = EgamiContext.Default with { MaxParallelism = threads };
                double best = double.MaxValue;
                long allocated = 0;
                List<Ffv1SliceError> errors = [];
                var color = new YuvColor(YuvMatrix.Bt601, YuvRange.Limited, ChromaSiting.Left);
                if (args.Contains("--video"))
                {
                    // Through the codec adapter, as a VideoReader decodes: with frame threads where they apply. Allocation counts every thread.
                    MediaContext media = MediaContext.Default with { Egami = context };
                    int frames = 0;
                    long least = long.MaxValue, onCaller = 0;
                    for (int run = 0; run < runs; run++)
                    {
                        using IVideoDecoder video = VideoCodecs.Ffv1.CreateDecoder(track, null, media);
                        long before = GC.GetTotalAllocatedBytes(true);
                        long start = Stopwatch.GetTimestamp();
                        frames = 0;
                        long caller = GC.GetAllocatedBytesForCurrentThread();
                        foreach (byte[] packet in packets)
                        {
                            using EncodedPacket encoded = new(track.Number, packet, MediaTime.Zero);
                            long one = GC.GetAllocatedBytesForCurrentThread();
                            video.Send(encoded);
                            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - one);
                            while (video.TryReceive(out YuvVideoFrame? frame))
                            {
                                frame.Dispose();
                                frames++;
                            }
                        }

                        video.Flush();
                        while (video.TryReceive(out YuvVideoFrame? frame))
                        {
                            frame.Dispose();
                            frames++;
                        }

                        best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalMilliseconds / packets.Count);
                        allocated = (GC.GetTotalAllocatedBytes(true) - before) / packets.Count;
                        onCaller = (GC.GetAllocatedBytesForCurrentThread() - caller) / packets.Count;
                    }

                    Console.WriteLine($"{Path.GetFileName(file)}: {best:F2} ms a frame on {threads} thread{(threads == 1 ? "" : "s")} (codec adapter, {frames} frames), {allocated} bytes allocated a frame ({onCaller} on the caller's thread, at least {least} in a Send), "
                        + $"peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / 1e6:F0} MB");
                    continue;
                }

                for (int run = 0; run < runs; run++)
                {
                    var decoder = new Ffv1Decoder(track.Width, track.Height, Ffv1Codec.ConfigurationRecord(track).Span, out _);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    foreach (byte[] packet in packets)
                    {
                        using YuvRaster frame = decoder.Decode(packet, packet.Length, color, context, errors, out _);
                    }

                    best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalMilliseconds / packets.Count);
                    allocated = (GC.GetAllocatedBytesForCurrentThread() - before) / packets.Count;
                }

                Console.WriteLine($"{Path.GetFileName(file)}: {best:F2} ms a frame on {threads} thread{(threads == 1 ? "" : "s")}, {allocated} bytes allocated a frame, {errors.Count} errors");
            }
        }
    }

    private static (VideoTrackInfo, List<byte[]>) ReadPackets(string file)
    {
        List<byte[]> packets = [];
        using IDemuxer demuxer = MediaFile.OpenDemuxer(file);
        VideoTrackInfo track = demuxer.Info.VideoTrack!;
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                if (packet.TrackNumber == track.Number)
                {
                    packets.Add(packet.Data.ToArray());
                }
            }
        }

        return (track, packets);
    }
}
