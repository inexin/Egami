using System.ComponentModel;

using Egami.SystemDrawing.Drawing2D;
using Egami.SystemDrawing.Interop;
using Egami.SystemDrawing.Text;

namespace Egami.SystemDrawing.Tests;

/// <summary>
/// Font families, fonts, string formats, MeasureString, MeasureCharacterRanges, DrawString and AddString. The rules are GDI+'s as
/// measured on Windows (egami-compare, sysdrawing TextProbes); most tests use DejaVu Sans from tests/fonts so they hold on every
/// machine, and the Arial tests, which compare with GDI+'s own numbers, run where Arial is installed.
/// </summary>
public class TextTests
{
    private const string Sample = "The quick brown fox jumps over the lazy dog";

    private static readonly Lazy<PrivateFontCollection> s_fonts = new(() =>
    {
        PrivateFontCollection fonts = new();
        fonts.AddFontFile(TestFiles.Font("DejaVuSans.ttf"));
        return fonts;
    });

    private static FontFamily DejaVu => new("DejaVu Sans", s_fonts.Value);

    private static Font DejaVu12 => new(DejaVu, 12);

    private static Graphics NewGraphics(out Bitmap bitmap, int width = 10, int height = 10)
    {
        bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        return Graphics.FromImage(bitmap);
    }

    private static bool HasArial => FontFamily.Families.Any(f => f.Name == "Arial");

    [Fact]
    public void FamilyMetricsComeFromTheFace()
    {
        FontFamily family = DejaVu;
        Assert.Equal("DejaVu Sans", family.Name);
        Assert.Equal("DejaVu Sans", family.GetName(0));
        Assert.Equal((2048, 1901, 483, 2384), (family.GetEmHeight(FontStyle.Regular), family.GetCellAscent(FontStyle.Regular), family.GetCellDescent(FontStyle.Regular), family.GetLineSpacing(FontStyle.Regular)));
        Assert.True(family.IsStyleAvailable(FontStyle.Bold));
        Assert.Equal("[FontFamily: Name=DejaVu Sans]", family.ToString());
        Assert.Equal(family, new FontFamily("dejavu sans", s_fonts.Value));
        Assert.Contains(s_fonts.Value.Families, f => f.Name == "DejaVu Sans");
        Assert.Throws<ArgumentException>(() => new FontFamily("No Such Font Family", s_fonts.Value));
    }

    [Fact]
    public void FontSizesAndHeightsConvertAt96Dpi()
    {
        using Font points = DejaVu12;
        Assert.Equal(2384f / 2048 * 16, points.GetHeight(), 4);
        Assert.Equal(2384f / 2048 * 20, points.GetHeight(120), 4);
        Assert.Equal(19, points.Height);
        using Font pixels = new(DejaVu, 16, GraphicsUnit.Pixel);
        Assert.Equal(12, pixels.SizeInPoints, 4);
        Assert.Equal(points.GetHeight(), pixels.GetHeight(120), 4);
        using Font inch = new(DejaVu, 0.25f, FontStyle.Regular, GraphicsUnit.Inch);
        Assert.Equal(18, inch.SizeInPoints, 4);
        using Graphics g = NewGraphics(out Bitmap b);
        using (b)
        {
            g.PageUnit = GraphicsUnit.Millimeter;
            Assert.Equal(points.GetHeight() * 25.4f / 96, points.GetHeight(g), 3);
        }
    }

    [Fact]
    public void FontStylesNamesAndEqualityAreGdiPlus()
    {
        using Font font = new(DejaVu, 10, FontStyle.Bold | FontStyle.Underline | FontStyle.Strikeout);
        Assert.True(font.Bold && font.Underline && font.Strikeout && !font.Italic);
        Assert.Equal((byte)1, font.GdiCharSet);
        Assert.False(font.IsSystemFont);
        Assert.Equal("[Font: Name=DejaVu Sans, Size=10, Units=3, GdiCharSet=1, GdiVerticalFont=False]", font.ToString());
        Assert.Equal(font, new Font(DejaVu, 10, FontStyle.Bold | FontStyle.Underline | FontStyle.Strikeout));
        Assert.Equal(font, font.Clone());
        using Font italic = new(font, FontStyle.Italic);
        Assert.Equal((FontStyle.Italic, 10f), (italic.Style, italic.Size));
        Assert.Throws<ArgumentException>(() => new Font(DejaVu, 0));
        Assert.Throws<ArgumentException>(() => new Font(DejaVu, 10, FontStyle.Regular, GraphicsUnit.Display));
    }

    [Fact]
    public void MissingFamilyFallsBackAndKeepsTheName()
    {
        Assert.SkipWhen(FontFamily.Families.Length == 0, "No fonts are installed.");
        using Font font = new("No Such Font Family", 10);
        Assert.Equal("No Such Font Family", font.OriginalFontName);
        Assert.Equal(FontFamily.GenericSansSerif.Name, font.Name);  // the family actually used, as in System.Drawing
        Assert.NotEqual("No Such Font Family", font.Name);
    }

    [Fact]
    public void RegisteredSubstitutesStandInUnderTheRequestedName()
    {
        // API review R4: no stand-ins unless the application registers a finder (Egami.Fonts.Substitutes' SubstituteFonts.Find).
        Assert.Throws<ArgumentException>(() => new FontFamily("Imaginary Sans"));
        Egami.Fonts.Typeface dejaVu = DejaVu.Faces.Faces[0];
        SystemDrawingOptions.FontSubstitutes = (name, style) => name == "Imaginary Sans" ? dejaVu : null;
        try
        {
            using FontFamily family = new("Imaginary Sans");
            Assert.Equal("Imaginary Sans", family.Name);
            Assert.Equal(1901, family.GetCellAscent(FontStyle.Regular));
            using Font font = new("Imaginary Sans", 10);
            Assert.Equal(("Imaginary Sans", "Imaginary Sans"), (font.Name, font.OriginalFontName));
            Assert.Throws<ArgumentException>(() => new FontFamily("No Such Font Family"));
        }
        finally
        {
            SystemDrawingOptions.FontSubstitutes = null;
        }
    }

    [Fact]
    public void LogFontRoundTrips()
    {
        using Font font = new(DejaVu, 12, FontStyle.Bold | FontStyle.Italic);
        font.ToLogFont(out LOGFONT lf);
        Assert.Equal(-16, lf.lfHeight);
        Assert.Equal(700, lf.lfWeight);
        Assert.Equal((byte)1, lf.lfItalic);
        Assert.Equal("DejaVu Sans", new string(lf.lfFaceName).Split('\0')[0]);
        object boxed = new LOGFONT();
        font.ToLogFont(boxed);
        Assert.Equal(-16, ((LOGFONT)boxed).lfHeight);
        Assert.Throws<PlatformNotSupportedException>(() =>
        {
#pragma warning disable EGSD0001
            return font.ToHfont();
#pragma warning restore EGSD0001
        });
    }

    [Fact]
    public void StringFormatsAreGdiPlus()
    {
        StringFormat d = new();
        Assert.Equal((0, StringAlignment.Near, StringTrimming.Character, HotkeyPrefix.None), ((int)d.FormatFlags, d.Alignment, d.Trimming, d.HotkeyPrefix));
        StringFormat t = StringFormat.GenericTypographic;
        Assert.Equal(StringFormatFlags.FitBlackBox | StringFormatFlags.LineLimit | StringFormatFlags.NoClip, t.FormatFlags);
        Assert.Equal(StringTrimming.None, t.Trimming);
        Assert.Same(StringFormat.GenericDefault, StringFormat.GenericDefault);
        d.SetTabStops(10, [20, 30]);
        Assert.Equal([20f, 30f], d.GetTabStops(out float first));
        Assert.Equal(10, first);
        Assert.Throws<ArgumentException>(() => d.SetTabStops(-1, [5]));
        Assert.Throws<InvalidEnumArgumentException>(() => d.Alignment = (StringAlignment)7);
        Assert.Throws<OverflowException>(() => d.SetMeasurableCharacterRanges([.. Enumerable.Range(0, 40).Select(i => new CharacterRange(i, 1))]));
        StringFormat copy = new(StringFormatFlags.NoWrap | StringFormatFlags.LineLimit, 1033);
        Assert.Equal("[StringFormat, FormatFlags=NoWrap, LineLimit]", copy.ToString());
        Assert.Equal(copy.FormatFlags, ((StringFormat)copy.Clone()).FormatFlags);
    }

    [Fact]
    public void MeasureStringPadsAndWidens()
    {
        using Graphics g = NewGraphics(out Bitmap b);
        using (b)
        {
            using Font font = DejaVu12;
            float em = 16, cell = (1901f + 483) / 2048 * em, line = 2384f / 2048 * em;
            Assert.Equal(SizeF.Empty, g.MeasureString("", font));
            SizeF space = g.MeasureString(" ", font);
            Assert.Equal(em / 3, space.Width, 3);
            Assert.Equal(cell + (em / 8), space.Height, 3);
            SizeF typographic = g.MeasureString(Sample, font, PointF.Empty, StringFormat.GenericTypographic);
            float design = font.ToEgamiFont() with { Kerning = false } is var f ? f.MeasureText(Sample).Advance : 0;
            Assert.Equal(design, typographic.Width, 2);
            Assert.Equal(cell, typographic.Height, 3);
            Assert.Equal((design * 1.03f) + (em / 3), g.MeasureString(Sample, font).Width, 2);
            Assert.Equal((3 * line) + (em / 8), g.MeasureString("one\ntwo\r\nthree", font).Height, 3);
            SizeF wrapped = g.MeasureString(Sample, font, 120);
            Assert.True(wrapped.Width <= 120);
            Assert.Equal(0, ((wrapped.Height - (em / 8)) / line) % 1, 3);
            Assert.True(wrapped.Height > 3 * line);
            SizeF fitted = g.MeasureString(Sample, font, new SizeF(150, 40), StringFormat.GenericDefault, out int chars, out int lines);
            Assert.Equal(2, lines);
            Assert.Equal((2 * line) + (em / 8), fitted.Height, 3);
            Assert.InRange(chars, 20, 42);
            StringFormat trailing = new(StringFormatFlags.MeasureTrailingSpaces);
            Assert.True(g.MeasureString("ab   ", font, PointF.Empty, trailing).Width > g.MeasureString("ab   ", font).Width);
            g.PageUnit = GraphicsUnit.Millimeter;
            Assert.Equal(typographic.Width * 25.4f / 96, g.MeasureString(Sample, font, PointF.Empty, StringFormat.GenericTypographic).Width, 2);
        }
    }

    [Fact]
    public void MeasuringAgainGivesTheSameSizesForEachFontAndStyle()
    {
        // Shaped runs and face matches are kept between calls; a repeat must not take another size's or style's.
        using Graphics g = NewGraphics(out Bitmap b);
        using (b)
        {
            using Font small = DejaVu12;
            using Font large = new(DejaVu, 24);
            using Font bold = new(DejaVu, 12, FontStyle.Bold);
            SizeF first = g.MeasureString(Sample, small);
            SizeF twice = g.MeasureString(Sample, large);
            SizeF heavy = g.MeasureString(Sample, bold);
            Assert.Equal(2 * first.Width, twice.Width, 2);
            Assert.Equal(first, g.MeasureString(Sample, small));
            Assert.Equal(twice, g.MeasureString(Sample, large));
            Assert.Equal(heavy, g.MeasureString(Sample, bold));

            // A hotkey prefix measures the text without its ampersand, cached or not.
            StringFormat hotkey = new() { HotkeyPrefix = HotkeyPrefix.Show };
            Assert.Equal(g.MeasureString("Open", small), g.MeasureString("&Open", small, PointF.Empty, hotkey));
        }
    }

    [Fact]
    public void MeasureCharacterRangesCoversOnlyTheRangeInAMixedDirectionLine()
    {
        using Graphics g = NewGraphics(out Bitmap b);
        using (b)
        {
            using Font font = DejaVu12;
            StringFormat ranges = new();
            ranges.SetMeasurableCharacterRanges([new CharacterRange(0, 4), new CharacterRange(4, 1), new CharacterRange(5, 1)]);
            Region[] regions = g.MeasureCharacterRanges("ab \u05D0\u05D1\u05D2", font, new RectangleF(10, 5, 400, 60), ranges);
            RectangleF range = regions[0].GetBounds(g);
            foreach (Region outside in regions[1..])
            {
                RectangleF letter = outside.GetBounds(g);
                Assert.True(letter.Width > 2);
                Assert.False(regions[0].IsVisible(letter.X + (letter.Width / 2), letter.Y + (letter.Height / 2), g), $"{range} covers {letter}");
            }
        }
    }

    [Fact]
    public void MeasureCharacterRangesGivesWholePixels()
    {
        using Graphics g = NewGraphics(out Bitmap b);
        using (b)
        {
            using Font font = DejaVu12;
            StringFormat ranges = new();
            ranges.SetMeasurableCharacterRanges([new CharacterRange(0, 3), new CharacterRange(4, 5)]);
            Region[] regions = g.MeasureCharacterRanges(Sample, font, new RectangleF(10, 5, 400, 60), ranges);
            Assert.Equal(2, regions.Length);
            RectangleF the = regions[0].GetBounds(g), quick = regions[1].GetBounds(g);
            Assert.Equal(13, the.X);
            Assert.Equal(5, the.Y);
            Assert.Equal(MathF.Round(the.Width), the.Width);
            Assert.True(quick.X > the.Right);
            Assert.Empty(g.MeasureCharacterRanges(Sample, font, new RectangleF(0, 0, 100, 100), new StringFormat()));
        }
    }

    [Fact]
    public void DrawStringInksWhereItIsLaidOut()
    {
        using Graphics g = NewGraphics(out Bitmap b, 200, 60);
        using (b)
        {
            g.Clear(Color.White);
            using Font font = DejaVu12;
            g.DrawString("Hello", font, Brushes.Black, 10, 10);
            (int x0, int y0, int x1, int y1) = Ink(b);
            Assert.InRange(x0, 11, 15);
            Assert.InRange(y0, 11, 16);
            Assert.InRange(y1, 22, 27);
            float width = g.MeasureString("Hello", font).Width;
            Assert.InRange(x1, 10 + (int)(width * 0.7f), 10 + (int)width);

            // Clipped to the layout rectangle unless NoClip.
            g.Clear(Color.White);
            g.DrawString("Hello", font, Brushes.Black, new RectangleF(10, 10, 20, 8));
            Assert.True(Ink(b).Y1 < 18 && Ink(b).X1 < 30);
            g.Clear(Color.White);
            g.DrawString("Hello", font, Brushes.Black, new RectangleF(10, 10, 20, 8), new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap) { Trimming = StringTrimming.None });
            Assert.True(Ink(b).Y1 > 18 && Ink(b).X1 > 30);
            g.Clear(Color.White);
            g.DrawString("", font, Brushes.Black, 10, 10);
            Assert.Equal(-1, Ink(b).X0);
        }
    }

    [Fact]
    public void AlignmentAndHotkeysMoveTheInk()
    {
        using Graphics g = NewGraphics(out Bitmap b, 200, 60);
        using (b)
        {
            using Font font = DejaVu12;
            g.Clear(Color.White);
            g.DrawString("abc", font, Brushes.Black, new RectangleF(0, 0, 200, 60), new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Far });
            (int x0, int y0, int x1, int y1) = Ink(b);
            Assert.InRange(x1, 185, 199);
            Assert.InRange(y1, 40, 59);
            g.Clear(Color.White);
            g.DrawString("&File", font, Brushes.Black, 0, 0, new StringFormat { HotkeyPrefix = HotkeyPrefix.Hide });
            int hidden = Ink(b).X1;
            g.Clear(Color.White);
            g.DrawString("&File", font, Brushes.Black, 0, 0);
            Assert.True(Ink(b).X1 > hidden);
        }
    }

    [Fact]
    public void ClearTypeBlendsPerChannelAndAntiAliasInGray()
    {
        using Graphics g = NewGraphics(out Bitmap b, 120, 30);
        using (b)
        {
            using Font font = DejaVu12;
            g.Clear(Color.White);
            g.DrawString("Clear type", font, Brushes.Black, 2, 2);  // SystemDefault: ClearType, as on Windows
            Assert.True(Fringes(b) > 10);
            g.Clear(Color.White);
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.DrawString("Clear type", font, Brushes.Black, 2, 2);
            Assert.Equal(0, Fringes(b));
            Assert.NotEqual(-1, Ink(b).X0);
        }

        static int Fringes(Bitmap b)
        {
            int n = 0;
            for (int y = 0; y < b.Height; y++)
            {
                for (int x = 0; x < b.Width; x++)
                {
                    Color c = b.GetPixel(x, y);
                    n += Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) > 30 ? 1 : 0;
                }
            }

            return n;
        }
    }

    [Fact]
    public void ALeadingTabMovesTheTextToTheTabStop()
    {
        using Graphics g = NewGraphics(out Bitmap b, 200, 60);
        using (b)
        {
            using Font font = DejaVu12;
            StringFormat format = new();
            format.SetTabStops(0, [50]);

            // Review finding: a tab first on a line was measured but not drawn, so the text started at the line's left.
            foreach (string text in new[] { "\tabc", "x\n\tabc" })
            {
                format.SetMeasurableCharacterRanges([new CharacterRange(text.IndexOf('a'), 1)]);
                RectangleF a = g.MeasureCharacterRanges(text, font, new RectangleF(0, 0, 200, 60), format)[0].GetBounds(g);
                Assert.InRange(a.X, 50 + (16f / 6) - 1, 50 + (16f / 6) + 1);
                g.Clear(Color.White);
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.DrawString(text, font, Brushes.Black, new RectangleF(0, 0, 200, 60), format);
                int left = int.MaxValue;
                for (int y = text.Length > 4 ? 20 : 0; y < 60; y++)
                {
                    for (int x = 0; x < 200; x++)
                    {
                        if (b.GetPixel(x, y).R < 128)
                        {
                            left = Math.Min(left, x);
                        }
                    }
                }

                Assert.InRange(left, 50, 56);
                using GraphicsPath path = new();
                path.AddString(text, DejaVu, 0, 16, new RectangleF(0, 0, 200, 60), format);
                Assert.InRange(path.GetBounds().X, text.Length > 4 ? 0 : 50, 56);
            }
        }
    }

    [Theory]
    [InlineData(StringTrimming.EllipsisCharacter, false)]
    [InlineData(StringTrimming.EllipsisWord, false)]
    [InlineData(StringTrimming.EllipsisPath, false)]
    [InlineData(StringTrimming.EllipsisCharacter, true)]
    [InlineData(StringTrimming.EllipsisWord, true)]
    [InlineData(StringTrimming.EllipsisPath, true)]
    public void EllipsisTrimsDrawMeasureAndPlaceTheEllipsis(StringTrimming trimming, bool tabs)
    {
        // Review finding: the tab fix sliced the text with the ellipsis' character index (-1) and threw.
        using Graphics g = NewGraphics(out Bitmap b, 200, 40);
        using (b)
        {
            using Font font = DejaVu12;
            string text = tabs ? "one\ttwo three four five six seven eight nine ten" : "one two three four five six seven eight nine ten";
            StringFormat format = new(StringFormatFlags.NoWrap) { Trimming = trimming };
            format.SetTabStops(0, [60]);
            format.SetMeasurableCharacterRanges([new CharacterRange(0, 3)]);
            RectangleF box = new(0, 0, 120, 30);
            SizeF size = g.MeasureString(text, font, box.Size, format, out int chars, out _);
            Assert.InRange(size.Width, 1, 120);
            Assert.InRange(chars, trimming == StringTrimming.EllipsisPath ? text.Length : 1, trimming == StringTrimming.EllipsisPath ? text.Length : text.Length - 1);
            Assert.Single(g.MeasureCharacterRanges(text, font, box, format));
            g.Clear(Color.White);
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.DrawString(text, font, Brushes.Black, box, format);
            int right = -1;
            for (int y = 0; y < 30; y++)
            {
                for (int x = 0; x < 200; x++)
                {
                    if (b.GetPixel(x, y).R < 160)
                    {
                        right = Math.Max(right, x);
                    }
                }
            }

            // The ellipsis ends the line inside the box.
            Assert.InRange(right, 60, 120);
        }
    }

    [Fact]
    public void FontCollectionsRefuseFilesThatAreNotFonts()
    {
        // Review finding: Egami.Fonts' own exceptions escaped instead of the ExternalException System.Drawing documents.
        using PrivateFontCollection fonts = new();
        string text = System.IO.Path.GetTempFileName();
        try
        {
            File.WriteAllText(text, "not a font");
            Assert.Throws<System.Runtime.InteropServices.ExternalException>(() => fonts.AddFontFile(text));
        }
        finally
        {
            File.Delete(text);
        }

        byte[] random = new byte[512];
        new Random(5).NextBytes(random);
        IntPtr memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(random.Length);
        try
        {
            System.Runtime.InteropServices.Marshal.Copy(random, 0, memory, random.Length);
            Assert.Throws<System.Runtime.InteropServices.ExternalException>(() => fonts.AddMemoryFont(memory, random.Length));
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(memory);
        }
    }

    [Fact]
    public void AddStringAddsClosedFigures()
    {
        using GraphicsPath path = new();
        path.AddString("Hi", DejaVu, (int)FontStyle.Regular, 28, new PointF(5, 5), StringFormat.GenericDefault);
        Assert.True(path.PointCount > 10);
        RectangleF bounds = path.GetBounds();
        Assert.InRange(bounds.X, 5 + (28f / 6), 5 + (28f / 6) + 5);
        Assert.InRange(bounds.Bottom, 5 + 25, 5 + 28);
        byte[] types = path.PathTypes;
        Assert.Equal((byte)PathPointType.Start, types[0]);
        Assert.NotEqual(0, types[^1] & (byte)PathPointType.CloseSubpath);
    }

    [Fact]
    public void SystemFontsAndConverterAreGdiPlus()
    {
        Assert.SkipWhen(FontFamily.Families.Length == 0, "No fonts are installed.");
        Font menu = SystemFonts.MenuFont;
        Assert.True(menu.IsSystemFont);
        Assert.Equal("MenuFont", menu.SystemFontName);
        Assert.Equal(9, menu.Size);
        Assert.Equal((8.25f, (byte)0), (SystemFonts.DefaultFont.Size, SystemFonts.DefaultFont.GdiCharSet));
        Assert.Null(SystemFonts.GetFontByName("NoSuchFont"));
        FontConverter converter = new();
        using Font font = DejaVu12;
        string text = converter.ConvertToInvariantString(font)!;
        Assert.Equal("DejaVu Sans, 12pt", text);
        Font back = (Font)converter.ConvertFromInvariantString("Arial, 10pt, style=Bold, Italic")!;
        Assert.Equal((10f, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Point), (back.Size, back.Style, back.Unit));
    }

    [Fact]
    public void ArialMeasuresAsGdiPlus()
    {
        Assert.SkipUnless(HasArial, "Arial is not installed.");
        using FontFamily arialFamily = new("Arial");
        Assert.Equal((2048, 1854, 434, 2355), (arialFamily.GetEmHeight(FontStyle.Regular), arialFamily.GetCellAscent(FontStyle.Regular), arialFamily.GetCellDescent(FontStyle.Regular), arialFamily.GetLineSpacing(FontStyle.Regular)));
        using Graphics g = NewGraphics(out Bitmap b);
        using (b)
        {
            using Font arial = new("Arial", 12);
            Assert.Equal(18.398436f, arial.GetHeight(), 4);

            // GDI+'s numbers, from the TextProbes references.
            SizeF sample = g.MeasureString(Sample, arial);
            Assert.Equal(331.41922, sample.Width, 0.05);
            Assert.Equal(19.874996, sample.Height, 3);
            Assert.Equal(316.60153, g.MeasureString(Sample, arial, PointF.Empty, StringFormat.GenericTypographic).Width, 0.01);
            Assert.Equal(75.59374, g.MeasureString(Sample, arial, 120).Height, 3);
            g.MeasureString(Sample, arial, new SizeF(150, 40), StringFormat.GenericDefault, out int chars, out int lines);
            Assert.Equal((36, 2), (chars, lines));
            StringFormat ranges = new();
            ranges.SetMeasurableCharacterRanges([new CharacterRange(0, 3), new CharacterRange(4, 5), new CharacterRange(16, 7)]);
            Region[] regions = g.MeasureCharacterRanges(Sample, arial, new RectangleF(10, 5, 400, 60), ranges);
            AssertRange(new RectangleF(13, 5, 28, 18), regions[0].GetBounds(g), 1);
            AssertRange(new RectangleF(45, 5, 39, 18), regions[1].GetBounds(g), 1);
            AssertRange(new RectangleF(137, 5, 52, 18), regions[2].GetBounds(g), 4);
        }

        // Ranges are measured by hinted whole-pixel advances, which come from the font file's hdmx table and hinting program.
        // The references are Windows's Arial; macOS ships another Arial build whose hinted widths differ by a pixel in places,
        // so elsewhere an edge may land off by a pixel per differing glyph before it. The third range starts 16 characters in,
        // and the macOS runners put it 3 pixels left (134 against 137), so it gets a wider allowance there.
        static void AssertRange(RectangleF expected, RectangleF actual, float tolerance)
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(expected, actual);
                return;
            }

            Assert.Equal(expected.Left, actual.Left, tolerance);
            Assert.Equal(expected.Top, actual.Top, 1f);
            Assert.Equal(expected.Right, actual.Right, tolerance);
            Assert.Equal(expected.Bottom, actual.Bottom, 1f);
        }
    }

    [Theory]
    [InlineData(StringTrimming.None, 25, 5, 43, 3)]
    [InlineData(StringTrimming.Character, 6, 1, 36, 2)]
    [InlineData(StringTrimming.Word, 4, 1, 35, 2)]
    [InlineData(StringTrimming.EllipsisCharacter, 4, 1, 33, 2)]
    [InlineData(StringTrimming.EllipsisWord, 4, 1, 31, 2)]
    [InlineData(StringTrimming.EllipsisPath, 25, 1, 43, 2)]
    public void CharactersFittedCountsAsGdiPlusForEachTrimming(StringTrimming trimming, int chars1, int lines1, int chars2, int lines2)
    {
        // GDI+'s numbers (TextProbes.Measure, Fitted.*): kept characters, all of them for a path ellipsis, every line for no
        // trimming, and the size never past the box.
        Assert.SkipUnless(HasArial, "Arial is not installed.");
        using Graphics g = NewGraphics(out Bitmap b);
        using (b)
        {
            using Font arial = new("Arial", 12);
            using StringFormat cut = new() { Trimming = trimming };
            SizeF one = g.MeasureString("The quick brown fox jumps", arial, new SizeF(60, 20), cut, out int c1, out int l1);
            g.MeasureString(Sample, arial, new SizeF(150, 40), cut, out int c2, out int l2);
            Assert.Equal((chars1, lines1, chars2, lines2), (c1, l1, c2, l2));
            Assert.Equal(20, one.Height, 3);
        }
    }

    /// <summary>The box of the pixels darker than mid-gray, or -1s when there are none.</summary>
    private static (int X0, int Y0, int X1, int Y1) Ink(Bitmap b)
    {
        int x0 = -1, y0 = -1, x1 = -1, y1 = -1;
        for (int y = 0; y < b.Height; y++)
        {
            for (int x = 0; x < b.Width; x++)
            {
                if (b.GetPixel(x, y).R < 128)
                {
                    x0 = x0 < 0 ? x : Math.Min(x0, x);
                    y0 = y0 < 0 ? y : y0;
                    x1 = Math.Max(x1, x);
                    y1 = y;
                }
            }
        }

        return (x0, y0, x1, y1);
    }

    // The left edge of each character of a string laid out in a 400 wide box, the typographic format.
    private static float[] Lefts(string text, StringFormatFlags flags, float width = 400, StringTrimming trimming = StringTrimming.None)
    {
        using Graphics g = NewGraphics(out Bitmap bitmap);
        using Bitmap b = bitmap;
        using Font font = new(DejaVu, 20, GraphicsUnit.Pixel);
        using StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= flags;
        format.Trimming = trimming;
        format.SetMeasurableCharacterRanges([.. Enumerable.Range(0, text.Length).Select(i => new CharacterRange(i, 1))]);
        Region[] regions = g.MeasureCharacterRanges(text, font, new RectangleF(0, 0, width, 40), format);
        return [.. regions.Select(r => r.GetBounds(g).X)];
    }

    // The order, left to right, in which the characters stand.
    private static string Visual(string text, StringFormatFlags flags = 0)
    {
        float[] lefts = Lefts(text, flags);
        return new string([.. Enumerable.Range(0, text.Length).OrderBy(i => lefts[i]).Select(i => text[i])]);
    }

    [Theory]
    [InlineData("\u05E9\u05DC\u05D5\u05DD", false, "\u05DD\u05D5\u05DC\u05E9")]
    [InlineData("\u05E9\u05DC\u05D5\u05DD", true, "\u05DD\u05D5\u05DC\u05E9")]
    [InlineData("\u0633\u0644\u0645", false, "\u0645\u0644\u0633")]
    [InlineData("ab \u05E9\u05DC cd", false, "ab \u05DC\u05E9 cd")]
    [InlineData("ab \u05E9\u05DC cd", true, "cd \u05DC\u05E9 ab")]
    [InlineData("\u05E9\u05DC ab.", false, "\u05DC\u05E9 ab.")]
    [InlineData("\u05E9\u05DC ab.", true, ".ab \u05DC\u05E9")]
    [InlineData("ab.", true, ".ab")]
    public void RightToLeftTextIsDrawnInItsVisualOrder(string text, bool rightToLeft, string visual)
    {
        // The orders GDI+ draws these in.
        Assert.Equal(visual, Visual(text, rightToLeft ? StringFormatFlags.DirectionRightToLeft : 0));
    }

    [Fact]
    public void ARightToLeftParagraphCountsItsTabStopsFromTheRight()
    {
        using Graphics g = NewGraphics(out Bitmap bitmap);
        using Bitmap b = bitmap;
        using Font font = new(DejaVu, 20, GraphicsUnit.Pixel);
        using StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.FormatFlags |= StringFormatFlags.DirectionRightToLeft;
        format.SetTabStops(0, [100f]);
        format.SetMeasurableCharacterRanges([new CharacterRange(0, 2), new CharacterRange(3, 2)]);
        Region[] regions = g.MeasureCharacterRanges("\u05D0\u05D1\tcd", font, new RectangleF(0, 0, 400, 40), format);
        Assert.InRange(regions[0].GetBounds(g).Right, 399, 401);
        Assert.InRange(regions[1].GetBounds(g).Right, 299, 301);
    }

    [Fact]
    public void ATrimmedRightToLeftLineHasItsEllipsisOnTheLeft()
    {
        const string Text = "\u05D0\u05D1\u05D2\u05D3\u05D4\u05D5\u05D6\u05D7";
        float[] lefts = Lefts(Text, StringFormatFlags.DirectionRightToLeft | StringFormatFlags.NoWrap, 60, StringTrimming.EllipsisCharacter);

        // The first letters are kept, the first rightmost, with room left of them for the ellipsis.
        Assert.True(lefts[0] > lefts[1], $"{lefts[0]} {lefts[1]}");
        Assert.InRange(lefts[0], 40, 60);
        Assert.True(lefts[1] > 10, $"{lefts[1]}");
    }

    [Fact]
    public void RightToLeftTextIsDrawnWithItsFirstLetterOnTheRight()
    {
        // Shin is much wider than vav: with shin first in the string, the wide letter is the right one.
        using Bitmap b = new(100, 40);
        using (Graphics g = Graphics.FromImage(b))
        using (Font font = new(DejaVu, 24, GraphicsUnit.Pixel))
        {
            g.Clear(Color.White);
            g.DrawString("\u05E9\u05D5", font, Brushes.Black, 5, 5);
        }

        List<int> widths = [];
        int run = 0;
        for (int x = 0; x < b.Width; x++)
        {
            if (Enumerable.Range(0, b.Height).Any(y => b.GetPixel(x, y).R < 128))
            {
                run++;
            }
            else if (run > 0)
            {
                widths.Add(run);
                run = 0;
            }
        }

        Assert.Equal(2, widths.Count);
        Assert.True(widths[1] > 2 * widths[0], string.Join(",", widths));
    }
}
