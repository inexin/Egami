using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;

namespace Egami.Fonts.Tests;

/// <summary>
/// A variable face's static subset writes the PairPos format 2 subtables of a lookup as one where their first glyphs don't
/// overlap (2.7.10): the kerning is that of the subtables written apart (as extension lookups, which are never merged).
/// </summary>
public class PairPosMergeTests
{
    [Theory]
    [InlineData("derived/SourceSerif4-VF-subset.otf", 800f)]
    [InlineData("derived/SourceSans3-VF-subset.otf", 300f)]
    public void MergedPairsKernAsTheInstance(string file, float weight)
    {
        Typeface face = TestFonts.Load(file).WithVariations(FontVariation.Weight(weight));
        const string text = "AVTWYafjkovwxy.,";
        int[] characters = [.. text.Select(c => (int)c)];
        FontSubset subset = FontSubsetter.Subset(face, characters.Select(c => face.GetGlyph(c)), new SubsetOptions { Characters = characters, LayoutClosure = true });
        Typeface written = subset.ToTypeface();
        Typeface apart = FontSubsetter.Subset(face, characters.Select(c => face.GetGlyph(c)), new SubsetOptions { Characters = characters, LayoutClosure = true, ExtensionLookups = true }).ToTypeface();
        Assert.True(written.TryGetTable(new FontTag("GPOS"), out ReadOnlyMemory<byte> gpos));
        var properties = new RunProperties { Script = Script.Latin, Direction = TextDirection.LeftToRight };
        GlyphPosition[] Shape(Typeface typeface, string run)
        {
            GlyphBuffer buffer = new();
            TextShaper.ShapeRun(run, 0, run.Length, new Font(typeface, typeface.UnitsPerEm), properties, buffer);
            return buffer.Positions.ToArray();
        }

        float[] Kern(Typeface typeface, char a, char b)
        {
            GlyphPosition[] pair = Shape(typeface, $"{a}{b}"), first = Shape(typeface, $"{a}"), second = Shape(typeface, $"{b}");
            return [pair[0].XAdvance - first[0].XAdvance, pair[0].XOffset, pair[1].XAdvance - second[0].XAdvance, pair[1].XOffset];
        }

        int kerned = 0;
        foreach (char a in text)
        {
            foreach (char b in text)
            {
                float[] expected = Kern(apart, a, b), actual = Kern(written, a, b);
                Assert.True(expected.SequenceEqual(actual), $"{file} '{a}{b}': {string.Join(",", actual)}, expected {string.Join(",", expected)}");
                kerned += expected.Any(v => v != 0) ? 1 : 0;
            }
        }

        Assert.True(kerned > 10, $"{kerned} kerned pairs");
        Assert.True(LookupSubtables(gpos.Span, 0) <= 2, $"{LookupSubtables(gpos.Span, 0)} subtables");
    }

    [Fact]
    public void MergedPairsReadEachSubtablesOwnClasses()
    {
        // Two PairPos format 2 subtables keep the same second classes numbered apart: o in class 1 in both, v in class 3 of the
        // first (class 2 is x's, not kept) and class 2 of the second. Merged, each row must be read at its own class numbers.
        byte[] data = TestFonts.Bytes("derived/SourceSans3-VF-subset.otf");
        Typeface plain = Typeface.FromMemory(data);
        int a = plain.GetGlyph('A'), t = plain.GetGlyph('T'), o = plain.GetGlyph('o'), v = plain.GetGlyph('v'), x = plain.GetGlyph('x');
        byte[] gpos = Gpos(
            PairPos2(a, [(o, 1), (v, 3), (x, 2)], [0, -10, -99, -30]),
            PairPos2(t, [(o, 1), (v, 2)], [0, -50, -70]));
        Typeface face = Typeface.FromMemory(WithTable(data, "GPOS", gpos)).WithVariations(FontVariation.Weight(300));
        const string text = "ATov";
        int[] characters = [.. text.Select(c => (int)c)];
        FontSubset subset = FontSubsetter.Subset(face, characters.Select(c => face.GetGlyph(c)), new SubsetOptions { Characters = characters, LayoutClosure = true });
        Typeface written = subset.ToTypeface();
        Assert.True(written.TryGetTable(new FontTag("GPOS"), out ReadOnlyMemory<byte> table));
        Assert.Equal(1, LookupSubtables(table.Span, 0));
        var properties = new RunProperties { Script = Script.Latin, Direction = TextDirection.LeftToRight };
        float Kern(string pair)
        {
            GlyphBuffer both = new(), one = new();
            var font = new Font(written, written.UnitsPerEm);
            TextShaper.ShapeRun(pair, 0, 2, font, properties, both);
            TextShaper.ShapeRun(pair, 0, 1, font, properties, one);
            return both.Positions[0].XAdvance - one.Positions[0].XAdvance;
        }

        Assert.Equal([-10f, -30f, -50f, -70f], new[] { Kern("Ao"), Kern("Av"), Kern("To"), Kern("Tv") });
    }

    // A GPOS table with one kern lookup of the given subtables.
    private static byte[] Gpos(params byte[][] subtables)
    {
        var w = new List<byte>();
        void U16(int value) => w.AddRange([(byte)(value >> 8), (byte)value]);
        U16(1);
        U16(0);
        U16(10); // ScriptList
        U16(30); // FeatureList
        U16(44); // LookupList
        // ScriptList at 10: DFLT, its Script at 8, whose default LangSys at 4 has feature 0.
        U16(1);
        w.AddRange("DFLT"u8.ToArray());
        U16(8);
        U16(4);
        U16(0);
        U16(0);
        U16(0xFFFF);
        U16(1);
        U16(0);
        // FeatureList at 30: kern, its Feature at 8 with lookup 0.
        U16(1);
        w.AddRange("kern"u8.ToArray());
        U16(8);
        U16(0);
        U16(1);
        U16(0);
        // LookupList at 44: one lookup at 4, PairPos, its subtables after it.
        U16(1);
        U16(4);
        int lookup = 6 + (2 * subtables.Length);
        U16(2);
        U16(0);
        U16(subtables.Length);
        foreach (byte[] subtable in subtables)
        {
            U16(lookup);
            lookup += subtable.Length;
        }

        foreach (byte[] subtable in subtables)
        {
            w.AddRange(subtable);
        }

        return [.. w];
    }

    // A PairPos format 2 subtable for one first glyph, x advances only, with one row over the second classes.
    private static byte[] PairPos2(int first, (int Glyph, int Class)[] classes, int[] row)
    {
        var w = new List<byte>();
        void U16(int value) => w.AddRange([(byte)(value >> 8), (byte)value]);
        (int Glyph, int Class)[] sorted = [.. classes.OrderBy(c => c.Glyph)];
        int matrix = 16 + (2 * row.Length);
        U16(2);
        U16(matrix); // Coverage
        U16(4); // XAdvance
        U16(0);
        U16(matrix + 6); // ClassDef1: no ranges, every first glyph in class 0
        U16(matrix + 10); // ClassDef2
        U16(1);
        U16(row.Length);
        foreach (int value in row)
        {
            U16(value & 0xFFFF);
        }

        U16(1);
        U16(1);
        U16(first);
        U16(2);
        U16(0);
        U16(2);
        U16(sorted.Length);
        foreach ((int glyph, int klass) in sorted)
        {
            U16(glyph);
            U16(glyph);
            U16(klass);
        }

        return [.. w];
    }

    // Replaces one table of an sfnt, appending the new bytes at the end.
    private static byte[] WithTable(byte[] font, string tag, byte[] table)
    {
        int count = (font[4] << 8) | font[5];
        int start = font.Length + ((4 - (font.Length % 4)) % 4);
        byte[] result = [.. font, .. new byte[start - font.Length], .. table];
        for (int i = 0; i < count; i++)
        {
            int record = 12 + (16 * i);
            if (System.Text.Encoding.ASCII.GetString(font, record, 4) == tag)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(record + 8), start);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(record + 12), table.Length);
                return result;
            }
        }

        throw new InvalidOperationException($"The font has no {tag} table.");
    }

    private static int LookupSubtables(ReadOnlySpan<byte> gpos, int lookup)
    {
        static int U16(ReadOnlySpan<byte> d, int at) => (d[at] << 8) | d[at + 1];
        int list = U16(gpos, 8);
        int at = list + U16(gpos, list + 2 + (lookup * 2));
        return U16(gpos, at + 4);
    }
}
