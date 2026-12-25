using Egami.Drawing;

namespace Egami.Svg.Resolving;

/// <summary>
/// What one load shares with the SVG images inside it: each image file is decoded or loaded once, and the large buffers it
/// keeps (decoded pixels, sampled meshes) stay within the context's MaxTotalBytes together.
/// </summary>
internal sealed class SvgLoadBudget(SafetyLimits limits)
{
    private long _bytes = limits.MaxTotalBytes;
    private Dictionary<Uri, EncodedImage>? _rasters;
    private Dictionary<Uri, SvgDocument>? _documents;

    /// <summary>The raster images decoded so far, by location.</summary>
    public Dictionary<Uri, EncodedImage> Rasters => _rasters ??= [];

    /// <summary>The SVG images loaded so far, by location.</summary>
    public Dictionary<Uri, SvgDocument> Documents => _documents ??= [];

    /// <summary>Whether <paramref name="bytes"/> more could be taken.</summary>
    public bool CanAllocate(long bytes) => bytes <= _bytes;

    /// <summary>Takes bytes of a buffer the load keeps; false, taking nothing, when they do not fit.</summary>
    public bool TryAllocate(long bytes)
    {
        if (bytes > _bytes)
        {
            return false;
        }

        _bytes -= bytes;
        return true;
    }
}
