using System.Buffers.Binary;

using Egami.Colors;
using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>What saving does with plain writer options, and a recorded picture's frame.</summary>
public class PictSaveOptionsTests
{
    private static byte[] Save(Raster<Rgba8> raster, WriterOptions? options)
    {
        using var stream = new MemoryStream();
        raster.Save(stream, PictFormat.Info, options);
        return stream.ToArray();
    }

    private static Raster<Rgba8> Source()
    {
        Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        raster.Metadata.Resolution = new Resolution(300, 300, ResolutionUnit.PerInch);
        raster.Metadata.IccProfile = ColorProfile.Srgb.ToIcc();
        return raster;
    }

    [Fact]
    public void PlainOptionsStripMetadata()
    {
        using Raster<Rgba8> source = Source();

        byte[] saved = Save(source, new WriterOptions { StripMetadata = true });

        Assert.Equal(Save(source, new PictWriterOptions { StripMetadata = true }), saved);
        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(saved, PictFormat.Info);
        Assert.True(loaded.Metadata.IccProfile.IsEmpty);
        Assert.Equal(new Resolution(72, 72, ResolutionUnit.PerInch), loaded.Metadata.Resolution);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OmitSrgbProfileLeavesAnSrgbProfileOut(bool plain)
    {
        using Raster<Rgba8> source = Source();

        byte[] saved = Save(source, plain ? new WriterOptions { OmitSrgbProfile = true } : new PictWriterOptions { OmitSrgbProfile = true });

        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(saved, PictFormat.Info);
        Assert.True(loaded.Metadata.IccProfile.IsEmpty);
    }

    [Fact]
    public void AFrameWiderThan32767PointsIsHeldToIt()
    {
        var port = new QuickDrawPort(8, 8);
        using var recorder = PictureRecorder.OpenWithResolution(port, new Rect(0, 0, 1000, 100), 1, 1);

        byte[] picture = recorder.Close();

        Assert.Equal(7200, BinaryPrimitives.ReadInt16BigEndian(picture.AsSpan(6)));
        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16BigEndian(picture.AsSpan(8)));
    }
}
