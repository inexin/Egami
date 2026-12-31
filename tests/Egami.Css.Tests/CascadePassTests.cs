namespace Egami.Css.Tests;

public sealed class CascadePassTests
{
    // An element whose sibling links are stored, and which counts how often they are followed.
    private sealed class Node(string name) : ICssElement
    {
        public static int Steps;
        private Node? _previous;
        private Node? _next;
        private Node? _first;
        private Node? _last;

        public string LocalName => name;

        public string? NamespaceUri => null;

        public ICssElement? Parent { get; private set; }

        public ICssElement? PreviousSibling
        {
            get
            {
                Steps++;
                return _previous;
            }
        }

        public ICssElement? NextSibling
        {
            get
            {
                Steps++;
                return _next;
            }
        }

        public ICssElement? FirstChild => _first;

        public bool IsEmpty => _first is null;

        public string? Id => null;

        public string? Class { get; init; }

        public IEnumerable<CssAttribute> Attributes => [];

        public bool HasClass(string value) => value == Class;

        public string? GetAttribute(string localName, string? namespaceUri) => localName == "class" && namespaceUri is null ? Class : null;

        public Node Add(Node child)
        {
            child.Parent = this;
            if (_last is null)
            {
                _first = child;
            }
            else
            {
                _last._next = child;
                child._previous = _last;
            }

            _last = child;
            return child;
        }
    }

    private static List<Node> Siblings(int count, Func<int, string> name)
    {
        Node root = new("svg");
        List<Node> children = [];
        for (int i = 0; i < count; i++)
        {
            children.Add(root.Add(new Node(name(i)) { Class = i % 3 == 0 ? "a" : null }));
        }

        return children;
    }

    [Theory]
    [InlineData("g:nth-child(2n)")]
    [InlineData("g:nth-last-child(2n+1)")]
    [InlineData("g:nth-of-type(3n)")]
    [InlineData("g:nth-last-of-type(3n)")]
    [InlineData("g:nth-child(2n of .a)")]
    [InlineData("g:nth-last-child(3n of .a, rect)")]
    [InlineData("g:first-of-type")]
    [InlineData("g:last-of-type")]
    [InlineData("g:only-of-type")]
    [InlineData("rect ~ g")]
    [InlineData("x ~ g")]
    [InlineData(".a ~ g.a")]
    [InlineData("rect ~ .a ~ g")]
    [InlineData("g:has(~ rect)")]
    [InlineData("g:has(~ x)")]
    [InlineData("g:not(:has(~ rect))")]
    [InlineData("g:has(~ :nth-child(5n))")]
    public void APassAgreesWithMatchingOneElementAlone(string selector)
    {
        Random random = new(1);
        List<Node> children = Siblings(400, i => i is 0 or 399 ? "circle" : i == 90 || i == 300 ? "rect" : random.Next(2) == 0 ? "g" : "path");
        CssCascadePass pass = new(new CssCascade([(CssStyleSheet.Parse(selector + " { fill: red }"), CssOrigin.Author)]));
        CssSelectorList alone = CssSelectorList.Parse(selector);

        // Twice, and from both ends, so what was remembered is read too.
        foreach (Node node in children.Concat(Enumerable.Reverse(children)))
        {
            Assert.Equal(alone.Matches(node), pass.Cascade(node).TryGetDeclaration("fill", out _));
        }
    }

    [Theory]
    [InlineData("g:nth-child(2n)")]
    [InlineData("g:nth-last-child(2n)")]
    [InlineData("g:nth-of-type(2n)")]
    [InlineData("g:nth-child(2n of .a)")]
    [InlineData("x ~ g")]
    [InlineData("g:has(~ x)")]
    public void APassCountsManySiblingsOnce(string selector)
    {
        const int Count = 20_000;
        AssertLinear(selector, Siblings(Count, _ => "g"));
    }

    [Fact]
    public void APassFindsAloneNamesOfTheirTypeOnce() => AssertLinear(":last-of-type", Siblings(20_000, i => "n" + i));

    [Fact]
    public void APassKeepsLittleForEachOfList()
    {
        const int Count = 3_000;
        const int Rules = 200;
        List<Node> children = Siblings(Count, _ => "g");
        string css = string.Concat(Enumerable.Repeat("g:not(:nth-child(n of *)) { fill: red }", Rules));
        CssCascadePass pass = new(new CssCascade([(CssStyleSheet.Parse(css), CssOrigin.Author)]));

        long before = GC.GetAllocatedBytesForCurrentThread();
        foreach (Node node in children)
        {
            pass.Cascade(node);
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 8_000_000);
    }

    private static void AssertLinear(string selector, List<Node> children)
    {
        CssCascadePass pass = new(new CssCascade([(CssStyleSheet.Parse(selector + " { fill: red }"), CssOrigin.Author)]));
        Node.Steps = 0;
        foreach (Node node in children)
        {
            pass.Cascade(node);
        }

        Assert.InRange(Node.Steps, 0, 500 * children.Count);
    }
}
