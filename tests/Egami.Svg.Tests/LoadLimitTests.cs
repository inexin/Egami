using System.Text;

using Egami.Pixels;

namespace Egami.Svg.Tests;

/// <summary>Bounds on what loading a small or unusual file can cost.</summary>
public sealed class LoadLimitTests
{
    private const string Ns = "xmlns='http://www.w3.org/2000/svg'";

    [Fact]
    public void DeepNestingThroughUsesStopsOnASmallStack()
    {
        StringBuilder defs = new("<defs><g id='a0'><rect width='1' height='1'/></g>");
        for (int k = 1; k <= 30; k++)
        {
            defs.Append("<g id='a").Append(k).Append("'>").Append(Repeat("<g>", 250))
                .Append("<use href='#a").Append(k - 1).Append("'/>").Append(Repeat("</g>", 251));
        }

        string svg = $"<svg {Ns} width='10' height='10'>{defs}</defs><use href='#a30'/></svg>";
        OnThread(1024 * 1024, () =>
        {
            SvgDocument document = SvgDocument.Parse(svg);
            using Raster<Rgba8> raster = document.Rasterize<Rgba8>();
            Assert.Contains(document.Warnings, w => w.Id == "Svg.BadReference");
        });
    }

    [Fact]
    public void RepeatedAndTooManyWarningsAreLeftOut()
    {
        string copies = "<defs><g id='a'>" + Repeat("<rect x='q' width='9' height='9'/>", 20) + "</g></defs>" + Repeat("<use href='#a'/>", 20);
        SvgDocument same = SvgDocument.Parse($"<svg {Ns} width='9' height='9'>{copies}</svg>");
        Assert.InRange(same.Warnings.Count, 1, 20);

        SvgDocument many = SvgDocument.Parse($"<svg {Ns} width='9' height='9'>{Repeat("<rect x='q' width='9' height='9'/>", 1_500)}</svg>");
        Assert.Equal(1_001, many.Warnings.Count);
        Assert.Equal("Svg.WarningsLeftOut", many.Warnings[^1].Id);
    }

    [Fact]
    public void DtdDefaultAttributesCountTowardsALimit()
    {
        StringBuilder attributes = new();
        for (int i = 0; i < 100; i++)
        {
            attributes.Append(" a").Append(i).Append(" CDATA ''");
        }

        string svg = $"<!DOCTYPE svg [<!ATTLIST g{attributes}>]><svg {Ns} width='9' height='9'>{Repeat("<g/>", 200)}</svg>";
        SvgLoadOptions options = new() { Context = new EgamiContext { Limits = SafetyLimits.Default with { MaxTotalBytes = 1 << 20 } } };
        Assert.Throws<SvgException>(() => SvgDocument.Parse(svg, options));
    }

    [Fact]
    public void ManyAdjacentTextItemsAreJoinedOnce()
    {
        string svg = $"<svg {Ns} width='9' height='9'><desc>{Repeat("<![CDATA[abcdefgh]]>", 4_000)}x<![CDATA[y]]>z</desc></svg>";
        long before = GC.GetAllocatedBytesForCurrentThread();
        SvgDocument document = SvgDocument.Parse(svg);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 10_000_000);
        SvgContentList items = document.Root.Elements("desc").First().Children;
        Assert.Equal(4, items.Count);
        Assert.Equal(32_000, ((SvgTextContent)items[0]).Value.Length);
        Assert.Equal("x", ((SvgTextContent)items[1]).Value);
    }

    [Theory]
    [InlineData("width='1e39' height='1e39'")]
    [InlineData("viewBox='0 0 1e-44 1e-44' width='1%' height='1%'")]
    public void RasterizingASideThatIsNotAUsableNumberUsesTheFallback(string size)
    {
        SvgDocument document = SvgDocument.Parse($"<svg {Ns} {size}/>");
        using Raster<Rgba8> raster = document.Rasterize<Rgba8>(new SvgRenderOptions { Width = 100 });
        Assert.Equal((100, 100), (raster.Width, raster.Height));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void SiblingSelectorsOnManySiblingsStayLinear()
    {
        string svg = $"<svg {Ns} width='9' height='9'><style>g+g{{fill:red}}</style>{Repeat("<g/>", 200_000)}</svg>";
        OnThread(0, () => SvgDocument.Parse(svg));
    }

    [Fact]
    public void AReferenceHoldingANulIsReportedAsNotLoaded()
    {
        SvgLoadOptions options = new() { BaseUri = new Uri("file:///tmp/x.svg"), Resolver = SvgResolvers.SameDirectory(Path.GetTempPath()) };
        SvgDocument document = SvgDocument.Parse($"<svg {Ns} width='9' height='9'><image href='a%00b.png' width='9' height='9'/></svg>", options);
        Assert.Contains(document.Warnings, w => w.Id == "Svg.ImageNotLoaded");
    }

    private static string Repeat(string text, int count) => new StringBuilder(text.Length * count).Insert(0, text, count).ToString();

    // Runs on a thread of its own, with the given stack size, so an action that never returns fails the test.
    private static void OnThread(int stack, Action action)
    {
        Exception? error = null;
        Thread thread = new(
            () =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    error = e;
                }
            },
            stack)
        { IsBackground = true };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The call did not return.");
        Assert.Null(error);
    }
}
