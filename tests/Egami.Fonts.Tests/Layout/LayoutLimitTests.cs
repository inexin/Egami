using Egami.Fonts.Layout;

namespace Egami.Fonts.Tests.Layout;

/// <summary>Long lines, many paragraphs, soft hyphens at the end, line limits with balanced lines and shared kerning data.</summary>
public class LayoutLimitTests
{
    private static readonly ParagraphStyle s_style = ParagraphTests.Style("NotoSans-Regular.ttf");

    [Theory]
    [InlineData("a b\u00AD")]
    [InlineData("foo\u00AD")]
    public void ATextEndingInASoftHyphenKeepsItsLastBreakWithoutHyphens(string text)
    {
        TextLayout layout = Paragraph.Create(text, s_style with { Hyphens = Hyphens.None, MaxLines = 10 }).Layout(100);

        Assert.Single(layout.Lines);
        Assert.False(layout.DidExceed);
    }

    [Theory]
    [InlineData(2, null)]
    [InlineData(null, 60f)]
    public void BalancedLinesStopAtTheLimit(int? maxLines, float? maxHeight)
    {
        string text = LayoutReferences.Find("latin").Text[..140];
        ParagraphStyle style = s_style with { LineFill = LineFill.Balanced };
        Assert.InRange(Paragraph.Create(text, style).Layout(200).Lines.Count, 3, 6);

        TextLayout layout = Paragraph.Create(text, style with { MaxLines = maxLines, MaxHeight = maxHeight }).Layout(200);

        Assert.Equal(2, layout.Lines.Count);
        Assert.True(layout.DidExceed);
        Assert.True(layout.Lines[1].Ellipsized);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void EllipsizingALongWordTakesLinearTime()
    {
        Paragraph paragraph = Paragraph.Create(new string('a', 100_000) + " b", s_style with { MaxLines = 1 });
        var clock = System.Diagnostics.Stopwatch.StartNew();

        TextLayout layout = paragraph.Layout(100);

        Assert.True(layout.Lines[0].Ellipsized);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyParagraphsLayOutInLinearTime()
    {
        Paragraph paragraph = Paragraph.Create(new string('\n', 200_000), s_style);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        TextLayout layout = paragraph.Layout(600);

        Assert.True(layout.Lines.Count >= 200_000);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
    }

    [Fact]
    public void PairSetsAtOnePlaceAreReadOnce()
    {
        Typeface face = Typeface.FromMemory(MadeFonts.TrueType([[], MadeFonts.Triangle()], ("GPOS", Gpos(sets: 10_000, step: 0))));

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool kerned = face.HasKerning;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(kerned);
        Assert.InRange(allocated, 0, 1_000_000);
    }

    [Fact]
    public void OverlappingPairSetsShareOneBudget()
    {
        Typeface face = Typeface.FromMemory(
            MadeFonts.TrueType([[], MadeFonts.Triangle()], ("GPOS", Gpos(sets: 1000, step: 2))), 0, new FontLoadOptions { Strict = true });

        Assert.Throws<CorruptDataException>(() => face.HasKerning);
    }

    [Fact]
    public void AChildCountPastTheStatesIsInvalid()
    {
        var file = new Be().Tag("EHYP").U8(2).U8(0).U8(2).U8(3).U8(0).U8(2).U8(0x81).U8(0x02).U8(1);
        for (int i = 0; i < 256; i++)
        {
            file.U8(1);
        }

        file.U8(1).Add([0xFF, 0xFF, 0xFF, 0xFF, 0x07]).Zeros(8);

        Assert.Throws<InvalidDataException>(() => Hyphenator.Load(new MemoryStream(file.ToArray())));
    }

    [Fact]
    public void AWordDictionaryWithAnOutsizedGraphIsInvalid()
    {
        // One word, one unit long, and 16 MiB and two bytes of one-edge nodes.
        const int Length = (1 << 24) + 2;
        byte[] graph = new byte[Length];
        for (int i = 0; i < Length; i += 2)
        {
            graph[i] = 1;
            graph[i + 1] = 3;
        }

        Assert.Throws<InvalidDataException>(() => WordDictionary.Load(Edict(Length, graph)));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void AWordDictionaryThatSavesWithALargeGraphLoadsAgain()
    {
        // Long words that share next to nothing make a graph over 16 MiB that compresses as little as text does.
        var random = new Random(1);
        char[] letters = new char[200];
        string[] words = new string[50_000];
        for (int i = 0; i < words.Length; i++)
        {
            for (int c = 0; c < letters.Length; c++)
            {
                letters[c] = (char)(0x0E01 + random.Next(40));
            }

            words[i] = new string(letters);
        }

        WordDictionary dictionary = WordDictionary.FromWords(words);
        Assert.True(dictionary.Graph.GraphLength > 1 << 24, $"{dictionary.Graph.GraphLength}");
        using var file = new MemoryStream();
        dictionary.Save(file);
        file.Position = 0;

        WordDictionary loaded = WordDictionary.Load(file);

        Assert.Equal(dictionary.Count, loaded.Count);
        Assert.True(loaded.Contains(words[^1]));
    }

    [Fact]
    public void AWordDictionaryShorterThanItClaimsAllocatesLittle()
    {
        MemoryStream file = Edict(1 << 24, [1, 3]);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => WordDictionary.Load(file));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 2_000_000);
    }

    private static MemoryStream Edict(int length, byte[] graph)
    {
        var body = new Be().U8(1).U8(1).U8(1).U8(0x81).U8(0x1C);
        for (uint v = (uint)length; ; v >>= 7)
        {
            body.U8(v >= 0x80 ? (int)(v & 0x7F) | 0x80 : (int)v);
            if (v < 0x80)
            {
                break;
            }
        }

        body.Add(graph);
        var file = new MemoryStream();
        file.Write("EDCT"u8);
        file.WriteByte(1);
        using (var deflate = new System.IO.Compression.DeflateStream(file, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            deflate.Write(body.ToArray());
        }

        file.Position = 0;
        return file;
    }

    // A kern pair positioning lookup whose pair sets all have 2,000 pairs, each set <paramref name="step"/> bytes after the last.
    private static byte[] Gpos(int sets, int step)
    {
        const int Pairs = 2000;
        var w = new Be().U16(1).U16(0).U16(10).U16(30).U16(44);
        w.U16(1).Tag("DFLT").U16(8).U16(4).U16(0).U16(0).U16(0xFFFF).U16(1).U16(0);
        w.U16(1).Tag("kern").U16(8).U16(0).U16(1).U16(0);
        w.U16(1).U16(4).U16(2).U16(0).U16(1).U16(8);
        int coverage = 10 + (2 * sets);
        int firstSet = coverage + 6;
        w.U16(1).U16(coverage).U16(0).U16(0).U16(sets);
        for (int i = 0; i < sets; i++)
        {
            w.U16(firstSet + (i * step));
        }

        w.U16(1).U16(1).U16(1);
        for (int i = 0; i < Pairs + sets; i++)
        {
            w.U16(Pairs);
        }

        return w.Zeros(2 * Pairs).ToArray();
    }
}
