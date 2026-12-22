using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

using Egami.Pixels;
using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.Tests.Codecs;

/// <summary>The classic QuickTime codecs against the frames FFmpeg decodes (tools/video/make-quicktime-fixtures.py).</summary>
public class QuickTimeVideoTests
{
    public static TheoryData<string> Clips =>
    [
        "rle-16", "rle-24", "rle-24-odd", "rle-32", "rle-gray", "rpza", "rpza-odd", "smc", "smc-odd",
        "raw-1", "raw-8", "raw-gray", "raw-16", "raw-24", "raw-32", "av",
    ];

    private static string PathOf(string clip) => Corpus.PathOf(Path.Combine("quicktime", clip + ".mov"));

    private static (string PixelFormat, string[] Frames) Reference(string clip)
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(PathOf(clip) + ".json"));
        JsonElement video = json.RootElement.GetProperty("video");
        return (video.GetProperty("pix_fmt").GetString()!, [.. video.GetProperty("frames").EnumerateArray().Select(f => f.GetString()!)]);
    }

    // The frame's planes (G, B, R and alpha) laid out as FFmpeg writes pixFmt. RGB 555 samples are the top five bits.
    private static string Hash(YuvVideoFrame frame, string pixelFormat)
    {
        var planes = (YuvRaster<byte>)frame.Raster;
        Assert.Equal(YuvMatrix.Identity, planes.Color.Matrix);
        Assert.Equal(ChromaFormat.Yuv444, planes.ChromaFormat);
        using MemoryStream bytes = new();
        Span<byte> word = stackalloc byte[2];
        for (int y = 0; y < planes.Height; y++)
        {
            for (int x = 0; x < planes.Width; x++)
            {
                byte g = planes.Y.Row(y)[x], b = planes.U!.Row(y)[x], r = planes.V!.Row(y)[x];
                switch (pixelFormat)
                {
                    case "rgb24":
                        bytes.Write([r, g, b]);
                        break;
                    case "argb":
                        bytes.Write([planes.A!.Row(y)[x], r, g, b]);
                        break;
                    default:
                        ushort value = (ushort)(((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3));
                        if (pixelFormat == "rgb555le")
                        {
                            BinaryPrimitives.WriteUInt16LittleEndian(word, value);
                        }
                        else
                        {
                            Assert.Equal("rgb555be", pixelFormat);
                            BinaryPrimitives.WriteUInt16BigEndian(word, value);
                        }

                        bytes.Write(word);
                        break;
                }
            }
        }

        return Convert.ToHexStringLower(SHA256.HashData(bytes.ToArray()));
    }

    private static List<string> Decode(string path, string pixelFormat)
    {
        using VideoReader reader = VideoReader.Open(path);
        List<string> frames = [];
        foreach (YuvVideoFrame frame in reader.ReadFrames())
        {
            using (frame)
            {
                frames.Add(Hash(frame, pixelFormat));
            }
        }

        return frames;
    }

    [Theory]
    [MemberData(nameof(Clips))]
    public void FramesMatchFFmpeg(string clip)
    {
        (string pixelFormat, string[] frames) = Reference(clip);
        Assert.Equal(frames, Decode(PathOf(clip), pixelFormat));
    }

    // FFmpeg's Apple Video has no sync sample list though its frames skip blocks, and its Graphics sync samples use color
    // sets of earlier frames: an exact seek has to start further back than they say.
    [Theory]
    [InlineData("rle-24")]
    [InlineData("rle-32")]
    [InlineData("rle-24-odd")]
    [InlineData("raw-8")]
    [InlineData("rpza")]
    [InlineData("rpza-odd")]
    [InlineData("smc")]
    [InlineData("smc-odd")]
    public void SeekingGivesTheSameFrames(string clip)
    {
        (string pixelFormat, string[] frames) = Reference(clip);
        AssertSeeks(PathOf(clip), pixelFormat, frames);
    }

    [Theory]
    [InlineData("rpza")]
    [InlineData("smc")]
    public async Task AsynchronousSeekingGivesTheSameFrames(string clip)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        (string pixelFormat, string[] frames) = Reference(clip);
        using VideoReader reader = VideoReader.Open(PathOf(clip));
        List<MediaTime> times = Times(reader);
        for (int i = frames.Length - 1; i >= 0; i--)
        {
            await reader.SeekAsync(times[i], cancel);
            using YuvVideoFrame frame = (await reader.ReadFrameAsync(cancel))!;
            Assert.Equal(frames[i], Hash(frame, pixelFormat));
        }
    }

    [Theory]
    [InlineData("rpza")]
    [InlineData("smc")]
    public void SeekingARemuxGivesTheSameFrames(string clip)
    {
        (string pixelFormat, string[] frames) = Reference(clip);
        string mkv = Path.Combine(Path.GetTempPath(), $"egami-qt-{Guid.NewGuid():N}.mkv");
        try
        {
            MediaFile.Remux(PathOf(clip), mkv, cancellationToken: TestContext.Current.CancellationToken);
            AssertSeeks(mkv, pixelFormat, frames);
        }
        finally
        {
            File.Delete(mkv);
        }
    }

    // Exact seeks, each followed by the next frame as playback would read it.
    private static void AssertSeeks(string path, string pixelFormat, string[] frames)
    {
        using VideoReader reader = VideoReader.Open(path);
        List<MediaTime> times = Times(reader);

        // Backwards, then forwards in steps, so every seek lands both after and before the last frame read.
        foreach (int i in Enumerable.Range(0, frames.Length).Reverse().Concat(Enumerable.Range(0, frames.Length).Where(i => i % 3 == 0)))
        {
            reader.Seek(times[i]);
            for (int k = i; k < Math.Min(i + 2, frames.Length); k++)
            {
                using YuvVideoFrame frame = reader.ReadFrame()!;
                Assert.Equal(times[k], frame.Timestamp);
                Assert.Equal(frames[k], Hash(frame, pixelFormat));
            }
        }
    }

    private static List<MediaTime> Times(VideoReader reader)
    {
        List<MediaTime> times = [];
        foreach (YuvVideoFrame frame in reader.ReadFrames())
        {
            using (frame)
            {
                times.Add(frame.Timestamp);
            }
        }

        return times;
    }

    [Theory]
    [InlineData("rle-32")]
    [InlineData("smc")]
    public void TracksRemuxedToMatroskaDecodeTheSame(string clip)
    {
        (string pixelFormat, string[] frames) = Reference(clip);
        string mkv = Path.Combine(Path.GetTempPath(), $"egami-qt-{Guid.NewGuid():N}.mkv");
        try
        {
            MediaFile.Remux(PathOf(clip), mkv, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(frames, Decode(mkv, pixelFormat));
        }
        finally
        {
            File.Delete(mkv);
        }
    }

    [Fact]
    public void AlphaCanBeLeftOut()
    {
        (VideoTrackInfo track, byte[][] packets) = Packets("rle-32");
        using IVideoDecoder decoder = VideoCodecs.QuickTime.CreateDecoder(track, new VideoDecoderOptions { DecodeAlpha = false }, MediaContext.Default);
        using EncodedPacket packet = Packet(packets[0]);
        decoder.Send(packet);
        Assert.True(decoder.TryReceive(out YuvVideoFrame? frame));
        using (frame)
        {
            Assert.False(frame.Raster.HasAlpha);
        }
    }

    [Fact]
    public void AnUnknownFourCCIsNotDecoded()
    {
        (VideoTrackInfo track, _) = Packets("rle-24");
        byte[] entry = track.CodecPrivate.ToArray();
        "SVQ3"u8.CopyTo(entry.AsSpan(4));
        Assert.False(VideoCodecs.QuickTime.CanDecode(track with { CodecPrivate = entry }));
        Assert.Throws<UnsupportedFormatException>(() => VideoCodecs.QuickTime.CreateDecoder(track with { CodecPrivate = entry }, null, MediaContext.Default));
        Assert.False(VideoCodecs.QuickTime.CanDecode(track with { CodecPrivate = entry.AsMemory(0, 40) }));
    }

    [Fact]
    public void APictureOverThePixelLimitIsRefused()
    {
        (VideoTrackInfo track, byte[][] packets) = Packets("smc");
        using IVideoDecoder decoder = VideoCodecs.QuickTime.CreateDecoder(track with { Width = 65535, Height = 65535 }, null, MediaContext.Default);
        using EncodedPacket packet = Packet(packets[0]);
        Assert.Throws<LimitExceededException>(() => decoder.Send(packet));
    }

    // Cut short, changed and random samples: a frame or CorruptDataException, nothing else.
    [Theory]
    [InlineData("rle-16")]
    [InlineData("rle-32")]
    [InlineData("rpza")]
    [InlineData("smc")]
    [InlineData("raw-8")]
    public void DamagedSamplesGiveAFrameOrCorruptData(string clip)
    {
        (VideoTrackInfo track, byte[][] packets) = Packets(clip);
        using IVideoDecoder decoder = VideoCodecs.QuickTime.CreateDecoder(track, null, MediaContext.Default);
        Random random = new(clip.Length);
        for (int i = 0; i < 600; i++)
        {
            byte[] data = (byte[])packets[i % packets.Length].Clone();
            if (i % 3 == 0)
            {
                data = data[..random.Next(data.Length)];
            }
            else
            {
                for (int n = random.Next(1, 8); n > 0; n--)
                {
                    data[random.Next(data.Length)] = (byte)random.Next(256);
                }
            }

            using EncodedPacket packet = Packet(data);
            try
            {
                decoder.Send(packet);
            }
            catch (CorruptDataException)
            {
            }

            while (decoder.TryReceive(out YuvVideoFrame? frame))
            {
                frame.Dispose();
            }
        }
    }

    private static (VideoTrackInfo Track, byte[][] Packets) Packets(string clip)
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(PathOf(clip));
        List<byte[]> packets = [];
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                packets.Add(packet.Data.ToArray());
            }
        }

        return ((VideoTrackInfo)demuxer.Tracks[0], [.. packets]);
    }

    private static EncodedPacket Packet(byte[] data)
    {
        EncodedPacket packet = EncodedPacket.Rent(1, data.Length, new MediaTime(0, new Rational(1, 10)));
        data.CopyTo(packet.GetWritableData().Span);
        return packet;
    }
}
