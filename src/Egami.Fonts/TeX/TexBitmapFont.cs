using System.Buffers.Binary;
using System.Text;

using Egami.Fonts.Parsing;
using Egami.Pixels;

namespace Egami.Fonts.TeX;

/// <summary>A TeX bitmap font, a <c>PK</c> or <c>GF</c> file: the characters' pixels at one resolution.</summary>
/// <remarks>
/// <para>
/// Loading checks what Knuth's GFtype and Rokicki's PKtype check, without drawing anything. A file they would stop at throws
/// <see cref="CorruptDataException"/>; a fault they only report gives a <c>Font.BadGf</c> or <c>Font.BadPk</c> warning, or
/// throws with <see cref="FontLoadOptions.Strict"/>. <see cref="TexBitmapGlyph.CreateMask"/> draws one character when it is
/// wanted, so loading a font costs no more memory than its file.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-bitmap-font"/>
/// </example>
public sealed partial class TexBitmapFont
{
    private const int Preamble = 247;
    private const int PkIdentification = 89;
    private const int GfIdentification = 131;
    private const double PointsPerInch = 72.27;

    private readonly byte[] _data;
    private readonly FontLoadOptions _options;
    private readonly Dictionary<int, TexBitmapGlyph> _glyphs = [];
    private readonly List<TexFontSpecial> _specials = [];
    private readonly int _commentLength;

    private TexBitmapFont(byte[] data, FontLoadOptions options)
    {
        _data = data;
        _options = options;
        if (data.Length < 3 || data[0] != Preamble || data[1] is not (PkIdentification or GfIdentification))
        {
            throw Refuse(0, "The data is neither a PK nor a GF file.");
        }

        Format = data[1] == PkIdentification ? TexBitmapFontFormat.Pk : TexBitmapFontFormat.Gf;
        _commentLength = data[2];
        if (data.Length < 3 + _commentLength)
        {
            throw Refuse(data.Length, "The bitmap font ends inside its preamble.");
        }

        if (Format == TexBitmapFontFormat.Pk)
        {
            ReadPk();
        }
        else
        {
            ReadGf();
        }

        CharacterCodes = [.. _glyphs.Keys.Order()];
    }

    /// <summary>Gets the file format.</summary>
    public TexBitmapFontFormat Format { get; }

    /// <summary>Gets the comment the file begins with, usually what made it. The bytes are read as Latin-1.</summary>
    public string Comment => Encoding.Latin1.GetString(_data, 3, _commentLength);

    /// <summary>Gets the check sum, which the font's TFM file should have too.</summary>
    public uint Checksum { get; private set; }

    /// <summary>Gets the design size in TeX points.</summary>
    public TexFixWord DesignSize { get; private set; }

    /// <summary>Gets how many pixels wide one TeX point is.</summary>
    public double HorizontalPixelsPerPoint { get; private set; }

    /// <summary>Gets how many pixels high one TeX point is.</summary>
    public double VerticalPixelsPerPoint { get; private set; }

    /// <summary>Gets the horizontal resolution in pixels per inch.</summary>
    public double HorizontalDpi => HorizontalPixelsPerPoint * PointsPerInch;

    /// <summary>Gets the vertical resolution in pixels per inch.</summary>
    public double VerticalDpi => VerticalPixelsPerPoint * PointsPerInch;

    /// <summary>Gets the codes the font has a character for, in ascending order.</summary>
    public IReadOnlyList<int> CharacterCodes { get; }

    /// <summary>Gets the file's specials, in order.</summary>
    public IReadOnlyList<TexFontSpecial> Specials => _specials;

    /// <summary>Loads a PK or GF file.</summary>
    /// <param name="data">The file. The data is copied.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The font.</returns>
    /// <exception cref="CorruptDataException">
    /// The data is not a PK or GF file, its structure is broken, or it is damaged and <see cref="FontLoadOptions.Strict"/> is set.
    /// </exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-bitmap-font"/>
    /// </example>
    public static TexBitmapFont Load(ReadOnlySpan<byte> data, FontLoadOptions? options = null)
    {
        options ??= FontLoadOptions.Default;
        Typeface.CheckSize(data.Length, options);
        return new TexBitmapFont(data.ToArray(), options);
    }

    /// <summary>Loads a PK or GF file from a stream, reading it to its end.</summary>
    /// <param name="stream">The stream; it is not closed.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The font.</returns>
    /// <exception cref="CorruptDataException">
    /// The data is not a PK or GF file, its structure is broken, or it is damaged and <see cref="FontLoadOptions.Strict"/> is set.
    /// </exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-bitmap-font"/>
    /// </example>
    public static TexBitmapFont Load(Stream stream, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= FontLoadOptions.Default;
        return new TexBitmapFont(Typeface.ReadStream(stream, options), options);
    }

    /// <summary>Gets a character.</summary>
    /// <param name="code">The character code.</param>
    /// <param name="glyph">The character.</param>
    /// <returns><see langword="true"/> when the font has a character for the code.</returns>
    public bool TryGetGlyph(int code, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TexBitmapGlyph? glyph) =>
        _glyphs.TryGetValue(code, out glyph);

    internal Raster<Gray8>? CreateMask(TexBitmapGlyph glyph, EgamiContext? context)
    {
        if (glyph.MaskWidth == 0 || glyph.MaskHeight == 0)
        {
            return null;
        }

        context ??= _options.EffectiveContext;
        SafetyLimits limits = context.Limits;
        if (glyph.MaskWidth > limits.MaxWidth)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxWidth), limits.MaxWidth, glyph.MaskWidth);
        }

        if (glyph.MaskHeight > limits.MaxHeight)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxHeight), limits.MaxHeight, glyph.MaskHeight);
        }

        long pixels = (long)glyph.MaskWidth * glyph.MaskHeight;
        if (pixels > limits.MaxPixels)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), limits.MaxPixels, pixels);
        }

        Raster<Gray8> mask = Raster.Create<Gray8>(glyph.MaskWidth, glyph.MaskHeight, context);
        ReadOnlySpan<byte> raster = _data.AsSpan(glyph.DataStart, glyph.DataLength);
        if (Format == TexBitmapFontFormat.Pk)
        {
            Unpack(raster, glyph.Flag, glyph.MaskWidth, glyph.MaskHeight, mask, glyph.DataStart);
        }
        else
        {
            var painting = new Painting(mask, glyph.Column, glyph.Row);
            Paint(glyph.DataStart, ref painting);
        }

        return mask;
    }

    private static CorruptDataException Refuse(long offset, string message) => FontErrors.Corrupt(offset, message);

    private void Report(long offset, string message) =>
        Typeface.Report(_options, Format == TexBitmapFontFormat.Pk ? "Font.BadPk" : "Font.BadGf", message, offset);

    // A number of one to four bytes, the first the most significant; two's complement only when it has four.
    private int Number(ref int position, int length)
    {
        if (length > _data.Length - position)
        {
            throw Refuse(position, "The bitmap font ends inside a command.");
        }

        int value = 0;
        for (int i = 0; i < length; i++)
        {
            value = (value << 8) | _data[position++];
        }

        return value;
    }

    private int Quad(ref int position) => Number(ref position, 4);

    // A special: a length of one to four bytes, then that many bytes.
    private ReadOnlyMemory<byte> Text(ref int position, int lengthBytes)
    {
        uint length = (uint)Number(ref position, lengthBytes);
        if (length > _data.Length - position)
        {
            throw Refuse(position, "A special does not fit in the file.");
        }

        ReadOnlyMemory<byte> text = _data.AsMemory(position, (int)length);
        position += (int)length;
        return text;
    }

    private void ReadParameters(ref int position)
    {
        DesignSize = new TexFixWord(Quad(ref position));
        Checksum = (uint)Quad(ref position);
        HorizontalPixelsPerPoint = Quad(ref position) / 65536.0;
        VerticalPixelsPerPoint = Quad(ref position) / 65536.0;
    }
}
