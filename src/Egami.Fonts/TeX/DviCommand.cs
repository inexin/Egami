using System.Buffers.Binary;

namespace Egami.Fonts.TeX;

/// <summary>What a DVI command does. The commands that differ only in the size of an operand share a kind.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="dvi-commands"/>
/// </example>
public enum DviCommandKind
{
    /// <summary>An opcode DVI does not define (250 to 255). Its operands, if it has any, are not known.</summary>
    Undefined,

    /// <summary><c>set_char</c> and <c>set1</c> to <c>set4</c>: typeset a character and move right by its width.</summary>
    SetCharacter,

    /// <summary><c>put1</c> to <c>put4</c>: typeset a character without moving.</summary>
    PutCharacter,

    /// <summary><c>set_rule</c>: typeset a black rectangle and move right by its width.</summary>
    SetRule,

    /// <summary><c>put_rule</c>: typeset a black rectangle without moving.</summary>
    PutRule,

    /// <summary><c>nop</c>: nothing.</summary>
    Nop,

    /// <summary><c>bop</c>: the beginning of a page.</summary>
    BeginPage,

    /// <summary><c>eop</c>: the end of a page.</summary>
    EndPage,

    /// <summary><c>push</c>: save the position and the spacings.</summary>
    Push,

    /// <summary><c>pop</c>: restore them.</summary>
    Pop,

    /// <summary><c>right1</c> to <c>right4</c>: move right.</summary>
    Right,

    /// <summary><c>w0</c> to <c>w4</c>: move right by the spacing w, which all but <c>w0</c> set first.</summary>
    MoveW,

    /// <summary><c>x0</c> to <c>x4</c>: move right by the spacing x, which all but <c>x0</c> set first.</summary>
    MoveX,

    /// <summary><c>down1</c> to <c>down4</c>: move down.</summary>
    Down,

    /// <summary><c>y0</c> to <c>y4</c>: move down by the spacing y, which all but <c>y0</c> set first.</summary>
    MoveY,

    /// <summary><c>z0</c> to <c>z4</c>: move down by the spacing z, which all but <c>z0</c> set first.</summary>
    MoveZ,

    /// <summary><c>fnt_num</c> and <c>fnt1</c> to <c>fnt4</c>: choose the current font.</summary>
    SelectFont,

    /// <summary><c>xxx1</c> to <c>xxx4</c>: a <c>\special</c>.</summary>
    Special,

    /// <summary><c>fnt_def1</c> to <c>fnt_def4</c>: define a font.</summary>
    FontDefinition,

    /// <summary><c>pre</c>: the preamble.</summary>
    Preamble,

    /// <summary><c>post</c>: the beginning of the postamble.</summary>
    Postamble,

    /// <summary><c>post_post</c> and the bytes of value 223 after it: the end of the file.</summary>
    PostPostamble,
}

/// <summary>One command of a DVI file, as <see cref="DviCommandReader"/> read it, over the file's own bytes.</summary>
/// <remarks>
/// A property that does not apply to the command's <see cref="Kind"/> is zero or empty. Distances are in the file's units,
/// which the preamble's <see cref="Numerator"/>, <see cref="Denominator"/> and <see cref="Magnification"/> give.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="dvi-commands"/>
/// </example>
public readonly ref struct DviCommand
{
    // The bytes after the opcode: the fixed operands, then the string or the trailing bytes where the command has one.
    private readonly ReadOnlySpan<byte> _operands;

    internal DviCommand(DviCommandKind kind, int opcode, int offset, ReadOnlySpan<byte> operands)
    {
        Kind = kind;
        Opcode = (byte)opcode;
        Offset = offset;
        _operands = operands;
    }

    /// <summary>Gets what the command does.</summary>
    public DviCommandKind Kind { get; }

    /// <summary>Gets the opcode byte.</summary>
    public byte Opcode { get; }

    /// <summary>Gets where the command starts, counted from the start of the data.</summary>
    public int Offset { get; }

    /// <summary>Gets how many bytes the command takes, its opcode included.</summary>
    public int Length => 1 + _operands.Length;

    /// <summary>
    /// Gets the character code of a character command, the font number of a font command or definition, or the distance of
    /// a movement, zero when it has none.
    /// </summary>
    public int Value => Kind switch
    {
        DviCommandKind.SetCharacter when Opcode < DviCommandReader.Set1 => Opcode,
        DviCommandKind.SelectFont when Opcode < DviCommandReader.Fnt1 => Opcode - DviCommandReader.FntNum0,
        DviCommandKind.SetCharacter or DviCommandKind.PutCharacter or DviCommandKind.SelectFont or DviCommandKind.Right
            or DviCommandKind.MoveW or DviCommandKind.MoveX or DviCommandKind.Down or DviCommandKind.MoveY
            or DviCommandKind.MoveZ => Number(0, _operands.Length),
        DviCommandKind.FontDefinition => Number(0, FontNumberLength),
        _ => 0,
    };

    /// <summary>Gets whether a movement command carries a distance: all do but <c>w0</c>, <c>x0</c>, <c>y0</c> and <c>z0</c>.</summary>
    public bool HasDistance => Kind is >= DviCommandKind.Right and <= DviCommandKind.MoveZ && _operands.Length > 0;

    /// <summary>Gets a rule's height. A rule is only drawn when both this and <see cref="Width"/> are positive.</summary>
    public int Height => Kind is DviCommandKind.SetRule or DviCommandKind.PutRule ? Signed(0) : 0;

    /// <summary>Gets a rule's width. <c>set_rule</c> moves right by it even when it is negative.</summary>
    public int Width => Kind is DviCommandKind.SetRule or DviCommandKind.PutRule ? Signed(4) : 0;

    /// <summary>
    /// Gets the file position a command points to: the previous <c>bop</c> (-1 on the first page), the last <c>bop</c> for
    /// <c>post</c>, or <c>post</c> for <c>post_post</c>.
    /// </summary>
    public int Target => Kind switch
    {
        DviCommandKind.BeginPage => Signed(40),
        DviCommandKind.Postamble or DviCommandKind.PostPostamble => Signed(0),
        _ => 0,
    };

    /// <summary>Gets the format identification byte of the preamble or of <c>post_post</c>: 2 in the files TeX writes.</summary>
    public int Identification => Kind switch
    {
        DviCommandKind.Preamble => _operands[0],
        DviCommandKind.PostPostamble => _operands[4],
        _ => 0,
    };

    /// <summary>Gets the numerator of the unit of length, in 10^-7 metres, in the preamble and the postamble.</summary>
    public int Numerator => Kind switch
    {
        DviCommandKind.Preamble => Signed(1),
        DviCommandKind.Postamble => Signed(4),
        _ => 0,
    };

    /// <summary>Gets the denominator of the unit of length.</summary>
    public int Denominator => Kind switch
    {
        DviCommandKind.Preamble => Signed(5),
        DviCommandKind.Postamble => Signed(8),
        _ => 0,
    };

    /// <summary>Gets the magnification, 1000 for none.</summary>
    public int Magnification => Kind switch
    {
        DviCommandKind.Preamble => Signed(9),
        DviCommandKind.Postamble => Signed(12),
        _ => 0,
    };

    /// <summary>Gets the postamble's height plus depth of the tallest page.</summary>
    public int MaxPageHeight => Kind == DviCommandKind.Postamble ? Signed(16) : 0;

    /// <summary>Gets the postamble's width of the widest page.</summary>
    public int MaxPageWidth => Kind == DviCommandKind.Postamble ? Signed(20) : 0;

    /// <summary>Gets the postamble's deepest nesting of <c>push</c>.</summary>
    public int MaxStackDepth => Kind == DviCommandKind.Postamble ? Number(24, 2) : 0;

    /// <summary>Gets the postamble's number of pages.</summary>
    public int PageCount => Kind == DviCommandKind.Postamble ? Number(26, 2) : 0;

    /// <summary>Gets the check sum of a font definition, which the font's TFM file should have.</summary>
    public uint Checksum => Kind == DviCommandKind.FontDefinition ? (uint)Signed(FontNumberLength) : 0;

    /// <summary>Gets the size a font definition asks the font at.</summary>
    public int Scale => Kind == DviCommandKind.FontDefinition ? Signed(FontNumberLength + 4) : 0;

    /// <summary>Gets the design size of a font definition.</summary>
    public int DesignSize => Kind == DviCommandKind.FontDefinition ? Signed(FontNumberLength + 8) : 0;

    /// <summary>Gets how many bytes at the start of a font definition's <see cref="Data"/> are its directory.</summary>
    public int AreaLength => Kind == DviCommandKind.FontDefinition ? _operands[FontNumberLength + 12] : 0;

    /// <summary>
    /// Gets the command's bytes of free length: a special's text, a font definition's directory and name, the preamble's
    /// comment, or the bytes of value 223 after <c>post_post</c>.
    /// </summary>
    public ReadOnlySpan<byte> Data => Kind switch
    {
        DviCommandKind.Special => _operands[(Opcode - DviCommandReader.Xxx1 + 1)..],
        DviCommandKind.FontDefinition => _operands[(FontNumberLength + 14)..],
        DviCommandKind.Preamble => _operands[14..],
        DviCommandKind.PostPostamble => _operands[5..],
        _ => default,
    };

    private int FontNumberLength => Opcode - DviCommandReader.FntDef1 + 1;

    /// <summary>Gets one of the ten numbers TeX writes with <c>bop</c>, <c>\count0</c> to <c>\count9</c>.</summary>
    /// <param name="index">Which number, from 0 to 9.</param>
    /// <returns>The number; zero when the command is not <c>bop</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not from 0 to 9.</exception>
    public int GetCount(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, 9);
        return Kind == DviCommandKind.BeginPage ? Signed(4 * index) : 0;
    }

    private int Signed(int at) => BinaryPrimitives.ReadInt32BigEndian(_operands[at..]);

    // tex.web, section 585: a number of one to three bytes is unsigned unless it is a distance; four bytes are always signed.
    private int Number(int at, int length)
    {
        if (length == 0)
        {
            return 0;
        }

        bool distance = Kind is >= DviCommandKind.Right and <= DviCommandKind.MoveZ;
        int value = distance ? (sbyte)_operands[at] : _operands[at];
        for (int i = 1; i < length; i++)
        {
            value = (value << 8) | _operands[at + i];
        }

        return value;
    }
}
