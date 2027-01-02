using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.JpegXr;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.JpegXr;

/// <summary>Decodes of the small files tools/make-jpegxr-references.py makes, against JxrDecApp's.</summary>
public class JpegXrDecodeTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images", "jpegxr");
    private static readonly string References = Path.Combine(AppContext.BaseDirectory, "reference", "jpegxr");

    public static TheoryData<string> Decodable() =>
        [.. Directory.EnumerateFiles(Images, "*.jxr").Select(f => Path.GetFileNameWithoutExtension(f)).Order()];

    [Theory]
    [MemberData(nameof(Decodable))]
    public void MatchesJxrDecApp(string name)
    {
        byte[] data = Read(name);
        using Raster loaded = Raster.Load(data);
        using RasterDecoder decoder = RasterDecoder.Open(data);
        using Raster rows = decoder.ReadAll();

        AssertMatchesReference(name, loaded);
        AssertMatchesReference(name, rows);
        Assert.Empty(loaded.Metadata.Warnings);
    }

    public static TheoryData<string> Partial() =>
        [.. Directory.EnumerateFiles(Path.Combine(References, "partial-decode"), "*.tif").Select(f => Path.GetFileNameWithoutExtension(f)).Order()];

    // Quarter and sixteenth sizes and regions against JxrDecApp's, and left out bands against its decode of the same picture
    // coded without them.
    [Theory]
    [MemberData(nameof(Partial))]
    public void APartialDecodeMatchesJxrDecApp(string name)
    {
        string[] parts = name.Split('.');
        byte[] data = Read(parts[0]);
        RasterInfo info = Raster.Probe(data);
        JpegXrReaderOptions options = Options(parts[1], info.Width, info.Height);

        using Raster actual = Raster.Load(data, options: options);
        JpegXrReference reference = JpegXrReference.Read(File.ReadAllBytes(Path.Combine(References, "partial-decode", name + ".tif")));

        Assert.Null(JpegXrReference.Compare(actual, reference, (JpegXrDetails)actual.Metadata.FormatDetails!, out int compared, out int channels));
        Assert.Equal(channels, compared);
    }

    // jxrlib's thumbnails are no reference for these: its colors there are not those of its full decode.
    [Theory]
    [InlineData("cmyka32", 0, 4)]
    [InlineData("cmyka32", 0, 16)]
    [InlineData("gray16-lossless", 1, 4)]
    [InlineData("gray16-lossless", 1, 16)]
    public void AReducedLoadHasTheColorsOfTheWholeImage(string name, int shiftBits, int scale)
    {
        byte[] data = Read(name);
        if (shiftBits != 0)
        {
            // SHIFT_BITS is the second byte of a sixteen bit gray image's plane header, after the sixteen byte image header.
            int shiftAt = data.AsSpan().IndexOf("WMPHOTO\0"u8) + 17;
            Assert.Equal((0, 0), (data[shiftAt - 1], data[shiftAt]));
            data[shiftAt] = (byte)shiftBits;
        }

        RasterInfo info = Raster.Probe(data);
        Size size = new((info.Width + scale - 1) / scale, (info.Height + scale - 1) / scale);
        using Raster<Rgba16> whole = Raster.Load<Rgba16>(data);
        using Raster<Rgba16> reduced = Raster.Load<Rgba16>(data, options: new JpegXrReaderOptions { MinimumSize = size });
        Assert.Equal((size.Width, size.Height), (reduced.Width, reduced.Height));

        // Only the reduced pixels made wholly of the image's own: the others take in the padding past its edges.
        (int width, int height) = (info.Width / scale, info.Height / scale);
        (double r, double g, double b, double a) expected = Mean(whole, width * scale, height * scale);
        (double r, double g, double b, double a) actual = Mean(reduced, width, height);
        const double Tolerance = 0.08 * ushort.MaxValue;
        Assert.Equal(expected.r, actual.r, Tolerance);
        Assert.Equal(expected.g, actual.g, Tolerance);
        Assert.Equal(expected.b, actual.b, Tolerance);
        Assert.Equal(expected.a, actual.a, Tolerance);

        static (double R, double G, double B, double A) Mean(Raster<Rgba16> raster, int width, int height)
        {
            double r = 0, g = 0, b = 0, a = 0;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    Rgba16 pixel = raster.Row(y)[x];
                    (r, g, b, a) = (r + pixel.R, g + pixel.G, b + pixel.B, a + pixel.A);
                }
            }

            double count = (double)width * height;
            return (r / count, g / count, b / count, a / count);
        }
    }

    [Theory]
    [MemberData(nameof(Decodable))]
    public void ARegionIsThatPartOfTheWholeAtEveryScale(string name)
    {
        byte[] data = Read(name);
        RasterInfo info = Raster.Probe(data);
        Random random = new(data.Length);
        foreach (int scale in (int[])[1, 4, 16])
        {
            Size scaled = new((info.Width + scale - 1) / scale, (info.Height + scale - 1) / scale);
            if (scale > 1 && (scaled.Width < 2 || scaled.Height < 2))
            {
                continue;
            }

            using Raster<Rgba16> whole = Raster.Load<Rgba16>(data, options: scale > 1 ? new JpegXrReaderOptions { MinimumSize = scaled } : null);
            Assert.Equal((scaled.Width, scaled.Height), (whole.Width, whole.Height));
            for (int i = 0; i < 8; i++)
            {
                int x = random.Next(info.Width / scale);
                int y = random.Next(info.Height / scale);
                Rect part = new(x, y, random.Next(1, (info.Width / scale) - x + 1), random.Next(1, (info.Height / scale) - y + 1));
                Rect stored = new(part.X * scale, part.Y * scale, part.Width * scale, part.Height * scale);

                // A minimum of the part's own size asks for this scale and no further averaging; a single pixel cannot name it.
                if (scale > 1 && (part.Width < 2 || part.Height < 2))
                {
                    continue;
                }

                using Raster<Rgba16> actual = Raster.Load<Rgba16>(data, options: new JpegXrReaderOptions { Region = stored, MinimumSize = scale > 1 ? new Size(part.Width, part.Height) : null });

                Assert.Equal((part.Width, part.Height), (actual.Width, actual.Height));
                for (int row = 0; row < part.Height; row++)
                {
                    Assert.True(whole.Row(part.Y + row).Slice(part.X, part.Width).SequenceEqual(actual.Row(row)), $"Row {row} of {part} at 1/{scale} differs.");
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Decodable))]
    public void APartialReadOfADamagedFileLoadsOrFailsCleanly(string name)
    {
        byte[] data = Read(name);
        RasterInfo info = Raster.Probe(data);
        Random random = new(data.Length + 1);
        for (int i = 0; i < 150; i++)
        {
            byte[] changed = i % 3 == 0 ? data[..random.Next(data.Length)] : [.. data];
            if (i % 3 != 0)
            {
                for (int j = random.Next(1, 4); j > 0; j--)
                {
                    changed[random.Next(changed.Length)] ^= (byte)(1 << random.Next(8));
                }
            }

            JpegXrReaderOptions options = new()
            {
                Bands = (JpegXrBands)random.Next(4),
                Region = i % 2 == 0 ? new Rect(random.Next(info.Width), random.Next(info.Height), random.Next(1, info.Width + 1), random.Next(1, info.Height + 1)) : null,
                MinimumSize = i % 5 < 3 ? new Size(Math.Max(1, info.Width >> random.Next(6)), Math.Max(1, info.Height >> random.Next(6))) : null,
                Recovery = i % 4 == 0 ? RecoveryMode.Strict : RecoveryMode.Lenient,
            };
            try
            {
                using Raster raster = Raster.Load(changed, options: options);
            }
            catch (EgamiException)
            {
            }
            catch (ArgumentOutOfRangeException) when (options.Region is not null)
            {
                // A changed size field can leave the file smaller than the region's corner.
            }
        }
    }

    // Threads change nothing: whole, partial and damaged files give the pixels, or the error, that one thread gives. The files
    // are small, so the pipeline is forced on them.
    [Theory]
    [MemberData(nameof(Decodable))]
    public void SeveralThreadsDecodeAsOne(string name)
    {
        byte[] data = Read(name);
        RasterInfo info = Raster.Probe(data);
        Random random = new(data.Length + 2);
        for (int i = 0; i < 60; i++)
        {
            byte[] file = data;
            if (i >= 12)
            {
                file = i % 3 == 0 ? data[..random.Next(data.Length / 2, data.Length)] : [.. data];
                for (int j = i % 3 == 0 ? 0 : random.Next(1, 4); j > 0; j--)
                {
                    file[random.Next(file.Length / 4, file.Length)] ^= (byte)(1 << random.Next(8));
                }
            }

            JpegXrReaderOptions options = new()
            {
                Bands = i % 4 == 3 ? (JpegXrBands)random.Next(4) : JpegXrBands.All,
                Region = i % 4 == 1 ? new Rect(random.Next(info.Width), random.Next(info.Height), random.Next(1, info.Width + 1), random.Next(1, info.Height + 1)) : null,
                MinimumSize = i % 4 == 2 ? new Size(Math.Max(1, info.Width / 4), Math.Max(1, info.Height / 4)) : null,
                Recovery = i % 2 == 0 ? RecoveryMode.Lenient : RecoveryMode.Strict,
            };

            Assert.Equal(Decode(file, 1, options), Decode(file, 2 + (i % 4), options with { ForcePipeline = true }));
        }
    }

    // The decode as text: the pixels and warnings, or the error.
    private static string Decode(byte[] data, int threads, JpegXrReaderOptions options)
    {
        EgamiContext context = EgamiContext.Default with { MaxParallelism = threads };
        try
        {
            using Raster<Rgba16> pixels = Raster.Load<Rgba16>(data, context, options);
            StringBuilder text = new($"{pixels.Width}x{pixels.Height} {string.Join(',', pixels.Metadata.Warnings.Select(w => w.Id))} ");
            for (int y = 0; y < pixels.Height; y++)
            {
                text.Append(Convert.ToBase64String(MemoryMarshal.AsBytes(pixels.Row(y))));
            }

            return text.ToString();
        }
        catch (Exception e) when (e is EgamiException or ArgumentOutOfRangeException)
        {
            return e.GetType().Name + ": " + e.Message;
        }
    }

    // The options a partial reference's name stands for.
    private static JpegXrReaderOptions Options(string variant, int width, int height)
    {
        string[] parts = variant.Split('-');
        return parts[0] switch
        {
            "quarter" => new() { MinimumSize = new Size((width + 3) / 4, (height + 3) / 4) },
            "sixteenth" => new() { MinimumSize = new Size((width + 15) / 16, (height + 15) / 16) },
            "noflexbits" => new() { Bands = JpegXrBands.NoFlexbits },
            "nohighpass" => new() { Bands = JpegXrBands.NoHighpass },
            "dconly" => new() { Bands = JpegXrBands.DcOnly },
            _ => new() { Region = new Rect(Number(parts[1]), Number(parts[2]), Number(parts[3]), Number(parts[4])) },
        };
    }

    private static int Number(string text) => int.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [MemberData(nameof(Decodable))]
    public void ProbeGivesTheSizeAndLayout(string name)
    {
        byte[] data = Read(name);
        RasterInfo info = Raster.Probe(data);
        using Raster loaded = Raster.Load(data);

        Assert.Same(JpegXrFormat.Info, info.Format);
        Assert.Equal((loaded.Width, loaded.Height, loaded.Layout), (info.Width, info.Height, info.Layout));
    }

    [Fact]
    public void LoadsIntoAnotherPixelType()
    {
        using Raster<Rgba8> expected = Raster.Load<Rgba8>(Path.Combine(References, "rgb24-444-tiles.png"));
        using Raster<Rgba8> actual = Raster.Load<Rgba8>(Read("rgb24-444-tiles"));

        AssertSamePixels(expected, actual);
    }

    [Fact]
    public void DetailsDescribeTheCoding()
    {
        using Raster tiles = Raster.Load(Read("rgb24-444-tiles"));
        using Raster alpha = Raster.Load(Read("bgra32-planar"));

        JpegXrDetails details = Assert.IsType<JpegXrDetails>(tiles.Metadata.FormatDetails);
        Assert.Equal("24bppRGB", details.PixelFormat);
        Assert.Equal((8, 2, 2, 2), (details.BitDepth, details.Overlap, details.TileColumns, details.TileRows));
        Assert.Equal((JpegXrInternalColor.Yuv444, JpegXrBands.All, JpegXrAlphaStorage.None), (details.ColorCoding, details.Bands, details.AlphaStorage));
        Assert.Equal(JpegXrAlphaStorage.Separate, Assert.IsType<JpegXrDetails>(alpha.Metadata.FormatDetails).AlphaStorage);
    }

    [Fact]
    public void ReadsTheContainersMetadata()
    {
        byte[] xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8.ToArray();
        float resolution = 300;
        byte[] data = WithTags(
            Read("rgb24-444-tiles"),
            (0x02BC, 1, xmp.Length, xmp),
            (0x8773, 7, 6, [1, 2, 3, 4, 5, 6]),
            (0xBC02, 4, 1, BitConverter.GetBytes(4)),
            (0xBC82, 11, 1, BitConverter.GetBytes(resolution)),
            (0xBC83, 11, 1, BitConverter.GetBytes(resolution)));

        using Raster raster = Raster.Load(data);

        Assert.Equal(xmp, raster.Metadata.Xmp.ToArray());
        Assert.Equal([1, 2, 3, 4, 5, 6], raster.Metadata.IccProfile.ToArray());
        Assert.Equal(ImageOrientation.Rotate90, raster.Metadata.Exif!.Orientation);
        Assert.Equal(300, raster.Metadata.Resolution?.X);
        Assert.Equal(ImageOrientation.Rotate90, Raster.Probe(data).Orientation);
        Assert.Equal(xmp, Raster.ReadMetadata(data).Xmp.ToArray());
    }

    [Theory]
    [InlineData("rgb24-420-legacy")]
    [InlineData("rgb24-422-legacy")]
    [InlineData("rgb24-444-legacy")]
    [InlineData("rgb24-columns-legacy")]
    public void ARegionAlongTheBottomOfAnOldStreamMatchesTheWholeImage(string name)
    {
        byte[] data = Read(name);
        using Raster<Rgb8> whole = Raster.Load<Rgb8>(data);
        for (int x = 0; x < whole.Width; x += 8)
        {
            Rect region = new(x, whole.Height - 8, 8, 8);

            using Raster<Rgb8> part = Raster.Load<Rgb8>(data, options: new ReaderOptions { Region = region });

            for (int y = 0; y < part.Height; y++)
            {
                Assert.True(whole.Row(region.Y + y).Slice(x, part.Width).SequenceEqual(part.Row(y)), $"Row {y} of {region} differs.");
            }
        }
    }

    [Theory]
    [InlineData(31)]
    [InlineData(33)]
    [InlineData(127)]
    [InlineData(159)]
    [InlineData(255)]
    public void ADarkChannelBesideABrightOneComesOutDark(int exponent)
    {
        // Fixed point values, the exponent above a mantissa of seven bits: a red one, no green and the smallest of blues.
        int[] values = [exponent << 7, 0, 255, 0];

        JpegXrDecoder.SharedExponent(values, 1, 0);

        Assert.Equal([128, 0, 0, exponent], values);
    }

    [Fact]
    public void TheContainersRotationStaysBesideOtherExifTags()
    {
        byte[] software = "test\0"u8.ToArray();
        byte[] turned = WithTags(Read("rgb24-444-tiles"), (0x0131, 2, software.Length, software), (0xBC02, 4, 1, BitConverter.GetBytes(4)));
        byte[] tagged = WithTags(Read("rgb24-444-tiles"), (0x0112, 3, 1, BitConverter.GetBytes((ushort)6)));

        // The same file with the transformation tag (0xBC02) renamed away.
        byte[] silent = [.. tagged];
        int transformation = silent.AsSpan().LastIndexOf([(byte)0x02, (byte)0xBC, (byte)0x04, (byte)0x00]);
        silent[transformation] = 0x03;

        using Raster raster = Raster.Load(turned);
        using Raster identity = Raster.Load(tagged);
        using Raster untagged = Raster.Load(silent);

        Assert.Equal(ImageOrientation.Rotate90, raster.Metadata.Exif!.Orientation);
        Assert.Equal(ImageOrientation.Rotate90, Raster.ReadMetadata(turned).Exif!.Orientation);
        Assert.True(raster.Metadata.Exif.TryGet(new ExifKey(0x0131, ExifIfd.Primary), out _));

        // The transformation tag, here none, is what the file says; without one, an orientation tag stands.
        Assert.Equal(ImageOrientation.Normal, identity.Metadata.Exif!.Orientation);
        Assert.Equal(ImageOrientation.Rotate90, untagged.Metadata.Exif!.Orientation);

        // Probe says what Load does.
        Assert.Equal(ImageOrientation.Normal, Raster.Probe(new MemoryStream(tagged)).Orientation);
        Assert.Equal(ImageOrientation.Rotate90, Raster.Probe(new MemoryStream(silent)).Orientation);
        Assert.Equal(ImageOrientation.Rotate90, Raster.Probe(new MemoryStream(turned)).Orientation);
    }

    [Fact]
    public void StoredSamplesCountWhatTheDecoderHolds()
    {
        // The samples are 36,864 bytes and the decoder's rows about as many again.
        byte[] data = Read("rgb24-444-tiles");
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 60_000 }, MaxParallelism = 1 };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => SampleImage.Load(data, context));

        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);
    }

    [Fact]
    public void ColorInfoBecomesCodePointsAndLeavesTheSamples()
    {
        byte[] plain = Read("rgb24-444-tiles");
        byte[] data = WithTags(plain, (0xBC05, 1, 4, [9, 16, 0, 1]));

        using Raster expected = Raster.Load(plain);
        using Raster raster = Raster.Load(data);

        AssertSamePixels(expected, raster);
        Assert.Equal(new ColorCodePoints(9, 16, 0, true), raster.Metadata.CodePoints);
        Assert.Equal(new ColorCodePoints(9, 16, 0, true), Raster.ReadMetadata(data).CodePoints);
        Assert.Null(expected.Metadata.CodePoints);
    }

    [Fact]
    public void ColorInfoGivesWayToAProfileAndToTheRules()
    {
        (ushort, ushort, int, byte[]) color = (0xBC05, 1, 4, [1, 13, 0, 1]);
        using Raster profiled = Raster.Load(WithTags(Read("rgb24-444-tiles"), color, (0x8773, 7, 6, [1, 2, 3, 4, 5, 6])));
        using Raster shared = Raster.Load(WithTags(Read("rgbe"), color));
        using Raster shortened = Raster.Load(WithTags(Read("rgb24-444-tiles"), (0xBC05, 1, 3, [1, 13, 0])));

        Assert.Null(profiled.Metadata.CodePoints);
        Assert.Null(shared.Metadata.CodePoints);
        Assert.Null(shortened.Metadata.CodePoints);
    }

    [Theory]
    [InlineData("bw", "BlackWhite", typeof(Gray8))]
    [InlineData("gray16fixed", "16bppGrayFixedPoint", typeof(GrayF32))]
    [InlineData("gray16half", "16bppGrayHalf", typeof(GrayF32))]
    [InlineData("gray32fixed", "32bppGrayFixedPoint", typeof(GrayF32))]
    [InlineData("gray32float", "32bppGrayFloat", typeof(GrayF32))]
    [InlineData("rgb555", "16bppBGR555", typeof(Bgr555))]
    [InlineData("rgb565", "16bppBGR565", typeof(Bgr565))]
    [InlineData("rgb101010", "32bppRGB101010", typeof(Rgb10A2))]
    [InlineData("rgb48fixed", "48bppRGBFixedPoint", typeof(RgbF32))]
    [InlineData("rgb48half", "48bppRGBHalf", typeof(RgbaF16))]
    [InlineData("rgb96fixed", "96bppRGBFixedPoint", typeof(RgbF32))]
    [InlineData("rgb128float", "128bppRGBFloat", typeof(RgbF32))]
    [InlineData("rgbe", "32bppRGBE", typeof(RgbF32))]
    [InlineData("rgba64fixed", "64bppRGBAFixedPoint", typeof(RgbaF32))]
    [InlineData("rgba64half", "64bppRGBAHalf", typeof(RgbaF16))]
    [InlineData("rgba128fixed", "128bppRGBAFixedPoint", typeof(RgbaF32))]
    [InlineData("rgba128float", "128bppRGBAFloat", typeof(RgbaF32))]
    [InlineData("cmyka32", "40bppCMYKAlpha", typeof(Cmyk8))]
    public void LoadsAsThePixelTypeOfItsFormat(string name, string format, Type pixel)
    {
        using Raster raster = Raster.Load(Read(name));

        Assert.Equal(format, Assert.IsType<JpegXrDetails>(raster.Metadata.FormatDetails).PixelFormat);
        Assert.Equal(pixel, raster.GetType().GenericTypeArguments[0]);
        bool linear = pixel == typeof(GrayF32) || pixel == typeof(RgbF32) || pixel == typeof(RgbaF32) || pixel == typeof(RgbaF16);
        Assert.Equal(linear, raster.Metadata.ColorSpace == ColorSpaceHint.Linear);
    }

    [Fact]
    public void RawComponentsKeepWhatColorDrops()
    {
        byte[] data = Read("cmyka32");
        JpegXrReaderOptions raw = new() { Components = JpegXrComponents.Raw };

        NotSupportedException error = Assert.Throws<NotSupportedException>(() => Raster.Load(data, options: raw));
        SampleImage samples = SampleImage.Load(data);

        Assert.Contains("SampleImage.Load", error.Message);
        Assert.Equal(5, samples.Components.Count);
    }

    [Fact]
    public void StoredSamplesKeepFixedPointAndRefuseFloats()
    {
        SampleImage samples = SampleImage.Load(Read("rgb48fixed"));

        Assert.All(samples.Components, c => Assert.Equal((16, true), (c.Precision, c.IsSigned)));
        Assert.Throws<NotSupportedException>(() => SampleImage.Load(Read("rgb128float")));
    }

    [Fact]
    public void YccConvertsToRgbUnlessRawIsAsked()
    {
        // No encoder here writes YCC files: an RGB one is relabelled, which leaves its Y, Cb and Cr as they are.
        byte[] data = AsYcc444(Read("rgb24-444-tiles"));
        using Raster<Rgb8> stored = Raster.Load<Rgb8>(data, options: new JpegXrReaderOptions { Components = JpegXrComponents.Raw });
        using Raster<Rgb8> color = Raster.Load<Rgb8>(data);

        Assert.Equal(SampleColor.YCbCr, SampleImage.Load(data).Color);
        for (int y = 0; y < color.Height; y++)
        {
            for (int x = 0; x < color.Width; x++)
            {
                (double luma, double cb, double cr) = (stored.Row(y)[x].R, stored.Row(y)[x].G - 128, stored.Row(y)[x].B - 128);
                Assert.InRange(color.Row(y)[x].R - Math.Clamp(luma + (1.402 * cr), 0, 255), -1, 1);
                Assert.InRange(color.Row(y)[x].G - Math.Clamp(luma - (0.344136 * cb) - (0.714136 * cr), 0, 255), -1, 1);
                Assert.InRange(color.Row(y)[x].B - Math.Clamp(luma + (1.772 * cb), 0, 255), -1, 1);
            }
        }
    }

    [Theory]
    [InlineData("rgb24-444-tiles")]
    [InlineData("bgra32-planar")]
    public void AJpxFileHoldsTheSamePixels(string name)
    {
        byte[] xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8.ToArray();
        byte[] data = Jpx(Read(name), xmp);

        using Raster loaded = Raster.Load(data);

        AssertMatchesReference(name, loaded);
        Assert.Same(JpegXrFormat.Info, Raster.Probe(data).Format);
        Assert.Equal(xmp, loaded.Metadata.Xmp.ToArray());
        Assert.Equal(name == "bgra32-planar" ? "32bppRGBA" : "24bppRGB", Assert.IsType<JpegXrDetails>(loaded.Metadata.FormatDetails).PixelFormat);
    }

    [Fact]
    public void ABadJpxFileLoadsOrFailsCleanly()
    {
        byte[] data = Jpx(Read("bgra32-planar"), []);
        for (int length = 0; length < data.Length; length += 7)
        {
            LoadOrFail(data.AsSpan(0, length).ToArray());
        }

        for (int i = 0; i < 160; i++)
        {
            byte[] changed = [.. data];
            changed[i] ^= 0x41;
            LoadOrFail(changed);
        }
    }

    [Theory]
    [InlineData("rgb24-444-tiles")]
    [InlineData("bgra32-planar")]
    public void ACutFileFailsStrictly(string name)
    {
        byte[] data = Read(name);

        CorruptDataException error = Assert.Throws<CorruptDataException>(() => Raster.Load(data.AsMemory(0, data.Length * 2 / 3), options: new ReaderOptions { Recovery = RecoveryMode.Strict }));

        Assert.True(error.IsTruncation);
    }

    [Fact]
    public void ACutFileKeepsWhatWasDecodedWhenLenient()
    {
        byte[] data = Read("rgb24-444-tiles");

        using Raster raster = Raster.Load(data.AsMemory(0, data.Length * 2 / 3), options: new ReaderOptions { Recovery = RecoveryMode.Lenient });

        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "JpegXr.Truncated");
    }

    [Theory]
    [MemberData(nameof(Decodable))]
    public void EveryCutAndChangedFileLoadsOrFailsCleanly(string name)
    {
        byte[] data = Read(name);
        int step = Math.Max(1, data.Length / 64);
        for (int length = 0; length < data.Length; length += step)
        {
            LoadOrFail(data.AsSpan(0, length).ToArray());
        }

        Random random = new(data.Length);
        for (int i = 0; i < 200; i++)
        {
            byte[] changed = [.. data];
            for (int j = random.Next(1, 4); j > 0; j--)
            {
                changed[random.Next(changed.Length)] ^= (byte)(1 << random.Next(8));
            }

            LoadOrFail(changed);
        }
    }

    // One thread, and the pipeline, which adds the planes its parser has of its own.
    [Theory]
    [InlineData(1, 12_000)]
    [InlineData(4, 18_000)]
    [Trait("Category", "Allocation")]
    public void AWarmLoadAllocatesNothingThatGrowsWithTheImage(int threads, int budget)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        EgamiContext context = EgamiContext.Default with { MaxParallelism = threads };
        JpegXrReaderOptions options = new() { ForcePipeline = threads > 1 };
        long small = Allocated(Read("rgb24-no-highpass"), context, options);
        long large = Allocated(Read("rgb24-budget"), context, options);
        TestContext.Current.TestOutputHelper?.WriteLine($"32 x 32: {small:N0} bytes; 384 x 256: {large:N0} bytes");

        // 96 times the pixels: the planes, lines and raster are pooled, so only the headers and objects are left.
        Assert.True(large < small + 1_000, $"{large:N0} bytes for the large image, {small:N0} for the small one.");
        Assert.True(large < budget, $"{large:N0} bytes, over the budget of {budget:N0}.");
    }

    [Fact]
    [Trait("Category", "Allocation")]
    public void AWarmLoadOfEveryFormatStaysInBudget()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        foreach (string file in Directory.EnumerateFiles(Images, "*.jxr").Order())
        {
            byte[] data = File.ReadAllBytes(file);
            Raster.Load(data).Dispose();
            long fewest = long.MaxValue;
            for (int i = 0; i < 5; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                Raster.Load(data).Dispose();
                fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"{Path.GetFileNameWithoutExtension(file)}: {fewest:N0} bytes");
            Assert.True(fewest < 20_000, $"{Path.GetFileName(file)}: {fewest:N0} bytes, over the budget of 20,000.");
        }
    }

    private static long Allocated(byte[] data, EgamiContext context, JpegXrReaderOptions options)
    {
        Raster.Load<Rgb8>(data, context, options).Dispose();
        long fewest = long.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Raster.Load<Rgb8>(data, context, options).Dispose();
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return fewest;
    }

    private static void LoadOrFail(byte[] data)
    {
        foreach (RecoveryMode recovery in (RecoveryMode[])[RecoveryMode.Lenient, RecoveryMode.Strict])
        {
            try
            {
                using Raster raster = Raster.Load(data, options: new ReaderOptions { Recovery = recovery });
            }
            catch (EgamiException)
            {
            }
        }
    }

    // The file with its directory rewritten at the end, the given tags added or replaced.
    private static byte[] WithTags(byte[] file, params (ushort Tag, ushort Type, int Count, byte[] Value)[] tags)
    {
        int at = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4));
        SortedDictionary<ushort, byte[]> entries = [];
        for (int i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at)); i++)
        {
            byte[] entry = file.AsSpan(at + 2 + (12 * i), 12).ToArray();
            entries[BinaryPrimitives.ReadUInt16LittleEndian(entry)] = entry;
        }

        List<byte> result = [.. file];
        foreach ((ushort tag, ushort type, int count, byte[] value) in tags)
        {
            byte[] entry = new byte[12];
            BinaryPrimitives.WriteUInt16LittleEndian(entry, tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(2), type);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(4), count);
            if (value.Length <= 4)
            {
                value.CopyTo(entry.AsSpan(8));
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(8), result.Count);
                result.AddRange(value);
            }

            entries[tag] = entry;
        }

        byte[] directory = new byte[2 + (12 * entries.Count) + 4];
        BinaryPrimitives.WriteUInt16LittleEndian(directory, (ushort)entries.Count);
        int offset = 2;
        foreach (byte[] entry in entries.Values)
        {
            entry.CopyTo(directory.AsSpan(offset));
            offset += 12;
        }

        int moved = result.Count;
        result.AddRange(directory);
        byte[] bytes = [.. result];
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), moved);
        return bytes;
    }

    private static void AssertMatchesReference(string name, Raster actual)
    {
        string tiff = Path.Combine(References, name + ".tif");
        if (File.Exists(tiff))
        {
            JpegXrReference reference = JpegXrReference.Read(File.ReadAllBytes(tiff));
            JpegXrDetails details = (JpegXrDetails)actual.Metadata.FormatDetails!;
            Assert.Null(JpegXrReference.Compare(actual, reference, details, out int compared, out int channels));
            Assert.Equal(channels, compared);
            return;
        }

        using Raster expected = Reference(name, actual.Layout);
        AssertSamePixels(expected, actual);
    }

    // The image's codestreams in the boxes of a JPX file that says it holds JPEG XR.
    private static byte[] Jpx(byte[] jxr, byte[] xmp)
    {
        int directory = BinaryPrimitives.ReadInt32LittleEndian(jxr.AsSpan(4));
        Dictionary<int, int> tags = [];
        for (int i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(jxr.AsSpan(directory)); i++)
        {
            ReadOnlySpan<byte> entry = jxr.AsSpan(directory + 2 + (12 * i), 12);
            tags[BinaryPrimitives.ReadUInt16LittleEndian(entry)] = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
        }

        static byte[] Box(string type, byte[] body)
        {
            byte[] box = new byte[8 + body.Length];
            BinaryPrimitives.WriteInt32BigEndian(box, box.Length);
            Encoding.ASCII.GetBytes(type, box.AsSpan(4));
            body.CopyTo(box, 8);
            return box;
        }

        List<byte> result = [0, 0, 0, 12, .. "jP  "u8, 0x0D, 0x0A, 0x87, 0x0A];
        result.AddRange(Box("ftyp", [.. "jpx "u8, 0, 0, 0, 0, .. "jxrc"u8]));
        result.AddRange(Box("abcd", [1, 2, 3]));
        Guid xmpId = new("be7acfcb-97a9-42e8-9c71-999491e3afac");
        if (xmp.Length > 0)
        {
            result.AddRange(Box("uuid", [.. xmpId.ToByteArray(bigEndian: true), .. xmp]));
        }

        result.AddRange(Box("jp2c", jxr[tags[0xBCC0]..Math.Min(jxr.Length, tags[0xBCC0] + tags[0xBCC1])]));
        if (tags.TryGetValue(0xBCC2, out int alpha))
        {
            result.AddRange(Box("jp2c", jxr[alpha..Math.Min(jxr.Length, alpha + tags[0xBCC3])]));
        }

        return [.. result];
    }

    // Says the file's pixels are 24bppYCC444: the pixel format's last byte and the codestream's output color format.
    private static byte[] AsYcc444(byte[] jxr)
    {
        byte[] data = [.. jxr];
        int format = data.AsSpan().IndexOf(new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90d").ToByteArray());
        data[format + 15] = 0x48;
        int stream = data.AsSpan().IndexOf("WMPHOTO\0"u8);

        // OUTPUT_CLR_FMT and OUTPUT_BITDEPTH share the byte after the eight bytes of flags: RGB (7) becomes YUV 4:4:4 (3).
        int color = stream + 11;
        Assert.Equal(0x71, data[color]);
        data[color] = 0x31;
        return data;
    }

    // Egami loads a 16-bit color PNG as Rgba16, so a reference without alpha is asked for as Rgb16.
    private static Raster Reference(string name, PixelLayoutInfo layout)
    {
        string path = Path.Combine(References, name + ".png");
        return layout == Rgb16.Layout ? Raster.Load<Rgb16>(path) : Raster.Load(path);
    }

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Images, name + ".jxr"));

    private static void AssertSamePixels(Raster expected, Raster actual)
    {
        Assert.Equal((expected.Width, expected.Height, expected.Layout), (actual.Width, actual.Height, actual.Layout));
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(RowBytes(expected, y).SequenceEqual(RowBytes(actual, y)), $"Row {y} differs.");
        }
    }

    private static ReadOnlySpan<byte> RowBytes(Raster raster, int y) => raster switch
    {
        Raster<Gray8> r => MemoryMarshal.AsBytes(r.Row(y)),
        Raster<Gray16> r => MemoryMarshal.AsBytes(r.Row(y)),
        Raster<Rgb8> r => MemoryMarshal.AsBytes(r.Row(y)),
        Raster<Rgba8> r => MemoryMarshal.AsBytes(r.Row(y)),
        Raster<Rgb16> r => MemoryMarshal.AsBytes(r.Row(y)),
        Raster<Rgba16> r => MemoryMarshal.AsBytes(r.Row(y)),
        _ => throw new InvalidOperationException(raster.GetType().Name),
    };
}
