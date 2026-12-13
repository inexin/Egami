using System.Text;

using Egami.Fonts.Type1;

namespace Egami.Fonts.TeX;

/// <summary>
/// An encoding vector from a <c>.enc</c> file, as dvips and pdfTeX read it: a name and the glyph names of the codes 0 to 255.
/// Immutable.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-map"/>
/// </example>
public sealed class TexEncoding
{
    private const int MaxName = 255;

    private TexEncoding(string name, string[] glyphs)
    {
        Name = name;
        Glyphs = Array.AsReadOnly(glyphs);
    }

    /// <summary>Gets the PostScript name of the vector, such as "TeXBase1Encoding".</summary>
    public string Name { get; }

    /// <summary>Gets the glyph names by code, 256 of them.</summary>
    public IReadOnlyList<string> Glyphs { get; }

    /// <summary>Reads a <c>.enc</c> file: <c>/Name [ 256 glyph names ] def</c>. Comments are skipped.</summary>
    /// <param name="data">The file.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The vector. A list that does not have 256 names is filled with ".notdef" or cut, with a
    /// <c>Font.BadTexEncoding</c> warning.</returns>
    /// <exception cref="CorruptDataException">
    /// The file does not begin with a name and an array, or has the wrong number of names and
    /// <see cref="FontLoadOptions.Strict"/> is set.
    /// </exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-map"/>
    /// </example>
    public static TexEncoding Load(ReadOnlySpan<byte> data, FontLoadOptions? options = null)
    {
        options ??= FontLoadOptions.Default;
        Typeface.CheckSize(data.Length, options);
        var scanner = new Type1Scanner(data, 0);
        if (scanner.Next() != Type1TokenKind.LiteralName || scanner.Token.Length is 0 or > MaxName)
        {
            throw Parsing.FontErrors.Corrupt(0, "An encoding file begins with the vector's name.");
        }

        string name = Encoding.Latin1.GetString(scanner.Token);
        if (scanner.Next() != Type1TokenKind.Delimiter || scanner.Token is not [(byte)'['])
        {
            throw Parsing.FontErrors.Corrupt(scanner.Position, "An encoding vector is an array.");
        }

        var glyphs = new string[256];
        int count = 0;
        while (scanner.Next() == Type1TokenKind.LiteralName)
        {
            if (count < 256)
            {
                glyphs[count] = scanner.Token.Length is > 0 and <= MaxName ? Encoding.Latin1.GetString(scanner.Token) : ".notdef";
            }

            count++;
        }

        bool closed = scanner.Kind == Type1TokenKind.Delimiter && scanner.Token is [(byte)']'];
        if (count != 256 || !closed)
        {
            Typeface.Report(
                options, "Font.BadTexEncoding",
                closed ? $"The encoding vector has {count} names, not 256." : "The encoding vector's array does not end.", scanner.Position);
            for (int i = Math.Min(count, 256); i < 256; i++)
            {
                glyphs[i] = ".notdef";
            }
        }

        return new TexEncoding(name, glyphs);
    }

    /// <summary>Reads a <c>.enc</c> file from a stream, to its end.</summary>
    /// <param name="stream">The stream; it is read but not closed.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The vector.</returns>
    /// <exception cref="CorruptDataException">The data is not an encoding file.</exception>
    /// <exception cref="LimitExceededException">The data is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-map"/>
    /// </example>
    public static TexEncoding Load(Stream stream, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= FontLoadOptions.Default;
        return Load(Typeface.ReadStream(stream, options), options);
    }
}
