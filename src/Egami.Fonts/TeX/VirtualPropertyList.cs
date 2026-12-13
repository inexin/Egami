using System.Globalization;

namespace Egami.Fonts.TeX;

// The virtual property list VFtoVP writes for a VF file and its TFM file (vftovp.web, sections 119 to 134), byte for byte, so
// that loading can be compared with it.
public sealed partial class VirtualFont
{
    internal string ToPropertyList(TexFontMetrics metrics)
    {
        var list = new VirtualPropertyList(this, metrics);
        list.Write();
        return list.ToString();
    }

    private sealed class VirtualPropertyList(VirtualFont font, TexFontMetrics metrics) : TexFontMetrics.PropertyListWriter(metrics)
    {
        private void Text(ReadOnlySpan<byte> bytes)
        {
            foreach (byte c in bytes)
            {
                Out(c is >= 32 and < 127 ? ((char)c).ToString() : "?");
            }
        }

        private void Named(string name, ReadOnlySpan<byte> value)
        {
            Property(name);
            Out(" ");
            Text(value);
            Right();
        }

        // Section 119.
        protected override void Title()
        {
            if (IsBalanced(font._comment))
            {
                Named("VTITLE", font._comment);
            }
        }

        // Sections 121 and 122.
        protected override void LocalFonts()
        {
            for (int f = 0; f < font._fonts.Count; f++)
            {
                VirtualFontReference local = font._fonts[f];
                Property("MAPFONT D ");
                Number(f);
                Line();
                ReadOnlySpan<byte> area = font._paths[f].AsSpan(0, local.Area.Length);
                ReadOnlySpan<byte> name = font._paths[f].AsSpan(local.Area.Length);
                if (area.Length > 0 && IsBalanced(area))
                {
                    Named("FONTAREA", area);
                }

                if (name.Length > 0 && IsBalanced(name))
                {
                    Named("FONTNAME", name);
                }

                if (local.Checksum != 0)
                {
                    Property("FONTCHECKSUM");
                    Octal(local.Checksum);
                    Right();
                }

                Property("FONTAT");
                FixValue(local.Scale.Raw);
                Right();
                Property("FONTDSIZE");
                FixValue(local.DesignSize.Raw);
                Right();
                Right();
            }
        }

        // Sections 124 to 130, over the packet as loading repaired it.
        protected override void Map(int code)
        {
            if (!font._characters.TryGetValue(code, out VirtualCharacter character))
            {
                return;
            }

            Property("MAP");
            Line();
            var saved = new Stack<(int W, int X, int Y, int Z)>();
            (int W, int X, int Y, int Z) now = default;

            // The pops loading added at the end are written on one line.
            int added = character.Packet.Length - font._addedPops.GetValueOrDefault(code);
            var reader = new DviCommandReader(character.Packet.Span);
            while (reader.TryRead(out DviCommand command))
            {
                switch (command.Kind)
                {
                    case DviCommandKind.Push:
                        saved.Push(now);
                        Out("(PUSH)");
                        Line();
                        break;
                    case DviCommandKind.Pop:
                        now = saved.Pop();
                        Out("(POP)");
                        if (command.Offset < added)
                        {
                            Line();
                        }

                        break;
                    case DviCommandKind.SetRule or DviCommandKind.PutRule:
                        bool put = command.Kind == DviCommandKind.PutRule;
                        Out(put ? "(PUSH)" : "");
                        Property("SETRULE");
                        FixValue(command.Height);
                        FixValue(command.Width);
                        Out(put ? ")(POP" : "");
                        Right();
                        break;
                    case DviCommandKind.Right:
                        Move("(MOVERIGHT", command.Value);
                        break;
                    case DviCommandKind.MoveW:
                        now.W = command.HasDistance ? command.Value : now.W;
                        Move("(MOVERIGHT", now.W);
                        break;
                    case DviCommandKind.MoveX:
                        now.X = command.HasDistance ? command.Value : now.X;
                        Move("(MOVERIGHT", now.X);
                        break;
                    case DviCommandKind.Down:
                        Move("(MOVEDOWN", command.Value);
                        break;
                    case DviCommandKind.MoveY:
                        now.Y = command.HasDistance ? command.Value : now.Y;
                        Move("(MOVEDOWN", now.Y);
                        break;
                    case DviCommandKind.MoveZ:
                        now.Z = command.HasDistance ? command.Value : now.Z;
                        Move("(MOVEDOWN", now.Z);
                        break;
                    case DviCommandKind.SelectFont:
                        Out("(SELECTFONT D ");
                        Number(font._fontIndex[command.Value]);
                        Out(")");
                        Line();
                        break;
                    case DviCommandKind.SetCharacter or DviCommandKind.PutCharacter:
                        bool stay = command.Kind == DviCommandKind.PutCharacter;
                        Out(stay ? "(PUSH)" : "");
                        Property("SETCHAR");
                        Character(command.Value);
                        Out(stay ? ")(POP" : "");
                        Right();
                        break;
                    case DviCommandKind.Special:
                        Special(command.Data);
                        break;
                }
            }

            Right();
        }

        private void Move(string name, int distance)
        {
            Out(name);
            FixValue(distance);
            Out(")");
            Line();
        }

        private void Special(ReadOnlySpan<byte> data)
        {
            if (data.Length > 64 || !IsBalanced(data))
            {
                Property("SPECIALHEX ");
                for (int k = data.Length; k > 0; k--)
                {
                    if (k % 32 == 0)
                    {
                        Line();
                    }
                    else if (k % 4 == 0)
                    {
                        Out(" ");
                    }

                    Out(data[data.Length - k].ToString("X2", CultureInfo.InvariantCulture));
                }
            }
            else
            {
                Property("SPECIAL ");
                Text(data);
            }

            Right();
        }

        // Section 134.
        protected override void Closing()
        {
            if (!Perfect || !font._perfect)
            {
                Out("(COMMENT THE TFM AND/OR VF FILE WAS BAD, SO THE DATA HAS BEEN CHANGED!)\n");
            }
        }
    }
}
