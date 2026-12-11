using Egami.Fonts.Shaping;

namespace Egami.Fonts.Tests.Shaping;

/// <summary>
/// Every HarfBuzz shaping test case shaped with the full face and with a <see cref="SubsetOptions.LayoutClosure"/> subset of
/// the characters it shapes: the glyphs (through the glyph map), clusters, positions and flags must be the same.
/// </summary>
public sealed class SubsetShapingCasesTests
{
    [Theory]
    [InlineData("aots")]
    [InlineData("in-house")]
    [Trait("Category", "Slow")]
    public void SubsetsShapeAsTheFullFace(string suite)
    {
        string? only = Environment.GetEnvironmentVariable("EGAMI_SUBSET_CASES");
        HarfBuzzCases.Case[] cases = [.. HarfBuzzCases.Load(suite).Where(c => only is null || only.Split(',').Any(f => c.File.StartsWith(f, StringComparison.Ordinal)))];

        // Each case subsets and shapes on its own, so the cases run on every core: one at a time, the in-house suite takes
        // half an hour on a 4-core machine.
        var outcomes = new (string? Skipped, string? Failure)[cases.Length];
        Parallel.For(0, cases.Length, i =>
        {
            HarfBuzzCases.Case c = cases[i];
            string? why = Compare(c, retain: (c.Line & 1) != 0, out string? failure);
            outcomes[i] = (why, failure is null ? null : $"{c.File}:{c.Line} {string.Join(' ', c.Options)} {c.Unicodes}: {failure}");
        });

        List<string> failures = [.. outcomes.Where(o => o.Skipped is null && o.Failure is not null).Select(o => o.Failure!)];
        Dictionary<string, int> skipped = outcomes.Where(o => o.Skipped is not null).GroupBy(o => o.Skipped!).ToDictionary(g => g.Key, g => g.Count());
        int compared = outcomes.Count(o => o.Skipped is null);

        if (Environment.GetEnvironmentVariable("EGAMI_SHAPING_REPORT") is string folder)
        {
            File.WriteAllLines(
                Path.Combine(folder, "subset." + suite + ".txt"),
                [$"{compared} compared, {failures.Count} failed", .. skipped.Select(s => $"skipped {s.Value}: {s.Key}"), .. failures]);
        }

        Assert.True(only is not null || compared > (suite == "aots" ? 250 : 2000), $"Only {compared} cases compared.");
        Assert.True(failures.Count == 0, $"{failures.Count} of {compared} differ:{Environment.NewLine}{string.Join(Environment.NewLine, failures.Take(20))}");
    }

    /// <summary>
    /// The glyph flags compared: unsafe-to-break and safe-to-insert-tatweel. Unsafe-to-concat also marks where a lookup failed to
    /// match, and a subset drops the lookups and ligatures that can no longer match.
    /// </summary>
    private const uint Flags = 1 | 4;

    /// <summary>Shapes a case both ways; the reason when it is skipped, else null with the difference, if any, in <paramref name="failure"/>.</summary>
    private static string? Compare(HarfBuzzCases.Case c, bool retain, out string? failure)
    {
        failure = null;
        if (!HarfBuzzCases.TryPrepare(c, out Typeface face, out RunRequest request, out int[] codePoints, out _, out string? skipped))
        {
            return "case: " + skipped;
        }

        if (request.NotFound != 0 || request.Invisible != 0 || request.NotFoundVariationSelector != uint.MaxValue)
        {
            return "glyph id options";
        }

        if (c.File.StartsWith("gsub1_1_modulo", StringComparison.Ordinal))
        {
            return "lookups that pass through glyph ids past the glyph count";
        }

        int[] all = [.. codePoints, .. request.PreContext, .. request.PostContext];
        var options = new SubsetOptions
        {
            LayoutClosure = true,
            RetainGlyphIds = retain,
            LayoutFeatures = [.. OpenTypeLayout.DefaultClosureFeatures, .. request.Features.Select(f => new FontTag(f.Tag))],

            // AdobeBlank2 maps nearly all of Unicode to one glyph, so a subset that maps every character of its kept glyphs writes
            // a million-entry cmap. Its 3,800 emoji cluster cases (three quarters of the in-house suite) took half an hour that
            // way; the cmap of the requested characters is all the shaper reads.
            Characters = c.Font.Contains("AdobeBlank", StringComparison.Ordinal) ? all : null,
        };
        FontSubset subset;
        try
        {
            subset = FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, all), options);
        }
        catch (ArgumentException e)
        {
            return "subset: " + e.Message;
        }
        catch (CorruptDataException e)
        {
            return "damaged: " + e.Message;
        }

        int[] clusters = [.. Enumerable.Range(0, codePoints.Length)];
        LayoutBuffer full = new();
        RunShaper.Shape(face, codePoints, clusters, request, full);
        for (int i = 0; i < full.Len; i++)
        {
            if (full.Info[i].Codepoint >= (uint)face.GlyphCount)
            {
                return "glyph ids past the glyph count";
            }
        }

        Typeface cut = subset.ToTypeface();
        foreach (int cp in all)
        {
            if (face.TryGetGlyph(cp, out ushort glyph) && glyph != 0 && subset.GlyphMap.ContainsKey(glyph) && !(cut.TryGetGlyph(cp, out ushort now) && now != 0))
            {
                return "the subset's cmap leaves out a kept character (symbol cmap)";
            }
        }

        // A face whose HVAR and gvar phantom points disagree: the shaper takes HVAR's advances, as HarfBuzz does, and the static
        // subset gvar's, as fontTools' instancer does.
        if (face.IsVariable && face.TryGetTable(new FontTag("HVAR"), out _) && face.TryGetTable(new FontTag("gvar"), out _) &&
            subset.GlyphMap.Any(p => MathF.Round(face.GetAdvance(p.Key)) != cut.GetAdvance(p.Value)))
        {
            return "HVAR and gvar give different advances (the subset follows gvar, as fontTools' instancer does)";
        }

        foreach ((string tag, bool gpos) in (ReadOnlySpan<(string, bool)>)[("GSUB", false), ("GPOS", true), ("GDEF", false)])
        {
            if (cut.TryGetTable(new FontTag(tag), out ReadOnlyMemory<byte> table) &&
                !(tag == "GDEF" ? LayoutSanitizer.SanitizeGdef(table.Span) : LayoutSanitizer.SanitizeLayout(table.Span, gpos)))
            {
                failure = $"the subset's {tag} fails the shaper's checks";
                return null;
            }
        }

        LayoutBuffer part = new();
        RunShaper.Shape(cut, codePoints, clusters, request, part);
        List<string> expected = [];
        List<string> actual = [];
        for (int i = 0; i < full.Len; i++)
        {
            GlyphInfo info = full.Info[i];
            GlyphPos pos = full.Pos[i];
            string id = subset.GlyphMap.TryGetValue((ushort)info.Codepoint, out ushort now) ? now.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"!{info.Codepoint}";
            expected.Add($"{id}={info.Cluster}@{pos.XOffset},{pos.YOffset}+{pos.XAdvance},{pos.YAdvance}#{info.Mask & Flags}");
        }

        for (int i = 0; i < part.Len; i++)
        {
            GlyphInfo info = part.Info[i];
            GlyphPos pos = part.Pos[i];
            actual.Add($"{info.Codepoint}={info.Cluster}@{pos.XOffset},{pos.YOffset}+{pos.XAdvance},{pos.YAdvance}#{info.Mask & Flags}");
        }

        if (!actual.SequenceEqual(expected))
        {
            failure = $"{(retain ? "retained" : "dense")}: got [{string.Join('|', actual)}] expected [{string.Join('|', expected)}]";
        }

        return null;
    }
}
