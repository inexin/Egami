using System.Text;

using Egami.Fonts.TeX;
using Egami.Fonts.Type1;

namespace Egami.Fonts.Tests.TeX;

/// <summary>TeX fonts and glyph names that repeat themselves, in small texmf trees made here.</summary>
public sealed class TexLimitTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("egami-texlimit").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Put(string relative, byte[] data)
    {
        string path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
    }

    private TexFont Font(string name, FontLoadOptions? options = null)
    {
        var library = new TexFontLibrary(new TexFontLibraryOptions
        {
            Folders = [_root],
            SearchInstalledTrees = false,
            Resolution = 600,
            LoadOptions = options ?? FontLoadOptions.Default,
        });
        Assert.True(library.TryGetFont(name, out TexFont? font));
        return font;
    }

    [Fact]
    public void TheGlyphsOfABitmapFontTogetherAreNoLargerThanOneFrame()
    {
        Put("fonts/tfm/x/b.tfm", new TfmBuilder().Characters("AB").Build());
        byte[] ink = [.. Enumerable.Repeat((byte)0xFF, 8)];
        Put("fonts/pk/ljfour/x/dpi600/b.600pk", new PkBuilder().Short('A', 14 << 4, 8, 8, 0, 7, ink).Short('B', 14 << 4, 8, 8, 0, 7, ink).Build());
        var limits = new SafetyLimits { MaxPixels = 100 };
        TexFont font = Font("b", new FontLoadOptions { Context = EgamiContext.Default with { Limits = limits } });

        var error = Assert.Throws<LimitExceededException>(() => font.ToTypeface());

        Assert.Equal(nameof(SafetyLimits.MaxPixels), error.LimitName);
    }

    [Fact]
    public void LigaturesOfOneCharacterStopWhereTheirSetWouldNotFit()
    {
        // 'a' swallows four others, again and again.
        var metrics = new TfmBuilder().Characters("abcde").Label('a');
        metrics.Ligature('b', 0, 'a').Ligature('c', 0, 'a').Ligature('d', 0, 'a').Ligature('e', 0, 'a', skip: 128);
        Put("fonts/tfm/x/l.tfm", metrics.Build());
        Put("fonts/pk/ljfour/x/dpi600/l.600pk", new PkBuilder().Short('a', 14 << 4, 3, 3, 0, 2, 0xFF, 0x80).Build());
        TexFont font = Font("l");

        Typeface face = font.ToTypeface();

        Assert.True(face.TryGetTable(new FontTag("GSUB"), out _));
        Assert.True(font.TypefaceLimits.HasFlag(TexTypefaceLimits.CursorLigatures));
    }

    [Fact]
    public void AVirtualFontThatUsesItselfAtOtherSizesIsNotBuiltAgain()
    {
        const int Sizes = 32;
        var virtualFont = new VfBuilder();
        var packet = new List<byte>();
        for (int i = 0; i < Sizes; i++)
        {
            virtualFont.Font(i, "v", scale: (1 << 20) - (i << 14));
            packet.AddRange([(byte)(171 + i), (byte)'A']);
        }

        Put("fonts/tfm/x/v.tfm", new TfmBuilder().Characters("A").Build());
        Put("fonts/vf/x/v.vf", virtualFont.Character('A', 1 << 19, [.. packet]).Build());
        // The first typeface of a process also reads the lists every typeface uses.
        _ = Font("v").TypefaceLimits;
        TexFont font = Font("v");

        long before = GC.GetAllocatedBytesForCurrentThread();
        TexTypefaceLimits limits = font.TypefaceLimits;

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1 << 20);
        Assert.True(limits.HasFlag(TexTypefaceLimits.MissingGlyphs));
    }

    [Fact]
    public void AGlyphNameOfManyPartsIsReadNoFurtherThanOneCharacter()
    {
        string name = new StringBuilder("A").Insert(1, "_A", 20_000).ToString();
        AdobeGlyphNames.ToCodePoint("A");

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(-1, AdobeGlyphNames.ToCodePoint(name));

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1 << 20);
        Assert.Equal("AAA", AdobeGlyphNames.ToText("A_A_A"));
        Assert.Equal('A', AdobeGlyphNames.ToCodePoint("nothing_A.sc"));
    }

    [Fact]
    public void GlyphsThatShareALongNameReadItOnce()
    {
        const int Glyphs = 2000;
        byte[] name = [.. Enumerable.Repeat((byte)'n', 60_000)];
        var face = Typeface.FromMemory(MadeFonts.OpenTypeCff(Glyphs, name), 0, FontLoadOptions.Default);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(60_000, face.GetGlyphName(1)!.Length);
        Assert.True(face.TryGetGlyphByName(face.GetGlyphName(2)!, out ushort glyph));

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 2 << 20);
        Assert.Equal(1, glyph);
    }
}
