namespace Egami.Css;

/// <summary>
/// Custom properties and var() substitution for one element (CSS Variables 1): resolves the element's custom properties in
/// dependency order, makes every property in a reference cycle invalid at computed-value time, and substitutes var() in other
/// values with fallbacks.
/// </summary>
internal sealed class CssVariables(
    Dictionary<string, IReadOnlyList<CssComponentValue>> raw,
    Dictionary<string, IReadOnlyList<CssComponentValue>?> own,
    CssComputedStyle? parent,
    CssCascadedStyle cascaded)
{
    // Substitution results of more than this many component values, counted at every depth, are invalid, which stops
    // exponential growth.
    private const int MaxLength = 65536;

    // What all substitutions for one element may add up to; past it, the remaining values are invalid.
    private const int MaxTotalLength = 4 * MaxLength;

    // Substituted values nested deeper than this are invalid, since they are walked recursively.
    private const int MaxNesting = 256;

    // Deeper chains of custom properties referring to each other are invalid, which bounds the recursion.
    private const int MaxDepth = 200;

    private readonly Dictionary<string, IReadOnlyList<CssComponentValue>> _raw = raw;
    private readonly Dictionary<string, IReadOnlyList<CssComponentValue>?> _own = own;
    private readonly CssComputedStyle? _parent = parent;
    private readonly CssCascadedStyle _cascaded = cascaded;

    // Tarjan's strongly connected components: the properties of one component are all in a cycle with each other. _open
    // holds the lowest index each property on the stack reaches; a property in _done has its value.
    // All three are made when the first custom property is resolved: most elements declare none.
    private Dictionary<string, (int Index, int Low)>? _open;
    private HashSet<string>? _done;
    private List<string>? _stack;
    private Dictionary<string, (CssDeclaration Declaration, CssOrigin Origin)>? _rolledBack;
    private int _visited;
    private int _depth;
    private int _remaining = MaxTotalLength;

    public static bool ContainsVar(IReadOnlyList<CssComponentValue> values)
    {
        foreach (CssComponentValue value in values)
        {
            switch (value)
            {
                case CssFunction function:
                    if (function.NameIs("var") || ContainsVar(function.Arguments))
                    {
                        return true;
                    }

                    break;
                case CssSimpleBlock block:
                    if (ContainsVar(block.Content))
                    {
                        return true;
                    }

                    break;
            }
        }

        return false;
    }

    public void ResolveAll()
    {
        foreach (string name in _raw.Keys)
        {
            Resolve(name);
        }
    }

    private void Resolve(string name)
    {
        _open ??= new(StringComparer.Ordinal);
        _done ??= new(StringComparer.Ordinal);
        _stack ??= [];
        if (_done.Contains(name) || _open.ContainsKey(name))
        {
            return;
        }

        if (_depth >= MaxDepth)
        {
            _done.Add(name);
            _own[name] = null;
            return;
        }

        IReadOnlyList<CssComponentValue> value = _raw[name];
        int index = _visited++;
        int low = index;
        bool refersToItself = false;
        _open[name] = (index, low);
        _stack.Add(name);
        List<string> references = [];
        CollectReferences(value, references);
        foreach (string reference in references)
        {
            if (!_raw.ContainsKey(reference))
            {
                continue;
            }

            refersToItself |= reference == name;
            _depth++;
            Resolve(reference);
            _depth--;
            if (_open.TryGetValue(reference, out (int Index, int Low) open))
            {
                low = Math.Min(low, open.Low);
            }
        }

        if (low < index)
        {
            _open[name] = (index, low);
            return;
        }

        // 'name' is the first of its component; the others are above it on the stack.
        bool cyclic = refersToItself || _stack[^1] != name;
        string member;
        do
        {
            member = _stack[^1];
            _stack.RemoveAt(_stack.Count - 1);
            _open.Remove(member);
            _done.Add(member);
            if (cyclic)
            {
                _own[member] = null;
            }
        }
        while (member != name);

        if (!cyclic)
        {
            Assign(name, ContainsVar(value) ? Substitute(value) : value);
        }
    }

    // A value that is only a CSS-wide keyword after substitution acts as the keyword (CSS Variables 1 section 3).
    private void Assign(string name, IReadOnlyList<CssComponentValue>? value)
    {
        switch (value is null ? null : CssCascade.SubstitutedKeyword(value))
        {
            case null:
                _own[name] = value;
                break;
            case "initial":
                _own[name] = null;
                break;
            case "revert" or "revert-layer":
                RollBack(name);
                break;
            default:
                _own[name] = _parent?.Lookup(name);
                break;
        }
    }

    private void RollBack(string name)
    {
        CssDeclaration? declaration;
        CssOrigin origin;
        if (_rolledBack is not null && _rolledBack.TryGetValue(name, out (CssDeclaration Declaration, CssOrigin Origin) earlier))
        {
            (declaration, origin) = earlier;
        }
        else
        {
            _cascaded.TryGetDeclaration(name, out declaration, out origin);
            while (declaration is not null && CssCascade.IsCssWideKeyword(declaration.Value) is "revert" or "revert-layer")
            {
                declaration = origin == CssOrigin.UserAgent ? null : _cascaded.GetRolledBack(name, origin, out origin);
            }
        }

        do
        {
            declaration = origin == CssOrigin.UserAgent ? null : _cascaded.GetRolledBack(name, origin, out origin);
        }
        while (declaration is not null && CssCascade.IsCssWideKeyword(declaration.Value) is "revert" or "revert-layer");

        switch (declaration is null ? "unset" : CssCascade.IsCssWideKeyword(declaration.Value))
        {
            case null:
                (_rolledBack ??= new(StringComparer.Ordinal))[name] = (declaration!, origin);
                _raw[name] = declaration!.Value;
                _done!.Remove(name);
                Resolve(name);
                break;
            case "initial":
                _own[name] = null;
                break;
            default:
                _own[name] = _parent?.Lookup(name);
                break;
        }
    }

    // Every custom property a value refers to, including inside var() fallbacks.
    private static void CollectReferences(IReadOnlyList<CssComponentValue> values, List<string> references)
    {
        foreach (CssComponentValue value in values)
        {
            switch (value)
            {
                case CssFunction function:
                    if (function.NameIs("var") && ParseVar(function, out string? name, out _))
                    {
                        references.Add(name);
                    }

                    CollectReferences(function.Arguments, references);
                    break;
                case CssSimpleBlock block:
                    CollectReferences(block.Content, references);
                    break;
            }
        }
    }

    // var( <custom-property-name> [ , <declaration-value>? ]? )
    private static bool ParseVar(CssFunction function, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? name, out List<CssComponentValue>? fallback)
    {
        name = null;
        fallback = null;
        IReadOnlyList<CssComponentValue> arguments = function.Arguments;
        int i = 0;
        while (i < arguments.Count && arguments[i].IsWhitespace)
        {
            i++;
        }

        if (i >= arguments.Count || arguments[i] is not CssTokenValue { Token: { Kind: CssTokenKind.Ident } ident } || !ident.Value.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }

        i++;
        while (i < arguments.Count && arguments[i].IsWhitespace)
        {
            i++;
        }

        if (i < arguments.Count)
        {
            if (!arguments[i].IsToken(CssTokenKind.Comma))
            {
                return false;
            }

            fallback = [];
            for (int k = i + 1; k < arguments.Count; k++)
            {
                fallback.Add(arguments[k]);
            }

            fallback = CssSyntax.Trim(fallback);
        }

        name = ident.Value;
        return true;
    }

    private IReadOnlyList<CssComponentValue>? Lookup(string name)
    {
        if (_own.TryGetValue(name, out IReadOnlyList<CssComponentValue>? value))
        {
            return value;
        }

        if (_raw.ContainsKey(name))
        {
            // Not resolved yet: only during a cycle, which makes it invalid.
            return null;
        }

        return _parent?.Lookup(name);
    }

    /// <summary>Substitutes var() in a value; null when a reference fails without a fallback or the result is too large.</summary>
    public IReadOnlyList<CssComponentValue>? Substitute(IReadOnlyList<CssComponentValue> values)
    {
        int limit = Math.Min(MaxLength, _remaining);
        int budget = limit;
        IReadOnlyList<CssComponentValue>? result = null;
        if (values.Count == 1 && values[0] is CssFunction only && only.NameIs("var") && ParseVar(only, out string? name, out _) && Lookup(name) is { } shared)
        {
            // A value that is one var() is the referenced value: share it instead of copying it.
            budget--;
            if (Measure(shared, 0, ref budget))
            {
                result = shared;
            }
        }
        else
        {
            List<CssComponentValue> list = [];
            if (Substitute(values, list, ref budget, 0, 0))
            {
                result = list;
            }
        }

        _remaining -= limit - Math.Max(budget, 0);
        return result;
    }

    // Takes a value's component values at every depth from the budget; false when they, or its nesting, are too much.
    private static bool Measure(IReadOnlyList<CssComponentValue> values, int nesting, ref int budget)
    {
        int count = values.Count;
        for (int i = 0; i < count; i++)
        {
            if (--budget < 0)
            {
                return false;
            }

            IReadOnlyList<CssComponentValue>? inner = values[i] switch
            {
                CssFunction function => function.Arguments,
                CssSimpleBlock block => block.Content,
                _ => null,
            };
            if (inner is not null && (nesting >= MaxNesting || !Measure(inner, nesting + 1, ref budget)))
            {
                return false;
            }
        }

        return true;
    }

    // 'depth' counts the fallbacks and brackets being substituted, 'nesting' only the brackets around the result.
    private bool Substitute(IReadOnlyList<CssComponentValue> values, List<CssComponentValue> result, ref int budget, int depth, int nesting)
    {
        if (depth > MaxDepth || nesting > MaxNesting)
        {
            return false;
        }

        foreach (CssComponentValue value in values)
        {
            switch (value)
            {
                case CssFunction function when function.NameIs("var"):
                    {
                        if (--budget < 0 || !ParseVar(function, out string? name, out List<CssComponentValue>? fallback))
                        {
                            return false;
                        }

                        IReadOnlyList<CssComponentValue>? referenced = Lookup(name);
                        if (referenced is not null)
                        {
                            if (!Measure(referenced, nesting, ref budget))
                            {
                                return false;
                            }

                            result.AddRange(referenced);
                        }
                        else if (fallback is null || !Substitute(fallback, result, ref budget, depth + 1, nesting))
                        {
                            return false;
                        }

                        break;
                    }

                case CssFunction function when ContainsVar(function.Arguments):
                    {
                        List<CssComponentValue> arguments = [];
                        if (--budget < 0 || !Substitute(function.Arguments, arguments, ref budget, depth + 1, nesting + 1))
                        {
                            return false;
                        }

                        result.Add(function with { Arguments = arguments });
                        break;
                    }

                case CssSimpleBlock block when ContainsVar(block.Content):
                    {
                        List<CssComponentValue> content = [];
                        if (--budget < 0 || !Substitute(block.Content, content, ref budget, depth + 1, nesting + 1))
                        {
                            return false;
                        }

                        result.Add(block with { Content = content });
                        break;
                    }

                case CssFunction function:
                    if (--budget < 0 || (function.Arguments.Count > 0 && (nesting >= MaxNesting || !Measure(function.Arguments, nesting + 1, ref budget))))
                    {
                        return false;
                    }

                    result.Add(value);
                    break;

                case CssSimpleBlock block:
                    if (--budget < 0 || (block.Content.Count > 0 && (nesting >= MaxNesting || !Measure(block.Content, nesting + 1, ref budget))))
                    {
                        return false;
                    }

                    result.Add(value);
                    break;

                default:
                    if (--budget < 0)
                    {
                        return false;
                    }

                    result.Add(value);
                    break;
            }
        }

        return true;
    }
}
