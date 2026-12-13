using System.Buffers;
using System.Buffers.Binary;

using Egami.Fonts.Parsing;

namespace Egami.Fonts.TeX;

// The checks and repairs of D. E. Knuth's TFtoPL (tftopl.web, version 3.3), in its order, on a copy of the file's bytes.
// TexCheckTable in tests/Egami.Fonts.Tests lists every field and rule with its section.
public sealed partial class TexFontMetrics
{
    private const int NonChar = 256;
    private const int StopFlag = 128;
    private const int KernFlag = 128;
    private const int LigatureTag = 1;
    private const int ListTag = 2;
    private const int ExtensibleTag = 3;

    private const byte Unreachable = 0;
    private const byte PassThrough = 1;
    private const byte Accessible = 2;

    private readonly byte[] _tfm;
    private int _lh;
    private int _bc;
    private int _ec;
    private int _nw;
    private int _nh;
    private int _nd;
    private int _ni;
    private int _nl;
    private int _nk;
    private int _ne;
    private int _np;

    // Byte offsets of the tables; _charStart is that of code 0's char_info, whether or not the file holds it.
    private int _charStart;
    private int _widthStart;
    private int _heightStart;
    private int _depthStart;
    private int _italicStart;
    private int _ligStart;
    private int _kernStart;
    private int _extensibleStart;
    private int _paramStart;

    private int _boundaryChar = NonChar;

    // The character input text must not ligate with: the boundary character, when the font has no such character.
    private int _falseBoundaryChar = NonChar;

    // Where the left boundary's program starts, and each character's, with the restart already followed; -1 for none.
    private int _leftProgram = -1;
    private readonly int[] _programs = new int[256];

    // What the property-list writer needs besides the bytes.
    private byte[] _activity = [];
    private readonly List<(int Code, int Step)> _labels = [];
    private bool _perfect = true;

    private TexFontMetrics(byte[] tfm, FontLoadOptions options)
    {
        _tfm = tfm;
        ReadSizes();
        Array.Fill(_programs, -1);
        ReadHeader(options);
        CheckFixWords(options);
        ReadLigatures(options);
        CheckExtensibleRecipes(options);
        CheckCharacters(options);
    }

    /// <summary>Loads a TFM file.</summary>
    /// <param name="data">The file. Bytes past the length it states are ignored. The data is copied.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The metrics.</returns>
    /// <exception cref="CorruptDataException">
    /// The data is not a TFM file, its ligatures never end, or it is damaged and <see cref="FontLoadOptions.Strict"/> is set.
    /// </exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code source="../../../tests/Egami.DocSamples/Text.cs" region="tex-metrics" />
    /// </example>
    public static TexFontMetrics Load(ReadOnlySpan<byte> data, FontLoadOptions? options = null)
    {
        options ??= FontLoadOptions.Default;
        int length = FileLength(data, options);
        if (data.Length < length)
        {
            throw Refuse(data.Length, "The TFM file has fewer bytes than it claims.");
        }

        return new TexFontMetrics(data[..length].ToArray(), options);
    }

    /// <summary>Loads a TFM file from a stream, reading only the length the file states.</summary>
    /// <param name="stream">The stream; it is not closed.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The metrics.</returns>
    /// <exception cref="CorruptDataException">
    /// The data is not a TFM file, its ligatures never end, or it is damaged and <see cref="FontLoadOptions.Strict"/> is set.
    /// </exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code source="../../../tests/Egami.DocSamples/Text.cs" region="tex-metrics" />
    /// </example>
    public static TexFontMetrics Load(Stream stream, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= FontLoadOptions.Default;
        Span<byte> start = stackalloc byte[2];
        int read = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        byte[] tfm = new byte[FileLength(start[..read], options)];
        start.CopyTo(tfm);
        Span<byte> rest = tfm.AsSpan(2);
        read = stream.ReadAtLeast(rest, rest.Length, throwOnEndOfStream: false);
        if (read < rest.Length)
        {
            throw Refuse(2 + read, "The TFM file has fewer bytes than it claims.");
        }

        return new TexFontMetrics(tfm, options);
    }

    private static CorruptDataException Refuse(long offset, string problem) => FontErrors.Corrupt(offset, problem);

    // Section 20 of tftopl.web: the first two bytes are the file's length in words.
    private static int FileLength(ReadOnlySpan<byte> start, FontLoadOptions options)
    {
        if (start.IsEmpty || start[0] > 127)
        {
            throw Refuse(0, "The data is not a TFM file: it is empty or its first byte exceeds 127.");
        }

        if (start.Length < 2)
        {
            throw Refuse(1, "The TFM file is only one byte long.");
        }

        int length = 4 * BinaryPrimitives.ReadUInt16BigEndian(start);
        if (length < 24)
        {
            throw Refuse(0, "The TFM file claims to be too short to hold its twelve sizes.");
        }

        long limit = options.EffectiveContext.Limits.MaxTotalBytes;
        if (length > limit)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limit, length);
        }

        return length;
    }

    // Sections 8, 21 and 23.
    private void ReadSizes()
    {
        Span<int> sizes = stackalloc int[11];
        for (int i = 0; i < sizes.Length; i++)
        {
            int at = 2 + (2 * i);
            if (_tfm[at] > 127)
            {
                throw Refuse(at, "One of the TFM file's sizes is negative.");
            }

            sizes[i] = BinaryPrimitives.ReadUInt16BigEndian(_tfm.AsSpan(at));
        }

        (_lh, _bc, _ec, _nw, _nh) = (sizes[0], sizes[1], sizes[2], sizes[3], sizes[4]);
        (_nd, _ni, _nl, _nk, _ne, _np) = (sizes[5], sizes[6], sizes[7], sizes[8], sizes[9], sizes[10]);
        if (_lh < 2)
        {
            throw Refuse(2, "The TFM header is shorter than two words.");
        }

        if (_bc > _ec + 1 || _ec > 255)
        {
            throw Refuse(4, $"The TFM character code range {_bc}..{_ec} is illegal.");
        }

        if (_nw == 0 || _nh == 0 || _nd == 0 || _ni == 0)
        {
            throw Refuse(8, "The TFM file lacks a width, height, depth or italic correction table.");
        }

        if (_ne > 256)
        {
            throw Refuse(20, $"The TFM file has {_ne} extensible recipes; 256 are the most.");
        }

        if (_tfm.Length != 4 * (6 + _lh + (_ec - _bc + 1) + _nw + _nh + _nd + _ni + _nl + _nk + _ne + _np))
        {
            throw Refuse(0, "The TFM file's sizes don't add up to its stated length.");
        }

        _charStart = 4 * (6 + _lh - _bc);
        _widthStart = _charStart + (4 * (_ec + 1));
        _heightStart = _widthStart + (4 * _nw);
        _depthStart = _heightStart + (4 * _nh);
        _italicStart = _depthStart + (4 * _nd);
        _ligStart = _italicStart + (4 * _ni);
        _kernStart = _ligStart + (4 * _nl);
        _extensibleStart = _kernStart + (4 * _nk);
        _paramStart = _extensibleStart + (4 * _ne);
    }

    private void Bad(FontLoadOptions options, int offset, string problem)
    {
        _perfect = false;
        Typeface.Report(options, "Font.BadTfm", problem, offset);
    }

    // Sections 48 to 57: the coding scheme, family and design size.
    private void ReadHeader(FontLoadOptions options)
    {
        if (_lh >= 12)
        {
            CheckBcpl(options, SchemeAt, 40);
            ReadOnlySpan<byte> scheme = _tfm.AsSpan(SchemeAt + 1, _tfm[SchemeAt]);
            if (scheme.Length >= 11 && System.Text.Ascii.EqualsIgnoreCase(scheme[..9], "TEX MATH "u8))
            {
                if (System.Text.Ascii.EqualsIgnoreCase(scheme.Slice(9, 2), "SY"u8))
                {
                    FontType = TexFontType.MathSymbols;
                }
                else if (System.Text.Ascii.EqualsIgnoreCase(scheme.Slice(9, 2), "EX"u8))
                {
                    FontType = TexFontType.MathExtension;
                }
            }

            if (_lh >= 17)
            {
                CheckBcpl(options, FamilyAt, 20);
            }
        }

        int design = (int)Word(DesignSizeAt);
        if (design < (1 << 20))
        {
            Bad(options, DesignSizeAt, $"The design size is {(design < 0 ? "negative" : "too small")}; 10 points are used.");
            design = 10 << 20;
        }

        DesignSize = new(design);
    }

    // Section 52. Lower-case letters are kept here; the property-list writer makes them capitals, as TFtoPL does.
    private void CheckBcpl(FontLoadOptions options, int at, int size)
    {
        if (_tfm[at] >= size)
        {
            Bad(options, at, "A header string is too long; it is cut to one character.");
            _tfm[at] = 1;
        }

        for (int i = at + 1; i <= at + _tfm[at]; i++)
        {
            if (_tfm[i] is (byte)'(' or (byte)')')
            {
                Bad(options, i, "A parenthesis in a header string is changed to a slash.");
                _tfm[i] = (byte)'/';
            }
            else if (_tfm[i] is < (byte)' ' or > (byte)'~')
            {
                Bad(options, i, "A header string has a byte outside ASCII; it is changed to a question mark.");
                _tfm[i] = (byte)'?';
            }
        }
    }

    // Sections 60 to 62: every fix_word but the design size and the slant is below 16 in magnitude.
    private void CheckFixWords(FontLoadOptions options)
    {
        for (int i = 2; i <= _np; i++)
        {
            CheckFix(options, _paramStart + (4 * (i - 1)), "Parameter", i);
        }

        ReadOnlySpan<(int, string)> scaled =
            [(_widthStart, "Width"), (_heightStart, "Height"), (_depthStart, "Depth"), (_italicStart, "Italic correction")];
        foreach ((int start, string name) in scaled)
        {
            if (Word(start) != 0)
            {
                Bad(options, start, $"{name} 0 should be zero.");
            }
        }

        CheckTable(options, _widthStart, _nw, "Width");
        CheckTable(options, _heightStart, _nh, "Height");
        CheckTable(options, _depthStart, _nd, "Depth");
        CheckTable(options, _italicStart, _ni, "Italic correction");
        CheckTable(options, _kernStart, _nk, "Kern");
    }

    private void CheckTable(FontLoadOptions options, int start, int count, string name)
    {
        for (int i = 0; i < count; i++)
        {
            CheckFix(options, start + (4 * i), name, i);
        }
    }

    private void CheckFix(FontLoadOptions options, int at, string name, int index)
    {
        if (_tfm[at] is > 0 and < 255)
        {
            _tfm.AsSpan(at, 4).Clear();
            Bad(options, at, $"{name} {index} is too big; it is set to zero.");
        }
    }

    // Sections 63 to 77 and 83 to 95.
    private void ReadLigatures(FontLoadOptions options)
    {
        _activity = new byte[_nl];
        if (_nl > 0)
        {
            // Section 69: the boundary characters.
            if (_tfm[_ligStart] == 255)
            {
                _boundaryChar = _tfm[_ligStart + 1];
                _falseBoundaryChar = Exists(_boundaryChar) ? NonChar : _boundaryChar;
                _activity[0] = PassThrough;
            }

            int last = _ligStart + (4 * (_nl - 1));
            if (_tfm[last] == 255)
            {
                int step = Restart(last);
                if (step >= _nl)
                {
                    Bad(options, last, "The left boundary's ligature program starts outside the table; it is removed.");
                }
                else
                {
                    _labels.Add((NonChar, step));
                    _leftProgram = step;
                    _activity[step] = Accessible;
                }

                _activity[_nl - 1] = PassThrough;
            }
        }

        BuildLabels(options);
        if (_nl == 0)
        {
            return;
        }

        // Section 70: what the programs reach.
        for (int i = 0; i < _nl; i++)
        {
            if (_activity[i] != Accessible)
            {
                continue;
            }

            int at = _ligStart + (4 * i);
            if (_tfm[at] < StopFlag)
            {
                int next = i + _tfm[at] + 1;
                if (next >= _nl)
                {
                    Bad(options, at, $"Ligature/kern step {i} skips too far; it ends the program.");
                    _tfm[at] = StopFlag;
                }
                else
                {
                    _activity[next] = Accessible;
                }
            }
        }

        for (int i = 0; i < _nl; i++)
        {
            if (_activity[i] != PassThrough)
            {
                CheckStep(options, i);
            }
        }

        CheckLigatureLoops();
    }

    private int Restart(int at) => (256 * _tfm[at + 2]) + _tfm[at + 3];

    // Sections 67 and 68: where each character's program starts, sorted by step for the property list's labels.
    private void BuildLabels(FontLoadOptions options)
    {
        for (int c = _bc; c <= _ec; c++)
        {
            int info = _charStart + (4 * c);
            if ((_tfm[info + 2] & 3) != LigatureTag)
            {
                continue;
            }

            int remainder = _tfm[info + 3];
            int step = remainder;
            if (step < _nl && _tfm[_ligStart + (4 * step)] > StopFlag)
            {
                step = Restart(_ligStart + (4 * step));
                if (step < _nl && _activity[remainder] == Unreachable)
                {
                    _activity[remainder] = PassThrough;
                }
            }

            if (step >= _nl)
            {
                Bad(options, info, $"The ligature/kern program of character {c} starts outside the table; it is removed.");
                ResetTag(c);
                continue;
            }

            int at = _labels.Count;
            while (at > 0 && _labels[at - 1].Step > step)
            {
                at--;
            }

            _labels.Insert(at, (c, step));
            _programs[c] = step;
            _activity[step] = Accessible;
        }
    }

    private void ResetTag(int code) => _tfm[_charStart + (4 * code) + 2] &= 0xFC;

    // Sections 74, 76 and 77.
    private void CheckStep(FontLoadOptions options, int step)
    {
        int at = _ligStart + (4 * step);
        if (_tfm[at] > StopFlag)
        {
            if (Restart(at) >= _nl)
            {
                Bad(options, at, "A ligature/kern stop command's address is too big.");
            }

            return;
        }

        int next = _tfm[at + 1];
        bool kern = _tfm[at + 2] >= KernFlag;
        if (!Exists(next) && next != _boundaryChar)
        {
            Bad(options, at + 1, $"Ligature/kern step {step} names character {next}, which the font does not have.");
            _tfm[at + 1] = (byte)_bc;
        }

        if (kern)
        {
            if ((256 * (_tfm[at + 2] - KernFlag)) + _tfm[at + 3] >= _nk)
            {
                Bad(options, at + 2, $"Kern step {step}'s index is too large; the kern is zero.");
            }

            return;
        }

        if (!Exists(_tfm[at + 3]))
        {
            Bad(options, at + 3, $"Ligature step {step} produces character {_tfm[at + 3]}, which the font does not have.");
            _tfm[at + 3] = (byte)_bc;
        }

        int op = _tfm[at + 2];
        if (op == 4 || (op > 7 && op != 11))
        {
            // TFtoPL changes it without calling the file bad.
            Typeface.Report(options, "Font.BadTfm", $"Ligature step {step} has the nonstandard code {op}; it is read as a plain ligature.", at + 2);
            _tfm[at + 2] = 0;
        }
    }

    // Sections 88 to 95: f(x, y), the character left of the cursor when it first moves past y, must exist for every pair with a
    // step. The recursion is unrolled here, since a hostile file can nest it tens of thousands deep.
    private void CheckLigatureLoops()
    {
        // One entry for each pair of characters: too large to allocate for every font loaded.
        byte[] kind = ArrayPool<byte>.Shared.Rent(257 * 256);
        short[] z = ArrayPool<short>.Shared.Rent(257 * 256);
        try
        {
            CheckLigatureLoops(kind, z);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(kind);
            ArrayPool<short>.Shared.Return(z);
        }
    }

    private void CheckLigatureLoops(byte[] kind, short[] z)
    {
        const byte Simple = 0, LeftZ = 1, RightZ = 2, BothZ = 3, Pending = 4, Absent = 5;
        // z is read only where kind says it was set.
        Array.Fill(kind, Absent);
        var pairs = new List<int>();

        for (int c = _bc; c <= _ec; c++)
        {
            if (_programs[c] >= 0)
            {
                Enter(c, _programs[c]);
            }
        }

        if (_leftProgram >= 0)
        {
            Enter(NonChar, _leftProgram);
        }

        var stack = new Stack<(int Pair, int Stage)>();
        foreach (int first in pairs)
        {
            if (kind[first] == Simple)
            {
                continue;
            }

            int result = 0;
            stack.Push((first, 0));
            while (stack.Count > 0)
            {
                (int pair, int stage) = stack.Pop();
                int x = pair >> 8;
                int y = pair & 255;
                if (stage == 0)
                {
                    switch (kind[pair])
                    {
                        case Simple:
                            result = z[pair];
                            break;
                        case Pending:
                            throw Refuse(_ligStart, $"Infinite ligature loop starting with {(x == NonChar ? "the boundary" : x)} and {y}.");
                        case LeftZ:
                            kind[pair] = Pending;
                            stack.Push((pair, 1));
                            Evaluate(z[pair], y, ref result);
                            break;
                        case RightZ:
                            kind[pair] = Pending;
                            stack.Push((pair, 1));
                            Evaluate(x, z[pair], ref result);
                            break;
                        default:
                            kind[pair] = Pending;
                            stack.Push((pair, 2));
                            Evaluate(x, z[pair], ref result);
                            break;
                    }
                }
                else if (stage == 1)
                {
                    z[pair] = (short)result;
                    kind[pair] = Simple;
                }
                else
                {
                    stack.Push((pair, 1));
                    Evaluate(result, y, ref result);
                }
            }
        }

        void Evaluate(int x, int y, ref int result)
        {
            int pair = (256 * x) + y;
            if (kind[pair] == Absent)
            {
                result = y;
            }
            else
            {
                stack.Push((pair, 0));
            }
        }

        // Sections 91 to 93: the first step for a pair wins.
        void Enter(int x, int step)
        {
            while (step < _nl)
            {
                int at = _ligStart + (4 * step);
                int y = _tfm[at + 1];
                int pair = (256 * x) + y;
                if (kind[pair] == Absent)
                {
                    int op = _tfm[at + 2];
                    kind[pair] = op switch { 1 or 7 => LeftZ, 2 => RightZ, 3 => BothZ, _ => Simple };
                    z[pair] = (short)(op >= KernFlag || op is 5 or 11 ? y : _tfm[at + 3]);
                    pairs.Add(pair);
                }

                step = _tfm[at] >= StopFlag ? _nl : step + 1 + _tfm[at];
            }
        }
    }

    // Section 87: recipes must name characters the font has, used or not.
    private void CheckExtensibleRecipes(FontLoadOptions options)
    {
        for (int i = 0; i < 4 * _ne; i++)
        {
            int at = _extensibleStart + i;
            bool repeated = i % 4 == 3;
            if ((_tfm[at] > 0 || repeated) && !Exists(_tfm[at]))
            {
                Bad(options, at, $"Extensible recipe {i / 4} involves character {_tfm[at]}, which the font does not have.");
                if (!repeated)
                {
                    _tfm[at] = 0;
                }
            }
        }
    }

    // Sections 78 to 86.
    private void CheckCharacters(FontLoadOptions options)
    {
        for (int c = _bc; c <= _ec; c++)
        {
            int info = _charStart + (4 * c);
            if (_tfm[info] == 0)
            {
                continue;
            }

            CheckIndex(options, c, _tfm[info], _nw, "Width");
            CheckIndex(options, c, _tfm[info + 1] >> 4, _nh, "Height");
            CheckIndex(options, c, _tfm[info + 1] & 15, _nd, "Depth");
            CheckIndex(options, c, _tfm[info + 2] >> 2, _ni, "Italic correction");
            int tag = _tfm[info + 2] & 3;
            int remainder = _tfm[info + 3];
            if (tag == ListTag)
            {
                if (!Exists(remainder))
                {
                    Bad(options, info, $"Character {c} links to character {remainder}, which the font does not have.");
                    ResetTag(c);
                    continue;
                }

                // Section 84: the list is checked from its largest code, so a cycle is found there.
                int r = remainder;
                while (r < c && (_tfm[_charStart + (4 * r) + 2] & 3) == ListTag)
                {
                    r = _tfm[_charStart + (4 * r) + 3];
                }

                if (r == c)
                {
                    Bad(options, info, $"A character list cycles; character {c} now ends it.");
                    ResetTag(c);
                }
            }
            else if (tag == ExtensibleTag && remainder >= _ne)
            {
                Bad(options, info, $"Character {c}'s extensible recipe index is too large; it has none.");
                ResetTag(c);
            }
        }
    }

    private void CheckIndex(FontLoadOptions options, int code, int index, int count, string name)
    {
        if (index >= count)
        {
            Bad(options, _charStart + (4 * code), $"{name} index for character {code} is too large; it is read as zero.");
        }
    }
}
