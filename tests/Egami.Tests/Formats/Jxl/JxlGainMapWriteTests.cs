using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Jxl;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Formats.Jxl;

/// <summary>
/// JxlWriterOptions.GainMap (stage B of JPEG XL gain maps): an HDR raster stays the base image, with a jhgm gain map to its BT.2390
/// SDR rendition. ReaderOptions.Hdr gives the HDR raster back within the JPEG writer's gain map tolerance, a headroom of 1 gives
/// the SDR rendition, and without the option the file is as before.
/// </summary>
public class JxlGainMapWriteTests(ITestOutputHelper output)
{
    private static string Image(string name) => Path.Combine(AppContext.BaseDirectory, "images", name);

    public static TheoryData<string, bool> Sources() => new()
    {
        { "radiance/desk-rle.hdr", true },
        { "radiance/desk-rle.hdr", false },
        { "exr/half-zip.exr", true },
        { "exr/half-zip.exr", false },
        { "jxl/duck-pq-lossless.jxl", true },
    };

    [Theory]
    [MemberData(nameof(Sources))]
    public void TheHdrBaseComesBackAndAHeadroomOfOneGivesTheSdrRendition(string name, bool lossless)
    {
        using Raster<RgbaF32> source = Raster.Load<RgbaF32>(Image(name));
        using Raster<RgbaF32> hdr = Linear(source);
        byte[] file = Save(source, new JxlWriterOptions { Lossless = lossless, Quality = 100, GainMap = new GainMapOptions() });

        // A plain load gives the HDR base as stored, with the map toward SDR.
        using Raster<RgbaF32> stored = Raster.Load<RgbaF32>(file);
        GainMap map = Assert.IsType<GainMap>(stored.Metadata.GainMap);
        Assert.True(map.Info.BaseRenditionIsHdr);
        Assert.Equal((source.Width, source.Height, 3), (map.Width, map.Height, map.Channels));
        Assert.NotNull(map.Info.AlternateProfile);
        using Raster natural = Raster.Load(file);
        Assert.NotEqual(PixelChannelType.Unorm8, natural.Layout.ChannelType);

        // At the map's full capacity the weight is 0: the HDR base itself, which is the source but for lossy coding.
        using Raster<RgbaF32> back = Raster.Load<RgbaF32>(file, options: new ReaderOptions { Hdr = new HdrDecode() });
        using Raster<RgbaF32> decoded = Linear(stored);
        double baseError = MeanRelativeError(decoded, back);
        double hdrError = MeanRelativeError(hdr, back);

        // At a headroom of 1 the map applies in full, toward the BT.2390 tone map of the source.
        using Raster<RgbaF32> sdr = Raster.Load<RgbaF32>(file, options: new ReaderOptions { Hdr = new HdrDecode { Headroom = 1 } });
        using Raster<RgbaF32> want = ToneMapped(source, sdr.Metadata.GetColorProfile());
        (double sdrMean, double sdrWorst) = EncodedError(want, sdr);
        output.WriteLine($"{name} lossless={lossless}: {file.Length} bytes, HDR mean relative error {hdrError:P2} ({baseError:P3} from the base), SDR mean {sdrMean * 255:0.00} worst {sdrWorst * 255:0.0} of 255");
        // Half floats, and the negative values lossy coding leaves near black, which the gain map's decode clamps to 0.
        Assert.True(baseError < 0.005, $"HDR decode differs from the base by {baseError:P3}");
        if (lossless)
        {
            // The JPEG writer's tolerance; lossless, the only error is the 8-bit steps of the map and the half floats.
            Assert.True(hdrError < 0.03, $"HDR mean relative error {hdrError:P2}");
            Assert.True(sdrMean < 1.0 / 255, $"SDR mean error {sdrMean * 255:0.00} of 255");
        }
        else
        {
            // Lossy coding of this small, high-contrast picture (even at distance 0.1) moves dark pixels by several percent;
            // the map divides that down with the rest.
            Assert.True(hdrError < 0.06, $"HDR mean relative error {hdrError:P2}");
            Assert.True(sdrMean < 4.0 / 255, $"SDR mean error {sdrMean * 255:0.00} of 255");
        }
    }

    [Fact]
    public void TheMapReplacesOneTheMetadataCarries()
    {
        using Raster<RgbaF32> hdr = Raster.Load<RgbaF32>(Image("radiance/desk-rle.hdr"));
        using Raster<Rgb8> sdrBase = Raster.Load<Rgb8>(Image("gainmap/uhdr-default.jpg"));
        hdr.Metadata.GainMap = sdrBase.Metadata.GainMap;
        using Raster back = Raster.Load(Save(hdr, new JxlWriterOptions { GainMap = new GainMapOptions() }));
        Assert.True(back.Metadata.GainMap!.Info.BaseRenditionIsHdr);
        Assert.Equal((hdr.Width, hdr.Height), (back.Metadata.GainMap.Width, back.Metadata.GainMap.Height));
    }

    [Fact]
    public void OptionsSetTheMapsShapeAndStripMetadataLeavesItOut()
    {
        using Raster<RgbaF32> hdr = Raster.Load<RgbaF32>(Image("radiance/desk-rle.hdr"));
        using Raster small = Raster.Load(Save(hdr, new JxlWriterOptions { GainMap = new GainMapOptions { Scale = 4, MultiChannel = false, Gamma = 2, Headroom = 8 } }));
        GainMap map = small.Metadata.GainMap!;
        Assert.Equal((hdr.Width / 4, hdr.Height / 4, 1), (map.Width, map.Height, map.Channels));
        Assert.Equal(2, map.Info.Gamma.Red, 1e-6);
        Assert.Equal(3, map.Info.HdrCapacityMax, 1e-6);
        Assert.Equal(0, map.Info.HdrCapacityMin);

        byte[] stripped = Save(hdr, new JxlWriterOptions { GainMap = new GainMapOptions(), StripMetadata = true });
        Assert.Equal(-1, stripped.AsSpan().IndexOf("jhgm"u8));
        using Raster plain = Raster.Load(stripped);
        Assert.Null(plain.Metadata.GainMap);
    }

    [Fact]
    public void TheBundleNamesTheSdrRenditionsColorEncoding()
    {
        // The map's headrooms say the base is HDR, as libavif writes them, and the alternate encoding is all-default sRGB.
        using Raster<RgbaF32> hdr = Raster.Load<RgbaF32>(Image("radiance/desk-rle.hdr"));
        byte[] file = Save(hdr, new JxlWriterOptions { GainMap = new GainMapOptions() });
        int at = file.AsSpan().IndexOf("jhgm"u8) + 4;
        Assert.Equal(0, file[at]);
        int isoSize = (file[at + 1] << 8) | file[at + 2];
        byte[] iso = file[(at + 3)..(at + 3 + isoSize)];
        GainMapInfo info = Egami.Formats.Jpeg.JpegGainMap.ParseIso(iso, out _)!;
        Assert.False(info.BaseRenditionIsHdr);
        Assert.True(info.HdrCapacityMin > info.HdrCapacityMax);
        Assert.Equal(1, file[at + 3 + isoSize]);
        Assert.Equal(1, file[at + 4 + isoSize]);
    }

    [Fact]
    public void AnSdrRasterGetsAMapAsTheJpegWriterMakesOne()
    {
        // As JpegWriterOptions.GainMap, an SDR raster is not refused: it stays the base, read as the HDR one (its headroom is
        // kept above the alternate's), and the map leads to its BT.2390 tone map.
        using Raster<Rgb8> sdr = Raster.Load<Rgb8>(Image("gainmap/uhdr-default.jpg"));
        sdr.Metadata.GainMap = null;
        byte[] file = Save(sdr, new JxlWriterOptions { Lossless = true, GainMap = new GainMapOptions() });
        using Raster<Rgb8> back = Raster.Load<Rgb8>(file);
        GainMapInfo info = back.Metadata.GainMap!.Info;
        Assert.True(info.BaseRenditionIsHdr);
        Assert.True(info.HdrCapacityMax > info.HdrCapacityMin);
        // At full headroom the HDR decode is the base itself, in linear light.
        using Raster<RgbaF32> full = Raster.Load<RgbaF32>(file, options: new ReaderOptions { Hdr = new HdrDecode() });
        double worst = 0;
        for (int y = 0; y < sdr.Height; y++)
        {
            for (int x = 0; x < sdr.Width; x++)
            {
                Assert.Equal(sdr.Row(y)[x], back.Row(y)[x]);
                worst = Math.Max(worst, Math.Abs(Srgb.ToLinear(sdr.Row(y)[x].G / 255.0) - full.Row(y)[x].G));
            }
        }

        Assert.True(worst < 0.002, $"worst green difference {worst}");
    }

    [Fact]
    public void AStreamedEncodeCannotMakeAMap()
    {
        using MemoryStream stream = new();
        Assert.Throws<NotSupportedException>(() =>
        {
            using RasterEncoder<RgbaF32> encoder = RasterEncoder.Create<RgbaF32>(stream, JxlFormat.Info, 8, 8, new JxlWriterOptions { GainMap = new GainMapOptions() });
            using Raster<RgbaF32> band = Raster.Create<RgbaF32>(8, 8);
            encoder.WriteRows(band);
            encoder.Complete();
        });
    }

    [Fact]
    public void WithoutTheOptionTheFileIsUnchanged()
    {
        using Raster<RgbaF32> hdr = Raster.Load<RgbaF32>(Image("radiance/desk-rle.hdr"));
        foreach (bool lossless in (bool[])[true, false])
        {
            byte[] plain = Save(hdr, new JxlWriterOptions { Lossless = lossless });
            byte[] none = Save(hdr, new JxlWriterOptions { Lossless = lossless, GainMap = null });
            Assert.Equal(plain, none);
            Assert.Equal(-1, plain.AsSpan().IndexOf("jhgm"u8));
        }
    }

    private static byte[] Save(Raster raster, JxlWriterOptions options)
    {
        using MemoryStream stream = new();
        raster.Save(stream, JxlFormat.Info, options);
        return stream.ToArray();
    }

    /// <summary>The source as linear light in its own primaries through its transfer function, as the HDR decode gives it.</summary>
    private static Raster<RgbaF32> Linear(Raster<RgbaF32> source)
    {
        TransferFunction transfer = source.Metadata.GetColorProfile().Transfer ?? TransferFunction.Srgb;
        Raster<RgbaF32> result = source.As<RgbaF32>();
        for (int y = 0; y < result.Height; y++)
        {
            foreach (ref RgbaF32 p in result.Row(y))
            {
                p = new RgbaF32((float)transfer.ToLinear(p.R), (float)transfer.ToLinear(p.G), (float)transfer.ToLinear(p.B), p.A);
            }
        }

        return result;
    }

    /// <summary>The source tone mapped with BT.2390 to SDR as the writer makes the rendition, then put in <paramref name="target"/>.</summary>
    /// <remarks>A conversion from PQ or HLG tone maps by itself; linear light is mapped first.</remarks>
    private static Raster<RgbaF32> ToneMapped(Raster<RgbaF32> source, ColorProfile target)
    {
        ColorProfile sdr = source.Metadata.GetColorProfile().Primaries is { } p && p.IsCloseTo(ColorPrimaries.Rec709) ? ColorProfile.Srgb : ColorProfile.DisplayP3;
        bool encoded = source.Metadata.GetColorProfile().IsHdr;
        using Raster<RgbaF32> mapped = source.Derive(ops => (encoded ? ops : ops.ToneMap(ToneMapping.Bt2390)).ConvertColor(sdr), TestContext.Current.CancellationToken);
        using Raster<Rgb8> eight = mapped.As<Rgb8>();
        Raster<RgbaF32> result = eight.As<RgbaF32>();
        result.Apply(ops => ops.ConvertColor(target));
        return result;
    }

    private static double MeanRelativeError(Raster<RgbaF32> want, Raster<RgbaF32> got)
    {
        double sum = 0;
        long count = 0;
        for (int y = 0; y < want.Height; y++)
        {
            for (int x = 0; x < want.Width; x++)
            {
                RgbaF32 w = want.Row(y)[x], g = got.Row(y)[x];
                foreach ((float a, float b) in new[] { (w.R, g.R), (w.G, g.G), (w.B, g.B) })
                {
                    sum += Math.Abs(a - b) / Math.Max(Math.Max(a, b), 0.05);
                    count++;
                }
            }
        }

        return sum / count;
    }

    /// <summary>The mean and worst difference of two linear rasters after the sRGB curve, 0 to 1.</summary>
    private static (double Mean, double Worst) EncodedError(Raster<RgbaF32> want, Raster<RgbaF32> got)
    {
        double sum = 0, worst = 0;
        long count = 0;
        for (int y = 0; y < want.Height; y++)
        {
            for (int x = 0; x < want.Width; x++)
            {
                RgbaF32 w = want.Row(y)[x], g = got.Row(y)[x];
                foreach ((float a, float b) in new[] { (w.R, g.R), (w.G, g.G), (w.B, g.B) })
                {
                    double d = Math.Abs(Srgb.FromLinear(Math.Clamp(a, 0, 1)) - Srgb.FromLinear(Math.Clamp(b, 0, 1)));
                    sum += d;
                    worst = Math.Max(worst, d);
                    count++;
                }
            }
        }

        return (sum / count, worst);
    }
}
