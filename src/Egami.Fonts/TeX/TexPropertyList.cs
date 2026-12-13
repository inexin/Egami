using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Egami.Fonts.TeX;

// The property list TFtoPL writes for the same file (tftopl.web, sections 35 to 86), byte for byte, so that loading can be
// compared with it. Lines end with a line feed. VFtoVP's virtual property list is this list with a title, the local fonts
// and each character's packet added, so VirtualPropertyList.cs derives from this writer.
public sealed partial class TexFontMetrics
{
    internal string ToPropertyList()
    {
        var list = new PropertyListWriter(this);
        list.Write();
        return list.ToString();
    }

    internal class PropertyListWriter(TexFontMetrics font)
    {
        private readonly StringBuilder _text = new();
        private readonly byte[] _tfm = font._tfm;
        private int _level;

        public override string ToString() => _text.ToString();

        public void Write()
        {
            Title();
            Header();
            Parameters();
            LocalFonts();
            Ligatures();
            Characters();
            Closing();
        }

        protected virtual void Title()
        {
        }

        protected virtual void LocalFonts()
        {
        }

        protected virtual void Map(int code)
        {
        }

        protected virtual void Closing()
        {
            if (!font._perfect)
            {
                _text.Append("(COMMENT THE TFM FILE WAS BAD, SO THE DATA HAS BEEN CHANGED!)\n");
            }
        }

        protected bool Perfect => font._perfect;

        protected void Out(string text) => _text.Append(text);

        protected void Number(int number) => _text.Append(number.ToString(CultureInfo.InvariantCulture));

        protected void Line()
        {
            _text.Append('\n').Append(' ', 3 * _level);
        }

        protected void Left()
        {
            _level++;
            _text.Append('(');
        }

        protected void Right()
        {
            _level--;
            _text.Append(')');
            Line();
        }

        protected void Property(string name)
        {
            Left();
            Out(name);
        }

        private void Bcpl(string name, int at)
        {
            Property(name);
            Out(" ");
            for (int i = at + 1; i <= at + _tfm[at]; i++)
            {
                _text.Append(char.ToUpperInvariant((char)_tfm[i]));
            }

            Right();
        }

        protected void Octal(uint value)
        {
            Out(" O ");
            Out(Convert.ToString((long)value, 8));
        }

        protected void Character(int code)
        {
            char c = (char)code;
            if (font.FontType == TexFontType.Text && char.IsAsciiLetterOrDigit(c))
            {
                Out(" C ");
                _text.Append(c);
            }
            else
            {
                Octal((uint)code);
            }
        }

        private void Fix(int at) => FixValue(BinaryPrimitives.ReadInt32BigEndian(_tfm.AsSpan(at)));

        // Sections 40 to 43: enough decimals to give every bit back.
        protected void FixValue(int value)
        {
            Out(" R ");
            int integer = value >>> 20;
            int fraction = value & 0xFFFFF;
            if (integer > 2047)
            {
                Out("-");
                integer = 4096 - integer;
                if (fraction > 0)
                {
                    fraction = (1 << 20) - fraction;
                    integer--;
                }
            }

            Number(integer);
            Out(".");
            long f = (10L * fraction) + 5;
            long delta = 10;
            do
            {
                if (delta > 1 << 20)
                {
                    f += (1 << 19) - (delta / 2);
                }

                Number((int)(f >> 20));
                f = 10 * (f & ((1 << 20) - 1));
                delta *= 10;
            }
            while (f > delta);
        }

        private void Header()
        {
            int lh = font._lh;
            if (lh >= 17)
            {
                Bcpl("FAMILY", FamilyAt);
            }

            if (lh >= 18)
            {
                Property("FACE");
                int face = _tfm[FaceAt];
                if (face >= 18)
                {
                    Octal((uint)face);
                }
                else
                {
                    int slope = face % 2, b = face / 2;
                    Out(" F ");
                    _text.Append("MBL"[b % 3]).Append("RI "[slope]).Append("RCE"[b / 3]);
                }

                Right();
                for (int i = 18; i < lh; i++)
                {
                    Property("HEADER D ");
                    Number(i);
                    Octal(font.Word(CheckSumAt + (4 * i)));
                    Right();
                }
            }

            if (lh >= 12)
            {
                Bcpl("CODINGSCHEME", SchemeAt);
            }

            Property("DESIGNSIZE");
            int design = (int)font.Word(DesignSizeAt);
            if (design < 1 << 20)
            {
                Out(" D 10");
            }
            else
            {
                Fix(DesignSizeAt);
            }

            Right();
            Out("(COMMENT DESIGNSIZE IS IN POINTS)");
            Line();
            Out("(COMMENT OTHER SIZES ARE MULTIPLES OF DESIGNSIZE)");
            Line();
            Property("CHECKSUM");
            Octal(font.Checksum);
            Right();
            if (lh > 17 && _tfm[FaceAt - 3] > 127)
            {
                Property("SEVENBITSAFEFLAG TRUE");
                Right();
            }
        }

        // Sections 59 to 61.
        private void Parameters()
        {
            if (font._np == 0)
            {
                return;
            }

            Property("FONTDIMEN");
            Line();
            for (int i = 1; i <= font._np; i++)
            {
                Left();
                Name(i);
                Fix(font._paramStart + (4 * (i - 1)));
                Right();
            }

            Right();
        }

        private void Name(int i)
        {
            string[] text = ["SLANT", "SPACE", "STRETCH", "SHRINK", "XHEIGHT", "QUAD", "EXTRASPACE"];
            string[] symbols = ["NUM1", "NUM2", "NUM3", "DENOM1", "DENOM2", "SUP1", "SUP2", "SUP3", "SUB1", "SUB2", "SUPDROP", "SUBDROP", "DELIM1", "DELIM2", "AXISHEIGHT"];
            if (i <= 7)
            {
                Out(text[i - 1]);
            }
            else if (i <= 22 && font.FontType == TexFontType.MathSymbols)
            {
                Out(symbols[i - 8]);
            }
            else if (i <= 13 && font.FontType == TexFontType.MathExtension)
            {
                if (i == 8)
                {
                    Out("DEFAULTRULETHICKNESS");
                }
                else
                {
                    Out("BIGOPSPACING");
                    Number(i - 8);
                }
            }
            else
            {
                Out("PARAMETER D ");
                Number(i);
            }
        }

        // Sections 69 to 75.
        private void Ligatures()
        {
            int nl = font._nl;
            if (nl == 0)
            {
                return;
            }

            if (_tfm[font._ligStart] == 255)
            {
                Property("BOUNDARYCHAR");
                Character(font._boundaryChar);
                Right();
            }

            Property("LIGTABLE");
            Line();
            int label = 0;
            for (int i = 0; i < nl; i++)
            {
                byte activity = font._activity[i];
                if (activity == PassThrough)
                {
                    continue;
                }

                if (activity == Unreachable)
                {
                    if (_level == 1)
                    {
                        Property("COMMENT THIS PART OF THE PROGRAM IS NEVER USED!");
                        Line();
                    }
                }
                else if (_level == 2)
                {
                    Right();
                }

                while (label < font._labels.Count && font._labels[label].Step == i)
                {
                    Property("LABEL");
                    if (font._labels[label].Code == NonChar)
                    {
                        Out(" BOUNDARYCHAR");
                    }
                    else
                    {
                        Character(font._labels[label].Code);
                    }

                    Right();
                    label++;
                }

                Step(i);
            }

            if (_level == 2)
            {
                Right();
            }

            Right();
        }

        private void Step(int i)
        {
            int at = font._ligStart + (4 * i);
            int skip = _tfm[at];
            if (skip <= StopFlag)
            {
                int op = _tfm[at + 2];
                if (op >= KernFlag)
                {
                    Property("KRN");
                    Character(_tfm[at + 1]);
                    int index = (256 * (op - KernFlag)) + _tfm[at + 3];
                    if (index >= font._nk)
                    {
                        Out(" R 0.0");
                    }
                    else
                    {
                        Fix(font._kernStart + (4 * index));
                    }
                }
                else
                {
                    Left();
                    Out((op & 3) > 1 ? "/LIG" : "LIG");
                    if ((op & 1) != 0)
                    {
                        Out("/");
                    }

                    _text.Append('>', op / 4);
                    Character(_tfm[at + 1]);
                    Character(_tfm[at + 3]);
                }

                Right();
            }

            if (skip > 0 && _level == 1)
            {
                if (skip >= StopFlag)
                {
                    Out("(STOP)");
                }
                else
                {
                    int count = 0;
                    for (int next = i + 1; next <= i + skip; next++)
                    {
                        count += font._activity[next] == Accessible ? 1 : 0;
                    }

                    Out("(SKIP D ");
                    Number(count);
                    Out(")");
                }

                Line();
            }
        }

        // Sections 78 to 86.
        private void Characters()
        {
            for (int c = font._bc; c <= font._ec; c++)
            {
                int info = font._charStart + (4 * c);
                if (_tfm[info] == 0)
                {
                    continue;
                }

                Property("CHARACTER");
                Character(c);
                Line();
                Size("CHARWD", font._widthStart, _tfm[info], font._nw);
                Optional("CHARHT", font._heightStart, _tfm[info + 1] >> 4, font._nh);
                Optional("CHARDP", font._depthStart, _tfm[info + 1] & 15, font._nd);
                Optional("CHARIC", font._italicStart, _tfm[info + 2] >> 2, font._ni);
                int remainder = _tfm[info + 3];
                switch (_tfm[info + 2] & 3)
                {
                    case LigatureTag:
                        Comment(font._programs[c]);
                        break;
                    case ListTag:
                        Property("NEXTLARGER");
                        Character(remainder);
                        Right();
                        break;
                    case ExtensibleTag:
                        Recipe(c, font._extensibleStart + (4 * remainder));
                        break;
                }

                Map(c);
                Right();
            }
        }

        private void Size(string name, int table, int index, int count)
        {
            // TFtoPL opens CHARWD even when the index is too large, unlike the other three.
            Property(name);
            if (index < count)
            {
                Fix(table + (4 * index));
            }

            Right();
        }

        private void Optional(string name, int table, int index, int count)
        {
            if (index > 0 && index < count)
            {
                Size(name, table, index, count);
            }
        }

        private void Comment(int step)
        {
            Property("COMMENT");
            Line();
            while (step < font._nl)
            {
                Step(step);
                int skip = _tfm[font._ligStart + (4 * step)];
                step = skip >= StopFlag ? font._nl : step + 1 + skip;
            }

            Right();
        }

        private void Recipe(int code, int at)
        {
            Property("VARCHAR");
            Line();
            string[] names = ["TOP", "MID", "BOT", "REP"];
            for (int k = 0; k < 4; k++)
            {
                int piece = _tfm[at + k];
                if (k == 3 || piece > 0)
                {
                    Property(names[k]);
                    Character(font.Exists(piece) ? piece : code);
                    Right();
                }
            }

            Right();
        }
    }
}
