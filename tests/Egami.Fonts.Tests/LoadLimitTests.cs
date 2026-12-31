using System.Buffers.Binary;

using static Egami.Fonts.Tests.SubsetTestFonts;

namespace Egami.Fonts.Tests;

/// <summary>Loading every face of a file, and reading glyph names, stay in proportion to the file.</summary>
public sealed class LoadLimitTests
{
    [Fact]
    public void FacesOfAResourceForkThatShareDataReadItOnce()
    {
        // 10,000 empty table records after the tables of a one-triangle font, and 64 'sfnt' references to it.
        byte[] fork = SharedFork(64, ManyRecords(10_000));
        IReadOnlyList<Typeface>? faces = null;

        long allocated = Allocated(() => faces = FontLoader.LoadAll(fork));

        Assert.Equal(64, faces!.Count);
        Assert.All(faces, f => Assert.Equal(FontFileKind.ResourceFork, f.Container));
        Assert.Equal(2, faces[63].GlyphCount);
        Assert.InRange(allocated, 0, 8 << 20);
    }

    [Theory]
    [InlineData(2049, 0)]
    [InlineData(20, 60_000)]
    public void AResourceForkOfTooManyFacesOrTablesIsNotLoadedAtOnce(int references, int records)
    {
        byte[] fork = SharedFork(references, ManyRecords(records));

        Assert.Throws<UnsupportedFormatException>(() => FontLoader.LoadAll(fork));
        Assert.Equal(2, Typeface.FromMemory(fork, references - 1).GlyphCount);
    }

    // A one-triangle font whose directory also lists this many empty tables.
    private static byte[] ManyRecords(int records) => MadeFonts.Sfnt(
        [.. MadeFonts.TrueTypeTables([[], MadeFonts.Triangle()]), .. Enumerable.Range(0, records).Select(_ => ("zzzz", Array.Empty<byte>()))]);

    [Fact]
    public void FacesOfACollectionThatShareLocaDecodeItOnce()
    {
        byte[] collection = MadeFonts.Collection(
            200, ("head", MadeFonts.Head(longLoca: false)), ("maxp", MadeFonts.Maxp(65535)), ("loca", new byte[131072]), ("glyf", new byte[4]));
        IReadOnlyList<Typeface>? faces = null;

        long allocated = Allocated(() => faces = FontLoader.LoadAll(collection));

        Assert.Equal(200, faces!.Count);
        Assert.Equal(65535, faces[199].GlyphCount);
        Assert.InRange(allocated, 0, 8 << 20);
    }

    [Fact]
    public void ACollectionWhoseLocaTablesOverlapIsNotLoadedAtOnce()
    {
        // Each face has its own loca, two bytes on from the one before, over one run of zeros.
        byte[] collection = Faces(200, new byte[131072 + 400], (face, at) => ("loca", at + (2 * face), 131072),
            ("head", MadeFonts.Head(longLoca: false)), ("maxp", MadeFonts.Maxp(65535)), ("glyf", new byte[4]));

        Assert.Throws<UnsupportedFormatException>(() => FontLoader.LoadAll(collection));
        Assert.Equal(65535, Typeface.FromMemory(collection, 199).GlyphCount);
    }

    [Fact]
    public void ACollectionWhoseCffTablesOverlapIsNotLoadedAtOnce()
    {
        // Each face's CFF table starts at the same byte and is one byte longer than the one before.
        Assert.True(Typeface.FromMemory(MadeFonts.OpenTypeCff(60000, "a"u8.ToArray())).TryGetTable(new FontTag("CFF "), out ReadOnlyMemory<byte> table));
        byte[] shared = new byte[table.Length + 100];
        table.Span.CopyTo(shared);
        byte[] collection = Faces(100, shared, (face, at) => ("CFF ", at, table.Length + face), 0x4F54544F,
            ("head", MadeFonts.Head()), ("maxp", new Be().U32(0x00005000).U16(60000).ToArray()));

        Assert.Throws<UnsupportedFormatException>(() => FontLoader.LoadAll(collection));
        Assert.Equal(60000, Typeface.FromMemory(collection, 99).GlyphCount);
    }

    [Fact]
    public void OverlappingCffStringsGiveNoMoreNameTextThanTheStringIndexHolds()
    {
        Typeface face = Typeface.FromMemory(OverlappingNames());
        string? first = null, third = null;

        long allocated = Allocated(() =>
        {
            first = face.GetGlyphName(1);
            third = face.GetGlyphName(3);
        });

        Assert.Equal(100_000, first!.Length);
        Assert.Null(third);
        Assert.InRange(allocated, 0, 4 << 20);
    }

    [Fact]
    public void ASubsetCopiesNoMoreOfTheCffStringsThanTheStringIndexHolds()
    {
        Typeface face = Typeface.FromMemory(OverlappingNames());

        // The odd glyphs' strings are readable; each covers the same 100,000 bytes.
        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(face, [.. Enumerable.Range(0, 200).Select(i => (ushort)((2 * i) + 1))]));
    }

    // A CFF font of 400 glyphs whose String INDEX offsets go back and forth between 1 and 100,001, so that every other one of its
    // 399 strings is the same 100,000 bytes.
    private static byte[] OverlappingNames()
    {
        var strings = new Be().U16(399).U8(4);
        for (int i = 0; i <= 399; i++)
        {
            strings.U32(i % 2 == 0 ? 1 : 100_001);
        }

        strings.Add(Enumerable.Repeat((byte)'n', 100_000).ToArray());
        return MadeFonts.OpenTypeCff(400, strings.ToArray(), g => 390 + g);
    }

    // A collection of faces with their own directories, over the tables given and one more that lies in shared bytes.
    private static byte[] Faces(int faces, byte[] shared, Func<int, int, (string Tag, int Offset, int Length)> own, params (string Tag, byte[] Data)[] tables)
        => Faces(faces, shared, own, 0x00010000, tables);

    private static byte[] Faces(int faces, byte[] shared, Func<int, int, (string Tag, int Offset, int Length)> own, uint version, params (string Tag, byte[] Data)[] tables)
    {
        int directoryLength = 12 + (16 * (tables.Length + 1));
        int bodiesAt = 12 + (4 * faces) + (directoryLength * faces);
        int sharedAt = bodiesAt + tables.Sum(t => t.Data.Length);
        var w = new Be().Tag("ttcf").U16(1).U16(0).U32(faces);
        for (int i = 0; i < faces; i++)
        {
            w.U32(12 + (4 * faces) + (directoryLength * i));
        }

        for (int i = 0; i < faces; i++)
        {
            w.U32(version).U16(tables.Length + 1).U16(0).U16(0).U16(0);
            int at = bodiesAt;
            foreach ((string tag, byte[] data) in tables)
            {
                w.Tag(tag).U32(0).U32(at).U32(data.Length);
                at += data.Length;
            }

            (string name, int offset, int length) = own(i, sharedAt);
            w.Tag(name).U32(0).U32(offset).U32(length);
        }

        foreach ((_, byte[] data) in tables)
        {
            w.Add(data);
        }

        return w.Add(shared).ToArray();
    }

    // A resource fork whose 'sfnt' references all give the same data.
    private static byte[] SharedFork(int references, byte[] sfnt)
    {
        byte[] fork = MacFontTests.Fork([.. Enumerable.Range(0, references).Select(i => (0x73666E74u, (short)(128 + i), i == 0 ? sfnt : Array.Empty<byte>()))]);
        int map = BinaryPrimitives.ReadInt32BigEndian(fork.AsSpan(4));
        for (int i = 0; i < references; i++)
        {
            fork.AsSpan(map + 38 + (12 * i) + 5, 3).Clear();
        }

        return fork;
    }
}
