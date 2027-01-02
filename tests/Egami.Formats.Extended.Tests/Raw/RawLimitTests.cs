using System.Buffers.Binary;
using System.Diagnostics;

using Egami.Formats.Extended.Raw;
using Egami.Formats.Jxl;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>Sizes, offsets and areas a RAW file states: each is checked, and what a load takes stays within its limits.</summary>
public class RawLimitTests
{
    private static readonly RawReaderOptions Mosaic = new() { Output = RawOutput.Mosaic };

    private static readonly RawReaderOptions Lenient = new() { Output = RawOutput.Mosaic, Recovery = RecoveryMode.Lenient };

    private static EgamiContext Context => TestImages.Context;

    private static EgamiContext Limited(long bytes) => Context with { Limits = SafetyLimits.Default with { MaxTotalBytes = bytes } };

    private static EgamiInput Input(EgamiContext context, CancellationToken cancellation) => new(Stream.Null, context, cancellation);

    private static DngFile Flat(int size = 64, int value = 1000) => new DngFile { Width = size, Height = size }.Fill((_, _, _) => value);

    private static RawPlane Plane(int width, int height) => new(new float[width * height], width, height, 1, null);

    private static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public void AnInterlacedStripCutInItsOddRowsKeepsTheEvenRows()
    {
        // Two even rows of four 12-bit samples; the odd rows, 2048 bytes in, are missing.
        byte[] data = [.. new byte[8], .. Enumerable.Repeat((byte)0x11, 12)];
        RawSensor sensor = Sensor(4, 4, data, RawCodec.OlympusPacked, 1, OlympusPacking.Interlaced);
        using EgamiInput input = Input(Context, TestContext.Current.CancellationToken);
        using RawPixels pixels = new(input, 4, 4, 1, false);
        MakerDecoders.Decode(sensor, Tiff(data), pixels, input, new ParallelOptions { MaxDegreeOfParallelism = 1 }, (_, _) => { });
        Assert.Equal(0x111, pixels.U16Row(2)[0]);
    }

    [Fact]
    public void OpcodesPastTheFirst256OfAListAreNotApplied()
    {
        OpcodeList list = new();
        for (int i = 0; i < 300; i++)
        {
            list.Add(1000 + i, _ => { });
        }

        DngFile dng = Flat(16);
        dng.Opcodes2 = list.Build();
        using Raster<Rgb16> image = Raster.Load<Rgb16>(dng.Build(), Context);
        Assert.Contains(image.Metadata.Warnings, w => w.Id == "Raw.OpcodeLimit");
        Assert.True(image.Metadata.Warnings.Count <= 16, $"{image.Metadata.Warnings.Count} warnings");
    }

    [Fact]
    public void OpcodesStopWhenTheLoadIsCancelled()
    {
        byte[] list = new OpcodeList().Add(8, p => p.Area(0, 0, 16, 16).U32(1).F64(0, 1)).Build();
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        using EgamiInput input = Input(Context, cancelled.Token);
        Assert.ThrowsAny<OperationCanceledException>(() => DngOpcodes.Apply(list, Plane(16, 16), 2, false, input));
    }

    [Fact]
    public void GainMapOfMoreGainsThanItHoldsMakesNoRoomForThem()
    {
        byte[] list = new OpcodeList().Add(9, p => p.Area(0, 0, 16, 16).U32(0x7FFFFFFF, 0x7FFFFFFF).F64(1, 1, 0, 0).U32(0x00400003)).Build();
        using EgamiInput input = Input(Context, TestContext.Current.CancellationToken);
        RawWarnings warnings = new();
        long allocated = Allocated(() => DngOpcodes.Apply(list, Plane(16, 16), 2, false, input, warnings));
        Assert.Contains(warnings.List, w => w.Id == "OpcodeDamaged");
        Assert.True(allocated < 1 << 20, $"{allocated:N0} bytes");
    }

    [Fact]
    public void BadPixelRectanglesCoveringTheImageOverAndOverAreSkipped()
    {
        byte[] list = new OpcodeList().Add(5, p =>
        {
            p.U32(0, 0, 1000);
            for (int i = 0; i < 1000; i++)
            {
                p.U32(0, 0, 64, 64);
            }
        }).Build();
        using EgamiInput input = Input(Context, TestContext.Current.CancellationToken);
        RawWarnings warnings = new();
        long allocated = Allocated(() => DngOpcodes.Apply(list, Plane(64, 64), 1, false, input, warnings));
        Assert.Contains(warnings.List, w => w.Id == "OpcodeDamaged");
        Assert.True(allocated < 1 << 20, $"{allocated:N0} bytes");
    }

    [Theory]
    [InlineData(273, 279)]
    [InlineData(513, 514)]
    public void APreviewPlacedPastAnyFileIsNoPreview(int offsetTag, int lengthTag)
    {
        TiffBuilder.Ifd ifd = new();
        ifd.Tags.AddRange([TiffTag.Long(256, 16), TiffTag.Long(257, 16), TiffTag.Short(258, 8), TiffTag.Short(259, 7), TiffTag.Short(262, 6),
            new TiffTag(offsetTag, 16, [], [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F]), TiffTag.Long(lengthTag, 100)]);
        byte[] file = TiffBuilder.Write(ifd);
        RawTiff tiff = new(new RawSource(file, file.Length), false);
        Assert.Null(DngParser.Preview(tiff.ReadIfd(8)!));
    }

    [Fact]
    public void AStripByteCountPastAnyFileIsCutToTheFile()
    {
        byte[] file = Flat(16).Build();
        ReadOnlySpan<byte> entry = [0x17, 0x01, 4, 0, 1, 0, 0, 0];
        int at = file.AsSpan().IndexOf(entry);
        Assert.True(at > 0);
        byte[] patched = [.. file, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        patched[at + 2] = 16;
        BinaryPrimitives.WriteUInt32LittleEndian(patched.AsSpan(at + 8), (uint)file.Length);
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(patched, Context, Lenient);
        Assert.Equal(1000, mosaic.Row(15)[15].L);
    }

    [Fact]
    public void SensorDataOfMoreBytesThanCanBeCountedIsOverTheLimit()
    {
        using EgamiInput input = Input(Context, TestContext.Current.CancellationToken);
        Assert.Throws<LimitExceededException>(() => new RawPixels(input, int.MaxValue, int.MaxValue, 4, false).Dispose());
    }

    [Fact]
    public void ALosslessTilesBufferCountsAgainstTheMemoryLimit()
    {
        DngFile dng = Flat(64);
        dng.Tile = 1024;
        dng.Compression = 7;
        byte[] file = dng.Build();
        using (Raster<Gray16> mosaic = Raster.Load<Gray16>(file, Context, Mosaic))
        {
            Assert.Equal(1000, mosaic.Row(63)[63].L);
        }

        Assert.Throws<LimitExceededException>(() => Raster.Load<Gray16>(file, Limited(1 << 20), Lenient).Dispose());
    }

    [Fact]
    public void ATilesImageLargerThanTheTileIsNotDecoded()
    {
        using Raster<Gray16> big = Raster.Create<Gray16>(256, 256);
        using MemoryStream jxl = new();
        big.Save(jxl, JxlFormat.Info, new JxlWriterOptions { Lossless = true });
        byte[] data = [.. new byte[8], .. jxl.ToArray()];
        RawSensor sensor = Sensor(16, 16, data, RawCodec.Tiff, RawDecoder.CompressionJpegXl);
        using EgamiInput input = Input(Context, TestContext.Current.CancellationToken);
        List<string> damaged = [];
        using RawPixels pixels = RawDecoder.Decode(sensor, Tiff(data), input, (_, message) => damaged.Add(message));
        Assert.Contains("larger than", Assert.Single(damaged), StringComparison.Ordinal);
    }

    [Fact]
    public void ASonyTileLargerThanItsPlaceMakesNoRoomForIt()
    {
        // SOI, a 4096 x 4096 lossless frame of one component, its table and scan, and no data.
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xC3, 0, 11, 14, 0x10, 0, 0x10, 0, 1, 1, 0x11, 0,
            0xFF, 0xC4, 0, 20, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0xFF, 0xDA, 0, 8, 1, 1, 0, 1, 0, 0];
        byte[] data = [.. new byte[8], .. jpeg];
        RawSensor sensor = Sensor(64, 64, data, RawCodec.SonyLossless, 7);
        using EgamiInput input = Input(Context, TestContext.Current.CancellationToken);
        List<string> damaged = [];
        using RawPixels pixels = new(input, 64, 64, 1, false);
        MakerDecoders.Decode(sensor, Tiff(data), pixels, input, new ParallelOptions { MaxDegreeOfParallelism = 1 }, (_, message) => damaged.Add(message));
        Assert.Contains("larger than its tile", Assert.Single(damaged), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4096, 4096, "does not fit")]
    [InlineData(64, 64, "ends early")]
    public void APanasonicStripIsBoundedByTheImageAndItsData(int width, int height, string expected)
    {
        // One code, a single 0 bit, for a difference of no bits; one strip of 64 bits.
        static byte[] U16s(params int[] v) => [.. v.SelectMany(x => new[] { (byte)x, (byte)(x >> 8) })];
        byte[] Build(int at)
        {
            TiffBuilder.Ifd ifd = new();
            ifd.Tags.AddRange([TiffTag.Undefined(0x0040, U16s(1, 1, 0)), TiffTag.Short(0x0042, 1), TiffTag.Short(0x0043, 1),
                TiffTag.Undefined(0x0044, U16s(1, at, 0)), TiffTag.Undefined(0x0045, U16s(1, 0, 0)), TiffTag.Undefined(0x0046, U16s(1, 64, 0)),
                TiffTag.Undefined(0x0047, U16s(1, width)), TiffTag.Undefined(0x0048, U16s(1, height))]);
            return TiffBuilder.Write(ifd);
        }

        int length = Build(0).Length;
        byte[] data = [.. Build(length), .. new byte[8]];
        RawTiff tiff = Tiff(data);
        RawSensor sensor = Sensor(64, 64, data, RawCodec.PanasonicV8, 1, new PanasonicTags(tiff.ReadIfd(8)!, true));
        using EgamiInput input = Input(Context, TestContext.Current.CancellationToken);
        List<string> damaged = [];
        using RawPixels pixels = new(input, 64, 64, 1, false);
        MakerDecoders.Decode(sensor, tiff, pixels, input, new ParallelOptions { MaxDegreeOfParallelism = 1 }, (_, message) => damaged.Add(message));
        Assert.Contains(expected, Assert.Single(damaged), StringComparison.Ordinal);
    }

    [Fact]
    public void APanasonicStripFarPastTheFileIsReported()
    {
        // The strip starts more than 2 GB after the file's end.
        static byte[] U16s(params int[] v) => [.. v.SelectMany(x => new[] { (byte)x, (byte)(x >> 8) })];
        static byte[] Build(uint at)
        {
            TiffBuilder.Ifd ifd = new();
            ifd.Tags.AddRange([TiffTag.Undefined(0x0040, U16s(1, 1, 0)), TiffTag.Short(0x0042, 1), TiffTag.Short(0x0043, 1),
                TiffTag.Undefined(0x0044, U16s(1, (int)at, (int)(at >> 16))), TiffTag.Undefined(0x0045, U16s(1, 0, 0)), TiffTag.Undefined(0x0046, U16s(1, 64, 0)),
                TiffTag.Undefined(0x0047, U16s(1, 64)), TiffTag.Undefined(0x0048, U16s(1, 64))]);
            return TiffBuilder.Write(ifd);
        }

        byte[] data = Build((uint)Build(0).Length + 0x8000_0001u);
        RawTiff tiff = Tiff(data);
        RawSensor sensor = Sensor(64, 64, data, RawCodec.PanasonicV8, 1, new PanasonicTags(tiff.ReadIfd(8)!, true));
        using EgamiInput input = Input(Context, TestContext.Current.CancellationToken);
        List<string> damaged = [];
        using RawPixels pixels = new(input, 64, 64, 1, false);
        MakerDecoders.Decode(sensor, tiff, pixels, input, new ParallelOptions { MaxDegreeOfParallelism = 1 }, (_, message) => damaged.Add(message));
        Assert.Contains("past the end", Assert.Single(damaged), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void APanasonicStripIsReadNoFurtherThanItsPixelsReach()
    {
        // 20,000 strips of no pixels, each claiming the whole 1 MB file.
        const int Strips = 20_000, Length = 1 << 20;
        static byte[] Vector16(int value) => [.. BitConverter.GetBytes((ushort)Strips), .. Enumerable.Range(0, Strips).SelectMany(_ => BitConverter.GetBytes((ushort)value))];
        static byte[] Vector32(uint value) => [.. BitConverter.GetBytes((ushort)Strips), .. Enumerable.Range(0, Strips).SelectMany(_ => BitConverter.GetBytes(value))];
        TiffBuilder.Ifd ifd = new();
        ifd.Tags.AddRange([TiffTag.Undefined(0x0040, [1, 0, 1, 0, 0, 0]), TiffTag.Short(0x0042, Strips), TiffTag.Short(0x0043, 1),
            TiffTag.Undefined(0x0044, Vector32(1)), TiffTag.Undefined(0x0045, Vector32(0)), TiffTag.Undefined(0x0046, Vector32((Length - 1) * 8)),
            TiffTag.Undefined(0x0047, Vector16(0)), TiffTag.Undefined(0x0048, Vector16(1))]);
        byte[] data = new byte[Length];
        TiffBuilder.Write(ifd).CopyTo(data, 0);
        RawTiff tiff = Tiff(data);
        RawSensor sensor = Sensor(64, 64, data, RawCodec.PanasonicV8, 1, new PanasonicTags(tiff.ReadIfd(8)!, true));
        using EgamiInput input = Input(Context, TestContext.Current.CancellationToken);
        List<string> damaged = [];
        using RawPixels pixels = new(input, 64, 64, 1, false);
        Stopwatch watch = Stopwatch.StartNew();
        MakerDecoders.Decode(sensor, tiff, pixels, input, new ParallelOptions { MaxDegreeOfParallelism = 1 }, (_, message) => damaged.Add(message));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"Took {watch.Elapsed}.");
        Assert.Empty(damaged);
    }

    [Fact]
    public void APanasonicStripThatRunsPastTheFileIsReported()
    {
        // As above, but the strip claims 4096 bits where 8 bytes follow.
        static byte[] U16s(params int[] v) => [.. v.SelectMany(x => new[] { (byte)x, (byte)(x >> 8) })];
        static byte[] Build(int at)
        {
            TiffBuilder.Ifd ifd = new();
            ifd.Tags.AddRange([TiffTag.Undefined(0x0040, U16s(1, 1, 0)), TiffTag.Short(0x0042, 1), TiffTag.Short(0x0043, 1),
                TiffTag.Undefined(0x0044, U16s(1, at, 0)), TiffTag.Undefined(0x0045, U16s(1, 0, 0)), TiffTag.Undefined(0x0046, U16s(1, 4096, 0)),
                TiffTag.Undefined(0x0047, U16s(1, 64)), TiffTag.Undefined(0x0048, U16s(1, 64))]);
            return TiffBuilder.Write(ifd);
        }

        int length = Build(0).Length;
        byte[] data = [.. Build(length), .. new byte[8]];
        RawTiff tiff = Tiff(data);
        RawSensor sensor = Sensor(64, 64, data, RawCodec.PanasonicV8, 1, new PanasonicTags(tiff.ReadIfd(8)!, true));
        using EgamiInput input = Input(Context, TestContext.Current.CancellationToken);
        List<string> damaged = [];
        using RawPixels pixels = new(input, 64, 64, 1, false);
        MakerDecoders.Decode(sensor, tiff, pixels, input, new ParallelOptions { MaxDegreeOfParallelism = 1 }, (_, message) => damaged.Add(message));
        Assert.Contains(damaged, m => m.Contains("runs past the end", StringComparison.Ordinal));
    }

    [Fact]
    public void AnEmptyScanHeaderAtTheEndOfTheDataIsInvalid()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xC3, 0, 11, 14, 0, 2, 0, 2, 1, 1, 0x11, 0, 0xFF, 0xDA, 0, 2];
        Assert.Throws<InvalidDataException>(() => LosslessJpeg.Open(jpeg, 0, jpeg.Length));
    }

    [Fact]
    public void ComponentsSharingAnIdEachTakeTheScansTable()
    {
        // Two components both numbered 1, one table (number 1) of a single code for a difference of 0.
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xC3, 0, 14, 14, 0, 2, 0, 2, 2, 1, 0x11, 0, 1, 0x11, 0,
            0xFF, 0xC4, 0, 20, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0xFF, 0xDA, 0, 10, 2, 1, 0x10, 1, 0x10, 1, 0, 0, 0, 0];
        LosslessJpeg decoder = LosslessJpeg.Open(jpeg, 0, jpeg.Length);
        ushort[] samples = new ushort[(int)decoder.SampleCount];
        Assert.True(decoder.Decode(samples));
        Assert.All(samples, v => Assert.Equal(1 << 13, v));
    }

    [Fact]
    public void DamageFoundOnAnyThreadKeepsItsType()
    {
        ParallelOptions four = new() { MaxDegreeOfParallelism = 4 };
        Assert.Throws<InvalidDataException>(() => RawParallel.For(0, 8, four, _ => throw new InvalidDataException("damaged")));
    }

    [Fact]
    public void AFirmwareStringsStartGivesItsVersion()
    {
        Assert.Equal(1_000_007, MakerParser.CanonFirmware("Firmware Version 1.0.7"));
        Assert.Equal(0, MakerParser.CanonFirmware(new string('x', 100) + " 1.0.7"));
        Assert.Null(Record.Exception(() => MakerParser.CanonFirmware("99999999999999999999.1.1")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACameraTheTableLacksClipsAtItsBitDepth(bool cr2)
    {
        RawKind kind = cr2 ? RawKind.Cr2 : RawKind.Pef;
        RawFrame frame = Parse(MakerFile(kind, null), kind);
        Assert.Equal([16383.0], frame.White);
    }

    [Theory]
    [InlineData(4000, 4000)]
    [InlineData(-10, 50)]
    public void CanonSensorBordersOutsideTheDecodedImageAreIgnored(int left, int right)
    {
        RawFrame frame = Parse(MakerFile(RawKind.Cr2, [17, 5000, 5000, 1, 1, left, 10, right, 50]), RawKind.Cr2);
        Assert.True(frame.Active.X >= 0 && frame.Active.Right <= 100 && frame.Active.Bottom <= 100, frame.Active.ToString());
    }

    [Fact]
    public void AnOlympusFileGivingItsBlackOnlyTakesTheTablesWhite()
    {
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(Orf(cropLeft: 0), Context, Mosaic);
        RawDetails details = (RawDetails)mosaic.Metadata.FormatDetails!;
        Assert.Equal([3500.0], details.WhiteLevels);
        Assert.Equal([73.0, 73, 73, 73], details.BlackLevels);
    }

    [Fact]
    public void AnOlympusCropStartingOutsideTheSensorIsIgnored()
    {
        using Raster<Rgb16> developed = Raster.Load<Rgb16>(Orf(cropLeft: -10), Context);
        Assert.True(((RawDetails)developed.Metadata.FormatDetails!).ActiveArea.X >= 0);
    }

    [Fact]
    public void PanasonicBordersStartingOutsideTheSensorAreIgnored()
    {
        TiffBuilder.Ifd ifd0 = new();
        ifd0.Tags.AddRange([TiffTag.Ascii(271, "Panasonic"), TiffTag.Ascii(272, "DMC-TEST"), TiffTag.Short(0x0002, 64), TiffTag.Short(0x0003, 64),
            TiffTag.SShort(0x0004, 0), TiffTag.SShort(0x0005, -60), TiffTag.SShort(0x0006, 40), TiffTag.SShort(0x0007, 40), TiffTag.Short(0x000A, 12)]);
        ifd0.Units.Add(new byte[64 * 64 * 2]);
        byte[] file = TiffBuilder.Write(ifd0);
        file[2] = 0x55;
        using Raster<Rgb16> developed = Raster.Load<Rgb16>(file, Context, new RawReaderOptions { Recovery = RecoveryMode.Lenient });
        Assert.Equal((64, 64), (developed.Width, developed.Height));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void RebuildTurnsFullyClippedAreasWhite(int threads)
    {
        float[] rgb = new float[16 * 16 * 3];
        for (int i = 0; i < rgb.Length; i += 3)
        {
            (rgb[i], rgb[i + 1], rgb[i + 2]) = (2f, 1f, 1.5f);
        }

        RawHighlights.Apply(rgb, 16, 16, [2, 1, 1.5], RawHighlightMode.Rebuild, new ParallelOptions { MaxDegreeOfParallelism = threads });
        Assert.All(rgb, v => Assert.Equal(2f, v));
    }

    [Fact]
    public void RebuildFadesToWhiteAsTheLastChannelClips()
    {
        float[] rgb = [2f, 0.999f, 1.5f];
        RawHighlights.Apply(rgb, 1, 1, [2, 1, 1.5], RawHighlightMode.Rebuild, new ParallelOptions { MaxDegreeOfParallelism = 1 });
        Assert.True(rgb[1] > 1.9f && rgb[2] > 1.9f, string.Join(", ", rgb));
    }

    [Fact]
    public void AMosaicThatWasCroppedOrFlippedSavesAsLinearRaw()
    {
        DngFile dng = new DngFile { Width = 32, Height = 32 }.Fill((x, y, _) => 1000 + x + (100 * y));
        byte[] file = dng.Build();
        foreach (Action<Raster<Gray16>> change in new Action<Raster<Gray16>>[]
        {
            r => r.Apply(ops => ops.Crop(0, 0, 16, 16), TestContext.Current.CancellationToken),
            r => r.Apply(ops => ops.FlipHorizontal(), TestContext.Current.CancellationToken),
        })
        {
            using Raster<Gray16> mosaic = Raster.Load<Gray16>(file, Context, Mosaic);
            change(mosaic);
            using MemoryStream saved = new();
            mosaic.Save(saved, RawFormat.Info);
            using Raster again = Raster.Load(saved.ToArray(), Context, Mosaic);
            Assert.Null(((RawDetails)again.Metadata.FormatDetails!).CfaPattern);
            Assert.Equal((mosaic.Width, mosaic.Height), (again.Width, again.Height));
        }
    }

    [Fact]
    public void AMosaicWhoseValuesChangedStaysAColourFilterArray()
    {
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(Flat(32).Build(), Context, Mosaic);
        mosaic.Apply(ops => ops.Invert(), TestContext.Current.CancellationToken);
        using MemoryStream saved = new();
        mosaic.Save(saved, RawFormat.Info);
        using Raster again = Raster.Load(saved.ToArray(), Context, Mosaic);
        Assert.Equal("RGGB", ((RawDetails)again.Metadata.FormatDetails!).CfaPattern);
    }

    private static RawTiff Tiff(byte[] data) => new(new RawSource(data, data.Length), false);

    /// <summary>A sensor of one strip or tile, which starts at byte 8 of <paramref name="data"/> and runs to its end.</summary>
    private static RawSensor Sensor(int width, int height, byte[] data, RawCodec codec, int compression, object? codecData = null) => new()
    {
        Ifd = new RawIfd(Tiff(data), 0, [], 0),
        Width = width,
        Height = height,
        Samples = 1,
        Bits = 14,
        Compression = compression,
        UnitWidth = width,
        UnitHeight = height,
        Offsets = [8],
        Counts = [data.Length - 8],
        Codec = codec,
        CodecData = codecData,
    };

    private static RawFrame Parse(byte[] file, RawKind kind) => MakerParser.Parse(Tiff(file), 8, kind);

    /// <summary>
    /// A 100 x 100, 14-bit CR2 or PEF of a camera the table does not have, the CR2's maker note with the given SensorInfo.
    /// </summary>
    private static byte[] MakerFile(RawKind kind, int[]? sensorInfo)
    {
        byte[] header = [0xFF, 0xD8, 0xFF, 0xC3, 0, 11, 14, 0, 100, 0, 100, 1, 1, 0x11, 0,
            0xFF, 0xC4, 0, 20, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0xFF, 0xDA, 0, 8, 1, 1, 0, 1, 0, 0];
        byte[] Build(int noteAt)
        {
            TiffBuilder.Ifd ifd0 = new();
            ifd0.Tags.AddRange([TiffTag.Ascii(271, kind == RawKind.Cr2 ? "Canon" : "PENTAX"), TiffTag.Ascii(272, "Unlisted Camera"),
                TiffTag.Long(256, 100), TiffTag.Long(257, 100), TiffTag.Short(258, 14), TiffTag.Short(259, kind == RawKind.Cr2 ? 6 : 1)]);
            ifd0.Units.Add(header);
            if (sensorInfo is not null)
            {
                // A maker note IFD of one entry, SensorInfo, whose values follow it.
                byte[] note = new byte[18 + (2 * sensorInfo.Length)];
                BinaryPrimitives.WriteUInt16LittleEndian(note, 1);
                BinaryPrimitives.WriteUInt16LittleEndian(note.AsSpan(2), 0x00E0);
                BinaryPrimitives.WriteUInt16LittleEndian(note.AsSpan(4), 8);
                BinaryPrimitives.WriteInt32LittleEndian(note.AsSpan(6), sensorInfo.Length);
                BinaryPrimitives.WriteInt32LittleEndian(note.AsSpan(10), noteAt + 18);
                for (int i = 0; i < sensorInfo.Length; i++)
                {
                    BinaryPrimitives.WriteInt16LittleEndian(note.AsSpan(18 + (2 * i)), (short)sensorInfo[i]);
                }

                ifd0.Exif = new TiffBuilder.Ifd();
                ifd0.Exif.Tags.Add(TiffTag.Undefined(0x927C, note));
            }

            return TiffBuilder.Write(ifd0);
        }

        byte[] first = Build(0);
        if (sensorInfo is null)
        {
            return first;
        }

        ReadOnlySpan<byte> start = [1, 0, 0xE0, 0, 8, 0];
        return Build(first.AsSpan().IndexOf(start));
    }

    /// <summary>A 64 x 64 E-410 ORF of 16-bit words whose maker note gives a black level of 73 and a crop.</summary>
    private static byte[] Orf(int cropLeft)
    {
        // "OLYMPUS\0II" and a version, an IFD pointing at the image processing IFD, then that IFD: black, then the crop.
        byte[] note = new byte[12 + 18 + 2 + (5 * 12) + 4 + 8];
        "OLYMPUS\0II"u8.CopyTo(note);
        note[10] = 3;
        Span<byte> at = note.AsSpan(12);
        BinaryPrimitives.WriteUInt16LittleEndian(at, 1);
        Entry(at[2..], 0x2040, 13, 1, 30);
        at = note.AsSpan(30);
        BinaryPrimitives.WriteUInt16LittleEndian(at, 5);
        Entry(at[2..], 0x0600, 3, 4, 30 + 2 + 60 + 4);
        Entry(at[14..], 0x0612, 8, 1, cropLeft);
        Entry(at[26..], 0x0613, 8, 1, 0);
        Entry(at[38..], 0x0614, 3, 1, 48);
        Entry(at[50..], 0x0615, 3, 1, 48);
        for (int i = 0; i < 4; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(note.AsSpan(note.Length - 8 + (2 * i)), 73);
        }

        TiffBuilder.Ifd ifd0 = new();
        ifd0.Tags.AddRange([TiffTag.Long(256, 64), TiffTag.Long(257, 64), TiffTag.Ascii(271, "OLYMPUS IMAGING CORP."), TiffTag.Ascii(272, "E-410")]);
        ifd0.Units.Add(new byte[64 * 64 * 2]);
        ifd0.Exif = new TiffBuilder.Ifd();
        ifd0.Exif.Tags.Add(TiffTag.Undefined(0x927C, note));
        byte[] file = TiffBuilder.Write(ifd0);
        "RO"u8.CopyTo(file.AsSpan(2));
        return file;

        static void Entry(Span<byte> entry, int tag, int type, int count, int value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], (ushort)type);
            BinaryPrimitives.WriteInt32LittleEndian(entry[4..], count);
            BinaryPrimitives.WriteInt32LittleEndian(entry[8..], value);
        }
    }
}
