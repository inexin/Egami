using System.Runtime.CompilerServices;

namespace Egami.Formats.JpegXr;

/// <summary>An adaptive scan order: positions that receive nonzero values move towards the front (T.832 adaptive scan).</summary>
internal sealed class JpegXrScan
{
    // Each scan index's position in the low byte and, above it, how often it has been taken.
    private readonly int[] _entries = new int[16];

    /// <summary>Restores the starting order and counts, as at the start of a tile.</summary>
    public void Reset(ReadOnlySpan<byte> order)
    {
        for (int i = 0; i < 16; i++)
        {
            _entries[i] = order[i];
        }

        ResetTotals();
    }

    /// <summary>Restores the counts, not the order: done every sixteen macroblocks of a tile.</summary>
    public void ResetTotals()
    {
        _entries[0] = (short.MaxValue << 8) | (_entries[0] & 255);
        for (int i = 1; i < 16; i++)
        {
            _entries[i] = ((32 - (2 * (i - 1))) << 8) | (_entries[i] & 255);
        }
    }

    /// <summary>Returns the coefficient position of scan index <paramref name="index"/> (0 to 15), and counts it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Take(int index)
    {
        int[] entries = _entries;
        int entry = entries[index] + 256;
        entries[index] = entry;
        if (index > 0)
        {
            int before = entries[index - 1];

            // Whether this one's count is now the greater, whatever the positions are.
            if ((entry | 255) > (before | 255))
            {
                entries[index] = before;
                entries[index - 1] = entry;
            }
        }

        return entry & 255;
    }
}

/// <summary>The adaptive count of a band's fixed length bits (T.832 adaptive coefficient normalization).</summary>
internal struct JpegXrModel
{
    private const int Weight = 70;

    public int Bits0;
    public int Bits1;
    private int _state0;
    private int _state1;

    /// <summary>Initializes the model of band 0 (DC), 1 (lowpass) or 2 (highpass).</summary>
    public JpegXrModel(int band) => Bits0 = Bits1 = (2 - band) * 4;

    /// <summary>Updates the model at the end of a macroblock with the number of significant values in luma and in chroma.</summary>
    public void Update(int luma, int chroma, int band, JpegXrInternalColor color, int channels)
    {
        luma *= band == 0 ? 240 : band == 1 ? 12 : 1;
        if (color == JpegXrInternalColor.Yuv420)
        {
            chroma *= band == 0 ? 120 : band == 1 ? 37 : 2;
        }
        else if (color == JpegXrInternalColor.Yuv422)
        {
            chroma *= band == 0 ? 120 : band == 1 ? 18 : 1;
        }
        else
        {
            ReadOnlySpan<int> weights = band switch
            {
                0 => [0, 240, 120, 80, 60, 48, 40, 34, 30, 27, 24, 22, 20, 18, 17, 16],
                1 => [0, 12, 6, 4, 3, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1],
                _ => [0, 16, 8, 5, 4, 3, 3, 2, 2, 2, 2, 1, 1, 1, 1, 1],
            };
            chroma *= weights[channels - 1];
            if (band == 2)
            {
                chroma >>= 4;
            }
        }

        Step(luma, ref _state0, ref Bits0);
        if (color != JpegXrInternalColor.YOnly)
        {
            Step(chroma, ref _state1, ref Bits1);
        }
    }

    private static void Step(int mean, ref int state, ref int bits)
    {
        int delta = (mean - Weight) >> 2;
        if (delta <= -8)
        {
            state += Math.Max(delta + 4, -16);
            if (state < -8)
            {
                if (bits == 0)
                {
                    state = -8;
                }
                else
                {
                    state = 0;
                    bits--;
                }
            }
        }
        else if (delta >= 8)
        {
            state += Math.Min(delta - 4, 15);
            if (state > 8)
            {
                if (bits >= 15)
                {
                    bits = 15;
                    state = 8;
                }
                else
                {
                    state = 0;
                    bits++;
                }
            }
        }
    }
}

/// <summary>The coded block pattern prediction model (T.832 predCBP): one state for luma and one for chroma.</summary>
internal struct JpegXrCbpModel
{
    public int Count0Luma;
    public int Count0Chroma;
    public int Count1Luma;
    public int Count1Chroma;
    public int StateLuma;
    public int StateChroma;

    public static JpegXrCbpModel Initial => new() { Count0Luma = -4, Count0Chroma = -4, Count1Luma = 4, Count1Chroma = 4 };
}

/// <summary>
/// The adaptive state of one tile column of one image plane: the codes, scans and models, reset at the start of every tile.
/// </summary>
internal sealed class JpegXrContext
{
    private static ReadOnlySpan<byte> LowpassOrder => [0, 1, 4, 5, 2, 8, 6, 9, 3, 12, 10, 7, 13, 11, 14, 15];

    // The highpass scans, through the position order of the 4x4 block's transform.
    private static ReadOnlySpan<byte> HorizontalOrder => [0, 5, 10, 12, 1, 2, 8, 4, 6, 9, 3, 14, 13, 7, 11, 15];

    private static ReadOnlySpan<byte> VerticalOrder => [0, 10, 2, 12, 5, 9, 4, 8, 1, 13, 6, 15, 14, 3, 11, 7];

    private readonly bool _manyBlockPatterns;

    public JpegXrContext(JpegXrInternalColor color)
    {
        _manyBlockPatterns = color is JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422 or JpegXrInternalColor.Yuv444;
        BlockPatternCount = new JpegXrAdaptiveCode(5);
        BlockPattern = new JpegXrAdaptiveCode(_manyBlockPatterns ? 9 : 5);
        Reset();
    }

    public JpegXrAdaptiveCode Run { get; } = new(5);

    public JpegXrAdaptiveCode ChromaPattern { get; } = new(4);

    public JpegXrAdaptiveCode DcColor { get; } = new(8);

    public JpegXrAdaptiveCode DcLevelLuma { get; } = new(7);

    public JpegXrAdaptiveCode DcLevelChroma { get; } = new(7);

    /// <summary>Gets the lowpass codes: first index and two index codes for luma, the same for chroma.</summary>
    public JpegXrAdaptiveCode[] LowpassIndex { get; } = [new(12), new(6), new(6), new(12), new(6), new(6)];

    public JpegXrAdaptiveCode[] LowpassLevel { get; } = [new(7), new(7)];

    public JpegXrAdaptiveCode[] HighpassIndex { get; } = [new(12), new(6), new(6), new(12), new(6), new(6)];

    public JpegXrAdaptiveCode[] HighpassLevel { get; } = [new(7), new(7)];

    /// <summary>Gets NUM_CBPHP's code.</summary>
    public JpegXrAdaptiveCode BlockPatternCount { get; }

    /// <summary>Gets NUM_BLKCBPHP's code.</summary>
    public JpegXrAdaptiveCode BlockPattern { get; }

    public JpegXrScan LowpassScan { get; } = new();

    public JpegXrScan HorizontalScan { get; } = new();

    public JpegXrScan VerticalScan { get; } = new();

    public JpegXrModel DcModel;

    public JpegXrModel LowpassModel;

    public JpegXrModel HighpassModel;

    public JpegXrCbpModel CbpModel;

    public int CbpCountZero;

    public int CbpCountMax;

    public int TrimFlexbits;

    public void Reset()
    {
        Run.Reset();
        ChromaPattern.Reset();
        DcColor.Reset();
        DcLevelLuma.Reset();
        DcLevelChroma.Reset();
        BlockPatternCount.Reset();
        BlockPattern.Reset();
        for (int i = 0; i < 6; i++)
        {
            LowpassIndex[i].Reset();
            HighpassIndex[i].Reset();
        }

        for (int i = 0; i < 2; i++)
        {
            LowpassLevel[i].Reset();
            HighpassLevel[i].Reset();
        }

        LowpassScan.Reset(LowpassOrder);
        HorizontalScan.Reset(HorizontalOrder);
        VerticalScan.Reset(VerticalOrder);
        DcModel = new JpegXrModel(0);
        LowpassModel = new JpegXrModel(1);
        HighpassModel = new JpegXrModel(2);
        CbpModel = JpegXrCbpModel.Initial;
        CbpCountZero = 1;
        CbpCountMax = 1;
    }

    public void AdaptLowpass()
    {
        Run.Adapt();
        ChromaPattern.Adapt();
        DcColor.Adapt();
        DcLevelLuma.Adapt();
        DcLevelChroma.Adapt();
        for (int i = 0; i < 6; i++)
        {
            LowpassIndex[i].Adapt();
        }

        LowpassLevel[0].Adapt();
        LowpassLevel[1].Adapt();
    }

    public void AdaptHighpass()
    {
        BlockPatternCount.Adapt();
        BlockPattern.Adapt();
        for (int i = 0; i < 6; i++)
        {
            HighpassIndex[i].Adapt();
        }

        HighpassLevel[0].Adapt();
        HighpassLevel[1].Adapt();
    }
}
