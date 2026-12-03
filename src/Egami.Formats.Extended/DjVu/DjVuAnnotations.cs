using System.Text;

namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// The metadata a page's annotations hold (DjVu v3 specification 8.3.4): the annotation text is a list of parenthesized
/// expressions; <c>(metadata (key "value") ...)</c> gives key and value pairs and <c>(xmp "...")</c> an XMP packet. The view
/// settings (background, zoom, mode, align), mapareas (hyperlinks, highlights, text boxes) and printed headers are skipped.
/// </summary>
internal static class DjVuAnnotations
{
    /// <summary>The deepest nesting of parentheses read; deeper expressions end the parse.</summary>
    private const int MaxDepth = 64;

    /// <summary>
    /// Reads the metadata pairs and XMP packet from annotation text, adding them to <paramref name="metadata"/> (a later value
    /// for a key replaces an earlier one) and setting <paramref name="xmp"/> to the last packet. Returns false when the text is
    /// not well formed; what read before stays.
    /// </summary>
    public static bool Read(ReadOnlySpan<byte> text, List<KeyValuePair<string, string>> metadata, ref string? xmp)
    {
        Parser parser = new(text);
        while (parser.SkipSpace())
        {
            if (!parser.TryList(out List<object>? list, 0))
            {
                return false;
            }

            if (list is not [string head, ..])
            {
                continue;
            }

            if (head == "metadata")
            {
                foreach (object entry in list.Skip(1))
                {
                    if (entry is List<object> { Count: >= 2 } pair && pair[0] is string key && pair[1] is Value value)
                    {
                        metadata.RemoveAll(p => p.Key == key);
                        metadata.Add(new(key, value.Text));
                    }
                }
            }
            else if (head == "xmp" && list.Count >= 2 && list[1] is Value packet)
            {
                xmp = packet.Text;
            }
        }

        return true;
    }

    /// <summary>A quoted string, kept apart from a bare symbol.</summary>
    private sealed record Value(string Text);

    private ref struct Parser(ReadOnlySpan<byte> text)
    {
        private readonly ReadOnlySpan<byte> _text = text;
        private int _at;

        /// <summary>Skips white space and returns whether anything is left.</summary>
        public bool SkipSpace()
        {
            while (_at < _text.Length && (_text[_at] is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'\f' or (byte)'\v' or 0))
            {
                _at++;
            }

            return _at < _text.Length;
        }

        /// <summary>Reads a parenthesized list: symbols as strings, quoted strings as <see cref="Value"/>, lists as lists.</summary>
        public bool TryList(out List<object>? list, int depth)
        {
            list = null;
            if (_at >= _text.Length || _text[_at] != '(' || depth >= MaxDepth)
            {
                return false;
            }

            _at++;
            List<object> items = [];
            while (true)
            {
                if (!SkipSpace())
                {
                    return false;
                }

                byte c = _text[_at];
                if (c == ')')
                {
                    _at++;
                    list = items;
                    return true;
                }

                if (c == '(')
                {
                    if (!TryList(out List<object>? inner, depth + 1))
                    {
                        return false;
                    }

                    items.Add(inner!);
                }
                else if (c == '"')
                {
                    if (!TryString(out string? value))
                    {
                        return false;
                    }

                    items.Add(new Value(value!));
                }
                else
                {
                    int start = _at;
                    while (_at < _text.Length && _text[_at] is not ((byte)'(' or (byte)')' or (byte)'"' or (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r'))
                    {
                        _at++;
                    }

                    items.Add(Encoding.UTF8.GetString(_text[start.._at]));
                }
            }
        }

        /// <summary>
        /// Reads a quoted string with C escapes: \" \\ \n \t \r \b \f \v \a, octal bytes (\303\270, as escaped UTF-8), and any
        /// other escaped character as itself. The bytes are UTF-8.
        /// </summary>
        private bool TryString(out string? value)
        {
            value = null;
            _at++;
            List<byte> bytes = [];
            while (_at < _text.Length)
            {
                byte c = _text[_at++];
                if (c == '"')
                {
                    value = Encoding.UTF8.GetString([.. bytes]);
                    return true;
                }

                if (c != '\\' || _at >= _text.Length)
                {
                    bytes.Add(c);
                    continue;
                }

                byte escaped = _text[_at++];
                if (escaped is >= (byte)'0' and <= (byte)'7')
                {
                    int code = escaped - '0';
                    for (int i = 0; i < 2 && _at < _text.Length && _text[_at] is >= (byte)'0' and <= (byte)'7'; i++)
                    {
                        code = (code * 8) + (_text[_at++] - '0');
                    }

                    bytes.Add((byte)code);
                    continue;
                }

                bytes.Add(escaped switch
                {
                    (byte)'n' => (byte)'\n',
                    (byte)'t' => (byte)'\t',
                    (byte)'r' => (byte)'\r',
                    (byte)'b' => (byte)'\b',
                    (byte)'f' => (byte)'\f',
                    (byte)'v' => (byte)'\v',
                    (byte)'a' => (byte)'\a',
                    _ => escaped,
                });
            }

            return false;
        }
    }
}
