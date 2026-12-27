using System.Text;

using Egami.Barcodes.Matrix;

namespace Egami.Barcodes;

public sealed partial class Barcode
{
    /// <summary>
    /// Makes a MaxiCode (ISO/IEC 16023), the fixed-size symbol of 33 rows of hexagons around a bullseye that UPS prints on
    /// parcels; it is about 1 inch square at the nominal module size of 0.88 mm (<see cref="BarcodeModules.IsHexagonal"/> says
    /// how it is drawn). The text goes in the secondary message, in the Code Sets that give the fewest codewords: text in ISO
    /// 8859-1 is written as it is, other text as UTF-8 with ECI 26 before it. A carrier's message may start with the
    /// <c>[)&gt;</c> RS <c>01</c> GS <c>96</c> header of ANSI MH10.8.3. Up to 93 characters fit in modes 4 and 6, 84 in modes 2
    /// and 3 besides the postal code, and 77 in mode 5; runs of digits take less.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="options">The mode and postal data, or <see langword="null"/> for <see cref="MaxiCodeOptions.Default"/>.</param>
    /// <returns>The barcode.</returns>
    /// <exception cref="ArgumentException">The text does not fit, or the postal data does not suit the mode.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-maxicode"/>
    /// </example>
    public static Barcode MaxiCode(string text, MaxiCodeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        CheckMaxiCodeLength(text.Length, nameof(text));
        return text.AsSpan().ContainsAnyExceptInRange('\0', '\xFF')
            ? FromMaxiCode(Encoding.UTF8.GetBytes(text), 26, options, nameof(text))
            : FromMaxiCode(Encoding.Latin1.GetBytes(text), 0, options, nameof(text));
    }

    /// <summary>Makes a MaxiCode from bytes, written without an ECI.</summary>
    /// <param name="data">The bytes.</param>
    /// <param name="options">The mode and postal data, or <see langword="null"/> for <see cref="MaxiCodeOptions.Default"/>.</param>
    /// <returns>The barcode.</returns>
    /// <exception cref="ArgumentException">The bytes do not fit, or the postal data does not suit the mode.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-maxicode"/>
    /// </example>
    public static Barcode MaxiCode(ReadOnlySpan<byte> data, MaxiCodeOptions? options = null)
    {
        CheckMaxiCodeLength(data.Length, nameof(data));
        return FromMaxiCode(data.ToArray(), 0, options, nameof(data));
    }

    /// <summary>Refuses data no MaxiCode holds (138 digits at most) before it is converted and encoded.</summary>
    private static void CheckMaxiCodeLength(int length, string parameter)
    {
        if (length > 200)
        {
            throw new ArgumentException("The data does not fit in a MaxiCode.", parameter);
        }
    }

    private static Barcode FromMaxiCode(byte[] data, int eci, MaxiCodeOptions? options, string parameter)
    {
        options ??= MaxiCodeOptions.Default;
        string? postal = options.PostalCode;
        int mode = options.Mode ?? (postal is null ? 4 : postal.All(char.IsAsciiDigit) ? 2 : 3);
        int[]? primary = null;
        if (mode <= 3)
        {
            if (string.IsNullOrEmpty(postal))
            {
                throw new ArgumentException($"Mode {mode} needs a postal code.", nameof(options));
            }

            if (mode == 2)
            {
                if (postal.Length > 9 || !postal.All(char.IsAsciiDigit))
                {
                    throw new ArgumentException("A mode 2 postal code is 1 to 9 digits.", nameof(options));
                }

                // ISO/IEC 16023 Annex B.1: in the United States an unknown "+4" is four zeros.
                string digits = options.CountryCode == 840 && postal.Length == 5 ? postal + "0000" : postal;
                int number = int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
                primary = MaxiCodeEncoder.Primary2(number, digits.Length, options.CountryCode, options.ServiceClass);
            }
            else
            {
                if (postal.Length > 6 || postal.Any(c => c > 127))
                {
                    throw new ArgumentException("A mode 3 postal code is 1 to 6 characters of Code Set A.", nameof(options));
                }

                byte[] code = Encoding.ASCII.GetBytes(postal.ToUpperInvariant().PadRight(6));
                if (code.Any(b => b < ' ' || !MaxiCodeEncoder.InSetA(b)))
                {
                    throw new ArgumentException("A mode 3 postal code is 1 to 6 characters of Code Set A.", nameof(options));
                }

                primary = MaxiCodeEncoder.Primary3(code, options.CountryCode, options.ServiceClass);
            }
        }
        else if (postal is not null)
        {
            throw new ArgumentException($"Mode {mode} has no postal code.", nameof(options));
        }

        int[] codewords = MaxiCodeEncoder.Codewords(mode, primary, data, eci)
            ?? throw new ArgumentException($"The data does not fit in a mode {mode} MaxiCode.", parameter);
        bool[] grid = MaxiCodeEncoder.Grid(codewords);
        BarcodeModules modules = BarcodeModules.WrapHexagonal(MaxiCodeEncoder.Columns, MaxiCodeEncoder.Rows, grid);
        return new Barcode(BarcodeFormat.MaxiCode, modules, 1, null);
    }
}
