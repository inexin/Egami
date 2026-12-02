using System.Buffers.Binary;

using Egami.Formats.Tiff;
using Egami.Pixels;

namespace Egami.Tests.Formats.Tiff;

/// <summary>
/// Writing TIFF compression 50002: every strip or tile a bare JPEG XL codestream, lossless (every sample back as it was) unless
/// TiffWriterOptions.JxlDistance asks for lossy units.
/// </summary>
public class TiffJxlWriterTests
{
    public static TheoryData<string, int> Lossless()
    {
        TheoryData<string, int> data = [];
        foreach (string type in (string[])["Gray8", "Gray16", "GrayAlpha8", "GrayAlpha16", "GrayF32", "Rgb8", "Rgba8", "Rgb16", "Rgba16", "RgbF32", "RgbaF32"])
        {
            data.Add(type, 0);
            data.Add(type, 32);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Lossless))]
    public void LosslessUnitsRoundTripExactly(string type, int tile)
    {
        (Func<Raster> make, PixelLayoutInfo layout) = TiffWriterTests.Types[type];
        using Raster source = make();
        byte[] file = Save(source, new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = tile, JxlEffort = 3 });
        using Raster back = Raster.Load(file);
        Assert.Equal(layout, back.Layout);
        TiffDetails details = (TiffDetails)back.Metadata.FormatDetails!;
        Assert.Equal(TiffCompression.JpegXl, details.Compression);
        Assert.Equal(tile == 0 ? null : tile, details.TileWidth);
        Assert.Equal(TiffReference.Bytes(source), TiffReference.Bytes(back));
    }

    /// <summary>Each unit is a codestream (FF 0A), not the ISOBMFF container.</summary>
    [Fact]
    public void UnitsAreBareCodestreams()
    {
        using Raster<Rgb8> source = TiffWriterTests.Pattern<Rgb8>(100, 70);
        byte[] file = Save(source, new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = 32, JxlEffort = 2 });
        List<(uint Offset, uint Count)> units = Units(file);
        Assert.Equal(4 * 3, units.Count);
        foreach ((uint offset, uint count) in units)
        {
            Assert.True(count > 2);
            Assert.Equal((byte)0xFF, file[offset]);
            Assert.Equal((byte)0x0A, file[offset + 1]);
        }
    }

    /// <summary>
    /// Opaque alpha stays in every unit, lossless and lossy: GDAL's reader refuses a codestream whose channels are not the
    /// page's.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(2f)]
    public void OpaqueAlphaStaysInEveryUnit(float? distance)
    {
        using Raster<Rgba8> source = TiffWriterTests.Pattern<Rgba8>(64, 32);
        for (int y = 0; y < source.Height; y++)
        {
            Span<Rgba8> row = source.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x].A = x < 32 ? (byte)255 : (byte)(x * 4);
            }
        }

        byte[] file = Save(source, new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = 32, JxlDistance = distance, JxlEffort = 3 });
        foreach ((uint offset, uint count) in Units(file))
        {
            using Raster unit = Raster.Load(file.AsSpan((int)offset, (int)count).ToArray());
            Assert.True(unit.Layout.HasAlpha);
        }
    }

    /// <summary>Strips hold about 1 MB of rows, so a larger page has several, each a codestream of its own.</summary>
    [Fact]
    public void SeveralStripsRoundTrip()
    {
        using Raster<Gray8> source = TiffWriterTests.Pattern<Gray8>(1500, 1000);
        byte[] file = Save(source, new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = 0, JxlEffort = 1 });
        using Raster<Gray8> back = Raster.Load<Gray8>(file);
        Assert.Equal(699, ((TiffDetails)back.Metadata.FormatDetails!).RowsPerStrip);
        Assert.Equal(2, Units(file).Count);
        Assert.Equal(TiffReference.Bytes(source), TiffReference.Bytes(back));
    }

    [Fact]
    public void ParallelCompressionWritesTheSameFile()
    {
        using Raster<Rgba16> source = TiffWriterTests.Pattern<Rgba16>(150, 90);
        TiffWriterOptions options = new() { Compression = TiffCompression.JpegXl, TileSize = 32, JxlEffort = 4 };
        byte[] serial = Save(source, options);
        byte[] parallel = Save(source, new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = 32, JxlEffort = 4, ParallelCompression = true });
        Assert.Equal(serial, parallel);
    }

    [Fact]
    public void PagesRoundTrip()
    {
        using Raster<Rgb8> first = TiffWriterTests.Pattern<Rgb8>(40, 30);
        using Raster<Gray16> second = TiffWriterTests.Pattern<Gray16>(20, 50);
        using MemoryStream file = new();
        Raster.SaveAll([first, second], file, TiffFormat.Info, new TiffWriterOptions { Compression = TiffCompression.JpegXl, JxlEffort = 2 });
        using RasterList pages = Raster.LoadAll(file.ToArray());
        Assert.Equal(2, pages.Count);
        Assert.Equal(TiffReference.Bytes(first), TiffReference.Bytes(pages[0]));
        Assert.Equal(TiffReference.Bytes(second), TiffReference.Bytes(pages[1]));
        Assert.All(pages, p => Assert.Equal(TiffCompression.JpegXl, ((TiffDetails)p.Metadata.FormatDetails!).Compression));
    }

    /// <summary>A big-endian source keeps its byte order; the codestreams hold sample values, which need no swapping.</summary>
    [Fact]
    public void BigEndianFilesKeepTheSamples()
    {
        using Raster loaded = Raster.Load(TiffCorpus.Main.Read("rgb16-zip-pred-be.tif"));
        byte[] file = Save(loaded, new TiffWriterOptions { Compression = TiffCompression.JpegXl, JxlEffort = 2 });
        using Raster back = Raster.Load(file);
        Assert.Equal(TiffByteOrder.BigEndian, ((TiffDetails)back.Metadata.FormatDetails!).ByteOrder);
        Assert.Equal(TiffReference.Bytes(loaded), TiffReference.Bytes(back));
    }

    /// <summary>Half floats are written as single floats, every value kept; premultiplied pixels as straight RGBA.</summary>
    [Fact]
    public void HalfFloatsAndPremultipliedPixelsGoStraight()
    {
        using Raster<RgbaF16> half = TiffWriterTests.Pattern<RgbaF16>();
        using Raster<RgbaF32> back = Raster.Load<RgbaF32>(Save(half, new TiffWriterOptions { Compression = TiffCompression.JpegXl, JxlEffort = 2 }));
        Assert.Equal(32, ((TiffDetails)back.Metadata.FormatDetails!).BitsPerSample);
        using Raster<RgbaF32> wide = half.As<RgbaF32>();
        Assert.Equal(TiffReference.Bytes(wide), TiffReference.Bytes(back));

        using Raster<Rgba8> straight = TiffWriterTests.Pattern<Rgba8>();
        using Raster<PremulRgba8> premultiplied = straight.As<PremulRgba8>();
        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(Save(premultiplied, new TiffWriterOptions { Compression = TiffCompression.JpegXl, AssociatedAlpha = true }));
        TiffDetails details = (TiffDetails)loaded.Metadata.FormatDetails!;
        Assert.Equal([TiffExtraSample.Unassociated], details.ExtraSamples);
        using Raster<Rgba8> expected = premultiplied.As<Rgba8>();
        Assert.Equal(TiffReference.Bytes(expected), TiffReference.Bytes(loaded));
    }

    [Fact]
    public void LossyUnitsWriteCloseToTheSource()
    {
        using Raster<Rgb8> source = Raster.Load<Rgb8>(TiffCorpus.Main.Read("rgb8.tif"));
        byte[] lossless = Save(source, new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = 64 });
        byte[] lossy = Save(source, new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = 64, JxlDistance = 1 });
        byte[] smaller = Save(source, new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = 64, JxlDistance = 4 });
        using Raster<Rgb8> back = Raster.Load<Rgb8>(lossy);
        using Raster<Rgb8> worse = Raster.Load<Rgb8>(smaller);
        double psnr = Raster.Compare(source, back).Overall.Psnr;
        Assert.True(psnr > 30, $"PSNR {psnr:F1} dB");
        Assert.True(Raster.Compare(source, worse).Overall.Psnr > 25);
        Assert.True(lossy.Length < lossless.Length && smaller.Length < lossy.Length, $"{lossless.Length}, {lossy.Length}, {smaller.Length} bytes");
    }

    [Fact]
    public void LossyWideAndAlphaUnitsWriteCloseToTheSource()
    {
        using Raster<Rgb8> photo = Raster.Load<Rgb8>(TiffCorpus.Main.Read("rgb8.tif"));
        using Raster<Rgba16> source = photo.As<Rgba16>();
        for (int y = 0; y < source.Height; y++)
        {
            Span<Rgba16> row = source.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x].A = (ushort)(x * 65535 / row.Length);
            }
        }

        using Raster<Rgba16> back = Raster.Load<Rgba16>(Save(source, new TiffWriterOptions { Compression = TiffCompression.JpegXl, JxlDistance = 1 }));
        using Raster<Rgba8> a = source.As<Rgba8>();
        using Raster<Rgba8> b = back.As<Rgba8>();
        double psnr = Raster.Compare(a, b).Overall.Psnr;
        Assert.True(psnr > 32, $"PSNR {psnr:F1} dB");
        for (int y = 0; y < source.Height; y++)
        {
            // Alpha stays exact at the default alpha distance.
            Span<Rgba16> s = source.Row(y), r = back.Row(y);
            for (int x = 0; x < s.Length; x++)
            {
                Assert.Equal(s[x].A, r[x].A);
            }
        }
    }

    [Fact]
    public void OptionsAreChecked()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffWriterOptions { JxlDistance = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffWriterOptions { JxlDistance = 0.09f });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffWriterOptions { JxlDistance = 25.5f });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffWriterOptions { JxlDistance = float.NaN });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffWriterOptions { JxlEffort = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffWriterOptions { JxlEffort = 11 });
        TiffWriterOptions options = new() { JxlDistance = 0.1f, JxlEffort = 10 };
        Assert.Equal((0.1f, 10), (options.JxlDistance, options.JxlEffort));
        Assert.Equal((null, 5), (TiffWriterOptions.Default.JxlDistance, TiffWriterOptions.Default.JxlEffort));
    }

    /// <summary>CMYK is refused when JPEG XL is asked for, as for WebP.</summary>
    [Fact]
    public void CmykIsRefused()
    {
        using Raster<Cmyk8> source = TiffWriterTests.Pattern<Cmyk8>();
        Assert.Throws<ArgumentException>(() => Save(source, new TiffWriterOptions { Compression = TiffCompression.JpegXl }));
        using Raster<Cmyk16> wide = TiffWriterTests.Pattern<Cmyk16>();
        Assert.Throws<ArgumentException>(() => Save(wide, new TiffWriterOptions { Compression = TiffCompression.JpegXl }));
    }

    /// <summary>Reduce finds no palette for JPEG XL, as for WebP: few colors stay RGB, and black and white pages are 8-bit gray.</summary>
    [Fact]
    public void ReduceWritesNoPaletteOrBilevelPage()
    {
        using Raster<Rgb8> few = Raster.Load<Rgb8>(TiffCorpus.Main.Read("palette4.tif"));
        using Raster<Rgb8> back = Raster.Load<Rgb8>(Save(few, new TiffWriterOptions { Compression = TiffCompression.JpegXl, Reduce = true }));
        Assert.Equal(TiffPhotometric.Rgb, ((TiffDetails)back.Metadata.FormatDetails!).Photometric);
        Assert.Equal(TiffReference.Bytes(few), TiffReference.Bytes(back));

        using Raster<Gray8> bilevel = Raster.Create<Gray8>(40, 20);
        for (int y = 0; y < bilevel.Height; y++)
        {
            Span<Gray8> row = bilevel.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = new Gray8((x + y) % 3 == 0 ? (byte)255 : (byte)0);
            }
        }

        using Raster<Gray8> gray = Raster.Load<Gray8>(Save(bilevel, new TiffWriterOptions { Compression = TiffCompression.JpegXl, Reduce = true }));
        TiffDetails details = (TiffDetails)gray.Metadata.FormatDetails!;
        Assert.Equal((TiffPhotometric.BlackIsZero, 8), (details.Photometric, details.BitsPerSample));
        Assert.Equal(TiffReference.Bytes(bilevel), TiffReference.Bytes(gray));
    }

    /// <summary>A JPEG XL source keeps its compression on a re-save while unchanged, and falls back to Deflate once changed.</summary>
    [Fact]
    public void AJxlSourceKeepsItsCompressionOnlyWhileUnchanged()
    {
        using Raster<Rgb8> source = TiffWriterTests.Pattern<Rgb8>(64, 48);
        byte[] data = Save(source, new TiffWriterOptions { Compression = TiffCompression.JpegXl, TileSize = 32 });
        using Raster loaded = Raster.Load(data);
        using MemoryStream again = new();
        loaded.Save(again, TiffFormat.Info);
        using (Raster back = Raster.Load(again.ToArray()))
        {
            TiffDetails details = (TiffDetails)back.Metadata.FormatDetails!;
            Assert.Equal((TiffCompression.JpegXl, 32), (details.Compression, details.TileWidth));
            Assert.Equal(TiffReference.Bytes(source), TiffReference.Bytes(back));
        }

        using Raster changed = loaded.Derive(ops => ops.Fit(32, 24), TestContext.Current.CancellationToken);
        using MemoryStream resized = new();
        changed.Save(resized, TiffFormat.Info);
        using Raster back2 = Raster.Load(resized.ToArray());
        Assert.Equal(TiffCompression.Deflate, ((TiffDetails)back2.Metadata.FormatDetails!).Compression);
    }

    /// <summary>Rows written one at a time give the same file as Save.</summary>
    [Fact]
    public void StreamedRowsWriteTheSameFile()
    {
        using Raster<Rgb16> source = TiffWriterTests.Pattern<Rgb16>(70, 50);
        TiffWriterOptions options = new() { Compression = TiffCompression.JpegXl, TileSize = 32, JxlEffort = 3 };
        byte[] saved = Save(source, options);
        using MemoryStream streamed = new();
        using (RasterEncoder<Rgb16> encoder = RasterEncoder.Create<Rgb16>(streamed, TiffFormat.Info, source.Width, source.Height, options))
        {
            encoder.WriteRows(source);
            encoder.Complete();
        }

        Assert.Equal(saved, streamed.ToArray());
    }

    private static byte[] Save(Raster raster, TiffWriterOptions options)
    {
        using MemoryStream file = new();
        raster.Save(file, TiffFormat.Info, options);
        return file.ToArray();
    }

    /// <summary>Returns the first page's strip or tile offsets and byte counts of a little-endian classic TIFF.</summary>
    private static List<(uint Offset, uint Count)> Units(byte[] file)
    {
        uint ifd = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4));
        int entries = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan((int)ifd));
        uint[] offsets = [], counts = [];
        for (int i = 0; i < entries; i++)
        {
            int at = (int)ifd + 2 + (i * 12);
            int tag = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at));
            int type = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at + 2));
            int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 4));
            if (tag is 273 or 279 or 324 or 325)
            {
                uint[] values = new uint[count];
                int size = type == 3 ? 2 : 4;
                int from = count * size <= 4 ? at + 8 : (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 8));
                for (int k = 0; k < count; k++)
                {
                    values[k] = size == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(from + (k * 2))) : BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(from + (k * 4)));
                }

                if (tag is 273 or 324)
                {
                    offsets = values;
                }
                else
                {
                    counts = values;
                }
            }
        }

        return [.. offsets.Zip(counts)];
    }
}
