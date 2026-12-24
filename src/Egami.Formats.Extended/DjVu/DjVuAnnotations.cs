using System.Text;

namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// The metadata pairs read so far, in the order their keys were last set; a later value for a key replaces the earlier one.
/// </summary>
internal sealed class DjVuPairs
{
    private readonly List<(string Key, string? Value)> _pairs = [];
    private readonly Dictionary<string, int> _at = new(StringComparer.Ordinal);

    public void Set(string key, string value)
    {
        if (_at.TryGetValue(key, out int old))
        {
            // The earlier pair is left empty in place, so that no pair moves.
            _pairs[old] = (key, null);
        }

        _at[key] = _pairs.Count;
        _pairs.Add((key, value));
    }

    public List<KeyValuePair<string, string>> ToList()
    {
        List<KeyValuePair<string, string>> list = new(_at.Count);
        foreach ((string key, string? value) in _pairs)
        {
            if (value is not null)
            {
                list.Add(new(key, value));
            }
        }

        return list;
    }
}

/// <summary>
/// The metadata a page's annotations hold (DjVu v3 specification 8.3.4): the annotation text is a list of parenthesized
/// expressions; <c>(metadata (key "value") ...)</c> gives key and value pairs, <c>(xmp "...")</c> an XMP packet and
/// <c>(maparea url comment area ...)</c> a hyperlink or highlighted area, when asked for. The view settings (background, zoom,
/// mode, align) and printed headers are skipped.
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
    public static bool Read(ReadOnlySpan<byte> text, DjVuPairs metadata, ref string? xmp)
        => Read(text, metadata, ref xmp, null, 0);

    /// <summary>
    /// Reads the metadata, XMP packet and, into <paramref name="links"/> when it is not null, the mapareas, their coordinates
    /// turned from the page's bottom left (as annotations give them) to its top left with <paramref name="pageHeight"/>. A
    /// maparea whose area is not one of the five shapes, or whose numbers do not read, is skipped.
    /// </summary>
    public static bool Read(ReadOnlySpan<byte> text, DjVuPairs metadata, ref string? xmp, List<DjVuLink>? links, int pageHeight)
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
                        metadata.Set(key, value.Text);
                    }
                }
            }
            else if (head == "xmp" && list.Count >= 2 && list[1] is Value packet)
            {
                xmp = packet.Text;
            }
            else if (head == "maparea" && links is not null && Link(list, pageHeight) is DjVuLink link)
            {
                links.Add(link);
            }
        }

        return true;
    }

    /// <summary>
    /// Reads <c>(maparea url comment area options...)</c>: the url a string or <c>(url "href" "target")</c>, the area one of
    /// <c>(rect x y w h)</c>, <c>(oval x y w h)</c>, <c>(text x y w h)</c>, <c>(poly x1 y1 ...)</c> and <c>(line x0 y0 x1 y1)</c>.
    /// </summary>
    private static DjVuLink? Link(List<object> list, int pageHeight)
    {
        if (list.Count < 4)
        {
            return null;
        }

        string url;
        string? target = null;
        if (list[1] is Value plain)
        {
            url = plain.Text;
        }
        else if (list[1] is List<object> { Count: >= 2 } form && form[0] is "url" && form[1] is Value href)
        {
            url = href.Text;
            target = form.Count >= 3 && form[2] is Value frame && frame.Text.Length > 0 ? frame.Text : null;
        }
        else
        {
            return null;
        }

        string comment = list[2] is Value note ? note.Text : "";
        if (list[3] is not List<object> { Count: >= 1 } area || area[0] is not string shape)
        {
            return null;
        }

        List<int> numbers = [];
        foreach (object item in area.Skip(1))
        {
            if (item is not string number || !int.TryParse(number, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int value))
            {
                return null;
            }

            numbers.Add(value);
        }

        DjVuLinkShape? kind = shape switch
        {
            "rect" => DjVuLinkShape.Rectangle,
            "oval" => DjVuLinkShape.Oval,
            "text" => DjVuLinkShape.Text,
            "poly" => DjVuLinkShape.Polygon,
            "line" => DjVuLinkShape.Line,
            _ => null,
        };
        if (kind is not DjVuLinkShape linkShape)
        {
            return null;
        }

        if (linkShape is DjVuLinkShape.Polygon or DjVuLinkShape.Line)
        {
            if (numbers.Count < 4 || numbers.Count % 2 != 0 || (linkShape == DjVuLinkShape.Line && numbers.Count != 4))
            {
                return null;
            }

            Point[] points = new Point[numbers.Count / 2];
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = new Point(numbers[2 * i], pageHeight - numbers[(2 * i) + 1]);
            }

            int left = points.Min(p => p.X), right = points.Max(p => p.X), top = points.Min(p => p.Y), bottom = points.Max(p => p.Y);
            return new DjVuLink { Url = url, Target = target, Comment = comment, Shape = linkShape, Bounds = new Rect(left, top, right - left, bottom - top), Points = points };
        }

        if (numbers.Count != 4 || numbers[2] < 0 || numbers[3] < 0)
        {
            return null;
        }

        return new DjVuLink
        {
            Url = url,
            Target = target,
            Comment = comment,
            Shape = linkShape,
            Bounds = new Rect(numbers[0], pageHeight - numbers[1] - numbers[3], numbers[2], numbers[3]),
        };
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
