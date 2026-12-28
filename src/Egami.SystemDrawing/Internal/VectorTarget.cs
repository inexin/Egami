using Egami.Drawing;
using Egami.SystemDrawing.Printing;

namespace Egami.SystemDrawing.Internal;

/// <summary>A canvas a Graphics draws vectors on rather than pixels: a recording metafile, or a printer page.</summary>
internal abstract class VectorTarget
{
    /// <summary>Gets the canvas, in device pixels.</summary>
    public abstract Canvas Canvas { get; }

    /// <summary>Gets the size of the device, in device pixels.</summary>
    public abstract SizeF Size { get; }

    /// <summary>Gets the device's horizontal resolution.</summary>
    public abstract float DpiX { get; }

    /// <summary>Gets the device's vertical resolution.</summary>
    public abstract float DpiY { get; }

    /// <summary>Runs one drawing call on the canvas, clipped, and notes the area it can touch.</summary>
    /// <param name="area">The device area the call can touch, or null when it has none of its own (a Clear).</param>
    /// <param name="clip">The clip in device pixels, or null.</param>
    /// <param name="draw">The call.</param>
    public void Draw(RectF? area, Path? clip, Action<Canvas> draw)
    {
        Canvas canvas = Canvas;
        int count = canvas.Save();
        try
        {
            if (clip is not null)
            {
                canvas.ClipPath(clip, ClipOp.Intersect, antialias: false);
            }

            draw(canvas);
        }
        finally
        {
            canvas.RestoreToCount(count);
        }

        if (area is RectF a && a.Width > 0 && a.Height > 0 && a.IsFinite)
        {
            Drawn(a);
        }
    }

    /// <summary>Notes the device area a call can touch; nothing by default.</summary>
    /// <param name="area">The area.</param>
    protected virtual void Drawn(RectF area)
    {
    }
}

/// <summary>A printer page a Graphics draws on: a canvas in the printer's device pixels.</summary>
/// <param name="canvas">The canvas.</param>
/// <param name="size">The printable area in device pixels, which bounds the visible clip.</param>
/// <param name="dpiX">The horizontal resolution.</param>
/// <param name="dpiY">The vertical resolution.</param>
internal sealed class PageTarget(Canvas canvas, SizeF size, float dpiX, float dpiY) : VectorTarget
{
    /// <summary>Initializes a new instance of the <see cref="PageTarget"/> class for a page's geometry.</summary>
    /// <param name="canvas">The canvas.</param>
    /// <param name="page">The page.</param>
    public PageTarget(Canvas canvas, PageGeometry page)
        : this(canvas, new SizeF(page.DeviceWidth, page.DeviceHeight), page.DpiX, page.DpiY)
    {
        Antialias = page.Antialias;
    }

    /// <summary>Gets a value indicating whether the printer draws antialiased, as <see cref="PrinterCapabilities.Antialias"/> says.</summary>
    public bool Antialias { get; }

    /// <inheritdoc/>
    public override Canvas Canvas => canvas;

    /// <inheritdoc/>
    public override SizeF Size => size;

    /// <inheritdoc/>
    public override float DpiX => dpiX;

    /// <inheritdoc/>
    public override float DpiY => dpiY;
}

/// <summary>A page's geometry on its printer: resolution, paper in device pixels, hard margins and orientation.</summary>
internal sealed class PageGeometry
{
    private PageGeometry(float dpiX, float dpiY, int portraitWidth, int portraitHeight, int deviceWidth, int deviceHeight, float hardX, float hardY, bool landscape, Rectangle bounds, float paperWidth, float paperHeight, bool antialias)
    {
        Antialias = antialias;
        DpiX = dpiX;
        DpiY = dpiY;
        PortraitWidth = portraitWidth;
        PortraitHeight = portraitHeight;
        DeviceWidth = deviceWidth;
        DeviceHeight = deviceHeight;
        HardX = hardX;
        HardY = hardY;
        Landscape = landscape;
        Bounds = bounds;
        PaperWidthInches = paperWidth;
        PaperHeightInches = paperHeight;
    }

    /// <summary>Gets the horizontal resolution.</summary>
    public float DpiX { get; }

    /// <summary>Gets the vertical resolution.</summary>
    public float DpiY { get; }

    /// <summary>Gets the printable width in device pixels, the paper standing in portrait.</summary>
    public int PortraitWidth { get; }

    /// <summary>Gets the printable height in device pixels, the paper standing in portrait.</summary>
    public int PortraitHeight { get; }

    /// <summary>Gets the left hard margin of the paper in portrait, in hundredths of an inch.</summary>
    public float HardX { get; }

    /// <summary>Gets the top hard margin of the paper in portrait, in hundredths of an inch.</summary>
    public float HardY { get; }

    /// <summary>Gets a value indicating whether the page is landscape.</summary>
    public bool Landscape { get; }

    /// <summary>Gets a value indicating whether the printer draws antialiased, as <see cref="PrinterCapabilities.Antialias"/> says.</summary>
    public bool Antialias { get; }

    /// <summary>Gets the page's bounds in hundredths of an inch, turned for landscape.</summary>
    public Rectangle Bounds { get; }

    /// <summary>Gets the paper's width in inches, turned for landscape.</summary>
    public float PaperWidthInches { get; }

    /// <summary>Gets the paper's height in inches, turned for landscape.</summary>
    public float PaperHeightInches { get; }

    /// <summary>Gets the printable width in device pixels, as the page is drawn.</summary>
    public int DeviceWidth { get; }

    /// <summary>Gets the printable height in device pixels, as the page is drawn.</summary>
    public int DeviceHeight { get; }

    /// <summary>Gets the left hard margin of the page as drawn: turned for landscape, the paper's top one.</summary>
    public float OffsetX => Landscape ? HardY : HardX;

    /// <summary>Gets the top hard margin of the page as drawn: turned for landscape, the paper's left one.</summary>
    public float OffsetY => Landscape ? HardX : HardY;

    /// <summary>The geometry of a page: its paper, orientation and resolution on its printer.</summary>
    /// <param name="settings">The page.</param>
    /// <returns>The geometry.</returns>
    /// <exception cref="InvalidPrinterException">The printer is not valid.</exception>
    public static PageGeometry For(PageSettings settings)
    {
        PrinterCapabilities caps = settings.PrinterSettings.Valid().Capabilities;
        PaperSize paper = settings.PaperSize;
        PrinterResolution resolution = settings.PrinterResolution;
        float dpiX = resolution.Kind == PrinterResolutionKind.Custom && resolution.X > 0 ? resolution.X : caps.Resolution;
        float dpiY = resolution.Kind == PrinterResolutionKind.Custom && resolution.Y > 0 ? resolution.Y : dpiX;
        float hardX = caps.HardMarginX, hardY = caps.HardMarginY;

        // GDI sizes a page in whole device pixels from the paper's own size, which for metric paper the hundredths only round.
        static int Pixels(double inches, float hard, float dpi) => Math.Max(1, (int)Math.Round((inches * dpi) - (2 * hard * dpi / 100), MidpointRounding.AwayFromZero));
        int width = Pixels(paper.WidthInches, hardX, dpiX), height = Pixels(paper.HeightInches, hardY, dpiY);
        bool landscape = settings.Landscape;
        Rectangle bounds = landscape ? new Rectangle(0, 0, paper.Height, paper.Width) : new Rectangle(0, 0, paper.Width, paper.Height);
        float pw = (float)paper.WidthInches, ph = (float)paper.HeightInches;
        // Turned, the paper's height runs across at the horizontal resolution, and its margins turn with it.
        int across = landscape ? Pixels(paper.HeightInches, hardY, dpiX) : width, down = landscape ? Pixels(paper.WidthInches, hardX, dpiY) : height;
        return new PageGeometry(dpiX, dpiY, width, height, across, down, hardX, hardY, landscape, bounds, landscape ? ph : pw, landscape ? pw : ph, caps.Antialias);
    }
}
