namespace Egami.Fonts;

/// <summary>What kind of font data some bytes hold, as <see cref="FontLoader.Probe(ReadOnlySpan{byte})"/> sees it.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="load"/>
/// </example>
public enum FontFileKind
{
    /// <summary>Not font data Egami recognizes.</summary>
    Unknown,

    /// <summary>A single TrueType or OpenType font (.ttf, .otf).</summary>
    Sfnt,

    /// <summary>A TrueType or OpenType collection (.ttc, .otc) of several faces.</summary>
    Collection,

    /// <summary>A bare Compact Font Format stream, as PDF embeds it in FontFile3.</summary>
    Cff,

    /// <summary>A WOFF file, which Egami reads from 2.7.2 on.</summary>
    Woff,

    /// <summary>A WOFF2 file, which Egami reads from 2.7.2 on.</summary>
    Woff2,

    /// <summary>
    /// An Embedded OpenType file (.eot, and the .fntdata PowerPoint embeds), plain, XOR-ed or MicroType Express compressed, which
    /// Egami reads from 1.6 on.
    /// </summary>
    Eot,

    /// <summary>
    /// A Macintosh resource fork holding 'sfnt' font resources: a .dfont file, or the bytes of a font suitcase's resource fork. Each
    /// resource is one face, in the order the resource map lists them.
    /// </summary>
    ResourceFork,

    /// <summary>A Type 1 font program in a PFB or PFA file, which Egami reads from 1.7 on (see <see cref="Type1Font"/>).</summary>
    Type1,
}

/// <summary>The result of <see cref="FontLoader.Probe(ReadOnlySpan{byte})"/>.</summary>
/// <param name="Kind">What the data is.</param>
/// <param name="FaceCount">The number of faces: 1 for a single font or CFF, the collection's count, 0 when unknown.</param>
/// <param name="Outlines">How the first face stores outlines, when that can be told from the header.</param>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="load"/>
/// </example>
public readonly record struct FontProbe(FontFileKind Kind, int FaceCount, FontOutlines? Outlines);
