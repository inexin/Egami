namespace Egami.Css;

/// <summary>
/// One pass of a <see cref="CssCascade"/> over a tree, such as the styling of a whole document. It remembers where siblings
/// stand, so sibling selectors such as <c>:nth-child(2n)</c>, <c>:last-of-type</c>, <c>a ~ b</c> and <c>:has(~ x)</c> do not
/// count the same siblings again for every element.
/// </summary>
/// <remarks>
/// The tree must not change while the pass is in use: after a change, make a new pass. A pass is used by one thread at a time;
/// the cascade itself can serve several passes at once.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Css.cs" region="cascade-pass"/>
/// </example>
public sealed class CssCascadePass
{
    // A walk past this many siblings is worth remembering; a shorter one is cheaper to repeat.
    internal const int ShortWalk = 64;

    private static readonly object AnyType = new();
    internal static readonly object SameType = new();

    private readonly CssCascade _cascade;

    // Per kind of counting (every sibling, the same type, or an 'of' selector list): each counted element's place.
    private Dictionary<object, Dictionary<ICssElement, (int Index, int Count)>>? _places;

    // Per compound: the first and last place among a parent's children that match it (0 for none).
    private Dictionary<Compound, Dictionary<ICssElement, (int First, int Last)>>? _matches;

    /// <summary>Starts a pass.</summary>
    /// <param name="cascade">The cascade.</param>
    public CssCascadePass(CssCascade cascade)
    {
        ArgumentNullException.ThrowIfNull(cascade);
        _cascade = cascade;
    }

    /// <summary>
    /// Cascades the declarations that apply to an element, as
    /// <see cref="CssCascade.Cascade(ICssElement, IReadOnlyList{CssDeclaration}?, IReadOnlyList{CssDeclaration}?, string?)"/>
    /// does.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="presentationHints">Declarations from the document language's presentation attributes.</param>
    /// <param name="inlineStyle">The declarations of the element's <c>style</c> attribute.</param>
    /// <param name="pseudoElement">A pseudo-element such as <c>before</c>, or <see langword="null"/> for the element itself.</param>
    /// <returns>The winning declaration of each property.</returns>
    public CssCascadedStyle Cascade(ICssElement element, IReadOnlyList<CssDeclaration>? presentationHints = null, IReadOnlyList<CssDeclaration>? inlineStyle = null, string? pseudoElement = null) =>
        _cascade.CascadeIn(this, element, presentationHints, inlineStyle, pseudoElement);

    // The element's place among its siblings, counting all of them (of null), those of its type (of SameType) or those
    // matching an 'of' selector list.
    internal bool TryPlace(object? of, ICssElement element, in MatchContext context, out (int Index, int Count) place)
    {
        object kind = of ?? AnyType;
        _places ??= [];
        if (!_places.TryGetValue(kind, out Dictionary<ICssElement, (int Index, int Count)>? places))
        {
            places = new(ReferenceEqualityComparer.Instance);
            _places.Add(kind, places);
        }

        if (places.TryGetValue(element, out place))
        {
            return true;
        }

        if (element.Parent is not { } parent)
        {
            return false;
        }

        ComplexSelector[]? list = of as ComplexSelector[];
        Dictionary<(string, string), int>? types = ReferenceEquals(of, SameType) ? [] : null;
        List<(ICssElement Element, int Index, (string, string) Type)> counted = [];
        int all = 0;
        for (ICssElement? sibling = parent.FirstChild; sibling is not null; sibling = sibling.NextSibling)
        {
            if (--context.Steps < 0)
            {
                return false;
            }

            if (types is not null)
            {
                (string, string) type = (sibling.LocalName, sibling.NamespaceUri ?? "");
                int index = types.GetValueOrDefault(type) + 1;
                types[type] = index;
                counted.Add((sibling, index, type));
            }
            else if (list is null || SelectorMatcher.MatchesAny(list, sibling, context))
            {
                counted.Add((sibling, ++all, default));
            }
        }

        // Steps that ran out inside a match made it fail: such a count is not kept.
        if (context.Steps < 0)
        {
            return false;
        }

        foreach ((ICssElement sibling, int index, (string, string) type) in counted)
        {
            places[sibling] = (index, types is null ? all : types[type]);
        }

        return places.TryGetValue(element, out place);
    }

    // The places among the element's siblings (and itself) of the first and last that match the selector from compound
    // 'from' leftwards; from 0, the compound alone (a relative selector of :has(), whose anchor is then given).
    internal bool TryMatches(ComplexSelector selector, int from, ICssElement element, in MatchContext context, out (int First, int Last) range)
    {
        range = default;
        if (element.Parent is not { } parent)
        {
            return false;
        }

        Compound compound = selector.Compounds[from];
        _matches ??= [];
        if (!_matches.TryGetValue(compound, out Dictionary<ICssElement, (int First, int Last)>? matches))
        {
            matches = new(ReferenceEqualityComparer.Instance);
            _matches.Add(compound, matches);
        }

        if (matches.TryGetValue(parent, out range))
        {
            return true;
        }

        MatchContext unanchored = new(context.Scope, null, ref context.Steps, this);
        int index = 0;
        for (ICssElement? sibling = parent.FirstChild; sibling is not null; sibling = sibling.NextSibling)
        {
            index++;
            if (SelectorMatcher.MatchesFrom(selector, from, sibling, unanchored))
            {
                range = (range.First == 0 ? index : range.First, index);
            }

            if (context.Steps < 0)
            {
                return false;
            }
        }

        matches.Add(parent, range);
        return true;
    }
}
