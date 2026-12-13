using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Substitutes;
using Egami.Formats;
using Egami.Metafiles;
using Egami.Pixels;

namespace Egami.DocSamples;

[Collection("Samples")]
public class Metafiles
{
    private static string Chart => System.IO.Path.Combine(AppContext.BaseDirectory, "images", "chart.emf");

    [Fact]
    public void RasterizeAnEmf()
    {
        string output = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"egami-doc-{Guid.NewGuid():N}.png");
        string path = Chart;
        try
        {
            #region metafile-to-png
            // WMF, EMF and EMF+ alike, and the gzip forms WMZ and EMZ.
            Metafile chart = Metafile.Load(path);
            Console.WriteLine($"{chart.Kind}, {chart.Size.X} by {chart.Size.Y} points");

            // At twice the screen's resolution, over white; text uses the installed fonts.
            using Raster<Rgba8> image = chart.Rasterize<Rgba8>(new MetafileRenderOptions
            {
                Dpi = 192,
                Background = new RgbaF32(1, 1, 1, 1),
            });
            image.Save(output);
            #endregion
            Assert.True(File.Exists(output));
        }
        finally
        {
            File.Delete(output);
        }
    }

    [Fact]
    public void DrawOntoACanvas()
    {
        string path = Chart;
        #region metafile-draw
        Metafile picture = Metafile.Load(path);

        // The frame is stretched to the box, as Word stretches a picture to its frame. The same calls draw on a PDF page.
        using Raster<Rgba8> page = Raster.Create<Rgba8>(400, 300);
        using RasterCanvas<Rgba8> canvas = page.CreateCanvas();
        canvas.Clear(new RgbaF32(1, 1, 1, 1));
        picture.Draw(canvas, new RectF(50, 50, 300, 200));
        #endregion
        Assert.NotEqual(page.GetPixel(5, 5), page.GetPixel(80, 80));
    }

    [Fact]
    public void LoadThroughRasterLoad()
    {
        string path = Chart;
        #region metafile-format
        // Register the format once; Raster.Load then draws metafiles at their own size at 96 DPI.
        EgamiContext context = EgamiContext.Default.WithFormat(MetafileFormat.Info);
        using Raster raster = Raster.Load(path, context);
        RasterInfo info = Raster.Probe(path, context); // the size from the header, nothing drawn

        // MetafileDecodeOptions sets the resolution; Raster.Load then draws at that DPI.
        using Raster sharp = Raster.Load(path, context, new MetafileDecodeOptions { Dpi = 300 });
        #endregion
        Assert.Equal(raster.Width, info.Width);
    }

    [Fact]
    public void FontSubstitutes()
    {
        string path = Chart;
        #region metafile-fonts
        // Faces the machine lacks: the built-in table maps Calibri to Carlito, Arial to Liberation Sans and so on; add your own.
        Metafile picture = Metafile.Load(path);
        using Raster<Rgba8> image = picture.Rasterize<Rgba8>(new MetafileRenderOptions
        {
            FontSubstitutions = new Dictionary<string, string> { ["Segoe UI"] = "Noto Sans" },
            Antialias = false, // GDI's own aliased look, for comparing with Windows
        });
        #endregion
        Assert.True(image.Width > 0);
    }

    [Fact]
    public void BundledSubstitutes()
    {
        string path = Chart;
        #region metafile-substitutes
        // The same pictures on a machine without Arial or Calibri: the bundled substitutes first, then the installed fonts.
        var fonts = new FontCollection();
        foreach (FontFamily family in SubstituteFonts.Collection)
        {
            foreach (Typeface face in family.Faces)
            {
                fonts.Add(face);
            }
        }

        fonts.AddSystemFonts();
        using Raster<Rgba8> image = Metafile.Load(path).Rasterize<Rgba8>(new MetafileRenderOptions { Fonts = fonts });
        #endregion
        Assert.True(image.Width > 0);
    }

    [Fact]
    public void LimitTheLoad()
    {
        byte[] bytes = File.ReadAllBytes(Chart);
        #region metafile-limits
        // Untrusted files: the context's limits bound the file size and what EMZ and WMZ inflate to; a record that runs past
        // the end is skipped with a warning, and what came before it plays.
        MetafileLoadOptions options = new()
        {
            Context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 16 << 20 } },
        };
        Metafile picture = Metafile.Load(new MemoryStream(bytes), options);
        if (picture.Kind is MetafileKind.EmfPlusDual or MetafileKind.EmfPlusOnly)
        {
            Console.WriteLine("Drawn by its EMF+ records, as GDI+ draws it.");
        }
        #endregion
        Assert.Equal(MetafileKind.Emf, picture.Kind);
    }

    [Fact]
    public void LoadFromBytes()
    {
        byte[] bytes = File.ReadAllBytes(Chart);
        #region metafile-bytes
        // A picture taken out of a document, already in memory: no stream needed.
        Metafile picture = Metafile.Load(bytes);
        using Raster<Rgba8> page = Raster.Create<Rgba8>(200, 150);
        using RasterCanvas<Rgba8> canvas = page.CreateCanvas();
        picture.Draw(canvas, new RectF(0, 0, 200, 150));
        #endregion
        Assert.Equal(MetafileKind.Emf, picture.Kind);
    }

    [Fact]
    public void EveryPictureOfACgm()
    {
        // Two pictures, each one line: BEGIN METAFILE, then BEGIN PICTURE, its body, a POLYLINE and END PICTURE, twice.
        byte[] picture = [0x00, 0x62, 0x01, (byte)'p', 0x00, 0x80, 0x40, 0x28, 0, 0, 0, 0, 0, 100, 0, 100, 0x00, 0xA0];
        byte[] bytes = [0x00, 0x22, 0x01, (byte)'m', .. picture, .. picture, 0x00, 0x40];
        #region metafile-pictures
        // A CGM may hold several pictures; LoadAll gives a Metafile for each, to size and draw on its own.
        IReadOnlyList<Metafile> pictures = Metafile.LoadAll(bytes);
        foreach (Metafile one in pictures)
        {
            using Raster<Rgba8> image = one.Rasterize<Rgba8>(new MetafileRenderOptions { Width = 320 });
            Console.WriteLine($"{one.Size.X} by {one.Size.Y} points, {one.Warnings.Count} warnings");
        }
        #endregion
        Assert.Equal(2, pictures.Count);
    }

    // A CGM in the clear text encoding: a layer holding one part with a link, and a layer that is switched off.
    private static readonly byte[] s_drawing = System.Text.Encoding.Latin1.GetBytes(
        """
        BEGMF 'pump'; mfversion 4; BEGPIC 'sheet 1'; colrmode direct; vdcext (0,0) (200,200); BEGPICBODY; intstyle solid;
        BEGAPS 'parts' 'layer' STLIST; APSATTR 'layername' "14 1 'Parts'"; BEGAPSBODY;
        BEGAPS 'p7' 'grobject' STLIST; APSATTR 'name' "14 1 'Pump'"; APSATTR 'linkuri' "14 3 'parts.html#p7' 'Pump' '_blank'";
        APSATTR 'region' "11 1 1 16 4 20 20 80 80"; BEGAPSBODY; fillcolr 0 102 204; rect (20,20) (80,80); ENDAPS; ENDAPS;
        BEGAPS 'notes' 'layer' STLIST; APSATTR 'layername' "14 1 'Notes'"; APSATTR 'visibility' "14 1 'off'"; BEGAPSBODY;
        fillcolr 255 0 0; circle (140,140) 30; ENDAPS;
        ENDPIC; ENDMF;
        """);

    [Fact]
    public void ReadTheObjectsOfACgm()
    {
        byte[] bytes = s_drawing;
        #region metafile-objects
        // A CGM's application structures, as WebCGM uses them: hotspots with their links, and layers.
        Metafile picture = Metafile.Load(bytes);
        foreach (MetafileObject part in picture.Objects)
        {
            Console.WriteLine($"{part.Type} {part.Id}, layer {part.LayerName}, visible {part.IsVisible}");
            foreach (MetafileLink link in part.Links)
            {
                // The area is in the frame's points; without a region the object's area is what it draws.
                Console.WriteLine($"  {link.Uri} at {part.Region?.Bounds}");
            }
        }
        #endregion
        Assert.Equal(["parts", "p7", "notes"], picture.Objects.Select(o => o.Id));
        Assert.Equal("Parts", picture.Objects[1].LayerName);
        Assert.False(picture.Objects[2].IsVisible);
        Assert.Equal(new RectF(15, 90, 45, 45), picture.Objects[1].Region!.Bounds);
    }

    [Fact]
    public void LoadACgmThroughRasterLoad()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"egami-doc-{Guid.NewGuid():N}.cgm");
        File.WriteAllBytes(path, s_drawing);
        try
        {
            #region metafile-cgm
            // The same registration as for WMF and EMF; .cgm files of either encoding are detected by their first element.
            EgamiContext context = EgamiContext.Default.WithFormat(MetafileFormat.Info);
            using Raster<Rgba8> sheet = Raster.Load<Rgba8>(path, context);

            // What a hidden layer holds is not drawn.
            Console.WriteLine($"{sheet.Width} by {sheet.Height}");
            #endregion
            Assert.Equal((200, 200), (sheet.Width, sheet.Height));
            Assert.Equal(new Rgba8(0, 102, 204, 255), sheet.GetPixel(50, 150));
            Assert.Equal(0, sheet.GetPixel(140, 60).A);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PlayTheGdiPart()
    {
        string path = Chart;
        #region metafile-gdi
        // A dual EMF+ file plays its EMF+ records by default, as Office and GDI+ do; Gdi plays only the GDI records, as
        // programs without GDI+ draw it.
        Metafile picture = Metafile.Load(path);
        using Raster<Rgba8> gdi = picture.Rasterize<Rgba8>(new MetafileRenderOptions { Playback = MetafilePlayback.Gdi });
        #endregion
        Assert.True(gdi.Width > 0);
    }

    [Fact]
    public void WriteAnEmf()
    {
        string output = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"egami-doc-{Guid.NewGuid():N}.emf");
        try
        {
            #region emf-canvas
            // A dual EMF+ file at 96 DPI, 300 by 200 pixels: Office and GDI+ play the EMF+ records, older programs the GDI ones.
            // Text is written as text (the font's name, glyph indices and positions) rather than outlines.
            Font font = new(Typeface.FromFile(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSans-Regular.ttf")), 16);
            using (FileStream stream = File.Create(output))
            using (EmfCanvas emf = new(stream, 300, 200, new EmfWriteOptions { Description = "Sales chart", Text = EmfText.Glyphs }))
            {
                // A linear gradient is an EMF+ gradient brush, and GDI gradient fills in the GDI copy.
                emf.FillRect(new RectF(20, 20, 260, 160), new LinearGradient(new Vector2(0, 20), new Vector2(0, 180), new RgbaF32(1, 1, 1, 1), new RgbaF32(0.86f, 0.91f, 0.96f, 1)));
                emf.DrawLine(new Vector2(40, 160), new Vector2(260, 60), new Stroke(3) { Cap = LineCap.Round }, new Rgba8(0, 102, 204, 255));
                emf.FillOval(new RectF(250, 50, 20, 20), new Rgba8(204, 51, 0, 255));
                emf.DrawText("Sales", new Vector2(30, 45), font, new SolidPaint(new Rgba8(30, 30, 30, 255)));
                foreach (EgamiDiagnostic warning in emf.Warnings)
                {
                    Console.WriteLine(warning.Message); // anything drawn as an image instead
                }
            }

            Metafile written = Metafile.Load(output);
            #endregion
            Assert.Equal(MetafileKind.EmfPlusDual, written.Kind);
        }
        finally
        {
            File.Delete(output);
        }
    }

    [Fact]
    public void WriteWithFallbacks()
    {
        using MemoryStream stream = new();
        #region emf-fallback
        // EMF+ records only (no GDI copy), compressed as EMZ, with images of what EMF+ cannot draw at twice the resolution.
        EmfWriteOptions options = new() { Kind = MetafileKind.EmfPlusOnly, Compress = true, FallbackScale = 2 };
        using (EmfCanvas emf = new(stream, 200, 200, options))
        {
            emf.FillRect(new RectF(10, 10, 180, 80), new Rgba8(0, 102, 204, 255)); // a vector
            SweepGradient sweep = new(new Vector2(100, 150), new GradientStop(0, new Rgba8(255, 0, 0, 255)), new GradientStop(1, new Rgba8(0, 0, 255, 255)));
            emf.FillOval(new RectF(60, 110, 80, 80), sweep); // EMF+ has no sweep gradient: an image of the call

            // One Metafile.FallbackImage warning per kind of call drawn as an image.
            foreach (EgamiDiagnostic warning in emf.Warnings)
            {
                Console.WriteLine($"{warning.Id}: {warning.Message}");
            }

            Assert.Single(emf.Warnings, w => w.Id == "Metafile.FallbackImage");
        }
        #endregion

        Assert.Equal(MetafileKind.EmfPlusOnly, Metafile.Load(stream.ToArray()).Kind);
    }

    [Fact]
    public void WriteAnImageForGdiPlus()
    {
        using MemoryStream stream = new();
        #region emf-plus-image
        using Raster<Rgba8> image = Raster.Create(16, 16, new Rgba8(0, 102, 204, 255));

        // For GDI+: a copy with a one-pixel transparent border, its source moved half a pixel, so GDI+ samples it as Egami does.
        using Raster<Rgba8> bordered = Raster.Create<Rgba8>(18, 18);
        for (int y = 0; y < image.Height; y++)
        {
            image.Row(y).CopyTo(bordered.Row(y + 1)[1..]);
        }

        using (EmfCanvas emf = new(stream, 64, 64))
        {
            // The GDI part draws the image as it is; the EMF+ part draws the bordered copy.
            emf.DrawImage(image, new RectF(0, 0, 16, 16), new RectF(8, 8, 48, 48), bordered, new RectF(1.5f, 1.5f, 16, 16));
        }
        #endregion

        Assert.Equal(MetafileKind.EmfPlusDual, Metafile.Load(stream.ToArray()).Kind);
    }
}
