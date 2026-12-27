using System.Numerics;

using Egami.Css;
using Egami.Drawing;
using Egami.Pixels;
using Egami.Svg.Animation;

namespace Egami.Svg.Tests;

/// <summary>Timing and value rules of SMIL and CSS animations.</summary>
public class AnimationRuleTests
{
    private const string Ns = "xmlns='http://www.w3.org/2000/svg'";

    private static SvgDocument Doc(string body) => SvgDocument.Parse($"<svg {Ns} width='100' height='100'>{body}</svg>");

    private static IEnumerable<SvgPath> Paths(SvgNode node) => node switch
    {
        SvgPath path => [path],
        SvgGroup group => group.Children.SelectMany(Paths),
        _ => [],
    };

    private static SvgPath Shape(SvgDocument document, double seconds) =>
        Paths(document.RenderTreeAt(TimeSpan.FromSeconds(seconds))).Single(p => p.Id == "r");

    private static string? Frozen(SvgDocument document, double seconds, string property)
    {
        SvgElement element = document.Freeze(TimeSpan.FromSeconds(seconds)).Root.Descendants().Single(e => e.Attributes["id"] == "r");
        string? style = element.Attributes["style"];
        return style is null ? element.Attributes[property]
            : CssDeclaration.ParseList(style).Where(d => d.Name == property).Select(d => CssComponentValue.Serialize(d.Value)).LastOrDefault()
                ?? element.Attributes[property];
    }

    [Theory]
    [InlineData("0s", "0.1s", 0.3)]
    [InlineData("1.1s", "0.3s", 1.4)]
    public void ARepeatBoundaryStartsTheNextRepetition(string begin, string dur, double time)
    {
        SvgTimeline timeline = AnimationTimingTests.Timeline(
            $"<rect><animate id='a' attributeName='x' values='0;100' begin='{begin}' dur='{dur}' repeatCount='indefinite'/></rect>");
        Assert.True(SvgAnimationFrame.TryState(timeline.FindById("a")!, time, out SvgAnimationFrame.Layer layer));
        Assert.Equal(0, layer.Progress);
    }

    [Theory]
    [InlineData(0.3, 3)]
    [InlineData(0.6, 6)]
    public void ACssRepeatBoundaryStartsTheNextIteration(double time, double iteration)
    {
        SvgDocument document = Doc("<style>@keyframes m { to { opacity: 0 } } #r { animation: m 0.1s linear infinite }</style><rect id='r' width='9' height='9'/>");
        Assert.Equal(1, Shape(document, time).Opacity);
        SvgCssAnimation animation = AnimationTimingTests.Timeline(
            "<style>@keyframes m { to { opacity: 0 } } #r { animation: m 0.1s linear infinite }</style><rect id='r'/>").CssAnimations[0].Animations[0];
        Assert.True(animation.TryProgress(time, out double progress, out double current));
        Assert.Equal((0, iteration), (progress, current));
    }

    [Theory]
    [InlineData("animation-fill-mode: FORWARDS")]
    [InlineData("animation-fill-mode: Both")]
    [InlineData("animation-fill-mode: forwards; animation-direction: ALTERNATE; animation-iteration-count: 1")]
    public void AnimationKeywordsIgnoreCase(string rule)
    {
        SvgDocument document = Doc($"<style>@keyframes m {{ to {{ opacity: 0 }} }} #r {{ animation: m 1s linear; {rule} }}</style><rect id='r' width='9' height='9'/>");
        Assert.Equal(0, Shape(document, 2).Opacity);
    }

    [Fact]
    public void DirectionAndCompositionKeywordsIgnoreCase()
    {
        SvgDocument document = Doc(
            "<style>@keyframes m { from { opacity: 0.2 } to { opacity: 0.4 } } #r { opacity: 0.5; animation: m 4s linear; animation-direction: Reverse; animation-composition: ADD }</style><rect id='r' width='9' height='9'/>");
        Assert.Equal(0.5 + 0.35, Shape(document, 1).Opacity, 4);
    }

    [Theory]
    [InlineData("from { opacity: var(--o) } to { opacity: var(--o) }", 0.25)]
    [InlineData("from { opacity: inherit } to { opacity: inherit }", 0.75)]
    [InlineData("from { opacity: INITIAL } to { opacity: unset }", 1)]
    public void KeyframesTakeVarAndCssWideKeywords(string keyframes, double opacity)
    {
        SvgDocument document = Doc(
            $"<style>@keyframes m {{ {keyframes} }} :root {{ --o: 0.25 }} g {{ opacity: 0.75 }} #r {{ opacity: 0.1; animation: m 1s infinite }}</style><g><rect id='r' width='9' height='9'/></g>");
        Assert.Equal(opacity, Shape(document, 0.5).Opacity, 4);
    }

    [Theory]
    [InlineData("stroke-dasharray", "0 100", "100 0", -0.09, "0 109")]
    [InlineData("stroke-width", "1px", "2px", -2.0, "0px")]
    [InlineData("rx", "0", "10", -0.5, "0")]
    [InlineData("stroke-miterlimit", "1", "4", -0.5, "1")]
    [InlineData("font-weight", "100", "900", 1.5, "1000")]
    [InlineData("x", "0", "10", -0.5, "-5")]
    public void AnOvershootingEasingStaysInRange(string property, string from, string to, double at, string expected)
    {
        SvgCssValueContext context = new(16, 16, 100, 100, new CssColor(0, 0, 0));
        Assert.Equal(expected, SvgCssValues.Interpolate(property, from, to, at, context));
    }

    [Theory]
    [InlineData("2em", "32px")]
    [InlineData("1.5em", "24px")]
    public void EmInAnAnimatedFontSizeIsTheParents(string to, string same)
    {
        const string Body = "<style>@keyframes g {{ to {{ font-size: {0} }} }} #r {{ font-size: 10px; animation: g 2s linear forwards }}</style><text id='r' y='50'>a</text>";
        SvgDocument em = Doc(string.Format(System.Globalization.CultureInfo.InvariantCulture, Body, to));
        SvgDocument px = Doc(string.Format(System.Globalization.CultureInfo.InvariantCulture, Body, same));
        Assert.Equal(Frozen(px, 1, "font-size"), Frozen(em, 1, "font-size"));
    }

    [Fact]
    public void CurrentColorInAnAnimatedColorIsTheParents()
    {
        SvgDocument document = Doc(
            "<style>@keyframes g { from { color: currentcolor } to { color: blue } } g { color: lime } #r { color: red; fill: currentcolor; animation: g 2s linear infinite }</style><g><rect id='r' width='9' height='9'/></g>");
        SolidPaint paint = Assert.IsType<SolidPaint>(Shape(document, 1).Fill);
        Assert.Equal(0, paint.Color.R, 2);
        Assert.Equal(0.5, paint.Color.G, 2);
        Assert.Equal(0.5, paint.Color.B, 2);
    }

    [Fact]
    public void AVerticalFlipInterpolatesAsASquash()
    {
        SvgCssValueContext context = new(16, 16, 100, 100, new CssColor(0, 0, 0));
        string text = SvgCssValues.Interpolate("transform", "matrix(1,0,0,1,0,0)", "matrix(1,0,0,-1,0,0)", 0.25, context);
        Assert.True(CssTransformList.TryParse(text, out CssTransformList? list));
        Matrix3x2 m = list.ToMatrix();
        Assert.Equal(1, m.M11, 4);
        Assert.Equal(0, m.M12, 4);
        Assert.Equal(0, m.M21, 4);
        Assert.Equal(0.5, m.M22, 4);
    }

    [Fact]
    public void ARepeatValueMovesALoopForward()
    {
        SvgTimeline timeline = AnimationTimingTests.Timeline(
            "<rect><animate id='a' attributeName='x' from='0' to='1' begin='0s;b.begin' dur='1s' repeatCount='indefinite'/>" +
            "<animate id='b' attributeName='y' from='0' to='1' begin='a.repeat(3)' dur='0.5s'/></rect>", out var report);
        Assert.DoesNotContain(report.Warnings, d => d.Id == "Svg.AnimationCycle");
        Assert.True(timeline.FindById("b")!.Intervals.Count > 1);
        Assert.Equal(3, timeline.FindById("a")!.Intervals[1].Begin, 9);
    }

    [Fact]
    public void RepeatedInstanceTimesAreRemovedOnce()
    {
        string begin = string.Concat(Enumerable.Repeat("0;", 1000)) + "1;1;2";
        SvgTimeline timeline = AnimationTimingTests.Timeline($"<rect><animate id='a' attributeName='x' from='0' to='1' dur='0.5s' begin='{begin}'/></rect>");
        Assert.Equal([0, 1, 2], timeline.FindById("a")!.Intervals.Select(i => i.Begin));
    }

    // Removing the duplicates one at a time would move 100,000 later times 200,000 times over.
    [Fact]
    [Trait("Category", "Timing")]
    public async Task ManyRepeatedInstanceTimesStayLinear()
    {
        string begin = string.Concat(Enumerable.Repeat("0;", 200_000)) + string.Join(';', Enumerable.Range(1, 100_000).Select(i => (i * 0.001).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Task<SvgTimeline> work = Task.Run(
            () => AnimationTimingTests.Timeline($"<rect><animate attributeName='x' from='0' to='1' dur='1ms' begin='{begin}'/></rect>"), TestContext.Current.CancellationToken);
        await work.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void AnIntervalMayBeginExactlyWhenTheLastEnds()
    {
        SvgTimeline timeline = AnimationTimingTests.Timeline(
            "<rect><animate id='a' attributeName='x' from='0' to='1' begin='0s;1.1s;2.2s;3.3s' dur='1.1s' restart='whenNotActive'/></rect>");
        Assert.Equal(4, timeline.FindById("a")!.Intervals.Count);
    }

    [Fact]
    public void RestartNeverPlaysTheFirstIntervalInTheDocumentsTime()
    {
        SvgTimeline timeline = AnimationTimingTests.Timeline(
            "<rect><animate id='a' attributeName='x' from='0' to='10' begin='-5s;2s;4s' dur='1s' restart='never'/></rect>");
        Assert.Equal([2], timeline.FindById("a")!.Intervals.Select(i => i.Begin));
    }

    [Theory]
    [InlineData("0s 5s forwards", 5)]
    [InlineData("0s 5s backwards", 5)]
    [InlineData("0s 5s", 0)]
    public void ADelayedZeroDurationAnimationHasItsDelayAsDuration(string animation, double seconds)
    {
        SvgDocument document = Doc($"<style>@keyframes show {{ to {{ opacity: 1 }} }} #r {{ opacity: 0; animation: show {animation} }}</style><rect id='r' width='9' height='9'/>");
        Assert.Equal(TimeSpan.FromSeconds(seconds), document.Animation.Duration);
    }

    [Fact]
    public void ADelayedZeroDurationAnimationShowsInTheFrames()
    {
        SvgDocument document = Doc("<style>@keyframes show { to { opacity: 1 } } #r { opacity: 0; animation: show 0s 1s forwards }</style><rect id='r' width='100' height='100'/>");
        using Raster<Rgba8> raster = document.RasterizeAnimation<Rgba8>(new SvgAnimationOptions { FrameRate = 4 });
        using Raster<Rgba8> last = raster.CopyFrame(raster.Frames.Count - 1);
        Assert.Equal(255, last.Row(50)[50].A);
    }
}
