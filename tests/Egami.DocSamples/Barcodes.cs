using System.Numerics;

using Egami.Barcodes;
using Egami.Drawing;
using Egami.Fonts;
using Egami.Metadata;
using Egami.Pixels;

using Path = Egami.Drawing.Path;

namespace Egami.DocSamples;

[Collection("Samples")]
public class Barcodes
{
    [Fact]
    public void ReadTheModules()
    {
        #region barcode-modules
        // A 2D grid, row by row from the top; true is a dark module.
        BarcodeModules grid = BarcodeModules.Create(3, 3,
        [
            true, false, true,
            false, true, false,
            true, false, true,
        ]);

        // A linear symbol: bar and space widths in modules, starting and ending with a bar.
        BarcodeModules bars = BarcodeModules.CreateLinear([2, 1, 1, 1, 3], height: 20);

        for (int y = 0; y < grid.Height; y++)
        {
            for (int x = 0; x < grid.Width; x++)
            {
                Console.Write(grid[x, y] ? '#' : '.');
            }

            Console.WriteLine();
        }

        Console.WriteLine($"{bars.Width} modules wide, bars {string.Join(' ', bars.Runs.ToArray())}");
        #endregion
        Assert.Equal(8, bars.Width);
        Assert.True(grid[1, 1]);
    }

    private static string FontFile => System.IO.Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSans-Regular.ttf");

    private static BarcodeModules Grid => BarcodeModules.Create(3, 3, [true, true, false, false, true, false, true, false, true]);

    [Fact]
    public void WrapModules()
    {
        BarcodeModules modules = Grid;
        #region barcode-from-modules
        // Modules from another encoder become a barcode with the quiet zone of their standard: 4 modules for QR.
        Barcode qr = Barcode.FromModules(BarcodeFormat.Qr, modules);
        Console.WriteLine($"{qr.Format}: {qr.Modules.Width} modules plus {qr.QuietZone} on each side");
        #endregion
        Assert.Equal(4, qr.QuietZone);
    }

    [Fact]
    public void DrawOnACanvas()
    {
        Barcode qr = Barcode.FromModules(BarcodeFormat.Qr, Grid);
        #region barcode-draw
        using Raster<Rgba8> label = Raster.Create(300, 200, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = label.CreateCanvas())
        {
            // Fitted into the rectangle and centered, quiet zone inside it; on a raster, modules snap to whole pixels.
            canvas.DrawBarcode(qr, new RectF(20, 20, 160, 160), Rgba8.Black);
        }
        #endregion
        Assert.Equal(Rgba8.White, label.GetPixel(10, 10));
    }

    [Fact]
    public void PrintAtAModuleSize()
    {
        Barcode code = Barcode.FromModules(BarcodeFormat.Code128, BarcodeModules.CreateLinear([2, 1, 1, 2, 3, 1, 1], 40), "ORDER-118");
        Font font = new(Typeface.FromFile(FontFile), 9);
        var recorder = new PictureRecorder(new RectF(0, 0, 400, 100));
        Canvas page = recorder;
        #region barcode-print
        // A 0.33 mm module (the X dimension) in points, with the text under the bars and 0.05 mm taken off each bar
        // for ink spread. The quiet zone's top-left corner goes at (36, 36).
        float module = 0.33f / 25.4f * 72;
        page.DrawBarcode(code, new Vector2(36, 36), module, Rgba8.Black, new BarcodeDrawOptions
        {
            Font = font,
            BarWidthReduction = 0.05f / 25.4f * 72,
        });
        #endregion
        Assert.Equal(2, recorder.Finish().CallCount);
    }

    [Fact]
    public void BuildAPath()
    {
        Barcode qr = Barcode.FromModules(BarcodeFormat.Qr, Grid);
        #region barcode-path
        // One path, a rectangle per run of dark modules; the quiet zone's corner is at the origin.
        Path path = qr.ToPath(moduleSize: 4);
        string svg = path.ToSvg();
        #endregion
        Assert.False(string.IsNullOrEmpty(svg));
    }

    [Fact]
    public void RenderToARaster()
    {
        Barcode qr = Barcode.FromModules(BarcodeFormat.Qr, Grid);
        #region barcode-raster
        // Black on white, 4 pixels a module, quiet zone included.
        using Raster<Gray8> image = qr.ToRaster(pixelsPerModule: 4);
        #endregion
        Assert.Equal(44, image.Width);
    }

    [Fact]
    public void MakeCode128()
    {
        #region barcode-code128
        // The shortest mix of code sets A, B and C; the digits go in pairs.
        Barcode code = Barcode.Code128("ORDER-1180042", new Code128Options { Height = 40 });
        using Raster<Gray8> image = code.ToRaster(pixelsPerModule: 2);
        #endregion
        Assert.Equal("ORDER-1180042", code.HumanReadableText);
    }

    [Fact]
    public void MakeGs1128()
    {
        #region barcode-gs1
        // Each element string is checked: the AI, the length, the GTIN's check digit, the date.
        IReadOnlyList<Gs1ElementString> elements = Gs1.Parse("(01)09501101530003(17)261231(10)AB12");
        Barcode label = Barcode.Gs1Code128(elements);

        // Mistakes say what is wrong.
        if (!Gs1.TryParse("(01)09501101530004", out _))
        {
            Console.WriteLine("(01) has a wrong check digit");
        }
        #endregion
        Assert.Equal("(01)09501101530003(17)261231(10)AB12", label.HumanReadableText);
    }

    [Fact]
    public void MakeCode39()
    {
        #region barcode-code39
        // Capitals, digits and a few symbols; lowercase switches to Full ASCII on its own.
        Barcode part = Barcode.Code39("PART-0042", new Code39Options { CheckDigit = true });
        Console.WriteLine(part.HumanReadableText); // PART-0042 and its mod 43 check character

        // A reader takes Code 39 as printed unless it is set to Full ASCII.
        using Raster<Gray8> label = Barcode.Code39("Part-42").ToRaster();
        string? printed = label.ReadBarcode()?.Text; // P+A+R+T-42
        string? full = label.ReadBarcode(new BarcodeReaderOptions { Code39FullAscii = true })?.Text; // Part-42
        #endregion
        Assert.StartsWith("PART-0042", part.HumanReadableText, StringComparison.Ordinal);
        Assert.Equal(("P+A+R+T-42", "Part-42"), (printed, full));
    }

    [Fact]
    public void MakeCode93()
    {
        #region barcode-code93
        // The check characters C and K are added on their own; lowercase switches to Full ASCII.
        Barcode part = Barcode.Code93("PART-0042");
        Barcode mixed = Barcode.Code93("Part 42, lot b");
        Console.WriteLine(part.HumanReadableText); // PART-0042
        #endregion
        Assert.Equal("PART-0042", part.HumanReadableText);
        Assert.Equal(BarcodeFormat.Code93, mixed.Format);
    }

    [Fact]
    public void MakeCodabar()
    {
        #region barcode-codabar
        // A library card number between start character A and stop character B.
        Barcode card = Barcode.Codabar("A31117013206375B");

        // Start and stop characters from the options, and a modulo 16 check character.
        Barcode checkedCode = Barcode.Codabar("40156", new CodabarOptions { Start = 'C', Stop = 'D', CheckDigit = true });
        Console.WriteLine(checkedCode.HumanReadableText); // C40156, its check character, D
        #endregion
        Assert.Equal("A31117013206375B", card.HumanReadableText);
        Assert.Equal("C40156", checkedCode.HumanReadableText![..6]);
    }

    [Fact]
    public void MakeJapanPost()
    {
        #region barcode-japan-post
        // The postal code and the address number the manual's rules extract from the address, here 1-3-2-503.
        Barcode mail = Barcode.JapanPost("100-0013 1-3-2-503");

        // Drawn at the manual's 0.6 mm module (here in millimetres): 79.8 by 3.6 mm, in a 2.4 mm quiet zone.
        Path bars = mail.ToPath(moduleSize: 0.6f);
        Console.WriteLine(mail.HumanReadableText); // 100-0013 1-3-2-503
        #endregion
        Assert.Equal("100-0013 1-3-2-503", mail.HumanReadableText);
        Assert.Equal(79.8f, bars.Bounds.Width, 3);
    }

    [Fact]
    public void MakeRoyalMail()
    {
        #region barcode-royal-mail
        // A postcode without its space and the Delivery Point Suffix; the check character and start and stop bars are added.
        Barcode mail = Barcode.RoyalMail("LU178XE2B");

        // Drawn at a 0.6 mm module (here in millimetres): bars 4.8 mm tall at 21.2 per inch, in a 2.4 mm quiet zone.
        Path bars = mail.ToPath(moduleSize: 0.6f);
        Console.WriteLine(mail.HumanReadableText); // LU178XE2B
        #endregion
        Assert.Equal("LU178XE2B", mail.HumanReadableText);
        Assert.Equal(4.8f, bars.Bounds.Height, 3);
    }

    [Fact]
    public void MakeKix()
    {
        #region barcode-kix
        // The postcode, the house number and, after an X, its addition.
        Barcode mail = Barcode.Kix("2500GG30X250");
        Path bars = mail.ToPath(moduleSize: 0.6f);
        Console.WriteLine(mail.HumanReadableText); // 2500GG30X250
        #endregion
        Assert.Equal("2500GG30X250", mail.HumanReadableText);
        Assert.Equal(((2 * 48) - 1) * 0.6f, bars.Bounds.Width, 3);
    }

    [Fact]
    public void MakeIntelligentMail()
    {
        #region barcode-intelligent-mail
        // The 20-digit tracking code and the 11-digit routing code (the ZIP Code and its delivery point).
        Barcode mail = Barcode.IntelligentMail("01234567094987654321", "01234567891");

        // Drawn at a 1/44 inch module (here in inches): 65 bars at 22 per inch, 0.136 inch tall.
        Path bars = mail.ToPath(moduleSize: 1f / 44);
        Console.WriteLine(mail.HumanReadableText); // 01234567094987654321 01234567891
        #endregion
        Assert.Equal("01234567094987654321 01234567891", mail.HumanReadableText);
        Assert.Equal(129f / 44, bars.Bounds.Width, 4);
    }

    [Fact]
    public void MakeAustraliaPost()
    {
        #region barcode-australia-post
        // A Standard Customer Barcode holds the eight-digit DPID; customer information after it takes Customer Barcode 2 or 3.
        Barcode mail = Barcode.AustraliaPost("39549554");
        Barcode withInformation = Barcode.AustraliaPost("54516251ABC123");
        Barcode digits = Barcode.AustraliaPost("5451625112345", new AustraliaPostOptions { Format = AustraliaPostFormat.Customer3 });

        // Drawn at a 0.55 mm module (here in millimetres): 37 bars, 40.15 mm long and 4.4 mm tall.
        Path bars = mail.ToPath(moduleSize: 0.55f);
        Console.WriteLine(mail.HumanReadableText); // 11 39549554 54 17 53 58, the FCC, the DPID and the check symbols
        #endregion
        Assert.Equal("11 39549554 54 17 53 58", mail.HumanReadableText);
        Assert.StartsWith("62 54516251 ABC123 ", withInformation.HumanReadableText, StringComparison.Ordinal);
        Assert.StartsWith("62 54516251 12345 ", digits.HumanReadableText, StringComparison.Ordinal);
        Assert.Equal(40.15f, bars.Bounds.Width, 3);
    }

    [Fact]
    public void MakeDataBar()
    {
        #region barcode-databar
        // A GTIN-14 for a retail item, in the full-height form and stacked for a small pack.
        Barcode item = Barcode.DataBar("0950110153000");
        Barcode stacked = Barcode.DataBar("09501101530003", new DataBarOptions { Kind = DataBarKind.Stacked });
        Barcode limited = Barcode.DataBarLimited("09501101530003");
        Console.WriteLine(item.HumanReadableText); // (01)09501101530003
        #endregion
        Assert.Equal("(01)09501101530003", item.HumanReadableText);
        Assert.False(stacked.Modules.IsLinear);
        Assert.Equal(BarcodeFormat.DataBarLimited, limited.Format);
    }

    [Fact]
    public void MakeDataBarExpanded()
    {
        #region barcode-databar-expanded
        // A GTIN with a net weight of 1.750 kg and a best-before date, in one row and in rows of four characters.
        Barcode weighed = Barcode.DataBarExpanded("(01)99501101530006(3103)001750(15)261231");
        Barcode narrow = Barcode.DataBarExpanded("(01)99501101530006(3103)001750(15)261231", new DataBarExpandedOptions { SegmentsPerRow = 4 });
        #endregion
        Assert.Equal("(01)99501101530006(3103)001750(15)261231", weighed.HumanReadableText);
        Assert.False(narrow.Modules.IsLinear);
    }

    [Fact]
    public void MakeItf14()
    {
        #region barcode-itf
        // A GTIN-14 on a carton: the check digit is added, and bearer bars frame the symbol.
        Barcode carton = Barcode.Itf14("1540014128876");
        using Raster<Gray8> image = carton.ToRaster(pixelsPerModule: 3);

        // Plain Interleaved 2 of 5 with a 2:1 wide ratio and no bearers.
        Barcode itf = Barcode.Itf("0123456789", new ItfOptions { WideRatio = 2 });
        #endregion
        Assert.Equal("15400141288763", carton.HumanReadableText);
        Assert.Equal(BarcodeFormat.Itf, itf.Format);
    }

    [Fact]
    public void MakeEan13()
    {
        Font font = new(Typeface.FromFile(FontFile), 9);
        #region barcode-ean
        // A book: the ISBN as EAN-13, its check digit added, and the price as an EAN-5 add-on.
        Barcode book = Barcode.Ean13("978020137962", new EanUpcOptions { AddOn = "52495" });

        // Fitted into a rectangle, with the digits between the guard bars.
        using Raster<Rgba8> label = Raster.Create(400, 200, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = label.CreateCanvas())
        {
            canvas.DrawBarcode(book, new RectF(10, 10, 380, 180), Rgba8.Black, new BarcodeDrawOptions { Font = font });
        }

        // A UPC-A number written in its short UPC-E form.
        Barcode small = Barcode.UpcE("042100005264");
        #endregion
        Assert.Equal("9780201379624 52495", book.HumanReadableText);
        Assert.Equal("04252614", small.HumanReadableText);
    }

    [Fact]
    public void MakeMicroQr()
    {
        #region barcode-micro-qr
        // The smallest version that holds the text, M1 (11 x 11 modules) to M4 (17 x 17), at level L raised while it fits.
        Barcode part = Barcode.MicroQr("PART-0042");

        // Level M from version M3 on, for a mark that may get scuffed.
        Barcode serial = Barcode.MicroQr("SN 4711", new MicroQrOptions { ErrorCorrection = QrErrorCorrection.M, MinVersion = 3 });

        using Raster<Gray8> image = part.ToRaster(pixelsPerModule: 6);
        #endregion
        Assert.Equal(15, part.Modules.Width);
        Assert.Equal(15, serial.Modules.Width);
        Assert.Equal(2, part.QuietZone);
    }

    [Fact]
    public void MakeRmqr()
    {
        #region barcode-rmqr
        // A Rectangular Micro QR Code for a narrow label: the smallest of the 32 sizes that holds the text, at level M.
        Barcode lot = Barcode.Rmqr("LOT 2026-12-01 A");

        // A fixed size, 7 modules high, at level H; and GS1 element strings with FNC1.
        Barcode strip = Barcode.Rmqr("4711", new RmqrOptions { Size = RmqrSize.R7x59, ErrorCorrection = QrErrorCorrection.H });
        Barcode gs1 = Barcode.Rmqr(Gs1.Parse("(01)09501101530003(10)AB12"));

        using Raster<Gray8> image = lot.ToRaster(pixelsPerModule: 4);
        #endregion
        Assert.True(lot.Modules.Width > lot.Modules.Height);
        Assert.Equal((59, 7), (strip.Modules.Width, strip.Modules.Height));
        Assert.Equal(BarcodeFormat.Rmqr, gs1.Format);
    }

    [Fact]
    public void MakeQr()
    {
        #region barcode-qr
        // Level M, raised to Q or H when that fits in the same size; segments chosen for the fewest bits.
        Barcode link = Barcode.Qr("https://inexin.github.io/Egami/");

        // A fixed size and level, for a layout that must not change.
        Barcode fixedSize = Barcode.Qr("ORDER-1180042", new QrOptions { Version = 3, ErrorCorrection = QrErrorCorrection.H });

        // Bytes as they are, and GS1 element strings with FNC1.
        Barcode bytes = Barcode.Qr([0x45, 0x67, 0x61, 0x6D, 0x69]);
        Barcode gs1 = Barcode.Qr(Gs1.Parse("(01)09501101530003(10)AB12"));

        using Raster<Gray8> image = link.ToRaster(pixelsPerModule: 4);
        #endregion
        Assert.Equal(29, fixedSize.Modules.Width);
        Assert.Equal("(01)09501101530003(10)AB12", gs1.HumanReadableText);
        Assert.Equal(BarcodeFormat.Qr, bytes.Format);
    }

    [Fact]
    public void MakeDataMatrix()
    {
        #region barcode-datamatrix
        // Square by default; the encodation modes are switched for the fewest codewords.
        Barcode part = Barcode.DataMatrix("PN 4711-0815 / LOT 2026-10");

        // A narrow label: rectangular sizes, the DMRE ones too.
        Barcode narrow = Barcode.DataMatrix("PN 4711-0815 / LOT 2026-10", new DataMatrixOptions
        {
            Shape = DataMatrixShape.Rectangle,
            AllowDmre = true,
        });

        // GS1 Data Matrix, as on medicine packs.
        Barcode pack = Barcode.DataMatrix(Gs1.Parse("(01)09501101530003(17)261231(10)AB12(21)XYZ"));
        #endregion
        Assert.Equal(part.Modules.Width, part.Modules.Height);
        Assert.True(narrow.Modules.Width > narrow.Modules.Height);
        Assert.Equal(BarcodeFormat.DataMatrix, pack.Format);
    }

    [Fact]
    public void MakePdf417()
    {
        #region barcode-pdf417
        // About three times as wide as tall, error level from the standard's table for the amount of data.
        Barcode ticket = Barcode.Pdf417("PASSENGER DOE/JANE  FLIGHT EG1234  SEAT 12A  GATE B17");

        // Six data columns and error level 5, or the compact form for a narrow space.
        Barcode wide = Barcode.Pdf417("PASSENGER DOE/JANE", new Pdf417Options { Columns = 6, ErrorLevel = 5 });
        Barcode compact = Barcode.Pdf417("PASSENGER DOE/JANE", new Pdf417Options { Compact = true });
        #endregion
        Assert.True(ticket.Modules.Width > ticket.Modules.Height);
        Assert.True(compact.Modules.Width < wide.Modules.Width);
    }

    [Fact]
    public void MakeMicroPdf417()
    {
        #region barcode-micro-pdf417
        // The size zint would pick for the data: here 2 columns.
        Barcode part = Barcode.MicroPdf417("PART 4711-A");

        // A fixed number of columns, 1 for the narrowest strip; the rows grow to hold the data.
        Barcode narrow = Barcode.MicroPdf417("PART 4711-A", new MicroPdf417Options { Columns = 1 });
        #endregion
        Assert.Equal(55, part.Modules.Width);
        Assert.Equal(38, narrow.Modules.Width);
    }

    [Fact]
    public void MakeMaxiCode()
    {
        #region barcode-maxicode
        // A carrier's message in mode 2: the [)> header, then the parcel data; a US ZIP+4, the country (840) and the class of
        // service go in the primary message.
        string message = "[)>\u001E01\u001D961Z00004951\u001DUPSN\u001D06X610\u001D159\u001D1234567\u001D1/1\u001D\u001DY\u001D634 ALPHA DR\u001DPITTSBURGH\u001DPA\u001E\u0004";
        Barcode parcel = Barcode.MaxiCode(message, new MaxiCodeOptions { PostalCode = "152382802", CountryCode = 840, ServiceClass = 1 });

        // Mode 4 without postal data; mode 5 for enhanced error correction.
        Barcode note = Barcode.MaxiCode("Handle with care", new MaxiCodeOptions { Mode = 5 });

        // About an inch square at 10 pixels a module, then read back.
        using Raster<Gray8> image = parcel.ToRaster(pixelsPerModule: 10);
        BarcodeResult? read = image.ReadBarcode();
        #endregion
        Assert.True(parcel.Modules.IsHexagonal);
        Assert.Equal((30, 33), (note.Modules.Width, note.Modules.Height));
        Assert.Equal(2, read?.Version);
        Assert.StartsWith("[)>\u001E01\u001D96152382802\u001D840\u001D001\u001D1Z00004951", read?.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void MakeQrSequence()
    {
        string manifest = string.Concat(Enumerable.Range(1, 40).Select(i => $"ITEM {i:D3} QTY {i * 3} "));

        #region barcode-qr-sequence
        // One message over four QR Codes, each with its position, the count and the message's parity; level Q for each.
        IReadOnlyList<Barcode> labels = Barcode.QrSequence(manifest, 4, new QrOptions { ErrorCorrection = QrErrorCorrection.Q });
        foreach (Barcode label in labels)
        {
            using Raster<Gray8> image = label.ToRaster(pixelsPerModule: 4);
            Assert.True(image.Width >= label.Modules.Width * 4);
        }
        #endregion
        Assert.Equal(4, labels.Count);
        Assert.Equal(manifest, BarcodeResult.Join(labels.Select(Read))?.Text);
    }

    [Fact]
    public void MakePdf417Sequence()
    {
        string log = string.Concat(Enumerable.Range(1, 30).Select(i => $"2026-12-01 08:{i:D2} SENSOR {i % 4} OK; "));

        #region barcode-pdf417-sequence
        // Three Macro PDF417 segments sharing a file ID and naming the file; four data columns each.
        IReadOnlyList<Barcode> segments = Barcode.Pdf417Sequence(log, 3, new Pdf417Options { Columns = 4 },
            new MacroPdf417Options { FileId = "100200", FileName = "sensors.log" });
        #endregion
        Assert.Equal(3, segments.Count);
        BarcodeResult first = Read(segments[0]);
        Assert.Equal("100200", first.StructuredAppend?.Id);
        Assert.Equal("sensors.log", first.StructuredAppend?.FileName);
        Assert.Equal(log, BarcodeResult.Join(segments.Select(Read))?.Text);
    }

    private static BarcodeResult Read(Barcode barcode)
    {
        using Raster<Gray8> image = barcode.ToRaster(pixelsPerModule: 3);
        return image.ReadBarcode(new BarcodeReaderOptions { Formats = barcode.Format, PureBarcode = true })!;
    }

    [Fact]
    public void MakeAztec()
    {
        #region barcode-aztec
        // The smallest compact or full-range symbol with at least 23 % error correction; no quiet zone needed.
        Barcode ticket = Barcode.Aztec("EG1234 BER-MUC 2026-10-19 SEAT 12A DOE/JANE");

        // More error correction for a ticket that gets folded, or a fixed compact size.
        Barcode robust = Barcode.Aztec("EG1234 BER-MUC", new AztecOptions { ErrorCorrectionPercent = 50 });
        Barcode compact = Barcode.Aztec("EG1234", new AztecOptions { Compact = true, Layers = 2 });

        // A rune: one value from 0 to 255 in an 11 x 11 core.
        Barcode rune = Barcode.AztecRune(42);
        #endregion
        Assert.Equal(0, ticket.QuietZone);
        Assert.Equal(19, compact.Modules.Width);
        Assert.Equal(11, rune.Modules.Width);
        Assert.True(robust.Modules.Width >= 15);
    }

    [Fact]
    public void CreateFromData()
    {
        #region barcode-create
        // Labels from a table that stores each barcode's format with its data.
        (BarcodeFormat Format, string Data)[] rows =
        [
            (BarcodeFormat.Ean13, "590123412345"),
            (BarcodeFormat.Code128, "SHIP-0042"),
            (BarcodeFormat.Qr, "https://inexin.github.io/Egami/"),
        ];

        foreach ((BarcodeFormat format, string data) in rows)
        {
            Barcode barcode = Barcode.Create(format, data);
            using Raster<Gray8> image = barcode.ToRaster(pixelsPerModule: 3);
        }
        #endregion
        Assert.Equal(BarcodeFormat.Qr, Barcode.Create(BarcodeFormat.Qr, "x").Format);
    }

    [Fact]
    public void LabelWithQrAndText()
    {
        Font font = new(Typeface.FromFile(FontFile), 18);
        #region barcode-label
        // A 600 x 300 label: a QR code on the left, the address beside it.
        using Raster<Rgba8> label = Raster.Create(600, 300, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = label.CreateCanvas())
        {
            canvas.DrawBarcode(Barcode.Qr("https://example.com/track/4711"), new RectF(20, 20, 260, 260), Rgba8.Black);
            canvas.DrawText("Parcel 4711", new Vector2(300, 80), font, Rgba8.Black);
            canvas.DrawText("Track at example.com", new Vector2(300, 120), font, Rgba8.Black);
        }
        #endregion
        Assert.Equal(Rgba8.White, label.GetPixel(10, 10));
    }

    [Fact]
    public void RmqrOnNarrowLabel()
    {
        #region barcode-rmqr-label
        // A strip 72 pixels high: a 7-module-high rMQR code at 6 pixels a module, quiet zone included, then read back.
        Barcode code = Barcode.Rmqr("CABLE 07-A12", new RmqrOptions { Size = RmqrSize.R7x59 });
        using Raster<Gray8> strip = Raster.Create(400, 72, new Gray8(255));
        using (RasterCanvas<Gray8> canvas = strip.CreateCanvas())
        {
            canvas.DrawBarcode(code, new Vector2(10, 3), moduleSize: 6, Rgba8.Black);
        }

        BarcodeResult? read = strip.ReadBarcode();
        #endregion
        Assert.Equal("CABLE 07-A12", read?.Text);
        Assert.Equal(BarcodeFormat.Rmqr, read?.Format);
    }

    [Fact]
    public void SaveAsSvg()
    {
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"egami-doc-{Guid.NewGuid():N}.svg");
        try
        {
            #region barcode-svg
            // The symbol as one path, 4 units a module, drawn on Egami.Svg's canvas over a white quiet zone.
            Barcode barcode = Barcode.DataMatrix("PN 4711-0815");
            Path path = barcode.ToPath(moduleSize: 4);
            float width = (barcode.Modules.Width + (2 * barcode.QuietZone)) * 4, height = (barcode.Modules.Height + (2 * barcode.QuietZone)) * 4;
            using (FileStream stream = File.Create(file))
            using (var canvas = new Egami.Svg.SvgCanvas(stream, width, height))
            {
                canvas.FillRect(new RectF(0, 0, width, height), Rgba8.White);
                canvas.FillPath(path, Rgba8.Black);
            }
            #endregion
            Assert.Contains("<path", File.ReadAllText(file), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void ShippingLabel()
    {
        Font font = new(Typeface.FromFile(FontFile), 8);
        var recorder = new PictureRecorder(new RectF(0, 0, 288, 432));
        Canvas page = recorder;
        #region barcode-shipping
        // A 4 x 6 inch label in points: an SSCC as GS1-128 at 0.5 mm a module with its text, and a GS1 Data Matrix.
        float module = 0.5f / 25.4f * 72;
        Barcode sscc = Barcode.Gs1Code128("(00)106141411234567897");
        page.DrawBarcode(sscc, new Vector2(18, 300), module, Rgba8.Black, new BarcodeDrawOptions { Font = font });
        page.DrawBarcode(Barcode.DataMatrix(Gs1.Parse("(01)09501101530003(10)AB12")), new RectF(18, 18, 100, 100), Rgba8.Black);
        #endregion
        Assert.True(recorder.Finish().CallCount >= 3);
    }

    [Fact]
    public void ReadBarcodes()
    {
        using Raster<Gray8> scan = Barcode.Qr("https://inexin.github.io/Egami/").ToRaster(pixelsPerModule: 4);
        #region barcode-read
        // Every barcode in the image, of any format.
        foreach (BarcodeResult result in scan.ReadBarcodes())
        {
            Console.WriteLine($"{result.Format}: {result.Text} at {result.Corners[0]}");
        }
        #endregion
        Assert.Single(scan.ReadBarcodes());
    }

    [Fact]
    public void ReadWithOptions()
    {
        using Raster<Gray8> label = Barcode.DataMatrix(Gs1.Parse("(01)09501101530003(10)AB12")).ToRaster(pixelsPerModule: 4);
        #region barcode-read-options
        // Only the formats you expect, searched harder; a rendered barcode can skip the search.
        BarcodeResult? result = label.ReadBarcode(new BarcodeReaderOptions
        {
            Formats = BarcodeFormat.DataMatrix | BarcodeFormat.Qr,
            Effort = 7,
        });

        if (result?.Gs1 is { } elements)
        {
            foreach (Gs1ElementString element in elements)
            {
                Console.WriteLine($"{element.Title}: {element.Value}");
            }
        }

        BarcodeResult? rendered = label.ReadBarcode(new BarcodeReaderOptions { PureBarcode = true });
        #endregion
        Assert.Equal("(01)09501101530003(10)AB12", result?.Text);
        Assert.NotNull(rendered);
    }

    [Fact]
    public void ReadMany()
    {
        using Raster<Gray8> page = Raster.Create(900, 400, new Gray8(255));
        using (RasterCanvas<Gray8> canvas = page.CreateCanvas())
        {
            canvas.DrawBarcode(Barcode.Qr("Parcel 1"), new RectF(30, 60, 260, 260), Rgba8.Black);
            canvas.DrawBarcode(Barcode.DataMatrix("Parcel 2"), new RectF(330, 70, 240, 240), Rgba8.Black);
            canvas.DrawBarcode(Barcode.Aztec("Parcel 3"), new RectF(610, 60, 260, 260), Rgba8.Black);
        }

        #region barcode-read-many
        // All symbols on a page, top to bottom and left to right, each once; at most four threads.
        IReadOnlyList<BarcodeResult> parcels = page.ReadBarcodes(new BarcodeReaderOptions
        {
            Context = EgamiContext.Default with { MaxParallelism = 4 },
        });
        foreach (BarcodeResult parcel in parcels)
        {
            Console.WriteLine($"{parcel.Text} (inverted: {parcel.Inverted}, mirrored: {parcel.Mirrored})");
        }
        #endregion
        Assert.Equal(["Parcel 1", "Parcel 2", "Parcel 3"], parcels.Select(p => p.Text));
    }

    [Fact]
    public void ReadSequence()
    {
        using Raster<Rgba8> sheet = Raster.Create(980, 280, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = sheet.CreateCanvas())
        {
            IReadOnlyList<Barcode> symbols = Barcode.QrSequence("Shipment 88213: 14 pallets, 3 trucks, dock 7, arriving 06:40.", 3);
            for (int i = 0; i < symbols.Count; i++)
            {
                canvas.DrawBarcode(symbols[2 - i], new RectF(30 + (i * 320), 30, 220, 220), Rgba8.Black);
            }
        }

        #region barcode-read-sequence
        // Each part reads as its own result with its place in the sequence; Join puts a complete set back together in order
        // (null while a part is missing).
        IReadOnlyList<BarcodeResult> parts = sheet.ReadBarcodes(new BarcodeReaderOptions { Formats = BarcodeFormat.Qr });
        foreach (BarcodeResult part in parts)
        {
            Console.WriteLine($"part {part.StructuredAppend?.Position + 1} of {part.StructuredAppend?.Count}: {part.Text}");
        }

        BarcodeResult? shipment = BarcodeResult.Join(parts);
        Console.WriteLine(shipment?.Text ?? "incomplete");
        #endregion
        Assert.Equal("Shipment 88213: 14 pallets, 3 trucks, dock 7, arriving 06:40.", shipment?.Text);
        Assert.Null(BarcodeResult.Join(parts.Take(2)));
    }

    [Fact]
    public void ReadLuminance()
    {
        using Raster<Gray8> frame = Barcode.Qr("Y plane").ToRaster(pixelsPerModule: 4);
        int width = frame.Width, height = frame.Height, stride = width + 32;
        byte[] yPlane = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(frame.Row(y)).CopyTo(yPlane.AsSpan(y * stride));
        }

        #region barcode-read-luminance
        // A camera frame's Y plane (8-bit luminance, rows padded to the stride), read in place.
        BarcodeResult? code = BarcodeReader.ReadBarcode(yPlane, width, height, stride);
        #endregion
        Assert.Equal("Y plane", code?.Text);
    }

    [Fact]
    public void ReadDetails()
    {
        using Raster<Gray8> label = Barcode.Qr("ORDER-1180042", new QrOptions { Version = 3, ErrorCorrection = QrErrorCorrection.H }).ToRaster(pixelsPerModule: 4);
        #region barcode-read-details
        // What kind of symbol it was: version, error correction level and size in modules, where the symbology has them.
        BarcodeResult? code = label.ReadBarcode();
        if (code is { Version: int version, ErrorLevel: string level, SymbolSize: Size size })
        {
            Console.WriteLine($"{code.Format} version {version}-{level}, {size.Width} x {size.Height} modules");
        }
        #endregion
        Assert.Equal(3, code?.Version);
        Assert.Equal("H", code?.ErrorLevel);
        Assert.Equal(new Size(29, 29), code?.SymbolSize);
    }

    [Fact]
    public void ReadGs1()
    {
        using Raster<Gray8> label = Barcode.Gs1Code128("(01)09501101530003(17)261231(10)AB12").ToRaster(pixelsPerModule: 3);
        #region barcode-read-gs1
        // A GS1-128 label: the element strings by AI, and the text with the AIs in parentheses.
        BarcodeResult? code = label.ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.Code128 });
        string? expiry = code?.Gs1?.FirstOrDefault(e => e.Ai == "17")?.Value;   // "261231"
        string? batch = code?.Gs1?.FirstOrDefault(e => e.Ai == "10")?.Value;    // "AB12"
        #endregion
        Assert.Equal("261231", expiry);
        Assert.Equal("AB12", batch);
        Assert.Equal("(01)09501101530003(17)261231(10)AB12", code?.Text);
    }

    [Fact]
    public void CheckPrint()
    {
        using Raster<Gray8> photo = Barcode.Ean13("978020137962").ToRaster(pixelsPerModule: 4);
        photo.Apply(o => o.Blur(0.8f), TestContext.Current.CancellationToken);
        #region barcode-print-check
        // Egami's own print check of each barcode, 0.0 to 4.0. It is not an ISO grade and proves no compliance.
        foreach (BarcodePrintCheck check in photo.CheckBarcodePrint())
        {
            if (check.Score is not double score)
            {
                Console.WriteLine($"{check.Barcode.Text}: no score, {check.Issue}");
                continue;
            }

            Console.WriteLine($"{check.Barcode.Text}: {score:F1}, lowest {check.Lowest?.ToString() ?? "none"}");
            foreach (BarcodePrintMeasurement measurement in check.Measurements)
            {
                Console.WriteLine($"  {measurement.Parameter}: {measurement.Value:F1} scores {measurement.Score:F1}");
            }
        }
        #endregion
        Assert.NotEmpty(photo.CheckBarcodePrint());
    }

    [Fact]
    public void CheckPrintOfA2DSymbol()
    {
        using Raster<Gray8> label = Barcode.Qr("https://example.com/item/42").ToRaster(pixelsPerModule: 6);
        for (int y = 0; y < label.Height; y++)
        {
            foreach (ref Gray8 pixel in label.Row(y))
            {
                pixel = new Gray8((byte)(pixel.L == 0 ? 30 : 235));
            }
        }

        var growth = new List<double>();
        #region barcode-print-check-2d
        // Only QR Code and Data Matrix. A 2D symbol is measured as a whole: look a measurement up by its parameter.
        IReadOnlyList<BarcodePrintCheck> symbols = label.CheckBarcodePrint(new BarcodePrintCheckOptions
        {
            Reader = new BarcodeReaderOptions { Formats = BarcodeFormat.Qr | BarcodeFormat.DataMatrix },
        });
        foreach (BarcodePrintCheck symbol in symbols)
        {
            Console.WriteLine($"{symbol.Barcode.Format}: {symbol.Score:F1}, lowest {symbol.Lowest?.ToString() ?? "none"}");
            foreach (BarcodePrintMeasurement m in symbol.Measurements.Where(m => m.Parameter == BarcodePrintParameter.PrintGrowth))
            {
                Console.WriteLine($"  dark modules {m.Value:+0;-0;0} % of a module off");
                growth.Add(m.Value);
            }
        }
        #endregion
        Assert.NotNull(Assert.Single(symbols).Score);
        Assert.Single(growth);
    }

    [Fact]
    public void CheckPrintOfADrawing()
    {
        #region barcode-print-check-drawing
        // A drawing straight from software is pure black on white: say it is meant to be, or it gets no score.
        using Raster<Gray8> drawing = Barcode.DataMatrix("0123456789").ToRaster(pixelsPerModule: 8);
        BarcodePrintCheck asItIs = drawing.CheckBarcodePrint()[0];   // No score: Issue is Clipped.
        BarcodePrintCheck accepted = drawing.CheckBarcodePrint(new BarcodePrintCheckOptions { AcceptClipped = true })[0];
        #endregion
        Assert.Equal(BarcodePrintIssue.Clipped, asItIs.Issue);
        Assert.Equal(4.0, accepted.Score);
    }

    [Fact]
    public void CheckPrintWithOptions()
    {
        using Raster<Gray8> frame = Barcode.Ean13("978020137962").ToRaster(pixelsPerModule: 4);
        for (int y = 0; y < frame.Height; y++)
        {
            foreach (ref Gray8 pixel in frame.Row(y))
            {
                pixel = new Gray8((byte)(pixel.L == 0 ? 12 : 240));
            }
        }

        #region barcode-print-check-options
        // A camera frame proportional to light, of bars 0.33 mm wide, with a gray card's white and black measured.
        frame.Metadata.ColorSpace = ColorSpaceHint.Linear;
        IReadOnlyList<BarcodePrintCheck> checks = frame.CheckBarcodePrint(new BarcodePrintCheckOptions
        {
            BarWidthMillimeters = 0.33,
            Edition = BarcodePrintEdition.Edition2016, // The default; Edition2025 takes the 2025 rules.
            Calibration = new BarcodePrintCalibration(WhiteValue: 240, WhiteReflectance: 0.89, BlackValue: 12, BlackReflectance: 0.04),
        });
        #endregion
        Assert.Equal(BarcodePrintIssue.None, Assert.Single(checks).Issue);
    }
}
