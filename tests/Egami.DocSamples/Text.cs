using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Shaping;
using Egami.Fonts.Substitutes;
using Egami.Fonts.TeX;
using Egami.Pixels;

using Path = Egami.Drawing.Path;

namespace Egami.DocSamples;

[Collection("Samples")]
public class Text
{
    private static string CffFile => System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "SourceSans3-Regular.otf");

    private static string FontFile => System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSans-Regular.ttf");

    private static string VariableFile => System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "RobotoFlex-subset.ttf");

    private static string EmojiFile => System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoColorEmoji-COLRv1-subset.ttf");

    private static string CjkFile => System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSansCJK-layout-subset.otf");

    private static string WebFile => System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSans-Regular.woff2");

    [Fact]
    public void LoadAFace()
    {
        #region load
        // One face from a file; a collection takes an index. The bytes are read once and every table is parsed when first needed.
        Typeface face = Typeface.FromFile(FontFile);
        Console.WriteLine($"{face.FamilyName} {face.SubfamilyName}, {face.GlyphCount} glyphs, {face.UnitsPerEm} units per em");

        // What a file holds, from its header alone.
        FontProbe probe = FontLoader.Probe(File.ReadAllBytes(FontFile));
        Console.WriteLine($"{probe.Kind}, {probe.FaceCount} face(s), {probe.Outlines} outlines");

        // Damaged fonts load leniently with diagnostics; Strict throws instead.
        var seen = new List<EgamiDiagnostic>();
        var options = new FontLoadOptions { Context = EgamiContext.Default with { Diagnostics = seen.Add } };
        Typeface lenient = Typeface.FromMemory(File.ReadAllBytes(FontFile), 0, options);
        #endregion

        Assert.Equal("Noto Sans", face.FamilyName);
        Assert.Equal(FontFileKind.Sfnt, probe.Kind);
        Assert.Empty(seen);
        Assert.Equal(face.GlyphCount, lenient.GlyphCount);
    }

    [Fact]
    public void WebFonts()
    {
        #region web
        // WOFF and WOFF2 files load like any font: they are unwrapped into an ordinary font in memory once.
        Typeface face = Typeface.FromFile(WebFile);
        FontFileKind container = face.Container;
        string? metadata = face.GetWoffMetadata();
        #endregion

        Assert.Equal(FontFileKind.Woff2, container);
        Assert.Equal("Noto Sans", face.FamilyName);
        Assert.Null(metadata);
    }

    [Fact]
    public void VariableFonts()
    {
        #region variable
        // A variable font's axes and named instances, and the face at any position on them.
        Typeface flex = Typeface.FromFile(VariableFile);
        foreach (VariationAxis axis in flex.VariationAxes)
        {
            Console.WriteLine($"{axis.Tag} {axis.Name}: {axis.Min} to {axis.Max}, default {axis.Default}");
        }

        Typeface semiBold = flex.WithVariations(FontVariation.Weight(600), FontVariation.Width(90));
        Typeface black = flex.WithNamedInstance(flex.NamedInstances.Count - 1);

        // The optical size follows the font size unless the face sets it (OpticalSizing.None turns that off).
        var caption = new Font(semiBold, 11);
        Typeface drawn = caption.EffectiveTypeface;

        // For a PDF, the subset is a static font at the face's position, which every viewer draws as it is.
        FontSubset subset = FontSubsetter.Subset(semiBold, caption.Shape("Static at 600").Glyphs.ToArray());
        #endregion

        Assert.True(flex.IsVariable);
        Assert.Contains(FontVariation.Weight(600), semiBold.Variations);
        Assert.Contains(FontVariation.OpticalSize(11), drawn.Variations);
        Assert.NotEqual(flex.PostScriptName, black.PostScriptName);
        Assert.False(subset.ToTypeface().IsVariable);
    }

    [Fact]
    public void RenderingQuality()
    {
        Typeface face = Typeface.FromFile(FontFile);
        using Raster<Rgba8> image = Raster.Create(300, 60, Rgba8.White);

        #region quality
        // Small text for a screen: light hinting (vertical only), quarter-pixel origins (the default) and, for an RGB display
        // the image will not leave, LCD edging.
        var screen = new Font(face, 13) { Hinting = FontHinting.Light, Edging = FontEdging.Lcd };
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas(new CanvasOptions { PixelGeometry = PixelGeometry.RgbHorizontal }))
        {
            canvas.DrawText("Crisp caption", new Vector2(8, 24), screen, Rgba8.Black);

            // A face matched for bold italic it lacks is emboldened and slanted, unless AllowSynthesis is off.
            var synthetic = new Font(face, 13) { Synthesis = FontSynthesis.Bold | FontSynthesis.Italic };
            canvas.DrawText("Synthetic bold italic", new Vector2(8, 48), synthetic, Rgba8.Black);
        }
        #endregion

        int inked = 0;
        for (int x = 0; x < image.Width; x++)
        {
            inked += image.GetPixel(x, 20) != Rgba8.White ? 1 : 0;
        }

        Assert.True(inked > 10);
    }

    [Fact]
    public void TextGamma()
    {
        Typeface face = Typeface.FromFile(FontFile);
        using Raster<Rgb8> button = Raster.Create(200, 40, new Rgb8(0x00, 0x78, 0xd4));

        #region text-gamma
        // A white label on a blue button, weighted like GDI+'s ClearTypeGridFit text: a text gamma of 1.15 matched the brightness
        // GDI+ adds to within 1% for Trebuchet MS at 16 pixels. Shapes and images on this canvas blend as before.
        var options = new CanvasOptions { PixelGeometry = PixelGeometry.RgbHorizontal, TextGamma = 1.15f };
        var label = new Font(face, 16) { Hinting = FontHinting.Light, Edging = FontEdging.Lcd, Subpixel = false };
        using (RasterCanvas<Rgb8> canvas = button.CreateCanvas(options))
        {
            canvas.DrawText("Start the course", new Vector2(40, 26), label, Rgba8.White);
        }

        // Thin dark text on a light page can take a contrast boost instead, as Skia and DirectWrite do.
        var boosted = new CanvasOptions { TextContrast = 0.25f };
        #endregion

        Assert.Equal(0.25f, boosted.TextContrast);
        int lit = 0;
        for (int x = 0; x < button.Width; x++)
        {
            lit += button.GetPixel(x, 22).R > 128 ? 1 : 0;
        }

        Assert.True(lit > 10);
    }

    [Fact]
    public void LcdLook()
    {
        Typeface face = Typeface.FromFile(FontFile);
        using Raster<Rgb8> button = Raster.Create(200, 40, new Rgb8(0x00, 0x78, 0xd4));

        #region lcd-look
        // GDI+ ClearType's look: its filter (an even spread over three subpixels), no smoothing along the stripes, and the text
        // gamma that then matched GDI+'s weight for a white Trebuchet MS label at 16 pixels.
        var gdiPlus = new CanvasOptions
        {
            PixelGeometry = PixelGeometry.RgbHorizontal,
            LcdFilter = LcdFilter.Gdi,
            LcdSampling = LcdSampling.Gdi,
            TextGamma = 1.25f,
        };
        var label = new Font(face, 16) { Hinting = FontHinting.Light, Edging = FontEdging.Lcd, Subpixel = false };
        using (RasterCanvas<Rgb8> canvas = button.CreateCanvas(gdiPlus))
        {
            canvas.DrawText("Start the course", new Vector2(40, 26), label, Rgba8.White);
        }

        // Softer fringes: a balanced filter and half the colour of full ClearType.
        var soft = new CanvasOptions { PixelGeometry = PixelGeometry.RgbHorizontal, LcdFilter = LcdFilter.Balanced, ClearTypeLevel = 0.5f };

        // Or weights of your own, normalised to add up to 256.
        var custom = new CanvasOptions { PixelGeometry = PixelGeometry.RgbHorizontal, LcdFilter = LcdFilter.Custom(1, 3, 4, 3, 1) };
        #endregion

        Assert.Equal(256, soft.LcdFilter.Weights.Sum());
        Assert.Equal(256, custom.LcdFilter.Weights.Sum());
        Assert.Contains(Enumerable.Range(0, button.Width), x => button.GetPixel(x, 22).R > 128);
    }

    [Fact]
    public void FullHinting()
    {
        Typeface face = Typeface.FromFile(FontFile);
        using Raster<Rgb8> button = Raster.Create(200, 40, new Rgb8(0x00, 0x78, 0xd4));

        #region full-hinting
        // The font's own TrueType instructions, run for GDI+, with its hinted advances: glyphs on whole pixels, spacing as Windows
        // lays out ClearType text. Together with GDI+'s filter, sampling and gamma (1 + TextContrast/10 = 1.4), this is the closest
        // Egami gets to System.Drawing's ClearTypeGridFit.
        var label = new Font(face, 16)
        {
            Hinting = FontHinting.Full,
            HintingTarget = TrueTypeTarget.GdiPlus,
            Metrics = FontMetrics.GridFitted,
            Edging = FontEdging.Lcd,
        };
        var gdiPlus = new CanvasOptions
        {
            PixelGeometry = PixelGeometry.RgbHorizontal,
            LcdFilter = LcdFilter.Gdi,
            LcdSampling = LcdSampling.Gdi,
            TextGamma = 1.4f,
        };
        using (RasterCanvas<Rgb8> canvas = button.CreateCanvas(gdiPlus))
        {
            // Measuring uses the same hinted advances, so centring is exact.
            float width = label.MeasureText("Start the course").Advance;
            canvas.DrawText("Start the course", new Vector2(MathF.Round((200 - width) / 2), 26), label, Rgba8.White);
        }
        #endregion

        Assert.Contains(Enumerable.Range(0, button.Width), x => button.GetPixel(x, 22).R > 128);
    }

    [Fact]
    public void Embolden()
    {
        Typeface face = Typeface.FromFile(FontFile);
        using Raster<Rgba8> image = Raster.Create(300, 60, Rgba8.White);

        #region embolden
        // A little more weight without a bold face: outlines grow 0.2 pixels on each side, advances stay as they are.
        var heavier = new Font(face, 14) { Embolden = 0.2f };

        // Darkening for thin stems only: it fades out as the face's stems grow past 1.667 pixels.
        var caption = new Font(face, 9) { StemDarkening = true };
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.DrawText("Slightly heavier", new Vector2(8, 24), heavier, Rgba8.Black);
            canvas.DrawText("A darkened caption", new Vector2(8, 48), caption, Rgba8.Black);
        }
        #endregion

        Assert.Equal(new Font(face, 14).MeasureText("Slightly heavier").Advance, heavier.MeasureText("Slightly heavier").Advance);
        Assert.Contains(Enumerable.Range(0, image.Width), x => image.GetPixel(x, 20) != Rgba8.White);
    }

    [Fact]
    public void TextAlongAPath()
    {
        Typeface face = Typeface.FromFile(FontFile);
        using Raster<Rgba8> image = Raster.Create(320, 180, Rgba8.White);

        #region path
        // A label along a curve: each glyph's midpoint on the path, turned to its direction, as SVG's textPath. The result is
        // still a glyph run, so a PDF backend writes it as searchable text.
        Path curve = new PathBuilder().MoveTo(20, 150).CubicTo(80, 20, 240, 20, 300, 150).ToPath();
        var font = new Font(face, 18);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.DrawTextOnPath("Text that follows the curve", curve, font, Rgba8.Black,
                new TextOnPathOptions { StartFraction = 0.5f, Anchor = TextAnchor.Center, BaselineShift = 4 });
        }

        // Or place glyphs yourself, each with its own turn and scale.
        GlyphRun dial = GlyphRun.CreateTransformed(font, [face.GetGlyph('N'), face.GetGlyph('E')],
            [GlyphTransform.FromRotationScale(1, 0, new Vector2(150, 30)), GlyphTransform.FromRotationScale(1, 90, new Vector2(290, 90))]);
        #endregion

        Assert.Equal(2, dial.Count);
        int inked = 0;
        for (int x = 0; x < image.Width; x++)
        {
            inked += image.GetPixel(x, 60) != Rgba8.White ? 1 : 0;
        }

        Assert.True(inked > 5);
    }

    [Fact]
    public void ColorEmoji()
    {
        Typeface text = Typeface.FromFile(FontFile);
        Typeface emoji = Typeface.FromFile(EmojiFile);
        using Raster<Rgba8> image = Raster.Create(300, 60, Rgba8.White);

        #region color
        // Color glyphs draw in color by themselves: COLR (layers and gradients), sbix and CBDT (images), per glyph.
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.DrawText("Ship it", new Vector2(8, 40), new Font(text, 24), Rgba8.Black);
            canvas.DrawText("\U0001F680\U0001F389", new Vector2(100, 42), new Font(emoji, 32), Rgba8.Black);
        }

        // The palette is a font setting; the paint's color fills a glyph's foreground parts and its alpha the whole glyph.
        var darkMode = new Font(emoji, 32) { Palette = FontPalette.Dark };
        ColorGlyphFormats formats = emoji.ColorFormats;

        // The paint graph is there to walk, for writers that draw color glyphs their own way.
        emoji.TryGetColorGlyph(emoji.GetGlyph(0x1F680), darkMode.Palette, out ColorGlyph? rocket);
        #endregion

        Assert.True(formats.HasFlag(ColorGlyphFormats.ColrV1));
        Assert.IsType<PaintColorGlyph>(rocket);
    }

    [Fact]
    public void GlyphsAndMetrics()
    {
        Typeface face = Typeface.FromFile(FontFile);

        #region glyphs
        // Character map, advance, ink box and kerning, all in font units with y up.
        ushort a = face.GetGlyph('A'), v = face.GetGlyph('V');
        float advance = face.GetAdvance(a);
        GlyphExtents ink = face.GetGlyphExtents(a);
        float kern = face.GetKerning(a, v);
        FontExtents extents = face.Extents;

        // An outline arrives through a sink: lines and quadratics for TrueType, lines and cubics for CFF.
        var counter = new SegmentCounter();
        face.GetGlyphOutline(a, counter);
        #endregion

        Assert.True(advance > 0 && !ink.IsEmpty && kern < 0 && extents.LineHeight > 0 && counter.Segments > 3);
    }

    [Fact]
    public void Caption()
    {
        #region caption
        // A caption on a photo: white text with a dark shadow, its baseline 24 pixels above the bottom.
        using Raster<Rgba8> photo = Raster.Create(640, 360, new Rgba8(90, 120, 160, 255));
        var font = new Font(Typeface.FromFile(FontFile), 28);
        using (RasterCanvas<Rgba8> canvas = photo.CreateCanvas())
        {
            var origin = new Vector2(24, photo.Height - 24);
            canvas.DrawText("Lofoten, March", origin + new Vector2(2, 2), font, new Rgba8(0, 0, 0, 160));
            canvas.DrawText("Lofoten, March", origin, font, Rgba8.White);
        }
        #endregion

        Assert.Equal(Rgba8.White, Enumerable.Range(24, 200).Select(x => photo.GetPixel(x, 320)).FirstOrDefault(p => p == Rgba8.White));
    }

    [Fact]
    public void ShapedOnce()
    {
        var font = new Font(Typeface.FromFile(FontFile), 28);

        #region shaped
        // Shape once, measure the result, draw it centred: no second shaping pass.
        using Raster<Rgba8> banner = Raster.Create(640, 120, Rgba8.White);
        Egami.Fonts.Shaping.ShapedText title = Egami.Fonts.Shaping.TextShaper.Shape("Office hours: 9 to 17", font);
        var origin = new Vector2((banner.Width - title.Advance) / 2, 70);
        using (RasterCanvas<Rgba8> canvas = banner.CreateCanvas())
        {
            canvas.DrawShapedText(title, origin, Rgba8.Black);
        }
        #endregion

        Assert.True(title.Advance > 0);
    }

    [Fact]
    public void LabelMeasuredToFit()
    {
        Typeface face = Typeface.FromFile(FontFile);

        #region measure
        // A label shrunk until it fits a 200-pixel button, then centred on it.
        const string label = "Download the full report";
        var box = new RectF(20, 20, 200, 40);
        var font = new Font(face, 24);
        while (font.MeasureText(label).Advance > box.Width - 16 && font.Size > 8)
        {
            font = new Font(face, font.Size - 1);
        }

        TextMeasure size = font.MeasureText(label);
        var origin = new Vector2(
            box.X + ((box.Width - size.Advance) / 2),
            box.Y + ((box.Height - size.Height) / 2) + size.Ascent);
        using Raster<Rgba8> image = Raster.Create(240, 80, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.FillRoundRect(new RoundRect(box, 8), new Rgba8(30, 90, 200, 255));
            canvas.DrawText(label, origin, font, Rgba8.White);
        }
        #endregion

        Assert.True(size.Advance <= box.Width - 16);
    }

    [Fact]
    public void WordsMeasuredWithoutStrings()
    {
        var font = new Font(Typeface.FromFile(FontFile), 16);

        #region measure-span
        // Measure each word of a longer text in place: a span is measured without making a string of it.
        ReadOnlySpan<char> text = "Measure every word of this sentence";
        float widest = 0;
        foreach (Range word in text.Split(' '))
        {
            widest = Math.Max(widest, font.MeasureText(text[word]).Advance);
        }
        #endregion

        Assert.Equal(font.MeasureText("sentence").Advance, widest);
    }

    [Fact]
    public void SubsetForAPdf()
    {
        Typeface face = Typeface.FromFile(FontFile);

        #region subset
        // Keep only the glyphs a page uses, as a PDF writer embeds them: renumbered from 0, with the map to write the text with.
        GlyphRun run = new Font(face, 12).Shape("Invoice 2026-10");
        FontSubset subset = FontSubsetter.Subset(face, run.Glyphs.ToArray(), new SubsetOptions
        {
            FontNamePrefix = "ABCDEF+",
            KeepCmap = false,
        });
        byte[] fontFile2 = subset.Data.ToArray();
        ushort first = subset.GlyphMap[run.Glyphs[0]];

        // The face's embedding permissions are reported, never enforced: the writer decides.
        bool restricted = face.Embedding.HasFlag(FontEmbedding.Restricted);
        #endregion

        Assert.True(fontFile2.Length < 20_000);
        Assert.True(first > 0);
        Assert.False(restricted);
    }

    [Fact]
    public void SubsetToShapeAgain()
    {
        Typeface face = Typeface.FromFile(FontFile);

        #region subset-layout
        // Keep what the text's characters can become (ligatures, contextual forms) and GSUB, GPOS and GDEF cut down to those
        // glyphs, so the subset shapes the text as the full face does, with the new glyph ids.
        ushort[] glyphs = [.. "office".Select(c => face.GetGlyph(c))];
        FontSubset subset = FontSubsetter.Subset(face, glyphs, new SubsetOptions { LayoutClosure = true });
        GlyphRun shaped = new Font(subset.ToTypeface(), 12).Shape("office");
        #endregion

        ushort[] expected = [.. new Font(face, 12).Shape("office").Glyphs.ToArray().Select(g => subset.GlyphMap[g])];
        Assert.Equal(expected, shaped.Glyphs.ToArray());
    }

    [Fact]
    public void SubsetCharacters()
    {
        Typeface face = Typeface.FromFile(FontFile);

        #region subset-characters
        // Name the characters too, and the character map holds only them: not U+FB01, though the "fi" ligature glyph it maps is kept.
        int[] text = [.. "office".Select(c => (int)c)];
        FontSubset subset = FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, text), new SubsetOptions
        {
            LayoutClosure = true,
            Characters = text,
        });
        #endregion

        Typeface small = subset.ToTypeface();
        Assert.True(face.TryGetGlyph(0xFB01, out ushort ligature) && ligature != 0);
        Assert.True(subset.GlyphMap.ContainsKey(ligature));
        Assert.False(small.TryGetGlyph(0xFB01, out ushort mapped) && mapped != 0);
        Assert.True(small.TryGetGlyph('f', out ushort f) && f != 0);
    }

    [Fact]
    public void SubsetLayoutFeatures()
    {
        Typeface face = Typeface.FromFile(FontFile);

        #region subset-layout-features
        // The default features, plus small capitals: the subset keeps the small-cap glyphs and the smcp lookups that make them.
        ushort[] glyphs = [.. "Caps".Select(c => face.GetGlyph(c))];
        FontSubset subset = FontSubsetter.Subset(face, glyphs, new SubsetOptions
        {
            LayoutClosure = true,
            LayoutFeatures = [.. OpenTypeLayout.DefaultClosureFeatures, new FontTag("smcp")],
        });
        #endregion

        Assert.Contains(new FontTag("smcp"), subset.ToTypeface().Layout.Features);
    }

    [Fact]
    public void MakeLoadable()
    {
        // A face from a Macintosh .dfont or suitcase, or any font a Windows loader refuses for the tables it lacks.
        Typeface face = Typeface.FromFile(FontFile);

        #region loadable
        // Adds a Windows cmap, Windows names, OS/2 and post where the face has none, and writes a plain TrueType or OpenType font.
        LoadableFontResult loadable = LoadableFont.Make(face);
        foreach (string change in loadable.Added)
        {
            Console.WriteLine($"added {change}");
        }

        byte[] file = loadable.Data.ToArray();
        #endregion

        Assert.Equal(face.GlyphCount, Typeface.FromMemory(file).GlyphCount);
    }

    [Fact]
    public void WebFont()
    {
        Typeface face = Typeface.FromFile(FontFile);
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "egami-docs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            #region webfont
            // WOFF2 for the web: every table kept, glyf, loca and hmtx transformed, one Brotli stream; a third of the TTF's size.
            File.WriteAllBytes(System.IO.Path.Combine(folder, "NotoSans-Regular.woff2"), WebFontWriter.Write(face));

            // WOFF 1.0 for old browsers, with a metadata block naming the font's license.
            byte[] woff = WebFontWriter.Write(face, new WebFontOptions
            {
                Format = WebFontFormat.Woff,
                Metadata = """<?xml version="1.0" encoding="UTF-8"?><metadata version="1.0"><license url="https://openfontlicense.org"/></metadata>""",
            });
            File.WriteAllBytes(System.IO.Path.Combine(folder, "NotoSans-Regular.woff"), woff);
            #endregion

            Typeface back = Typeface.FromFile(System.IO.Path.Combine(folder, "NotoSans-Regular.woff2"));
            Assert.Equal(FontFileKind.Woff2, back.Container);
            Assert.Contains("openfontlicense", Typeface.FromMemory(woff).GetWoffMetadata(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void SubsetThenWoff2()
    {
        Typeface face = Typeface.FromFile(FontFile);

        #region webfont-subset
        // A web font with only the characters a page uses, shaped as the full face shapes them: subset with the layout closure,
        // then write WOFF2.
        string page = "Egami: managed imaging for .NET";
        IReadOnlyList<ushort> glyphs = FontSubsetter.GlyphsFor(face, page.EnumerateRunes().Select(r => r.Value));
        FontSubset subset = FontSubsetter.Subset(face, glyphs, new SubsetOptions { LayoutClosure = true });
        byte[] woff2 = WebFontWriter.Write(subset);
        #endregion

        Assert.True(woff2.Length < 20_000, $"{woff2.Length} bytes");
        Typeface back = Typeface.FromMemory(woff2);
        ushort[] expected = [.. new Font(face, 12).Shape(page).Glyphs.ToArray().Select(g => subset.GlyphMap[g])];
        Assert.Equal(expected, new Font(back, 12).Shape(page).Glyphs.ToArray());
    }

    [Fact]
    public void Eot()
    {
        Typeface face = Typeface.FromFile(FontFile);

        #region eot
        // An Embedded OpenType file, as PowerPoint embeds fonts (.fntdata) and old Internet Explorer loads them: the font after a
        // header with its names, XOR-ed here. Reading one, MicroType Express compressed or not, is just loading it.
        byte[] eot = WebFontWriter.Write(face, new WebFontOptions { Format = WebFontFormat.Eot, XorFontData = true });
        Typeface back = Typeface.FromMemory(eot);
        #endregion

        Assert.Equal(FontFileKind.Eot, back.Container);
        Assert.Equal(face.FullName, back.FullName);
    }

    [Fact]
    public void WebFontToSfnt()
    {
        byte[] woff2File = WebFontWriter.Write(Typeface.FromFile(FontFile));

        #region webfont-unwrap
        // Back from WOFF2 to a TrueType font a desktop app installs: glyf, loca and hmtx rebuilt, every other table as it was.
        byte[] ttf = WebFontReader.ToSfnt(woff2File);
        Typeface installed = Typeface.FromMemory(ttf);
        #endregion

        Assert.Equal(FontFileKind.Sfnt, installed.Container);
        Assert.Equal(Typeface.FromFile(FontFile).GlyphCount, installed.GlyphCount);
    }

    [Fact]
    public void SubsetUnhinted()
    {
        Typeface face = Typeface.FromFile(FontFile);

        #region subset-unhinted
        // For screens that ignore TrueType hints anyway, leave them out: fpgm, prep, cvt and every glyph's instructions.
        ushort[] glyphs = [.. "Hello".Select(c => face.GetGlyph(c))];
        FontSubset hinted = FontSubsetter.Subset(face, glyphs);
        FontSubset unhinted = FontSubsetter.Subset(face, glyphs, new SubsetOptions { DropHinting = true });
        #endregion

        Assert.True(unhinted.Data.Length < hinted.Data.Length);
    }

    [Fact]
    public void SubsetDottedCircle()
    {
        Typeface face = Typeface.FromFile(FontFile);

        #region subset-dotted-circle
        // Text that may start a run with a combining mark: keep the dotted circle the shaper puts the mark on.
        int[] characters = [.. "q̃ á".EnumerateRunes().Select(r => r.Value)];
        FontSubset subset = FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, characters),
            new SubsetOptions { LayoutClosure = true, Characters = characters, KeepDottedCircle = true });
        #endregion

        Assert.True(subset.GlyphMap.ContainsKey(face.GetGlyph(0x25CC)));
    }

    [Fact]
    public void SubsetVariable()
    {
        Typeface face = Typeface.FromFile(VariableFile);

        #region subset-variable
        // A web font subset that stays variable: every axis, with the kept glyphs' variation data and the layout tables cut down.
        string text = "Headline";
        IReadOnlyList<ushort> glyphs = FontSubsetter.GlyphsFor(face, text.EnumerateRunes().Select(r => r.Value));
        FontSubset subset = FontSubsetter.Subset(face, glyphs, new SubsetOptions { KeepVariations = true, LayoutClosure = true });
        Typeface variable = subset.ToTypeface();
        Typeface bold = variable.WithVariations(FontVariation.Weight(700));
        #endregion

        Assert.True(variable.IsVariable);
        Assert.Equal(face.VariationAxes.Count, variable.VariationAxes.Count);
        Assert.NotEqual(variable.GetAdvance(variable.GetGlyph('H')), bold.GetAdvance(bold.GetGlyph('H')));
    }

    [Fact]
    public void SubsetPinned()
    {
        Typeface face = Typeface.FromFile(VariableFile);

        #region subset-pinned
        // A web font subset that is always bold but varies in width: wght pinned at 700, the other axes kept.
        string text = "Headline";
        IReadOnlyList<ushort> glyphs = FontSubsetter.GlyphsFor(face, text.EnumerateRunes().Select(r => r.Value));
        FontSubset subset = FontSubsetter.Subset(face, glyphs,
            new SubsetOptions { KeepVariations = true, LayoutClosure = true, Variations = [FontVariation.Weight(700)] });
        Typeface variable = subset.ToTypeface();
        Typeface narrow = variable.WithVariations(new FontVariation(new FontTag("wdth"), 75));
        #endregion

        Assert.DoesNotContain(variable.VariationAxes, a => a.Tag == new FontTag("wght"));
        Assert.Equal(face.VariationAxes.Count - 1, variable.VariationAxes.Count);
        Assert.NotEqual(variable.GetAdvance(variable.GetGlyph('H')), narrow.GetAdvance(narrow.GetGlyph('H')));
    }

    [Fact]
    public void SubsetText()
    {
        Typeface face = Typeface.FromFile(FontFile);

        #region subset-text
        // The glyphs a text needs as the shaper draws it: "e" with a combining acute also keeps the precomposed "é" the shaper
        // composes them to, and a character the face lacks keeps the glyphs of its decomposition.
        string text = "résumé";
        IReadOnlyList<ushort> glyphs = FontSubsetter.GlyphsFor(face, text.EnumerateRunes().Select(r => r.Value));
        FontSubset subset = FontSubsetter.Subset(face, glyphs, new SubsetOptions { RetainGlyphIds = true, LayoutClosure = true });
        #endregion

        Assert.Contains(face.GetGlyph('é'), glyphs);
        Assert.True(subset.GlyphMap.ContainsKey(face.GetGlyph('é')));
    }

    [Fact]
    public void BareCff()
    {
        Typeface otf = Typeface.FromMemory(FontSubsetter.Subset(Typeface.FromFile(FontFile), [36]).Data);
        _ = otf;
        byte[] fontFile3 = FontSubsetter.Subset(Typeface.FromFile(CffFile), [5, 6], new SubsetOptions { Format = SubsetFormat.BareCff }).Data.ToArray();

        #region cff
        // A CFF stream as a PDF embeds it (FontFile3): no character map, glyphs by id; widths from the PDF when it gives them.
        Typeface embedded = Typeface.FromCff(fontFile3, new CffOptions { UnitsPerEm = 1000 });
        float width = embedded.GetAdvance(1);
        #endregion

        Assert.Equal(3, embedded.GlyphCount);
        Assert.True(width > 0);
    }

    [Fact]
    public void FontDataForPdf()
    {
        Typeface face = Typeface.FromFile(CffFile);

        #region names
        // A PDF simple font's /Differences array names glyphs: find each by name, and get names back for a ToUnicode guess.
        ushort aacute = face.TryGetGlyphByName("aacute", out ushort g) ? g : (ushort)0;
        string? name = face.GetGlyphName(aacute);
        #endregion

        Assert.Equal("aacute", name);

        Typeface cjk = Typeface.FromFile(CjkFile);

        #region cids
        // A CIDFontType0 font with /CIDToGIDMap absent reaches glyphs by CID through the CFF charset.
        CidSystemInfo? collection = cjk.CidSystemInfo;            // Adobe-Identity-0 for this font
        ushort glyph = cjk.TryGetGlyphByCid(1, out ushort byCid) ? byCid : (ushort)0;
        int cid = cjk.GetCid(glyph);
        #endregion

        Assert.Equal("Identity", collection!.Ordering);
        Assert.Equal(1, cid);

        Typeface trueType = Typeface.FromFile(FontFile);

        #region cmaps
        // A symbolic TrueType font in PDF looks a code up in (3,0) first, then (1,0); a non-symbolic one uses (3,1).
        CharacterMap? map = trueType.FindCharacterMap(3, 0) ?? trueType.FindCharacterMap(1, 0) ?? trueType.FindCharacterMap(3, 1);
        ushort forA = map?.GetGlyph('A') ?? 0;

        // A Type1C font without /Encoding uses the CFF program's own encoding.
        CharacterMap? own = face.BuiltInEncoding;                  // platform 7, encoding 0: the Standard Encoding
        ushort forB = own?.GetGlyph('B') ?? 0;

        // Every code the map gives a glyph, in code order, for a PDF writer's /Widths or a ToUnicode table.
        int mapped = map?.GetMappings().Count() ?? 0;
        #endregion

        Assert.Equal(trueType.GetGlyph('A'), forA);
        Assert.Equal(face.GetGlyph('B'), forB);
        Assert.True(mapped > 0);

        #region cffstrings
        // Converting a Type 1 font to CFF: standard glyph names take their standard SIDs, others go in the String INDEX.
        int sid = CffStandardStrings.TryGetSid("Aacute", out int standard) ? standard : -1;
        string atCode65 = CffStandardStrings.StandardEncoding[65];   // "A"
        #endregion

        Assert.Equal(171, sid);
        Assert.Equal("A", atCode65);
    }

    [Fact]
    public void InstalledFonts()
    {
        #region match
        // Installed fonts, found without native calls and indexed on first use; a style is matched by the CSS rules.
        FontMatch? match = FontCollection.System.Match(GenericFamily.SansSerif, FontStyle.Bold);

        // Your own fonts work the same way; System is read-only, so add the installed fonts to your collection to have both.
        var fonts = new FontCollection();
        fonts.AddFile(FontFile);
        fonts.AddSystemFonts();
        FontMatch noto = fonts.Match("Noto Sans", FontStyle.BoldItalic)!.Value;
        Font font = noto.ToFont(16);
        #endregion

        Assert.Equal(FontSynthesis.Bold | FontSynthesis.Italic, font.Synthesis);
        _ = match;
    }

    [Fact]
    public void Substitutes()
    {
        #region substitutes
        // Bundled faces for the fonts documents name most, on any machine: Arial is Liberation Sans, Calibri is Carlito.
        Typeface? arial = SubstituteFonts.Find("Arial", FontStyle.Bold);
        Font body = new(SubstituteFonts.Find("Calibri", FontStyle.Normal)!, 11);

        // All twenty-one faces as a collection, matched by family name and style.
        FontMatch? mono = SubstituteFonts.Collection.Match("Liberation Mono", FontStyle.Italic);
        #endregion

        Assert.Equal("LiberationSans-Bold", arial!.PostScriptName);
        Assert.Equal("Carlito-Regular", body.Typeface.PostScriptName);
        Assert.Equal("LiberationMono-Italic", mono!.Value.Typeface.PostScriptName);
    }

    [Fact]
    public void MathTable()
    {
        #region math
        // STIX Two Math stands in for Cambria Math; its MATH table places scripts and grows delimiters.
        Typeface face = SubstituteFonts.Find("Cambria Math", FontStyle.Normal)!;
        TypefaceMath math = face.Math!;
        float scale = 24f / face.UnitsPerEm;                       // font units to pixels at 24 px
        float axis = math.Constants.AxisHeight * scale;           // where fraction bars and minus signs sit
        float scriptSize = 24f * math.Constants.ScriptPercentScaleDown / 100;

        // A parenthesis tall enough for 60 px: the smallest variant that fits, else an assembly built from parts.
        ushort paren = face.GetGlyph('(');
        MathGlyphVariant? variant = null;
        foreach (MathGlyphVariant v in math.GetVariants(paren, MathDirection.Vertical))
        {
            if (v.Advance * scale >= 60)
            {
                variant = v;
                break;
            }
        }

        MathGlyphAssembly? assembly = variant is null ? math.GetAssembly(paren, MathDirection.Vertical) : null;
        #endregion

        Assert.InRange(axis, 4, 8);
        Assert.InRange(scriptSize, 15, 20);
        Assert.True(variant is not null || assembly is not null);
    }

    [Fact]
    public void TextAsPaths()
    {
        var font = new Font(Typeface.FromFile(FontFile), 72);

        #region paths
        // Text as a shape: outline it, or clip a picture to it.
        Path title = font.GetTextPath("EGAMI", new Vector2(10, 80));
        using Raster<Rgba8> image = Raster.Create(300, 100, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.StrokePath(title, new Stroke(2), Rgba8.Black);
            canvas.ClipPath(title);
            canvas.FillRect(new RectF(0, 50, 300, 50), Rgba8.Red);
        }
        #endregion

        Assert.False(title.IsEmpty);
    }

    [Fact]
    public void TheGlyphCache()
    {
        #region cache
        // Small text draws from a process-wide cache of glyph masks; give it more room for many fonts and sizes.
        GlyphCache.ByteLimit = 16 * 1024 * 1024;
        GlyphCache.Clear();
        #endregion

        GlyphCache.ByteLimit = 4 * 1024 * 1024;
    }

    private sealed class SegmentCounter : IGlyphOutlineSink
    {
        public int Segments { get; private set; }

        public void MoveTo(float x, float y) => Segments++;

        public void LineTo(float x, float y) => Segments++;

        public void QuadTo(float cx, float cy, float x, float y) => Segments++;

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => Segments++;

        public void Close()
        {
        }
    }

    [Fact]
    public void WeightSlider()
    {
        Typeface flex = Typeface.FromFile(VariableFile);

        #region weight-slider
        // A weight slider: each move draws the sample at the new weight. Faces at a position share the font's memory and are
        // cached, and glyph masks are cached per position, so dragging back and forth is cheap.
        Raster<Rgba8> Preview(float weight)
        {
            VariationAxis axis = flex.VariationAxes.First(a => a.Tag == new FontTag("wght"));
            Typeface face = flex.WithVariations(FontVariation.Weight(Math.Clamp(weight, axis.Min, axis.Max)));
            var font = new Font(face, 28);
            TextMeasure size = font.MeasureText("Weight");
            Raster<Rgba8> preview = Raster.Create((int)MathF.Ceiling(size.Advance) + 16, (int)MathF.Ceiling(size.Height) + 8, Rgba8.White);
            using RasterCanvas<Rgba8> canvas = preview.CreateCanvas();
            canvas.DrawText("Weight", new Vector2(8, 4 + size.Ascent), font, Rgba8.Black);
            return preview;
        }
        #endregion

        using Raster<Rgba8> light = Preview(200);
        using Raster<Rgba8> heavy = Preview(1000);
        Assert.True(heavy.Width > light.Width);
    }

    [Fact]
    public void EmojiInACaption()
    {
        Typeface text = Typeface.FromFile(FontFile);
        Typeface emoji = Typeface.FromFile(EmojiFile);
        using Raster<Rgba8> image = Raster.Create(360, 50, Rgba8.White);

        #region emoji-caption
        // A caption mixing words and emoji: the emoji fall back to the color face, cluster by cluster, so a ZWJ sequence or a flag
        // stays whole; one call shapes and draws every run.
        string caption = "Launch day \U0001F680 thanks, team \U0001F389";
        var fallback = new FontCollection();
        fallback.Add(emoji);
        var options = new Egami.Fonts.Shaping.ShapingOptions { Fallback = new Egami.Fonts.Shaping.FontFallback(fallback.Families) };
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.DrawText(caption, new Vector2(8, 32), new Font(text, 20), Rgba8.Black, options);
        }
        #endregion

        bool colored = false;
        for (int y = 0; y < image.Height && !colored; y++)
        {
            for (int px = 0; px < image.Width && !colored; px++)
            {
                Rgba8 c = image.GetPixel(px, y);
                colored = c.R != c.G || c.G != c.B;
            }
        }

        Assert.True(colored);
    }

    [Fact]
    public void ArabicCaption()
    {
        Typeface arabic = Typeface.FromFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSansArabic-Regular.ttf"));

        #region arabic-caption
        // An Arabic caption, right-aligned: the shaper joins the letters and puts the words in right-to-left order, and the measured
        // advance places the line's right end at the margin.
        using Raster<Rgba8> photo = Raster.Create(640, 120, new Rgba8(40, 60, 80, 255));
        var font = new Font(arabic, 32);
        string caption = "\u0645\u0631\u062D\u0628\u0627\u0020\u0628\u0627\u0644\u0639\u0627\u0644\u0645";
        float width = font.MeasureText(caption).Advance;
        using (RasterCanvas<Rgba8> canvas = photo.CreateCanvas())
        {
            canvas.DrawText(caption, new Vector2(photo.Width - 24 - width, 80), font, Rgba8.White);
        }
        #endregion

        Assert.Equal(1, font.Shape(caption).BidiLevel);
    }

    [Fact]
    public void HindiLabelWithFallback()
    {
        Typeface latin = Typeface.FromFile(FontFile);
        Typeface devanagari = Typeface.FromFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSansDevanagari-Regular.ttf"));
        using Raster<Rgba8> image = Raster.Create(400, 60, Rgba8.White);

        #region hindi-fallback
        // A label in Hindi and English with a Latin font: Devanagari clusters (conjuncts, vowel signs, the reph) fall back whole to
        // the Devanagari face, and the Indic shaper reorders them.
        var families = new FontCollection();
        families.Add(devanagari);
        var options = new Egami.Fonts.Shaping.ShapingOptions
        {
            Language = "hi",
            Fallback = new Egami.Fonts.Shaping.FontFallback(families.Families),
        };
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.DrawText("Price: \u0915\u0940\u092E\u0924\u0020\u0915\u094D\u0937\u0947\u0924\u094D\u0930", new Vector2(10, 40), new Font(latin, 22), Rgba8.Black, options);
        }
        #endregion

        Egami.Fonts.Shaping.ShapedText shaped = Egami.Fonts.Shaping.TextShaper.Shape("Price: \u0915\u0940\u092E\u0924\u0020\u0915\u094D\u0937\u0947\u0924\u094D\u0930", new Font(latin, 22), options);
        Assert.Contains(shaped.Lines[0].Runs, r => r.Font.Typeface == devanagari);
    }

    [Fact]
    public void SearchableTextForAPdf()
    {
        Typeface face = Typeface.FromFile(FontFile);

        #region pdf-text
        // What a PDF writer needs to keep shaped text searchable: each glyph's cluster points back into the text. A glyph that
        // stands for several characters (the "ffi" ligature) maps to all of them in ToUnicode; a cluster whose glyphs were
        // reordered or merged (Indic, Arabic marks) goes in an ActualText span instead.
        GlyphRun run = new Font(face, 11).Shape("office hours");
        var toUnicode = new Dictionary<ushort, string>();
        for (int i = 0; i < run.Count; i++)
        {
            int start = run.Clusters[i];
            int end = i + 1 < run.Count ? run.Clusters[i + 1] : run.Text!.Length;
            if (end > start)
            {
                toUnicode.TryAdd(run.Glyphs[i], run.Text![start..end]);
            }
        }
        #endregion

        Assert.Contains("ffi", toUnicode.Values);
    }

    [Fact]
    public void LabelAlongACurve()
    {
        Typeface face = Typeface.FromFile(FontFile);
        using Raster<Rgba8> image = Raster.Create(200, 200, Rgba8.White);

        #region label-curve
        // A round badge: one label along the top of a circle and one along the bottom, both reading left to right and centred.
        // Each glyph sits on the curve at its midpoint, turned to the curve's direction, as SVG's textPath.
        var badge = new Font(face, 16);
        Path ring = new PathBuilder().AddOval(new RectF(20, 20, 160, 160)).ToPath();
        Path top = new PathBuilder().MoveTo(40, 100).ArcTo(new Vector2(60, 60), 0, false, true, new Vector2(160, 100)).ToPath();
        Path bottom = new PathBuilder().MoveTo(40, 100).ArcTo(new Vector2(60, 60), 0, false, false, new Vector2(160, 100)).ToPath();
        var centred = new TextOnPathOptions { StartFraction = 0.5f, Anchor = TextAnchor.Center };
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.StrokePath(ring, new Stroke(2), new SolidPaint(Rgba8.Black));
            canvas.DrawTextOnPath("EGAMI QUALITY", top, badge, Rgba8.Black, centred);

            // Below, the glyphs hang under the curve: shift the baseline down by the cap height.
            canvas.DrawTextOnPath("since 2026", bottom, badge, Rgba8.Black, centred with { BaselineShift = -12 });
        }
        #endregion

        int inked = 0;
        for (int x = 0; x < image.Width; x++)
        {
            inked += image.GetPixel(x, 45) != Rgba8.White ? 1 : 0;
        }

        Assert.True(inked > 5);
    }

    [Fact]
    public void VariableFontInAPdf()
    {
        Typeface flex = Typeface.FromFile(VariableFile);

        #region variable-pdf
        // PDF has no variable fonts: embed a static instance at the position the page uses. The subset is an ordinary TrueType
        // font (glyf and hmtx at that position, no variation tables); its whole-unit advances are the ones to write in /W.
        Typeface heading = flex.WithVariations(FontVariation.Weight(720), FontVariation.Width(85));
        GlyphRun run = new Font(heading, 24).Shape("Annual report");
        FontSubset subset = FontSubsetter.Subset(heading, run.Glyphs.ToArray(), new SubsetOptions { FontNamePrefix = "EGAMIA+" });
        Typeface embedded = subset.ToTypeface();
        var widths = new SortedDictionary<ushort, int>();
        foreach (ushort glyph in run.Glyphs)
        {
            ushort id = subset.GlyphMap[glyph];
            widths[id] = (int)MathF.Round(embedded.GetAdvance(id) * 1000 / embedded.UnitsPerEm);
        }

        byte[] fontFile2 = subset.Data.ToArray();
        #endregion

        Assert.False(embedded.IsVariable);
        Assert.Equal(MathF.Round(heading.GetAdvance(run.Glyphs[0])), embedded.GetAdvance(subset.GlyphMap[run.Glyphs[0]]));
        Assert.True(fontFile2.Length > 0);
    }

    [Fact]
    public void TexMetrics()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".tfm");
        File.WriteAllBytes(path, SampleTfm());

        #region tex-metrics
        // A TFM file holds what TeX needs to set type in a font: sizes, ligatures, kerns and parameters, but no shapes.
        using FileStream file = File.OpenRead(path);
        TexFontMetrics metrics = TexFontMetrics.Load(file);
        Console.WriteLine($"{metrics.FamilyName} at {metrics.DesignSize} pt, {metrics.CodingScheme}");
        if (metrics.TryGetCharacter((byte)'f', out TexCharacterMetrics f))
        {
            Console.WriteLine($"f is {metrics.ToPoints(f.Width):0.###} pt wide");
        }

        Console.WriteLine($"A space between words is {metrics.ToPoints(metrics.Space):0.###} pt");
        #endregion

        #region tex-shape
        // Ligatures and kerns as TeX applies them, one word at a time.
        TexShapedRun run = metrics.Shape("off"u8);
        double x = metrics.ToPoints(run.LeadingKern);
        foreach (TexShapedCharacter shaped in run.Characters)
        {
            Console.WriteLine($"character {shaped.Code} at {x:0.###} pt");
            metrics.TryGetCharacter(shaped.Code, out TexCharacterMetrics size);
            x += metrics.ToPoints(size.Width) + metrics.ToPoints(shaped.Kern);
        }
        #endregion

        Assert.Equal(2, run.Characters.Length); // o, then the ff ligature
        Assert.Equal(10.0, x);
    }

    [Fact]
    public void TexDviCommands()
    {
        byte[] dvi = Egami.Fonts.Tests.TeX.DviBuilder.Sample();

        #region dvi-commands
        // The commands of a DVI file, one by one. The reader keeps no page state.
        int pages = 0;
        var specials = new List<string>();
        var reader = new DviCommandReader(dvi);
        while (reader.TryRead(out DviCommand command))
        {
            switch (command.Kind)
            {
                case DviCommandKind.BeginPage:
                    pages++;
                    Console.WriteLine($"page {command.GetCount(0)}");
                    break;
                case DviCommandKind.FontDefinition:
                    string name = System.Text.Encoding.ASCII.GetString(command.Data);
                    Console.WriteLine($"font {command.Value} is {name}");
                    break;
                case DviCommandKind.Special:
                    specials.Add(System.Text.Encoding.UTF8.GetString(command.Data));
                    break;
            }
        }
        #endregion

        Assert.Equal(1, pages);
        Assert.Equal("hello", Assert.Single(specials));
    }

    [Fact]
    public void TexVirtualFontSample()
    {
        var builder = new Egami.Fonts.Tests.TeX.VfBuilder();
        builder.Font(name: "cmr10").Character('f', 1 << 19, [(byte)'f']);
        byte[] vf = builder.Build();

        #region tex-virtual-font
        // A virtual font says how each of its characters is made from other fonts, as a short run of DVI commands.
        VirtualFont font = VirtualFont.Load(vf);
        foreach (VirtualFontReference local in font.Fonts)
        {
            Console.WriteLine($"font {local.Number} is {local.Name}, scaled {local.Scale}");
        }

        if (font.TryGetCharacter('f', out VirtualCharacter f))
        {
            var reader = new DviCommandReader(f.Packet.Span);
            while (reader.TryRead(out DviCommand command))
            {
                Console.WriteLine($"{command.Kind} {command.Value}");
            }
        }
        #endregion

        Assert.Equal([(int)'f'], font.CharacterCodes);
    }

    [Fact]
    public void TexBitmapFontSample()
    {
        byte[] pk = new Egami.Fonts.Tests.TeX.PkBuilder().Short(1, 14 << 4, 3, 3, 0, 2, 0b111_010_01, 0).Build();

        #region tex-bitmap-font
        // PK and GF files hold TeX's glyphs as black and white pictures, made by METAFONT for one resolution.
        TexBitmapFont font = TexBitmapFont.Load(pk);
        Console.WriteLine($"{font.Format} at {font.HorizontalDpi:0} dpi");
        if (font.TryGetGlyph(1, out TexBitmapGlyph? glyph))
        {
            // Ink is 255. The mask's top left is at (-XOffset, -YOffset - 1) from the point on the baseline.
            using Raster<Gray8>? mask = glyph.CreateMask();
            Console.WriteLine($"{mask?.Width} x {mask?.Height}, then {glyph.EscapementX} pixels to the right");
        }
        #endregion

        Assert.Equal(3, glyph!.MaskWidth);
    }

    [Fact]
    public void Type1Fonts()
    {
        var builder = new Egami.Fonts.Tests.Type1.Type1Builder()
            .Glyph("A", 20, 600, "hsbw", 0, 0, "rmoveto", 500, "hlineto", -250, 700, "rlineto", "closepath", "endchar");
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pfb");
        File.WriteAllBytes(path, builder.ToPfb());

        #region type1
        // A PFB or PFA file loads as any font does. It has no character map: characters go by name or by the font's encoding.
        Typeface face = Typeface.FromFile(path);
        ushort byCode = face.BuiltInEncoding!.GetGlyph('A');
        Console.WriteLine($"{face.PostScriptName}: {face.GetGlyphName(byCode)} is {face.GetAdvance(byCode)} units wide");

        // The Type 1 program's own facts, and the CFF font it became.
        Type1Font font = Type1Font.Load(File.ReadAllBytes(path));
        if (font.TryGetMetrics("A", out Type1GlyphMetrics metrics))
        {
            Console.WriteLine($"side bearing {metrics.SideBearing}, width {metrics.Width}, {font.Cff.Length} bytes of CFF");
        }
        #endregion

        Assert.Equal(600, face.GetAdvance(byCode));

        #region type1-charstrings
        // Charstrings a PostScript interpreter holds, decrypted, each with the subroutines it calls.
        byte[] square = [139, 249, 80, 13, 139, 139, 21, 247, 92, 6, 247, 92, 7, 14];
        Type1Font made = Type1Font.FromCharStrings(
            "Square", [0, 0, 200, 200], [new Type1CharString("square", square, [])]);
        Typeface squareFace = made.CreateTypeface();
        #endregion

        #region type1-opentype
        // An OpenType font of a Type 1 font: its outlines and widths, a character map from its glyph names, and names.
        byte[] otf = LoadableFont.Make(Typeface.FromFile(path)).Data.ToArray();
        byte[] woff2 = WebFontWriter.Write(otf);
        #endregion

        Assert.NotEqual(0, Typeface.FromMemory(otf).GetGlyph('A'));
        Assert.Equal(FontFileKind.Woff2, FontLoader.Probe(woff2).Kind);
        Assert.True(squareFace.TryGetGlyphByName("square", out ushort glyph));
        Assert.Equal(700, squareFace.GetAdvance(glyph));
        Assert.Equal(200, squareFace.GetGlyphExtents(glyph).XMax);
    }

    [Fact]
    public void TexMapsAndEncodings()
    {
        byte[] enc = System.Text.Encoding.ASCII.GetBytes(
            "/Sample [" + string.Concat(Enumerable.Repeat(" /.notdef", 255)) + " /A ] def");

        #region tex-map
        // A map line ties a TFM name to an outline font, its encoding and effects.
        TexFontMap map = TexFontMap.Load("sample Sample-Roman \" .167 SlantFont \" <sample.enc <sample.pfb\n"u8);
        if (map.TryGetEntry("sample", out TexFontMapEntry? entry))
        {
            Console.WriteLine($"{entry.FontFile} by {entry.EncodingFile}, slant {entry.Slant}");
            Console.WriteLine(entry.Embedding == TexFontEmbedding.Subset ? "embed a subset" : "embed all or nothing");
        }

        // A .enc file names the glyphs of the codes 0 to 255.
        TexEncoding encoding = TexEncoding.Load(enc);
        Console.WriteLine($"{encoding.Name}: code 255 is {encoding.Glyphs[255]}");
        #endregion

        Assert.Equal(0.167, entry!.Slant);
        Assert.Equal("A", encoding.Glyphs[255]);
    }

    [Fact]
    public void TexFontLibrarySample()
    {
        string folder = Directory.CreateTempSubdirectory("egami-texmf").FullName;
        File.WriteAllBytes(System.IO.Path.Combine(folder, "sample.tfm"), SampleTfm());

        #region tex-library
        // The fonts of the installed TeX Live or MiKTeX, after any folders of your own.
        var library = new TexFontLibrary(new TexFontLibraryOptions { Folders = [folder] });
        if (library.TryGetFont("sample", out TexFont? font, size: 12))
        {
            switch (font.Kind)
            {
                case TexFontKind.Outline when font.TryGetGlyph('f', out ushort glyph):
                    Console.WriteLine($"{font.Typeface!.PostScriptName} glyph {glyph}");
                    break;
                case TexFontKind.Virtual:
                    Console.WriteLine($"made of {font.VirtualFont!.Fonts.Count} fonts");
                    break;
                case TexFontKind.Bitmap:
                    Console.WriteLine($"bitmaps at {font.BitmapResolution} dpi");
                    break;
                default:
                    Console.WriteLine($"metrics only, {font.Metrics.FamilyName}");
                    break;
            }
        }

        string? encodingFile = library.FindFile("8r.enc", TexFileKind.Encoding);
        #endregion

        Assert.NotNull(font);
        Assert.Equal(12, font.Size);
        Assert.True(encodingFile is null || File.Exists(encodingFile));
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void TexTypefaceSample()
    {
        string folder = Directory.CreateTempSubdirectory("egami-texmf").FullName;
        File.WriteAllBytes(System.IO.Path.Combine(folder, "sample.tfm"), SampleTfm());
        var glyphs = new Egami.Fonts.Tests.Type1.Type1Builder { Encoding = "/Encoding 256 array dup 102 /f put dup 111 /o put dup 11 /ff put readonly def" };
        foreach (string name in (string[])["f", "o", "ff"])
        {
            glyphs.Glyph(name, 0, 500, "hsbw", 100, 0, "rmoveto", 300, "hlineto", -150, 600, "rlineto", "closepath", "endchar");
        }

        File.WriteAllBytes(System.IO.Path.Combine(folder, "sample.pfb"), glyphs.ToPfb());
        File.WriteAllText(System.IO.Path.Combine(folder, "pdftex.map"), "sample Sample <sample.pfb\n");
        var library = new TexFontLibrary(new TexFontLibraryOptions { Folders = [folder], SearchInstalledTrees = false });

        #region tex-typeface
        if (library.TryGetFont("sample", out TexFont? font))
        {
            // An OpenType font with the TFM file's widths, ligatures and kerns: set, draw, subset and embed it like any other.
            Typeface face = font.ToTypeface();
            using Raster<Rgba8> image = Raster.Create(200, 60, Rgba8.White);
            using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
            {
                canvas.DrawText("off", new Vector2(10, 45), new Font(face, 40), Rgba8.Black);
            }

            // Where the typeface cannot do what TeX does, TexFontMetrics.Shape still does.
            Console.WriteLine(font.TypefaceLimits);
        }
        #endregion

        Assert.Equal(TexTypefaceLimits.None, font!.TypefaceLimits);
        Assert.Single(new Font(font.ToTypeface(), 10).Shape("ff").Glyphs.ToArray());
        Directory.Delete(folder, recursive: true);
    }

    // A made-up font of two letters and a ligature.
    private static byte[] SampleTfm()
    {
        var font = new Egami.Fonts.Tests.TeX.TfmBuilder { Family = "SAMPLE" };
        font.Characters("fo");
        font.Character(11); // ff, where TeX's text fonts have it
        font.Label('f').Ligature('f', 0, 11, skip: 128);
        font.Parameters.AddRange([0, Egami.Fonts.Tests.TeX.TfmBuilder.One / 3]);
        return font.Build();
    }
}
