using System.Buffers.Binary;
using System.Text;

using Egami.Metadata;
using Egami.Ocr;

namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// A page's hidden text (DjVu v3 specification 8.3.5): the page's UTF-8 text, then a tree of zones (page, column, region,
/// paragraph, line, word, character), each a box placed relative to its parent or its previous sibling and a run of the text.
/// Turned into an <see cref="OcrResult"/>: its lines and their words, boxes in the page's pixels with the origin top left.
/// </summary>
internal static class DjVuText
{
    /// <summary>The deepest zone tree read: the seven zone types nest seven deep.</summary>
    private const int MaxDepth = 16;

    private const int Page = 1;
    private const int Paragraph = 4;
    private const int Line = 5;
    private const int Word = 6;
    private const int Character = 7;

    /// <summary>
    /// How many times over the zones that become words may cover the page's text: words and lines that do not overlap cover it
    /// once.
    /// </summary>
    private const int MaxCoverage = 4;

    /// <summary>
    /// Decodes a text chunk's data (TXTa's as stored, TXTz's after BZZ). Returns the page's text; sets
    /// <paramref name="problem"/> when the data ends early or its zones do not fit, the result then holding what read.
    /// </summary>
    public static OcrResult Parse(ReadOnlySpan<byte> data, int width, int height, ImageOrientation orientation, out string? problem)
    {
        problem = null;
        Size size = new(width, height);
        int rotation = orientation switch
        {
            ImageOrientation.Rotate90 => 90,
            ImageOrientation.Rotate180 => 180,
            ImageOrientation.Rotate270 => 270,
            _ => 0,
        };

        if (data.Length < 3)
        {
            problem = data.Length == 0 ? null : "The text chunk ends before its length.";
            return OcrResult.Empty with { ImageSize = size, Rotation = rotation };
        }

        int length = (data[0] << 16) | (data[1] << 8) | data[2];
        if (length > data.Length - 3)
        {
            problem = "The text chunk's text runs past its end.";
            length = data.Length - 3;
        }

        ReadOnlySpan<byte> text = data.Slice(3, length);
        List<OcrLine> lines = [];
        int at = 3 + length + 1;
        if (at < data.Length)
        {
            Reader reader = new(data, at, text.Length);
            Builder words = new(text, height, ((long)text.Length * MaxCoverage) + 1024);
            Zone? previous = null;
            while (reader.More && problem is null)
            {
                Zone? zone = reader.Read(null, previous, 0, out problem);
                if (zone is null)
                {
                    break;
                }

                if (!words.Collect(zone, lines))
                {
                    problem ??= "The text chunk's zones cover its text many times over; the words past that are left out.";
                    break;
                }

                previous = zone;
            }
        }
        else if (!text.IsEmpty)
        {
            // Text without zones: its lines, each a word boxed by the whole page.
            OcrQuad page = OcrQuad.FromBounds(0, 0, width, height);
            foreach (string line in Clean(text).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                lines.Add(new OcrLine([new OcrWord(line, page)]));
            }
        }

        return new OcrResult(lines) { ImageSize = size, Rotation = rotation };
    }

    /// <summary>Makes words of zones, decoding each word's run of the text as it is made, up to a total length of runs.</summary>
    private ref struct Builder(ReadOnlySpan<byte> text, int pageHeight, long room)
    {
        private readonly ReadOnlySpan<byte> _text = text;
        private long _room = room;

        /// <summary>
        /// Adds a zone's lines: a line with its words, or (for zones that hold no line) a word or a leaf as a line of its own.
        /// Returns false once the runs pass the total.
        /// </summary>
        public bool Collect(Zone zone, List<OcrLine> lines)
        {
            switch (zone.Type)
            {
                case Line:
                    List<OcrWord> words = [];
                    Words(zone, words);
                    if (words.Count == 0 && Make(zone) is OcrWord whole)
                    {
                        words.Add(whole);
                    }

                    if (words.Count > 0)
                    {
                        lines.Add(new OcrLine(words));
                    }

                    return _room >= 0;
                case Word or Character:
                    if (Make(zone) is OcrWord alone)
                    {
                        lines.Add(new OcrLine([alone]));
                    }

                    return _room >= 0;
            }

            if (zone.Children.Count == 0)
            {
                if (Make(zone) is OcrWord leaf)
                {
                    lines.Add(new OcrLine([leaf]));
                }

                return _room >= 0;
            }

            foreach (Zone child in zone.Children)
            {
                if (!Collect(child, lines))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Adds the words under a line: its word zones, or its other children's.</summary>
        private void Words(Zone zone, List<OcrWord> words)
        {
            foreach (Zone child in zone.Children)
            {
                if (_room < 0)
                {
                    return;
                }

                if (child.Type == Word)
                {
                    if (Make(child) is OcrWord word)
                    {
                        words.Add(word);
                    }
                }
                else if (child.Type < Word)
                {
                    Words(child, words);
                }
            }
        }

        /// <summary>Returns a zone as a word: its text on one line, boxed with the origin at the page's top left; null when it has no text or no room is left.</summary>
        private OcrWord? Make(Zone zone)
        {
            _room -= zone.End - zone.Start;
            if (_room < 0)
            {
                return null;
            }

            string run = Clean(_text[zone.Start..zone.End]);
            return run.Length == 0
                ? null
                : new OcrWord(run.Replace('\n', ' '), OcrQuad.FromBounds(zone.Left, pageHeight - zone.Top, zone.Right - zone.Left, zone.Top - zone.Bottom));
        }
    }

    /// <summary>Decodes UTF-8 text and turns DjVu's separators (VT, GS, RS, US, NUL and the like) into spaces or line feeds, trimmed.</summary>
    private static string Clean(ReadOnlySpan<byte> bytes)
    {
        string decoded = Encoding.UTF8.GetString(bytes);
        StringBuilder text = new(decoded.Length);
        foreach (char c in decoded)
        {
            text.Append(c switch
            {
                '\n' or '\r' or '\v' or '\x1d' or '\x1e' or '\x1f' => '\n',
                _ when char.IsControl(c) || char.IsWhiteSpace(c) => ' ',
                _ => c,
            });
        }

        return text.ToString().Trim();
    }

    /// <summary>A zone: its type, its box (from the bottom left, as DjVu measures), its run of text and its children.</summary>
    private sealed class Zone(int type, int left, int bottom, int right, int top, int start, int end)
    {
        public int Type { get; } = type;

        public int Left { get; } = left;

        public int Bottom { get; } = bottom;

        public int Right { get; } = right;

        public int Top { get; } = top;

        public int Start { get; } = start;

        public int End { get; } = end;

        public List<Zone> Children { get; } = [];
    }

    private ref struct Reader(ReadOnlySpan<byte> data, int at, int textLength)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _at = at;

        public readonly bool More => _at + 17 <= _data.Length;

        /// <summary>
        /// Reads a zone and its children. Its box is placed from its parent's top left (a first child, y down), from its
        /// previous sibling's bottom left (a page, paragraph or line after another, y down to its top), or from its previous
        /// sibling's bottom right (a column, region, word or character after another, y up to its bottom); a top-level zone
        /// that comes first is measured from the page's bottom left. Its text starts where its parent's does (a first child)
        /// or where its previous sibling's ends, each moved by the zone's text offset.
        /// </summary>
        public Zone? Read(Zone? parent, Zone? previous, int depth, out string? problem)
        {
            problem = null;
            if (!More)
            {
                problem = "The text chunk's zones end early.";
                return null;
            }

            ReadOnlySpan<byte> record = _data.Slice(_at, 17);
            _at += 17;
            int type = record[0];
            int x = BinaryPrimitives.ReadUInt16BigEndian(record[1..]) - 0x8000;
            int y = BinaryPrimitives.ReadUInt16BigEndian(record[3..]) - 0x8000;
            int width = BinaryPrimitives.ReadUInt16BigEndian(record[5..]) - 0x8000;
            int height = BinaryPrimitives.ReadUInt16BigEndian(record[7..]) - 0x8000;
            int offset = BinaryPrimitives.ReadUInt16BigEndian(record[9..]) - 0x8000;
            int length = (record[11] << 16) | (record[12] << 8) | record[13];
            int children = (record[14] << 16) | (record[15] << 8) | record[16];
            if (type is < Page or > Character)
            {
                problem = $"A text zone has type {type}, not 1 to 7.";
                return null;
            }

            int left, bottom, top;
            if (previous is null && parent is null)
            {
                left = x;
                bottom = y;
                top = bottom + height;
            }
            else if (previous is null)
            {
                left = parent!.Left + x;
                top = parent.Top - y;
                bottom = top - height;
            }
            else if (type is Page or Paragraph or Line)
            {
                left = previous.Left + x;
                top = previous.Bottom - y;
                bottom = top - height;
            }
            else
            {
                left = previous.Right + x;
                bottom = previous.Bottom + y;
                top = bottom + height;
            }

            long first = (long)(previous?.End ?? parent?.Start ?? 0) + offset;
            int start = (int)Math.Clamp(first, 0, textLength);
            int end = (int)Math.Min(start + (long)length, textLength);
            Zone zone = new(type, left, bottom, left + width, top, start, end);

            // A zone's children hold at least 17 bytes each; a count past what is left, or a tree deeper than zones nest, is damage.
            if (children > (_data.Length - _at) / 17 || (children > 0 && depth >= MaxDepth))
            {
                problem = "The text chunk's zones hold more children than it has room for.";
                return zone;
            }

            Zone? sibling = null;
            for (int i = 0; i < children; i++)
            {
                Zone? child = Read(zone, sibling, depth + 1, out problem);
                if (child is null)
                {
                    break;
                }

                zone.Children.Add(child);
                sibling = child;
                if (problem is not null)
                {
                    break;
                }
            }

            return zone;
        }
    }
}
