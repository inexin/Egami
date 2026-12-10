using System.Text;

using Egami.Formats;
using Egami.Pixels;

using static Egami.VectorFormats.Tests.CdrFiles;

namespace Egami.VectorFormats.Tests;

/// <summary>Reading CorelDRAW files: containers, versions, pages and sizes, the thumbnail, warnings and broken files.</summary>
public class CdrReadTests
{
    private static readonly byte[] s_red = Rgb(255, 0, 0);

    /// <summary>A drawing of 10 by 5 inches holding a red 2-inch square at the page's centre.</summary>
    internal static byte[] RedSquare(CdrFiles w) => w.Document(
        10, 5,
        [w.Uniform(1, s_red)],
        [Page([Layer([Object(Loda(1, w.Rect(2, 2), fill: 1), w.Trfd(tx: -1, ty: -1))])])]);

    [Fact]
    public void ARiffFileReadsItsPagesSkippingTheMaster()
    {
        CdrFiles w = new();
        byte[] page = Page([Layer([])]);
        VectorDrawing drawing = VectorDrawing.Load(w.Document(10, 5, [], [page, page]));

        Assert.Equal(VectorDrawingKind.Cdr, drawing.Kind);
        Assert.Equal(2, drawing.Pages.Count);
        Assert.Equal(720, drawing.Pages[0].Size.X, 2);
        Assert.Equal(360, drawing.Pages[0].Size.Y, 2);
        Assert.Null(drawing.Thumbnail);
        Assert.Empty(drawing.Warnings);
    }

    [Fact]
    public void APageMaySetItsOwnSize()
    {
        CdrFiles w = new();
        VectorDrawing drawing = VectorDrawing.Load(w.Document(10, 5, [], [Page([], size: (4, 3)), Page([])]));

        Assert.Equal((288f, 216f), (drawing.Pages[0].Size.X, drawing.Pages[0].Size.Y));
        Assert.Equal((720f, 360f), (drawing.Pages[1].Size.X, drawing.Pages[1].Size.Y));
    }

    [Theory]
    [InlineData(700)]
    [InlineData(800)]
    [InlineData(900)]
    [InlineData(1200)]
    [InlineData(1300)]
    [InlineData(1500)]
    [InlineData(1700)]
    public void EachVersionDrawsTheSquareInPlace(int version)
    {
        using Raster<Rgba8> raster = CdrDrawTests.Draw(RedSquare(new CdrFiles(version)));
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Fact]
    public void AnX4ZipDrawsLikeItsRiffFile()
    {
        byte[] zip = ZipX4(RedSquare(new CdrFiles(1400)));
        Assert.True(VectorFormat.Cdr.Matches(zip.AsSpan(0, 64)));
        using Raster<Rgba8> raster = CdrDrawTests.Draw(zip);
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Fact]
    public void AnX6ZipResolvesRecordsKeptInDataStreams()
    {
        byte[] zip = ZipX6(RedSquare(new CdrFiles(1600)));
        VectorDrawing drawing = VectorDrawing.Load(zip);
        Assert.Equal(720, drawing.Pages[0].Size.X, 2);
        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(CdrDrawTests.Tenth);
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Fact]
    public void CompressedListsAreInflated()
    {
        CdrFiles w = new();
        byte[] square = Object(Loda(1, w.Rect(2, 2), fill: 1), w.Trfd(tx: -1, ty: -1));
        byte[] file = w.Document(10, 5, [], [Page([Layer([square])])], extra: [Compressed(w.Uniform(1, s_red))]);
        using Raster<Rgba8> raster = CdrDrawTests.Draw(file);
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Fact]
    public void ThePageInACompressedListIsRead()
    {
        CdrFiles w = new();
        byte[] square = Object(Loda(1, w.Rect(2, 2), fill: 1), w.Trfd(tx: -1, ty: -1));
        byte[] file = w.Document(10, 5, [w.Uniform(1, s_red)], [Compressed(Page([Layer([square])]))]);
        using Raster<Rgba8> raster = CdrDrawTests.Draw(file);
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Fact]
    public void AMasterLayerIsDrawnOnThePagesThatListIt()
    {
        // The master page holds the objects; a page lists the layer with the same flags but no objects. Guides (0x0A) are not drawn.
        CdrFiles w = new();
        byte[] square = Object(Loda(1, w.Rect(2, 2), fill: 1), w.Trfd(tx: -1, ty: -1));
        byte[] guide = Object(Loda(1, w.Rect(10, 5), fill: 2), w.Trfd(tx: -5, ty: -2.5));
        byte[][] master = [Layer([square], 0x00010040), Layer([guide], 0x0001004A)];
        byte[][] page = [Layer([], 0x00000040), Layer([], 0x00010040), Layer([], 0x0001004A)];
        byte[] file = w.Document(10, 5, [w.Uniform(1, s_red), w.Uniform(2, Rgb(0, 0, 255))], [Page(page)], master);
        using Raster<Rgba8> raster = CdrDrawTests.Draw(file);
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Fact]
    public void VersionsOneAndTwoFailClearly()
    {
        UnsupportedFormatException wl = Assert.Throws<UnsupportedFormatException>(() => VectorDrawing.Load("WLm\x05\0\0\0\0\0\0\0\0\0\0\0\0"u8.ToArray()));
        Assert.Contains("CorelDRAW 1 or 2", wl.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BrokenFilesFailCleanly()
    {
        CdrFiles w = new();
        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(w.Document(10, 5, [], [])));
        byte[] unknown = RedSquare(w);
        unknown[11] = (byte)'#';
        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(unknown));
        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(ZipX4([])));
    }

    [Fact]
    public void EveryCutOfAFileLoadsOrFailsCleanly()
    {
        CdrFiles w = new();
        byte[] file = CdrDrawTests.Sampler(w);
        for (int length = 12; length < file.Length; length += 7)
        {
            try
            {
                VectorDrawing drawing = VectorDrawing.Load(file.AsMemory(0, length));
                foreach (VectorPage page in drawing.Pages)
                {
                    using Raster<Rgba8> raster = page.Rasterize<Rgba8>(CdrDrawTests.Tenth);
                }
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Fact]
    public void FlippedBytesLoadOrFailCleanly()
    {
        byte[] file = CdrDrawTests.Sampler(new CdrFiles());
        Random random = new(7);
        for (int round = 0; round < 200; round++)
        {
            byte[] copy = (byte[])file.Clone();
            for (int i = 0; i < 4; i++)
            {
                copy[random.Next(12, copy.Length)] = (byte)random.Next(256);
            }

            try
            {
                VectorDrawing drawing = VectorDrawing.Load(copy);
                foreach (VectorPage page in drawing.Pages)
                {
                    using Raster<Rgba8> raster = page.Rasterize<Rgba8>(CdrDrawTests.Tenth);
                }
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Fact]
    public void TheDispThumbnailIsRead()
    {
        CdrFiles w = new();
        byte[] dib = [.. U32(40), .. S32(2), .. S32(2), .. U16(1), .. U16(24), .. U32(0), .. U32(16), .. S32(0), .. S32(0), .. U32(0), .. U32(0),
            0, 0, 255, 0, 0, 255, 0, 0, 0, 0, 255, 0, 0, 255, 0, 0];
        byte[] file = w.Document(10, 5, [], [Page([])], extra: [Chunk("DISP", [.. U32(0), .. dib])]);
        VectorDrawing drawing = VectorDrawing.Load(file);

        Assert.NotNull(drawing.Thumbnail);
        Assert.Equal((2, 2), (drawing.Thumbnail!.Width, drawing.Thumbnail.Height));
        Assert.Equal(255, drawing.Thumbnail.GetPixel(0, 0).R);
    }

    [Fact]
    public void SkippedObjectsAreWarnedAbout()
    {
        CdrFiles w = new();
        byte[] unknown = Object(Loda(0x7F, Zeros(8)));
        VectorDrawing drawing = VectorDrawing.Load(w.Document(10, 5, [], [Page([Layer([unknown])])]));

        Assert.Contains(drawing.Warnings, d => d.Id == "Cdr.ObjectSkipped");
        Assert.All(drawing.Warnings, d => Assert.Equal("Cdr", d.Source));
    }

    [Fact]
    public void TheFormatDetectsCorelDrawFilesOnly()
    {
        FormatInfo format = VectorFormat.Cdr;
        Assert.True(format.Matches(RedSquare(new CdrFiles()).AsSpan(0, 16)));
        Assert.True(format.Matches(ZipX6(RedSquare(new CdrFiles(1600))).AsSpan(0, 64)));
        Assert.True(format.Matches("WLm\x05\0\0\0\0"u8));
        Assert.False(format.Matches("RIFF\0\0\0\0WEBPVP8 "u8));
        Assert.False(format.Matches(OdgFiles.Package("<draw:page/>").AsSpan(0, 200)));
        Assert.Contains("cdr", format.Extensions);
        Assert.False(VectorFormat.Odg.Matches(RedSquare(new CdrFiles()).AsSpan(0, 16)));
    }

    [Fact]
    public void RasterLoadDrawsAPageThroughTheFormat()
    {
        byte[] data = RedSquare(new CdrFiles());
        EgamiContext context = EgamiContext.Default.WithFormat(VectorFormat.Cdr);

        RasterInfo info = Raster.Probe(data, context);
        Assert.Equal(VectorFormat.Cdr, info.Format);
        Assert.Equal(1, info.FrameCount);

        using Raster<Rgba8> raster = Raster.Load<Rgba8>(data, context, new VectorDecodeOptions { Dpi = 10 });
        CdrDrawTests.AssertRedSquare(raster);
    }

    [Fact]
    public void LatinTextOfTheTreeIsNotMistakenForAList()
    {
        // A record whose data starts with a list's type is still a record.
        CdrFiles w = new();
        byte[] file = w.Document(10, 5, [Chunk("note", Encoding.Latin1.GetBytes("LISTpage"))], [Page([])]);
        Assert.Single(VectorDrawing.Load(file).Pages);
    }
}
