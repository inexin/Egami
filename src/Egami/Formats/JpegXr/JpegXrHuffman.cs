using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Egami.Formats.JpegXr;

/// <summary>T.832's prefix codes of at most eight bits, each decoded by one lookup of the next eight bits.</summary>
internal static class JpegXrCode
{
    // T.832's code tables, as (code, length) pairs per symbol, by alphabet size and table index.
    private static readonly byte[][] Size4 = [[1, 1, 1, 2, 0, 3, 1, 3]];

    private static readonly byte[][] Size5 =
    [
        [1, 1, 1, 2, 1, 3, 0, 4, 1, 4],
        [1, 1, 0, 3, 1, 3, 2, 3, 3, 3],
    ];

    private static readonly byte[][] Size6 =
    [
        [1, 1, 0, 5, 1, 3, 1, 5, 1, 2, 1, 4],
        [1, 2, 0, 4, 2, 2, 1, 4, 3, 2, 1, 3],
        [0, 4, 1, 4, 1, 2, 2, 2, 3, 2, 1, 3],
        [0, 5, 1, 5, 1, 2, 1, 1, 1, 4, 1, 3],
    ];

    private static readonly byte[][] Size7 =
    [
        [1, 2, 2, 2, 3, 2, 1, 3, 1, 4, 0, 5, 1, 5],
        [1, 1, 1, 2, 1, 3, 1, 4, 1, 5, 0, 6, 1, 6],
    ];

    private static readonly byte[][] Size8 = [[2, 2, 1, 3, 1, 5, 1, 4, 3, 2, 2, 3, 0, 5, 3, 3]];

    private static readonly byte[][] Size9 =
    [
        [2, 3, 0, 5, 2, 4, 1, 5, 2, 5, 1, 1, 3, 3, 3, 5, 3, 4],
        [1, 1, 1, 3, 2, 3, 1, 4, 1, 6, 3, 3, 1, 5, 0, 7, 1, 7],
    ];

    private static readonly byte[][] Size12 =
    [
        [1, 5, 1, 6, 0, 7, 1, 7, 4, 5, 2, 3, 5, 5, 1, 1, 6, 5, 1, 4, 7, 5, 3, 3],
        [2, 4, 2, 5, 0, 6, 1, 6, 3, 4, 2, 3, 3, 5, 3, 2, 3, 3, 4, 3, 1, 5, 5, 3],
        [3, 2, 1, 3, 0, 7, 1, 7, 1, 5, 2, 3, 2, 7, 3, 3, 4, 3, 5, 3, 3, 7, 1, 4],
        [1, 3, 3, 2, 0, 7, 1, 5, 2, 5, 2, 3, 1, 7, 3, 3, 3, 5, 4, 3, 1, 6, 5, 3],
        [2, 3, 1, 1, 1, 7, 1, 4, 2, 7, 3, 3, 0, 8, 2, 4, 3, 7, 3, 4, 1, 8, 1, 5],
    ];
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

    // By alphabet size and then table: an entry holds the code's length in bits 0 to 3, the symbol in 4 to 7, and what the
    // symbol adds to the two discriminants in the bytes above.
    private static readonly uint[][][] Tables = Build();

    /// <summary>Gets the lookups of an alphabet's codes, by table index.</summary>
    public static uint[][] Lookups(int symbols) => Tables[symbols];

    private static uint[][][] Build()
    {
        uint[][][] tables = new uint[13][][];
        Add(4, Size4, null);
        Add(5, Size5, Delta5);
        Add(6, Size6, Delta6);
        Add(7, Size7, Delta7);
        Add(8, Size8, null);
        Add(9, Size9, Delta9);
        Add(12, Size12, Delta12);
        return tables;

        void Add(int symbols, byte[][] codes, sbyte[]? delta)
        {
            tables[symbols] = new uint[codes.Length][];
            for (int table = 0; table < codes.Length; table++)
            {
                // The alphabets of 6 and 12 keep a discriminant towards each neighbouring table, with rows of their own.
                bool two = symbols is 6 or 12;
                int low = two ? symbols * (table - (table == 0 ? 0 : 1)) : 0;
                int high = two ? symbols * (table - (table == codes.Length - 1 ? 1 : 0)) : 0;
                tables[symbols][table] = Lookup(codes[table], delta, low, two ? high : -1);
            }
        }
    }

    // One (code, length) pair a symbol. Bits that are no code give symbol 0 and take the longest code's length.
    private static uint[] Lookup(byte[] codes, sbyte[]? delta, int low, int high)
    {
        int longest = 0;
        for (int i = 1; i < codes.Length; i += 2)
        {
            longest = Math.Max(longest, codes[i]);
        }

        uint[] lookup = new uint[256];
        Array.Fill(lookup, Entry(0, longest));
        for (int symbol = 0; symbol < codes.Length / 2; symbol++)
        {
            int length = codes[(2 * symbol) + 1];
            lookup.AsSpan(codes[2 * symbol] << (8 - length), 1 << (8 - length)).Fill(Entry(symbol, length));
        }

        return lookup;

        uint Entry(int symbol, int length)
        {
            uint entry = (uint)((symbol << 4) | length);
            if (delta is not null)
            {
                entry |= (uint)(byte)delta[low + symbol] << 8;
                if (high >= 0)
                {
                    entry |= (uint)(byte)delta[high + symbol] << 16;
                }
            }

            return entry;
        }
    }
}

/// <summary>
/// A code that adapts between tables (T.832 adaptive VLC): a discriminant, updated per symbol, moves to the neighbouring
/// table at the points where the model adapts.
/// </summary>
internal sealed class JpegXrAdaptiveCode
{
    private const int Threshold = 8;
    private const int Memory = 8;

    private readonly int _symbols;
    private readonly uint[][] _tables;
    private int _table;
    private int _discriminantLow;
    private int _discriminantHigh;
    private int _lower;
    private int _upper;
    private uint[] _lookup;

    public JpegXrAdaptiveCode(int symbols)
    {
        _symbols = symbols;
        _tables = JpegXrCode.Lookups(symbols);
        _lookup = _tables[0];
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
    public int Decode(JpegXrBitReader reader, ref JpegXrBits bits)
    {
        uint entry = Next(reader, ref bits);
        _discriminantLow += (sbyte)(entry >> 8);
        _discriminantHigh += (sbyte)(entry >> 16);
        return (int)(entry >> 4) & 15;
    }

    /// <summary>Decodes a symbol and updates the discriminant with it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Decode(JpegXrBitReader bits) => Decode(bits, ref bits.State);

    /// <summary>Decodes a symbol of a table that does not adapt.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int DecodeFixed(JpegXrBitReader reader, ref JpegXrBits bits) => (int)(Next(reader, ref bits) >> 4) & 15;

    /// <summary>Decodes a symbol of a table that does not adapt.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int DecodeFixed(JpegXrBitReader bits) => DecodeFixed(bits, ref bits.State);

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
        _lookup = _tables[_table];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint Next(JpegXrBitReader reader, ref JpegXrBits bits)
    {
        if (bits.Count < 8)
        {
            reader.Refill(ref bits);
        }

        // Every lookup has 256 entries.
        uint entry = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_lookup), (nint)(bits.Cache >> 56));
        bits.Skip((int)entry & 15);
        return entry;
    }
}
