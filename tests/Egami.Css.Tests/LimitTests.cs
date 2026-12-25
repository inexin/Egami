using System.Globalization;
using System.Text;

namespace Egami.Css.Tests;

/// <summary>Bounds on what a small style sheet can cost: stack, memory and steps.</summary>
public sealed class LimitTests
{
    [Fact]
    public void LongCalcProductsAreEvaluatedWithoutRecursion()
    {
        string text = "calc(1" + Repeat("*1", 50_000) + ")";
        bool parsed = false;
        bool number = false;
        double value = 0;
        OnSmallStack(() =>
        {
            parsed = CssCalc.TryParse(text, out CssCalc? calc);
            number = calc!.IsNumber && !calc.HasPercentage;
            value = calc.Resolve(_ => 1);
        });

        Assert.True(parsed);
        Assert.True(number);
        Assert.Equal(1, value);
    }

    [Theory]
    [InlineData("calc(2px * 3 / 2)", 3)]
    [InlineData("calc(12px / 2 / 3)", 2)]
    [InlineData("calc(2 * 3 * 4px)", 24)]
    public void ProductsKeepTheirOrder(string text, double expected)
    {
        Assert.True(CssCalc.TryParse(text, out CssCalc? calc));
        Assert.Equal(expected, calc.Resolve(_ => 1));
    }

    [Fact]
    public void RepeatedAllDeclarationsExpandOnce()
    {
        CssStyleSheet sheet = CssStyleSheet.Parse("rect{" + Repeat("all:unset;", 5_000) + "color:red}");
        long allocated = Allocated(() => _ = new CssCascade([(sheet, CssOrigin.Author)]));
        Assert.InRange(allocated, 0, 8_000_000);
    }

    [Fact]
    public void ManyAllRulesShareTheirExpansion()
    {
        CssStyleSheet sheet = CssStyleSheet.Parse(Repeat("rect{all:unset}", 10_000));
        long allocated = Allocated(() => _ = new CssCascade([(sheet, CssOrigin.Author)]));
        Assert.InRange(allocated, 0, 40_000_000);
    }

    [Fact]
    public void AllKeepsImportanceAndOrder()
    {
        CssStyleSheet sheet = CssStyleSheet.Parse(
            "rect { all: unset !important; color: red; all: initial; opacity: 0.5 !important; visibility: hidden }"
            + Repeat("rect { all: inherit }", 1_100) + "rect { fill: red; all: revert }");
        CssCascadedStyle style = new CssCascade([(sheet, CssOrigin.Author)]).Cascade(TestElement.Parse("<rect/>"));
        Assert.Equal("unset", style.GetValueText("color"));
        Assert.Equal("0.5", style.GetValueText("opacity"));
        Assert.Equal("unset", style.GetValueText("visibility"));

        CssStyleSheet normal = CssStyleSheet.Parse(Repeat("rect { all: inherit }", 1_100) + "rect { color: red; all: revert; display: none }");
        CssCascadedStyle last = new CssCascade([(normal, CssOrigin.Author)]).Cascade(TestElement.Parse("<rect/>"));
        Assert.Equal("revert", last.GetValueText("color"));
        Assert.Equal("none", last.GetValueText("display"));
    }

    [Fact]
    public void InfiniteChromaIsGamutMapped()
    {
        Assert.True(CssColor.TryParse("oklab(0.5 1e200 0)", out CssColor lab));
        CssColor polar = CssColor.FromColorSpace(CssColorSpace.Oklch, 0.5, double.PositiveInfinity, 0);
        CssColor first = default;
        CssColor second = default;
        Finishes(() =>
        {
            first = lab.ToSrgbGamutMapped();
            second = polar.ToSrgbGamutMapped();
        });

        Assert.Equal(CssColorSpace.Srgb, first.Space);
        Assert.Equal(CssColorSpace.Srgb, second.Space);
    }

    [Theory]
    [InlineData("(min-width:100px)and (max-width:2000px)")]
    [InlineData("(min-width:100px)and (max-width:2000px)and (min-height:1px)")]
    [InlineData("(max-width:1px)or (min-width:100px)")]
    [InlineData("screen and (min-width:100px)and (max-width:2000px)")]
    public void MediaConditionsNeedNoSpaceAfterAParenthesis(string text)
    {
        CssMediaQueryList list = CssMediaQueryList.Parse(text);
        Assert.True(list.Matches(CssMediaContext.Default));
        Assert.DoesNotContain("not all", list.MediaText, StringComparison.Ordinal);
    }

    [Fact]
    public void DeclarationsWithBlocksAreRejectedInOnePass()
    {
        string css = Repeat("a:b{}", 5_000);
        IReadOnlyList<CssDeclaration>? declarations = null;
        long allocated = Allocated(() => declarations = CssDeclaration.ParseList(css));
        Assert.Empty(declarations!);
        Assert.InRange(allocated, 0, 20_000_000);
    }

    [Fact]
    public void NestedRulesWithoutSemicolonsParseInOnePass()
    {
        string css = Repeat(".a{}", 200_000);
        Finishes(() => Assert.Empty(CssDeclaration.ParseList(css)));
    }

    [Theory]
    [InlineData("a: {}", 1)]
    [InlineData("a: {} !important", 1)]
    [InlineData("a: {} ! important ;b:c", 2)]
    [InlineData("a: {} {}", 1)]
    [InlineData("a: x {}; b:c", 1)]
    [InlineData("a: {} !important !important; b:c", 1)]
    [InlineData("--a: x {}", 1)]
    public void BlockValuesParseAsBefore(string css, int count) => Assert.Equal(count, CssDeclaration.ParseList(css).Count);

    [Fact]
    public void SubstitutionsShareOneBudgetPerElement()
    {
        StringBuilder css = new("* { --a:" + Repeat(" x", 10) + ";");
        css.Append("--b:").Append(Repeat(" var(--a)", 10)).Append(';');
        css.Append("--c:").Append(Repeat(" var(--b)", 10)).Append(';');
        css.Append("--d:").Append(Repeat(" var(--c)", 10)).Append(';');
        css.Append("--e:").Append(Repeat(" var(--d)", 3)).Append(';');
        for (int i = 0; i < 40; i++)
        {
            css.Append("--q").Append(i).Append(": y var(--e);");
        }

        css.Append("--one: var(--e); color: red }");
        CssComputedStyle style = Compute(css.ToString());

        int resolved = Enumerable.Range(0, 40).Count(i => style.TryGetValue("--q" + i, out _));
        Assert.InRange(resolved, 1, 6);
        Assert.Equal("red", style.GetValueText("color"));
    }

    [Fact]
    public void AValueThatIsOneVarSharesTheReferencedValue()
    {
        CssComputedStyle style = Compute("* { --a: x y z; --b: var(--a); --c: var(--b) }");
        Assert.True(style.TryGetValue("--a", out IReadOnlyList<CssComponentValue>? a));
        Assert.True(style.TryGetValue("--c", out IReadOnlyList<CssComponentValue>? c));
        Assert.Same(a, c);
    }

    [Fact]
    public void NestedReferencesCountTheirFullSize()
    {
        StringBuilder css = new("* { --a0: 1px;");
        for (int i = 1; i <= 24; i++)
        {
            css.Append(CultureInfo.InvariantCulture, $"--a{i}: calc(var(--a{i - 1}) + var(--a{i - 1}));");
        }

        css.Append('}');
        CssComputedStyle style = Compute(css.ToString());
        Assert.True(style.TryGetValue("--a8", out _));
        Assert.False(style.TryGetValue("--a20", out _));
        Assert.False(style.TryGetValue("--a24", out _));
    }

    [Fact]
    public void SubstitutedValuesHaveANestingLimit()
    {
        StringBuilder css = new("* { --a0: 1px;");
        for (int i = 1; i <= 4; i++)
        {
            css.Append(CultureInfo.InvariantCulture, $"--a{i}: calc({new string('(', 100)}var(--a{i - 1}){new string(')', 100)});");
        }

        css.Append("font-size: var(--a4) }");
        CssComputedStyle style = Compute(css.ToString());
        Assert.True(style.TryGetValue("--a2", out _));
        Assert.False(style.TryGetValue("--a3", out _));
        Assert.False(style.TryGetValue("--a4", out _));
    }

    [Fact]
    public void SelectorsHaveALimitOfCompounds()
    {
        Assert.True(CssSelectorList.TryParse("*" + Repeat("~*", 500), out _));
        Assert.False(CssSelectorList.TryParse("*" + Repeat("~*", 2_000), out _));
        string inner = "*" + Repeat(" *", 100);
        for (int i = 0; i < 8; i++)
        {
            inner = ":not(" + inner + ")" + Repeat(" *", 100);
        }

        Assert.False(CssSelectorList.TryParse(inner, out _));
    }

    [Fact]
    public void NestedNthOfSelectorsStopAtTheStepLimit()
    {
        TestElement parent = TestElement.Parse("<g>" + Repeat("<a/>", 160) + "</g>");
        const string Nth = ":nth-child(n of ";
        CssSelectorList nested = CssSelectorList.Parse(Nth + Nth + Nth + Nth + "*))))");
        Assert.True(nested.Matches(parent.Children[10]));
        Assert.False(nested.Matches(parent.Children[^1]));
        Assert.True(CssSelectorList.Parse(Nth + "a)").Matches(parent.Children[^1]));
    }

    [Fact]
    public void NestedLogicalSelectorsStopAtTheStepLimit()
    {
        TestElement leaf = TestElement.Parse(Repeat("<g>", 40) + Repeat("</g>", 40));
        while (leaf.Children.Count > 0)
        {
            leaf = leaf.Children[0];
        }

        string inner = ".none *";
        for (int i = 0; i < 8; i++)
        {
            inner = ":is(" + inner + ") *";
        }

        Assert.False(CssSelectorList.Parse(":not(" + inner + ")").Matches(leaf));
        Assert.True(CssSelectorList.Parse(":not(:is(:is(.none *) *) *)").Matches(leaf));

        CssCascade cascade = new([(CssStyleSheet.Parse(":not(" + inner + ") { color: red }"), CssOrigin.Author)]);
        Assert.Null(cascade.Cascade(leaf).GetValueText("color"));
    }

    private static CssComputedStyle Compute(string css)
    {
        CssCascade cascade = new([(CssStyleSheet.Parse(css), CssOrigin.Author)]);
        return cascade.Compute(cascade.Cascade(TestElement.Parse("<g/>")), null);
    }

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

    private static void OnSmallStack(Action action)
    {
        Thread thread = new(() => action(), 256 * 1024);
        thread.Start();
        thread.Join();
    }
}
