using System.Buffers;
using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Text;

using Egami.Fonts.Parsing;
using Egami.Fonts.Type1;

namespace Egami.Fonts;

/// <summary>A glyph's left side bearing and advance width from its <c>hsbw</c> or <c>sbw</c> command, in charstring units.</summary>
/// <param name="SideBearing">The left side bearing.</param>
/// <param name="Width">The horizontal advance.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="type1"/>
/// </example>
public readonly record struct Type1GlyphMetrics(double SideBearing, double Width);

/// <summary>A glyph's charstring as a PostScript interpreter holds it: decrypted, without the leading bytes <c>lenIV</c> counts.</summary>
/// <param name="Name">The glyph's name.</param>
/// <param name="Data">The charstring.</param>
/// <param name="Subroutines">The subroutines it calls, by index, decrypted too; an empty entry is one the font does not have.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="type1-charstrings"/>
/// </example>
public readonly record struct Type1CharString(string Name, ReadOnlyMemory<byte> Data, IReadOnlyList<ReadOnlyMemory<byte>> Subroutines);

/// <summary>
/// A Type 1 font program (Adobe Type 1 Font Format), as a PFB or PFA file holds it, converted to a bare CFF font that a
/// <see cref="Typeface"/> draws. Immutable and safe to share across threads.
/// </summary>
/// <remarks>
/// <para>
/// Loading decrypts the program, runs every charstring with its subroutines, flex, hint replacement and accented characters
/// (<c>seac</c>) into an outline, and writes the outlines as Type 2 charstrings. Hints are dropped. Nothing of the program is
/// run as PostScript.
/// </para>
/// <para>
/// A damaged glyph keeps what it drew before the fault, with a <c>Font.BadType1</c> diagnostic (an exception with
/// <see cref="FontLoadOptions.Strict"/>). The work a hostile font can ask for is capped: see <see cref="IsTruncated"/>.
/// </para>
/// <para><see cref="FontLoader"/> and <see cref="Typeface"/> load PFB and PFA files directly.</para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="type1"/>
/// </example>
public sealed class Type1Font
{
    /// <summary>The charstring operators and numbers one font may run.</summary>
    private const long DefaultOperations = 32_000_000;

    private const int MaxGlyphs = 65535;
    private const int MaxSubrs = 65535;
    private const int MaxReported = 16;

    private const ushort EexecKey = 55665;
    private const ushort CharStringKey = 4330;

    private static readonly SearchValues<byte> s_hexDigits = SearchValues.Create("0123456789abcdefABCDEF"u8);

    private readonly Dictionary<string, Type1GlyphMetrics> _metrics = new(StringComparer.Ordinal);
    private byte[][] _charStrings = [];

    private Type1Font()
    {
    }

    /// <summary>Gets the font's name (<c>/FontName</c>), such as "CMR10".</summary>
    public string FontName { get; private set; } = "Type1";

    /// <summary>Gets <c>/FullName</c> of the font's FontInfo, or <see langword="null"/>.</summary>
    public string? FullName { get; private set; }

    /// <summary>Gets <c>/FamilyName</c> of the font's FontInfo, or <see langword="null"/>.</summary>
    public string? FamilyName { get; private set; }

    /// <summary>Gets <c>/Weight</c> of the font's FontInfo, such as "Medium" or "Bold", or <see langword="null"/>.</summary>
    public string? Weight { get; private set; }

    /// <summary>Gets <c>/ItalicAngle</c>, in degrees counterclockwise from the vertical.</summary>
    public double ItalicAngle { get; private set; }

    /// <summary>Gets <c>/isFixedPitch</c>.</summary>
    public bool IsFixedPitch { get; private set; }

    /// <summary>Gets the six numbers of <c>/FontMatrix</c>, from charstring units to text space; [0.001 0 0 0.001 0 0] is usual.</summary>
    public IReadOnlyList<double> FontMatrix { get; private set; } = Array.AsReadOnly([0.001, 0, 0, 0.001, 0, 0]);

    /// <summary>Gets <c>/FontBBox</c>: the lower left and upper right corners, in charstring units.</summary>
    public IReadOnlyList<double> FontBox { get; private set; } = Array.AsReadOnly(new double[4]);

    /// <summary>Gets the glyph names of the font's encoding by code, 256 of them, ".notdef" for codes it leaves unused.</summary>
    public IReadOnlyList<string> Encoding { get; private set; } = CffStandardStrings.StandardEncoding;

    /// <summary>Gets whether the program's encoding is StandardEncoding.</summary>
    public bool UsesStandardEncoding { get; private set; } = true;

    /// <summary>Gets the glyph names in the order of the converted font's glyphs; glyph 0 is ".notdef".</summary>
    public IReadOnlyList<string> GlyphNames { get; private set; } = [];

    /// <summary>Gets the bare CFF font (Adobe Technical Note #5176) the program became.</summary>
    public ReadOnlyMemory<byte> Cff { get; private set; }

    /// <summary>Gets the charstring operators and numbers run to convert the font, subroutines and accent parts included.</summary>
    public long Operations { get; private set; }

    /// <summary>Gets whether the limit on work ran out before every glyph was converted; the rest of the glyphs are empty.</summary>
    public bool IsTruncated { get; private set; }

    /// <summary>Gets a glyph's side bearing and advance, in charstring units.</summary>
    /// <param name="glyphName">The glyph's name.</param>
    /// <param name="metrics">The numbers.</param>
    /// <returns>Whether the font has the glyph.</returns>
    public bool TryGetMetrics(string glyphName, out Type1GlyphMetrics metrics) => _metrics.TryGetValue(glyphName, out metrics);

    /// <summary>Gets a glyph converted to a Type 2 charstring (Adobe Technical Note #5177), its width first.</summary>
    /// <param name="glyph">The glyph, an index into <see cref="GlyphNames"/>.</param>
    /// <returns>The charstring.</returns>
    public ReadOnlyMemory<byte> GetType2CharString(int glyph) => _charStrings[glyph];

    /// <summary>Makes a typeface of the converted font; the same as <see cref="Typeface.FromMemory"/> gives for the file.</summary>
    /// <returns>A new typeface. It has no character map: reach glyphs by name, or by code through
    /// <see cref="Typeface.BuiltInEncoding"/>.</returns>
    public Typeface CreateTypeface() => CreateTypeface(FontLoadOptions.Default);

    internal Typeface CreateTypeface(FontLoadOptions options) => Typeface.FromType1(this, options);

    /// <summary>Loads a PFB or PFA file.</summary>
    /// <param name="data">The file.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The font.</returns>
    /// <exception cref="CorruptDataException">
    /// The program has no encrypted section or no charstrings, or is damaged and <see cref="FontLoadOptions.Strict"/> is set.
    /// </exception>
    /// <exception cref="UnsupportedFormatException">The program is a PostScript font of another type.</exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="type1"/>
    /// </example>
    public static Type1Font Load(ReadOnlySpan<byte> data, FontLoadOptions? options = null)
    {
        options ??= FontLoadOptions.Default;
        Typeface.CheckSize(data.Length, options);
        byte[] program = JoinPfbSegments(data);
        var font = new Type1Font();
        int cipher = font.ReadClearText(program, options);
        if (cipher < 0)
        {
            throw FontErrors.Corrupt(0, "The Type 1 program has no eexec section.");
        }

        var glyphs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var subrs = new List<ReadOnlyMemory<byte>>();
        ReadPrivate(DecryptEexec(program.AsSpan(cipher)), glyphs, subrs, options);
        if (glyphs.Count == 0)
        {
            throw FontErrors.Corrupt(cipher, "The Type 1 program has no charstrings.");
        }

        var list = new List<Type1CharString>(glyphs.Count);
        foreach ((string name, byte[] charString) in glyphs)
        {
            list.Add(new Type1CharString(name, charString, subrs));
        }

        font.Convert(list, DefaultOperations, options);
        return font;
    }

    /// <summary>Loads a PFB or PFA file from a stream, reading it to the end.</summary>
    /// <param name="stream">The stream; it is read but not closed.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The font.</returns>
    /// <exception cref="CorruptDataException">The data is not a readable Type 1 program.</exception>
    /// <exception cref="UnsupportedFormatException">The program is a PostScript font of another type.</exception>
    /// <exception cref="LimitExceededException">The data is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="type1"/>
    /// </example>
    public static Type1Font Load(Stream stream, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= FontLoadOptions.Default;
        return Load(Typeface.ReadStream(stream, options), options);
    }

    /// <summary>
    /// Converts charstrings a PostScript interpreter already holds, each with the subroutines it calls, so a font whose glyphs
    /// use different Private dictionaries converts too. The font keeps the usual 1000-unit matrix.
    /// </summary>
    /// <param name="fontName">The font's name.</param>
    /// <param name="fontBox">The four numbers of the font's FontBBox; anything else is taken as zeros.</param>
    /// <param name="glyphs">The glyphs; the first of two with one name is kept. ".notdef" is added, empty, when missing.</param>
    /// <param name="maxOperations">The most charstring operators and numbers to run; see <see cref="IsTruncated"/>.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The font.</returns>
    /// <exception cref="CorruptDataException">A charstring is damaged and <see cref="FontLoadOptions.Strict"/> is set.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="type1-charstrings"/>
    /// </example>
    public static Type1Font FromCharStrings(
        string fontName, IReadOnlyList<double> fontBox, IEnumerable<Type1CharString> glyphs, long maxOperations = DefaultOperations,
        FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(fontName);
        ArgumentNullException.ThrowIfNull(fontBox);
        ArgumentNullException.ThrowIfNull(glyphs);
        ArgumentOutOfRangeException.ThrowIfNegative(maxOperations);
        options ??= FontLoadOptions.Default;
        var font = new Type1Font();
        font.FontName = fontName.Length > 0 ? fontName : "Type1";
        if (fontBox.Count == 4 && fontBox.All(double.IsFinite))
        {
            font.FontBox = Array.AsReadOnly(fontBox.ToArray());
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<Type1CharString>();
        foreach (Type1CharString glyph in glyphs)
        {
            ArgumentNullException.ThrowIfNull(glyph.Name, nameof(glyphs));
            ArgumentNullException.ThrowIfNull(glyph.Subroutines, nameof(glyphs));
            if (list.Count < MaxGlyphs && names.Add(glyph.Name))
            {
                list.Add(glyph);
            }
        }

        font.Convert(list, maxOperations, options);
        return font;
    }

    /// <summary>
    /// Joins the segments of a PFB file (a 0x80 byte, a type and a length before each) into the program a PFA file holds in
    /// text; other data is returned as a copy.
    /// </summary>
    /// <param name="data">The file.</param>
    /// <returns>The program.</returns>
    public static byte[] JoinPfbSegments(ReadOnlySpan<byte> data)
    {
        if (data.Length < 6 || data[0] != 0x80)
        {
            return data.ToArray();
        }

        var joined = new ArrayBufferWriter<byte>(data.Length);
        int at = 0;
        while (at + 6 <= data.Length && data[at] == 0x80 && data[at + 1] is 1 or 2)
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(data[(at + 2)..]);
            at += 6;

            // A segment cut short gives what there is.
            if (length < 0 || length > data.Length - at)
            {
                length = data.Length - at;
            }

            joined.Write(data.Slice(at, length));
            at += length;
        }

        return joined.WrittenSpan.ToArray();
    }

    // Section 7.2: binary ciphertext has a byte that is no hexadecimal digit among its first four.
    private static byte[] DecryptEexec(ReadOnlySpan<byte> cipher)
    {
        if (cipher.Length >= 4 && !cipher[..4].ContainsAnyExcept(s_hexDigits))
        {
            // An odd digit at the end has its place too; it is not given back.
            var bytes = new byte[(cipher.Length + 1) / 2];
            int digits = 0;
            foreach (byte c in cipher)
            {
                int digit = c switch
                {
                    >= (byte)'0' and <= (byte)'9' => c - '0',
                    >= (byte)'a' and <= (byte)'f' => c - 'a' + 10,
                    >= (byte)'A' and <= (byte)'F' => c - 'A' + 10,
                    _ => -1,
                };
                if (digit >= 0)
                {
                    bytes[digits / 2] = (byte)((bytes[digits / 2] << 4) | digit);
                    digits++;
                }
            }

            return Decrypt(bytes.AsSpan(0, digits / 2), EexecKey, 4);
        }

        return Decrypt(cipher, EexecKey, 4);
    }

    // Section 7.1. A negative skip (lenIV -1) means the bytes are not encrypted.
    private static byte[] Decrypt(ReadOnlySpan<byte> cipher, ushort key, int skip)
    {
        if (skip < 0)
        {
            return cipher.ToArray();
        }

        if (skip >= cipher.Length)
        {
            return [];
        }

        var plain = new byte[cipher.Length - skip];
        uint r = key;
        for (int i = 0; i < cipher.Length; i++)
        {
            byte c = cipher[i];
            if (i >= skip)
            {
                plain[i - skip] = (byte)(c ^ (r >> 8));
            }

            r = (((c + r) * 52845) + 22719) & 0xFFFF;
        }

        return plain;
    }

    private static string Latin1(ReadOnlySpan<byte> bytes) => System.Text.Encoding.Latin1.GetString(bytes);

    // Sections 2.2 and 2.3: the font dictionary's entries, found by their keys. Returns where the ciphertext starts, or -1.
    private int ReadClearText(ReadOnlySpan<byte> program, FontLoadOptions options)
    {
        var scanner = new Type1Scanner(program, 0);

        // Where a scan for an /Encoding that named nothing ended: a key before that would find nothing either.
        int encodingScanned = 0;
        while (scanner.Next() != Type1TokenKind.End)
        {
            if (scanner.Is("eexec"u8))
            {
                // Section 7.2: the ciphertext does not begin with a blank, tab, return or line feed; a zero byte may be its first.
                int start = scanner.Position;
                while (start < program.Length && program[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                {
                    start++;
                }

                return start;
            }

            if (scanner.Kind != Type1TokenKind.LiteralName)
            {
                continue;
            }

            ReadOnlySpan<byte> key = scanner.Token;
            int after = scanner.Position;
            bool read = true;
            if (key.SequenceEqual("FontName"u8))
            {
                read = scanner.Next() is Type1TokenKind.LiteralName or Type1TokenKind.String && scanner.Token.Length is > 0 and < 256;
                if (read)
                {
                    FontName = Latin1(scanner.Token);
                }
            }
            else if (key.SequenceEqual("FullName"u8))
            {
                FullName = ReadString(ref scanner);
            }
            else if (key.SequenceEqual("FamilyName"u8))
            {
                FamilyName = ReadString(ref scanner);
            }
            else if (key.SequenceEqual("Weight"u8))
            {
                Weight = ReadString(ref scanner);
            }
            else if (key.SequenceEqual("ItalicAngle"u8))
            {
                read = scanner.Next() == Type1TokenKind.Number;
                if (read && Math.Abs(scanner.Number) < 90)
                {
                    ItalicAngle = scanner.Number;
                }
            }
            else if (key.SequenceEqual("isFixedPitch"u8))
            {
                scanner.Next();
                IsFixedPitch = scanner.Is("true"u8);
            }
            else if (key.SequenceEqual("FontType"u8))
            {
                if (scanner.Next() == Type1TokenKind.Number && scanner.Number != 1)
                {
                    throw new UnsupportedFormatException($"A PostScript font of type {scanner.Number} is not a Type 1 font.");
                }
            }
            else if (key.SequenceEqual("FontMatrix"u8))
            {
                double[]? matrix = ReadNumbers(ref scanner, 6);
                if (matrix is not null && ((matrix[0] * matrix[3]) - (matrix[1] * matrix[2])) != 0 && matrix.All(v => Math.Abs(v) < 1e9))
                {
                    FontMatrix = Array.AsReadOnly(matrix);
                }
                else
                {
                    Typeface.Report(options, "Font.BadType1", "The FontMatrix is not six usable numbers; the 1000-unit matrix is taken.", after);
                }
            }
            else if (key.SequenceEqual("FontBBox"u8))
            {
                if (ReadNumbers(ref scanner, 4) is { } box && box.All(v => Math.Abs(v) < 1e9))
                {
                    FontBox = Array.AsReadOnly(box);
                }
            }
            else if (key.SequenceEqual("Encoding"u8) && after > encodingScanned)
            {
                encodingScanned = ReadEncoding(ref scanner, options);
            }

            // What a key does not take is read again: it may be the next key.
            if (!read)
            {
                scanner.Position = after;
            }
        }

        return -1;
    }

    private static string? ReadString(ref Type1Scanner scanner)
    {
        int at = scanner.Position;
        if (scanner.Next() == Type1TokenKind.String && scanner.Token.Length < 1024)
        {
            return Latin1(scanner.Token);
        }

        scanner.Position = at;
        return null;
    }

    // An array or a procedure of so many numbers.
    private static double[]? ReadNumbers(ref Type1Scanner scanner, int count)
    {
        int at = scanner.Position;
        if (scanner.Next() != Type1TokenKind.Delimiter || scanner.Token is not [(byte)'[' or (byte)'{'])
        {
            scanner.Position = at;
            return null;
        }

        var numbers = new double[count];
        int found = 0;
        while (scanner.Next() == Type1TokenKind.Number)
        {
            if (found == count)
            {
                return null;
            }

            numbers[found++] = scanner.Number;
        }

        return found == count ? numbers : null;
    }

    // Section 2.3: StandardEncoding, or an array filled with "dup code /name put".
    // Returns where a scan that named no character ended, the scanner back after the key; else 0.
    private int ReadEncoding(ref Type1Scanner scanner, FontLoadOptions options)
    {
        int at = scanner.Position;
        scanner.Next();
        if (scanner.Is("StandardEncoding"u8))
        {
            return 0;
        }

        var names = new string[256];
        Array.Fill(names, ".notdef");
        bool any = false;
        int depth = 0;
        while (scanner.Kind != Type1TokenKind.End && !scanner.Is("eexec"u8))
        {
            if (scanner.Kind == Type1TokenKind.Delimiter && scanner.Token is [(byte)'{'])
            {
                depth++;
            }
            else if (scanner.Kind == Type1TokenKind.Delimiter && scanner.Token is [(byte)'}'])
            {
                depth--;
            }
            else if (depth <= 0 && (scanner.Is("def"u8) || scanner.Is("readonly"u8)))
            {
                break;
            }
            else if (scanner.Is("dup"u8))
            {
                int after = scanner.Position;
                if (scanner.NextInteger(out int code) && scanner.Next() == Type1TokenKind.LiteralName)
                {
                    ReadOnlySpan<byte> name = scanner.Token;
                    scanner.Next();
                    if (scanner.Is("put"u8) && code is >= 0 and < 256 && name.Length is > 0 and < 256)
                    {
                        names[code] = Latin1(name);
                        any = true;
                    }
                }
                else
                {
                    scanner.Position = after;
                }
            }

            scanner.Next();
        }

        // The eexec that ends the clear text is read again by the caller.
        if (scanner.Is("eexec"u8))
        {
            scanner.Position -= scanner.Token.Length;
        }

        if (any)
        {
            Encoding = Array.AsReadOnly(names);
            UsesStandardEncoding = false;
            return 0;
        }

        int end = scanner.Position;
        scanner.Position = at;
        Typeface.Report(options, "Font.BadType1", "The Encoding names no character; StandardEncoding is taken.", at);
        return end;
    }

    // Chapters 2, 5 and 7: lenIV, Subrs and CharStrings of the Private and CharStrings dictionaries.
    private static void ReadPrivate(
        ReadOnlySpan<byte> data, Dictionary<string, byte[]> glyphs, List<ReadOnlyMemory<byte>> subrs, FontLoadOptions options)
    {
        var scanner = new Type1Scanner(data, 0);
        int lenIV = 4;
        bool hasSubrs = false;
        while (scanner.Next() != Type1TokenKind.End)
        {
            if (scanner.Kind != Type1TokenKind.LiteralName)
            {
                continue;
            }

            ReadOnlySpan<byte> key = scanner.Token;
            int after = scanner.Position;
            if (key.SequenceEqual("lenIV"u8))
            {
                if (scanner.NextInteger(out int value) && value is >= -1 and <= 1024)
                {
                    lenIV = value;
                }
            }
            else if (key.SequenceEqual("Subrs"u8) && !hasSubrs && scanner.NextInteger(out _))
            {
                hasSubrs = true;
                ReadSubrs(ref scanner, data, subrs, lenIV, options);
            }
            else if (key.SequenceEqual("CharStrings"u8) && scanner.NextInteger(out _))
            {
                ReadCharStrings(ref scanner, data, glyphs, lenIV, options);
                return;
            }
            else
            {
                scanner.Position = after;
            }
        }
    }

    // "dup index length RD bytes NP", as many times as there are.
    private static void ReadSubrs(
        ref Type1Scanner scanner, ReadOnlySpan<byte> data, List<ReadOnlyMemory<byte>> subrs, int lenIV, FontLoadOptions options)
    {
        int end = scanner.Position;
        while (scanner.Next() != Type1TokenKind.End)
        {
            // What may stand between the count and the first entry, and after each entry.
            if (scanner.Is("array"u8) || scanner.Is("NP"u8) || scanner.Is("|"u8) || scanner.Is("noaccess"u8) || scanner.Is("put"u8))
            {
                end = scanner.Position;
                continue;
            }

            if (!scanner.Is("dup"u8) || !scanner.NextInteger(out int index) || index is < 0 or > MaxSubrs
                || !ReadBytes(ref scanner, data, out ReadOnlySpan<byte> bytes))
            {
                break;
            }

            while (subrs.Count <= index)
            {
                subrs.Add(default);
            }

            subrs[index] = Decrypt(bytes, CharStringKey, lenIV);
            end = scanner.Position;
        }

        scanner.Position = end;
    }

    // "/name length RD bytes ND", up to "end".
    private static void ReadCharStrings(
        ref Type1Scanner scanner, ReadOnlySpan<byte> data, Dictionary<string, byte[]> glyphs, int lenIV, FontLoadOptions options)
    {
        while (scanner.Next() != Type1TokenKind.End && !scanner.Is("end"u8))
        {
            if (scanner.Kind != Type1TokenKind.LiteralName)
            {
                continue;
            }

            ReadOnlySpan<byte> name = scanner.Token;
            int after = scanner.Position;
            if (!ReadBytes(ref scanner, data, out ReadOnlySpan<byte> bytes))
            {
                scanner.Position = after;
                continue;
            }

            if (glyphs.Count >= MaxGlyphs)
            {
                Typeface.Report(options, "Font.BadType1", "The font has more than 65,535 glyphs; the rest are left out.", after);
                return;
            }

            // As def does: a later entry of a name replaces the earlier one.
            glyphs[Latin1(name)] = Decrypt(bytes, CharStringKey, lenIV);
        }
    }

    // A count, the procedure that reads (RD or -|), one space and so many bytes.
    private static bool ReadBytes(ref Type1Scanner scanner, ReadOnlySpan<byte> data, out ReadOnlySpan<byte> bytes)
    {
        bytes = default;
        if (!scanner.NextInteger(out int length) || length < 0 || scanner.Next() != Type1TokenKind.Name)
        {
            return false;
        }

        int start = scanner.Position + 1;
        if (length > data.Length - start)
        {
            return false;
        }

        bytes = data.Slice(start, length);
        scanner.Position = start + length;
        return true;
    }

    private void Convert(List<Type1CharString> glyphs, long maxOperations, FontLoadOptions options)
    {
        var byName = new Dictionary<string, Type1CharString>(glyphs.Count, StringComparer.Ordinal);
        foreach (Type1CharString glyph in glyphs)
        {
            byName[glyph.Name] = glyph;
        }

        var names = new List<string>(glyphs.Count + 1) { ".notdef" };
        foreach (Type1CharString glyph in glyphs)
        {
            if (glyph.Name != ".notdef" && names.Count < MaxGlyphs)
            {
                names.Add(glyph.Name);
            }
        }

        if (!byName.ContainsKey(".notdef"))
        {
            Typeface.Report(options, "Font.BadType1", "The font has no .notdef glyph; an empty one is added.", 0);
        }

        var converter = new Type1Converter(
            name => byName.TryGetValue(name, out Type1CharString part) ? (part.Data, part.Subroutines) : null, maxOperations);
        var charStrings = new byte[names.Count][];
        int reported = 0;
        for (int g = 0; g < names.Count; g++)
        {
            if (!byName.TryGetValue(names[g], out Type1CharString glyph))
            {
                charStrings[g] = [14];
                _metrics[names[g]] = default;
                continue;
            }

            charStrings[g] = converter.Convert(glyph.Data.Span, glyph.Subroutines, out double sideBearing, out double width, out string? problem);
            _metrics[names[g]] = new Type1GlyphMetrics(sideBearing, width);
            if (problem is not null && reported++ < MaxReported)
            {
                Typeface.Report(options, "Font.BadType1", $"Glyph {names[g]}: {problem}", 0);
            }
        }

        _charStrings = charStrings;
        GlyphNames = new ReadOnlyCollection<string>(names);
        Operations = converter.Operations;
        IsTruncated = converter.Exhausted;
        Cff = Type1CffWriter.Write(this, charStrings);
    }
}
