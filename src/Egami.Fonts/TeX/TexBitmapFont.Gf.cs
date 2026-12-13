using Egami.Pixels;

namespace Egami.Fonts.TeX;

// The generic font format, from the description and GFtype's checks in gftype.web (D. R. Fuchs), sections 13 to 19 and 68 to 72.
public sealed partial class TexBitmapFont
{
    private const int Paint3 = 66;
    private const int Boc = 67;
    private const int ShortBoc = 68;
    private const int Eoc = 69;
    private const int Skip0 = 70;
    private const int NewRow0 = 74;
    private const int NewRowLast = 238;
    private const int GfSpecial = 239;
    private const int GfNumber = 243;
    private const int GfNoOperation = 244;
    private const int Locator = 245;
    private const int ShortLocator = 246;
    private const int GfPostamble = 248;
    private const int PostPostamble = 249;
    private const byte Signature = 223;

    // GFtype's rows and columns are 32-bit; past this the file is not a font.
    private const long Farthest = int.MaxValue / 2;

    private void ReadGf()
    {
        int position = 3 + _commentLength;

        // Where each residue of a character code was last defined: what boc and the locators point back to.
        Span<long> last = stackalloc long[256];
        last.Fill(-1);
        var bounds = (MinM: long.MaxValue, MaxM: long.MinValue, MinN: long.MaxValue, MaxN: long.MinValue);
        int previous;
        while (true)
        {
            previous = position;
            int command = NextCommand(ref position);
            if (command == GfPostamble)
            {
                break;
            }

            if (command is not (Boc or ShortBoc))
            {
                throw Refuse(position - 1, $"Byte {command} is where a GF character or the postamble should begin.");
            }

            int start = position - 1;
            int code, back;
            long minM, maxM, minN, maxN;
            if (command == Boc)
            {
                code = Quad(ref position);
                back = Quad(ref position);
                minM = Quad(ref position);
                maxM = Quad(ref position);
                minN = Quad(ref position);
                maxN = Quad(ref position);
            }
            else
            {
                code = Number(ref position, 1);
                back = -1;
                int width = Number(ref position, 1);
                maxM = Number(ref position, 1);
                minM = maxM - width;
                int height = Number(ref position, 1);
                maxN = Number(ref position, 1);
                minN = maxN - height;
            }

            int residue = code & 255;
            if (last[residue] != back)
            {
                Report(start, $"Character {code} points back to {back}, not to {last[residue]}.");
            }

            last[residue] = previous;
            var painting = new Painting();
            int data = position;
            position = Paint(data, ref painting);

            // The stated box must hold what was painted.
            long right = minM + painting.MaxColumn + 1;
            long bottom = maxN - painting.LastRow;
            if (painting.MaxColumn >= 0 && right > maxM)
            {
                Report(start, $"Character {code} paints past its greatest column.");
            }

            if (bottom < minN)
            {
                Report(start, $"Character {code} paints below its least row.");
            }

            bounds = (Math.Min(bounds.MinM, minM), Math.Max(bounds.MaxM, right), Math.Min(bounds.MinN, bottom), Math.Max(bounds.MaxN, maxN));
            _glyphs[code] = Glyph(code, data, position - data, minM, maxN, painting, start);
        }

        int postamble = position - 1;
        if (Quad(ref position) != previous)
        {
            Report(postamble, "The postamble does not point to the end of the last character.");
        }

        ReadParameters(ref position);
        long statedMinM = Quad(ref position), statedMaxM = Quad(ref position);
        long statedMinN = Quad(ref position), statedMaxN = Quad(ref position);
        if (statedMinM > bounds.MinM || statedMaxM < bounds.MaxM || statedMinN > bounds.MinN || statedMaxN < bounds.MaxN)
        {
            Report(postamble, "The postamble's bounds do not hold every character.");
        }

        ReadLocators(ref position, last, postamble);
    }

    // The next command that is not a special, a number or a no-operation; those are kept.
    private int NextCommand(ref int position)
    {
        while (true)
        {
            int command = Number(ref position, 1);
            switch (command)
            {
                case >= GfSpecial and < GfNumber:
                    _specials.Add(new TexFontSpecial(Text(ref position, command - GfSpecial + 1), null));
                    break;
                case GfNumber:
                    _specials.Add(new TexFontSpecial(default, Quad(ref position)));
                    break;
                case GfNoOperation:
                    break;
                default:
                    return command;
            }
        }
    }

    private TexBitmapGlyph Glyph(int code, int data, int length, long minM, long maxN, in Painting painting, int start)
    {
        if (!painting.HasInk)
        {
            return new TexBitmapGlyph(this) { Code = code, DataStart = data, DataLength = length };
        }

        long width = painting.Right - painting.Left + 1;
        long height = painting.Bottom - painting.Top + 1;
        long xOffset = -(minM + painting.Left);
        long yOffset = maxN - painting.Top;
        if (width > int.MaxValue || height > int.MaxValue || xOffset is < int.MinValue or > int.MaxValue
            || yOffset is < int.MinValue or > int.MaxValue)
        {
            throw Refuse(start, $"Character {code} is farther from its reference point than 32 bits can say.");
        }

        return new TexBitmapGlyph(this)
        {
            Code = code,
            MaskWidth = (int)width,
            MaskHeight = (int)height,
            XOffset = (int)xOffset,
            YOffset = (int)yOffset,
            DataStart = data,
            DataLength = length,
            Column = painting.Left,
            Row = painting.Top,
        };
    }

    // Sections 15 and 49 to 60: runs one character's commands from after its boc, and returns where its eoc ends.
    // Columns count from min_m to the right, rows from max_n down. With no mask it finds the box of the black pixels.
    private int Paint(int position, ref Painting painting)
    {
        long column = 0, row = 0;
        bool black = false;
        while (true)
        {
            int start = position;
            int command = Number(ref position, 1);
            if (command <= Paint3)
            {
                int run = command < 64 ? command : Number(ref position, command - 63);
                if (black && run > 0)
                {
                    painting.Ink(column, row, run);
                }

                column += run;
                painting.MaxColumn = Math.Max(painting.MaxColumn, column - 1);
                black = !black;
            }
            else if (command is >= NewRow0 and <= NewRowLast)
            {
                row++;
                column = command - NewRow0;
                black = true;
            }
            else if (command is >= Skip0 and < NewRow0)
            {
                row += (command == Skip0 ? 0 : Number(ref position, command - Skip0)) + 1L;
                column = 0;
                black = false;
            }
            else if (command == Eoc)
            {
                painting.LastRow = row;
                return position;
            }
            else if (command is >= GfSpecial and < GfNumber)
            {
                _ = Text(ref position, command - GfSpecial + 1);
            }
            else if (command == GfNumber)
            {
                _ = Quad(ref position);
            }
            else if (command != GfNoOperation)
            {
                throw Refuse(start, $"GF command {command} may not be inside a character.");
            }

            if (column > Farthest || row > Farthest)
            {
                throw Refuse(start, "A character's pixels run beyond any font's size.");
            }
        }
    }

    // Sections 17 to 19 and 61 to 65.
    private void ReadLocators(ref int position, Span<long> last, int postamble)
    {
        var located = new Dictionary<int, (int Width, double X, double Y)>();
        int command;
        while ((command = Number(ref position, 1)) is Locator or ShortLocator or GfNoOperation)
        {
            if (command == GfNoOperation)
            {
                continue;
            }

            int start = position - 1;
            int residue = Number(ref position, 1);
            double x, y = 0;
            if (command == Locator)
            {
                x = Quad(ref position) / 65536.0;
                y = Quad(ref position) / 65536.0;
            }
            else
            {
                x = Number(ref position, 1);
            }

            int width = Quad(ref position);
            int pointer = Quad(ref position);
            if (last[residue] == 0)
            {
                Report(start, $"Character {residue} has two locators.");
            }
            else if (pointer != last[residue])
            {
                Report(start, $"Character {residue}'s locator points to {pointer}, not to {last[residue]}.");
            }

            last[residue] = 0;
            located[residue] = (width, x, y);
        }

        if (command != PostPostamble)
        {
            Report(position - 1, "The character locators are not followed by the end of the postamble.");
        }

        for (int residue = 0; residue < 256; residue++)
        {
            if (last[residue] > 0)
            {
                Report(position, $"Character {residue} has no locator.");
            }
        }

        foreach (TexBitmapGlyph glyph in _glyphs.Values)
        {
            if (located.TryGetValue(glyph.Code & 255, out (int Width, double X, double Y) entry))
            {
                glyph.Width = new TexFixWord(entry.Width);
                glyph.EscapementX = entry.X;
                glyph.EscapementY = entry.Y;
            }
        }

        if (Quad(ref position) != postamble)
        {
            Report(position - 4, "The pointer to the postamble is wrong.");
        }

        if (Number(ref position, 1) != GfIdentification)
        {
            Report(position - 1, "The identification byte after the postamble is not 131.");
        }

        ReadOnlySpan<byte> signature = _data.AsSpan(position);
        if (signature.ContainsAnyExcept(Signature))
        {
            Report(position, "The bytes that end the GF file are not all 223.");
        }
        else if (signature.Length < 4)
        {
            Report(position, "The GF file ends with fewer than four 223 bytes.");
        }
    }

    // What one character's commands have painted: into the mask when there is one, else the box of the black pixels.
    private struct Painting
    {
        private readonly Raster<Gray8>? _mask;
        private readonly long _column;
        private readonly long _row;

        public Painting()
        {
            MaxColumn = -1;
        }

        public Painting(Raster<Gray8> mask, long column, long row)
            : this()
        {
            (_mask, _column, _row) = (mask, column, row);
        }

        public bool HasInk { get; private set; }

        public long Left { get; private set; }

        public long Right { get; private set; }

        public long Top { get; private set; }

        public long Bottom { get; private set; }

        public long MaxColumn { get; set; }

        public long LastRow { get; set; }

        public void Ink(long column, long row, int run)
        {
            if (_mask is not null)
            {
                _mask.Row((int)(row - _row)).Slice((int)(column - _column), run).Fill(TexBitmapFont.Ink);
                return;
            }

            long end = column + run - 1;
            if (!HasInk)
            {
                (Left, Right, Top, HasInk) = (column, end, row, true);
            }

            Left = Math.Min(Left, column);
            Right = Math.Max(Right, end);
            Bottom = row;
        }
    }
}
