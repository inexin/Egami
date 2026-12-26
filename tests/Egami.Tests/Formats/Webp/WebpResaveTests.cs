using System.Buffers.Binary;

using Egami.Formats.Webp;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Formats.Webp;

/// <summary>What a WebP file keeps when it is loaded, saved again or edited.</summary>
public class WebpResaveTests
{
    [Fact]
    public void ALosslessAnimationStaysLosslessWhenSaved()
    {
        byte[] file = Animation(32, 16, new WebpWriterOptions { Lossless = true });
        using (Raster loaded = Raster.Load(file))
        {
            Assert.True(Assert.IsType<WebpDetails>(loaded.Metadata.FormatDetails).Lossless);
        }

        using Raster<Rgba8> source = Raster.Load<Rgba8>(file);
        using Raster<Rgba8> again = Raster.Load<Rgba8>(Save(source, new WebpWriterOptions()));
        Assert.Equal(2, again.FrameCount);
        for (int i = 0; i < 2; i++)
        {
            for (int y = 0; y < source.Height; y++)
            {
                Assert.True(source.Frames[i].Row(y).SequenceEqual(again.Frames[i].Row(y)), $"frame {i} row {y}");
            }
        }
    }

    [Fact]
    public void ALossyAnimationIsNotCalledLossless()
    {
        byte[] file = Animation(32, 16, new WebpWriterOptions { Lossless = false });
        using Raster loaded = Raster.Load(file);
        Assert.False(Assert.IsType<WebpDetails>(loaded.Metadata.FormatDetails).Lossless);
    }

    [Fact]
    public void TheLoadedTypeHasAlphaHoweverLateTheFramesStart()
    {
        using Raster<Rgba8> source = Frames(32, 16);
        source.Metadata.IccProfile = new byte[70_000];
        byte[] file = Save(source, new WebpWriterOptions { Lossless = true });
        file[20] &= 0xEF; // The VP8X alpha flag.

        using Raster loaded = Raster.Load(file);
        Assert.IsType<Raster<Rgba8>>(loaded);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void MetadataAddedToACutFileIsReadBack(int odd)
    {
        using Raster<Rgba8> source = WebpTestImages.Make(64, 64, (x, y) => new Rgba8((byte)(x * 37 ^ y * 11), (byte)(y * 29), (byte)(x * y), 255));
        byte[] whole = Save(source, new WebpWriterOptions { Lossless = false });
        byte[] cut = whole[..(20 + (((whole.Length - 20) * 3 / 4) & ~1) + odd)];
        byte[] xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8.ToArray();

        using MemoryStream output = new();
        Raster.EditMetadata(new MemoryStream(cut), output, m => m.Xmp = xmp);

        var info = Raster.Probe(output.ToArray());
        Assert.True(info.HasMetadata);
        using Raster again = Raster.Load(output.ToArray());
        Assert.Equal(xmp, again.Metadata.Xmp.ToArray());
    }

    [Fact]
    public void MixedFramesKeepASideOfSixteenThousandThreeHundredEightyFourReadable()
    {
        Random random = new(1);
        Rgba8 Noise() => new((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), 255);
        using Raster<Rgba8> source = WebpTestImages.Make(16384, 2, (x, y) => Noise());
        Frame<Rgba8> second = source.Frames.Add(source.Frames[0]);
        for (int x = 0; x < source.Width; x++)
        {
            second.Row(0)[x] = Noise();
        }

        byte[] file = Save(source, new WebpWriterOptions { Lossless = true, MixedFrames = true, Effort = 0 });
        using Raster<Rgba8> again = Raster.Load<Rgba8>(file);
        Assert.Equal(2, again.FrameCount);
        Assert.True(source.Frames[1].Row(0).SequenceEqual(again.Frames[1].Row(0)));
    }

    [Fact]
    public void ContentCredentialsDoNotFollowNewPixels()
    {
        using Raster<Rgba8> source = Frames(8, 8);
        source.Frames.RemoveAt(1);
        byte[] plain = Save(source, new WebpWriterOptions { Lossless = true });
        byte[] extra = [.. "C2PA"u8, 4, 0, 0, 0, 1, 2, 3, 4];
        byte[] file = [.. plain, .. extra];
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), file.Length - 8);

        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(file);
        byte[] saved = Save(loaded, new WebpWriterOptions());
        Assert.True(saved.AsSpan().IndexOf("C2PA"u8) < 0);
    }

    private static Raster<Rgba8> Frames(int width, int height)
    {
        Raster<Rgba8> source = WebpTestImages.Make(width, height, (x, y) => new Rgba8((byte)(x * 37), (byte)(y * 29), (byte)(x ^ y), 255));
        Frame<Rgba8> second = source.Frames.Add(source.Frames[0]);
        second.Row(1).Fill(Rgba8.Red);
        return source;
    }

    private static byte[] Animation(int width, int height, WebpWriterOptions options)
    {
        using Raster<Rgba8> source = Frames(width, height);
        return Save(source, options);
    }

    private static byte[] Save(Raster raster, WebpWriterOptions options)
    {
        using MemoryStream output = new();
        raster.Save(output, WebpFormat.Info, options);
        return output.ToArray();
    }
}
