using System.Diagnostics;
using System.Reflection;
using System.Text;

using Egami.Formats.Extended.DjVu;
using Egami.Ocr;

namespace Egami.Formats.Extended.Tests.DjVu;

/// <summary>What a DjVu load counts, shares and bounds: annotations, the directory, hidden text and the JB2 mask.</summary>
public sealed class DjVuLimitTests
{
    private static EgamiContext Limited(SafetyLimits limits) => new() { Formats = TestImages.Context.Formats, Limits = limits };

    private static EgamiContext SmallMetadata => Limited(new SafetyLimits { MaxMetadataBytes = 1000 });

    private static byte[] Annotated(params byte[][] chunks) => DjVuWriter.Page(8, 8, chunks);

    private static byte[] Ant(string text) => DjVuWriter.Chunk("ANTa", Encoding.ASCII.GetBytes(text));

    [Fact]
    public void ALaterMetadataValueReplacesAnEarlierOne()
    {
        using Raster page = Raster.Load(Annotated(Ant("(metadata (a \"1\") (b \"2\") (a \"3\"))"), Ant("(metadata (c \"4\"))")), TestImages.Context);
        Assert.Equal([("b", "2"), ("a", "3"), ("c", "4")], page.Metadata.Text.Select(t => (t.Key, t.Value)));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyMetadataKeysReadInTimeThatGrowsWithTheirNumber()
    {
        StringBuilder text = new("(metadata");
        for (int i = 0; i < 60_000; i++)
        {
            text.Append("(k").Append(i).Append(" \"\")");
        }

        byte[] data = Annotated(Ant(text.Append(')').ToString()));
        Stopwatch watch = Stopwatch.StartNew();
        using Raster page = Raster.Load(data, TestImages.Context);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 3);
        Assert.Equal(60_000, page.Metadata.Text.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnnotationTextStaysWithinTheMetadataLimit(bool compressed)
    {
        byte[] text = Encoding.ASCII.GetBytes("(xmp \"" + new string('a', 3000) + "\")");
        byte[] chunk = compressed ? DjVuWriter.Chunk("ANTz", DjVuWriter.Bzz(text)) : DjVuWriter.Chunk("ANTa", text);
        Assert.Throws<LimitExceededException>(() => Raster.Load(Annotated(chunk), SmallMetadata));
    }

    [Fact]
    public void AnnotationChunksTogetherStayWithinTheMetadataLimit()
    {
        byte[][] chunks = [.. Enumerable.Range(0, 20).Select(i => Ant($"(metadata (k{i} \"{new string('v', 80)}\"))"))];
        Assert.Throws<LimitExceededException>(() => Raster.Load(Annotated(chunks), SmallMetadata));
    }

    [Fact]
    public void DirectoryEntriesAtOnePlaceShareOneChunkList()
    {
        byte[] form = DjVuWriter.PageForm(8, 8, [.. Enumerable.Repeat(DjVuWriter.Chunk("Xxxx", []), 100)]);
        byte[] data = DjVuWriter.Bundle([form], 200, _ => 0, i => $"p{i}");
        using EgamiInput input = new(new MemoryStream(data), TestImages.Context, default);
        DjVuDocument document = DjVuDocument.Open(input);
        Assert.Equal(200, document.Pages.Count);
        Assert.Same(document.Pages[0].Chunks(out _), document.Pages[199].Chunks(out _));
    }

    [Fact]
    public void TheChunkListsOfADocumentCountAgainstTheMemoryLimit()
    {
        byte[] form = DjVuWriter.PageForm(8, 8, [.. Enumerable.Repeat(DjVuWriter.Chunk("Xxxx", []), 1000)]);
        byte[] data = DjVuWriter.Bundle([.. Enumerable.Repeat(form, 100)], 100, i => i, i => $"p{i}");
        Assert.Throws<LimitExceededException>(() => DjVuFormat.ReadText(data, Limited(new SafetyLimits { MaxTotalBytes = 4 << 20 })));
    }

    private static byte[] TextForm(int length) => DjVuWriter.PageForm(8, 8, DjVuWriter.Chunk("TXTa", Text(new string('a', length))));

    /// <summary>A text chunk of the text and, after it, word zones that each cover all of it.</summary>
    private static byte[] Text(string text, int words = 0)
    {
        List<byte> data = [(byte)(text.Length >> 16), (byte)(text.Length >> 8), (byte)text.Length, .. Encoding.ASCII.GetBytes(text), 1];
        if (words > 0)
        {
            Zone(data, 1, 0, text.Length, words);
            for (int i = 0; i < words; i++)
            {
                Zone(data, 6, i == 0 ? 0 : -text.Length, text.Length, 0);
            }
        }

        return [.. data];

        static void Zone(List<byte> data, int type, int offset, int length, int children)
        {
            data.Add((byte)type);
            foreach (int value in (int[])[0, 0, 8, 8, offset])
            {
                data.Add((byte)((value + 0x8000) >> 8));
                data.Add((byte)value);
            }

            foreach (int value in (int[])[length, children])
            {
                data.AddRange([(byte)(value >> 16), (byte)(value >> 8), (byte)value]);
            }
        }
    }

    [Fact]
    public void PagesAtOnePlaceShareOneTextResult()
    {
        byte[] data = DjVuWriter.Bundle([TextForm(1000)], 300, _ => 0, i => $"p{i}");
        IReadOnlyList<OcrResult> pages = DjVuFormat.ReadText(data);
        Assert.Equal(300, pages.Count);
        Assert.Same(pages[0], pages[299]);
    }

    [Fact]
    public void TheTextOfAllPagesStaysWithinTheMemoryLimit()
    {
        byte[] data = DjVuWriter.Bundle([.. Enumerable.Repeat(TextForm(100_000), 30)], 30, i => i, i => $"p{i}");
        Assert.Throws<LimitExceededException>(() => DjVuFormat.ReadText(data, Limited(new SafetyLimits { MaxTotalBytes = 3 << 20 })));
    }

    [Fact]
    public void WordsThatCoverTheTextManyTimesOverAreLeftOut()
    {
        byte[] data = DjVuWriter.Page(8, 8, DjVuWriter.Chunk("TXTa", Text(new string('a', 32_000), 100)));
        Assert.Throws<CorruptDataException>(() => DjVuFormat.ReadText(data, options: new ReaderOptions { Recovery = RecoveryMode.Strict }));
        OcrResult page = Assert.Single(DjVuFormat.ReadText(data));
        Assert.InRange(page.Words.Sum(w => (long)w.Text.Length), 32_000, (4 * 32_000) + 1024);
    }

    private static byte[] Masked(int width, int height, byte[] jb2) => DjVuWriter.Page(width, height, DjVuWriter.Chunk("Sjbz", jb2));

    [Fact]
    public void AMaskThatDrawsFarMoreThanThePageIsDamaged()
    {
        DjVuWriter.Jb2 jb2 = new DjVuWriter.Jb2(512, 512).NewShape(512, 512);
        for (int i = 0; i < 1200; i++)
        {
            jb2.Repeat(512);
        }

        byte[] data = Masked(512, 512, jb2.End());
        CorruptDataException error = Assert.Throws<CorruptDataException>(() => Raster.Load(data, TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict }));
        Assert.Contains("far more", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ShapesWithAZeroSideTakeNoPixels()
    {
        DjVuWriter.Jb2 jb2 = new(8, 8);
        for (int i = 0; i < 200; i++)
        {
            jb2.KeptShape(0, 262_142).KeptShape(262_142, 0);
        }

        byte[] data = jb2.End();
        using EgamiInput input = new(new MemoryStream(data), TestImages.Context, default);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Jb2Decoder decoder = Jb2Decoder.Decode(data, 0, data.Length, false, _ => null, input);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Null(decoder.Problem);
        Assert.Equal(400, decoder.Library.Count);
        Assert.InRange(allocated, 0, 1 << 20);
    }

    [Fact]
    public void TheShapesAPageDrawsCountAgainstTheMemoryLimit()
    {
        DjVuWriter.Jb2 jb2 = new DjVuWriter.Jb2(8, 8).NewShape(1, 1);
        for (int i = 0; i < 100_000; i++)
        {
            jb2.Repeat(1);
        }

        using DjVuBook book = DjVuBook.Open(Masked(8, 8, jb2.End()), Limited(new SafetyLimits { MaxTotalBytes = 4 << 20 }));
        Assert.Throws<LimitExceededException>(() => book.ReadPage(0, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ACancelledTokenStopsAPageRead()
    {
        using DjVuBook book = DjVuBook.Open(Masked(8, 8, new DjVuWriter.Jb2(8, 8).NewShape(1, 1).End()));
        using CancellationTokenSource source = new();
        source.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => book.ReadPage(0, source.Token));
    }

    [Fact]
    public void ResetClearsOnlyTheNumberContextsInUse()
    {
        using EgamiInput input = new(new MemoryStream(), TestImages.Context, default);
        Jb2Number numbers = new(new DjVuBudget(input));
        ZpDecoder zp = new([0x35, 0x9A, 0x21, 0x77, 0x04, 0xC1, 0x5E, 0x08], 0, 8);
        for (int i = 0; i < 20; i++)
        {
            numbers.Decode(zp, Jb2Context.SymbolWidth, 0, 262142);
        }

        byte[] states = (byte[])typeof(Jb2Number).GetField("_states", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(numbers)!;
        Assert.Contains(states, s => s != 0);
        states[^1] = 7;

        numbers.Reset();

        // The contexts the reset forgets are cleared; the grown part no tree has reached is not touched.
        Assert.All(states[..^1], s => Assert.Equal(0, s));
        Assert.Equal(7, states[^1]);
    }

    [Fact]
    public void LinksResolveByIdNumberAndTitle()
    {
        byte[] form = DjVuWriter.PageForm(8, 8, Ant("(maparea \"#p1\" \"\" (rect 0 0 1 1)) (maparea \"#3\" \"\" (rect 0 0 1 1))"));
        byte[] data = DjVuWriter.Bundle([form], 4, _ => 0, i => $"p{i}");
        using DjVuBook book = DjVuBook.Open(data);
        using DjVuPage page = book.ReadPage(0, TestContext.Current.CancellationToken);
        Assert.Equal([1, 2], page.Links.Select(l => l.Page));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyBookmarksResolveInTimeThatGrowsWithTheirNumber()
    {
        const int Count = 30_000;
        List<byte> navigation = [(byte)(Count >> 8), unchecked((byte)Count)];
        for (int i = 0; i < Count; i++)
        {
            navigation.AddRange([0, 0, 0, 0, 0, 0, 2, (byte)'#', (byte)'x']);
        }

        byte[] data = DjVuWriter.Bundle([DjVuWriter.PageForm(8, 8)], Count, _ => 0, i => $"p{i}", [.. navigation]);
        Stopwatch watch = Stopwatch.StartNew();
        using DjVuBook book = DjVuBook.Open(data);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 2);
        Assert.Equal(Count, book.Bookmarks.Count);
    }
}
