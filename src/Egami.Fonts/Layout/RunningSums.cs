using System.Runtime.CompilerServices;

namespace Egami.Fonts.Layout;

/// <summary>
/// Running sums kept as single-precision values from the start of each block of 4,096, with each block's start in double
/// precision, so the difference of two sums stays exact however long the text is.
/// </summary>
internal static class RunningSums
{
    private const int Shift = 12;
    private const int Mask = (1 << Shift) - 1;

    /// <summary>The blocks' starts for <paramref name="count"/> values, or null when they fit in one block.</summary>
    public static double[]? Blocks(int count) => count > Mask ? new double[(count >> Shift) + 1] : null;

    /// <summary>Sets the sum after the value at <paramref name="i"/>; the sums before it must be set.</summary>
    public static void Add(float[] sums, double[]? blocks, int i, float value)
    {
        sums[i + 1] = sums[i] + value;
        if (blocks is not null && ((i + 1) & Mask) == 0)
        {
            blocks[(i + 1) >> Shift] = blocks[i >> Shift] + sums[i + 1];
            sums[i + 1] = 0;
        }
    }

    /// <summary>The sum of the values in <c>[start, end)</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Between(float[] sums, double[]? blocks, int start, int end) => blocks is null
        ? sums[end] - sums[start]
        : (float)(blocks[end >> Shift] - blocks[start >> Shift]) + (sums[end] - sums[start]);
}
