using System.Text.Json;

using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.H264.Tests;

/// <summary>
/// Decodes the interlaced and FRExt conformance bitstreams of ITU-T H.264.1 that tools/video/make-h264-conformance.py fetches
/// into .cache (they are not committed) and compares each frame with FFmpeg's decode. Skipped when they are not fetched.
/// </summary>
public sealed class ConformanceTests
{
    private static readonly string? Root = FindRoot();

    public static TheoryData<string> Streams
    {
        get
        {
            TheoryData<string> streams = [];
            if (Root is null)
            {
                streams.Add("");
                return streams;
            }

            using JsonDocument refs = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "refs.json")));
            foreach (JsonProperty stream in refs.RootElement.EnumerateObject())
            {
                streams.Add(stream.Name);
            }

            return streams;
        }
    }

    [Theory]
    [MemberData(nameof(Streams))]
    public void StreamMatchesFfmpeg(string stream) => Check(stream, EgamiContext.Default.MaxParallelism, false);

    [Theory]
    [MemberData(nameof(Streams))]
    [Trait("Category", "Slow")]
    public void StreamMatchesFfmpegAtEachThreadCount(string stream)
    {
        // One thread, frame threads at 2, 8 and 24, and 24 with low delay (slice threads only).
        foreach ((int threads, bool lowDelay) in new[] { (1, false), (2, false), (8, false), (24, false), (24, true) })
        {
            Check(stream, threads, lowDelay);
        }
    }

    private static void Check(string stream, int threads, bool lowDelay)
    {
        Assert.SkipWhen(Root is null, "The conformance streams are not fetched (python tools/video/make-h264-conformance.py).");
        using JsonDocument refs = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root!, "refs.json")));
        string[] expected = [.. refs.RootElement.GetProperty(stream).EnumerateArray().Select(e => e.GetString()!)];
        using FileStream input = File.OpenRead(Path.Combine(Root!, stream));
        using IDemuxer demuxer = H264Format.Instance.OpenDemuxer(input, MediaContext.Default, leaveOpen: true);
        MediaContext context = MediaContext.Default.WithH264() with { Egami = EgamiContext.Default with { MaxParallelism = threads } };
        using IVideoDecoder decoder = H264Codec.Instance.CreateDecoder(demuxer.Info.VideoTrack!, new VideoDecoderOptions { LowDelay = lowDelay }, context);
        List<string> actual = [];
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                decoder.Send(packet);
            }

            Receive(decoder, actual);
        }

        decoder.Flush();
        Receive(decoder, actual);
        Assert.Equal(expected.Length, actual.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.True(expected[i] == actual[i], $"{stream}: frame {i} of {expected.Length} differs from FFmpeg's on {threads} threads{(lowDelay ? " with low delay" : "")}.");
        }
    }

    [Fact]
    public void FieldPicturesFollowProgressiveFramesOfTheSameSize()
    {
        // Progressive CIF frames, then CVPA1_TOSHIBA_B's CIF field pictures: the SPS turns interlaced at the same coded size.
        const string paff = "x/CVPA1_TOSHIBA_B/CVPA1_TOSHIBA_B.264";
        Assert.SkipWhen(Root is null, "The conformance streams are not fetched (python tools/video/make-h264-conformance.py).");
        using JsonDocument refs = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root!, "refs.json")));
        string[] expected = [.. refs.RootElement.GetProperty(paff).EnumerateArray().Select(e => e.GetString()!)];
        byte[] progressive = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "corpus", "h264", "cif-intra.h264"));
        using MemoryStream input = new([.. progressive, .. File.ReadAllBytes(Path.Combine(Root!, paff))]);
        using IDemuxer demuxer = H264Format.Instance.OpenDemuxer(input, MediaContext.Default, leaveOpen: true);
        using IVideoDecoder decoder = H264Codec.Instance.CreateDecoder(demuxer.Info.VideoTrack!, null, MediaContext.Default.WithH264());
        List<string> actual = [];
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                decoder.Send(packet);
            }

            Receive(decoder, actual);
        }

        decoder.Flush();
        Receive(decoder, actual);
        Assert.Equal(2 + expected.Length, actual.Count);
        Assert.Equal(expected, actual.Skip(2));
    }

    [Fact]
    public void ResetBetweenTwoFieldsKeepsNoBuffer()
    {
        // A seek after the first field of a field pair, on frame threads, again and again: the field that never gets its second
        // must give its buffer back, so the buffers stay as many as one pair needs.
        const string paff = "x/CVPA1_TOSHIBA_B/CVPA1_TOSHIBA_B.264";
        Assert.SkipWhen(Root is null, "The conformance streams are not fetched (python tools/video/make-h264-conformance.py).");
        byte[] data = File.ReadAllBytes(Path.Combine(Root!, paff));
        MediaContext context = MediaContext.Default.WithH264() with { Egami = EgamiContext.Default with { MaxParallelism = 4 } };
        using MemoryStream first = new(data);
        using IDemuxer probe = H264Format.Instance.OpenDemuxer(first, MediaContext.Default, leaveOpen: true);
        using IVideoDecoder decoder = H264Codec.Instance.CreateDecoder(probe.Info.VideoTrack!, null, context);
        H264VideoDecoder h264 = Assert.IsType<H264VideoDecoder>(decoder);
        int most = 0;
        for (int i = 0; i < 20; i++)
        {
            using MemoryStream input = new(data);
            using IDemuxer demuxer = H264Format.Instance.OpenDemuxer(input, MediaContext.Default, leaveOpen: true);
            for (int fields = 0; fields < 3 && demuxer.ReadPacket() is { } packet; fields++)
            {
                using (packet)
                {
                    decoder.Send(packet);
                }
            }

            decoder.Reset();
            most = i == 0 ? h264.FrameBuffers : most;
            Assert.True(h264.FrameBuffers <= most, $"{h264.FrameBuffers} frame buffers after {i + 1} seeks, {most} after the first.");
        }
    }

    private static void Receive(IVideoDecoder decoder, List<string> hashes)
    {
        while (decoder.TryReceive(out YuvVideoFrame? frame))
        {
            using (frame)
            {
                hashes.Add(DecodeTests.Md5(frame.Raster));
            }
        }
    }

    private static string? FindRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, ".cache", "video", "h264conf");
            if (File.Exists(Path.Combine(candidate, "refs.json")))
            {
                return candidate;
            }
        }

        return null;
    }
}
