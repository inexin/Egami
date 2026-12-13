using System.Diagnostics;
using System.Text;

using Egami.Fonts;
using Egami.Pixels;

namespace Egami.Metafiles.Tests;

/// <summary>CGM stage A: the binary reader, the pictures of a file, and the primitives and attributes, on hand-built files.</summary>
public class CgmTests
{
    private static byte[] Body(Action<CgmBytes> body, CgmBytes? bytes = null, Action<CgmBytes>? descriptor = null)
    {
        CgmBytes b = bytes ?? new CgmBytes();
        b.Begin().BeginPicture(descriptor: descriptor);
        body(b);
        return b.EndPicture().End();
    }

    private static void RedSquare(CgmBytes b)
    {
        b.E(1).Command(5, 22); // interior style: solid
        b.Rgb(255, 0, 0).Command(5, 23);
        b.P(0, 0).P(100, 100).Command(4, 11);
    }

    private static Raster<Rgba8> Render(byte[] file, out Metafile metafile)
    {
        metafile = Metafile.Load(file);
        FontCollection fonts = new();
        fonts.Add(EmfImageTextTests.Noto);
        return metafile.Rasterize<Rgba8>(new MetafileRenderOptions { Background = new RgbaF32(1, 1, 1, 1), Fonts = fonts });
    }

    private static int Inked(Raster<Rgba8> raster)
    {
        int count = 0;
        for (int y = 0; y < raster.Height; y++)
        {
            foreach (Rgba8 p in raster.Row(y))
            {
                count += p.R < 128 || p.G < 128 || p.B < 128 ? 1 : 0;
            }
        }

        return count;
    }

    private static void AssertSame(Raster<Rgba8> expected, Raster<Rgba8> actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(expected.Row(y).SequenceEqual(actual.Row(y)), $"Row {y} differs.");
        }
    }

    [Fact]
    public void AbstractUnitsArePixelsAndTheYAxisIsUp()
    {
        using Raster<Rgba8> raster = Render(Body(RedSquare), out Metafile metafile);
        Assert.Equal(MetafileKind.Cgm, metafile.Kind);
        Assert.Equal(150, metafile.Size.X);
        Assert.Equal((200, 200), (raster.Width, raster.Height));
        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(50, 150));
        Assert.Equal(new Rgba8(255, 255, 255, 255), raster.GetPixel(50, 50));
        Assert.Equal(new Rgba8(255, 255, 255, 255), raster.GetPixel(150, 150));
        Assert.Empty(metafile.Warnings);
    }

    [Fact]
    public void MetricScalingGivesMillimetres()
    {
        CgmBytes b = new();
        byte[] file = Body(RedSquare, b, d => d.E(1).Float(0.5f).Command(2, 1));
        Metafile metafile = Metafile.Load(file);
        Assert.Equal(200 * 0.5 * 72 / 25.4, metafile.Size.X, 3);
        Assert.Equal(25.4 / 0.5, metafile.Dpi.X, 3);
    }

    public static TheoryData<int, int, int, int, int, bool, int, int> Precisions => new()
    {
        // integer, index, colour, VDC bits, real form, real VDC, VDC real form, partition
        { 8, 16, 8, 16, 0, false, 0, 0 },
        { 24, 24, 16, 24, 0, false, 0, 0 },
        { 32, 32, 8, 32, 0, false, 0, 0 },
        { 16, 8, 24, 16, 1, false, 0, 0 },
        { 16, 16, 32, 16, 2, false, 0, 0 },
        { 16, 16, 8, 16, 3, false, 0, 0 },
        { 16, 16, 8, 16, 0, true, 0, 0 },
        { 16, 16, 8, 16, 0, true, 1, 0 },
        { 16, 16, 8, 16, 0, true, 2, 0 },
        { 16, 16, 8, 16, 0, true, 3, 0 },
        { 16, 16, 8, 16, 0, false, 0, 2 },
        { 16, 16, 8, 16, 0, false, 0, 3 },
    };

    [Theory]
    [MemberData(nameof(Precisions))]
    public void EveryPrecisionAndPartitioningDrawsTheSame(int ints, int index, int colour, int vdc, int real, bool realVdc, int vdcReal, int partition)
    {
        using Raster<Rgba8> expected = Render(Body(RedSquare), out _);
        CgmBytes b = new()
        {
            IntBits = ints,
            IndexBits = index,
            ColourBits = colour,
            ColourIndexBits = index,
            VdcBits = vdc,
            RealForm = real,
            RealVdc = realVdc,
            VdcRealForm = vdcReal,
            Partition = partition,
        };
        using Raster<Rgba8> actual = Render(Body(RedSquare, b), out Metafile metafile);
        Assert.Empty(metafile.Warnings);
        AssertSame(expected, actual);
    }

    [Fact]
    public void LongFormAndLongStrings()
    {
        static void Ring(CgmBytes b)
        {
            for (int i = 0; i < 100; i++)
            {
                double a = i * Math.Tau / 100;
                b.P(Math.Round(100 + (80 * Math.Cos(a))), Math.Round(100 + (80 * Math.Sin(a))));
            }

            b.Command(4, 7);
        }

        using Raster<Rgba8> whole = Render(Body(Ring), out _);
        using Raster<Rgba8> parts = Render(Body(Ring, new CgmBytes { Partition = 10 }), out _);
        AssertSame(whole, parts);
        Assert.True(Inked(whole) > 400);

        CgmBytes named = new();
        named.S("test").Command(0, 1);
        named.S(new string('x', 600)).Command(1, 2);
        byte[] file = named.BeginPicture().EndPicture().End();
        Assert.Equal(600, Metafile.Load(file).Description!.Length);
    }

    private static readonly Dictionary<string, Action<CgmBytes>> s_primitives = new()
    {
        ["polyline"] = b => b.P(20, 20).P(100, 180).P(180, 20).Command(4, 1),
        ["disjoint"] = b => b.P(20, 20).P(100, 180).P(180, 20).P(40, 40).Command(4, 2),
        ["markers"] = b => b.P(20, 20).P(100, 180).Command(4, 3),
        ["polygon"] = b => b.P(20, 20).P(100, 180).P(180, 20).Command(4, 7),
        ["polygon set"] = b => b.P(20, 20).E(1).P(100, 180).E(1).P(180, 20).E(3).P(50, 50).E(1).P(90, 90).E(0).P(150, 60).E(2).Command(4, 8),
        ["rectangle"] = b => b.P(20, 20).P(180, 100).Command(4, 11),
        ["circle"] = b => b.P(100, 100).V(70).Command(4, 12),
        ["arc 3 point"] = b => b.P(20, 100).P(100, 180).P(180, 100).Command(4, 13),
        ["arc 3 point close"] = b => b.P(20, 100).P(100, 180).P(180, 100).E(1).Command(4, 14),
        ["arc centre"] = b => b.P(100, 100).P(80, 0).P(0, 80).V(80).Command(4, 15),
        ["arc centre close"] = b => b.P(100, 100).P(80, 0).P(0, 80).V(80).E(0).Command(4, 16),
        ["arc centre reversed"] = b => b.P(100, 100).P(80, 0).P(0, 80).V(80).Command(4, 20),
        ["ellipse"] = b => b.P(100, 100).P(180, 100).P(100, 140).Command(4, 17),
        ["elliptical arc"] = b => b.P(100, 100).P(180, 100).P(100, 140).P(1, 0).P(0, 1).Command(4, 18),
        ["elliptical arc close"] = b => b.P(100, 100).P(180, 100).P(100, 140).P(1, 0).P(0, 1).E(0).Command(4, 19),
        ["text"] = b => { b.V(30).Command(5, 15); b.P(20, 100).E(1).S("Egami").Command(4, 4); },
        ["restricted text"] = b => b.V(150).V(40).P(20, 100).E(1).S("Egami").Command(4, 5),
        ["appended text"] = b => { b.V(30).Command(5, 15); b.P(20, 100).E(0).S("Ega").Command(4, 4); b.E(1).S("mi").Command(4, 6); },
    };

    public static TheoryData<string> Primitives => [.. s_primitives.Keys];

    [Theory]
    [MemberData(nameof(Primitives))]
    public void EveryPrimitiveDraws(string name)
    {
        byte[] file = Body(
            b =>
            {
                b.S("Noto Sans").Command(1, 13);
                b.R(3).Command(5, 7); // marker size, scaled
                b.E(0).Command(2, 2);
                s_primitives[name](b);
            },
            new CgmBytes());
        using Raster<Rgba8> raster = Render(file, out Metafile metafile);
        Assert.Equal("", string.Join('|', metafile.Warnings.Select(w => w.Message)));
        Assert.True(Inked(raster) > 10, $"{Inked(raster)} pixels");
    }

    [Fact]
    public void TextAndAppendedTextAreOneString()
    {
        static void Whole(CgmBytes b)
        {
            b.S("Noto Sans").Command(1, 13);
            b.V(30).Command(5, 15);
            b.E(2).E(0).R(0).R(0).Command(5, 18); // centred
            b.P(100, 100).E(1).S("Egami").Command(4, 4);
        }

        static void Parts(CgmBytes b)
        {
            b.S("Noto Sans").Command(1, 13);
            b.V(30).Command(5, 15);
            b.E(2).E(0).R(0).R(0).Command(5, 18);
            b.P(100, 100).E(0).S("Ega").Command(4, 4);
            b.E(1).S("mi").Command(4, 6);
        }

        using Raster<Rgba8> whole = Render(Body(Whole), out _);
        using Raster<Rgba8> parts = Render(Body(Parts), out _);
        AssertSame(whole, parts);
    }

    [Fact]
    public void LineAttributesApply()
    {
        static void Line(CgmBytes b, int type, double width)
        {
            b.Ix(type).Command(5, 2);
            b.R(width).Command(5, 3);
            b.Rgb(0, 0, 255).Command(5, 4);
            b.P(0, 100).P(200, 100).Command(4, 1);
        }

        using Raster<Rgba8> solid = Render(Body(b => Line(b, 1, 20)), out _);
        using Raster<Rgba8> dashed = Render(Body(b => Line(b, 2, 20)), out _);
        Assert.Equal(new Rgba8(0, 0, 255, 255), solid.GetPixel(100, 100));
        Assert.True(Inked(dashed) < Inked(solid) && Inked(dashed) > 0);
    }

    [Fact]
    public void BundlesApplyWhenTheirFlagSaysSo()
    {
        byte[] file = Body(
            b =>
            {
                b.E(1).Command(5, 22);
                b.Ix(1).Command(5, 21);
                b.E(12).E(1).E(11).E(1).Command(5, 35); // fill colour and interior style bundled
                b.P(0, 0).P(100, 100).Command(4, 11);
            },
            descriptor: d => d.Ix(1).E(1).Rgb(0, 255, 0).Ix(1).Ix(1).Command(2, 14));
        using Raster<Rgba8> raster = Render(file, out _);
        Assert.Equal(new Rgba8(0, 255, 0, 255), raster.GetPixel(50, 150));
    }

    [Fact]
    public void ColourTableAndIndexedColour()
    {
        byte[] file = Body(b =>
        {
            b.E(0).Command(2, 2);
            b.Ci(5).Rgb(0, 128, 0).Command(5, 34);
            b.E(1).Command(5, 22);
            b.Ci(5).Command(5, 23);
            b.P(0, 0).P(100, 100).Command(4, 11);
        });
        using Raster<Rgba8> raster = Render(file, out _);
        Assert.Equal(new Rgba8(0, 128, 0, 255), raster.GetPixel(50, 150));
    }

    [Fact]
    public void DefaultsReplacementAppliesToEveryPicture()
    {
        CgmBytes inner = new();
        inner.E(1).Command(5, 22);
        byte[] replacement = inner.ToArray();
        CgmBytes b = new();
        b.Begin();
        foreach (byte value in replacement)
        {
            b.Signed(value, 8);
        }

        b.Command(1, 12);
        b.BeginPicture();
        b.P(0, 0).P(100, 100).Command(4, 11);
        using Raster<Rgba8> raster = Render(b.EndPicture().End(), out _);
        Assert.Equal(new Rgba8(0, 0, 0, 255), raster.GetPixel(50, 150));
    }

    [Fact]
    public void ClipRectangleClips()
    {
        using Raster<Rgba8> raster = Render(
            Body(b =>
            {
                b.P(0, 0).P(50, 200).Command(3, 5);
                RedSquare(b);
            }),
            out _);
        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(25, 150));
        Assert.Equal(new Rgba8(255, 255, 255, 255), raster.GetPixel(75, 150));
    }

    [Fact]
    public void EachThingNotDrawnIsNamedOnce()
    {
        byte[] file = Body(b =>
        {
            b.P(0, 0).Command(4, 9);
            b.P(0, 0).Command(4, 9);
            b.Command(4, 99);
            b.E(3).Command(5, 22);
            b.P(0, 0).P(100, 100).Command(4, 11);
            b.Ix(-1).Command(5, 2);
            b.P(0, 0).P(100, 100).Command(4, 1);
        });
        using Raster<Rgba8> raster = Render(file, out Metafile metafile);
        Assert.Equal(
            ["Metafile.CgmElementNotDrawn", "Metafile.CgmUnknownElement"],
            metafile.Warnings.Select(w => w.Id));
        List<EgamiDiagnostic> drawn = [];
        EgamiContext context = EgamiContext.Default with { Diagnostics = drawn.Add };
        using Raster<Rgba8> again = metafile.Rasterize<Rgba8>(new MetafileRenderOptions { Context = context });
        Assert.Contains(drawn, w => w.Id == "Metafile.CgmValueNotApplied");
    }

    private static byte[] TwoPictures()
    {
        CgmBytes b = new();
        b.Begin().BeginPicture();
        RedSquare(b);
        b.EndPicture().BeginPicture(400);
        b.E(1).Command(5, 22);
        b.Rgb(0, 0, 255).Command(5, 23);
        b.P(0, 0).P(100, 100).Command(4, 11);
        return b.EndPicture().End();
    }

    [Fact]
    public void LoadAllGivesAMetafilePerPicture()
    {
        byte[] file = TwoPictures();
        IReadOnlyList<Metafile> pictures = Metafile.LoadAll(file);
        Assert.Equal([150f, 300f], pictures.Select(p => p.Size.X));
        using Raster<Rgba8> second = pictures[1].Rasterize<Rgba8>();
        Assert.Equal(new Rgba8(0, 0, 255, 255), second.GetPixel(50, 350));

        Metafile first = Metafile.Load(file);
        Assert.Equal("Metafile.CgmPictureCount", Assert.Single(first.Warnings).Id);
        Assert.Single(Metafile.LoadAll(File.ReadAllBytes(TestFiles.SyntheticPath("gdi-shapes-basic.wmf"))));
    }

    // BEGIN PROTECTION REGION, COMPOUND TEXT PATH and TILE ARRAY in the body; BEGIN SEGMENT before it.
    [Theory]
    [InlineData(13, false)]
    [InlineData(17, false)]
    [InlineData(19, false)]
    [InlineData(6, true)]
    public void AGroupLeftOpenEndsWithItsPicture(int begin, bool inDescriptor)
    {
        CgmBytes b = new();
        b.Begin().BeginPicture(descriptor: inDescriptor ? d => d.Command(0, begin) : null);
        RedSquare(b);
        if (!inDescriptor)
        {
            b.Command(0, begin);
        }

        b.EndPicture();
        AssertEndsAtTheFirstPicture(SecondPicture(b), blank: inDescriptor);
    }

    [Fact]
    public void APictureWithoutItsEndStopsAtTheNextOne()
    {
        CgmBytes b = new();
        b.Begin().BeginPicture();
        RedSquare(b);
        AssertEndsAtTheFirstPicture(SecondPicture(b), blank: false);
    }

    /// <summary>A second picture, twice as large, with a blue square where the first has nothing.</summary>
    private static byte[] SecondPicture(CgmBytes b)
    {
        b.BeginPicture(400);
        b.E(1).Command(5, 22);
        b.Rgb(0, 0, 255).Command(5, 23);
        b.P(120, 120).P(180, 180).Command(4, 11);
        return b.EndPicture().End();
    }

    private static void AssertEndsAtTheFirstPicture(byte[] file, bool blank)
    {
        IReadOnlyList<Metafile> pictures = Metafile.LoadAll(file);
        Assert.Equal([150f, 300f], pictures.Select(p => p.Size.X));
        using Raster<Rgba8> first = Render(file, out _);
        using Raster<Rgba8> expected = Render(Body(blank ? _ => { } : RedSquare), out _);
        AssertSame(expected, first);
    }

    /// <summary>Pictures that never end, then no-ops that only the last of them should walk over.</summary>
    private static byte[] EndlessPictures(int pictures, int noOps, int joined)
    {
        CgmBytes b = new();
        b.Begin();
        for (int i = 0; i < pictures; i++)
        {
            b.Command(0, 3);
        }

        for (int i = 0; i < noOps; i++)
        {
            b.Command(0, 0);
        }

        // A no-op in two partitions: every reader that passes it has to allocate a buffer to join them.
        byte[] tail = new CgmBytes { Partition = joined / 2 }.S(new byte[joined - 4]).Command(0, 0).End();
        return [.. b.ToArray(), .. tail];
    }

    [Fact]
    public void PicturesThatNeverEndAreReadOnce()
    {
        const int pictures = 1000, joined = 32768;
        byte[] file = EndlessPictures(pictures, 1000, joined);
        Metafile.LoadAll(EndlessPictures(2, 2, joined));
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(pictures, Metafile.LoadAll(file).Count);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        // Each picture walking to the end of the file would allocate the joined element's buffer every time.
        Assert.True(bytes < pictures * (joined / 2), $"{bytes} bytes");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void PicturesThatNeverEndAreQuick()
    {
        byte[] file = EndlessPictures(5000, 500_000, 64);
        Stopwatch watch = Stopwatch.StartNew();
        Assert.Equal(5000, Metafile.LoadAll(file).Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    [Fact]
    public void WrongFilesThrow()
    {
        CgmBytes empty = new();
        byte[] none = empty.Begin().End();
        Assert.Throws<CorruptDataException>(() => Metafile.Load(none));
        Assert.Empty(Metafile.LoadAll(none));
        Assert.Throws<UnsupportedFormatException>(() => Metafile.Load(Encoding.ASCII.GetBytes("  BegMF 'x';\nENDMF;\n")));

        CgmBytes bad = new();
        bad.S("x").Command(0, 1);
        bad.Signed(12, 16).Command(1, 4);
        Assert.Throws<CorruptDataException>(() => Metafile.Load(bad.BeginPicture().EndPicture().End()));

        EgamiContext one = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxFrames = 1 } };
        LimitExceededException limit = Assert.Throws<LimitExceededException>(
            () => Metafile.LoadAll(TwoPictures(), new MetafileLoadOptions { Context = one }));
        Assert.Equal(nameof(SafetyLimits.MaxFrames), limit.LimitName);
    }

    [Fact]
    public void EveryCutAndEveryChangedByteLoadsOrThrowsAnEgamiException()
    {
        byte[] file = Body(b =>
        {
            b.S("Noto Sans").Command(1, 13);
            RedSquare(b);
            b.P(100, 100).E(0).S("Ega").Command(4, 4);
            b.E(1).S("mi").Command(4, 6);
            b.P(100, 100).P(180, 100).P(100, 140).P(1, 0).P(0, 1).E(0).Command(4, 19);
        });
        for (int length = 0; length < file.Length; length++)
        {
            Tolerate(file.AsMemory(0, length));
        }

        for (int i = 0; i < file.Length; i++)
        {
            foreach (byte value in (ReadOnlySpan<byte>)[0, 0x7F, 0xFF])
            {
                byte[] changed = [.. file];
                changed[i] = value;
                Tolerate(changed);
            }
        }

        static void Tolerate(ReadOnlyMemory<byte> data)
        {
            try
            {
                foreach (Metafile picture in Metafile.LoadAll(data))
                {
                    using Raster<Rgba8> raster = picture.Rasterize<Rgba8>(new MetafileRenderOptions { Width = 16, Height = 16 });
                }
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Fact]
    public void ATruncatedFileKeepsWhatWasRead()
    {
        byte[] file = Body(RedSquare);
        Metafile metafile = Metafile.Load(file.AsMemory(0, file.Length - 4));
        Assert.Contains(metafile.Warnings, w => w.Id == "Metafile.TruncatedRecord");
        Assert.Equal(150, metafile.Size.X);
    }

    private static byte[] ManyLines(int count)
    {
        return Body(b =>
        {
            for (int i = 0; i < count; i++)
            {
                b.P(i % 200, 0).P(200 - (i % 200), 200).Command(4, 1);
            }
        });
    }

    [Fact]
    public void LoadingDoesNotAllocatePerElement()
    {
        byte[] few = ManyLines(10), many = ManyLines(10_000);
        _ = Metafile.Load(few);
        long before = GC.GetAllocatedBytesForCurrentThread();
        _ = Metafile.Load(many);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        // The copy of the file, and a fixed cost beside it.
        Assert.True(bytes < many.Length + 16_384, $"{bytes:N0} bytes for a file of {many.Length:N0}");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void FarOffDashedLinesAreQuick()
    {
        byte[] file = Body(b =>
        {
            b.Ix(3).Command(5, 2);
            for (int i = 0; i < 2000; i++)
            {
                b.P(-32000, -32000).P(32000, 32000).Command(4, 1);
            }
        });
        Stopwatch watch = Stopwatch.StartNew();
        using Raster<Rgba8> raster = Metafile.Load(file).Rasterize<Rgba8>();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
    }
}
