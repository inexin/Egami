using Egami.Operations;

namespace Egami;

/// <content>Fitting the planes inside a box.</content>
public abstract partial class YuvRaster
{
    /// <summary>
    /// Returns a new raster scaled to fit inside <paramref name="width"/> × <paramref name="height"/> with its aspect ratio kept,
    /// as <see cref="RasterOps.Fit"/> does for a <see cref="Raster{TPixel}"/>, plane by plane as
    /// <see cref="Resize(int, int, ResampleFilter)"/> scales. The size is <see cref="FitSize"/>'s: one side matches the box and
    /// the other is no larger, each rounded to a multiple of <paramref name="divisibleBy"/>, as video encoders want (2 for 4:2:0
    /// H.264 and HEVC). When that is this raster's size the planes are copied exactly.
    /// </summary>
    /// <param name="width">The width of the box, at least <paramref name="divisibleBy"/>.</param>
    /// <param name="height">The height of the box, at least <paramref name="divisibleBy"/>.</param>
    /// <param name="filter">The resampling kernel. Defaults to <see cref="ResampleFilter.Bicubic"/>.</param>
    /// <param name="enlarge">Whether a raster smaller than the box is enlarged. Pass <see langword="false"/> to only scale down.</param>
    /// <param name="divisibleBy">What both sides of the result are a multiple of, 1 (the default) or more.</param>
    /// <returns>The new raster, with a copy of the metadata. The caller must dispose it.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="divisibleBy"/> is less than 1, or a box side is less than it.</exception>
    /// <exception cref="LimitExceededException">The new raster breaks the context's <see cref="SafetyLimits"/>.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/PlanarYuv.cs" region="fit"/>
    /// </example>
    public YuvRaster Fit(int width, int height, ResampleFilter filter = ResampleFilter.Bicubic, bool enlarge = true, int divisibleBy = 1) =>
        FitCore(width, height, filter, enlarge, divisibleBy);

    /// <summary>
    /// Returns the size <see cref="Fit"/> scales a <paramref name="source"/>-sized picture to, so a pipeline can create the
    /// encoder, or a raster for <see cref="ResizeTo"/>, before the first frame: the largest size inside
    /// <paramref name="width"/> × <paramref name="height"/> with the source's aspect ratio, as
    /// <see cref="RasterOps.Fit"/> computes it, then each side rounded to the nearest multiple of
    /// <paramref name="divisibleBy"/> that stays inside the box (and, without <paramref name="enlarge"/>, inside the source).
    /// </summary>
    /// <param name="source">The picture's size, for example a video track's <c>Width</c> and <c>Height</c>.</param>
    /// <param name="width">The width of the box, at least <paramref name="divisibleBy"/>.</param>
    /// <param name="height">The height of the box, at least <paramref name="divisibleBy"/>.</param>
    /// <param name="enlarge">Whether a picture smaller than the box is enlarged.</param>
    /// <param name="divisibleBy">What both sides are a multiple of, 1 (the default) or more. A source side smaller than it is kept at it.</param>
    /// <returns>The fitted size.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A source side is less than 1, <paramref name="divisibleBy"/> is less than 1, or a box side is less than it.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/PlanarYuv.cs" region="fit"/>
    /// </example>
    public static Size FitSize(Size source, int width, int height, bool enlarge = true, int divisibleBy = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(source.Width, 1, nameof(source));
        ArgumentOutOfRangeException.ThrowIfLessThan(source.Height, 1, nameof(source));
        ArgumentOutOfRangeException.ThrowIfLessThan(divisibleBy, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, divisibleBy);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, divisibleBy);
        double fit = Math.Min((double)width / source.Width, (double)height / source.Height);
        if (!enlarge && fit >= 1)
        {
            fit = 1;
        }

        int w = Math.Clamp((int)Math.Round(source.Width * fit), 1, width);
        int h = Math.Clamp((int)Math.Round(source.Height * fit), 1, height);
        return new Size(Multiple(w, width, enlarge ? width : source.Width), Multiple(h, height, enlarge ? height : source.Height));

        // The nearest multiple, then down while it is over the box or the source, never under one step.
        int Multiple(int value, int box, int most)
        {
            int m = (int)Math.Round((double)value / divisibleBy, MidpointRounding.AwayFromZero) * divisibleBy;
            while (m > divisibleBy && (m > box || m > most))
            {
                m -= divisibleBy;
            }

            return Math.Max(m, divisibleBy);
        }
    }

    private protected abstract YuvRaster FitCore(int width, int height, ResampleFilter filter, bool enlarge, int divisibleBy);
}

/// <content>Fitting the planes inside a box.</content>
public sealed partial class YuvRaster<TSample>
{
    /// <summary>Returns a new raster scaled to fit inside a box. See <see cref="YuvRaster.Fit"/>.</summary>
    /// <param name="width">The width of the box, at least <paramref name="divisibleBy"/>.</param>
    /// <param name="height">The height of the box, at least <paramref name="divisibleBy"/>.</param>
    /// <param name="filter">The resampling kernel. Defaults to <see cref="ResampleFilter.Bicubic"/>.</param>
    /// <param name="enlarge">Whether a raster smaller than the box is enlarged.</param>
    /// <param name="divisibleBy">What both sides of the result are a multiple of, 1 (the default) or more.</param>
    /// <returns>The new raster. The caller must dispose it.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="divisibleBy"/> is less than 1, or a box side is less than it.</exception>
    /// <exception cref="LimitExceededException">The new raster breaks the context's <see cref="SafetyLimits"/>.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public new YuvRaster<TSample> Fit(int width, int height, ResampleFilter filter = ResampleFilter.Bicubic, bool enlarge = true, int divisibleBy = 1)
    {
        ThrowIfDisposed();
        Size size = FitSize(new Size(Width, Height), width, height, enlarge, divisibleBy);
        return size == new Size(Width, Height) ? Crop(new Rect(0, 0, Width, Height)) : Resize(size.Width, size.Height, filter);
    }

    /// <inheritdoc/>
    private protected override YuvRaster FitCore(int width, int height, ResampleFilter filter, bool enlarge, int divisibleBy) =>
        Fit(width, height, filter, enlarge, divisibleBy);
}
