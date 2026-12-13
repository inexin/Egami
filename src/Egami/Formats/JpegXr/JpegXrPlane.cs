using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Egami.Formats.JpegXr;

/// <summary>The quantization steps in force in one tile column: per channel, and per QP index for lowpass and highpass.</summary>
internal sealed class JpegXrTileSteps
{
    public int[] Dc = [];
    public int[][] Lowpass = [];
    public int[][] Highpass = [];

    /// <summary>Gets or sets the bits of a macroblock's lowpass QP index, 0 when it has none.</summary>
    public int LowpassBits;

    public int HighpassBits;
}

/// <summary>What later macroblocks predict from: one channel of one decoded macroblock.</summary>
internal struct JpegXrPrediction
{
    public int Dc;
    public int QpIndex;
    public int Cbp;

    // The first row (A0 to A2) and first column (A3 to A5) of the lowpass coefficients; subsampled chroma uses fewer or others.
    public int A0;
    public int A1;
    public int A2;
    public int A3;
    public int A4;
    public int A5;
}

/// <summary>
/// One image plane (the primary image or the alpha plane): parses its macroblocks and leaves their dequantized and predicted
/// coefficients in the current macroblock row, ready for the inverse transform.
/// </summary>
internal sealed partial class JpegXrPlane
{
    // Where each 4x4 block of a macroblock starts, in decoding order, and each position of the second level block.
    private static ReadOnlySpan<byte> BlockOffset => [0, 64, 16, 80, 128, 192, 144, 208, 32, 96, 48, 112, 160, 224, 176, 240];

    private static ReadOnlySpan<byte> BlockOffset420 => [0, 32, 16, 48];

    private static ReadOnlySpan<byte> BlockOffset422 => [0, 64, 16, 80, 32, 96, 48, 112];

    private static ReadOnlySpan<byte> LowpassPosition => [0, 128, 64, 208, 32, 240, 48, 224, 16, 192, 80, 144, 112, 176, 96, 160];

    /// <summary>The order of the coefficients within a 4x4 block, as the transform takes them.</summary>
    private static ReadOnlySpan<byte> CoefficientPosition => [0, 5, 1, 6, 10, 12, 8, 14, 2, 4, 3, 7, 9, 13, 11, 15];

    private readonly JpegXrImageHeader _header;
    private readonly JpegXrPlaneHeader _plane;
    private readonly JpegXrContext[] _contexts;
    private readonly JpegXrTileSteps[] _steps;
    private readonly int[][] _dc;
    private readonly int[] _cbp;
    private readonly int[] _cbpDifference;
    private JpegXrPrediction[][] _prediction;
    private JpegXrPrediction[][] _predictionAbove;
    // HD Photo 1.0 only: each channel's highpass step at each macroblock of the row, for the overlap filter.
    private readonly int[][]? _legacySteps;

    // Which bands the file holds are read and which are used: the number of the first band dropped, as BANDS_PRESENT codes
    // them (0 all, 1 no flexbits, 2 no highpass, 3 DC only).
    private readonly int _keep;
    private readonly bool _parseLowpass;
    private readonly bool _parseHighpass;
    private readonly bool _clearDropped;
    private readonly int[]? _discard;
    private readonly int _scale;
    private bool _ownsRows;
    private int _qpLowpass;
    private int _qpHighpass;
    private int _orientation;

    /// <summary>Creates the plane's state; <see cref="Rent"/> readies it.</summary>
    /// <param name="header">The image's headers.</param>
    /// <param name="plane">The plane's header.</param>
    /// <param name="bands">The first band not wanted.</param>
    /// <param name="scale">The reduction the decode makes: 1, 4 or 16.</param>
    public JpegXrPlane(JpegXrImageHeader header, JpegXrPlaneHeader plane, int bands = 0, int scale = 1)
    {
        // A quarter size decode never looks at the highpass coefficients, and a sixteenth only at the DC ones.
        _keep = Math.Max(Math.Max(plane.Bands, bands), scale >= 16 ? 3 : scale >= 4 ? 2 : 0);

        // In frequency order an unwanted band's packet is left unread; in spatial order it is read past.
        _parseLowpass = plane.HasLowpass && !(header.Frequency && _keep >= 3);
        _parseHighpass = plane.HasHighpass && !(header.Frequency && _keep >= 2);
        _clearDropped = scale == 1 && _keep >= 2 && _parseHighpass;
        _discard = !header.Frequency && plane.Bands == 0 && _keep > 0 ? new int[16] : null;
        _scale = scale;
        _header = header;
        _plane = plane;
        Color = plane.Color;
        Channels = plane.Channels;
        int columns = header.TileColumns.Length;
        _contexts = new JpegXrContext[columns];
        _steps = new JpegXrTileSteps[columns];
        _dc = new int[Channels][];
        _cbp = new int[Channels];
        _cbpDifference = new int[Channels];
        _prediction = new JpegXrPrediction[Channels][];
        _predictionAbove = new JpegXrPrediction[Channels][];
        Current = new int[Channels][];
        Previous = new int[Channels][];
        for (int c = 0; c < Channels; c++)
        {
            _dc[c] = new int[16];
        }

        if (header.SubVersion == 0 && _parseHighpass)
        {
            _legacySteps = new int[Channels][];
            for (int c = 0; c < Channels; c++)
            {
                _legacySteps[c] = new int[header.MbWidth];
            }
        }
    }

    public JpegXrInternalColor Color { get; }

    public int Channels { get; }

    public bool Scaled => _plane.Scaled;

    /// <summary>Gets whether the lowpass band is read.</summary>
    public bool ReadsLowpass => _parseLowpass;

    /// <summary>Gets whether the highpass band is read.</summary>
    public bool ReadsHighpass => _parseHighpass;

    /// <summary>Gets whether the flexbits refine the highpass coefficients.</summary>
    public bool UsesFlexbits => _keep == 0;

    /// <summary>Gets the macroblock row being decoded, per channel, with one macroblock of margin on each side.</summary>
    public int[][] Current { get; private set; }

    public int[][] Previous { get; private set; }

    /// <summary>Gets the coefficients a macroblock holds for a channel: 256, or 64 and 128 for 4:2:0 and 4:2:2 chroma.</summary>
    public int BlockSize(int channel) => channel == 0 ? 256 : Color == JpegXrInternalColor.Yuv420 ? 64 : Color == JpegXrInternalColor.Yuv422 ? 128 : 256;

    public int RowLength(int channel) => (_header.MbWidth + 2) * BlockSize(channel);

    /// <summary>Rents what the plane decodes with.</summary>
    /// <param name="rows">Whether to rent coefficient rows too, or have them lent with <see cref="Bind"/>.</param>
    public void Rent(bool rows = true)
    {
        _ownsRows = rows;
        for (int c = 0; c < Channels; c++)
        {
            if (rows)
            {
                Current[c] = ArrayPool<int>.Shared.Rent(RowLength(c));
                Previous[c] = ArrayPool<int>.Shared.Rent(RowLength(c));
                Current[c].AsSpan().Clear();
                Previous[c].AsSpan().Clear();
            }

            _prediction[c] = ArrayPool<JpegXrPrediction>.Shared.Rent(_header.MbWidth);
            _predictionAbove[c] = ArrayPool<JpegXrPrediction>.Shared.Rent(_header.MbWidth);
            _prediction[c].AsSpan().Clear();
            _predictionAbove[c].AsSpan().Clear();
        }
    }

    public void Release()
    {
        for (int c = 0; c < Channels; c++)
        {
            if (_ownsRows && Current[c] is { } current)
            {
                ArrayPool<int>.Shared.Return(current);
                Current[c] = null!;
            }

            if (_ownsRows && Previous[c] is { } previous)
            {
                ArrayPool<int>.Shared.Return(previous);
                Previous[c] = null!;
            }

            if (_prediction[c] is { } prediction)
            {
                ArrayPool<JpegXrPrediction>.Shared.Return(prediction);
                _prediction[c] = null!;
            }

            if (_predictionAbove[c] is { } above)
            {
                ArrayPool<JpegXrPrediction>.Shared.Return(above);
                _predictionAbove[c] = null!;
            }
        }
    }

    /// <summary>Makes the current row the previous one and clears a row for the next.</summary>
    public void AdvanceRow()
    {
        (Current, Previous) = (Previous, Current);
        (_prediction, _predictionAbove) = (_predictionAbove, _prediction);
        for (int c = 0; c < Channels; c++)
        {
            Current[c].AsSpan(0, RowLength(c)).Clear();
        }
    }

    /// <summary>Lends the plane the rows it works on: coefficients of a macroblock row and, for the transform, of the one above.</summary>
    public void Bind(int[][] current, int[][]? previous)
    {
        Current = current;
        Previous = previous ?? Previous;
    }

    /// <summary>Clears the current row's macroblocks from <paramref name="first"/> up to <paramref name="end"/>, and the margin beside an edge.</summary>
    public void Clear(int first, int end)
    {
        int from = first == 0 ? 0 : first + 1;
        int to = end == _header.MbWidth ? end + 2 : end + 1;
        for (int c = 0; c < Channels; c++)
        {
            Current[c].AsSpan(from * BlockSize(c), (to - from) * BlockSize(c)).Clear();
        }
    }

    /// <summary>Makes the predictions of the current row those of the row above, as <see cref="AdvanceRow"/> does.</summary>
    public void AdvancePrediction() => (_prediction, _predictionAbove) = (_predictionAbove, _prediction);

    /// <summary>Resets a tile column's adaptive state at the start of a tile.</summary>
    public void StartTile(int column, int trimFlexbits)
    {
        // Made at the column's first tile: a parser on one of several threads sees only its own columns.
        _contexts[column] ??= new JpegXrContext(Color);
        _steps[column] ??= FrameSteps();
        _contexts[column].Reset();
        _contexts[column].TrimFlexbits = trimFlexbits;
    }

    /// <summary>Reads TILE_HEADER_DC.</summary>
    public void ReadTileHeaderDc(JpegXrBitReader bits, int column)
    {
        if (_plane.Dc is null)
        {
            _steps[column].Dc = JpegXrQuantizerIndexes.Read(bits, Channels).Steps(Scaled, shiftChroma: true);
        }
    }

    /// <summary>Reads TILE_HEADER_LOWPASS.</summary>
    public void ReadTileHeaderLowpass(JpegXrBitReader bits, int column)
    {
        if (!_parseLowpass || _plane.Lowpass is not null)
        {
            return;
        }

        JpegXrTileSteps tile = _steps[column];
        tile.LowpassBits = 0;
        if (bits.ReadBit())
        {
            tile.Lowpass = [tile.Dc];
            return;
        }

        int count = (int)bits.Read(4) + 1;
        tile.LowpassBits = IndexBits(count);
        tile.Lowpass = new int[count][];
        for (int i = 0; i < count; i++)
        {
            tile.Lowpass[i] = JpegXrQuantizerIndexes.Read(bits, Channels).Steps(Scaled, shiftChroma: true);
        }
    }

    /// <summary>Reads TILE_HEADER_HIGHPASS.</summary>
    public void ReadTileHeaderHighpass(JpegXrBitReader bits, int column)
    {
        if (!_parseHighpass || _plane.Highpass is not null)
        {
            return;
        }

        JpegXrTileSteps tile = _steps[column];
        tile.HighpassBits = 0;
        if (bits.ReadBit())
        {
            tile.Highpass = tile.Lowpass;
            return;
        }

        int count = (int)bits.Read(4) + 1;
        tile.HighpassBits = IndexBits(count);
        tile.Highpass = new int[count][];
        for (int i = 0; i < count; i++)
        {
            tile.Highpass[i] = JpegXrQuantizerIndexes.Read(bits, Channels).Steps(Scaled, shiftChroma: false);
        }
    }

    private static int IndexBits(int count) => count < 2 ? 0 : count < 4 ? 1 : count < 6 ? 2 : count < 10 ? 3 : 4;

    private static int ReadQpIndex(JpegXrBitReader bits, int size) => bits.ReadBit() ? (int)bits.Read(size) + 1 : 0;

    private JpegXrTileSteps FrameSteps()
    {
        JpegXrTileSteps steps = new();
        if (_plane.Dc is { } dc)
        {
            steps.Dc = dc.Steps(Scaled, shiftChroma: true);
        }

        if (_plane.Lowpass is { } lowpass)
        {
            steps.Lowpass = [lowpass.Steps(Scaled, shiftChroma: true)];
        }

        if (_plane.Highpass is { } highpass)
        {
            steps.Highpass = [highpass.Steps(Scaled, shiftChroma: _plane.HighpassUsesLowpass)];
        }

        return steps;
    }

    /// <summary>
    /// Decodes the macroblock at <paramref name="mbX"/> of the current row: its coefficients, dequantized and with the
    /// predictions added.
    /// </summary>
    public void DecodeMacroblock(in JpegXrStreams streams, int column, int mbX, bool left, bool top, bool adapt, bool resetScans)
    {
        JpegXrContext context = _contexts[column];
        JpegXrTileSteps steps = _steps[column];

        // In spatial order a macroblock starts with its QP indexes; in frequency order each leads its own band's data.
        bool frequency = _header.Frequency;
        _qpLowpass = 0;
        _qpHighpass = 0;
        if (!frequency && _parseLowpass)
        {
            ReadLowpassIndex(streams.Dc, steps);
            if (_parseHighpass)
            {
                ReadHighpassIndex(streams.Dc, steps);
            }
        }

        DecodeDc(streams.Dc, context);
        if (!_parseLowpass && adapt)
        {
            context.DcColor.Adapt();
            context.DcLevelLuma.Adapt();
            context.DcLevelChroma.Adapt();
        }

        if (_parseLowpass)
        {
            if (resetScans)
            {
                context.LowpassScan.ResetTotals();
            }

            JpegXrBitReader lowpass = streams.Lowpass ?? throw MissingBand();
            if (frequency)
            {
                ReadLowpassIndex(lowpass, steps);
            }

            DecodeLowpass(lowpass, context);
            if (adapt)
            {
                context.AdaptLowpass();
            }
        }

        PredictDcAndLowpass(mbX, left, top);
        StorePrediction(mbX);
        Dequantize(mbX, steps);

        if (_parseHighpass)
        {
            if (resetScans)
            {
                context.HorizontalScan.ResetTotals();
                context.VerticalScan.ResetTotals();
            }

            JpegXrBitReader highpass = streams.Highpass ?? throw MissingBand();
            if (frequency)
            {
                ReadHighpassIndex(highpass, steps);
            }

            if (_legacySteps is not null)
            {
                for (int c = 0; c < Channels; c++)
                {
                    _legacySteps[c][mbX] = steps.Highpass[_qpHighpass][c];
                }
            }

            DecodeBlockPatterns(highpass, context);
            PredictBlockPatterns(context, mbX, left, top);
            DecodeHighpass(highpass, streams.Flexbits, context, mbX, steps);
            if (adapt)
            {
                context.AdaptHighpass();
            }
        }

        if (_keep < 2)
        {
            PredictHighpass(mbX);
        }
        else if (_clearDropped)
        {
            ClearHighpass(mbX);
        }
    }

    // Everything but the first coefficient of each block, which is the lowpass one.
    private void ClearHighpass(int mbX)
    {
        for (int c = 0; c < Channels; c++)
        {
            int size = BlockSize(c);
            Span<int> blocks = Current[c].AsSpan((mbX + 1) * size, size);
            for (int at = 0; at < size; at += 16)
            {
                blocks.Slice(at + 1, 15).Clear();
            }
        }
    }

    private void ReadLowpassIndex(JpegXrBitReader bits, JpegXrTileSteps steps)
    {
        if (steps.LowpassBits > 0)
        {
            _qpLowpass = ReadQpIndex(bits, steps.LowpassBits);
        }

        if (_qpLowpass >= steps.Lowpass.Length)
        {
            throw MissingQuantizer();
        }
    }

    private void ReadHighpassIndex(JpegXrBitReader bits, JpegXrTileSteps steps)
    {
        if (steps.HighpassBits > 0)
        {
            _qpHighpass = ReadQpIndex(bits, steps.HighpassBits);
        }
        else if (steps.Highpass.Length > 1)
        {
            _qpHighpass = _qpLowpass;
        }

        if (_qpHighpass >= steps.Highpass.Length)
        {
            throw MissingQuantizer();
        }
    }

    private static InvalidDataException MissingQuantizer() => new("A macroblock names a quantizer its tile does not have.");

    private static InvalidDataException MissingBand() => new("The alpha plane holds a band the image's frequency order has no packet for.");

    private void Dequantize(int mbX, JpegXrTileSteps steps)
    {
        for (int c = 0; c < Channels; c++)
        {
            int[] row = Current[c];
            int at = (mbX + 1) * BlockSize(c);
            int[] dc = _dc[c];
            row[at] = dc[0] * steps.Dc[c];
            if (_keep >= 3 || !_parseLowpass)
            {
                continue;
            }

            int step = steps.Lowpass[_qpLowpass][c];
            if (c == 0 || Color is not (JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422))
            {
                for (int i = 1; i < 16; i++)
                {
                    row[at + LowpassPosition[i]] = dc[i] * step;
                }
            }
            else if (Color == JpegXrInternalColor.Yuv422)
            {
                row[at + 64] = dc[1] * step;
                row[at + 16] = dc[2] * step;
                row[at + 80] = dc[3] * step;
                row[at + 32] = dc[4] * step;
                row[at + 96] = dc[5] * step;
                row[at + 48] = dc[6] * step;
                row[at + 112] = dc[7] * step;
            }
            else
            {
                row[at + 32] = dc[1] * step;
                row[at + 16] = dc[2] * step;
                row[at + 48] = dc[3] * step;
            }
        }
    }

    /// <summary>Reads MB_DC.</summary>
    private void DecodeDc(JpegXrBitReader bits, JpegXrContext context)
    {
        for (int c = 0; c < Channels; c++)
        {
            _dc[c].AsSpan().Clear();
        }

        int luma = 0;
        int chroma = 0;
        int modelBits = context.DcModel.Bits0;
        if (Color is JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422 or JpegXrInternalColor.Yuv444)
        {
            int present = context.DcColor.DecodeFixed(bits);
            _dc[0][0] = DecodeDcValue(bits, context.DcLevelLuma, (present >> 2) != 0, modelBits, ref luma);
            modelBits = context.DcModel.Bits1;
            _dc[1][0] = DecodeDcValue(bits, context.DcLevelChroma, (present & 2) != 0, modelBits, ref chroma);
            _dc[2][0] = DecodeDcValue(bits, context.DcLevelChroma, (present & 1) != 0, modelBits, ref chroma);
        }
        else
        {
            for (int c = 0; c < Channels; c++)
            {
                if (c == 0)
                {
                    _dc[c][0] = DecodeDcValue(bits, context.DcLevelLuma, bits.ReadBit(), modelBits, ref luma);
                    modelBits = context.DcModel.Bits1;
                }
                else
                {
                    _dc[c][0] = DecodeDcValue(bits, context.DcLevelLuma, bits.ReadBit(), modelBits, ref chroma);
                }
            }
        }

        context.DcModel.Update(luma, chroma, 0, Color, Channels);
    }

    private static int DecodeDcValue(JpegXrBitReader bits, JpegXrAdaptiveCode code, bool significant, int modelBits, ref int count)
    {
        int value = 0;
        if (significant)
        {
            value = DecodeAbsoluteLevel(bits, code) - 1;
            count++;
        }

        if (modelBits != 0)
        {
            value = (value << modelBits) | (int)bits.Read(modelBits);
        }

        return value != 0 && bits.ReadBit() ? -value : value;
    }

    /// <summary>Reads DECODE_ABS_LEVEL: a level of 2 or more.</summary>
    private static int DecodeAbsoluteLevel(JpegXrBitReader bits, JpegXrAdaptiveCode code)
    {
        int index = code.Decode(bits);
        if (index < 2)
        {
            return index + 2;
        }

        if (index < 6)
        {
            // Indexes 2 to 5 start at 4, 6, 10 and 14 with 1, 2, 2 and 2 further bits.
            ReadOnlySpan<byte> start = [4, 6, 10, 14];
            return start[index - 2] + (int)bits.Read(index == 2 ? 1 : 2);
        }

        int size = (int)bits.Read(4) + 4;
        if (size == 19)
        {
            size += (int)bits.Read(2);
            if (size == 22)
            {
                size += (int)bits.Read(3);
            }
        }

        return 2 + (1 << size) + (int)bits.Read(size);
    }
}
