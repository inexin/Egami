using System.Buffers.Binary;
using System.Text;

namespace Egami.Fonts.Tests;

/// <summary>A big-endian byte writer for the small fonts the tests make.</summary>
internal sealed class Be
{
    private readonly List<byte> _bytes = [];

    public int Length => _bytes.Count;

    public Be U8(int v)
    {
        _bytes.Add((byte)v);
        return this;
    }

    public Be U16(int v) => U8(v >> 8).U8(v);

    public Be U24(int v) => U8(v >> 16).U16(v);

    public Be U32(long v) => U16((int)(v >> 16)).U16((int)v);

    public Be Tag(string tag) => Add(Encoding.ASCII.GetBytes(tag));

    public Be Add(ReadOnlySpan<byte> bytes)
    {
        _bytes.AddRange(bytes);
        return this;
    }

    public Be Zeros(int count) => Add(new byte[count]);

    public byte[] ToArray() => [.. _bytes];

    public static byte[] Join(params byte[][] parts) => [.. parts.SelectMany(p => p)];
}

/// <summary>Small fonts made in memory.</summary>
internal static class MadeFonts
{
    /// <summary>A table directory and its tables; <paramref name="start"/> is where the directory lies in the file.</summary>
    public static byte[] Sfnt(params (string Tag, byte[] Data)[] tables) => Sfnt(0x00010000, tables);

    public static byte[] Sfnt(uint version, params (string Tag, byte[] Data)[] tables)
    {
        var ordered = tables.OrderBy(t => t.Tag, StringComparer.Ordinal).ToArray();
        var directory = new Be().U32(version).U16(ordered.Length).U16(0).U16(0).U16(0);
        var bodies = new Be();
        int at = 12 + (16 * ordered.Length);
        foreach ((string tag, byte[] data) in ordered)
        {
            directory.Tag(tag).U32(0).U32(at + bodies.Length).U32(data.Length);
            bodies.Add(data).Zeros((4 - (data.Length % 4)) % 4);
        }

        return Be.Join(directory.ToArray(), bodies.ToArray());
    }

    public static byte[] Head(bool longLoca = true)
    {
        byte[] head = new byte[54];
        BinaryPrimitives.WriteUInt32BigEndian(head, 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(12), 0x5F0F3CF5);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(18), 1000);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(50), (ushort)(longLoca ? 1 : 0));
        return head;
    }

    public static byte[] Maxp(int glyphs, int instructions = 0, int stack = 64, int functions = 8)
        => new Be().U32(0x00010000).U16(glyphs).U16(65535).U16(32767).U16(65535).U16(32767).U16(2).U16(16).U16(64).U16(functions).U16(8).U16(stack)
            .U16(instructions).U16(65535).U16(16).ToArray();

    public static byte[] Hhea(int metrics) => new Be().U32(0x00010000).U16(800).U16(-200).Zeros(26).U16(metrics).ToArray();

    public static byte[] Hmtx(int glyphs)
    {
        var w = new Be();
        for (int i = 0; i < glyphs; i++)
        {
            w.U16(500).U16(0);
        }

        return w.ToArray();
    }

    /// <summary>An OpenType font with a CFF2 table of <paramref name="glyphs"/> glyphs.</summary>
    public static byte[] OpenTypeCff2(int glyphs, byte[] cff2)
        => Sfnt(0x4F54544F, ("head", Head()), ("maxp", new Be().U32(0x00005000).U16(glyphs).ToArray()), ("hhea", Hhea(glyphs)), ("hmtx", Hmtx(glyphs)), ("cmap", Cmap()), ("CFF2", cff2));

    /// <summary>A CFF font whose glyphs after the first are all named by one string.</summary>
    public static byte[] OpenTypeCff(int glyphs, byte[] name) => OpenTypeCff(glyphs, Index([name]), _ => 391);

    /// <summary>A CFF font with the String INDEX given, each glyph after the first named by the string id given for it.</summary>
    public static byte[] OpenTypeCff(int glyphs, byte[] strings, Func<int, int> sid)
    {
        byte[] head = new Be().U32(0x01000401).ToArray();
        byte[] names = Index(["f"u8.ToArray()]);
        byte[] subrs = Index([]);
        const int TopLength = 15;
        int topIndex = Index([new byte[TopLength]]).Length;
        int charsetAt = head.Length + names.Length + topIndex + strings.Length + subrs.Length;
        var charset = new Be().U8(0);
        for (int g = 1; g < glyphs; g++)
        {
            charset.U16(sid(g));
        }

        byte[] charStrings = Index([.. Enumerable.Repeat(new byte[] { 14 }, glyphs)]);
        byte[] top = new Be().Add(DictInt(charsetAt)).U8(15).Add(DictInt(charsetAt + charset.Length)).U8(17).U8(139).U8(139).U8(18).ToArray();
        byte[] cff = Be.Join(head, names, Index([top]), strings, subrs, charset.ToArray(), charStrings);
        return Sfnt(0x4F54544F, ("head", Head()), ("maxp", new Be().U32(0x00005000).U16(glyphs).ToArray()), ("hhea", Hhea(glyphs)), ("hmtx", Hmtx(glyphs)), ("cmap", Cmap()), ("CFF ", cff));
    }

    /// <summary>A format 12 cmap giving the characters from <paramref name="first"/> on the glyphs from 1 on.</summary>
    public static byte[] Cmap(int first = 'A', int count = 1)
        => new Be().U16(0).U16(1).U16(3).U16(10).U32(12).U16(12).U16(0).U32(28).U32(0).U32(1).U32(first).U32(first + count - 1).U32(1).ToArray();

    /// <summary>The tables of a TrueType font with these glyphs, glyph 1 on mapped from 'A' on.</summary>
    public static (string Tag, byte[] Data)[] TrueTypeTables(byte[][] glyphs, int instructions = 0)
    {
        var loca = new Be().U32(0);
        var glyf = new Be();
        foreach (byte[] glyph in glyphs)
        {
            glyf.Add(glyph).Zeros(glyph.Length % 2);
            loca.U32(glyf.Length);
        }

        return
        [
            ("head", Head()), ("maxp", Maxp(glyphs.Length, instructions)), ("hhea", Hhea(glyphs.Length)), ("hmtx", Hmtx(glyphs.Length)),
            ("cmap", Cmap(count: Math.Max(1, glyphs.Length - 1))), ("loca", loca.ToArray()), ("glyf", glyf.ToArray()),
        ];
    }

    public static byte[] TrueType(byte[][] glyphs, params (string Tag, byte[] Data)[] extra) => Sfnt([.. TrueTypeTables(glyphs), .. extra]);

    /// <summary>A triangle.</summary>
    public static byte[] Triangle(params byte[] program)
        => new Be().U16(1).U16(0).U16(0).U16(100).U16(100).U16(2).U16(program.Length).Add(program)
            .U8(1).U8(1).U8(1).U16(0).U16(100).U16(-50).U16(0).U16(0).U16(100).ToArray();

    /// <summary>A composite glyph placing each component at the origin.</summary>
    public static byte[] Composite(IReadOnlyList<int> components, int flags = 0)
    {
        var w = new Be().U16(-1).U16(0).U16(0).U16(100).U16(100);
        for (int i = 0; i < components.Count; i++)
        {
            w.U16(flags | 0x0002 | (i + 1 < components.Count ? 0x0020 : 0)).U16(components[i]).U8(0).U8(0);
        }

        return w.ToArray();
    }

    /// <summary>A CFF INDEX with 4-byte offsets; CFF2 counts take 4 bytes.</summary>
    public static byte[] Index(IReadOnlyList<byte[]> items, bool cff2 = false)
    {
        var w = new Be();
        _ = cff2 ? w.U32(items.Count) : w.U16(items.Count);
        if (items.Count == 0)
        {
            return w.ToArray();
        }

        w.U8(4).U32(1);
        int end = 1;
        foreach (byte[] item in items)
        {
            end += item.Length;
            w.U32(end);
        }

        foreach (byte[] item in items)
        {
            w.Add(item);
        }

        return w.ToArray();
    }

    /// <summary>A five-byte DICT integer, so that sizes do not depend on the value.</summary>
    public static byte[] DictInt(int value) => new Be().U8(29).U32(value).ToArray();

    /// <summary>
    /// A CFF2 table: the charstrings, the global subroutines and one Font DICT for each entry of <paramref name="fontDicts"/>,
    /// which names a Private DICT as (offset from the start of <paramref name="privates"/>, size).
    /// </summary>
    public static byte[] Cff2(
        byte[][] charStrings,
        byte[][]? globals = null,
        (int Offset, int Size)[]? fontDicts = null,
        byte[]? privates = null,
        byte[]? fdSelect = null,
        int? storeOffset = null)
    {
        fontDicts ??= [(0, 0)];
        privates ??= [];
        byte[] globalIndex = Index(globals ?? [], cff2: true);
        byte[] charStringIndex = Index(charStrings, cff2: true);

        // Top DICT: CharStrings, FDArray and, when given, FDSelect and vstore.
        int topLength = 6 + 7 + (fdSelect is null ? 0 : 7) + (storeOffset is null ? 0 : 6);
        int charStringsAt = 5 + topLength + globalIndex.Length;
        int privatesAt = charStringsAt + charStringIndex.Length;
        int fdArrayAt = privatesAt + privates.Length;
        byte[] fdArray = Index([.. fontDicts.Select(f => Be.Join(DictInt(f.Size), DictInt(privatesAt + f.Offset), [18]))], cff2: true);
        int fdSelectAt = fdArrayAt + fdArray.Length;

        var top = new Be().Add(DictInt(charStringsAt)).U8(17).Add(DictInt(fdArrayAt)).U8(12).U8(36);
        if (fdSelect is not null)
        {
            top.Add(DictInt(fdSelectAt)).U8(12).U8(37);
        }

        if (storeOffset is int store)
        {
            top.Add(DictInt(store)).U8(24);
        }

        return Be.Join(new Be().U8(2).U8(0).U8(5).U16(top.Length).ToArray(), top.ToArray(), globalIndex, charStringIndex, privates, fdArray, fdSelect ?? []);
    }

    /// <summary>A collection of <paramref name="faces"/> entries that all point at one table directory.</summary>
    public static byte[] Collection(int faces, params (string Tag, byte[] Data)[] tables)
    {
        var header = new Be().Tag("ttcf").U16(1).U16(0).U32(faces);
        int directoryAt = 12 + (4 * faces);
        for (int i = 0; i < faces; i++)
        {
            header.U32(directoryAt);
        }

        // Table offsets count from the start of the file.
        byte[] font = Sfnt(tables);
        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (int i = 0; i < count; i++)
        {
            Span<byte> offset = font.AsSpan(12 + (16 * i) + 8, 4);
            BinaryPrimitives.WriteUInt32BigEndian(offset, BinaryPrimitives.ReadUInt32BigEndian(offset) + (uint)directoryAt);
        }

        return Be.Join(header.ToArray(), font);
    }
}
