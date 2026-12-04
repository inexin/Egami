using BenchmarkDotNet.Attributes;

using Egami.Fonts.Unicode;

namespace Egami.Fonts.Benchmarks;

/// <summary>The three UAX #29 walks over one whole UDHR text, so their costs per character compare directly.</summary>
[MemoryDiagnoser]
public class SegmentationBenchmarks
{
    private string _text = null!;

    [GlobalSetup]
    public void Setup()
    {
        string root = LayoutBenchmarks.Root();
        _text = File.ReadAllText(Path.Combine(root, "tests", "reference", "shaping", "texts", "english.txt"));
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
}
