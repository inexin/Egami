using Egami.Fonts.Parsing;

namespace Egami.Fonts;

/// <summary>Tells what font data holds and loads every face of a collection.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="load"/>
/// </example>
public static class FontLoader
{
    // Loading every face at once: more faces than any real collection has, and more table records than that many faces list.
    private const int MaxFaces = 2048;
    private const int MaxTableRecords = 1 << 20;

    /// <summary>
    /// Says whether the bytes are a single TrueType or OpenType font, a collection (and how many faces), a WOFF, WOFF2 or EOT file (and,
    /// for a WOFF2 collection, how many faces) or a bare CFF stream, from the headers alone, without parsing glyphs or decompressing.
    /// </summary>
    /// <param name="data">The start of the data; the first 4 KiB are enough for every header Egami reads, except a WOFF2 file with
    /// a long table directory, whose face count and outlines need the whole directory (0 and null without it).</param>
    /// <returns>What the data is.</returns>
    public static FontProbe Probe(ReadOnlySpan<byte> data) => SfntDirectory.Probe(data);

    /// <summary>Loads every face of a font file: one for a single font or CFF, all of them for a collection.</summary>
    /// <param name="path">The file.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The faces, sharing the file's memory.</returns>
    /// <exception cref="UnsupportedFormatException">The file is not a font Egami reads, or is a collection of more faces or tables than
    /// are loaded at once (2,048 faces); load such a collection's faces by index.</exception>
    /// <exception cref="CorruptDataException">A face has no readable glyph data, or is damaged and strict loading is set.</exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="load"/>
    /// </example>
    public static IReadOnlyList<Typeface> LoadAll(string path, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        options ??= FontLoadOptions.Default;
        return LoadAll(Typeface.ReadFile(path, options), options);
    }

    /// <summary>Loads every face of font data held in memory, which is kept and must not change afterwards.</summary>
    /// <param name="data">The font data.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The faces, sharing the memory.</returns>
    /// <exception cref="UnsupportedFormatException">The data is not a font Egami reads, or is a collection of more faces or tables than
    /// are loaded at once (2,048 faces); load such a collection's faces by index.</exception>
    /// <exception cref="CorruptDataException">A face has no readable glyph data, or is damaged and strict loading is set.</exception>
    /// <exception cref="LimitExceededException">The data is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="load"/>
    /// </example>
    public static IReadOnlyList<Typeface> LoadAll(ReadOnlyMemory<byte> data, FontLoadOptions? options = null)
    {
        FontProbe probe = Probe(data.Span);
        if (probe.Kind is FontFileKind.Woff or FontFileKind.Woff2 or FontFileKind.Eot)
        {
            options ??= FontLoadOptions.Default;
            Woff.DecodedFont web = Woff.WebFontDecoder.Decode(data, options);
            CheckFaceCount(web.FaceCount);
            var decoded = new Typeface[web.FaceCount];
            var parsed = new Typeface.SharedTables();
            for (int i = 0; i < decoded.Length; i++)
            {
                decoded[i] = Typeface.FromDecoded(web, i, options, parsed);
                CheckTableRecords(parsed);
            }

            return decoded;
        }

        int count = probe.Kind is FontFileKind.Collection or FontFileKind.ResourceFork ? probe.FaceCount : 1;
        if (probe.Kind != FontFileKind.Collection)
        {
            var single = new Typeface[count];
            for (int i = 0; i < count; i++)
            {
                single[i] = Typeface.FromMemory(data, i, options);
            }

            return single;
        }

        CheckFaceCount(count);
        var faces = new Typeface[count];
        var shared = new Typeface.SharedTables();
        for (int i = 0; i < count; i++)
        {
            faces[i] = Typeface.FromCollection(data, i, options ?? FontLoadOptions.Default, shared);
            CheckTableRecords(shared);
        }

        return faces;
    }

    private static void CheckFaceCount(int count)
    {
        if (count > MaxFaces)
        {
            throw new UnsupportedFormatException($"The collection has {count:N0} faces; at most {MaxFaces:N0} are loaded at once.");
        }
    }

    private static void CheckTableRecords(Typeface.SharedTables shared)
    {
        if (shared.TableRecords > MaxTableRecords)
        {
            throw new UnsupportedFormatException("The faces of the collection list too many tables to load at once.");
        }
    }
}
