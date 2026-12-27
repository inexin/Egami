using System.Numerics;
using System.Runtime.InteropServices;

namespace Egami.Formats.Extended.Dds;

/// <summary>
/// A cheap position-dependent checksum of pixel rows, to tell whether pixels changed since a load: Fletcher's two sums over
/// vector lanes, several times fewer instructions a byte than a CRC.
/// </summary>
internal static class PixelChecksum
{
    private const ulong Factor = 0x9E3779B97F4A7C15;

    /// <summary>Returns <paramref name="checksum"/> carried over one more row; start with 0.</summary>
    public static ulong Add(ulong checksum, ReadOnlySpan<byte> row)
    {
        ReadOnlySpan<Vector<ulong>> blocks = MemoryMarshal.Cast<byte, Vector<ulong>>(row);
        Vector<ulong> a1 = Vector<ulong>.Zero, a2 = Vector<ulong>.Zero, b1 = Vector<ulong>.Zero, b2 = Vector<ulong>.Zero;
        Vector<ulong> c1 = Vector<ulong>.Zero, c2 = Vector<ulong>.Zero, d1 = Vector<ulong>.Zero, d2 = Vector<ulong>.Zero;
        int i = 0;
        for (; i + 4 <= blocks.Length; i += 4)
        {
            a1 += blocks[i];
            a2 += a1;
            b1 += blocks[i + 1];
            b2 += b1;
            c1 += blocks[i + 2];
            c2 += c1;
            d1 += blocks[i + 3];
            d2 += d1;
        }

        for (; i < blocks.Length; i++)
        {
            a1 += blocks[i];
            a2 += a1;
        }

        for (int lane = 0; lane < Vector<ulong>.Count; lane++)
        {
            checksum = (checksum ^ a1[lane]) * Factor;
            checksum = (checksum ^ a2[lane]) * Factor;
            checksum = (checksum ^ b1[lane]) * Factor;
            checksum = (checksum ^ b2[lane]) * Factor;
            checksum = (checksum ^ c1[lane]) * Factor;
            checksum = (checksum ^ c2[lane]) * Factor;
            checksum = (checksum ^ d1[lane]) * Factor;
            checksum = (checksum ^ d2[lane]) * Factor;
        }

        foreach (byte value in row[(blocks.Length * Vector<byte>.Count)..])
        {
            checksum = (checksum ^ value) * Factor;
        }

        return checksum;
    }
}
