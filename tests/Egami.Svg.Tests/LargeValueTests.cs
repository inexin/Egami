using System.Text;

using Egami.Fonts;
using Egami.Pixels;

namespace Egami.Svg.Tests;

/// <summary>Drawings with very large values, sizes and counts, and what they must still draw like.</summary>
public class LargeValueTests
{
    private const string Ns = "xmlns='http://www.w3.org/2000/svg'";

    private static string Svg(string body, string size = "width='100' height='100'") => $"<svg {Ns} {size}>{body}</svg>";

    private static Raster<Rgba8> Draw(string svg) => SvgDocument.Parse(svg).Rasterize<Rgba8>();

    private static bool Same(Raster<Rgba8> a, Raster<Rgba8> b)
    {
        for (int y = 0; y < a.Height; y++)
        {
            if (!a.Row(y).SequenceEqual(b.Row(y)))
            {
                return false;
            }
        }

        return a.Width == b.Width && a.Height == b.Height;
    }

    private static int Painted(Raster<Rgba8> raster)
    {
        int count = 0;
        for (int y = 0; y < raster.Height; y++)
        {
            foreach (Rgba8 pixel in raster.Row(y))
            {
                count += pixel.A > 0 ? 1 : 0;
            }
        }

        return count;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ManyManifestElementsReadALargeStartTagOnce(bool onRoot)
    {
        string declarations = string.Concat(Enumerable.Range(0, 5000).Select(i => $" xmlns:a{i}='b'"));
        string manifests = string.Concat(Enumerable.Repeat("<c2pa:manifest/>", 200));
        byte[] svg = Encoding.UTF8.GetBytes(
            $"<svg {Ns}{(onRoot ? declarations : "")}><metadata{(onRoot ? "" : declarations)}>{manifests}</metadata></svg>");

        long before = GC.GetAllocatedBytesForCurrentThread();
        SvgDocument.VerifyContentCredentials(new MemoryStream(svg));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 30_000_000, $"Allocated {allocated:N0} bytes.");
    }

    [Theory]
    [InlineData("xmlns:c2pa='http://c2pa.org/manifest'", "", "", true)]
    [InlineData("", "xmlns:c2pa='http://c2pa.org/manifest'", "", true)]
    [InlineData("", "", "xmlns:c2pa='http://c2pa.org/manifest'", true)]
    [InlineData("xmlns:c2pa='http://c2pa.org/manifest'", "xmlns:c2pa='other'", "", false)]
    [InlineData("xmlns:c2pa='other'", "xmlns:c2pa='http://c2pa.org/manifest'", "", true)]
    public void TheNearestDeclarationSaysWhetherAManifestElementCounts(string root, string metadata, string manifest, bool counts)
    {
        string svg = $"<svg {Ns} {root} width='1' height='1'><metadata {metadata}><c2pa:manifest {manifest}>!</c2pa:manifest></metadata></svg>";

        SvgContentCredentialsFile file = SvgContentCredentialsFile.Read(Encoding.UTF8.GetBytes(svg));

        Assert.Equal(counts ? 1 : 0, file.Manifests.Count);
    }

    [Theory]
    [InlineData("circle{r:5px;animation:grow 1s linear both} @keyframes grow{to{r:30px}}", "<circle cx='50' cy='50'/>")]
    [InlineData("rect{width:10px;animation:grow 1s linear both} @keyframes grow{to{width:80px}}", "<rect x='5' y='5' height='20'/>")]
    [InlineData("@keyframes grow{to{r:30px}} circle{animation:grow 1s linear both}", "<circle cx='50' cy='50' r='2' style='r:5px'/>")]
    [InlineData("path{d:path('M0 0H10V10Z');animation:grow 1s linear both} @keyframes grow{to{d:path('M0 0H90V90Z')}}", "<path/>")]
    public void AFrozenCopyKeepsAnAnimatedValueOverTheStyledOne(string css, string shape)
    {
        SvgDocument document = SvgDocument.Parse(Svg($"<style>{css}</style>{shape}"));
        TimeSpan time = TimeSpan.FromSeconds(0.5);

        using Raster<Rgba8> expected = document.Rasterize<Rgba8>(new SvgRenderOptions { Time = time });
        using Raster<Rgba8> frozen = document.Freeze(time).Rasterize<Rgba8>();

        Assert.True(Same(expected, frozen));
    }

    [Fact]
    public void AFrozenAttributeValueNeedsNoStyle()
    {
        SvgDocument document = SvgDocument.Parse(Svg("<style>@keyframes grow{to{r:30px}} circle{animation:grow 1s linear both}</style><circle r='5'/>"));

        SvgElement circle = document.Freeze(TimeSpan.FromSeconds(0.5)).Root.Descendants().Single(e => e.Name == "circle");

        Assert.Equal("17.5px", circle.Attributes["r"]);
        Assert.DoesNotContain("r:", circle.Attributes["style"]);
    }

    private static string Morphology(string size, string region, string primitives, string shape) =>
        Svg($"<filter id='f' filterUnits='userSpaceOnUse' {region}>{primitives}</filter><g filter='url(#f)'>{shape}</g>", size);

    [Theory]
    [InlineData("dilate", true)]
    [InlineData("erode", true)]
    [InlineData("dilate", false)]
    [InlineData("erode", false)]
    public void ALargeRadiusGivesWhatSmallerOnesGiveInTurn(string op, bool wide)
    {
        string size = wide ? "width='3000' height='7'" : "width='7' height='3000'";
        string region = wide ? "x='0' y='0' width='3000' height='7'" : "x='0' y='0' width='7' height='3000'";
        string shape = string.Concat(Enumerable.Range(0, 40).Select(i =>
        {
            int along = (i * i * 37) % 2900, across = i % 5, length = op == "erode" ? 1400 + i : 1 + (i % 9);
            string color = $"rgb({(i * 53) % 256},{(i * 97) % 256},{(i * 11) % 256})";
            return wide
                ? $"<rect x='{along}' y='{across}' width='{length}' height='3' fill='{color}' fill-opacity='0.8'/>"
                : $"<rect x='{across}' y='{along}' width='3' height='{length}' fill='{color}' fill-opacity='0.8'/>";
        }));
        string Primitive(int along, int across) => $"<feMorphology operator='{op}' radius='{(wide ? along : across)} {(wide ? across : along)}'/>";

        using Raster<Rgba8> once = Draw(Morphology(size, region, Primitive(1200, 2), shape));
        using Raster<Rgba8> twice = Draw(Morphology(size, region, Primitive(600, 1) + Primitive(600, 1), shape));

        Assert.True(Same(once, twice));
        Assert.True(Painted(once) > 0);
    }

    [Theory]
    [Trait("Category", "Timing")]
    [InlineData("x='-400000' y='0' width='800000' height='1'")]
    [InlineData("x='0' y='-400000' width='1' height='800000'")]
    public void ALargeRadiusOverALongThinRegionDrawsInTime(string region)
    {
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();

        using Raster<Rgba8> raster = Draw(Morphology("width='100' height='100'", region,
            "<feMorphology operator='dilate' radius='10000000'/>", "<rect width='100' height='100'/>"));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Drawing took {watch.Elapsed}.");
    }

    [Theory]
    [InlineData("<path d='M0 0H1e15' transform='scale(1e25 1)' stroke='black' vector-effect='non-scaling-stroke'/>")]
    [InlineData("<path d='M0 0C0 1e15 1 1e15 1 0' transform='scale(1 1e25)' stroke='black' vector-effect='non-scaling-stroke'/>")]
    public void ANonScalingStrokeOutsideTheNumberRangeDrawsNothing(string shape)
    {
        using Raster<Rgba8> raster = Draw(Svg(shape));

        Assert.Equal(0, Painted(raster));
    }

    [Theory]
    [InlineData("1e39deg")]
    [InlineData("-1e39deg")]
    [InlineData("1e38turn")]
    public void AnyHueRotationAngleDraws(string angle)
    {
        using Raster<Rgba8> raster = Draw(Svg($"<rect width='50' height='50' fill='red' style='filter: hue-rotate({angle})'/>"));

        Assert.Equal(2500, Painted(raster));
    }

    [Theory]
    [InlineData("x='1e39'")]
    [InlineData("y='-1e39'")]
    public void AContextGradientMovedOutsideTheNumberRangeIsLeftOut(string place)
    {
        using Raster<Rgba8> raster = Draw(Svg(
            "<linearGradient id='g' gradientUnits='userSpaceOnUse' x2='10'><stop/><stop offset='1' stop-color='red'/></linearGradient>"
            + $"<defs><path id='p' d='M0 0H10V10Z' fill='context-fill'/></defs><use href='#p' {place} fill='url(#g)'/>"));

        Assert.Equal(0, Painted(raster));
    }

    // The column after the last one with ink.
    private static int Right(Raster<Rgba8> raster)
    {
        int right = 0;
        for (int y = 0; y < raster.Height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = right; x < row.Length; x++)
            {
                right = row[x].A > 128 ? x + 1 : right;
            }
        }

        return right;
    }

    [Theory]
    [InlineData("office")]
    [InlineData("offi")]
    [InlineData("baffin")]
    public void EveryLetterIsDrawnWhereTwoFontsJoinDifferentLetters(string word)
    {
        // Roboto joins f and i, Source Sans 3 joins f and f: each covers part of the other's ligature.
        FontCollection fonts = new();
        fonts.AddFile(Path.Combine(TestSvg.Root, "tests", "fonts", "Roboto-Regular.ttf"));
        fonts.AddFile(Path.Combine(TestSvg.Root, "tests", "fonts", "SourceSans3-Regular.otf"));
        SvgLoadOptions options = new() { Fonts = new SvgFontOptions { Collection = fonts, UseSystemFonts = false } };
        int Width(string text)
        {
            string svg = Svg($"<text x='5' y='70' font-size='60' font-family='Roboto'>A <tspan font-family='&quot;Source Sans 3&quot;'>{text}</tspan></text>", "width='400' height='100'");
            using Raster<Rgba8> raster = SvgDocument.Parse(svg, options).Rasterize<Rgba8>();
            return Right(raster);
        }

        // Zero-width non-joiners keep every letter apart, which takes about the same room.
        Assert.InRange(Width(word) - Width(string.Join("&#x200C;", word.ToCharArray())), -4, 4);
    }
}
