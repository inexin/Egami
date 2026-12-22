using Egami.Pixels;
using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.Tests.Codecs;

/// <summary>QuickTime Animation and PNG, written and read back.</summary>
public class QuickTimeEncoderTests
{
    public static TheoryData<bool, int, int, int> Shapes
    {
        get
        {
            TheoryData<bool, int, int, int> data = [];
            foreach (bool png in (bool[])[false, true])
            {
                foreach (int depth in (int[])[24, 32, 40])
                {
                    foreach ((int width, int height) in ((int, int)[])[(64, 48), (61, 31), (1, 1), (640, 3)])
                    {
                        data.Add(png, depth, width, height);
                    }
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void FramesComeBackAsWritten(bool png, int depth, int width, int height)
    {
        VideoCodec codec = png ? VideoCodecs.QuickTimePng : VideoCodecs.QuickTimeAnimation;
        Rgba8[][] pictures = Pictures(depth, width, height);
        using MemoryStream file = new();
        using (VideoWriter writer = VideoWriter.Create(file, "mov", new VideoWriterOptions { Codec = codec, KeyframeInterval = 5 }, leaveOpen: true))
        {
            foreach (Rgba8[] picture in pictures)
            {
                Write(writer, depth, width, height, picture);
            }

            writer.Finish();
        }

        file.Position = 0;
        using VideoReader reader = VideoReader.Open(file, leaveOpen: true);
        int i = 0;
        foreach (YuvVideoFrame frame in reader.ReadFrames())
        {
            using (frame)
            {
                using Raster<Rgba8> raster = frame.ToRaster<Rgba8>();
                Assert.Equal(pictures[i++], Read(raster));
            }
        }

        Assert.Equal(pictures.Length, i);
        Assert.True(codec.CanDecode(reader.Info.VideoTrack!));
    }

    // Decoded frames arrive as planes, not pixels; G, B, R and alpha planes come through exactly.
    // Wide gray lines that change far apart take several skip codes, at the start of a line and inside it.
    [Fact]
    public void LongGraySkipsComeBack()
    {
        const int Width = 3000;
        Rgba8[] first = [.. Enumerable.Range(0, Width).Select(x => new Rgba8((byte)x, (byte)x, (byte)x, 255))];
        Rgba8[] last = [.. first];
        last[Width - 1] = new Rgba8(7, 7, 7, 255);
        Rgba8[] both = [.. last];
        both[0] = new Rgba8(9, 9, 9, 255);
        both[Width - 1] = new Rgba8(11, 11, 11, 255);

        Rgba8[][] pictures = [first, last, both];
        using MemoryStream file = new();
        using (VideoWriter writer = VideoWriter.Create(file, "mov", new VideoWriterOptions { Codec = VideoCodecs.QuickTimeAnimation }, leaveOpen: true))
        {
            foreach (Rgba8[] picture in pictures)
            {
                Write(writer, 40, Width, 1, picture);
            }

            writer.Finish();
        }

        file.Position = 0;
        using VideoReader reader = VideoReader.Open(file, leaveOpen: true);
        int i = 0;
        foreach (YuvVideoFrame frame in reader.ReadFrames())
        {
            using (frame)
            {
                using Raster<Rgba8> raster = frame.ToRaster<Rgba8>();
                Assert.Equal(pictures[i++], Read(raster));
            }
        }

        Assert.Equal(3, i);
    }

    [Theory]
    [InlineData("rle-32", "mov")]
    [InlineData("rpza", "mov")]
    [InlineData("cvid", "mkv")]
    public void DecodedFramesAreWrittenExactly(string clip, string container)
    {
        string path = Corpus.PathOf(Path.Combine("quicktime", clip + ".mov"));
        using MemoryStream file = new();
        List<Rgba8[]> pictures = [];
        using (VideoReader source = VideoReader.Open(path))
        using (VideoWriter writer = VideoWriter.Create(file, container, new VideoWriterOptions { Codec = VideoCodecs.QuickTimeAnimation }, leaveOpen: true))
        {
            foreach (YuvVideoFrame frame in source.ReadFrames())
            {
                using (frame)
                {
                    using Raster<Rgba8> raster = frame.ToRaster<Rgba8>();
                    pictures.Add(Read(raster));
                    writer.WriteFrame(frame);
                }
            }

            writer.Finish();
        }

        file.Position = 0;
        using VideoReader reader = VideoReader.Open(file, leaveOpen: true);
        List<Rgba8[]> written = [];
        foreach (YuvVideoFrame frame in reader.ReadFrames())
        {
            using (frame)
            {
                using Raster<Rgba8> raster = frame.ToRaster<Rgba8>();
                written.Add(Read(raster));
            }
        }

        Assert.Equal(pictures, written);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(40)]
    public void AnimationWritesWhatChanged(int depth)
    {
        using IVideoEncoder encoder = VideoCodecs.QuickTimeAnimation.CreateEncoder(
            new VideoEncoderOptions { Width = 320, Height = 100, KeyframeInterval = 3 }, MediaContext.Default);
        Rgba8[] picture = Pictures(depth, 320, 100)[0];
        List<(int Length, bool Key)> packets = [];
        for (int i = 0; i < 5; i++)
        {
            if (i == 2)
            {
                picture = [.. picture];
                picture[(50 * 320) + 300] = picture[(50 * 320) + 300] with { R = 7, G = 7, B = 7 };
            }

            using Raster<Rgba8> raster = Picture(picture, 320, 100);
            using VideoFrame<Rgb8> color = new(raster.As<Rgb8>(), new MediaTime(i, encoder.Track.TimeBase), default, null);
            using VideoFrame<Gray8> level = new(raster.As<Gray8>(), new MediaTime(i, encoder.Track.TimeBase), default, null);
            encoder.Send(depth == 40 ? level : color);
            Assert.True(encoder.TryReceive(out EncodedPacket? packet));
            using (packet)
            {
                packets.Add((packet.Data.Length, packet.IsKeyframe));
            }
        }

        Assert.Equal([true, false, false, true, false], packets.Select(p => p.Key));
        Assert.Equal(6, packets[1].Length);                 // nothing changed: the size and an empty header
        Assert.InRange(packets[2].Length, 7, 32);           // one line, one unit
        Assert.InRange(packets[4].Length, 6, 6);
        Assert.Equal(depth, encoder.Track.CodecPrivate.Span[83]);
    }

    [Fact]
    public void RegisteringAnEncoderKeepsTheDecoder()
    {
        MediaContext context = MediaContext.Default.WithCodec(VideoCodecs.QuickTimeAnimation);
        Assert.Contains(VideoCodecs.QuickTime, context.Codecs);
        Assert.Same(VideoCodecs.QuickTimeAnimation, context.Codecs[0]);
    }

    [Fact]
    public void TheWriterRefusesTooLargeAPicture() => Assert.Throws<ArgumentOutOfRangeException>(
        () => VideoCodecs.QuickTimeAnimation.CreateEncoder(new VideoEncoderOptions { Width = 65_536, Height = 1 }, MediaContext.Default));

    private static void Write(VideoWriter writer, int depth, int width, int height, Rgba8[] picture)
    {
        using Raster<Rgba8> raster = Picture(picture, width, height);
        if (depth == 32)
        {
            writer.WriteFrame(raster);
        }
        else if (depth == 24)
        {
            using Raster<Rgb8> rgb = raster.As<Rgb8>();
            writer.WriteFrame(rgb);
        }
        else
        {
            using Raster<Gray8> gray = raster.As<Gray8>();
            writer.WriteFrame(gray);
        }
    }

    private static Raster<Rgba8> Picture(Rgba8[] pixels, int width, int height)
    {
        Raster<Rgba8> raster = Raster.Create<Rgba8>(width, height);
        for (int y = 0; y < height; y++)
        {
            pixels.AsSpan(y * width, width).CopyTo(raster.Row(y));
        }

        return raster;
    }

    private static Rgba8[] Read(Raster<Rgba8> raster)
    {
        Rgba8[] pixels = new Rgba8[raster.Width * raster.Height];
        for (int y = 0; y < raster.Height; y++)
        {
            raster.Row(y).CopyTo(pixels.AsSpan(y * raster.Width));
        }

        return pixels;
    }

    // Twelve pictures: flat areas, noise, a moving box, long unchanged stretches and one repeat of the frame before.
    private static Rgba8[][] Pictures(int depth, int width, int height)
    {
        Random random = new(depth + width);
        Rgba8[] current = new Rgba8[width * height];
        Rgba8 Color()
        {
            byte r = (byte)random.Next(256);
            return depth == 40 ? new Rgba8(r, r, r, 255) : new Rgba8(r, (byte)random.Next(256), (byte)random.Next(256), depth == 32 ? (byte)random.Next(256) : (byte)255);
        }

        for (int i = 0; i < current.Length; i++)
        {
            current[i] = i / width < height / 3 ? Color() : new Rgba8(40, 40, 40, 255);
        }

        List<Rgba8[]> pictures = [];
        for (int n = 0; n < 12; n++)
        {
            pictures.Add([.. current]);
            if (n == 3)
            {
                continue;
            }

            // Scattered single pixels and a few runs, some past the skip and run limits.
            for (int k = 0; k < 8; k++)
            {
                int at = random.Next(current.Length);
                int length = random.Next(4) == 0 ? random.Next(600) : random.Next(1, 6);
                Rgba8 color = Color();
                bool noise = random.Next(2) == 0;
                for (int i = at; i < Math.Min(at + length, current.Length); i++)
                {
                    current[i] = noise ? Color() : color;
                }
            }
        }

        return [.. pictures];
    }
}
