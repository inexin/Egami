using System.Diagnostics;

using Egami.Formats.Av1;

namespace Egami.Benchmarks;

/// <summary>
/// The Phase 2.9.5 speed gate: decode time per temporal unit of AV1 IVF files (the 720p and 1080p clips in .cache/video/av1/large),
/// the best of five runs, at one thread and at all cores, for comparison with dav1d's.
/// </summary>
internal static class Av1Timing
{
    internal static void Run(string[] files)
    {
        if (files.Contains("--md5"))
        {
            Md5(files);
            return;
        }

        // --one-thread times one thread only, for profiling; --runs=N runs N times (tools/video/count-instructions.py); --repeat=N
        // decodes the clip N times over in each run, for the steady state; --parse-only and --no-filter time parts of the
        // decoder; --alloc-types lists what was allocated.
        int[] counts = files.Contains("--one-thread") ? [1] : files.FirstOrDefault(f => f.StartsWith("--threads=", StringComparison.Ordinal)) is { } tc ? [int.Parse(tc["--threads=".Length..], System.Globalization.CultureInfo.InvariantCulture)] : [1, Environment.ProcessorCount];
        int runs = files.FirstOrDefault(f => f.StartsWith("--runs=", StringComparison.Ordinal)) is { } r
            ? int.Parse(r["--runs=".Length..], System.Globalization.CultureInfo.InvariantCulture) : 5;
        foreach (string file in files.Where(f => !f.StartsWith("--", StringComparison.Ordinal)))
        {
            int repeat = files.FirstOrDefault(f => f.StartsWith("--repeat=", StringComparison.Ordinal)) is { } rp
                ? int.Parse(rp["--repeat=".Length..], System.Globalization.CultureInfo.InvariantCulture) : 1;
            List<byte[]> clip = Vp8Timing.ReadIvf(file);
            List<byte[]> units = [.. Enumerable.Repeat(clip, repeat).SelectMany(u => u)];
            foreach (int threads in counts)
            {
                using AllocationSampler? sampler = files.Contains("--alloc-types") ? new AllocationSampler() : null;
                double best = double.MaxValue, bestCycles = double.MaxValue;
                long allocated = 0;
                int gen0 = 0, gen2 = 0;
                double pause = 0;
                for (int run = 0; run < runs; run++)
                {
                    long bytes = GC.GetTotalAllocatedBytes(true);
                    TimeSpan paused = GC.GetTotalPauseDuration();
                    (int c0, int c2) = (GC.CollectionCount(0), GC.CollectionCount(2));
                    long cycles = Vp8Timing.ThreadCycles();
                    using Egami.FrameThreads.FrameWorkers? workers = threads > 1 && files.Contains("--frame-threads") ? new(Math.Min(16, threads), "AV1") : null;
                    Av1Stream stream = new("AV1")
                    {
                        Parallelism = threads,
                        Reconstruct = !files.Contains("--parse-only"),
                        Filter = !files.Contains("--no-filter"),
                        Recycle = true,
                        Workers = workers,
                    };
                    Queue<Av1Frame> pending = new();
                    long start = Stopwatch.GetTimestamp();
                    foreach (byte[] unit in units)
                    {
                        foreach ((Av1Frame frame, _) in stream.DecodeUnit(unit, 0, unit.Length))
                        {
                            pending.Enqueue(frame);
                        }

                        // Frames come out in order once decoded, as a player takes them.
                        while (pending.TryPeek(out Av1Frame? next) && (next.Job?.IsDone ?? true))
                        {
                            Av1FilmGrainSynthesis.Apply(pending.Dequeue());
                            Av1Stream.Release(next);
                        }
                    }

                    while (pending.TryDequeue(out Av1Frame? last))
                    {
                        last.Job?.WaitDone();
                        Av1FilmGrainSynthesis.Apply(last);
                        Av1Stream.Release(last);
                    }

                    best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalMilliseconds / units.Count);
                    bestCycles = Math.Min(bestCycles, (Vp8Timing.ThreadCycles() - cycles) / 1e6 / units.Count);
                    (allocated, gen0, gen2) = (GC.GetTotalAllocatedBytes(true) - bytes, GC.CollectionCount(0) - c0, GC.CollectionCount(2) - c2);
                    pause = (GC.GetTotalPauseDuration() - paused).TotalMilliseconds / units.Count;
                }

                sampler?.Report(units.Count * runs);
                Console.WriteLine($"{Path.GetFileName(file)}: {best:F2} ms a unit on {threads} thread{(threads == 1 ? "" : "s")}{$", {bestCycles:F1} M cycles"}"
                    + $"; last run {allocated / 1e6 / units.Count:F2} MB allocated a unit, {gen0} gen-0 and {gen2} gen-2 collections pausing {pause:F2} ms a unit; peak working set {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1e6:F0} MB");
            }
        }
    }

    /// <summary>
    /// Prints the MD5 of every decoded frame's planes, one after another, film grain applied, for checking that a change
    /// decodes the same as before: <c>-- --time-av1 --md5 file.ivf</c>. Only 8-bit frames are hashed.
    /// </summary>
    private static void Md5(string[] files)
    {
        foreach (string file in files.Where(f => !f.StartsWith("--", StringComparison.Ordinal)))
        {
            int workers = files.FirstOrDefault(f => f.StartsWith("--workers=", StringComparison.Ordinal)) is { } wk
                ? int.Parse(wk["--workers=".Length..], System.Globalization.CultureInfo.InvariantCulture) : 0;
            using Egami.FrameThreads.FrameWorkers? pool = workers > 0 ? new(workers, "AV1") : null;
            Av1Stream stream = new("AV1") { Parallelism = 1, Recycle = !files.Contains("--no-recycle"), Workers = pool };
            if (files.FirstOrDefault(f => f.StartsWith("--in-flight=", StringComparison.Ordinal)) is { } inFlight)
            {
                stream.MaxFramesInFlight = int.Parse(inFlight["--in-flight=".Length..], System.Globalization.CultureInfo.InvariantCulture);
            }

            using System.Security.Cryptography.IncrementalHash md5 = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.MD5);
            int frames = 0;
            foreach (byte[] unit in Vp8Timing.ReadIvf(file))
            {
                foreach ((Av1Frame frame, _) in stream.DecodeUnit(unit, 0, unit.Length))
                {
                    using Releaser releaser = new(frame);
                    frame.Job?.WaitDone();
                    if (frame.Job?.Error is { } error)
                    {
                        throw error;
                    }

                    // The frame as output, with its film grain: 8-bit samples whether the grain comes back as bytes or words.
                    Array[] planes = Av1FilmGrainSynthesis.Apply(frame);
                    if (!frame.Compact)
                    {
                        // Deeper frames: their 16-bit samples as they are.
                        for (int plane = 0; plane < frame.Header.NumPlanes; plane++)
                        {
                            int ssx = plane > 0 ? frame.Sequence.SubsamplingX : 0, ssy = plane > 0 ? frame.Sequence.SubsamplingY : 0;
                            int w = (frame.Header.UpscaledWidth + ssx) >> ssx, h = (frame.Header.FrameHeight + ssy) >> ssy;
                            ushort[] words = planes[plane] as ushort[] ?? [.. ((byte[])planes[plane]).Select(v => (ushort)v)];
                            for (int y = 0; y < h; y++)
                            {
                                md5.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(words.AsSpan(y * frame.Strides[plane], w)));
                            }
                        }

                        frames++;
                        continue;
                    }

                    for (int plane = 0; plane < frame.Header.NumPlanes; plane++)
                    {
                        int ssx = plane > 0 ? frame.Sequence.SubsamplingX : 0, ssy = plane > 0 ? frame.Sequence.SubsamplingY : 0;
                        int w = (frame.Header.UpscaledWidth + ssx) >> ssx, h = (frame.Header.FrameHeight + ssy) >> ssy;
                        byte[] samples = planes[plane] as byte[] ?? [.. ((ushort[])planes[plane]).Select(v => (byte)v)];
                        for (int y = 0; y < h; y++)
                        {
                            md5.AppendData(samples, y * frame.Strides[plane], w);
                        }
                    }

                    frames++;
                }
            }

            Console.WriteLine($"{Path.GetFileName(file)}: {frames} frames, MD5={Convert.ToHexStringLower(md5.GetHashAndReset())}");
        }
    }

    /// <summary>
    /// Times the 2.9.9 inter encoder: decodes the first frames of an AV1 IVF clip, then encodes them as a key frame and inter frames
    /// at each effort, and prints the frames a second, the bits and the luma PSNR.
    /// </summary>
    internal static void Encode(int frames, int quality, int[] efforts, string file, int threads)
    {
        List<byte[]> units = Vp8Timing.ReadIvf(file);
        List<YuvRaster> pictures = [];
        using (Av1StreamDecoder decoder = new())
        {
            foreach (byte[] unit in units)
            {
                decoder.Send(unit);
                while (decoder.NextFrame is Av1FrameInfo info && pictures.Count < frames)
                {
                    YuvRaster picture = info.BitDepth == 8 ? YuvRaster.Create(info.Width, info.Height, info.Chroma, Pixels.YuvColor.Bt709Limited)
                        : YuvRaster.Create(info.Width, info.Height, info.Chroma, info.BitDepth, Pixels.YuvColor.Bt709Limited);
                    decoder.TryReceiveFrame(picture, out _);
                    pictures.Add(picture);
                }

                if (pictures.Count >= frames)
                {
                    break;
                }
            }
        }

        YuvRaster first = pictures[0];
        EgamiContext context = EgamiContext.Default with { MaxParallelism = threads };
        foreach (int effort in efforts)
        {
            using Av1StreamEncoder encoder = new(new Av1SequenceOptions { Width = first.Width, Height = first.Height, BitDepth = first.BitDepth, Chroma = first.ChromaFormat }, context);
            long bits = 0;
            double psnr = 0;
            long start = Stopwatch.GetTimestamp();
            foreach (YuvRaster picture in pictures)
            {
                Av1EncodedFrame encoded = encoder.Encode(picture, new Av1FramePlan { Effort = effort, Quality = quality });
                bits += encoded.Bits;
                psnr += encoded.LumaPsnr;
            }

            double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
            Console.WriteLine(System.FormattableString.Invariant(
                $"{Path.GetFileName(file)} E{effort} q{quality}: {pictures.Count / seconds:F2} fps on {threads} threads, {bits / pictures.Count / 1000.0:F1} kbit a frame, PSNR-Y {psnr / pictures.Count:F2} dB"));
        }

        foreach (YuvRaster picture in pictures)
        {
            picture.Dispose();
        }
    }

    private readonly struct Releaser(Av1Frame frame) : IDisposable
    {
        public void Dispose() => Av1Stream.Release(frame);
    }
}
