using Egami.Colors;
using Egami.Formats.Extended.Raw;
using Egami.Formats.Jpeg;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>What a RAW develop and a DNG save keep: sizes, edge colors, deep shadows, tags and lens profiles.</summary>
public sealed class RawBehaviorTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("egami-lens").FullName;

    private static EgamiContext Context => TestImages.Context;

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
        {
            foreach (string sub in Directory.GetDirectories(_folder))
            {
                File.SetUnixFileMode(sub, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void BlackDeltasOfTheWholeImageSurviveASave()
    {
        DngFile dng = new DngFile { Width = 16, Height = 16, ActiveArea = [0, 2, 16, 14] }.Fill((_, _, _) => 1000);
        dng.ExtraRaw.Add(TiffTag.SRational(50715, [.. Enumerable.Range(0, 16).Select(i => (double)i)]));
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(dng.Build(), Context, new RawReaderOptions { Output = RawOutput.Mosaic });
        using MemoryStream saved = new();
        mosaic.Save(saved, RawFormat.Info);

        using Raster<Gray16> again = Raster.Load<Gray16>(saved.ToArray(), Context, new RawReaderOptions { Output = RawOutput.Mosaic });

        Assert.NotNull(Assert.IsType<RawDetails>(again.Metadata.FormatDetails).BlackDeltaH);
    }

    [Fact]
    public void DeflatedRawDataNeedsDng14()
    {
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(new DngFile().Fill((_, _, _) => 1000).Build(), Context, new RawReaderOptions { Output = RawOutput.Mosaic });
        using MemoryStream saved = new();

        mosaic.Save(saved, RawFormat.Info, new DngWriterOptions { Compression = DngCompression.Deflate });

        // Tag 50707 (DNGBackwardVersion), four bytes.
        byte[] tag = [0x13, 0xC6, 1, 0, 4, 0, 0, 0, 1, 4, 0, 0];
        Assert.True(saved.ToArray().AsSpan().IndexOf(tag) >= 0);
    }

    [Fact]
    public void AnApertureValueBelowZeroIsWrittenAsZero()
    {
        DngFile dng = new DngFile().Fill((_, _, _) => 1000);
        dng.Exif.Add(TiffTag.Rational(33437, 0.95));
        dng.Exif.Add(TiffTag.Rational(37378, 3));
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(dng.Build(), Context, new RawReaderOptions { Output = RawOutput.Mosaic });
        using MemoryStream saved = new();
        mosaic.Save(saved, RawFormat.Info);

        using Raster<Gray16> again = Raster.Load<Gray16>(saved.ToArray(), Context, new RawReaderOptions { Output = RawOutput.Mosaic });

        Assert.True(again.Metadata.Exif!.TryGet(new ExifKey(0x9202, ExifIfd.Exif), out ExifEntry? aperture));
        Assert.InRange(aperture.AsDouble(), 0, 1);
    }

    [Fact]
    public void HalfSizeOfLinearRawIsHalfTheSize()
    {
        byte[] file = new DngFile { Width = 32, Height = 24, LinearRaw = true }.Fill((_, _, s) => 10000 * (s + 1)).Build();

        using Raster<Rgb16> half = Raster.Load<Rgb16>(file, Context, new RawReaderOptions { Output = RawOutput.HalfSize, ColorNoiseReduction = 0 });

        Assert.Equal((16, 12), (half.Width, half.Height));
    }

    [Fact]
    public void XTransEdgesKeepTheirColor()
    {
        byte[] xtrans = [1, 1, 0, 1, 1, 2, 1, 1, 2, 1, 1, 0, 2, 0, 1, 0, 2, 1, 1, 1, 2, 1, 1, 0, 1, 1, 0, 1, 1, 2, 0, 2, 1, 2, 0, 1];
        double[] color = [0.5, 0.25, 0.1];
        for (int shift = 0; shift < 36; shift++)
        {
            byte[] cfa = [.. Enumerable.Range(0, 36).Select(i => xtrans[((((i / 6) + (shift / 6)) % 6) * 6) + (((i % 6) + shift) % 6)])];
            DngFile dng = new DngFile { Width = 24, Height = 24, Cfa = cfa }.Fill((x, y, _) => (int)(color[cfa[((y % 6) * 6) + (x % 6)]] * 65535));

            using Raster<Rgb16> image = Raster.Load<Rgb16>(dng.Build(), Context, new RawReaderOptions { ColorNoiseReduction = 0 });

            Rgb16 middle = image.Row(image.Height / 2)[image.Width / 2];
            for (int y = 0; y < image.Height; y++)
            {
                for (int x = 0; x < image.Width; x++)
                {
                    Rgb16 p = image.Row(y)[x];
                    Assert.True(Math.Abs(p.R - middle.R) < 700 && Math.Abs(p.G - middle.G) < 700 && Math.Abs(p.B - middle.B) < 700, $"shift {shift} at {x},{y}: {p} beside {middle}");
                }
            }
        }
    }

    [Fact]
    public void ATinyNoiseSlopeWithNoOffsetLeavesAPicture()
    {
        DngFile dng = new DngFile { Width = 32, Height = 32, NoiseProfile = [5e-10, 0] }.Fill((_, _, _) => 20000);

        using Raster<Rgb16> image = Raster.Load<Rgb16>(dng.Build(), Context, new RawReaderOptions { LuminanceNoiseReduction = 50 });

        Assert.True(image.Row(16)[16].G > 10000, $"{image.Row(16)[16]}");
    }

    [Fact]
    public void DeepShadowsFollowAPureGammaCurve()
    {
        byte[] file = new DngFile { Width = 8, Height = 8, LinearRaw = true, White = 131070 }.Fill((_, _, _) => 1).Build();
        RawReaderOptions options = new() { ConvertColorTo = ColorProfile.AdobeRgb, ColorNoiseReduction = 0 };

        using Raster<Rgb16> image = Raster.Load<Rgb16>(file, Context, options);

        int expected = (int)Math.Round(Math.Pow(1.0 / 131070, 256.0 / 563) * 65535);
        Assert.InRange(image.Row(4)[4].G, expected - 10, expected + 10);
    }

    [Fact]
    public void ADamagedLensProfileWarnsEveryTime()
    {
        File.WriteAllText(Path.Combine(_folder, "lenses.xml"), "<lensdatabase><lens>");

        for (int load = 0; load < 2; load++)
        {
            using Raster raster = Raster.Load(Shot(), Context, new RawReaderOptions { LensProfiles = [_folder] });
            Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Raw.LensProfileDamaged");
        }
    }

    [Fact]
    public void ALockedLensProfileIsReadOnceItIsFree()
    {
        string file = Path.Combine(_folder, "lenses.xml");
        File.WriteAllText(file, Profile);
        RawReaderOptions options = new() { LensProfiles = [_folder], ColorNoiseReduction = 0 };
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using Raster locked = Raster.Load(Shot(), Context, options);
        }

        using Raster free = Raster.Load(Shot(), Context, options);

        Assert.NotNull(Assert.IsType<RawDetails>(free.Metadata.FormatDetails).LensProfile);
    }

    [Fact]
    public void AFolderThatMayNotBeReadIsPassedBy()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "Needs Unix file modes and a user they bind.");
        File.WriteAllText(Path.Combine(_folder, "lenses.xml"), Profile);
        string closed = Directory.CreateDirectory(Path.Combine(_folder, "closed")).FullName;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(closed, UnixFileMode.None);
        }

        using Raster raster = Raster.Load(Shot(), Context, new RawReaderOptions { LensProfiles = [_folder], ColorNoiseReduction = 0 });

        Assert.NotNull(Assert.IsType<RawDetails>(raster.Metadata.FormatDetails).LensProfile);
    }

    [Fact]
    public void APreviewWhoseFrameHeaderComesLateHasItsOwnSize()
    {
        using Raster<Rgb8> picture = Raster.Create<Rgb8>(40, 30, new Rgb8(9, 9, 9));
        picture.Metadata.IccProfile = new byte[100_000];
        using MemoryStream jpeg = new();
        picture.Save(jpeg, JpegFormat.Info);
        DngFile dng = new DngFile { Preview = jpeg.ToArray(), PreviewSize = (1000, 1000) }.Fill((_, _, _) => 1000);
        byte[] file = dng.Build();
        RawReaderOptions options = new() { Output = RawOutput.Preview };

        RasterInfo info = Raster.Probe(file, Context, options);
        using Raster loaded = Raster.Load(file, Context, options);

        Assert.Equal((40, 30), (info.Width, info.Height));
        Assert.Equal((40, 30), (loaded.Width, loaded.Height));
    }

    private const string Profile = """
        <lensdatabase version="1">
          <lens><maker>Egami</maker><model>Egami Test 24-70mm f/2.8</model><cropfactor>1</cropfactor>
            <calibration><vignetting model="pa" focal="24" aperture="2.8" distance="1000" k1="-0.5" k2="0" k3="0" /></calibration></lens>
        </lensdatabase>
        """;

    private static byte[] Shot()
    {
        DngFile dng = new DngFile { Width = 48, Height = 32 }.Fill((_, _, _) => 20000);
        dng.Exif.Add(TiffTag.Rational(37386, 24));
        dng.Exif.Add(TiffTag.Rational(33437, 2.8));
        dng.Exif.Add(TiffTag.Ascii(42036, "Egami Test 24-70mm f/2.8"));
        return dng.Build();
    }
}
