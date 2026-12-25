using System.Buffers.Binary;

using Egami.Fonts.Parsing;
using Egami.Fonts.Variations;
using Egami.Fonts.Woff;

namespace Egami.Fonts.Tests;

/// <summary>Variation data and web fonts whose counts and lengths add up to more than they hold.</summary>
public class VariationAndWebFontLimitTests
{
    [Fact]
    public void SharedTuplesPastTheTableAreRefusedBeforeTheyAreAllocated()
    {
        byte[] gvar = new Be().U32(0x00010000).U16(40_000).U16(65_535).U32(20).U16(0).U16(0).U32(20).U16(0).ToArray();

        Assert.Throws<CorruptDataException>(() => GvarTable.Read(gvar, 0, 40_000, 0));
    }

    [Fact]
    public void VariationDataSetsAtOneOffsetAreReadOnce()
    {
        byte[] store = Store(200, _ => 0);

        long before = GC.GetAllocatedBytesForCurrentThread();
        var read = ItemVariationStore.Read(store, 0, 0);

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1 << 20);
        Assert.Equal(30_000, read.RegionCountOf(199));
    }

    [Fact]
    public void VariationDataSetsThatOverlapAreRefused()
    {
        byte[] store = Store(200, i => 6 * i);

        Assert.Throws<CorruptDataException>(() => ItemVariationStore.Read(store, 0, 0));
    }

    [Theory]
    [InlineData("WOFF", 32)]
    [InlineData("WOFF2", 36)]
    public void MetadataTooLongForAnArrayIsLeftOut(string format, int origLengthAt)
    {
        byte[] sfnt = MadeFonts.TrueType([[], MadeFonts.Triangle()]);
        byte[] web = WebFontWriter.Write(sfnt, new WebFontOptions { Format = format == "WOFF" ? WebFontFormat.Woff : WebFontFormat.Woff2 });
        int offsetAt = origLengthAt - 8;
        BinaryPrimitives.WriteUInt32BigEndian(web.AsSpan(offsetAt), 0);
        BinaryPrimitives.WriteUInt32BigEndian(web.AsSpan(offsetAt + 4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(web.AsSpan(origLengthAt), 0x80000000);

        var face = Typeface.FromMemory(web, 0, FontLoadOptions.Default);

        Assert.Equal(2, face.GlyphCount);
    }

    [Fact]
    public void TheTablesOfACompressedFontAreAddedUpBeforeTheyAreCopied()
    {
        const int Tables = 200, Length = 100_000;
        var ctf = new Be().U32(0x00010000).U16(Tables).U16(0).U16(0).U16(0);
        for (int i = 0; i < Tables; i++)
        {
            ctf.U32(0x41000000 + i).U32(0).U32(0).U32(Length);
        }

        byte[] block = ctf.Zeros(Length).ToArray();

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<LimitExceededException>(() => MtxDecoder.Rebuild(block, [], [], 1 << 20));

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4 << 20);
    }

    [Fact]
    public void CompactDeviceMetricsStayWithinTheLimit()
    {
        // One group of 60,000 records of three zero values each.
        byte[] vdmx = new Be().U16(0).U16(1).U16(1).U32(0).U16(12).U16(60_000).U16(0).U16(0).Zeros(22_500).ToArray();

        Assert.Throws<LimitExceededException>(() => MtxDecoder.DecodeVdmx(vdmx, 100_000));
    }

    [Fact]
    public void TheDirectoriesOfACollectionAreAddedUpAsTheyAreRead()
    {
        (string, byte[])[] tables = [.. Enumerable.Range(0, 500).Select(i => ($"t{i:000}", Array.Empty<byte>()))];
        byte[] collection = MadeFonts.Collection(2000, tables);
        var context = EgamiContext.Default with { Limits = new SafetyLimits { MaxTotalBytes = 1 << 20 } };

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<LimitExceededException>(() => WebFontWriter.Write(collection, new WebFontOptions { Context = context }));

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 20 << 20);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void CompactValuesPastAQuarterGigabyteAreRead()
    {
        // Ones up to a zero byte, over and over: long values, then short ones.
        byte[] data = new byte[(1 << 28) + 512];
        data.AsSpan().Fill(0xFF);
        for (int i = 255; i < data.Length; i += 256)
        {
            data[i] = 0;
        }

        var bits = new MtxDecoder.MagnitudeReader(data);
        while (bits.BytesUsed <= 1 << 28)
        {
            bits.Next();
        }
    }

    // A store of regions over no axes. The data is a repeated pattern that reads, every six bytes, as a set with no items, no word
    // deltas and 30,000 region indices.
    private static byte[] Store(int sets, Func<int, int> at)
    {
        int regionList = 8 + (4 * sets), data = regionList + 4;
        var store = new Be().U16(1).U32(regionList).U16(sets);
        for (int i = 0; i < sets; i++)
        {
            store.U32(data + at(i));
        }

        store.U16(0).U16(30_001);
        for (int i = 0; i < 10_200; i++)
        {
            store.U16(0).U16(0).U16(30_000);
        }

        return store.ToArray();
    }
}
