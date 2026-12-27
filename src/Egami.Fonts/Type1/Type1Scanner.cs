using System.Buffers.Text;

namespace Egami.Fonts.Type1;

internal enum Type1TokenKind
{
    End,

    /// <summary>A name without a slash, such as def.</summary>
    Name,

    /// <summary>A literal name; <see cref="Type1Scanner.Token"/> has it without the slash.</summary>
    LiteralName,

    Number,

    /// <summary>A string; the token is its bytes between the parentheses, escapes as written.</summary>
    String,

    /// <summary>One of [ ] { } &lt;&lt; &gt;&gt;, or a hexadecimal string.</summary>
    Delimiter,
}

// The tokens of the PostScript a Type 1 font program is written in, as far as its dictionaries need them (PostScript Language
// Reference Manual, section 3.2). Nothing is run.
internal ref struct Type1Scanner(ReadOnlySpan<byte> data, int position)
{
    private readonly ReadOnlySpan<byte> _data = data;

    // Made at the first string that does not end: bit i is set when a string whose bytes start at i ends.
    private ulong[]? _ending;

    public int Position = position;

    public ReadOnlySpan<byte> Token { get; private set; }

    public Type1TokenKind Kind { get; private set; }

    /// <summary>Gets the value of a <see cref="Type1TokenKind.Number"/>.</summary>
    public double Number { get; private set; }

    public static bool IsSpace(byte c) => c is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0;

    private static bool IsRegular(byte c) => !IsSpace(c)
        && c is not ((byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%');

    public readonly bool Is(ReadOnlySpan<byte> name) => Kind == Type1TokenKind.Name && Token.SequenceEqual(name);

    public Type1TokenKind Next()
    {
        while (Position < _data.Length)
        {
            byte c = _data[Position];
            if (IsSpace(c))
            {
                Position++;
            }
            else if (c == '%')
            {
                int end = _data[Position..].IndexOfAny((byte)'\r', (byte)'\n');
                Position = end < 0 ? _data.Length : Position + end;
            }
            else
            {
                break;
            }
        }

        Number = 0;
        if (Position >= _data.Length)
        {
            Token = default;
            return Kind = Type1TokenKind.End;
        }

        int start = Position;
        byte first = _data[Position++];
        switch (first)
        {
            case (byte)'(':
                return ReadString();
            case (byte)'/':
                // An immediately evaluated name (//x) reads as the literal one.
                if (Position < _data.Length && _data[Position] == '/')
                {
                    Position++;
                }

                start = Position;
                SkipRegular();
                Token = _data[start..Position];
                return Kind = Type1TokenKind.LiteralName;
            case (byte)'<':
                if (Position < _data.Length && _data[Position] == '<')
                {
                    Position++;
                }
                else
                {
                    int end = _data[Position..].IndexOf((byte)'>');
                    Position = end < 0 ? _data.Length : Position + end + 1;
                }

                Token = _data[start..Position];
                return Kind = Type1TokenKind.Delimiter;
            case (byte)'>':
                if (Position < _data.Length && _data[Position] == '>')
                {
                    Position++;
                }

                Token = _data[start..Position];
                return Kind = Type1TokenKind.Delimiter;
            case (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)')':
                Token = _data[start..Position];
                return Kind = Type1TokenKind.Delimiter;
        }

        SkipRegular();
        Token = _data[start..Position];
        if ((char.IsAsciiDigit((char)first) || first is (byte)'-' or (byte)'+' or (byte)'.')
            && Utf8Parser.TryParse(Token, out double value, out int used) && used == Token.Length && double.IsFinite(value))
        {
            Number = value;
            return Kind = Type1TokenKind.Number;
        }

        if (char.IsAsciiDigit((char)first) && TryReadRadix(Token, out int radix))
        {
            Number = radix;
            return Kind = Type1TokenKind.Number;
        }

        return Kind = Type1TokenKind.Name;
    }

    // PostScript's radix numbers, base#digits with a base of 2 to 36 (PLRM 3.2.2): 32 bits, read as two's complement.
    private static bool TryReadRadix(ReadOnlySpan<byte> token, out int value)
    {
        value = 0;
        int at = token.IndexOf((byte)'#');
        if (at is < 1 or > 2 || at == token.Length - 1 || !Utf8Parser.TryParse(token[..at], out int radix, out int used) || used != at || radix is < 2 or > 36)
        {
            return false;
        }

        long total = 0;
        foreach (byte b in token[(at + 1)..])
        {
            int digit = char.IsAsciiDigit((char)b) ? b - '0' : char.IsAsciiLetter((char)b) ? (b | 0x20) - 'a' + 10 : radix;
            total = (total * radix) + digit;
            if (digit >= radix || total > uint.MaxValue)
            {
                return false;
            }
        }

        value = unchecked((int)(uint)total);
        return true;
    }

    /// <summary>Reads a whole number that fits in an <see cref="int"/>.</summary>
    public bool NextInteger(out int value)
    {
        value = 0;
        if (Next() != Type1TokenKind.Number || Number != Math.Floor(Number) || Number is < int.MinValue or > int.MaxValue)
        {
            return false;
        }

        value = (int)Number;
        return true;
    }

    private void SkipRegular()
    {
        while (Position < _data.Length && IsRegular(_data[Position]))
        {
            Position++;
        }
    }

    // Parentheses nest, and a backslash takes the next byte with it.
    private Type1TokenKind ReadString()
    {
        int start = Position;
        int depth = 1;
        bool ends = _ending is null || (_ending[start >> 6] & (1UL << start)) != 0;
        while (ends && Position < _data.Length)
        {
            byte c = _data[Position++];
            if (c == '\\')
            {
                Position = Math.Min(Position + 1, _data.Length);
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && --depth == 0)
            {
                Token = _data[start..(Position - 1)];
                return Kind = Type1TokenKind.String;
            }
        }

        // A string that does not end: give up on the parenthesis and go on after it.
        _ending ??= Endings(_data);
        Position = start;
        Token = _data.Slice(start - 1, 1);
        return Kind = Type1TokenKind.Delimiter;
    }

    // One pass from the end, counting the closing parentheses that no later opening one takes. A parenthesis after an odd
    // number of backslashes is escaped, as ReadString reads one that starts after a parenthesis.
    private static ulong[] Endings(ReadOnlySpan<byte> data)
    {
        var ending = new ulong[(data.Length >> 6) + 1];
        int open = 0;
        for (int i = data.Length - 1; i >= 0; i--)
        {
            byte c = data[i];
            if (c is (byte)'(' or (byte)')')
            {
                int backslashes = 0;
                while (i > backslashes && data[i - backslashes - 1] == '\\')
                {
                    backslashes++;
                }

                if ((backslashes & 1) == 0)
                {
                    open = c == ')' ? open + 1 : Math.Max(0, open - 1);
                }
            }

            if (open > 0)
            {
                ending[i >> 6] |= 1UL << i;
            }
        }

        return ending;
    }
}
