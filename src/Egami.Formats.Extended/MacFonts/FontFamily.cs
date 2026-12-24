using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Egami.Formats.Extended.MacGraphics;

namespace Egami.Formats.Extended.MacFonts;

/// <summary>Finds a font resource by type and ID (in a fork, a suitcase, the System file…); null when there is none.</summary>
internal delegate ReadOnlyMemory<byte>? FontLookup(FourCC type, short id);

/// <summary>One font of a family: a strike of a size and style, an outline font (size 0) or a Type 1 font (size −1).</summary>
/// <param name="Size">The point size; 0 for an outline (<c>'sfnt'</c>) font, −1 for an <c>'afnt'</c> (Mac OS 9).</param>
/// <param name="Style">The QuickDraw style it is drawn for in the low byte (0 plain); bits 8–10 the strike's depth code.</param>
/// <param name="FontId">The resource ID of the <c>'NFNT'</c>/<c>'FONT'</c> (or <c>'sfnt'</c>, <c>'afnt'</c>).</param>
internal readonly record struct FontAssociation(int Size, int Style, short FontId)
{
    /// <summary>The QuickDraw style (the low byte).</summary>
    public int Face => Style & 0xFF;

    /// <summary>The strike's bits per pixel, from the style word's depth code (bits 8–10): 1, 2, 4 or 8.</summary>
    public int Depth => 1 << ((Style >> 8) & 7);

    /// <summary>The resource type the font is: <c>'NFNT'</c> (or <c>'FONT'</c>), <c>'sfnt'</c> or <c>'afnt'</c>.</summary>
    public string Kind => Size > 0 ? "NFNT" : Size == 0 ? "sfnt" : "afnt";
}

/// <summary>A family's bounding box for one style, in ems: left, bottom, right, top.</summary>
internal readonly record struct FamilyBounds(int Style, double Left, double Bottom, double Right, double Top);

/// <summary>A family width table: advances for one style, in ems (4.12 fixed-point per point).</summary>
/// <param name="Style">The style.</param>
/// <param name="Widths">Per character from <see cref="FontFamily.FirstChar"/>, then the missing symbol and one more.</param>
internal sealed record FamilyWidthTable(int Style, IReadOnlyList<double> Widths);

/// <summary>A kerning pair: how much closer (negative) or further apart two characters are set, in ems.</summary>
internal readonly record struct KerningPair(byte First, byte Second, double Kern);

/// <summary>A family's kerning pairs for one style.</summary>
internal sealed record KerningTable(int Style, IReadOnlyList<KerningPair> Pairs);

/// <summary>
/// The style-mapping table: the font class, the offset of the glyph-encoding subtable (from the table's start), the
/// 48 style indexes (1-based, into the strings), the strings (the first is the base PostScript name; the others are
/// suffixes, or lists of suffix indexes), and the glyph-encoding subtable's (character, glyph name) pairs.
/// </summary>
internal sealed record StyleMapping(int FontClass, int EncodingOffset, IReadOnlyList<byte> Indexes, IReadOnlyList<string> Names,
    IReadOnlyList<(byte Code, string Name)> Encoding);

/// <summary>
/// A font family (<c>'FOND'</c>, <i>Inside Macintosh: Text</i>, Font Manager): the family's metrics, the fonts that
/// make it up, and optional width, kerning and style-mapping tables. Its resource name is the family's name.
/// </summary>
internal sealed class FontFamily
{
    private ushort[] rawWidthWords = [];

    // A family width table as the Font Manager reads it: its style and index of its first raw width word.
    internal readonly record struct RawWidthTable(int Style, int Start);

    // ffProperty's nine words as stored.
    internal IReadOnlyList<int> Property { get; private init; } = [];

    // The width tables as the Font Manager finds them: stepped by the family's range; entries beyond the resource
    // read as 0, unlike WidthTables.
    internal IReadOnlyList<RawWidthTable> RawWidthTables { get; private init; } = [];

    // Width word i of a width table, read on from its start wherever that lands (0 past the resource).
    internal int WidthWord(RawWidthTable table, int i)
    {
        int at = table.Start + i;
        return i >= 0 && (uint)at < (uint)rawWidthWords.Length ? rawWidthWords[at] : 0;
    }

    private static RawWidthTable[] ReadRawWidthTables(BigEndianReader reader, int offset, int firstChar, int lastChar,
        out ushort[] rawWidthWords)
    {
        rawWidthWords = [];
        if (offset <= 0 || lastChar == 0 || offset > reader.Length - 2)
        {
            return [];
        }

        var count = reader.ReadInt16At(offset) + 1;
        var entries = lastChar - firstChar + 3;
        if (count <= 0 || entries <= 0)
        {
            return [];
        }

        int firstWidth = offset + 4;
        if (firstWidth < reader.Length)
        {
            rawWidthWords = new ushort[(reader.Length - firstWidth) / 2];
            for (int i = 0; i < rawWidthWords.Length; i++)
            {
                rawWidthWords[i] = reader.ReadUInt16At(firstWidth + 2 * i);
            }
        }
        var tables = new List<RawWidthTable>();
        var at = offset + 2;
        for (var t = 0; t < count && at + 2 <= reader.Length; t++)
        {
            tables.Add(new RawWidthTable(reader.ReadUInt16At(at), (at + 2 - firstWidth) / 2));
            at += 2 + 2 * entries;
        }
        return [.. tables];
    }

    /// <summary>The family's name (the <c>'FOND'</c>'s resource name).</summary>
    public string Name { get; private init; } = "";

    /// <summary>ffFlags: bit 1 the family has width tables, bit 12 use the style extra widths even without fractional widths, bit 13 never use them, bit 14 ignore the family width tables, bit 15 a fixed-width family.</summary>
    public ushort Flags { get; private init; }

    /// <summary>The family ID (ffFamID).</summary>
    public int FamilyId { get; private init; }

    /// <summary>The first character in the family's tables.</summary>
    public int FirstChar { get; private init; }

    /// <summary>The last character in the family's tables.</summary>
    public int LastChar { get; private init; }

    /// <summary>The ascent for one point, in ems (4.12).</summary>
    public double Ascent { get; private init; }

    /// <summary>The descent for one point, in ems (4.12; stored negative).</summary>
    public double Descent { get; private init; }

    /// <summary>The leading for one point, in ems.</summary>
    public double Leading { get; private init; }

    /// <summary>The widest advance for one point, in ems.</summary>
    public double MaxWidth { get; private init; }

    /// <summary>
    /// The style extra widths (ffProperty) in ems per point: plain, then bold, italic, underline, outline, shadow,
    /// condense, extend. Words $8000–$8FFF are sign-magnitude negatives (the ROM's Font Manager).
    /// </summary>
    public IReadOnlyList<double> StyleExtras { get; private init; } = [];

    /// <summary>ffIntl: the two words reserved for international use.</summary>
    public IReadOnlyList<ushort> International { get; private init; } = [];

    /// <summary>The family record's version (ffVersion).</summary>
    public int Version { get; private init; }

    /// <summary>The fonts, in the order stored (by size, then style).</summary>
    public IReadOnlyList<FontAssociation> Fonts { get; private init; } = [];

    /// <summary>The family width tables.</summary>
    public IReadOnlyList<FamilyWidthTable> WidthTables { get; private init; } = [];

    /// <summary>The kerning tables.</summary>
    public IReadOnlyList<KerningTable> KerningTables { get; private init; } = [];

    /// <summary>The style-mapping table, or null.</summary>
    public StyleMapping? StyleMapping { get; private init; }

    /// <summary>The bounding-box table (a version 1 or later family), in the order stored.</summary>
    public IReadOnlyList<FamilyBounds> Bounds { get; private init; } = [];

    /// <summary>A version 4 or later family's language code (the word at +$2C, <c>ffProperty</c>[8]; −128 when 0 or less), or null.</summary>
    public int? Language { get; private init; }

    /// <summary>
    /// Reads a family record. Throws <see cref="InvalidDataException"/> under 54 bytes (the header and association
    /// count); tables that run past the data are read as far as they go and reported (<c>font.short</c>).
    /// </summary>
    public static FontFamily Read(ReadOnlyMemory<byte> input, string name, ICollection<Diagnostic>? diagnostics = null)
    {
        var reader = new BigEndianReader(input);
        return Read(reader, name, diagnostics);
    }

    /// <summary>Reads a family record at the reader's current position and advances past it.</summary>
    public static FontFamily Read(BigEndianReader input, string name, ICollection<Diagnostic>? diagnostics = null)
    {
        var fields = input.ReadSubReader(input.Remaining);
        if (fields.Length < 54)
        {
            throw new InvalidDataException($"A font family record needs 54 bytes; this is {fields.Length}.");
        }

        var shortData = false;
        static double Fixed412(int value) => value / 4096.0;
        // Mac OS 9 reads a 4.12 kern below −$2000 as sign and magnitude.
        static int SignMagnitude(short value) => value < -0x2000 ? -(value & 0x7FFF) : value;
        var firstChar = (int)fields.ReadInt16At(4);
        var lastChar = (int)fields.ReadInt16At(6);

        var extras = new double[9];
        for (var i = 0; i < 9; i++)
        {
            var w = (ushort)fields.ReadInt16At(28 + 2 * i);
            extras[i] = Fixed412(w is >= 0x8000 and <= 0x8FFF ? -(w & 0x0FFF) : (short)w);
        }

        var count = fields.ReadInt16At(52) + 1;
        var fonts = new List<FontAssociation>();
        for (var i = 0; i < count; i++)
        {
            var at = 54 + 6 * i;
            if (at + 6 > fields.Length)
            {
                shortData = true;
                break;
            }
            fonts.Add(new FontAssociation(fields.ReadInt16At(at), (ushort)fields.ReadInt16At(at + 2), fields.ReadInt16At(at + 4)));
        }

        // Width tables: a count less one, then per table a style and a 4.12 width per character, the missing symbol
        // and one more, stepped by the family's own range.
        var widthTables = new List<FamilyWidthTable>();
        var widthOffset = fields.ReadInt32At(16);
        var entries = lastChar - firstChar + 3;
        if (widthOffset > 0 && lastChar != 0 && entries > 0)
        {
            if (widthOffset > fields.Length - 2)
            {
                shortData = true;
            }
            else
            {
                var tables = fields.ReadInt16At(widthOffset) + 1;
                var at = widthOffset + 2;
                for (var t = 0; t < tables; t++)
                {
                    if (at + 2 + 2 * entries > fields.Length)
                    {
                        shortData = true;
                        break;
                    }
                    var widths = new double[entries];
                    for (var c = 0; c < entries; c++)
                    {
                        widths[c] = Fixed412((ushort)fields.ReadInt16At(at + 2 + 2 * c));
                    }

                    widthTables.Add(new FamilyWidthTable((ushort)fields.ReadInt16At(at), widths));
                    at += 2 + 2 * entries;
                }
            }
        }

        // Kerning tables: a count less one, then per table a style, a number of pairs, and 4-byte pairs (first
        // character, second character, 4.12 kern).
        var kerningTables = new List<KerningTable>();
        var kernOffset = fields.ReadInt32At(20);
        if (kernOffset > 0)
        {
            if (kernOffset > fields.Length - 2)
            {
                shortData = true;
            }
            else
            {
                var tables = fields.ReadInt16At(kernOffset) + 1;
                var at = kernOffset + 2;
                for (var t = 0; t < tables; t++)
                {
                    if (at + 4 > fields.Length)
                    {
                        shortData = true;
                        break;
                    }
                    var style = (ushort)fields.ReadInt16At(at);
                    var pairs = fields.ReadInt16At(at + 2);
                    at += 4;
                    var list = new List<KerningPair>();
                    for (var p = 0; p < pairs; p++, at += 4)
                    {
                        if (at + 4 > fields.Length)
                        {
                            shortData = true;
                            break;
                        }
                        list.Add(new KerningPair(fields.ReadByteAt(at), fields.ReadByteAt(at + 1), Fixed412(SignMagnitude(fields.ReadInt16At(at + 2)))));
                    }
                    kerningTables.Add(new KerningTable(style, list));
                    if (shortData)
                    {
                        break;
                    }
                }
            }
        }

        // Style mapping: font class, encoding offset, reserved long, 48 indexes, then a count and the style names.
        StyleMapping? mapping = null;
        var styleOffset = fields.ReadInt32At(24);
        if (styleOffset > 0)
        {
            if (styleOffset > fields.Length - 58)
            {
                shortData = true;
            }
            else
            {
                var names = new List<string>();
                var at = styleOffset + 58;
                var nameCount = at + 2 <= fields.Length ? fields.ReadInt16At(at) : 0;
                at += 2;
                for (var n = 0; n < nameCount; n++)
                {
                    if (at >= fields.Length || at + 1 + fields.ReadByteAt(at) > fields.Length)
                    {
                        shortData = true;
                        break;
                    }
                    names.Add(MacRoman.Decode(fields.ReadBytesAt(at + 1, fields.ReadByteAt(at))));
                    at += 1 + fields.ReadByteAt(at);
                }
                // The glyph-encoding subtable (often at an odd offset): a count, then a character code and a Pascal glyph name each.
                var encoding = new List<(byte, string)>();
                var encodingOffset = fields.ReadInt32At(styleOffset + 2);
                if (encodingOffset > 0 && styleOffset + (long)encodingOffset + 2 <= fields.Length)
                {
                    var e = styleOffset + encodingOffset;
                    var glyphNames = fields.ReadInt16At(e);
                    e += 2;
                    for (var i = 0; i < glyphNames; i++)
                    {
                        if (e + 2 > fields.Length || e + 2 + fields.ReadByteAt(e + 1) > fields.Length)
                        {
                            shortData = true;
                            break;
                        }
                        encoding.Add((fields.ReadByteAt(e), MacRoman.Decode(fields.ReadBytesAt(e + 2, fields.ReadByteAt(e + 1)))));
                        e += 2 + fields.ReadByteAt(e + 1);
                    }
                }
                else if (encodingOffset > 0)
                {
                    shortData = true;
                }
                mapping = new StyleMapping(fields.ReadInt16At(styleOffset), encodingOffset,
                    fields.ReadBytesAt(styleOffset + 10, 48).ToArray(), names, encoding);
            }
        }

        // The offset table and bounding-box table right after the association table (version 1 and later): a count less
        // one and offsets from the offset table's start, the first to a count less one and 10-byte boxes (style, left,
        // bottom, right, top in 4.12).
        var version = (ushort)fields.ReadInt16At(50);
        var bounds = new List<FamilyBounds>();
        var offsetTable = 54 + 6 * Math.Max(0, count);
        if (version >= 1 && offsetTable + 6 <= fields.Length)
        {
            var boxes = unchecked(offsetTable + fields.ReadInt32At(offsetTable + 2));
            if (boxes > offsetTable && boxes <= fields.Length - 2)
            {
                var boxCount = fields.ReadInt16At(boxes) + 1;
                for (var i = 0; i < boxCount; i++)
                {
                    var b = boxes + 2 + 10 * i;
                    if (b + 10 > fields.Length)
                    {
                        shortData = true;
                        break;
                    }
                    bounds.Add(new FamilyBounds((ushort)fields.ReadInt16At(b), Fixed412(SignMagnitude(fields.ReadInt16At(b + 2))), Fixed412(SignMagnitude(fields.ReadInt16At(b + 4))),
                        Fixed412(SignMagnitude(fields.ReadInt16At(b + 6))), Fixed412(SignMagnitude(fields.ReadInt16At(b + 8)))));
                }
            }
        }

        if (shortData)
        {
            diagnostics?.Add(new Diagnostic(DiagnosticSeverity.Warning, "font.short", "The family record's tables run past its data; read as far as they go."));
        }

        var property = new int[9];
        for (var i = 0; i < 9; i++)
        {
            property[i] = (ushort)fields.ReadInt16At(28 + 2 * i);
        }

        var rawWidthTables = ReadRawWidthTables(fields, widthOffset, firstChar, lastChar, out var rawWidthWords);
        return new FontFamily
        {
            rawWidthWords = rawWidthWords,
            Property = property,
            RawWidthTables = rawWidthTables,
            Name = name,
            Flags = (ushort)fields.ReadInt16At(0),
            FamilyId = (ushort)fields.ReadInt16At(2),
            FirstChar = firstChar,
            LastChar = lastChar,
            Ascent = Fixed412(fields.ReadInt16At(8)),
            Descent = Fixed412(fields.ReadInt16At(10)),
            Leading = Fixed412(fields.ReadInt16At(12)),
            MaxWidth = Fixed412(fields.ReadInt16At(14)),
            StyleExtras = extras[..8],
            International = [(ushort)fields.ReadInt16At(46), (ushort)fields.ReadInt16At(48)],
            Version = version,
            Language = version >= 4 ? (fields.ReadInt16At(44) > 0 ? fields.ReadInt16At(44) : -128) : null,
            Bounds = bounds,
            Fonts = fonts,
            WidthTables = widthTables,
            KerningTables = kerningTables,
            StyleMapping = mapping,
        };
    }

    /// <summary>
    /// A bitmap font of the family, found by <paramref name="lookup"/>: the <c>'NFNT'</c> of its ID, else the
    /// <c>'FONT'</c> (Mac OS 9 and the ROM look in that order); null for an outline or Type 1 font, or when neither
    /// exists (or is empty).
    /// </summary>
    public static BitmapFont? Strike(FontAssociation font, FontLookup lookup, ICollection<Diagnostic>? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        if (font.Size <= 0)
        {
            return null;
        }
        // An empty result counts as none (a null array converts to empty memory, not null).
        var data = lookup(FourCC.FromString("NFNT"), font.FontId) is { Length: > 0 } nfnt ? nfnt : lookup(FourCC.FromString("FONT"), font.FontId);
        if (data is not { Length: > 0 } bytes)
        {
            return null;
        }

        var reader = new BigEndianReader(bytes);
        return BitmapFont.Read(reader, diagnostics, rom: false);
    }

    /// <summary>The family's sizes with a bitmap font, in order.</summary>
    public IEnumerable<int> BitmapSizes => Fonts.Where(f => f.Size > 0).Select(f => f.Size).Distinct().Order();
}
