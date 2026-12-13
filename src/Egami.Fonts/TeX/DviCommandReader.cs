using System.Buffers.Binary;

using Egami.Fonts.Parsing;

namespace Egami.Fonts.TeX;

/// <summary>Reads the commands of a DVI file, TeX's "device independent" output, one after another, without allocating.</summary>
/// <remarks>
/// <para>
/// The reader decodes single commands. It keeps no position on the page, no stack and no fonts, and does not check that the
/// commands come in an order a DVI file allows.
/// </para>
/// <para>
/// Opcodes 250 to 255 are not defined by DVI, so their operands are unknown: the reader returns them as
/// <see cref="DviCommandKind.Undefined"/>, one byte long. A caller that knows a format which uses them reads the operands
/// itself and moves <see cref="Position"/> past them; any other caller should treat the file as damaged.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="dvi-commands"/>
/// </example>
public ref struct DviCommandReader
{
    internal const int Set1 = 128;
    internal const int FntNum0 = 171;
    internal const int Fnt1 = 235;
    internal const int Xxx1 = 239;
    internal const int FntDef1 = 243;

    private readonly ReadOnlySpan<byte> _data;
    private int _position;

    /// <summary>Creates a reader.</summary>
    /// <param name="data">A DVI file, or a part of one that starts at a command.</param>
    public DviCommandReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _position = 0;
    }

    /// <summary>Gets or sets where the next command starts.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or past the end of the data.</exception>
    public int Position
    {
        readonly get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, _data.Length);
            _position = value;
        }
    }

    /// <summary>Reads the next command.</summary>
    /// <param name="command">The command, over the reader's data.</param>
    /// <returns><see langword="false"/> at the end of the data.</returns>
    /// <exception cref="CorruptDataException">The data ends inside the command, or a length in it is negative.</exception>
    public bool TryRead(out DviCommand command)
    {
        if (_position >= _data.Length)
        {
            command = default;
            return false;
        }

        int offset = _position;
        int opcode = _data[offset];
        ReadOnlySpan<byte> rest = _data[(offset + 1)..];

        // tex.web, sections 585 and 586: the opcodes and their operands.
        DviCommandKind kind;
        int length;
        switch (opcode)
        {
            case < Set1:
                (kind, length) = (DviCommandKind.SetCharacter, 0);
                break;
            case <= 131:
                (kind, length) = (DviCommandKind.SetCharacter, opcode - Set1 + 1);
                break;
            case 132:
                (kind, length) = (DviCommandKind.SetRule, 8);
                break;
            case <= 136:
                (kind, length) = (DviCommandKind.PutCharacter, opcode - 133 + 1);
                break;
            case 137:
                (kind, length) = (DviCommandKind.PutRule, 8);
                break;
            case 138:
                (kind, length) = (DviCommandKind.Nop, 0);
                break;
            case 139:
                (kind, length) = (DviCommandKind.BeginPage, 44);
                break;
            case 140:
                (kind, length) = (DviCommandKind.EndPage, 0);
                break;
            case 141:
                (kind, length) = (DviCommandKind.Push, 0);
                break;
            case 142:
                (kind, length) = (DviCommandKind.Pop, 0);
                break;
            case <= 146:
                (kind, length) = (DviCommandKind.Right, opcode - 143 + 1);
                break;
            case <= 151:
                (kind, length) = (DviCommandKind.MoveW, opcode - 147);
                break;
            case <= 156:
                (kind, length) = (DviCommandKind.MoveX, opcode - 152);
                break;
            case <= 160:
                (kind, length) = (DviCommandKind.Down, opcode - 157 + 1);
                break;
            case <= 165:
                (kind, length) = (DviCommandKind.MoveY, opcode - 161);
                break;
            case <= 170:
                (kind, length) = (DviCommandKind.MoveZ, opcode - 166);
                break;
            case < Fnt1:
                (kind, length) = (DviCommandKind.SelectFont, 0);
                break;
            case < Xxx1:
                (kind, length) = (DviCommandKind.SelectFont, opcode - Fnt1 + 1);
                break;
            case < FntDef1:
                // k[1..4], then k bytes.
                int size = opcode - Xxx1 + 1;
                Need(rest, size, offset);
                uint bytes = 0;
                for (int i = 0; i < size; i++)
                {
                    bytes = (bytes << 8) | rest[i];
                }

                if (bytes > (uint)(rest.Length - size))
                {
                    throw Truncated(offset);
                }

                (kind, length) = (DviCommandKind.Special, size + (int)bytes);
                break;
            case < 247:
                // k[1..4] c[4] s[4] d[4] a[1] l[1], then the a+l bytes of the name.
                int fixedSize = opcode - FntDef1 + 1 + 14;
                Need(rest, fixedSize, offset);
                (kind, length) = (DviCommandKind.FontDefinition, fixedSize + rest[fixedSize - 2] + rest[fixedSize - 1]);
                break;
            case 247:
                // i[1] num[4] den[4] mag[4] k[1], then k bytes.
                Need(rest, 14, offset);
                (kind, length) = (DviCommandKind.Preamble, 14 + rest[13]);
                break;
            case 248:
                (kind, length) = (DviCommandKind.Postamble, 28);
                break;
            case 249:
                // q[4] i[1], then the 223s (section 591).
                Need(rest, 5, offset);
                int padding = rest[5..].IndexOfAnyExcept((byte)223);
                (kind, length) = (DviCommandKind.PostPostamble, padding < 0 ? rest.Length : 5 + padding);
                break;
            default:
                (kind, length) = (DviCommandKind.Undefined, 0);
                break;
        }

        Need(rest, length, offset);
        _position = offset + 1 + length;
        command = new DviCommand(kind, opcode, offset, rest[..length]);
        return true;
    }

    private static void Need(ReadOnlySpan<byte> rest, int length, int offset)
    {
        if (rest.Length < length)
        {
            throw Truncated(offset);
        }
    }

    private static CorruptDataException Truncated(int offset) =>
        FontErrors.Corrupt(offset, "The DVI data ends inside a command.");
}
