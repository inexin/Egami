using Egami.Drawing;

namespace Egami.Svg.Resolving;

/// <summary>
/// What one load shares with the SVG images inside it: each image file is decoded or loaded once, and the large buffers it
/// keeps (decoded pixels, sampled meshes) stay within the context's MaxTotalBytes together.
/// </summary>
internal sealed class SvgLoadBudget(SafetyLimits limits)
{
    private long _bytes = limits.MaxTotalBytes;

    // How often an SVG image with something left out for its place may be loaded again for another place.
    private const int MaxReloads = 32;

    private Dictionary<Uri, (EncodedImage? Raster, string? Problem)>? _rasters;
    private Dictionary<Uri, (SvgDocument? Document, string? Problem)>? _documents;
    private int _reloads;

    /// <summary>The raster images by location: decoded, or the reason one cannot be.</summary>
    public Dictionary<Uri, (EncodedImage? Raster, string? Problem)> Rasters => _rasters ??= [];

    /// <summary>The SVG images by location: loaded, or the reason one cannot be.</summary>
    public Dictionary<Uri, (SvgDocument? Document, string? Problem)> Documents => _documents ??= [];

    /// <summary>How many SVG images were left out because of where they stood: a cycle or the nesting limit.</summary>
    public int Cuts { get; set; }

    /// <summary>
    /// Whether an SVG image loaded when <see cref="Cuts"/> was <paramref name="cutsBefore"/> serves every place: it does when
    /// nothing inside it was left out since, and also once documents have been loaded again often enough.
    /// </summary>
    public bool Keeps(int cutsBefore) => Cuts == cutsBefore || ++_reloads > MaxReloads;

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
