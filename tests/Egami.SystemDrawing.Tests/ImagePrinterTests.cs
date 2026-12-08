using Egami.Formats;
using Egami.Formats.Bmp;
using Egami.Formats.Jpeg;
using Egami.Formats.Tiff;
using Egami.Pixels;
using Egami.SystemDrawing.Printing;

namespace Egami.SystemDrawing.Tests;

/// <summary>
/// Egami's image printer (System.Drawing has none): the formats, colors, file names and resolutions it writes, and that it lays
/// pages out as Microsoft Print to PDF does.
/// </summary>
[Collection(SharedPrinters.Name)]
public sealed class ImagePrinterTests : IDisposable
{
    private const string Printer = "Test image printer";
    private readonly string _folder = Directory.CreateTempSubdirectory("egami-image-printer-").FullName;

    public ImagePrinterTests() => SystemDrawingOptions.Printers.Clear();

    public void Dispose()
    {
        SystemDrawingOptions.Printers.Clear();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void OnePagePrintsToTheFileAtTheChosenResolution()
    {
        SystemDrawingOptions.Printers.AddImagePrinter(Printer, new ImagePrinterOptions { Resolution = 100 });
        string file = Print("page.png", pages: 1);

        Assert.Equal([file], Files());
        using Raster page = Raster.Load(file);
        Assert.Equal((850, 1100), (page.Width, page.Height));
        Assert.Equal(100, page.Metadata.Resolution!.Value.ToPerInch().X, 0.01);
        using Raster<Rgba8> rgba = page.As<Rgba8>();
        Assert.Equal(new Rgba8(255, 0, 0, 255), rgba.GetPixel(150, 150));  // the 100 x 100 square at the margin, in red
        Assert.Equal(Rgba8.White, rgba.GetPixel(50, 50));
    }

    [Fact]
    public void MorePagesNumberEachFile()
    {
        SystemDrawingOptions.Printers.AddImagePrinter(Printer, new ImagePrinterOptions { Resolution = 50 });
        Print("report.jpg", pages: 3);

        Assert.Equal(["report-1.jpg", "report-2.jpg", "report-3.jpg"], Files().Select(Path.GetFileName));
        Assert.Same(JpegFormat.Info, Raster.Probe(Path.Combine(_folder, "report-2.jpg")).Format);
    }

    [Fact]
    public void TheExtensionChoosesTheFormat()
    {
        SystemDrawingOptions.Printers.AddImagePrinter(Printer, new ImagePrinterOptions { Resolution = 50 });
        Assert.Same(BmpFormat.Info, Raster.Probe(Print("page.bmp", pages: 1)).Format);
        Assert.Same(TiffFormat.Info, Raster.Probe(Print("page.tif", pages: 1)).Format);
        Assert.Same(JpegFormat.Info, Raster.Probe(Print("page.jpeg", pages: 1)).Format);
    }

    [Fact]
    public void TheExtensionChoosesTheImagePrinterOverTheNamedOne()
    {
        SystemDrawingOptions.Printers.AddPdf(_ => throw new InvalidOperationException("The PDF printer was chosen."));
        SystemDrawingOptions.Printers.AddImagePrinter(options: new ImagePrinterOptions { Resolution = 50 });
        using PrintDocument document = Document(1, PrinterRegistry.PdfPrinterName);
        document.PrinterSettings.PrintToFile = true;
        document.PrinterSettings.PrintFileName = Path.Combine(_folder, "chosen.png");
        document.Print();
        Assert.Equal(["chosen.png"], Files().Select(Path.GetFileName));
    }

    [Fact]
    public void BlackAndWhiteTiffIsOneFileInGroup4()
    {
        SystemDrawingOptions.Printers.AddImagePrinter(Printer, new ImagePrinterOptions { Resolution = 75, ColorMode = ImageColorMode.BlackAndWhite });
        string file = Print("fax.tiff", pages: 2);

        Assert.Equal([file], Files());
        using RasterList pages = Raster.LoadAll(file);
        Assert.Equal(2, pages.Count);
        Assert.Equal(TiffCompression.CcittGroup4, ((TiffDetails)pages[0].Metadata.FormatDetails!).Compression);
        using Raster<Gray8> gray = pages[1].As<Gray8>();
        Assert.Equal(0, gray.GetPixel(112, 112).L);  // red is darker than half: black
        Assert.Equal(255, gray.GetPixel(30, 30).L);
    }

    [Fact]
    public void PagesWithoutColorPrintInGray()
    {
        SystemDrawingOptions.Printers.AddImagePrinter(Printer, new ImagePrinterOptions { Resolution = 50 });
        using PrintDocument document = Document(1, Printer);
        document.DefaultPageSettings.Color = false;
        document.PrinterSettings.PrintToFile = true;
        document.PrinterSettings.PrintFileName = Path.Combine(_folder, "gray.png");
        document.Print();

        using Raster page = Raster.Load(Path.Combine(_folder, "gray.png"));
        Assert.IsType<Raster<Gray8>>(page);
    }

    [Fact]
    public void EmfPagesAreMetafiles()
    {
        SystemDrawingOptions.Printers.AddImagePrinter(Printer);
        Print("page.emf", pages: 2);

        Assert.Equal(["page-1.emf", "page-2.emf"], Files().Select(Path.GetFileName));
        using Imaging.Metafile emf = new(Path.Combine(_folder, "page-2.emf"));
        Assert.Equal(300, emf.HorizontalResolution);  // the image printer's default resolution
    }

    [Fact]
    public void CancellingDeletesWhatWasWritten()
    {
        SystemDrawingOptions.Printers.AddImagePrinter(Printer, new ImagePrinterOptions { Resolution = 50 });
        using PrintDocument document = Document(3, Printer);
        document.PrintPage += (_, e) => e.Cancel = _printed == 3;
        document.PrinterSettings.PrintToFile = true;
        document.PrinterSettings.PrintFileName = Path.Combine(_folder, "cancelled.png");
        document.Print();
        Assert.Empty(Files());
    }

    [Fact]
    public void PrintingToThePrinterNamesTheFileAfterTheDocument()
    {
        SystemDrawingOptions.Printers.AddImagePrinter(Printer, new ImagePrinterOptions { Resolution = 50, Format = ImagePrintFormat.Bmp, Directory = _folder });
        using PrintDocument document = Document(1, Printer);
        document.DocumentName = "Q3: report?";
        document.Print();
        Assert.Equal(["Q3_ report_.bmp"], Files().Select(Path.GetFileName));
    }

    [Fact]
    public void PagesHaveThePdfPrintersPapersAtTheChosenResolution()
    {
        SystemDrawingOptions.Printers.AddImagePrinter(Printer, new ImagePrinterOptions { Resolution = 150 });
        PrinterSettings settings = new() { PrinterName = Printer };
        Assert.Equal((PrinterResolutionKind.Custom, 150, 150), (settings.DefaultPageSettings.PrinterResolution.Kind, settings.DefaultPageSettings.PrinterResolution.X, settings.DefaultPageSettings.PrinterResolution.Y));
        Assert.Equal(new Rectangle(0, 0, 850, 1100), settings.DefaultPageSettings.Bounds);
    }

    [Fact]
    public void AWriterWritesToStreams()
    {
        List<MemoryStream> streams = [];
        using (ImagePageWriter writer = new(_ => { MemoryStream s = new(); streams.Add(s); return s; }, ImagePrintFormat.Png, new ImagePrinterOptions { Resolution = 72 }))
        {
            for (int i = 0; i < 2; i++)
            {
                Egami.Drawing.Canvas canvas = writer.BeginPage(144, 72, 72);
                canvas.FillRect(new Egami.Drawing.RectF(0, 0, 10, 10), new Egami.Drawing.SolidPaint(new Rgba8(0, 0, 255, 255)));
                writer.EndPage();
            }

            writer.Close();
            Assert.Empty(writer.Files);
        }

        Assert.Equal(2, streams.Count);
        streams[1].Position = 0;
        using Raster page = Raster.Load(streams[1]);
        Assert.Equal((144, 72), (page.Width, page.Height));
        using Raster<Rgba8> rgba = page.As<Rgba8>();
        Assert.Equal(new Rgba8(0, 0, 255, 255), rgba.GetPixel(5, 5));
    }

    private int _printed;

    private string Print(string name, int pages)
    {
        using PrintDocument document = Document(pages, Printer);
        document.PrinterSettings.PrintToFile = true;
        document.PrinterSettings.PrintFileName = Path.Combine(_folder, name);
        document.Print();
        return Path.Combine(_folder, name);
    }

    /// <summary>A document whose pages each fill a 100 x 100 red square at the top left margin.</summary>
    private PrintDocument Document(int pages, string printer)
    {
        PrintDocument document = new();
        document.PrinterSettings.PrinterName = printer;
        _printed = 0;
        document.PrintPage += (_, e) =>
        {
            _printed++;
            e.Graphics!.FillRectangle(Brushes.Red, e.MarginBounds.Left, e.MarginBounds.Top, 100, 100);
            e.HasMorePages = _printed < pages;
        };
        return document;
    }

    private string[] Files() => [.. Directory.GetFiles(_folder).Order(StringComparer.Ordinal)];
}

/// <summary>Tests that change <see cref="SystemDrawingOptions.Printers"/>, which is shared, run one at a time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SharedPrinters
{
    /// <summary>The collection's name.</summary>
    public const string Name = "Printer registry";
}
