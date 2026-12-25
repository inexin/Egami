using System.Globalization;
using System.Text;

using Egami.Svg.Animation;
using Egami.Svg.Reading;

namespace Egami.Svg.Tests;

/// <summary>Bounds on what a small animated file can cost in memory and steps.</summary>
public sealed class AnimationLimitTests
{
    [Fact]
    public void ManyKeyframeOffsetsAndDeclarationsAreGroupedOnce()
    {
        string offsets = string.Join(',', Enumerable.Range(0, 3_000).Select(i => (i * 0.03).ToString("0.##", CultureInfo.InvariantCulture) + "%"));
        SvgDocument document = Parse("<style>@keyframes a{" + offsets + "{" + Repeat("x:0;", 3_000) + "}} rect{animation:a 1s infinite}</style><rect width='1' height='1'/>");
        Finishes(() => _ = document.RenderTreeAt(TimeSpan.FromSeconds(0.5)));
    }

    [Fact]
    public void ElementsRunAtMostSoManyCssAnimations()
    {
        SvgDocument document = Parse("<style>@keyframes a{to{x:1}} rect{animation-name:a" + Repeat(",a", 2_000) + "}</style>" + Repeat("<rect/>", 500));
        SvgTimeline? timeline = null;
        long allocated = Allocated(() => timeline = Build(document));
        Assert.Equal(500, timeline!.CssAnimations.Count);
        Assert.Equal(128, timeline.CssAnimations[0].Animations.Count);
        Assert.Same(timeline.CssAnimations[0].Animations, timeline.CssAnimations[^1].Animations);
        Assert.InRange(allocated, 0, 30_000_000);
    }

    [Fact]
    public void ACutLoopTakesMemoryInProportionToItsSize()
    {
        const int Count = 4_000;
        StringBuilder body = new("<rect>");
        for (int i = 1; i <= Count; i++)
        {
            body.Append(CultureInfo.InvariantCulture, $"<set id='a{i}' attributeName='x' to='1' begin='a{(i == 1 ? Count : i - 1)}.begin'/>");
        }

        SvgDocument document = Parse(body.Append("</rect>").ToString());
        long allocated = Allocated(() => _ = Build(document));
        Assert.InRange(allocated, 0, 30_000_000);
    }

    [Fact]
    public void InstanceTimesCountTowardsTheBudget()
    {
        string source = string.Join(';', Enumerable.Range(0, 3_000).Select(i => (i * 0.001).ToString("0.###", CultureInfo.InvariantCulture)));
        string follower = string.Join(';', Enumerable.Range(0, 3_000).Select(i => "s.begin+" + (1 + (i * 0.00001)).ToString("0.#####", CultureInfo.InvariantCulture) + "s"));
        SvgDocument document = Parse($"<rect><set id='s' attributeName='x' to='1' begin='{source}' dur='1s'/><set attributeName='y' to='1' begin='{follower}'/></rect>");
        SvgTimeline? timeline = null;
        long allocated = Allocated(() => timeline = Build(document));
        Assert.True(timeline!.Truncated);
        Assert.InRange(allocated, 0, 60_000_000);
    }

    [Fact]
    public void RepeatedTimingValuesAreReadOnce()
    {
        List<SvgTimingValue> values = SvgTiming.ParseList("s.begin;1s;s.begin;1;s.end", out int errors);
        Assert.Equal(0, errors);
        Assert.Equal(3, values.Count);
        Assert.Equal(2, SvgTiming.ParseList(Repeat("s.begin;2s;", 100), out _).Count);
    }

    [Fact]
    public void MotionsAlongOnePathShareItsMeasure()
    {
        string data = "M0 0" + Repeat("c1 1 2 2 3 0", 1_000);
        SvgDocument document = Parse($"<path id='p' d='{data}'/>" + Repeat("<rect><animateMotion dur='1s'><mpath href='#p'/></animateMotion></rect>", 100)
            + Repeat("<rect><animateMotion dur='1s' calcMode='linear'><mpath href='#p'/></animateMotion></rect>", 100));
        long allocated = Allocated(() => _ = Build(document));
        Assert.InRange(allocated, 0, 30_000_000);
    }

    [Theory]
    [InlineData(0.2, 10, 0)]
    [InlineData(0.4, 20, 0)]
    [InlineData(0.6, 40, 0)]
    [InlineData(0.8, 0, 0)]
    [InlineData(1, 0, 10)]
    public void LinearMotionStepsThroughThePathsVertices(double p, float x, float y)
    {
        SvgDocument document = Parse("<rect><animateMotion dur='1s' calcMode='linear' path='M0 0 M0 0 L10 0 a5 5 0 0 1 10 0 h20 z l0 10'/></rect>");
        SvgMotionFunction motion = Build(document).Animations[0].Motion!;
        System.Numerics.Matrix3x2 m = motion.Evaluate(p, 0);
        Assert.Equal(x, m.M31, 0.01f);
        Assert.Equal(y, m.M32, 0.01f);
    }

    [Fact]
    public void FreezingAMixedLengthKeepsItsValue()
    {
        SvgDocument document = Parse("<rect width='10' height='10'><animate attributeName='x' from='10%' to='20px' dur='1s'/></rect>");
        SvgDocument frozen = document.Freeze(TimeSpan.FromSeconds(0.25));
        SvgElement rect = frozen.Root.Elements("rect").First();
        Assert.Equal("x: calc(7.5% + 5px);", rect.Attributes["style"]);
    }

    private static SvgDocument Parse(string body) => SvgDocument.Parse($"<svg xmlns='http://www.w3.org/2000/svg' width='100' height='100'>{body}</svg>");

    private static SvgTimeline Build(SvgDocument document) => SvgTimeline.Build(document, new SvgReport(strict: false));

    private static string Repeat(string text, int count) => new StringBuilder(text.Length * count).Insert(0, text, count).ToString();

    private static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    // Runs on a thread of its own, so an action that never returns fails the test instead of holding the run.
    private static void Finishes(Action action)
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
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The call did not return.");
        Assert.Null(error);
    }
}
