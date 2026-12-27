using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

using Egami.Formats.Extended.Raw;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>How RAW and DNG files are read, developed and written in the less common cases: odd layouts, limits and damage.</summary>
public class RawHandlingTests
{
    private static readonly RawReaderOptions Mosaic = new() { Output = RawOutput.Mosaic };

    private static EgamiContext Context => TestImages.Context;

    private static EgamiContext With(SafetyLimits limits) => Context with { Limits = limits };

    [Fact]
    public void BytesAlreadyReadStayInPlaceWhileTheSourceReadsOn()
    {
        byte[] file = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i % 251))];
        using EgamiInput input = new(new BufferedStream(new MemoryStream(file)), Context, CancellationToken.None);
        using RawSource source = new(input);
        Assert.True(source.Ensure(64 * 1024));
        ReadOnlySpan<byte> start = source.Data.AsSpan(0, 64 * 1024);
        Assert.True(source.Ensure(200_000));

        // Whoever rents next must not get the array the span still lies in.
        byte[] rented = ArrayPool<byte>.Shared.Rent(64 * 1024);
        rented.AsSpan().Fill(0xEE);
        ArrayPool<byte>.Shared.Return(rented);
        Assert.True(start.SequenceEqual(file.AsSpan(0, 64 * 1024)));
    }

    [Fact]
    public void ASaveWithoutMetadataWritesNone()
    {
        DngFile dng = new DngFile { Width = 16, Height = 16 }.Fill((x, y, _) => 2000 + (x * 100) + (y * 50));
        dng.ExtraIfd0.Add(TiffTag.Ascii(315, "Someone"));
        dng.ExtraIfd0.Add(TiffTag.Ascii(50735, "SERIAL-12345"));
        dng.ExtraIfd0.Add(TiffTag.Bytes(700, [.. "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">Someone</x:xmpmeta>"u8]));
        dng.Exif.Add(TiffTag.Ascii(0xA431, "BODY-98765"));
        byte[] source = dng.Build();

        byte[] plain = Convert(source, new DngWriterOptions());
        byte[] stripped = Convert(source, new DngWriterOptions { StripMetadata = true });
        foreach (string text in new[] { "Someone", "SERIAL-12345", "BODY-98765" })
        {
            Assert.True(Holds(plain, text), text);
            Assert.False(Holds(stripped, text), text);
        }

        // The picture develops as before.
        using Raster<Rgb16> before = Raster.Load<Rgb16>(plain, Context);
        using Raster<Rgb16> after = Raster.Load<Rgb16>(stripped, Context);
        TestImages.AssertEqual(before, after);
    }

    [Theory]
    [InlineData(16383)]
    [InlineData(65535)]
    public void FloatingPointDataKeepsItsWhiteLevel(int white)
    {
        DngFile dng = new DngFile { Width = 16, Height = 16, Bits = 32, White = white, FloatSamples = [.. Enumerable.Range(0, 256).Select(i => (float)(i * white / 512.0))] };
        byte[] source = dng.Build();
        byte[] converted = Convert(source, new DngWriterOptions());
        using Raster<GrayF32> mosaic = Raster.Load<GrayF32>(converted, Context, Mosaic);
        Assert.Equal(white, Assert.IsType<RawDetails>(mosaic.Metadata.FormatDetails).WhiteLevels[0]);
        using Raster<Rgb16> before = Raster.Load<Rgb16>(source, Context);
        using Raster<Rgb16> after = Raster.Load<Rgb16>(converted, Context);
        TestImages.AssertEqual(before, after);
    }

    [Fact]
    public void AnIntegerMosaicLoadedAsFloatsSavesWithItsLevels()
    {
        byte[] source = new DngFile { Width = 16, Height = 16, White = 16383, Black = [512] }.Fill((x, y, _) => 512 + (x * 500) + (y * 300)).Build();
        using Raster<GrayF32> mosaic = Raster.Load<GrayF32>(source, Context, Mosaic);
        byte[] saved = Save(mosaic);
        using Raster<Rgb16> before = Raster.Load<Rgb16>(source, Context);
        using Raster<Rgb16> after = Raster.Load<Rgb16>(saved, Context);
        AssertClose(before, after);
    }

    [Fact]
    public void ASavedMosaicKeepsItsTables()
    {
        DngFile dng = new DngFile { Width = 16, Height = 16, White = 4000, Black = [100] }.Fill((x, y, _) => (x + (y * 16)) % 200);
        dng.Linearization = [.. Enumerable.Range(0, 200).Select(i => (ushort)(100 + (i * i / 10)))];
        dng.ExtraRaw.Add(TiffTag.SRational(50715, [.. Enumerable.Range(0, 16).Select(i => i * 2.0)]));
        dng.Opcodes3 = new OpcodeList().Add(3, p => p.F64(0.1, 0, 0, 0, 0, 0.5, 0.5)).Build();
        byte[] source = dng.Build();
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(source, Context, Mosaic);
        byte[] saved = Save(mosaic);
        using Raster<Rgb16> before = Raster.Load<Rgb16>(source, Context);
        using Raster<Rgb16> after = Raster.Load<Rgb16>(saved, Context);
        AssertClose(before, after);
    }

    [Fact]
    public void ALossyConversionOfRawDataInIfd0DevelopsLikeItsSource()
    {
        DngFile dng = new DngFile { Width = 64, Height = 48, White = 4000, Black = [200], ActiveArea = [2, 2, 46, 62] }.Fill((x, y, _) => 200 + (x * 20) + (y * 15));
        byte[] single = Convert(dng.Build(), new DngWriterOptions { Preview = DngPreview.None });
        byte[] lossy = Convert(single, new DngWriterOptions { Preview = DngPreview.None, Compression = DngCompression.JpegXl, JxlDistance = 0.5f });
        using Raster<Rgb8> before = Raster.Load<Rgb8>(single, Context);
        using Raster<Rgb8> after = Raster.Load<Rgb8>(lossy, Context);
        Assert.Equal((before.Width, before.Height), (after.Width, after.Height));
        for (int y = 4; y < before.Height - 4; y += 4)
        {
            for (int x = 4; x < before.Width - 4; x += 4)
            {
                Assert.InRange(after.Row(y)[x].G, before.Row(y)[x].G - 12, before.Row(y)[x].G + 12);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASavedDngKeepsTheOrientation(bool mosaic)
    {
        ExifData exif = new() { Orientation = ImageOrientation.Rotate90 };
        byte[] saved;
        if (mosaic)
        {
            byte[] source = new DngFile { Width = 16, Height = 16, Orientation = 6 }.Fill((x, y, _) => 1000 + x + y).Build();
            using Raster<Gray16> loaded = Raster.Load<Gray16>(source, Context, Mosaic);
            loaded.Metadata.Exif = null;
            saved = Save(loaded);
        }
        else
        {
            using Raster<Rgb8> raster = Raster.Create<Rgb8>(16, 16, Context);
            raster.Metadata.Exif = exif;
            saved = Save(raster);
        }

        Assert.Equal(ImageOrientation.Rotate90, Raster.Probe(saved, Context).Orientation);
    }

    [Fact]
    public void ExtraCameraProfilesAreNotCopiedAsOffsets()
    {
        DngFile dng = new DngFile { Width = 16, Height = 16 }.Fill((_, _, _) => 1000);
        dng.ExtraIfd0.Add(TiffTag.Long(50933, 8));
        using MemoryStream output = new();
        using MemoryStream input = new(dng.Build());
        RawFormat.ConvertToDng(input, output, context: Context);
        byte[] converted = output.ToArray();
        RawIfd ifd0 = new RawTiff(new RawSource(converted, converted.Length), false).ReadIfd(BinaryPrimitives.ReadUInt32LittleEndian(converted.AsSpan(4)))!;
        Assert.False(ifd0.Has(50933));
    }

    [Fact]
    public void ADeflateStripKeepsWhatInflatedBeforeItsDamage()
    {
        const int Width = 64, Height = 64;
        ushort[] samples = [.. Enumerable.Range(0, Width * Height).Select(i => (ushort)(1000 + (i % 97) * 31))];
        byte[] plain = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, plain, 0, plain.Length);
        using MemoryStream packed = new();
        using (ZLibStream zlib = new(packed, CompressionLevel.NoCompression, leaveOpen: true))
        {
            zlib.Write(plain);
        }

        // Stored blocks, so a changed block header near the end is damage zlib reports, with all before it sound.
        byte[] data = packed.ToArray();
        data[^(plain.Length / 8)] ^= 0x5A;
        byte[] file = Tiny(Width, Height, 8, data);
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(file, Context, Mosaic with { Recovery = RecoveryMode.Lenient });
        Assert.Contains(mosaic.Metadata.Warnings, w => w.Id == "Raw.DataDamaged");
        Assert.Equal(samples[1], mosaic.Row(0)[1].L);
        Assert.Equal(samples[Width * 10], mosaic.Row(10)[0].L);
    }

    [Fact]
    public void ALimitReachedWhileInflatingIsNotReportedAsDamage()
    {
        byte[] plain = new byte[256 * 256 * 2];
        using MemoryStream packed = new();
        using (ZLibStream zlib = new(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(plain);
        }

        byte[] file = Tiny(256, 256, 8, packed.ToArray());
        EgamiContext tight = With(SafetyLimits.Default with { MaxTotalBytes = (256 * 256 * 2) + 1000 });
        Assert.Throws<LimitExceededException>(() => Raster.Load<Gray16>(file, tight, Mosaic).Dispose());
    }

    [Fact]
    public void ANonaBayerPatternDevelopsWithoutMixingColours()
    {
        byte[] cfa = new byte[36];
        for (int i = 0; i < 36; i++)
        {
            int x = i % 6 / 3, y = i / 6 / 3;
            cfa[i] = (byte)(x == 0 && y == 0 ? 0 : x == 1 && y == 1 ? 2 : 1);
        }

        DngFile dng = new DngFile { Width = 24, Height = 24, Cfa = cfa }.Fill((x, y, _) => cfa[((y % 6) * 6) + (x % 6)] switch { 0 => 30000, 1 => 20000, _ => 10000 });
        using Raster<Rgb16> picture = Raster.Load<Rgb16>(dng.Build(), Context, new RawReaderOptions { ColorNoiseReduction = 0 });
        Rgb16 middle = picture.Row(12)[12];
        for (int y = 6; y < 18; y++)
        {
            for (int x = 6; x < 18; x++)
            {
                Assert.InRange(picture.Row(y)[x].G, middle.G - 300, middle.G + 300);
                Assert.InRange(picture.Row(y)[x].R, middle.R - 300, middle.R + 300);
            }
        }
    }

    [Fact]
    public void ADevelopTooLargeForAnArraySaysSoBeforeDecoding()
    {
        // 181.8 megapixels: the pixels themselves fit a .NET array, the develop's three floats a pixel do not.
        byte[] file = Tiny(14204, 12800, 1, [0, 0]);
        EgamiContext wide = With(SafetyLimits.Default with { MaxTotalBytes = 16L << 30 });
        Assert.Throws<NotSupportedException>(() => Raster.Load<Rgb16>(file, wide, new RawReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());
    }

    [Theory]
    [InlineData(1, 64)]
    [InlineData(64, 1)]
    public void AHalfSizeDevelopOfALineDevelopsItAtItsOwnSize(int width, int height)
    {
        DngFile dng = new DngFile { Width = width, Height = height }.Fill((_, _, _) => 20000);
        byte[] file = dng.Build();
        using Raster<Rgb16> half = Raster.Load<Rgb16>(file, Context, new RawReaderOptions { Output = RawOutput.HalfSize });
        using Raster<Rgb16> full = Raster.Load<Rgb16>(file, Context);
        TestImages.AssertEqual(full, half);
    }

    [Theory]
    [InlineData(RawOutput.Developed)]
    [InlineData(RawOutput.HalfSize)]
    public void ACfaWithTwoSamplesAPixelDevelopsItsFirst(RawOutput output)
    {
        byte[] one = new byte[16 * 16 * 2], two = new byte[16 * 16 * 4];
        for (int i = 0; i < 16 * 16; i++)
        {
            ushort value = (ushort)(2000 + (i * 100));
            BinaryPrimitives.WriteUInt16LittleEndian(one.AsSpan(i * 2), value);
            BinaryPrimitives.WriteUInt16LittleEndian(two.AsSpan(i * 4), value);
            BinaryPrimitives.WriteUInt16LittleEndian(two.AsSpan((i * 4) + 2), (ushort)(60000 - value));
        }

        RawReaderOptions options = new() { Output = output };
        using Raster<Rgb16> expected = Raster.Load<Rgb16>(Tiny(16, 16, 1, one), Context, options);
        using Raster<Rgb16> picture = Raster.Load<Rgb16>(Tiny(16, 16, 1, two, samples: 2), Context, options);
        TestImages.AssertEqual(expected, picture);
    }

    [Theory]
    [InlineData(RawOutput.Developed)]
    [InlineData(RawOutput.HalfSize)]
    public void TheSensorSizeIsHeldToThePixelLimit(RawOutput output)
    {
        byte[] file = Tiny(2000, 2000, 1, [0, 0], active: [0, 0, 16, 16]);
        EgamiContext small = With(SafetyLimits.Default with { MaxPixels = 100_000 });
        Assert.Throws<LimitExceededException>(() => Raster.Load<Rgb16>(file, small, new RawReaderOptions { Output = output }).Dispose());
        Assert.Throws<LimitExceededException>(() => Raster.Probe(file, small, new RawReaderOptions { Output = output }));
    }

    [Fact]
    public void MetadataPastItsLimitFailsTheLoadBeforeTheDataIsDecoded()
    {
        // The raw strip is cut short, which a strict load reports once it decodes: the metadata is checked first.
        DngFile dng = new DngFile { Width = 16, Height = 16 }.Fill((_, _, _) => 1000);
        dng.Exif.Add(TiffTag.Undefined(0x9286, new byte[60_000]));
        byte[] file = Tiny(64, 64, 1, [0, 0], exif: dng.Exif);
        EgamiContext small = With(SafetyLimits.Default with { MaxMetadataBytes = 10_000 });
        Assert.Throws<LimitExceededException>(() => Raster.Load<Gray16>(file, small, Mosaic with { Recovery = RecoveryMode.Strict }).Dispose());
    }

    [Theory]
    [InlineData(0.17, 0.25)]
    [InlineData(0.15, 0.22)]
    public void AWhiteBluerThanTheTableIsHotNotWarm(double u, double v)
    {
        double d = (2 * u) - (8 * v) + 4;
        (double temperature, _) = RawColor.Temperature((3 * u / d, 2 * v / d));
        Assert.True(temperature >= 100_000, $"{temperature}");
    }

    [Fact]
    public void AForwardMatrixWithACalibrationThatIsNotDiagonalFollowsTheDngSpecification()
    {
        double[] fm = [0.4, 0.35, 0.21, 0.22, 0.72, 0.06, 0.01, 0.1, 0.72];
        double[] cc = [1, 0.05, 0, 0.03, 1, 0, 0, 0.02, 1];
        RawFrame frame = new() { Sensor = new RawSensor { Ifd = new RawIfd(new RawTiff(new RawSource([], 0), false), 0, [], 0) } };
        frame.Profile.ColorMatrix1 = DngFile.SrgbCamera;
        frame.Profile.ForwardMatrix1 = fm;
        frame.Profile.CameraCalibration1 = cc;
        double[] neutral = [0.5, 1, 0.7];
        RawCamera camera = RawCamera.Create(frame, neutral, null);

        // CameraToXYZ_D50 = FM x D x Inverse(AB x CC), D balancing Inverse(AB x CC) x CameraNeutral; the result is scaled so
        // that the neutral has Y = 1. CameraToXyz takes samples already divided by the neutral.
        double[] inverse = RawColor.Invert(cc);
        (double r, double g, double b) = RawColor.Apply(inverse, neutral[0], neutral[1], neutral[2]);
        double[] expected = RawColor.Multiply(fm, RawColor.Multiply(RawColor.Diagonal(1 / r, 1 / g, 1 / b), inverse));
        double[] sample = [0.3, 0.8, 0.2];
        (double ex, double ey, double ez) = RawColor.Apply(expected, sample[0], sample[1], sample[2]);
        (double x, double y, double z) = RawColor.Apply(camera.CameraToXyz, sample[0] / neutral[0], sample[1] / neutral[1], sample[2] / neutral[2]);
        (double _, double whiteY, double _) = RawColor.Apply(expected, neutral[0], neutral[1], neutral[2]);
        Assert.Equal(ex / whiteY, x, 6);
        Assert.Equal(ey / whiteY, y, 6);
        Assert.Equal(ez / whiteY, z, 6);
    }

    /// <summary>A saved mosaic carries the colour transform it developed with, whose rationals round the last step.</summary>
    private static void AssertClose(Raster<Rgb16> expected, Raster<Rgb16> actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (int y = 0; y < expected.Height; y++)
        {
            ReadOnlySpan<Rgb16> want = expected.Row(y), have = actual.Row(y);
            for (int x = 0; x < want.Length; x++)
            {
                Assert.InRange(have[x].R, want[x].R - 4, want[x].R + 4);
                Assert.InRange(have[x].G, want[x].G - 4, want[x].G + 4);
                Assert.InRange(have[x].B, want[x].B - 4, want[x].B + 4);
            }
        }
    }

    [Fact]
    public void ASonyLosslessTileThatEndsEarlyIsReported()
    {
        ushort[] samples = [.. Enumerable.Range(0, 8 * 8 * 4).Select(i => (ushort)(i * 61 % 16000))];
        byte[] jpeg = LosslessJpegEncoder.Encode(samples, 8, 8, 4, 14);
        byte[] data = [.. new byte[8], .. jpeg.AsSpan(0, jpeg.Length / 2)];
        List<string> damaged = Decode(data, RawCodec.SonyLossless, 16, 16, 1, null, out _);
        Assert.Contains("ends early", Assert.Single(damaged), StringComparison.Ordinal);
    }

    [Fact]
    public void WhatAShortSrawStreamDoesNotReachIsBlack()
    {
        // A 4:2:2 frame of 32 x 8 whose one Huffman code, a 0 bit, says "no difference": 8 bytes of data cover the first row.
        byte[] data = [.. new byte[8],
            0xFF, 0xD8,
            0xFF, 0xC3, 0, 17, 15, 0, 8, 0, 32, 3, 1, 0x21, 0, 2, 0x11, 0, 3, 0x11, 0,
            0xFF, 0xC4, 0, 20, 0, 1, .. new byte[15], 0,
            0xFF, 0xDA, 0, 12, 3, 1, 0, 2, 0, 3, 0, 1, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0];
        List<string> damaged = Decode(data, RawCodec.CanonSraw, 32, 8, 3, new CanonSraw([], 2, 1, false, 0, false), out ushort[] pixels);
        Assert.Contains("ends early", Assert.Single(damaged), StringComparison.Ordinal);
        Assert.All(pixels[^(32 * 3)..], v => Assert.InRange(v, 0, 16));
    }

    [Fact]
    public void ABigEndianSonyPrivateBlockIsDecryptedWithItsKey()
    {
        // IFD0 names the private IFD, which gives an encrypted block's place, length and key; the block is an IFD holding
        // the white balance levels, all in the file's big-endian order.
        const uint Key = 0x12345678;
        byte[] file = new byte[200];
        "MM\0*"u8.CopyTo(file);
        void U16(int at, int v) => BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(at), (ushort)v);
        void U32(int at, long v) => BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(at), (uint)v);
        void Entry(int at, int tag, int type, int count, long value)
        {
            U16(at, tag);
            U16(at + 2, type);
            U32(at + 4, count);
            U32(at + 8, value);
        }

        U32(4, 8);
        U16(8, 1);
        Entry(10, 0xC634, 1, 4, 40);
        U16(40, 3);
        Entry(42, 0x7200, 4, 1, 100);
        Entry(54, 0x7201, 4, 1, 40);
        Entry(66, 0x7221, 4, 1, Key);
        U16(100, 1);
        Entry(102, 0x7313, 3, 4, 120);
        U16(120, 2000);
        U16(122, 1000);
        U16(124, 1000);
        U16(126, 1500);
        SonyPrivate.Decrypt(file.AsSpan(100, 40), Key);

        RawTiff tiff = new(new RawSource(file, file.Length), true);
        RawFrame frame = new() { Sensor = new RawSensor { Ifd = new RawIfd(tiff, 0, [], 0) } };
        SonyPrivate.Read(tiff, tiff.ReadIfd(8)!, frame, false);
        Assert.Equal([0.5, 1, 1000 / 1500.0], Assert.IsType<double[]>(frame.AsShotNeutral));
    }

    /// <summary>Decodes one strip that starts at byte 8 of <paramref name="data"/>; returns what was reported damaged.</summary>
    private static List<string> Decode(byte[] data, RawCodec codec, int width, int height, int samples, object? codecData, out ushort[] pixels)
    {
        RawTiff tiff = new(new RawSource(data, data.Length), false);
        RawSensor sensor = new()
        {
            Ifd = new RawIfd(tiff, 0, [], 0),
            Width = width,
            Height = height,
            Samples = samples,
            Bits = 14,
            UnitWidth = width,
            UnitHeight = height,
            Offsets = [8],
            Counts = [data.Length - 8],
            Codec = codec,
            CodecData = codecData,
        };
        using EgamiInput input = new(new MemoryStream(), Context, TestContext.Current.CancellationToken);
        List<string> damaged = [];
        using RawPixels decoded = new(input, width, height, samples, false);
        MakerDecoders.Decode(sensor, tiff, decoded, input, new ParallelOptions { MaxDegreeOfParallelism = 1 }, (_, message) => damaged.Add(message));
        pixels = decoded.U16.ToArray();
        return damaged;
    }

    private static byte[] Convert(byte[] source, DngWriterOptions options)
    {
        using MemoryStream input = new(source);
        using MemoryStream output = new();
        RawFormat.ConvertToDng(input, output, options, Context);
        return output.ToArray();
    }

    private static byte[] Save(Raster raster)
    {
        using MemoryStream output = new();
        raster.Save(output, RawFormat.Info);
        return output.ToArray();
    }

    private static bool Holds(byte[] file, string text) => file.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(text)) >= 0;

    /// <summary>A DNG of any claimed size whose one strip holds <paramref name="data"/>.</summary>
    private static byte[] Tiny(int width, int height, int compression, byte[] data, int samples = 1, int[]? active = null, List<TiffTag>? exif = null)
    {
        TiffBuilder.Ifd ifd0 = new();
        ifd0.Tags.AddRange([TiffTag.Long(254, 1), TiffTag.Bytes(50706, 1, 4, 0, 0), TiffTag.Ascii(50708, "Egami Test Camera"),
            TiffTag.SRational(50721, DngFile.SrgbCamera), TiffTag.Short(50778, 21), TiffTag.Rational(50728, 1, 1, 1)]);
        TiffBuilder.Ifd raw = new();
        raw.Tags.AddRange([TiffTag.Long(254, 0), TiffTag.Long(256, width), TiffTag.Long(257, height), TiffTag.Short(258, [.. Enumerable.Repeat(16, samples)]),
            TiffTag.Short(259, compression), TiffTag.Short(262, 32803), TiffTag.Short(277, samples), TiffTag.Short(33421, 2, 2),
            TiffTag.Bytes(33422, 0, 1, 1, 2), TiffTag.Long(50717, 65535)]);
        if (active is not null)
        {
            raw.Tags.Add(TiffTag.Long(50829, [.. active.Select(v => (long)v)]));
        }

        raw.Units.Add(data);
        ifd0.SubIfds.Add(raw);
        if (exif is not null)
        {
            ifd0.Exif = new TiffBuilder.Ifd();
            ifd0.Exif.Tags.AddRange(exif);
        }

        return TiffBuilder.Write(ifd0);
    }
}
