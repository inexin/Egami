using Egami.Formats;
using Egami.Formats.Extended;
using Egami.Formats.Extended.DjVu;
using Egami.Formats.Jbig2;
using Egami.Pixels;

namespace Egami.DocSamples;

[Collection("Samples")]
public class Jbig2
{
    [Fact]
    public void Load()
    {
        using SampleFiles files = new();

        #region jbig2-load
        // A standalone .jb2 file is detected like any other format; each page loads as Gray8, black 0 and white 255.
        using Raster first = Raster.Load("book.jb2");
        using RasterList pages = Raster.LoadAll("book.jb2");
        using Raster third = Raster.Load("book.jb2", options: new Jbig2ReaderOptions { Page = 2 });
        #endregion

        Assert.Equal(3, pages.Count);
        Assert.Equal(Gray8.Layout, first.Layout);
    }

    [Fact]
    public void Embedded()
    {
        using SampleFiles files = new();
        byte[] globalsStream = File.ReadAllBytes("book-globals.bin");
        byte[] imageStream = File.ReadAllBytes("book-page1.bin");

        #region jbig2-embedded
        // A PDF's JBIG2Decode image has no file header, so name the format. Parse the JBIG2Globals stream once and share it:
        // every image of the document that refers to it reuses its decoded symbols.
        Jbig2Globals globals = Jbig2Globals.Parse(globalsStream);
        using Raster image = Raster.Load(imageStream, Jbig2Format.Info, options: new Jbig2ReaderOptions { Globals = globals });
        #endregion

        Assert.True(((Jbig2Details)image.Metadata.FormatDetails!).UsesGlobals);
    }

    [Fact]
    public void Details()
    {
        using SampleFiles files = new();

        #region jbig2-details
        using Raster page = Raster.Load("book.jb2");
        var details = (Jbig2Details)page.Metadata.FormatDetails!;
        Console.WriteLine($"Page {details.PageIndex}, {details.Organization}, regions {details.Regions}");
        Console.WriteLine($"Default pixel {details.DefaultPixel}, combined by {details.CombinationOperator}, lossless {details.Lossless}");
        #endregion

        Assert.Equal(Jbig2Organization.Sequential, details.Organization);
        Assert.True(details.Regions.HasFlag(Jbig2RegionKinds.Text));
    }

    [Fact]
    public void Write()
    {
        using SampleFiles files = new();
        using Raster<Gray8> scan = Raster.Load<Gray8>("book.jb2");

        #region jbig2-write
        // Pack a bilevel page eight pixels a byte, most significant bit first, 1 for black; each row starts on a whole byte.
        int stride = (scan.Width + 7) / 8;
        byte[] rows = new byte[stride * scan.Height];
        for (int y = 0; y < scan.Height; y++)
        {
            Span<Gray8> row = scan.Row(y);
            for (int x = 0; x < scan.Width; x++)
            {
                if (row[x].L < 128)
                {
                    rows[(y * stride) + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                }
            }
        }

        // One generic region, lossless: the bytes of a PDF image with /Filter /JBIG2Decode.
        byte[] stream = Jbig2Encoder.Encode(rows, scan.Width, scan.Height);

        // Or a standalone .jb2 file, which Raster.Load reads back.
        Jbig2Page page = new(scan.Width, scan.Height) { Bitmap = rows, Resolution = 300 };
        File.WriteAllBytes("page.jb2", Jbig2Encoder.EncodeFile([page]));
        #endregion

        using Raster<Gray8> back = Raster.Load<Gray8>("page.jb2");
        using Raster<Gray8> again = Raster.Load<Gray8>(stream, Jbig2Format.Info);
        Assert.Equal((scan.Width, scan.Height), (back.Width, again.Height));
    }

    [Fact]
    public void Symbols()
    {
        using SampleFiles files = new();
        List<byte[]> streams = [];

        #region jbig2-symbols
        // Text pages coded once as shapes (here a DjVu document's JB2 shapes) become JBIG2 symbols: the shapes several pages
        // share go in the globals, a PDF's /JBIG2Globals stream, and each page codes its own shapes and where they are drawn.
        using DjVuBook book = DjVuBook.Open("pages.djvu", EgamiContext.Default.WithDjVu());
        List<Jbig2Symbol>? shared = null;
        for (int i = 0; i < book.PageCount; i++)
        {
            using DjVuPage page = book.ReadPage(i);
            shared ??= page.SharedShapes?.Shapes.Select(s => new Jbig2Symbol(s.Width, s.Height, s.Rows)).ToList();
            Jbig2Page symbols = new(page.Width, page.Height) { Resolution = page.Resolution };
            foreach (DjVuShape shape in page.Shapes)
            {
                symbols.Symbols.Add(new Jbig2Symbol(shape.Width, shape.Height, shape.Rows));
            }

            foreach (DjVuBlit blit in page.Blits)
            {
                // Symbol numbers count the shared symbols first, then the page's own, as DjVu's blits do.
                symbols.Placements.Add(new Jbig2Placement(blit.Shape, blit.X, blit.Y));
            }

            streams.Add(Jbig2Encoder.Encode(symbols, shared));
        }

        byte[]? globals = shared is null ? null : Jbig2Encoder.EncodeGlobals(shared);
        #endregion

        Jbig2Globals parsed = Jbig2Globals.Parse(globals!);
        using Raster first = Raster.Load(streams[0], Jbig2Format.Info, options: new Jbig2ReaderOptions { Globals = parsed, Recovery = RecoveryMode.Strict });
        Assert.True(((Jbig2Details)first.Metadata.FormatDetails!).UsesGlobals);
    }
}
