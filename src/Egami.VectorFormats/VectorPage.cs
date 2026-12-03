using System.Numerics;

using Egami.Drawing;
using Egami.Pixels;
using Egami.VectorFormats.Odg;
using Egami.VectorFormats.Rendering;

namespace Egami.VectorFormats;

/// <summary>
/// A page of a <see cref="VectorDrawing"/>: its size and name, and the shapes of the page and its master page, which draw onto
/// any Egami.Drawing canvas. Drawing calls only the public canvas API, so a raster canvas, a PDF page, an SVG canvas or a
/// <see cref="PictureRecorder"/> receive the same calls, and shapes, gradients and text stay vectors where the canvas keeps them.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="draw"/>
/// </example>
public sealed class VectorPage
{
    private readonly OdgPage _page;

    internal VectorPage(VectorDrawing drawing, OdgPage page, int index)
    {
        Drawing = drawing;
        _page = page;
        Index = index;
    }

    /// <summary>Gets the drawing the page belongs to.</summary>
    public VectorDrawing Drawing { get; }

    /// <summary>Gets the page's place in the drawing, from 0.</summary>
    public int Index { get; }

    /// <summary>Gets the page's name (draw:name), or <see langword="null"/>.</summary>
    public string? Name => _page.Name;

    /// <summary>Gets the page's size in points (1/72 inch).</summary>
    public Vector2 Size => _page.Size;

    /// <summary>Gets the drawing's layers, which the shapes of every page are on.</summary>
    public IReadOnlyList<VectorLayer> Layers => Drawing.Layers;

    /// <summary>
    /// Draws the page on a canvas: in points from the canvas's origin, or with the page stretched to <paramref name="box"/>.
    /// The page's background is drawn; nothing is drawn outside the page. It never throws on content: what it cannot draw is
    /// skipped and reported to the context's diagnostics.
    /// </summary>
    /// <param name="canvas">The canvas.</param>
    /// <param name="box">The rectangle to stretch the page to, in the canvas's coordinates, or <see langword="null"/>.</param>
    /// <param name="options">Fonts and layers, or <see langword="null"/> for the defaults.</param>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="draw"/>
    /// </example>
    public void Draw(Canvas canvas, RectF? box = null, VectorRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        options ??= VectorRenderOptions.Default;
        OdgReport report = new() { Page = Index };
        DrawCore(canvas, box, options, report);
        report.Deliver(options.Context ?? Drawing.Context);
    }

    /// <summary>
    /// Draws the page into a new raster: at its size at <see cref="VectorRenderOptions.Dpi"/> (96 by default), or at a target
    /// width and/or height (the other side keeps the aspect ratio), over <see cref="VectorRenderOptions.Background"/>.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type of the raster.</typeparam>
    /// <param name="options">The size, background, fonts and layers, or <see langword="null"/> for the defaults.</param>
    /// <returns>The raster.</returns>
    /// <exception cref="LimitExceededException">The raster would break the context's size limits.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="rasterize"/>
    /// </example>
    public Raster<TPixel> Rasterize<TPixel>(VectorRenderOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        options ??= VectorRenderOptions.Default;
        OdgReport report = new() { Page = Index };
        Raster<TPixel> raster = RasterizeCore<TPixel>(options, report);
        report.Deliver(options.Context ?? Drawing.Context);
        return raster;
    }

    /// <summary>The raster size for the options: the size at the DPI, rounded, or the width and height asked for.</summary>
    internal (int Width, int Height) PixelSize(VectorRenderOptions options)
    {
        double w, h;
        Vector2 size = Size;
        if (options.Width is int width && options.Height is int height)
        {
            (w, h) = (width, height);
        }
        else if (options.Width is int onlyWidth)
        {
            (w, h) = (onlyWidth, size.X > 0 ? Math.Round(onlyWidth * (double)size.Y / size.X) : onlyWidth);
        }
        else if (options.Height is int onlyHeight)
        {
            (w, h) = (size.Y > 0 ? Math.Round(onlyHeight * (double)size.X / size.Y) : onlyHeight, onlyHeight);
        }
        else
        {
            // Rounded as LibreOffice rounds a page's pixel size: an A4 page at 150 DPI is 1240 by 1754.
            (w, h) = (Math.Round(size.X * (double)options.Dpi / 72), Math.Round(size.Y * (double)options.Dpi / 72));
        }

        return ((int)Math.Clamp(w, 1, int.MaxValue), (int)Math.Clamp(h, 1, int.MaxValue));
    }

    /// <summary>Rasterizes, collecting what drawing skipped into <paramref name="report"/>.</summary>
    internal Raster<TPixel> RasterizeCore<TPixel>(VectorRenderOptions options, OdgReport report)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        (int w, int h) = PixelSize(options);
        EgamiContext context = options.Context ?? Drawing.Context;
        SafetyLimits limits = context.Limits;
        if (w > limits.MaxWidth)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxWidth), limits.MaxWidth, w);
        }

        if (h > limits.MaxHeight)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxHeight), limits.MaxHeight, h);
        }

        if ((long)w * h > limits.MaxPixels)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), limits.MaxPixels, (long)w * h);
        }

        Raster<TPixel> raster = Raster.Create<TPixel>(w, h, context);
        using RasterCanvas<TPixel> canvas = raster.CreateCanvas(options.CanvasOptions ?? CanvasOptions.Default);
        if (options.Background.A > 0)
        {
            canvas.Clear(options.Background);
        }

        DrawCore(canvas, new RectF(0, 0, w, h), options, report);
        return raster;
    }

    /// <summary>Draws, collecting what drawing skipped into <paramref name="report"/>.</summary>
    internal void DrawCore(Canvas canvas, RectF? box, VectorRenderOptions options, OdgReport report)
    {
        Vector2 size = Size;
        Matrix3x2 place = Matrix3x2.Identity;
        if (box is RectF target)
        {
            if (!(size.X > 0 && size.Y > 0 && target.Width > 0 && target.Height > 0))
            {
                return;
            }

            place = Matrix3x2.CreateScale(target.Width / size.X, target.Height / size.Y) * Matrix3x2.CreateTranslation(target.X, target.Y);
            if (!float.IsFinite(place.M11) || !float.IsFinite(place.M22) || !float.IsFinite(place.M31) || !float.IsFinite(place.M32))
            {
                return;
            }
        }

        int count = canvas.Save();
        try
        {
            canvas.Concat(place);
            canvas.ClipRect(new RectF(0, 0, size.X, size.Y));
            OdgRenderContext render = new(options, Drawing, report);
            OdgPainter.Paint(canvas, _page, render);
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }
}
