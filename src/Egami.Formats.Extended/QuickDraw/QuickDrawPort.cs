using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using Egami.Formats.Extended.MacGraphics;
using Egami.Pixels;

namespace Egami.Formats.Extended.QuickDraw;

/// <summary>What a shape routine does with a shape.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="quickdraw-port"/>
/// </example>
public enum QuickDrawVerb
{
    /// <summary>Draws the outline with the pen's size, pattern and mode.</summary>
    Frame,

    /// <summary>Fills the shape with the pen's pattern and mode.</summary>
    Paint,

    /// <summary>Fills the shape with the background pattern.</summary>
    Erase,

    /// <summary>Inverts the shape's pixels.</summary>
    Invert,

    /// <summary>Fills the shape with a pattern given with the call.</summary>
    Fill,
}

/// <summary>
/// A QuickDraw graphics port: an image drawn with the Macintosh's QuickDraw calls (pen, lines, shapes, patterns, transfer
/// modes, bitmap-font text, CopyBits, regions), pixel for pixel as the chosen QuickDraw draws them. Coordinates are
/// pixels with (0, 0) the top-left, and QuickDraw's range of −32,768 to 32,767. A new port is a transparent canvas with a
/// black pen and a white background pattern. A port is not thread-safe.
/// </summary>
/// <remarks>
/// <para>
/// Open a picture with <see cref="Pict.PictureRecorder"/> to record the calls as a PICT; <see cref="Pict.PictPortExtensions.DrawPicture"/>
/// plays one back. <see cref="ToRaster{TPixel}"/> gives the result as a raster.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="quickdraw-port"/>
/// </example>
public sealed class QuickDrawPort
{
    // A polygon's 16-bit size holds 10 + 4n bytes: at most 16,381 points.
    private const int MaxPolygonPoints = 16000;

    private readonly QuickDrawEngine engine;

    /// <summary>Initializes a new instance of the <see cref="QuickDrawPort"/> class with a transparent canvas.</summary>
    /// <param name="width">The canvas width in pixels, 1 to 32,767.</param>
    /// <param name="height">The canvas height in pixels, 1 to 32,767.</param>
    /// <param name="options">How the port draws; null for the defaults.</param>
    /// <exception cref="ArgumentOutOfRangeException">A side is outside 1 to 32,767.</exception>
    /// <exception cref="LimitExceededException">The canvas would be over 256 MiB.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="quickdraw-port"/>
    /// </example>
    public QuickDrawPort(int width, int height, QuickDrawOptions? options = null)
        : this(NewCanvas(width, height), options)
    {
    }

    private QuickDrawPort(RgbaBitmap canvas, QuickDrawOptions? options) => engine = new QuickDrawEngine(canvas, options);

    /// <summary>Creates a port whose canvas starts as a copy of a raster.</summary>
    /// <param name="raster">The image to draw on; it is copied, not changed.</param>
    /// <param name="options">How the port draws; null for the defaults.</param>
    /// <returns>The port.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="raster"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The raster is wider or taller than 32,767 pixels.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="quickdraw-port"/>
    /// </example>
    public static QuickDrawPort FromRaster(Raster raster, QuickDrawOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(raster);
        CheckSide(raster.Width, nameof(raster));
        CheckSide(raster.Height, nameof(raster));
        return new QuickDrawPort(RgbaBitmap.FromRaster(raster), options);
    }

    private static RgbaBitmap NewCanvas(int width, int height)
    {
        CheckSide(width, nameof(width));
        CheckSide(height, nameof(height));
        return DecodeBudget.Default.CreateBitmap(width, height);
    }

    private static void CheckSide(int side, string name)
    {
        if (side is < 1 or > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(name, side, "A QuickDraw canvas is 1 to 32,767 pixels on a side.");
        }
    }

    internal QuickDrawEngine Engine => engine;

    /// <summary>Gets the canvas width in pixels.</summary>
    public int Width => engine.Canvas.Width;

    /// <summary>Gets the canvas height in pixels.</summary>
    public int Height => engine.Canvas.Height;

    /// <summary>Gets how the port draws.</summary>
    public QuickDrawOptions Options => engine.Options;

    /// <summary>
    /// Gets the port's rectangle in its own coordinates: the canvas, its top-left at the origin (<see cref="SetOrigin"/>), cut at
    /// 32,767 where the origin would put the right or bottom edge past it.
    /// </summary>
    public Rect PortRect => ToRect(engine.PortRect);

    /// <summary>Returns the canvas as a raster: a copy, so later drawing does not change it.</summary>
    /// <typeparam name="TPixel">The raster's pixel type.</typeparam>
    /// <returns>The raster.</returns>
    public Raster<TPixel> ToRaster<TPixel>()
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        RgbaBitmap canvas = engine.Canvas;
        var raster = Raster.Create<TPixel>(canvas.Width, canvas.Height);
        ReadOnlySpan<Rgba8> pixels = MemoryMarshal.Cast<byte, Rgba8>(canvas.Pixels);
        for (int y = 0; y < canvas.Height; y++)
        {
            PixelConvert.Convert<Rgba8, TPixel>(pixels.Slice(y * canvas.Width, canvas.Width), raster.Row(y));
        }

        return raster;
    }

    /// <summary>Returns the canvas as an 8-bit RGBA raster: a copy, so later drawing does not change it.</summary>
    /// <returns>The raster.</returns>
    public Raster<Rgba8> ToRaster() => ToRaster<Rgba8>();

    // ---- colors, pen, patterns ----

    /// <summary>Gets or sets the foreground color (<c>RGBForeColor</c>): the pen's ink and the 1 bits of a bitmap. Alpha is ignored.</summary>
    public Rgba8 ForeColor { get => FromRgb(engine.ForeColor); set => engine.ForeColor = ToRgb(value); }

    /// <summary>Gets or sets the background color (<c>RGBBackColor</c>): what erasing paints and the 0 bits of a bitmap. Alpha is ignored.</summary>
    public Rgba8 BackColor { get => FromRgb(engine.BackColor); set => engine.BackColor = ToRgb(value); }

    /// <summary>Gets or sets the color that weights the arithmetic transfer modes (<c>OpColor</c>). Alpha is ignored.</summary>
    public Rgba8 OpColor { get => FromRgb(engine.OpColor); set => engine.OpColor = ToRgb(value); }

    /// <summary>Gets or sets the highlight color (<c>HiliteColor</c>). Alpha is ignored.</summary>
    public Rgba8 HiliteColor { get => FromRgb(engine.HiliteColor); set => engine.HiliteColor = ToRgb(value); }

    /// <summary>Gets or sets the pen's pattern (<c>PenPat</c>).</summary>
    /// <exception cref="ArgumentNullException">The value is null.</exception>
    public QuickDrawPattern PenPattern { get => engine.PenPattern; set => engine.PenPattern = value; }

    /// <summary>Gets or sets the background pattern (<c>BackPat</c>), which <see cref="QuickDrawVerb.Erase"/> paints.</summary>
    /// <exception cref="ArgumentNullException">The value is null.</exception>
    public QuickDrawPattern BackPattern { get => engine.BackPattern; set => engine.BackPattern = value; }

    /// <summary>Gets or sets the pen's transfer mode (<c>PenMode</c>).</summary>
    public TransferMode PenMode { get => engine.PenMode; set => engine.PenMode = value; }

    /// <summary>Gets or sets the pen's size (<c>PenSize</c>): its width and height, each 0 to 32,767.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A side is outside 0 to 32,767.</exception>
    public Size PenSize
    {
        get => new(engine.PenSize.H, engine.PenSize.V);
        set
        {
            CheckSize(value.Width, nameof(value));
            CheckSize(value.Height, nameof(value));
            engine.PenSize = new MacPoint((short)value.Height, (short)value.Width);
        }
    }

    /// <summary>Gets where the pen is (<c>GetPen</c>).</summary>
    public Point PenLocation => new(engine.PenLocation.H, engine.PenLocation.V);

    /// <summary>Hides the pen (<c>HidePen</c>): until as many <see cref="ShowPen"/> calls, drawing does nothing, though the pen still moves.</summary>
    public void HidePen() => engine.HidePen();

    /// <summary>Shows the pen once more (<c>ShowPen</c>).</summary>
    public void ShowPen() => engine.ShowPen();

    /// <summary>Resets the pen to a 1 × 1 black pen in patCopy (<c>PenNormal</c>).</summary>
    public void PenNormal() => engine.PenNormal();

    /// <summary>Moves the pen without drawing (<c>MoveTo</c>).</summary>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is outside −32,768 to 32,767.</exception>
    public void MoveTo(int x, int y)
    {
        CheckShort(x, nameof(x));
        CheckShort(y, nameof(y));
        engine.MoveTo(x, y);
    }

    /// <summary>Moves the pen by an offset without drawing (<c>Move</c>).</summary>
    /// <param name="dx">Columns to the right.</param>
    /// <param name="dy">Rows down.</param>
    /// <exception cref="ArgumentOutOfRangeException">The pen would leave −32,768 to 32,767.</exception>
    public void Move(int dx, int dy) => MoveTo(Sum(engine.PenLocation.H, dx, nameof(dx)), Sum(engine.PenLocation.V, dy, nameof(dy)));

    /// <summary>Draws a line from the pen to a point with the pen and moves the pen there (<c>LineTo</c>).</summary>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is outside −32,768 to 32,767.</exception>
    public void LineTo(int x, int y)
    {
        CheckShort(x, nameof(x));
        CheckShort(y, nameof(y));
        engine.LineTo(x, y);
    }

    /// <summary>Draws a line from the pen by an offset and moves the pen to its end (<c>Line</c>).</summary>
    /// <param name="dx">Columns to the right.</param>
    /// <param name="dy">Rows down.</param>
    /// <exception cref="ArgumentOutOfRangeException">The pen would leave −32,768 to 32,767.</exception>
    public void Line(int dx, int dy) => LineTo(Sum(engine.PenLocation.H, dx, nameof(dx)), Sum(engine.PenLocation.V, dy, nameof(dy)));

    // ---- origin, clip ----

    /// <summary>Sets the local coordinates of the canvas's top-left pixel (<c>SetOrigin</c>).</summary>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is outside −32,768 to 32,767.</exception>
    public void SetOrigin(int x, int y)
    {
        CheckShort(x, nameof(x));
        CheckShort(y, nameof(y));
        engine.SetOrigin(x, y);
    }

    /// <summary>Gets or sets the clip region, in local coordinates; null draws everywhere on the canvas (<c>SetClip</c>).</summary>
    public QuickDrawRegion? Clip
    {
        get => engine.Clip is { } clip ? new QuickDrawRegion(clip) : null;
        set => engine.Clip = value?.Inner;
    }

    // ---- shapes ----

    /// <summary>Draws a rectangle (<c>FrameRect</c>, <c>PaintRect</c>, <c>EraseRect</c>, <c>InvertRect</c>, <c>FillRect</c>).</summary>
    /// <param name="verb">What to do with it.</param>
    /// <param name="rect">The rectangle, in local coordinates.</param>
    /// <param name="pattern">The pattern for <see cref="QuickDrawVerb.Fill"/>; ignored otherwise.</param>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is outside −32,768 to 32,767, or the verb is unknown.</exception>
    /// <exception cref="ArgumentNullException">The verb is <see cref="QuickDrawVerb.Fill"/> and <paramref name="pattern"/> is null.</exception>
    public void DrawRect(QuickDrawVerb verb, Rect rect, QuickDrawPattern? pattern = null)
    {
        MacRect r = ToMac(rect);
        switch (verb)
        {
            case QuickDrawVerb.Frame: engine.FrameRect(r); break;
            case QuickDrawVerb.Paint: engine.PaintRect(r); break;
            case QuickDrawVerb.Erase: engine.EraseRect(r); break;
            case QuickDrawVerb.Invert: engine.InvertRect(r); break;
            case QuickDrawVerb.Fill: engine.FillRect(r, Fill(verb, pattern)); break;
            default: throw UnknownVerb(verb);
        }
    }

    /// <summary>Draws the oval inscribed in a rectangle (<c>FrameOval</c> and the others).</summary>
    /// <param name="verb">What to do with it.</param>
    /// <param name="rect">The rectangle, in local coordinates.</param>
    /// <param name="pattern">The pattern for <see cref="QuickDrawVerb.Fill"/>; ignored otherwise.</param>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is outside −32,768 to 32,767, or the verb is unknown.</exception>
    /// <exception cref="ArgumentNullException">The verb is <see cref="QuickDrawVerb.Fill"/> and <paramref name="pattern"/> is null.</exception>
    public void DrawOval(QuickDrawVerb verb, Rect rect, QuickDrawPattern? pattern = null)
    {
        MacRect r = ToMac(rect);
        switch (verb)
        {
            case QuickDrawVerb.Frame: engine.FrameOval(r); break;
            case QuickDrawVerb.Paint: engine.PaintOval(r); break;
            case QuickDrawVerb.Erase: engine.EraseOval(r); break;
            case QuickDrawVerb.Invert: engine.InvertOval(r); break;
            case QuickDrawVerb.Fill: engine.FillOval(r, Fill(verb, pattern)); break;
            default: throw UnknownVerb(verb);
        }
    }

    /// <summary>Draws a rectangle with rounded corners (<c>FrameRoundRect</c> and the others).</summary>
    /// <param name="verb">What to do with it.</param>
    /// <param name="rect">The rectangle, in local coordinates.</param>
    /// <param name="cornerWidth">The width of the oval that rounds each corner, 0 to 32,767.</param>
    /// <param name="cornerHeight">The height of that oval, 0 to 32,767.</param>
    /// <param name="pattern">The pattern for <see cref="QuickDrawVerb.Fill"/>; ignored otherwise.</param>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is outside −32,768 to 32,767, a corner size is outside 0 to 32,767, or the verb is unknown.</exception>
    /// <exception cref="ArgumentNullException">The verb is <see cref="QuickDrawVerb.Fill"/> and <paramref name="pattern"/> is null.</exception>
    public void DrawRoundRect(QuickDrawVerb verb, Rect rect, int cornerWidth, int cornerHeight, QuickDrawPattern? pattern = null)
    {
        MacRect r = ToMac(rect);
        CheckSize(cornerWidth, nameof(cornerWidth));
        CheckSize(cornerHeight, nameof(cornerHeight));
        switch (verb)
        {
            case QuickDrawVerb.Frame: engine.FrameRoundRect(r, cornerWidth, cornerHeight); break;
            case QuickDrawVerb.Paint: engine.PaintRoundRect(r, cornerWidth, cornerHeight); break;
            case QuickDrawVerb.Erase: engine.EraseRoundRect(r, cornerWidth, cornerHeight); break;
            case QuickDrawVerb.Invert: engine.InvertRoundRect(r, cornerWidth, cornerHeight); break;
            case QuickDrawVerb.Fill: engine.FillRoundRect(r, cornerWidth, cornerHeight, Fill(verb, pattern)); break;
            default: throw UnknownVerb(verb);
        }
    }

    /// <summary>Draws an arc of the oval inscribed in a rectangle: an outline for <see cref="QuickDrawVerb.Frame"/>, a wedge otherwise (<c>FrameArc</c> and the others).</summary>
    /// <param name="verb">What to do with it.</param>
    /// <param name="rect">The rectangle, in local coordinates.</param>
    /// <param name="startAngle">The start in degrees clockwise from 12 o'clock, −32,768 to 32,767.</param>
    /// <param name="arcAngle">The extent in degrees, clockwise when positive, −32,768 to 32,767.</param>
    /// <param name="pattern">The pattern for <see cref="QuickDrawVerb.Fill"/>; ignored otherwise.</param>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate or angle is outside −32,768 to 32,767, or the verb is unknown.</exception>
    /// <exception cref="ArgumentNullException">The verb is <see cref="QuickDrawVerb.Fill"/> and <paramref name="pattern"/> is null.</exception>
    public void DrawArc(QuickDrawVerb verb, Rect rect, int startAngle, int arcAngle, QuickDrawPattern? pattern = null)
    {
        MacRect r = ToMac(rect);
        CheckShort(startAngle, nameof(startAngle));
        CheckShort(arcAngle, nameof(arcAngle));
        switch (verb)
        {
            case QuickDrawVerb.Frame: engine.FrameArc(r, startAngle, arcAngle); break;
            case QuickDrawVerb.Paint: engine.PaintArc(r, startAngle, arcAngle); break;
            case QuickDrawVerb.Erase: engine.EraseArc(r, startAngle, arcAngle); break;
            case QuickDrawVerb.Invert: engine.InvertArc(r, startAngle, arcAngle); break;
            case QuickDrawVerb.Fill: engine.FillArc(r, startAngle, arcAngle, Fill(verb, pattern)); break;
            default: throw UnknownVerb(verb);
        }
    }

    /// <summary>Draws a polygon: <see cref="QuickDrawVerb.Frame"/> joins each point to the next without closing it, the other verbs fill the closed polygon (<c>FramePoly</c> and the others).</summary>
    /// <param name="verb">What to do with it.</param>
    /// <param name="points">The corners, in local coordinates, at most 16,000.</param>
    /// <param name="pattern">The pattern for <see cref="QuickDrawVerb.Fill"/>; ignored otherwise.</param>
    /// <exception cref="ArgumentNullException"><paramref name="points"/> is null, or the verb is <see cref="QuickDrawVerb.Fill"/> and <paramref name="pattern"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is outside −32,768 to 32,767, there are too many points, or the verb is unknown.</exception>
    public void DrawPolygon(QuickDrawVerb verb, IReadOnlyList<Point> points, QuickDrawPattern? pattern = null)
    {
        MacPoint[] p = ToMac(points);
        switch (verb)
        {
            case QuickDrawVerb.Frame: engine.FramePoly(p); break;
            case QuickDrawVerb.Paint: engine.PaintPoly(p); break;
            case QuickDrawVerb.Erase: engine.ErasePoly(p); break;
            case QuickDrawVerb.Invert: engine.InvertPoly(p); break;
            case QuickDrawVerb.Fill: engine.FillPoly(p, Fill(verb, pattern)); break;
            default: throw UnknownVerb(verb);
        }
    }

    /// <summary>Draws a region (<c>FrameRgn</c> and the others).</summary>
    /// <param name="verb">What to do with it.</param>
    /// <param name="region">The region, in local coordinates.</param>
    /// <param name="pattern">The pattern for <see cref="QuickDrawVerb.Fill"/>; ignored otherwise.</param>
    /// <exception cref="ArgumentNullException"><paramref name="region"/> is null, or the verb is <see cref="QuickDrawVerb.Fill"/> and <paramref name="pattern"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The verb is unknown.</exception>
    public void DrawRegion(QuickDrawVerb verb, QuickDrawRegion region, QuickDrawPattern? pattern = null)
    {
        ArgumentNullException.ThrowIfNull(region);
        Region r = region.Inner;
        switch (verb)
        {
            case QuickDrawVerb.Frame: engine.FrameRgn(r); break;
            case QuickDrawVerb.Paint: engine.PaintRgn(r); break;
            case QuickDrawVerb.Erase: engine.EraseRgn(r); break;
            case QuickDrawVerb.Invert: engine.InvertRgn(r); break;
            case QuickDrawVerb.Fill: engine.FillRgn(r, Fill(verb, pattern)); break;
            default: throw UnknownVerb(verb);
        }
    }

    // ---- bits ----

    /// <summary>
    /// Copies part of an image onto the canvas, scaling it to fit (<c>CopyBits</c>), through a transfer mode, an optional
    /// mask and the clip region.
    /// </summary>
    /// <param name="source">The image to copy from.</param>
    /// <param name="sourceRect">The part of the source, in its own pixels (its top-left is (0, 0)).</param>
    /// <param name="destinationRect">Where it goes, in local coordinates.</param>
    /// <param name="mode">The transfer mode; <see cref="TransferMode.SrcCopy"/> replaces.</param>
    /// <param name="mask">Limits the copy to these pixels of the destination; null for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is outside −32,768 to 32,767, or the source is wider or taller than 32,767 pixels.</exception>
    public void CopyBits(Raster source, Rect sourceRect, Rect destinationRect, TransferMode mode, QuickDrawRegion? mask = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        CheckSide(source.Width, nameof(source));
        CheckSide(source.Height, nameof(source));
        MacRect from = ToMac(sourceRect), to = ToMac(destinationRect);
        engine.CopyBits(PixMap.FromBitmap(RgbaBitmap.FromRaster(source)), from, to, mode, mask?.Inner);
    }

    /// <summary>
    /// Copies part of a 1-bit image onto the canvas (<c>CopyBits</c> from a <c>BitMap</c>): its 1 bits draw in
    /// <see cref="ForeColor"/> and its 0 bits in <see cref="BackColor"/>.
    /// </summary>
    /// <param name="bits">The rows, each <paramref name="rowBytes"/> long, the most significant bit leftmost.</param>
    /// <param name="rowBytes">The length of a row in bytes; even, and at least the bounds' width in bits.</param>
    /// <param name="bounds">The bitmap's coordinate system.</param>
    /// <param name="sourceRect">The part to copy, in the bitmap's coordinates.</param>
    /// <param name="destinationRect">Where it goes, in local coordinates.</param>
    /// <param name="mode">The transfer mode.</param>
    /// <param name="mask">Limits the copy to these pixels of the destination; null for none.</param>
    /// <exception cref="ArgumentException"><paramref name="bits"/> is shorter than <paramref name="rowBytes"/> times the height.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is outside −32,768 to 32,767, or <paramref name="rowBytes"/> is not positive.</exception>
    public void CopyBitMap(ReadOnlySpan<byte> bits, int rowBytes, Rect bounds, Rect sourceRect, Rect destinationRect, TransferMode mode, QuickDrawRegion? mask = null)
    {
        MacRect frame = ToMac(bounds), from = ToMac(sourceRect), to = ToMac(destinationRect);
        if (rowBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(rowBytes), rowBytes, "A row is at least one byte.");
        }

        engine.CopyBits(PixMap.FromBitMap(bits, rowBytes, frame), from, to, mode, mask?.Inner);
    }

    // ---- text ----

    /// <summary>Gets or sets the font family number (<c>TextFont</c>), 0 to 32,767: 0 the system font, 1 the application font.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 32,767.</exception>
    public int TextFont
    {
        get => engine.TextFont;
        set
        {
            CheckSize(value, nameof(value));
            engine.TextFont = value;
        }
    }

    /// <summary>Gets or sets the text style (<c>TextFace</c>).</summary>
    public QuickDrawStyle TextFace { get => engine.TextFace; set => engine.TextFace = value; }

    /// <summary>Gets or sets the point size (<c>TextSize</c>), 0 to 32,767; 0 is the font's default, 12.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 32,767.</exception>
    public int TextSize
    {
        get => engine.TextSize;
        set
        {
            CheckSize(value, nameof(value));
            engine.TextSize = value;
        }
    }

    /// <summary>Gets or sets the text's transfer mode (<c>TextMode</c>).</summary>
    public TransferMode TextMode { get => engine.TextMode; set => engine.TextMode = value; }

    /// <summary>Draws a string at the pen in the port's font and moves the pen past it (<c>DrawString</c>). Characters outside Mac OS Roman draw as '?'.</summary>
    /// <param name="text">The text.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public void DrawString(string text) => engine.DrawString(text);

    /// <summary>Draws Mac OS Roman text at the pen and moves the pen past it (<c>DrawText</c>).</summary>
    /// <param name="text">The text's bytes.</param>
    public void DrawText(ReadOnlySpan<byte> text) => engine.DrawText(text);

    /// <summary>Returns the width in pixels of a string in the port's font (<c>StringWidth</c>).</summary>
    /// <param name="text">The text.</param>
    /// <returns>The width.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public int StringWidth(string text) => engine.StringWidth(text);

    /// <summary>Returns the port font's metrics (<c>GetFontInfo</c>); zeros when no bitmap font draws the port's font.</summary>
    /// <returns>The metrics.</returns>
    public QuickDrawFontInfo GetFontInfo() => engine.GetFontInfo();

    // ---- comments ----

    /// <summary>Records a picture comment in an open picture (<c>PicComment</c>); nothing is drawn, and nothing happens without a picture.</summary>
    /// <param name="kind">The comment's kind, −32,768 to 32,767.</param>
    /// <param name="data">The comment's data, up to 32,000 bytes.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is outside −32,768 to 32,767, or the data is longer than 32,000 bytes.</exception>
    public void PicComment(int kind, ReadOnlySpan<byte> data)
    {
        CheckShort(kind, nameof(kind));
        if (data.Length > 32000)
        {
            throw new ArgumentOutOfRangeException(nameof(data), data.Length, "A picture comment holds at most 32,000 bytes.");
        }

        engine.PicComment(kind, data);
    }

    // ---- conversions ----

    private static QuickDrawPattern Fill(QuickDrawVerb verb, QuickDrawPattern? pattern) =>
        pattern ?? throw new ArgumentNullException(nameof(pattern), $"{verb} needs a pattern.");

    private static ArgumentOutOfRangeException UnknownVerb(QuickDrawVerb verb) => new(nameof(verb), verb, "Not a QuickDraw verb.");

    internal static void CheckShort(int value, string name)
    {
        if (value is < short.MinValue or > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(name, value, "QuickDraw coordinates are 16-bit: −32,768 to 32,767.");
        }
    }

    private static void CheckSize(int value, string name)
    {
        if (value is < 0 or > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(name, value, "A QuickDraw size is 0 to 32,767.");
        }
    }

    private static int Sum(int position, int delta, string name)
    {
        long sum = (long)position + delta;
        if (sum is < short.MinValue or > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(name, delta, "The pen would leave QuickDraw's 16-bit range.");
        }

        return (int)sum;
    }

    internal static MacRect ToMac(Rect rect)
    {
        long right = (long)rect.X + rect.Width, bottom = (long)rect.Y + rect.Height;
        if (rect.Width < 0 || rect.Height < 0 || rect.X < short.MinValue || rect.Y < short.MinValue || right > short.MaxValue || bottom > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(rect), rect, "A QuickDraw rectangle lies within −32,768 to 32,767, with no negative size.");
        }

        return new MacRect((short)rect.Y, (short)rect.X, (short)bottom, (short)right);
    }

    internal static MacPoint[] ToMac(IReadOnlyList<Point> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count > MaxPolygonPoints)
        {
            throw new ArgumentOutOfRangeException(nameof(points), points.Count, $"A polygon has at most {MaxPolygonPoints:N0} points.");
        }

        var result = new MacPoint[points.Count];
        for (int i = 0; i < result.Length; i++)
        {
            CheckShort(points[i].X, nameof(points));
            CheckShort(points[i].Y, nameof(points));
            result[i] = new MacPoint((short)points[i].Y, (short)points[i].X);
        }

        return result;
    }

    internal static Rect ToRect(MacRect rect) => new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);

    private static RgbColor ToRgb(Rgba8 color) => RgbColor.FromRgba(new RgbaColor(color.R, color.G, color.B));

    private static Rgba8 FromRgb(RgbColor color)
    {
        RgbaColor c = color.ToRgba();
        return new Rgba8(c.R, c.G, c.B, 255);
    }
}
