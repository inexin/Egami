using System.Buffers;
using System.Runtime.InteropServices;

namespace Egami.Formats.JpegXr;

/// <summary>The pixels a JPEG XR image decodes to.</summary>
internal enum JpegXrNatural
{
    Gray8,
    Gray16,
    GrayF32,
    Bgr555,
    Bgr565,
    Rgb10A2,
    Rgb8,
    Rgba8,
    Rgb16,
    Rgba16,
    RgbaF16,
    RgbF32,
    RgbaF32,
    Cmyk8,
    Cmyk16,
}

/// <summary>
/// The packets one tile column is read from. In spatial order all four are the same reader; in frequency order each band has
/// its own, and those of the bands the image does not hold are null.
/// </summary>
internal readonly record struct JpegXrStreams(JpegXrBitReader Dc, JpegXrBitReader? Lowpass, JpegXrBitReader? Highpass, JpegXrBitReader? Flexbits);

/// <summary>
/// The part of an image a decoder produces: a reduction of 1, 4 (from the DC and lowpass bands) or 16 (from the DC band), the
/// bands used, and a window in the reduced image, whose size is the stored size divided and rounded up.
/// </summary>
internal readonly record struct JpegXrView(int Scale, JpegXrBands Bands, Rect Window)
{
    /// <summary>Returns the whole image at full size with every band.</summary>
    public static JpegXrView Full(JpegXrImageHeader header) => new(1, JpegXrBands.All, new Rect(0, 0, header.Width, header.Height));
}

/// <summary>
/// Decodes a JPEG XR image to rows of its natural pixels, one macroblock row at a time (T.832 clauses 8 and 9). The color
/// conversion, rounding and chroma interpolation follow Microsoft's jxrlib, so that the output is the same as its.
/// </summary>
internal sealed partial class JpegXrDecoder : IDisposable
{
    // Where each sample of a 4x4 block is, row by row, in the transform's order.
    private static ReadOnlySpan<byte> Within => [0, 1, 5, 4, 2, 3, 7, 6, 10, 11, 15, 14, 8, 9, 13, 12];

    private readonly byte[] _data;
    private readonly int _end;
    private readonly JpegXrImageHeader _header;
    private readonly JpegXrNatural _natural;
    private readonly bool _premultiplied;
    private readonly JpegXrDecoder? _alphaImage;
    private readonly JpegXrPlane _primary;
    private readonly JpegXrPlane? _alpha;
    private readonly JpegXrStreams[] _readers;
    private readonly bool _raw;

    // Parses on the calling thread, into the planes it transforms; null when jobs parse ahead.
    private readonly Parser? _parser;

    // The reduction, the samples a macroblock's side gives, and the lines' width.
    private readonly int _scale;
    private readonly int _samples;
    private readonly int _lineWidth;

    // The window's size, and its corner in the lines and in the image's rows of samples.
    private readonly int _width;
    private readonly int _height;
    private readonly int _left;
    private readonly int _top;

    // The macroblocks the window needs: what the overlap filters and chroma interpolation reach is two beyond it.
    private readonly int _firstColumn;
    private readonly int _lastColumn;
    private readonly int _firstRow;

    // One macroblock row as lines of samples: the primary image's channels, then alpha.
    private int[]? _lines;

    // One output row, channel after channel.
    private int[]? _values;
    private int _nextRow;
    private readonly int _tileRow;
    private int _heldRow = -1;

    /// <summary>
    /// Creates a decoder. The caller has checked the image's size and <see cref="WorkingBytes"/> against its limits, and that
    /// the header fits the file's pixel format.
    /// </summary>
    /// <param name="data">The file.</param>
    /// <param name="end">The end of the codestream in <paramref name="data"/>.</param>
    /// <param name="header">The codestream's headers, with its index table.</param>
    /// <param name="natural">The pixels <see cref="ReadRow"/> produces.</param>
    /// <param name="hasAlpha">Whether the pixel format has alpha, to be read with the color.</param>
    /// <param name="premultiplied">Whether to divide the stored color by alpha.</param>
    /// <param name="raw">Whether channels are wanted as stored.</param>
    /// <param name="alphaImage">The separate alpha image of a container, or null, decoding the same view.</param>
    /// <param name="view">The reduction, bands and window.</param>
    /// <param name="parallelism">The most threads to decode on.</param>
    /// <param name="forcePipeline">Whether to use them for an image too small to gain, for tests.</param>
    public JpegXrDecoder(byte[] data, int end, JpegXrImageHeader header, JpegXrNatural natural, bool hasAlpha, bool premultiplied, bool raw, JpegXrDecoder? alphaImage, JpegXrView view,
        int parallelism = 1, bool forcePipeline = false)
    {
        _data = data;
        _end = end;
        _header = header;
        _natural = natural;
        _premultiplied = premultiplied;
        _raw = raw;
        _alphaImage = alphaImage;
        _scale = view.Scale;
        _samples = 16 / _scale;
        _lineWidth = header.MbWidth * _samples;
        _width = view.Window.Width;
        _height = view.Window.Height;

        // As jxrlib, a reduced image samples the coded one at multiples of the scale from the first one inside the margin.
        _left = Math.Min((header.MarginLeft + _scale - 1) / _scale, _lineWidth - ((header.Width + _scale - 1) / _scale)) + view.Window.X;
        _top = Math.Min((header.MarginTop + _scale - 1) / _scale, (header.MbHeight * _samples) - ((header.Height + _scale - 1) / _scale)) + view.Window.Y;
        _firstColumn = Math.Max(0, (_left / _samples) - 2);
        _lastColumn = Math.Min(header.MbWidth - 1, ((_left + _width - 1) / _samples) + 2);
        _firstRow = Math.Max(0, (_top / _samples) - 2);
        Channels = ColorChannels(header);
        HasAlpha = hasAlpha && (header.Alpha is not null || alphaImage is not null);
        _primary = new JpegXrPlane(header, header.Primary, (int)view.Bands, _scale);
        _readers = new JpegXrStreams[header.TileColumns.Length];
        if (header.Alpha is { } alpha)
        {
            // Interleaved alpha is in the same stream, so it is decoded even when the pixels have no room for it.
            _alpha = new JpegXrPlane(header, alpha, (int)view.Bands, _scale);
        }

        _lines = ArrayPool<int>.Shared.Rent((_primary.Channels + 1) * _samples * _lineWidth);

        // Tiles are decoded on their own, so decoding starts with the tile row that holds the first row needed.
        while (_tileRow + 1 < header.TileRows.Length && header.TileRows[_tileRow + 1] <= _firstRow)
        {
            _tileRow++;
        }

        _nextRow = header.TileRows[_tileRow];
        _tileRow--;

        int parsers = Parsers(header, ParsedPixels, parallelism, forcePipeline);
        _primary.Rent(rows: parsers == 0);
        _alpha?.Rent(rows: parsers == 0);
        if (parsers == 0)
        {
            _parser = new Parser(_primary, _alpha, _tileRow, 0, null);
        }
        else
        {
            StartParallel(parsers, view.Bands);
        }
    }

    /// <summary>Gets the number of color channels of <see cref="ReadValues"/>.</summary>
    public int Channels { get; }

    /// <summary>Gets whether <see cref="ReadValues"/> gives alpha after the color channels.</summary>
    public bool HasAlpha { get; }

    /// <summary>Gets whether the codestream ended before the macroblocks decoded so far did.</summary>
    public bool Truncated { get; private set; }

    /// <summary>Gets how many pixels' macroblocks are parsed for the window: whole tile columns, from the top of a tile row.</summary>
    public long ParsedPixels
    {
        get
        {
            int[] columns = _header.TileColumns;
            long across = 0;
            for (int column = 0; column < columns.Length; column++)
            {
                if (Needs(column))
                {
                    across += (column + 1 < columns.Length ? columns[column + 1] : _header.MbWidth) - columns[column];
                }
            }

            int start = 0;
            foreach (int row in _header.TileRows)
            {
                start = row <= _firstRow ? row : start;
            }

            int end = Math.Min(_header.MbHeight - 1, ((_top + _height - 1) / _samples) + 2);
            return across * (end + 1 - start) * 256;
        }
    }

    /// <summary>Returns about the bytes a decoder of <paramref name="header"/>'s image holds, without the file.</summary>
    public static long WorkingBytes(JpegXrImageHeader header, int parallelism)
    {
        int channels = header.Primary.Channels + (header.Alpha is null ? 0 : 1);
        int held = Parsers(header, (long)header.Width * header.Height, parallelism, force: false) == 0 ? 2 : RingRows;
        long rows = (long)held * channels * (header.MbWidth + 2L) * 256;
        long lines = (header.Primary.Channels + 1L) * 16 * 16 * header.MbWidth;
        long values = (header.Primary.Channels + 4L) * header.Width;
        long predictions = 2L * channels * header.MbWidth * 36;
        long tiles = (long)header.TileColumns.Length * 2048;
        return ((rows + lines + values) * sizeof(int)) + predictions + tiles;
    }

    public void Dispose()
    {
        ReleaseParallel();
        _primary.Release();
        _alpha?.Release();
        _alphaImage?.Dispose();
        if (_lines is { } lines)
        {
            _lines = null;
            ArrayPool<int>.Shared.Return(lines);
        }

        if (_values is { } values)
        {
            _values = null;
            ArrayPool<int>.Shared.Return(values);
        }
    }

    /// <summary>
    /// Writes row <paramref name="y"/> of the window as natural pixels. Rows are asked for from the top down; a row may be asked
    /// for again only while the next macroblock row has not been.
    /// </summary>
    public void ReadRow(int y, Span<byte> row, CancellationToken cancellationToken)
    {
        int count = (Channels + 1) * _width;
        _values ??= ArrayPool<int>.Shared.Rent(count);
        Span<int> values = _values.AsSpan(0, count);
        ReadValues(y, values, cancellationToken);
        Pack(values, row);
        if (_premultiplied)
        {
            Unpremultiply(row);
        }
    }

    private void Unpremultiply(Span<byte> row)
    {
        if (_natural == JpegXrNatural.Rgba8)
        {
            for (int i = 0; i + 4 <= row.Length; i += 4)
            {
                int a = row[i + 3];
                for (int c = 0; c < 3 && a < 255; c++)
                {
                    row[i + c] = a == 0 ? (byte)0 : (byte)Math.Min(255, ((row[i + c] * 510) + a) / (2 * a));
                }
            }
        }
        else if (_natural == JpegXrNatural.Rgba16)
        {
            Span<ushort> samples = MemoryMarshal.Cast<byte, ushort>(row);
            for (int i = 0; i + 4 <= samples.Length; i += 4)
            {
                long a = samples[i + 3];
                for (int c = 0; c < 3 && a < 65535; c++)
                {
                    samples[i + c] = a == 0 ? (ushort)0 : (ushort)Math.Min(65535, ((samples[i + c] * 131070L) + a) / (2 * a));
                }
            }
        }
        else if (_natural == JpegXrNatural.RgbaF32)
        {
            Span<float> samples = MemoryMarshal.Cast<byte, float>(row);
            for (int i = 0; i + 4 <= samples.Length; i += 4)
            {
                float a = samples[i + 3];
                for (int c = 0; c < 3; c++)
                {
                    samples[i + c] = a == 0 ? 0 : samples[i + c] / a;
                }
            }
        }
        else if (_natural == JpegXrNatural.RgbaF16)
        {
            Span<Half> samples = MemoryMarshal.Cast<byte, Half>(row);
            for (int i = 0; i + 4 <= samples.Length; i += 4)
            {
                float a = (float)samples[i + 3];
                for (int c = 0; c < 3; c++)
                {
                    samples[i + c] = a == 0 ? Half.Zero : (Half)((float)samples[i + c] / a);
                }
            }
        }
    }

    // Decodes and transforms until one more macroblock row is finished, and lays it out as lines.
    private void DecodeNext()
    {
        do
        {
            int row = _nextRow;
            if (_parser is null)
            {
                BindRow(row);
            }
            else if (row < _header.MbHeight)
            {
                DecodeRow(_parser, row);
                Truncated |= _parser.Truncated;
            }

            for (int column = _firstColumn; row >= _firstRow && column <= _lastColumn + 1; column++)
            {
                _primary.InverseTransform(column, row);
                _alpha?.InverseTransform(column, row);
            }

            if (row > _firstRow)
            {
                Arrange(row - 1);
                _heldRow = row - 1;
            }

            if (_parser is not null)
            {
                _primary.AdvanceRow();
                _alpha?.AdvanceRow();
            }

            _nextRow++;
        }
        while (_heldRow < 0);
    }

    private void DecodeRow(Parser parser, int row)
    {
        int[] rows = _header.TileRows;
        int[] columns = _header.TileColumns;
        if (parser.TileRow + 1 < rows.Length && rows[parser.TileRow + 1] == row)
        {
            parser.TileRow++;
            StartTileRow(parser);
        }

        bool top = row == rows[parser.TileRow];
        for (int column = 0; column < columns.Length; column++)
        {
            if (!parser.Owns(column) || !Needs(column))
            {
                continue;
            }

            JpegXrStreams streams = _readers[column];
            int first = columns[column];
            int end = column + 1 < columns.Length ? columns[column + 1] : _header.MbWidth;
            if (top)
            {
                parser.Primary.ReadTileHeaderDc(streams.Dc, column);
                parser.Alpha?.ReadTileHeaderDc(streams.Dc, column);
                if (streams.Lowpass is { } lowpass)
                {
                    parser.Primary.ReadTileHeaderLowpass(lowpass, column);
                    parser.Alpha?.ReadTileHeaderLowpass(lowpass, column);
                }

                if (streams.Highpass is { } highpass)
                {
                    parser.Primary.ReadTileHeaderHighpass(highpass, column);
                    parser.Alpha?.ReadTileHeaderHighpass(highpass, column);
                }
            }

            for (int mbX = first; mbX < end; mbX++)
            {
                bool reset = ((mbX - first) & 15) == 0;
                bool adapt = reset || mbX + 1 == end;
                parser.Primary.DecodeMacroblock(streams, column, mbX, mbX == first, top, adapt, reset);
                parser.Alpha?.DecodeMacroblock(streams, column, mbX, mbX == first, top, adapt, reset);
            }

            parser.Truncated |= streams.Dc.Overrun || streams.Lowpass is { Overrun: true } || streams.Highpass is { Overrun: true }
                || streams.Flexbits is { Overrun: true };
        }
    }

    // Whether a tile column holds any of the macroblocks the window needs.
    private bool Needs(int column)
    {
        int[] columns = _header.TileColumns;
        int end = column + 1 < columns.Length ? columns[column + 1] : _header.MbWidth;
        return columns[column] <= _lastColumn && end > _firstColumn;
    }

    // Each tile of a tile row has its own packet, or in frequency order one per band, found through the index table.
    private void StartTileRow(Parser parser)
    {
        int columns = _header.TileColumns.Length;
        int bands = _header.Frequency ? 4 - _header.Primary.Bands : 1;
        bool lowpassRead = parser.Primary.ReadsLowpass || parser.Alpha is { ReadsLowpass: true };
        bool highpassRead = parser.Primary.ReadsHighpass || parser.Alpha is { ReadsHighpass: true };
        bool flexbitsUsed = parser.Primary.UsesFlexbits || parser.Alpha is { UsesFlexbits: true };
        for (int column = 0; column < columns; column++)
        {
            if (!parser.Owns(column) || !Needs(column))
            {
                continue;
            }

            int entry = ((columns * parser.TileRow) + column) * bands;
            JpegXrBitReader first = StartPacket(parser, entry, required: true);
            int trim = 0;
            JpegXrStreams streams;
            if (!_header.Frequency)
            {
                trim = _header.TrimFlexbits ? (int)first.Read(4) : 0;
                streams = new JpegXrStreams(first, first, first, first);
            }
            else
            {
                JpegXrBitReader? lowpass = bands > 1 && lowpassRead ? StartPacket(parser, entry + 1, required: true) : null;
                JpegXrBitReader? highpass = bands > 2 && highpassRead ? StartPacket(parser, entry + 2, required: true) : null;
                JpegXrBitReader? flexbits = null;
                if (bands > 3 && flexbitsUsed)
                {
                    // Like jxrlib, a damaged flexbits packet header is no error: the bits only refine.
                    flexbits = StartPacket(parser, entry + 3, required: false);
                    trim = _header.TrimFlexbits ? (int)flexbits.Read(4) : 0;
                }

                streams = new JpegXrStreams(first, lowpass, highpass, flexbits);
            }

            parser.Primary.StartTile(column, trim);
            parser.Alpha?.StartTile(column, trim);
            _readers[column] = streams;
        }
    }

    // A reader after the start code and the byte that follows it.
    private JpegXrBitReader StartPacket(Parser parser, int entry, bool required)
    {
        long offset = _header.DataStart;
        if (_header.IndexTable is { } table)
        {
            offset += table[entry];
        }

        if (offset < 0 || offset > _end - 4)
        {
            parser.Truncated = true;
            offset = _end;
        }

        JpegXrBitReader bits = new(_data, (int)offset, _end);
        uint start = bits.Read(24);
        if (required && start != 1 && offset < _end)
        {
            throw new InvalidDataException("A tile does not start with its start code.");
        }

        bits.Skip(8);
        return bits;
    }

    // Copies a finished macroblock row out of the transform's order into lines, and brings the chroma to full resolution.
    private void Arrange(int mbRow)
    {
        int width = _lineWidth;
        int stride = _samples * width;
        Span<int> lines = _lines;
        Channel(_primary.Previous[0], lines);
        if (_header.OutputColor != JpegXrOutputColor.YOnly)
        {
            for (int c = 1; c < _primary.Channels; c++)
            {
                Span<int> target = lines.Slice(c * stride, stride);
                switch (_primary.Color)
                {
                    case JpegXrInternalColor.Yuv420 when _scale > 1:
                        Reduced420(_primary.Previous[c], target);
                        break;
                    case JpegXrInternalColor.Yuv420:
                        Upsample420(_primary.Previous[c], mbRow + 1 < _header.MbHeight ? _primary.Current[c] : null, target);
                        break;
                    case JpegXrInternalColor.Yuv422 when _scale > 1:
                        Reduced422(_primary.Previous[c], target);
                        break;
                    case JpegXrInternalColor.Yuv422:
                        Upsample422(_primary.Previous[c], target);
                        break;
                    default:
                        Channel(_primary.Previous[c], target);
                        break;
                }
            }
        }

        if (_alpha is not null)
        {
            Channel(_alpha.Previous[0], lines.Slice(_primary.Channels * stride, stride));
        }
    }

    // A channel with 16x16 samples to a macroblock: all of them, or the first of each block or macroblock.
    private void Channel(int[] source, Span<int> target)
    {
        int width = _lineWidth;
        for (int mb = _firstColumn; mb <= _lastColumn; mb++)
        {
            int at = (mb + 1) * 256;
            if (_scale == 1)
            {
                for (int y = 0; y < 16; y++)
                {
                    Span<int> line = target.Slice((y * width) + (mb * 16), 16);
                    for (int x = 0; x < 16; x++)
                    {
                        line[x] = source[at + ((x >> 2) << 6) + ((y >> 2) << 4) + Within[((y & 3) << 2) | (x & 3)]];
                    }
                }

                continue;
            }

            for (int y = 0; y < _samples; y++)
            {
                for (int x = 0; x < _samples; x++)
                {
                    target[(y * width) + (mb * _samples) + x] = source[at + (x << 6) + (y << 4)];
                }
            }
        }
    }

    // 8 wide and 16 high to a macroblock: the chroma samples go to the even columns, and the odd ones are interpolated.
    private void Upsample422(int[] source, Span<int> target)
    {
        int width = _lineWidth;
        for (int mb = _firstColumn; mb <= _lastColumn; mb++)
        {
            int at = (mb + 1) * 128;
            for (int y = 0; y < 16; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    target[(y * width) + (mb * 16) + (x * 2)] = source[at + ((x >> 2) << 6) + ((y >> 2) << 4) + Within[((y & 3) << 2) | (x & 3)]];
                }
            }
        }

        InterpolateColumns(target);
    }

    // 8x8 to a macroblock. The rows are interpolated first, the last one with the first of the macroblock row below.
    private void Upsample420(int[] source, int[]? below, Span<int> target)
    {
        int width = _lineWidth;
        for (int mb = _firstColumn; mb <= _lastColumn; mb++)
        {
            int at = (mb + 1) * 64;
            for (int x = 0; x < 8; x++)
            {
                int column = (mb * 16) + (x * 2);
                int offset = at + ((x >> 2) << 5);
                for (int y = 0; y < 8; y++)
                {
                    target[(y * 2 * width) + column] = source[offset + ((y >> 2) << 4) + Within[((y & 3) << 2) | (x & 3)]];
                }

                for (int y = 1; y < 15; y += 2)
                {
                    target[(y * width) + column] = (target[((y - 1) * width) + column] + target[((y + 1) * width) + column] + 1) >> 1;
                }

                int above = target[(14 * width) + column];
                target[(15 * width) + column] = below is null ? above : (below[offset + Within[x & 3]] + above + 1) >> 1;
            }
        }

        InterpolateColumns(target);
    }

    // The reduced chroma of 4:2:2: the DC of each chroma block, every other column interpolated, as jxrlib does it.
    private void Reduced422(int[] source, Span<int> target)
    {
        int width = _lineWidth;
        for (int mb = _firstColumn; mb <= _lastColumn; mb++)
        {
            int at = (mb + 1) * 128;
            for (int y = 0; y < _samples; y++)
            {
                for (int x = 0; x < _samples; x += 2)
                {
                    target[(y * width) + (mb * _samples) + x] = source[at + ((x >> 1) << 6) + (y << 4)];
                }
            }
        }

        if (_samples > 1)
        {
            InterpolateReduced(target);
        }
    }

    // And of 4:2:0, whose rows are interpolated within the macroblock only.
    private void Reduced420(int[] source, Span<int> target)
    {
        int width = _lineWidth;
        for (int mb = _firstColumn; mb <= _lastColumn; mb++)
        {
            int at = (mb + 1) * 64;
            for (int x = 0; x < _samples; x += 2)
            {
                int column = (mb * _samples) + x;
                int block = at + ((x >> 1) << 5);
                if (_samples == 1)
                {
                    target[column] = source[block];
                    continue;
                }

                int top = source[block];
                int bottom = source[block + 16];
                target[column] = top;
                target[width + column] = (top + bottom + 1) >> 1;
                target[(2 * width) + column] = bottom;
                target[(3 * width) + column] = bottom;
            }
        }

        if (_samples > 1)
        {
            InterpolateReduced(target);
        }
    }

    // The odd columns of reduced chroma. jxrlib averages a macroblock's last one with the macroblock's own first column, not
    // the next one's, and repeats its neighbour in the image's last macroblock.
    private void InterpolateReduced(Span<int> target)
    {
        for (int y = 0; y < _samples; y++)
        {
            Span<int> line = target.Slice(y * _lineWidth, _lineWidth);
            for (int mb = _firstColumn; mb <= _lastColumn; mb++)
            {
                int at = mb * 4;
                line[at + 1] = (line[at] + line[at + 2] + 1) >> 1;
                line[at + 3] = mb == _header.MbWidth - 1 ? line[at + 2] : (line[at + 2] + line[at] + 1) >> 1;
            }
        }
    }

    private void InterpolateColumns(Span<int> target)
    {
        int width = _lineWidth;
        for (int y = 0; y < _samples; y++)
        {
            Span<int> line = target.Slice(y * width, width);
            for (int x = 1; x < width - 1; x += 2)
            {
                line[x] = (line[x - 1] + line[x + 1] + 1) >> 1;
            }

            line[width - 1] = line[width - 2];
        }
    }
}
