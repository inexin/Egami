using Egami.Formats;
using Egami.Formats.Gif;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;
using Egami.Streaming;

namespace Egami.Tests.Formats.Gif;

/// <summary>The metadata budget, and what a save keeps of loops, XMP, extensions and transparency.</summary>
public class GifLimitTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MetadataBlocksCountTogetherAgainstTheLimit(bool comments)
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(2, 2);
        GifDetails details = new();
        for (int i = 0; i < 2; i++)
        {
            if (comments)
            {
                raster.Metadata.Text.Add(new TextEntry("Comment", new string('a', 40_000)));
            }
            else
            {
                details.OtherExtensions.Add(new GifApplicationExtension("TESTDATA1.0", new byte[40_000]));
            }
        }

        raster.Metadata.FormatDetails = details;
        byte[] data = Save(raster);
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 64 << 10 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(data, context));

        Assert.Equal(nameof(SafetyLimits.MaxMetadataBytes), e.LimitName);
    }

    [Fact]
    public void OnePlayIsKeptOnALoopingGif()
    {
        using Raster<Rgba8> raster = TwoFrames();
        raster.Metadata.LoopCount = 0;
        using Raster looping = Raster.Load(Save(raster));
        looping.Metadata.LoopCount = 1;
        using MemoryStream stream = new();
        looping.Save(stream, GifFormat.Info);

        using Raster once = Raster.Load(stream.ToArray());

        Assert.Equal(1, once.Metadata.LoopCount);
    }

    [Fact]
    public void XmpWithZeroPaddingIsWrittenWithoutIt()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(2, 2);
        raster.Metadata.Xmp = (byte[])[.. "<x:xmpmeta/>"u8, .. new byte[300]];

        using Raster loaded = Raster.Load(Save(raster));

        Assert.Equal("<x:xmpmeta/>"u8.ToArray(), loaded.Metadata.Xmp.ToArray());
    }

    [Fact]
    public void XmpThatWouldEndItsBlockIsLeftOut()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(2, 2);
        raster.Metadata.Xmp = new byte[] { 1, (byte)'x', 0, (byte)'y' };
        using MemoryStream stream = new();
        raster.Save(stream, GifFormat.Info, new GifWriterOptions());

        using Raster loaded = Raster.Load(stream.ToArray());

        Assert.True(loaded.Metadata.Xmp.IsEmpty);
    }

    [Fact]
    public void AContentCredentialsBlockIsNotCopied()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(2, 2);
        GifDetails details = new();
        details.OtherExtensions.Add(new GifApplicationExtension("C2PA_GIF\u0001\0\0", new byte[8]));
        details.OtherExtensions.Add(new GifApplicationExtension("TESTDATA1.0", new byte[8]));
        raster.Metadata.FormatDetails = details;

        using Raster loaded = Raster.Load(Save(raster));

        GifApplicationExtension kept = Assert.Single(Assert.IsType<GifDetails>(loaded.Metadata.FormatDetails).OtherExtensions);
        Assert.Equal("TESTDATA1.0", kept.Identifier);
    }

    [Fact]
    public void AStreamedFixedPaletteKeepsLaterTransparency()
    {
        byte[] data = Stream(Palette.FromColors([Rgba8.Black, Rgba8.White]));

        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(data);

        Assert.Equal(0, loaded.Frames[1].Row(0)[0].A);
    }

    [Fact]
    public void AStreamedFullPaletteRefusesLaterTransparency()
    {
        Rgba8[] colors = [.. Enumerable.Range(0, 256).Select(i => new Rgba8((byte)i, (byte)i, (byte)i, 255))];

        Assert.Throws<ArgumentException>(() => Stream(Palette.FromColors(colors)));
    }

    private static byte[] Stream(Palette palette)
    {
        GifWriterOptions options = new() { OptimizeFrames = false, Palette = new PaletteOptions { FixedPalette = palette } };
        using MemoryStream stream = new();
        using (RasterEncoder<Rgba8> encoder = RasterEncoder.Create<Rgba8>(stream, GifFormat.Info, 2, 2, options))
        {
            using Raster<Rgba8> frame = Raster.Create<Rgba8>(2, 2, Rgba8.White);
            encoder.WriteFrame(frame);
            frame.Row(0)[0] = default;
            encoder.WriteFrame(frame);
            encoder.Complete();
        }

        return stream.ToArray();
    }

    private static Raster<Rgba8> TwoFrames()
    {
        Raster<Rgba8> raster = Raster.Create<Rgba8>(2, 2, Rgba8.White);
        raster.Frames.Add(raster.Frames[0]);
        return raster;
    }

    private static byte[] Save(Raster raster)
    {
        using MemoryStream stream = new();
        raster.Save(stream, GifFormat.Info);
        return stream.ToArray();
    }
}
