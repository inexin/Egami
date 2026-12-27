using static Egami.Fonts.Tests.SubsetTestFonts;

namespace Egami.Fonts.Tests;

/// <summary>Layout tables as subsets and pinned axes write them.</summary>
public class SubsetLayoutOutputTests
{
    [Fact]
    public void AFoldedRecordKeepsTheLookupsAnEarlierRecordRestores()
    {
        // "liga" substitutes "A"; on a wide width "calt" changes, and on a heavy weight "liga" does.
        byte[][] lookups = [Single(1, 2), Single(1, 3), Single(5, 6), Single(5, 7)];
        byte[] widthSet = Join(U16(1), U32(6), U16(1), U16(1), U16(0x2000), U16(0x4000));
        byte[] weightSet = Join(U16(1), U32(6), U16(1), U16(0), U16(0x2000), U16(0x4000));
        static byte[] Substitution(int feature, int lookup) => Join(U16(1), U16(0), U16(1), U16(feature), U32(12), U16(0), U16(1), U16(lookup));
        byte[] width = Substitution(1, 3), weight = Substitution(0, 1);
        byte[] variations = Join(
            U16(1), U16(0), U32(2),
            U32(24), U32(24 + widthSet.Length), U32(24 + widthSet.Length + width.Length), U32(24 + widthSet.Length + width.Length + weightSet.Length),
            widthSet, width, weightSet, weight);
        Dictionary<string, byte[]> tables = Boxes(8);
        tables["fvar"] = Fvar(2);
        tables["gvar"] = EmptyGvar(2, 8);
        tables["GSUB"] = Gsub([("liga", [0]), ("calt", [2])], lookups, variations);
        Typeface face = Load(tables);

        FontSubset subset = FontSubsetter.Subset(face, Glyphs(8), new SubsetOptions { KeepVariations = true, LayoutClosure = true, Variations = [FontVariation.Weight(900)] });
        FontVariation[] wide = [new FontVariation(FontVariation.WidthAxis, 200)];
        ushort full = new Font(face.WithVariations([FontVariation.Weight(900), .. wide]), 12).Shape("A").Glyphs[0];
        Assert.Equal(2, full);
        Assert.Equal(subset.GlyphMap[full], new Font(subset.ToTypeface().WithVariations(wide), 12).Shape("A").Glyphs[0]);
    }

    [Fact]
    public void APinnedDeviceWithoutItsValueStillMovesTheValue()
    {
        // A single adjustment of "A" with only an x advance device, which moves it -50 at the widest width.
        byte[] adjustment = Join(U16(1), U16(8), U16(0x0040), U16(14), U16(1), U16(1), U16(1), U16(0), U16(0), U16(0x8000));
        byte[] store = Store(2, [[0, 0, 0, 0, 0x4000, 0x4000]], ([0], 1, [unchecked((byte)-50)]));
        Dictionary<string, byte[]> tables = Boxes(2);
        tables["fvar"] = Fvar(2);
        tables["gvar"] = EmptyGvar(2, 2);
        tables["GDEF"] = Join(U16(1), U16(3), U16(0), U16(0), U16(0), U16(0), U16(0), U32(18), store);
        tables["GPOS"] = Gpos(1, [adjustment]);
        Typeface face = Load(tables);
        FontVariation[] wide = [new FontVariation(FontVariation.WidthAxis, 200)];
        Assert.Equal(450, new Font(face.WithVariations(wide), 1000).Shape("A").Advance);

        FontSubset subset = FontSubsetter.Subset(face, Glyphs(2), new SubsetOptions { KeepVariations = true, LayoutClosure = true, Variations = wide });
        Assert.Equal(450, new Font(subset.ToTypeface(), 1000).Shape("A").Advance);
    }

    // A lookup of one single substitution of a glyph by another.
    private static byte[] Single(int glyph, int by) =>
        Join(U16(1), U16(0), U16(1), U16(8), U16(1), U16(6), U16(by - glyph), U16(1), U16(1), U16(glyph));

    private static byte[] LookupList(byte[][] lookups)
    {
        int at = 2 + (2 * lookups.Length);
        var offsets = new List<byte[]>();
        foreach (byte[] lookup in lookups)
        {
            offsets.Add(U16(at));
            at += lookup.Length;
        }

        return Join(U16(lookups.Length), Join([.. offsets]), Join(lookups));
    }

    // A GSUB whose default language system has the features, with a FeatureVariations table.
    private static byte[] Gsub((string Tag, int[] Lookups)[] features, byte[][] lookups, byte[] variations)
    {
        byte[] scripts = Join(U16(1), Tag("DFLT"), U16(8), U16(4), U16(0), U16(0), U16(0xFFFF), U16(features.Length), Join([.. Enumerable.Range(0, features.Length).Select(U16)]));
        var records = new List<byte[]>();
        var tables = new List<byte[]>();
        int at = 2 + (6 * features.Length);
        foreach ((string tag, int[] indexes) in features)
        {
            records.Add(Join(Tag(tag), U16(at)));
            byte[] table = Join(U16(0), U16(indexes.Length), Join([.. indexes.Select(U16)]));
            tables.Add(table);
            at += table.Length;
        }

        byte[] list = Join(U16(features.Length), Join([.. records]), Join([.. tables]));
        byte[] lookupList = LookupList(lookups);
        return Join(
            U16(1), U16(1), U16(14), U16(14 + scripts.Length), U16(14 + scripts.Length + list.Length), U32(14 + scripts.Length + list.Length + lookupList.Length),
            scripts, list, lookupList, variations);
    }
}
