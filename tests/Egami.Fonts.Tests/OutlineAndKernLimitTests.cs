using Egami.Fonts.Layout;
using Egami.Fonts.Parsing;
using Egami.Fonts.Shaping;
using Egami.Fonts.Subsetting;

namespace Egami.Fonts.Tests;

/// <summary>Large outlines and kern tables with lengths past their end.</summary>
public class OutlineAndKernLimitTests
{
    [Fact]
    public void BoundsOfAnOutlineWithManyCurvesUseAFixedStack()
    {
        var recorder = new OutlineRecorder();
        for (int i = 0; i < 200_000; i++)
        {
            recorder.CubicTo(0, 100, 100, 100, 100, 0);
        }

        GlyphExtents bounds = default;
        var thread = new Thread(() => bounds = recorder.ComputeBounds(), 256 * 1024);
        thread.Start();
        thread.Join();

        Assert.Equal(new GlyphExtents(0, 0, 100, 75), bounds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PairSubtablesThatShareATableReadItOnce(bool classes)
    {
        // 50 subtables with no pairs that all name one coverage, or two class tables, of 65,535 glyphs.
        const int Count = 50;
        int size = classes ? 16 : 10;
        byte[] coverage = new Be().U16(1).U16(65535).Zeros(131070).ToArray();
        byte[] classDef = new Be().U16(1).U16(0).U16(65535).Zeros(131070).ToArray();
        byte[][] subtables = [.. Enumerable.Range(0, Count).Select(i =>
        {
            int shared = (Count - i) * size;
            var w = classes
                ? new Be().U16(2).U16(shared).U16(0).U16(0).U16(shared + 10).U16(shared + 10).U16(0).U16(0)
                : new Be().U16(1).U16(shared).U16(0).U16(0).U16(0);
            if (i == Count - 1)
            {
                w.Add(classes ? Be.Join(new Be().U16(1).U16(3).U16(1).U16(2).U16(3).ToArray(), classDef) : coverage);
            }

            return w.ToArray();
        })];
        byte[] gpos = SubsetTestFonts.Gpos(2, subtables);
        Kerning? kerning = null;

        long allocated = SubsetTestFonts.Allocated(() => kerning = Kerning.Read(gpos, 0, [], 0));

        Assert.False(kerning!.IsEmpty);
        Assert.InRange(allocated, 0, 4 << 20);
    }

    [Fact]
    public void PairSubtablesWithOverlappingCoveragesAreDamaged()
    {
        // 50 subtables, each with a coverage four bytes on from the last, every one of which reads as 65,535 glyphs.
        const int Count = 50;
        byte[] overlapping = Be.Join(SubsetTestFonts.Repeat(Count, 0, 1, 0xFF, 0xFF), new byte[131070]);
        byte[][] subtables = [.. Enumerable.Range(0, Count).Select(i =>
        {
            var w = new Be().U16(1).U16(((Count - i) * 10) + (4 * i)).U16(0).U16(0).U16(0);
            return i == Count - 1 ? Be.Join(w.ToArray(), overlapping) : w.ToArray();
        })];
        byte[] gpos = SubsetTestFonts.Gpos(2, subtables);

        Assert.Throws<CorruptDataException>(() => Kerning.Read(gpos, 0, [], 0));
    }

    [Fact]
    public void ClassKerningSubtablesCountTheirValuesAgainstTheOverlapLimit()
    {
        // 600 format 2 subtables of 14 bytes that share their class tables: 170 left classes and 170 right classes.
        const int Count = 600, Glyphs = 340, ClassTable = 4 + (2 * Glyphs);
        int tablesAt = 4 + (14 * Count);
        var kern = new Be().U16(0).U16(Count);
        for (int i = 0; i < Count; i++)
        {
            int at = 4 + (14 * i);
            kern.U16(0).U16(14).U8(2).U8(1).U16(0).U16(tablesAt - at).U16(tablesAt + ClassTable - at).U16(0);
        }

        foreach (bool left in (bool[])[true, false])
        {
            kern.U16(0).U16(Glyphs);
            for (int g = 0; g < Glyphs; g++)
            {
                kern.U16(g < Glyphs / 2 == left ? (g % (Glyphs / 2)) + 1 : 0);
            }
        }

        byte[] data = kern.ToArray();
        Dictionary<ushort, ushort> map = SubsetTestFonts.Glyphs(Glyphs).ToDictionary(g => g);

        Assert.Throws<CorruptDataException>(() => MetricsSubsetter.Kern(data, map, retain: false));
    }

    [Fact]
    public void AnAppleKernSubtableLongerThanTheTableEndsTheList()
    {
        byte[] kern = new Be().U32(0x00010000).U32(2).U32(0x7FFFFFFF).U32(0).ToArray();

        Assert.True(new KernTable(kern).HasData);
    }
}
