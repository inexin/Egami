using System.Drawing;
using System.Runtime.InteropServices;

using Egami.SystemDrawing;
using Egami.SystemDrawing.Drawing2D;
using Egami.SystemDrawing.Imaging;
using Egami.SystemDrawing.Imaging.Effects;
using Egami.SystemDrawing.Interop;
using Egami.SystemDrawing.Printing;
using Egami.SystemDrawing.Text;

namespace Egami.DocSamples;

/// <summary>The samples of the System.Drawing drop-in guide (Egami.SystemDrawing).</summary>
[Collection("Samples")]
public class SystemDrawingPackage
{
    private static string Images => System.IO.Path.Combine(AppContext.BaseDirectory, "images");

    [Fact]
    public void Bitmaps()
    {
        string output = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"egami-{Guid.NewGuid():N}.png");
        try
        {
            #region bitmap
            // The same code as with System.Drawing.Common: only the using lines name Egami.SystemDrawing.
            using Bitmap bitmap = new(64, 32);
            for (int x = 0; x < 64; x++)
            {
                bitmap.SetPixel(x, 16, Color.FromArgb(255, x * 4, 0, 255 - (x * 4)));
            }

            Color middle = bitmap.GetPixel(32, 16);  // ARGB(255, 128, 0, 127)
            bitmap.SetResolution(300, 300);
            bitmap.RotateFlip(RotateFlipType.Rotate90FlipNone);
            bitmap.Save(output, ImageFormat.Png);

            GraphicsUnit unit = GraphicsUnit.Inch;
            RectangleF bounds = bitmap.GetBounds(ref unit);  // 32 by 64, in pixels
            #endregion

            Assert.Equal(Color.FromArgb(255, 128, 0, 127), middle);
            Assert.Equal((32f, 64f, GraphicsUnit.Pixel), (bounds.Width, bounds.Height, unit));
            using Image back = Image.FromFile(output);
            Assert.Equal(300, back.HorizontalResolution, 1);
        }
        finally
        {
            File.Delete(output);
        }
    }

    [Fact]
    public void PixelFormats()
    {
        #region pixel-formats
        // Every GDI+ pixel format, with GDI+'s conversions: 5-bit channels truncate when written and repeat their high bits when read.
        using Bitmap rgb555 = new(1, 1, PixelFormat.Format16bppRgb555);
        rgb555.SetPixel(0, 0, Color.FromArgb(10, 20, 30));
        Color read = rgb555.GetPixel(0, 0);  // ARGB(255, 8, 16, 24)

        // 48 and 64-bit formats hold linear light from 0 to 8192, as in GDI+.
        using Bitmap deep = new(1, 1, PixelFormat.Format48bppRgb);
        deep.SetPixel(0, 0, Color.FromArgb(255, 200, 100, 50));
        int bits = Image.GetPixelFormatSize(deep.PixelFormat);                                   // 48
        bool alpha = Image.IsAlphaPixelFormat(PixelFormat.Format64bppArgb);                      // true
        ImageFlags flags = (ImageFlags)new Bitmap(1, 1, PixelFormat.Format32bppArgb).Flags;     // HasAlpha
        #endregion

        Assert.Equal(Color.FromArgb(255, 8, 16, 24), read);
        Assert.Equal(Color.FromArgb(255, 200, 100, 50), deep.GetPixel(0, 0));
        Assert.True(bits == 48 && alpha && flags == ImageFlags.HasAlpha);
    }

    [Fact]
    public void LockBits()
    {
        using Bitmap bitmap = new(16, 8, PixelFormat.Format24bppRgb);

        #region lockbits
        // Locked in its own format, the bitmap's pixels are its own memory; in another format they are a converted copy that
        // goes back into the bitmap on UnlockBits.
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, 16, 8), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        byte[] row = new byte[data.Stride];
        for (int y = 0; y < data.Height; y++)
        {
            Marshal.Copy(data.Scan0 + (y * data.Stride), row, 0, row.Length);
            for (int x = 0; x < data.Width; x++)
            {
                row[(x * 4) + 2] = 255;  // red
            }

            Marshal.Copy(row, 0, data.Scan0 + (y * data.Stride), row.Length);
        }

        bitmap.UnlockBits(data);
        #endregion

        Assert.Equal(Color.FromArgb(255, 255, 0, 0), bitmap.GetPixel(7, 5));
    }

    [Fact]
    public void Codecs()
    {
        using Bitmap photo = new(System.IO.Path.Combine(Images, "duck.png"));

        #region codecs
        // The encoders GDI+ lists, by MIME type, with encoder parameters for JPEG quality and TIFF compression.
        ImageCodecInfo jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
        using EncoderParameters settings = new(1);
        settings.Param[0] = new EncoderParameter(Encoder.Quality, 85L);
        using MemoryStream file = new();
        photo.Save(file, jpeg, settings);

        file.Position = 0;
        using Image loaded = Image.FromStream(file);
        bool fromJpeg = loaded.RawFormat.Equals(ImageFormat.Jpeg);                           // true
        PixelFormat format = loaded.PixelFormat;                                             // Format24bppRgb
        bool readOnly = ((ImageFlags)loaded.Flags).HasFlag(ImageFlags.ReadOnly);             // true
        ImageCodecFlags can = jpeg.Flags;                                                    // Encoder, Decoder, SupportBitmap, Builtin
        EncoderParameterValueType type = settings.Param[0].ValueType;                        // ValueTypeLong
        EncoderValue lzw = EncoderValue.CompressionLZW;                                      // for Encoder.Compression and TIFF
        #endregion

        Assert.True(fromJpeg && readOnly && format == PixelFormat.Format24bppRgb);
        Assert.True(can.HasFlag(ImageCodecFlags.Encoder) && type == EncoderParameterValueType.ValueTypeLong && lzw == EncoderValue.CompressionLZW);
    }

    [Fact]
    public void Palettes()
    {
        #region palettes
        // Indexed bitmaps keep GDI+'s default palettes; Palette hands out a copy to change and set back.
        using Bitmap indexed = new(4, 4, PixelFormat.Format8bppIndexed);
        ColorPalette palette = indexed.Palette;
        palette.Entries[0] = Color.Navy;
        indexed.Palette = palette;
        bool halftone = (palette.Flags & (int)PaletteFlags.Halftone) != 0;  // true

        // ConvertFormat maps to a fixed palette, and Clone to an indexed format uses GDI+'s halftone palettes.
        using Bitmap photo = new(System.IO.Path.Combine(Images, "duck.png"));
        photo.ConvertFormat(PixelFormat.Format8bppIndexed, DitherType.None, PaletteType.FixedHalftone252);
        using Bitmap bilevel = photo.Clone(new Rectangle(0, 0, photo.Width, photo.Height), PixelFormat.Format1bppIndexed);
        #endregion

        Assert.True(halftone);
        Assert.Equal(Color.Navy.ToArgb(), indexed.GetPixel(0, 0).ToArgb());
        Assert.Equal(252, photo.Palette.Entries.Length);
        Assert.Equal(2, bilevel.Palette.Entries.Length);
    }

    [Fact]
    public void Frames()
    {
        #region frames
        // An animated GIF counts its frames in time; property items hold its delays (0x5100) and loop count (0x5101).
        using Image animation = Image.FromFile(System.IO.Path.Combine(Images, "loop.gif"));
        FrameDimension time = new(animation.FrameDimensionsList[0]);  // FrameDimension.Time
        int frames = animation.GetFrameCount(time);
        PropertyItem delays = animation.GetPropertyItem(0x5100)!;     // 4 bytes a frame, in hundredths of a second
        animation.SelectActiveFrame(time, frames - 1);

        // Thumbnails are 32-bit premultiplied.
        using Image thumbnail = animation.GetThumbnailImage(16, 12, null, IntPtr.Zero);
        #endregion

        Assert.Equal(FrameDimension.Time, time);
        Assert.Equal(frames * 4, delays.Len);
        Assert.Equal(PixelFormat.Format32bppPArgb, thumbnail.PixelFormat);
    }

    [Fact]
    public void Icons()
    {
        #region icon
        // An icon shows the image nearest the size asked for, as System.Drawing chooses it, and saves the file it came from.
        using Icon icon = new(System.IO.Path.Combine(Images, "app.ico"), 24, 24);
        using Bitmap image = icon.ToBitmap();  // 24 by 24, 32-bit ARGB
        using MemoryStream copy = new();
        icon.Save(copy);
        #endregion

        Assert.Equal(24, image.Width);
        Assert.True(copy.Length > 0);
    }

    [Fact]
    public void GraphicsBasics()
    {
        #region graphics
        // Draw on a bitmap as with System.Drawing: GDI+'s defaults are aliased shapes and whole-pixel centers.
        using Bitmap bitmap = new(80, 60);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PageUnit = GraphicsUnit.Millimeter;  // 1 mm is 96 / 25.4 pixels at the bitmap's 96 dpi
            using Pen pen = new(Color.Navy, 0.5f);
            g.DrawEllipse(pen, 2, 2, 15, 10);
        }

        Color corner = bitmap.GetPixel(0, 0);  // white

        // Egami's own setting: 32-bit ARGB bitmaps draw in place by default; Exact rounds blends exactly as GDI+ does, more slowly.
        using (Graphics exact = Graphics.FromImage(bitmap))
        {
            exact.ArgbDrawing = ArgbDrawing.Exact;  // or SystemDrawingOptions.ArgbDrawing for every Graphics made afterwards
            exact.FillRectangle(Brushes.Gold, 60, 40, 10, 10);
        }
        #endregion

        Assert.Equal(Color.White.ToArgb(), corner.ToArgb());
    }

    [Fact]
    public void GraphicsTransforms()
    {
        #region transforms
        // Transforms prepend by default, so the last call applies first; Save and Restore bring settings back.
        using Bitmap bitmap = new(64, 64);
        using Graphics g = Graphics.FromImage(bitmap);
        g.TranslateTransform(32, 32);
        g.RotateTransform(45);
        GraphicsState saved = g.Save();
        g.ScaleTransform(2, 2);
        PointF[] points = [new(1, 0)];
        g.TransformPoints(CoordinateSpace.Device, CoordinateSpace.World, points);  // (33.41, 33.41)
        g.Restore(saved);

        using Matrix matrix = new();
        matrix.Rotate(90);
        matrix.Translate(10, 0, MatrixOrder.Append);
        float[] elements = matrix.Elements;  // 0, 1, -1, 0, 10, 0
        #endregion

        Assert.Equal(33.414, points[0].X, 2);
        Assert.Equal(10f, elements[4]);
    }

    [Fact]
    public void GraphicsClipping()
    {
        #region clipping
        // The clip is kept in device pixels, as GDI+ keeps it: changing the transform afterwards does not move it.
        using Bitmap bitmap = new(64, 48);
        using Graphics g = Graphics.FromImage(bitmap);
        g.SetClip(new Rectangle(10, 10, 20, 20));
        g.ExcludeClip(new Rectangle(15, 15, 5, 5));
        g.TranslateTransform(100, 0);
        RectangleF bounds = g.ClipBounds;  // (-90, 10, 20, 20) in the new world coordinates
        g.ResetTransform();
        using SolidBrush brush = new(Color.Red);
        g.FillRectangle(brush, 0, 0, 64, 48);  // paints only inside the clip
        using Region region = new(new Rectangle(0, 0, 4, 4));
        region.Union(new RectangleF(2.5f, 2.5f, 4, 4));
        RectangleF[] scans = region.GetRegionScans(new Matrix());  // the pixels, as rectangles
        #endregion

        Assert.Equal(-90f, bounds.X);
        Assert.Equal(Color.Red.ToArgb(), bitmap.GetPixel(10, 10).ToArgb());
        Assert.Equal(0, bitmap.GetPixel(16, 16).A);
        Assert.NotEmpty(scans);
    }

    [Fact]
    public void GraphicsShapes()
    {
        #region shapes
        // Lines, rectangles, arcs, pies, polygons, Beziers and cardinal splines, stroked with a pen or filled with a brush.
        using Bitmap bitmap = new(64, 48);
        using Graphics g = Graphics.FromImage(bitmap);
        using Pen pen = new(Color.Black, 2);
        using SolidBrush brush = new(Color.FromArgb(128, 255, 0, 0));
        g.DrawLine(pen, 2, 2, 60, 2);
        g.FillRectangle(brush, 4, 6, 20, 12);
        g.DrawArc(pen, 30, 6, 30, 20, 0, 180);
        g.FillPie(brush, 4, 20, 24, 24, 30, 120);
        g.DrawCurve(pen, [new PointF(30, 40), new PointF(40, 30), new PointF(50, 44), new PointF(60, 34)], 0.5f);
        g.FillPolygon(brush, [new PointF(40, 4), new PointF(48, 16), new PointF(32, 16)], FillMode.Winding);
        #endregion

        Assert.Equal(255, bitmap.GetPixel(10, 2).A);
    }

    [Fact]
    public void GraphicsImages()
    {
        #region images
        // DrawImage at a point draws at the image's physical size; ImageAttributes adjust its colors and tile it.
        using Bitmap source = new(8, 8);
        source.SetResolution(48, 48);  // half the 96 dpi of the bitmap drawn on, so it is drawn twice as large
        using (Graphics s = Graphics.FromImage(source))
        {
            s.Clear(Color.Orange);
        }

        using Bitmap bitmap = new(64, 48);
        using Graphics g = Graphics.FromImage(bitmap);
        g.DrawImage(source, 0, 0);  // 16 by 16 pixels
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        using ImageAttributes attributes = new();
        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = 0.5f });  // half the alpha
        attributes.SetWrapMode(WrapMode.Tile);
        g.DrawImage(source, new Rectangle(20, 0, 40, 40), 0, 0, 16, 16, GraphicsUnit.Pixel, attributes);
        #endregion

        Assert.Equal(255, bitmap.GetPixel(14, 14).A);
        Assert.Equal(0, bitmap.GetPixel(18, 18).A);
        Assert.InRange(bitmap.GetPixel(40, 20).A, 120, 135);
    }

    [Fact]
    public void Pens()
    {
        #region pens
        // Pens take GDI+'s caps, joins, dash styles (in multiples of the width), compound lines, inset alignment and arrow caps.
        using Bitmap bitmap = new(80, 60);
        using Graphics g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using Pen dashed = new(Color.Navy, 3) { DashStyle = DashStyle.DashDot, StartCap = LineCap.Round, EndCap = LineCap.ArrowAnchor };
        g.DrawLine(dashed, 5, 10, 75, 10);
        using Pen arrow = new(Color.DarkRed, 2) { CustomEndCap = new AdjustableArrowCap(4, 5) };
        g.DrawLine(arrow, 5, 30, 70, 30);
        using Pen inset = new(Color.Black, 4) { Alignment = PenAlignment.Inset, LineJoin = LineJoin.Round };
        g.DrawRectangle(inset, 5, 40, 30, 15);
        float[] pattern = dashed.DashPattern;  // 3, 1, 1, 1
        #endregion

        Assert.Equal([3f, 1, 1, 1], pattern);
    }

    [Fact]
    public void BrushesAndGradients()
    {
        #region brushes
        // Hatch, texture and gradient brushes, and the Brushes and Pens of the named colors.
        using Bitmap bitmap = new(80, 60);
        using Graphics g = Graphics.FromImage(bitmap);
        using HatchBrush hatch = new(HatchStyle.DiagonalCross, Color.Black, Color.White);
        g.FillRectangle(hatch, 0, 0, 40, 30);
        using LinearGradientBrush linear = new(new Rectangle(40, 0, 40, 30), Color.Red, Color.Blue, LinearGradientMode.Horizontal);
        linear.SetSigmaBellShape(0.5f);
        g.FillRectangle(linear, 40, 0, 40, 30);
        using PathGradientBrush radial = new([new PointF(0, 30), new PointF(40, 30), new PointF(20, 60)]) { CenterColor = Color.White, SurroundColors = [Color.Green] };
        g.FillRectangle(radial, 0, 30, 40, 30);
        using Bitmap tile = new(4, 4);
        tile.SetPixel(0, 0, Color.Orange);
        using TextureBrush texture = new(tile, WrapMode.TileFlipXY);
        g.FillRectangle(texture, 40, 30, 40, 30);
        g.DrawRectangle(Egami.SystemDrawing.Pens.Gray, 0, 0, 79, 59);
        g.FillEllipse(Egami.SystemDrawing.Brushes.Gold, 36, 26, 8, 8);
        Blend? blend = linear.Blend;  // 511 factors: the bell, as GDI+ samples it
        #endregion

        Assert.Equal(511, blend!.Factors.Length);
    }

    [Fact]
    public void Paths()
    {
        #region paths
        // Paths keep GDI+'s points and point types; lines, arcs and curves join the open figure, closed shapes are their own.
        using GraphicsPath path = new();
        path.AddLine(0, 0, 10, 10);
        path.AddArc(0, 0, 40, 20, 0, 90);
        path.CloseFigure();
        path.AddEllipse(50, 0, 20, 20);
        byte[] types = path.PathTypes;  // 0 1 1 3 3 3|128, then the ellipse's 13 points
        RectangleF bounds = path.GetBounds();
        bool inside = path.IsVisible(60, 10);
        using GraphicsPathIterator iterator = new(path);
        int figures = iterator.SubpathCount;  // 2
        path.Widen(new Pen(Color.Black, 2));

        using Bitmap bitmap = new(80, 30);
        using Graphics g = Graphics.FromImage(bitmap);
        g.FillPath(Egami.SystemDrawing.Brushes.Teal, path);
        g.SetClip(path);
        #endregion

        Assert.Equal(19, types.Length);
        Assert.Equal(0f, bounds.X);
        Assert.True(inside);
        Assert.Equal(2, figures);
    }

    [Fact]
    public void Metafiles()
    {
        #region metafiles
        // A metafile is an Image sized by its frame; DrawImage plays it as vectors, EnumerateMetafile walks its records.
        using Metafile metafile = new(System.IO.Path.Combine(Images, "shapes-plus.emf"));
        MetafileHeader header = metafile.GetMetafileHeader();  // EmfPlusDual, its bounds and resolution
        int records = 0;
        using Bitmap bitmap = new(400, 300);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);
            g.DrawImage(metafile, new Rectangle(0, 0, 400, 300));
            g.EnumerateMetafile(metafile, new PointF(0, 0), (type, flags, size, data, play) =>
            {
                records++;
                return true;
            });
        }
        #endregion

        Assert.True(header.IsEmfPlusDual());
        Assert.True(records > 2);
    }

    [Fact]
    public void Recording()
    {
        #region recording
        // A recording metafile: what a Graphics from FromImage draws is written as EMF+ with a GDI copy, text as glyph records.
        using MemoryStream file = new();
        using Metafile metafile = new(file, IntPtr.Zero, new RectangleF(0, 0, 300, 200), MetafileFrameUnit.Pixel, EmfType.EmfPlusDual, "Chart");
        using (Graphics g = Graphics.FromImage(metafile))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(Brushes.SteelBlue, 20, 20, 160, 120);
            using Font font = new("Arial", 16);
            g.DrawString("Egami", font, Brushes.Black, 190, 80);
        }

        // Disposing the Graphics wrote the EMF to the stream; the metafile is now that file, to draw, walk or save as PNG.
        using MemoryStream png = new();
        metafile.Save(png, ImageFormat.Png);
        #endregion

        Assert.Equal(new System.Drawing.Size(300, 200), metafile.Size);
        Assert.Equal(file.Length, metafile.GetMetafileHeader().MetafileSize);
    }

    [Fact]
    public void Effects()
    {
        #region effects
        // GDI+ 1.1's effects, computed with Egami's operations; the color effects match GDI+ to a level or so.
        using Bitmap photo = new(System.IO.Path.Combine(Images, "duck.png"));
        using (BrightnessContrastEffect brighter = new(30, 20))
        {
            photo.ApplyEffect(brighter, Rectangle.Empty);
        }

        using (GrayScaleEffect gray = new())
        {
            photo.ApplyEffect(gray, new Rectangle(0, 0, photo.Width / 2, photo.Height));
        }

        using BlurEffect blur = new(4, false);
        using Bitmap target = new(photo.Width, photo.Height);
        using Graphics g = Graphics.FromImage(target);
        g.DrawImage(photo, blur);
        #endregion

        Color left = photo.GetPixel(2, photo.Height / 2);
        Assert.Equal(left.R, left.G);
    }

    [Fact]
    public void Extras()
    {
        #region extras
        // Off-screen buffers, cached bitmaps and animated GIFs, as WinForms code uses them.
        using Bitmap window = new(100, 80);
        using Graphics screen = Graphics.FromImage(window);
        using (BufferedGraphics buffer = BufferedGraphicsManager.Current.Allocate(screen, new Rectangle(10, 10, 80, 60)))
        {
            buffer.Graphics.Clear(Color.SteelBlue);
            buffer.Render();
        }

        using Bitmap sprite = new(8, 8);
        using CachedBitmap cached = new(sprite, screen);
        screen.DrawCachedBitmap(cached, 2, 2);

        using Image animation = Image.FromFile(System.IO.Path.Combine(Images, "loop.gif"));
        bool animates = ImageAnimator.CanAnimate(animation);  // true: more than one timed frame
        ImageAnimator.UpdateFrames(animation);
        #endregion

        Assert.Equal(Color.SteelBlue.ToArgb(), window.GetPixel(20, 20).ToArgb());
        Assert.True(animates);
    }

    [Fact]
    public void Fonts()
    {
        string file = System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "DejaVuSans.ttf");

        #region fonts
        // Fonts from the installed families, or from files an application brings along.
        using PrivateFontCollection fonts = new();
        fonts.AddFontFile(file);
        using FontFamily family = new("DejaVu Sans", fonts);
        using Font title = new(family, 12, FontStyle.Bold);    // 12 points: 16 pixels per em at 96 dpi
        float lineSpacing = title.GetHeight();                   // ascender + descender + line gap, in pixels
        int ascent = family.GetCellAscent(FontStyle.Regular);    // design units, of GetEmHeight per em

        // A family that is not installed falls back to the generic sans-serif family, as in System.Drawing: Name is the family
        // used, OriginalFontName the one asked for.
        using Font missing = new("No Such Font", 10);
        string asked = missing.OriginalFontName;                  // "No Such Font"

        // With Egami.Fonts.Substitutes referenced, metric-compatible fonts stand in under the requested name, keeping line breaks.
        SystemDrawingOptions.FontSubstitutes = Egami.Fonts.Substitutes.SubstituteFonts.Find;
        using Font helvetica = new("Helvetica", 10);              // Liberation Sans where Helvetica is not installed
        string standIn = helvetica.Name;                          // "Helvetica"

        title.ToLogFont(out LOGFONT logFont);                    // lfHeight -16, lfWeight 700
        Egami.Fonts.Font egami = title.ToEgamiFont();            // for Egami.Drawing's canvases
        #endregion

        Assert.Equal(2384f / 2048 * 16, lineSpacing, 3);
        Assert.Equal(1901, ascent);
        Assert.Equal("No Such Font", asked);
        Assert.Equal("Helvetica", standIn);
        SystemDrawingOptions.FontSubstitutes = null;
        Assert.Equal(-16, logFont.lfHeight);
        Assert.Equal(16, egami.Size);
    }

    [Fact]
    public void Text()
    {
        string file = System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "DejaVuSans.ttf");
        using PrivateFontCollection fonts = new();
        fonts.AddFontFile(file);
        using Font font = new(new FontFamily("DejaVu Sans", fonts), 10);

        #region text
        using Bitmap bitmap = new(240, 80);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        g.TextRenderingHint = Egami.SystemDrawing.Text.TextRenderingHint.AntiAlias;

        // From a point: the text starts 1/6 em right of it, the first baseline the font's ascent below it.
        g.DrawString("Save && E&xit", font, Brushes.Black, 4, 4, new StringFormat { HotkeyPrefix = HotkeyPrefix.Show });

        // In a rectangle: wrapped at words, aligned, the last line that fits trimmed with an ellipsis, clipped to the rectangle.
        using StringFormat format = new() { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisWord };
        RectangleF box = new(4, 24, 150, 34);
        g.DrawString("The quick brown fox jumps over the lazy dog again and again", font, Brushes.Navy, box, format);

        // Measuring: the default format pads 1/6 em on each side; GenericTypographic measures the glyphs alone.
        SizeF size = g.MeasureString("Save", font);
        SizeF tight = g.MeasureString("Save", font, PointF.Empty, StringFormat.GenericTypographic);
        g.MeasureString("The quick brown fox", font, new SizeF(80, 40), format, out int fitted, out int lines);

        // Where characters fall, in whole pixels.
        format.SetMeasurableCharacterRanges([new CharacterRange(4, 5)]);
        Region[] quick = g.MeasureCharacterRanges("The quick brown fox", font, box, format);
        #endregion

        Assert.True(size.Width > tight.Width);
        Assert.Equal(2, lines);
        Assert.InRange(fitted, 8, 19);
        Assert.Single(quick);
        Assert.Contains(Enumerable.Range(24, 34), y => Enumerable.Range(4, 150).Any(x => bitmap.GetPixel(x, y).B > bitmap.GetPixel(x, y).R + 40));
    }

    [Fact]
    public void EscapeHatches()
    {
        #region escape-hatches
        // Move to Egami's own API one call at a time: a bitmap's pixels as a raster (no copy for 32-bit ARGB), the graphics' canvas.
        using Bitmap bitmap = new(64, 48);
        Raster view = bitmap.AsRaster();  // Raster<Bgra8> over the bitmap's own pixels
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.TranslateTransform(10, 10);
            Egami.Drawing.Canvas canvas = g.Canvas;  // drawn in the graphics' world coordinates
            canvas.FillCircle(new System.Numerics.Vector2(5, 5), 4, new Egami.Pixels.Rgba8(255, 0, 0, 255));
        }

        using Bitmap back = Bitmap.FromRaster(view);  // a copy, 32-bit ARGB
        #endregion

        Assert.IsType<Raster<Egami.Pixels.Bgra8>>(view);
        Assert.Equal(255, back.GetPixel(15, 15).R);
    }

    [Fact]
    public void Printing()
    {
        SystemDrawingOptions.Printers.Clear();
        try
        {
            #region printing-printers
            // At startup: a page writer stands in for Windows' PDF printer. Code that names "Microsoft Print to PDF" prints through
            // it unchanged, and so does printing to a .pdf file. RasterPages keeps each page as a raster; a PDF writer works the same.
            Drawing.RasterPages pages = new();
            SystemDrawingOptions.Printers.AddPdf(job => pages);
            SystemDrawingOptions.Printers.Default = PrinterRegistry.PdfPrinterName;  // for code that prints to the default printer
            #endregion

            #region printing-settings
            // Settings read as on Windows: the PDF printer's paper sizes, sources and resolutions, in hundredths of an inch.
            PrinterSettings printer = new() { PrinterName = PrinterRegistry.PdfPrinterName };
            PaperSize a4 = printer.PaperSizes.Cast<PaperSize>().First(p => p.Kind == PaperKind.A4);  // 827 × 1169
            PageSettings settings = new(printer) { PaperSize = a4, Landscape = true, Margins = new Margins(50, 50, 50, 50) };
            Rectangle bounds = settings.Bounds;  // 0, 0, 1169, 827
            PrinterResolution resolution = settings.PrinterResolution;  // 600 × 600
            int mm = PrinterUnitConvert.Convert(827, PrinterUnit.Display, PrinterUnit.TenthsOfAMillimeter);  // 2101
            #endregion

            Assert.Equal(new Rectangle(0, 0, 1169, 827), bounds);
            Assert.Equal((600, 600), (resolution.X, resolution.Y));
            Assert.Equal(2101, mm);
            Assert.Equal(PrinterResolutionKind.Custom, resolution.Kind);

            #region printing
            // The same code as with System.Drawing.Common.
            using PrintDocument document = new() { DocumentName = "Invoice" };
            document.PrinterSettings.PrinterName = "Microsoft Print to PDF";
            int page = 0;
            document.PrintPage += (sender, e) =>
            {
                using Font font = new("Arial", 24);
                e.Graphics!.DrawString($"Page {page + 1}", font, Brushes.Black, e.MarginBounds.Location);  // in 1/100 inch
                e.Graphics.DrawRectangle(Egami.SystemDrawing.Pens.Black, e.MarginBounds);
                e.HasMorePages = ++page < 2;
            };
            document.Print();
            #endregion

            Assert.Equal(2, pages.Pages.Count);
            Assert.Equal((612, 792), (pages.Pages[0].Width, pages.Pages[0].Height));  // Letter, a pixel per point
            Assert.True(pages.IsClosed);
            pages.Dispose();

            #region printing-preview
            // A preview gives each page as a metafile at the printer's resolution, or as a bitmap at a resolution of your choice.
            PreviewPrintController preview = new() { UseAntiAlias = true, PreviewResolution = 96 };
            document.PrintController = preview;
            page = 0;
            document.Print();
            PreviewPageInfo[] previews = preview.GetPreviewPageInfo();
            Image first = previews[0].Image;  // a Bitmap of 816 × 1056 pixels; PhysicalSize is 850 × 1100 hundredths of an inch
            #endregion

            Assert.Equal(2, previews.Length);
            Assert.Equal(new System.Drawing.Size(816, 1056), first.Size);
            Assert.Equal(new System.Drawing.Size(850, 1100), previews[0].PhysicalSize);
        }
        finally
        {
            SystemDrawingOptions.Printers.Clear();
        }
    }

    [Fact]
    public void ImagePrinter()
    {
        SystemDrawingOptions.Printers.Clear();
        string folder = Directory.CreateTempSubdirectory("egami-image-printer-").FullName;
        try
        {
            #region image-printer
            // At startup: Egami's image printer, under its own name and for .png, .jpg, .bmp, .tif and .emf files. Pages are drawn
            // at 150 DPI here (300 unless set) as System.Drawing draws them on a bitmap, antialiased, on the PDF printer's papers.
            SystemDrawingOptions.Printers.AddImagePrinter(options: new ImagePrinterOptions { Resolution = 150 });

            using PrintDocument document = new();
            document.PrinterSettings.PrinterName = PrinterRegistry.ImagePrinterName;
            document.PrinterSettings.PrintToFile = true;
            document.PrinterSettings.PrintFileName = Path.Combine(folder, "invoice.png");  // the extension picks the format
            int page = 0;
            document.PrintPage += (sender, e) =>
            {
                e.Graphics!.FillRectangle(Brushes.SteelBlue, e.MarginBounds.X, e.MarginBounds.Y, e.MarginBounds.Width, 50);
                e.HasMorePages = ++page < 2;
            };
            document.Print();  // invoice-1.png and invoice-2.png, 1275 × 1650 pixels each

            // Black and white in one TIFF (CCITT Group 4), as a fax.
            SystemDrawingOptions.Printers.AddImagePrinter("Fax", new ImagePrinterOptions { ColorMode = ImageColorMode.BlackAndWhite, Format = ImagePrintFormat.Tiff });

            // The writer on its own: to a file, or to a stream per page, under a printer with capabilities of the app's own.
            List<MemoryStream> scans = [];
            SystemDrawingOptions.Printers.Add("Scans", job => new ImagePageWriter(_ => { MemoryStream s = new(); scans.Add(s); return s; }, ImagePrintFormat.Jpeg));
            SystemDrawingOptions.Printers.Add("Archive", job => new ImagePageWriter(Path.Combine(folder, "archive.tif")));
            #endregion

            Assert.Equal(["invoice-1.png", "invoice-2.png"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            using Raster first = Raster.Load(Path.Combine(folder, "invoice-1.png"));
            Assert.Equal((1275, 1650), (first.Width, first.Height));
        }
        finally
        {
            SystemDrawingOptions.Printers.Clear();
            Directory.Delete(folder, recursive: true);
        }
    }
}
