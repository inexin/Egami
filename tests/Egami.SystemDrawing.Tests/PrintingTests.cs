using Egami.Drawing;
using Egami.SystemDrawing.Printing;

namespace Egami.SystemDrawing.Tests;

/// <summary>
/// Printing, checked against what System.Drawing.Common gives on Windows with its PDF printer (egami-compare, sysdrawing
/// printing probes): the expected values here are copied from those measurements.
/// </summary>
[Collection(SharedPrinters.Name)]
public sealed class PrintingTests : IDisposable
{
    private readonly CountingWriter _writer = new();

    public PrintingTests()
    {
        SystemDrawingOptions.Printers.Clear();
        SystemDrawingOptions.Printers.AddPdf(job => _writer.Open(job));
    }

    public void Dispose()
    {
        SystemDrawingOptions.Printers.Clear();
        _writer.Dispose();
    }

    [Fact]
    public void FreshSettingsAreThePdfPrintersDefaults()
    {
        PrinterSettings settings = new() { PrinterName = PrinterRegistry.PdfPrinterName };
        Assert.True(settings.IsValid);
        Assert.Equal((true, (short)1, 0, 0, 0, 9999), (settings.Collate, settings.Copies, settings.FromPage, settings.ToPage, settings.MinimumPage, settings.MaximumPage));
        Assert.Equal((PrintRange.AllPages, false, ""), (settings.PrintRange, settings.PrintToFile, settings.PrintFileName));
        Assert.Same(settings.DefaultPageSettings, settings.DefaultPageSettings);
        Assert.Same(settings, settings.DefaultPageSettings.PrinterSettings);

        PageSettings page = settings.DefaultPageSettings;
        Assert.Equal(new Rectangle(0, 0, 850, 1100), page.Bounds);
        Assert.Equal((true, false, 0f, 0f), (page.Color, page.Landscape, page.HardMarginX, page.HardMarginY));
        Assert.Equal(new Margins(100, 100, 100, 100), page.Margins);
        Assert.Equal(("Letter", PaperKind.Letter, 850, 1100), (page.PaperSize.PaperName, page.PaperSize.Kind, page.PaperSize.Width, page.PaperSize.Height));
        Assert.Equal((PaperSourceKind.FormSource, 15), (page.PaperSource.Kind, page.PaperSource.RawKind));
        Assert.Equal((PrinterResolutionKind.Custom, 600, 600), (page.PrinterResolution.Kind, page.PrinterResolution.X, page.PrinterResolution.Y));
        Assert.Equal(new RectangleF(0, 0, 850, 1100), page.PrintableArea);
    }

    [Fact]
    public void ClonesShareOrCopyAsDotNetDoes()
    {
        PrinterSettings settings = new() { PrinterName = PrinterRegistry.PdfPrinterName, Copies = 3 };
        PrinterSettings copy = (PrinterSettings)settings.Clone();
        Assert.Equal(3, copy.Copies);
        Assert.Same(settings.DefaultPageSettings, copy.DefaultPageSettings);  // .NET shares it

        PageSettings page = (PageSettings)settings.DefaultPageSettings.Clone();
        Assert.NotSame(settings.DefaultPageSettings, page);
        Assert.Same(settings, page.PrinterSettings);
        Assert.NotSame(settings.DefaultPageSettings.Margins, page.Margins);
    }

    [Fact]
    public void UnitsConvertAsDotNetDoes()
    {
        Assert.Equal(370, PrinterUnitConvert.Convert(37.0, PrinterUnit.Display, PrinterUnit.ThousandthsOfAnInch));
        Assert.Equal(-50, PrinterUnitConvert.Convert(-5, PrinterUnit.Display, PrinterUnit.ThousandthsOfAnInch));
        Assert.Equal(new System.Drawing.Size(8500, 11000), PrinterUnitConvert.Convert(new System.Drawing.Size(850, 1100), PrinterUnit.Display, PrinterUnit.ThousandthsOfAnInch));
        Assert.Equal(new System.Drawing.Point(370, -50), PrinterUnitConvert.Convert(new System.Drawing.Point(37, -5), PrinterUnit.Display, PrinterUnit.ThousandthsOfAnInch));
    }

    [Fact]
    public void EventsComeInDotNetsOrder()
    {
        List<string> events = [];
        using PrintDocument document = Logged(events, pages: 2);
        document.Print();
        Assert.Equal(
            [
                "BeginPrint PrintToPrinter",
                "QueryPageSettings 0",
                "PrintPage 0 0,0,850,1100",
                "QueryPageSettings 1",
                "PrintPage 1 0,0,850,1100",
                "EndPrint PrintToPrinter False",
            ],
            events);
        Assert.Equal((2, 0, true), (_writer.Pages, _writer.Aborts, _writer.Closed));
    }

    [Fact]
    public void CancellingInBeginPrintEndsWithNoFile()
    {
        List<string> events = [];
        using PrintDocument document = Logged(events, pages: 1);
        document.BeginPrint += (_, e) => e.Cancel = true;
        document.Print();
        Assert.Equal(["BeginPrint PrintToPrinter", "EndPrint PrintToPrinter True"], events);
        Assert.Equal(0, _writer.Opened);
    }

    [Fact]
    public void CancellingOnTheSecondPageLeavesAnEmptyFile()
    {
        List<string> events = [];
        using PrintDocument document = Logged(events, pages: 3);
        document.PrintPage += (_, e) => e.Cancel = e.PageSettings is not null && events.Count(x => x.StartsWith("PrintPage", StringComparison.Ordinal)) == 2;
        document.Print();
        Assert.Equal("EndPrint PrintToPrinter False", events[^1]);  // .NET does not report the page's cancel here
        Assert.Equal((1, 1, false), (_writer.Opened, _writer.Aborts, _writer.Closed));  // the writer drops the job, as the spooler does
    }

    [Fact]
    public void AnExceptionInPrintPageStillEndsThePrint()
    {
        List<string> events = [];
        using PrintDocument document = Logged(events, pages: 1);
        document.PrintPage += (_, _) => throw new FormatException();
        Assert.Throws<FormatException>(document.Print);
        Assert.Equal("EndPrint PrintToPrinter False", events[^1]);
    }

    [Fact]
    public void OriginAtMarginsMovesTheGraphics()
    {
        using PrintDocument document = new() { OriginAtMargins = true };
        document.PrinterSettings.PrinterName = PrinterRegistry.PdfPrinterName;
        document.DefaultPageSettings.PaperSize = new PaperSize("A4", 827, 1169) { RawKind = (int)PaperKind.A4 };
        document.DefaultPageSettings.Landscape = true;
        (Rectangle Page, Rectangle Margins, float Dpi, float[] Transform)? seen = null;
        document.PrintPage += (_, e) => seen = (e.PageBounds, e.MarginBounds, e.Graphics!.DpiX, e.Graphics.Transform.Elements);
        document.Print();
        Assert.Equal(new Rectangle(0, 0, 1169, 827), seen!.Value.Page);
        Assert.Equal(new Rectangle(100, 100, 969, 627), seen.Value.Margins);
        Assert.Equal(600, seen.Value.Dpi);
        Assert.Equal([1, 0, 0, 1, 100, 100], seen.Value.Transform);
    }

    [Theory]
    [InlineData(false, 300, 600, 850 * 3 - 60, 1100 * 6 - 360)]
    [InlineData(true, 300, 600, 1100 * 3 - 180, 850 * 6 - 120)]
    public void EachAxisOfATurnedPageKeepsItsResolutionAndMargin(bool landscape, int dpiX, int dpiY, int width, int height)
    {
        SystemDrawingOptions.Printers.Add("Margins", _writer.Open, new PrinterCapabilities { HardMarginX = 10, HardMarginY = 30 });
        using PrintDocument document = new();
        document.PrinterSettings.PrinterName = "Margins";
        document.DefaultPageSettings.Landscape = landscape;
        document.DefaultPageSettings.PrinterResolution = new PrinterResolution { Kind = PrinterResolutionKind.Custom, X = dpiX, Y = dpiY };
        RectangleF clip = default;
        document.PrintPage += (_, e) =>
        {
            e.Graphics!.PageUnit = GraphicsUnit.Pixel;
            clip = e.Graphics.VisibleClipBounds;
        };

        document.Print();

        Assert.Equal(new SizeF(width, height), clip.Size);
    }

    [Fact]
    public void AssignedPageSettingsSurviveNewPrinterSettings()
    {
        using PrintDocument document = new();
        PageSettings page = new() { Landscape = true };
        document.DefaultPageSettings = page;
        document.PrinterSettings = new PrinterSettings { PrinterName = PrinterRegistry.PdfPrinterName };
        Assert.Same(page, document.DefaultPageSettings);
    }

    [Fact]
    public void AssignedPageSettingsPrintWithTheNewPrintersMargins()
    {
        SystemDrawingOptions.Printers.Add("Margins", _writer.Open, new PrinterCapabilities { HardMarginX = 10, HardMarginY = 30 });
        using PrintDocument document = new();
        PageSettings page = new(new PrinterSettings { PrinterName = PrinterRegistry.PdfPrinterName }) { Landscape = true };
        document.DefaultPageSettings = page;
        document.PrinterSettings = new PrinterSettings { PrinterName = "Margins" };
        (float X, float Y, bool Landscape, string Printer)? seen = null;
        document.PrintPage += (_, e) => seen = (e.PageSettings.HardMarginX, e.PageSettings.HardMarginY, e.PageSettings.Landscape, e.PageSettings.PrinterSettings.PrinterName);

        document.Print();

        Assert.Equal((10f, 30f, true, "Margins"), seen);
        Assert.Equal("Margins", _writer.Job!.PageSettings.PrinterSettings.PrinterName);
        Assert.Equal(PrinterRegistry.PdfPrinterName, page.PrinterSettings.PrinterName); // the application's object is as it was
    }

    [Fact]
    public void TheNamedPrinterKeepsAFileOfItsOwnType()
    {
        using CountingWriter other = new();
        SystemDrawingOptions.Printers.Add("Second PDF", other.Open, extensions: ".pdf");
        using PrintDocument document = new();
        document.PrinterSettings.PrinterName = "Second PDF";
        document.PrinterSettings.PrintToFile = true;
        document.PrinterSettings.PrintFileName = "out.pdf";
        document.PrintPage += (_, _) => { };

        document.Print();

        Assert.Equal((1, 0), (other.Opened, _writer.Opened));
    }

    [Fact]
    public void AnUnknownPrinterThrowsWithAHint()
    {
        using PrintDocument document = new();
        document.PrinterSettings.PrinterName = "No such printer";
        Assert.False(document.PrinterSettings.IsValid);
        InvalidPrinterException e = Assert.Throws<InvalidPrinterException>(document.Print);
        Assert.Contains("No such printer", e.Message, StringComparison.Ordinal);
        Assert.Contains("SystemDrawingOptions.Printers", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithNoDefaultPrinterPrintThrows()
    {
        using PrintDocument document = new();
        Assert.False(document.PrinterSettings.IsDefaultPrinter && document.PrinterSettings.IsValid);
        Assert.Throws<InvalidPrinterException>(document.Print);
        Assert.Equal(0, _writer.Opened);
    }

    [Fact]
    public void PrintToFilePicksTheWriterByExtension()
    {
        SystemDrawingOptions.Printers.Default = PrinterRegistry.PdfPrinterName;
        using PrintDocument document = new();
        document.PrinterSettings.PrintToFile = true;
        document.PrinterSettings.PrintFileName = "out.pdf";
        document.PrintPage += (_, e) => e.Graphics!.FillRectangle(Brushes.Black, 0, 0, 10, 10);
        document.Print();
        Assert.Equal(("out.pdf", PrinterRegistry.PdfPrinterName), (_writer.Job!.FileName, _writer.Job.PrinterName));
        Assert.Equal(1, _writer.Pages);
    }

    [Fact]
    public void ThePreviewGivesAMetafilePerPage()
    {
        using PrintDocument document = new();
        document.PrinterSettings.PrinterName = PrinterRegistry.PdfPrinterName;
        int pages = 0;
        document.PrintPage += (_, e) =>
        {
            e.Graphics!.DrawString("Page", SystemFonts.DefaultFont, Brushes.Black, 100, 100);
            e.HasMorePages = ++pages < 2;
        };
        PreviewPrintController preview = new();
        document.PrintController = preview;
        document.Print();
        PreviewPageInfo[] info = preview.GetPreviewPageInfo();
        Assert.Equal(2, info.Length);
        Assert.All(info, p => Assert.IsType<Metafile>(p.Image));
        Assert.Equal(new System.Drawing.Size(850, 1100), info[0].PhysicalSize);
        Assert.Equal(0, _writer.Opened);
    }

    [Fact]
    public void ThePreviewCanGiveBitmaps()
    {
        using PrintDocument document = new();
        document.PrinterSettings.PrinterName = PrinterRegistry.PdfPrinterName;
        document.PrintPage += (_, e) => e.Graphics!.FillRectangle(Brushes.Black, 0, 0, 100, 100);
        PreviewPrintController preview = new() { PreviewResolution = 96 };
        document.PrintController = preview;
        document.Print();
        Bitmap page = Assert.IsType<Bitmap>(Assert.Single(preview.GetPreviewPageInfo()).Image);
        Assert.Equal((816, 1056), (page.Width, page.Height));
        Assert.Equal(Color.Black.ToArgb(), page.GetPixel(50, 50).ToArgb());
        Assert.Equal(Color.White.ToArgb(), page.GetPixel(200, 200).ToArgb());
    }

    [Fact]
    public void DevModeIsNotSupported()
    {
        PrinterSettings settings = new() { PrinterName = PrinterRegistry.PdfPrinterName };
#pragma warning disable EGSD0001 // Windows-only members
        Assert.Throws<PlatformNotSupportedException>(() => settings.GetHdevmode());
        Assert.Throws<PlatformNotSupportedException>(() => settings.DefaultPageSettings.CopyToHdevmode(IntPtr.Zero));
#pragma warning restore EGSD0001
    }

    private static PrintDocument Logged(List<string> events, int pages)
    {
        PrintDocument document = new();
        document.PrinterSettings.PrinterName = PrinterRegistry.PdfPrinterName;
        int page = 0;
        document.BeginPrint += (_, e) => events.Add($"BeginPrint {e.PrintAction}");
        document.QueryPageSettings += (_, _) => events.Add($"QueryPageSettings {page}");
        document.PrintPage += (_, e) =>
        {
            Rectangle b = e.PageBounds;
            events.Add($"PrintPage {page} {b.X},{b.Y},{b.Width},{b.Height}");
            e.HasMorePages = ++page < pages;
        };
        document.EndPrint += (_, e) => events.Add($"EndPrint {e.PrintAction} {e.Cancel}");
        return document;
    }

    /// <summary>A page writer that counts what it is asked to do.</summary>
    private sealed class CountingWriter : IDisposable
    {
        public int Opened { get; private set; }

        public int Pages { get; private set; }

        public int Aborts { get; private set; }

        public bool Closed { get; private set; }

        public PrintJob? Job { get; private set; }

        public PageWriter Open(PrintJob job)
        {
            Opened++;
            Job = job;
            return new Writer(this);
        }

        public void Dispose()
        {
        }

        private sealed class Writer(CountingWriter owner) : PageWriter
        {
            protected override Canvas OnBeginPage(float width, float height, float resolution) => new PictureRecorder(new Egami.Drawing.RectF(0, 0, width, height));

            protected override void OnEndPage(Canvas canvas) => owner.Pages++;

            protected override void OnClose() => owner.Closed = true;

            protected override void OnAbort() => owner.Aborts++;
        }
    }
}
