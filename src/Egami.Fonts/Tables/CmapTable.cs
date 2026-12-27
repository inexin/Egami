using System.Buffers.Binary;

using Egami.Fonts.Mac;
using Egami.Fonts.Parsing;

namespace Egami.Fonts.Tables;

/// <summary>
/// The character to glyph map ('cmap'): the one Unicode subtable chosen by preference, the format 14 variation subtable, and the
/// symbol and Macintosh script translations.
/// </summary>
internal sealed class CmapTable
{
    public static readonly CmapTable Empty = new(null, CmapKind.Unicode, null, 0, 0);

    // The Macintosh subtable's codes, for a Mac kind: Roman, or the script's one- and two-byte codes.
    private readonly MacCodeTable? _mac;

    private readonly CmapSubtable? _primary;
    private readonly VariationSubtable? _variations;

    private const int LatinCount = 256;

    private readonly Func<int, int>? _symbolRemap;

    private int[]? _latin;

    private CmapTable(CmapSubtable? primary, CmapKind kind, VariationSubtable? variations, int platform, int encoding, Func<int, int>? symbolRemap = null, MacCodeTable? mac = null)
    {
        _mac = mac;
        _primary = primary;
        Kind = kind;
        _variations = variations;
        PlatformId = platform;
        EncodingId = encoding;
        _symbolRemap = symbolRemap;
    }

    public CmapKind Kind { get; }

    public int PlatformId { get; }

    public int EncodingId { get; }

    public bool IsEmpty => _primary is null;

    /// <summary>Maps a Unicode code point to a glyph id, 0 when unmapped.</summary>
    public int Map(int codePoint)
    {
        if (_primary is null)
        {
            return 0;
        }

        switch (Kind)
        {
            case CmapKind.Symbol:
                int glyph = _primary.Map(codePoint);
                if (glyph == 0 && _symbolRemap?.Invoke(codePoint) is int remapped and > 0)
                {
                    glyph = _primary.Map(remapped);
                }

                return glyph;
            case CmapKind.Mac:
                int b = _mac!.CodeOf(codePoint);
                return b < 0 ? 0 : _primary.Map(b);
            default:
                return (uint)codePoint < LatinCount ? Latin()[codePoint] : _primary.Map(codePoint);
        }
    }

    /// <summary>
    /// The glyphs of code points 0 to 255, read from the subtable once: most text is mostly these, and the subtables search for
    /// each code.
    /// </summary>
    private int[] Latin()
    {
        int[]? latin = Volatile.Read(ref _latin);
        if (latin is null)
        {
            latin = new int[LatinCount];
            for (int c = 0; c < LatinCount; c++)
            {
                latin[c] = _primary!.Map(c);
            }

            Volatile.Write(ref _latin, latin);
        }

        return latin;
    }

    /// <summary>Gets whether the chosen subtable is format 13, groups of code points that each map to one glyph.</summary>
    public bool ConstantGroups => _primary is GroupSubtable { Constant: true };

    /// <summary>
    /// Maps a code point as <see cref="Enumerate"/> lists it: through the subtable alone, without the symbol font's private use
    /// remapping; 0 for a code point it would not list.
    /// </summary>
    public int MapStored(int codePoint)
    {
        if (_primary is null)
        {
            return 0;
        }

        if (Kind == CmapKind.Mac)
        {
            int b = _mac!.CodeOf(codePoint);
            return b < 0 ? 0 : _primary.MapStored(b);
        }

        return _primary.MapStored(codePoint);
    }

    /// <summary>
    /// The code the subtable maps a code point by: the code point itself, or a symbol font's private use code for it.
    /// </summary>
    public int StoredCode(int codePoint) =>
        Kind == CmapKind.Symbol && MapStored(codePoint) == 0 && _symbolRemap?.Invoke(codePoint) is int remapped and > 0 && MapStored(remapped) != 0
            ? remapped
            : codePoint;

    /// <summary>
    /// Calls <paramref name="action"/> with every run of mapped code points in ascending order, translated to Unicode: start, end,
    /// glyph, and whether every code point maps to that glyph (else to consecutive glyphs from it). A run may stand for one code point.
    /// </summary>
    public void EnumerateRanges(Action<int, int, int, bool> action)
    {
        if (_primary is null)
        {
            return;
        }

        if (Kind == CmapKind.Mac)
        {
            Enumerate((code, glyph) => action(code, code, glyph, false));
            return;
        }

        _primary.EnumerateRanges(action);
    }

    /// <summary>Gets the format 14 subtable (Unicode variation sequences), or null.</summary>
    internal VariationSubtable? Variations => _variations;

    /// <summary>
    /// Maps a code point followed by a variation selector: the glyph the format 14 subtable names, the default glyph when it lists
    /// the pair as default, or -1 when the font says nothing about the pair.
    /// </summary>
    public int MapVariation(int codePoint, int selector)
    {
        if (_variations is null)
        {
            return -1;
        }

        return _variations.Map(codePoint, selector, out bool useDefault) is int glyph and >= 0 ? glyph : useDefault ? Map(codePoint) : -1;
    }

    /// <summary>Calls <paramref name="action"/> for every mapped code point in ascending order, translated to Unicode.</summary>
    public void Enumerate(Action<int, int> action)
    {
        if (_primary is null)
        {
            return;
        }

        if (Kind == CmapKind.Mac)
        {
            // A code that stands for no single character is left out, and so is a second code for one: the lowest wins.
            var pairs = new List<(int, int)>();
            _primary.Enumerate((code, glyph) =>
            {
                int codePoint = _mac!.CodePointOf(code);
                if (codePoint >= 0 && _mac.CodeOf(codePoint) == code)
                {
                    pairs.Add((codePoint, glyph));
                }
            });
            pairs.Sort();
            foreach ((int cp, int glyph) in pairs)
            {
                action(cp, glyph);
            }

            return;
        }

        _primary.Enumerate(action);
    }

    /// <summary>
    /// Reads the cmap, choosing the subtable HarfBuzz does: (3,0) symbol first, then (3,10), (0,6), (0,4), (3,1), (0,3), (0,2),
    /// (0,1), (0,0), then a Macintosh subtable: a script's own (Japanese, Chinese, Korean, Arabic, Hebrew, Greek, Cyrillic, Thai,
    /// Central European) before Roman (1,0), whose Roman and Cyrillic variants the subtable's language picks. A symbol subtable also maps U+0000 to U+00FF through U+F000 to U+F0FF, or, in a Windows 3.1
    /// Simplified or Traditional Arabic font page, Unicode Arabic through the font's private use characters.
    /// </summary>
    /// <param name="data">The cmap table.</param>
    /// <param name="offset">The table's offset in the file, for error messages.</param>
    /// <param name="fontPage">The Windows 3.1 font page (the high byte of a version 0 OS/2 fsSelection), or 0.</param>
    /// <param name="damagedVariations">Told of a damaged format 14 subtable, which is then left out; null to throw instead.</param>
    public static CmapTable Read(ReadOnlySpan<byte> data, long offset, int fontPage, Action<CorruptDataException>? damagedVariations = null)
    {
        var r = new FontReader(data, offset);
        r.Skip(2);
        int count = r.ReadUInt16();
        int bestRank = int.MaxValue, bestOffset = -1, bestPlatform = 0, bestEncoding = 0, variationOffset = -1;
        MacEncoding? bestMac = null;
        for (int i = 0; i < count; i++)
        {
            int platform = r.ReadUInt16();
            int encoding = r.ReadUInt16();
            int subtableOffset = (int)Math.Min(r.ReadUInt32(), int.MaxValue);
            if (subtableOffset > data.Length - 2)
            {
                continue;
            }

            int format = BigEndian.UInt16(data, subtableOffset);
            if (format == 14)
            {
                if (platform == 0 && encoding == 5)
                {
                    variationOffset = subtableOffset;
                }

                continue;
            }

            int rank = (platform, encoding) switch
            {
                (3, 0) => 0,
                (3, 10) => 1,
                (0, 6) => 2,
                (0, 4) => 3,
                (3, 1) => 4,
                (0, 3) => 5,
                (0, 2) => 6,
                (0, 1) => 7,
                (0, 0) => 8,
                (1, 0) => 10,
                (1, _) => 9,
                _ => int.MaxValue,
            };

            // A Macintosh subtable counts only when its script has a table, and format 2 (high-byte mapping) only for those.
            MacEncoding? mac = null;
            if (platform == 1)
            {
                int language = subtableOffset + 6 <= data.Length ? BigEndian.UInt16(data, subtableOffset + 4) : 0;
                mac = MacScripts.Encoding(encoding, language > 0 ? language - 1 : 0);
                if (mac is null)
                {
                    rank = int.MaxValue;
                }
            }

            if (rank < bestRank && (format is 0 or 4 or 6 or 10 or 12 or 13 || (format == 2 && mac is not null)))
            {
                bestRank = rank;
                bestOffset = subtableOffset;
                bestPlatform = platform;
                bestEncoding = encoding;
                bestMac = mac;
            }
        }

        CmapSubtable? primary = bestOffset < 0 ? null : CmapSubtable.Read(data, bestOffset, offset);
        VariationSubtable? variations = null;
        try
        {
            variations = variationOffset < 0 ? null : VariationSubtable.Read(data, variationOffset, offset);
        }
        catch (CorruptDataException e) when (damagedVariations is not null)
        {
            // Variation sequences are extras: the characters still map without them.
            damagedVariations(e);
        }

        CmapKind kind = bestRank switch
        {
            0 => CmapKind.Symbol,
            9 or 10 => CmapKind.Mac,
            _ => CmapKind.Unicode,
        };
        Func<int, int>? remap = kind != CmapKind.Symbol ? null : fontPage switch
        {
            0 => static u => u <= 0xFF ? 0xF000 + u : 0,
            0xB200 => Shaping.ArabicTables.SimplifiedArabicPua,
            0xB300 => Shaping.ArabicTables.TraditionalArabicPua,
            _ => null,
        };
        return new CmapTable(primary, kind, variations, bestPlatform, bestEncoding, remap, kind == CmapKind.Mac ? MacCodeTable.For(bestMac ?? MacEncoding.Roman) : null);
    }
}

internal enum CmapKind
{
    Unicode,
    Symbol,

    /// <summary>A Macintosh subtable (platform 1): its codes are those of the script's Mac OS encoding.</summary>
    Mac,
}

/// <summary>One cmap subtable, decoded into arrays so lookups never touch the bytes again.</summary>
internal abstract class CmapSubtable
{
    public abstract int Map(int code);

    public abstract void Enumerate(Action<int, int> action);

    /// <summary>Maps a code as <see cref="Enumerate"/> lists it: 0 for a code it would not list.</summary>
    public virtual int MapStored(int code) => Map(code);

    /// <summary>
    /// Calls <paramref name="action"/> with runs of mapped codes in ascending order: start, end, glyph, and whether every code maps
    /// to that glyph (else to consecutive glyphs from it). By default each code is a run of its own.
    /// </summary>
    public virtual void EnumerateRanges(Action<int, int, int, bool> action) => Enumerate((code, glyph) => action(code, code, glyph, false));

    public static CmapSubtable Read(ReadOnlySpan<byte> data, int offset, long tableOffset)
    {
        int format = BigEndian.UInt16(data, offset);
        var r = new FontReader(data[offset..], tableOffset + offset);
        r.Skip(2);
        switch (format)
        {
            case 0:
                {
                    r.Skip(4);
                    return new ByteSubtable(r.ReadBytes(256).ToArray());
                }

            case 4:
                return SegmentSubtable.Read(ref r);
            case 6:
                {
                    r.Skip(4);
                    int first = r.ReadUInt16();

                    // A count past the table's end (some subsetters keep the old one) is cut to the entries there are.
                    int count = Math.Min(r.ReadUInt16(), r.Remaining / 2);
                    return TrimmedSubtable.Read(ref r, first, count);
                }

            case 10:
                {
                    r.Skip(10);
                    int first = (int)Math.Min(r.ReadUInt32(), 0x10FFFF);
                    int count = (int)Math.Min(r.ReadUInt32(), (uint)r.Remaining / 2);
                    return TrimmedSubtable.Read(ref r, first, count);
                }

            case 2:
                return HighByteSubtable.Read(data[offset..], tableOffset + offset);
            case 12:
            case 13:
                {
                    // Sequential or constant groups.
                    r.Skip(10);
                    int count = (int)Math.Min(r.ReadUInt32(), (uint)r.Remaining / 12);
                    return GroupSubtable.Read(ref r, count, format == 13);
                }

            default:
                throw FontErrors.Corrupt(tableOffset + offset, $"The cmap subtable has format {format}, which Egami does not read.");
        }
    }
}

/// <summary>An encoding record of the cmap table, with its subtable's format and language.</summary>
internal readonly record struct CmapRecord(int PlatformId, int EncodingId, int Offset, int Format, int Language);

/// <summary>Lists a cmap table's encoding records, for every subtable as stored.</summary>
internal static class CmapRecords
{
    /// <summary>
    /// Reads every encoding record but format 14's (variation sequences), in table order. A record whose subtable lies outside the
    /// table keeps format -1, so it maps nothing.
    /// </summary>
    public static List<CmapRecord> Read(ReadOnlySpan<byte> data, long offset)
    {
        var r = new FontReader(data, offset);
        r.Skip(2);
        int count = Math.Min(r.ReadUInt16(), r.Remaining / 8);
        var records = new List<CmapRecord>(count);
        for (int i = 0; i < count; i++)
        {
            int platform = r.ReadUInt16();
            int encoding = r.ReadUInt16();
            uint at = r.ReadUInt32();
            int format = -1, language = 0;
            if (at + 2L <= data.Length)
            {
                format = BigEndian.UInt16(data, (int)at);
                if (format == 14)
                {
                    continue;
                }

                if (format is 0 or 2 or 4 or 6 && at + 6 <= (uint)data.Length)
                {
                    language = BigEndian.UInt16(data, (int)at + 4);
                }
                else if (format is 8 or 10 or 12 or 13 && at + 12 <= (uint)data.Length)
                {
                    language = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data[((int)at + 8)..]), int.MaxValue);
                }
            }

            records.Add(new CmapRecord(platform, encoding, format < 0 ? -1 : (int)at, format, language));
        }

        return records;
    }
}

/// <summary>
/// Format 2, high-byte mapping through a table: a byte whose sub-header key is 0 is a one-byte code mapped through sub-header 0;
/// any other byte starts a two-byte code whose second byte its sub-header maps.
/// </summary>
internal sealed class HighByteSubtable : CmapSubtable
{
    private readonly ushort[] _keys;
    private readonly (int First, int Count, int Delta, int Start)[] _headers;
    private readonly ushort[] _glyphs;

    private HighByteSubtable(ushort[] keys, (int, int, int, int)[] headers, ushort[] glyphs)
    {
        _keys = keys;
        _headers = headers;
        _glyphs = glyphs;
    }

    public static HighByteSubtable Read(ReadOnlySpan<byte> data, long offset)
    {
        var r = new FontReader(data, offset);
        r.Skip(2);
        int length = r.ReadUInt16();
        r.Skip(2);
        var keys = new ushort[256];
        int headerCount = 0;
        for (int i = 0; i < 256; i++)
        {
            keys[i] = (ushort)(r.ReadUInt16() / 8);
            headerCount = Math.Max(headerCount, keys[i] + 1);
        }

        int headersAt = r.Position;
        if (headerCount * 8 > r.Remaining)
        {
            throw FontErrors.Corrupt(offset + headersAt, "The format 2 cmap sub-headers run past the table.");
        }

        // Each idRangeOffset counts bytes from its own field; glyph indices are kept as one array of the bytes after the headers.
        int arrayAt = headersAt + (headerCount * 8);
        int end = length >= arrayAt && length <= data.Length ? length : data.Length;
        var glyphs = new ushort[(end - arrayAt) / 2];
        for (int i = 0; i < glyphs.Length; i++)
        {
            glyphs[i] = BigEndian.UInt16(data, arrayAt + (2 * i));
        }

        var headers = new (int, int, int, int)[headerCount];
        for (int k = 0; k < headerCount; k++)
        {
            int first = r.ReadUInt16(), count = r.ReadUInt16(), delta = r.ReadInt16(), rangeOffset = r.ReadUInt16();
            int rangeField = headersAt + (k * 8) + 6;
            headers[k] = (first, count, delta, (rangeField + rangeOffset - arrayAt) / 2);
        }

        return new HighByteSubtable(keys, headers, glyphs);
    }

    public override int Map(int code)
    {
        if ((uint)code > 0xFFFF)
        {
            return 0;
        }

        if (code < 256)
        {
            return _keys[code] == 0 ? Lookup(0, code) : 0;
        }

        int key = _keys[code >> 8];
        return key == 0 ? 0 : Lookup(key, code & 0xFF);
    }

    public override void Enumerate(Action<int, int> action)
    {
        // One-byte codes come before every two-byte one, so the codes are listed in ascending order.
        for (int high = 0; high < 256; high++)
        {
            int glyph = _keys[high] == 0 ? Lookup(0, high) : 0;
            if (glyph != 0)
            {
                action(high, glyph);
            }
        }

        for (int high = 1; high < 256; high++)
        {
            int key = _keys[high];
            if (key == 0)
            {
                continue;
            }

            (int first, int count, _, _) = _headers[key];
            for (int low = Math.Max(first, 0); low < first + count && low < 256; low++)
            {
                int glyph = Lookup(key, low);
                if (glyph != 0)
                {
                    action((high << 8) | low, glyph);
                }
            }
        }
    }

    private int Lookup(int key, int low)
    {
        (int first, int count, int delta, int start) = _headers[key];
        int index = low - first;
        if ((uint)index >= (uint)count || (uint)(start + index) >= (uint)_glyphs.Length)
        {
            return 0;
        }

        int glyph = _glyphs[start + index];
        return glyph == 0 ? 0 : (glyph + delta) & 0xFFFF;
    }
}

internal sealed class ByteSubtable(byte[] glyphs) : CmapSubtable
{
    public override int Map(int code) => (uint)code < 256 ? glyphs[code] : 0;

    public override void Enumerate(Action<int, int> action)
    {
        for (int i = 0; i < 256; i++)
        {
            if (glyphs[i] != 0)
            {
                action(i, glyphs[i]);
            }
        }
    }
}

internal sealed class TrimmedSubtable(int first, ushort[] glyphs) : CmapSubtable
{
    /// <summary>Gets whether any code maps to a glyph other than 0.</summary>
    public bool Any() => glyphs.AsSpan().IndexOfAnyExcept((ushort)0) >= 0;

    public static TrimmedSubtable Read(ref FontReader r, int first, int count)
    {
        var glyphs = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            glyphs[i] = r.ReadUInt16();
        }

        return new TrimmedSubtable(first, glyphs);
    }

    public override int Map(int code)
    {
        int index = code - first;
        return (uint)index < (uint)glyphs.Length ? glyphs[index] : 0;
    }

    public override void Enumerate(Action<int, int> action)
    {
        for (int i = 0; i < glyphs.Length; i++)
        {
            if (glyphs[i] != 0)
            {
                action(first + i, glyphs[i]);
            }
        }
    }
}

/// <summary>Format 4: segments with deltas or glyph arrays, found by binary search over the end codes.</summary>
internal sealed class SegmentSubtable : CmapSubtable
{
    private readonly ushort[] _ends;
    private readonly ushort[] _starts;
    private readonly ushort[] _deltas;
    private readonly ushort[] _rangeOffsets;
    private readonly ushort[] _glyphArray;

    private readonly bool _sorted;

    private SegmentSubtable(ushort[] ends, ushort[] starts, ushort[] deltas, ushort[] rangeOffsets, ushort[] glyphArray)
    {
        _ends = ends;
        _starts = starts;
        _deltas = deltas;
        _rangeOffsets = rangeOffsets;
        _glyphArray = glyphArray;
        _sorted = true;
        for (int i = 0; i < ends.Length; i++)
        {
            _sorted &= starts[i] <= ends[i] && (i == 0 || starts[i] > ends[i - 1]);
        }
    }

    public static SegmentSubtable Read(ref FontReader r)
    {
        int length = r.ReadUInt16();
        r.Skip(2);
        int segments = r.ReadUInt16() / 2;
        r.Skip(6);
        var ends = new ushort[segments];
        var starts = new ushort[segments];
        var deltas = new ushort[segments];
        var rangeOffsets = new ushort[segments];
        for (int i = 0; i < segments; i++)
        {
            ends[i] = r.ReadUInt16();
        }

        r.Skip(2);
        for (int i = 0; i < segments; i++)
        {
            starts[i] = r.ReadUInt16();
        }

        for (int i = 0; i < segments; i++)
        {
            deltas[i] = r.ReadUInt16();
        }

        for (int i = 0; i < segments; i++)
        {
            rangeOffsets[i] = r.ReadUInt16();
        }

        // The glyph array runs to the subtable's length, or to the end of the data when the length is wrong (as in some old fonts).
        int arrayBytes = Math.Max(0, Math.Min(length - r.Position, r.Remaining));
        if (arrayBytes == 0 || length < r.Position)
        {
            arrayBytes = r.Remaining;
        }

        var glyphArray = new ushort[arrayBytes / 2];
        for (int i = 0; i < glyphArray.Length; i++)
        {
            glyphArray[i] = r.ReadUInt16();
        }

        return new SegmentSubtable(ends, starts, deltas, rangeOffsets, glyphArray);
    }

    public override int Map(int code)
    {
        if ((uint)code > 0xFFFF)
        {
            return 0;
        }

        int lo = 0, hi = _ends.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_ends[mid] < code)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo < _ends.Length && code <= _ends[lo] ? MapInSegment(lo, code) : 0;
    }

    public override int MapStored(int code) => code == 0xFFFF ? 0 : Map(code);

    public override void Enumerate(Action<int, int> action)
    {
        int previous = -1;
        for (int s = 0; s < _ends.Length; s++)
        {
            for (int code = Math.Max(_starts[s], previous + 1); code <= _ends[s] && code < 0xFFFF; code++)
            {
                int glyph = MapInSegment(s, code);

                // Segments out of order or overlapping (damaged data) list only what the binary search finds.
                if (glyph != 0 && (_sorted || Map(code) == glyph))
                {
                    action(code, glyph);
                }

                previous = code;
            }
        }
    }

    private int MapInSegment(int segment, int code)
    {
        if (code < _starts[segment])
        {
            return 0;
        }

        int rangeOffset = _rangeOffsets[segment];
        if (rangeOffset == 0)
        {
            return (code + _deltas[segment]) & 0xFFFF;
        }

        // The offset counts bytes from the segment's own idRangeOffset entry into the glyph array that follows the entries.
        int index = (rangeOffset / 2) + (code - _starts[segment]) - (_ends.Length - segment);
        if ((uint)index >= (uint)_glyphArray.Length)
        {
            return 0;
        }

        int glyph = _glyphArray[index];
        return glyph == 0 ? 0 : (glyph + _deltas[segment]) & 0xFFFF;
    }
}

/// <summary>Formats 12 (sequential groups) and 13 (constant groups).</summary>
internal sealed class GroupSubtable : CmapSubtable
{
    private readonly uint[] _starts;
    private readonly uint[] _ends;
    private readonly uint[] _glyphs;
    private readonly bool _constant;

    private readonly bool _sorted;

    /// <summary>Gets whether this is format 13: every code of a group maps to the group's glyph.</summary>
    public bool Constant => _constant;

    private GroupSubtable(uint[] starts, uint[] ends, uint[] glyphs, bool constant)
    {
        _starts = starts;
        _ends = ends;
        _glyphs = glyphs;
        _constant = constant;
        _sorted = true;
        for (int i = 0; i < starts.Length; i++)
        {
            _sorted &= starts[i] <= ends[i] && (i == 0 || starts[i] > ends[i - 1]);
        }
    }

    public static GroupSubtable Read(ref FontReader r, int count, bool constant)
    {
        var starts = new uint[count];
        var ends = new uint[count];
        var glyphs = new uint[count];
        for (int i = 0; i < count; i++)
        {
            starts[i] = r.ReadUInt32();
            ends[i] = Math.Min(r.ReadUInt32(), 0x10FFFF);
            glyphs[i] = r.ReadUInt32();
        }

        return new GroupSubtable(starts, ends, glyphs, constant);
    }

    public override int Map(int code)
    {
        uint c = (uint)code;
        int lo = 0, hi = _ends.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (_ends[mid] < c)
            {
                lo = mid + 1;
            }
            else if (_starts[mid] > c)
            {
                hi = mid - 1;
            }
            else
            {
                long glyph = _constant ? _glyphs[mid] : _glyphs[mid] + (long)(c - _starts[mid]);
                return glyph > 0xFFFF ? 0 : (int)glyph;
            }
        }

        return 0;
    }

    public override void Enumerate(Action<int, int> action)
    {
        long previous = -1;
        for (int g = 0; g < _starts.Length; g++)
        {
            for (long c = Math.Max(_starts[g], previous + 1); c <= _ends[g]; c++)
            {
                long glyph = _constant ? _glyphs[g] : _glyphs[g] + (c - _starts[g]);

                // Groups out of order (damaged data) list only what the binary search finds.
                if (glyph is > 0 and <= 0xFFFF && (_sorted || Map((int)c) == glyph))
                {
                    action((int)c, (int)glyph);
                }

                previous = c;
            }
        }
    }

    public override void EnumerateRanges(Action<int, int, int, bool> action)
    {
        // Groups out of order or overlapping (damaged data) go code by code, as Enumerate checks each against the binary search.
        if (!_sorted)
        {
            base.EnumerateRanges(action);
            return;
        }

        for (int g = 0; g < _starts.Length; g++)
        {
            long start = _starts[g], end = _ends[g], glyph = _glyphs[g];
            if (_constant)
            {
                if (glyph is > 0 and <= 0xFFFF)
                {
                    action((int)start, (int)end, (int)glyph, true);
                }

                continue;
            }

            // The codes whose glyphs are 1 to 65,535.
            if (glyph == 0)
            {
                start++;
                glyph = 1;
            }

            end = Math.Min(end, start + (0xFFFF - glyph));
            if (start <= end)
            {
                action((int)start, (int)end, (int)glyph, false);
            }
        }
    }
}

/// <summary>Format 14: Unicode variation sequences.</summary>
internal sealed class VariationSubtable
{
    private readonly int[] _selectors;
    private readonly (int Start, int End)[][] _defaults;
    private readonly (int Code, int Glyph)[][] _mappings;

    private VariationSubtable(int[] selectors, (int, int)[][] defaults, (int, int)[][] mappings)
    {
        _selectors = selectors;
        _defaults = defaults;
        _mappings = mappings;
    }

    public static VariationSubtable Read(ReadOnlySpan<byte> data, int offset, long tableOffset)
    {
        ReadOnlySpan<byte> subtable = data[offset..];
        long start = tableOffset + offset;
        var r = new FontReader(subtable, start);
        r.Skip(6);
        int count = (int)Math.Min(r.ReadUInt32(), (uint)r.Remaining / 11);
        var selectors = new int[count];
        var defaults = new (int, int)[count][];
        var mappings = new (int, int)[count][];

        // Selectors may share a table, which is read once. Tables of their own cannot together hold more entries than the subtable
        // has bytes, so more means damaged offsets that would read the same bytes over and over.
        var defaultTables = new Dictionary<int, (int, int)[]>();
        var mappingTables = new Dictionary<int, (int, int)[]>();
        long entries = 0;
        for (int i = 0; i < count; i++)
        {
            selectors[i] = (int)r.ReadUInt24();
            int defaultOffset = (int)Math.Min(r.ReadUInt32(), int.MaxValue);
            int mappingOffset = (int)Math.Min(r.ReadUInt32(), int.MaxValue);
            defaults[i] = [];
            mappings[i] = [];
            if (defaultOffset != 0)
            {
                if (!defaultTables.TryGetValue(defaultOffset, out (int, int)[]? ranges))
                {
                    var d = new FontReader(subtable, start);
                    d.Seek(defaultOffset);
                    int n = (int)Math.Min(d.ReadUInt32(), (uint)d.Remaining / 4);
                    CheckEntries(entries += n, subtable.Length, start + defaultOffset);
                    ranges = new (int, int)[n];
                    for (int k = 0; k < n; k++)
                    {
                        int first = (int)d.ReadUInt24();
                        ranges[k] = (first, first + d.ReadByte());
                    }

                    defaultTables.Add(defaultOffset, ranges);
                }

                defaults[i] = ranges;
            }

            if (mappingOffset != 0)
            {
                if (!mappingTables.TryGetValue(mappingOffset, out (int, int)[]? glyphs))
                {
                    var m = new FontReader(subtable, start);
                    m.Seek(mappingOffset);
                    int n = (int)Math.Min(m.ReadUInt32(), (uint)m.Remaining / 5);
                    CheckEntries(entries += n, subtable.Length, start + mappingOffset);
                    glyphs = new (int, int)[n];
                    for (int k = 0; k < n; k++)
                    {
                        glyphs[k] = ((int)m.ReadUInt24(), m.ReadUInt16());
                    }

                    mappingTables.Add(mappingOffset, glyphs);
                }

                mappings[i] = glyphs;
            }
        }

        return new VariationSubtable(selectors, defaults, mappings);
    }

    private static void CheckEntries(long entries, int bytes, long at)
    {
        if (entries > bytes)
        {
            throw FontErrors.Corrupt(at, "The format 14 cmap tables overlap.");
        }
    }

    /// <summary>Gets each selector's record in table order: the default ranges and the glyph mappings.</summary>
    public IEnumerable<(int Selector, (int Start, int End)[] Defaults, (int Code, int Glyph)[] Mappings)> Records =>
        _selectors.Select((selector, i) => (selector, _defaults[i], _mappings[i]));

    /// <summary>Returns the glyph for the pair, or -1 with <paramref name="useDefault"/> telling whether the base glyph applies.</summary>
    public int Map(int code, int selector, out bool useDefault)
    {
        useDefault = false;
        int i = Array.IndexOf(_selectors, selector);
        if (i < 0)
        {
            return -1;
        }

        foreach ((int c, int glyph) in _mappings[i])
        {
            if (c == code)
            {
                return glyph;
            }
        }

        foreach ((int start, int end) in _defaults[i])
        {
            if (code >= start && code <= end)
            {
                useDefault = true;
                break;
            }
        }

        return -1;
    }
}
