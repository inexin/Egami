using Egami.Fonts.Mac;
using Egami.Fonts.Matching;
using Egami.Fonts.Tables;

namespace Egami.Fonts.Tests;

/// <summary>Names that share bytes, long name tables, repeated directory records and repeated resource types.</summary>
public class IndexingLimitTests
{
    [Fact]
    public void MakingALoadableFontCopiesSharedNameBytesOnce()
    {
        byte[] name = Names(2000, length: 30_000, id: i => 1);
        Typeface face = Typeface.FromMemory(MadeFonts.TrueType([[], MadeFonts.Triangle()], ("name", name)));
        _ = face.FamilyName;

        long before = GC.GetAllocatedBytesForCurrentThread();
        LoadableFontResult made = LoadableFont.Make(face);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(allocated, 0, 5_000_000);
        Assert.NotNull(Typeface.FromMemory(made.Data).FamilyName);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ResourceTypesListedAgainAreLookedAtABoundedNumberOfTimes()
    {
        const int Types = 65_536;
        var map = new Be().Zeros(24).U16(28).U16(0).U16(Types - 1);
        for (int i = 0; i < Types; i++)
        {
            map.Tag("sfnt").U16(0xFFFF).U16(0);
        }

        byte[] bytes = map.Zeros(786_500 - map.Length).ToArray();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        List<ResourceReference> found = ResourceFork.ReadReferences(bytes, new ResourceLayout(16, 0, 16, bytes.Length), ResourceFork.Sfnt);

        Assert.Empty(found);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"{clock.Elapsed}");
    }

    [Fact]
    public void IndexingReadsTheFirstRecordOfATableOnly()
    {
        byte[] name = Names(1, length: 2, id: i => 1);
        Array.Resize(ref name, 100_000);
        (string, byte[])[] tables = [.. MadeFonts.TrueTypeTables([[]]), .. Enumerable.Repeat(("name", name), 2000)];

        long allocated = AddFile(MadeFonts.Sfnt(tables), out FontCollection fonts);

        Assert.Single(fonts.Families);
        Assert.InRange(allocated, 0, 5_000_000);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyNamedInstancesAreIndexedInLinearTime()
    {
        const int Instances = 65_000;
        var fvar = new Be().U16(1).U16(0).U16(16).U16(2).U16(1).U16(20).U16(Instances).U16(8)
            .Tag("wght").U32(100 << 16).U32(400 << 16).U32(900 << 16).U16(0).U16(1);
        for (int i = 0; i < Instances; i++)
        {
            fvar.U16(300).U16(0).U32(500 << 16);
        }

        // The instances' name id is in none of the records.
        byte[] font = MadeFonts.TrueType([[]], ("name", Names(65_000, length: 2, id: i => 1)), ("fvar", fvar.ToArray()));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        AddFile(font, out FontCollection fonts);

        Assert.Single(fonts.Families);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"{clock.Elapsed}");
    }

    [Fact]
    public void ALongNameTableStillPicksTheUsEnglishRecord()
    {
        var records = Enumerable.Range(0, 300).Select(i => new FontNameRecord(1, 1, 0, 0, "Mac"))
            .Append(new FontNameRecord(1, 3, 1, 0x409, "Windows"))
            .Append(new FontNameRecord(2, 0, 3, 0, ""));
        var table = new NameTable([.. records]);

        Assert.Equal("Windows", table.GetEnglish(1));
        Assert.Null(table.GetEnglish(2));
    }

    private static long AddFile(byte[] font, out FontCollection fonts)
    {
        string path = Path.Combine(Path.GetTempPath(), $"egami-index-{Guid.NewGuid():N}.ttf");
        File.WriteAllBytes(path, font);
        try
        {
            fonts = new FontCollection();
            long before = GC.GetAllocatedBytesForCurrentThread();
            fonts.AddFile(path);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Windows US English records that all point at the same bytes.
    private static byte[] Names(int count, int length, Func<int, int> id)
    {
        var w = new Be().U16(0).U16(count).U16(6 + (12 * count));
        for (int i = 0; i < count; i++)
        {
            w.U16(3).U16(1).U16(0x409).U16(id(i)).U16(length).U16(0);
        }

        for (int i = 0; i < length; i += 2)
        {
            w.U16('A');
        }

        return w.ToArray();
    }
}
