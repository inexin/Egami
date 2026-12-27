namespace Egami.Css.Tests;

public sealed class CascadeValueTests
{
    private static (CssCascade Cascade, TestElement Root) Setup(string css, string xml)
    {
        return (new CssCascade([(CssStyleSheet.Parse(css), CssOrigin.Author)]), TestElement.Parse(xml));
    }

    // Computes the styles from the root down to the element with the id "c" (or the root).
    private static CssComputedStyle Compute(string css, string xml = """<svg id="c"/>""")
    {
        (CssCascade cascade, TestElement root) = Setup(css, xml);
        List<TestElement> path = [];
        for (TestElement? e = root.FindById("c"); e is not null; e = e.ParentElement)
        {
            path.Insert(0, e);
        }

        CssComputedStyle? style = null;
        foreach (TestElement element in path)
        {
            style = cascade.Compute(cascade.Cascade(element), style);
        }

        return style!;
    }

    private const string Nested = """<svg id="p"><g id="c"/></svg>""";

    [Theory]
    [InlineData("(color: var(--x))")]
    [InlineData("(margin: var(--x))")]
    [InlineData("(all: initial)")]
    [InlineData("(all: var(--x))")]
    public void SupportsAcceptsVarAndAll(string condition)
    {
        Assert.Equal("red", Compute($"@supports {condition} {{ svg {{ color: red }} }}").GetValueText("color"));
    }

    [Theory]
    [InlineData("(no-such-property: var(--x))")]
    [InlineData("(all: red)")]
    [InlineData("(color:)")]
    public void SupportsStillRejects(string condition)
    {
        Assert.NotEqual("red", Compute($"@supports {condition} {{ svg {{ color: red }} }}").GetValueText("color"));
    }

    [Theory]
    [InlineData("text-transform", "uppercase")]
    [InlineData("font-family", "Arial")]
    [InlineData("content", "\"a\"")]
    public void EmptyValueIsDropped(string property, string value)
    {
        Assert.Equal(value, Compute($"svg {{ {property}: {value}; {property}: }}").GetValueText(property));
    }

    [Fact]
    public void EmptyFontVariantIsDropped()
    {
        Assert.Equal("small-caps", Compute("svg { font-variant: small-caps; font-variant: }").GetValueText("font-variant-caps"));
    }

    [Fact]
    public void ValueThatSubstitutesToNothingIsUnset()
    {
        Assert.Equal("Arial", Compute("#p { font-family: Arial } #c { --e: ; font-family: var(--e) }", Nested).GetValueText("font-family"));
    }

    [Fact]
    public void RepeatedClassNamesStillMatch()
    {
        CssComputedStyle style = Compute(".a { color: red } .b { opacity: 0.5 }", """<svg id="c" class="a b a a b"/>""");
        Assert.Equal("red", style.GetValueText("color"));
        Assert.Equal("0.5", style.GetValueText("opacity"));
    }

    // Every class name is looked at once: 150,000 distinct names, and 50,000 repeats of a name a rule uses after them.
    [Fact]
    [Trait("Category", "Timing")]
    public async Task ManyClassNamesStayLinear()
    {
        string classes = string.Join(' ', Enumerable.Range(0, 150_000).Select(i => "c" + i)) + string.Concat(Enumerable.Repeat(" x", 50_000));
        (CssCascade cascade, TestElement root) = Setup(".x { color: red }", $"""<svg class="{classes}"/>""");
        Task<string?> work = Task.Run(() => cascade.Cascade(root).GetValueText("color"), TestContext.Current.CancellationToken);
        Assert.Equal("red", await work.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("hsl(210 calc(40% + 10%) 50%)", "hsl(210 50% 50%)")]
    [InlineData("rgb(0 0 0 / calc(100% / 2))", "rgb(0 0 0 / 50%)")]
    [InlineData("rgb(calc(50%) min(10%, 20%) 0%)", "rgb(50% 10% 0%)")]
    public void PercentageMathInColors(string value, string same)
    {
        Assert.True(CssColor.TryParse(value, out CssColor color));
        Assert.True(CssColor.TryParse(same, out CssColor expected));
        Assert.Equal(expected, color);
    }

    [Theory]
    [InlineData("hsl(calc(10%) 50% 50%)")]
    [InlineData("rgb(calc(10% + 1px) 0 0)")]
    [InlineData("rgb(calc(1px) 0 0)")]
    public void OtherMathStaysInvalidInColors(string value)
    {
        Assert.False(CssColor.TryParse(value, out _));
    }

    [Theory]
    [InlineData("letter-spacing", "0.1em", 4)]
    [InlineData("word-spacing", "1ex", 20)]
    [InlineData("text-indent", "1ch", 20)]
    [InlineData("line-height", "2em", 80)]
    [InlineData("line-height", "150%", 60)]
    public void InheritedFontRelativeLengthsKeepTheSettersFont(string property, string value, double expected)
    {
        CssLengthContext context = new(10, 16, 100, 100) { PercentBase = 10 };
        CssComputedStyle style = Compute($"#p {{ font-size: 40px; {property}: {value} }} #c {{ font-size: 10px }}", Nested);
        Assert.True(style.TryResolveLength(property, context, out double pixels));
        Assert.Equal(expected, pixels, 6);
    }

    [Fact]
    public void ExplicitInheritKeepsTheSettersFont()
    {
        CssLengthContext context = new(10, 16, 100, 100);
        CssComputedStyle style = Compute(
            "#p { font-size: 40px; margin-left: 2em } #c { font-size: 10px; margin-left: inherit; margin-right: 2em }", Nested);
        Assert.True(style.TryResolveLength("margin-left", context, out double left));
        Assert.True(style.TryResolveLength("margin-right", context, out double right));
        Assert.Equal((80, 20), (left, right));
    }

    [Fact]
    public void TheSameRuleOnParentAndChildResolvesAgainstEachFont()
    {
        CssComputedStyle style = Compute("* { margin-left: 2em; letter-spacing: 1em } #p { font-size: 40px } #c { font-size: 10px }", Nested);
        Assert.True(style.TryResolveLength("margin-left", new CssLengthContext(10, 16, 100, 100), out double margin));
        Assert.True(style.TryResolveLength("letter-spacing", new CssLengthContext(10, 16, 100, 100), out double spacing));
        Assert.Equal((20, 10), (margin, spacing));
    }

    [Theory]
    [InlineData("color: var(--none, initial)", "color", "canvastext")]
    [InlineData("color: var(--none, inherit)", "color", "red")]
    [InlineData("opacity: var(--none, inherit)", "opacity", "0.5")]
    [InlineData("opacity: var(--none, unset)", "opacity", "1")]
    [InlineData("color: var(--none, revert)", "color", "red")]
    [InlineData("margin: var(--none, inherit)", "margin-left", "4px")]
    [InlineData("margin: var(--none, initial)", "margin-left", "0")]
    [InlineData("--a: var(--none, inherit); color: var(--a)", "color", "lime")]
    [InlineData("--a: var(--none, initial); color: var(--a, blue)", "color", "blue")]
    public void KeywordFromVarActsAsTheKeyword(string declarations, string property, string expected)
    {
        CssComputedStyle style = Compute($"#p {{ color: red; opacity: 0.5; margin-left: 4px; --a: lime }} #c {{ {declarations} }}", Nested);
        string? initial = CssPropertyRegistry.CreateDefault().TryGetProperty("color", out CssPropertyDefinition? color)
            ? CssComponentValue.Serialize(color.Initial!)
            : null;
        Assert.Equal(expected == "canvastext" ? initial : expected, style.GetValueText(property));
    }

    [Fact]
    public void RevertFromVarRollsBackToTheOriginBelow()
    {
        CssCascade cascade = new(
        [
            (CssStyleSheet.Parse("svg { color: green; --a: teal }"), CssOrigin.User),
            (CssStyleSheet.Parse("svg { color: var(--none, revert); --a: var(--none, revert); background-color: var(--a) }"), CssOrigin.Author),
        ]);
        CssComputedStyle style = cascade.Compute(cascade.Cascade(TestElement.Parse("<svg/>")), null);
        Assert.Equal("green", style.GetValueText("color"));
        Assert.Equal("teal", style.GetValueText("background-color"));
    }

    [Theory]
    [InlineData("--x: var(--y) var(--z); --y: var(--x); --z: var(--y, red); color: var(--z, blue)")]
    [InlineData("--x: var(--y) var(--z); --y: var(--x); --z: var(--y, red); color: var(--x, blue)")]
    [InlineData("--a: var(--b) var(--c); --b: var(--a); --c: var(--d, red); --d: var(--a, red); color: var(--c, blue)")]
    [InlineData("--s: var(--s, red); color: var(--s, blue)")]
    public void EveryPropertyOfACycleIsInvalid(string declarations)
    {
        Assert.Equal("blue", Compute($"svg {{ {declarations} }}").GetValueText("color"));
    }

    [Fact]
    public void ReferenceToACycleUsesItsFallback()
    {
        Assert.Equal("red", Compute("svg { --a: var(--b); --b: var(--a); --c: var(--a, red); color: var(--c) }").GetValueText("color"));
    }

    [Theory]
    [InlineData("bolder", "bolder")]
    [InlineData("lighter", "lighter")]
    public void FontShorthandTakesRelativeWeights(string weight, string expected)
    {
        CssComputedStyle style = Compute($"svg {{ font: italic {weight} 14px/1.2 Arial }}");
        Assert.Equal(expected, style.GetValueText("font-weight"));
        Assert.Equal("14px", style.GetValueText("font-size"));
    }

    [Theory]
    [InlineData(":nth-child(3)", 1)]
    [InlineData(":nth-last-child(2)", 1)]
    [InlineData(":nth-child(-n+3)", 3)]
    public void CountingSiblingsStopsOnceTheIndexIsPast(string selector, int matches)
    {
        Sibling[] siblings = Sibling.Row(1000);
        CssCascade cascade = new([(CssStyleSheet.Parse($"{selector} {{ color: red }}"), CssOrigin.Author)]);
        Assert.Equal(matches, siblings.Count(e => cascade.Cascade(e).GetValueText("color") == "red"));
        Assert.InRange(siblings[0].Walks.Count, 1, 5000);
    }

    // A row of siblings that counts how often one of them is asked for a neighbour.
    private sealed class Sibling : ICssElement
    {
        private Sibling[] _row = [];
        private int _index;

        public sealed class Counter
        {
            public int Count { get; set; }
        }

        public required Counter Walks { get; init; }

        public static Sibling[] Row(int count)
        {
            Counter walks = new();
            Sibling[] row = [.. Enumerable.Range(0, count).Select(_ => new Sibling { Walks = walks })];
            for (int i = 0; i < count; i++)
            {
                row[i]._row = row;
                row[i]._index = i;
            }

            return row;
        }

        public string LocalName => "g";

        public string? NamespaceUri => null;

        public ICssElement? Parent => null;

        public ICssElement? PreviousSibling => Step(_index - 1);

        public ICssElement? NextSibling => Step(_index + 1);

        public ICssElement? FirstChild => null;

        public bool IsEmpty => true;

        public string? Id => null;

        public IEnumerable<CssAttribute> Attributes => [];

        public bool HasClass(string name) => false;

        public string? GetAttribute(string localName, string? namespaceUri) => null;

        private Sibling? Step(int index)
        {
            Walks.Count++;
            return (uint)index < (uint)_row.Length ? _row[index] : null;
        }
    }
}
