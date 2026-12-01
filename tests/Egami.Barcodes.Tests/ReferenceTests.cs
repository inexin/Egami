using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Egami.Pixels;

namespace Egami.Barcodes.Tests;

/// <summary>
/// The cases in tests/reference/barcodes/cases.json: Egami's modules equal zint's (zint-grids.json), and zxing-cpp read Egami's
/// rendering of the same modules back as the case's text (zxing-readback.json). tools/make-barcode-references.py makes both.
/// </summary>
public class ReferenceTests
{
    private static readonly Lazy<JsonElement[]> s_cases = new(() =>
        [.. Load("cases.json").GetProperty("cases").EnumerateArray()]);

    /// <summary>The factories the cases may name; cases for others are not run yet.</summary>
    private static readonly HashSet<string> s_calls = ["Code128", "Gs1_128", "Code39", "Code93", "Codabar", "DataBar", "DataBarLimited", "DataBarExpanded", "Itf", "Itf14", "Ean13", "Ean8", "UpcA", "UpcE", "Qr", "QrGs1", "MicroQr", "Rmqr", "RmqrGs1", "DataMatrix", "DataMatrixGs1", "Pdf417", "MicroPdf417", "QrSequence", "Pdf417Sequence", "MaxiCode", "Aztec", "AztecRune", "JapanPost", "RoyalMail", "Kix", "IntelligentMail", "AustraliaPost"];

    public static TheoryData<string> Cases =>
        [.. s_cases.Value.Where(c => s_calls.Contains(c.GetProperty("call").GetString()!) && ReadBack(c)).Select(c => c.GetProperty("name").GetString()!)];

    /// <summary>The cases zint encodes too; for the others only the read-back is checked.</summary>
    public static TheoryData<string> ZintCases =>
        [.. s_cases.Value.Where(c => s_calls.Contains(c.GetProperty("call").GetString()!) && c.TryGetProperty("zint", out _)).Select(c => c.GetProperty("name").GetString()!)];

    /// <summary>The names of the cases for one factory.</summary>
    internal static IEnumerable<string> Names(string call) =>
        s_cases.Value.Where(c => c.GetProperty("call").GetString() == call).Select(c => c.GetProperty("name").GetString()!);

    private static string Folder => System.IO.Path.Combine(TestFiles.Root, "tests", "reference", "barcodes");

    [Theory]
    [MemberData(nameof(ZintCases))]
    public void ModulesEqualZints(string name)
    {
        JsonElement test = Case(name);
        Barcode barcode = Make(test);
        JsonElement zint = Load("zint-grids.json").GetProperty(name);
        if (zint.TryGetProperty("versions", out JsonElement versions))
        {
            // QR: masks may differ, so the version and level are compared. Without a level, Egami takes M's version and raises
            // the level while that version holds (design question 9); zint, given a level, does not raise it.
            (int version, char level) = QrVersionAndLevel(barcode.Modules);
            string? asked = test.TryGetProperty("options", out JsonElement o) ? Text(o, "level") : null;
            char expectedLevel = asked?[0] ?? "HQM".First(l => versions.GetProperty(l.ToString()).GetInt32() == versions.GetProperty("M").GetInt32());
            Assert.Equal(versions.GetProperty((asked ?? "M")).GetInt32(), version);
            Assert.Equal(expectedLevel, level);
            return;
        }

        if (test.GetProperty("call").GetString() == "Pdf417Sequence")
        {
            // zint compacts text its own way (and picks other shapes), so its Macro PDF417 parts are read instead: the same
            // text, index, count and file ID as the case wrote.
            JsonElement structapp = test.GetProperty("zint").GetProperty("structapp");
            BarcodeResult part = ReadZint(zint, BarcodeFormat.Pdf417);
            Assert.Equal(test.GetProperty("text").GetString(), part.Text);
            Assert.Equal(structapp[0].GetInt32() - 1, part.StructuredAppend!.Position);
            Assert.Equal(structapp[1].GetInt32(), part.StructuredAppend.Count);
            Assert.Equal(structapp[2].GetString(), part.StructuredAppend.Id);
            Assert.Equal(barcode.ToRaster(3).ReadBarcode(new BarcodeReaderOptions { Formats = BarcodeFormat.Pdf417, PureBarcode = true })!.StructuredAppend, part.StructuredAppend);
            return;
        }

        if (barcode.Format == BarcodeFormat.MicroPdf417)
        {
            // zint's grid gives each row once; Egami's repeats each for its height (twice the module width).
            Assert.Equal(zint.GetProperty("width").GetInt32(), barcode.Modules.Width);
            Assert.Equal(string.Join('\n', zint.GetProperty("modules").EnumerateArray().Select(r => r.GetString())), string.Join('\n', Collapse(Grid(barcode.Modules).TrimEnd('\n').Split('\n'))));
            return;
        }

        if (barcode.Format is BarcodeFormat.DataBar or BarcodeFormat.DataBarLimited or BarcodeFormat.DataBarExpanded)
        {
            // zint starts a DataBar row with its guard's space (and ends Limited with one), which Egami's linear symbols leave
            // to the quiet zone; zint's stacked grids give each row once, Egami's repeat each for its height.
            string[] rows = [.. zint.GetProperty("modules").EnumerateArray().Select(r => r.GetString()!)];
            if (barcode.Modules.IsLinear)
            {
                Assert.Single(rows);
                Assert.Equal(rows[0].Trim('0'), Row(barcode.Modules));
            }
            else
            {
                Assert.Equal(zint.GetProperty("width").GetInt32(), barcode.Modules.Width);
                Assert.Equal(string.Join('\n', rows), string.Join('\n', Collapse(Grid(barcode.Modules).TrimEnd('\n').Split('\n'))));
            }

            return;
        }

        if ((barcode.Format & BarcodeFormat.Postal) != 0)
        {
            // zint's grid has a row per part (ascender, tracker, descender); Egami's has several, as tall as its standard asks.
            string[] egami = Grid(barcode.Modules).TrimEnd('\n').Split('\n');
            int extender = barcode.Format is BarcodeFormat.RoyalMail or BarcodeFormat.Kix or BarcodeFormat.AustraliaPost ? 3 : 2;
            Assert.Equal(zint.GetProperty("width").GetInt32(), barcode.Modules.Width);
            Assert.Equal(string.Join('\n', zint.GetProperty("modules").EnumerateArray().Select(r => r.GetString())), string.Join('\n', egami[0], egami[extender], egami[^1]));
            Assert.All(egami.Index(), r => Assert.Equal(r.Index < extender ? egami[0] : r.Index < egami.Length - extender ? egami[extender] : egami[^1], r.Item));
            Assert.Equal(test.GetProperty("text").GetString(), barcode.HumanReadableText);
            return;
        }

        // zint ends a Codabar symbol with the narrow gap that follows each character; Egami's linear symbols end with a bar.
        int trailing = barcode.Format == BarcodeFormat.Codabar ? 1 : 0;
        Assert.Equal(zint.GetProperty("width").GetInt32() - trailing, barcode.Modules.Width);
        if (!barcode.Modules.IsLinear)
        {
            Assert.Equal(string.Join('\n', zint.GetProperty("modules").EnumerateArray().Select(r => r.GetString())), Grid(barcode.Modules).TrimEnd('\n'));
            return;
        }

        string row = zint.GetProperty("modules")[0].GetString()!;
        Assert.Equal(row[..^trailing], Row(barcode.Modules));
    }

    /// <summary>Reads zint's grid drawn 3 pixels a module, each row 3 modules tall, with a 2-module quiet zone.</summary>
    private static BarcodeResult ReadZint(JsonElement zint, BarcodeFormat format)
    {
        string[] rows = [.. zint.GetProperty("modules").EnumerateArray().Select(r => r.GetString()!)];
        const int Scale = 3, Height = 3, Quiet = 2;
        using Raster<Gray8> image = Raster.Create((rows[0].Length + (2 * Quiet)) * Scale, ((rows.Length * Height) + (2 * Quiet)) * Scale, new Gray8(255));
        for (int y = 0; y < image.Height; y++)
        {
            int row = (y / Scale) - Quiet;
            if (row < 0 || row >= rows.Length * Height)
            {
                continue;
            }

            Span<Gray8> line = image.Row(y);
            for (int x = 0; x < image.Width; x++)
            {
                int column = (x / Scale) - Quiet;
                if (column >= 0 && column < rows[0].Length && rows[row / Height][column] == '1')
                {
                    line[x] = new Gray8(0);
                }
            }
        }

        return image.ReadBarcode(new BarcodeReaderOptions { Formats = format, PureBarcode = true })
            ?? throw new InvalidOperationException("zint's symbol did not read.");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ZxingReadTheseModules(string name)
    {
        JsonElement test = Case(name);
        JsonElement read = Load("zxing-readback.json").GetProperty(name);
        Assert.Equal(Hash(Make(test).Modules), read.GetProperty("grid").GetString());
        string expected = (test.TryGetProperty("read", out JsonElement r) ? r : test.GetProperty("text")).GetString()!;
        Assert.Equal(expected, read.GetProperty("text").GetString());
        if (test.TryGetProperty("zint", out JsonElement zint) && zint.TryGetProperty("structapp", out JsonElement structapp))
        {
            // zxing-cpp's index (from 0), count and ID for a structured append part.
            JsonElement sequence = read.GetProperty("sequence");
            Assert.Equal(structapp[0].GetInt32() - 1, sequence[0].GetInt32());
            Assert.Equal(structapp[1].GetInt32(), sequence[1].GetInt32());
            Assert.Equal(structapp[2].GetString(), sequence[2].GetString());
        }
    }

    /// <summary>Writes each case as a PNG and its grid as text, for tools/make-barcode-references.py; does nothing otherwise.</summary>
    [Fact]
    public void WriteImages()
    {
        string? folder = Environment.GetEnvironmentVariable("EGAMI_BARCODE_IMAGES");
        if (folder is null)
        {
            return;
        }

        foreach (JsonElement test in s_cases.Value.Where(c => s_calls.Contains(c.GetProperty("call").GetString()!) && ReadBack(c)))
        {
            string name = test.GetProperty("name").GetString()!;
            Barcode barcode = Make(test);
            using Raster<Gray8> image = barcode.ToRaster(3);
            image.Save(System.IO.Path.Combine(folder, name + ".png"));
            File.WriteAllText(System.IO.Path.Combine(folder, name + ".grid"), Grid(barcode.Modules));
        }
    }

    /// <summary>Makes a case's barcode with the factory and options it names.</summary>
    internal static Barcode Make(JsonElement test)
    {
        string data = test.GetProperty("data").GetString()!;
        JsonElement options = test.TryGetProperty("options", out JsonElement o) ? o : default;
        return test.GetProperty("call").GetString() switch
        {
            "Code128" => Barcode.Code128(data),
            "Gs1_128" => Barcode.Gs1Code128(data),
            "Code39" => Barcode.Code39(data, new Code39Options { CheckDigit = Flag(options, "checkDigit") }),
            "Code93" => Barcode.Code93(data, new Code93Options { FullAscii = Flag(options, "fullAscii") ? true : null }),
            "Codabar" => Barcode.Codabar(data, new CodabarOptions
            {
                Start = Text(options, "start")?[0] ?? 'A',
                Stop = Text(options, "stop")?[0] ?? 'A',
                CheckDigit = Flag(options, "checkDigit"),
                WideRatio = Number(options, "wideRatio"),
            }),
            "DataBar" => Barcode.DataBar(data, new DataBarOptions { Kind = Text(options, "kind") is string kind ? Enum.Parse<DataBarKind>(kind) : default }),
            "DataBarLimited" => Barcode.DataBarLimited(data),
            "DataBarExpanded" => Barcode.DataBarExpanded(data, new DataBarExpandedOptions { SegmentsPerRow = Number(options, "segmentsPerRow") }),
            "Itf" => Barcode.Itf(data),
            "Itf14" => Barcode.Itf14(data),
            "Ean13" => Barcode.Ean13(data, new EanUpcOptions { AddOn = Text(options, "addOn") }),
            "Ean8" => Barcode.Ean8(data, new EanUpcOptions { AddOn = Text(options, "addOn") }),
            "UpcA" => Barcode.UpcA(data, new EanUpcOptions { AddOn = Text(options, "addOn") }),
            "UpcE" => Barcode.UpcE(data, new EanUpcOptions { AddOn = Text(options, "addOn") }),
            "Qr" => Barcode.Qr(data, new QrOptions { ErrorCorrection = Text(options, "level") is string level ? Enum.Parse<QrErrorCorrection>(level) : null }),
            "QrGs1" => Barcode.Qr(Gs1.Parse(data)),
            "QrSequence" => Barcode.QrSequence(data, Number(options, "count")!.Value, new QrOptions
            {
                ErrorCorrection = Enum.Parse<QrErrorCorrection>(Text(options, "level")!),
                Mask = Number(options, "mask"),
            })[Number(options, "part")!.Value],
            "Pdf417Sequence" => Barcode.Pdf417Sequence(data, Number(options, "count")!.Value, new Pdf417Options
            {
                Columns = Number(options, "columns"),
                ErrorLevel = Number(options, "level"),
            }, new MacroPdf417Options { FileId = Text(options, "fileId") })[Number(options, "part")!.Value],
            "MicroQr" => Barcode.MicroQr(data, new MicroQrOptions
            {
                ErrorCorrection = Text(options, "level") is string microLevel ? Enum.Parse<QrErrorCorrection>(microLevel) : QrErrorCorrection.L,
                MinVersion = Number(options, "minVersion"),
                RaiseErrorCorrection = options.ValueKind != JsonValueKind.Object || !options.TryGetProperty("raise", out JsonElement raise) || raise.GetBoolean(),
            }),
            "Rmqr" => Barcode.Rmqr(data, new RmqrOptions
            {
                ErrorCorrection = Text(options, "level") is string rmqrLevel ? Enum.Parse<QrErrorCorrection>(rmqrLevel) : QrErrorCorrection.M,
                Size = Text(options, "size") is string size ? Enum.Parse<RmqrSize>(size) : null,
            }),
            "RmqrGs1" => Barcode.Rmqr(Gs1.Parse(data)),
            "DataMatrix" => Barcode.DataMatrix(data, Text(options, "shape") switch
            {
                "Any" => new DataMatrixOptions { Shape = DataMatrixShape.Any },
                "AnyWithDmre" => new DataMatrixOptions { Shape = DataMatrixShape.Any, AllowDmre = true },
                _ => null,
            }),
            "DataMatrixGs1" => Barcode.DataMatrix(Gs1.Parse(data)),
            "Pdf417" => Barcode.Pdf417(data, new Pdf417Options
            {
                Compact = Flag(options, "compact"),
                Columns = Number(options, "columns"),
                ErrorLevel = Number(options, "level"),
            }),
            "MicroPdf417" => Barcode.MicroPdf417(data, new MicroPdf417Options { Columns = Number(options, "columns") }),
            "MaxiCode" => Barcode.MaxiCode(data, new MaxiCodeOptions
            {
                Mode = Number(options, "mode"),
                PostalCode = Text(options, "postal"),
                CountryCode = Number(options, "country") ?? 0,
                ServiceClass = Number(options, "service") ?? 0,
            }),
            "Aztec" => Barcode.Aztec(data, new AztecOptions
            {
                Compact = options.ValueKind == JsonValueKind.Object && options.TryGetProperty("compact", out JsonElement compact) ? compact.GetBoolean() : null,
                Layers = Number(options, "layers"),
                ErrorCorrectionPercent = Number(options, "percent"),
            }),
            "JapanPost" => Barcode.JapanPost(data),
            "RoyalMail" => Barcode.RoyalMail(data),
            "Kix" => Barcode.Kix(data),
            "AustraliaPost" => Barcode.AustraliaPost(data, new AustraliaPostOptions
            {
                Format = options.ValueKind == JsonValueKind.Object && options.TryGetProperty("format", out JsonElement format) ? Enum.Parse<AustraliaPostFormat>(format.GetString()!) : null,
                Encoding = options.ValueKind == JsonValueKind.Object && options.TryGetProperty("encoding", out JsonElement encoding) ? Enum.Parse<AustraliaPostEncoding>(encoding.GetString()!) : null,
            }),
            "IntelligentMail" => Barcode.IntelligentMail(data, options.ValueKind == JsonValueKind.Object && options.TryGetProperty("routing", out JsonElement routing) ? routing.GetString() : null),
            "AztecRune" => Barcode.AztecRune(int.Parse(data, System.Globalization.CultureInfo.InvariantCulture)),
            string call => throw new NotSupportedException(call),
            _ => throw new NotSupportedException(),
        };
    }

    /// <summary>Reads a QR Code's version from its size and its level from the format bits next to the top-left finder.</summary>
    internal static (int Version, char Level) QrVersionAndLevel(BarcodeModules modules)
    {
        int bits = 0;
        foreach ((int x, int y) in (ReadOnlySpan<(int, int)>)[(0, 8), (1, 8), (2, 8), (3, 8), (4, 8), (5, 8), (7, 8), (8, 8), (8, 7), (8, 5), (8, 4), (8, 3), (8, 2), (8, 1), (8, 0)])
        {
            bits = (bits << 1) | (modules[x, y] ? 1 : 0);
        }

        return ((modules.Width - 17) / 4, "MLHQ"[((bits ^ 0x5412) >> 13) & 3]);
    }

    /// <summary>Gets whether zxing-cpp reads a case back: not when it says <c>"readBack": false</c> (Japan Post).</summary>
    private static bool ReadBack(JsonElement test) => !test.TryGetProperty("readBack", out JsonElement r) || r.GetBoolean();

    internal static JsonElement Case(string name) => s_cases.Value.Single(c => c.GetProperty("name").GetString() == name);

    internal static string Grid(BarcodeModules modules)
    {
        var text = new StringBuilder();
        for (int y = 0; y < (modules.IsLinear ? 1 : modules.Height); y++)
        {
            for (int x = 0; x < modules.Width; x++)
            {
                text.Append(modules[x, y] ? '1' : '0');
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    /// <summary>The rows with each run of equal rows given once.</summary>
    private static IEnumerable<string> Collapse(string[] rows) => rows.Where((row, i) => i == 0 || row != rows[i - 1]);

    private static string Row(BarcodeModules modules) => Grid(modules).TrimEnd('\n');

    private static string Hash(BarcodeModules modules) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(Grid(modules))))[..16];

    private static JsonElement Load(string file)
    {
        using var stream = File.OpenRead(System.IO.Path.Combine(Folder, file));
        return JsonDocument.Parse(stream).RootElement.Clone();
    }

    private static string? Text(JsonElement options, string name) =>
        options.ValueKind == JsonValueKind.Object && options.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;

    private static int? Number(JsonElement options, string name) =>
        options.ValueKind == JsonValueKind.Object && options.TryGetProperty(name, out JsonElement value) ? value.GetInt32() : null;

    private static bool Flag(JsonElement options, string name) =>
        options.ValueKind == JsonValueKind.Object && options.TryGetProperty(name, out JsonElement value) && value.GetBoolean();
}
