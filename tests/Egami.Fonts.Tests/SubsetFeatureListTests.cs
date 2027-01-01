using System.Buffers.Binary;
using System.Runtime.CompilerServices;

using Egami.Fonts.Subsetting;

using static Egami.Fonts.Tests.SubsetTestFonts;

namespace Egami.Fonts.Tests;

/// <summary>Layout tables with very long feature lists.</summary>
public class SubsetFeatureListTests
{
    private const uint Ss01 = 0x73733031, Other = 0x7A7A7A7A;

    [Fact]
    public void FeaturesWithParametersAreNotComparedWithEachOther()
    {
        // 8,000 features of one tag naming one table that has parameters: none merges with another.
        const int Count = 8000;
        byte[] shared = Join(U16(6), U16(1), U16(0), U16(0), U16(256));
        var compared = new StrongBox<long>();
        byte[] written = Write(Gsub(1, [.. Enumerable.Repeat(0, Count)], [shared]), compared);
        Assert.Equal(Count, FeatureCount(written));
        Assert.InRange(compared.Value, 0, Count);
    }

    [Fact]
    public void ManyDifferentFeaturesOfOneTagMergeInBoundedSteps()
    {
        // 5,000 features of one tag over 3,000 different pairs of lookups: the last 2,000 repeat the first ones.
        const int Count = 5000, Different = 3000, Lookups = 64;
        byte[][] tables = [.. Enumerable.Range(0, Different).Select(i => Join(U16(0), U16(2), U16(i / Lookups), U16(i % Lookups)))];
        var compared = new StrongBox<long>();
        byte[] written = Write(Gsub(Lookups, [.. Enumerable.Range(0, Count).Select(i => i % Different)], tables), compared);
        Assert.Equal(Different, FeatureCount(written));
        Assert.InRange(compared.Value, 0, 1 << 21);
    }

    [Fact]
    public void TheStepsCountTheLookupsOfBothFeaturesCompared()
    {
        // The second feature names 5,000 lookups that the font does not have before the one it does.
        const int Missing = 5000;
        byte[] first = Join(U16(0), U16(1), U16(0));
        byte[] second = Join(U16(0), U16(Missing + 1), Repeat(Missing, U16(100)), U16(1));
        var compared = new StrongBox<long>();
        Write(Gsub(2, [0, 1], [first, second]), compared);
        Assert.InRange(compared.Value, Missing, 2 * Missing);
    }

    private static int FeatureCount(byte[] table) => BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(6))));

    private static byte[] Write(byte[] gsub, StrongBox<long> compared)
    {
        var glyphs = new GlyphRemap(Enumerable.Range(0, 4).ToDictionary(g => (ushort)g, g => (ushort)g));
        return LayoutTableWriter.Write(gsub, false, glyphs, new HashSet<uint> { Ss01 }, compared: compared)!;
    }

    // A GSUB of single substitutions whose default language system lists an ss01 feature for each entry of which, naming that
    // one of the feature tables, and one more feature of another tag, so that the tag filter applies.
    private static byte[] Gsub(int lookups, int[] which, byte[][] tables)
    {
        // Lookup type 1 with one subtable: format 1, delta 1, over a coverage of glyph 1.
        byte[] lookup = Join(U16(1), U16(0), U16(1), U16(8), U16(1), U16(6), U16(1), U16(1), U16(1), U16(1));
        byte[] lookupList = Join(U16(lookups), Join([.. Enumerable.Range(0, lookups).Select(i => U16(2 + (2 * lookups) + (i * lookup.Length)))]), Repeat(lookups, lookup));
        int count = which.Length + 1;
        byte[] scripts = Join(U16(1), U32(0x44464C54), U16(8), U16(4), U16(0), U16(0), U16(0xFFFF), U16(count), Join([.. Enumerable.Range(0, count).Select(U16)]));
        var at = new int[tables.Length];
        int offset = 2 + (6 * count);
        for (int i = 0; i < tables.Length; i++)
        {
            at[i] = offset;
            offset += tables[i].Length;
        }

        byte[] features = Join(
            U16(count), Join([.. which.Select(w => Join(U32(Ss01), U16(at[w])))]), U32(Other), U16(at[0]), Join(tables));
        int scriptsAt = 10, featuresAt = scriptsAt + scripts.Length, lookupsAt = featuresAt + features.Length;
        return Join(U32(0x00010000), U16(scriptsAt), U16(featuresAt), U16(lookupsAt), scripts, features, lookupList);
    }
}
