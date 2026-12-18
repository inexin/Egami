using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Egami.Formats.Jxl;

/// <summary>
/// Brings a tile of a subsampled JPEG channel to full size as libjxl does (<c>stage_chroma_upsampling.cc</c>): each doubling
/// weighs the sample 3/4 and its neighbor on that side 1/4, mirrored at the channel's edges, horizontally first, then
/// vertically. The samples are read straight from the channel's plane, so tiles have no seams.
/// </summary>
internal static class JxlChromaUpsampler
{
    /// <summary>Gets the scratch samples <see cref="Tile"/> needs for tiles <paramref name="width"/> pixels wide: four rows.</summary>
    internal static int Scratch(int width) => 4 * width;

    /// <summary>
    /// Writes the full-size pixels (<paramref name="x0"/>, <paramref name="y0"/>) to (<paramref name="x1"/>, <paramref name="y1"/>)
    /// of a channel into <paramref name="output"/>, a row the tile's width. The channel's plane holds <paramref name="width"/> ×
    /// <paramref name="height"/> samples, <paramref name="stride"/> a row, subsampled by 2 across where <paramref name="hs"/> is
    /// 1 and down where <paramref name="vs"/> is 1. <paramref name="x0"/> and <paramref name="y0"/> are even.
    /// </summary>
    internal static void Tile(float[] plane, int stride, int width, int height, int hs, int vs, int x0, int y0, int x1, int y1, float[] output, Span<float> scratch)
    {
        int length = x1 - x0;
        if (vs == 0)
        {
            for (int y = y0; y < y1; y++)
            {
                Row(plane.AsSpan(y * stride, width), hs, x0, output.AsSpan((y - y0) * length, length));
            }

            return;
        }

        // The channel rows already brought to full width, row cy in slot cy & 3: an output row reads two neighboring ones.
        Span<int> held = [-1, -1, -1, -1];
        for (int y = y0; y < y1; y++)
        {
            int cy = y >> 1;
            int other = JxlFilters.Mirror((y & 1) == 0 ? cy - 1 : cy + 1, height);
            Span<float> near = Held(plane, stride, width, hs, x0, length, cy, held, scratch);
            Span<float> far = Held(plane, stride, width, hs, x0, length, other, held, scratch);
            Blend(near, far, output.AsSpan((y - y0) * length, length));
        }
    }

    private static Span<float> Held(float[] plane, int stride, int width, int hs, int x0, int length, int row, Span<int> held, Span<float> scratch)
    {
        Span<float> slot = scratch.Slice((row & 3) * length, length);
        if (held[row & 3] != row)
        {
            Row(plane.AsSpan(row * stride, width), hs, x0, slot);
            held[row & 3] = row;
        }

        return slot;
    }

    /// <summary>One channel row at full width, from the even column <paramref name="x0"/>.</summary>
    private static void Row(ReadOnlySpan<float> row, int hs, int x0, Span<float> output)
    {
        if (hs == 0)
        {
            row.Slice(x0, output.Length).CopyTo(output);
            return;
        }

        int x = 0;
        if (Fma.IsSupported && Avx.IsSupported)
        {
            int first = x0 >> 1;
            if (first == 0 && output.Length >= 2)
            {
                // The first sample's left neighbor is mirrored.
                Pair(row, 0, output, 0);
                first = 1;
                x = 2;
            }

            // Eight samples that have both neighbors make sixteen pixels.
            ref float from = ref MemoryMarshal.GetReference(row);
            ref float to = ref MemoryMarshal.GetReference(output);
            Vector256<float> near = Vector256.Create(0.75f);
            Vector256<float> far = Vector256.Create(0.25f);
            for (int c = first; x + 16 <= output.Length && c + 9 <= row.Length; c += 8, x += 16)
            {
                Vector256<float> current = Vector256.LoadUnsafe(ref from, (nuint)c) * near;
                Vector256<float> left = Fma.MultiplyAdd(far, Vector256.LoadUnsafe(ref from, (nuint)(c - 1)), current);
                Vector256<float> right = Fma.MultiplyAdd(far, Vector256.LoadUnsafe(ref from, (nuint)(c + 1)), current);
                Vector256<float> low = Avx.UnpackLow(left, right);
                Vector256<float> high = Avx.UnpackHigh(left, right);
                Avx.Permute2x128(low, high, 0x20).StoreUnsafe(ref to, (nuint)x);
                Avx.Permute2x128(low, high, 0x31).StoreUnsafe(ref to, (nuint)(x + 8));
            }
        }

        for (; x < output.Length; x += 2)
        {
            Pair(row, (x0 + x) >> 1, output, x);
        }
    }

    /// <summary>The two pixels of sample <paramref name="c"/> at <paramref name="x"/>; only one at an odd-width tile's end.</summary>
    private static void Pair(ReadOnlySpan<float> row, int c, Span<float> output, int x)
    {
        float current = row[c] * 0.75f;
        output[x] = MathF.FusedMultiplyAdd(0.25f, row[JxlFilters.Mirror(c - 1, row.Length)], current);
        if (x + 1 < output.Length)
        {
            output[x + 1] = MathF.FusedMultiplyAdd(0.25f, row[JxlFilters.Mirror(c + 1, row.Length)], current);
        }
    }

    /// <summary>The vertical doubling: 3/4 of the row's own samples and 1/4 of its neighbor's.</summary>
    private static void Blend(ReadOnlySpan<float> near, ReadOnlySpan<float> far, Span<float> output)
    {
        int x = 0;
        if (Fma.IsSupported)
        {
            ref float n = ref MemoryMarshal.GetReference(near);
            ref float f = ref MemoryMarshal.GetReference(far);
            ref float to = ref MemoryMarshal.GetReference(output);
            Vector256<float> own = Vector256.Create(0.75f);
            Vector256<float> other = Vector256.Create(0.25f);
            for (; x + 8 <= output.Length && x + 8 <= near.Length && x + 8 <= far.Length; x += 8)
            {
                Fma.MultiplyAdd(Vector256.LoadUnsafe(ref f, (nuint)x), other, Vector256.LoadUnsafe(ref n, (nuint)x) * own).StoreUnsafe(ref to, (nuint)x);
            }
        }

        for (; x < output.Length; x++)
        {
            output[x] = MathF.FusedMultiplyAdd(far[x], 0.25f, near[x] * 0.75f);
        }
    }
}
