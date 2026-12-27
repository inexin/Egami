namespace Egami.Barcodes;

public sealed partial class Barcode
{
    /// <summary>
    /// Makes a barcode of a format chosen at run time, with that format's default options, for callers that store the format
    /// with the data. It calls the format's own factory, such as <see cref="Qr(string, QrOptions?)"/> or
    /// <see cref="Ean13(string, EanUpcOptions?)"/>.
    /// </summary>
    /// <param name="format">The symbology.</param>
    /// <param name="text">The text or digits; for <see cref="BarcodeFormat.DataBarExpanded"/>, element strings with each AI in parentheses; for <see cref="BarcodeFormat.JapanPost"/>, the postal code and address number; for <see cref="BarcodeFormat.IntelligentMail"/>, the tracking code and then the routing code, after a space or hyphen or none.</param>
    /// <returns>The barcode.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> is not a <see cref="BarcodeFormat"/>.</exception>
    /// <exception cref="ArgumentException">The text does not suit the format or does not fit in a symbol.</exception>
    /// <exception cref="FormatException">The format is <see cref="BarcodeFormat.DataBarExpanded"/> and the text is not valid element strings.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-create"/>
    /// </example>
    public static Barcode Create(BarcodeFormat format, string text) => format switch
    {
        BarcodeFormat.Qr => Qr(text),
        BarcodeFormat.DataMatrix => DataMatrix(text),
        BarcodeFormat.Pdf417 => Pdf417(text),
        BarcodeFormat.MicroPdf417 => MicroPdf417(text),
        BarcodeFormat.MaxiCode => MaxiCode(text),
        BarcodeFormat.Aztec => Aztec(text),
        BarcodeFormat.Code128 => Code128(text),
        BarcodeFormat.Code39 => Code39(text),
        BarcodeFormat.Itf => Itf(text),
        BarcodeFormat.Ean13 => Ean13(text),
        BarcodeFormat.Ean8 => Ean8(text),
        BarcodeFormat.UpcA => UpcA(text),
        BarcodeFormat.UpcE => UpcE(text),
        BarcodeFormat.Code93 => Code93(text),
        BarcodeFormat.Codabar => Codabar(text),
        BarcodeFormat.DataBar => DataBar(text),
        BarcodeFormat.DataBarLimited => DataBarLimited(text),
        BarcodeFormat.DataBarExpanded => DataBarExpanded(text),
        BarcodeFormat.MicroQr => MicroQr(text),
        BarcodeFormat.Rmqr => Rmqr(text),
        BarcodeFormat.JapanPost => JapanPost(text),
        BarcodeFormat.RoyalMail => RoyalMail(text),
        BarcodeFormat.Kix => Kix(text),
        BarcodeFormat.AustraliaPost => AustraliaPost(text),
        BarcodeFormat.IntelligentMail => IntelligentMail(text.Length > 20 ? text[..20] : text, text.Length > 20 ? text[(text[20] is '-' or ' ' ? 21 : 20)..] : null),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown barcode format."),
    };
}
