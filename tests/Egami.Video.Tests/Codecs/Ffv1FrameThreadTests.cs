using Egami.Video.Codecs;
using Egami.Video.Codecs.Ffv1;
using Egami.Video.Containers;

namespace Egami.Video.Tests.Codecs;

/// <summary>
/// FFV1 frame threads (V10 stage F): keyframes decode several at once, and the frames, the reports and the errors are the same,
/// in the same order, as on one thread, broken packets and damaged slices included, in Throw, Skip and Conceal mode.
/// </summary>
public class Ffv1FrameThreadTests(ITestOutputHelper output)
{
    public static TheoryData<string> Files =>
        [.. Directory.GetFiles(Path.Combine(Corpus.Directory, "ffv1")).Where(f => !f.EndsWith(".json", StringComparison.Ordinal)).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Files))]
    public void FramesAreTheSameAtEveryThreadCount(string file)
    {
        List<string> expected = Decode(file, 1, DecodeErrorMode.Throw, null, out _);
        foreach ((int threads, bool lowDelay, int? limit) in new (int, bool, int?)[] { (2, false, null), (8, false, null), (24, false, null), (8, true, null), (8, false, 2) })
        {
            List<string> frames = Decode(file, threads, DecodeErrorMode.Throw, null, out (bool FrameThreads, int Peak) run, lowDelay, limit);
            Assert.Equal(expected, frames);
            Assert.True(limit is null || run.Peak <= limit, $"{run.Peak} frames in flight, at most {limit}");
            Assert.False(lowDelay && run.FrameThreads);
            output.WriteLine($"{file}: {frames.Count} frames the same on {threads} threads (low delay {lowDelay}, limit {limit}); frame threads {run.FrameThreads}, peak {run.Peak}");
        }
    }

    [Theory]
    [InlineData("v3-420.mkv", DecodeErrorMode.Throw)]
    [InlineData("v3-420.mkv", DecodeErrorMode.Skip)]
    [InlineData("v3-420.mkv", DecodeErrorMode.Conceal)]
    [InlineData("v1-gop.mkv", DecodeErrorMode.Skip)]
    [InlineData("v3-2pass.mkv", DecodeErrorMode.Conceal)]
    public void APacketThatFailsComesOutInItsTurn(string file, DecodeErrorMode mode)
    {
        // Each packet in turn fails on the frame worker as a broken one would: the same frames and reports as on one thread.
        int packets = Decode(file, 1, mode, null, out _, count: true).Count;
        for (int failing = 0; failing < packets; failing++)
        {
            int at = failing;
            List<string> one = Decode(file, 1, mode, n => n == at, out _);
            Assert.Contains(one, e => e.StartsWith("report", StringComparison.Ordinal) || e == "throw");
            foreach (int threads in (ReadOnlySpan<int>)[2, 8, 24])
            {
                List<string> many = Decode(file, threads, mode, n => n == at, out _);
                Assert.True(one.SequenceEqual(many), $"packet {at} on {threads} threads in {mode}: one [{string.Join(",", one.Select(Short))}] many [{string.Join(",", many.Select(Short))}]");
            }
        }
    }

    [Theory]
    [InlineData(DecodeErrorMode.Throw)]
    [InlineData(DecodeErrorMode.Skip)]
    [InlineData(DecodeErrorMode.Conceal)]
    public void DamagedSlicesComeOutInTheirTurn(DecodeErrorMode mode)
    {
        // A byte flipped at a different place in each packet in turn: damaged slices or broken frames, decoded on frame workers,
        // are reported, skipped or concealed as on one thread.
        const string file = "v3-420.mkv";
        int packets = Decode(file, 1, mode, null, out _, count: true).Count;
        for (int damaged = 0; damaged < packets; damaged++)
        {
            int at = damaged;
            List<string> one = Decode(file, 1, mode, null, out _, damage: (at, 1 + (at * 37)));
            foreach (int threads in (ReadOnlySpan<int>)[2, 8, 24])
            {
                List<string> many = Decode(file, threads, mode, null, out _, damage: (at, 1 + (at * 37)));
                Assert.True(one.SequenceEqual(many), $"packet {at} on {threads} threads in {mode}: one [{string.Join(",", one.Select(Short))}] many [{string.Join(",", many.Select(Short))}]");
            }
        }
    }

    private static string Short(string e) => e[..Math.Min(e.Length, 14)];

    // The reports, then each frame's MD5 and a Throw mode error, in order; with count, one entry a packet.
    private static List<string> Decode(string file, int threads, DecodeErrorMode mode, Func<int, bool>? fail, out (bool FrameThreads, int Peak) run,
        bool lowDelay = false, int? limit = null, bool count = false, (int Packet, int Offset)? damage = null)
    {
        List<string> reports = [], frames = [];
        MediaContext context = MediaContext.Default with
        {
            Egami = EgamiContext.Default with { MaxParallelism = threads, Diagnostics = d => reports.Add($"report {d.Id} {d.Frame}") },
        };
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Ffv1Tests.PathOf(file));
        VideoTrackInfo track = demuxer.Info.VideoTrack!;
        using var decoder = new Ffv1VideoDecoder(track, new VideoDecoderOptions { Errors = mode, LowDelay = lowDelay, MaxFramesInFlight = limit }, context)
        {
            FailReconstruction = fail,
        };
        void Take()
        {
            while (decoder.TryReceive(out YuvVideoFrame? frame))
            {
                using (frame)
                {
                    frames.Add(Ffv1Tests.Md5(frame.Raster, frame.Raster.BitDepth));
                }
            }
        }

        try
        {
            for (int index = 0; demuxer.ReadPacket() is { } packet; index++)
            {
                using (packet)
                {
                    if (packet.TrackNumber != track.Number)
                    {
                        continue;
                    }

                    if (count)
                    {
                        frames.Add("packet");
                        continue;
                    }

                    if (damage is { } d && d.Packet == index)
                    {
                        byte[] bytes = packet.Data.ToArray();
                        bytes[d.Offset % bytes.Length] ^= 0x5a;
                        using EncodedPacket broken = new(packet.TrackNumber, bytes, packet.Timestamp) { Duration = packet.Duration, IsKeyframe = packet.IsKeyframe };
                        decoder.Send(broken);
                    }
                    else
                    {
                        decoder.Send(packet);
                    }
                }

                Take();
            }

            decoder.Flush();
            Take();
        }
        catch (CorruptDataException)
        {
            Take();
            frames.Add("throw");
        }

        run = (decoder.FrameThreads, decoder.PeakInFlight);
        return count ? frames : [.. reports, .. frames];
    }
}
