using Egami.Formats.Extended.Raw;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

// Raster.EditMetadata for DNG, through the RAW reader.
public class DngEditTests
{
    private static readonly RawReaderOptions Mosaic = new() { Output = RawOutput.Mosaic };

    private static EgamiContext Context => TestImages.Context;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEditedDngKeepsItsRawImageAndMakerNote(bool converted)
    {
        byte[] file = Source();
        if (converted)
        {
            // Egami's own layout: a preview in IFD0 and the raw image in a SubIFD.
            using MemoryStream input = new(file);
            using MemoryStream output = new();
            RawFormat.ConvertToDng(input, output, null, Context);
            file = output.ToArray();
        }

        int note = file.AsSpan().IndexOf("Egami maker note"u8);
        Assert.True(note > 0);
        (byte[] edited, MetadataEditResult result) = Edit(file, m =>
        {
            m.SetCopyright("Ada");
            m.SetDescription("A test");
            m.Exif!.Set(ExifKey.DateTimeOriginal, "2021:01:02 03:04:05");
        });
        Assert.True(result.ChangedBlocks.HasFlag(MetadataBlocks.Exif | MetadataBlocks.Xmp));
        Assert.Equal(note, edited.AsSpan().IndexOf("Egami maker note"u8));

        RasterMetadata read = Raster.ReadMetadata(edited, Context);
        Assert.Equal("Ada", read.XmpData!.Rights);
        Assert.True(read.Exif!.TryGet(ExifKey.DateTimeOriginal, out ExifEntry? taken));
        Assert.Equal("2021:01:02 03:04:05", taken.AsString());
        Assert.Equal(RawFormat.Info, Raster.Probe(edited, Context).Format);
        Assert.Equal(Mosaic16(file), Mosaic16(edited));
    }

    [Fact]
    public void WithoutTheExtendedFormatsADngIsEditedAsTiff()
    {
        byte[] file = Source();
        (byte[] edited, _) = Edit(file, m => m.SetCopyright("Ada"), EgamiContext.Default);
        Assert.Equal("Ada", Raster.ReadMetadata(edited, Context).XmpData!.Rights);
        Assert.Equal(Mosaic16(file), Mosaic16(edited));
    }

    private static byte[] Source()
    {
        DngFile dng = new DngFile
        {
            Width = 64,
            Height = 48,
            Bits = 16,
            Black = [512],
            White = 16383,
            Neutral = [0.5, 1, 0.7],
        }.Fill((x, y, _) => 600 + (x * 50) + (y * 30) + ((x & 1) * 300));
        dng.Exif.Add(TiffTag.Rational(33434, 1.0 / 125));
        dng.Exif.Add(TiffTag.Undefined(37500, "Egami maker note"u8.ToArray()));
        return dng.Build();
    }

    private static (byte[] Output, MetadataEditResult Result) Edit(byte[] source, Action<RasterMetadata> edit, EgamiContext? context = null)
    {
        using MemoryStream destination = new();
        MetadataEditResult result = Raster.EditMetadata(new MemoryStream(source), destination, edit, context: context ?? Context);
        return (destination.ToArray(), result);
    }

    private static ushort[] Mosaic16(byte[] file)
    {
        using Raster<Gray16> raster = Raster.Load<Gray16>(file, Context, Mosaic);
        List<ushort> samples = [];
        for (int y = 0; y < raster.Height; y++)
        {
            foreach (Gray16 pixel in raster.Row(y))
            {
                samples.Add(pixel.L);
            }
        }

        return [.. samples];
    }
}
