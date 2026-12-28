using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;

using Egami.Fonts;
using Egami.Pixels;

namespace Egami.Svg.Tests;

/// <summary>Bounds on what resolving and drawing a document can cost, and numbers and contents far out of the usual range.</summary>
public sealed class ContentLimitTests
{
    private const string Ns = "xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink'";

    private const string Gradient = "<linearGradient id='p'><stop stop-color='red'/><stop offset='1' stop-color='blue'/></linearGradient>";

    private static readonly Lazy<SvgFontOptions> s_fonts = new(() =>
    {
        FontCollection fonts = new();
        fonts.AddFile(Path.Combine(TestSvg.Root, "tests", "svg", "resvg", "fonts", "NotoSans-Regular.ttf"));
        return new SvgFontOptions { Collection = fonts, UseSystemFonts = false, DefaultFamily = "Noto Sans" };
    });

    [Fact]
    [Trait("Category", "Timing")]
    public void AKernelOfZerosCostsNothingPerEntry() =>
        Within(5, () => Draw("<filter id='f'><feConvolveMatrix order='400'/></filter><rect width='300' height='300' filter='url(#f)'/>", 300).Dispose());

    [Fact]
    public void AVeryWideThinFilterRegionIsCutToWhatShows()
    {
        SvgDocument document = Load(
            "<filter id='f' filterUnits='userSpaceOnUse' x='0' y='0' width='1000000' height='0.5'><feOffset dx='1'/></filter><rect width='10' height='10' filter='url(#f)'/>", 20);
        SvgRenderOptions options = new() { Context = Limited(4 << 20) };
        Allocating(8 << 20, () => document.Rasterize<Rgba8>(options).Dispose());
    }

    [Fact]
    public void ResultsNothingReadsAreNotKept()
    {
        SvgDocument document = Load($"<filter id='f' filterUnits='userSpaceOnUse' width='256' height='256'>{Repeat("<feFlood/>", 100)}</filter><rect width='9' height='9' filter='url(#f)'/>", 256);
        Allocating(30 << 20, () => document.Rasterize<Rgba8>().Dispose());
    }

    [Theory]
    [InlineData("<feComposite operator='arithmetic' in2='SourceGraphic' k1='1e39' k2='1e39'/>")]
    [InlineData("<feColorMatrix values='1e39 0 0 0 0  0 1 0 0 0  0 0 1 0 0  0 0 0 1 0'/>")]
    [InlineData("<feTurbulence baseFrequency='1e39'/>")]
    [InlineData("<feDisplacementMap in2='SourceGraphic' scale='1e39'/>")]
    [InlineData("<feFlood width='1e39' height='1e39'/><feOffset dx='1e39'/><feGaussianBlur stdDeviation='1e39'/>")]
    public void FilterNumbersBeyondTheFloatRangeDraw(string primitive) =>
        Draw($"<filter id='f'>{primitive}</filter><rect width='10' height='10' filter='url(#f)'/>", 20).Dispose();

    [Theory]
    [InlineData("dilate")]
    [InlineData("erode")]
    public void AMorphologyRadiusOverOneThousandDraws(string op) =>
        Draw($"<filter id='f'><feMorphology operator='{op}' radius='1001'/></filter><rect width='1200' height='1200' filter='url(#f)'/>", 1200).Dispose();

    [Theory]
    [InlineData("<g transform='scale(1e18)'><g transform='scale(1e18)'><g transform='scale(1e18)'><rect width='1' height='1'/></g></g></g>")]
    [InlineData("<g transform='scale(1e18)'><g transform='scale(1e18)'><g transform='scale(1e18)' opacity='.5'><rect width='1' height='1'/></g></g></g>")]
    public void TransformsThatMultiplyPastTheFloatRangeDraw(string body) => Draw(body, 10).Dispose();

    [Theory]
    [InlineData("l 1e39,0")]
    [InlineData("l 3e38,0")]
    public void MeshPointsBeyondTheFloatRangeLoad(string edge) =>
        Draw(
            $"<meshgradient id='m' gradientUnits='userSpaceOnUse'><meshrow><meshpatch><stop path='{edge}' stop-color='red'/><stop path='l 0,10' stop-color='red'/>"
            + "<stop path='l -10,0' stop-color='red'/><stop path='l 0,-10' stop-color='red'/></meshpatch></meshrow></meshgradient><rect width='10' height='10' fill='url(#m)'/>",
            10).Dispose();

    [Fact]
    public void ShapesSharingAMeshShareItsSampling()
    {
        StringBuilder mesh = new("<meshgradient id='m' gradientUnits='userSpaceOnUse'><meshrow>");
        for (int i = 0; i < 100; i++)
        {
            // In a row's later patches the left side is the patch before.
            mesh.Append("<meshpatch><stop path='l 1,0' stop-color='red'/><stop path='l 0,9' stop-color='blue'/><stop path='l -1,0' stop-color='red'/>")
                .Append(i == 0 ? "<stop path='l 0,-9' stop-color='blue'/></meshpatch>" : "</meshpatch>");
        }

        string svg = $"{mesh}</meshrow></meshgradient><defs><rect id='r' width='10' height='10' fill='url(#m)'/></defs>{Repeat("<use href='#r'/>", 100)}";
        Allocating(40 << 20, () => Load(svg, 10));
    }

    [Fact]
    public void ManyMergeNodesBlendInPlace()
    {
        SvgDocument document = Load(
            $"<filter id='f' filterUnits='userSpaceOnUse' width='256' height='256'><feMerge>{Repeat("<feMergeNode in='SourceGraphic'/>", 300)}</feMerge></filter><rect width='9' height='9' filter='url(#f)'/>",
            256);
        Allocating(30 << 20, () => document.Rasterize<Rgba8>().Dispose());
    }

    [Theory]
    [InlineData("46341")]
    [InlineData("65536")]
    public void AConvolveOrderTooLargeForItsKernelIsIgnored(string order) =>
        Draw($"<filter id='f'><feConvolveMatrix order='{order}'/></filter><rect width='10' height='10' filter='url(#f)'/>", 10).Dispose();

    [Fact]
    public void AnImageInAFilterRegionBeyondTheFloatRangeLoads() =>
        Draw(
            "<filter id='f' filterUnits='userSpaceOnUse' width='1e39' height='10'><feImage href='data:image/png;base64,AAAA'/></filter><rect width='10' height='10' filter='url(#f)'/>",
            10).Dispose();

    [Theory]
    [InlineData("-1")]
    [InlineData("-5px")]
    [InlineData("1e39")]
    public void ALineHeightOutOfRangeLoads(string height) =>
        Draw($"<text x='10' y='30' style='inline-size:120px;line-height:{height}'>abc</text>", 50).Dispose();

    [Theory]
    [InlineData("shape-inside:url(#r);shape-padding:1e39px")]
    [InlineData("shape-inside:url(#r);shape-padding:1e38px")]
    [InlineData("shape-inside:url(#r);shape-subtract:url(#r);shape-margin:1e39px")]
    public void AShapePaddingOrMarginFarLargerThanTheShapeLoads(string style) =>
        Draw($"<defs><rect id='r' width='40' height='40'/></defs><text style='{style}'>Hi</text>", 50).Dispose();

    [Theory]
    [InlineData("line-height:0", 0)]
    [InlineData("line-height:0.000001px", 0)]
    [InlineData("line-height:1.2", 2_000_000_000)]
    public void FlowedTextWhoseLinesCannotAdvanceStops(string style, int y) => Within(20, () => Allocating(200 << 20, () =>
        Load($"<defs><rect id='r' y='{y}' width='100' height='100'/></defs><text style='shape-inside:url(#r);font-size:20px;{style}'>{Repeat("Hi ", 30)}</text>", 100)));

    [Fact]
    public void AnImageInsideImagesIsLoadedOnce()
    {
        string level = $"<svg {Ns} width='1' height='1'><rect width='1' height='1'/></svg>";
        for (int i = 0; i < 3; i++)
        {
            level = $"<svg {Ns} width='1' height='1'><defs><image id='i' width='1' height='1' href='{Data("image/svg+xml", Encoding.UTF8.GetBytes(level))}'/></defs>{Repeat("<use href='#i'/>", 20)}</svg>";
        }

        Allocating(20 << 20, () => SvgDocument.Parse(level));
    }

    [Theory]
    [InlineData("width='100' height='100' viewBox='0 0 10 10'", "")]
    [InlineData("viewBox='-5 -5 10 10'", "x='-5' y='-5'")]
    public void AnSvgImageMapsItsViewBoxOnce(string size, string place)
    {
        string inner = $"<svg xmlns='http://www.w3.org/2000/svg' {size}><rect {place} width='5' height='5'/></svg>";
        using Raster<Rgba8> raster = Draw($"<image width='100' height='100' href='{Data("image/svg+xml", Encoding.UTF8.GetBytes(inner))}'/>", 100);
        Assert.Equal(255, raster.GetPixel(25, 25).A);
        Assert.Equal(0, raster.GetPixel(75, 75).A);
    }

    [Fact]
    public void ARasterImageIsDecodedOnceForEveryCopy()
    {
        using Raster<Rgba8> source = Raster.Create<Rgba8>(8, 8);
        using MemoryStream png = new();
        source.Save(png, "png");
        SvgDocument document = Load($"<defs><image id='i' width='1' height='1' href='{Data("image/png", png.ToArray())}'/></defs>{Repeat("<use href='#i'/>", 30)}", 10);
        List<SvgImage> images = [.. Images(document.RenderTree)];
        Assert.Equal(30, images.Count);
        Assert.All(images, image => Assert.Same(images[0].Raster, image.Raster));
    }

    [Fact]
    public void DecodedImagesStayWithinTheTotalTogether()
    {
        using Raster<Rgba8> source = Raster.Create<Rgba8>(256, 256);
        using MemoryStream png = new();
        source.Save(png, "png");
        string image = $"<image width='1' height='1' href='{Data("image/png", png.ToArray())}'/>";

        // Six images of 256 KB decoded, each a file of its own, in a context that allows 1 MB.
        string body = string.Concat(Enumerable.Range(0, 6).Select(_ => image));
        SvgDocument document = Load(body, 10, new SvgLoadOptions { Context = Limited(1 << 20) });
        Assert.InRange(Images(document.RenderTree).Count(), 1, 4);
        Assert.Contains(document.Warnings, w => w.Id == "Svg.ImageNotLoaded");
    }

    [Fact]
    public void MarkersInsideMarkersStopAtTheElementLimit()
    {
        StringBuilder markers = new("<marker id='m0'><path d='M0 0L1 1'/></marker>");
        string line = "M0 0" + Repeat("L1 0L0 0", 15);
        for (int i = 1; i <= 3; i++)
        {
            markers.Append(CultureInfo.InvariantCulture, $"<marker id='m{i}'><path d='{line}' marker-mid='url(#m{i - 1})'/></marker>");
        }

        SvgDocument document = Load($"{markers}<path d='M0 0L5 5' marker-start='url(#m3)'/>", 10, new SvgLoadOptions { Context = Limited(1 << 20) });
        Assert.Contains(document.Warnings, w => w.Id == "Svg.BadReference");
    }

    [Theory]
    [InlineData("<clipPath id='c'><rect width='1e30' height='5' transform='scale(1e15)'/><circle r='5'/></clipPath><rect width='9' height='9' clip-path='url(#c)'/>")]
    [InlineData("<g opacity='.5'><rect width='1e30' height='5' transform='scale(1e15)'/><rect width='5' height='5'/></g>")]
    [InlineData("<clipPath id='c'><rect x='1' y='1' width='1e30' height='1e30' transform='scale(1e15)'/><circle r='5'/></clipPath><rect width='9' height='9' clip-path='url(#c)'/>")]
    [InlineData("<g opacity='.5'><rect x='1' y='1' width='1e30' height='1e30' transform='scale(1e15)'/><rect width='5' height='5'/></g>")]
    public void BoundsBeyondTheFloatRangeAreLeftOut(string body) => Draw(body, 10).Dispose();

    [Theory]
    [InlineData("<linearGradient id='g' x2='1e39'><stop stop-color='red'/><stop offset='1'/></linearGradient>")]
    [InlineData("<linearGradient id='g' gradientTransform='scale(1e39)'><stop stop-color='red'/><stop offset='1'/></linearGradient>")]
    [InlineData("<radialGradient id='g' r='1e39'><stop stop-color='red'/><stop offset='1'/></radialGradient>")]
    [InlineData("<pattern id='g' width='1e39' height='10' patternUnits='userSpaceOnUse'><rect width='5' height='5'/></pattern>")]
    [InlineData("<pattern id='g' width='10' height='10' patternTransform='scale(1e39)' patternUnits='userSpaceOnUse'><rect width='5' height='5'/></pattern>")]
    public void PaintServerNumbersBeyondTheFloatRangeLoad(string server) => Draw($"{server}<rect width='9' height='9' fill='url(#g)'/>", 10).Dispose();

    [Fact]
    public void AGradientsStopsAreReadOnceForEveryShape()
    {
        StringBuilder stops = new("<linearGradient id='g'>");
        for (int i = 0; i < 4000; i++)
        {
            stops.Append(CultureInfo.InvariantCulture, $"<stop offset='{i / 4000f}'/>");
        }

        SvgDocument plain = Load($"{stops}</linearGradient><rect width='9' height='9' fill='url(#g)'/>", 10);
        long one = Allocated(() => Load($"{stops}</linearGradient><rect width='9' height='9' fill='url(#g)'/>", 10));
        long many = Allocated(() => Load($"{stops}</linearGradient>{Repeat("<rect width='9' height='9' fill='url(#g)'/>", 200)}", 10));
        Assert.InRange(many - one, 0, 4 << 20);
        GC.KeepAlive(plain);
    }

    [Fact]
    public void AnInheritedDashArrayIsKeptOnce()
    {
        string dashes = Repeat("1 ", 20_000);
        long one = Allocated(() => Load($"<g stroke='red' stroke-dasharray='{dashes}'><rect width='9' height='9'/></g>", 10));
        long many = Allocated(() => Load($"<g stroke='red' stroke-dasharray='{dashes}'>{Repeat("<rect width='9' height='9'/>", 200)}</g>", 10));
        Assert.InRange(many - one, 0, 4 << 20);
    }

    [Theory]
    [InlineData("stroke-dasharray='2' stroke-dashoffset='1e39'")]
    [InlineData("stroke-miterlimit='1e39'")]
    [InlineData("stroke-width='1e39'")]
    [InlineData("stroke-dasharray='3e38 3e38'")]
    public void StrokeNumbersBeyondTheFloatRangeLoad(string stroke) => Draw($"<path d='M0 0H10' stroke='black' {stroke}/>", 10).Dispose();

    [Theory]
    [InlineData("<text x='1e39' y='10' rotate='10'>a</text>")]
    [InlineData("<text x='0' dx='1e39' y='10' rotate='10'>a</text>")]
    [InlineData("<clipPath id='c'><text x='1e39'>a</text></clipPath><rect width='9' height='9' clip-path='url(#c)'/>")]
    [InlineData("<text x='3e38' dx='3e38' y='10' rotate='10' text-decoration='underline'>a</text>")]
    [InlineData("<text y='10' font-size='1e39' letter-spacing='1e39'>ab</text>")]
    public void TextPlacedBeyondTheFloatRangeLoads(string body) => Draw(body, 20).Dispose();

    [Fact]
    public void AVariationTagThatIsNotAsciiIsIgnored() =>
        Draw("<text y='15' style='font-variation-settings:\"wgh\u00e9\" 400'>a</text>", 20).Dispose();

    [Theory]
    [InlineData("<svg width='1e39' height='10'><rect width='5' height='5'/></svg>")]
    [InlineData("<defs><symbol id='s'><rect width='5' height='5'/></symbol></defs><use href='#s' width='1e39' height='10'/>")]
    [InlineData("<mask id='m' maskUnits='userSpaceOnUse' width='1e39' height='10'><rect width='9' height='9' fill='white'/></mask><rect width='9' height='9' mask='url(#m)'/>")]
    [InlineData("<marker id='m' markerWidth='1e39'><rect width='1' height='1'/></marker><path d='M0 0L5 5' marker-start='url(#m)'/>")]
    public void AViewportOfInfiniteSizeDraws(string body) => Draw(body, 10).Dispose();

    [Fact]
    public void NestedUsesUnderAGradientAreMeasuredOnce()
    {
        StringBuilder defs = new($"<defs>{Gradient}<rect id='u0' width='1' height='1'/>");
        for (int i = 1; i <= 18; i++)
        {
            defs.Append(CultureInfo.InvariantCulture, $"<use id='u{i}' href='#u{i - 1}'/>");
        }

        Allocating(20 << 20, () => Load($"{defs}</defs><g fill='url(#p)'><use href='#u18'/></g>", 10));
    }

    [Fact]
    public void AUseChainIsSearchedForCyclesOnce()
    {
        StringBuilder defs = new("<defs>");
        StringBuilder uses = new();
        for (int i = 0; i < 4000; i++)
        {
            defs.Append(CultureInfo.InvariantCulture, $"<g id='g{i}' display='none'><use href='#g{i + 1}'/></g>");
            uses.Append(CultureInfo.InvariantCulture, $"<use href='#g{i}'/>");
        }

        string svg = $"{defs}<g id='g4000'/></defs>{uses}";
        Allocating(60 << 20, () => Load(svg, 10));
    }

    [Theory]
    [InlineData("<g transform='scale(1e-20)'><g transform='scale(1e-20)'><rect width='5' height='5'/></g></g>")]
    [InlineData("<g transform='scale(1e-20)'><g transform='scale(1e-20)'><path d='M0 0L5 5' marker-start='url(#k)'/></g></g>")]
    public void AContextPaintThatOverflowsIsLeftOut(string content) =>
        Draw($"<defs>{Gradient}<marker id='k'><rect width='1' height='1'/></marker><g id='a'>{content}</g></defs><use href='#a' fill='url(#p)' stroke='url(#p)'/>", 10).Dispose();

    [Fact]
    [Trait("Category", "Timing")]
    public void ManySpansInOneChunkLayOutLinearly()
    {
        SvgDocument.Parse($"<svg {Ns}><text y='20'>a</text></svg>", new SvgLoadOptions { Fonts = s_fonts.Value });
        Within(5, () => Load($"<text y='20'>{Repeat("<tspan>x</tspan>", 30_000)}</text>", 10));
    }

    [Fact]
    public void SpansOfDifferentSizesDoNotShapeTheWholeTextEach()
    {
        StringBuilder spans = new();
        for (int i = 0; i < 1500; i++)
        {
            spans.Append(CultureInfo.InvariantCulture, $"<tspan font-size='{5 + (i / 10000f)}'>a</tspan>");
        }

        Load("<text y='10'>a</text>", 10);
        Allocating(150 << 20, () => Load($"<text y='10'>{spans}</text>", 10));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ALongSpanInAnotherFontMergesLinearly()
    {
        Load("<text y='10'>a</text>", 10);
        Within(5, () => Load($"<text y='20'>a<tspan font-size='9'>{new string('x', 60_000)}</tspan></text>", 10));
    }

    [Fact]
    public void TextCopiedByTrefStopsAtTheLimit()
    {
        SafetyLimits limits = SafetyLimits.Default with { MaxMetadataBytes = 2_000 };
        SvgDocument document = Load(
            $"<defs><text id='t'>{new string('a', 100)}</text></defs><text y='10'>{Repeat("<tref xlink:href='#t'/>", 100)}</text>",
            10,
            new SvgLoadOptions { Context = new EgamiContext { Limits = limits } });
        Assert.Contains(document.Warnings, w => w.Id == "Svg.BadReference");
    }

    [Theory]
    [InlineData("Hello<tspan font-weight='bold'> world</tspan>", 11)]
    [InlineData("Hello <tspan> world</tspan>", 11)]
    [InlineData("<tspan> world</tspan>", 5)]
    [InlineData("<tspan>Hello</tspan><tspan> world</tspan>", 11)]
    public void TheSpaceAtTheStartOfASpanSeparatesWords(string text, int glyphs) =>
        Assert.Equal(glyphs, Glyphs(Load($"<text y='20'>{text}</text>", 100).RenderTree));

    private static IEnumerable<SvgImage> Images(SvgNode node) => node switch
    {
        SvgImage image => [image],
        SvgGroup group => group.Children.SelectMany(Images),
        _ => [],
    };

    private static int Glyphs(SvgNode node) => node switch
    {
        SvgTextRun run => run.Run.Count,
        SvgGroup group => group.Children.Sum(Glyphs),
        _ => 0,
    };

    private static EgamiContext Limited(long totalBytes) => new() { Limits = SafetyLimits.Default with { MaxTotalBytes = totalBytes } };

    private static SvgDocument Load(string body, int size, SvgLoadOptions? options = null) => SvgDocument.Parse(
        $"<svg {Ns} width='{size}' height='{size}' font-family='Noto Sans' font-size='10'>{body}</svg>", (options ?? new SvgLoadOptions()) with { Fonts = s_fonts.Value });

    private static Raster<Rgba8> Draw(string body, int size) => Load(body, size).Rasterize<Rgba8>();

    private static string Data(string type, byte[] data) => $"data:{type};base64,{Convert.ToBase64String(data)}";

    private static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void Allocating(long most, Action action) => Assert.InRange(Allocated(action), 0, most);

    // Runs on a thread of its own, so an action that never returns fails the test instead of hanging the run.
    private static void Within(int seconds, Action action)
    {
        Exception? error = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                error = e;
            }
        })
        { IsBackground = true };
        Stopwatch watch = Stopwatch.StartNew();
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(seconds)), $"Still running after {watch.Elapsed.TotalSeconds:F0} seconds.");
        Assert.Null(error);
    }

    private static string Repeat(string text, int count) => new StringBuilder(text.Length * count).Insert(0, text, count).ToString();
}
