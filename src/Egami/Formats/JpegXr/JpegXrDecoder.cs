using System.Buffers;
using System.Runtime.InteropServices;

namespace Egami.Formats.JpegXr;

/// <summary>The pixels a JPEG XR image decodes to.</summary>
internal enum JpegXrNatural
{
    Gray8,
    Gray16,
    Rgb8,
    Rgba8,
    Rgb16,
    Rgba16,
}

/// <summary>
/// Decodes a JPEG XR image to rows of its natural pixels, one macroblock row at a time (T.832 clauses 8 and 9). The color
/// conversion, rounding and chroma interpolation follow Microsoft's jxrlib, so that the output is the same as its.
/// </summary>
internal sealed class JpegXrDecoder : IDisposable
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
    private readonly JpegXrBitReader?[] _readers;
    private readonly int _codedWidth;
    private readonly bool _color;

    // One macroblock row as lines of the coded width: luma, the two chroma and alpha.
    private int[]? _lines;
    private byte[]? _alphaRow;
    private int _nextRow;
    private int _tileRow = -1;
    private int _heldRow = -1;

    /// <summary>
    /// Creates a decoder. The caller has checked the image's size and <see cref="WorkingBytes"/> against its limits, and takes
    /// that <paramref name="natural"/> fits the header.
    /// </summary>
    /// <param name="data">The file.</param>
    /// <param name="end">The end of the codestream in <paramref name="data"/>.</param>
    /// <param name="header">The codestream's headers, with its index table.</param>
    /// <param name="natural">The pixels to produce.</param>
    /// <param name="premultiplied">Whether the stored color is premultiplied by alpha.</param>
    /// <param name="alphaImage">The separate alpha image of a container, decoding to gray at the same depth, or null.</param>
    public JpegXrDecoder(byte[] data, int end, JpegXrImageHeader header, JpegXrNatural natural, bool premultiplied, JpegXrDecoder? alphaImage)
    {
        _data = data;
        _end = end;
        _header = header;
        _natural = natural;
        _premultiplied = premultiplied;
        _alphaImage = alphaImage;
        _color = natural is not (JpegXrNatural.Gray8 or JpegXrNatural.Gray16);
        _codedWidth = header.MbWidth * 16;
        _primary = new JpegXrPlane(header, header.Primary);
        _readers = new JpegXrBitReader?[header.TileColumns.Length];
        _primary.Rent();
        if (header.Alpha is { } alpha)
        {
            // Interleaved alpha is in the same stream, so it is decoded even when the pixels have no room for it.
            _alpha = new JpegXrPlane(header, alpha);
            _alpha.Rent();
        }

        _lines = ArrayPool<int>.Shared.Rent(4 * 16 * _codedWidth);
    }

    /// <summary>Gets whether the codestream ended before the macroblocks decoded so far did.</summary>
    public bool Truncated { get; private set; }

    /// <summary>Returns about the bytes a decoder of <paramref name="header"/>'s image holds, without the file.</summary>
    public static long WorkingBytes(JpegXrImageHeader header)
    {
        int channels = header.Primary.Channels + (header.Alpha is null ? 0 : 1);
        long rows = 2L * channels * (header.MbWidth + 2L) * 256;
        long lines = 4L * 16 * 16 * header.MbWidth;
        long predictions = 2L * channels * header.MbWidth * 36;
        long tiles = (long)header.TileColumns.Length * 2048;
        return ((rows + lines) * sizeof(int)) + predictions + tiles;
    }

    public void Dispose()
    {
        _primary.Release();
        _alpha?.Release();
        _alphaImage?.Dispose();
        if (_lines is { } lines)
        {
            _lines = null;
            ArrayPool<int>.Shared.Return(lines);
        }

        if (_alphaRow is { } row)
        {
            _alphaRow = null;
            ArrayPool<byte>.Shared.Return(row);
        }
    }

    /// <summary>
    /// Writes row <paramref name="y"/> of the image as natural pixels. Rows are asked for from the top down; a row may be asked
    /// for again only while the next macroblock row has not been.
    /// </summary>
    public void ReadRow(int y, Span<byte> row, CancellationToken cancellationToken)
    {
        int coded = y + _header.MarginTop;
        int mbRow = coded >> 4;
        while (_heldRow < mbRow)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DecodeNext();
        }

        Convert(coded & 15, row);

        if (_alphaImage is not null && _natural is JpegXrNatural.Rgba8 or JpegXrNatural.Rgba16)
        {
            MergeAlpha(y, row, cancellationToken);
        }

        if (_premultiplied)
        {
            Unpremultiply(row);
        }
    }

    private void MergeAlpha(int y, Span<byte> row, CancellationToken cancellationToken)
    {
        bool wide = _natural == JpegXrNatural.Rgba16;
        int bytes = _header.Width * (wide ? 2 : 1);
        _alphaRow ??= ArrayPool<byte>.Shared.Rent(bytes);
        Span<byte> alpha = _alphaRow.AsSpan(0, bytes);
        _alphaImage!.ReadRow(y, alpha, cancellationToken);
        Truncated |= _alphaImage.Truncated;
        if (wide)
        {
            Span<ushort> target = MemoryMarshal.Cast<byte, ushort>(row);
            ReadOnlySpan<ushort> source = MemoryMarshal.Cast<byte, ushort>(alpha);
            for (int x = 0; x < source.Length; x++)
            {
                target[(x * 4) + 3] = source[x];
            }
        }
        else
        {
            for (int x = 0; x < alpha.Length; x++)
            {
                row[(x * 4) + 3] = alpha[x];
            }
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
    }

    // Decodes and transforms until one more macroblock row is finished, and lays it out as lines.
    private void DecodeNext()
    {
        do
        {
            int row = _nextRow;
            if (row < _header.MbHeight)
            {
                DecodeRow(row);
            }

            for (int column = 0; column <= _header.MbWidth; column++)
            {
                _primary.InverseTransform(column, row);
                _alpha?.InverseTransform(column, row);
            }

            if (row > 0)
            {
                Arrange(row - 1);
                _heldRow = row - 1;
            }

            _primary.AdvanceRow();
            _alpha?.AdvanceRow();
            _nextRow++;
        }
        while (_heldRow < 0);
    }

    private void DecodeRow(int row)
    {
        int[] rows = _header.TileRows;
        int[] columns = _header.TileColumns;
        if (_tileRow + 1 < rows.Length && rows[_tileRow + 1] == row)
        {
            _tileRow++;
            StartTileRow();
        }

        bool top = row == rows[_tileRow];
        for (int column = 0; column < columns.Length; column++)
        {
            JpegXrBitReader bits = _readers[column]!;
            int first = columns[column];
            int end = column + 1 < columns.Length ? columns[column + 1] : _header.MbWidth;
            if (top)
            {
                _primary.ReadTileHeaderDc(bits, column);
                _alpha?.ReadTileHeaderDc(bits, column);
                _primary.ReadTileHeaderLowpass(bits, column);
                _alpha?.ReadTileHeaderLowpass(bits, column);
                _primary.ReadTileHeaderHighpass(bits, column);
                _alpha?.ReadTileHeaderHighpass(bits, column);
            }

            for (int mbX = first; mbX < end; mbX++)
            {
                bool reset = ((mbX - first) & 15) == 0;
                bool adapt = reset || mbX + 1 == end;
                _primary.DecodeMacroblock(bits, column, mbX, mbX == first, top, adapt, reset);
                _alpha?.DecodeMacroblock(bits, column, mbX, mbX == first, top, adapt, reset);
            }

            Truncated |= bits.Overrun;
        }
    }

    // Each tile of a tile row has its own packet, found through the index table.
    private void StartTileRow()
    {
        int columns = _header.TileColumns.Length;
        for (int column = 0; column < columns; column++)
        {
            long offset = _header.DataStart;
            if (_header.IndexTable is { } table)
            {
                offset += table[(columns * _tileRow) + column];
            }

            if (offset < 0 || offset > _end - 4)
            {
                Truncated = true;
                offset = _end;
            }

            JpegXrBitReader bits = new(_data, (int)offset, _end);
            uint start = bits.Read(24);
            if (start != 1 && offset < _end)
            {
                throw new InvalidDataException("A tile does not start with its start code.");
            }

            bits.Skip(8);
            int trim = _header.TrimFlexbits ? (int)bits.Read(4) : 0;
            _primary.StartTile(column, trim);
            _alpha?.StartTile(column, trim);
            _readers[column] = bits;
        }
    }

    // Copies a finished macroblock row out of the transform's order into lines, and brings the chroma to full resolution.
    private void Arrange(int mbRow)
    {
        int width = _codedWidth;
        int stride = 16 * width;
        Span<int> lines = _lines;
        Full(_primary.Previous[0], lines);
        if (_color && _primary.Color != JpegXrInternalColor.YOnly)
        {
            for (int c = 1; c < 3; c++)
            {
                Span<int> target = lines.Slice(c * stride, stride);
                switch (_primary.Color)
                {
                    case JpegXrInternalColor.Yuv420:
                        Upsample420(_primary.Previous[c], mbRow + 1 < _header.MbHeight ? _primary.Current[c] : null, target);
                        break;
                    case JpegXrInternalColor.Yuv422:
                        Upsample422(_primary.Previous[c], target);
                        break;
                    default:
                        Full(_primary.Previous[c], target);
                        break;
                }
            }
        }

        if (_alpha is not null)
        {
            Full(_alpha.Previous[0], lines.Slice(3 * stride, stride));
        }
    }

    // 16x16 samples to a macroblock.
    private void Full(int[] source, Span<int> target)
    {
        int width = _codedWidth;
        for (int mb = 0; mb < _header.MbWidth; mb++)
        {
            int at = (mb + 1) * 256;
            for (int y = 0; y < 16; y++)
            {
                Span<int> line = target.Slice((y * width) + (mb * 16), 16);
                for (int x = 0; x < 16; x++)
                {
                    line[x] = source[at + ((x >> 2) << 6) + ((y >> 2) << 4) + Within[((y & 3) << 2) | (x & 3)]];
                }
            }
        }
    }

    // 8 wide and 16 high to a macroblock: the chroma samples go to the even columns, and the odd ones are interpolated.
    private void Upsample422(int[] source, Span<int> target)
    {
        int width = _codedWidth;
        for (int mb = 0; mb < _header.MbWidth; mb++)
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
        int width = _codedWidth;
        for (int mb = 0; mb < _header.MbWidth; mb++)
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

    private void InterpolateColumns(Span<int> target)
    {
        int width = _codedWidth;
        for (int y = 0; y < 16; y++)
        {
            Span<int> line = target.Slice(y * width, width);
            for (int x = 1; x < width - 1; x += 2)
            {
                line[x] = (line[x - 1] + line[x + 1] + 1) >> 1;
            }

            line[width - 1] = line[width - 2];
        }
    }

    // One line of the held macroblock row to pixels, over the window.
    private void Convert(int line, Span<byte> row)
    {
        int stride = 16 * _codedWidth;
        int at = (line * _codedWidth) + _header.MarginLeft;
        int width = _header.Width;
        ReadOnlySpan<int> lines = _lines;
        ReadOnlySpan<int> y = lines.Slice(at, width);
        bool gray = _primary.Color == JpegXrInternalColor.YOnly;
        ReadOnlySpan<int> u = _color && !gray ? lines.Slice(stride + at, width) : default;
        ReadOnlySpan<int> v = _color && !gray ? lines.Slice((2 * stride) + at, width) : default;
        ReadOnlySpan<int> alpha = _alpha is not null ? lines.Slice((3 * stride) + at, width) : default;
        int shift = _primary.Scaled ? 3 : 0;
        int length = _header.Primary.Shift;

        switch (_natural)
        {
            case JpegXrNatural.Gray8:
                {
                    int bias = Bias8(shift);
                    for (int x = 0; x < width; x++)
                    {
                        row[x] = Byte((y[x] + bias) >> shift);
                    }

                    break;
                }

            case JpegXrNatural.Gray16:
                {
                    int bias = Bias16(shift, length);
                    Span<ushort> target = MemoryMarshal.Cast<byte, ushort>(row);
                    for (int x = 0; x < width; x++)
                    {
                        target[x] = Word(((y[x] + bias) >> shift) << length);
                    }

                    break;
                }

            case JpegXrNatural.Rgb8:
            case JpegXrNatural.Rgba8:
                {
                    int step = _natural == JpegXrNatural.Rgba8 ? 4 : 3;
                    int bias = Bias8(shift);
                    for (int x = 0; x < width; x++)
                    {
                        int g = y[x] + bias;
                        int r = g;
                        int b = g;
                        if (!gray)
                        {
                            r = -u[x];
                            b = v[x];
                            g -= r >> 1;
                            r -= ((b + 1) >> 1) - g;
                            b += r;
                        }

                        row[x * step] = Byte(r >> shift);
                        row[(x * step) + 1] = Byte(g >> shift);
                        row[(x * step) + 2] = Byte(b >> shift);
                    }

                    if (step == 4)
                    {
                        if (_alpha is null)
                        {
                            for (int x = 0; x < width; x++)
                            {
                                row[(x * 4) + 3] = 255;
                            }
                        }
                        else
                        {
                            // Interleaved alpha takes the image's scaling, whatever its own plane header says: jxrlib's encoder
                            // scales it so and writes SCALED_FLAG false for a lossless alpha beside a scaled image. jxrlib
                            // also rounds it half up, unlike the color.
                            int alphaBias = (128 << shift) + (shift == 0 ? 0 : 1 << (shift - 1));
                            for (int x = 0; x < width; x++)
                            {
                                row[(x * 4) + 3] = Byte((alpha[x] + alphaBias) >> shift);
                            }
                        }
                    }

                    break;
                }

            default:
                {
                    int step = _natural == JpegXrNatural.Rgba16 ? 4 : 3;
                    int bias = Bias16(shift, length);
                    Span<ushort> target = MemoryMarshal.Cast<byte, ushort>(row);
                    for (int x = 0; x < width; x++)
                    {
                        int g = y[x] + bias;
                        int r = g;
                        int b = g;
                        if (!gray)
                        {
                            r = -u[x];
                            b = v[x];
                            g -= r >> 1;
                            r -= ((b + 1) >> 1) - g;
                            b += r;
                        }

                        target[x * step] = Word((r >> shift) << length);
                        target[(x * step) + 1] = Word((g >> shift) << length);
                        target[(x * step) + 2] = Word((b >> shift) << length);
                    }

                    if (step == 4)
                    {
                        if (_alpha is null)
                        {
                            for (int x = 0; x < width; x++)
                            {
                                target[(x * 4) + 3] = 65535;
                            }
                        }
                        else
                        {
                            int alphaLength = _header.Alpha!.Shift;
                            int alphaBias = Bias16(shift, alphaLength);
                            for (int x = 0; x < width; x++)
                            {
                                target[(x * 4) + 3] = Word(((alpha[x] + alphaBias) >> shift) << alphaLength);
                            }
                        }
                    }

                    break;
                }
        }
    }

    // The middle of the sample range, and the rounding of the scaled arithmetic's three extra bits.
    private static int Bias8(int shift) => (128 << shift) + (shift == 0 ? 0 : (1 << (shift - 1)) - 1);

    private static int Bias16(int shift, int length) => (((1 << 15) >> length) << shift) + (shift == 0 ? 0 : 1 << (shift - 1));

    private static byte Byte(int value) => (byte)Math.Clamp(value, 0, 255);

    private static ushort Word(int value) => (ushort)Math.Clamp(value, 0, 65535);
}
