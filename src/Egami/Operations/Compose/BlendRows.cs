using System.Buffers;
using System.Runtime.InteropServices;

using Egami.Operations.Resampling;
using Egami.Pixels;

namespace Egami.Operations.Compose;

/// <summary>
/// Blends rows onto a pixel type with a <see cref="BlendMode"/>. Premultiplied 8-bit destinations go straight to the 8-bit
/// kernels, and straight Rgba8 and Bgra8 ones are premultiplied on the way in and divided back on the way out; there the source
/// is read in the destination's own type. Every other type, and every type in linear light, blends in the float working form
/// (RGB, premultiplied), with the source read at full precision as <see cref="RgbaF32"/>, so a gray or 5-6-5 destination blends
/// with the source's real colors. Scratch rows come from the shared pool, so a call allocates nothing once the pool is warm.
/// </summary>
internal readonly struct BlendRows<TPixel>
    where TPixel : unmanaged, IPixelType<TPixel>
{
    private static readonly bool Premul8 = RowConverter<TPixel>.Premul8;
    private static readonly bool Straight8 = RowConverter<TPixel>.FourByte;
    private static readonly bool Bgr = typeof(TPixel) == typeof(PremulBgra8) || typeof(TPixel) == typeof(Bgra8);
    private static readonly RowConverter<TPixel> Encoded = new(null, inksAsRgb: true);
    private static readonly RowConverter<TPixel> SrgbLinear = new(Colors.LinearCurve.Srgb, inksAsRgb: true);
    private static readonly RowConverter<RgbaF32> EncodedSource = new(null);
    private static readonly RowConverter<RgbaF32> SrgbLinearSource = new(Colors.LinearCurve.Srgb);

    private readonly BlendMode _mode;
    private readonly float _opacity;
    private readonly int _opacity255;
    private readonly RowConverter<TPixel>? _converter;
    private readonly RowConverter<RgbaF32>? _source;

    /// <summary>Initializes a new instance of the <see cref="BlendRows{TPixel}"/> struct.</summary>
    /// <param name="mode">The mode.</param>
    /// <param name="opacity">Scales the source, 0 to 1.</param>
    /// <param name="curve">The curve to blend in linear light with, or <see langword="null"/> to blend the stored values.</param>
    internal BlendRows(BlendMode mode, float opacity, Colors.LinearCurve? curve)
    {
        _mode = mode;
        _opacity = opacity;
        _opacity255 = (int)MathF.Round(opacity * 255);
        UsesBytes = curve is null && (Premul8 || Straight8);
        if (!UsesBytes)
        {
            (_converter, _source) = curve is null ? (Encoded, EncodedSource)
                : ReferenceEquals(curve, Colors.LinearCurve.Srgb) ? (SrgbLinear, SrgbLinearSource)
                : (new RowConverter<TPixel>(curve, inksAsRgb: true), new RowConverter<RgbaF32>(curve));
        }
    }

    /// <summary>Gets whether this blend runs on 8-bit rows of the destination's type; otherwise sources are read as <see cref="RgbaF32"/>.</summary>
    internal bool UsesBytes { get; }

    /// <summary>Gets the 8-bit premultiplied form of a straight color in this type's channel order.</summary>
    internal static uint Solid8(Rgba8 color)
    {
        PremulRgba8 p = PremulRgba8.FromRgba8(color);
        return Pack8(new Rgba8(p.R, p.G, p.B, p.A));
    }

    // The channels as they are, in this type's order.
    private static uint Pack8(Rgba8 c) =>
        Bgr ? c.B | ((uint)c.G << 8) | ((uint)c.R << 16) | ((uint)c.A << 24) : c.R | ((uint)c.G << 8) | ((uint)c.B << 16) | ((uint)c.A << 24);

    /// <summary>Blends <paramref name="source"/> onto <paramref name="destination"/>, both the same length.</summary>
    /// <param name="source">The source row.</param>
    /// <param name="destination">The destination row.</param>
    /// <param name="coverage">Per-pixel coverage, or empty.</param>
    /// <param name="x">The canvas column of the first pixel, for <see cref="BlendMode.Dissolve"/>.</param>
    /// <param name="y">The canvas row, for <see cref="BlendMode.Dissolve"/>.</param>
    internal void Blend(ReadOnlySpan<TPixel> source, Span<TPixel> destination, ReadOnlySpan<byte> coverage = default, int x = 0, int y = 0)
    {
        if (UsesBytes && Premul8)
        {
            BlendKernels.Blend8(_mode, MemoryMarshal.Cast<TPixel, uint>(source), MemoryMarshal.Cast<TPixel, uint>(destination), coverage, _opacity255, Bgr, x: x, y: y);
            return;
        }

        if (UsesBytes)
        {
            // The kernel premultiplies the straight source as it loads it.
            ReadOnlySpan<uint> s = MemoryMarshal.Cast<TPixel, uint>(source);
            if (Opaque(destination))
            {
                // An opaque pixel is its own premultiplied form: blend the row where it is, and divide back in place only when the
                // mode can leave it less than opaque.
                Span<uint> d = MemoryMarshal.Cast<TPixel, uint>(destination);
                BlendKernels.Blend8(_mode, s, d, coverage, _opacity255, Bgr, straightSource: true, x: x, y: y);
                if (!KeepsOpaque(_mode))
                {
                    UnpremultiplyCovered(d, destination, coverage);
                }

                return;
            }

            uint[] buffer = ArrayPool<uint>.Shared.Rent(destination.Length);
            try
            {
                Span<uint> d = buffer.AsSpan(0, destination.Length);
                Premultiply(destination, d);
                BlendKernels.Blend8(_mode, s, d, coverage, _opacity255, Bgr, straightSource: true, x: x, y: y);
                UnpremultiplyCovered(d, destination, coverage);
            }
            finally
            {
                ArrayPool<uint>.Shared.Return(buffer);
            }

            return;
        }

        RgbaF32[] straight = ArrayPool<RgbaF32>.Shared.Rent(source.Length);
        try
        {
            Span<RgbaF32> row = straight.AsSpan(0, source.Length);
            PixelConvert.Convert(source, row);
            BlendStraight(row, destination, coverage, x, y);
        }
        finally
        {
            ArrayPool<RgbaF32>.Shared.Return(straight);
        }
    }

    /// <summary>Blends straight float <paramref name="source"/> pixels onto <paramref name="destination"/>; only when not <see cref="UsesBytes"/>.</summary>
    internal void BlendStraight(ReadOnlySpan<RgbaF32> source, Span<TPixel> destination, ReadOnlySpan<byte> coverage = default, int x = 0, int y = 0)
    {
        if (destination.IsEmpty)
        {
            return;
        }

        float[] floats = ArrayPool<float>.Shared.Rent(8 * destination.Length);
        try
        {
            int n = 4 * destination.Length;
            Span<float> s = floats.AsSpan(0, source.Length * 4), d = floats.AsSpan(n, n);
            _source!.Load(source, s);
            _converter!.Load(destination, d);

            // The source is red first, and so must the destination be for the blend, whose luminosity weighs each channel.
            if (_converter.BlueFirst)
            {
                SwapRedBlue(d);
            }

            BlendKernels.BlendFloat(_mode, s, d, coverage, _opacity, x, y);
            if (_converter.BlueFirst)
            {
                SwapRedBlue(d);
            }

            // A pixel with no coverage is not written back: a round trip through premultiplied floats need not return it.
            int start = 0;
            int length = destination.Length;
            while (coverage.IsEmpty || NextCovered(coverage, ref start, out length))
            {
                Span<float> part = d.Slice(start * 4, length * 4);
                if (RowConverter<TPixel>.Floating)
                {
                    // A float destination keeps values above 1.
                    _converter.StoreFloat(part, destination.Slice(start, length), 0);
                }
                else
                {
                    _converter.Store(part, destination.Slice(start, length), opaque: false);
                }

                if (coverage.IsEmpty)
                {
                    break;
                }

                start += length;
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(floats);
        }
    }

    /// <summary>Blends one straight color onto every pixel of <paramref name="destination"/>.</summary>
    internal void BlendSolid(Rgba8 color, Span<TPixel> destination, ReadOnlySpan<byte> coverage = default, int x = 0, int y = 0)
    {
        if (UsesBytes)
        {
            // Dissolve draws the color itself, opaque, so it is handed over straight: premultiplying would round it.
            bool straight8 = _mode == BlendMode.Dissolve;
            uint solid = straight8 ? Pack8(color) : Solid8(color);
            ReadOnlySpan<uint> one = new(in solid);
            if (Premul8)
            {
                BlendKernels.Blend8(_mode, one, MemoryMarshal.Cast<TPixel, uint>(destination), coverage, _opacity255, Bgr, straightSource: straight8, x: x, y: y);
                return;
            }

            if (KeepsOpaque(_mode) && Opaque(destination))
            {
                BlendKernels.Blend8(_mode, one, MemoryMarshal.Cast<TPixel, uint>(destination), coverage, _opacity255, Bgr, straightSource: straight8, x: x, y: y);
                return;
            }

            uint[] buffer = ArrayPool<uint>.Shared.Rent(destination.Length);
            try
            {
                Span<uint> d = buffer.AsSpan(0, destination.Length);
                Premultiply(destination, d);
                BlendKernels.Blend8(_mode, one, d, coverage, _opacity255, Bgr, straightSource: straight8, x: x, y: y);
                UnpremultiplyCovered(d, destination, coverage);
            }
            finally
            {
                ArrayPool<uint>.Shared.Return(buffer);
            }

            return;
        }

        // A four-float source is a solid color to the float kernel.
        Span<RgbaF32> straight = [RgbaF32.FromRgba8(color)];
        BlendStraight(straight, destination, coverage, x, y);
    }

    /// <summary>Finds the next run of pixels with some coverage from <paramref name="start"/> on.</summary>
    private static bool NextCovered(ReadOnlySpan<byte> coverage, ref int start, out int length)
    {
        int skip = coverage[start..].IndexOfAnyExcept((byte)0);
        if (skip < 0)
        {
            length = 0;
            return false;
        }

        start += skip;
        int run = coverage[start..].IndexOf((byte)0);
        length = run < 0 ? coverage.Length - start : run;
        return true;
    }

    /// <summary>Divides back the covered pixels only, so an uncovered one keeps its stored value exactly.</summary>
    private static void UnpremultiplyCovered(ReadOnlySpan<uint> source, Span<TPixel> destination, ReadOnlySpan<byte> coverage)
    {
        if (coverage.IsEmpty)
        {
            Unpremultiply(source, destination);
            return;
        }

        for (int start = 0; NextCovered(coverage, ref start, out int length); start += length)
        {
            Unpremultiply(source.Slice(start, length), destination.Slice(start, length));
        }
    }

    private static void SwapRedBlue(Span<float> pixels)
    {
        for (int i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        }
    }

    /// <summary>Gets whether a mode gives an opaque result wherever the destination is opaque, whatever the source.</summary>
    private static bool KeepsOpaque(BlendMode mode)
    {
        return BlendReference.IsBlend(mode) || mode is BlendMode.SourceOver or BlendMode.DestinationOver or BlendMode.SourceAtop
            or BlendMode.Plus or BlendMode.Destination;
    }

    /// <summary>Gets whether every pixel of an 8-bit row with alpha in the top byte is opaque.</summary>
    private static bool Opaque(ReadOnlySpan<TPixel> row)
    {
        ReadOnlySpan<uint> pixels = MemoryMarshal.Cast<TPixel, uint>(row);
        int i = 0;
        if (System.Runtime.Intrinsics.Vector256.IsHardwareAccelerated)
        {
            System.Runtime.Intrinsics.Vector256<uint> all = System.Runtime.Intrinsics.Vector256.Create(uint.MaxValue);
            for (; i + 8 <= pixels.Length; i += 8)
            {
                all &= System.Runtime.Intrinsics.Vector256.Create(pixels.Slice(i, 8));
            }

            if (!System.Runtime.Intrinsics.Vector256.GreaterThanOrEqualAll(all, System.Runtime.Intrinsics.Vector256.Create(0xFF000000u)))
            {
                return false;
            }
        }

        for (; i < pixels.Length; i++)
        {
            if (pixels[i] < 0xFF000000u)
            {
                return false;
            }
        }

        return true;
    }

    private static void Premultiply(ReadOnlySpan<TPixel> source, Span<uint> destination)
    {
        if (Bgr)
        {
            PixelConvert.Convert(MemoryMarshal.Cast<TPixel, Bgra8>(source), MemoryMarshal.Cast<uint, PremulBgra8>(destination));
        }
        else
        {
            PixelConvert.Convert(MemoryMarshal.Cast<TPixel, Rgba8>(source), MemoryMarshal.Cast<uint, PremulRgba8>(destination));
        }
    }

    private static void Unpremultiply(ReadOnlySpan<uint> source, Span<TPixel> destination)
    {
        if (Bgr)
        {
            PixelConvert.Convert(MemoryMarshal.Cast<uint, PremulBgra8>(source), MemoryMarshal.Cast<TPixel, Bgra8>(destination));
        }
        else
        {
            PixelConvert.Convert(MemoryMarshal.Cast<uint, PremulRgba8>(source), MemoryMarshal.Cast<TPixel, Rgba8>(destination));
        }
    }
}
