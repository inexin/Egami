namespace Egami.Css.Tests;

// Corner shapes (CSS Borders and Box Decorations 4). The value lists are taken from web-platform-tests
// css/css-borders/corner-shape/ (corner-*valid, invalid and computed), 3-clause BSD (data/wpt/LICENSE.md). The
// flow-relative properties in those files are not supported and left out. Egami.Css keeps a value as written, so the
// expected texts differ from WPT's serialization.
public sealed class CornerShapeTests
{
    private static readonly string[] s_corners = ["top-left", "top-right", "bottom-right", "bottom-left"];

    private static readonly TestElement s_tree = TestElement.Parse("""<html id="root"><body id="item"/></html>""");

    private static readonly CssPropertyRegistry s_registry = CssPropertyRegistry.CreateDefault();

    public static TheoryData<string> ShapeProperties => [.. s_corners.Select(c => "corner-" + c + "-shape")];

    private static CssCascadedStyle Cascade(string declarations)
    {
        CssCascade cascade = new([(CssStyleSheet.Parse("#item { " + declarations + " }"), CssOrigin.Author)]);
        return cascade.Cascade(s_tree.FindById("item")!);
    }

    private static CssComputedStyle Compute(string declarations)
    {
        CssCascade cascade = new([(CssStyleSheet.Parse("#item { " + declarations + " }"), CssOrigin.Author)]);
        return cascade.Compute(cascade.Cascade(s_tree.FindById("item")!), null);
    }

    private static bool Valid(string property, string value)
    {
        IReadOnlyList<CssComponentValue> values = CssComponentValue.ParseList(value);
        if (s_registry.TryGetShorthand(property, out CssShorthandDefinition? shorthand))
        {
            return shorthand.Expand(values) is not null;
        }

        Assert.True(s_registry.TryGetProperty(property, out CssPropertyDefinition? definition), property);
        return definition.Validate!(values);
    }

    [Theory]
    [MemberData(nameof(ShapeProperties))]
    public void LonghandValues(string property)
    {
        foreach (string value in (string[])
            [
                "round", "scoop", "notch", "bevel", "squircle", "square", "superellipse(2)", "superellipse(.5)", "superellipse(7)",
                "superellipse(0.3)", "superellipse(  0)", "superellipse(2 )", "superellipse(infinity)", "superellipse(-infinity)",
                "superellipse(-0.5)", "superellipse(-4)", "superellipse(calc(0.5 * 4))", "SuperEllipse(Infinity)", "ROUND",
            ])
        {
            Assert.True(Valid(property, value), value);
        }

        foreach (string value in (string[])
            [
                "auto", "none", "10px", "10%", "straight", "nonsense", "round round", "superellipse()", "superellipse(8 8)",
                "superellipse(,)", "superellipse(4,0.1)", "superellipse(foo)", "superellipse(1 abc)", "superellipse(--.3)",
                "superellipse(1px)", "superellipse(50%)", "superellipse(calc(1px))",
            ])
        {
            Assert.False(Valid(property, value), value);
        }
    }

    [Theory]
    [InlineData("corner-shape", "round round round round")]
    [InlineData("corner-shape", "round scoop")]
    [InlineData("corner-shape", "superellipse(0.5) superellipse(3) square")]
    [InlineData("corner-shape", "superellipse(-0.5) superellipse(3) square superellipse(-30)")]
    [InlineData("corner-shape", "bevel superellipse(2) squircle     round")]
    [InlineData("corner-top-shape", "bevel notch")]
    [InlineData("corner-right-shape", "superellipse(-2) squircle")]
    [InlineData("corner-bottom-shape", "superellipse(3)")]
    [InlineData("corner-left-shape", "scoop")]
    [InlineData("corner-top-left", "10px")]
    [InlineData("corner-top-left", "bevel")]
    [InlineData("corner-top-left", "0px round")]
    [InlineData("corner-top-left", "round 30%")]
    [InlineData("corner-top-left", "4px 2% round")]
    [InlineData("corner-top-left", "superellipse(-0.5) 30% 10px")]
    [InlineData("corner-top-left", "10px / 5px notch")]
    [InlineData("corner-top", "bevel 10px 20px")]
    [InlineData("corner-top", "4px 2% squircle")]
    [InlineData("corner-top", "round 10% / 2rem")]
    [InlineData("corner-top", "10px 20px / 5px bevel scoop")]
    [InlineData("corner", "10px")]
    [InlineData("corner", "bevel")]
    [InlineData("corner", "0% bevel")]
    [InlineData("corner", "bevel 0.25em")]
    [InlineData("corner", "superellipse(-0.5) 30% 10px")]
    [InlineData("corner", "round 5px / 3px")]
    [InlineData("corner", "10px 20px / 5px bevel")]
    [InlineData("corner", "1px 2px 3px bevel")]
    [InlineData("corner", "bevel scoop 2px")]
    [InlineData("corner", "square bevel bevel square 10px / 50%")]
    [InlineData("corner", "bevel 0 5px 5px 0 / 0 50% 50% 0")]
    public void ShorthandValid(string property, string value) => Assert.True(Valid(property, value));

    [Theory]
    [InlineData("corner-shape", "auto")]
    [InlineData("corner-shape", "10px")]
    [InlineData("corner-shape", "round round round round round")]
    [InlineData("corner-shape", "superellipse(1) / bevel")]
    [InlineData("corner-shape", "superellipse(1), superellipse(3)")]
    [InlineData("corner-top-shape", "auto round")]
    [InlineData("corner-left-shape", "round round round")]
    [InlineData("corner-right-shape", "superellipse(--.3) squircle")]
    [InlineData("corner-top-left", "auto")]
    [InlineData("corner-top-left", "normal")]
    [InlineData("corner-top-left", "-1px")]
    [InlineData("corner-top-left", "3% normal")]
    [InlineData("corner-top-left", "round round")]
    [InlineData("corner-top-left", "10px round 5px")]
    [InlineData("corner-top-left", "round / 10px")]
    [InlineData("corner-top-left", "10px / bevel")]
    [InlineData("corner-top-left", "4px / normal")]
    [InlineData("corner-top-left", "10px 5px / 3px")]
    [InlineData("corner-top-left", "1px 2px 3px")]
    [InlineData("corner-top", "10px round / 20px bevel")]
    [InlineData("corner-top", "round 10% / 2rem squircle")]
    [InlineData("corner-top", "1px 2px 3px")]
    [InlineData("corner-top", "bevel scoop round")]
    [InlineData("corner-top", "10px / 5px / 3px")]
    [InlineData("corner", "none")]
    [InlineData("corner", "36px round / 18px bevel / 28px scoop / 20px notch")]
    [InlineData("corner", "round 10px round")]
    [InlineData("corner", "round / 10px")]
    [InlineData("corner", "10px / bevel")]
    [InlineData("corner", "4px /")]
    [InlineData("corner", "1px 2px 3px 4px 5px")]
    [InlineData("corner", "4px / 2px 4% 1em 2% 2px")]
    [InlineData("corner", "4px angle 2% round")]
    public void ShorthandInvalid(string property, string value) => Assert.False(Valid(property, value));

    [Fact]
    public void RenamedCornersShorthandIsUnknown()
    {
        Assert.False(s_registry.TryGetShorthand("corners", out _));
        Assert.False(s_registry.TryGetProperty("corners", out _));
    }

    // Shapes and radii of the four corners, top-left first, as cascaded text; "-" for a longhand left alone.
    [Theory]
    [InlineData("corner-shape: bevel notch", "bevel notch bevel notch", "- - - -")]
    [InlineData("corner-shape: bevel notch scoop", "bevel notch scoop notch", "- - - -")]
    [InlineData("corner-shape: bevel notch scoop square", "bevel notch scoop square", "- - - -")]
    [InlineData("corner-top-shape: bevel notch", "bevel notch - -", "- - - -")]
    [InlineData("corner-right-shape: bevel notch", "- bevel notch -", "- - - -")]
    [InlineData("corner-bottom-shape: bevel notch", "- - notch bevel", "- - - -")]
    [InlineData("corner-left-shape: bevel notch", "bevel - - notch", "- - - -")]
    [InlineData("corner-bottom-shape: scoop", "- - scoop scoop", "- - - -")]
    [InlineData("corner-top-left: 10px bevel", "bevel - - -", "10px - - -")]
    [InlineData("corner-top-right: 10px / 5px notch", "- notch - -", "- 10px_5px - -")]
    [InlineData("corner-bottom-right: bevel", "- - bevel -", "- - 0 -")]
    [InlineData("corner-bottom-left: 4px 2%", "- - - round", "- - - 4px_2%")]
    [InlineData("corner-top: 10px bevel", "bevel bevel - -", "10px 10px - -")]
    [InlineData("corner-top: 10px 20px / 5px bevel scoop", "bevel scoop - -", "10px_5px 20px_5px - -")]
    [InlineData("corner-right: scoop 1px 2px", "- scoop scoop -", "- 1px 2px -")]
    [InlineData("corner-bottom: bevel notch 1px 2px", "- - notch bevel", "- - 2px 1px")]
    [InlineData("corner-left: notch", "notch - - notch", "0 - - 0")]
    [InlineData("corner: 10px", "round round round round", "10px 10px 10px 10px")]
    [InlineData("corner: bevel", "bevel bevel bevel bevel", "0 0 0 0")]
    [InlineData("corner: square bevel bevel square 10px / 50%", "square bevel bevel square", "10px_50% 10px_50% 10px_50% 10px_50%")]
    [InlineData("corner: bevel 0 5px 5px 0 / 0 50% 50% 0", "bevel bevel bevel bevel", "0_0 5px_50% 5px_50% 0_0")]
    [InlineData("corner-shape: bevel; corner: 10px", "round round round round", "10px 10px 10px 10px")]
    public void ShorthandsExpand(string declarations, string shapes, string radii)
    {
        CssCascadedStyle style = Cascade(declarations);
        string[] shape = shapes.Split(' '), radius = radii.Split(' ');
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(shape[i] == "-" ? null : shape[i], style.GetValueText("corner-" + s_corners[i] + "-shape"));
            Assert.Equal(radius[i] == "-" ? null : radius[i].Replace('_', ' '), style.GetValueText("border-" + s_corners[i] + "-radius"));
        }
    }

    [Theory]
    [InlineData("round", 1)]
    [InlineData("squircle", 2)]
    [InlineData("square", double.PositiveInfinity)]
    [InlineData("bevel", 0)]
    [InlineData("scoop", -1)]
    [InlineData("notch", double.NegativeInfinity)]
    [InlineData("superellipse(5)", 5)]
    [InlineData("superellipse(0.2)", 0.2)]
    [InlineData("superellipse( -1)", -1)]
    [InlineData("superellipse(-5.5)", -5.5)]
    [InlineData("superellipse(infinity)", double.PositiveInfinity)]
    [InlineData("superellipse(-infinity)", double.NegativeInfinity)]
    [InlineData("superellipse(calc(0.5 * 4))", 2)]
    public void Getter(string value, double expected)
    {
        Assert.True(Compute("corner-top-left-shape: " + value).TryGetCornerShape("corner-top-left-shape", out double k));
        Assert.Equal(expected, k);
    }

    [Theory]
    [InlineData("superellipse(5) round", "5 1 5 1")]
    [InlineData("bevel superellipse(0.1) round squircle", "0 0.1 1 2")]
    [InlineData("round scoop", "1 -1 1 -1")]
    [InlineData("superellipse(-1) superellipse(3) square", "-1 3 Infinity 3")]
    public void GetterAfterShorthand(string value, string expected)
    {
        CssComputedStyle style = Compute("corner-shape: " + value);
        IEnumerable<string> found = s_corners.Select(c => style.TryGetCornerShape("corner-" + c + "-shape", out double k)
            ? k.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "none");
        Assert.Equal(expected, string.Join(' ', found));
    }

    [Fact]
    public void InitialAndInvalid()
    {
        CssComputedStyle style = Compute("corner-top-left-shape: scoop; corner-top-left-shape: nonsense; color: red");
        Assert.True(style.TryGetCornerShape("corner-top-left-shape", out double k));
        Assert.Equal(-1, k); // The invalid declaration is dropped.
        Assert.True(style.TryGetCornerShape("corner-bottom-right-shape", out k));
        Assert.Equal(1, k); // Initial value: round.
        Assert.False(style.TryGetCornerShape("color", out _));
        Assert.False(style.TryGetCornerShape("corner-shape", out _));

        CssCascade cascade = new([(CssStyleSheet.Parse("#root { corner-shape: notch }"), CssOrigin.Author)]);
        CssComputedStyle root = cascade.Compute(cascade.Cascade(s_tree), null);
        CssComputedStyle child = cascade.Compute(cascade.Cascade(s_tree.FindById("item")!), root);
        Assert.True(child.TryGetCornerShape("corner-top-left-shape", out k));
        Assert.Equal(1, k); // Not inherited.
    }
}
