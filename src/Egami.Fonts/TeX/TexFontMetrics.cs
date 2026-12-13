using System.Buffers.Binary;
using System.Text;

namespace Egami.Fonts.TeX;

/// <summary>The metrics of a TeX font, read from a TFM file: sizes, ligatures, kerns and parameters. Immutable.</summary>
/// <remarks>
/// <para>
/// A TFM file holds no glyph shapes: it is what TeX needs to set type. Characters are bytes, 0 to 255. Sizes are
/// <see cref="TexFixWord"/> numbers in units of the design size.
/// </para>
/// <para>
/// Loading checks what Knuth's TFtoPL checks and repairs what it repairs, each with a <c>Font.BadTfm</c> Warning diagnostic;
/// <see cref="FontLoadOptions.Strict"/> throws <see cref="CorruptDataException"/> instead. A file whose sizes do not add up, or
/// whose ligatures never end, is refused either way.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-metrics"/>
/// </example>
public sealed partial class TexFontMetrics
{
    private const int CheckSumAt = 24;
    private const int DesignSizeAt = 28;
    private const int SchemeAt = 32;
    private const int FamilyAt = 72;
    private const int FaceAt = 95;

    /// <summary>Gets the check sum, which a DVI file repeats to tell which version of the font it was set with.</summary>
    public uint Checksum => Word(CheckSumAt);

    // The check sum and design size as the file holds them, which a VF file repeats.
    internal ReadOnlySpan<byte> HeaderStart => _tfm.AsSpan(CheckSumAt, 8);

    /// <summary>Gets the design size in TeX points (72.27 to the inch).</summary>
    public TexFixWord DesignSize { get; private set; }

    /// <summary>Gets the character coding scheme, such as <c>TeX text</c>, or <see langword="null"/> when the header has none.</summary>
    public string? CodingScheme => _lh >= 12 ? Bcpl(SchemeAt) : null;

    /// <summary>Gets the font family, such as <c>CMR</c>, or <see langword="null"/> when the header has none.</summary>
    public string? FamilyName => _lh >= 17 ? Bcpl(FamilyAt) : null;

    /// <summary>Gets the face byte (weight, slope and expansion, below 18), or <see langword="null"/> when the header has none.</summary>
    public byte? Face => _lh >= 18 ? _tfm[FaceAt] : null;

    /// <summary>Gets whether the header says that no ligature leads from 7-bit codes to 8-bit ones.</summary>
    public bool SevenBitSafe => _lh >= 18 && _tfm[FaceAt - 3] > 127;

    /// <summary>Gets the kind of font the coding scheme names.</summary>
    public TexFontType FontType { get; private set; }

    /// <summary>Gets the first character code of the file's range; above <see cref="LastCode"/> when the font has no characters.</summary>
    public int FirstCode => _bc;

    /// <summary>Gets the last character code of the file's range.</summary>
    public int LastCode => _ec;

    /// <summary>Gets the font's right boundary character, or <see langword="null"/>.</summary>
    public byte? BoundaryCharacter => _boundaryChar < NonChar ? (byte)_boundaryChar : null;

    /// <summary>Gets the number of parameters in the file.</summary>
    public int ParameterCount => _np;

    /// <summary>Gets parameter 1, how far right a point one unit up leans; a plain number, not scaled by the design size.</summary>
    public TexFixWord Slant => GetParameter(1);

    /// <summary>Gets parameter 2, the space between words.</summary>
    public TexFixWord Space => GetParameter(2);

    /// <summary>Gets parameter 3, how far the space between words stretches.</summary>
    public TexFixWord SpaceStretch => GetParameter(3);

    /// <summary>Gets parameter 4, how far the space between words shrinks.</summary>
    public TexFixWord SpaceShrink => GetParameter(4);

    /// <summary>Gets parameter 5, the x-height.</summary>
    public TexFixWord XHeight => GetParameter(5);

    /// <summary>Gets parameter 6, the width of an em.</summary>
    public TexFixWord Quad => GetParameter(6);

    /// <summary>Gets parameter 7, the extra space after a sentence.</summary>
    public TexFixWord ExtraSpace => GetParameter(7);

    /// <summary>Gets parameters 8 to 22 of a math symbol font, or <see langword="null"/> for any other font.</summary>
    public TexMathSymbolParameters? MathSymbols => FontType != TexFontType.MathSymbols ? null : new(
        GetParameter(8),
        GetParameter(9),
        GetParameter(10),
        GetParameter(11),
        GetParameter(12),
        GetParameter(13),
        GetParameter(14),
        GetParameter(15),
        GetParameter(16),
        GetParameter(17),
        GetParameter(18),
        GetParameter(19),
        GetParameter(20),
        GetParameter(21),
        GetParameter(22));

    /// <summary>Gets parameters 8 to 13 of a math extension font, or <see langword="null"/> for any other font.</summary>
    public TexMathExtensionParameters? MathExtension => FontType != TexFontType.MathExtension ? null : new(
        GetParameter(8),
        GetParameter(9),
        GetParameter(10),
        GetParameter(11),
        GetParameter(12),
        GetParameter(13));

    /// <summary>Gets a parameter by its TeX number (<c>\fontdimen</c>).</summary>
    /// <param name="number">The number, from 1.</param>
    /// <returns>The parameter, or zero when the file has fewer.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="number"/> is less than 1.</exception>
    public TexFixWord GetParameter(int number)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
        return number <= _np ? new((int)Word(_paramStart + (4 * (number - 1)))) : default;
    }

    /// <summary>Converts a size in units of the design size to TeX points at the design size.</summary>
    /// <param name="value">A width, height, kern or other size of this font; not the slant.</param>
    /// <returns>The size in TeX points.</returns>
    public double ToPoints(TexFixWord value) => value.Value * DesignSize.Value;

    /// <summary>Tells whether the font has a character.</summary>
    /// <param name="code">The character code.</param>
    /// <returns>Whether it has.</returns>
    public bool HasCharacter(byte code) => Exists(code);

    /// <summary>Gets one character's metrics.</summary>
    /// <param name="code">The character code.</param>
    /// <param name="metrics">The metrics, or the default when the font has no such character.</param>
    /// <returns>Whether the font has the character.</returns>
    public bool TryGetCharacter(byte code, out TexCharacterMetrics metrics)
    {
        if (!Exists(code))
        {
            metrics = default;
            return false;
        }

        int info = _charStart + (4 * code);
        int tag = _tfm[info + 2] & 3;
        int remainder = _tfm[info + 3];
        byte? larger = tag == ListTag ? (byte)remainder : null;
        TexExtensibleRecipe? extensible = null;
        if (tag == ExtensibleTag)
        {
            int at = _extensibleStart + (4 * remainder);
            extensible = new(Piece(_tfm[at]), Piece(_tfm[at + 1]), Piece(_tfm[at + 2]), Exists(_tfm[at + 3]) ? _tfm[at + 3] : code);
        }

        metrics = new(
            code,
            Dimension(_widthStart, _tfm[info], _nw),
            Dimension(_heightStart, _tfm[info + 1] >> 4, _nh),
            Dimension(_depthStart, _tfm[info + 1] & 15, _nd),
            Dimension(_italicStart, _tfm[info + 2] >> 2, _ni),
            larger,
            extensible);
        return true;

        static byte? Piece(byte piece) => piece == 0 ? null : piece;
    }

    private bool Exists(int code) => code >= _bc && code <= _ec && _tfm[_charStart + (4 * code)] != 0;

    // Index 0 means zero, and an index past its table is left out, as TFtoPL leaves it out.
    private TexFixWord Dimension(int table, int index, int count) =>
        index > 0 && index < count ? new((int)Word(table + (4 * index))) : default;

    private uint Word(int at) => BinaryPrimitives.ReadUInt32BigEndian(_tfm.AsSpan(at));

    private string Bcpl(int at) => Encoding.ASCII.GetString(_tfm, at + 1, _tfm[at]);
}
