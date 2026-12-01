using Egami.Fonts.Shaping;
using Egami.Fonts.Subsetting;
using Egami.Fonts.Unicode;
using Egami.Fonts.Variations;

namespace Egami.Fonts.Tests;

/// <summary>
/// Tighter kerning in variable subsets (2.7.10b): a <see cref="SubsetOptions.KeepVariations"/> subset's PairPos format 2
/// subtables keep only the first classes their kept glyphs have, the subtables a font split for its offsets are written as one
/// where they fit, and GDEF's cut variation store has its rows regrouped, the device tables renumbered to them. The subset
/// still kerns as the full face at every position.
/// </summary>
public sealed class VariableSubsetKerningTests
{
    private const string Kerning = "The quick brown fox jumps over the lazy dog. AVATAR Wave Toyota, kerning: To Ta Yo LT VA AW 0123456789";

    public static TheoryData<string> Fonts() =>
    [
        "derived/NotoSans-VF-subset.ttf",
        "derived/NotoSerif-VF-subset.ttf",
        "derived/SourceSans3-VF-subset.otf",
        "derived/SourceSerif4-VF-subset.otf",
    ];

    [Theory]
    [MemberData(nameof(Fonts))]
    public void EveryFirstClassRowHasAKeptGlyph(string file)
    {
        Typeface face = TestFonts.Load(file);
        foreach (SubsetOptions options in (SubsetOptions[])[new() { KeepVariations = true }, new() { KeepVariations = true, ExtensionLookups = true }])
        {
            ReadOnlySpan<byte> gpos = Gpos(Subset(face, options));
            int checkedSubtables = 0;
            foreach (int t in PairPos2Subtables(gpos))
            {
                int class1Count = U16(gpos, t + 12);
                var rows = new bool[class1Count];
                foreach (int glyph in Coverage(gpos, t + U16(gpos, t + 2)))
                {
                    int klass = ClassOf(gpos, U16(gpos, t + 8) == 0 ? 0 : t + U16(gpos, t + 8), glyph);
                    rows[klass] = true;
                }

                Assert.True(rows.All(r => r), $"{file}: a PairPos subtable of {class1Count} first classes has a row no kept glyph reads");
                checkedSubtables++;
            }

            Assert.True(checkedSubtables > 0, $"{file}: no PairPos format 2 subtable");
        }
    }

    [Theory]
    [InlineData("derived/SourceSans3-VF-subset.otf")]
    [InlineData("derived/SourceSerif4-VF-subset.otf")]
    public void SplitPairSubtablesMergeAndKernAsTheFullFace(string file)
    {
        Typeface face = TestFonts.Load(file);
        Typeface merged = Subset(face, new SubsetOptions { KeepVariations = true }).ToTypeface();
        Typeface apart = Subset(face, new SubsetOptions { KeepVariations = true, ExtensionLookups = true }).ToTypeface();
        Assert.True(merged.TryGetTable(new FontTag("GPOS"), out ReadOnlyMemory<byte> mergedGpos));
        Assert.True(apart.TryGetTable(new FontTag("GPOS"), out ReadOnlyMemory<byte> apartGpos));
        int mergedCount = PairPos2Subtables(mergedGpos.Span).Count, apartCount = PairPos2Subtables(apartGpos.Span).Count;
        Assert.True(mergedCount < apartCount, $"{file}: {mergedCount} PairPos format 2 subtables, {apartCount} apart");

        const string letters = "AVTWYafjkovwxy.,";
        foreach (FontVariation[] position in Positions(face))
        {
            Typeface full = face.WithVariations(position), cut = merged.WithVariations(position);
            int kerned = 0;
            foreach (char a in letters)
            {
                foreach (char b in letters)
                {
                    float[] expected = Kern(full, a, b), actual = Kern(cut, a, b);
                    Assert.True(expected.SequenceEqual(actual), $"{file} '{a}{b}' at {string.Join(", ", position)}: {string.Join(",", actual)}, expected {string.Join(",", expected)}");
                    kerned += expected.Any(v => v != 0) ? 1 : 0;
                }
            }

            Assert.True(kerned > 10, $"{kerned} kerned pairs");
        }
    }

    [Fact]
    public void RegroupedStoreKeepsEveryRowsDeltas()
    {
        Typeface face = TestFonts.Load("derived/SourceSerif4-VF-subset.otf");
        Assert.True(face.TryGetTable(new FontTag("GDEF"), out ReadOnlyMemory<byte> gdef));
        int storeAt = (int)BinaryU32(gdef.Span, 14);
        var original = ItemVariationStore.Read(gdef, storeAt, 0);
        StoreCut plain = StoreCut.Read(gdef, storeAt, 0);
        StoreCut regrouped = GdefWriter.Store(gdef, 0)!;

        // Every row of every set, named twice by a table of variation indexes: once patched before the store is written, once after.
        var rows = new List<uint>();
        for (int s = 0; s < original.SetCount; s++)
        {
            int set = storeAt + (int)BinaryU32(gdef.Span, storeAt + 8 + (s * 4));
            for (int i = 0; i < U16(gdef.Span, set); i++)
            {
                rows.Add(((uint)s << 16) | (uint)i);
            }
        }

        byte[] before = new byte[rows.Count * 6], after = new byte[rows.Count * 6];
        var at = new List<int>();
        for (int r = 0; r < rows.Count; r++)
        {
            Assert.Equal(plain.Add(rows[r]), regrouped.Add(rows[r]));
            uint index = regrouped.Add(rows[r]);
            foreach (byte[] table in (byte[][])[before, after])
            {
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(r * 6), index);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan((r * 6) + 4), 0x8000);
            }

            at.Add(r * 6);
        }

        regrouped.Patch(before, at);
        byte[] plainStore = plain.Write(), store = regrouped.Write();
        regrouped.Patch(after, at);
        Assert.Equal(before, after);

        var written = ItemVariationStore.Read(store, 0, 0);
        Assert.True(store.Length < plainStore.Length, $"{store.Length} bytes regrouped, {plainStore.Length} as cut");
        Assert.True(written.SetCount < original.SetCount / 2, $"{written.SetCount} sets of {original.SetCount}");
        float[][] coords = [[-1f], [-0.5f], [0.3f], [0.7f], [1f], [0.123f]];
        foreach (float[] point in coords.Select(c => Enumerable.Repeat(c[0], face.VariationAxes.Count).ToArray()))
        {
            float[] scalars = original.ComputeScalars(point), now = written.ComputeScalars(point);
            for (int r = 0; r < rows.Count; r++)
            {
                uint index = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(after.AsSpan(r * 6));
                Assert.Equal(original.GetDelta(rows[r], scalars), written.GetDelta(index, now));
            }
        }
    }

    [Fact]
    public void RowsWithTheSameDeltasShareOne()
    {
        // One axis, two regions (the positive and the negative half); set 0 has rows 5, 5 and 300 in region 0, set 1 has rows
        // (5, 0) and (0, 7) in regions 0 and 1: three distinct rows.
        var w = new List<byte>();
        void U16(int value) => w.AddRange([(byte)(value >> 8), (byte)value]);
        void U32(int value)
        {
            U16(value >> 16);
            U16(value);
        }

        U16(1);
        U32(16);
        U16(2);
        U32(32);
        U32(46);
        U16(1);
        U16(2);
        foreach (int v in (int[])[0, 0x4000, 0x4000, 0xC000, 0xC000, 0])
        {
            U16(v);
        }

        U16(3);
        U16(1);
        U16(1);
        U16(0);
        foreach (int v in (int[])[5, 5, 300])
        {
            U16(v);
        }

        Assert.Equal(46, w.Count);
        U16(2);
        U16(0);
        U16(2);
        U16(0);
        U16(1);
        w.AddRange([5, 0, 0, 7]);
        // The store at offset 2, as a cut store is never at a table's start.
        byte[] store = [0, 0, .. w];

        StoreCut cut = StoreCut.Read(store, 2, 0, regroup: true);
        uint[] old = [0x00000, 0x00001, 0x00002, 0x10000, 0x10001];
        byte[] table = new byte[old.Length * 4];
        for (int i = 0; i < old.Length; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(i * 4), cut.Add(old[i]));
        }

        cut.Patch(table, [0, 4, 8, 12, 16]);
        var original = ItemVariationStore.Read(store, 2, 0);
        var written = ItemVariationStore.Read(cut.Write(), 0, 0);
        uint[] now = [.. Enumerable.Range(0, old.Length).Select(i => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(i * 4)))];
        Assert.Equal(now[0], now[1]);
        Assert.Equal(now[0], now[3]);
        Assert.Equal(3, now.Distinct().Count());
        foreach (float coord in (float[])[-1f, -0.4f, 0.5f, 1f])
        {
            float[] before = original.ComputeScalars([coord]), after = written.ComputeScalars([coord]);
            for (int i = 0; i < old.Length; i++)
            {
                Assert.Equal(original.GetDelta(old[i], before), written.GetDelta(now[i], after));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Fonts))]
    public void TheShortTextSubsetShapesAsTheFullFaceEverywhere(string file)
    {
        Typeface face = TestFonts.Load(file);
        FontSubset subset = Subset(face, new SubsetOptions { KeepVariations = true });
        Typeface written = subset.ToTypeface();
        foreach (FontVariation[] position in Positions(face))
        {
            GlyphBuffer full = Shape(face.WithVariations(position)), cut = Shape(written.WithVariations(position));
            ushort[] expected = [.. full.GlyphIds.ToArray().Select(g => subset.GlyphMap.TryGetValue(g, out ushort now) ? now : (ushort)0xFFFF)];
            Assert.Equal(expected, cut.GlyphIds.ToArray());
            Assert.Equal(full.Positions.ToArray(), cut.Positions.ToArray());
        }
    }

    private static FontSubset Subset(Typeface face, SubsetOptions options)
    {
        int[] characters = [.. Kerning.EnumerateRunes().Select(r => r.Value)];
        return FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, characters), options with { Characters = characters, LayoutClosure = true });
    }

    private static ReadOnlySpan<byte> Gpos(FontSubset subset)
    {
        Assert.True(subset.ToTypeface().TryGetTable(new FontTag("GPOS"), out ReadOnlyMemory<byte> gpos));
        return gpos.Span;
    }

    private static IEnumerable<FontVariation[]> Positions(Typeface face)
    {
        IReadOnlyList<VariationAxis> axes = face.VariationAxes;
        yield return [];
        foreach (VariationAxis axis in axes)
        {
            yield return [new FontVariation(axis.Tag, axis.Min)];
            yield return [new FontVariation(axis.Tag, axis.Max)];
        }

        yield return [.. axes.Select(a => new FontVariation(a.Tag, a.Min + ((a.Default - a.Min) * 0.37f)))];
        yield return [.. axes.Select(a => new FontVariation(a.Tag, a.Default + ((a.Max - a.Default) * 0.61f)))];
    }

    private static GlyphBuffer Shape(Typeface face)
    {
        GlyphBuffer buffer = new();
        TextShaper.ShapeRun(Kerning, 0, Kerning.Length, new Font(face, face.UnitsPerEm) { OpticalSizing = OpticalSizing.None }, new RunProperties(), buffer);
        return buffer;
    }

    private static float[] Kern(Typeface face, char a, char b)
    {
        var properties = new RunProperties { Script = Script.Latin, Direction = TextDirection.LeftToRight };
        GlyphPosition[] Run(string run)
        {
            GlyphBuffer buffer = new();
            TextShaper.ShapeRun(run, 0, run.Length, new Font(face, face.UnitsPerEm) { OpticalSizing = OpticalSizing.None }, properties, buffer);
            return buffer.Positions.ToArray();
        }

        GlyphPosition[] pair = Run($"{a}{b}"), first = Run($"{a}"), second = Run($"{b}");
        return [pair[0].XAdvance - first[0].XAdvance, pair[0].XOffset, pair[1].XAdvance - second[0].XAdvance, pair[1].XOffset];
    }

    // The PairPos format 2 subtables of every lookup, through extension subtables.
    private static List<int> PairPos2Subtables(ReadOnlySpan<byte> gpos)
    {
        var found = new List<int>();
        int list = U16(gpos, 8);
        for (int l = 0; l < U16(gpos, list); l++)
        {
            int lookup = list + U16(gpos, list + 2 + (l * 2));
            int type = U16(gpos, lookup);
            for (int s = 0; s < U16(gpos, lookup + 4); s++)
            {
                int t = lookup + U16(gpos, lookup + 6 + (s * 2));
                int subtableType = type;
                if (type == 9)
                {
                    subtableType = U16(gpos, t + 2);
                    t += (int)BinaryU32(gpos, t + 4);
                }

                if (subtableType == 2 && U16(gpos, t) == 2)
                {
                    found.Add(t);
                }
            }
        }

        return found;
    }

    private static List<int> Coverage(ReadOnlySpan<byte> d, int at)
    {
        var glyphs = new List<int>();
        int count = U16(d, at + 2);
        for (int i = 0; i < count; i++)
        {
            if (U16(d, at) == 1)
            {
                glyphs.Add(U16(d, at + 4 + (i * 2)));
            }
            else
            {
                int record = at + 4 + (i * 6);
                for (int g = U16(d, record); g <= U16(d, record + 2); g++)
                {
                    glyphs.Add(g);
                }
            }
        }

        return glyphs;
    }

    private static int ClassOf(ReadOnlySpan<byte> d, int at, int glyph)
    {
        if (at == 0)
        {
            return 0;
        }

        if (U16(d, at) == 1)
        {
            int start = U16(d, at + 2), count = U16(d, at + 4);
            return glyph >= start && glyph < start + count ? U16(d, at + 6 + ((glyph - start) * 2)) : 0;
        }

        for (int i = 0; i < U16(d, at + 2); i++)
        {
            int record = at + 4 + (i * 6);
            if (glyph >= U16(d, record) && glyph <= U16(d, record + 2))
            {
                return U16(d, record + 4);
            }
        }

        return 0;
    }

    private static int U16(ReadOnlySpan<byte> d, int at) => (d[at] << 8) | d[at + 1];

    private static uint BinaryU32(ReadOnlySpan<byte> d, int at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(d[at..]);
}
