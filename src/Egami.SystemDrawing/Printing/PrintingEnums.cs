using System.Diagnostics.CodeAnalysis;

namespace Egami.SystemDrawing.Printing;

/// <summary>Whether and how a printer prints on both sides of the paper.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
/// </example>
public enum Duplex
{
    /// <summary>The printer's default.</summary>
    Default = -1,

    /// <summary>One side only.</summary>
    Simplex = 1,

    /// <summary>Both sides, turned on the long edge.</summary>
    Vertical = 2,

    /// <summary>Both sides, turned on the short edge.</summary>
    Horizontal = 3,
}

/// <summary>What a print operation does with its pages.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
public enum PrintAction
{
    /// <summary>Prints to a file.</summary>
    PrintToFile = 0,

    /// <summary>Prints to a preview.</summary>
    PrintToPreview = 1,

    /// <summary>Prints to a printer.</summary>
    PrintToPrinter = 2,
}

/// <summary>The unit a size or a margin is given in.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
/// </example>
public enum PrinterUnit
{
    /// <summary>Hundredths of an inch, the unit of page settings.</summary>
    Display = 0,

    /// <summary>Thousandths of an inch.</summary>
    ThousandthsOfAnInch = 1,

    /// <summary>Hundredths of a millimetre.</summary>
    HundredthsOfAMillimeter = 2,

    /// <summary>Tenths of a millimetre.</summary>
    TenthsOfAMillimeter = 3,
}

/// <summary>Which pages the user chose to print.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
[SuppressMessage("Design", "CA1027:Mark enums with FlagsAttribute", Justification = "System.Drawing's enum is not a flags enum.")]
public enum PrintRange
{
    /// <summary>All pages.</summary>
    AllPages = 0,

    /// <summary>The selection.</summary>
    Selection = 1,

    /// <summary>The pages from FromPage to ToPage.</summary>
    SomePages = 2,

    /// <summary>The current page.</summary>
    CurrentPage = 0x400000,
}

/// <summary>A printer resolution by quality, or <see cref="Custom"/> for one given in dots per inch.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
/// </example>
public enum PrinterResolutionKind
{
    /// <summary>High quality.</summary>
    High = -4,

    /// <summary>Medium quality.</summary>
    Medium = -3,

    /// <summary>Low quality.</summary>
    Low = -2,

    /// <summary>Draft quality.</summary>
    Draft = -1,

    /// <summary>A resolution in dots per inch.</summary>
    Custom = 0,
}

/// <summary>Where a printer takes paper from.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
/// </example>
public enum PaperSourceKind
{
    /// <summary>The upper tray.</summary>
    Upper = 1,

    /// <summary>The lower tray.</summary>
    Lower = 2,

    /// <summary>The middle tray.</summary>
    Middle = 3,

    /// <summary>Paper fed by hand.</summary>
    Manual = 4,

    /// <summary>An envelope.</summary>
    Envelope = 5,

    /// <summary>Envelopes fed by hand.</summary>
    ManualFeed = 6,

    /// <summary>Paper fed automatically.</summary>
    AutomaticFeed = 7,

    /// <summary>A tractor feed.</summary>
    TractorFeed = 8,

    /// <summary>Small-format paper.</summary>
    SmallFormat = 9,

    /// <summary>Large-format paper.</summary>
    LargeFormat = 10,

    /// <summary>The large-capacity bin.</summary>
    LargeCapacity = 11,

    /// <summary>A cassette.</summary>
    Cassette = 14,

    /// <summary>The printer's default source.</summary>
    FormSource = 15,

    /// <summary>A source of the printer's own.</summary>
    Custom = 257,
}

/// <summary>A standard paper size, by its Windows number; <see cref="Custom"/> for any other.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing-settings"/>
/// </example>
public enum PaperKind
{
    /// <summary>A size of the printer's own, or the user's.</summary>
    Custom = 0,

    /// <summary>Letter, 8.5 × 11 inches.</summary>
    Letter = 1,

    /// <summary>Letter small, 8.5 × 11 inches.</summary>
    LetterSmall = 2,

    /// <summary>Tabloid, 11 × 17 inches.</summary>
    Tabloid = 3,

    /// <summary>Ledger, 17 × 11 inches.</summary>
    Ledger = 4,

    /// <summary>Legal, 8.5 × 14 inches.</summary>
    Legal = 5,

    /// <summary>Statement, 5.5 × 8.5 inches.</summary>
    Statement = 6,

    /// <summary>Executive, 7.25 × 10.5 inches.</summary>
    Executive = 7,

    /// <summary>A3, 297 × 420 mm.</summary>
    A3 = 8,

    /// <summary>A4, 210 × 297 mm.</summary>
    A4 = 9,

    /// <summary>A4 small, 210 × 297 mm.</summary>
    A4Small = 10,

    /// <summary>A5, 148 × 210 mm.</summary>
    A5 = 11,

    /// <summary>B4 (JIS), 257 × 364 mm.</summary>
    B4 = 12,

    /// <summary>B5 (JIS), 182 × 257 mm.</summary>
    B5 = 13,

    /// <summary>Folio, 8.5 × 13 inches.</summary>
    Folio = 14,

    /// <summary>Quarto, 215 × 275 mm.</summary>
    Quarto = 15,

    /// <summary>10 × 14 inches.</summary>
    Standard10x14 = 16,

    /// <summary>11 × 17 inches.</summary>
    Standard11x17 = 17,

    /// <summary>Note, 8.5 × 11 inches.</summary>
    Note = 18,

    /// <summary>#9 envelope, 3.875 × 8.875 inches.</summary>
    Number9Envelope = 19,

    /// <summary>#10 envelope, 4.125 × 9.5 inches.</summary>
    Number10Envelope = 20,

    /// <summary>#11 envelope, 4.5 × 10.375 inches.</summary>
    Number11Envelope = 21,

    /// <summary>#12 envelope, 4.75 × 11 inches.</summary>
    Number12Envelope = 22,

    /// <summary>#14 envelope, 5 × 11.5 inches.</summary>
    Number14Envelope = 23,

    /// <summary>C size sheet, 17 × 22 inches.</summary>
    CSheet = 24,

    /// <summary>D size sheet, 22 × 34 inches.</summary>
    DSheet = 25,

    /// <summary>E size sheet, 34 × 44 inches.</summary>
    ESheet = 26,

    /// <summary>DL envelope, 110 × 220 mm.</summary>
    DLEnvelope = 27,

    /// <summary>C5 envelope, 162 × 229 mm.</summary>
    C5Envelope = 28,

    /// <summary>C3 envelope, 324 × 458 mm.</summary>
    C3Envelope = 29,

    /// <summary>C4 envelope, 229 × 324 mm.</summary>
    C4Envelope = 30,

    /// <summary>C6 envelope, 114 × 162 mm.</summary>
    C6Envelope = 31,

    /// <summary>C65 envelope, 114 × 229 mm.</summary>
    C65Envelope = 32,

    /// <summary>B4 envelope, 250 × 353 mm.</summary>
    B4Envelope = 33,

    /// <summary>B5 envelope, 176 × 250 mm.</summary>
    B5Envelope = 34,

    /// <summary>B6 envelope, 176 × 125 mm.</summary>
    B6Envelope = 35,

    /// <summary>Italy envelope, 110 × 230 mm.</summary>
    ItalyEnvelope = 36,

    /// <summary>Monarch envelope, 3.875 × 7.5 inches.</summary>
    MonarchEnvelope = 37,

    /// <summary>6 3/4 envelope, 3.625 × 6.5 inches.</summary>
    PersonalEnvelope = 38,

    /// <summary>US standard fanfold, 14.875 × 11 inches.</summary>
    USStandardFanfold = 39,

    /// <summary>German standard fanfold, 8.5 × 12 inches.</summary>
    GermanStandardFanfold = 40,

    /// <summary>German legal fanfold, 8.5 × 13 inches.</summary>
    GermanLegalFanfold = 41,

    /// <summary>B4 (ISO), 250 × 353 mm.</summary>
    IsoB4 = 42,

    /// <summary>Japanese postcard, 100 × 148 mm.</summary>
    JapanesePostcard = 43,

    /// <summary>9 × 11 inches.</summary>
    Standard9x11 = 44,

    /// <summary>10 × 11 inches.</summary>
    Standard10x11 = 45,

    /// <summary>15 × 11 inches.</summary>
    Standard15x11 = 46,

    /// <summary>Invitation envelope, 220 × 220 mm.</summary>
    InviteEnvelope = 47,

    /// <summary>Letter extra, 9.275 × 12 inches.</summary>
    LetterExtra = 50,

    /// <summary>Legal extra, 9.275 × 15 inches.</summary>
    LegalExtra = 51,

    /// <summary>Tabloid extra, 11.69 × 18 inches.</summary>
    TabloidExtra = 52,

    /// <summary>A4 extra, 236 × 322 mm.</summary>
    A4Extra = 53,

    /// <summary>Letter transverse, 8.275 × 11 inches.</summary>
    LetterTransverse = 54,

    /// <summary>A4 transverse, 210 × 297 mm.</summary>
    A4Transverse = 55,

    /// <summary>Letter extra transverse, 9.275 × 12 inches.</summary>
    LetterExtraTransverse = 56,

    /// <summary>SuperA/SuperA/A4, 227 × 356 mm.</summary>
    APlus = 57,

    /// <summary>SuperB/SuperB/A3, 305 × 487 mm.</summary>
    BPlus = 58,

    /// <summary>Letter plus, 8.5 × 12.69 inches.</summary>
    LetterPlus = 59,

    /// <summary>A4 plus, 210 × 330 mm.</summary>
    A4Plus = 60,

    /// <summary>A5 transverse, 148 × 210 mm.</summary>
    A5Transverse = 61,

    /// <summary>B5 (JIS) transverse, 182 × 257 mm.</summary>
    B5Transverse = 62,

    /// <summary>A3 extra, 322 × 445 mm.</summary>
    A3Extra = 63,

    /// <summary>A5 extra, 174 × 235 mm.</summary>
    A5Extra = 64,

    /// <summary>B5 (ISO) extra, 201 × 276 mm.</summary>
    B5Extra = 65,

    /// <summary>A2, 420 × 594 mm.</summary>
    A2 = 66,

    /// <summary>A3 transverse, 297 × 420 mm.</summary>
    A3Transverse = 67,

    /// <summary>A3 extra transverse, 322 × 445 mm.</summary>
    A3ExtraTransverse = 68,

    /// <summary>Japanese double postcard, 200 × 148 mm.</summary>
    JapaneseDoublePostcard = 69,

    /// <summary>A6, 105 × 148 mm.</summary>
    A6 = 70,

    /// <summary>Japanese Kaku #2 envelope.</summary>
    JapaneseEnvelopeKakuNumber2 = 71,

    /// <summary>Japanese Kaku #3 envelope.</summary>
    JapaneseEnvelopeKakuNumber3 = 72,

    /// <summary>Japanese Chou #3 envelope.</summary>
    JapaneseEnvelopeChouNumber3 = 73,

    /// <summary>Japanese Chou #4 envelope.</summary>
    JapaneseEnvelopeChouNumber4 = 74,

    /// <summary>Letter rotated, 11 × 8.5 inches.</summary>
    LetterRotated = 75,

    /// <summary>A3 rotated, 420 × 297 mm.</summary>
    A3Rotated = 76,

    /// <summary>A4 rotated, 297 × 210 mm.</summary>
    A4Rotated = 77,

    /// <summary>A5 rotated, 210 × 148 mm.</summary>
    A5Rotated = 78,

    /// <summary>B4 (JIS) rotated, 364 × 257 mm.</summary>
    B4JisRotated = 79,

    /// <summary>B5 (JIS) rotated, 257 × 182 mm.</summary>
    B5JisRotated = 80,

    /// <summary>Japanese postcard rotated, 148 × 100 mm.</summary>
    JapanesePostcardRotated = 81,

    /// <summary>Japanese double postcard rotated, 148 × 200 mm.</summary>
    JapaneseDoublePostcardRotated = 82,

    /// <summary>A6 rotated, 148 × 105 mm.</summary>
    A6Rotated = 83,

    /// <summary>Japanese Kaku #2 envelope rotated.</summary>
    JapaneseEnvelopeKakuNumber2Rotated = 84,

    /// <summary>Japanese Kaku #3 envelope rotated.</summary>
    JapaneseEnvelopeKakuNumber3Rotated = 85,

    /// <summary>Japanese Chou #3 envelope rotated.</summary>
    JapaneseEnvelopeChouNumber3Rotated = 86,

    /// <summary>Japanese Chou #4 envelope rotated.</summary>
    JapaneseEnvelopeChouNumber4Rotated = 87,

    /// <summary>B6 (JIS), 128 × 182 mm.</summary>
    B6Jis = 88,

    /// <summary>B6 (JIS) rotated, 182 × 128 mm.</summary>
    B6JisRotated = 89,

    /// <summary>12 × 11 inches.</summary>
    Standard12x11 = 90,

    /// <summary>Japanese You #4 envelope.</summary>
    JapaneseEnvelopeYouNumber4 = 91,

    /// <summary>Japanese You #4 envelope rotated.</summary>
    JapaneseEnvelopeYouNumber4Rotated = 92,

    /// <summary>PRC 16K, 146 × 215 mm.</summary>
    Prc16K = 93,

    /// <summary>PRC 32K, 97 × 151 mm.</summary>
    Prc32K = 94,

    /// <summary>PRC 32K big, 97 × 151 mm.</summary>
    Prc32KBig = 95,

    /// <summary>PRC #1 envelope, 102 × 165 mm.</summary>
    PrcEnvelopeNumber1 = 96,

    /// <summary>PRC #2 envelope, 102 × 176 mm.</summary>
    PrcEnvelopeNumber2 = 97,

    /// <summary>PRC #3 envelope, 125 × 176 mm.</summary>
    PrcEnvelopeNumber3 = 98,

    /// <summary>PRC #4 envelope, 110 × 208 mm.</summary>
    PrcEnvelopeNumber4 = 99,

    /// <summary>PRC #5 envelope, 110 × 220 mm.</summary>
    PrcEnvelopeNumber5 = 100,

    /// <summary>PRC #6 envelope, 120 × 230 mm.</summary>
    PrcEnvelopeNumber6 = 101,

    /// <summary>PRC #7 envelope, 160 × 230 mm.</summary>
    PrcEnvelopeNumber7 = 102,

    /// <summary>PRC #8 envelope, 120 × 309 mm.</summary>
    PrcEnvelopeNumber8 = 103,

    /// <summary>PRC #9 envelope, 229 × 324 mm.</summary>
    PrcEnvelopeNumber9 = 104,

    /// <summary>PRC #10 envelope, 324 × 458 mm.</summary>
    PrcEnvelopeNumber10 = 105,

    /// <summary>PRC 16K rotated.</summary>
    Prc16KRotated = 106,

    /// <summary>PRC 32K rotated.</summary>
    Prc32KRotated = 107,

    /// <summary>PRC 32K big rotated.</summary>
    Prc32KBigRotated = 108,

    /// <summary>PRC #1 envelope rotated.</summary>
    PrcEnvelopeNumber1Rotated = 109,

    /// <summary>PRC #2 envelope rotated.</summary>
    PrcEnvelopeNumber2Rotated = 110,

    /// <summary>PRC #3 envelope rotated.</summary>
    PrcEnvelopeNumber3Rotated = 111,

    /// <summary>PRC #4 envelope rotated.</summary>
    PrcEnvelopeNumber4Rotated = 112,

    /// <summary>PRC #5 envelope rotated.</summary>
    PrcEnvelopeNumber5Rotated = 113,

    /// <summary>PRC #6 envelope rotated.</summary>
    PrcEnvelopeNumber6Rotated = 114,

    /// <summary>PRC #7 envelope rotated.</summary>
    PrcEnvelopeNumber7Rotated = 115,

    /// <summary>PRC #8 envelope rotated.</summary>
    PrcEnvelopeNumber8Rotated = 116,

    /// <summary>PRC #9 envelope rotated.</summary>
    PrcEnvelopeNumber9Rotated = 117,

    /// <summary>PRC #10 envelope rotated.</summary>
    PrcEnvelopeNumber10Rotated = 118,
}

/// <summary>How much printing code may do; kept so code written for .NET Framework compiles. Egami never checks it.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/SystemDrawingPackage.cs" region="printing"/>
/// </example>
public enum PrintingPermissionLevel
{
    /// <summary>No printing.</summary>
    NoPrinting = 0,

    /// <summary>Printing from a restricted dialog only.</summary>
    SafePrinting = 1,

    /// <summary>Printing to the default printer only.</summary>
    DefaultPrinting = 2,

    /// <summary>Printing to every printer.</summary>
    AllPrinting = 3,
}
