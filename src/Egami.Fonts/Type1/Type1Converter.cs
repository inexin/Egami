using System.Buffers;
using System.Buffers.Binary;

namespace Egami.Fonts.Type1;

// Runs Type 1 charstrings (Adobe Type 1 Font Format, chapters 6 and 8) into outlines and writes them again as Type 2
// charstrings without hints (Adobe Technical Note #5177). One converter serves one font: the operator and output budgets are
// the font's.
internal sealed class Type1Converter
{
    /// <summary>The deepest subroutine calls (chapter 6: calls may be nested 10 deep).</summary>
    private const int MaxDepth = 10;

    /// <summary>The operand stack; the format's own holds 24, which some fonts pass.</summary>
    private const int MaxStack = 64;

    /// <summary>A Type 2 charstring's limit (Technical Note #5177, appendix B).</summary>
    private const int MaxCharString = 65535;

    private const long MaxOutput = 64 << 20;

    private readonly double[] _stack = new double[MaxStack];
    private readonly List<double> _results = [];
    private readonly List<(double X, double Y)> _flex = [];
    private readonly ArrayBufferWriter<byte> _code = new();
    private readonly Func<string, (ReadOnlyMemory<byte> Data, IReadOnlyList<ReadOnlyMemory<byte>> Subrs)?> _find;
    private readonly long _maxOperations;
    private long _output;
    private int _count;
    private IReadOnlyList<ReadOnlyMemory<byte>> _subrs = [];

    // The glyph being written.
    private double _x, _y, _originX, _originY, _writtenX, _writtenY, _sideBearing, _width;
    private bool _hasWidth, _started, _inFlex, _ended;

    public Type1Converter(Func<string, (ReadOnlyMemory<byte> Data, IReadOnlyList<ReadOnlyMemory<byte>> Subrs)?> find, long maxOperations)
    {
        _find = find;
        _maxOperations = maxOperations;
    }

    /// <summary>Gets the operators and numbers run so far.</summary>
    public long Operations { get; private set; }

    /// <summary>Gets whether a budget ran out; the glyphs after it are empty.</summary>
    public bool Exhausted { get; private set; }

    /// <summary>
    /// Converts one glyph. <paramref name="problem"/> says what was wrong with its charstring, or is null; the glyph keeps
    /// what it drew before the fault.
    /// </summary>
    public byte[] Convert(
        ReadOnlySpan<byte> charString, IReadOnlyList<ReadOnlyMemory<byte>> subrs, out double sideBearing, out double width,
        out string? problem)
    {
        _code.ResetWrittenCount();
        _subrs = subrs;
        _x = _y = _originX = _originY = _writtenX = _writtenY = _sideBearing = _width = 0;
        _hasWidth = _started = _inFlex = _ended = false;
        _count = 0;
        _results.Clear();
        _flex.Clear();
        problem = Exhausted ? "The font runs more charstring operators than the budget allows." : Run(charString, 0);
        sideBearing = _sideBearing;
        width = _width;
        Begin();
        Byte(14);
        _output += _code.WrittenCount;
        return _code.WrittenSpan.ToArray();
    }

    private string? Run(ReadOnlySpan<byte> code, int depth)
    {
        if (depth > MaxDepth)
        {
            return "Subroutines nest more than 10 deep.";
        }

        int i = 0;
        while (i < code.Length && !_ended)
        {
            if (++Operations > _maxOperations || _output + _code.WrittenCount > MaxOutput)
            {
                Exhausted = true;
                _ended = true;
                return "The font runs more charstring operators than the budget allows.";
            }

            if (_code.WrittenCount > MaxCharString - 64)
            {
                _ended = true;
                return "A glyph's outline is longer than a Type 2 charstring may be.";
            }

            int v = code[i++];
            if (v >= 32)
            {
                double number;
                if (v <= 246)
                {
                    number = v - 139;
                }
                else if (v <= 254)
                {
                    if (i >= code.Length)
                    {
                        return "A number runs past its charstring.";
                    }

                    number = v <= 250 ? ((v - 247) * 256) + code[i++] + 108 : (-(v - 251) * 256) - code[i++] - 108;
                }
                else
                {
                    if (i + 4 > code.Length)
                    {
                        return "A number runs past its charstring.";
                    }

                    number = BinaryPrimitives.ReadInt32BigEndian(code[i..]);
                    i += 4;
                }

                if (_count == MaxStack)
                {
                    return "The operand stack overflowed.";
                }

                _stack[_count++] = number;
                continue;
            }

            if (v == 12)
            {
                if (i >= code.Length)
                {
                    return "An operator runs past its charstring.";
                }

                v = 1200 + code[i++];
            }

            int needed = v switch
            {
                13 or 21 or 5 or 1216 or 1233 or 1212 => 2,
                22 or 4 or 6 or 7 or 10 => 1,
                1207 or 30 or 31 => 4,
                1206 => 5,
                8 => 6,
                _ => 0,
            };
            if (_count < needed)
            {
                return "An operator has too few operands.";
            }

            // The operands from the top of the stack.
            ReadOnlySpan<double> a = _stack.AsSpan(_count - needed, needed);
            switch (v)
            {
                case 13: // hsbw: sbx wx
                    SideBearingAndWidth(a[0], 0, a[1]);
                    break;
                case 1207: // sbw: sbx sby wx wy
                    SideBearingAndWidth(a[0], a[1], a[2]);
                    break;
                case 21: // rmoveto
                    Move(a[0], a[1]);
                    break;
                case 22: // hmoveto
                    Move(a[0], 0);
                    break;
                case 4: // vmoveto
                    Move(0, a[0]);
                    break;
                case 5: // rlineto
                    Line(a[0], a[1]);
                    break;
                case 6: // hlineto
                    Line(a[0], 0);
                    break;
                case 7: // vlineto
                    Line(0, a[0]);
                    break;
                case 8: // rrcurveto
                    Curve(a[0], a[1], a[2], a[3], a[4], a[5]);
                    break;
                case 30: // vhcurveto: dy1 dx2 dy2 dx3
                    Curve(0, a[0], a[1], a[2], a[3], 0);
                    break;
                case 31: // hvcurveto: dx1 dx2 dy2 dy3
                    Curve(a[0], 0, a[1], a[2], 0, a[3]);
                    break;
                case 10: // callsubr: the index comes off the stack, the rest stays for the subroutine
                    {
                        double index = a[0];
                        _count--;
                        if (index < 0 || index >= _subrs.Count || _subrs[(int)index].IsEmpty)
                        {
                            return "A call names a subroutine the font does not have.";
                        }

                        if (Run(_subrs[(int)index].Span, depth + 1) is string problem)
                        {
                            return problem;
                        }

                        continue;
                    }

                case 11: // return
                    return null;
                case 14: // endchar
                    _ended = true;
                    return null;
                case 1206: // seac: asb adx ady bchar achar
                    {
                        string? problem = Accented(a[0], a[1], a[2], a[3], a[4], depth);
                        _ended = true;
                        return problem;
                    }

                case 1216: // callothersubr: arguments, their count, the entry number
                    OtherSubr();
                    continue;
                case 1217: // pop
                    if (_count == MaxStack || _results.Count == 0)
                    {
                        return "A pop has no result to take.";
                    }

                    _stack[_count++] = _results[^1];
                    _results.RemoveAt(_results.Count - 1);
                    continue;
                case 1233: // setcurrentpoint
                    _x = _originX + a[0];
                    _y = _originY + a[1];
                    break;
                case 1212: // div
                    {
                        double quotient = a[1] == 0 ? 0 : a[0] / a[1];
                        _count--;
                        _stack[_count - 1] = double.IsFinite(quotient) ? quotient : 0;
                        continue;
                    }

                case 9: // closepath: Type 2 closes subpaths itself
                case 1: // hstem
                case 3: // vstem
                case 1200: // dotsection
                case 1201: // vstem3
                case 1202: // hstem3
                    break;
                default:
                    return $"The operator {(v >= 1200 ? "12 " : "")}{(v >= 1200 ? v - 1200 : v)} is not a Type 1 operator.";
            }

            // Every command that falls through clears the stack.
            _count = 0;
        }

        return null;
    }

    private void SideBearingAndWidth(double x, double y, double width)
    {
        if (!_hasWidth)
        {
            (_sideBearing, _width, _hasWidth) = (x, width, true);
        }

        _x = _originX + x;
        _y = _originY + y;
    }

    private void Move(double dx, double dy)
    {
        _x += dx;
        _y += dy;
        if (_inFlex)
        {
            // The flex reference and control points arrive as moves and are drawn when the flex ends (section 8.3).
            if (_flex.Count < 8)
            {
                _flex.Add((_x, _y));
            }

            return;
        }

        Begin();
        Pair(_x, _y);
        Byte(21);
    }

    private void Line(double dx, double dy)
    {
        _x += dx;
        _y += dy;
        Begin();
        Pair(_x, _y);
        Byte(5);
    }

    private void Curve(double dx1, double dy1, double dx2, double dy2, double dx3, double dy3)
    {
        double x1 = _x + dx1, y1 = _y + dy1;
        double x2 = x1 + dx2, y2 = y1 + dy2;
        _x = x2 + dx3;
        _y = y2 + dy3;
        CurveTo(x1, y1, x2, y2, _x, _y);
    }

    private void CurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        Begin();
        Pair(x1, y1);
        Pair(x2, y2);
        Pair(x3, y3);
        Byte(8);
    }

    // Sections 8.1 and 8.3: flex (entries 0, 1 and 2) and hint replacement (3); what another entry is given, pop returns.
    private void OtherSubr()
    {
        double number = _stack[_count - 1];
        int arguments = (int)Math.Clamp(_stack[_count - 2], 0, _count - 2);
        _count -= 2 + arguments;
        _results.Clear();
        switch (number)
        {
            case 1:
                _inFlex = true;
                _flex.Clear();
                break;
            case 2:
                break;
            case 0:
                _inFlex = false;

                // The reference point and six points: two curves that join at the fourth.
                if (_flex.Count >= 7)
                {
                    CurveTo(_flex[1].X, _flex[1].Y, _flex[2].X, _flex[2].Y, _flex[3].X, _flex[3].Y);
                    CurveTo(_flex[4].X, _flex[4].Y, _flex[5].X, _flex[5].Y, _flex[6].X, _flex[6].Y);
                    (_x, _y) = _flex[6];
                }

                // The two pops after it give setcurrentpoint the end point, x first; the list is taken from its end.
                _results.Add(_y - _originY);
                _results.Add(_x - _originX);
                break;
            case 3:
                // Hint replacement: the pop gives callsubr subroutine 3, which does nothing; the hints are dropped.
                _results.Add(3);
                break;
            default:
                // The first pop takes the first argument, so it goes last.
                for (int i = arguments - 1; i >= 0; i--)
                {
                    _results.Add(_stack[_count + i]);
                }

                break;
        }
    }

    // Section 6.4, seac: the base and the accent are named by their StandardEncoding codes; the accent is moved by (adx, ady).
    private string? Accented(double asb, double adx, double ady, double baseCode, double accentCode, int depth)
    {
        var parts = (Base: Standard(baseCode), Accent: Standard(accentCode));
        double sideBearing = _sideBearing;
        if (parts.Base is null || parts.Accent is null)
        {
            return "An accented character names parts the font does not have.";
        }

        return Part(parts.Base.Value, _originX, _originY, depth)
            ?? Part(parts.Accent.Value, _originX + adx + sideBearing - asb, _originY + ady, depth);
    }

    private (ReadOnlyMemory<byte> Data, IReadOnlyList<ReadOnlyMemory<byte>> Subrs)? Standard(double code) =>
        code is >= 0 and < 256 ? _find(CffStandardStrings.StandardEncoding[(int)code]) : null;

    private string? Part((ReadOnlyMemory<byte> Data, IReadOnlyList<ReadOnlyMemory<byte>> Subrs) part, double x, double y, int depth)
    {
        (_originX, _originY, _x, _y) = (x, y, x, y);
        _count = 0;
        _ended = false;
        IReadOnlyList<ReadOnlyMemory<byte>> own = _subrs;
        _subrs = part.Subrs;
        string? problem = Run(part.Data.Span, depth + 1);
        _subrs = own;
        return problem;
    }

    // The Type 2 charstring's width comes before its first operator.
    private void Begin()
    {
        if (!_started)
        {
            _started = true;
            Number(_width);
        }
    }

    // Writes a point as the distance from the last one written.
    private void Pair(double x, double y)
    {
        // Points are kept to 1/65536, so the distances add up to where the outline is, without drift.
        x = Math.Round(x * 65536) / 65536;
        y = Math.Round(y * 65536) / 65536;
        Number(x - _writtenX);
        Number(y - _writtenY);
        (_writtenX, _writtenY) = (x, y);
    }

    private void Byte(int value)
    {
        _code.GetSpan(1)[0] = (byte)value;
        _code.Advance(1);
    }

    // Technical Note #5177, section 3.2.
    private void Number(double value)
    {
        if (value == Math.Round(value) && Math.Abs(value) <= 32767)
        {
            int v = (int)value;
            if (v is >= -107 and <= 107)
            {
                Byte(v + 139);
            }
            else if (v is >= 108 and <= 1131)
            {
                Byte(((v - 108) >> 8) + 247);
                Byte((v - 108) & 255);
            }
            else if (v is >= -1131 and <= -108)
            {
                Byte(((-v - 108) >> 8) + 251);
                Byte((-v - 108) & 255);
            }
            else
            {
                Byte(28);
                Byte((v >> 8) & 255);
                Byte(v & 255);
            }

            return;
        }

        Byte(255);
        BinaryPrimitives.WriteInt32BigEndian(_code.GetSpan(4), (int)Math.Clamp(Math.Round(value * 65536), int.MinValue, int.MaxValue));
        _code.Advance(4);
    }
}
