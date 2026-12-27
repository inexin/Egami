using Egami.Formats.Extended.Raw;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>
/// Nikon files with no Huffman table: packed uncompressed NEFs (stored LSB-first, rows padded on the Z series), small raws
/// (sNEF, 4:2:2 YCbCr, developed as LinearRaw), and the camera table's line for each raw size of a body. NEFs are built in code
/// from the layouts measured against Adobe DNG Converter's DNG of real files.
/// </summary>
public class NikonPackedTests
{
    private static readonly RawReaderOptions Mosaic = new() { Output = RawOutput.Mosaic };

    private static EgamiContext Context => TestImages.Context;

    /// <summary>Packs samples LSB-first (the first sample in the low bits of the first byte), padding the row to a multiple of <paramref name="pad"/>.</summary>
    private static byte[] Pack(ushort[] samples, int width, int bits, int pad)
    {
        int height = samples.Length / width;
        int tight = ((width * bits) + 7) / 8;
        int stride = (tight + pad - 1) / pad * pad;
        byte[] data = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            long bit = (long)y * stride * 8;
            for (int x = 0; x < width; x++, bit += bits)
            {
                uint v = samples[(y * width) + x];
                for (int b = 0; b < bits; b++)
                {
                    if (((v >> b) & 1) != 0)
                    {
                        data[(int)((bit + b) >> 3)] |= (byte)(1 << (int)((bit + b) & 7));
                    }
                }
            }
        }

        return data;
    }

    private static ushort[] Samples(int count, int bits) => [.. Enumerable.Range(0, count).Select(i => (ushort)(unchecked((uint)(i + 1) * 2654435761u) >> (32 - bits)))];

    /// <summary>A NEF with one raw IFD (compression 34713, no maker note table) of <paramref name="width"/> × <paramref name="height"/>.</summary>
    private static byte[] Nef(string model, int width, int height, int bits, int samplesPerPixel, byte[] data, int photometric = 32803) =>
        Nef(model, width, height, bits, samplesPerPixel, [data], photometric);

    /// <summary>The same with the data in <paramref name="strips"/>, and with a maker note that holds a linearization table when <paramref name="table"/>.</summary>
    private static byte[] Nef(string model, int width, int height, int bits, int samplesPerPixel, byte[][] strips, int photometric = 32803, bool table = false)
    {
        TiffBuilder.Ifd raw = new();
        raw.Tags.AddRange([TiffTag.Long(254, 0), TiffTag.Long(256, (uint)width), TiffTag.Long(257, (uint)height), TiffTag.Short(258, (ushort)bits),
            TiffTag.Short(259, 34713), TiffTag.Short(262, (ushort)photometric), TiffTag.Short(277, (ushort)samplesPerPixel), TiffTag.Long(278, (uint)(height / strips.Length))]);
        if (photometric == 32803)
        {
            raw.Tags.AddRange([TiffTag.Short(33421, 2, 2), TiffTag.Bytes(33422, 0, 1, 1, 2)]);
        }

        raw.Units.AddRange(strips);
        TiffBuilder.Ifd ifd0 = new();
        ifd0.Tags.AddRange([TiffTag.Ascii(271, "NIKON CORPORATION"), TiffTag.Ascii(272, model), TiffTag.Long(256, (uint)width), TiffTag.Long(257, (uint)height)]);
        ifd0.SubIfds.Add(raw);
        if (table)
        {
            TiffBuilder.Ifd note = new();
            note.Tags.Add(TiffTag.Undefined(0x0096, [0x46, 0x30, .. new byte[44]]));
            byte[] maker = [.. "Nikon\0\x02\x10\0\0"u8, .. TiffBuilder.Write(note)];
            ifd0.Exif = new TiffBuilder.Ifd();
            ifd0.Exif.Tags.Add(TiffTag.Undefined(0x927C, maker));
        }

        return TiffBuilder.Write(ifd0);
    }

    [Theory]
    [InlineData(12, 40)]
    [InlineData(12, 41)]
    [InlineData(14, 32)]
    [InlineData(14, 35)]
    public void UnpackLsbReadsWhatWasPacked(int bits, int width)
    {
        ushort[] samples = Samples(width, bits);
        byte[] packed = Pack(samples, width, bits, 1);
        ushort[] output = new ushort[width];
        MakerDecoders.UnpackLsb(packed, bits, output);
        Assert.Equal(samples, output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APackedNefInTwoStripsDecodes(bool table)
    {
        const int Width = 40, Height = 6;
        ushort[] samples = Samples(Width * Height, 12);
        byte[] data = Pack(samples, Width, 12, 1);
        byte[] file = Nef("NIKON TEST", Width, Height, 12, 1, [data[..(data.Length / 2)], data[(data.Length / 2)..]], table: table);
        AssertMosaic(samples, Width, Height, file);
    }

    [Fact]
    public void ANefOfTheD100sLayoutDecodes()
    {
        // Ten samples, first in the high bits, in each 15 bytes, then a byte of padding; rows of 320 bytes for 200 samples.
        const int Width = 200, Height = 4;
        ushort[] samples = Samples(Width * Height, 12);
        byte[] data = new byte[320 * Height];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x += 2)
            {
                int a = samples[(y * Width) + x], b = samples[(y * Width) + x + 1];
                int at = (y * 320) + (x / 10 * 16) + (x % 10 / 2 * 3);
                (data[at], data[at + 1], data[at + 2]) = ((byte)(a >> 4), (byte)((a << 4) | (b >> 8)), (byte)b);
            }
        }

        AssertMosaic(samples, Width, Height, Nef("NIKON TEST", Width, Height, 12, 1, [data]));
        AssertMosaic(samples, Width, Height, Nef("NIKON TEST", Width, Height, 12, 1, [data], table: true));
    }

    private static void AssertMosaic(ushort[] expected, int width, int height, byte[] file)
    {
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(file, Context, Mosaic);
        Assert.Equal((width, height), (mosaic.Width, mosaic.Height));
        for (int y = 0; y < height; y++)
        {
            Assert.Equal(expected.AsSpan(y * width, width).ToArray(), mosaic.Row(y).ToArray().Select(p => p.L));
        }
    }

    [Theory]
    [InlineData(12, 40, 16)]
    [InlineData(14, 36, 16)]
    [InlineData(12, 48, 1)]
    [InlineData(14, 70, 1)]
    public void APackedNefDecodesToItsMosaic(int bits, int width, int pad)
    {
        const int Height = 6;
        ushort[] samples = Samples(width * Height, bits);
        byte[] file = Nef("NIKON TEST", width, Height, bits, 1, Pack(samples, width, bits, pad));

        using Raster<Gray16> mosaic = Raster.Load<Gray16>(file, Context, Mosaic);

        Assert.Equal((width, Height), (mosaic.Width, mosaic.Height));
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                Assert.Equal(samples[(y * width) + x], mosaic.Row(y)[x].L);
            }
        }
    }

    [Fact]
    public void PackedLayoutFindsTheMeasuredNikonRows()
    {
        // Z 6: 6064 × 4040 at 14 bits, rows of 10 612 bytes padded to 10 624; the same raw at 12 bits would be 9096 → 9104.
        Assert.Equal(new NikonPacking(10624, 14), MakerParser.PackedLayout(6064, 4040, 14, 10624L * 4040, 0));
        Assert.Equal(new NikonPacking(9104, 12), MakerParser.PackedLayout(6064, 4040, 12, 9104L * 4040, 0));

        // D4S: 4936 wide at 12 bits is 7404 bytes a row, unpadded.
        Assert.Equal(new NikonPacking(7404, 12), MakerParser.PackedLayout(4936, 3292, 12, 7404L * 3292, 0));

        // D810: 7380 wide at 12 bits is 11 070 bytes a row.
        Assert.Equal(new NikonPacking(11070, 12), MakerParser.PackedLayout(7380, 4928, 12, 11070L * 4928, 0));
    }

    [Fact]
    public void PackedLayoutRefusesWhatDoesNotFit()
    {
        Assert.Null(MakerParser.PackedLayout(6064, 4040, 14, (10624L * 4040) - 1, 0)); // not a whole number of rows
        Assert.Null(MakerParser.PackedLayout(6064, 4040, 14, 5000L * 4040, 0)); // a compressed strip is smaller than any layout
        Assert.Null(MakerParser.PackedLayout(0, 10, 12, 100, 0));
        Assert.Null(MakerParser.PackedLayout(10, 10, 12, 0, 0));
    }

    [Fact]
    public void ALevelFollowsTheBitDepthOfTheFile()
    {
        // The Z 7's line records the depth of the file it was measured on; a file of the other depth takes the levels by powers of two.
        const int Width = 40, Height = 4;
        ushort[] samples12 = Samples(Width * Height, 12), samples14 = Samples(Width * Height, 14);
        using Raster<Gray16> a = Raster.Load<Gray16>(Nef("NIKON Z 7", Width, Height, 12, 1, Pack(samples12, Width, 12, 16)), Context, Mosaic);
        using Raster<Gray16> b = Raster.Load<Gray16>(Nef("NIKON Z 7", Width, Height, 14, 1, Pack(samples14, Width, 14, 16)), Context, Mosaic);
        RawDetails da = (RawDetails)a.Metadata.FormatDetails!, db = (RawDetails)b.Metadata.FormatDetails!;
        Assert.Equal(da.WhiteLevels[0] * 4, db.WhiteLevels[0]);
        Assert.Equal(da.BlackLevels[0] * 4, db.BlackLevels[0]);
        Assert.True(da.WhiteLevels[0] > 1000);
    }

    /// <summary>Packs an sNEF row's pixel pairs: [Y0 Y1 Cb Cr] as four 12-bit samples, three bytes a pixel.</summary>
    private static byte[] SmallRaw(int width, int height, Func<int, int, (int Y0, int Y1, int Cb, int Cr)> pair)
    {
        byte[] data = new byte[width * 3 * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x += 2)
            {
                (int y0, int y1, int cb, int cr) = pair(x / 2, y);
                int p = (y * width * 3) + (x * 3);
                data[p] = (byte)y0;
                data[p + 1] = (byte)(((y0 >> 8) & 0xF) | ((y1 & 0xF) << 4));
                data[p + 2] = (byte)(y1 >> 4);
                data[p + 3] = (byte)cb;
                data[p + 4] = (byte)(((cb >> 8) & 0xF) | ((cr & 0xF) << 4));
                data[p + 5] = (byte)(cr >> 4);
            }
        }

        return data;
    }

    [Fact]
    public void ASmallRawIsThreeSamplesAPixel()
    {
        const int Width = 8, Height = 3;
        byte[] data = SmallRaw(Width, Height, (px, y) => (100 + (px * 50), 200 + (px * 50), 2048, 2048));
        byte[] file = Nef("NIKON D810", Width, Height, 12, 1, data);

        using Raster<Rgb16> raster = Raster.Load<Rgb16>(file, Context, Mosaic);

        Assert.Equal((Width, Height), (raster.Width, raster.Height));
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                // Chroma at its centre leaves 32 × luma in all three channels, both pixels of a pair taking the pair's chroma.
                int luma = (x & 1) == 0 ? 100 + ((x / 2) * 50) : 200 + ((x / 2) * 50);
                Rgb16 pixel = raster.Row(y)[x];
                Assert.Equal((ushort)(32 * luma), pixel.R);
                Assert.Equal((ushort)(32 * luma), pixel.G);
                Assert.Equal((ushort)(32 * luma), pixel.B);
            }
        }
    }

    [Fact]
    public void ASmallRawsChromaMovesRedAndBlue()
    {
        const int Width = 4, Height = 1;
        byte[] data = SmallRaw(Width, Height, (px, _) => (1000, 1000, 2048 + 300, 2048 - 300));
        using Raster<Rgb16> raster = Raster.Load<Rgb16>(Nef("NIKON D4S", Width, Height, 12, 1, data), Context, Mosaic);
        Rgb16 p = raster.Row(0)[0];
        Assert.True(p.R < 32000, $"red {p.R}"); // a negative red difference lowers red
        Assert.True(p.B > 32000, $"blue {p.B}"); // a positive blue difference raises blue
        Assert.Equal(raster.Row(0)[0], raster.Row(0)[1]);
    }

    [Fact]
    public void ASmallRawsToneCurveIsMonotoneAndAnchored()
    {
        ushort[] table = NikonSmallCurve.Table;
        Assert.Equal(65536, table.Length);
        Assert.Equal(0, table[0]);
        Assert.Equal(65535, table[65535]);
        for (int i = 1; i < table.Length; i++)
        {
            Assert.True(table[i] >= table[i - 1], $"not monotone at {i}");
        }

        // Adobe DNG Converter's table at a few inputs (the knots interpolate between them, within 3 of 65535).
        Assert.InRange(table[100], 17 - 1, 17 + 1);
        Assert.InRange(table[10000], 2023 - 3, 2023 + 3);
        Assert.InRange(table[32768], 14870 - 3, 14870 + 3);
        Assert.InRange(table[50000], 35325 - 3, 35325 + 3);
    }

    [Fact]
    public void ASmallRawIsLinearizedWhenDeveloped()
    {
        // Mid-grey luma and neutral chroma: the developed image is not 32 × luma / 65535 of white, the curve takes it down.
        const int Width = 8, Height = 2;
        byte[] data = SmallRaw(Width, Height, (_, _) => (1024, 1024, 2048, 2048));
        using Raster<Rgb16> raw = Raster.Load<Rgb16>(Nef("NIKON D810", Width, Height, 12, 1, data), Context, Mosaic);
        Assert.Equal(32768, raw.Row(0)[0].G);
        RawFrame frame = RawFile.Open(new EgamiInput(new MemoryStream(Nef("NIKON D810", Width, Height, 12, 1, data)), Context, default)).Frame;
        Assert.NotNull(frame.Linearization);
        Assert.InRange(frame.Linearization![32768], 14867, 14873);
        Assert.Equal(3, frame.Sensor.Samples);
    }

    [Fact]
    public void ACameraWithSeveralSizesHasALineForEach()
    {
        static string line(string size, string area, string crop) => "NIKON CORPORATION\tNIKON T\tNikon T\t17\t1 0 0 0 1 0 0 0 1\t-\t-\t-\t-\t0.2\t" + size + "\t" + area + "\t" + crop
            + "\t2 2\t100 100 100 100\t4000\t-\t-\t-\t14";
        string text = line("6064 4040", "0 0 4040 6064", "8 8 6048 4024") + "\n" + line("5196 3462", "0 0 3462 5196", "8 4 5180 3454")
            + "\n" + line("4548 3030", "0 0 3030 4548", "8 8 4532 3014") + "\n";
        RawCameraEntry camera = Assert.Single(RawCameraTable.Parse(text)).Value;

        Assert.Equal(3, camera.Sizes.Count);
        Assert.Equal((6064, 4040), (camera.Width, camera.Height));
        Assert.Equal(14, camera.Bits);

        (RawCameraEntry row, bool fits) = camera.ForSize(5196, 3462);
        Assert.True(fits);
        Assert.Equal(5196, row.Width);
        Assert.Equal(new Rect(8, 4, 5180, 3454), row.DefaultCrop);

        // The raw array may be a little larger than the line's size (an NEF's padding), never smaller.
        Assert.True(camera.ForSize(5200, 3470).Fits);
        Assert.False(camera.ForSize(5190, 3462).Fits);

        // A size with no line of its own: the full-size line's margins, on the raw's size.
        Assert.False(camera.ForSize(3000, 2000).Fits);
        (Rect Active, Rect Crop)? margins = camera.MarginsFor(3000, 2000);
        Assert.NotNull(margins);
        Assert.Equal(new Rect(0, 0, 3000, 2000), margins.Value.Active);
        Assert.Equal(new Rect(8, 8, 2984, 1984), margins.Value.Crop);
    }

    [Fact]
    public void TheEmbeddedTableHasEachSizeOfTheZ7()
    {
        RawCameraEntry z7 = RawCameraTable.Find("NIKON CORPORATION", "NIKON Z 7")!;
        Assert.True(z7.Sizes.Count >= 3);
        (RawCameraEntry full, bool fits) = z7.ForSize(8288, 5520);
        Assert.True(fits);
        Assert.Equal(new Rect(16, 8, 8256, 5504), full.DefaultCrop);
        Assert.True(full.Bits > 0);
    }

    /// <summary>Writes the raw fuzz target's packed and small Nikon seeds (tests/images/fuzz/raw-seeds) when EGAMI_WRITE_SEEDS names a folder.</summary>
    [Fact]
    public void WritesTheFuzzSeedsOnRequest()
    {
        string? folder = Environment.GetEnvironmentVariable("EGAMI_WRITE_SEEDS");
        Assert.SkipUnless(folder is { Length: > 0 }, "Set EGAMI_WRITE_SEEDS to a folder to write the Nikon fuzz seeds.");
        File.WriteAllBytes(Path.Combine(folder!, "nikon-packed-14-padded.nef"), Nef("NIKON Z 6", 40, 8, 14, 1, Pack(Samples(40 * 8, 14), 40, 14, 16)));
        File.WriteAllBytes(Path.Combine(folder!, "nikon-packed-12.nef"), Nef("NIKON D4S", 48, 8, 12, 1, Pack(Samples(48 * 8, 12), 48, 12, 1)));
        File.WriteAllBytes(Path.Combine(folder!, "nikon-small.nef"), Nef("NIKON D810", 16, 8, 12, 1, SmallRaw(16, 8, (px, y) => (200 + (px * 90), 300 + (y * 70), 1900 + (px * 20), 2200 - (y * 30)))));
    }
}
