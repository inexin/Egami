using System.Buffers;

using Egami.Fonts.Cff;

namespace Egami.Fonts.Subsetting;

/// <summary>
/// Drops the hints of a written CFF subset in place: stems, hint masks and counter masks come out of the glyphs and subroutines
/// with their operands and mask bytes, and every other byte stays, so no operator is chosen again. It runs each kept glyph to see
/// which bytes are hints, and gives up, changing nothing, when a byte would go for one call of a shared subroutine and stay for
/// another, when a charstring computes with its operands, or when a glyph's width would be read from other operands.
/// </summary>
internal class CffHintStripper
{
    // Byte marks: kept (an operand some operator other than a hint takes), dropped, or a mask operator dropped with the mask
    // length added, so every run of it must see the same number of stems.
    private const byte Keep = 1;
    private const byte Drop = 2;
    private const byte MaskOperator = 3;

    private readonly List<byte[]> _glyphs;
    private readonly List<byte[]> _global;
    private readonly Dictionary<int, List<byte[]>> _locals;
    // Every run charstring's marks lie in one pooled buffer, from the position each list's entry holds (plus one; 0 for not run).
    private readonly byte[] _marks;
    private readonly int[] _glyphAt;
    private readonly int[] _globalAt;
    private readonly Dictionary<int, int[]> _localAt = [];
    private readonly (int At, int Length, double Value)[] _slots;
    private int _used;
    private int _sp;
    private int _stems;
    private int _fontDict;
    private bool _widthRead;
    private bool _strippedWidthRead;
    private bool _widthCarried;
    private bool _ended;
    private bool _failed;

    private CffHintStripper(List<byte[]> glyphs, List<byte[]> global, Dictionary<int, List<byte[]>> locals, int maxStack)
    {
        _slots = new (int, int, double)[maxStack];
        _glyphs = glyphs;
        _global = global;
        _locals = locals;
        _glyphAt = new int[glyphs.Count];
        _globalAt = new int[global.Count];
        int total = Length(glyphs) + Length(global);
        foreach (List<byte[]> subrs in locals.Values)
        {
            total += Length(subrs);
        }

        _marks = ArrayPool<byte>.Shared.Rent(Math.Max(total, 1));
        _marks.AsSpan(0, total).Clear();
    }

    private static int Length(List<byte[]> charStrings)
    {
        int length = 0;
        foreach (byte[] code in charStrings)
        {
            length += code.Length;
        }

        return length;
    }

    /// <summary>
    /// Strips the hints from <paramref name="glyphs"/> and the subroutines they call, in place, and returns true; returns false
    /// with nothing changed when they cannot be stripped byte by byte. <paramref name="fontDictOf"/> gives a glyph's font dict,
    /// the key of its local subroutines in <paramref name="locals"/>, and <paramref name="kept"/> whether a glyph slot holds a kept
    /// glyph. For CFF2 charstrings, which have no widths and blend their operands, <paramref name="regions"/> gives the region
    /// count of each vsindex and <paramref name="vsIndexOf"/> a font dict's default vsindex.
    /// </summary>
    public static bool Strip(List<byte[]> glyphs, List<byte[]> global, Dictionary<int, List<byte[]>> locals, Func<int, int> fontDictOf, Func<int, bool> kept,
        Func<int, int>? regions = null, Func<int, int>? vsIndexOf = null)
    {
        CffHintStripper stripper = regions is null ? new CffHintStripper(glyphs, global, locals, CharStringInterpreter.MaxStack) : new Cff2(glyphs, global, locals, regions, vsIndexOf);
        bool stripped = true;
        for (int g = 0; g < glyphs.Count && stripped; g++)
        {
            if (kept(g))
            {
                stripper._fontDict = fontDictOf(g);
                stripped = stripper.RunGlyph(g);
            }
        }

        if (stripped)
        {
            stripper.Apply(glyphs, stripper._glyphAt);
            stripper.Apply(global, stripper._globalAt);
            foreach ((int fd, int[] at) in stripper._localAt)
            {
                stripper.Apply(locals[fd], at);
            }
        }

        ArrayPool<byte>.Shared.Return(stripper._marks);
        return stripped;
    }

    // Writes the run charstrings without their dropped bytes.
    private void Apply(List<byte[]> charStrings, int[] at)
    {
        for (int i = 0; i < at.Length; i++)
        {
            if (at[i] == 0)
            {
                continue;
            }

            byte[] code = charStrings[i];
            ReadOnlySpan<byte> m = _marks.AsSpan(at[i] - 1, code.Length);
            int next = m.IndexOfAnyInRange(Drop, byte.MaxValue);
            if (next < 0)
            {
                continue;
            }

            byte[] written = new byte[m.Count((byte)0) + m.Count(Keep)];
            int length = 0;
            int from = 0;
            while (true)
            {
                code.AsSpan(from, next - from).CopyTo(written.AsSpan(length));
                length += next - from;
                int kept = m[next..].IndexOfAnyInRange((byte)0, Keep);
                if (kept < 0)
                {
                    break;
                }

                from = next + kept;
                int dropped = m[from..].IndexOfAnyInRange(Drop, byte.MaxValue);
                next = dropped < 0 ? code.Length : from + dropped;
            }

            charStrings[i] = written;
        }
    }

    private bool RunGlyph(int glyph)
    {
        _sp = 0;
        _stems = 0;

        // CFF2 charstrings have no width.
        Cff2? blends = this as Cff2;
        bool cff2 = blends is not null;
        _widthRead = cff2;
        _strippedWidthRead = cff2;
        if (blends is not null)
        {
            blends.VsIndex = blends.VsIndexOf?.Invoke(_fontDict) ?? 0;
            blends.Parts.Clear();
        }

        _widthCarried = false;
        _ended = false;
        Run(_glyphs[glyph], Origin(_glyphAt, glyph, _glyphs[glyph]), 0);

        // A width left from the stems for no operator to take would be read by none.
        return !_failed && !_widthCarried;
    }

    private int Origin(int[] at, int index, byte[] code)
    {
        if (at[index] == 0)
        {
            at[index] = _used + 1;
            _used += code.Length;
        }

        return at[index] - 1;
    }

    private void Run(byte[] code, int origin, int depth)
    {
        if (depth > CharStringInterpreter.MaxSubrDepth)
        {
            _failed = true;
            return;
        }

        int i = 0;
        while (i < code.Length && !_ended && !_failed)
        {
            int b0 = code[i];
            if (b0 >= 32 || b0 == 28)
            {
                int length = b0 == 28 ? 3 : b0 <= 246 ? 1 : b0 <= 254 ? 2 : 5;
                if (i + length > code.Length || _sp >= _slots.Length)
                {
                    _failed = true;
                    return;
                }

                double value = b0 switch
                {
                    28 => (short)((code[i + 1] << 8) | code[i + 2]),
                    <= 246 => b0 - 139,
                    <= 250 => ((b0 - 247) * 256) + code[i + 1] + 108,
                    <= 254 => (-(b0 - 251) * 256) - code[i + 1] - 108,
                    _ => ((code[i + 1] << 24) | (code[i + 2] << 16) | (code[i + 3] << 8) | code[i + 4]) / 65536.0,
                };
                if (this is Cff2 pushed)
                {
                    pushed.PartsOf[_sp] = default;
                }

                _slots[_sp++] = (origin + i, length, value);
                i += length;
                continue;
            }

            int start = i++;
            int op = b0;
            if (b0 == 12)
            {
                if (i >= code.Length)
                {
                    _failed = true;
                    return;
                }

                op = 1200 + code[i++];
            }

            switch (op)
            {
                case 1: // hstem
                case 3: // vstem
                case 18: // hstemhm
                case 23: // vstemhm
                    Stems();
                    MarkRange(origin + start, i - start, Drop);
                    break;
                case 19: // hintmask
                case 20: // cntrmask
                    {
                        // Operands before a mask are vertical stems.
                        Stems();
                        int bytes = (_stems + 7) / 8;
                        if (i + bytes > code.Length)
                        {
                            _failed = true;
                            return;
                        }

                        Mark(origin + start, (byte)(MaskOperator + bytes));
                        MarkRange(origin + start + 1, i - start - 1 + bytes, Drop);
                        i += bytes;
                        break;
                    }

                case 15 when this is Cff2 c2: // vsindex
                    if (_sp != 1 || _slots[0].Value != Math.Floor(_slots[0].Value))
                    {
                        _failed = true;
                        return;
                    }

                    c2.VsIndex = (int)_slots[0].Value;
                    KeepAll();
                    break;
                case 16 when this is Cff2 c2: // blend
                    {
                        // n values, n deltas per region and n: the n results go to the next operator, which takes them all, with
                        // the bytes of every operand (some perhaps pushed in a subroutine) and the blend's own; the first result
                        // carries those bytes as its parts, the others none.
                        int n = _sp > 0 ? (int)_slots[_sp - 1].Value : 0;
                        long total = ((long)n * (c2.Regions(c2.VsIndex) + 1)) + 1;
                        if (n <= 0 || n != _slots[_sp - 1].Value || total > _sp)
                        {
                            _failed = true;
                            return;
                        }

                        // The parts are linked lists, so that a blend of blends joins its operands' parts without copying them.
                        int first = _sp - (int)total;
                        (int Head, int Tail) parts = default;
                        for (int k = first; k < _sp; k++)
                        {
                            // An earlier blend's results past the first stand for no bytes: they add no part.
                            (int Head, int Tail) own = c2.PartsOf[k];
                            if (own.Head != 0 || _slots[k].Length != 0)
                            {
                                parts = c2.Join(parts, own.Head == 0 ? c2.Part(_slots[k].At, _slots[k].Length) : own);
                            }
                        }

                        parts = c2.Join(parts, c2.Part(origin + start, i - start));
                        for (int k = 0; k < n; k++)
                        {
                            _slots[first + k] = (origin + start, 0, double.NaN);
                            c2.PartsOf[first + k] = k == 0 ? parts : default;
                        }

                        _sp = first + n;
                        break;
                    }

                case 14 when this is Cff2:
                    // endchar is reserved in CFF2.
                    _failed = true;
                    return;
                case 21: // rmoveto
                case 22: // hmoveto
                case 4: // vmoveto
                case 14: // endchar
                    Width(op);
                    KeepAll();
                    if (op == 14)
                    {
                        _ended = true;
                        return;
                    }

                    break;
                case 5 or 6 or 7 or 8 or 24 or 25 or 26 or 27 or 30 or 31 or 1200 or 1234 or 1235 or 1236 or 1237:
                    if (_widthCarried)
                    {
                        // The stems' width would go to an operator that takes none.
                        _failed = true;
                        return;
                    }

                    KeepAll();
                    break;
                case 10: // callsubr
                case 29: // callgsubr
                    {
                        if (_sp == 0)
                        {
                            _failed = true;
                            return;
                        }

                        (int operand, int _, double value) = _slots[--_sp];
                        Mark(operand, Keep);
                        bool global = op == 29;
                        int[]? subrAt = global ? _globalAt : LocalAt();
                        List<byte[]>? subrs = global ? _global : _locals.GetValueOrDefault(_fontDict);
                        int count = subrs?.Count ?? 0;
                        int index = (int)value + CffFont.Bias(count);
                        if (subrs is null || subrAt is null || value != Math.Floor(value) || (uint)index >= (uint)count)
                        {
                            _failed = true;
                            return;
                        }

                        Run(subrs[index], Origin(subrAt, index, subrs[index]), depth + 1);
                        break;
                    }

                case 11: // return
                    return;
                default:
                    // Arithmetic, storage and reserved operators: left to the writer.
                    _failed = true;
                    return;
            }
        }
    }

    private int[]? LocalAt()
    {
        if (!_localAt.TryGetValue(_fontDict, out int[]? at) && _locals.TryGetValue(_fontDict, out List<byte[]>? subrs))
        {
            _localAt[_fontDict] = at = new int[subrs.Count];
        }

        return at;
    }

    // A stem operator's operands go, but for a width the first one carries: it stays on the stack for the first moveto or endchar.
    private void Stems()
    {
        int from = 0;
        if (!_widthRead)
        {
            _widthRead = true;
            if (_sp % 2 == 1)
            {
                Mark(_slots[0].At, Keep);
                _widthCarried = true;
                from = 1;
            }
        }

        for (int e = from; e < _sp; e++)
        {
            MarkSlot(e, Drop);
        }

        _stems += _sp / 2;
        _sp = 0;
    }

    // The width the stripped charstring reads at its first moveto or endchar must be the one the hinted charstring read.
    private void Width(int op)
    {
        int plain = op switch
        {
            21 => 2,
            14 => _sp >= 4 ? 4 : 0,
            _ => 1,
        };
        if (_widthCarried)
        {
            // Under this operator's own operands: they must be exactly its own.
            _failed |= _sp != plain;
            _widthCarried = false;
        }
        else if (!_strippedWidthRead)
        {
            bool reads = op switch
            {
                21 => _sp > 2,
                14 => _sp is 1 or 5,
                _ => _sp > 1,
            };
            _failed |= reads && _widthRead;
        }

        _strippedWidthRead = true;
        _widthRead = true;
    }

    private void KeepAll()
    {
        for (int e = 0; e < _sp; e++)
        {
            MarkSlot(e, Keep);
        }

        _sp = 0;
    }

    // A slot's bytes dropped, or its first byte (each part's, for a blend's result) marked kept.
    private void MarkSlot(int e, byte mark)
    {
        int head = this is Cff2 c2 ? c2.PartsOf[e].Head : 0;
        if (head == 0)
        {
            if (mark == Keep)
            {
                Mark(_slots[e].At, Keep);
            }
            else
            {
                MarkRange(_slots[e].At, _slots[e].Length, mark);
            }

            return;
        }

        for (int q = head; q != 0; q = ((Cff2)this).Parts[q - 1].Next)
        {
            (int at, int length, _) = ((Cff2)this).Parts[q - 1];
            if (mark == Keep)
            {
                Mark(at, Keep);
            }
            else
            {
                MarkRange(at, length, mark);
            }
        }
    }

    private void Mark(int at, byte mark)
    {
        ref byte m = ref _marks[at];
        if (m == 0)
        {
            m = mark;
        }
        else if (m != mark)
        {
            _failed = true;
        }
    }

    private void MarkRange(int at, int length, byte mark)
    {
        if (length == 0)
        {
            // A mask with no stems has no bytes.
            return;
        }

        Mark(at, mark);
        _marks.AsSpan(at + 1, length - 1).Fill(mark);
    }

    // A CFF2 stripper: the region count of each vsindex, a font dict's default vsindex, and the byte ranges a blend's results stand
    // for (its operands, wherever they were pushed, and the blend itself; a slot with no parts is its own bytes). Kept out of the
    // CFF stripper, which needs none of it.
    private sealed class Cff2 : CffHintStripper
    {
        public Cff2(List<byte[]> glyphs, List<byte[]> global, Dictionary<int, List<byte[]>> locals, Func<int, int> regions, Func<int, int>? vsIndexOf)
            : base(glyphs, global, locals, CharStringInterpreter.MaxStackCff2)
        {
            Regions = regions;
            VsIndexOf = vsIndexOf;
            PartsOf = new (int, int)[CharStringInterpreter.MaxStackCff2];
        }

        public Func<int, int> Regions { get; }

        public Func<int, int>? VsIndexOf { get; }

        // Each slot's list of parts, by the 1-based indexes of its first and last in Parts; 0 for none.
        public (int Head, int Tail)[] PartsOf { get; }

        public List<(int At, int Length, int Next)> Parts { get; } = [];

        public int VsIndex { get; set; }

        public (int Head, int Tail) Part(int at, int length)
        {
            Parts.Add((at, length, 0));
            return (Parts.Count, Parts.Count);
        }

        public (int Head, int Tail) Join((int Head, int Tail) first, (int Head, int Tail) second)
        {
            if (first.Head == 0)
            {
                return second;
            }

            Parts[first.Tail - 1] = Parts[first.Tail - 1] with { Next = second.Head };
            return (first.Head, second.Tail);
        }
    }
}
