using Egami.Formats.Extended.Pict;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>MacPaint and QuickTime image files as Egami formats: detected, probed and loaded through the context.</summary>
public class MacFormatRegistrationTests
{
    private static readonly EgamiContext Context = EgamiContext.Default.WithExtendedFormats();

    [Fact]
    public void A_MacPaint_document_is_detected_probed_and_loaded()
    {
        byte[] file = StreamDecodingTests.MacPaint();

        RasterInfo info = Raster.Probe(file, Context);
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(file, Context);

        Assert.Equal("MacPaint", info.Format.Name);
        Assert.Equal((576, 720), (info.Width, info.Height));
        Assert.Equal((576, 720), (raster.Width, raster.Height));
        Assert.Equal(new Rgba8(0, 0, 0, 255), raster.Row(0)[0]);
    }

    [Fact]
    public void A_QuickTime_image_file_is_detected_probed_and_loaded_with_its_profile()
    {
        byte[] file = StreamDecodingTests.QuickTimeFile("plain");

        RasterInfo info = Raster.Probe(file, Context);
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(file, Context);

        Assert.Equal("QTIF", info.Format.Name);
        Assert.Equal((2, 1), (raster.Width, raster.Height));
        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.Row(0)[0]);
        Assert.Equal(new byte[] { 1, 2, 3 }, raster.Metadata.IccProfile.ToArray());
    }

    [Fact]
    public void The_two_formats_register_alone()
    {
        EgamiContext context = new EgamiContext().WithMacPaint().WithQuickTimeImage();

        Assert.Equal(["MacPaint", "QTIF"], context.Formats.Select(f => f.Name).TakeLast(2));
        Assert.Throws<ArgumentNullException>(() => ExtendedContextExtensions.WithMacPaint(null!));
        Assert.Throws<ArgumentNullException>(() => ExtendedContextExtensions.WithQuickTimeImage(null!));
    }

    [Fact]
    public void A_QuickTime_file_without_an_image_description_is_corrupt_data()
    {
        byte[] file = StreamDecodingTests.QuickTimeFile("plain");

        Assert.Throws<CorruptDataException>(() => Raster.Load<Rgba8>(file.AsMemory(0, 20), QuickTimeImageFormat.Info));
        Assert.Throws<CorruptDataException>(() => Raster.Load<Rgba8>(new byte[40], QuickTimeImageFormat.Info));
    }
}
