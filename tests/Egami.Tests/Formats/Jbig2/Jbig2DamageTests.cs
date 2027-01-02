using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

using Egami.Formats;
using Egami.Formats.Jbig2;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jbig2;

/// <summary>Hand-built pages for what the decoder does with damaged data, unknown sizes, large counts and large limits.</summary>
public class Jbig2DamageTests
{
    private const int SymbolDictionary = 0;
    private const int TextRegion = 6;
    private const int PatternDictionary = 16;
    private const int GenericRegion = 38;
    private const int RefinementRegion = 42;
    private const int EndOfStripe = 50;
    private const int Extension = 62;

    [Fact]
    public void ANecessaryUnknownExtensionIsAnUnsupportedFormat()
    {
        byte[] file = Build(Page(8, 8), Segment(1, Extension, BigEndian(0x80000001)));

        Assert.Throws<UnsupportedFormatException>(() => Raster.Load(file));
        Assert.Throws<UnsupportedFormatException>(() =>
        {
            using RasterDecoder decoder = RasterDecoder.Open(file);
            using Raster rows = decoder.ReadAll();
        });
    }

    [Fact]
    public void APageOfUnknownHeightIsAllocatedOnce()
    {
        byte[][] stripes = [.. Enumerable.Range(0, 1000).Select(i => Segment(i + 1, EndOfStripe, BigEndian(i)))];
        byte[] file = Build([Page(4096, -1), .. stripes]);

        long before = GC.GetAllocatedBytesForCurrentThread();
        using Raster page = Raster.Load(file);

        Assert.Equal(1000, page.Height);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 32 << 20);
    }

    [Fact]
    public void RefiningAPageOfUnknownHeightReadsItsDefaultPixel()
    {
        // A refinement of the page itself, before the first end of stripe, of a page whose default pixel is black.
        byte[] refinement = [.. Region(64, 32, 0, 0), 1, .. Noise(400)];
        using Raster<Gray8> known = Raster.Load<Gray8>(Build(Page(64, 32, flags: 0x04), Segment(1, RefinementRegion, refinement)));
        using Raster<Gray8> unknown = Raster.Load<Gray8>(
            Build(Page(64, -1, flags: 0x04), Segment(1, RefinementRegion, refinement), Segment(2, EndOfStripe, BigEndian(31))));

        Assert.Equal(Bytes(known), Bytes(unknown));
    }

    [Fact]
    public void ARefinementRegionWhoseDataEndsEarlyIsReported()
    {
        byte[] file = Build(Page(1000, 1000), Segment(1, RefinementRegion, [.. Region(1000, 1000, 0, 0), 1, 0x12, 0x34, 0x56]));

        using Raster page = Raster.Load(file);

        Assert.Contains(page.Metadata.Warnings, w => w.Id == "Jbig2.RegionDataShort");
        Assert.Throws<CorruptDataException>(() => Raster.Load(file, options: Strict));
    }

    [Fact]
    public void AHuffmanRefinementDictionaryStartsFromTheContextsItNames()
    {
        // An arithmetic dictionary of 200 refined 1 x 1 white symbols that retains its contexts.
        byte[] first = Segment(1, SymbolDictionary, OneByOneSymbol());
        byte[] second = Segment(2, SymbolDictionary, RefinedSymbols(200, retain: true), [1]);

        Jbig2Bitmap fresh = Refined(used: false);
        Jbig2Bitmap used = Refined(used: true);

        Assert.NotEqual(fresh.Words, used.Words);

        // The 16 x 16 symbol a Huffman dictionary refines from the first of them, with or without those contexts.
        Jbig2Bitmap Refined(bool used)
        {
            // Height 16 (table B.4), width 16 (table B.2), one instance, symbol 0, offsets 0 (table B.15), 64 bytes.
            string head = "11110" + Value(4, 6) + "11110" + Value(5, 6) + "00001" + new string('0', 8) + "0" + "0" + "10" + Value(48, 8);
            string tail = "111111" + Run(200) + Run(1);
            byte[] data = [.. Bits(head), .. Noise(64), .. Bits(tail)];
            byte[] third = Segment(3, SymbolDictionary, [(byte)(used ? 0x11 : 0x10), 0x03, .. BigEndian(1), .. BigEndian(1), .. data], [2]);
            byte[] file = Build(Page(64, 64), first, second, third);
            Jbig2Stream stream = Jbig2Stream.Parse(file, file.Length, embedded: false, 100);
            Jbig2Decoder decoder = new(stream, null, new Jbig2Budget(SafetyLimits.Default), strict: false);
            return ((Jbig2SymbolDictionary)decoder.DecodeDictionaries().Single(r => r.Key.Number == 3).Value).Symbols[0];
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyReferencesToARepeatedSegmentNumberResolveQuickly()
    {
        const int references = 200_000;
        const int repeats = 100_000;
        byte[] region =
        [
            .. BigEndian(1), GenericRegion, .. BigEndian(0xE0000000u | references), .. new byte[(references + 8) / 8],
            .. Enumerable.Repeat((byte)1, references), 1, .. BigEndian(58), .. Region(8, 8, 0, 0), 1, .. Enumerable.Repeat((byte)0xFF, 40),
        ];
        byte[] empty = Segment(1, Extension, []);
        byte[] info = Segment(1, 48, [.. BigEndian(8), .. BigEndian(8), .. new byte[11]]);
        byte[] file = Build([info, region, .. Enumerable.Repeat(empty, repeats)]);

        Stopwatch watch = Stopwatch.StartNew();
        using Raster page = Raster.Load(file);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    [Fact]
    public void APatternDictionaryWiderThanTheLargestPictureLoads()
    {
        // 4096 patterns of 16 x 16 side by side: 65,536 pixels, all white MMR rows.
        byte[] patterns = [1, 16, 16, .. BigEndian(4095), .. Enumerable.Repeat((byte)0xFF, 2)];
        byte[] file = Build(Page(8, 8), Segment(1, PatternDictionary, patterns));

        Assert.Equal(4096, ((Jbig2Bitmap[])Decoded(file, strict: true)).Length);
    }

    [Fact]
    public void AHeightClassWiderThanTheLargestPictureLoads()
    {
        // 2500 symbols of 30 x 40 in one height class, an uncompressed collective bitmap of 75,000 x 40.
        string head = "11110" + Value(40 - 12, 6) + "11110" + Value(30 - 11, 6) + new string('0', 2499) + "111111" + "00000";
        byte[] coded = [.. Bits(head), .. new byte[75_000 / 8 * 40], .. Bits("00000" + Run(2500))];
        byte[] file = Build(Page(8, 8), Segment(1, SymbolDictionary, Dictionary(2500, 2500, coded)));

        Assert.Equal(2500, ((Jbig2SymbolDictionary)Decoded(file, strict: true)).Symbols.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MmrDataThatEndsEarlyIsReported(bool dictionary)
    {
        // Eight white rows of a region, or of two patterns side by side, that want 100 and 16.
        byte[] segment = dictionary
            ? Segment(1, PatternDictionary, [1, 16, 16, .. BigEndian(1), 0xFF])
            : Segment(1, GenericRegion, [.. Region(64, 100, 0, 0), 1, 0xFF]);
        byte[] halftone = Segment(2, 22, [.. Region(16, 16, 0, 0), 1, .. BigEndian(1), .. BigEndian(1), .. new byte[12], 0x80], [1]);
        byte[] file = dictionary ? Build(Page(64, 100), segment, halftone) : Build(Page(64, 100), segment);

        using Raster page = Raster.Load(file);

        Assert.Contains(page.Metadata.Warnings, w => w.Id == "Jbig2.RegionDataShort");
        Assert.Throws<CorruptDataException>(() => Raster.Load(file, options: Strict));
    }

    [Theory]
    [InlineData(0, 8)]
    [InlineData(1, 2)]
    public void AnUnknownLengthRegionIsNotEndedByItsAdaptivePixels(int template, int atBytes)
    {
        // Adaptive pixel bytes ending FF, then coded data starting AC; the real end is the last FF AC and row count.
        byte[] adaptive = atBytes == 2 ? [2, 0xFF] : [3, 0xFF, 0xFD, 0xFF, 2, 0xFE, 0xFE, 0xFF];
        byte[] data = [.. Region(64, 8, 0, 0), (byte)(template << 1), .. adaptive, 0xAC, 0x11, 0x22, 0x33, 0xFF, 0xAC, .. BigEndian(8)];
        byte[] file = [.. BigEndian(1), GenericRegion, 0, 1, 0xFF, 0xFF, 0xFF, 0xFF, .. data];

        Jbig2Stream stream = Jbig2Stream.Parse(file, file.Length, embedded: true, 10);

        Assert.Equal(data.Length, stream.Segments[0].DataLength);
    }

    [Fact]
    public void NoPixelLimitLoadsAnyPage()
    {
        byte[] file = Build(Page(64, 64));
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = long.MaxValue } };

        using Raster page = Raster.Load(file, context);

        Assert.Equal(64, page.Width);
    }

    [Fact]
    public void TheSymbolCodeTableIsCountedBeforeItIsBuilt()
    {
        byte[] file = Build(
            Page(64, 64),
            Segment(1, SymbolDictionary, ZeroWidthSymbols(10_000)),
            Segment(3, TextRegion, [.. Region(8, 8, 0, 0), 0x00, 0x01, 0x00, 0x00, .. BigEndian(0), .. new byte[20]], [.. Enumerable.Repeat((byte)1, 20)]));
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 4 << 20 } };

        Assert.Throws<LimitExceededException>(() => Raster.Load(file, context));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(101, false)]
    public void ASymbolDictionaryHasNoMoreEmptyExportRunsThanSymbols(int zeros, bool decodes)
    {
        // One 1 x 1 symbol; export runs of nothing, then one of one.
        string head = "0" + "10" + "111111" + "00000";
        string runs = "00000" + string.Concat(Enumerable.Repeat(Run(0), zeros - 1)) + Run(1);
        byte[] data = Dictionary(1, 1, [.. Bits(head + Pad(head.Length)), 0, .. Bits(runs)]);
        byte[] file = Build(Page(8, 8), Segment(1, SymbolDictionary, data));

        if (decodes)
        {
            Decoded(file, strict: true);
        }
        else
        {
            Exception e = Assert.ThrowsAny<Exception>(() => Decoded(file, strict: true));
            Assert.Contains("empty export runs", e.Message);
        }
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(100, true)]
    [InlineData(70_000, false)]
    public void ASymbolDictionaryMayHaveEmptyHeightClassesUpToALimit(int emptyClasses, bool decodes)
    {
        byte[] data = EmptyClassDictionary(emptyClasses);
        byte[] file = Build(Page(8, 8), Segment(1, SymbolDictionary, data));

        if (decodes)
        {
            Decoded(file, strict: true);
        }
        else
        {
            Exception e = Assert.ThrowsAny<Exception>(() => Decoded(file, strict: true));
            Assert.Contains("empty height classes", e.Message);
        }
    }

    [Fact]
    public void SymbolIdContextsAreCountedAgainstTheLimitBeforeTheyAreMade()
    {
        Jbig2Budget small = new(SafetyLimits.Default with { MaxTotalBytes = 1000 });
        Jbig2Budget unlimited = new(SafetyLimits.Default with { MaxTotalBytes = long.MaxValue });

        Assert.Throws<LimitExceededException>(() => new Jbig2SymbolIdDecoder(20, small));
        Assert.Throws<InvalidDataException>(() => new Jbig2SymbolIdDecoder(30, unlimited));
    }

    [Fact]
    public void CommentsOfTheWholeStreamBelongToThePage()
    {
        byte[] before = [.. BigEndian(0x20000000), .. "Title\0Before\0\0"u8];
        byte[] after = [.. BigEndian(0x20000000), .. "Author\0After\0\0"u8];
        byte[] file = Build(Segment(1, Extension, before, page: 0), Page(8, 8), Segment(2, Extension, after, page: 0));

        using Raster raster = Raster.Load(file);

        Jbig2Details details = Assert.IsType<Jbig2Details>(raster.Metadata.FormatDetails);
        Assert.Equal([new("Title", "Before"), new("Author", "After")], details.Comments);
    }

    [Fact]
    public void GlobalsThatNeedAnUnknownExtensionAreAnUnsupportedFormat()
    {
        byte[] globals = Segment(1, Extension, BigEndian(0x80000001), page: 0);

        Assert.Throws<UnsupportedFormatException>(() => Jbig2Globals.Parse(globals));
    }

    [Fact]
    public void CommentsOfTheGlobalsAreReadFromTheGlobals()
    {
        string value = new('v', 200);
        byte[] comment = [.. BigEndian(0x20000000), .. Encoding.Latin1.GetBytes($"Title\0{value}\0\0")];
        Jbig2Globals globals = Jbig2Globals.Parse(Segment(1, Extension, comment, page: 0));
        byte[] file = Build(Page(8, 8));

        using Raster raster = Raster.Load(file, Jbig2Format.Info, options: new Jbig2ReaderOptions { Globals = globals });

        Jbig2Details details = Assert.IsType<Jbig2Details>(raster.Metadata.FormatDetails);
        Assert.Equal([new("Title", value)], details.Comments);
    }

    [Fact]
    public void ARowSourceGivesTheCommentsOfTheStreamAndOfThePage()
    {
        byte[] stream = [.. BigEndian(0x20000000), .. "Title\0Stream\0\0"u8];
        byte[] page = [.. BigEndian(0x20000000), .. "Author\0Page\0\0"u8];
        byte[] file = Build(Segment(1, Extension, stream, page: 0), Page(8, 8), Segment(2, Extension, page));

        using RasterDecoder decoder = RasterDecoder.Open(file);
        using Raster raster = decoder.ReadAll();

        Jbig2Details details = Assert.IsType<Jbig2Details>(raster.Metadata.FormatDetails);
        Assert.Equal([new("Title", "Stream"), new("Author", "Page")], details.Comments);
    }

    [Fact]
    public void PagesLoadedTogetherShareTheCommentsOfTheStream()
    {
        byte[] comment = [.. BigEndian(0x20000000), .. Encoding.Latin1.GetBytes($"Title\0{new string('v', 200)}\0\0")];
        byte[] second = Segment(2, 48, [.. BigEndian(8), .. BigEndian(8), .. new byte[11]], page: 2);
        byte[] file = Build(Segment(1, Extension, comment, page: 0), Page(8, 8), second);

        using RasterList pages = Raster.LoadAll(file);

        Assert.Equal(2, pages.Count);
        Assert.Same(Comment(pages[0]).Value, Comment(pages[1]).Value);
        EgamiContext context = new() { Limits = new SafetyLimits { MaxMetadataBytes = 3 * IntPtr.Size } };
        using Raster one = Raster.Load(file, context: context);
        Assert.Throws<LimitExceededException>(() => Raster.LoadAll(file, context: context));

        static KeyValuePair<string, string> Comment(Raster page) => Assert.Single(((Jbig2Details)page.Metadata.FormatDetails!).Comments);
    }

    [Fact]
    public void EmptyHeightClassesCountTogetherOverAllDictionaries()
    {
        byte[] data = EmptyClassDictionary(100);
        byte[] one = Build(Page(8, 8), Segment(1, SymbolDictionary, data));
        byte[] many = Build(Page(8, 8), [.. Enumerable.Range(1, 5).SelectMany(i => Segment(i, SymbolDictionary, data))]);
        SafetyLimits limits = SafetyLimits.Default with { MaxPixels = 20_000 };

        Dictionaries(one, limits);
        Assert.Throws<LimitExceededException>(() => Dictionaries(many, limits));

        static void Dictionaries(byte[] file, SafetyLimits limits)
        {
            Jbig2Stream stream = Jbig2Stream.Parse(file, file.Length, embedded: false, 100);
            new Jbig2Decoder(stream, null, new Jbig2Budget(limits), strict: true).DecodeDictionaries();
        }
    }

    /// <summary>A dictionary of one 1 by 1 symbol after height classes that hold none.</summary>
    private static byte[] EmptyClassDictionary(int emptyClasses)
    {
        using MemoryStream output = new();
        MqEncoder mq = new(output);
        Jbig2IntegerEncoder height = new(), width = new(), export = new();
        for (int i = 0; i < emptyClasses; i++)
        {
            height.Encode(mq, 0);
            width.EncodeOob(mq);
        }

        height.Encode(mq, 1);
        width.Encode(mq, 1);
        Jbig2GenericEncoder.Encode(mq, new byte[Jbig2GenericEncoder.ContextCount], new byte[1], 1, 1, 1, typicalPrediction: false);
        width.EncodeOob(mq);
        export.Encode(mq, 0);
        export.Encode(mq, 1);
        mq.Flush();
        byte[] at = [.. Jbig2GenericEncoder.NominalAt.ToArray().Select(a => (byte)a)];
        return [0, 0, .. at, .. BigEndian(1), .. BigEndian(1), .. output.ToArray()];
    }

    private static ReaderOptions Strict => new() { Recovery = RecoveryMode.Strict };

    private static object Decoded(byte[] file, bool strict)
    {
        Jbig2Stream stream = Jbig2Stream.Parse(file, file.Length, embedded: false, 100);
        Jbig2Decoder decoder = new(stream, null, new Jbig2Budget(SafetyLimits.Default), strict);
        return decoder.DecodeDictionaries().Single().Value;
    }

    private static byte[] Bytes(Raster<Gray8> raster)
    {
        return [.. Enumerable.Range(0, raster.Height).SelectMany(y => System.Runtime.InteropServices.MemoryMarshal.AsBytes(raster.Row(y)).ToArray())];
    }

    private static byte[] Noise(int count)
    {
        byte[] bytes = new byte[count];
        new Random(1).NextBytes(bytes);

        // No marker codes, so the decoder reads it all as data.
        return [.. bytes.Select(b => b == 0xFF ? (byte)0x7F : b)];
    }

    private static byte[] Build(params byte[][] segments)
    {
        return [0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A, 1, 0, 0, 0, 1, .. segments.SelectMany(s => s), .. Segment(100, 49, []), .. Segment(101, 51, [], page: 0)];
    }

    private static byte[] Segment(int number, int type, byte[] data, byte[]? references = null, byte page = 1)
    {
        int count = references?.Length ?? 0;
        byte[] referred = count <= 4
            ? [(byte)(count << 5), .. references ?? []]
            : [.. BigEndian(0xE0000000u | (uint)count), .. new byte[(count + 8) / 8], .. references!];
        return [.. BigEndian(number), (byte)type, .. referred, page, .. BigEndian(data.Length), .. data];
    }

    /// <summary>A page information segment; a height of -1 is unknown, with stripes.</summary>
    private static byte[] Page(int width, int height, byte flags = 0)
    {
        return Segment(0, 48, [.. BigEndian(width), .. BigEndian(height), .. new byte[8], flags, (byte)(height < 0 ? 0x80 : 0), (byte)(height < 0 ? 64 : 0)]);
    }

    private static byte[] Region(uint width, uint height, uint x, uint y)
    {
        return [.. BigEndian(width), .. BigEndian(height), .. BigEndian(x), .. BigEndian(y), 0];
    }

    private static byte[] BigEndian(long value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value);
        return bytes;
    }

    /// <summary>A Huffman symbol dictionary of the standard tables.</summary>
    private static byte[] Dictionary(int created, int exported, byte[] coded)
    {
        return [0, 1, .. BigEndian(exported), .. BigEndian(created), .. coded];
    }

    private static byte[] ZeroWidthSymbols(int count)
    {
        // Height 1, then every width 0, out of band, an empty collective bitmap, and export runs of 0 and all.
        string bits = "0" + new string('0', count) + "111111" + "00000";
        return Dictionary(count, count, Bits(bits + Pad(bits.Length) + "00000" + Run(count)));
    }

    private static byte[] OneByOneSymbol()
    {
        string head = "0" + "10" + "111111" + "00000";
        byte[] coded = [.. Bits(head + Pad(head.Length)), 0, .. Bits("00000" + Run(1))];
        return Dictionary(1, 1, coded);
    }

    /// <summary>An arithmetic dictionary that refines its one input symbol into <paramref name="count"/> new ones of 1 x 1.</summary>
    private static byte[] RefinedSymbols(int count, bool retain)
    {
        int codeLength = 32 - int.LeadingZeroCount(count);
        Jbig2SymbolIdEncoder id = new(codeLength);
        byte pixel = 0;
        using MemoryStream output = new();
        MqEncoder mq = new(output);
        Jbig2IntegerEncoder[] integers = [new(), new(), new(), new(), new(), new()];
        integers[0].Encode(mq, 1); // height class
        for (int i = 0; i < count; i++)
        {
            integers[1].Encode(mq, i == 0 ? 1 : 0); // DW
            integers[2].Encode(mq, 1); // one instance
            id.Encode(mq, 0);
            integers[3].Encode(mq, 0); // RDX
            integers[4].Encode(mq, 0); // RDY
            mq.Encode(0, ref pixel);
        }

        integers[1].EncodeOob(mq);
        integers[5].Encode(mq, 1);
        integers[5].Encode(mq, count);
        mq.Flush();

        // SDREFAGG with refinement template 1, generic template 2; 0x02 in the high byte retains the contexts.
        return [(byte)(retain ? 0x1A : 0x18), 0x02, 2, 0xFF, .. BigEndian(count), .. BigEndian(count), .. output.ToArray()];
    }

    private static string Run(int value) => value < 16 ? "0" + Value(value, 4)
        : value < 272 ? "10" + Value(value - 16, 8)
        : value < 65808 ? "110" + Value(value - 272, 16)
        : "111" + Value(value - 65808, 32);

    private static string Value(int value, int bits) => Convert.ToString(value, 2).PadLeft(bits, '0');

    private static string Pad(int length) => new('0', (8 - (length % 8)) % 8);

    private static byte[] Bits(string bits)
    {
        byte[] bytes = new byte[(bits.Length + 7) / 8];
        for (int i = 0; i < bits.Length; i++)
        {
            if (bits[i] == '1')
            {
                bytes[i >> 3] |= (byte)(0x80 >> (i & 7));
            }
        }

        return bytes;
    }
}
