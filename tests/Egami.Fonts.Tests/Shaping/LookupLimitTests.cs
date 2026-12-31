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

    [Fact]
    public void TheClosureCountsEveryContextualRuleAgainstItsWorkLimit()
    {
        // Lookup 3 reads 100 subtables of 4,000 rules each time it is called.
        const int Subtables = 100, Rules = 4000;
        var subtable = new Be().U16(2).U16(10).U16(20).U16(1).U16(24)
            .U16(2).U16(1).U16(0).U16(0xFFFF).U16(0)
            .U16(2).U16(0)
            .U16(Rules);
        for (int i = 0; i < Rules; i++)
        {
            subtable.U16(2 + (2 * Rules));
        }

        subtable.U16(1).U16(0);

        Assert.False(ClosureOutlasts(SharedSubtables(5, Subtables, subtable.ToArray()), 400));
    }

    [Fact]
    public void TheClosureCountsWhatAWideRangeReads()
    {
        // A reverse chaining substitution whose backtrack coverage is 12,000 ranges over most of the glyph ids.
        const int Ranges = 12000;
        var subtable = new Be().U16(1).U16(12).U16(1).U16(18).U16(0).U16(0).U16(1).U16(1).U16(1).U16(2).U16(Ranges);
        for (int i = 0; i < Ranges; i++)
        {
            subtable.U16(1000).U16(65000).U16(0);
        }

        Assert.False(ClosureOutlasts(SharedSubtables(8, 1, subtable.ToArray()), 0xFFFF));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ANarrowRangeIsReadNoFurtherThanItReaches()
    {
        const int Ranges = 40000;
        var subtable = new Be().U16(1).U16(12).U16(1).U16(18).U16(0).U16(0).U16(1).U16(1).U16(1).U16(2).U16(Ranges);
        for (int i = 0; i < Ranges; i++)
        {
            subtable.U16(1000).U16(1001).U16(0);
        }

        var watch = Stopwatch.StartNew();
        Assert.True(ClosureOutlasts(SharedSubtables(8, 1, subtable.ToArray()), 0xFFFF));

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 2);
    }

    [Fact]
    public void TheClosureCountsAWalkOverTheActiveGlyphs()
    {
        // 12,000 single substitutions, each with more entries than there are active glyphs, so the glyph set is walked.
        byte[] subtable = new Be().U16(2).U16(6).U16(1000).U16(1).U16(1).U16(60000).ToArray();

        Assert.False(ClosureOutlasts(SharedSubtables(1, 12000, subtable), 0xFFFF));
    }

    [Fact]
    public void TheClosureCountsWhatLookingForClassZeroReads()
    {
        // A class-based context whose rule asks for class 0, against 2,000 ranges that each send the search on to a glyph far up.
        const int Ranges = 2000, RuleSet = 26 + (6 * Ranges);
        var subtable = new Be().U16(2).U16(12).U16(22).U16(2).U16(0).U16(RuleSet)
            .U16(2).U16(1).U16(100).U16(299).U16(0)
            .U16(2).U16(Ranges);
        for (int i = 0; i < Ranges; i++)
        {
            subtable.U16(0).U16(300).U16(1);
        }

        subtable.U16(1).U16(4).U16(2).U16(0).U16(0);

        Assert.False(ClosureOutlasts(SharedSubtables(5, 10, subtable.ToArray()), 0xFFFF, 65000));
    }

    [Fact]
    public void TheClosureTakesARulesLaterPositionsAsOne()
    {
        // A rule of 60,000 positions whose first calls a lookup that may change the glyph count.
        const int Inputs = 60000;
        var context = new Be().U16(1).U16(8).U16(1).U16(14).U16(1).U16(1).U16(1).U16(1).U16(4).U16(Inputs).U16(1);
        for (int i = 1; i < Inputs; i++)
        {
            context.U16(1);
        }

        context.U16(0).U16(0);
        byte[] multiple = OneSubtable(2, new Be().U16(1).U16(6).U16(0).U16(1).U16(1).U16(1).ToArray());
        var table = new LayoutTable(Gsub([1], [multiple, OneSubtable(5, context.ToArray())]), false);
        table.GetLookup(0);
        table.GetLookup(1);

        Assert.InRange(Allocated(table, 400, 1), 0, 512 << 10);
    }

    [Fact]
    public void TheClosureKeepsNoGlyphSetForALookupThatIsNotThere()
    {
        // A rule that names 8,000 lookups past the end of the list.
        byte[] context = Calls(Enumerable.Range(100, 8000));
        var table = new LayoutTable(Gsub([0], [context]), false);
        table.GetLookup(0);

        Assert.InRange(Allocated(table, 0xFFFF, 1), 0, 8 << 20);
    }

    [Fact]
    public void TheClosureKeepsABoundedNumberOfGlyphSetsForTheLookupsVisited()
    {
        // A rule that names each of 8,000 lookups with no subtables.
        const int Empty = 8000;
        byte[][] lookups = [.. Enumerable.Repeat(new Be().U16(1).U16(0).U16(0).ToArray(), Empty), Calls(Enumerable.Range(0, Empty))];
        var table = new LayoutTable(Gsub([Empty], lookups), false);
        for (int i = 0; i <= Empty; i++)
        {
            table.GetLookup(i);
        }

        Assert.InRange(Allocated(table, 0xFFFF, 1), 0, 32 << 20);
    }

    [Fact]
    public void TheClosureStillEndsWhenItRemembersNoMoreLookups()
    {
        // Lookup 3000 visits more lookups than are remembered; lookup 3001 then calls itself twenty times over.
        const int Empty = 3000;
        byte[][] lookups =
        [
            .. Enumerable.Repeat(new Be().U16(1).U16(0).U16(0).ToArray(), Empty),
            Calls(Enumerable.Range(0, Empty)),
            Calls(Enumerable.Repeat(Empty + 1, 20)),
        ];
        var table = new LayoutTable(Gsub([Empty, Empty + 1], lookups), false);
        var glyphs = new GlyphBitSet(0xFFFF);
        glyphs.Add(1);

        GsubClosure.Close(table, new HashSet<uint> { 0x63636D70 }, glyphs);

        Assert.Equal(1, glyphs.Count);
    }

    [Fact]
    public void TheClosureKeepsABoundedNumberOfGlyphSetsForTheClassesAskedFor()
    {
        // A class-based context with a rule set for each of 6,000 classes, every one a glyph of the set.
        const int Classes = 6000, CoverageAt = 8 + (2 * Classes), ClassesAt = CoverageAt + 10, RuleSetAt = ClassesAt + 6 + (2 * Classes);
        var subtable = new Be().U16(2).U16(CoverageAt).U16(ClassesAt).U16(Classes);
        for (int i = 0; i < Classes; i++)
        {
            subtable.U16(RuleSetAt);
        }

        subtable.U16(2).U16(1).U16(0).U16(Classes - 1).U16(0).U16(1).U16(0).U16(Classes);
        for (int i = 0; i < Classes; i++)
        {
            subtable.U16(i);
        }

        subtable.U16(1).U16(4).U16(1).U16(1).U16(0).U16(9999);
        var table = new LayoutTable(Gsub([0], [OneSubtable(5, subtable.ToArray())]), false);
        table.GetLookup(0);

        Assert.InRange(Allocated(table, 0xFFFF, [.. Enumerable.Range(0, Classes)]), 0, 32 << 20);
    }

    // What closing over the glyphs given allocates.
    private static long Allocated(LayoutTable table, int bound, params int[] from)
    {
        var glyphs = new GlyphBitSet(bound);
        foreach (int glyph in from)
        {
            glyphs.Add((uint)glyph);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        GsubClosure.Close(table, new HashSet<uint> { 0x63636D70 }, glyphs);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    // Lookup 0 gives 200 glyphs for glyph 1; lookup 1 calls lookup 3, the one given, once with each of them; lookup 2 turns
    // glyph 5 into glyph 6, which the closure reaches only if work is left.
    private static bool ClosureOutlasts(byte[] called, int bound, params int[] more)
    {
        const int Alternates = 200;
        var alternates = new Be().U16(1).U16(8).U16(1).U16(14).U16(1).U16(1).U16(1).U16(Alternates);
        for (int i = 0; i < Alternates; i++)
        {
            alternates.U16(100 + i);
        }

        var caller = new Be().U16(1).U16(6 + (2 * Alternates)).U16(Alternates);
        for (int i = 0; i < Alternates; i++)
        {
            caller.U16(6 + (2 * Alternates) + 10);
        }

        caller.U16(2).U16(1).U16(100).U16(100 + Alternates - 1).U16(0);
        caller.U16(1).U16(4).U16(1).U16(1).U16(0).U16(3);
        byte[] single = new Be().U16(2).U16(8).U16(1).U16(6).U16(1).U16(1).U16(5).ToArray();
        var table = new LayoutTable(
            Gsub([0, 1, 2], [OneSubtable(3, alternates.ToArray()), OneSubtable(5, caller.ToArray()), OneSubtable(1, single), called]), false);
        var glyphs = new GlyphBitSet(bound);
        foreach (int glyph in (int[])[1, 5, .. more])
        {
            glyphs.Add((uint)glyph);
        }

        GsubClosure.Close(table, new HashSet<uint> { 0x63636D70 }, glyphs);

        Assert.True(glyphs.Contains(100));
        return glyphs.Contains(6);
    }

    // A lookup of the type given whose subtable offsets all point at one subtable.
    private static byte[] SharedSubtables(int type, int count, byte[] subtable)
    {
        var lookup = new Be().U16(type).U16(0).U16(count);
        for (int i = 0; i < count; i++)
        {
            lookup.U16(6 + (2 * count));
        }

        return lookup.Add(subtable).ToArray();
    }

    // A context of one position, glyph 1, whose records call the lookups given.
    private static byte[] Calls(IEnumerable<int> lookups)
    {
        int[] called = [.. lookups];
        var subtable = new Be().U16(3).U16(1).U16(called.Length).U16(8 + (4 * called.Length));
        foreach (int lookup in called)
        {
            subtable.U16(0).U16(lookup);
        }

        return OneSubtable(5, subtable.U16(1).U16(1).U16(1).ToArray());
    }

    private static byte[] OneSubtable(int type, byte[] subtable) => new Be().U16(type).U16(0).U16(1).U16(8).Add(subtable).ToArray();

    // A GSUB table of the lookups given, padded as a large font, with one 'ccmp' feature over those named.
    private static byte[] Gsub(int[] feature, byte[][] lookups)
    {
        var scripts = new Be().U16(1).Tag("DFLT").U16(8).U16(4).U16(0).U16(0).U16(0xFFFF).U16(1).U16(0);
        var features = new Be().U16(1).Tag("ccmp").U16(8).U16(0).U16(feature.Length);
        foreach (int index in feature)
        {
            features.U16(index);
        }

        var list = new Be().U16(lookups.Length);
        int at = 2 + (2 * lookups.Length);
        foreach (byte[] lookup in lookups)
        {
            list.U16(at);
            at += lookup.Length;
        }

        foreach (byte[] lookup in lookups)
        {
            list.Add(lookup);
        }

        int featureAt = 10 + scripts.Length;
        var header = new Be().U32(0x00010000).U16(10).U16(featureAt).U16(featureAt + features.Length);
        return Be.Join(header.ToArray(), scripts.ToArray(), features.ToArray(), list.ToArray(), new byte[1 << 20]);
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
