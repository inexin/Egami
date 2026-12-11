using BenchmarkDotNet.Attributes;

using Egami.Fonts;

namespace Egami.Fonts.Benchmarks;

/// <summary>
/// Subsets of the committed test fonts for a line of text: a CFF2 instance and variable subset, a CFF font with and without hints, and a TrueType
/// font, a TrueType variable font's instance and its variable subset, each with its layout tables; and AdobeBlank2, whose
/// format 13 cmap maps 1.1 million code points to one glyph, subset by glyph id and for the text.
/// </summary>
[MemoryDiagnoser]
public class SubsetBenchmarks
{
    private const string Text = "The quick brown fox jumps over the lazy dog. Sphinx of black quartz, judge my vow! 0123456789";

    private Typeface _serifAt800 = null!;
    private Typeface _serif = null!;
    private Typeface _source = null!;
    private int[] _characters = [];
    private ushort[] _serifGlyphs = [];
    private ushort[] _sourceGlyphs = [];
    private Typeface _noto = null!;
    private Typeface _notoVariable = null!;
    private ushort[] _notoGlyphs = [];
    private ushort[] _notoVariableGlyphs = [];
    private Typeface _blank = null!;
    private ushort[] _blankGlyphs = [];

    [GlobalSetup]
    public void Setup()
    {
        string fonts = Path.Combine(Root(), "tests", "fonts");
        _serif = Typeface.FromFile(Path.Combine(fonts, "derived", "SourceSerif4-VF-subset.otf"));
        _serifAt800 = _serif.WithVariations(FontVariation.Weight(800));
        _source = Typeface.FromFile(Path.Combine(fonts, "SourceSans3-Regular.otf"));
        _characters = [.. Text.Distinct().Select(c => (int)c)];
        _serifGlyphs = [.. _characters.Select(c => _serifAt800.GetGlyph(c))];
        _sourceGlyphs = [.. _characters.Select(c => _source.GetGlyph(c))];
        _noto = Typeface.FromFile(Path.Combine(fonts, "NotoSans-Regular.ttf"));
        _notoVariable = Typeface.FromFile(Path.Combine(fonts, "derived", "NotoSans-VF-subset.ttf"));
        _notoGlyphs = [.. _characters.Select(c => _noto.GetGlyph(c))];
        _notoVariableGlyphs = [.. _characters.Select(c => _notoVariable.GetGlyph(c))];
        _blank = Typeface.FromFile(Path.Combine(fonts, "harfbuzz", "in-house", "fonts", "AdobeBlank2.ttf"));
        _blankGlyphs = [.. FontSubsetter.GlyphsFor(_blank, _characters)];
    }

    /// <summary>A CFF2 face's static instance, with its layout tables.</summary>
    [Benchmark]
    public int Cff2Instance() => FontSubsetter.Subset(_serifAt800, _serifGlyphs, new SubsetOptions { Characters = _characters, LayoutClosure = true }).Data.Length;

    /// <summary>The same face's subset with its axes kept.</summary>
    [Benchmark]
    public int Cff2Variable() => FontSubsetter.Subset(_serif, _serifGlyphs, new SubsetOptions { Characters = _characters, LayoutClosure = true, KeepVariations = true }).Data.Length;

    [Benchmark]
    public int Cff() => FontSubsetter.Subset(_source, _sourceGlyphs).Data.Length;

    [Benchmark]
    public int CffWithoutHints() => FontSubsetter.Subset(_source, _sourceGlyphs, new SubsetOptions { DropHinting = true }).Data.Length;

    [Benchmark]
    public int TrueType() => FontSubsetter.Subset(_noto, _notoGlyphs, new SubsetOptions { Characters = _characters, LayoutClosure = true }).Data.Length;

    /// <summary>A TrueType variable face's static instance at weight 700.</summary>
    [Benchmark]
    public int TrueTypeInstance() => FontSubsetter.Subset(_notoVariable, _notoVariableGlyphs, new SubsetOptions { Characters = _characters, LayoutClosure = true, Variations = [FontVariation.Weight(700)] }).Data.Length;

    /// <summary>The same face's subset with its axes kept.</summary>
    [Benchmark]
    public int TrueTypeVariable() => FontSubsetter.Subset(_notoVariable, _notoVariableGlyphs, new SubsetOptions { Characters = _characters, LayoutClosure = true, KeepVariations = true }).Data.Length;

    /// <summary>The same face's subset with weight pinned at 700 and width kept, a partial instance.</summary>
    [Benchmark]
    public int TrueTypePinned() => FontSubsetter.Subset(_notoVariable, _notoVariableGlyphs, new SubsetOptions { Characters = _characters, LayoutClosure = true, KeepVariations = true, Variations = [FontVariation.Weight(700)] }).Data.Length;

    /// <summary>The CFF2 face's subset with weight pinned at 700 and optical size kept.</summary>
    [Benchmark]
    public int Cff2Pinned() => FontSubsetter.Subset(_serif, _serifGlyphs, new SubsetOptions { Characters = _characters, LayoutClosure = true, KeepVariations = true, Variations = [FontVariation.Weight(700)] }).Data.Length;

    /// <summary>AdobeBlank2's glyphs by id: the subset keeps every one of the 1.1 million mapped code points.</summary>
    [Benchmark]
    public int HugeCmap() => FontSubsetter.Subset(_blank, _blankGlyphs).Data.Length;

    /// <summary>AdobeBlank2's subset for the text.</summary>
    [Benchmark]
    public int HugeCmapText() => FontSubsetter.Subset(_blank, _blankGlyphs, new SubsetOptions { Characters = _characters }).Data.Length;

    private static string Root()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Egami.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
