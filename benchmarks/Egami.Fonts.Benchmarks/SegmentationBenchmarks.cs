using BenchmarkDotNet.Attributes;

using Egami.Fonts.Unicode;

namespace Egami.Fonts.Benchmarks;

/// <summary>The three UAX #29 walks over one whole UDHR text, so their costs per character compare directly.</summary>
[MemoryDiagnoser]
public class SegmentationBenchmarks
{
    private string _text = null!;
    private SentenceAbbreviations _english = null!;
    private string _dense = null!;

    [GlobalSetup]
    public void Setup()
    {
        string root = LayoutBenchmarks.Root();
        _text = File.ReadAllText(Path.Combine(root, "tests", "reference", "shaping", "texts", "english.txt"));
        _english = SentenceAbbreviations.ForLanguage("en");
        _dense = string.Concat(Enumerable.Repeat("Mr. Smith met Mrs. Jones in Jan. last year. They said hi, Etc. Then left! ", 40));
    }

    [Benchmark]
    public int Graphemes()
    {
        int count = 0;
        foreach (TextSegment g in TextSegmenter.Graphemes(_text))
        {
            count += g.Length & 1;
        }

        return count;
    }

    [Benchmark(Baseline = true)]
    public int Words()
    {
        int count = 0;
        foreach (TextSegment w in TextSegmenter.Words(_text))
        {
            count += w.Length & 1;
        }

        return count;
    }

    [Benchmark]
    public int Sentences()
    {
        int count = 0;
        foreach (TextSegment s in TextSegmenter.Sentences(_text))
        {
            count += s.Length & 1;
        }

        return count;
    }

    /// <summary>The sentence walk with CLDR's English abbreviations (loaded in setup), against <see cref="Sentences"/>.</summary>
    [Benchmark]
    public int SentencesWithAbbreviations()
    {
        int count = 0;
        foreach (TextSegment s in TextSegmenter.Sentences(_text, _english))
        {
            count += s.Length & 1;
        }

        return count;
    }

    /// <summary>Text dense with abbreviations and boundaries, by Unicode's rules alone.</summary>
    [Benchmark]
    public int DenseSentences()
    {
        int count = 0;
        foreach (TextSegment s in TextSegmenter.Sentences(_dense))
        {
            count += s.Length & 1;
        }

        return count;
    }

    /// <summary>The same dense text with CLDR's English abbreviations.</summary>
    [Benchmark]
    public int DenseSentencesWithAbbreviations()
    {
        int count = 0;
        foreach (TextSegment s in TextSegmenter.Sentences(_dense, _english))
        {
            count += s.Length & 1;
        }

        return count;
    }
}
