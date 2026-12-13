using System.Runtime.CompilerServices;

namespace Egami.Formats.JpegXr;

/// <summary>A prefix code of at most eight bits, decoded by one table lookup.</summary>
internal sealed class JpegXrCode
{
    private readonly ushort[] _lookup;
    private readonly int _bits;

    /// <summary>Builds the lookup from (code, length) pairs, one pair per symbol.</summary>
    private JpegXrCode(ReadOnlySpan<byte> codes)
    {
        for (int i = 1; i < codes.Length; i += 2)
        {
            _bits = Math.Max(_bits, codes[i]);
        }

        _lookup = new ushort[1 << _bits];
        Array.Fill(_lookup, (ushort)_bits);
        for (int symbol = 0; symbol < codes.Length / 2; symbol++)
        {
            int code = codes[2 * symbol];
            int length = codes[(2 * symbol) + 1];
            int first = code << (_bits - length);
            _lookup.AsSpan(first, 1 << (_bits - length)).Fill((ushort)((symbol << 4) | length));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Decode(JpegXrBitReader bits)
    {
        int entry = _lookup[bits.Peek(_bits)];
        bits.Skip(entry & 15);
        return entry >> 4;
    }

    // T.832's code tables, as (code, length) pairs per symbol, by alphabet size and table index.
    public static readonly JpegXrCode[] Size4 = [new([1, 1, 1, 2, 0, 3, 1, 3])];

    public static readonly JpegXrCode[] Size5 =
    [
        new([1, 1, 1, 2, 1, 3, 0, 4, 1, 4]),
        new([1, 1, 0, 3, 1, 3, 2, 3, 3, 3]),
    ];

    public static readonly JpegXrCode[] Size6 =
    [
        new([1, 1, 0, 5, 1, 3, 1, 5, 1, 2, 1, 4]),
        new([1, 2, 0, 4, 2, 2, 1, 4, 3, 2, 1, 3]),
        new([0, 4, 1, 4, 1, 2, 2, 2, 3, 2, 1, 3]),
        new([0, 5, 1, 5, 1, 2, 1, 1, 1, 4, 1, 3]),
    ];

    public static readonly JpegXrCode[] Size7 =
    [
        new([1, 2, 2, 2, 3, 2, 1, 3, 1, 4, 0, 5, 1, 5]),
        new([1, 1, 1, 2, 1, 3, 1, 4, 1, 5, 0, 6, 1, 6]),
    ];

    public static readonly JpegXrCode[] Size8 = [new([2, 2, 1, 3, 1, 5, 1, 4, 3, 2, 2, 3, 0, 5, 3, 3])];

    public static readonly JpegXrCode[] Size9 =
    [
        new([2, 3, 0, 5, 2, 4, 1, 5, 2, 5, 1, 1, 3, 3, 3, 5, 3, 4]),
        new([1, 1, 1, 3, 2, 3, 1, 4, 1, 6, 3, 3, 1, 5, 0, 7, 1, 7]),
    ];

    public static readonly JpegXrCode[] Size12 =
    [
        new([1, 5, 1, 6, 0, 7, 1, 7, 4, 5, 2, 3, 5, 5, 1, 1, 6, 5, 1, 4, 7, 5, 3, 3]),
        new([2, 4, 2, 5, 0, 6, 1, 6, 3, 4, 2, 3, 3, 5, 3, 2, 3, 3, 4, 3, 1, 5, 5, 3]),
        new([3, 2, 1, 3, 0, 7, 1, 7, 1, 5, 2, 3, 2, 7, 3, 3, 4, 3, 5, 3, 3, 7, 1, 4]),
        new([1, 3, 3, 2, 0, 7, 1, 5, 2, 5, 2, 3, 1, 7, 3, 3, 3, 5, 4, 3, 1, 6, 5, 3]),
        new([2, 3, 1, 1, 1, 7, 1, 4, 2, 7, 3, 3, 0, 8, 2, 4, 3, 7, 3, 4, 1, 8, 1, 5]),
    ];
}

/// <summary>
/// A code that adapts between tables (T.832 adaptive VLC): a discriminant, updated per symbol, moves to the neighbouring
/// table at the points where the model adapts.
/// </summary>
internal sealed class JpegXrAdaptiveCode
{
    private const int Threshold = 8;
    private const int Memory = 8;

    private static readonly sbyte[] Delta5 = [0, -1, 0, 1, 1];
    private static readonly sbyte[] Delta6 = [-1, 1, 1, 1, 0, 1, -2, 0, 0, 2, 0, 0, -1, -1, 0, 1, -2, 0];
    private static readonly sbyte[] Delta7 = [1, 0, -1, -1, -1, -1, -1];
    private static readonly sbyte[] Delta9 = [2, 2, 1, 1, -1, -2, -2, -2, -3];
    private static readonly sbyte[] Delta12 =
    [
        1, 1, 1, 1, 1, 0, 0, -1, 2, 1, 0, 0,
        2, 2, -1, -1, -1, 0, -2, -1, 0, 0, -2, -1,
        -1, 1, 0, 2, 0, 0, 0, 0, -2, 0, 1, 1,
        0, 1, 0, 1, -2, 0, -1, -1, -2, -1, -2, -2,
    ];

    private readonly int _symbols;
    private readonly JpegXrCode[] _tables;
    private readonly sbyte[]? _delta;
    private int _table;
    private int _lowDelta;
    private int _highDelta;
    private int _discriminantLow;
    private int _discriminantHigh;
    private int _lower;
    private int _upper;
    private JpegXrCode _code;

    public JpegXrAdaptiveCode(int symbols)
    {
        _symbols = symbols;
        _tables = symbols switch
        {
            4 => JpegXrCode.Size4,
            5 => JpegXrCode.Size5,
            6 => JpegXrCode.Size6,
            7 => JpegXrCode.Size7,
            8 => JpegXrCode.Size8,
            9 => JpegXrCode.Size9,
            _ => JpegXrCode.Size12,
        };
        _delta = symbols switch
        {
            5 => Delta5,
            6 => Delta6,
            7 => Delta7,
            9 => Delta9,
            12 => Delta12,
            _ => null,
        };
        _code = _tables[0];
        Reset();
    }

    private bool TwoDiscriminants => _symbols is 6 or 12;

    /// <summary>Returns to the initial table, as at the start of a tile.</summary>
    public void Reset()
    {
        _table = TwoDiscriminants ? 1 : 0;
        _discriminantLow = 0;
        _discriminantHigh = 0;
        _lower = int.MinValue;
        _upper = int.MaxValue;
        Adapt();
    }

    /// <summary>Decodes a symbol and updates the discriminant with it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Decode(JpegXrBitReader bits)
    {
        int symbol = _code.Decode(bits);
        if (_delta is not null)
        {
            _discriminantLow += _delta[_lowDelta + symbol];
            if (TwoDiscriminants)
            {
                _discriminantHigh += _delta[_highDelta + symbol];
            }
        }

        return symbol;
    }

    /// <summary>Decodes a symbol of a table that does not adapt.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int DecodeFixed(JpegXrBitReader bits) => _code.Decode(bits);

    public void Adapt()
    {
        int high = TwoDiscriminants ? _discriminantHigh : _discriminantLow;
        bool change = false;
        if (_discriminantLow < _lower)
        {
            _table--;
            change = true;
        }
        else if (high > _upper)
        {
            _table++;
            change = true;
        }

        if (change)
        {
            _discriminantLow = 0;
            _discriminantHigh = 0;
        }

        _discriminantLow = Math.Clamp(_discriminantLow, -Threshold * Memory, Threshold * Memory);
        _discriminantHigh = Math.Clamp(_discriminantHigh, -Threshold * Memory, Threshold * Memory);

        int count = _tables.Length;
        _lower = _table == 0 ? int.MinValue : -Threshold;
        _upper = _table == count - 1 ? 1 << 30 : Threshold;
        _code = _tables[_table];
        if (TwoDiscriminants)
        {
            _lowDelta = _symbols * (_table - (_table == 0 ? 0 : 1));
            _highDelta = _symbols * (_table - (_table == count - 1 ? 1 : 0));
        }
    }
}
