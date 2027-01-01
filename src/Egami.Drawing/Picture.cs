using System.Numerics;

using Egami.Drawing.Recording;
using Egami.Drawing.Shading;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing;

/// <summary>
/// Recorded canvas calls, from a <see cref="PictureRecorder"/> or <see cref="Load"/>: replay them on any canvas with
/// <see cref="Canvas.DrawPicture"/> or <see cref="Playback"/>, fill shapes with them through a <see cref="PicturePaint"/>, render
/// them with <see cref="ToRaster{TPixel}"/>, or keep them in an .egdr file with <see cref="Save"/>. Replay is always vector, so a
/// picture stays sharp at any scale. Immutable, and safe to replay on several threads and canvases at once.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Advanced.cs" region="recording"/>
/// </example>
public sealed partial class Picture
{
    /// <summary>The most rendered images a picture keeps for <see cref="Canvas.DrawPicture"/>'s cacheAsImage and picture patterns.</summary>
    private const int CacheEntries = 8;

    private readonly DrawingCall[] _calls;
    private readonly Dictionary<(RectF Area, int Width, int Height), Raster<RgbaF32>> _cache = [];
    private readonly Lock _cacheLock = new();

    // The converted texels of the kept images that pattern fills have read, and what they hold of the budget.
    private Dictionary<(Raster<RgbaF32> Tile, int Level, ColorSpace Space), (TileTexels Texels, long Bytes)>? _texels;
    private readonly EgamiContext? _context;
    private readonly PictureCacheBudget _cacheBudget;

    internal Picture(RectF bounds, DrawingCall[] calls, EgamiContext? context = null, PictureCacheBudget? cacheBudget = null)
    {
        Bounds = bounds;
        _calls = calls;
        _context = context;
        _cacheBudget = cacheBudget ?? new PictureCacheBudget(context);
    }

    /// <summary>Gets the picture's bounds in its own coordinates, as the recorder was given them.</summary>
    public RectF Bounds { get; }

    /// <summary>Gets the number of recorded calls, saves and transforms included; nested pictures count as one.</summary>
    public int CallCount => _calls.Length;

    internal ReadOnlySpan<DrawingCall> Calls => _calls;

    /// <summary>
    /// Replays the calls on a canvas through its public calls, between a <see cref="Canvas.Save"/> and a
    /// <see cref="Canvas.Restore"/>; recorded transforms apply after the canvas's transform at the start.
    /// </summary>
    /// <param name="canvas">The canvas.</param>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Advanced.cs" region="recording"/>
    /// </example>
    public void Playback(Canvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        Matrix3x2 under = canvas.Matrix;
        int count = canvas.Save();
        try
        {
            foreach (DrawingCall call in _calls)
            {
                call.Replay(canvas, under);
            }
        }
        finally
        {
            canvas.RestoreToCount(count);
        }
    }

    /// <summary>Renders the picture's <see cref="Bounds"/> into a new raster, over transparency.</summary>
    /// <typeparam name="TPixel">The raster's pixel type.</typeparam>
    /// <param name="scale">Raster pixels per picture unit.</param>
    /// <param name="options">The canvas settings, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context the raster is made in, or <see langword="null"/> for the default.</param>
    /// <returns>A raster of the bounds' size times the scale, rounded up.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="scale"/> is not positive and finite, or the raster would be too large.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Advanced.cs" region="recording"/>
    /// </example>
    public Raster<TPixel> ToRaster<TPixel>(float scale = 1, CanvasOptions? options = null, EgamiContext? context = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (!(scale > 0 && float.IsFinite(scale)))
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "The scale must be positive and finite.");
        }

        double w = Math.Ceiling(Bounds.Width * (double)scale), h = Math.Ceiling(Bounds.Height * (double)scale);
        if (w > int.MaxValue || h > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "The raster would be too large.");
        }

        return Render<TPixel>(Bounds, (int)w, (int)h, new Vector2(scale), options, context);
    }

    /// <summary>
    /// The picture rendered at a scale, kept for later calls at the same scale, and where it goes in picture units; no image
    /// when it would not fit what pictures may keep, and then the calls are replayed instead.
    /// </summary>
    internal (Raster<RgbaF32>? Image, RectF Destination) CachedImage(float scale)
    {
        int w = (int)Math.Clamp(Math.Ceiling(Bounds.Width * (double)scale), 1, 8192), h = (int)Math.Clamp(Math.Ceiling(Bounds.Height * (double)scale), 1, 8192);

        // The image holds exactly the bounds, however many pixels it has.
        return (Cached(Bounds, w, h), Bounds);
    }

    /// <summary>
    /// A part of the picture rendered to exactly <paramref name="width"/> by <paramref name="height"/> pixels, kept for reuse;
    /// <see langword="null"/> when an image that size would not fit what pictures may keep.
    /// </summary>
    internal Raster<RgbaF32>? Cached(RectF area, int width, int height)
    {
        long bytes = width * (long)height * 16;
        lock (_cacheLock)
        {
            if (_cache.TryGetValue((area, width, height), out Raster<RgbaF32>? image))
            {
                return image;
            }

            if (width * (long)height > (_context ?? EgamiContext.Default).Limits.MaxPixels)
            {
                return null;
            }

            // The images are not disposed when dropped: a call on another thread may still be drawing one.
            if (_cache.Count >= CacheEntries)
            {
                DropCache();
            }

            if (!_cacheBudget.TryReserve(bytes))
            {
                DropCache();
                if (!_cacheBudget.TryReserve(bytes))
                {
                    return null;
                }
            }
        }

        Raster<RgbaF32> rendered;
        try
        {
            rendered = Render<RgbaF32>(area, width, height, null, _context);
        }
        catch
        {
            _cacheBudget.Release(bytes);
            throw;
        }

        lock (_cacheLock)
        {
            if (!_cache.TryAdd((area, width, height), rendered))
            {
                // Another thread kept the same rendering first.
                _cacheBudget.Release(bytes);
                Raster<RgbaF32> kept = _cache[(area, width, height)];
                rendered.Dispose();
                return kept;
            }
        }

        return rendered;
    }

    /// <summary>
    /// The converted texels of a mip level of an image <see cref="Cached"/> keeps, converted once for all the fills that read it;
    /// <see langword="null"/> when the image is not kept or its texels do not fit what pictures may keep.
    /// </summary>
    internal TileTexels? TileTexels(Raster<RgbaF32> tile, int level, ColorSpace colorSpace)
    {
        long bytes = (((tile.Width - 1L) >> level) + 1) * (((tile.Height - 1L) >> level) + 1) * 16;
        lock (_cacheLock)
        {
            if (_texels is not null && _texels.TryGetValue((tile, level, colorSpace), out (TileTexels Texels, long Bytes) held))
            {
                return held.Texels;
            }

            if (!Keeps(tile) || !_cacheBudget.TryReserveTexels(bytes))
            {
                return null;
            }
        }

        TileTexels texels;
        try
        {
            texels = ImageShader.LevelTexels(tile, level, colorSpace);
        }
        catch
        {
            _cacheBudget.ReleaseTexels(bytes);
            throw;
        }

        lock (_cacheLock)
        {
            // The image may have been dropped meanwhile, or another thread may have converted it first.
            if (!Keeps(tile) || !(_texels ??= []).TryAdd((tile, level, colorSpace), (texels, bytes)))
            {
                _cacheBudget.ReleaseTexels(bytes);
            }
        }

        return texels;
    }

    private bool Keeps(Raster<RgbaF32> image)
    {
        foreach (Raster<RgbaF32> kept in _cache.Values)
        {
            if (ReferenceEquals(kept, image))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A part of the picture rendered and not kept.</summary>
    internal Raster<RgbaF32> RenderPart(RectF area, int width, int height) => Render<RgbaF32>(area, width, height, null, _context);

    private void DropCache()
    {
        foreach ((RectF _, int width, int height) in _cache.Keys)
        {
            _cacheBudget.Release(width * (long)height * 16);
        }

        _cache.Clear();
        if (_texels is not null)
        {
            foreach ((TileTexels _, long bytes) in _texels.Values)
            {
                _cacheBudget.ReleaseTexels(bytes);
            }

            _texels = null;
        }
    }

    /// <summary>Renders <paramref name="area"/> to exactly fill the pixels.</summary>
    private Raster<TPixel> Render<TPixel>(RectF area, int width, int height, CanvasOptions? options, EgamiContext? context)
        where TPixel : unmanaged, IPixelType<TPixel>
        => Render<TPixel>(area, width, height, new Vector2(width / area.Width, height / area.Height), options, context);

    private Raster<TPixel> Render<TPixel>(RectF area, int width, int height, Vector2 scale, CanvasOptions? options, EgamiContext? context)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> raster = Raster.Create<TPixel>(Math.Max(width, 1), Math.Max(height, 1), context);
        try
        {
            using RasterCanvas<TPixel> canvas = new(raster, options);
            canvas.SetMatrix(Canvas.Compose(Matrix3x2.CreateTranslation(-area.X, -area.Y), Matrix3x2.CreateScale(scale)));
            Playback(canvas);
        }
        catch
        {
            raster.Dispose();
            throw;
        }

        return raster;
    }
}
