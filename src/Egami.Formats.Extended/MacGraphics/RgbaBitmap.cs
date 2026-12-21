using System;
using System.IO;
using System.Runtime.InteropServices;

using Egami;
using Egami.Pixels;

namespace Egami.Formats.Extended.MacGraphics;

/// <summary>
/// A decoded picture: 8-bit RGBA pixels, row-major, no row padding (stride = <see cref="Width"/> × 4).
/// Pixels a picture never draws stay transparent black.
/// </summary>
internal sealed class RgbaBitmap
{
    /// <summary>Creates a transparent bitmap.</summary>
    public RgbaBitmap(int width, int height)
        : this(width, height, new byte[SizeOf(width, height)])
    {
    }

    // The bytes of a bitmap, or InvalidDataException for a size no array holds (a header can ask for 65535 × 65535).
    private static int SizeOf(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        long bytes = (long)width * height * 4;
        return bytes <= Array.MaxLength
            ? (int)bytes
            : throw new InvalidDataException($"An image of {width} × {height} pixels is too large.");
    }

    /// <summary>Wraps an existing RGBA buffer of exactly <paramref name="width"/> × <paramref name="height"/> × 4 bytes.</summary>
    public RgbaBitmap(int width, int height, byte[] pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length != width * height * 4)
        {
            throw new ArgumentException($"Expected {width * height * 4} bytes of RGBA data, got {pixels.Length}.", nameof(pixels));
        }

        Width = width;
        Height = height;
        Pixels = pixels;
    }

    /// <summary>
    /// What decoders drawing into this bitmap may allocate for their own buffers, which a picture's data sizes before it
    /// supplies the bytes.
    /// </summary>
    public DecodeBudget Budget { get; init; } = DecodeBudget.Default;

    /// <summary>Width in pixels.</summary>
    public int Width { get; }

    /// <summary>Height in pixels.</summary>
    public int Height { get; }

    /// <summary>The RGBA pixel data.</summary>
    public byte[] Pixels { get; }

    /// <summary>
    /// An Egami raster over the same pixels, without copying: what the raster draws shows in the bitmap and the other
    /// way round. Disposing it leaves the bitmap's pixels alone; an Egami operation that changes the size gives the
    /// raster pixels of its own.
    /// </summary>
    public Raster<Rgba8> AsRaster() => Raster.Wrap<Rgba8>(Pixels.AsMemory(), Width, Height, Width * 4);

    /// <summary>
    /// A bitmap of an Egami raster's pixels (its first frame), converted to 8-bit straight RGBA as Egami converts. The bitmap's
    /// <see cref="Budget"/> is <paramref name="budget"/> (the default when null): the load that made the raster owns the limit.
    /// </summary>
    public static RgbaBitmap FromRaster(Raster raster, DecodeBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(raster);
        budget ??= DecodeBudget.Default;
        if (raster is Raster<Rgba8> rgba)
        {
            return Copy(rgba, budget);
        }

        using var converted = raster.As<Rgba8>();
        return Copy(converted, budget);

        static RgbaBitmap Copy(Raster<Rgba8> source, DecodeBudget budget)
        {
            var bitmap = new RgbaBitmap(source.Width, source.Height) { Budget = budget };
            for (var y = 0; y < source.Height; y++)
            {
                MemoryMarshal.AsBytes(source.Row(y)).CopyTo(bitmap.Pixels.AsSpan(y * source.Width * 4));
            }

            return bitmap;
        }
    }

    /// <summary>Gets or sets the pixel at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public RgbaColor this[int x, int y]
    {
        get
        {
            int i = Offset(x, y);
            return new RgbaColor(Pixels[i], Pixels[i + 1], Pixels[i + 2], Pixels[i + 3]);
        }
        set
        {
            int i = Offset(x, y);
            Pixels[i] = value.R;
            Pixels[i + 1] = value.G;
            Pixels[i + 2] = value.B;
            Pixels[i + 3] = value.A;
        }
    }

    private int Offset(int x, int y)
    {
        if ((uint)x >= (uint)Width)
        {
            throw new ArgumentOutOfRangeException(nameof(x));
        }

        if ((uint)y >= (uint)Height)
        {
            throw new ArgumentOutOfRangeException(nameof(y));
        }

        return (y * Width + x) * 4;
    }
}
