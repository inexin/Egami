using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>PICT as an Egami format: detection, probing, loading with each option, and the errors.</summary>
public class PictFormatTests
{
    private static readonly EgamiContext Context = EgamiContext.Default.WithPict();

    // A version 2 picture, frame (0,0)–(4,6): PaintRect (1,1)–(3,4) in the black pen.
    private static byte[] Picture() => PictBuilder.V2(0, 0, 4, 6).Align().U16(0x0031).Rect(1, 1, 3, 4).Align().U16(0x00FF).ToArray();

    private static byte[] PictFile(byte[] picture) => [.. new byte[PictHeader.FileHeaderSize], .. picture];

    // Version 1, frame (0,0)–(4,4): PaintRect (0,0)–(2,2), end.
    private static readonly byte[] Version1 = [0, 0, 0, 0, 0, 0, 0, 4, 0, 4, 0x11, 0x01, 0x31, 0, 0, 0, 0, 0, 2, 0, 2, 0xFF];

    private static void AssertSamePixels(RgbaBitmap expected, Raster<Rgba8> actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (int y = 0; y < expected.Height; y++)
        {
            Span<Rgba8> row = actual.Row(y);
            for (int x = 0; x < expected.Width; x++)
            {
                RgbaColor c = expected[x, y];
                Assert.Equal(new Rgba8(c.R, c.G, c.B, c.A), row[x]);
            }
        }
    }

    [Fact]
    public void The_format_describes_itself()
    {
        Assert.Equal("PICT", PictFormat.Info.Name);
        Assert.Equal(["pict", "pct", "pic"], PictFormat.Info.Extensions);
        Assert.Equal(["image/x-pict"], PictFormat.Info.MimeTypes);
        Assert.NotNull(PictFormat.Info.Writer);
    }

    [Fact]
    public void Registration_adds_the_format_to_a_context()
    {
        Assert.DoesNotContain(EgamiContext.Default.Formats, f => f.Name == "PICT");
        Assert.Contains(PictFormat.Info, Context.Formats);
        Assert.Contains(PictFormat.Info, new EgamiContext().WithExtendedFormats().Formats);
        Assert.Throws<ArgumentNullException>(() => ExtendedContextExtensions.WithPict(null!));
    }

    // A .pict file (512-byte header) and a bare version 2 picture are found by their signature and drawn as PictReader draws them.
    [Fact]
    public void Pictures_with_and_without_the_file_header_load_by_signature()
    {
        byte[] picture = Picture();
        foreach (byte[] data in new[] { picture, PictFile(picture) })
        {
            Assert.Same(PictFormat.Info, Raster.Probe(data, Context).Format);
            using Raster<Rgba8> raster = Raster.Load<Rgba8>(data, Context);
            AssertSamePixels(PictReader.Decode(data, new PictDecodeOptions { Resolution = PictResolution.PictureFrame }), raster);
            Assert.Equal(new Rgba8(0, 0, 0, 255), raster.Row(1)[1]);
        }
    }

    // Mac files often carry creator text in the 512 bytes before the picture: the picture is still found.
    [Fact]
    public void A_file_header_with_text_in_it_is_skipped()
    {
        byte[] data = PictFile(Picture());
        "DRWG"u8.CopyTo(data);
        Assert.Same(PictFormat.Info, Raster.Probe(data, Context).Format);
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(data, Context);
        Assert.Equal((6, 4), (raster.Width, raster.Height));
    }

    // A bare version 1 picture has only a two-byte version opcode to go by, too weak to probe for: it loads when the format is named. In a .pict file with an all-zero header it is recognized.
    [Fact]
    public void A_bare_version_1_picture_loads_when_named()
    {
        Assert.False(PictFormat.Info.Matches(Version1));
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(Version1, PictFormat.Info);
        AssertSamePixels(PictReader.Decode(Version1, new PictDecodeOptions { Resolution = PictResolution.PictureFrame }), raster);
        Assert.Same(PictFormat.Info, Raster.Probe(PictFile(Version1), Context).Format);
    }

    // Probing reads the size without drawing.
    [Fact]
    public void Probing_gives_the_size()
    {
        RasterInfo info = Raster.Probe(Picture(), Context);
        Assert.Equal((6, 4, 1), (info.Width, info.Height, info.FrameCount));
    }

    // Any pixel type: the natural RGBA is converted.
    [Fact]
    public void Other_pixel_types_are_converted()
    {
        using Raster<Gray8> raster = Raster.Load<Gray8>(Picture(), Context);
        Assert.Equal(0, raster.Row(1)[1].L);
        using Raster natural = Raster.Load(Picture(), Context);
        Assert.IsType<Raster<Rgba8>>(natural);
    }

    // The raster is the picture frame at 72 dpi.
    [Fact]
    public void The_raster_is_at_72_dpi()
    {
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(Picture(), Context);
        Assert.Equal(new Resolution(72, 72, ResolutionUnit.PerInch), raster.Metadata.Resolution);
        Assert.Equal("PICT", raster.Metadata.FormatName);
    }

    // An extended version 2 picture at 144 dpi covers twice the frame at its own resolution, the frame at 72 dpi by default.
    [Fact]
    public void Resolution_picks_the_frame_or_the_pictures_own_size()
    {
        byte[] picture = new PictBuilder().U16(0).Rect(0, 0, 4, 6).U16(0x0011).U16(0x02FF).U16(0x0C00).U16(0xFFFE).U16(0)
            .U16(144).U16(0).U16(144).U16(0).Rect(0, 0, 8, 12).Zeros(4).U16(0x00FF).ToArray();

        using Raster<Rgba8> frame = Raster.Load<Rgba8>(picture, Context);
        Assert.Equal((6, 4), (frame.Width, frame.Height));
        Assert.Equal(new Resolution(72, 72, ResolutionUnit.PerInch), frame.Metadata.Resolution);

        PictReaderOptions native = new() { Resolution = PictResolution.Native };
        using Raster<Rgba8> own = Raster.Load<Rgba8>(picture, Context, native);
        Assert.Equal((12, 8), (own.Width, own.Height));
        Assert.Equal(new Resolution(144, 144, ResolutionUnit.PerInch), own.Metadata.Resolution);
        Assert.Equal((12, 8), (Raster.Probe(picture, Context, native).Width, Raster.Probe(picture, Context, native).Height));
    }

    [Fact]
    public void Streams_and_files_load()
    {
        using (MemoryStream stream = new(PictFile(Picture())))
        {
            using Raster<Rgba8> raster = Raster.Load<Rgba8>(stream, Context);
            Assert.Equal((6, 4), (raster.Width, raster.Height));
        }

        string path = Path.Combine(Path.GetTempPath(), $"egami-pict-{Guid.NewGuid():N}.pict");
        try
        {
            File.WriteAllBytes(path, PictFile(Picture()));
            using Raster<Rgba8> raster = Raster.Load<Rgba8>(path, Context);
            Assert.Equal((6, 4), (raster.Width, raster.Height));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Loading asynchronously, and cancelling: a cancelled token stops the load.
    [Fact]
    public async Task Loads_run_asynchronously_and_cancel()
    {
        using (MemoryStream stream = new(Picture()))
        {
            using Raster<Rgba8> raster = await Raster.LoadAsync<Rgba8>(stream, Context, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal((6, 4), (raster.Width, raster.Height));
        }

        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        using MemoryStream again = new(PictFile(Picture()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Raster.LoadAsync<Rgba8>(again, Context, cancellationToken: cancelled.Token));
    }

    // The options reach the renderer: here a text fallback, which the default leaves out.
    [Fact]
    public void Options_reach_the_renderer()
    {
        byte[] pict = PictBuilder.V2(0, 0, 4, 4).Align().U16(0x0028).Point(3, 1).Text("A").Align().U16(0x00FF).ToArray();
        Dot fallback = new();

        using Raster<Rgba8> plain = Raster.Load<Rgba8>(pict, PictFormat.Info);
        using Raster<Rgba8> drawn = Raster.Load<Rgba8>(pict, PictFormat.Info, options: new PictReaderOptions { TextFallback = fallback });

        Assert.NotEqual(new Rgba8(0, 0, 0, 255), plain.Row(2)[1]);
        Assert.Equal(new Rgba8(0, 0, 0, 255), drawn.Row(2)[1]);
        Assert.Equal("A", Assert.Single(fallback.Texts));
    }

    [Fact]
    public void Options_check_their_values()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PictReaderOptions { ScreenDepth = 3 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PictReaderOptions { QuickDraw = (QuickDrawVersion)9 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new PictReaderOptions { Resolution = (PictResolution)9 });
        Assert.Equal(32, PictReaderOptions.Default.ScreenDepth);
        Assert.Equal(PictResolution.PictureFrame, PictReaderOptions.Default.Resolution);
        Assert.Equal(QuickDrawVersion.MacOS9, PictReaderOptions.Default.QuickDraw);
    }

    // A 1-bit screen shows black and white only.
    [Fact]
    public void Screen_depth_changes_the_colours()
    {
        byte[] pict = PictBuilder.V2(0, 0, 2, 2).Align().U16(0x001A).Rgb(0x8000, 0x8000, 0x8000).U16(0x0031).Rect(0, 0, 2, 2).Align().U16(0x00FF).ToArray();
        using Raster<Rgba8> full = Raster.Load<Rgba8>(pict, PictFormat.Info);
        using Raster<Rgba8> mono = Raster.Load<Rgba8>(pict, PictFormat.Info, options: new PictReaderOptions { ScreenDepth = 1 });
        Assert.Equal(new Rgba8(128, 128, 128, 255), full.Row(0)[0]);
        Assert.Contains(mono.Row(0)[0], new[] { new Rgba8(0, 0, 0, 255), new Rgba8(255, 255, 255, 255) });
    }

    // Damaged data is Egami's CorruptDataException, as for Egami's own formats; a picture over the context's size limit is refused before it is drawn.
    [Fact]
    public void Errors_are_Egamis()
    {
        byte[] truncated = Picture()[..20];
        Assert.Throws<CorruptDataException>(() => Raster.Load<Rgba8>(truncated, PictFormat.Info));
        Assert.Throws<CorruptDataException>(() => Raster.Load<Rgba8>(new byte[40], PictFormat.Info));

        EgamiContext small = Context with { Limits = new SafetyLimits { MaxPixels = 10 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load<Rgba8>(Picture(), small));
    }

    private sealed class Dot : ITextFallback
    {
        public List<string> Texts { get; } = [];

        public TextFallbackMask? Render(string text, TextFallbackStyle style)
        {
            Texts.Add(text);
            return new TextFallbackMask(1, 1, 0, 1, [1], 1);
        }
    }
}
