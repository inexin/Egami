using System.Numerics;

using Egami.Drawing;
using Egami.Operations;
using Egami.Svg.Reading;
using Egami.Svg.Styling;
using Egami.Svg.Values;

namespace Egami.Svg.Resolving;

internal sealed partial class SvgResolver
{
    /// <summary>How deep SVG images may hold SVG images; deeper ones are not drawn.</summary>
    private const int MaxImageDepth = 8;

    private Dictionary<string, (EncodedImage? Raster, SvgDocument? Document, string? Problem)>? _images;
    private long _imagesDrawn;

    /// <summary>
    /// An image: a raster through Egami's decoders, or an SVG document drawn as a group (question 6: data: URIs always, other
    /// URIs only through the resolver). A missing width or height takes the image's own size, keeping its aspect ratio; the
    /// image is placed by preserveAspectRatio and clipped to its viewport.
    /// </summary>
    private SvgImage? Image(SvgElement element, SvgStyle style, in SvgContext context)
    {
        if (!style.Visible)
        {
            return null;
        }

        string? href = Href(element);
        if (string.IsNullOrWhiteSpace(href))
        {
            return null;
        }

        // Each copy of an element asks for the same text: the file is opened and read once, and what failed stays failed.
        if (!(_images ??= new(ReferenceEqualityComparer.Instance)).TryGetValue(href, out (EncodedImage? Raster, SvgDocument? Document, string? Problem) loaded))
        {
            _images[href] = loaded = LoadImage(element, href);
        }

        // Reported at every use: a silent measuring pass, which drops what it reports, may have been the one to load it.
        Report(element, loaded.Problem);
        (EncodedImage? raster, SvgDocument? document, _) = loaded;
        RectF view;
        if (raster is not null)
        {
            view = new RectF(0, 0, raster.Width, raster.Height);
        }
        else if (document is not null)
        {
            // What every copy of an SVG image draws counts, through the images inside it.
            if (_imagesDrawn + document.DrawnElements > _limits.MaxElements)
            {
                _report.Warn("Svg.ImageNotLoaded", $"SVG images draw more than {_limits.MaxElements:N0} elements; the image \"{SvgGeometry.Clip(href)}\" is not drawn.", element);
                return null;
            }

            _imagesDrawn += document.DrawnElements;

            // The document's tree already maps its viewBox to its size.
            view = new RectF(0, 0, document.Size.X, document.Size.Y);
        }
        else
        {
            return null;
        }

        if (!(view.Width > 0 && view.Height > 0))
        {
            return null;
        }

        Vector2 intrinsic = view.Size;
        _geometryStyle = (element, style.Css);
        float x = _geometry.Length(element, "x", context.Lengths, SvgAxis.X, 0);
        float y = _geometry.Length(element, "y", context.Lengths, SvgAxis.Y, 0);
        float? w = _geometry.Auto(element, "width", context.Lengths, SvgAxis.X);
        float? h = _geometry.Auto(element, "height", context.Lengths, SvgAxis.Y);
        float width = w ?? (h is float hh ? hh * intrinsic.X / intrinsic.Y : intrinsic.X);
        float height = h ?? (w is float ww ? ww * intrinsic.Y / intrinsic.X : intrinsic.Y);
        if (!(width > 0 && height > 0) || !SvgLimits.IsSane(new RectF(x, y, width, height)))
        {
            return null;
        }

        RectF viewport = new(x, y, width, height);
        SvgAspectRatio aspect = Aspect(element);
        Matrix3x2 fit = aspect.Transform(view, viewport);
        RectF destination = new(fit.M31 + (view.X * fit.M11), fit.M32 + (view.Y * fit.M22), view.Width * fit.M11, view.Height * fit.M22);
        SvgImage image = new()
        {
            Raster = raster,
            Document = document,
            Source = view,
            Destination = destination,
            ClipRect = aspect.Slice || document is not null ? viewport : null,
            Sampling = style.ImageRendering == SvgStyle.SamplingKind.Pixelated ? new SamplingOptions { Filter = ResampleFilter.Nearest } : null,
            Bounds = viewport,
        };
        return Decorate(image with { Transform = ElementTransform(element, style, viewport, context.Lengths) }, element, style, context);
    }

    /// <summary>The raster or SVG document an image's href holds, or neither (reported) when it cannot be drawn.</summary>
    private (EncodedImage? Raster, SvgDocument? Document, string? Problem) LoadImage(SvgElement element, string href)
    {
        byte[]? data = SvgResources.Open(href, _options, out Uri? location, out string? problem);
        if (data is null)
        {
            return (null, null, $"The image \"{SvgGeometry.Clip(href)}\" was not loaded: {problem}");
        }

        if (SvgResources.LooksLikeSvg(data))
        {
            (SvgDocument? document, string? unread) = LoadDocument(href, data, location);
            return (null, document, unread);
        }

        (EncodedImage? raster, string? undecoded) = LoadRaster(href, data, location);
        return (raster, null, undecoded);
    }

    private (SvgDocument? Document, string? Problem) LoadDocument(string href, byte[] data, Uri? location)
    {
        if (_options.ImageDepth >= MaxImageDepth)
        {
            Budget.Cuts++;
            return (null, $"SVG images nest more than {MaxImageDepth} deep; the image \"{SvgGeometry.Clip(href)}\" is not drawn.");
        }

        List<Uri> chain = [.. _options.ImageChain];
        if (_options.BaseUri is Uri self)
        {
            chain.Add(self);
        }

        if (location is not null && chain.Contains(location))
        {
            Budget.Cuts++;
            return (null, $"The SVG image \"{SvgGeometry.Clip(href)}\" is a document that holds it; it is not drawn again.");
        }

        if (location is not null && Budget.Documents.TryGetValue(location, out (SvgDocument? Document, string? Problem) known))
        {
            return known;
        }

        int cuts = Budget.Cuts;
        try
        {
            SvgDocument document = SvgDocument.Load(
                new MemoryStream(data), _options with { BaseUri = location, ImageDepth = _options.ImageDepth + 1, ImageChain = chain, Strict = false, Budget = Budget });
            if (location is not null && Budget.Keeps(cuts))
            {
                Budget.Documents[location] = (document, null);
            }

            return (document, null);
        }
        catch (EgamiException e)
        {
            string problem = $"The SVG image \"{SvgGeometry.Clip(href)}\" cannot be read: {e.Message}";
            if (location is not null)
            {
                Budget.Documents[location] = (null, problem);
            }

            return (null, problem);
        }
    }

    private (EncodedImage? Raster, string? Problem) LoadRaster(string href, byte[] data, Uri? location)
    {
        if (location is not null && Budget.Rasters.TryGetValue(location, out (EncodedImage? Raster, string? Problem) known))
        {
            return known;
        }

        try
        {
            EncodedImage raster = EncodedImage.Load(data, _options.EffectiveContext);

            // Every decoded image stays in the tree, so together they stay within MaxTotalBytes.
            if (!Budget.CanAllocate((long)raster.Width * raster.Height * 4))
            {
                return Refused(location, TooManyPixels(href));
            }

            // Decoded now (and kept for drawing), so damaged data is reported here and drawing never meets it.
            Raster decoded = raster.Decode();
            if (!Budget.TryAllocate((long)decoded.Width * decoded.Height * decoded.Layout.BytesPerPixel * decoded.FrameCount))
            {
                return Refused(location, TooManyPixels(href));
            }

            if (location is not null)
            {
                Budget.Rasters[location] = (raster, null);
            }

            return (raster, null);
        }
        catch (EgamiException e)
        {
            return Refused(location, $"The image \"{SvgGeometry.Clip(href)}\" cannot be decoded: {e.Message}");
        }
    }

    /// <summary>Remembers why a raster cannot be drawn, so its file is not decoded again.</summary>
    private (EncodedImage? Raster, string? Problem) Refused(Uri? location, string problem)
    {
        if (location is not null)
        {
            Budget.Rasters[location] = (null, problem);
        }

        return (null, problem);
    }

    private void Report(SvgElement element, string? problem)
    {
        if (problem is not null)
        {
            _report.Warn("Svg.ImageNotLoaded", problem, element);
        }
    }

    private static string TooManyPixels(string href) =>
        $"The decoded images are larger together than the context's MaxTotalBytes; the image \"{SvgGeometry.Clip(href)}\" is not drawn.";
}
