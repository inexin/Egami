using Egami.Pixels;

namespace Egami.Fonts.TeX;

// The packed file format, from the description and PKtype's checks in pktype.web (T. G. Rokicki), sections 14 to 29 and 38 to 52.
public sealed partial class TexBitmapFont
{
    private const int PkSpecial = 240;
    private const int PkNumber = 244;
    private const int PkPostamble = 245;
    private const int PkNoOperation = 246;
    private const int BitMapped = 14;

    private static readonly Gray8 Ink = new(255);

    private void ReadPk()
    {
        int position = 3 + _commentLength;
        ReadParameters(ref position);
        while (true)
        {
            if (position >= _data.Length)
            {
                Report(position, "The PK file ends without a postamble.");
                return;
            }

            int flag = _data[position];
            if (flag < PkSpecial)
            {
                ReadPkCharacter(ref position);
                continue;
            }

            int start = position++;
            if (flag < PkNumber)
            {
                _specials.Add(new TexFontSpecial(Text(ref position, flag - PkSpecial + 1), null));
            }
            else if (flag == PkNumber)
            {
                _specials.Add(new TexFontSpecial(default, Quad(ref position)));
            }
            else if (flag == PkPostamble)
            {
                if (_data.AsSpan(position).ContainsAnyExcept((byte)PkNoOperation))
                {
                    Report(position, "The PK file has other bytes than no-operations after its postamble.");
                }

                return;
            }
            else if (flag != PkNoOperation)
            {
                throw Refuse(start, $"Unexpected PK command {flag}.");
            }
        }
    }

    // Sections 25 and 40 to 44: the three forms of a character's preamble.
    private void ReadPkCharacter(ref int position)
    {
        int start = position;
        int flag = _data[position++];
        int form = flag & 7;
        int code, width, maskWidth, maskHeight, xOffset, yOffset;
        double escapementX, escapementY = 0;
        long end;
        if (form == 7)
        {
            uint length = (uint)Quad(ref position);
            code = Quad(ref position);
            end = position + (long)length;
            width = Quad(ref position);
            escapementX = Quad(ref position) / 65536.0;
            escapementY = Quad(ref position) / 65536.0;
            maskWidth = Quad(ref position);
            maskHeight = Quad(ref position);
            xOffset = Quad(ref position);
            yOffset = Quad(ref position);
        }
        else
        {
            bool extended = form > 3;
            int length = extended ? ((form - 4) << 16) + Number(ref position, 2) : (form << 8) + Number(ref position, 1);
            code = Number(ref position, 1);
            end = position + (long)length;
            width = Number(ref position, 3);
            int size = extended ? 2 : 1;
            escapementX = Number(ref position, size);
            maskWidth = Number(ref position, size);
            maskHeight = Number(ref position, size);
            xOffset = Number(ref position, size);
            yOffset = Number(ref position, size);
            xOffset = extended ? (short)xOffset : (sbyte)xOffset;
            yOffset = extended ? (short)yOffset : (sbyte)yOffset;
        }

        if (end < position || end > _data.Length)
        {
            throw Refuse(start, $"Character {code}'s packet does not fit in the file.");
        }

        if (maskWidth < 0 || maskHeight < 0)
        {
            throw Refuse(start, $"Character {code} has a negative size.");
        }

        var glyph = new TexBitmapGlyph(this)
        {
            Code = code,
            Width = new TexFixWord(width),
            EscapementX = escapementX,
            EscapementY = escapementY,
            MaskWidth = maskHeight == 0 ? 0 : maskWidth,
            MaskHeight = maskWidth == 0 ? 0 : maskHeight,
            XOffset = xOffset,
            YOffset = yOffset,
            DataStart = position,
            DataLength = (int)end - position,
            Flag = flag,
        };
        Unpack(_data.AsSpan(glyph.DataStart, glyph.DataLength), flag, glyph.MaskWidth, glyph.MaskHeight, null, start);
        _glyphs[code] = glyph;
        position = (int)end;
    }

    // Sections 18 to 24 and 45 to 50: a bit map, or run lengths in nybbles. With no mask it only checks, in time that grows
    // with the packet's length and not with the character's size.
    private static void Unpack(ReadOnlySpan<byte> raster, int flag, int width, int height, Raster<Gray8>? mask, long offset)
    {
        int dynF = flag >> 4;
        if (width == 0 || height == 0)
        {
            if (!raster.IsEmpty)
            {
                throw Refuse(offset, "A blank character has raster data.");
            }

            return;
        }

        if (dynF == BitMapped)
        {
            if (raster.Length != (((long)width * height) + 7) / 8)
            {
                throw Refuse(offset, "A bit-mapped character's packet has the wrong length.");
            }

            if (mask is null)
            {
                return;
            }

            long bit = 0;
            for (int y = 0; y < height; y++)
            {
                Span<Gray8> row = mask.Row(y);
                for (int x = 0; x < width; x++, bit++)
                {
                    if ((raster[(int)(bit >> 3)] & (0x80 >> (int)(bit & 7))) != 0)
                    {
                        row[x] = Ink;
                    }
                }
            }

            return;
        }

        var nybbles = new Nybbles(raster, offset);
        bool black = (flag & 8) != 0;
        int rowsLeft = height;
        long inRow = width;
        long repeat = 0;
        while (rowsLeft > 0)
        {
            long count = nybbles.PackedNumber(dynF, ref repeat);
            int x = (int)(width - inRow);
            if (count >= inRow)
            {
                // The run ends this row: repeat the row, then the rows the run covers whole, then start the next.
                if (repeat >= rowsLeft)
                {
                    throw Refuse(offset, "A character has more rows than its height.");
                }

                int y = height - rowsLeft;
                if (mask is not null)
                {
                    if (black)
                    {
                        mask.Row(y)[x..].Fill(Ink);
                    }

                    for (int r = 1; r <= repeat; r++)
                    {
                        mask.Row(y).CopyTo(mask.Row(y + r));
                    }
                }

                rowsLeft -= (int)repeat + 1;
                repeat = 0;
                count -= inRow;
                inRow = width;
                long whole = count / width;
                count %= width;
                if (whole > rowsLeft || (whole == rowsLeft && count > 0))
                {
                    throw Refuse(offset, "A character has more pixels than its size.");
                }

                if (mask is not null && black)
                {
                    for (int r = 0; r < whole; r++)
                    {
                        mask.Row(height - rowsLeft + r).Fill(Ink);
                    }
                }

                rowsLeft -= (int)whole;
                x = 0;
            }

            if (mask is not null && black && count > 0)
            {
                mask.Row(height - rowsLeft).Slice(x, (int)count).Fill(Ink);
            }

            inRow -= count;
            black = !black;
        }

        if (inRow != width || !nybbles.AtEnd)
        {
            throw Refuse(offset, "A character's packet does not end where its pixels do.");
        }
    }

    private ref struct Nybbles(ReadOnlySpan<byte> data, long offset)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _next;

        // Whether every byte has been started.
        public readonly bool AtEnd => (_next + 1) / 2 == _data.Length;

        private int Next()
        {
            if (_next / 2 >= _data.Length)
            {
                throw Refuse(offset, "A character's run lengths end early.");
            }

            int value = (_next & 1) == 0 ? _data[_next / 2] >> 4 : _data[_next / 2] & 15;
            _next++;
            return value;
        }

        // Sections 20 to 23.
        public long PackedNumber(int dynF, ref long repeat)
        {
            int first = Next();
            if (first == 0)
            {
                int zeros = 0;
                int digit;
                do
                {
                    digit = Next();
                    zeros++;
                }
                while (digit == 0 && zeros < 8);

                if (zeros >= 8)
                {
                    throw Refuse(offset, "A run length is too large.");
                }

                long value = digit;
                for (; zeros > 0; zeros--)
                {
                    value = (value << 4) + Next();
                }

                return value - 15 + ((13 - dynF) * 16) + dynF;
            }

            if (first <= dynF)
            {
                return first;
            }

            if (first < 14)
            {
                return ((first - dynF - 1) * 16) + Next() + dynF + 1;
            }

            // A repeat count, then the run it goes with.
            if (repeat != 0)
            {
                throw Refuse(offset, "A row has two repeat counts.");
            }

            repeat = 1;
            if (first == 14)
            {
                repeat = PackedNumber(dynF, ref repeat);
            }

            return PackedNumber(dynF, ref repeat);
        }
    }
}
