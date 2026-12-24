using System.Runtime.InteropServices;

namespace Egami.Pixels;

/// <summary>Converts spans of pixels from one pixel type to another.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ApiExamples.cs" region="pixel-types"/>
/// </example>
public static class PixelConvert
{
    /// <summary>
    /// Converts every pixel in <paramref name="source"/> and writes the results to the start of <paramref name="destination"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Conversions between integer types where either side has 8-bit (or narrower packed) channels go through <see cref="Rgba8"/>,
    /// so they are exact: 8 to 16 bits multiplies by 257, and 16 to 8 bits rounds to the nearest value. Conversions between
    /// integer types wider than 8 bits go through <see cref="Rgba16"/>, also exact. All other conversions, including every one
    /// with a float or half-float side, go through red, green, blue and alpha scaled to 0..1.
    /// </para>
    /// <para>
    /// Converting to a gray type takes the Rec. 709 luma of the color, weighted in linear light; gray colors keep their value.
    /// Converting to a type without alpha drops alpha, and converting from one gives every pixel full alpha.
    /// </para>
    /// <para>
    /// Common pairs use SIMD: channel reordering between the 8-bit RGB layouts, 8 to 16 bits and back, and gray to RGB.
    /// Results are identical with and without SIMD.
    /// </para>
    /// <para>The spans must not overlap unless both are the same type and start at the same address.</para>
    /// </remarks>
    /// <typeparam name="TFrom">The source pixel type.</typeparam>
    /// <typeparam name="TTo">The destination pixel type.</typeparam>
    /// <param name="source">The pixels to convert.</param>
    /// <param name="destination">Where to write the converted pixels. It must be at least as long as <paramref name="source"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than <paramref name="source"/>.</exception>
    public static void Convert<TFrom, TTo>(ReadOnlySpan<TFrom> source, Span<TTo> destination)
        where TFrom : unmanaged, IPixelType<TFrom>
        where TTo : unmanaged, IPixelType<TTo>
    {
        if (destination.Length < source.Length)
        {
            throw new ArgumentException("The destination is shorter than the source.", nameof(destination));
        }

        if (typeof(TFrom) == typeof(TTo))
        {
            MemoryMarshal.Cast<TFrom, TTo>(source).CopyTo(destination);
            return;
        }

        ConvertInBlocks(source, destination, BlockPixels);
    }

    // The kernels count the bytes of what they are given in an int, so they get a bounded run of pixels at a time.
    private const int BlockPixels = 1 << 24;

    /// <summary>Converts <paramref name="blockPixels"/> pixels at a time, so the kernels never see more.</summary>
    internal static void ConvertInBlocks<TFrom, TTo>(ReadOnlySpan<TFrom> source, Span<TTo> destination, int blockPixels)
        where TFrom : unmanaged, IPixelType<TFrom>
        where TTo : unmanaged, IPixelType<TTo>
    {
        for (int at = 0; at < source.Length;)
        {
            ReadOnlySpan<TFrom> from = source.Slice(at, Math.Min(blockPixels, source.Length - at));
            Span<TTo> to = destination.Slice(at, from.Length);
            int done = PixelKernels.Convert(from, to, PixelKernels.HardwareBits);
            ConvertScalar(from[done..], to[done..]);
            at += from.Length;
        }
    }

    /// <summary>Converts with the scalar path only. SIMD kernels must match its output exactly.</summary>
    internal static void ConvertScalar<TFrom, TTo>(ReadOnlySpan<TFrom> source, Span<TTo> destination)
        where TFrom : unmanaged, IPixelType<TFrom>
        where TTo : unmanaged, IPixelType<TTo>
    {
        if (CmykInk.Is<TFrom>() && CmykInk.Is<TTo>())
        {
            ConvertInks(source, destination);
            return;
        }

        switch (Route(TFrom.Layout, TTo.Layout))
        {
            case ConvertRoute.Rgba8:
                ConvertThroughRgba8(source, destination);
                break;
            case ConvertRoute.Rgba16:
                ConvertThroughRgba16(source, destination);
                break;
            default:
                ConvertThroughScaled(source, destination);
                break;
        }
    }

    /// <summary>
    /// Chooses the exact route where there is one: through <see cref="Rgba8"/> when both sides are integer and one is 8 bits or
    /// narrower, through <see cref="Rgba16"/> when both are 16-bit or packed wider than 8 bits, otherwise through scaled values.
    /// Layouts Egami does not know (<see cref="PixelChannelType.Other"/>) count as integer for the 8-bit route, as in 1.0.
    /// </summary>
    internal static ConvertRoute Route(PixelLayoutInfo from, PixelLayoutInfo to)
    {
        if (IsFloat(from) || IsFloat(to))
        {
            return ConvertRoute.Scaled;
        }

        if (IsNarrow(from) || IsNarrow(to))
        {
            return ConvertRoute.Rgba8;
        }

        return IsWideInteger(from) && IsWideInteger(to) ? ConvertRoute.Rgba16 : ConvertRoute.Scaled;
    }

    private static bool IsFloat(PixelLayoutInfo layout)
    {
        return layout.ChannelType is PixelChannelType.Float32 or PixelChannelType.Float16;
    }

    private static bool IsNarrow(PixelLayoutInfo layout)
    {
        return layout.ChannelType == PixelChannelType.Unorm8
            || (layout.ChannelType == PixelChannelType.Packed && layout.MaxChannelBits is > 0 and <= 8);
    }

    private static bool IsWideInteger(PixelLayoutInfo layout)
    {
        return layout.ChannelType == PixelChannelType.Unorm16
            || (layout.ChannelType == PixelChannelType.Packed && layout.MaxChannelBits > 8);
    }

    /// <summary>Converts between 8 and 16-bit CMYK channel by channel, so no ink is rebuilt.</summary>
    private static void ConvertInks<TFrom, TTo>(ReadOnlySpan<TFrom> source, Span<TTo> destination)
        where TFrom : unmanaged, IPixelType<TFrom>
        where TTo : unmanaged, IPixelType<TTo>
    {
        bool fromWide = TFrom.Layout.ChannelType == PixelChannelType.Unorm16;
        bool toWide = TTo.Layout.ChannelType == PixelChannelType.Unorm16;
        if (fromWide == toWide)
        {
            MemoryMarshal.AsBytes(source).CopyTo(MemoryMarshal.AsBytes(destination));
        }
        else if (toWide)
        {
            ReadOnlySpan<byte> narrow = MemoryMarshal.AsBytes(source);
            Span<ushort> wide = MemoryMarshal.Cast<TTo, ushort>(destination);
            for (int i = 0; i < narrow.Length; i++)
            {
                wide[i] = Scale.Widen(narrow[i]);
            }
        }
        else
        {
            ReadOnlySpan<ushort> wide = MemoryMarshal.Cast<TFrom, ushort>(source);
            Span<byte> narrow = MemoryMarshal.AsBytes(destination);
            for (int i = 0; i < wide.Length; i++)
            {
                narrow[i] = Scale.Narrow(wide[i]);
            }
        }
    }

    private static void ConvertThroughRgba16<TFrom, TTo>(ReadOnlySpan<TFrom> source, Span<TTo> destination)
        where TFrom : unmanaged, IPixelType<TFrom>
        where TTo : unmanaged, IPixelType<TTo>
    {
        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = TTo.FromRgba16(source[i].ToRgba16());
        }
    }

    private static void ConvertThroughRgba8<TFrom, TTo>(ReadOnlySpan<TFrom> source, Span<TTo> destination)
        where TFrom : unmanaged, IPixelType<TFrom>
        where TTo : unmanaged, IPixelType<TTo>
    {
        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = TTo.FromRgba8(source[i].ToRgba8());
        }
    }

    private static void ConvertThroughScaled<TFrom, TTo>(ReadOnlySpan<TFrom> source, Span<TTo> destination)
        where TFrom : unmanaged, IPixelType<TFrom>
        where TTo : unmanaged, IPixelType<TTo>
    {
        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = TTo.FromScaled(source[i].ToScaled());
        }
    }
}

/// <summary>The intermediate a scalar conversion goes through.</summary>
internal enum ConvertRoute
{
    /// <summary>Red, green, blue and alpha scaled to 0..1.</summary>
    Scaled,

    /// <summary>An 8-bit color: exact when one side is 8 bits or narrower.</summary>
    Rgba8,

    /// <summary>A 16-bit color: exact when both sides are integer and wider than 8 bits.</summary>
    Rgba16,
}
