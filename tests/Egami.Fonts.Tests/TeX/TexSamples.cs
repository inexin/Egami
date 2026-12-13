namespace Egami.Fonts.Tests.TeX;

/// <summary>Built fonts the tests share.</summary>
internal static class TexSamples
{
    public const int One = TfmBuilder.One;

    /// <summary>A text font with two characters' programs, a kern, a list, a recipe and seven parameters.</summary>
    public static TfmBuilder Text()
    {
        var font = new TfmBuilder { Face = 2, SevenBitSafe = true };
        font.Widths.AddRange([3 * One / 4, -One / 8]);
        font.Heights.AddRange([One * 2 / 3, One]);
        font.Depths.Add(One / 5);
        font.Italics.Add(One / 100);
        font.Characters("abfix()[");
        font.Character('b', width: 3, height: 1, depth: 1, italic: 1);
        font.Character('(', width: 1, tag: 2, remainder: ')');
        font.Recipes.Add([(byte)'[', 0, (byte)'[', (byte)'x']);
        font.Character('[', tag: 3, remainder: 0);
        font.Label('f').Ligature('f', 0, 'x').Ligature('i', 0, 'b', skip: 128);
        font.Label('a').Kern('b', -One / 10, skip: 128);
        font.Label('x').Ligature('i', 0, 'b', skip: 128);
        font.Parameters.AddRange([One / 4, One / 3, One / 6, One / 9, One * 43 / 100, One, One / 9]);
        return font;
    }

    /// <summary>Every ligature kind, as (x, y) pairs: x is a letter for the op, y is <c>y</c>, the inserted character <c>z</c>.</summary>
    public static readonly (char First, int Op)[] Kinds =
    [
        ('A', 0), ('B', 1), ('C', 2), ('D', 3), ('E', 5), ('F', 6), ('G', 7), ('H', 11),
    ];

    /// <summary>
    /// A font whose pair (x, y) has one ligature of each kind, with a kern between every pair of characters that shows which
    /// pairs the cursor visits afterwards.
    /// </summary>
    public static TfmBuilder AllKinds()
    {
        var font = new TfmBuilder();
        font.Characters("ABCDEFGHyz");
        foreach ((char x, int op) in Kinds)
        {
            font.Label(x).Ligature('y', op, 'z').Kern('z', x * 16).Kern(x, 1, skip: 128);
        }

        font.Label('z').Kern('y', 'z' * 16).Kern('z', 2, skip: 128);
        font.Label('y').Kern('y', 'y' * 16, skip: 128);
        return font;
    }

    /// <summary>A font with a right boundary character and a left boundary program.</summary>
    /// <param name="boundary">The boundary character's code; the font has it when it is a lower-case letter here.</param>
    public static TfmBuilder Boundaries(char boundary = '|')
    {
        var font = new TfmBuilder();
        font.Characters("abcdefgh");
        font.Step(255, boundary, 0, 0);
        // a before the right boundary: a ligature that takes the boundary's place.
        font.Label('a').Ligature(boundary, 0, 'h', skip: 128);
        font.Label('b').Kern(boundary, 100, skip: 128);
        font.Label('c').Ligature(boundary, 2, 'h', skip: 128);
        font.Label('d').Ligature(boundary, 3, 'h', skip: 128);
        int left = font.Program.Count;
        font.Kern('e', 7).Ligature('f', 0, 'g').Ligature('g', 1, 'h', skip: 128);
        font.Step(255, 0, left >> 8, left & 255);
        return font;
    }

    /// <summary>A shaped run as text: the characters, each followed by its kern in raw units where it has one.</summary>
    public static string Describe(Egami.Fonts.TeX.TexShapedRun run)
    {
        var text = new System.Text.StringBuilder();
        if (run.LeadingKern.Raw != 0)
        {
            text.Append('<').Append(run.LeadingKern.Raw).Append('>');
        }

        foreach (var c in run.Characters)
        {
            text.Append((char)c.Code);
            if (c.Kern.Raw != 0)
            {
                text.Append('<').Append(c.Kern.Raw).Append('>');
            }
        }

        return text.ToString();
    }
}
