using System.Buffers;

namespace Egami.Fonts.TeX;

// The ligature/kern loop of TeX (tex.web, "Append character cur_chr and the following characters", sections 1032 to 1040),
// restated for a span of codes. The cursor sits between curL, the last character, and curR, the next one; "pending" holds what
// is right of the cursor, the top first.
public sealed partial class TexFontMetrics
{
    // More operations than any sensible program needs; past them the text grows without end.
    private const int OperationsAlways = 4096;
    private const int OperationsPerCode = 64;

    /// <summary>
    /// Runs the font's ligature and kern program over a word, as TeX does: every ligature kind, and the boundary characters.
    /// </summary>
    /// <remarks>
    /// Shape one word at a time: TeX puts the boundary characters around each run of characters in one font, and spaces are not
    /// characters to it. A code the font has no character for is left out and counted in <see cref="TexShapedRun.MissingCount"/>,
    /// and the text on each side is a run of its own.
    /// </remarks>
    /// <param name="codes">The character codes.</param>
    /// <param name="boundaries">
    /// Which boundary characters are put around the codes; a run a missing code splits off always has them.
    /// </param>
    /// <returns>The characters and kerns.</returns>
    /// <exception cref="CorruptDataException">The program keeps inserting characters far past any sensible length.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-shape"/>
    /// </example>
    public TexShapedRun Shape(ReadOnlySpan<byte> codes, TexBoundaries boundaries = TexBoundaries.Both)
    {
        if (codes.IsEmpty)
        {
            return TexShapedRun.Empty;
        }

        var shaped = new Buffer<TexShapedCharacter>(stackalloc TexShapedCharacter[64]);
        var pending = new Buffer<Item>(stackalloc Item[16]);
        try
        {
            int leadingKern = 0;
            int missing = 0;
            Run(codes, boundaries, ref shaped, ref pending, ref leadingKern, ref missing);
            return new TexShapedRun(shaped.Span.ToArray(), new(leadingKern), missing);
        }
        finally
        {
            shaped.Return();
            pending.Return();
        }
    }

    private void Run(
        ReadOnlySpan<byte> codes,
        TexBoundaries boundaries,
        ref Buffer<TexShapedCharacter> shaped,
        ref Buffer<Item> pending,
        ref int leadingKern,
        ref int missing)
    {
        long operations = OperationsAlways + ((long)OperationsPerCode * codes.Length);
        bool leftBoundary = (boundaries & TexBoundaries.Left) != 0 && _leftProgram >= 0;
        int position = 0;
        int covered = 0; // the codes before this one are accounted for
        while (position < codes.Length)
        {
            int rightBoundary = (boundaries & TexBoundaries.Right) != 0 ? _boundaryChar : NonChar;
            int curL = codes[position];
            int curR;
            int step;
            int unitStart = -1;
            int unitLength = 0;
            pending.Count = 0;
            pending.Push(new Item(codes[position], true, position));
            position++;
            bool withLeft = leftBoundary;
            leftBoundary = _leftProgram >= 0; // a run split off by a missing code starts as any run does
            if (withLeft)
            {
                curR = curL;
                curL = NonChar;
                step = _leftProgram;
                goto Scan;
            }

            goto TakeInput;

        Move:
            if (pending.Count == 0)
            {
                continue;
            }

            curL = pending.Top.Code;

        Consume:
            if (!pending.Top.IsInput)
            {
                goto PassPseudo;
            }

        TakeInput:
            {
                Item top = pending.Pop();
                if (!Exists(top.Code))
                {
                    missing++;
                    covered = top.Source + 1;
                    continue;
                }

                unitStart = unitLength == 0 ? top.Source : unitStart;
                unitLength++;
            }

        Lookahead:
            if (position < codes.Length)
            {
                byte next = codes[position];
                pending.Push(new Item(next, true, position));
                position++;
                curR = next == _falseBoundaryChar ? NonChar : next;
            }
            else
            {
                curR = rightBoundary;
            }

        Check:
            step = _programs[curL];
            if (step < 0 || curR == NonChar)
            {
                goto Wrapup;
            }

        Scan:
            {
                int at = _ligStart + (4 * step);
                int skip = _tfm[at];
                if (_tfm[at + 1] == curR && skip <= StopFlag)
                {
                    goto Command;
                }

                if (skip >= StopFlag)
                {
                    goto Wrapup;
                }

                step += skip + 1;
                goto Scan;
            }

        Command:
            {
                if (--operations < 0)
                {
                    throw Refuse(_ligStart, "The ligature program keeps inserting characters; it is given up.");
                }

                int at = _ligStart + (4 * step);
                int op = _tfm[at + 2];
                byte remainder = _tfm[at + 3];
                if (op >= KernFlag)
                {
                    Emit(ref shaped, ref curL, ref unitStart, ref unitLength, ref covered);
                    int index = (256 * (op - KernFlag)) + remainder;
                    int kern = index < _nk ? (int)Word(_kernStart + (4 * index)) : 0;
                    if (shaped.Count == 0)
                    {
                        leadingKern += kern;
                    }
                    else
                    {
                        ref TexShapedCharacter last = ref shaped.Top;
                        last = last with { Kern = new(last.Kern.Raw + kern) };
                    }

                    goto Move;
                }

                switch (op)
                {
                    case 1 or 5: // =:| and =:|>
                        curL = remainder;
                        break;
                    case 2 or 6: // |=: and |=:>
                        curR = remainder;
                        if (pending.Count == 0)
                        {
                            // The right boundary is used up.
                            pending.Push(new Item(remainder, false, -1));
                            rightBoundary = NonChar;
                        }
                        else
                        {
                            pending.Top = new Item(remainder, false, pending.Top.Source);
                        }

                        break;
                    case 3: // |=:|
                        curR = remainder;
                        pending.Push(new Item(remainder, false, -1));
                        break;
                    case 7 or 11: // |=:|> and |=:|>>
                        Emit(ref shaped, ref curL, ref unitStart, ref unitLength, ref covered);
                        curL = remainder;
                        break;
                    default: // =:
                        curL = remainder;
                        if (pending.Count == 0)
                        {
                            goto Wrapup;
                        }

                        goto Consume;
                }

                if (op > 4 && op != 7)
                {
                    goto Wrapup;
                }

                if (curL < NonChar)
                {
                    goto Check;
                }

                step = _leftProgram;
                goto Scan;
            }

        PassPseudo:
            {
                Item top = pending.Pop();
                if (top.Source >= 0)
                {
                    unitStart = unitLength == 0 ? top.Source : unitStart;
                    unitLength++;
                    if (pending.Count == 0)
                    {
                        goto Lookahead;
                    }
                }

                curR = pending.Count == 0 ? rightBoundary : pending.Top.Code;
                goto Check;
            }

        Wrapup:
            Emit(ref shaped, ref curL, ref unitStart, ref unitLength, ref covered);
            goto Move;
        }
    }

    // Puts the character left of the cursor in the output, with the input codes it took up.
    private static void Emit(
        ref Buffer<TexShapedCharacter> shaped,
        ref int curL,
        ref int unitStart,
        ref int unitLength,
        ref int covered)
    {
        if (curL >= NonChar)
        {
            return;
        }

        int start = unitLength > 0 ? unitStart : covered;
        shaped.Push(new TexShapedCharacter((byte)curL, default, start, unitLength));
        covered = start + unitLength;
        curL = NonChar;
        unitLength = 0;
    }

    // A character right of the cursor: an input code still to be passed, or one a ligature step put there, which holds the input
    // code it replaced (Source), if any.
    private readonly record struct Item(byte Code, bool IsInput, int Source);

    // A stack that starts on the caller's and moves to pooled arrays.
    private ref struct Buffer<T>(Span<T> initial)
    {
        private Span<T> _items = initial;
        private T[]? _rented;

        public int Count { get; set; }

        public readonly Span<T> Span => _items[..Count];

        public readonly ref T Top => ref _items[Count - 1];

        public void Push(T item)
        {
            if (Count == _items.Length)
            {
                T[] larger = ArrayPool<T>.Shared.Rent(2 * _items.Length);
                _items.CopyTo(larger);
                Return();
                _rented = larger;
                _items = larger;
            }

            _items[Count++] = item;
        }

        public T Pop() => _items[--Count];

        public void Return()
        {
            if (_rented is not null)
            {
                ArrayPool<T>.Shared.Return(_rented);
                _rented = null;
            }
        }
    }
}
