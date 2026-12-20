namespace Egami.Css;

// Corner shapes (CSS Borders and Box Decorations 4): the corner-*-shape longhands, their shorthands, and the corner
// shorthands that set a shape and a radius together. The flow-relative forms are not here.
internal static partial class CssBoxProperties
{
    // Each side's two corners, in the order its shorthands take their values, as indices into s_corners.
    private static readonly int[][] s_sideCorners = [[0, 1], [1, 2], [3, 2], [0, 3]];

    // <corner-shape-value> as its superellipse parameter K.
    internal static bool TryCornerShape(CssComponentValue value, out double k)
    {
        k = 0;
        if (value is CssTokenValue { Token: { Kind: CssTokenKind.Ident } ident })
        {
            double? keyword = CssText.ToAsciiLower(ident.Value) switch
            {
                "round" => 1,
                "squircle" => 2,
                "square" => double.PositiveInfinity,
                "bevel" => 0,
                "scoop" => -1,
                "notch" => double.NegativeInfinity,
                _ => null,
            };
            k = keyword ?? 0;
            return keyword is not null;
        }

        if (value is not CssFunction function || !function.NameIs("superellipse") || CssLength.Single(function.Arguments) is not { } argument)
        {
            return false;
        }

        switch (argument)
        {
            case CssTokenValue { Token: { Kind: CssTokenKind.Number } number }:
                k = number.Number;
                return true;
            case CssTokenValue when argument.IsIdent("infinity"):
                k = double.PositiveInfinity;
                return true;
            case CssTokenValue when argument.IsIdent("-infinity"):
                k = double.NegativeInfinity;
                return true;
            case CssFunction when CssCalc.TryParse(argument, out CssCalc? calc) && calc.IsNumber:
                double result = calc.Resolve(static _ => double.NaN);
                k = double.IsNaN(result) ? 0 : result; // A NaN that leaves calc() is 0 (CSS Values 4).
                return true;
            default:
                return false;
        }
    }

    private static bool IsCornerShape(CssComponentValue value) => TryCornerShape(value, out _);

    private static void AddCorners(CssPropertyRegistry registry)
    {
        foreach (string corner in s_corners)
        {
            registry.Register(new("corner-" + corner + "-shape", false, "round") { Validate = v => One(v, IsCornerShape) });
        }

        registry.RegisterShorthand(new CssShorthandDefinition("corner-shape", [.. s_corners.Select(ShapeName)], ExpandCornerShape));
        registry.RegisterShorthand(new CssShorthandDefinition("corner", [.. s_corners.Select(ShapeName), .. s_corners.Select(RadiusName)], ExpandCorners));
        for (int i = 0; i < 4; i++)
        {
            string corner = s_corners[i];
            registry.RegisterShorthand(new CssShorthandDefinition("corner-" + corner, [ShapeName(corner), RadiusName(corner)], v => ExpandCorner(v, corner)));

            string side = s_sides[i];
            string[] two = [.. s_sideCorners[i].Select(c => s_corners[c])];
            registry.RegisterShorthand(new CssShorthandDefinition("corner-" + side + "-shape", [.. two.Select(ShapeName)], v => ExpandSideShape(v, two)));
            registry.RegisterShorthand(new CssShorthandDefinition("corner-" + side, [.. two.Select(ShapeName), .. two.Select(RadiusName)], v => ExpandSide(v, two)));
        }
    }

    private static string ShapeName(string corner) => "corner-" + corner + "-shape";

    private static string RadiusName(string corner) => "border-" + corner + "-radius";

    // Splits "<shapes> || <radius>": up to 'most' shapes, all before or all after the radius.
    private static bool TrySplit(IReadOnlyList<CssComponentValue> value, int most, out List<CssComponentValue> shapes, out List<CssComponentValue> radius)
    {
        List<CssComponentValue> items = Items(value);
        int first = items.FindIndex(i => !IsCornerShape(i));
        if (first != 0)
        {
            int count = first < 0 ? items.Count : first;
            shapes = items[..count];
            radius = items[count..];
        }
        else
        {
            int start = items.FindLastIndex(i => !IsCornerShape(i)) + 1;
            shapes = items[start..];
            radius = items[..start];
        }

        return items.Count > 0 && shapes.Count <= most && !radius.Any(IsCornerShape);
    }

    // corner-shape: one to four shapes for the top-left, top-right, bottom-right and bottom-left corners.
    private static List<CssDeclaration>? ExpandCornerShape(IReadOnlyList<CssComponentValue> value)
    {
        List<CssComponentValue> items = Items(value);
        if (items.Count is < 1 or > 4 || !items.All(IsCornerShape))
        {
            return null;
        }

        CssComponentValue[] four = FourSides(items);
        return [.. s_corners.Select((corner, i) => new CssDeclaration(ShapeName(corner), [four[i]]))];
    }

    // corner-top-shape and the other sides: one or two shapes.
    private static List<CssDeclaration>? ExpandSideShape(IReadOnlyList<CssComponentValue> value, string[] corners)
    {
        List<CssComponentValue> items = Items(value);
        if (items.Count is < 1 or > 2 || !items.All(IsCornerShape))
        {
            return null;
        }

        return [new CssDeclaration(ShapeName(corners[0]), [items[0]]), new CssDeclaration(ShapeName(corners[1]), [items[^1]])];
    }

    // corner-top-left and the other corners: <corner-shape-value> || <border-top-left-radius>.
    private static List<CssDeclaration>? ExpandCorner(IReadOnlyList<CssComponentValue> value, string corner)
    {
        if (!TrySplit(value, 1, out List<CssComponentValue> shapes, out List<CssComponentValue> radius))
        {
            return null;
        }

        // <length-percentage>{1,2}, or one before and one after a slash.
        if (radius is [_, var slash, _] && slash.IsDelim('/'))
        {
            radius.RemoveAt(1);
        }

        if (radius.Count > 2 || !radius.All(IsPadding))
        {
            return null;
        }

        return
        [
            new CssDeclaration(ShapeName(corner), [shapes.Count > 0 ? shapes[0] : Parse("round")[0]]),
            new CssDeclaration(RadiusName(corner), radius.Count > 0 ? Spaced(radius) : Parse("0")),
        ];
    }

    // corner-top and the other sides: <corner-top-shape> || <border-top-radius>.
    private static List<CssDeclaration>? ExpandSide(IReadOnlyList<CssComponentValue> value, string[] corners)
    {
        if (!TrySplit(value, 2, out List<CssComponentValue> shapes, out List<CssComponentValue> radius))
        {
            return null;
        }

        CssComponentValue[] h = [Parse("0")[0], Parse("0")[0]];
        CssComponentValue[]? v = null;
        if (radius.Count > 0)
        {
            int slash = radius.FindIndex(i => i.IsDelim('/'));
            List<CssComponentValue> horizontal = slash < 0 ? radius : radius[..slash];
            List<CssComponentValue>? vertical = slash < 0 ? null : radius[(slash + 1)..];
            if (!IsOneOrTwoRadii(horizontal) || (vertical is not null && !IsOneOrTwoRadii(vertical)))
            {
                return null;
            }

            h = [horizontal[0], horizontal[^1]];
            v = vertical is null ? null : [vertical[0], vertical[^1]];
        }

        List<CssDeclaration> result = [];
        for (int i = 0; i < 2; i++)
        {
            result.Add(new CssDeclaration(ShapeName(corners[i]), [shapes.Count > 0 ? shapes[Math.Min(i, shapes.Count - 1)] : Parse("round")[0]]));
            result.Add(new CssDeclaration(RadiusName(corners[i]), v is null ? [h[i]] : [h[i], s_space, v[i]]));
        }

        return result;

        static bool IsOneOrTwoRadii(List<CssComponentValue> items) => items.Count is 1 or 2 && items.All(IsPadding);
    }

    // corner: <corner-shape> || <border-radius>.
    private static List<CssDeclaration>? ExpandCorners(IReadOnlyList<CssComponentValue> value)
    {
        if (!TrySplit(value, 4, out List<CssComponentValue> shapes, out List<CssComponentValue> radius))
        {
            return null;
        }

        List<CssDeclaration>? result = ExpandCornerShape(shapes.Count > 0 ? Spaced(shapes) : Parse("round"));
        List<CssDeclaration>? radii = ExpandBorderRadius(radius.Count > 0 ? Spaced(radius) : Parse("0"));
        return result is null || radii is null ? null : [.. result, .. radii];
    }
}
