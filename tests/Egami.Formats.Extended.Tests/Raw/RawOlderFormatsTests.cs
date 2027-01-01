using System.Buffers.Binary;

using Egami.Formats.Extended.Raw;
using Egami.Formats.Jpeg;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>
/// "Nikon Z fixes, GoPro GPR and older raws", stage C: Hasselblad 3FR and FFF (lossless JPEG with selection value 8),
/// Epson ERF (16-byte blocks of ten 12-bit samples) and Mamiya MEF, built in code. The Hasselblad and Epson codecs round-trip
/// through test-only encoders written from the formats' rules run backwards.
/// </summary>
public class RawOlderFormatsTests
{
    private static readonly RawReaderOptions Mosaic = new() { Output = RawOutput.Mosaic };

    private static EgamiContext Context => TestImages.Context;

    [Theory]
    [InlineData(8, 4)]
    [InlineData(64, 12)]
    [InlineData(100, 9)]
    public void HasselbladSelectionValueEightRoundTrips(int width, int height)
    {
        ushort[] image = Image(width, height, 16, 1);
        // The extremes of the difference alphabet: a jump of exactly 32768 (category 16) and of 65535.
        image[0] = 0;
        image[2] = 32768;
        image[4] = 65535;
        image[6] = 0;
        AssertEqual(image, width, height, Hasselblad("X1D", width, height, 7, HasselbladJpeg(image, width, height)));
    }

    [Fact]
    public void HasselbladHandMadeStreamDecodes()
    {
        // A 4 × 2 frame, codes 00 → 0, 01 → 1, 100 → 2, 101 → 15, 110 → 16, and entropy words read little-endian from the top bit.
        byte[] jpeg = HasselbladStream(4, 2, [0, 2, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [0, 1, 2, 15, 16], [0xFF, 0xFD, 0xFF, 0xDB, 0xC0, 0x50, 0x94, 0xFD]);
        ushort[] expected = [0, 0, 1, 65534, 32768, 32767, 32771, 32767];
        AssertEqual(expected, 4, 2, Hasselblad("X1D", 4, 2, 7, jpeg));
    }

    [Fact]
    public void HasselbladRowsStartFromHalfRangeAgain()
    {
        // Two rows of the same flat value: each starts from 32768, not from the row above.
        ushort[] image = [.. Enumerable.Repeat((ushort)40000, 16)];
        AssertEqual(image, 8, 2, Hasselblad("X1D", 8, 2, 7, HasselbladJpeg(image, 8, 2)));
    }

    [Fact]
    public void HasselbladDataCutShortIsCorrupt()
    {
        const int Width = 64, Height = 12;
        byte[] jpeg = HasselbladJpeg(Image(Width, Height, 16, 2), Width, Height);
        byte[] file = Hasselblad("X1D", Width, Height, 7, jpeg[..(jpeg.Length / 2)]);
        AssertDamaged(file);
    }

    [Fact]
    public void HasselbladCategoryPastSixteenIsCorrupt()
    {
        // A table that names category 17, which no 16-bit difference has: the stream is damaged, not a reason to read on.
        byte[] jpeg = HasselbladStream(4, 2, [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [17], new byte[64]);
        AssertDamaged(Hasselblad("X1D", 4, 2, 7, jpeg));
    }

    [Fact]
    public void HasselbladOddWidthIsNotSupported()
    {
        byte[] jpeg = HasselbladStream(5, 2, [0, 2, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [0, 1, 2, 15, 16], new byte[32]);
        Assert.ThrowsAny<NotSupportedException>(() => Raster.Load<Gray16>(Hasselblad("X1D", 5, 2, 7, jpeg), Context, Mosaic).Dispose());
    }

    [Fact]
    public void UncompressedHasselbladTakesItsLevelsAndCropFromTheFile()
    {
        const int Width = 48, Height = 32;
        ushort[] image = Image(Width, Height, 16, 3);
        byte[] data = new byte[image.Length * 2];
        for (int i = 0; i < image.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), image[i]);
        }

        byte[] file = Hasselblad("Test 9000", Width, Height, 1, data, crop: (6, 4, 36, 24));
        AssertEqual(image, Width, Height, file);
        using Raster raster = Raster.Load(file, Context, Mosaic);
        RawDetails details = Assert.IsType<RawDetails>(raster.Metadata.FormatDetails);
        // The raw IFD has no CFAPattern: RGGB from the sensor's origin.
        Assert.Equal("RGGB", details.CfaPattern);
        Assert.Equal([256.0], details.BlackLevels);
        // 16-bit Hasselblad data clip at 96% of full scale whatever the WhiteLevel tag says.
        Assert.Equal([62914.0], details.WhiteLevels);
        Assert.Equal((6, 4, 36, 24), (details.CropArea.X, details.CropArea.Y, details.CropArea.Width, details.CropArea.Height));
        Assert.Equal([0.5, 1, 0.75], details.AsShotNeutral.Select(v => Math.Round(v, 6)));
    }

    [Fact]
    public void AnFffTakesItsColourFromTheHeaderItCarries()
    {
        const int Width = 16, Height = 8;
        double[] matrix = [0.5, -0.1, 0, -0.2, 1.2, 0.1, 0, 0.2, 0.6];
        TiffBuilder.Ifd original = new();
        original.Tags.AddRange([TiffTag.Ascii(271, "Hasselblad"), TiffTag.Ascii(272, "Test 9000"), TiffTag.SRational(50721, matrix), TiffTag.Short(50778, 21)]);
        byte[] header = TiffBuilder.Write(original);
        byte[] file = Hasselblad("Test 9000", Width, Height, 1, new byte[Width * Height * 2], privateHeader: header);
        Assert.Equal(RawKind.Hasselblad, MakerParser.Detect(file));
        Assert.True(RawTiff.TryHeader(file, out bool bigEndian, out _, out uint first));
        RawFrame frame = MakerParser.Parse(new RawTiff(new RawSource(file, file.Length), bigEndian), first, RawKind.Hasselblad);
        Assert.Equal(matrix, frame.Profile.ColorMatrix1!.Select(v => Math.Round(v, 6)));
        Assert.Equal(21, frame.Profile.Illuminant1);

        // Without the header the camera is unknown and has no matrix.
        byte[] bare = Hasselblad("Test 9000", Width, Height, 1, new byte[Width * Height * 2]);
        RawFrame none = MakerParser.Parse(new RawTiff(new RawSource(bare, bare.Length), false), first, RawKind.Hasselblad);
        Assert.Null(none.Profile.ColorMatrix1);
    }

    [Theory]
    [InlineData("Hasselblad", "Hasselblad")]
    [InlineData("HASSELBLAD", "Hasselblad")]
    [InlineData("SEIKO EPSON CORP.", "Erf")]
    [InlineData("EPSON", "Erf")]
    [InlineData("Mamiya", "Mef")]
    [InlineData("MAMIYA-OP Co.,Ltd.", "Mef")]
    public void MakesTellTheFormatsApart(string make, string kind)
    {
        Assert.Equal(Enum.Parse<RawKind>(kind), MakerParser.Detect(Hasselblad("X1D", 8, 4, 1, new byte[64], make: make)));
    }

    [Theory]
    [InlineData("EPSON", false)]
    [InlineData("SEIKO EPSON CORP.", true)]
    [InlineData("Mamiya", false)]
    [InlineData("Hasselblad", true)]
    [InlineData("Hasselblad", true, "Lunar")]
    [InlineData("HASSELBLAD", false, "Stellar")]
    [InlineData("Hasselblad", true, "HV")]
    [InlineData("Hasselblad", false, "Lusso")]
    [InlineData("NIKON CORPORATION", false)]
    [InlineData("Nikon", true)]
    [InlineData("SONY", true)]
    [InlineData("SAMSUNG", false)]
    [InlineData("SAMSUNG TECHWIN", true)]
    [InlineData("PENTAX Corporation", false)]
    [InlineData("RICOH IMAGING COMPANY, LTD.", true)]
    public void AnOrdinaryTiffFromTheseMakersStaysATiff(string make, bool namesItsSubfileType, string? model = null)
    {
        TiffBuilder.Ifd picture = new();
        picture.Tags.AddRange([TiffTag.Long(256, 4), TiffTag.Long(257, 2), TiffTag.Short(258, 8, 8, 8), TiffTag.Short(259, 1),
            TiffTag.Short(262, 2), TiffTag.Ascii(271, make), TiffTag.Short(277, 3), TiffTag.Long(278, 2)]);
        if (namesItsSubfileType)
        {
            picture.Tags.Add(TiffTag.Long(254, 0));
        }

        if (model is not null)
        {
            picture.Tags.Add(TiffTag.Ascii(272, model));
        }

        picture.Units.Add([.. Enumerable.Range(0, 24).Select(i => (byte)(i * 10))]);
        byte[] file = TiffBuilder.Write(picture);
        Assert.Null(MakerParser.Detect(file));
        using Raster<Rgb8> raster = Raster.Load<Rgb8>(file, Context);
        Assert.Equal((4, 2), (raster.Width, raster.Height));
        Assert.Equal(new Rgb8(30, 40, 50), raster.Row(0)[1]);
    }

    [Theory]
    [InlineData("NIKON", 0x828E, 0)]
    [InlineData("NIKON", 259, 34713)]
    [InlineData("SONY", 259, 32767)]
    [InlineData("SAMSUNG", 259, 32770)]
    [InlineData("PENTAX", 259, 65535)]
    public void ARawImageInTheFirstDirectoryIsStillTheMakersRaw(string make, int tag, int value)
    {
        TiffBuilder.Ifd picture = new();
        picture.Tags.AddRange([TiffTag.Long(256, 4), TiffTag.Long(257, 2), TiffTag.Short(258, 12), TiffTag.Ascii(271, make)]);
        picture.Tags.Add(TiffTag.Short((ushort)tag, (ushort)value));

        Assert.NotNull(MakerParser.Detect(TiffBuilder.Write(picture)));
    }

    [Theory]
    [InlineData("Hasselblad X2D 100C", "X2D 100C")]
    [InlineData("Hasselblad CFV-50c", "CFV-50c")]
    [InlineData("Hasselblad H4D-40", "H4D-40")]
    public void HasselbladModelsInTheTableMatchHoweverTheFileSpellsThem(string a, string b)
    {
        RawCameraEntry? first = RawCameraTable.Find("Hasselblad", a);
        Assert.NotNull(first);
        Assert.Same(first, RawCameraTable.Find("Hasselblad", b));
    }

    [Fact]
    public void TheFormatListsTheNewExtensions()
    {
        foreach (string extension in new[] { "erf", "mef", "3fr", "fff" })
        {
            Assert.Contains(extension, RawFormat.Info.Extensions);
        }
    }

    /// <summary>Writes the raw fuzz target's Epson, Mamiya and Hasselblad seeds (tests/images/fuzz/raw-seeds) when EGAMI_WRITE_SEEDS names a folder.</summary>
    [Fact]
    public void WritesTheFuzzSeedsOnRequest()
    {
        string? folder = Environment.GetEnvironmentVariable("EGAMI_WRITE_SEEDS");
        Assert.SkipUnless(folder is { Length: > 0 }, "Set EGAMI_WRITE_SEEDS to a folder to write the ERF, MEF and 3FR fuzz seeds.");
        ushort[] big = Image(64, 8, 16, 1);
        big[0] = 0;
        big[2] = 32768;
        big[4] = 65535;
        File.WriteAllBytes(Path.Combine(folder!, "hasselblad-predictor8.3fr"), Hasselblad("X1D", 64, 8, 7, HasselbladJpeg(big, 64, 8)));
        File.WriteAllBytes(Path.Combine(folder!, "hasselblad-uncompressed.3fr"), Hasselblad("Test 9000", 48, 32, 1, new byte[48 * 32 * 2], crop: (6, 4, 36, 24)));
        ushort[] small = Image(40, 8, 12, 4);
        File.WriteAllBytes(Path.Combine(folder!, "epson-blocks.erf"), Erf(40, 8, EpsonBlocks(small, 40, 8), black: [61, 64, 63, 60], picture: (20, 6), preview: Jpeg(16, 12, (128, 128, 128), repaired: true)));
        File.WriteAllBytes(Path.Combine(folder!, "mamiya-packed.mef"), Mef(32, 16, new byte[32 * 16 * 3 / 2], 16, 8, 6));
    }

    [Theory]
    [InlineData(40, 4)]
    [InlineData(64, 5)]
    [InlineData(37, 3)]
    public void ErfBlocksRoundTrip(int width, int height)
    {
        ushort[] image = Image(width, height, 12, 4);
        AssertEqual(image, width, height, Erf(width, height, EpsonBlocks(image, width, height)));
    }

    [Fact]
    public void ErfTakesItsLevelsCropAndPreviewFromTheMakerNote()
    {
        const int Width = 340, Height = 260;
        ushort[] image = Image(Width, Height, 12, 5);
        byte[] file = Erf(Width, Height, EpsonBlocks(image, Width, Height), black: [61, 64, 63, 60], picture: (320, 240), preview: Jpeg(160, 120, (128, 128, 128), repaired: false));
        using Raster raster = Raster.Load(file, Context, Mosaic);
        RawDetails details = Assert.IsType<RawDetails>(raster.Metadata.FormatDetails);
        Assert.Equal("RGGB", details.CfaPattern);
        Assert.Equal([61.0, 64, 63, 60], details.BlackLevels);
        Assert.Equal([4095.0], details.WhiteLevels);
        Assert.Equal((20, 12, 320, 240), (details.CropArea.X, details.CropArea.Y, details.CropArea.Width, details.CropArea.Height));
        Assert.Equal([new RawPreview(160, 120, RawPreviewKind.Jpeg)], details.Previews);

        // The preview's first byte is stored as EE; it still loads.
        using Raster<Rgb8> preview = Raster.Load<Rgb8>(file, Context, new RawReaderOptions { Output = RawOutput.Preview, PreviewIndex = 0 });
        Assert.Equal((160, 120), (preview.Width, preview.Height));
        Assert.True(Math.Abs(preview.Row(60)[80].G - 128) < 4);
    }

    [Fact]
    public void ErfWhiteBalanceIsMeasuredFromThePreviewsNeutralPixels()
    {
        const int Width = 340, Height = 260;
        // Red 1000, green 2000, blue 1500 above a black of 64 under a gray preview: neutral 0.5, 1, 0.75.
        ushort[] image = ColourImage(Width, Height, 1064, 2064, 1564);
        byte[] file = Erf(Width, Height, EpsonBlocks(image, Width, Height), black: [64, 64, 64, 64], picture: (320, 240), preview: Jpeg(160, 120, (128, 128, 128), repaired: false));
        using Raster raster = Raster.Load(file, Context, new RawReaderOptions { Output = RawOutput.HalfSize, ColorNoiseReduction = 0, LensCorrections = false });
        RawDetails details = Assert.IsType<RawDetails>(raster.Metadata.FormatDetails);
        Assert.Equal([2.0, 1, Math.Round(4.0 / 3, 3)], details.WhiteBalance.Select(v => Math.Round(v / details.WhiteBalance[1], 3)));
        Assert.DoesNotContain(raster.Metadata.Warnings, w => w.Id == "Raw.WhiteBalanceDaylight");
    }

    [Fact]
    public void ErfWithoutNeutralPixelsFallsBackToDaylightAndWarns()
    {
        const int Width = 340, Height = 260;
        ushort[] image = ColourImage(Width, Height, 1064, 2064, 1564);
        byte[] file = Erf(Width, Height, EpsonBlocks(image, Width, Height), black: [64, 64, 64, 64], picture: (320, 240), preview: Jpeg(160, 120, (220, 40, 40), repaired: false));
        using Raster raster = Raster.Load(file, Context, new RawReaderOptions { Output = RawOutput.HalfSize, ColorNoiseReduction = 0, LensCorrections = false });
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Raw.WhiteBalanceDaylight");
    }

    [Fact]
    public void ErfCutShortIsCorrupt()
    {
        const int Width = 40, Height = 6;
        byte[] data = EpsonBlocks(Image(Width, Height, 12, 6), Width, Height);
        AssertDamaged(Erf(Width, Height, data[..(data.Length / 2)]));
    }

    [Fact]
    public void ErfPreviewWithoutItsDamageIsLeftAlone()
    {
        byte[] whole = Jpeg(16, 16, (10, 20, 30), repaired: true);
        Assert.Same(whole, RawJpeg.Repaired(whole).ToArray().Length == whole.Length && RawJpeg.Repaired(whole).Span[0] == 0xFF ? whole : null);
        byte[] damaged = [.. whole];
        damaged[0] = 0xEE;
        ReadOnlyMemory<byte> fixedUp = RawJpeg.Repaired(damaged);
        Assert.Equal(0xFF, fixedUp.Span[0]);
        Assert.Equal(0xEE, damaged[0]);
    }

    [Fact]
    public void MefReadsTiffPackedTwelveBitDataAndCentresTheCropOnItsPreview()
    {
        const int Width = 172, Height = 132;
        ushort[] image = Image(Width, Height, 12, 7);
        byte[] file = Mef(Width, Height, TiffPacked12(image), previewWidth: 40, previewHeight: 30);
        AssertEqual(image, Width, Height, file);
        using Raster raster = Raster.Load(file, Context, Mosaic);
        RawDetails details = Assert.IsType<RawDetails>(raster.Metadata.FormatDetails);
        Assert.Equal("RGGB", details.CfaPattern);
        Assert.Equal([4095.0], details.WhiteLevels);
        Assert.Equal((6, 6, 160, 120), (details.CropArea.X, details.CropArea.Y, details.CropArea.Width, details.CropArea.Height));
        Assert.Contains(details.Previews, p => (p.Width, p.Height) == (40, 30));
    }

    [Fact]
    public void MefTakesItsOrientationFromTheRawIfd()
    {
        const int Width = 172, Height = 132;
        byte[] file = Mef(Width, Height, TiffPacked12(Image(Width, Height, 12, 8)), previewWidth: 40, previewHeight: 30, orientation: 6);
        Assert.Equal((ImageOrientation)6, Raster.Probe(file, Context).Orientation);
    }

    /// <summary>Strict loading of damaged data throws; lenient loading reads what there is and warns.</summary>
    [Fact]
    public void AnErfOfAnUnlistedBodyWithoutAPictureSizeDevelopsWholly()
    {
        const int Width = 40, Height = 6;
        byte[] file = Erf(Width, Height, EpsonBlocks(Image(Width, Height, 12, 9), Width, Height));
        "R-X9z"u8.CopyTo(file.AsSpan(file.AsSpan().IndexOf("R-D1s"u8)));
        RasterInfo info = Raster.Probe(file, Context);
        Assert.Equal((Width, Height), (info.Width, info.Height));
    }

    [Fact]
    public void AMefWithoutASmallPreviewDevelopsWholly()
    {
        const int Width = 172, Height = 132;
        byte[] file = Mef(Width, Height, TiffPacked12(Image(Width, Height, 12, 10)), previewWidth: Width, previewHeight: Height);
        RasterInfo info = Raster.Probe(file, Context);
        Assert.Equal((Width, Height), (info.Width, info.Height));
    }

    [Fact]
    public void APreviewPastTheLimitsDoesNotFailTheDevelop()
    {
        const int Width = 340, Height = 260;
        ushort[] image = ColourImage(Width, Height, 1064, 2064, 1564);
        byte[] file = Erf(Width, Height, EpsonBlocks(image, Width, Height), black: [64, 64, 64, 64], picture: (320, 240), preview: Jpeg(400, 300, (128, 128, 128), repaired: false));
        EgamiContext small = Context with { Limits = SafetyLimits.Default with { MaxPixels = 100_000 } };
        using Raster raster = Raster.Load(file, small, new RawReaderOptions { ColorNoiseReduction = 0, LensCorrections = false });
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Raw.WhiteBalanceDaylight");
    }

    [Fact]
    public void ADamagedPreviewDoesNotFailTheDevelop()
    {
        const int Width = 340, Height = 260;
        ushort[] image = ColourImage(Width, Height, 1064, 2064, 1564);
        byte[] damaged = Jpeg(320, 240, (200, 120, 80), repaired: false);

        // The frame header stays, so the preview has its size; the scan asks for Huffman tables that were never given.
        int scan = damaged.AsSpan().IndexOf([(byte)0xFF, (byte)0xDA]);
        Assert.True(scan > 0);
        damaged[scan + 6] = 0x33;
        byte[] file = Erf(Width, Height, EpsonBlocks(image, Width, Height), black: [64, 64, 64, 64], picture: (320, 240), preview: damaged);
        using Raster raster = Raster.Load(file, Context, new RawReaderOptions { ColorNoiseReduction = 0, LensCorrections = false });
        RawDetails details = Assert.IsType<RawDetails>(raster.Metadata.FormatDetails);
        Assert.Contains(details.Previews, p => (p.Width, p.Height) == (320, 240));
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Raw.WhiteBalanceDaylight");
    }

    [Fact]
    public void ADngSavedFromAMosaicKeepsTheColourOfItsBacksSize()
    {
        const int Width = 7224, Height = 5420;
        byte[] file = Hasselblad("Hasselblad H3D", Width, Height, 1, new byte[Width * Height * 2]);
        using MemoryStream saved = new();
        using (Raster<Gray16> mosaic = Raster.Load<Gray16>(file, Context, Mosaic))
        {
            Assert.Equal("Hasselblad 39-Coated", Assert.IsType<RawDetails>(mosaic.Metadata.FormatDetails).ProfileName);
            mosaic.Save(saved, RawFormat.Info, new DngWriterOptions { Preview = DngPreview.None });
        }

        byte[] dng = saved.ToArray();
        Assert.True(RawTiff.TryHeader(dng, out bool bigEndian, out _, out uint first));
        RawIfd written = new RawTiff(new RawSource(dng, dng.Length), bigEndian).ReadIfd(first)!;
        double[] own = RawCameraTable.Find("Hasselblad", "Hasselblad H3D")!.ProfileFor(Width, Height).ColorMatrix1!;
        Assert.Equal(own.Select(v => Math.Round(v, 3)), written.Doubles(RawTags.ColorMatrix1, 12)!.Select(v => Math.Round(v, 3)));
    }

    [Fact]
    public void ABlackAndWhitePreviewGivesNoWhiteBalance()
    {
        const int Width = 340, Height = 260;
        ushort[] image = ColourImage(Width, Height, 1064, 2064, 1564);
        byte[] file = Erf(Width, Height, EpsonBlocks(image, Width, Height), black: [64, 64, 64, 64], picture: (320, 240), preview: GrayRamp(160, 120));
        using Raster raster = Raster.Load(file, Context, new RawReaderOptions { ColorNoiseReduction = 0, LensCorrections = false });
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Raw.WhiteBalanceDaylight");
    }

    [Fact]
    public void AMefPictureSaysTheRawImagesOrientation()
    {
        const int Width = 172, Height = 132;
        byte[] file = Mef(Width, Height, TiffPacked12(Image(Width, Height, 12, 10)), previewWidth: Width, previewHeight: Height, orientation: 6);
        using Raster raster = Raster.Load(file, Context);
        Assert.Equal(ImageOrientation.Rotate90, Raster.Probe(file, Context).Orientation);
        Assert.Equal(ImageOrientation.Rotate90, raster.Metadata.Exif!.Orientation);
    }

    [Theory]
    [InlineData("Lunar")]
    [InlineData("Stellar")]
    [InlineData("HV")]
    public void ASonyCameraSoldAsHasselbladsIsReadAsSonys(string model)
        => Assert.Equal(RawKind.Arw, MakerParser.Detect(Hasselblad(model, 8, 4, 1, new byte[64], make: "HASSELBLAD")));

    [Fact]
    public void AnFffWhoseMakeLiesPastTheBytesReadIsStillFound()
    {
        // Big-endian: IFD0 at 8 with one tag, the Make, which points past the header; the name stands in it too.
        byte[] header = new byte[2048];
        "MM\0*\0\0\0\x08\0\x01"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(10), 271);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(14), 11);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(18), 70_000);
        "Hasselblad"u8.CopyTo(header.AsSpan(100));
        Assert.Equal(RawKind.Hasselblad, MakerParser.Detect(header));
    }

    [Theory]
    [InlineData("CFV 100C")]
    [InlineData("CFV 100C/Flash Sync")]
    [InlineData("Hasselblad CFV 100C/Electronic Shutter")]
    public void AHasselbladBackIsFoundInEveryShutterMode(string model)
        => Assert.Equal("Hasselblad 100-20-Coated6", RawCameraTable.Find("Hasselblad", model)!.Profile.Name);

    [Fact]
    public void TheCfv50CKeepsItsOwnLine()
    {
        Assert.Equal(-0.25, RawCameraTable.Find("Hasselblad", "CFV-50c")!.Profile.BaselineExposure);
        Assert.Equal(0.26, RawCameraTable.Find("Hasselblad", "CFV-50c/Flash Sync")!.Profile.BaselineExposure);
    }

    [Theory]
    [InlineData(7224, 5420, "Hasselblad 39-Coated")]
    [InlineData(8964, 6716, "Hasselblad 60-Coated")]
    public void TwoBacksUnderOneNameTakeTheColourOfTheirSize(int width, int height, string profile)
        => Assert.Equal(profile, RawCameraTable.Find("Hasselblad", "Hasselblad H3D")!.ProfileFor(width, height).Name);

    [Fact]
    public void ThePatternOfAFileThatGivesNoneStartsAtTheImagesCorner()
    {
        const int Width = 48, Height = 32;
        byte[] file = Hasselblad("X1D", Width, Height, 1, new byte[Width * Height * 2], activeArea: [1, 1, Height, Width]);
        uint first = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4));
        RawFrame frame = MakerParser.Parse(new RawTiff(new RawSource(file, file.Length), false), first, RawKind.Hasselblad);

        Assert.Equal(new byte[] { 0, 1, 1, 2 }, frame.Cfa!.Colors);
    }

    [Theory]
    [InlineData(2, 16)]
    [InlineData(1, 14)]
    public void PredictorEightInAnotherShapeIsDamage(int components, int precision)
    {
        byte[] jpeg = HasselbladStream(4, 2, [0, 2, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], [0, 1, 2, 15, 16], new byte[32]);
        jpeg[6] = (byte)precision;
        if (components == 2)
        {
            jpeg =
            [
                0xFF, 0xD8, 0xFF, 0xC3, 0, 14, (byte)precision, 0, 2, 0, 4, 2, 0, 0x11, 0, 1, 0x11, 0,
                .. jpeg.AsSpan(15, jpeg.Length - 15 - 42),
                0xFF, 0xDA, 0, 10, 2, 0, 0, 1, 0, 8, 0, 0,
                .. new byte[32],
            ];
        }

        Assert.ThrowsAny<InvalidDataException>(() => LosslessJpeg.Open(jpeg, 0, jpeg.Length));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(128)]
    public void AHasselbladMosaicHoldsOneSampleAPixel(int samples)
    {
        byte[] file = Hasselblad("X1D", 32, 24, 1, new byte[32 * 24 * 2 * Math.Min(samples, 16)], samples: samples, whiteLevel: false);
        Assert.Throws<CorruptDataException>(() => Raster.Load(file, Context).Dispose());
    }

    [Fact]
    public void AHasselbladLinearPictureKeepsItsOwnLevelsForEverySample()
    {
        byte[] file = Hasselblad("X1D", 32, 24, 1, new byte[32 * 24 * 3 * 2], samples: 3, photometric: 34892, whiteLevel: false);
        using Raster raster = Raster.Load(file, Context);
        Assert.Equal((32, 24), (raster.Width, raster.Height));
    }

    private static void AssertDamaged(byte[] file)
    {
        Assert.Throws<CorruptDataException>(() => Raster.Load<Gray16>(file, Context, new RawReaderOptions { Output = RawOutput.Mosaic, Recovery = RecoveryMode.Strict }).Dispose());
        using Raster<Gray16> lenient = Raster.Load<Gray16>(file, Context, new RawReaderOptions { Output = RawOutput.Mosaic, Recovery = RecoveryMode.Lenient });
        Assert.Contains(lenient.Metadata.Warnings, w => w.Id.EndsWith("DataDamaged", StringComparison.Ordinal));
    }

    // ----- builders -----

    private static void AssertEqual(ushort[] expected, int width, int height, byte[] file)
    {
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(file, Context, Mosaic);
        Assert.Equal((width, height), (mosaic.Width, mosaic.Height));
        for (int y = 0; y < height; y++)
        {
            Span<Gray16> row = mosaic.Row(y);
            for (int x = 0; x < width; x++)
            {
                Assert.True(expected[(y * width) + x] == row[x].L, $"({x}, {y}): {expected[(y * width) + x]} coded, {row[x].L} decoded");
            }
        }
    }

    /// <summary>A test image: gradients with a hashed texture, every value within <paramref name="bits"/>.</summary>
    private static ushort[] Image(int width, int height, int bits, int seed)
    {
        int max = (1 << bits) - 1;
        ushort[] image = new ushort[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                uint hash = (uint)((x * 73856093) ^ (y * 19349663) ^ (seed * 83492791)) * 2654435761u;
                int v = (x * 5) + (y * 3) + (int)(hash >> (bits == 16 ? 20 : 26)) + (((x / 9) & 1) * (max / 3));
                image[(y * width) + x] = (ushort)(v % (max + 1));
            }
        }

        return image;
    }

    /// <summary>A mosaic of three flat colours on an RGGB pattern.</summary>
    private static ushort[] ColourImage(int width, int height, int red, int green, int blue)
    {
        ushort[] image = new ushort[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                image[(y * width) + x] = (ushort)(((y & 1) == 0 ? ((x & 1) == 0 ? red : green) : ((x & 1) == 0 ? green : blue)));
            }
        }

        return image;
    }

    /// <summary>
    /// A Hasselblad lossless JPEG (selection value 8): one table in which every category has a 5-bit code, entropy data in
    /// little-endian 32-bit words read from the top bit, pairs of samples coded as both categories and then both differences.
    /// </summary>
    private static byte[] HasselbladJpeg(ushort[] samples, int width, int height)
    {
        List<uint> words = [];
        uint current = 0;
        int held = 0;
        void Put(int value, int n)
        {
            for (int b = n - 1; b >= 0; b--)
            {
                current = (current << 1) | (uint)((value >> b) & 1);
                if (++held == 32)
                {
                    words.Add(current);
                    current = 0;
                    held = 0;
                }
            }
        }

        for (int y = 0; y < height; y++)
        {
            int left0 = 32768, left1 = 32768;
            for (int x = 0; x < width; x += 2)
            {
                int[] diffs = new int[2], categories = new int[2];
                for (int k = 0; k < 2; k++)
                {
                    int value = samples[(y * width) + x + k], previous = k == 0 ? left0 : left1;
                    int delta = (value - previous) & 0xFFFF;
                    diffs[k] = delta == 0x8000 ? -32768 : (short)delta;
                    categories[k] = delta == 0x8000 ? 16 : diffs[k] == 0 ? 0 : 32 - int.LeadingZeroCount(Math.Abs(diffs[k]));
                    if (k == 0)
                    {
                        left0 = value;
                    }
                    else
                    {
                        left1 = value;
                    }
                }

                Put(categories[0], 5);
                Put(categories[1], 5);
                for (int k = 0; k < 2; k++)
                {
                    if (categories[k] == 16)
                    {
                        Put(0, 16);
                    }
                    else if (categories[k] > 0)
                    {
                        Put(diffs[k] < 0 ? diffs[k] - 1 : diffs[k], categories[k]);
                    }
                }
            }
        }

        while (held != 0)
        {
            Put(1, 1);
        }

        byte[] entropy = new byte[words.Count * 4];
        for (int i = 0; i < words.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(entropy.AsSpan(i * 4), words[i]);
        }

        byte[] counts = new byte[16];
        counts[4] = 17;
        return HasselbladStream(width, height, counts, [.. Enumerable.Range(0, 17).Select(i => (byte)i)], entropy);
    }

    private static byte[] HasselbladStream(int width, int height, byte[] counts, byte[] values, byte[] entropy)
    {
        List<byte> o = [0xFF, 0xD8, 0xFF, 0xC3, 0, 11, 16, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 1, 0, 0x11, 0];
        o.AddRange([0xFF, 0xC4, 0, (byte)(3 + 16 + values.Length), 0x00]);
        o.AddRange(counts);
        o.AddRange(values);
        o.AddRange([0xFF, 0xDA, 0, 8, 1, 0, 0, 8, 0, 0]);
        o.AddRange(entropy);
        return [.. o];
    }

    /// <summary>A little-endian 3FR: IFD0 with a thumbnail's flag and the colour tags, and the full-size SubIFD with no CFAPattern.</summary>
    private static byte[] Hasselblad(string model, int width, int height, int compression, byte[] data, string make = "Hasselblad", (int X, int Y, int W, int H)? crop = null, byte[]? privateHeader = null, int[]? activeArea = null, int samples = 1, int photometric = 32803, bool whiteLevel = true)
    {
        TiffBuilder.Ifd ifd0 = new();
        ifd0.Tags.AddRange([TiffTag.Long(254, 1), TiffTag.Ascii(271, make), TiffTag.Ascii(272, model), TiffTag.Rational(50728, 0.5, 1, 0.75)]);
        if (privateHeader is not null)
        {
            ifd0.Tags.Add(TiffTag.Undefined(0xC51B, privateHeader));
        }

        TiffBuilder.Ifd raw = new();
        raw.Tags.AddRange([TiffTag.Long(254, 0), TiffTag.Long(256, width), TiffTag.Long(257, height), TiffTag.Short(258, 16), TiffTag.Short(259, compression),
            TiffTag.Short(262, photometric), TiffTag.Short(277, samples), TiffTag.Long(278, height), TiffTag.Rational(50714, 256)]);
        if (whiteLevel)
        {
            raw.Tags.Add(TiffTag.Short(50717, 65535));
        }

        if (crop is { } c)
        {
            raw.Tags.AddRange([TiffTag.Short(50719, c.X, c.Y), TiffTag.Short(50720, c.W, c.H)]);
        }

        if (activeArea is not null)
        {
            raw.Tags.Add(TiffTag.Long(50829, [.. activeArea]));
        }

        raw.Units.Add(data);
        ifd0.SubIfds.Add(raw);
        return TiffBuilder.Write(ifd0);
    }

    /// <summary>Epson's blocks: ten 12-bit samples most significant bit first in 15 bytes, a zero pad byte, rows padded to whole blocks.</summary>
    private static byte[] EpsonBlocks(ushort[] image, int width, int height)
    {
        int blocks = (width + 9) / 10;
        byte[] data = new byte[blocks * 16 * height];
        for (int y = 0; y < height; y++)
        {
            for (int b = 0; b < blocks; b++)
            {
                Span<byte> block = data.AsSpan(((y * blocks) + b) * 16, 16);
                for (int k = 0; k < 10; k++)
                {
                    int x = (b * 10) + k;
                    int v = x < width ? image[(y * width) + x] : 0;
                    int bit = k * 12, i = bit >> 3;
                    if ((bit & 7) == 0)
                    {
                        block[i] = (byte)(v >> 4);
                        block[i + 1] |= (byte)((v & 15) << 4);
                    }
                    else
                    {
                        block[i] |= (byte)(v >> 8);
                        block[i + 1] = (byte)v;
                    }
                }
            }
        }

        return data;
    }

    /// <summary>
    /// A big-endian ERF: IFD0, a raw SubIFD of compression 32769, and the Exif IFD's maker note ("EPSON", then an IFD whose
    /// offsets count from the file's start) with the black levels, picture size and a preview JPEG appended to the file.
    /// </summary>
    private static byte[] Erf(int width, int height, byte[] data, int[]? black = null, (int W, int H)? picture = null, byte[]? preview = null)
    {
        TiffBuilder.Ifd ifd0 = new();
        ifd0.Tags.AddRange([TiffTag.Long(254, 1), TiffTag.Ascii(271, "SEIKO EPSON CORP."), TiffTag.Ascii(272, "R-D1s")]);
        TiffBuilder.Ifd raw = new();
        raw.Tags.AddRange([TiffTag.Long(254, 0), TiffTag.Long(256, width), TiffTag.Long(257, height), TiffTag.Short(258, 12), TiffTag.Short(259, 32769),
            TiffTag.Short(262, 32803), TiffTag.Short(277, 1), TiffTag.Long(278, height), TiffTag.Short(33421, 2, 2), TiffTag.Bytes(33422, 0, 1, 1, 2)]);
        raw.Units.Add(data);
        ifd0.SubIfds.Add(raw);
        int noteLength = 8 + 2 + (12 * 4) + 4 + 16;
        byte[] placeholder = new byte[noteLength];
        placeholder.AsSpan().Fill(0xA5);
        TiffBuilder.Ifd exif = new();
        exif.Tags.Add(TiffTag.Undefined(0x927C, placeholder));
        ifd0.Exif = exif;
        byte[] file = TiffBuilder.Write(ifd0, bigEndian: true);
        int at = file.AsSpan().IndexOf(placeholder);
        Assert.True(at > 0);
        int previewAt = file.Length;
        byte[] note = new byte[noteLength];
        "EPSON\0\x01\0"u8.CopyTo(note);
        int p = 8;
        void U16(int v) { BinaryPrimitives.WriteUInt16BigEndian(note.AsSpan(p), (ushort)v); p += 2; }
        void U32(long v) { BinaryPrimitives.WriteUInt32BigEndian(note.AsSpan(p), (uint)v); p += 4; }
        U16(4);
        (int W, int H) size = picture ?? (0, 0);
        U16(0x020B); U16(4); U32(1); U32(size.W);
        U16(0x020C); U16(4); U32(1); U32(size.H);
        U16(0x0280); U16(1); U32(preview?.Length ?? 0); U32(preview is null ? 0 : previewAt);
        U16(0x0401); U16(4); U32(4); U32(at + 8 + 2 + (12 * 4) + 4);
        U32(0);
        foreach (int v in black ?? [0, 0, 0, 0])
        {
            U32(v);
        }

        note.CopyTo(file, at);
        return preview is null ? file : [.. file, .. preview];
    }

    /// <summary>A JPEG of one flat colour; <paramref name="repaired"/> false stores its first byte as 0xEE, as the ERF's preview has it.</summary>
    private static byte[] Jpeg(int width, int height, (int R, int G, int B) colour, bool repaired)
    {
        using Raster<Rgb8> picture = Raster.Create<Rgb8>(width, height);
        for (int y = 0; y < height; y++)
        {
            picture.Row(y).Fill(new Rgb8((byte)colour.R, (byte)colour.G, (byte)colour.B));
        }

        using MemoryStream stream = new();
        picture.Save(stream, JpegFormat.Info);
        byte[] bytes = stream.ToArray();
        if (!repaired)
        {
            bytes[0] = 0xEE;
        }

        return bytes;
    }

    /// <summary>A JPEG of grays from dark to light, its first byte stored as the ERF's preview has it.</summary>
    private static byte[] GrayRamp(int width, int height)
    {
        using Raster<Rgb8> picture = Raster.Create<Rgb8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Rgb8> row = picture.Row(y);
            for (int x = 0; x < width; x++)
            {
                byte gray = (byte)(60 + (x * 160 / width));
                row[x] = new Rgb8(gray, gray, gray);
            }
        }

        using MemoryStream stream = new();
        picture.Save(stream, JpegFormat.Info);
        byte[] bytes = stream.ToArray();
        bytes[0] = 0xEE;
        return bytes;
    }

    /// <summary>TIFF's 12-bit packing: two samples in three bytes, the first in the top 12 bits.</summary>
    private static byte[] TiffPacked12(ushort[] image)
    {
        byte[] data = new byte[image.Length * 3 / 2];
        for (int i = 0, p = 0; i + 1 < image.Length; i += 2, p += 3)
        {
            data[p] = (byte)(image[i] >> 4);
            data[p + 1] = (byte)(((image[i] & 15) << 4) | (image[i + 1] >> 8));
            data[p + 2] = (byte)image[i + 1];
        }

        return data;
    }

    /// <summary>A big-endian MEF: IFD0 with a thumbnail, the raw SubIFD (uncompressed 12 bits) and an uncompressed RGB preview SubIFD.</summary>
    private static byte[] Mef(int width, int height, byte[] data, int previewWidth, int previewHeight, int orientation = 1)
    {
        TiffBuilder.Ifd ifd0 = new();
        ifd0.Tags.AddRange([TiffTag.Long(254, 1), TiffTag.Ascii(271, "Mamiya"), TiffTag.Ascii(272, "ZD")]);
        TiffBuilder.Ifd raw = new();
        raw.Tags.AddRange([TiffTag.Long(254, 0), TiffTag.Long(256, width), TiffTag.Long(257, height), TiffTag.Short(258, 12), TiffTag.Short(259, 1),
            TiffTag.Short(262, 32803), TiffTag.Short(274, orientation), TiffTag.Short(277, 1), TiffTag.Long(278, height), TiffTag.Short(33421, 2, 2), TiffTag.Bytes(33422, 0, 1, 1, 2)]);
        raw.Units.Add(data);
        TiffBuilder.Ifd preview = new();
        preview.Tags.AddRange([TiffTag.Long(254, 1), TiffTag.Long(256, previewWidth), TiffTag.Long(257, previewHeight), TiffTag.Short(258, 8, 8, 8), TiffTag.Short(259, 1),
            TiffTag.Short(262, 2), TiffTag.Short(277, 3), TiffTag.Long(278, previewHeight)]);
        preview.Units.Add(new byte[previewWidth * previewHeight * 3]);
        ifd0.SubIfds.AddRange([raw, preview]);
        return TiffBuilder.Write(ifd0, bigEndian: true);
    }
}
