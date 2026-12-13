namespace Egami.Formats.JpegXr;

/// <summary>T.832's OUTPUT_CLR_FMT.</summary>
internal enum JpegXrOutputColor
{
    YOnly = 0,
    Yuv420 = 1,
    Yuv422 = 2,
    Yuv444 = 3,
    Cmyk = 4,
    CmykDirect = 5,
    NComponent = 6,
    Rgb = 7,
    Rgbe = 8,
}

/// <summary>T.832's OUTPUT_BITDEPTH.</summary>
internal enum JpegXrOutputDepth
{
    Bd1White1 = 0,
    Bd8 = 1,
    Bd16 = 2,
    Bd16S = 3,
    Bd16F = 4,
    Bd32S = 6,
    Bd32F = 7,
    Bd5 = 8,
    Bd10 = 9,
    Bd565 = 10,
    Bd1Black1 = 15,
}

/// <summary>The quantization parameters one band of a frame or tile is given, one index per channel.</summary>
internal sealed class JpegXrQuantizerIndexes
{
    private JpegXrQuantizerIndexes(byte[] indexes) => Indexes = indexes;

    public byte[] Indexes { get; }

    /// <summary>Reads CH_MODE and the per-channel indexes (T.832's QP syntax).</summary>
    public static JpegXrQuantizerIndexes Read(JpegXrBitReader bits, int channels)
    {
        byte[] indexes = new byte[channels];
        uint mode = channels > 1 ? bits.Read(2) : 0;
        indexes[0] = (byte)bits.Read(8);
        if (mode == 0)
        {
            indexes.AsSpan(1).Fill(indexes[0]);
        }
        else if (mode == 1)
        {
            indexes.AsSpan(1).Fill((byte)bits.Read(8));
        }
        else
        {
            for (int i = 1; i < channels; i++)
            {
                indexes[i] = (byte)bits.Read(8);
            }
        }

        return new JpegXrQuantizerIndexes(indexes);
    }

    /// <summary>
    /// Returns the quantization step per channel. The chroma channels of the DC and lowpass bands are remapped with a smaller
    /// shift in scaled mode (<paramref name="shiftChroma"/>).
    /// </summary>
    public int[] Steps(bool scaled, bool shiftChroma)
    {
        int[] steps = new int[Indexes.Length];
        for (int i = 0; i < steps.Length; i++)
        {
            steps[i] = Step(Indexes[i], i > 0 && shiftChroma ? 0 : 1, scaled);
        }

        return steps;
    }

    /// <summary>T.832's quantization parameter to step mapping.</summary>
    private static int Step(int index, int shift, bool scaled)
    {
        if (index == 0)
        {
            return 1;
        }

        int mantissa;
        int exponent;
        if (!scaled)
        {
            if (index < 32)
            {
                mantissa = (index + 3) >> 2;
                exponent = 0;
            }
            else if (index < 48)
            {
                mantissa = (16 + (index & 15) + 1) >> 1;
                exponent = (index >> 4) - 2;
            }
            else
            {
                mantissa = 16 + (index & 15);
                exponent = (index >> 4) - 3;
            }
        }
        else if (index < 16)
        {
            mantissa = index;
            exponent = shift;
        }
        else
        {
            mantissa = 16 + (index & 15);
            exponent = (index >> 4) - 1 + shift;
        }

        return mantissa << exponent;
    }
}

/// <summary>T.832's image plane header.</summary>
internal sealed class JpegXrPlaneHeader
{
    public JpegXrInternalColor Color { get; private init; }

    public bool Scaled { get; private init; }

    /// <summary>Gets BANDS_PRESENT: 0 all, 1 no flexbits, 2 no highpass, 3 DC only.</summary>
    public int Bands { get; private init; }

    public int Channels { get; private init; }

    public int ChromaCenteringX { get; private init; }

    public int ChromaCenteringY { get; private init; }

    /// <summary>Gets SHIFT_BITS, or LEN_MANTISSA for 32-bit float.</summary>
    public int Shift { get; private init; }

    public int ExponentBias { get; private init; }

    /// <summary>Gets the frame's DC quantizer, or null when each tile gives its own.</summary>
    public JpegXrQuantizerIndexes? Dc { get; private init; }

    /// <summary>Gets the frame's lowpass quantizer, or null when each tile header says.</summary>
    public JpegXrQuantizerIndexes? Lowpass { get; private init; }

    /// <summary>Gets the frame's highpass quantizer, or null when each tile header says.</summary>
    public JpegXrQuantizerIndexes? Highpass { get; private init; }

    /// <summary>Gets whether <see cref="Highpass"/> was taken from the lowpass quantizer, keeping the lowpass chroma shift.</summary>
    public bool HighpassUsesLowpass { get; private init; }

    public bool HasLowpass => Bands != 3;

    public bool HasHighpass => Bands < 2;

    public static JpegXrPlaneHeader Read(JpegXrBitReader bits, JpegXrOutputDepth depth)
    {
        int color = (int)bits.Read(3);
        if (color > 4 && color != 6)
        {
            throw new InvalidDataException($"The image plane has the reserved internal color format {color}.");
        }

        bool scaled = bits.ReadBit();
        int bands = (int)bits.Read(4);
        if (bands > 3)
        {
            throw new InvalidDataException($"The image plane has the reserved BANDS_PRESENT value {bands}.");
        }

        int channels;
        int centeringX = 0;
        int centeringY = 0;
        switch ((JpegXrInternalColor)color)
        {
            case JpegXrInternalColor.YOnly:
                channels = 1;
                break;
            case JpegXrInternalColor.Yuv420:
                channels = 3;
                bits.Skip(1);
                centeringX = (int)bits.Read(3);
                bits.Skip(1);
                centeringY = (int)bits.Read(3);
                break;
            case JpegXrInternalColor.Yuv422:
                channels = 3;
                bits.Skip(1);
                centeringX = (int)bits.Read(3);
                bits.Skip(4);
                break;
            case JpegXrInternalColor.Yuv444:
                channels = 3;
                bits.Read(8);
                break;
            case JpegXrInternalColor.NComponent:
                channels = (int)bits.Read(4) + 1;
                bits.Read(4);
                break;
            default:
                channels = 4;
                break;
        }

        int shift = 0;
        int bias = 0;
        if (depth is JpegXrOutputDepth.Bd16 or JpegXrOutputDepth.Bd16S or JpegXrOutputDepth.Bd32S)
        {
            shift = (int)bits.Read(8);
        }
        else if (depth == JpegXrOutputDepth.Bd32F)
        {
            shift = (int)bits.Read(8);
            bias = (sbyte)bits.Read(8);
        }

        // Which bands take the frame's quantizer and which are left to the tile headers.
        JpegXrQuantizerIndexes? dc = bits.ReadBit() ? JpegXrQuantizerIndexes.Read(bits, channels) : null;
        JpegXrQuantizerIndexes? lowpass = null;
        JpegXrQuantizerIndexes? highpass = null;
        bool highpassUsesLowpass = false;
        if (bands != 3)
        {
            if (bits.ReadBit())
            {
                lowpass = dc;
            }
            else if (bits.ReadBit())
            {
                lowpass = JpegXrQuantizerIndexes.Read(bits, channels);
            }

            if (bands != 2)
            {
                if (bits.ReadBit())
                {
                    highpass = lowpass;
                    highpassUsesLowpass = true;
                }
                else if (bits.ReadBit())
                {
                    highpass = JpegXrQuantizerIndexes.Read(bits, channels);
                }
            }
        }

        bits.AlignToByte();
        return new JpegXrPlaneHeader
        {
            Color = (JpegXrInternalColor)color,
            Scaled = scaled,
            Bands = bands,
            Channels = channels,
            ChromaCenteringX = centeringX,
            ChromaCenteringY = centeringY,
            Shift = shift,
            ExponentBias = bias,
            Dc = dc,
            Lowpass = lowpass,
            Highpass = highpass,
            HighpassUsesLowpass = highpassUsesLowpass,
        };
    }
}

/// <summary>A JPEG XR codestream's image header, image plane headers, tile grid and index table (T.832 clause 8).</summary>
internal sealed class JpegXrImageHeader
{
    public static ReadOnlySpan<byte> Signature => "WMPHOTO\0"u8;

    /// <summary>Gets RESERVED_B: 0 is HD Photo as before T.832, 1 T.832, 9 T.832 with hard tiles.</summary>
    public int SubVersion { get; private init; }

    public bool Tiling { get; private init; }

    public bool Frequency { get; private init; }

    /// <summary>Gets SPATIAL_XFRM_SUBORDINATE, the container's transform values 0 to 7.</summary>
    public int Orientation { get; private init; }

    /// <summary>Gets OVERLAP_MODE: 0 none, 1 the first level, 2 both levels.</summary>
    public int Overlap { get; private init; }

    public bool TrimFlexbits { get; private init; }

    public bool RedBlueSwapped { get; private init; }

    public bool Premultiplied { get; private init; }

    public bool AlphaPlane { get; private init; }

    public JpegXrOutputColor OutputColor { get; private init; }

    public JpegXrOutputDepth Depth { get; private init; }

    /// <summary>Gets the output width: the window, without its margins.</summary>
    public int Width { get; private init; }

    public int Height { get; private init; }

    public int MarginLeft { get; private init; }

    public int MarginTop { get; private init; }

    /// <summary>Gets the width of the coded image in macroblocks.</summary>
    public int MbWidth { get; private init; }

    public int MbHeight { get; private init; }

    /// <summary>Gets the first macroblock column of each tile column.</summary>
    public int[] TileColumns { get; private init; } = [0];

    public int[] TileRows { get; private init; } = [0];

    public JpegXrPlaneHeader Primary { get; private set; } = null!;

    public JpegXrPlaneHeader? Alpha { get; private set; }

    /// <summary>Gets each tile's offset from <see cref="DataStart"/>, row by row, or null without an index table.</summary>
    public long[]? IndexTable { get; private set; }

    /// <summary>Gets the offset in the data where the tiles' packets start.</summary>
    public long DataStart { get; private set; }

    /// <summary>
    /// Reads the headers of the codestream at <paramref name="start"/>. With <paramref name="headersOnly"/> the index table is
    /// left unread.
    /// </summary>
    public static JpegXrImageHeader Read(byte[] data, int start, int end, bool headersOnly)
    {
        if (end - start < 16 || !data.AsSpan(start, Signature.Length).SequenceEqual(Signature))
        {
            throw new InvalidDataException("The codestream does not start with the WMPHOTO signature.");
        }

        JpegXrBitReader bits = new(data, start + Signature.Length, end);
        int version = (int)bits.Read(4);
        int subVersion = (int)bits.Read(4);
        if (version != 1 || subVersion is not (0 or 1 or 9))
        {
            throw new InvalidDataException($"The codestream has the unknown version {version}.{subVersion}.");
        }

        bool tiling = bits.ReadBit();
        bool frequency = bits.ReadBit();
        int orientation = (int)bits.Read(3);
        bool indexTable = bits.ReadBit();
        int overlap = (int)bits.Read(2);
        if (overlap == 3)
        {
            throw new InvalidDataException("The codestream has the reserved OVERLAP_MODE 3.");
        }

        bool shortHeader = bits.ReadBit();
        bits.Skip(1); // LONG_WORD_FLAG: samples are held in 32 bits whatever it says.
        bool windowing = bits.ReadBit();
        bool trim = bits.ReadBit();
        bool stretch = bits.ReadBit();
        bool swapped = bits.ReadBit();
        bool premultiplied = bits.ReadBit();
        bool alpha = bits.ReadBit();
        int outputColor = (int)bits.Read(4);
        int depth = (int)bits.Read(4);
        if (outputColor > 8 || depth is 5 or (> 10 and < 15))
        {
            throw new InvalidDataException($"The codestream has the reserved output format {outputColor} at bit depth {depth}.");
        }

        long width = (long)bits.Read(shortHeader ? 16 : 32) + 1;
        long height = (long)bits.Read(shortHeader ? 16 : 32) + 1;

        int columns = 1;
        int rows = 1;
        if (tiling)
        {
            columns = (int)bits.Read(12) + 1;
            rows = (int)bits.Read(12) + 1;
        }

        if (!indexTable && (frequency || columns * rows > 1))
        {
            throw new InvalidDataException("The codestream has tiles or frequency order but no index table.");
        }

        int[] tileColumns = ReadTileStarts(bits, columns, shortHeader);
        int[] tileRows = ReadTileStarts(bits, rows, shortHeader);
        if (stretch)
        {
            for (long i = 0; i < (long)columns * rows && !bits.Overrun; i++)
            {
                bits.Read(8);
            }
        }

        int top = 0;
        int left = 0;
        int bottom = (int)(-height & 15);
        int right = (int)(-width & 15);
        if (windowing)
        {
            top = (int)bits.Read(6);
            left = (int)bits.Read(6);
            bottom = (int)bits.Read(6);
            right = (int)bits.Read(6);
        }

        if (((width + left + right) & 15) != 0 || ((height + top + bottom) & 15) != 0)
        {
            // The size given is the coded size, and the margins are cut from it.
            if ((width & 15) != 0 || (height & 15) != 0 || left != 0 || top != 0 || width <= right || height <= bottom)
            {
                throw new InvalidDataException("The codestream's window margins do not fit its size.");
            }

            width -= right;
            height -= bottom;
        }

        long mbWidth = (width + left + right) >> 4;
        long mbHeight = (height + top + bottom) >> 4;
        if (width > int.MaxValue - 256 || height > int.MaxValue - 256)
        {
            throw new InvalidDataException($"The codestream's size {width}x{height} is too large.");
        }

        if (tileColumns[^1] >= mbWidth || tileRows[^1] >= mbHeight)
        {
            throw new InvalidDataException("The codestream's tiles are wider or taller than the image.");
        }

        bits.AlignToByte();
        JpegXrImageHeader header = new()
        {
            SubVersion = subVersion,
            Tiling = tiling,
            Frequency = frequency,
            Orientation = orientation,
            Overlap = overlap,
            TrimFlexbits = trim,
            RedBlueSwapped = swapped,
            Premultiplied = premultiplied,
            AlphaPlane = alpha,
            OutputColor = (JpegXrOutputColor)outputColor,
            Depth = (JpegXrOutputDepth)depth,
            Width = (int)width,
            Height = (int)height,
            MarginLeft = left,
            MarginTop = top,
            MbWidth = (int)mbWidth,
            MbHeight = (int)mbHeight,
            TileColumns = tileColumns,
            TileRows = tileRows,
        };
        header.Primary = JpegXrPlaneHeader.Read(bits, header.Depth);
        if (alpha)
        {
            header.Alpha = JpegXrPlaneHeader.Read(bits, header.Depth);
            if (header.Alpha.Color != JpegXrInternalColor.YOnly)
            {
                throw new InvalidDataException("The alpha image plane is not Y only.");
            }
        }

        if (bits.Overrun)
        {
            throw new EndOfStreamException("The codestream ends inside its headers.");
        }

        if (!headersOnly)
        {
            header.ReadIndexTable(bits, indexTable);
        }

        return header;
    }

    private static int[] ReadTileStarts(JpegXrBitReader bits, int count, bool shortHeader)
    {
        int[] starts = new int[count];
        for (int i = 1; i < count; i++)
        {
            int size = (int)bits.Read(shortHeader ? 8 : 16);
            if (size == 0)
            {
                throw new InvalidDataException("The codestream has an empty tile.");
            }

            starts[i] = starts[i - 1] + size;
        }

        return starts;
    }

    /// <summary>Reads VLW_ESC: a 16, 32 or 64 bit value, or an escape that stands for none.</summary>
    private static long ReadEscaped(JpegXrBitReader bits)
    {
        uint first = bits.Read(8);
        if (first is 0xFD or 0xFE or 0xFF)
        {
            return 0;
        }

        if (first < 0xFB)
        {
            return (first << 8) | bits.Read(8);
        }

        if (first == 0xFB)
        {
            return bits.Read(32);
        }

        long high = bits.Read(32);
        return (long)((ulong)high << 32 | bits.Read(32));
    }

    private void ReadIndexTable(JpegXrBitReader bits, bool present)
    {
        if (present)
        {
            // Spatial order has one entry per tile; frequency order, which is not decoded, one per band of each tile.
            long entries = (long)TileColumns.Length * TileRows.Length * (Frequency ? 4 - Primary.Bands : 1);
            if (bits.Read(16) != 1)
            {
                throw new InvalidDataException("The index table does not start with its marker.");
            }

            if (entries > (bits.RemainingBytes / 2) + 1)
            {
                throw new EndOfStreamException("The codestream ends inside its index table.");
            }

            long[] table = new long[entries];
            for (int i = 0; i < table.Length; i++)
            {
                table[i] = ReadEscaped(bits);
            }

            IndexTable = table;
        }

        long extra = ReadEscaped(bits);
        bits.AlignToByte();
        DataStart = bits.Position + Math.Max(extra, 0);
        if (bits.Overrun)
        {
            throw new EndOfStreamException("The codestream ends inside its index table.");
        }
    }
}
