using System.Text;

using Egami.Barcodes.Matrix;

namespace Egami.Barcodes;

public sealed partial class Barcode
{
    /// <summary>
    /// Makes a Rectangular Micro QR Code (rMQR, ISO/IEC 23941), 7 to 17 modules high and 27 to 139 wide, for narrow labels.
    /// The text is split into numeric, alphanumeric, byte and Kanji segments that give the fewest bits, as for
    /// <see cref="Qr(string, QrOptions?)"/>: text in ISO 8859-1 is written as it is, text that Shift JIS holds in Shift JIS, other
    /// text as UTF-8 with ECI 26 before it. At most 361 digits, 219 alphanumeric characters or 150 bytes fit (R17x139 at level
    /// M).
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="options">The level and size, or <see langword="null"/> for <see cref="RmqrOptions.Default"/>: level M, the smallest symbol that fits.</param>
    /// <returns>The barcode.</returns>
    /// <exception cref="ArgumentException">The text is empty or does not fit.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-rmqr"/>
    /// </example>
    public static Barcode Rmqr(string text, RmqrOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            throw new ArgumentException("The text is empty.", nameof(text));
        }

        QrEncoder.Input input;
        if (!text.AsSpan().ContainsAnyExceptInRange('\0', '\xFF'))
        {
            input = new QrEncoder.Input(Encoding.Latin1.GetBytes(text), Kanji: false, Eci: 0, Gs1: false);
        }
        else if (ShiftJis(text) is byte[] shiftJis)
        {
            input = new QrEncoder.Input(shiftJis, Kanji: true, Eci: 0, Gs1: false);
        }
        else
        {
            input = new QrEncoder.Input(Encoding.UTF8.GetBytes(text), Kanji: false, Eci: 26, Gs1: false);
        }

        return FromRmqr(input, options, nameof(text));
    }

    /// <summary>Makes a Rectangular Micro QR Code from bytes, written in byte mode (and numeric and alphanumeric where shorter) without an ECI.</summary>
    /// <param name="data">The bytes.</param>
    /// <param name="options">The level and size, or <see langword="null"/> for <see cref="RmqrOptions.Default"/>.</param>
    /// <returns>The barcode, with no human-readable text.</returns>
    /// <exception cref="ArgumentException">There are no bytes, or they do not fit.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-rmqr"/>
    /// </example>
    public static Barcode Rmqr(ReadOnlySpan<byte> data, RmqrOptions? options = null)
    {
        if (data.IsEmpty)
        {
            throw new ArgumentException("There is no data.", nameof(data));
        }

        return FromRmqr(new QrEncoder.Input(data.ToArray(), Kanji: false, Eci: 0, Gs1: false), options, nameof(data));
    }

    /// <summary>
    /// Makes a GS1 Rectangular Micro QR Code: FNC1 in first position and the element strings after it, separated where their AIs
    /// need it.
    /// </summary>
    /// <param name="elements">The element strings, from <see cref="Gs1.Parse(string)"/>.</param>
    /// <param name="options">The level and size, or <see langword="null"/> for <see cref="RmqrOptions.Default"/>.</param>
    /// <returns>The barcode, with the element strings in their human-readable form as its text.</returns>
    /// <exception cref="ArgumentException">There are no element strings, or they do not fit.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-rmqr"/>
    /// </example>
    public static Barcode Rmqr(IReadOnlyList<Gs1ElementString> elements, RmqrOptions? options = null)
    {
        byte[] data = Gs1Bytes(elements, nameof(elements));
        Barcode barcode = FromRmqr(new QrEncoder.Input(data, Kanji: false, Eci: 0, Gs1: true), options, nameof(elements));
        return new Barcode(barcode.Format, barcode.Modules, barcode.QuietZone, string.Concat(elements));
    }

    private static Barcode FromRmqr(QrEncoder.Input input, RmqrOptions? options, string parameter)
    {
        options ??= RmqrOptions.Default;
        int level = (int)options.ErrorCorrection;
        RmqrEncoder.Result result = (input.Bytes.Length <= 361
            ? RmqrEncoder.Encode(input, level, (int?)options.Size ?? 0)
            : null)
            ?? throw new ArgumentException(options.Size is RmqrSize size
                ? $"The data does not fit in an {size} rMQR symbol at level {options.ErrorCorrection}."
                : $"The data does not fit in an rMQR symbol at level {options.ErrorCorrection}.", parameter);
        return new Barcode(BarcodeFormat.Rmqr, result.Modules, 2, null);
    }
}
