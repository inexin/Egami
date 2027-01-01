using System.Numerics;

using Egami.Drawing.Rasterization;
using Egami.Drawing.Shading;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing;

/// <summary>
/// A <see cref="Picture"/> as a paint: a tiling pattern, the shape of PDF's and SVG's tiling patterns and Skia's picture shader.
/// The <see cref="Tile"/> rectangle of the picture, in its own coordinates, is repeated by <see cref="TileX"/> and
/// <see cref="TileY"/> under <see cref="Paint.LocalMatrix"/> and the canvas transform. The raster backend renders one tile at the
/// device scale the paint is drawn at and keeps it with the picture, so a pattern stays sharp when zoomed and is rendered once
/// for repeated fills at one scale. A tile is at most 4096 pixels a side.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Advanced.cs" region="pattern"/>
/// </example>
public sealed record class PicturePaint : Paint
{
    /// <summary>The largest rendered tile, in pixels a side.</summary>
    internal const int MaxTilePixels = 4096;

    private const int MinTilePixels = 256;

    private static readonly SamplingOptions TileSampling = new() { Filter = ResampleFilter.Bilinear };

    private readonly Picture _picture;
    private readonly TileMode _tileX;
    private readonly TileMode _tileY;
    private readonly RectF _tile;

    /// <summary>Initializes a new instance of the <see cref="PicturePaint"/> class.</summary>
    /// <param name="picture">The picture.</param>
    /// <param name="tileX">What lies left and right of the tile.</param>
    /// <param name="tileY">What lies above and below it.</param>
    /// <param name="tile">The tile, in the picture's coordinates; the picture's bounds when <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="picture"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="tile"/> is empty or not finite.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A tile mode is not defined.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Advanced.cs" region="pattern"/>
    /// </example>
    public PicturePaint(Picture picture, TileMode tileX = TileMode.Repeat, TileMode tileY = TileMode.Repeat, RectF? tile = null)
    {
        _picture = picture ?? throw new ArgumentNullException(nameof(picture));
        TileX = tileX;
        TileY = tileY;
        Tile = tile ?? picture.Bounds;
    }

    /// <summary>Gets the picture.</summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    public Picture Picture
    {
        get => _picture;
        init => _picture = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Gets what lies left and right of the tile.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not defined.</exception>
    public TileMode TileX
    {
        get => _tileX;
        init => _tileX = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, null);
    }

    /// <summary>Gets what lies above and below the tile.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not defined.</exception>
    public TileMode TileY
    {
        get => _tileY;
        init => _tileY = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, null);
    }

    /// <summary>Gets the tile, in the picture's coordinates: the part of the picture repeated, which may be larger than its bounds to space the copies.</summary>
    /// <exception cref="ArgumentException">The value is empty or not finite.</exception>
    public RectF Tile
    {
        get => _tile;
        init => _tile = value.IsFinite && !value.IsEmpty ? value : throw new ArgumentException("The tile must be finite and not empty.", nameof(value));
    }

    /// <inheritdoc/>
    internal override Shader? CreateShader(Matrix3x2 toDevice, ColorSpace colorSpace) => TileImage(toDevice)?.CreateTileShader(toDevice, _picture, null);

    /// <summary>
    /// Returns the shader for a fill into <paramref name="target"/>: a tile whose texels the picture cannot keep is read row by
    /// row where the mapping allows it.
    /// </summary>
    internal PixelShader<TPixel>? CreatePixelShader<TPixel>(Matrix3x2 toDevice, RasterTarget target)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Shader? shader = TileImage(toDevice)?.CreateTileShader(toDevice, _picture, target);
        return shader is null ? null : new ConvertingShader<TPixel>(shader, Dither);
    }

    /// <summary>The tile rendered at the device scale, as an image paint that places it where the pattern's tile lies.</summary>
    internal ImagePaint? TileImage(Matrix3x2 toDevice)
    {
        if (!TryInverse(toDevice, out _))
        {
            return null;
        }

        Matrix3x2 m = LocalMatrix * toDevice;
        float sx = new Vector2(m.M11, m.M12).Length(), sy = new Vector2(m.M21, m.M22).Length();
        int w = TilePixels(_tile.Width * (double)sx), h = TilePixels(_tile.Height * (double)sy);
        Raster? image = _picture.Cached(_tile, w, h);
        while (image is null && (w > MinTilePixels || h > MinTilePixels))
        {
            // The tile does not fit what pictures may keep: a coarser one does.
            w = Math.Max((w + 1) / 2, Math.Min(w, MinTilePixels));
            h = Math.Max((h + 1) / 2, Math.Min(h, MinTilePixels));
            image = _picture.Cached(_tile, w, h);
        }

        image ??= _picture.RenderPart(_tile, w, h);
        return new ImagePaint(image, _tileX, _tileY, TileSampling)
        {
            LocalMatrix = Matrix3x2.CreateScale(_tile.Width / w, _tile.Height / h) * Matrix3x2.CreateTranslation(_tile.X, _tile.Y) * LocalMatrix,
        };
    }

    // The pixels across a tile that many device pixels wide. Matrices that come to a whole number of them may be a rounding
    // error above it, which must not make the tile a pixel wider and have it resampled.
    private static int TilePixels(double device) => (int)Math.Clamp(Math.Ceiling(device * (1 - 1e-5)), 1, MaxTilePixels);
}
