using System.Globalization;
using System.Text;

using Egami.Fonts.Unicode;

namespace Egami.Fonts.Tests.Unicode;

/// <summary>Unicode's segmentation conformance files pass in full; script runs follow UAX #24.</summary>
public sealed class SegmentationTests
{
    [Fact]
    public void GraphemeBreakTestPasses()
    {
        int cases = 0;
        List<string> failures = [];
        foreach ((string text, List<int> expected, string line) in Cases("GraphemeBreakTest.txt.gz"))
        {
            cases++;
            List<int> actual = [0];
            foreach (TextSegment g in TextSegmenter.Graphemes(text))
            {
                actual.Add(g.End);
            }

            List<int> queried = [.. Enumerable.Range(0, text.Length + 1).Where(i => TextSegmenter.IsGraphemeBoundary(text, i))];
            if (!actual.SequenceEqual(expected) || !queried.SequenceEqual(expected))
            {
                failures.Add($"{line}: got {string.Join(',', actual)} and {string.Join(',', queried)}, expected {string.Join(',', expected)}");
            }
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures.Take(20)));
        Assert.True(cases > 700, $"Only {cases} cases ran.");
    }

    [Fact]
    public void WordBreakTestPasses()
    {
        int cases = 0;
        List<string> failures = [];
        foreach ((string text, List<int> expected, string line) in Cases("WordBreakTest.txt.gz"))
        {
            cases++;
            List<int> actual = [0];
            foreach (TextSegment w in TextSegmenter.Words(text))
            {
                actual.Add(w.End);
            }

            if (!actual.SequenceEqual(expected))
            {
                failures.Add($"{line}: got {string.Join(',', actual)}, expected {string.Join(',', expected)}");
            }
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures.Take(20)));
        Assert.True(cases > 1800, $"Only {cases} cases ran.");
    }

    [Fact]
    public void SentenceBreakTestPasses()
    {
        int cases = 0;
        List<string> failures = [];
        foreach ((string text, List<int> expected, string line) in Cases("SentenceBreakTest.txt.gz"))
        {
            cases++;
            List<int> actual = [0];
            foreach (TextSegment s in TextSegmenter.Sentences(text))
            {
                actual.Add(s.End);
            }

            List<int> queried = [.. Enumerable.Range(0, text.Length + 1).Where(i => TextSegmenter.IsSentenceBoundary(text, i))];
            if (!actual.SequenceEqual(expected) || !queried.SequenceEqual(expected))
            {
                failures.Add($"{line}: got {string.Join(',', actual)} and {string.Join(',', queried)}, expected {string.Join(',', expected)}");
            }
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures.Take(20)));
        Assert.True(cases > 500, $"Only {cases} cases ran.");
    }

    [Theory]
    [InlineData("Hello there. How are you? Fine!", "Hello there. |How are you? |Fine!")]
    [InlineData("He said \"Stop.\" Then left.", "He said \"Stop.\" |Then left.")]
    [InlineData("See e.g. the list. Done", "See e.g. the list. |Done")]
    [InlineData("Version 1.5 is out.", "Version 1.5 is out.")]
    [InlineData("The U.S.A. is big.", "The U.S.A. is big.")]
    [InlineData("One.\r\nTwo\nThree", "One.\r\n|Two\n|Three")]
    [InlineData("Wait...   what?!  Yes.)  No", "Wait...   what?!  |Yes.)  |No")]
    [InlineData("\u3053\u308C\u3002\u305D\u308C\u3002", "\u3053\u308C\u3002|\u305D\u308C\u3002")]
    [InlineData("a.\u0301 b", "a.\u0301 b")]
    [InlineData("\u0301.A", "\u0301.|A")]
    public void SentencesFollowTheDefaultRules(string text, string expected)
    {
        List<string> sentences = [];
        List<int> starts = [];
        foreach (TextSegment s in TextSegmenter.Sentences(text))
        {
            sentences.Add(text.Substring(s.Start, s.Length));
            starts.Add(s.Start);
        }

        Assert.Equal(expected, string.Join('|', sentences));
        for (int i = 0; i <= text.Length; i++)
        {
            Assert.Equal(i == text.Length || starts.Contains(i), TextSegmenter.IsSentenceBoundary(text, i));
        }
    }

    [Fact]
    public void LongCloseAndSpaceRunsWalkInLinearTime()
    {
        // Rule SB8 looks past closing punctuation and spaces; the look-ahead is kept, so a long run is scanned once.
        string text = "a." + new string(')', 100_000) + new string(' ', 100_000) + "1b";
        int count = 0;
        foreach (TextSegment _ in TextSegmenter.Sentences(text))
        {
            count++;
        }

        Assert.Equal(1, count);
    }

    [Fact]
    public void SentenceWalkAllocatesNothing()
    {
        string text = "Hello there. How are you? \u201CFine.\u201D  e.g. this one.\r\nAnd \uD83D\uDE00 this! The end";

        int Count()
        {
            int n = 0;
            foreach (TextSegment s in TextSegmenter.Sentences(text))
            {
                n += s.Length;
            }

            return n + (TextSegmenter.IsSentenceBoundary(text, 13) ? 1 : 0);
        }

        Count();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int count = Count();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(text.Length + 1, count);
    }

    [Fact]
    public void LoneSurrogatesInSentences()
    {
        // Unpaired surrogates are Other, one code point each; a pair is one code point.
        string text = "a\uD800. B\uDC00. C\uD83D\uDE00. D";
        List<TextSegment> sentences = [];
        foreach (TextSegment s in TextSegmenter.Sentences(text))
        {
            sentences.Add(s);
        }

        Assert.Equal([new(0, 4), new(4, 4), new(8, 5), new(13, 1)], sentences);
        for (int i = 0; i <= text.Length; i++)
        {
            Assert.Equal(i is 0 or 4 or 8 or 13 or 14, TextSegmenter.IsSentenceBoundary(text, i));
        }
    }

    [Theory]
    [InlineData("en", "Mr. Smith is here. He left.", "Mr. Smith is here. |He left.")]
    [InlineData("en", "Bring pens, paper, etc. Then go.", "Bring pens, paper, etc. |Then go.")]
    [InlineData("en", "Bring pens, paper, Etc. Then go.", "Bring pens, paper, Etc. Then go.")]
    [InlineData("en", "HMr. Smith", "HMr. |Smith")]
    [InlineData("en", "Ask Mr.\nSmith", "Ask Mr.\n|Smith")]
    [InlineData("en", "Ask (Mr.) Smith. Go", "Ask (Mr.) Smith. |Go")]
    [InlineData("en-US", "Mr.  Smith", "Mr.  Smith")]
    [InlineData("de", "Siehe Hr. Meier. Er kommt.", "Siehe Hr. Meier. |Er kommt.")]
    [InlineData("de", "Viele Tiere, z. B. Katzen. Sie schlafen.", "Viele Tiere, z. B. Katzen. |Sie schlafen.")]
    [InlineData("de-AT", "Nr. Fünf. Gut.", "Nr. Fünf. |Gut.")]
    [InlineData("fr", "M. Dupont est là. Il part.", "M. Dupont est là. |Il part.")]
    [InlineData("es", "La Sra. García vino. Se fue.", "La Sra. García vino. |Se fue.")]
    [InlineData("ja", "Mr. Smith", "Mr. |Smith")]
    public void AbbreviationsKeepSentencesTogether(string language, string text, string expected)
    {
        SentenceAbbreviations abbreviations = SentenceAbbreviations.ForLanguage(language);
        Assert.Equal(expected, Split(text, abbreviations));
    }

    [Fact]
    public void AnEntryWithSpacesKeepsItsInnerBoundary()
    {
        // "n. " is followed by an uppercase letter, a UAX #29 boundary; the entry "n. Chr." runs on past it, so it is dropped.
        SentenceAbbreviations list = SentenceAbbreviations.Create(["n. Chr."]);
        Assert.Equal("Im Jahr 9 n. Chr. Rom fiel.", Split("Im Jahr 9 n. Chr. Rom fiel.", list));
        Assert.Equal("Ein n. |Bild.", Split("Ein n. Bild.", list));
    }

    [Fact]
    public void CustomListsAndWith()
    {
        SentenceAbbreviations own = SentenceAbbreviations.Create(["Art.", "Para.", "Art."]);
        Assert.Equal(["Art.", "Para."], own.Entries);
        Assert.Equal("See Art. Five. |Done", Split("See Art. Five. Done", own));
        Assert.Equal("See Art. |Five. |Done", Split("See Art. Five. Done", null));

        SentenceAbbreviations english = SentenceAbbreviations.ForLanguage("en");
        SentenceAbbreviations more = english.With(["Art."]);
        Assert.Equal(english.Entries.Count + 1, more.Entries.Count);
        Assert.DoesNotContain("Art.", english.Entries);
        Assert.Equal("Mr. Art. Smith", Split("Mr. Art. Smith", more));

        Assert.Throws<ArgumentNullException>(() => SentenceAbbreviations.Create(null!));
        Assert.Throws<ArgumentException>(() => SentenceAbbreviations.Create([""]));
        Assert.Throws<ArgumentNullException>(() => SentenceAbbreviations.ForLanguage(null!));
    }

    [Fact]
    public void LanguagesFallBackToTheirBaseList()
    {
        Assert.Equal(["de", "en", "es", "fr", "it", "pt", "ru"], SentenceAbbreviations.Languages.Order());
        Assert.Same(SentenceAbbreviations.ForLanguage("en"), SentenceAbbreviations.ForLanguage("en-GB"));
        Assert.Same(SentenceAbbreviations.ForLanguage("en"), SentenceAbbreviations.ForLanguage("EN_us"));
        Assert.Same(SentenceAbbreviations.ForLanguage("pt"), SentenceAbbreviations.ForLanguage("pt-Latn-BR"));
        Assert.Same(SentenceAbbreviations.None, SentenceAbbreviations.ForLanguage("ja"));
        Assert.Same(SentenceAbbreviations.None, SentenceAbbreviations.ForLanguage(""));
        Assert.Empty(SentenceAbbreviations.None.Entries);
        Assert.Equal(151, SentenceAbbreviations.ForLanguage("en").Entries.Count);
        Assert.Equal(241, SentenceAbbreviations.ForLanguage("de").Entries.Count);
        Assert.Contains("Mr.", SentenceAbbreviations.ForLanguage("en").Entries);
    }

    [Fact]
    public void NoAbbreviationsGiveUax29Sentences()
    {
        foreach ((string text, List<int> expected, string line) in Cases("SentenceBreakTest.txt.gz"))
        {
            List<int> none = [0];
            foreach (TextSegment s in TextSegmenter.Sentences(text, SentenceAbbreviations.None))
            {
                none.Add(s.End);
            }

            List<int> nulls = [0];
            foreach (TextSegment s in TextSegmenter.Sentences(text, null))
            {
                nulls.Add(s.End);
            }

            Assert.True(none.SequenceEqual(expected) && nulls.SequenceEqual(expected), line);
            for (int i = 0; i <= text.Length; i++)
            {
                Assert.Equal(expected.Contains(i), TextSegmenter.IsSentenceBoundary(text, i, SentenceAbbreviations.None));
            }
        }
    }

    [Fact]
    public void AbbreviationBoundariesAgreeWithTheEnumerator()
    {
        string text = "Mr. Smith, Etc. and z. B. this. Hr. Meier!  Nr. 5? Mrs. Jones.\r\nMr.\nX. etc. Done";
        foreach (string language in SentenceAbbreviations.Languages)
        {
            SentenceAbbreviations list = SentenceAbbreviations.ForLanguage(language);
            HashSet<int> starts = [text.Length];
            foreach (TextSegment s in TextSegmenter.Sentences(text, list))
            {
                starts.Add(s.Start);
            }

            for (int i = 0; i <= text.Length; i++)
            {
                Assert.Equal(starts.Contains(i), TextSegmenter.IsSentenceBoundary(text, i, list));
            }
        }
    }

    [Fact]
    public void AbbreviationWalkAllocatesNothing()
    {
        string text = "Mr. Smith is here. How are you? \u201CFine.\u201D  e.g. this one.\r\nAnd Mrs. Jones! The end";
        SentenceAbbreviations english = SentenceAbbreviations.ForLanguage("en");

        int Count(SentenceAbbreviations? list)
        {
            int n = 0;
            foreach (TextSegment s in TextSegmenter.Sentences(text, list))
            {
                n += s.Length;
            }

            return n + (TextSegmenter.IsSentenceBoundary(text, 13, list) ? 1 : 0);
        }

        Count(english);
        foreach (SentenceAbbreviations? list in new[] { null, SentenceAbbreviations.None, english })
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            int count = Count(list);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Equal(text.Length, count);
        }
    }

    private static string Split(string text, SentenceAbbreviations? abbreviations)
    {
        List<string> sentences = [];
        List<int> starts = [];
        foreach (TextSegment s in TextSegmenter.Sentences(text, abbreviations))
        {
            sentences.Add(text.Substring(s.Start, s.Length));
            starts.Add(s.Start);
        }

        for (int i = 0; i <= text.Length; i++)
        {
            Assert.Equal(i == text.Length || starts.Contains(i), TextSegmenter.IsSentenceBoundary(text, i, abbreviations));
        }

        return string.Join('|', sentences);
    }

    [Fact]
    public void EmptyTextHasNoSegments()
    {
        Assert.False(TextSegmenter.Graphemes("").MoveNext());
        Assert.False(TextSegmenter.Words("").MoveNext());
        Assert.False(TextSegmenter.Sentences("").MoveNext());
        Assert.True(TextSegmenter.IsSentenceBoundary("", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextSegmenter.IsSentenceBoundary("ab", 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextSegmenter.IsSentenceBoundary("ab", -1));
        Assert.True(TextSegmenter.IsGraphemeBoundary("", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextSegmenter.IsGraphemeBoundary("ab", 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextSegmenter.IsGraphemeBoundary("ab", -1));
    }

    [Fact]
    public void LoneSurrogatesAreOneClusterEach()
    {
        string text = "a\uD800b\uDC00";
        List<TextSegment> graphemes = [];
        foreach (TextSegment g in TextSegmenter.Graphemes(text))
        {
            graphemes.Add(g);
        }

        Assert.Equal([new(0, 1), new(1, 1), new(2, 1), new(3, 1)], graphemes);
        Assert.False(TextSegmenter.IsGraphemeBoundary("\uD83D\uDE00", 1));
    }

    [Theory]
    [InlineData("Hello, world", "Latn:0:12")]
    [InlineData("123 abc", "Latn:0:7")]
    [InlineData("123 ...", "Zyyy:0:7")]
    [InlineData("abc \u05D0\u05D1\u05D2 def", "Latn:0:4 Hebr:4:4 Latn:8:3")]
    [InlineData("abc (\u05D0\u05D1\u05D2) def", "Latn:0:5 Hebr:5:3 Latn:8:5")]
    [InlineData("\u0915\u093F\u0964 \u0915", "Deva:0:5")]
    [InlineData("\u0995\u0964", "Beng:0:2")]
    [InlineData("\u65E5\u672C\u3001\u3072\u3089\u304C\u306A", "Hani:0:3 Hira:3:4")]
    [InlineData("\u0627\u0644\u0639\u0631\u0628\u064A\u0629 123", "Arab:0:11")]
    [InlineData("a\u0301b", "Latn:0:3")]
    [InlineData("\u0301", "Zyyy:0:1")]
    public void ScriptRunsFollowUax24(string text, string expected)
    {
        List<ScriptRun> runs = [];
        ScriptItemizer.Itemize(text, runs);
        string actual = string.Join(' ', runs.Select(r => $"{r.Script.Code}:{r.Start}:{r.Length}"));
        Assert.Equal(expected, actual);
    }

    private static IEnumerable<(string Text, List<int> Boundaries, string Line)> Cases(string file)
    {
        foreach (string raw in UnicodeFiles.Lines(file))
        {
            string line = raw.Split('#')[0].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            StringBuilder text = new();
            List<int> boundaries = [];
            foreach (string token in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (token == "\u00F7")
                {
                    boundaries.Add(text.Length);
                }
                else if (token != "\u00D7")
                {
                    text.Append(char.ConvertFromUtf32(int.Parse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
                }
            }

            yield return (text.ToString(), boundaries, line);
        }
    }
}
