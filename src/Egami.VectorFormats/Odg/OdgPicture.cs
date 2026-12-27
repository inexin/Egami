using System.IO.Compression;
using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Metafiles;
using Egami.Pixels;
using Egami.Svg;
using Egami.VectorFormats.Rendering;

namespace Egami.VectorFormats.Odg;

/// <summary>
/// A picture a drawing holds: a raster read by core Egami, an SVG drawn by Egami.Svg, or a WMF or EMF played by Egami.Metafiles.
/// Vector pictures stay vectors on PDF and SVG canvases.
/// </summary>
internal abstract class OdgPicture
{
    /// <summary>Gets the picture's own size in points.</summary>
    public abstract Vector2 Size { get; }

    /// <summary>Gets the bytes of the pixels the picture keeps decoded; 0 for a vector picture.</summary>
    public long DecodedBytes => AsRaster() is { } raster ? (long)raster.Width * raster.Height * 4 : 0;

    /// <summary>
    /// Reads a picture, or returns null and warns when it is no picture this package reads. Vector formats are told by their
    /// first bytes; everything else goes to core Egami's formats in <paramref name="context"/>. A raster whose pixels would
    /// take more than <paramref name="room"/> bytes is left out before it is decoded.
    /// </summary>
    public static OdgPicture? Read(byte[] data, string name, EgamiContext context, OdgReport report, long room)
    {
        try
        {
            ReadOnlySpan<byte> head = data.AsSpan(0, Math.Min(data.Length, 1024));
            if (LooksLikeSvg(head) || (head is [0x1F, 0x8B, ..] && LooksLikeSvg(Gunzip(data))))
            {
                SvgLoadOptions options = new() { Context = context with { Diagnostics = null } };
                return new SvgPicture(data, options, SvgDocument.Load(new MemoryStream(data, writable: false), options));
            }

            if (MetafileFormat.Info.Matches(head))
            {
                Metafile metafile = Metafile.Load(data, new MetafileLoadOptions { Context = context with { Diagnostics = null } });
                return new MetafilePicture(metafile);
            }

            Formats.RasterInfo info = Raster.Probe(data, context with { Diagnostics = null });
            if ((long)info.Width * info.Height * 4 > room)
            {
                report.Warn("Odg.PictureSkipped", $"The picture {name} is left out: the drawing's pictures together would pass the MaxTotalBytes limit.");
                return null;
            }

            Raster<Rgba8> raster = Raster.Load<Rgba8>(data, context with { Diagnostics = null }, new Formats.ReaderOptions { Frames = ..1 });
            return new RasterPicture(raster);
        }
        catch (EgamiException e)
        {
            report.Warn("Odg.PictureSkipped", $"The picture {name} could not be read and is left out: {e.Message}");
            return null;
        }
    }

    /// <summary>Draws the part <paramref name="crop"/> (shares of the picture, or null for all of it) into <paramref name="destination"/>.</summary>
    public abstract void Draw(Canvas canvas, RectF destination, RectF? crop, Paint? paint, OdgRenderContext render);

    private static bool LooksLikeSvg(ReadOnlySpan<byte> head)
    {
        if (head is [0xEF, 0xBB, 0xBF, ..])
        {
            head = head[3..];
        }

        head = head.TrimStart(" \t\r\n"u8);
        return head.StartsWith("<"u8) && head.IndexOf("<svg"u8) >= 0;
    }

    private static byte[] Gunzip(byte[] data)
    {
        try
        {
            using GZipStream inflate = new(new MemoryStream(data, writable: false), CompressionMode.Decompress);
            byte[] start = new byte[1024];
            int total = 0, read;
            while (total < start.Length && (read = inflate.Read(start, total, start.Length - total)) > 0)
            {
                total += read;
            }

            return start[..total];
        }
        catch (InvalidDataException)
        {
            return [];
        }
    }

    /// <summary>Draws a vector picture's crop: the whole picture scaled up so the crop fills the destination, clipped to it.</summary>
    protected static void DrawVector(Canvas canvas, RectF destination, RectF? crop, Paint? paint, Action<Canvas, RectF> draw)
    {
        RectF box = destination;
        int count = canvas.Save();
        try
        {
            if (crop is RectF c && c.Width > 0 && c.Height > 0)
            {
                canvas.ClipRect(destination);
                float w = destination.Width / c.Width, h = destination.Height / c.Height;
                box = new RectF(destination.X - (c.X * w), destination.Y - (c.Y * h), w, h);
            }

            if (paint is { Opacity: < 1 })
            {
                canvas.SaveLayer(paint.Opacity);
            }

            draw(canvas, box);
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }

    /// <summary>A raster picture.</summary>
    private sealed class RasterPicture(Raster<Rgba8> raster) : OdgPicture
    {
        public override Vector2 Size
        {
            get
            {
                // The picture's own resolution, else 96 DPI, as office programs size a picture without one.
                double dpiX = 96, dpiY = 96;
                if (raster.Metadata.Resolution is { } resolution && resolution.Unit != Metadata.ResolutionUnit.None)
                {
                    Metadata.Resolution perInch = resolution.ToPerInch();
                    if (perInch.X > 1 && perInch.Y > 1)
                    {
                        (dpiX, dpiY) = (perInch.X, perInch.Y);
                    }
                }

                return new Vector2((float)(raster.Width * 72 / dpiX), (float)(raster.Height * 72 / dpiY));
            }
        }

        public Raster<Rgba8> Raster => raster;

        public override void Draw(Canvas canvas, RectF destination, RectF? crop, Paint? paint, OdgRenderContext render)
        {
            RectF source = new(0, 0, raster.Width, raster.Height);
            if (crop is RectF c && c.Width > 0 && c.Height > 0)
            {
                source = new RectF(c.X * raster.Width, c.Y * raster.Height, c.Width * raster.Width, c.Height * raster.Height);
            }

            canvas.DrawImage(raster, source, destination, null, paint);
        }
    }

    /// <summary>An SVG picture, stretched to where it is drawn as every other picture is.</summary>
    private sealed class SvgPicture(byte[] data, SvgLoadOptions options, SvgDocument svg) : OdgPicture
    {
        private (FontCollection Fonts, SvgDocument Svg)? _withFonts;

        // The document's size is in CSS pixels, 96 to the inch.
        public override Vector2 Size => svg.Size * (72f / 96);

        public override void Draw(Canvas canvas, RectF destination, RectF? crop, Paint? paint, OdgRenderContext render)
        {
            SvgDocument document = WithFonts(render.Options.Fonts);
            DrawVector(canvas, destination, crop, paint, (c, box) =>
            {
                Vector2 size = document.Size;
                if (!(size.X > 0 && size.Y > 0))
                {
                    return;
                }

                c.Concat(Matrix3x2.CreateScale(box.Width / size.X, box.Height / size.Y) * Matrix3x2.CreateTranslation(box.X, box.Y));
                document.Draw(c, new RectF(0, 0, size.X, size.Y));
            });
        }

        // A document finds its fonts as it is loaded, so one drawn with the app's fonts is loaded again with them.
        private SvgDocument WithFonts(FontCollection? fonts)
        {
            if (fonts is null)
            {
                return svg;
            }

            lock (options)
            {
                if (_withFonts is not { } made || made.Fonts != fonts)
                {
                    SvgFontOptions own = new() { Collection = fonts, UseSystemFonts = false };
                    made = (fonts, SvgDocument.Load(new MemoryStream(data, writable: false), options with { Fonts = own }));
                    _withFonts = made;
                }

                return made.Svg;
            }
        }
    }

    /// <summary>A WMF or EMF picture.</summary>
    private sealed class MetafilePicture(Metafile metafile) : OdgPicture
    {
        public override Vector2 Size => metafile.Size;

        public override void Draw(Canvas canvas, RectF destination, RectF? crop, Paint? paint, OdgRenderContext render) =>
            DrawVector(canvas, destination, crop, paint, (c, box) => metafile.Draw(c, box, render.MetafileOptions));
    }

    /// <summary>A picture of a raster already decoded, such as a CorelDRAW bitmap.</summary>
    public static OdgPicture FromRaster(Raster<Rgba8> raster) => new RasterPicture(raster);

    /// <summary>A picture drawn from items, whose page points <paramref name="bounds"/> covers, such as a CorelDRAW vector pattern.</summary>
    public static OdgPicture FromItems(IReadOnlyList<OdgItem> items, RectF bounds) => new ItemsPicture(items, bounds);

    /// <summary>Items drawn into the destination: their bounds stretched to it, and clipped to it.</summary>
    private sealed class ItemsPicture(IReadOnlyList<OdgItem> items, RectF bounds) : OdgPicture
    {
        public override Vector2 Size => new(bounds.Width, bounds.Height);

        public override void Draw(Canvas canvas, RectF destination, RectF? crop, Paint? paint, OdgRenderContext render) =>
            DrawVector(canvas, destination, crop, paint, (c, box) =>
            {
                if (!(bounds.Width > 0 && bounds.Height > 0))
                {
                    return;
                }

                c.ClipRect(box);
                c.Concat(Matrix3x2.CreateTranslation(-bounds.X, -bounds.Y) * Matrix3x2.CreateScale(box.Width / bounds.Width, box.Height / bounds.Height) * Matrix3x2.CreateTranslation(box.X, box.Y));
                OdgPainter.PaintItems(c, items, render, 1);
            });
    }

    /// <summary>Gets the raster of a raster picture, for bitmap fills; null for vector pictures.</summary>
    public Raster<Rgba8>? AsRaster() => (this as RasterPicture)?.Raster;
}
