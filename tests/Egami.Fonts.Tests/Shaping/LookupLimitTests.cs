using System.Diagnostics;

using Egami.Fonts.Shaping;

namespace Egami.Fonts.Tests.Shaping;

/// <summary>Lookups that share tables, list long coverages or link glyphs in a ring.</summary>
public class LookupLimitTests
{
    [Fact]
    public void LookupsThatShareATableAreReadOnce()
    {
        byte[] lookup = Lookup(1, Coverage(1), single: true);
        var table = new LayoutTable(Gsub(200, _ => 0, lookup), false);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            Assert.True(table.GetLookup(i)!.Covers(0xFFFF));
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1 << 20);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void SubtablesThatShareACoverageReadItOnce()
    {
        byte[] lookup = Lookup(40, Coverage(1000), single: true);
        var table = new LayoutTable(Gsub(1, _ => 0, lookup), false);

        var watch = Stopwatch.StartNew();
        Assert.True(table.GetLookup(0)!.Covers(100));

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 1);
    }

    [Fact]
    public void TheClosureListsNoMoreOfACoverageThanTheSubtableHasEntries()
    {
        // A multiple substitution with no sequences, over every glyph.
        byte[] lookup = Lookup(200, Coverage(1), single: false);
        var table = new LayoutTable(Gsub(1, _ => 0, lookup), false);
        var glyphs = new GlyphBitSet(100);
        glyphs.Add(1);
        table.GetLookup(0);

        long before = GC.GetAllocatedBytesForCurrentThread();
        GsubClosure.Close(table, new HashSet<uint> { 0x63636D70 }, glyphs);

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4 << 20);
        Assert.Equal(1, glyphs.Count);
    }

    [Fact]
    public void ACursiveChainThatReturnsToItselfIsFollowedOnce()
    {
        var pos = new GlyphPos[3];
        for (int i = 0; i < pos.Length; i++)
        {
            pos[i] = new GlyphPos { AttachChain = (short)(i == 0 ? 2 : -1), AttachType = LayoutApplier.AttachTypeCursive, YOffset = 1 };
        }

        int offset = 0;
        var thread = new Thread(() => offset = LayoutApplier.ResolveCrossOffset(pos, 3, 2, LayoutDirection.LeftToRight))
        {
            IsBackground = true,
        };
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(3)));
        Assert.Equal(4, offset);
    }

    // A coverage table of format 2 whose ranges each list every glyph.
    private static byte[] Coverage(int ranges)
    {
        var coverage = new Be().U16(2).U16(ranges);
        for (int i = 0; i < ranges; i++)
        {
            coverage.U16(0).U16(0xFFFF).U16(0);
        }

        return coverage.ToArray();
    }

    // A lookup whose subtable offsets all point at one subtable: a single substitution by delta, or a multiple substitution.
    private static byte[] Lookup(int subtables, byte[] coverage, bool single)
    {
        var lookup = new Be().U16(single ? 1 : 2).U16(0).U16(subtables);
        for (int i = 0; i < subtables; i++)
        {
            lookup.U16(6 + (2 * subtables));
        }

        return lookup.U16(1).U16(6).U16(0).Add(coverage).ToArray();
    }

    // A GSUB table with one 'ccmp' feature over lookups that all point at one lookup table.
    private static byte[] Gsub(int lookups, Func<int, int> at, byte[] lookup)
    {
        var scripts = new Be().U16(1).Tag("DFLT").U16(8).U16(4).U16(0).U16(0).U16(0xFFFF).U16(1).U16(0);
        var features = new Be().U16(1).Tag("ccmp").U16(8).U16(0).U16(lookups);
        for (int i = 0; i < lookups; i++)
        {
            features.U16(i);
        }

        var list = new Be().U16(lookups);
        for (int i = 0; i < lookups; i++)
        {
            list.U16(2 + (2 * lookups) + at(i));
        }

        int featureAt = 10 + scripts.Length;
        var header = new Be().U32(0x00010000).U16(10).U16(featureAt).U16(featureAt + features.Length);
        return Be.Join(header.ToArray(), scripts.ToArray(), features.ToArray(), list.ToArray(), lookup);
    }
}
