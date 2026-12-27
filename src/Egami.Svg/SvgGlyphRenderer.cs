using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Operations;
using Egami.Pixels;
using Egami.Svg.Rendering;
using Egami.Svg.Values;

namespace Egami.Svg;

/// <summary>
/// Draws the glyphs of an OpenType SVG table (question 20): each glyph's document is read once per font and kept, and the
/// element <c>glyph</c><i>id</i> is drawn in the font's units, its origin on the baseline. Set it on
/// <see cref="CanvasOptions.ColorGlyphRenderer"/>; <see cref="SvgDocument.Rasterize{TPixel}(SvgRenderOptions?)"/> uses it already.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Svg.cs" region="svg-glyphs"/>
/// </example>
public sealed class SvgGlyphRenderer : IColorGlyphRenderer
{
    /// <summary>The most resolved glyph documents kept per face; past it (many text colors) they are read again.</summary>
    private const int MaxKept = 1024;

    /// <summary>The key of a document read with no text color; a color is never negative.</summary>
    private const int Uncolored = -1;

    private readonly ConditionalWeakTable<Typeface, ConcurrentDictionary<(ushort First, int Color), Glyphs?>> _documents = [];

    private SvgGlyphRenderer()
    {
    }

    /// <summary>Gets the renderer.</summary>
    public static SvgGlyphRenderer Instance { get; } = new();

    /// <inheritdoc/>
    public ColorGlyphFormats Formats => ColorGlyphFormats.Svg;

    /// <inheritdoc/>
    public bool TryDraw(Canvas canvas, Font font, ushort glyph, Matrix3x2 transform, Paint paint)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        Typeface face = font.EffectiveTypeface;
        if (!face.TryGetSvgDocument(glyph, out ReadOnlyMemory<byte> data, out ushort first, out _))
        {
            return false;
        }

        // currentColor and context-fill are the text's color (OpenType, the SVG table); its alpha fades the whole glyph.
        RgbaF32 color = paint is SolidPaint solid ? solid.Color : new RgbaF32(0, 0, 0, 1);
        ConcurrentDictionary<(ushort First, int Color), Glyphs?> kept = _documents.GetValue(face, _ => new());
        Glyphs? document = Kept(kept, (first, Uncolored), data, face.UnitsPerEm, null);
        int argb = Output.SvgNumbers.ColorValue(color.R, color.G, color.B);
        if (document is { Foreground: true })
        {
            document = Kept(kept, (first, argb), data, face.UnitsPerEm, argb);
        }

        if (document is null || !document.Nodes.TryGetValue("glyph" + glyph, out (SvgNode Node, Matrix3x2 Transform) found))
        {
            return false;
        }

        float scale = font.Size / face.UnitsPerEm;
        float opacity = Math.Clamp(paint is SolidPaint ? color.A * paint.Opacity : paint.Opacity, 0, 1);
        int count = canvas.Save();
        try
        {
            if (opacity < 1)
            {
                canvas.SaveLayer(new LayerOptions { Opacity = opacity });
            }

            canvas.Concat(found.Transform * Matrix3x2.CreateScale(scale) * transform);
            SvgRenderer.Draw(canvas, found.Node, SvgRenderOptions.Default);
        }
        finally
        {
            canvas.RestoreToCount(count);
        }

        return true;
    }

    /// <summary>A glyph document's rendered elements by id, with the transforms around them, and whether it takes the text's color.</summary>
    private sealed record Glyphs(Dictionary<string, (SvgNode Node, Matrix3x2 Transform)> Nodes, bool Foreground);

    private static Glyphs? Kept(ConcurrentDictionary<(ushort First, int Color), Glyphs?> kept, (ushort First, int Color) key, ReadOnlyMemory<byte> data, int unitsPerEm, int? color)
    {
        if (kept.TryGetValue(key, out Glyphs? found))
        {
            return found;
        }

        Glyphs? read = Read(data, unitsPerEm, color);
        return kept.Count < MaxKept ? kept.GetOrAdd(key, read) : read;
    }

    private static Glyphs? Read(ReadOnlyMemory<byte> data, int unitsPerEm, int? color)
    {
        try
        {
            SvgDocument document = SvgDocument.Load(new MemoryStream(data.ToArray()), new SvgLoadOptions { Fonts = new SvgFontOptions { UseSystemFonts = false } });
            // The viewport of a glyph document is the em square.
            Viewport(document.Root, "width", unitsPerEm);
            Viewport(document.Root, "height", unitsPerEm);
            if (color is int rgb)
            {
                document.Root.Attributes["color"] ??= string.Create(CultureInfo.InvariantCulture, $"#{rgb & 0xFFFFFF:x6}");
                document.OuterPaint = new Resolving.SvgContextPaint(
                    new SolidPaint(new RgbaF32((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, 1)), null);
            }

            Dictionary<string, (SvgNode, Matrix3x2)> nodes = new(StringComparer.Ordinal);
            if (document.RenderTree is SvgGroup root)
            {
                // Of the root's own transform the scale applies: what a viewBox of another size than the em asks for.
                Matrix3x2 scale = Matrix3x2.CreateScale(root.Transform.M11, root.Transform.M22);
                foreach (SvgNode child in root.Children)
                {
                    Collect(child, scale, nodes);
                }
            }

            bool foreground = document.Root.Descendants().Prepend(document.Root).Any(e =>
                e.Attributes.Any(a => TakesTextColor(a.Value)) || (e.Name == "style" && TakesTextColor(e.Text)));
            return new Glyphs(nodes, foreground);
        }
        catch (EgamiException)
        {
            return null;
        }
    }

    private static bool TakesTextColor(string value) =>
        value.Contains("currentColor", StringComparison.OrdinalIgnoreCase) || value.Contains("context-", StringComparison.OrdinalIgnoreCase);

    // A missing or percentage size of a glyph document's root is of the em.
    private static void Viewport(SvgElement root, string name, int unitsPerEm)
    {
        string? text = root.Attributes[name];
        SvgLength length = new(100, SvgUnit.Percent);
        if (text is null || (SvgLength.TryParse(text, out length) && length.IsPercent))
        {
            float size = text is null ? unitsPerEm : length.Of(unitsPerEm);
            root.Attributes[name] = size.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static void Collect(SvgNode node, Matrix3x2 outer, Dictionary<string, (SvgNode, Matrix3x2)> nodes)
    {
        if (node.Id is string id && id.StartsWith("glyph", StringComparison.Ordinal))
        {
            nodes.TryAdd(id, (node, outer));
        }

        if (node is SvgGroup group)
        {
            Matrix3x2 inner = node.Transform * outer;
            foreach (SvgNode child in group.Children)
            {
                Collect(child, inner, nodes);
            }
        }
    }
}
