using Egami.Colors;
using Egami.Formats;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Cli.Tests;

/// <summary>What single commands read, keep and refuse.</summary>
public sealed class CommandTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void CompareLooksAtEveryFrame()
    {
        Animation("a.gif", 0, 0);
        Animation("b.gif", 0, 255);

        ToolRun run = _tool.Run("compare", "a.gif", "b.gif", "--metric", "ae", "--diff", "d.png");

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Equal("64", run.Text.Trim());
        using Raster<Rgba8> diff = Raster.Load<Rgba8>(_tool.PathOf("d.png"));
        Assert.Equal(0, diff.GetPixel(0, 0).G);
        Assert.Contains("\"identical\": false", _tool.Run("compare", "a.gif", "b.gif", "--json").Text, StringComparison.Ordinal);
        Assert.Equal(0, _tool.Run("compare", "a.gif", "a.gif").Code);
    }

    [Fact]
    public void CompareTellsFrameCountsApart()
    {
        Animation("one.gif", 0);
        Animation("two.gif", 0, 0);

        ToolRun run = _tool.Run("compare", "one.gif", "two.gif");

        Assert.Equal(ExitCodes.Failed, run.Code);
        Assert.Contains("frames", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    public void AShortAnonymizerKeyIsRefused(int length)
    {
        File.WriteAllBytes(_tool.PathOf("short.key"), new byte[length]);
        File.WriteAllBytes(_tool.PathOf("scan.dcm"), [0]);

        ToolRun run = _tool.Run("dicom", "anonymize", "scan.dcm", "-o", "out.dcm", "--key", "short.key");

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("at least 16", run.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(_tool.PathOf("out.dcm")));
    }

    [Fact]
    public void MontageKeepsTheColorsOfAProfiledPicture()
    {
        using (Raster<Rgba8> image = Raster.Create<Rgba8>(16, 16, new Rgba8(200, 40, 40, 255)))
        {
            image.Metadata.IccProfile = ColorProfile.DisplayP3.ToIcc();
            image.Save(_tool.PathOf("p3.png"));
        }

        ToolRun run = _tool.Run("montage", "p3.png", "--tile", "16x16", "-o", "sheet.png");

        Assert.True(run.Code == 0, run.Error);
        using Raster<Rgba8> sheet = Raster.Load<Rgba8>(_tool.PathOf("sheet.png"));
        using Raster<Rgba8> expected = Raster.Load<Rgba8>(_tool.PathOf("p3.png"), options: new ReaderOptions { ConvertColorTo = ColorProfile.Srgb });
        Assert.NotEqual(new Rgba8(200, 40, 40, 255), expected.GetPixel(0, 0));
        Assert.Equal(expected.GetPixel(8, 8), sheet.GetPixel(sheet.Width / 2, sheet.Height / 2));
    }

    [Theory]
    [InlineData("bmp")]
    [InlineData("tif")]
    public void APaletteWithTransparencyStaysTransparent(string extension)
    {
        SaveIndexed("in.png", transparent: true);

        ToolRun run = _tool.Run("convert", "in.png", "-o", "out." + extension);

        Assert.True(run.Code == 0, run.Error);
        using Raster<Rgba8> image = Raster.Load<Rgba8>(_tool.PathOf("out." + extension));
        Assert.Equal(0, image.GetPixel(0, 0).A);
    }

    [Fact]
    public void StrippingAPalettePictureKeepsItsProfile()
    {
        SaveIndexed("in.png", transparent: false);

        ToolRun run = _tool.Run("convert", "in.png", "-o", "out.png", "--strip");

        Assert.True(run.Code == 0, run.Error);
        using Raster image = Raster.Load(_tool.PathOf("out.png"));
        Assert.False(image.Metadata.IccProfile.IsEmpty);
        Assert.Empty(image.Metadata.Text);
        Assert.Equal(3, File.ReadAllBytes(_tool.PathOf("out.png"))[25]);
    }

    [Fact]
    public void APalettePictureConvertsInPlace()
    {
        SaveIndexed("in.png", transparent: false);

        ToolRun run = _tool.Run("convert", "in.png", "-o", "in.png", "--in-place");

        Assert.True(run.Code == 0, run.Error);
    }

    [Fact]
    public void AnIndexPastThePaletteIsConvertedAsItReads()
    {
        // A 4x1 8-bit bitmap with two palette entries, one pixel of which names a third.
        byte[] bmp = new byte[66];
        "BM"u8.CopyTo(bmp);
        foreach ((int at, int value) in (ReadOnlySpan<(int, int)>)[(2, 66), (10, 62), (14, 40), (18, 4), (22, 1), (26, 1 | (8 << 16)), (46, 2), (58, 0x00FFFFFF)])
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(at), value);
        }

        bmp[64] = 200;
        File.WriteAllBytes(_tool.PathOf("in.bmp"), bmp);

        ToolRun run = _tool.Run("convert", "in.bmp", "-o", "out.png");

        Assert.True(run.Code == 0, run.Error);
        Assert.True(File.Exists(_tool.PathOf("out.png")));
    }

    [Fact]
    public void CopyingAnXmpPacketThatIsNotWellFormedKeepsIt()
    {
        byte[] packet = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><unclosed>"u8.ToArray();
        using (Raster<Rgba8> image = Raster.Create<Rgba8>(8, 8))
        {
            image.Save(_tool.PathOf("target.jpg"));
            image.Metadata.Xmp = packet;
            image.Save(_tool.PathOf("donor.jpg"));
        }

        ToolRun run = _tool.Run("metadata", "copy", "target.jpg", "--from", "donor.jpg", "--only", "xmp", "--in-place");

        Assert.True(run.Code == 0, run.Error);
        Assert.Equal(packet, Raster.ReadMetadata(_tool.PathOf("target.jpg")).Xmp.ToArray());
    }

    [Theory]
    [InlineData("dds")]
    [InlineData("ktx2")]
    public void AMetadataEditDoesNotCompressBlocksAgain(string extension)
    {
        _tool.Copy("pngsuite/basn6a08.png", "a.png");
        ToolRun made = _tool.Run("convert", "a.png", "-o", "t." + extension, "--set", extension + ".format=bc1");
        Assert.True(made.Code == 0, made.Error);
        byte[] before = File.ReadAllBytes(_tool.PathOf("t." + extension));

        ToolRun run = _tool.Run("metadata", "strip", "t." + extension, "--in-place");

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf("t." + extension)));
        Assert.Equal(0, _tool.Run("metadata", "strip", "t." + extension, "--in-place", "--reencode").Code);
    }

    [Fact]
    public void TextFromSeveralDocumentsGoesIntoAFolder()
    {
        _tool.Copy("djvu/text-bundled.djvu", "a.djvu");
        _tool.Copy("djvu/text-bundled.djvu", "b.djvu");

        ToolRun run = _tool.Run("ocr", "a.djvu", "b.djvu", "-o", "text/");

        Assert.True(run.Code == 0, run.Error);
        Assert.True(File.Exists(_tool.PathOf("text/a.txt")));
        Assert.True(File.Exists(_tool.PathOf("text/b.txt")));
    }

    [Theory]
    [InlineData("book.djvu")]
    [InlineData("{name}.{ext}")]
    public void TextDoesNotReplaceItsSource(string output)
    {
        _tool.Copy("djvu/text-bundled.djvu", "book.djvu");
        byte[] before = File.ReadAllBytes(_tool.PathOf("book.djvu"));

        ToolRun run = _tool.Run("ocr", "book.djvu", "-o", output);

        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Equal(before, File.ReadAllBytes(_tool.PathOf("book.djvu")));
    }

    [Fact]
    public void ATracedPictureIsUpright()
    {
        _tool.Copy("metadata/synthetic/phone-orientation6.jpg", "turned.jpg");
        RasterInfo stored = Raster.Probe(_tool.PathOf("turned.jpg"));

        ToolRun run = _tool.Run("trace", "turned.jpg", "-o", "t.svg", "--preview-png", "p.png");

        Assert.True(run.Code == 0, run.Error);
        RasterInfo preview = Raster.Probe(_tool.PathOf("p.png"));
        Assert.Equal((stored.Height, stored.Width), (preview.Width, preview.Height));
    }

    [Fact]
    public void GeoNumbersThatAreNotNumbersAreNullInJson()
    {
        using (Raster<Gray8> image = Raster.Create<Gray8>(4, 4))
        {
            GeoReference geo = new();
            geo.TiePoints.Add(new GeoTiePoint(0, 0, 0, 500000, 6650000, double.NaN));
            geo.TiePoints.Add(new GeoTiePoint(4, 4, 0, 500004, 6649996, 0));
            image.Metadata.GeoReference = geo;
            image.Save(_tool.PathOf("n.tif"));
        }

        ToolRun run = _tool.Run("info", "n.tif", "--json");

        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("\"z\": null", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void LayersKeepTheDocumentsProfile()
    {
        _tool.Copy("psd/layered-clip.psd", "l.psd");
        using (Raster<Rgba8> donor = Raster.Create<Rgba8>(1, 1))
        {
            donor.Metadata.IccProfile = ColorProfile.DisplayP3.ToIcc();
            donor.Save(_tool.PathOf("p3.png"));
        }

        ToolRun tagged = _tool.Run("metadata", "copy", "l.psd", "--from", "p3.png", "--only", "icc", "--in-place");
        Assert.True(tagged.Code == 0, tagged.Error);

        ToolRun run = _tool.Run("layers", "l.psd", "out");

        Assert.True(run.Code == 0, run.Error);
        string[] layers = Directory.GetFiles(_tool.PathOf("out"), "*.png").Where(f => !f.EndsWith("-mask.png", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(layers);
        Assert.All(layers, f => Assert.False(Raster.ReadMetadata(f).IccProfile.IsEmpty));
    }

    // Two entries, the first at the top-left corner, with a profile and a title.
    private void SaveIndexed(string name, bool transparent)
    {
        using Raster<Rgba8> image = Raster.Create<Rgba8>(8, 8, new Rgba8(10, 200, 30, 255));
        for (int i = 0; i < 16; i++)
        {
            image.SetPixel(i % 4, i / 4, new Rgba8(200, 40, 40, transparent ? (byte)0 : (byte)255));
        }

        using IndexedImage indexed = image.ToIndexed();
        indexed.Metadata.IccProfile = ColorProfile.DisplayP3.ToIcc();
        indexed.Metadata.Text.Add(new TextEntry("Title", "t"));
        indexed.Save(_tool.PathOf(name));
    }

    // Frames of 8x8 pixels, each one gray level.
    private void Animation(string name, params byte[] levels)
    {
        using Raster<Rgba8> image = Raster.Create<Rgba8>(8, 8, new Rgba8(levels[0], levels[0], levels[0], 255));
        foreach (byte level in levels.AsSpan(1))
        {
            using Raster<Rgba8> frame = Raster.Create<Rgba8>(8, 8, new Rgba8(level, level, level, 255));
            image.Frames.Add(frame.Frames[0]);
        }

        image.Save(_tool.PathOf(name));
    }
}
