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
        "cvid", "cvid-gray", "png-1", "png-8", "png-gray", "png-24", "png-32", "yuv2",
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
        if (pixelFormat == "yuyv422")
        {
            return ComponentHash(planes);
        }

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
                    case "gray":
                        Assert.True(r == g && g == b);
                        bytes.WriteByte(g);
                        break;
                    case "monob":
                        // Eight pixels a byte, the first in the top bit, set for white.
                        word[0] = (byte)((x % 8 == 0 ? 0 : word[0]) | (g >= 128 ? 0x80 >> (x % 8) : 0));
                        if (x % 8 == 7 || x == planes.Width - 1)
                        {
                            bytes.WriteByte(word[0]);
                        }

                        break;
                    case "rgba":
                        bytes.Write([r, g, b, planes.A!.Row(y)[x]]);
                        break;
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

    // Component Video keeps its planes: Y0 U Y1 V for each pair of pixels, chroma around 128.
    private static string ComponentHash(YuvRaster<byte> planes)
    {
        Assert.Equal(ChromaFormat.Yuv422, planes.ChromaFormat);
        Assert.Equal(YuvColor.Jpeg, planes.Color);
        using MemoryStream bytes = new();
        for (int y = 0; y < planes.Height; y++)
        {
            for (int k = 0; k < planes.U!.Width; k++)
            {
                bytes.Write([planes.Y.Row(y)[2 * k], planes.U.Row(y)[k], planes.Y.Row(y)[(2 * k) + 1], planes.V!.Row(y)[k]]);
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
    [InlineData("cvid")]
    [InlineData("cvid-gray")]
    [InlineData("png-24")]
    [InlineData("yuv2")]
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
    [InlineData("cvid")]
    [InlineData("png-24")]
    [InlineData("png-8")]
    [InlineData("yuv2")]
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

    // FFmpeg writes no multi-strip Cinepak that shows this, so the streams are built by hand; the values are those FFmpeg
    // decodes from the same frames. Each strip number keeps its codebooks, and a frame with flag bit 0 clear starts a later
    // strip from the one before it.
    [Fact]
    public void CinepakStripsKeepTheirCodebooks()
    {
        (int Flags, int? Book0, int? Book1, int Top, int Bottom)[] frames =
        [
            (0, 50, 200, 50, 200), (1, null, null, 50, 200), (0, null, null, 50, 50), (1, 100, null, 100, 50),
            (0, 130, null, 130, 130), (1, null, 20, 130, 20), (1, null, null, 130, 20), (0, null, null, 130, 130),
        ];
        using IVideoDecoder decoder = Decoder("cvid", 8, 8, 24);
        foreach ((int flags, int? book0, int? book1, int top, int bottom) in frames)
        {
            byte[] strips = [.. Strip(book0), .. Strip(book1)];
            byte[] data = [(byte)flags, 0, 0, (byte)(strips.Length + 10), 0, 8, 0, 8, 0, 2, .. strips];
            using YuvVideoFrame frame = Frame(decoder, data);
            var planes = (YuvRaster<byte>)frame.Raster;
            Assert.Equal((top, bottom), (planes.Y.Row(0)[0], planes.Y.Row(4)[0]));
        }

        // A strip four rows high: a V1 codebook with one gray entry when there is one, then entry 0 for both blocks.
        static byte[] Strip(int? luma)
        {
            byte[] book = luma is { } y ? [0x22, 0, 0, 10, (byte)y, (byte)y, (byte)y, (byte)y, 0, 0] : [];
            return [0x11, 0, 0, (byte)(book.Length + 18), 0, 0, 0, 0, 0, 4, 0, 8, .. book, 0x32, 0, 0, 6, 0, 0];
        }
    }

    // A strip's and a chunk's header is one byte of id and three of size, so both may pass 65,535 bytes.
    [Fact]
    public void CinepakStripsAndChunksMayPass64KB()
    {
        static byte[] Header(int id, int size, params byte[] rest) => [(byte)id, (byte)(size >> 16), (byte)(size >> 8), (byte)size, .. rest];

        // Each strip is four rows: a gray V1 codebook chunk, padded past 64 KB in the first strip, then entry 0 for both blocks.
        static byte[] Strip(byte luma, int padding)
        {
            byte[] book = Header(0x22, 10 + padding, [luma, luma, luma, luma, 0, 0, .. new byte[padding]]);
            byte[] vectors = Header(0x32, 6, 0, 0);
            return Header(0x11, 12 + book.Length + vectors.Length, [0, 0, 0, 0, 0, 4, 0, 8, .. book, .. vectors]);
        }

        byte[] strips = [.. Strip(50, 70_000), .. Strip(200, 0)];
        byte[] data = [.. Header(0, strips.Length + 10, 0, 8, 0, 8, 0, 2), .. strips];
        using IVideoDecoder decoder = Decoder("cvid", 8, 8, 24);
        using YuvVideoFrame frame = Frame(decoder, data);
        var planes = (YuvRaster<byte>)frame.Raster;
        Assert.Equal((50, 200), (planes.Y.Row(0)[0], planes.Y.Row(4)[0]));
    }

    // 1-bit Animation has no lines ended by -1: (skip, code) pairs, the skip's top bit starting the next line. FFmpeg cannot
    // write it; the pictures are the ones FFmpeg decodes from these two hand-built frames.
    [Fact]
    public void OneBitAnimationIsPairsOfSkipAndCode()
    {
        byte[][] packets = [Convert.FromHexString("0000002c00008001ffff0001f00f0001800180fd80018001f00f000180010001f00f8003f00ff00fffff0000"), Convert.FromHexString("0000001a000800010000000200008001ffff00ff8201ffff0000")];
        string[][] pictures =
        [
            ["####################........#####..............#", "#..............##..............##..............#",
             "####........#####..............#####........####", "####........########........####################"],
            ["####################........#####..............#", "#################..............##..............#",
             "####........#####..............#################", "####........########........####################"],
        ];
        using IVideoDecoder decoder = Decoder("rle ", 48, 4, 1);
        for (int i = 0; i < packets.Length; i++)
        {
            using YuvVideoFrame frame = Frame(decoder, packets[i]);
            var planes = (YuvRaster<byte>)frame.Raster;
            Assert.Equal(pictures[i], Enumerable.Range(0, 4).Select(y => string.Concat(planes.Y.Row(y).ToArray().Select(v => v < 128 ? '#' : '.'))));
        }
    }

    // These follow Apple's decompressor where FFmpeg, and a plain reading of the codes, would differ.
    [Fact]
    public void OneBitAnimationCodeZeroIsAUnitAndTheFirstPairMovesNoLine()
    {
        using IVideoDecoder decoder = Decoder("rle ", 48, 3, 1);

        // Line 0: a first pair without its top bit, then 0x0000 in the middle of the line. Line 1: a run, then its end
        // at 0x8000, so line 2 is not written.
        using YuvVideoFrame frame = Frame(decoder, Convert.FromHexString("0000001a0000" + "0001f00f" + "00000ff0" + "80fe00ff" + "8000" + "800100ff"));
        var planes = (YuvRaster<byte>)frame.Raster;
        Assert.Equal(
            ["####........####....########....################", "........########........########################", "################################################"],
            Enumerable.Range(0, 3).Select(y => string.Concat(planes.Y.Row(y).ToArray().Select(v => v < 128 ? '#' : '.'))));
    }

    [Fact]
    public void GrayAnimationSkipsAsAppleDoes()
    {
        using IVideoDecoder decoder = Decoder("rle ", 16, 3, 40);

        // Line 0: code 0 first on the line skips one unit more. Line 1: a skip of 0 after code 0 ends the line. Line 2
        // follows it. A chunk marked with bit 31 comes before the frame.
        byte[] data = [0x80, 0, 0, 6, 0xAA, 0xBB, 0, 0, 0, 0, 0, 0, 1, 0, 2, 1, 1, 1, 1, 1, 0xFF, 1, 1, 2, 2, 2, 2, 0, 0, 1, 1, 3, 3, 3, 3, 0xFF, 0];
        using YuvVideoFrame frame = Frame(decoder, data);
        var planes = (YuvRaster<byte>)frame.Raster;
        Assert.Equal([0, 0, 0, 0, 0, 0, 0, 0, 254, 254, 254, 254, 0, 0, 0, 0], planes.Y.Row(0).ToArray());
        Assert.Equal([253, 253, 253, 253, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], planes.Y.Row(1).ToArray());
        Assert.Equal([252, 252, 252, 252, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], planes.Y.Row(2).ToArray());
    }

    // The header's s16 counts the bytes before the lines; a line count of 0 is the picture's height.
    [Fact]
    public void AnimationHeaderGivesWhereTheLinesStart()
    {
        using IVideoDecoder decoder = Decoder("rle ", 2, 3, 24);
        byte[] data = [0, 0, 0, 0, 0, 10, 0, 1, 0, 0, 0, 0, 0, 0, 9, 9, 1, 1, 10, 20, 30, 0xFF, 1, 1, 40, 50, 60, 0xFF, 0];
        using YuvVideoFrame frame = Frame(decoder, data);
        var planes = (YuvRaster<byte>)frame.Raster;
        Assert.Equal([0, 20, 50], Enumerable.Range(0, 3).Select(y => (int)planes.Y.Row(y)[0]));
    }

    [Fact]
    public void PlanarRgbRowsAreUnpacked()
    {
        // 2x1 at 32 bits: four one-row planes, each a literal of two bytes.
        byte[] data = [0, 3, 0, 3, 0, 3, 0, 3, 1, 10, 11, 1, 20, 21, 1, 30, 31, 1, 40, 41];
        using IVideoDecoder decoder = Decoder("8BPS", 2, 1, 32);
        using YuvVideoFrame frame = Frame(decoder, data);
        var planes = (YuvRaster<byte>)frame.Raster;
        Assert.Equal([20, 21], planes.Y.Row(0).ToArray());
        Assert.Equal([30, 31], planes.U!.Row(0).ToArray());
        Assert.Equal([10, 11], planes.V!.Row(0).ToArray());
        Assert.Equal([40, 41], planes.A!.Row(0).ToArray());
        using EncodedPacket cut = Packet(data[..^2]);
        Assert.Throws<CorruptDataException>(() => decoder.Send(cut));
    }

    [Fact]
    public void IntelRawKeepsItsPlanes()
    {
        // 6x4: 24 Y values, then two V and two U values.
        byte[] data = [.. Enumerable.Range(0, 24).Select(i => (byte)i), 200, 201, 100, 101];
        using IVideoDecoder decoder = Decoder("YVU9", 6, 4, 24);
        using YuvVideoFrame frame = Frame(decoder, data);
        var planes = (YuvRaster<byte>)frame.Raster;
        Assert.Equal(ChromaFormat.Yuv410, planes.ChromaFormat);
        Assert.Equal([6, 7, 8, 9, 10, 11], planes.Y.Row(1).ToArray());
        Assert.Equal([100, 101], planes.U!.Row(0).ToArray());
        Assert.Equal([200, 201], planes.V!.Row(0).ToArray());
        using EncodedPacket cut = Packet(data[..^1]);
        Assert.Throws<CorruptDataException>(() => decoder.Send(cut));
    }

    [Fact]
    public void APngOfAnotherSizeIsRefused()
    {
        (VideoTrackInfo track, byte[][] packets) = Packets("png-24");
        using IVideoDecoder decoder = VideoCodecs.QuickTime.CreateDecoder(track with { Width = 65 }, null, MediaContext.Default);
        using EncodedPacket packet = Packet(packets[0]);
        Assert.Throws<CorruptDataException>(() => decoder.Send(packet));
    }

    // Literal and repeat runs are written a line at a time: they must stop at both edges of the picture.
    [Fact]
    public void AnimationRunsAreClippedToThePicture()
    {
        using IVideoDecoder decoder = Decoder("rle ", 5, 2, 32);

        // Line 0: seven literal pixels on a line of five. Line 1: three pixels from x = -1, then two from x = 6.
        byte[] literal = [.. Enumerable.Range(1, 7).SelectMany(i => new[] { (byte)(100 + i), (byte)(10 + i), (byte)(20 + i), (byte)(30 + i) })];
        byte[] first = [0, 0, 0, 0, 0, 0, 1, 7, .. literal, 0xFF, 1, 0, 0, 0xFD, 200, 1, 2, 3, 0, 5, 0xFE, 201, 4, 5, 6, 0xFF];
        using (YuvVideoFrame frame = Frame(decoder, first))
        {
            var planes = (YuvRaster<byte>)frame.Raster;
            Assert.Equal([21, 22, 23, 24, 25], planes.Y.Row(0).ToArray());
            Assert.Equal([31, 32, 33, 34, 35], planes.U!.Row(0).ToArray());
            Assert.Equal([11, 12, 13, 14, 15], planes.V!.Row(0).ToArray());
            Assert.Equal([101, 102, 103, 104, 105], planes.A!.Row(0).ToArray());
            Assert.Equal([2, 2, 0, 0, 0], planes.Y.Row(1).ToArray());
            Assert.Equal([200, 200, 0, 0, 0], planes.A!.Row(1).ToArray());
        }

        // Data that ends inside a literal run keeps the pixels it holds.
        using YuvVideoFrame cut = Frame(decoder, [0, 0, 0, 0, 0, 0, 1, 3, 1, 2, 3, 4, 5, 6, 7, 8, 9]);
        Assert.Equal([3, 7, 23, 24, 25], ((YuvRaster<byte>)cut.Raster).Y.Row(0).ToArray());
    }

    // What a frame allocates beyond the frame handed out: nothing, but for PNG's reader and inflater.
    [Theory]
    [InlineData("rle-24", 0)]
    [InlineData("rle-32", 0)]
    [InlineData("rpza", 0)]
    [InlineData("smc", 0)]
    [InlineData("cvid", 0)]
    [InlineData("raw-32", 0)]
    [InlineData("yuv2", 0)]
    [InlineData("png-24", 4096)]
    [InlineData("png-8", 13 * 1024)]
    public void DecodingAllocatesNothingBeyondTheFrame(string clip, int budget)
    {
        (VideoTrackInfo track, byte[][] packets) = Packets(clip);
        using IVideoDecoder decoder = VideoCodecs.QuickTime.CreateDecoder(track, null, MediaContext.Default);
        long beyond = long.MaxValue;
        for (int run = 0; run < 4; run++)
        {
            foreach (byte[] data in packets)
            {
                using EncodedPacket packet = Packet(data);
                long start = GC.GetAllocatedBytesForCurrentThread();
                decoder.Send(packet);
                Assert.True(decoder.TryReceive(out YuvVideoFrame? frame));
                long used = GC.GetAllocatedBytesForCurrentThread() - start;
                YuvRaster planes = frame.Raster;
                (ChromaFormat chroma, var color, bool alpha) = (planes.ChromaFormat, planes.Color, planes.HasAlpha);
                frame.Dispose();
                start = GC.GetAllocatedBytesForCurrentThread();
                new YuvVideoFrame(YuvRaster.Create(track.Width, track.Height, chroma, color, alpha, EgamiContext.Default), packet.Timestamp).Dispose();
                long frameOnly = GC.GetAllocatedBytesForCurrentThread() - start;
                if (run > 1)
                {
                    beyond = Math.Min(beyond, used - frameOnly);
                }
            }
        }

        Assert.True(beyond <= budget, $"{clip}: {beyond} bytes a frame beyond the frame");
    }

    // A decoder for a sample description made here: its FourCC and depth.
    private static IVideoDecoder Decoder(string type, int width, int height, int depth)
    {
        byte[] entry = new byte[86];
        entry[3] = 86;
        System.Text.Encoding.Latin1.GetBytes(type, entry.AsSpan(4));
        BinaryPrimitives.WriteInt16BigEndian(entry.AsSpan(82), (short)depth);
        BinaryPrimitives.WriteInt16BigEndian(entry.AsSpan(84), -1);
        VideoTrackInfo track = new()
        {
            Number = 1,
            Kind = TrackKind.Video,
            CodecId = CodecIds.QuickTimeVideo,
            TimeBase = new Rational(1, 10),
            Width = width,
            Height = height,
            CodecPrivate = entry,
        };
        return VideoCodecs.QuickTime.CreateDecoder(track, null, MediaContext.Default);
    }

    private static YuvVideoFrame Frame(IVideoDecoder decoder, byte[] data)
    {
        using EncodedPacket packet = Packet(data);
        decoder.Send(packet);
        Assert.True(decoder.TryReceive(out YuvVideoFrame? frame));
        return frame;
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
