using System.Security.Cryptography;

using Egami.Fonts.Shaping;

namespace Egami.Fonts.Tests;

/// <summary>
/// SubsetOptions.KeepVariations (2.7.10 PR 2): a variable TrueType face's subset keeps its axes, and at every position draws,
/// measures and shapes its kept glyphs as the full face does there. Each subset and its static instances are also written to
/// .cache/font-subsets for tools/fontref/check_subsets.py, with the positions in .cache/variable-subsets for
/// tools/fontref/check_variable_subsets.py, which compares fontTools' instancer with them.
/// </summary>
public sealed class VariableSubsetTests
{
    private const string Latin = "AVATAR Typography office fjord Wave To Yo P. 0123 1/2 $ € Tiếng Việt ǅemal";

    public static TheoryData<string> Fonts() =>
    [
        "derived/NotoSans-VF-subset.ttf",
        "derived/NotoSerif-VF-subset.ttf",
        "derived/NotoSans-avar2.ttf",
        "harfbuzz/in-house/fonts/NotoSans-VF.abc.ttf",
        "derived/SourceSans3-VF-subset.otf",
        "derived/SourceSerif4-VF-subset.otf",
        "../images/fuzz/cff2-seeds/sans-vf.otf",
        "harfbuzz/in-house/fonts/NotoSansCJK-VF.abc.otf",
    ];

    [Theory]
    [MemberData(nameof(Fonts))]
    public void KeptGlyphsDrawAndMeasureAsTheFullFaceEverywhere(string file)
    {
        Typeface face = TestFonts.Load(file);
        foreach (bool retain in (ReadOnlySpan<bool>)[false, true])
        {
            FontSubset subset = Subset(face, new SubsetOptions { KeepVariations = true, LayoutClosure = true, RetainGlyphIds = retain });
            Typeface written = subset.ToTypeface();
            Assert.True(written.IsVariable);
            Assert.Equal(face.VariationAxes, written.VariationAxes);
            Assert.Equal(face.NamedInstances.Count, written.NamedInstances.Count);
            foreach (FontVariation[] position in Positions(face))
            {
                Typeface full = face.WithVariations(position), cut = written.WithVariations(position);
                foreach ((ushort old, ushort now) in subset.GlyphMap)
                {
                    string where = $"{file} glyph {old} at {string.Join(", ", position)}";
                    Assert.True(full.GetAdvance(old) == cut.GetAdvance(now), $"{where}: advance {cut.GetAdvance(now)}, expected {full.GetAdvance(old)}");
                    Assert.True(full.GetLeftSideBearing(old) == cut.GetLeftSideBearing(now), $"{where}: bearing {cut.GetLeftSideBearing(now)}, expected {full.GetLeftSideBearing(old)}");
                    var expected = new TextSink();
                    var actual = new TextSink();
                    full.GetGlyphOutline(old, expected);
                    cut.GetGlyphOutline(now, actual);
                    Assert.True(expected.Verbs.SequenceEqual(actual.Verbs), $"{where}: verbs differ");
                    for (int k = 0; k < expected.Ops.Count; k++)
                    {
                        Assert.True(expected.Ops[k].SequenceEqual(actual.Ops[k]), $"{where}: verb {k} differs");
                    }
                }

                // MVAR: the static instances' OS/2 and post values at the position.
                Typeface fullInstance = FontSubsetter.Subset(full, [0], new SubsetOptions { Variations = position }).ToTypeface();
                Typeface cutInstance = FontSubsetter.Subset(cut, [0], new SubsetOptions { Variations = position }).ToTypeface();
                Assert.Equal(fullInstance.TypoMetrics, cutInstance.TypoMetrics);
                Assert.Equal(fullInstance.HheaMetrics, cutInstance.HheaMetrics);
                Assert.Equal(fullInstance.Os2.XHeight, cutInstance.Os2.XHeight);
                Assert.Equal(fullInstance.Os2.CapHeight, cutInstance.Os2.CapHeight);
                Assert.Equal(fullInstance.Post.UnderlinePosition, cutInstance.Post.UnderlinePosition);
            }

            Write($"{Path.GetFileNameWithoutExtension(file)}-keepvar{(retain ? "-retain" : "")}{Extension(face)}", subset);
        }
    }

    [Theory]
    [MemberData(nameof(Fonts))]
    public void TheSubsetShapesAsTheFullFaceEverywhere(string file)
    {
        Typeface face = TestFonts.Load(file);
        FontSubset subset = Subset(face, new SubsetOptions { KeepVariations = true, LayoutClosure = true });
        Typeface written = subset.ToTypeface();
        foreach (FontVariation[] position in Positions(face))
        {
            GlyphBuffer full = Shape(face.WithVariations(position)), cut = Shape(written.WithVariations(position));
            ushort[] expected = [.. full.GlyphIds.ToArray().Select(g => subset.GlyphMap.TryGetValue(g, out ushort now) ? now : (ushort)0xFFFF)];
            Assert.Equal(expected, cut.GlyphIds.ToArray());
            Assert.Equal(full.Positions.ToArray(), cut.Positions.ToArray());
            Assert.Equal(full.Clusters.ToArray(), cut.Clusters.ToArray());
        }
    }

    /// <summary>The static instances fontTools' instancer is compared with, written next to the variable subset.</summary>
    [Theory]
    [MemberData(nameof(Fonts))]
    public void WritesStaticInstancesForFontTools(string file)
    {
        Typeface face = TestFonts.Load(file);
        string name = Path.GetFileNameWithoutExtension(file);
        FontSubset variable = Subset(face, new SubsetOptions { KeepVariations = true });
        string plain = $"{name}-keepvar-plain{Extension(face)}";
        Write(plain, variable);
        var lines = new List<string>();
        int n = 0;
        foreach (FontVariation[] position in Positions(face))
        {
            // The variable subset's own glyph ids, so fontTools instancing it lines up glyph for glyph.
            Typeface written = variable.ToTypeface();
            FontSubset instance = FontSubsetter.Subset(written, Enumerable.Range(0, written.GlyphCount).Select(g => (ushort)g), new SubsetOptions { RetainGlyphIds = true, Variations = position });
            string instanceName = $"{name}-keepvar-at{n++}{Extension(written)}";
            Write(instanceName, instance);
            lines.Add($"{plain}\t{instanceName}\t{string.Join(",", position.Select(v => $"{v.Axis}={v.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}"))}\ttests/fonts/{file}");
        }

        string dir = Path.Combine(TestFonts.Root, ".cache", "variable-subsets");
        Directory.CreateDirectory(dir);
        File.WriteAllLines(Path.Combine(dir, $"{name}.positions"), lines);
    }

    [Fact]
    public void TheSubsetIsSmallerAndKeepsTheVariationTables()
    {
        Typeface face = TestFonts.Load("derived/NotoSans-VF-subset.ttf");
        FontSubset subset = Subset(face, new SubsetOptions { KeepVariations = true, LayoutClosure = true });
        Typeface written = subset.ToTypeface();
        int size = TestFonts.Bytes("derived/NotoSans-VF-subset.ttf").Length;
        Assert.True(subset.Data.Length * 2 < size, $"{subset.Data.Length} of {size} bytes.");
        foreach (string tag in (string[])["fvar", "gvar", "HVAR", "STAT", "avar", "GDEF", "GPOS", "GSUB"])
        {
            Assert.Equal(face.TryGetTable(new FontTag(tag), out _), written.TryGetTable(new FontTag(tag), out _));
        }

        foreach (string tag in (string[])["gvar", "HVAR"])
        {
            face.TryGetTable(new FontTag(tag), out ReadOnlyMemory<byte> full);
            written.TryGetTable(new FontTag(tag), out ReadOnlyMemory<byte> cut);
            Assert.True(cut.Length < full.Length, $"{tag}: {cut.Length} of {full.Length} bytes.");
        }
    }

    [Fact]
    public void AStaticFaceIsTheSameEitherWay()
    {
        Typeface face = TestFonts.Load("NotoSans-Regular.ttf");
        Assert.Equal(Subset(face, new SubsetOptions { LayoutClosure = true }).Data.ToArray(), Subset(face, new SubsetOptions { LayoutClosure = true, KeepVariations = true }).Data.ToArray());
    }

    [Fact]
    public void TheFacesPositionIsIgnoredAndOtherAxesChangeNothing()
    {
        Typeface face = TestFonts.Load("derived/NotoSans-VF-subset.ttf");
        byte[] expected = Subset(face, new SubsetOptions { KeepVariations = true }).Data.ToArray();
        Assert.Equal(expected, Subset(face.WithVariations(FontVariation.Weight(700)), new SubsetOptions { KeepVariations = true }).Data.ToArray());
        Assert.Equal(expected, Subset(face, new SubsetOptions { KeepVariations = true, Variations = [new FontVariation(new FontTag("XXXX"), 3)] }).Data.ToArray());
    }

    [Fact]
    public void AnAxisPinnedAtItsDefaultGoes()
    {
        Typeface face = TestFonts.Load("derived/NotoSans-VF-subset.ttf");
        VariationAxis weight = face.VariationAxes.Single(a => a.Tag == new FontTag("wght"));
        Typeface written = Subset(face, new SubsetOptions { KeepVariations = true, Variations = [FontVariation.Weight(weight.Default)] }).ToTypeface();
        Assert.True(written.IsVariable);
        Assert.DoesNotContain(written.VariationAxes, a => a.Tag == weight.Tag);
        Assert.Equal(face.VariationAxes.Count - 1, written.VariationAxes.Count);
    }

    [Fact]
    public void AVariableCff2SubsetIsCff2AndNeedsSfntOutput()
    {
        Typeface face = TestFonts.Load("derived/SourceSans3-VF-subset.otf");
        Typeface written = Subset(face, new SubsetOptions { KeepVariations = true }).ToTypeface();
        Assert.True(written.IsVariable);
        Assert.True(written.TryGetTable(new FontTag("CFF2"), out _));
        Assert.False(written.TryGetTable(new FontTag("CFF "), out _));
        Assert.Throws<ArgumentException>(() => Subset(face, new SubsetOptions { KeepVariations = true, Format = SubsetFormat.BareCff }));
    }

    [Theory]
    [InlineData("derived/SourceSans3-VF-subset.otf")]
    [InlineData("derived/SourceSerif4-VF-subset.otf")]
    [InlineData("../images/fuzz/cff2-seeds/sans-vf.otf")]
    [InlineData("harfbuzz/in-house/fonts/NotoSansCJK-VF.abc.otf")]
    public void DroppedHintsLeaveCff2OutlinesAndBlendsAlone(string file)
    {
        Typeface face = TestFonts.Load(file);
        FontSubset hinted = Subset(face, new SubsetOptions { KeepVariations = true });
        FontSubset subset = Subset(face, new SubsetOptions { KeepVariations = true, DropHinting = true });
        Assert.True(subset.Data.Length < hinted.Data.Length, $"{subset.Data.Length} of {hinted.Data.Length} bytes.");
        Typeface written = subset.ToTypeface();
        foreach (FontVariation[] position in Positions(face))
        {
            Typeface full = face.WithVariations(position), cut = written.WithVariations(position);
            foreach ((ushort old, ushort now) in subset.GlyphMap)
            {
                var expected = new TextSink();
                var actual = new TextSink();
                full.GetGlyphOutline(old, expected);
                cut.GetGlyphOutline(now, actual);
                Assert.True(expected.Verbs.SequenceEqual(actual.Verbs), $"{file} glyph {old}: verbs differ");
                for (int k = 0; k < expected.Ops.Count; k++)
                {
                    Assert.True(expected.Ops[k].SequenceEqual(actual.Ops[k]), $"{file} glyph {old} at {string.Join(", ", position)}: verb {k} differs");
                }

                Assert.Equal(full.GetAdvance(old), cut.GetAdvance(now));
            }
        }
    }

    /// <summary>
    /// Without KeepVariations a variable face's subsets are those of main before it: static instances, at the default and at a
    /// position, with and without the layout closure (SHA-256, first 8 bytes); the hashes were updated once, for 2-byte glyf
    /// padding with a short loca and shared name strings.
    /// </summary>
    [Theory]
    [InlineData("derived/NotoSans-VF-subset.ttf", false, false, "66A4EE7A59EFB752")]
    [InlineData("derived/NotoSans-VF-subset.ttf", true, false, "FCA68042E451F914")]
    [InlineData("derived/NotoSans-VF-subset.ttf", true, true, "0A3DA34C9B4D3177")]
    [InlineData("derived/NotoSerif-VF-subset.ttf", true, true, "33C4588B55E88B29")]
    [InlineData("derived/NotoSans-avar2.ttf", true, true, "8C85817259C91601")]
    public void StaticSubsetsStayTheSame(string file, bool layout, bool bold, string hash)
    {
        Typeface face = TestFonts.Load(file);
        FontSubset subset = Subset(face, new SubsetOptions { LayoutClosure = layout, Variations = bold ? [FontVariation.Weight(700)] : null });
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(subset.Data.Span))[..16]);
    }

    /// <summary>The default, each axis's ends with the others at their defaults, and two inner points with every axis moved.</summary>
    private static IEnumerable<FontVariation[]> Positions(Typeface face)
    {
        IReadOnlyList<VariationAxis> axes = face.VariationAxes;
        yield return [];
        foreach (VariationAxis axis in axes)
        {
            yield return [new FontVariation(axis.Tag, axis.Min)];
            yield return [new FontVariation(axis.Tag, axis.Max)];
        }

        yield return [.. axes.Select(a => new FontVariation(a.Tag, a.Min + ((a.Default - a.Min) * 0.37f)))];
        yield return [.. axes.Select(a => new FontVariation(a.Tag, a.Default + ((a.Max - a.Default) * 0.61f)))];
    }

    private static FontSubset Subset(Typeface face, SubsetOptions options) =>
        FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, Latin.EnumerateRunes().Select(r => r.Value)), options with { Characters = null });

    private static GlyphBuffer Shape(Typeface face)
    {
        GlyphBuffer buffer = new();
        TextShaper.ShapeRun(Latin, 0, Latin.Length, new Font(face, face.UnitsPerEm) { OpticalSizing = OpticalSizing.None }, new RunProperties(), buffer);
        return buffer;
    }

    private static string Extension(Typeface face) => face.Outlines == FontOutlines.TrueType ? ".ttf" : ".otf";

    private static void Write(string name, FontSubset subset)
    {
        string dir = Path.Combine(TestFonts.Root, ".cache", "font-subsets");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, name), subset.Data.ToArray());
    }
}
