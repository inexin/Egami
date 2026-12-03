using System.Text;

using static Egami.VectorFormats.Tests.CdrFiles;

namespace Egami.VectorFormats.Tests;

/// <summary>
/// CorelDRAW text records built in code for the tests, from cdr-format-note.md, 9: fonts, the style table, run styles,
/// paragraphs, text bodies and text objects.
/// </summary>
internal static class CdrTextFiles
{
    /// <summary>A font record: id, charset and name (UTF-16 from version 12, 8-bit in Latin-1 before).</summary>
    public static byte[] Font(int version, ushort id, string name, ushort charset = 0) =>
        Chunk("font", [.. U16(id), .. U16(charset), .. Zeros(14), .. (version >= 1200 ? (byte[])[.. Encoding.Unicode.GetBytes(name), 0, 0] : [.. Encoding.Latin1.GetBytes(name), 0])]);

    /// <summary>A style of the style table.</summary>
    public sealed record Style(uint Id, uint Parent, string Name, uint Fill = 0, uint Outline = 0, uint Font = 0, uint Align = 0, uint Spacing = 0, uint Indent = 0);

    /// <summary>
    /// A style table (<c>stlt</c>) for version 13 and later: its fill, font, alignment, spacing and indent entries, each a
    /// reference id and its value, then the styles.
    /// </summary>
    public static byte[] Stlt(
        Style[] styles,
        (uint Ref, uint Fill)[]? fills = null,
        (uint Ref, ushort Font, ushort Charset, double Points, uint Word)[]? fonts = null,
        (uint Ref, uint Align)[]? aligns = null,
        (uint Ref, int Line, int Before, int After, uint Unit)[]? spacings = null,
        (uint Ref, double Right, double First, double Left)[]? indents = null)
    {
        List<byte> b = [.. U32((uint)styles.Length)];
        b.AddRange(U32((uint)(fills?.Length ?? 0)));
        foreach ((uint r, uint f) in fills ?? [])
        {
            b.AddRange([.. U32(r), .. Zeros(4), .. U32(f), .. Zeros(48)]);
        }

        b.AddRange(U32(0));
        b.AddRange(U32((uint)(fonts?.Length ?? 0)));
        foreach ((uint r, ushort font, ushort charset, double points, uint word) in fonts ?? [])
        {
            b.AddRange([.. U32(r), .. Zeros(20), .. U16(font), .. U16(charset), .. Zeros(8), .. Coord(points / 72), .. Zeros(8), .. U32(word), .. Zeros(8)]);
        }

        b.AddRange(U32((uint)(aligns?.Length ?? 0)));
        foreach ((uint r, uint a) in aligns ?? [])
        {
            b.AddRange([.. U32(r), .. Zeros(4), .. U32(a)]);
        }

        b.AddRange(U32((uint)(spacings?.Length ?? 0)));
        foreach ((uint r, int line, int before, int after, uint unit) in spacings ?? [])
        {
            b.AddRange([.. U32(r), .. Zeros(8), .. S32(0), .. Zeros(4), .. S32(1_000_000), .. S32(line), .. S32(before), .. S32(after), .. Zeros(12), .. U32(unit)]);
        }

        b.AddRange([.. U32(0), .. U32(0), .. U32(0)]);
        b.AddRange(U32((uint)(indents?.Length ?? 0)));
        foreach ((uint r, double right, double first, double left) in indents ?? [])
        {
            b.AddRange([.. U32(r), .. Zeros(12), .. Coord(right), .. Coord(first), .. Coord(left)]);
        }

        b.AddRange([.. U32(0), .. U32(0), .. U32(0)]);
        foreach (Style s in styles)
        {
            b.AddRange([.. U32(3), .. U32(s.Id), .. U32(s.Parent), .. Zeros(8), .. U32((uint)s.Name.Length), .. Encoding.Unicode.GetBytes(s.Name)]);
            b.AddRange([.. U32(s.Fill), .. U32(s.Outline), .. U32(s.Font), .. U32(s.Align), .. U32(s.Spacing), .. U32(0), .. U32(0)]);
            b.AddRange([.. U32(0), .. U32(0), .. U32(s.Indent), .. U32(0), .. U32(0)]);
        }

        return List("stlt", [.. b]);
    }

    /// <summary>A run style (9.4): the fields given, in the order the flags list them; sizes in points, rotation in degrees.</summary>
    public static byte[] Run(int version, ushort? font = null, ushort charset = 0, uint? word = null, double? points = null, double? rotation = null, int? x = null, int? y = null, uint? fill = null, uint? outline = null)
    {
        byte a = 0;
        List<byte> fields = [];
        if (font is ushort f)
        {
            a |= 0x01;
            fields.AddRange([.. U16(f), .. U16(charset)]);
        }

        if (word is uint w)
        {
            a |= 0x02;
            fields.AddRange(U32(w));
        }

        if (points is double p)
        {
            a |= 0x04;
            fields.AddRange(version >= 600 ? Coord(p / 72) : U16((ushort)Math.Round(p / 72 * 1000)));
        }

        if (rotation is double r)
        {
            a |= 0x08;
            fields.AddRange(S32((int)Math.Round(r * 1_000_000)));
        }

        if (x is int xs)
        {
            a |= 0x10;
            fields.AddRange(S32(xs));
        }

        if (y is int ys)
        {
            a |= 0x20;
            fields.AddRange(S32(ys));
        }

        if (fill is uint fl)
        {
            a |= 0x40;
            fields.AddRange([.. U32(fl), .. version >= 1300 ? Zeros(48) : []]);
        }

        if (outline is uint o)
        {
            a |= 0x80;
            fields.AddRange(U32(o));
        }

        return [.. U16(0), a, .. version >= 800 ? [(byte)0] : Array.Empty<byte>(), .. fields];
    }

    /// <summary>
    /// A paragraph (9.4) of UTF-16 text, or of 8-bit bytes when <paramref name="bytes"/> are given; each character in the run
    /// <paramref name="runs"/> gives (the last one for the rest), and for fitted text each character's place.
    /// </summary>
    public static byte[] Paragraph(int version, uint style, byte[][] runStyles, string text, int[]? runs = null, byte[]? bytes = null, (int X, int Y, double Degrees)[]? places = null)
    {
        int count = bytes?.Length ?? text.Length;
        List<byte> b = [.. U32(style), 0, .. version >= 1300 ? [(byte)0] : Array.Empty<byte>(), .. U32((uint)runStyles.Length), .. runStyles.SelectMany(r => r)];
        b.AddRange(U32((uint)count));
        for (int i = 0; i < count; i++)
        {
            int run = runs is null ? 0 : runs[Math.Min(i, runs.Length - 1)];
            ulong descriptor = (bytes is null ? 1u : 0u) | ((ulong)(2 * run) << 16);
            b.AddRange(version >= 1200 ? BitConverter.GetBytes(descriptor) : U32((uint)descriptor));
        }

        byte[] content = bytes ?? Encoding.Unicode.GetBytes(text);
        if (version >= 1200)
        {
            b.AddRange(U32((uint)content.Length));
        }

        b.AddRange([.. content, 0]);
        foreach ((int x, int y, double degrees) in places ?? [])
        {
            b.AddRange([.. S32(x), .. S32(y), .. S32((int)Math.Round(degrees * 1_000_000)), .. Zeros(12)]);
        }

        return [.. b];
    }

    /// <summary>A text body (<c>txsm</c>, 9.4) for versions 8 to 14, with a nonzero frame flag: its frames and paragraphs.</summary>
    public static byte[] Txsm(int version, uint[] frames, byte[][] paragraphs, bool fitted = false)
    {
        List<byte> b = [.. U32(1), .. Zeros(32)];
        b.AddRange(U32((uint)frames.Length));
        foreach (uint frame in frames)
        {
            b.AddRange([.. U32(frame), .. F64(1), .. F64(0), .. F64(0), .. F64(0), .. F64(1), .. F64(0)]);
            b.AddRange(U32(fitted ? 1u : 0u));
            if (fitted)
            {
                b.AddRange(Zeros(4 + (version >= 1300 ? 8 : 0) + 28));
            }
        }

        b.AddRange(U32((uint)paragraphs.Length));
        b.AddRange(paragraphs.SelectMany(p => p));
        return Chunk("txsm", [.. b]);
    }

    /// <summary>A text object: its <c>spnd</c> frame id, a <c>loda</c> of type 0x04 (artistic, at its origin) or 0x06 (a frame of a width and height), and its transform.</summary>
    public static byte[] TextObject(CdrFiles w, uint frame, byte[] trfd, (double W, double H)? paragraph = null, uint? style = null, uint? fill = null, uint? outline = null)
    {
        byte[] geometry = paragraph is { } p ? [.. Zeros(4), .. Coord(p.W), .. Coord(p.H)] : [.. Coord(0), .. Coord(0)];
        (uint, byte[])[] extra = style is uint s ? [(0xC8, U32(s))] : [];
        return Object(Chunk("spnd", U32(frame)), Loda(paragraph is null ? 0x04u : 0x06u, geometry, fill, outline, extra), trfd);
    }
}
