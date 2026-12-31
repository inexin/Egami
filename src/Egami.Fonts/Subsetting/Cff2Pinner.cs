using Egami.Fonts.Cff;
using Egami.Fonts.Parsing;

namespace Egami.Fonts.Subsetting;

/// <summary>
/// A CFF2 face's charstrings and Private DICTs partly instanced at pinned axes (OpenType 1.9.1, "CFF2"; Adobe Technical Note #5177):
/// each charstring is run with its subroutines inlined, each blend's operands scaled at the pins and folded or kept over the regions
/// left (<see cref="StoreCut.Blend"/>), and written again operator by operator, the subroutines dropped. Coordinates are rounded
/// where each point lies, as the static instancer rounds them, so the error does not grow along a contour; a delta that rounds to 0
/// everywhere leaves its operand a plain number.
/// </summary>
internal sealed class Cff2Pinner
{
    private const int MaxStack = CharStringInterpreter.MaxStackCff2;
    private const int Blend = 16;
    private const int VsIndex = 15;

    // Charstrings are written with their subroutines inlined, so what a few bytes call is bounded: the operand values (each with
    // its deltas) and hint mask bytes one glyph's operators take, its operators and operands times the regions each is written
    // over, and the bytes of all the glyphs written. All are many times what real fonts hold.
    private const int MaxGlyphValues = 4_000_000;
    private const int MaxFontBytes = 256 << 20;

    private readonly CffFont _cff;
    private readonly StoreCut _store;
    private readonly bool _dropHints;
    private readonly Dictionary<int, (int[] Columns, float[] Scalars, int Width)> _blends = [];

    // One charstring's run: the operand stack, the operators taken (with their operands), and the hint count for masks.
    private readonly List<Operand> _stack = [];
    private readonly List<(int Op, Operand[] Args, byte[]? Mask)> _ops = [];
    private int _stems;
    private int _vsindex;
    private int _width;
    private bool _vsindexSet;
    private bool _blended;
    private int _operators;
    private int _values;
    private int _slots;
    private long _bytes;

    // Whether an operand varies along the axes left: until one does, nothing is worked out or held region by region.
    private bool _varies;

    public Cff2Pinner(CffFont cff, AxisPins pins, bool dropHints)
    {
        _cff = cff;
        _dropHints = dropHints;
        int storeAt = cff.Top.GetInt(CffFont.OpVariationStore, 0);
        if (storeAt <= 0 || cff.VariationStore is null)
        {
            throw FontErrors.Corrupt(0, "A CFF2 face with pinned axes has no variation store.");
        }

        _store = StoreCut.Read(cff.Data, storeAt + 2, 0, pins);
    }

    /// <summary>An operand: its default value and its deltas over the current set's regions left (null when it does not vary).</summary>
    private readonly record struct Operand(double Value, double[]? Deltas);

    /// <summary>The CFF2 VariationStore over the axes left, after its 16-bit length.</summary>
    public byte[] Store()
    {
        byte[] store = _store.WriteBlendRegions();
        var w = new ByteWriter(store.Length + 2);
        w.U16(Math.Min(store.Length, ushort.MaxValue));
        w.Bytes(store);
        return w.ToArray();
    }

    /// <summary>A glyph's charstring partly instanced, without subroutine calls.</summary>
    public byte[] CharString(int glyph)
    {
        int fd = _cff.FontDictOf(glyph);
        _stack.Clear();
        _ops.Clear();
        _stems = 0;
        _operators = 0;
        _values = 0;
        _slots = 0;
        _varies = false;
        _vsindexSet = false;
        _blended = false;
        SetVsIndex(_cff.Privates.Length > fd ? _cff.Privates[fd].VsIndex : 0);
        Run(_cff.CharStrings[glyph], fd, 0);
        byte[] charString = Write();
        _bytes += charString.Length;
        if (_bytes > MaxFontBytes)
        {
            throw FontErrors.Corrupt(0, "The CFF2 charstrings are too large with their subroutines inlined.");
        }

        return charString;
    }

    private void SetVsIndex(int vsindex)
    {
        _vsindex = vsindex;
        _width = Columns(vsindex).Width;
    }

    private (int[] Columns, float[] Scalars, int Width) Columns(int vsindex)
    {
        if (!_blends.TryGetValue(vsindex, out var columns))
        {
            _blends[vsindex] = columns = _store.Blend(vsindex);
        }

        return columns;
    }

    private void Run(ReadOnlySpan<byte> code, int fd, int depth)
    {
        if (depth > CharStringInterpreter.MaxSubrDepth)
        {
            throw FontErrors.Corrupt(0, "A CFF2 charstring nests subroutines too deeply.");
        }

        int i = 0;
        while (i < code.Length)
        {
            int b0 = code[i];
            if (b0 >= 32 || b0 == 28)
            {
                i = Number(code, i);
                continue;
            }

            i++;
            if (++_operators > CharStringInterpreter.MaxOperators)
            {
                throw FontErrors.Corrupt(0, "A CFF2 charstring runs too many operators.");
            }

            switch (b0)
            {
                case 1 or 3 or 18 or 23:
                    _stems += _stack.Count / 2;
                    Take(b0);
                    break;
                case 19 or 20:
                    if (_stack.Count > 0)
                    {
                        _stems += _stack.Count / 2;
                        Take(23);
                    }

                    int bytes = (_stems + 7) / 8;
                    if (i + bytes > code.Length)
                    {
                        throw FontErrors.Corrupt(0, "A CFF2 hint mask runs past the end of its charstring.");
                    }

                    if (!_dropHints)
                    {
                        _values += 1 + bytes;
                        CheckSize();
                        _ops.Add((b0, [], code.Slice(i, bytes).ToArray()));
                    }

                    i += bytes;
                    break;
                case 4 or 5 or 6 or 7 or 8 or 21 or 22 or 24 or 25 or 26 or 27 or 30 or 31:
                    Take(b0);
                    break;
                case 10 or 29:
                    Call(b0 == 29, fd, depth);
                    break;
                case 11 or 14:
                    // CFF's return and endchar, which CFF2 does not have: the end of this charstring.
                    return;
                case VsIndex:
                    int vsindex = (int)Pop().Value;
                    if (_blended && vsindex != _vsindex)
                    {
                        // Each blend is written over one set's regions, which vsindex chooses before the first (CFF2).
                        throw FontErrors.Corrupt(0, "A CFF2 charstring changes vsindex after a blend.");
                    }

                    SetVsIndex(vsindex);
                    _vsindexSet = true;
                    break;
                case Blend:
                    _blended = true;
                    DoBlend();
                    break;
                case 12:
                    if (i >= code.Length)
                    {
                        throw FontErrors.Corrupt(0, "A CFF2 charstring ends inside an operator.");
                    }

                    int b1 = code[i++];
                    if (b1 is not (34 or 35 or 36 or 37))
                    {
                        throw FontErrors.Corrupt(0, $"A CFF2 charstring has the operator 12 {b1}, which CFF2 does not have.");
                    }

                    Take(1200 + b1);
                    break;
                default:
                    throw FontErrors.Corrupt(0, $"A CFF2 charstring has the reserved operator {b0}.");
            }
        }
    }

    private int Number(ReadOnlySpan<byte> code, int i)
    {
        int b0 = code[i];
        double value;
        int length;
        if (b0 == 28)
        {
            (value, length) = (BigEndian.Int16(code, i + 1), 3);
        }
        else if (b0 <= 246)
        {
            (value, length) = (b0 - 139, 1);
        }
        else if (b0 <= 250)
        {
            (value, length) = (((b0 - 247) * 256) + BigEndian.UInt8(code, i + 1) + 108, 2);
        }
        else if (b0 <= 254)
        {
            (value, length) = ((-(b0 - 251) * 256) - BigEndian.UInt8(code, i + 1) - 108, 2);
        }
        else
        {
            (value, length) = ((int)BigEndian.UInt32(code, i + 1) / 65536.0, 5);
        }

        if (i + length > code.Length)
        {
            throw FontErrors.Corrupt(0, "A CFF2 charstring ends inside a number.");
        }

        if (_stack.Count >= MaxStack)
        {
            throw FontErrors.Corrupt(0, "A CFF2 charstring overflows its operand stack.");
        }

        _stack.Add(new Operand(value, null));
        return i + length;
    }

    private Operand Pop()
    {
        if (_stack.Count == 0)
        {
            throw FontErrors.Corrupt(0, "A CFF2 charstring operator takes more operands than it has.");
        }

        Operand top = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        return top;
    }

    private void Take(int op)
    {
        foreach (Operand operand in _stack)
        {
            _values += 1 + (operand.Deltas?.Length ?? 0);
        }

        _slots += 1 + _stack.Count;
        CheckSize();
        _ops.Add((op, [.. _stack], null));
        _stack.Clear();
    }

    private void CheckSize()
    {
        if (_values > MaxGlyphValues || _slots * (long)(WrittenWidth + 1) > MaxGlyphValues)
        {
            throw FontErrors.Corrupt(0, "A CFF2 charstring is too large with its subroutines inlined.");
        }
    }

    // The regions each operand is written over.
    private int WrittenWidth => _varies ? _width : 0;

    private void Call(bool global, int fd, int depth)
    {
        int index = (int)Pop().Value;
        CffIndex? subrs = global ? _cff.GlobalSubrs : (_cff.Privates.Length > fd ? _cff.Privates[fd].LocalSubrs : null);
        if (subrs is not CffIndex list)
        {
            throw FontErrors.Corrupt(0, "A CFF2 charstring calls a subroutine its font dict does not have.");
        }

        index += CffFont.Bias(list.Count);
        if ((uint)index >= (uint)list.Count)
        {
            throw FontErrors.Corrupt(0, $"A CFF2 charstring calls subroutine {index} of {list.Count}.");
        }

        Run(list[index], fd, depth + 1);
    }

    // blend: n operands' defaults, then each one's deltas over the set's regions; scaled at the pins, folded or kept.
    private void DoBlend()
    {
        int n = (int)Pop().Value;
        (int[] columns, float[] scalars, int width) = Columns(_vsindex);
        int k = columns.Length;
        if (n < 0 || (long)n * (k + 1) > _stack.Count)
        {
            throw FontErrors.Corrupt(0, "A CFF2 blend takes more operands than the stack holds.");
        }

        int start = _stack.Count - (n * (k + 1));
        var blended = new Operand[n];
        for (int j = 0; j < n; j++)
        {
            double value = _stack[start + j].Value;
            double[] deltas = new double[width];
            for (int c = 0; c < k; c++)
            {
                double delta = _stack[start + n + (j * k) + c].Value * scalars[c];
                if (columns[c] < 0)
                {
                    value += delta;
                }
                else
                {
                    deltas[columns[c]] += delta;
                }
            }

            blended[j] = new Operand(value, Array.Exists(deltas, d => d != 0) ? deltas : null);
            _varies |= blended[j].Deltas is not null;
        }

        _stack.RemoveRange(start, _stack.Count - start);
        _stack.AddRange(blended);
        CheckSize();
    }

    // ---- Writing ----

    // Where the pen is, per axis, before and after rounding: the default, then each delta of the set's regions left.
    private double[] _x = [], _y = [], _rx = [], _ry = [];

    private byte[] Write()
    {
        var w = new ByteWriter(64);
        int width = WrittenWidth;
        _x = new double[width + 1];
        _y = new double[width + 1];
        _rx = new double[width + 1];
        _ry = new double[width + 1];
        if (_vsindexSet)
        {
            CffEncoding.CharStringInteger(w, _vsindex);
            w.U8(VsIndex);
        }

        foreach ((int op, Operand[] args, byte[]? mask) in _ops)
        {
            bool stem = op is 1 or 3 or 18 or 23 or 19 or 20;
            if (stem && _dropHints)
            {
                continue;
            }

            if (mask is not null)
            {
                w.U8(op);
                w.Bytes(mask);
                continue;
            }

            double[][] written = op is 1 or 3 or 18 or 23 ? Stems(args) : Path(op, args);
            Operands(w, written);
            if (op >= 1200)
            {
                w.U8(12);
                w.U8(op - 1200);
            }
            else
            {
                w.U8(op);
            }
        }

        return w.ToArray();
    }

    // A stem operator's edges, rounded where each lies from 0.
    private double[][] Stems(Operand[] args)
    {
        double[] at = new double[WrittenWidth + 1], rounded = new double[WrittenWidth + 1];
        var written = new double[args.Length][];
        for (int i = 0; i < args.Length; i++)
        {
            written[i] = Step(args[i], at, rounded);
        }

        return written;
    }

    // One operand's components moved along an axis: each rounded where the sum lies, written as the step from the last rounded.
    private double[] Step(Operand operand, double[] at, double[] rounded)
    {
        double[] step = new double[WrittenWidth + 1];
        for (int c = 0; c <= WrittenWidth; c++)
        {
            double v = c == 0 ? operand.Value : operand.Deltas?[c - 1] ?? 0;
            if (v == 0)
            {
                continue;
            }

            at[c] += v;
            double r = Math.Floor(at[c] + 0.5);
            step[c] = r - rounded[c];
            rounded[c] = r;
        }

        return step;
    }

    // A path operator's operands, each along the axis it moves the pen.
    private double[][] Path(int op, Operand[] args)
    {
        // A flex operator reads only its first operands; more below them on the stack are left out.
        int n = Math.Min(args.Length, op switch { 1234 => 7, 1235 => 13, 1236 => 9, 1237 => 11, _ => int.MaxValue });
        char[] axes = new char[n];
        bool returnX = false, returnY = false;
        switch (op)
        {
            case 22:
                Fill(axes, 'x');
                break;
            case 4:
                Fill(axes, 'y');
                break;
            case 21 or 5 or 8 or 24 or 25 or 1235:
                for (int i = 0; i < n; i++)
                {
                    axes[i] = i % 2 == 0 ? 'x' : 'y';
                }

                if (op == 1235 && n > 0)
                {
                    axes[^1] = 'o';
                }

                break;
            case 6 or 7:
                for (int i = 0; i < n; i++)
                {
                    axes[i] = (i % 2 == 0) == (op == 6) ? 'x' : 'y';
                }

                break;
            case 27 or 26:
                {
                    // hhcurveto: [dy1] {dxa dxb dyb dxc}+; vvcurveto: [dx1] {dya dxb dyb dyc}+.
                    int first = n % 4;
                    char along = op == 27 ? 'x' : 'y', across = op == 27 ? 'y' : 'x';
                    for (int i = 0; i < first; i++)
                    {
                        axes[i] = across;
                    }

                    for (int i = first; i < n; i++)
                    {
                        axes[i] = ((i - first) % 4) switch { 0 => along, 1 => 'x', 2 => 'y', _ => along };
                    }

                    break;
                }

            case 30 or 31:
                {
                    // vhcurveto and hvcurveto: curves that start vertical and horizontal by turns, the last with an optional final delta.
                    bool horizontal = op == 31;
                    for (int i = 0; i < n; i += 4)
                    {
                        char[] curve = horizontal ? ['x', 'x', 'y', 'y'] : ['y', 'x', 'y', 'x'];
                        for (int k = 0; k < 4 && i + k < n; k++)
                        {
                            axes[i + k] = curve[k];
                        }

                        if (i + 4 == n - 1)
                        {
                            axes[n - 1] = horizontal ? 'x' : 'y';
                            break;
                        }

                        horizontal = !horizontal;
                    }

                    break;
                }

            case 1234:
                // hflex: dx1 dx2 dy2 dx3 dx4 dx5 dx6, with dy5 = -dy2: the pen returns to its start's y.
                axes = [.. "xxyxxxx".Take(n)];
                returnY = true;
                break;
            case 1236:
                // hflex1: dx1 dy1 dx2 dy2 dx3 dx4 dx5 dy5 dx6, the last dy what returns the pen to its start's y.
                axes = [.. "xyxyxxxyx".Take(n)];
                returnY = true;
                break;
            case 1237:
                {
                    // flex1: five points, then d6 along the axis the curves move further, the pen back to its start on the other.
                    for (int i = 0; i < Math.Min(n, 10); i++)
                    {
                        axes[i] = i % 2 == 0 ? 'x' : 'y';
                    }

                    double dx = 0, dy = 0;
                    for (int i = 0; i < Math.Min(n, 10); i++)
                    {
                        (dx, dy) = i % 2 == 0 ? (dx + args[i].Value, dy) : (dx, dy + args[i].Value);
                    }

                    bool alongX = Math.Abs(dx) > Math.Abs(dy);
                    if (n > 10)
                    {
                        axes[10] = alongX ? 'x' : 'y';
                    }

                    (returnX, returnY) = (!alongX, alongX);
                    break;
                }
        }

        double[] startX = (double[])_x.Clone(), startY = (double[])_y.Clone(), startRx = (double[])_rx.Clone(), startRy = (double[])_ry.Clone();
        var written = new double[n][];
        for (int i = 0; i < n; i++)
        {
            written[i] = axes[i] switch
            {
                'x' => Step(args[i], _x, _rx),
                'y' => Step(args[i], _y, _ry),
                _ => [args[i].Value, .. args[i].Deltas ?? new double[WrittenWidth]],
            };
        }

        if (returnX)
        {
            (_x, _rx) = (startX, startRx);
        }

        if (returnY)
        {
            (_y, _ry) = (startY, startRy);
        }

        return written;
    }

    private static void Fill(char[] axes, char axis) => Array.Fill(axes, axis);

    // Operands as numbers, those that vary as blends, as many in a blend as the stack allows.
    private void Operands(ByteWriter w, double[][] operands)
    {
        int width = WrittenWidth, pushed = 0, i = 0;
        static bool Varies(double[] v) => v.Length > 1 && v.AsSpan(1).IndexOfAnyExcept(0d) >= 0;
        while (i < operands.Length)
        {
            if (!Varies(operands[i]))
            {
                CffEncoding.CharStringNumber(w, operands[i][0]);
                pushed++;
                i++;
                continue;
            }

            int count = 0;
            while (i + count < operands.Length && Varies(operands[i + count]) && pushed + ((count + 1) * (width + 1)) + 1 <= MaxStack)
            {
                count++;
            }

            if (count == 0)
            {
                throw new NotSupportedException("A partly instanced CFF2 operator needs more operands than the stack holds.");
            }

            for (int k = 0; k < count; k++)
            {
                CffEncoding.CharStringNumber(w, operands[i + k][0]);
            }

            for (int k = 0; k < count; k++)
            {
                for (int c = 1; c <= width; c++)
                {
                    CffEncoding.CharStringNumber(w, operands[i + k][c]);
                }
            }

            CffEncoding.CharStringInteger(w, count);
            w.U8(Blend);
            pushed += count;
            i += count;
        }
    }

    /// <summary>
    /// A font dict's Private DICT partly instanced: each blend scaled at the pins and folded or kept, positions and whole units
    /// rounded, without Subrs (the charstrings call none) and, with dropped hints, without the hinting entries.
    /// </summary>
    public byte[] Private(int fd)
    {
        PrivateData priv = _cff.Privates[fd];
        var w = new ByteWriter();
        if (priv.PrivateOffset < 0)
        {
            return [];
        }

        ReadOnlySpan<byte> dict = _cff.Data.Span.Slice(priv.PrivateOffset, priv.PrivateSize);
        _stack.Clear();
        _values = 0;
        _slots = 0;
        _varies = false;
        SetVsIndex(0);
        int i = 0;
        while (i < dict.Length)
        {
            int b0 = dict[i];
            if (b0 is >= 32 and <= 254 || b0 is 28 or 29 or 30)
            {
                i = DictNumber(dict, i);
                continue;
            }

            i++;
            if (b0 == 23)
            {
                DoBlend();
                continue;
            }

            int op = b0;
            if (b0 == 12)
            {
                if (i >= dict.Length)
                {
                    break;
                }

                op = 1200 + dict[i++];
            }

            Operand[] args = [.. _stack];
            _stack.Clear();
            if (op == CffFont.OpVsIndex && args.Length > 0)
            {
                SetVsIndex((int)args[0].Value);
            }

            if (op == CffFont.OpSubrs || (_dropHints && Instancer.HintingPrivateEntries.Contains(op)))
            {
                continue;
            }

            double[][] written = new double[args.Length][];
            double[] at = new double[WrittenWidth + 1], rounded = new double[WrittenWidth + 1];
            for (int k = 0; k < args.Length; k++)
            {
                written[k] = s_deltaArrays.Contains(op) ? Step(args[k], at, rounded)
                    : s_wholeUnits.Contains(op) ? [.. Components(args[k]).Select(v => Math.Floor(v + 0.5))]
                    : Components(args[k]);
            }

            DictOperands(w, written);
            if (op >= 1200)
            {
                w.U8(12);
                w.U8(op - 1200);
            }
            else
            {
                w.U8(op);
            }
        }

        return w.ToArray();
    }

    private static readonly HashSet<int> s_deltaArrays = [6, 7, 8, 9, 1212, 1213];
    private static readonly HashSet<int> s_wholeUnits = [10, 11, 1210, 1211];

    private double[] Components(Operand operand) => [operand.Value, .. operand.Deltas ?? new double[WrittenWidth]];

    private int DictNumber(ReadOnlySpan<byte> dict, int i)
    {
        int b0 = dict[i];
        if (b0 == 29)
        {
            if (i + 5 > dict.Length)
            {
                throw FontErrors.Corrupt(0, "A CFF2 Private DICT ends inside a number.");
            }

            _stack.Add(new Operand((int)BigEndian.UInt32(dict, i + 1), null));
            return i + 5;
        }

        if (b0 == 30)
        {
            // A real: its nibbles until one is 0xF.
            var text = new System.Text.StringBuilder();
            int k = i + 1;
            bool done = false;
            while (k < dict.Length && !done)
            {
                foreach (int nibble in (ReadOnlySpan<int>)[dict[k] >> 4, dict[k] & 0xF])
                {
                    if (done)
                    {
                        break;
                    }

                    switch (nibble)
                    {
                        case <= 9:
                            text.Append((char)('0' + nibble));
                            break;
                        case 0xA:
                            text.Append('.');
                            break;
                        case 0xB:
                            text.Append('E');
                            break;
                        case 0xC:
                            text.Append("E-");
                            break;
                        case 0xE:
                            text.Append('-');
                            break;
                        case 0xF:
                            done = true;
                            break;
                    }
                }

                k++;
            }

            _ = double.TryParse(text.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double real);
            _stack.Add(new Operand(real, null));
            return k;
        }

        return Number(dict, i);
    }

    // DICT operands: numbers, or when one varies, all of them as one blend, as a DICT entry's blend takes every operand it has.
    private void DictOperands(ByteWriter w, double[][] operands)
    {
        int width = WrittenWidth;
        if (!Array.Exists(operands, v => v.Length > 1 && v.AsSpan(1).IndexOfAnyExcept(0d) >= 0))
        {
            foreach (double[] operand in operands)
            {
                CffEncoding.DictNumber(w, operand[0]);
            }

            return;
        }

        if ((operands.Length * (width + 1)) + 1 > MaxStack)
        {
            throw new NotSupportedException("A partly instanced CFF2 Private DICT entry needs more operands than the stack holds.");
        }

        foreach (double[] operand in operands)
        {
            CffEncoding.DictNumber(w, operand[0]);
        }

        foreach (double[] operand in operands)
        {
            for (int c = 1; c <= width; c++)
            {
                CffEncoding.DictNumber(w, c < operand.Length ? operand[c] : 0);
            }
        }

        CffEncoding.DictNumber(w, operands.Length);
        w.U8(23);
    }
}
