using System.Text;

using Egami.Fonts.Tests.Type1;
using Egami.Fonts.TeX;

namespace Egami.Fonts.Tests.TeX;

/// <summary>Finding and resolving fonts in small texmf trees made here, in the TeX Live and MiKTeX layouts.</summary>
public sealed class TexFontLibraryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("egami-texmf").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Put(string relative, byte[] data)
    {
        string path = System.IO.Path.Combine(_root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }

    private string Put(string relative, string text) => Put(relative, Encoding.Latin1.GetBytes(text));

    private static byte[] Metrics()
    {
        var builder = new TfmBuilder();
        builder.Characters("AB");
        return builder.Build();
    }

    private static byte[] Outline()
    {
        var builder = new Type1Builder
        {
            Encoding = "/Encoding 256 array dup 65 /A put dup 66 /B put readonly def",
        };
        builder.Glyph("A", 0, 500, "hsbw", "endchar").Glyph("B", 0, 600, "hsbw", "endchar");
        return builder.ToPfb();
    }

    private static byte[] Bitmap() => new PkBuilder().Short(65, 14 << 4, 3, 3, 0, 2, 0b111_010_01, 0).Build();

    private TexFontLibrary Library(int resolution = 600, Func<string, TexFileKind, string?>? resolver = null) => new(new TexFontLibraryOptions
    {
        Folders = [_root],
        SearchInstalledTrees = false,
        Resolution = resolution,
        Resolver = resolver,
        LoadOptions = new FontLoadOptions { Strict = false },
    });

    [Fact]
    public void AMappedNameGivesAnOutlineWithItsEncoding()
    {
        Put("fonts/tfm/x/outl.tfm", Metrics());
        string pfb = Put("fonts/type1/x/outl.pfb", Outline());
        Put("fonts/enc/dvips/swap.enc", "/Swap [" + string.Concat(Enumerable.Range(0, 256).Select(i => i == 65 ? "/B " : "/.notdef ")) + "] def");
        Put("fonts/map/pdftex/updmap/pdftex.map", "outl Test <outl.pfb\nswapped Test \".1 SlantFont\" <swap.enc <outl.pfb\n");
        Put("fonts/tfm/x/swapped.tfm", Metrics());

        TexFontLibrary library = Library();
        Assert.True(library.TryGetFont("outl", out TexFont? font));
        Assert.Equal(TexFontKind.Outline, font.Kind);
        Assert.Equal(pfb, font.Path);
        Assert.Equal("outl", font.Name);
        Assert.Equal(10, font.Size);
        Assert.Equal(600, font.Resolution);
        Assert.Null(font.Encoding);
        Assert.True(font.TryGetGlyph(66, out ushort b));
        Assert.Equal(600, font.Typeface!.GetAdvance(b));
        Assert.False(font.TryGetGlyph(67, out _));
        Assert.False(font.TryGetGlyph(-1, out _));
        Assert.False(font.TryGetLocalFont(0, out _));

        Assert.True(library.TryGetFont("swapped", out TexFont? swapped));
        Assert.Equal(0.1, swapped.MapEntry!.Slant);
        Assert.Equal("Swap", swapped.Encoding!.Name);
        Assert.True(swapped.TryGetGlyph(65, out ushort glyph));
        Assert.Equal(b, glyph);
        Assert.False(swapped.TryGetGlyph(66, out _));
        Assert.Same(font.Typeface, swapped.Typeface);
        Assert.Same(font, library.TryGetFont("outl", out TexFont? again) ? again : null);
        Assert.False(library.TryGetFont("none", out _));
        Assert.Equal([_root], library.Trees);
        Assert.Equal(2, library.Map.Entries.Count);
    }

    [Fact]
    public void AVirtualFontGivesItsLocalFontsAtTheirSizes()
    {
        Put("fonts/tfm/x/virt.tfm", Metrics());
        Put("fonts/tfm/x/base.tfm", Metrics());
        var vf = new VfBuilder();
        vf.Font(number: 3, name: "base", scale: 1 << 19).Font(number: 4, name: "gone").Character('A', 1 << 19, [(byte)'A']);
        Put("fonts/vf/x/virt.vf", vf.Build());

        Assert.True(Library().TryGetFont("virt", out TexFont? font, size: 20));
        Assert.Equal(TexFontKind.Virtual, font.Kind);
        Assert.NotNull(font.VirtualFont);
        Assert.True(font.TryGetLocalFont(3, out TexFont? local));
        Assert.Equal((TexFontKind.MetricsOnly, 10.0), (local.Kind, local.Size));
        Assert.False(font.TryGetLocalFont(4, out _));
        Assert.False(font.TryGetLocalFont(9, out _));
    }

    [Theory]
    [InlineData("fonts/pk/ljfour/public/x/bits.600pk", 10, 600)]
    [InlineData("fonts/pk/ljfour/public/x/dpi600/bits.pk", 10, 600)]
    [InlineData("fonts/pk/ljfour/public/x/bits.657pk", 10.95, 657)]
    [InlineData("fonts/pk/ljfour/public/x/bits.601pk", 10, 601)]
    [InlineData("fonts/pk/ljfour/public/x/dpi1200/bits.pk", 20, 1200)]
    public void ABitmapFontIsFoundAtTheSizesResolution(string file, double size, int dpi)
    {
        Put("fonts/tfm/x/bits.tfm", Metrics());
        Put(file, Bitmap());
        Assert.True(Library().TryGetFont("bits", out TexFont? font, size));
        Assert.Equal(TexFontKind.Bitmap, font.Kind);
        Assert.Equal(dpi, font.BitmapResolution);
        Assert.True(font.BitmapFont!.TryGetGlyph(65, out _));

        // Too far from any file.
        Assert.True(Library(resolution: 300).TryGetFont("bits", out TexFont? other, size));
        Assert.Equal(TexFontKind.MetricsOnly, other.Kind);
    }

    [Theory]
    [InlineData(600, 10, 10, 600)]
    [InlineData(600, 12, 10, 720)]
    [InlineData(600, 10.954451, 10, 657)]
    [InlineData(600, 14.4, 10, 864)]
    [InlineData(300, 17.28, 10, 518)]
    [InlineData(600, 11, 10, 660)]
    [InlineData(600, 7, 10, 420)]
    public void ResolutionsFollowTheMagnificationSteps(int resolution, double size, double design, int expected) =>
        Assert.Equal(expected, TexFontLibrary.BitmapResolution(resolution, size, design));

    [Fact]
    public void TheResolverIsAskedFirst()
    {
        Put("fonts/tfm/x/a.tfm", Metrics());
        string other = Put("elsewhere/real.tfm", Metrics());
        var asked = new List<(string, TexFileKind)>();
        TexFontLibrary library = Library(resolver: (name, kind) =>
        {
            asked.Add((name, kind));
            return name == "b.tfm" ? other : null;
        });
        Assert.Equal(other, library.FindFile("b", TexFileKind.Metrics));
        Assert.NotNull(library.FindFile("a", TexFileKind.Metrics));
        Assert.Equal([("b.tfm", TexFileKind.Metrics), ("a.tfm", TexFileKind.Metrics)], asked);
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("../a.tfm")]
    [InlineData("x/a.tfm")]
    [InlineData("x\\a.tfm")]
    public void ANameWithAFolderIsNotFound(string name)
    {
        Put("fonts/tfm/x/a.tfm", Metrics());
        Assert.Null(Library().FindFile(name, TexFileKind.Metrics));
        Assert.False(Library().TryGetFont(name, out _));
    }

    [Fact]
    public void TheMapOfPdfTexCountsBeforeOthers()
    {
        Put("fonts/map/dvips/updmap/pdftex.map", "a Dvips");
        Put("fonts/map/pdftex/updmap/pdftex.map", "a PdfTeX");
        Put("fonts/map/dvips/updmap/psfonts.map", "a Other\nb Second");
        TexFontMap map = Library().Map;
        Assert.True(map.TryGetEntry("a", out TexFontMapEntry? a));

        Assert.Equal("PdfTeX", a.PostScriptName);
        Assert.True(map.TryGetEntry("b", out _));
    }

    [Fact]
    public void AFileListNamesOnlyFontFiles()
    {
        Put("ls-R", "% ls-R -- filename database.\n\n./:\nls-R\nfonts\n\n./fonts:\ntfm\n\n./fonts/tfm:\na.tfm\nb.tfm\n\n./fonts/../up:\nc.tfm\n\n./tex:\nd.tfm\n");
        string[] files = [.. TexInstallation.ListFiles(_root, whole: false)];
        Assert.Equal(["a.tfm", "b.tfm"], files.Select(f => System.IO.Path.GetFileName(f)));
        Assert.All(files, f => Assert.StartsWith(_root, f, StringComparison.Ordinal));

        Put("other/fonts/vf/y.vf", "x");
        Assert.Equal("y.vf", System.IO.Path.GetFileName(Assert.Single(TexInstallation.ListFiles(System.IO.Path.Combine(_root, "other"), whole: false))));
        Assert.Empty(TexInstallation.ListFiles(System.IO.Path.Combine(_root, "missing"), whole: false));
    }

    [Fact]
    public void TheInstalledTreesAreFoldersThatExist() => Assert.All(TexInstallation.FindTrees(), t => Assert.True(Directory.Exists(t)));

    [Fact]
    public void ManyThreadsGetOneFont()
    {
        Put("fonts/tfm/x/outl.tfm", Metrics());
        Put("fonts/type1/x/outl.pfb", Outline());
        Put("fonts/map/pdftex/pdftex.map", "outl Test <outl.pfb");
        TexFontLibrary library = Library();
        var seen = new TexFont?[32];
        Parallel.For(0, seen.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => library.TryGetFont("outl", out seen[i]));
        Assert.All(seen, f => Assert.Same(seen[0], f));
        Assert.Equal(TexFontKind.Outline, seen[0]!.Kind);
    }
}
