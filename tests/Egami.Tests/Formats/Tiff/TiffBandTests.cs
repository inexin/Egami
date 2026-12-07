using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Tiff;

/// <summary>
/// Multi-band pages: ReadBand gives each sample's value as stored, WriteBands writes gray rasters as one page's samples, Load
/// still reads the first band as gray, and Save writes signed samples back signed.
/// </summary>
public class TiffBandTests
{
    /// <summary>
    /// Builds an uncompressed gray page of <paramref name="bands"/> samples a pixel, in one strip (or one strip a plane when planar),
    /// with each value stored as given: the TIFF 6.0 layout written out by hand, so ReadBand is checked against the specification
    /// rather than Egami's writer.
    /// </summary>
    internal static byte[] Build(long[][] bands, int width, int height, int bits, int format, bool planar = false, bool bigEndian = false,
        int photometric = 1, int[]? extra = null)
    {
        int samples = bands.Length;
        int size = bits / 8;
        byte[] pixels = new byte[width * height * samples * size];
        for (int b = 0; b < samples; b++)
        {
            for (int i = 0; i < width * height; i++)
            {
                int at = planar ? ((b * width * height) + i) * size : ((i * samples) + b) * size;
                ulong v = (ulong)bands[b][i];
                for (int k = 0; k < size; k++)
                {
                    int shift = bigEndian ? (size - 1 - k) * 8 : k * 8;
                    pixels[at + k] = (byte)(v >> shift);
                }
            }
        }

        int planeBytes = width * height * size;
        List<(int Tag, int Type, uint[] Values)> entries =
        [
            (256, 4, [(uint)width]),
            (257, 4, [(uint)height]),
            (258, 3, [.. Enumerable.Repeat((uint)bits, samples)]),
            (259, 3, [1]),
            (262, 3, [(uint)photometric]),
            (273, 4, planar ? [.. Enumerable.Range(0, samples).Select(p => (uint)(8 + (p * planeBytes)))] : [8]),
            (277, 3, [(uint)samples]),
            (278, 4, [(uint)height]),
            (279, 4, planar ? [.. Enumerable.Repeat((uint)planeBytes, samples)] : [(uint)pixels.Length]),
            (284, 3, [planar ? 2u : 1u]),
        ];
        int colors = photometric == 2 ? 3 : 1;
        if (samples > colors)
        {
            entries.Add((338, 3, [.. (extra ?? new int[samples - colors]).Select(e => (uint)e)]));
        }

        entries.Add((339, 3, [.. Enumerable.Repeat((uint)format, samples)]));
        entries.Sort((a, b) => a.Tag.CompareTo(b.Tag));

        using MemoryStream file = new();
        byte[] header = [(byte)(bigEndian ? 'M' : 'I'), (byte)(bigEndian ? 'M' : 'I'), 0, 0, 0, 0, 0, 0];
        Put16(header.AsSpan(2), 42, bigEndian);
        long ifd = 8 + pixels.Length + (pixels.Length % 2);
        Put32(header.AsSpan(4), (uint)ifd, bigEndian);
        file.Write(header);
        file.Write(pixels);
        if (pixels.Length % 2 != 0)
        {
            file.WriteByte(0);
        }

        long values = ifd + 2 + (entries.Count * 12) + 4;
        using MemoryStream tail = new();
        byte[] count = new byte[2];
        Put16(count, (ushort)entries.Count, bigEndian);
        file.Write(count);
        foreach ((int tag, int type, uint[] v) in entries)
        {
            int itemSize = type == 3 ? 2 : 4;
            byte[] data = new byte[v.Length * itemSize];
            for (int i = 0; i < v.Length; i++)
            {
                if (type == 3)
                {
                    Put16(data.AsSpan(i * 2), (ushort)v[i], bigEndian);
                }
                else
                {
                    Put32(data.AsSpan(i * 4), v[i], bigEndian);
                }
            }

            byte[] entry = new byte[12];
            Put16(entry, (ushort)tag, bigEndian);
            Put16(entry.AsSpan(2), (ushort)type, bigEndian);
            Put32(entry.AsSpan(4), (uint)v.Length, bigEndian);
            if (data.Length <= 4)
            {
                data.CopyTo(entry, 8);
            }
            else
            {
                Put32(entry.AsSpan(8), (uint)(values + tail.Length), bigEndian);
                tail.Write(data);
                if (tail.Length % 2 != 0)
                {
                    tail.WriteByte(0);
                }
            }

            file.Write(entry);
        }

        file.Write(new byte[4]);
        tail.Position = 0;
        tail.CopyTo(file);
        return file.ToArray();
    }

    private static void Put16(Span<byte> b, ushort v, bool be)
    {
        if (be)
        {
            BinaryPrimitives.WriteUInt16BigEndian(b, v);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(b, v);
        }
    }

    private static void Put32(Span<byte> b, uint v, bool be)
    {
        if (be)
        {
            BinaryPrimitives.WriteUInt32BigEndian(b, v);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        }
    }

    /// <summary>Returns <paramref name="bands"/> bands of <paramref name="count"/> values each, spread over the type's range.</summary>
    private static long[][] Values(int bands, int count, long min, long max)
    {
        long[][] result = new long[bands][];
        for (int b = 0; b < bands; b++)
        {
            result[b] = new long[count];
            for (int i = 0; i < count; i++)
            {
                // Both ends of the range, then a spread that differs from band to band.
                result[b][i] = i switch
                {
                    0 => min,
                    1 => max,
                    _ => min + (long)((ulong)((i * 7919L) + (b * 104729L)) % (ulong)(max - min + 1)),
                };
            }
        }

        return result;
    }

    private static float[] Floats(Raster<GrayF32> raster)
    {
        float[] values = new float[raster.Width * raster.Height];
        for (int y = 0; y < raster.Height; y++)
        {
            Span<GrayF32> row = raster.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                values[(y * raster.Width) + x] = row[x].L;
            }
        }

        return values;
    }

    [Theory]
    [InlineData(8, 1, 0, 255, false, false)]
    [InlineData(8, 2, -128, 127, false, false)]
    [InlineData(16, 1, 0, 65535, false, false)]
    [InlineData(16, 2, -32768, 32767, false, true)]
    [InlineData(16, 2, -32768, 32767, true, false)]
    [InlineData(16, 1, 0, 65535, true, true)]
    [InlineData(32, 1, 0, 16777216, false, false)]
    [InlineData(32, 2, -16777216, 16777216, true, true)]
    public void ReadBandGivesTheValuesAsStored(int bits, int format, long min, long max, bool planar, bool bigEndian)
    {
        const int Width = 13;
        const int Height = 5;
        long[][] bands = Values(3, Width * Height, min, max);
        byte[] file = Build(bands, Width, Height, bits, format, planar, bigEndian);
        for (int b = 0; b < bands.Length; b++)
        {
            using Raster<GrayF32> band = TiffImage.ReadBand(new MemoryStream(file), b);
            Assert.Equal(bands[b].Select(v => (float)v), Floats(band));
            Assert.DoesNotContain(band.Metadata.Warnings, w => w.Id is "Tiff.ExtraSamplesDropped" or "Tiff.SignedSamples");
        }

        using Raster loaded = Raster.Load(file);
        Assert.Equal(3, ((TiffDetails)loaded.Metadata.FormatDetails!).BandCount);
    }

    [Fact]
    public void ReadBandReadsFloatsAndOddDepths()
    {
        long[][] floats = [[BitConverter.SingleToInt32Bits(-1.5f), BitConverter.SingleToInt32Bits(1e20f)], [BitConverter.SingleToInt32Bits(float.NaN), 0]];
        using Raster<GrayF32> second = TiffImage.ReadBand(new MemoryStream(Build(floats, 2, 1, 32, 3)), 1);
        Assert.True(float.IsNaN(second.Row(0)[0].L));
        using Raster<GrayF32> first = TiffImage.ReadBand(new MemoryStream(Build(floats, 2, 1, 32, 3)), 0);
        Assert.Equal(new[] { -1.5f, 1e20f }, Floats(first));
    }

    [Fact]
    public void ReadBandRefusesABandThePageLacks()
    {
        byte[] file = Build(Values(2, 4, 0, 255), 2, 2, 8, 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => TiffImage.ReadBand(new MemoryStream(file), 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => TiffImage.ReadBand(new MemoryStream(file), -1));
    }

    [Fact]
    public void ReadBandReadsTheColorSamplesOfAnRgbPage()
    {
        using Raster<Rgb16> rgb = TiffWriterTests.Pattern<Rgb16>();
        using MemoryStream file = new();
        rgb.Save(file, TiffFormat.Info, new TiffWriterOptions { Compression = TiffCompression.Lzw, TileSize = 16 });
        for (int b = 0; b < 3; b++)
        {
            using Raster<GrayF32> band = TiffImage.ReadBand(new MemoryStream(file.ToArray()), b);
            for (int y = 0; y < rgb.Height; y++)
            {
                for (int x = 0; x < rgb.Width; x++)
                {
                    Rgb16 p = rgb.Row(y)[x];
                    Assert.Equal(b switch { 0 => p.R, 1 => p.G, _ => p.B }, band.Row(y)[x].L);
                }
            }
        }
    }

    [Fact]
    public void LoadReadsTheFirstBandAsGrayAndNamesReadBand()
    {
        byte[] file = Build(Values(3, 12, 0, 65535), 4, 3, 16, 1);
        using Raster<Gray16> gray = Raster.Load<Gray16>(file);
        Assert.Equal(0, gray.Row(0)[0].L);
        Assert.Equal(65535, gray.Row(0)[1].L);
        EgamiDiagnostic warning = Assert.Single(gray.Metadata.Warnings, w => w.Id == "Tiff.ExtraSamplesDropped");
        Assert.Contains("TiffImage.ReadBand", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TiffBandType.UInt8, TiffCompression.Deflate, 0, TiffLayout.Classic)]
    [InlineData(TiffBandType.Int8, TiffCompression.Lzw, 16, TiffLayout.Classic)]
    [InlineData(TiffBandType.UInt16, TiffCompression.None, 0, TiffLayout.Big)]
    [InlineData(TiffBandType.Int16, TiffCompression.Zstd, 32, TiffLayout.Classic)]
    [InlineData(TiffBandType.UInt32, TiffCompression.PackBits, 0, TiffLayout.Classic)]
    [InlineData(TiffBandType.Int32, TiffCompression.Lzma, 16, TiffLayout.Big)]
    [InlineData(TiffBandType.Float32, TiffCompression.Deflate, 16, TiffLayout.Classic)]
    public void WriteBandsRoundTripsThroughReadBand(TiffBandType type, TiffCompression compression, int tile, TiffLayout layout)
    {
        (long min, long max) = type switch
        {
            TiffBandType.UInt8 => (0L, 255L),
            TiffBandType.Int8 => (-128L, 127L),
            TiffBandType.UInt16 => (0L, 65535L),
            TiffBandType.Int16 => (-32768L, 32767L),
            TiffBandType.UInt32 => (0L, 1L << 24),
            TiffBandType.Int32 => (-(1L << 24), 1L << 24),
            _ => (-100000L, 100000L),
        };
        const int Width = 37;
        const int Height = 21;
        long[][] values = Values(5, Width * Height, min, max);
        List<Raster<GrayF32>> bands = [];
        try
        {
            foreach (long[] band in values)
            {
                Raster<GrayF32> raster = Raster.Create<GrayF32>(Width, Height);
                for (int i = 0; i < band.Length; i++)
                {
                    raster.Row(i / Width)[i % Width] = new GrayF32(type == TiffBandType.Float32 ? band[i] / 7f : band[i]);
                }

                bands.Add(raster);
            }

            using MemoryStream file = new();
            TiffImage.WriteBands(file, bands, type, new TiffWriterOptions { Compression = compression, TileSize = tile, Layout = layout });
            byte[] bytes = file.ToArray();
            Dictionary<int, (int Type, long Count, byte[] Value)> tags = GeoTiffFiles.Tags(bytes);
            Assert.Equal(4L, tags[338].Count);
            Assert.All(tags[338].Value, b => Assert.Equal(0, b));
            for (int b = 0; b < bands.Count; b++)
            {
                using Raster<GrayF32> back = TiffImage.ReadBand(new MemoryStream(bytes), b);
                Assert.Equal(Floats(bands[b]), Floats(back));
                TiffDetails details = (TiffDetails)back.Metadata.FormatDetails!;
                Assert.Equal((5, compression, TiffPhotometric.BlackIsZero), (details.BandCount, details.Compression, details.Photometric));
            }
        }
        finally
        {
            bands.ForEach(b => b.Dispose());
        }
    }

    [Fact]
    public void WriteBandsRoundsClampsAndKeepsTheGeoReference()
    {
        using Raster<GrayF32> first = Raster.Create<GrayF32>(4, 1);
        using Raster<GrayF32> second = Raster.Create<GrayF32>(4, 1);
        float[] given = [-1.5f, 2.5f, 300f, float.NaN];
        for (int x = 0; x < 4; x++)
        {
            first.Row(0)[x] = new GrayF32(given[x]);
            second.Row(0)[x] = new GrayF32(-given[x]);
        }

        GeoReference geo = GeoReference.FromTransform(new GeoTransform(500000, 6600000, 30, -30), GeoCrs.Projected(32633));
        geo.NoData = -9999;
        first.Metadata.GeoReference = geo;
        using MemoryStream file = new();
        TiffImage.WriteBands(file, [first, second], TiffBandType.Int8);
        using Raster<GrayF32> a = TiffImage.ReadBand(new MemoryStream(file.ToArray()), 0);
        using Raster<GrayF32> b = TiffImage.ReadBand(new MemoryStream(file.ToArray()), 1);
        Assert.Equal(new[] { -2f, 3f, 127f, 0f }, Floats(a));
        Assert.Equal(new[] { 2f, -3f, -128f, 0f }, Floats(b));
        Assert.Equal(geo.Transform, a.Metadata.GeoReference!.Transform);
        Assert.Equal(-9999, a.Metadata.GeoReference.NoData);
    }

    [Fact]
    public void WriteBandsTakesTheStoredTypeFromTheFirstBand()
    {
        long[][] values = Values(2, 20, -32768, 32767);
        byte[] source = Build(values, 5, 4, 16, 2, planar: true);
        using Raster<GrayF32> a = TiffImage.ReadBand(new MemoryStream(source), 0);
        using Raster<GrayF32> b = TiffImage.ReadBand(new MemoryStream(source), 1);
        using MemoryStream file = new();
        TiffImage.WriteBands(file, [a, b]);
        Dictionary<int, (int Type, long Count, byte[] Value)> tags = GeoTiffFiles.Tags(file.ToArray());
        Assert.Equal(new byte[] { 16, 0, 16, 0 }, tags[258].Value);
        Assert.Equal(new byte[] { 2, 0, 2, 0 }, tags[339].Value);
        using Raster<GrayF32> back = TiffImage.ReadBand(new MemoryStream(file.ToArray()), 1);
        Assert.Equal(values[1].Select(v => (float)v), Floats(back));
    }

    [Fact]
    public void WriteBandsChecksItsArguments()
    {
        using Raster<GrayF32> a = Raster.Create<GrayF32>(4, 4);
        using Raster<GrayF32> b = Raster.Create<GrayF32>(4, 5);
        Assert.Throws<ArgumentException>(() => TiffImage.WriteBands(Stream.Null, []));
        Assert.Throws<ArgumentException>(() => TiffImage.WriteBands(Stream.Null, [a, b]));
        Assert.Throws<ArgumentNullException>(() => TiffImage.WriteBands(Stream.Null, [a, null!]));
        Assert.Throws<ArgumentOutOfRangeException>(() => TiffImage.WriteBands(Stream.Null, [a], (TiffBandType)99));
        Assert.Throws<ArgumentException>(() => TiffImage.WriteBands(Stream.Null, [a], options: new TiffWriterOptions { Compression = TiffCompression.Jpeg }));
    }

    [Theory]
    [InlineData(8, -128, 127)]
    [InlineData(16, -32768, 32767)]
    public void SaveWritesSignedSamplesBackSigned(int bits, long min, long max)
    {
        long[][] values = Values(1, 30, min, max);
        byte[] source = Build(values, 6, 5, bits, 2);
        using Raster raster = Raster.Load(source);
        using MemoryStream saved = new();
        raster.Save(saved, TiffFormat.Info, new TiffWriterOptions { Compression = TiffCompression.Deflate });
        Dictionary<int, (int Type, long Count, byte[] Value)> tags = GeoTiffFiles.Tags(saved.ToArray());
        Assert.Equal(2, tags[339].Value[0]);
        using Raster<GrayF32> back = TiffImage.ReadBand(new MemoryStream(saved.ToArray()), 0);
        Assert.Equal(values[0].Select(v => (float)v), Floats(back));

        // Setting the sample format to unsigned keeps today's offset values.
        ((TiffDetails)raster.Metadata.FormatDetails!).SampleFormat = TiffSampleFormat.UnsignedInteger;
        using MemoryStream unsigned = new();
        raster.Save(unsigned, TiffFormat.Info);
        Assert.False(GeoTiffFiles.Tags(unsigned.ToArray()).ContainsKey(339));
        using Raster<GrayF32> offset = TiffImage.ReadBand(new MemoryStream(unsigned.ToArray()), 0);
        Assert.Equal(values[0].Select(v => (float)(v - min)), Floats(offset));
    }

    [Fact]
    public void SaveWritesSignedRgbBackSignedAndJpegUnsigned()
    {
        long[][] values = Values(3, 64, -128, 127);
        byte[] source = Build(values, 8, 8, 8, 2, photometric: 2);
        using Raster<Rgb8> raster = Raster.Load<Rgb8>(source);
        using MemoryStream saved = new();
        raster.Save(saved, TiffFormat.Info, new TiffWriterOptions { Compression = TiffCompression.Lzw, TileSize = 16 });
        Assert.Equal(new byte[] { 2, 0, 2, 0, 2, 0 }, GeoTiffFiles.Tags(saved.ToArray())[339].Value);
        for (int b = 0; b < 3; b++)
        {
            using Raster<GrayF32> back = TiffImage.ReadBand(new MemoryStream(saved.ToArray()), b);
            Assert.Equal(values[b].Select(v => (float)v), Floats(back));
        }

        using MemoryStream jpeg = new();
        raster.Save(jpeg, TiffFormat.Info, new TiffWriterOptions { Compression = TiffCompression.Jpeg });
        Assert.False(GeoTiffFiles.Tags(jpeg.ToArray()).ContainsKey(339));
    }
}
