namespace Egami.Barcodes;

/// <summary>
/// A barcode symbology, or a set of them: <see cref="Barcode.Format"/> and <see cref="BarcodeResult.Format"/> hold one, and
/// <see cref="BarcodeReaderOptions.Formats"/> any combination.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-from-modules"/>
/// </example>
[Flags]
public enum BarcodeFormat
{
    /// <summary>No symbology.</summary>
    None = 0,

    /// <summary>QR Code (ISO/IEC 18004); quiet zone 4 modules.</summary>
    Qr = 1 << 0,

    /// <summary>Data Matrix ECC 200 (ISO/IEC 16022); quiet zone 1 module.</summary>
    DataMatrix = 1 << 1,

    /// <summary>PDF417 (ISO/IEC 15438); quiet zone 2 modules.</summary>
    Pdf417 = 1 << 2,

    /// <summary>Aztec Code (ISO/IEC 24778); no quiet zone, as its finder is in the middle.</summary>
    Aztec = 1 << 3,

    /// <summary>Code 128 and GS1-128 (ISO/IEC 15417), linear; quiet zone 10 modules.</summary>
    Code128 = 1 << 4,

    /// <summary>Code 39 (ISO/IEC 16388), linear; quiet zone 10 modules.</summary>
    Code39 = 1 << 5,

    /// <summary>Interleaved 2 of 5 and ITF-14 (ISO/IEC 16390), linear; quiet zone 10 modules.</summary>
    Itf = 1 << 6,

    /// <summary>EAN-13 (ISO/IEC 15420), linear; quiet zone 11 modules.</summary>
    Ean13 = 1 << 7,

    /// <summary>EAN-8 (ISO/IEC 15420), linear; quiet zone 7 modules.</summary>
    Ean8 = 1 << 8,

    /// <summary>UPC-A (ISO/IEC 15420), linear; quiet zone 9 modules.</summary>
    UpcA = 1 << 9,

    /// <summary>UPC-E (ISO/IEC 15420), linear; quiet zone 9 modules.</summary>
    UpcE = 1 << 10,

    /// <summary>Code 93 (ANSI/AIM BC5), linear; quiet zone 10 modules.</summary>
    Code93 = 1 << 11,

    /// <summary>Codabar (EN 798), linear; quiet zone 10 modules.</summary>
    Codabar = 1 << 12,

    /// <summary>
    /// GS1 DataBar Omnidirectional, Truncated, Stacked and Stacked Omnidirectional (ISO/IEC 24724), linear (the stacked forms
    /// as grids of their rows); quiet zone 1 module.
    /// </summary>
    DataBar = 1 << 13,

    /// <summary>GS1 DataBar Limited (ISO/IEC 24724), linear; quiet zone 5 modules, the space of its right guard.</summary>
    DataBarLimited = 1 << 14,

    /// <summary>
    /// GS1 DataBar Expanded and Expanded Stacked (ISO/IEC 24724), linear (Expanded Stacked as a grid of its rows); quiet zone 1
    /// module.
    /// </summary>
    DataBarExpanded = 1 << 15,

    /// <summary>Micro QR Code, versions M1 to M4 (ISO/IEC 18004); quiet zone 2 modules.</summary>
    MicroQr = 1 << 16,

    /// <summary>
    /// The Japan Post customer barcode (カスタマバーコード), a 4-state postal code written as a grid of 6 rows; quiet zone 4
    /// modules. Egami writes it but does not read it, so it is in <see cref="Postal"/> only, not in <see cref="All"/>.
    /// </summary>
    JapanPost = 1 << 17,

    /// <summary>
    /// The USPS Intelligent Mail barcode (USPS-B-3200), 65 bars of a 4-state code written as a grid of 6 rows; quiet zone 6
    /// modules. Written, not read: in <see cref="Postal"/> only.
    /// </summary>
    IntelligentMail = 1 << 18,

    /// <summary>
    /// The Royal Mail 4-State Customer Code (RM4SCC), written as a grid of 8 rows; quiet zone 4 modules. Written, not read: in
    /// <see cref="Postal"/> only.
    /// </summary>
    RoyalMail = 1 << 19,

    /// <summary>
    /// PostNL's KIX code, RM4SCC's characters without start, stop or check, written as a grid of 8 rows; quiet zone 4 modules.
    /// Written, not read: in <see cref="Postal"/> only.
    /// </summary>
    Kix = 1 << 20,

    /// <summary>
    /// The Australia Post customer barcode, written as a grid of 8 rows; quiet zone 11 modules. Written, not read: in
    /// <see cref="Postal"/> only.
    /// </summary>
    AustraliaPost = 1 << 21,

    /// <summary>
    /// Rectangular Micro QR Code (rMQR, ISO/IEC 23941), 7 to 17 modules high and 27 to 139 wide; quiet zone 2 modules. In
    /// <see cref="Matrix"/>, so read with the default options.
    /// </summary>
    Rmqr = 1 << 22,

    /// <summary>
    /// MicroPDF417 (ISO/IEC 24728), 1 to 4 data columns of PDF417 codewords between row address patterns, without start and
    /// stop patterns; quiet zone 1 module. Read only when asked for: it is not in <see cref="Matrix"/> or <see cref="All"/>.
    /// </summary>
    MicroPdf417 = 1 << 23,

    /// <summary>
    /// MaxiCode (ISO/IEC 16023), 33 rows of hexagons around a bullseye, about 1 inch square; quiet zone 1 module. In
    /// <see cref="Matrix"/>, so read with the default options.
    /// </summary>
    MaxiCode = 1 << 24,

    /// <summary>The linear symbologies.</summary>
    Linear = Code128 | Code39 | Code93 | Codabar | DataBar | DataBarLimited | DataBarExpanded | Itf | Ean13 | Ean8 | UpcA | UpcE,

    /// <summary>The 2D symbologies.</summary>
    Matrix = Qr | MicroQr | DataMatrix | Pdf417 | Aztec | Rmqr | MaxiCode,

    /// <summary>
    /// The 4-state postal symbologies, which Egami writes but does not read; they are not in <see cref="All"/>, so reads with the
    /// default options are not slowed or misled by them.
    /// </summary>
    Postal = JapanPost | IntelligentMail | RoyalMail | Kix | AustraliaPost,

    /// <summary>Every symbology Egami reads: <see cref="Linear"/> and <see cref="Matrix"/>, without <see cref="Postal"/>.</summary>
    All = Linear | Matrix,
}
