using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;

using Egami.Drawing;
using Egami.Pixels;
using Egami.SystemDrawing.Drawing2D;
using Egami.SystemDrawing.Imaging.Effects;
using Egami.SystemDrawing.Printing;
using Egami.SystemDrawing.Text;

using LineCap = Egami.SystemDrawing.Drawing2D.LineCap;

namespace Egami.SystemDrawing.Tests;

/// <summary>Drawing, geometry, text and codec behaviour as System.Drawing has it; the expected values were measured on Windows.</summary>
public class FidelityTests
{
    private static Bitmap White(int width, int height, PixelFormat format = PixelFormat.Format32bppArgb)
    {
        Bitmap bitmap = new(width, height, format);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        return bitmap;
    }

    private static Rectangle Ink(Bitmap bitmap, int fromX = 0, int toX = int.MaxValue)
    {
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = fromX; x < Math.Min(bitmap.Width, toX); x++)
            {
                Color c = bitmap.GetPixel(x, y);
                if (c.A > 0 && c.R < 128)
                {
                    (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
                }
            }
        }

        return x1 < 0 ? Rectangle.Empty : Rectangle.FromLTRB(x0, y0, x1 + 1, y1 + 1);
    }

    private static int ColumnHeight(Bitmap bitmap, int x) => Enumerable.Range(0, bitmap.Height).Count(y => bitmap.GetPixel(x, y).R < 128);

    private static Font DejaVu(float size, FontStyle style = FontStyle.Regular) => Load("DejaVuSans.ttf", size, style);

    private static Font Load(string file, float size, FontStyle style)
    {
        PrivateFontCollection fonts = new();
        fonts.AddFontFile(TestFiles.Font(file));
        return new Font(fonts.Families[0], size, style, GraphicsUnit.Pixel);
    }

    [Fact]
    public void MakeTransparentLeavesATranslucentCornerAsItIs()
    {
        using Bitmap bitmap = new(4, 4);
        bitmap.SetPixel(0, 3, Color.FromArgb(128, 255, 0, 0));
        bitmap.SetPixel(2, 2, Color.FromArgb(200, 10, 20, 30));
        bitmap.MakeTransparent();
        Assert.Equal(Color.FromArgb(128, 255, 0, 0).ToArgb(), bitmap.GetPixel(0, 3).ToArgb());
        Assert.Equal(Color.FromArgb(200, 10, 20, 30).ToArgb(), bitmap.GetPixel(2, 2).ToArgb());

        using Bitmap wide = new(4, 4, PixelFormat.Format64bppArgb);
        wide.MakeTransparent();
        Assert.Equal(PixelFormat.Format64bppArgb, wide.PixelFormat);
    }

    [Theory]
    [InlineData(PixelFormat.Format4bppIndexed)]
    [InlineData(PixelFormat.Format1bppIndexed)]
    public void APaletteLongerThanTheFormatHoldsIsRefused(PixelFormat format)
    {
        using Bitmap bitmap = White(4, 4, PixelFormat.Format24bppRgb);
        Assert.Throws<ArgumentException>(() => bitmap.ConvertFormat(format, DitherType.None, PaletteType.FixedHalftone256));
        Assert.Equal(PixelFormat.Format24bppRgb, bitmap.PixelFormat);

        using Bitmap indexed = new(4, 4, format);
        ColorPalette longer = new(PaletteType.FixedHalftone27);
        Assert.Throws<ArgumentException>(() => indexed.Palette = longer);
    }

    [Fact]
    public void ImageConverterWritesPngWhereThereIsNoEncoder()
    {
        using Image icon = Image.FromFile(TestFiles.Image("ico", "bmp-13x7.ico"));
        byte[] bytes = (byte[])new ImageConverter().ConvertTo(icon, typeof(byte[]))!;
        using Image back = Image.FromStream(new MemoryStream(bytes));
        Assert.Equal(ImageFormat.Png.Guid, back.RawFormat.Guid);
        Assert.Equal((13, 7), (back.Width, back.Height));
    }

    private static Bitmap Line(Action<Pen> set)
    {
        Bitmap bitmap = White(100, 60);
        using Graphics g = Graphics.FromImage(bitmap);
        using Pen pen = new(Color.Black, 5);
        set(pen);
        g.DrawLine(pen, 20, 30, 70, 30);
        return bitmap;
    }

    private static GraphicsPath Chevron()
    {
        GraphicsPath path = new();
        path.AddLine(-2, 0, 0, 2);
        path.AddLine(0, 2, 2, 0);
        return path;
    }

    [Fact]
    public void ACustomCapShortensTheLineByItsBaseInset()
    {
        // GDI+ stops the line two pen widths early, so only the cap's own pixels are there between x 60 and 68.
        using Bitmap bitmap = Line(pen => pen.CustomEndCap = new CustomLineCap(null, Chevron(), LineCap.Flat, 2f));
        Assert.Equal(5, ColumnHeight(bitmap, 30));
        Assert.Equal(0, ColumnHeight(bitmap, 62));
        Assert.True(ColumnHeight(bitmap, 74) > 5);
    }

    [Fact]
    public void ACustomCapsStrokeHasItsStrokeCaps()
    {
        using Bitmap flat = Line(pen => pen.CustomEndCap = new CustomLineCap(null, Chevron()));
        using Bitmap square = Line(pen =>
        {
            CustomLineCap cap = new(null, Chevron());
            cap.SetStrokeCaps(LineCap.Square, LineCap.Square);
            pen.CustomEndCap = cap;
        });
        Assert.True(Ink(square).Height > Ink(flat).Height);
    }

    [Fact]
    public void AnArrowCapScalesWithItsWidthScale()
    {
        using Bitmap one = Line(pen => pen.CustomEndCap = new AdjustableArrowCap(4, 3));
        using Bitmap two = Line(pen => pen.CustomEndCap = new AdjustableArrowCap(4, 3) { WidthScale = 2 });
        Assert.InRange(Ink(one).Height, 18, 21);
        Assert.InRange(Ink(two).Height, 37, 41);
        Assert.InRange(ColumnHeight(two, 50), 25, 29);
    }

    [Fact]
    public void APathGradientReachesTheEdgeOfAScaledCurve()
    {
        using GraphicsPath path = new();
        path.AddEllipse(0, 0, 2, 2);
        using PathGradientBrush brush = new(path) { CenterColor = Color.Red, SurroundColors = [Color.Blue] };
        using Bitmap bitmap = new(100, 100);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.ScaleTransform(50, 50);
            g.FillPath(brush, path);
        }

        Assert.True(bitmap.GetPixel(94, 68).A > 200);
        Assert.True(bitmap.GetPixel(15, 84).A > 200);
    }

    [Fact]
    public void APathGradientTakesNoMoreColorsThanItsPathHasPoints()
    {
        using GraphicsPath path = new();
        path.AddEllipse(0, 0, 200, 200);
        using PathGradientBrush brush = new(path);
        brush.SurroundColors = [.. Enumerable.Repeat(Color.Red, path.PointCount)];
        Assert.Throws<ArgumentException>(() => brush.SurroundColors = [.. Enumerable.Repeat(Color.Red, path.PointCount + 1)]);
    }

    [Theory]
    [InlineData(WrapMode.Tile, 25, 5, 5, 5)]
    [InlineData(WrapMode.TileFlipX, 25, 5, 15, 5)]
    [InlineData(WrapMode.TileFlipY, 5, 35, 5, 5)]
    [InlineData(WrapMode.TileFlipXY, 25, 25, 15, 15)]
    [InlineData(WrapMode.Tile, 85, 65, 5, 5)]
    public void APathGradientRepeatsAsItsWrapModeSays(WrapMode mode, int x, int y, int sameX, int sameY)
    {
        using PathGradientBrush brush = new([new PointF(0, 0), new PointF(20, 0), new PointF(20, 20), new PointF(0, 20)], mode)
        {
            CenterColor = Color.Red,
            SurroundColors = [Color.Blue],
            CenterPoint = new PointF(5, 5),
        };
        using Bitmap bitmap = new(100, 100);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.FillRectangle(brush, 0, 0, 100, 100);
        }

        // A mirrored pixel falls between pixel centres differently: allow the gradient's step over one pixel.
        Color tiled = bitmap.GetPixel(x, y), first = bitmap.GetPixel(sameX, sameY), next = bitmap.GetPixel(sameX - 1, sameY - 1);
        Assert.Equal(255, tiled.A);
        Assert.InRange(tiled.R, Math.Min(first.R, next.R) - 8, Math.Max(first.R, next.R) + 8);
    }

    [Fact]
    public void APathGradientRefusesAnUnknownWrapMode() =>
        Assert.Throws<InvalidEnumArgumentException>(() => new PathGradientBrush([new PointF(0, 0), new PointF(1, 0), new PointF(0, 1)], (WrapMode)9));

    [Fact]
    public void WidenAndOutlineHitsUseThePensTransform()
    {
        using Pen pen = new(Color.Black, 2);
        pen.ScaleTransform(9, 1);
        using GraphicsPath vertical = new();
        vertical.AddLine(50, 0, 50, 100);
        Assert.True(vertical.IsOutlineVisible(56, 50, pen));
        Assert.False(vertical.IsOutlineVisible(60, 50, pen));
        vertical.Widen(pen);
        Assert.Equal(18, vertical.GetBounds().Width, 2);

        using GraphicsPath horizontal = new();
        horizontal.AddLine(0, 50, 100, 50);
        horizontal.Widen(pen);
        Assert.Equal(2, horizontal.GetBounds().Height, 2);
    }

    [Theory]
    [InlineData(new float[] { 0, 0, 10, 0, 10, 10, 0, 0 })]
    [InlineData(new float[] { 0, 0, 10, 10, 10, 0, 0, 10 })]
    public void RegionDataKeepsAShapeThatIsNotARectangle(float[] corners)
    {
        using GraphicsPath path = new();
        for (int i = 0; i < 6; i += 2)
        {
            path.AddLine(corners[i], corners[i + 1], corners[i + 2], corners[i + 3]);
        }

        path.CloseFigure();
        using Region region = new(path);
        using Region back = new(region.GetRegionData());
        using Graphics g = Graphics.FromImage(new Bitmap(1, 1));
        Assert.True(region.Equals(back, g));
        Assert.False(back.IsVisible(2f, 8f) && !region.IsVisible(2f, 8f));
    }

    [Fact]
    public void RegionHitsAreClosedAtTheTopAndLeftOnly()
    {
        using Region region = new(new Rectangle(0, 0, 10, 10));
        Assert.True(region.IsVisible(new System.Drawing.Point(0, 0)));
        Assert.True(region.IsVisible(new System.Drawing.Point(9, 9)));
        Assert.False(region.IsVisible(new System.Drawing.Point(10, 5)));
        Assert.False(region.IsVisible(new System.Drawing.Point(5, 10)));
        Assert.True(region.IsVisible(9.4f, 5));
        Assert.False(region.IsVisible(9.5f, 5));
        Assert.True(region.IsVisible(-0.5f, 5));
        Assert.False(region.IsVisible(-0.6f, 5));

        using Region holed = new(new Rectangle(0, 0, 20, 20));
        holed.Exclude(new Rectangle(5, 5, 5, 5));
        Assert.False(holed.IsVisible(new System.Drawing.Point(5, 5)));
        Assert.True(holed.IsVisible(new System.Drawing.Point(10, 10)));
        Assert.False(holed.IsVisible(new System.Drawing.Point(9, 9)));
    }

    [Fact]
    public void RegionHitsWithAGraphicsUseItsTransform()
    {
        using Region region = new(new Rectangle(0, 0, 10, 10));
        using Graphics g = Graphics.FromImage(new Bitmap(1, 1));
        g.ScaleTransform(10, 10);
        Assert.True(region.IsVisible(9.9f, 5f, g));
        Assert.False(region.IsVisible(10f, 5f, g));
    }

    [Fact]
    public void RegionsTallerThanTheRowLimitKeepTheirHoles()
    {
        using GraphicsPath small = new(), large = new();
        small.AddEllipse(0, 0, 40, 40);
        large.AddEllipse(0, 0, 80, 80);
        using Region a = new(), b = new();
        a.Exclude(small);
        b.Exclude(large);
        using Graphics g = Graphics.FromImage(new Bitmap(1, 1));
        Assert.False(a.Equals(b, g));
        Assert.True(a.GetRegionScans(new Drawing2D.Matrix()).Length > 1);
    }

    [Fact]
    public void ABufferIsRenderedPixelForPixelWhateverTheTargetsTransform()
    {
        using Bitmap bitmap = White(200, 200);
        using Graphics g = Graphics.FromImage(bitmap);
        g.PageScale = 2;
        g.TranslateTransform(30, 30);
        g.BeginContainer();
        using (BufferedGraphics buffer = BufferedGraphicsManager.Current.Allocate(g, new Rectangle(0, 0, 50, 50)))
        {
            buffer.Graphics.Clear(Color.Black);
            buffer.Render();
        }

        Assert.Equal(new Rectangle(0, 0, 50, 50), Ink(bitmap));
    }

    [Theory]
    [InlineData(10, 0, -10, 4)]
    [InlineData(0, 4, 10, -4)]
    public void ANegativeSourceSizeMirrorsTheImage(int x, int y, int width, int height)
    {
        using Bitmap image = White(10, 4);
        using (Graphics g = Graphics.FromImage(image))
        {
            g.FillRectangle(Brushes.Black, 0, 0, 3, 4);
            g.FillRectangle(Brushes.Black, 0, 0, 10, 1);
        }

        using Bitmap drawn = new(20, 8);
        using (Graphics g = Graphics.FromImage(drawn))
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(image, new Rectangle(0, 0, 10, 4), x, y, width, height, GraphicsUnit.Pixel);
        }

        for (int row = 0; row < 4; row++)
        {
            for (int column = 0; column < 10; column++)
            {
                Color expected = image.GetPixel(width < 0 ? 9 - column : column, height < 0 ? 3 - row : row);
                Assert.Equal(expected.ToArgb(), drawn.GetPixel(column, row).ToArgb());
            }
        }
    }

    [Fact]
    public void ClipBoundsUnderARotationEncloseTheClip()
    {
        using Graphics g = Graphics.FromImage(new Bitmap(100, 100));
        g.RotateTransform(45);
        RectangleF bounds = g.ClipBounds;
        Assert.InRange(bounds.Width, 11e6f, 12e6f);
        Assert.InRange(bounds.Height, 11e6f, 12e6f);
    }

    [Fact]
    public void ACachedBitmapMovesWithTheContainerOnce()
    {
        using Bitmap source = new(4, 4);
        using (Graphics g = Graphics.FromImage(source))
        {
            g.Clear(Color.Black);
        }

        using Bitmap bitmap = White(100, 100);
        using Graphics target = Graphics.FromImage(bitmap);
        target.TranslateTransform(10, 10);
        target.BeginContainer();
        target.TranslateTransform(5, 5);
        using CachedBitmap cached = new(source, target);
        target.DrawCachedBitmap(cached, 0, 0);
        Assert.Equal(new Rectangle(15, 15, 4, 4), Ink(bitmap));
    }

    [Theory]
    [InlineData(FontStyle.Strikeout)]
    [InlineData(FontStyle.Underline)]
    public void DecorationsAndCffGlyphsDoNotCancel(FontStyle style)
    {
        using Font font = Load("SourceSans3-Regular.otf", 60, style);
        using Font plain = Load("SourceSans3-Regular.otf", 60, FontStyle.Regular);
        using Bitmap a = White(200, 100), b = White(200, 100);
        using (HatchBrush brush = new(HatchStyle.Percent50, Color.Black, Color.Black))
        {
            using Graphics letters = Graphics.FromImage(a), decorated = Graphics.FromImage(b);
            letters.DrawString("Hgj", plain, brush, 0, 0);
            decorated.DrawString("Hgj", font, brush, 0, 0);
        }

        // Every pixel solid in the letters stays solid with the decoration, their outlines filled with a brush.
        for (int y = 0; y < 100; y++)
        {
            for (int x = 0; x < 200; x++)
            {
                if (a.GetPixel(x, y).R == 0)
                {
                    Assert.True(b.GetPixel(x, y).R == 0, $"({x}, {y})");
                }
            }
        }
    }

    [Theory]
    [InlineData(45)]
    [InlineData(30)]
    public void CharacterRangesOfTurnedTextCoverTheWholeSpan(float angle)
    {
        using Font font = DejaVu(12);
        using Graphics g = Graphics.FromImage(new Bitmap(300, 300));
        using StringFormat format = new();
        format.SetMeasurableCharacterRanges([new CharacterRange(0, 11)]);
        RectangleF layout = new(20, 20, 200, 50);
        using Region level = g.MeasureCharacterRanges("Hello world", font, layout, format)[0];
        RectangleF flat = level.GetBounds(g);
        g.RotateTransform(angle);
        using Region turned = g.MeasureCharacterRanges("Hello world", font, layout, format)[0];

        // Every corner of the span lies in the region.
        foreach (PointF corner in new[] { new PointF(flat.Left + 2, flat.Top + 2), new PointF(flat.Right - 2, flat.Top + 2), new PointF(flat.Right - 2, flat.Bottom - 2), new PointF(flat.Left + 2, flat.Bottom - 2) })
        {
            Assert.True(turned.IsVisible(corner), $"{corner} outside {turned.GetBounds(g)}");
        }
    }

    [Theory]
    [InlineData(GraphicsUnit.Inch, 1)]
    [InlineData(GraphicsUnit.Point, 72)]
    [InlineData(GraphicsUnit.Millimeter, 25.4f)]
    [InlineData(GraphicsUnit.Document, 300)]
    public void PageUnitsFollowEachAxisResolution(GraphicsUnit unit, float inch)
    {
        using Bitmap bitmap = White(400, 400);
        bitmap.SetResolution(200, 100);
        using Graphics g = Graphics.FromImage(bitmap);
        g.PageUnit = unit;
        g.FillRectangle(Brushes.Black, 0, 0, inch, inch);
        Assert.Equal(new Rectangle(0, 0, 200, 100), Ink(bitmap));

        PointF[] points = [new(inch, inch)];
        g.TransformPoints(CoordinateSpace.Device, CoordinateSpace.World, points);
        Assert.Equal(200, points[0].X, 3);
        Assert.Equal(100, points[0].Y, 3);
    }

    [Fact]
    public void AContainerInInchesFollowsEachAxisResolution()
    {
        using Bitmap bitmap = White(400, 400);
        bitmap.SetResolution(200, 100);
        using Graphics g = Graphics.FromImage(bitmap);
        GraphicsContainer container = g.BeginContainer(new RectangleF(0, 0, 100, 100), new RectangleF(0, 0, 1, 1), GraphicsUnit.Inch);
        g.FillRectangle(Brushes.Black, 0, 0, 100, 100);
        g.EndContainer(container);
        Assert.Equal(new Rectangle(0, 0, 50, 100), Ink(bitmap));
    }

    [Fact]
    public void APlainContainerOnAPrinterPageKeepsTheScale()
    {
        using Bitmap page = White(1200, 1200);
        page.SetResolution(600, 600);
        using Graphics g = Graphics.ForPage(page);
        GraphicsContainer container = g.BeginContainer();
        g.FillRectangle(Brushes.Black, 0, 0, 100, 100);
        g.EndContainer(container);
        Assert.Equal(new Rectangle(0, 0, 600, 600), Ink(page));
    }

    [Fact]
    public void SaveAddTakesAMetafile()
    {
        using MemoryStream metafileStream = new(), tiff = new();
        Metafile metafile = new(metafileStream, IntPtr.Zero);

        using (Graphics g = Graphics.FromImage(metafile))
        {
            g.FillRectangle(Brushes.Black, 0, 0, 5, 5);
        }

        ImageCodecInfo codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Tiff.Guid);
        using Bitmap first = White(8, 8);
        first.Save(tiff, codec, Flag(EncoderValue.MultiFrame));
        first.SaveAdd(metafile, Flag(EncoderValue.FrameDimensionPage));
        first.SaveAdd(Flag(EncoderValue.Flush));
        using Image back = Image.FromStream(new MemoryStream(tiff.ToArray()));
        Assert.Equal(2, back.GetFrameCount(Imaging.FrameDimension.Page));
        metafile.Dispose();
    }

    private static EncoderParameters Flag(EncoderValue value, params EncoderParameter[] more)
    {
        EncoderParameters parameters = new(1 + more.Length);
        parameters.Param[0] = new EncoderParameter(Imaging.Encoder.SaveFlag, (long)value);
        more.CopyTo(parameters.Param, 1);
        return parameters;
    }

    [Theory]
    [InlineData(EncoderValue.CompressionCCITT4)]
    [InlineData(EncoderValue.CompressionCCITT3)]
    public void AColorPageFollowsABilevelOne(EncoderValue compression)
    {
        ImageCodecInfo codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Tiff.Guid);
        using MemoryStream tiff = new();
        using Bitmap first = White(8, 8, PixelFormat.Format24bppRgb), second = White(8, 8, PixelFormat.Format24bppRgb);
        using (Graphics g = Graphics.FromImage(second))
        {
            g.Clear(Color.Orange);
        }

        first.Save(tiff, codec, Flag(EncoderValue.MultiFrame, new EncoderParameter(Imaging.Encoder.Compression, (long)compression)));
        first.SaveAdd(second, Flag(EncoderValue.FrameDimensionPage));
        first.SaveAdd(Flag(EncoderValue.Flush));
        using Bitmap back = (Bitmap)Image.FromStream(new MemoryStream(tiff.ToArray()));
        Assert.Equal(PixelFormat.Format1bppIndexed, back.PixelFormat);
        back.SelectActiveFrame(Imaging.FrameDimension.Page, 1);
        Assert.Equal(Color.Orange.ToArgb(), back.GetPixel(0, 0).ToArgb());
    }

    [Fact]
    public void AColorDepthHoldsForLaterPages()
    {
        ImageCodecInfo codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Tiff.Guid);
        using MemoryStream tiff = new();
        using Bitmap first = White(8, 8, PixelFormat.Format24bppRgb), second = White(32, 32, PixelFormat.Format24bppRgb);
        for (int i = 0; i < 1024; i++)
        {
            // More colors than a palette holds, so only the color depth setting can give an indexed page.
            second.SetPixel(i % 32, i / 32, Color.FromArgb((i % 32) * 8, (i / 32) * 8, 128));
        }

        first.Save(tiff, codec, Flag(EncoderValue.MultiFrame, new EncoderParameter(Imaging.Encoder.ColorDepth, 8L)));
        first.SaveAdd(second, Flag(EncoderValue.FrameDimensionPage));
        first.SaveAdd(Flag(EncoderValue.Flush));
        using Bitmap back = (Bitmap)Image.FromStream(new MemoryStream(tiff.ToArray()));
        back.SelectActiveFrame(Imaging.FrameDimension.Page, 1);
        Assert.Equal(PixelFormat.Format8bppIndexed, back.PixelFormat);
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("tif")]
    public void PropertyItemsAreSaved(string kind)
    {
        using Image source = Image.FromFile(TestFiles.Image("jpeg", FindExifJpeg()));
        PropertyItem item = source.PropertyItems.First(p => p.Id == 0x0112);
        item.Value = [6, 0];
        source.SetPropertyItem(item);
        item.Id = 0x8298;
        item.Type = 2;
        item.Value = "(c) someone\0"u8.ToArray();
        item.Len = item.Value.Length;
        source.SetPropertyItem(item);
        item.Id = 0x9003;
        item.Value = "2020:01:02 03:04:05\0"u8.ToArray();
        item.Len = item.Value.Length;
        source.SetPropertyItem(item);

        using MemoryStream saved = new();
        source.Save(saved, kind == "jpg" ? ImageFormat.Jpeg : ImageFormat.Tiff);
        using Image back = Image.FromStream(new MemoryStream(saved.ToArray()));
        Assert.Equal([6, 0], back.GetPropertyItem(0x0112)!.Value);
        Assert.Equal("(c) someone\0"u8.ToArray(), back.GetPropertyItem(0x8298)!.Value);
        Assert.Equal("2020:01:02 03:04:05\0"u8.ToArray(), back.GetPropertyItem(0x9003)!.Value);
    }

    private static string FindExifJpeg()
    {
        string folder = System.IO.Path.GetDirectoryName(TestFiles.Image("jpeg", "x"))!;
        foreach (string file in Directory.GetFiles(folder, "*.jpg").Order())
        {
            using Image image = Image.FromFile(file);
            if (image.PropertyIdList.Contains(0x0112))
            {
                return System.IO.Path.GetFileName(file);
            }
        }

        throw new InvalidOperationException("No JPEG with an orientation tag under tests/images/jpeg.");
    }

    [Fact]
    public void ABilevelSaveReadsPastAShortPalette()
    {
        using Bitmap bitmap = new(8, 8, PixelFormat.Format1bppIndexed);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, 8, 8), ImageLockMode.WriteOnly, PixelFormat.Format1bppIndexed);
        for (int y = 0; y < 8; y++)
        {
            Marshal.WriteByte(data.Scan0 + (y * data.Stride), 0x0F);
        }

        bitmap.UnlockBits(data);
        ColorPalette one = new(PaletteType.FixedBlackAndWhite);
        bitmap.Palette = new ColorPalette([Color.Black]);
        ImageCodecInfo codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Tiff.Guid);
        EncoderParameters parameters = new(1);
        parameters.Param[0] = new EncoderParameter(Imaging.Encoder.Compression, (long)EncoderValue.CompressionCCITT4);
        using MemoryStream tiff = new();
        bitmap.Save(tiff, codec, parameters);
        using Bitmap back = (Bitmap)Image.FromStream(new MemoryStream(tiff.ToArray()));
        Assert.Equal(Color.Black.ToArgb(), back.GetPixel(0, 0).ToArgb());
        Assert.Equal(Color.White.ToArgb(), back.GetPixel(7, 0).ToArgb());
    }

    [Fact]
    public void AGifsTransparentIndexPastItsColorTableIsTransparent()
    {
        // A 2 x 1 GIF with four colors and transparent index 7; the pixels are indices 7 and 1.
        byte[] gif =
        [
            .. "GIF89a"u8, 2, 0, 1, 0, 0x91, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255,
            0x21, 0xF9, 4, 1, 0, 0, 7, 0, 0x2C, 0, 0, 0, 0, 2, 0, 1, 0, 0, 3, 3, 0x78, 0x14, 0x0A, 0x00, 0x3B,
        ];
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(gif);
        using Bitmap bitmap = (Bitmap)Image.FromStream(new MemoryStream(gif));
        Assert.Equal(raster.GetPixel(0, 0).A, bitmap.GetPixel(0, 0).A);
        Assert.Equal(0, bitmap.GetPixel(0, 0).A);
        Assert.Equal(8, bitmap.Palette.Entries.Length);
    }

    [Theory]
    [InlineData('\u2028')]
    [InlineData('\u2029')]
    [InlineData('\u0085')]
    public void ALineSeparatorCharacterDoesNotBreakTheMeasure(char separator)
    {
        using Font font = DejaVu(16);
        using Graphics g = Graphics.FromImage(new Bitmap(1, 1));
        SizeF together = g.MeasureString("a long first partb", font);
        SizeF split = g.MeasureString($"a long first part{separator}b", font);
        Assert.Equal(together.Height, split.Height, 3);
        Assert.InRange(split.Width, together.Width - 0.5f, together.Width + 6);
        g.MeasureString($"a long first part{separator}b", font, new SizeF(60, 500), null, out _, out int lines);
        g.MeasureString("a long first partb", font, new SizeF(60, 500), null, out _, out int plain);
        Assert.Equal(plain, lines);
    }

    [Fact]
    public void AClipAboutAsWideAsAnIntKeepsEverything()
    {
        using Bitmap bitmap = White(20, 20);
        using Graphics g = Graphics.FromImage(bitmap);
        g.SetClip(new Rectangle(int.MinValue / 2, int.MinValue / 2, int.MaxValue, int.MaxValue));
        g.FillRectangle(Brushes.Black, 0, 0, 10, 10);
        Assert.Equal(new Rectangle(0, 0, 10, 10), Ink(bitmap));
    }

    [Fact]
    public void TwoColorsWithATransparentOne()
    {
        using Bitmap bitmap = White(4, 4);
        ColorPalette palette = ColorPalette.CreateOptimalPalette(2, true, bitmap);
        Assert.Equal(2, palette.Entries.Length);
        Assert.Single(palette.Entries, c => c.A == 0);
        Assert.Single(palette.Entries, c => c.ToArgb() == Color.White.ToArgb());
    }

    [Theory]
    [InlineData(ColorAdjustType.Count)]
    [InlineData(ColorAdjustType.Any)]
    [InlineData((ColorAdjustType)(-1))]
    public void AnAdjustedPaletteNeedsAKnownType(ColorAdjustType type)
    {
        using ImageAttributes attributes = new();
        Assert.Throws<ArgumentException>(() => attributes.GetAdjustedPalette(new ColorPalette(PaletteType.FixedBlackAndWhite), type));
    }

    [Fact]
    public void DrawingLeavesUntouchedPixelsOfADeepBitmapAsTheyWere()
    {
        using Bitmap bitmap = new(16, 16, PixelFormat.Format48bppRgb);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, 16, 16), ImageLockMode.WriteOnly, PixelFormat.Format48bppRgb);
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 48; x++)
            {
                Marshal.WriteInt16(data.Scan0 + (y * data.Stride) + (2 * x), 4999);
            }
        }

        bitmap.UnlockBits(data);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.DrawLine(Pens.Red, 0, 0, 15, 15);
        }

        data = bitmap.LockBits(new Rectangle(0, 0, 16, 16), ImageLockMode.ReadOnly, PixelFormat.Format48bppRgb);
        short corner = Marshal.ReadInt16(data.Scan0 + (15 * 6));
        bitmap.UnlockBits(data);
        Assert.Equal(4999, corner);
    }

    [Fact]
    public void ExactArgbDrawingLeavesUntouchedPixelsAsTheyWere()
    {
        using Bitmap bitmap = new(16, 16);
        bitmap.SetPixel(15, 0, Color.FromArgb(1, 200, 100, 50));
        bitmap.SetPixel(0, 15, Color.FromArgb(0, 255, 255, 255));
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawLine(Pens.Red, 0, 0, 15, 15);
        }

        Assert.Equal(Color.FromArgb(1, 200, 100, 50).ToArgb(), bitmap.GetPixel(15, 0).ToArgb());
        Assert.Equal(Color.FromArgb(0, 255, 255, 255).ToArgb(), bitmap.GetPixel(0, 15).ToArgb());
    }

    [Fact]
    public void AFontCollectionFromMemoryHasEveryFace()
    {
        byte[] data = Collection(TestFiles.Font("DejaVuSans.ttf"), TestFiles.Font("Roboto-Regular.ttf"));
        GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            using PrivateFontCollection fonts = new();
            fonts.AddMemoryFont(pin.AddrOfPinnedObject(), data.Length);
            Assert.Equal(["DejaVu Sans", "Roboto"], fonts.Families.Select(f => f.Name).Order());
        }
        finally
        {
            pin.Free();
        }
    }

    // A TrueType collection of whole fonts: the header, then each font with its table offsets moved to where it stands.
    private static byte[] Collection(params string[] files)
    {
        byte[][] fonts = [.. files.Select(File.ReadAllBytes)];
        int header = 12 + (4 * fonts.Length);
        List<byte> all = [.. "ttcf"u8, 0, 1, 0, 0, 0, 0, 0, (byte)fonts.Length];
        int at = header;
        foreach (byte[] font in fonts)
        {
            all.AddRange([(byte)(at >> 24), (byte)(at >> 16), (byte)(at >> 8), (byte)at]);
            at += (font.Length + 3) & ~3;
        }

        foreach (byte[] font in fonts)
        {
            int start = all.Count;
            byte[] moved = (byte[])font.Clone();
            int tables = (moved[4] << 8) | moved[5];
            for (int t = 0; t < tables; t++)
            {
                Span<byte> offset = moved.AsSpan(12 + (16 * t) + 8, 4);
                uint value = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(offset) + (uint)start;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(offset, value);
            }

            all.AddRange(moved);
            all.AddRange(new byte[((font.Length + 3) & ~3) - font.Length]);
        }

        return [.. all];
    }

    [Theory]
    [InlineData(false, StringAlignment.Near, 0)]
    [InlineData(false, StringAlignment.Center, 1)]
    [InlineData(false, StringAlignment.Far, 2)]
    [InlineData(true, StringAlignment.Near, 2)]
    [InlineData(true, StringAlignment.Center, 1)]
    [InlineData(true, StringAlignment.Far, 0)]
    public void VerticalLinesRunAsGdiPlusSetsThemOut(bool rightToLeft, StringAlignment lineAlignment, int third)
    {
        // A wide first line and a narrow second one in a box 150 wide: which side each is on, and where the block stands.
        using Font font = DejaVu(20);
        using Bitmap bitmap = White(170, 160);
        using Graphics g = Graphics.FromImage(bitmap);
        RectangleF box = new(10, 20, 150, 120);
        using StringFormat format = new(StringFormatFlags.DirectionVertical | (rightToLeft ? StringFormatFlags.DirectionRightToLeft : 0))
        {
            LineAlignment = lineAlignment,
        };
        g.DrawString("MMMM\n.", font, Brushes.Black, box, format);
        Rectangle all = Ink(bitmap);
        Assert.Equal(third, (int)((all.Left + (all.Width / 2f) - box.Left) / (box.Width / 3)));

        // Alignment along the line is from the top whatever the direction.
        Assert.InRange(all.Top, 20, 30);
        format.SetMeasurableCharacterRanges([new CharacterRange(0, 4), new CharacterRange(5, 1)]);
        Region[] regions = g.MeasureCharacterRanges("MMMM\n.", font, box, format);
        float first = regions[0].GetBounds(g).X, second = regions[1].GetBounds(g).X;
        Assert.True(rightToLeft ? first > second : first < second, $"{first} {second}");
    }

    [Fact]
    public void ABottomUpBitmapGivesACopyAsARaster() => WithBottomUp(bitmap =>
    {
        Raster<Bgra8> raster = Assert.IsType<Raster<Bgra8>>(bitmap.AsRaster());
        Assert.Equal(new Bgra8(0, 0, 255, 255), raster.Row(0)[0]);
        Assert.Equal(new Bgra8(255, 0, 0, 255), raster.Row(3)[0]);
        raster.Row(0)[0] = new Bgra8(0, 255, 0, 255);
        Assert.Equal(Color.Red.ToArgb(), bitmap.GetPixel(0, 0).ToArgb());
    });

    [Fact]
    public void ABottomUpBitmapHasNoCanvas() => WithBottomUp(bitmap =>
    {
        using Graphics g = Graphics.FromImage(bitmap);
        Assert.Throws<InvalidOperationException>(() => g.Canvas);
    });

    [Fact]
    public void ABottomUpBitmapDrawsAsAnImage() => WithBottomUp(bitmap =>
    {
        using Bitmap target = White(4, 4);
        using (Graphics g = Graphics.FromImage(target))
        {
            g.DrawImageUnscaled(bitmap, 0, 0);
        }

        Assert.Equal(Color.Red.ToArgb(), target.GetPixel(1, 0).ToArgb());
        Assert.Equal(Color.Blue.ToArgb(), target.GetPixel(1, 3).ToArgb());
    });

    [Fact]
    public void RowsTooFarApartForOneViewHaveNoCanvas()
    {
        nint memory = Marshal.AllocHGlobal(16);
        try
        {
            // Only the bitmap's description is read, so no memory lies behind the far rows.
            using Bitmap bitmap = new(1, 3, 1 << 30, PixelFormat.Format32bppArgb, memory);
            using Graphics g = Graphics.FromImage(bitmap);
            Assert.Throws<InvalidOperationException>(() => g.Canvas);
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    [Theory]
    [InlineData(96, 96, GraphicsUnit.Display, 40, 20)]
    [InlineData(200, 100, GraphicsUnit.Display, 40, 20)]
    [InlineData(96, 96, GraphicsUnit.Point, 53, 27)]
    public void AnImageWithAnEffectIsAsManyPageUnitsAsItHasPixels(float dpiX, float dpiY, GraphicsUnit unit, int width, int height)
    {
        using Bitmap source = White(40, 20);
        source.SetResolution(300, 150);
        foreach (bool whole in new[] { true, false })
        {
            using Bitmap target = new(200, 200);
            target.SetResolution(dpiX, dpiY);
            using (Graphics g = Graphics.FromImage(target))
            {
                g.PageUnit = unit;
                if (whole)
                {
                    g.DrawImage(source, new InvertEffect());
                }
                else
                {
                    g.DrawImage(source, new InvertEffect(), default, null);
                }
            }

            Assert.InRange(target.GetPixel(width - 2, height - 2).A, 128, 255);
            Assert.Equal(0, target.GetPixel(width + 1, 1).A);
            Assert.Equal(0, target.GetPixel(1, height + 1).A);
        }
    }

    [Fact]
    public void AnImageWithAnEffectTakesItsSourceUnitFromItsOwnResolution()
    {
        using Bitmap source = White(40, 20);
        using (Graphics g = Graphics.FromImage(source))
        {
            g.FillRectangle(Brushes.Black, 15, 0, 25, 20);
        }

        source.SetResolution(300, 300);
        using Bitmap target = new(200, 200);
        using (Graphics g = Graphics.FromImage(target))
        {
            using Matrix scale = new(1000, 0, 0, 1000, 0, 0);
            g.DrawImage(source, new InvertEffect(), new RectangleF(0, 0, 0.1f, 0.05f), scale, GraphicsUnit.Inch);
        }

        // A tenth of an inch is 30 pixels of this image: half white and half black, inverted.
        Assert.Equal(Color.Black.ToArgb(), target.GetPixel(10, 10).ToArgb());
        Assert.Equal(Color.White.ToArgb(), target.GetPixel(90, 10).ToArgb());
    }

    // A 4 by 4 bitmap over bottom-up memory: red in the top row, blue below.
    private static void WithBottomUp(Action<Bitmap> test)
    {
        int[] pixels = new int[16];
        Array.Fill(pixels, Color.Blue.ToArgb());
        Array.Fill(pixels, Color.Red.ToArgb(), 12, 4);
        GCHandle pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using Bitmap bitmap = new(4, 4, -16, PixelFormat.Format32bppArgb, pin.AddrOfPinnedObject() + 48);
            test(bitmap);
        }
        finally
        {
            pin.Free();
        }
    }

    [Fact]
    public void ARepeatingPathGradientsTileIsReclaimedByTheGarbageCollector()
    {
        // The tile is in managed memory, which nothing has to release: each fill's allocation counts it.
        using Bitmap bitmap = new(1100, 1100);
        using Graphics g = Graphics.FromImage(bitmap);
        using PathGradientBrush brush = new([new PointF(0, 0), new PointF(1000, 0), new PointF(1000, 1000), new PointF(0, 1000)], WrapMode.Tile);
        g.FillRectangle(brush, 0, 0, 1100, 1100);
        long before = GC.GetAllocatedBytesForCurrentThread();
        g.FillRectangle(brush, 0, 0, 1100, 1100);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 1000 * 1000 * 4, long.MaxValue);
    }

    [Fact]
    public void ACopyOfATransparentColorClearsTheColorUnderNoAlpha()
    {
        using Bitmap bitmap = new(4, 1, PixelFormat.Format32bppArgb);
        for (int x = 0; x < 4; x++)
        {
            bitmap.SetPixel(x, 0, Color.FromArgb(0, 255, 0, 0));
        }

        using Graphics g = Graphics.FromImage(bitmap);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.FillRectangle(Brushes.Transparent, 0, 0, 2, 1);
        Assert.Equal(0, bitmap.GetPixel(0, 0).ToArgb());
        Assert.Equal(0, bitmap.GetPixel(1, 0).ToArgb());
        Assert.Equal(Color.FromArgb(0, 255, 0, 0).ToArgb(), bitmap.GetPixel(3, 0).ToArgb());
    }
}
