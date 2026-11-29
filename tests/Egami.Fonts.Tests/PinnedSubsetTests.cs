using Egami.Fonts.Shaping;

namespace Egami.Fonts.Tests;

/// <summary>
/// SubsetOptions.KeepVariations with Variations pinning some axes (2.7.10 PR 4): the subset keeps the other axes, and at every
/// position of them draws, measures and shapes its kept glyphs as the full face does at that position with the pins, within the
/// rounding a partly instanced font has. Pinning every axis gives the static instance.
/// </summary>
public sealed class PinnedSubsetTests
{
    private const string Latin = "AVATAR Typography office fjord Wave To Yo P. 0123 1/2 $ € Tiếng Việt ǅemal";

    // Each point of a partly instanced glyph is rounded once at the new default and once per tuple left, scaled.
    private const double Tolerance = 1.5;

    public static TheoryData<string> Fonts() =>
    [
        "derived/NotoSans-VF-subset.ttf",
        "derived/NotoSerif-VF-subset.ttf",
        "harfbuzz/in-house/fonts/NotoSans-VF.abc.ttf",
        "derived/SourceSans3-VF-subset.otf",
        "derived/SourceSerif4-VF-subset.otf",
        "harfbuzz/in-house/fonts/NotoSansCJK-VF.abc.otf",
    ];

    [Theory]
    [MemberData(nameof(Fonts))]
    public void KeptGlyphsDrawAndMeasureAsTheFullFaceAtThePins(string file)
    {
        Typeface face = TestFonts.Load(file);
        double worst = 0;
        foreach (FontVariation[] pins in Pins(face))
        {
            worst = Math.Max(worst, CheckDrawing(face, pins, file));
        }

        Console.WriteLine($"{file}: worst {worst}");
    }

    /// <summary>
    /// avar version 2 maps each axis from all of them: pinning works where the axes left stay at their defaults at the pins and the
    /// pinned axes do not move along the axes left, and says which axis stops it elsewhere.
    /// </summary>
    [Fact]
    public void Avar2PinsWhereTheMappingAllowsAndSaysWhyElsewhere()
    {
        const string file = "derived/NotoSans-avar2.ttf";
        Typeface face = TestFonts.Load(file);
        int pinned = 0, refused = 0;
        foreach (FontVariation[] pins in Pins(face))
        {
            try
            {
                CheckDrawing(face, pins, file);
                pinned++;
            }
            catch (NotSupportedException e)
            {
                Assert.Contains("avar version 2", e.Message, StringComparison.Ordinal);
                refused++;
            }
        }

        Assert.True(pinned > 0 && refused > 0, $"{pinned} pinned, {refused} refused");
    }

    /// <summary>A pinned CFF2 subset without hints is smaller and draws the same outlines, with no subroutines.</summary>
    [Fact]
    public void APinnedCff2SubsetDropsHintsAndInlinesSubroutines()
    {
        Typeface face = TestFonts.Load("derived/SourceSerif4-VF-subset.otf");
        FontVariation[] pins = [new FontVariation(new FontTag("opsz"), 20)];
        FontSubset hinted = Subset(face, new SubsetOptions { KeepVariations = true, Variations = pins });
        FontSubset unhinted = Subset(face, new SubsetOptions { KeepVariations = true, Variations = pins, DropHinting = true });
        Assert.True(unhinted.Data.Length < hinted.Data.Length, $"{unhinted.Data.Length} of {hinted.Data.Length} bytes.");
        Typeface a = hinted.ToTypeface(), b = unhinted.ToTypeface();
        Assert.Equal(0, a.Cff!.GlobalSubrs.Count);
        foreach (FontVariation[] position in Positions(a))
        {
            Typeface at = a.WithVariations(position), bt = b.WithVariations(position);
            for (ushort g = 0; g < a.GlyphCount; g++)
            {
                var expected = new TextSink();
                var actual = new TextSink();
                at.GetGlyphOutline(g, expected);
                bt.GetGlyphOutline(g, actual);
                Assert.Equal(expected.Verbs, actual.Verbs);
                Assert.Equal(expected.Ops.SelectMany(o => o), actual.Ops.SelectMany(o => o));
            }
        }
    }

    /// <summary>
    /// GSUB's feature variations at the pins: a record whose condition holds at the pin goes into the feature itself, one whose
    /// condition fails goes, and one on an axis left stays with its axis renumbered; the subset shapes as the full face everywhere.
    /// </summary>
    [Theory]
    [InlineData("FVTT", 630f, false)]
    [InlineData("FVTT", 0f, false)]
    [InlineData("UPWD", 200f, true)]
    public void FeatureVariationsFoldGoOrStayAtThePins(string axis, float value, bool kept)
    {
        Typeface face = TestFonts.Load("harfbuzz/in-house/fonts/d23d76ea0909c14972796937ba072b5a40c1e257.ttf");
        FontVariation[] pins = [new FontVariation(new FontTag(axis), value)];
        const string text = "rrr";
        FontSubset subset = FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, text.EnumerateRunes().Select(r => r.Value)),
            new SubsetOptions { KeepVariations = true, LayoutClosure = true, Variations = pins });
        Typeface written = subset.ToTypeface();
        Assert.True(written.TryGetTable(new FontTag("GSUB"), out ReadOnlyMemory<byte> gsub));
        bool hasVariations = gsub.Span[3] == 1 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(gsub.Span[10..]) != 0;
        Assert.Equal(kept, hasVariations);
        foreach (FontVariation[] position in Positions(written))
        {
            GlyphBuffer full = Shape(face.WithVariations([.. pins, .. position]), text), cut = Shape(written.WithVariations(position), text);
            Assert.Equal([.. full.GlyphIds.ToArray().Select(g => subset.GlyphMap[g])], cut.GlyphIds.ToArray());
        }
    }

    /// <summary>The worst point error of a pinned subset's kept glyphs against the full face, at each position of the axes left.</summary>
    private static double CheckDrawing(Typeface face, FontVariation[] pins, string file)
    {
        double worst = 0;
        FontSubset subset = Subset(face, new SubsetOptions { KeepVariations = true, LayoutClosure = true, Variations = pins });
        Typeface written = subset.ToTypeface();
        Assert.True(written.IsVariable);
        Assert.Equal(face.VariationAxes.Where(a => !pins.Any(p => p.Axis == a.Tag)), written.VariationAxes);
        Dictionary<ushort, float> offsets = BaseOffsets(face, subset, pins);
        foreach (FontVariation[] position in Positions(written))
        {
            Typeface full = face.WithVariations([.. pins, .. position]), cut = written.WithVariations(position);
            foreach ((ushort old, ushort now) in subset.GlyphMap)
            {
                string where = $"{file} glyph {old} pinned at {string.Join(", ", pins)}, at {string.Join(", ", position)}";
                float advance = cut.GetAdvance(now), expectedAdvance = full.GetAdvance(old) + offsets[old];
                Assert.True(Math.Abs(expectedAdvance - advance) <= Tolerance, $"{where}: advance {advance}, expected {expectedAdvance}");
                var expected = new TextSink();
                var actual = new TextSink();
                full.GetGlyphOutline(old, expected);
                cut.GetGlyphOutline(now, actual);
                Assert.True(expected.Verbs.SequenceEqual(actual.Verbs), $"{where}: verbs differ");
                for (int k = 0; k < expected.Ops.Count; k++)
                {
                    for (int c = 0; c < expected.Ops[k].Length; c++)
                    {
                        double error = Math.Abs(expected.Ops[k][c] - actual.Ops[k][c]);
                        worst = Math.Max(worst, error);
                        Assert.True(error <= Tolerance, $"{where}: verb {k} is ({string.Join(", ", actual.Ops[k])}), expected ({string.Join(", ", expected.Ops[k])})");
                    }
                }
            }
        }

        return worst;
    }

    [Theory]
    [MemberData(nameof(Fonts))]
    public void TheSubsetShapesAsTheFullFaceAtThePins(string file)
    {
        Typeface face = TestFonts.Load(file);
        foreach (FontVariation[] pins in Pins(face))
        {
            FontSubset subset = Subset(face, new SubsetOptions { KeepVariations = true, LayoutClosure = true, Variations = pins });
            Typeface written = subset.ToTypeface();
            Dictionary<ushort, float> offsets = BaseOffsets(face, subset, pins);
            foreach (FontVariation[] position in Positions(written))
            {
                GlyphBuffer full = Shape(face.WithVariations([.. pins, .. position])), cut = Shape(written.WithVariations(position));
                string where = $"{file} pinned at {string.Join(", ", pins)}, at {string.Join(", ", position)}";
                ushort[] expected = [.. full.GlyphIds.ToArray().Select(g => subset.GlyphMap.TryGetValue(g, out ushort now) ? now : (ushort)0xFFFF)];
                Assert.Equal(expected, cut.GlyphIds.ToArray());
                Assert.Equal(full.Clusters.ToArray(), cut.Clusters.ToArray());
                GlyphPosition[] a = full.Positions.ToArray(), b = cut.Positions.ToArray();
                ushort[] glyphs = full.GlyphIds.ToArray();
                for (int i = 0; i < a.Length; i++)
                {
                    Assert.True(Math.Abs(a[i].XAdvance + offsets[glyphs[i]] - b[i].XAdvance) <= 2 && Math.Abs(a[i].XOffset - b[i].XOffset) <= 2 && Math.Abs(a[i].YOffset - b[i].YOffset) <= 2,
                        $"{where}: glyph {i} at {b[i]}, expected {a[i]}");
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Fonts))]
    public void PinningEveryAxisIsTheStaticInstance(string file)
    {
        Typeface face = TestFonts.Load(file);
        FontVariation[] pins = [.. face.VariationAxes.Select(a => new FontVariation(a.Tag, a.Min + ((a.Max - a.Min) * 0.7f)))];
        byte[] expected = Subset(face, new SubsetOptions { LayoutClosure = true, Variations = pins }).Data.ToArray();
        Assert.Equal(expected, Subset(face, new SubsetOptions { KeepVariations = true, LayoutClosure = true, Variations = pins }).Data.ToArray());
    }

    /// <summary>
    /// The pinned subsets fontTools' instancer is compared with (tools/fontref/check_pinned_subsets.py): each written to
    /// .cache/font-subsets with the variable subset it pins, and a line in .cache/pinned-subsets with both files, the pins, the kept
    /// glyphs' ids in the full font and the full font.
    /// </summary>
    [Theory]
    [MemberData(nameof(Fonts))]
    public void WritesPinnedSubsetsForFontTools(string file)
    {
        Typeface face = TestFonts.Load(file);
        string name = Path.GetFileNameWithoutExtension(file), extension = face.Outlines == FontOutlines.TrueType ? ".ttf" : ".otf";
        string dir = Path.Combine(TestFonts.Root, ".cache", "font-subsets");
        Directory.CreateDirectory(dir);
        FontSubset variable = Subset(face, new SubsetOptions { KeepVariations = true, LayoutClosure = true });
        string plain = $"{name}-pinvar{extension}";
        File.WriteAllBytes(Path.Combine(dir, plain), variable.Data.ToArray());
        var lines = new List<string>();
        int n = 0;
        foreach (FontVariation[] pins in Pins(face))
        {
            FontSubset subset = Subset(face, new SubsetOptions { KeepVariations = true, LayoutClosure = true, Variations = pins });
            string pinned = $"{name}-pin{n++}{extension}";
            File.WriteAllBytes(Path.Combine(dir, pinned), subset.Data.ToArray());
            string values = string.Join(",", pins.Select(v => $"{v.Axis}={v.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
            lines.Add($"{pinned}	{plain}	{values}	{string.Join(",", subset.GlyphMap.Keys.Order())}	tests/fonts/{file}");
        }

        string list = Path.Combine(TestFonts.Root, ".cache", "pinned-subsets");
        Directory.CreateDirectory(list);
        File.WriteAllLines(Path.Combine(list, $"{name}.pins"), lines);
    }

    /// <summary>
    /// Each kept glyph's advance in the static instance at the pins less the full face's there: 0, except where a face's HVAR and
    /// gvar's phantom points disagree. The new default's advances come from the phantom points, as fontTools' instancer takes
    /// them, and HVAR varies them from there; the full face measures by HVAR.
    /// </summary>
    private static Dictionary<ushort, float> BaseOffsets(Typeface face, FontSubset subset, FontVariation[] pins)
    {
        FontSubset instance = FontSubsetter.Subset(face, subset.GlyphMap.Keys, new SubsetOptions { Variations = pins });
        Typeface instanceFace = instance.ToTypeface(), full = face.WithVariations(pins);
        return subset.GlyphMap.Keys.ToDictionary(g => g, g => instanceFace.GetAdvance(instance.GlyphMap[g]) - MathF.Round(full.GetAdvance(g)));
    }

    /// <summary>
    /// Each axis pinned alone at its ends and an inner point, and the default of the first axis; none for a face of one axis, where
    /// a pin leaves the static instance.
    /// </summary>
    private static IEnumerable<FontVariation[]> Pins(Typeface face)
    {
        IReadOnlyList<VariationAxis> axes = face.VariationAxes;
        if (axes.Count < 2)
        {
            yield break;
        }

        yield return [new FontVariation(axes[0].Tag, axes[0].Default)];
        foreach (VariationAxis axis in axes)
        {
            yield return [new FontVariation(axis.Tag, axis.Min)];
            yield return [new FontVariation(axis.Tag, axis.Max)];
            yield return [new FontVariation(axis.Tag, axis.Default + ((axis.Max - axis.Default) * 0.43f))];
        }
    }

    /// <summary>The default, each axis's ends, and two inner points with every axis moved.</summary>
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

    private static GlyphBuffer Shape(Typeface face, string text = Latin)
    {
        GlyphBuffer buffer = new();
        TextShaper.ShapeRun(text, 0, text.Length, new Font(face, face.UnitsPerEm) { OpticalSizing = OpticalSizing.None }, new RunProperties(), buffer);
        return buffer;
    }
}
