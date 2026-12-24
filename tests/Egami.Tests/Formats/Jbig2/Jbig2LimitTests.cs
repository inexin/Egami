using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Jbig2;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jbig2;

/// <summary>Hand-built pages at the edges of what JBIG2 allows: empty sizes, far positions and counts that multiply.</summary>
public class Jbig2LimitTests
{
    private const int GenericRegion = 38;
    private const int TextRegion = 6;
    private const int HalftoneRegion = 22;
    private const int SymbolDictionary = 0;
    private const int PatternDictionary = 16;

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    [InlineData(0, 0)]
    public void APageWithoutPixelsIsDamaged(int width, int height)
    {
        byte[] file = Build(Page(width, height, flags: 0x04));
        ReaderOptions options = new() { MinimumSize = new Size(100, 100) };

        Assert.Throws<CorruptDataException>(() => Raster.Load(file));
        Assert.Throws<CorruptDataException>(() => Raster.Load(file, options: options));
        Assert.Throws<CorruptDataException>(() => Raster.Probe(file));
        Assert.Throws<CorruptDataException>(() => RasterDecoder.Open(file, options: options));
    }

    [Fact]
    public void ATextRegionOfWidthZeroDrawsNothing()
    {
        byte[] text = [.. Region(0, 10, 0, 0), 0x02, 0x00, 0, 0, 0, 0, 0, 0, 0, 0];
        byte[] file = Build(Page(64, 64), Segment(1, TextRegion, text));

        using Raster<Gray8> page = Raster.Load<Gray8>(file);
        Assert.Equal(new Gray8(255), page.GetPixel(0, 0));
    }

    [Theory]
    [InlineData(0u, 0x80000000u)]
    [InlineData(0x80000000u, 0u)]
    [InlineData(0u, 0x7FFFFFF0u)]
    public void ARegionFarOutsideThePageIsClippedAway(uint x, uint y)
    {
        // An MMR region whose rows all repeat the white row above.
        byte[] generic = [.. Region(64, 8, x, y), 1, .. Enumerable.Repeat((byte)0xFF, 40)];
        byte[] file = Build(Page(64, 64), Segment(1, GenericRegion, generic));

        using Raster<Gray8> page = Raster.Load<Gray8>(file);
        Assert.Equal(new Gray8(255), page.GetPixel(0, 0));
    }

    [Fact]
    public void ASymbolDrawnFarBelowThePageIsClippedAway()
    {
        byte[] data = Arithmetic((mq, integers) =>
        {
            integers[0].Encode(mq, 0); // STRIPT
            integers[0].Encode(mq, 50); // DT
            integers[1].Encode(mq, 0); // DFS
            integers[2].EncodeOob(mq);
        });
        byte[] text = [.. Region(64, 100, 0, 0x7FFFFFF0), 0x00, 0x10, .. BigEndian(1), .. data];
        byte[] file = Build(Page(64, 64), Segment(1, SymbolDictionary, BlankSymbol()), Segment(2, TextRegion, text, [1]));

        using Raster<Gray8> page = Raster.Load<Gray8>(file);
        Assert.Equal(new Gray8(255), page.GetPixel(0, 0));
    }

    [Fact]
    public void SymbolsReferredToManyTimesAreCountedBeforeTheyAreListed()
    {
        byte[] file = Build(
            Page(64, 64),
            Segment(1, SymbolDictionary, ZeroWidthSymbols(10_000)),
            Segment(2, SymbolDictionary, Dictionary(0, 0, []), [.. Enumerable.Repeat((byte)1, 1000)]),
            Segment(3, TextRegion, EmptyText(), [2]));
        EgamiContext context = Limited(limits => limits with { MaxTotalBytes = 4 << 20 });

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<LimitExceededException>(() => Raster.Load(file, context));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 32 << 20);
    }

    [Fact]
    public void EmptySymbolsCountTheMemoryTheyTake()
    {
        byte[] file = Build(Page(64, 64), Segment(1, SymbolDictionary, ZeroWidthSymbols(100_000)), Segment(3, TextRegion, EmptyText(), [1]));
        EgamiContext context = Limited(limits => limits with { MaxTotalBytes = 4 << 20 });

        Assert.Throws<LimitExceededException>(() => Raster.Load(file, context));
    }

    [Fact]
    public void AggregateSymbolsDoNotCopyTheSymbolListForEachSymbol()
    {
        const int symbols = 8000;
        byte[] file = Build(
            Page(64, 64),
            Segment(1, SymbolDictionary, OneByOneSymbol()),
            Segment(2, SymbolDictionary, RefinedSymbols(symbols), [1]),
            Segment(3, TextRegion, EmptyText(), [2]));

        long before = GC.GetAllocatedBytesForCurrentThread();
        using Raster page = Raster.Load(file);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 32 << 20);
        Assert.Empty(page.Metadata.Warnings);
    }

    [Fact]
    public void SymbolInstancesCountThePixelsTheyDraw()
    {
        const int instances = 2000;
        byte[] data = Arithmetic((mq, integers) =>
        {
            integers[0].Encode(mq, 0); // STRIPT
            for (int i = 0; i < instances; i++)
            {
                integers[0].Encode(mq, 0); // DT
                integers[1].Encode(mq, 0); // DFS
                integers[2].EncodeOob(mq);
            }
        });

        // Arithmetic, no refinement, one strip, top left reference corner.
        byte[] text = [.. Region(64, 64, 0, 0), 0x00, 0x10, .. BigEndian(instances), .. data];
        byte[] file = Build(Page(64, 64), Segment(1, SymbolDictionary, BlankSymbol()), Segment(2, TextRegion, text, [1]));
        EgamiContext context = Limited(limits => limits with { MaxPixels = 1 << 16 });

        Assert.Throws<LimitExceededException>(() => Raster.Load(file, context));
        using Raster page = Raster.Load(file);
        Assert.Empty(page.Metadata.Warnings);
    }

    [Fact]
    public void HalftonePatternsCountThePixelsTheyDraw()
    {
        // Two patterns of 64 x 64 in one MMR bitmap of all white rows, and a grid of 100 x 100 cells all at the origin.
        byte[] patterns = [1, 64, 64, 0, 0, 0, 1, .. Enumerable.Repeat((byte)0xFF, 24)];
        byte[] halftone = [.. Region(64, 64, 0, 0), 1, .. BigEndian(100), .. BigEndian(100), .. new byte[12], .. Enumerable.Repeat((byte)0xFF, 2000)];
        byte[] file = Build(Page(64, 64), Segment(1, PatternDictionary, patterns), Segment(2, HalftoneRegion, halftone, [1]));
        EgamiContext context = Limited(limits => limits with { MaxPixels = 1 << 16 });

        Assert.Throws<LimitExceededException>(() => Raster.Load(file, context));
        using Raster page = Raster.Load(file);
        Assert.Empty(page.Metadata.Warnings);
    }

    private static EgamiContext Limited(Func<SafetyLimits, SafetyLimits> limits)
    {
        return EgamiContext.Default with { Limits = limits(SafetyLimits.Default) };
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

    private static byte[] Page(int width, int height, byte flags = 0)
    {
        return Segment(0, 48, [.. BigEndian(width), .. BigEndian(height), .. new byte[8], flags, 0, 0]);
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

    /// <summary>A text region of no instances: only the first strip's position is coded.</summary>
    private static byte[] EmptyText() => [.. Region(8, 8, 0, 0), 0, 0, 0, 0, 0, 0, .. Arithmetic((mq, integers) => integers[0].Encode(mq, 0))];

    /// <summary>A Huffman symbol dictionary of the standard tables, exporting all it creates.</summary>
    private static byte[] Dictionary(int created, int exported, byte[] coded)
    {
        // With nothing created, only the export runs: none of 0 symbols, then the inputs.
        byte[] data = created > 0 ? coded : Bits("00000" + "00000");
        return [0, 1, .. BigEndian(exported), .. BigEndian(created), .. data];
    }

    private static byte[] ZeroWidthSymbols(int count)
    {
        // Height 1, then every width 0, out of band, an empty collective bitmap, and export runs of 0 and all.
        string bits = "0" + new string('0', count) + "111111" + "00000" + Pad(1 + count + 6 + 5) + "00000" + Run(count);
        return Dictionary(count, count, Bits(bits));
    }

    private static byte[] BlankSymbol()
    {
        // Height 64, width 64, an uncompressed collective bitmap of white.
        string head = "11110" + Value(64 - 12, 6) + "11110" + Value(64 - 11, 6) + "111111" + "00000";
        byte[] coded = [.. Bits(head + Pad(head.Length)), .. new byte[512], .. Bits("00000" + Run(1))];
        return Dictionary(1, 1, coded);
    }

    private static byte[] OneByOneSymbol()
    {
        string head = "0" + "10" + "111111" + "00000";
        byte[] coded = [.. Bits(head + Pad(head.Length)), 0, .. Bits("00000" + Run(1))];
        return Dictionary(1, 1, coded);
    }

    /// <summary>An arithmetic dictionary that refines its one input symbol into <paramref name="count"/> new ones of 1 x 1.</summary>
    private static byte[] RefinedSymbols(int count)
    {
        int codeLength = 32 - int.LeadingZeroCount(count);
        Jbig2SymbolIdEncoder id = new(codeLength);
        byte pixel = 0;
        byte[] data = Arithmetic((mq, integers) =>
        {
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
        });

        // SDREFAGG with refinement template 1, so there are no adaptive pixels to write; generic template 2.
        return [0x18, 0x02, 2, 0xFF, .. BigEndian(count), .. BigEndian(count), .. data];
    }

    private static byte[] Arithmetic(Action<MqEncoder, Jbig2IntegerEncoder[]> encode)
    {
        using MemoryStream output = new();
        MqEncoder mq = new(output);
        encode(mq, [new(), new(), new(), new(), new(), new()]);
        mq.Flush();
        return output.ToArray();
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
