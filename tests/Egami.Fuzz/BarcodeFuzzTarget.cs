using System.Buffers;
using System.Text;

using Egami.Barcodes;
using Egami.Barcodes.Matrix;
using Egami.Barcodes.Reading;
using Egami.Pixels;

namespace Egami.Fuzz;

/// <summary>
/// The barcode fuzz targets (Phase 2.11 task 21): one per encoder and one for the reader. An encoder target takes an options
/// byte and the text; the encoder may only throw the <see cref="ArgumentException"/> or <see cref="FormatException"/> it
/// documents, and every symbol it makes must read back, rendered pure, as the text it was given. The reader target takes a
/// small luminance image (effort, flags, width, then the pixels) and must never throw. The rMQR reader target (round 3, stage
/// A) takes a version byte, a flags byte and bits that damage a valid symbol of that size, then decodes the grid, reads it
/// rendered with the search and parses the bits as rMQR data codewords: none may throw. The sequence target (round 3, stage C)
/// splits text over QR Code or Macro PDF417 parts, which must read back and join to the text; the bytes after its options
/// byte are also parsed as PDF417 codewords with a Macro PDF417 control block, which may not throw.
/// The MicroPDF417 reader target (stage B)
/// does the same with a columns-and-length byte, a flags byte and bits that damage a valid symbol, reading it rendered pure or
/// with the search, and parses the bytes as data codewords. The MaxiCode reader target (stage D) does the same for MaxiCode.
/// </summary>
internal static class BarcodeFuzzTarget
{
    private static readonly SearchValues<char> s_code39Characters = SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-. $/+%");

    public static void Encode(string kind, byte[] data)
    {
        if (data.Length < 2)
        {
            return;
        }

        int o = data[0];
        string text = Encoding.Latin1.GetString(data, 1, data.Length - 1);
        Barcode barcode;
        string? expected = text;
        bool code39FullAscii = false;
        try
        {
            switch (kind)
            {
                case "qr":
                    barcode = Barcode.Qr(text, new QrOptions { ErrorCorrection = (QrErrorCorrection)(o & 3), Version = (o & 4) != 0 ? 1 + (o >> 3) : null });
                    break;
                case "rmqr":
                    barcode = Barcode.Rmqr(text, new RmqrOptions
                    {
                        ErrorCorrection = (o & 1) != 0 ? QrErrorCorrection.H : QrErrorCorrection.M,
                        Size = (o & 2) != 0 ? (RmqrSize)(1 + ((o >> 2) % 32)) : null,
                    });
                    break;
                case "microqr":
                    barcode = Barcode.MicroQr(text, new MicroQrOptions
                    {
                        ErrorCorrection = (QrErrorCorrection)((o & 3) % 3),
                        MinVersion = (o & 4) != 0 ? 1 + ((o >> 3) & 3) : null,
                        RaiseErrorCorrection = (o & 32) == 0,
                    });
                    break;
                case "datamatrix":
                    barcode = (o & 8) != 0
                        ? Barcode.DataMatrix(Gs1.Parse(text), new DataMatrixOptions { Shape = (DataMatrixShape)(o % 3) })
                        : Barcode.DataMatrix(text, new DataMatrixOptions { Shape = (DataMatrixShape)(o % 3), AllowDmre = (o & 4) != 0 });
                    if ((o & 8) != 0)
                    {
                        expected = null;
                    }

                    break;
                case "pdf417":
                    barcode = Barcode.Pdf417(text, new Pdf417Options { Compact = (o & 1) != 0, ErrorLevel = (o & 2) != 0 ? (o >> 2) % 9 : null, Columns = (o & 128) != 0 ? 1 + ((o >> 2) % 30) : null });
                    break;
                case "micropdf417":
                    barcode = Barcode.MicroPdf417(text, new MicroPdf417Options { Columns = (o & 4) != 0 ? 1 + (o & 3) : null });
                    break;
                case "aztec":
                    barcode = (o & 8) != 0
                        ? Barcode.AztecRune(o + data[^1])
                        : Barcode.Aztec(text, new AztecOptions { Compact = (o & 3) switch { 0 => null, 1 => true, _ => false }, ErrorCorrectionPercent = (o & 4) != 0 ? 5 + ((o >> 4) * 5) : null });
                    if ((o & 8) != 0)
                    {
                        expected = ((o + data[^1]) % 256).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }

                    break;
                case "maxicode":
                    // Modes 4 to 6; or 2 and 3 with postal data, which the reader puts first.
                    barcode = (o & 8) != 0
                        ? Barcode.MaxiCode(text, new MaxiCodeOptions { PostalCode = (o & 16) != 0 ? "B1050" : "152382802", CountryCode = o, ServiceClass = o * 3 })
                        : Barcode.MaxiCode(text, new MaxiCodeOptions { Mode = 4 + (o % 3) });
                    if ((o & 8) != 0)
                    {
                        expected = null;
                    }

                    break;
                case "code128":
                    barcode = (o & 1) != 0 ? Barcode.Gs1Code128(text) : Barcode.Code128(text);
                    if ((o & 1) != 0)
                    {
                        expected = null;
                    }

                    break;
                case "code39":
                    // A symbol written as Full ASCII reads back as its text only with the reader set to Full ASCII.
                    barcode = Barcode.Code39(text, new Code39Options { CheckDigit = (o & 1) != 0, FullAscii = (o & 2) != 0 ? true : null });
                    code39FullAscii = (o & 2) != 0 || text.AsSpan().ContainsAnyExcept(s_code39Characters);
                    if ((o & 1) != 0)
                    {
                        expected = null;
                    }
                    break;
                case "code93":
                    barcode = Barcode.Code93(text, new Code93Options { FullAscii = (o & 1) != 0 ? false : null });
                    break;
                case "codabar":
                    // Codabar comes back with its start and stop characters and any check character, as written.
                    barcode = Barcode.Codabar(text, new CodabarOptions { Start = (char)('A' + (o & 3)), Stop = (char)('A' + ((o >> 2) & 3)), CheckDigit = (o & 16) != 0, WideRatio = (o & 32) != 0 ? 3 : null });
                    expected = barcode.HumanReadableText;
                    break;
                case "databar":
                    // GS1 DataBar comes back as its element string, the GTIN-14 with its check digit.
                    barcode = Barcode.DataBar(text, new DataBarOptions { Kind = (DataBarKind)(o & 3) });
                    expected = barcode.HumanReadableText;
                    break;
                case "databar-limited":
                    barcode = Barcode.DataBarLimited(text);
                    expected = barcode.HumanReadableText;
                    break;
                case "databar-expanded":
                    barcode = Barcode.DataBarExpanded(text, new DataBarExpandedOptions { SegmentsPerRow = (o & 1) != 0 ? 2 * (1 + ((o >> 1) % 10)) : null });
                    expected = barcode.HumanReadableText;
                    break;
                case "itf":
                    barcode = (o & 1) != 0 ? Barcode.Itf14(text) : Barcode.Itf(text, new ItfOptions { BearerBars = (o & 2) != 0 });
                    expected = null;
                    break;
                default:
                    barcode = (o % 4) switch
                    {
                        0 => Barcode.Ean13(text, new EanUpcOptions { AddOn = (o & 4) != 0 ? "12" : null }),
                        1 => Barcode.Ean8(text),
                        2 => Barcode.UpcA(text),
                        _ => Barcode.UpcE(text),
                    };
                    expected = null;
                    break;
            }
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            return;
        }

        // The symbol reads back as what went in; the reader takes ITF of 4 digits or more only, as shorter ones are too weak.
        if (barcode.Format == BarcodeFormat.Itf && barcode.HumanReadableText?.Length < 4)
        {
            return;
        }

        using Raster<Gray8> raster = barcode.ToRaster(pixelsPerModule: barcode.Format == BarcodeFormat.MaxiCode ? 3 : 2);
        BarcodeResult? read = raster.ReadBarcode(new BarcodeReaderOptions { PureBarcode = true, Formats = barcode.Format, Code39FullAscii = code39FullAscii });
        if (read is null)
        {
            throw new InvalidOperationException($"{barcode.Format} symbol did not read back.");
        }

        // The bytes, not the text: without an ECI the reader takes bytes that happen to be valid UTF-8 as UTF-8, as documented.
        if (expected is not null && !read.Bytes.Span.SequenceEqual(Encoding.Latin1.GetBytes(expected)) && read.Text != expected)
        {
            throw new InvalidOperationException($"{barcode.Format} symbol read back as '{read.Text}' instead of '{expected}'.");
        }
    }

    public static void Sequence(byte[] data)
    {
        if (data.Length < 2)
        {
            return;
        }

        // Pairs of bytes as codewords 0 to 928 after a 928 marker: the control block parser must not throw.
        int[] codewords = new int[1 + ((data.Length - 1) / 2)];
        codewords[0] = 928;
        for (int i = 1; i < codewords.Length; i++)
        {
            codewords[i] = (data[(2 * i) - 1] | (data[2 * i] << 8)) % 929;
        }

        _ = Pdf417Decoder.Parse(codewords);
        int o = data[0];
        string text = Encoding.Latin1.GetString(data, 1, data.Length - 1);
        int count = 2 + ((o >> 1) % 15);
        IReadOnlyList<Barcode> parts;
        try
        {
            parts = (o & 1) == 0
                ? Barcode.QrSequence(text, count, new QrOptions { ErrorCorrection = (QrErrorCorrection)((o >> 5) & 3) })
                : Barcode.Pdf417Sequence(text, count, null, new MacroPdf417Options { SegmentCount = (o & 32) == 0, FileName = (o & 64) != 0 ? "f.txt" : null });
        }
        catch (ArgumentException)
        {
            return;
        }

        var results = new List<BarcodeResult>(parts.Count);
        foreach (Barcode part in parts)
        {
            using Raster<Gray8> raster = part.ToRaster(pixelsPerModule: 2);
            results.Add(raster.ReadBarcode(new BarcodeReaderOptions { PureBarcode = true, Formats = part.Format })
                ?? throw new InvalidOperationException($"{part.Format} part did not read back."));
        }

        results.Reverse();
        BarcodeResult joined = BarcodeResult.Join(results) ?? throw new InvalidOperationException("The parts did not join.");
        if (!joined.Bytes.Span.SequenceEqual(Encoding.Latin1.GetBytes(text)) && joined.Text != text)
        {
            throw new InvalidOperationException($"The parts joined as '{joined.Text}' instead of '{text}'.");
        }
    }

    public static void RmqrRead(byte[] data)
    {
        if (data.Length < 2)
        {
            return;
        }

        int version = 1 + (data[0] % 32), flags = data[1];
        // Digits that fit the smallest size at level H.
        Barcode symbol = Barcode.Rmqr("12345", new RmqrOptions
        {
            Size = (RmqrSize)version,
            ErrorCorrection = (flags & 1) != 0 ? QrErrorCorrection.H : QrErrorCorrection.M,
        });
        int width = symbol.Modules.Width, height = symbol.Modules.Height;
        bool[] modules = new bool[width * height];
        for (int i = 0; i < modules.Length; i++)
        {
            int bit = 16 + i;
            bool flip = (bit >> 3) < data.Length && ((data[bit >> 3] >> (bit & 7)) & 1) != 0;
            modules[i] = symbol.Modules[i % width, i / width] ^ flip;
        }

        var grid = BarcodeModules.Create(width, height, modules);
        _ = RmqrDecoder.Decode(grid);
        if ((flags & 2) != 0)
        {
            using Raster<Gray8> raster = Barcode.FromModules(BarcodeFormat.Rmqr, grid).ToRaster(pixelsPerModule: 2 + ((flags >> 2) & 1));
            _ = raster.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Rmqr, PureBarcode = (flags & 8) != 0, TryInverted = (flags & 16) != 0 });
        }

        // The bytes after the header as data codewords of the version's size.
        byte[] codewords = data.AsSpan(2, Math.Min(data.Length - 2, RmqrEncoder.DataCodewords(version, 1))).ToArray();
        _ = QrDecoder.Parse(codewords, version, micro: RmqrEncoder.Variant + version);
    }

    /// <summary>
    /// A flags byte and bits that damage a valid MaxiCode, then the grid decoded, read rendered with the search, and the bytes
    /// parsed as data codewords: none may throw.
    /// </summary>
    public static void MaxiCodeRead(byte[] data)
    {
        if (data.Length < 1)
        {
            return;
        }

        int flags = data[0];
        Barcode symbol = Barcode.MaxiCode("MAXICODE 1234567890", new MaxiCodeOptions { Mode = (flags & 1) != 0 ? 5 : 4 });
        int width = symbol.Modules.Width, height = symbol.Modules.Height;
        bool[] modules = new bool[width * height];
        for (int i = 0; i < modules.Length; i++)
        {
            int bit = 8 + i;
            bool flip = (bit >> 3) < data.Length && ((data[bit >> 3] >> (bit & 7)) & 1) != 0;
            modules[i] = symbol.Modules[i % width, i / width] ^ flip;
        }

        _ = MaxiCodeDecoder.Decode(modules);
        if ((flags & 2) != 0)
        {
            var grid = BarcodeModules.CreateHexagonal(width, height, modules);
            using Raster<Gray8> raster = Barcode.FromModules(BarcodeFormat.MaxiCode, grid).ToRaster(pixelsPerModule: 2 + ((flags >> 2) & 3));
            _ = raster.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.MaxiCode, PureBarcode = (flags & 16) != 0, TryInverted = (flags & 32) != 0 });
        }

        // The bytes after the flags as data codewords.
        int[] codewords = [.. data.AsSpan(1).ToArray().Select(b => b & 0x3F)];
        _ = MaxiCodeDecoder.Parse(codewords);
    }

    public static void MicroPdf417Read(byte[] data)
    {
        if (data.Length < 2)
        {
            return;
        }

        // Digits in 1 to 4 columns, as many as the first byte's upper bits say (up to what one column holds): they pick the rows.
        int columns = 1 + (data[0] & 3), flags = data[1];
        Barcode symbol = Barcode.MicroPdf417(new string('7', 1 + ((data[0] >> 2) % (14 * columns))), new MicroPdf417Options { Columns = columns });
        int width = symbol.Modules.Width, height = symbol.Modules.Height;
        bool[] modules = new bool[width * height];
        for (int i = 0; i < modules.Length; i++)
        {
            int bit = 16 + i;
            bool flip = (bit >> 3) < data.Length && ((data[bit >> 3] >> (bit & 7)) & 1) != 0;
            modules[i] = symbol.Modules[i % width, i / width] ^ flip;
        }

        var grid = BarcodeModules.Create(width, height, modules);
        using (Raster<Gray8> raster = Barcode.FromModules(BarcodeFormat.MicroPdf417, grid).ToRaster(pixelsPerModule: 2 + ((flags >> 2) & 1)))
        {
            _ = raster.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.MicroPdf417, PureBarcode = (flags & 8) != 0, TryInverted = (flags & 16) != 0 });
        }

        // The bytes after the header in pairs as data codewords (0 to 928).
        int count = Math.Min((data.Length - 2) / 2, 150);
        int[] codewords = new int[count];
        for (int i = 0; i < count; i++)
        {
            codewords[i] = ((data[2 + (2 * i)] << 8) | data[3 + (2 * i)]) % 929;
        }

        _ = Pdf417Decoder.Parse(codewords, micro: true);
    }

    public static void Read(byte[] data)
    {
        if (data.Length < 5)
        {
            return;
        }

        int effort = data[0] % 11, flags = data[1];
        int width = 1 + ((data[2] | (data[3] << 8)) % 256);
        int height = Math.Min((data.Length - 4) / width, 256);
        if (height < 1)
        {
            return;
        }

        var options = new BarcodeReaderOptions
        {
            Effort = effort,
            PureBarcode = (flags & 1) != 0,
            TryInverted = (flags & 2) != 0,
            Formats = ((flags & 4) != 0 ? BarcodeFormat.Matrix : (flags & 8) != 0 ? BarcodeFormat.Linear : BarcodeFormat.All) | ((flags & 32) != 0 ? BarcodeFormat.MaxiCode : 0),
            Region = (flags & 16) != 0 ? new Rect(width / 4, height / 4, width / 2 + 1, height / 2 + 1) : null,
        };
        _ = BarcodeReader.ReadBarcodes(data.AsSpan(4, width * height), width, height, width, options);
    }
}
