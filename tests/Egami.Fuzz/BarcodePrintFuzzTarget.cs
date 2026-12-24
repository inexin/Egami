using Egami.Barcodes;
using Egami.Barcodes.Matrix;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Fuzz;

/// <summary>
/// The print check's target. A 14-byte header picks a symbol (or raw pixels), how it is drawn (module size, paper and ink,
/// turn, stretch, lean) and the check's options; groups of five bytes after it paint rectangles over the picture. The check
/// must not throw, its scores must be in range, and it may not allocate far more than the picture is large.
/// </summary>
internal static class BarcodePrintFuzzTarget
{
    private const int Header = 14, Kinds = 14;

    public static void Run(byte[] data)
    {
        if (data.Length < Header)
        {
            return;
        }

        int flags = data[1];
        using Raster<Gray8> picture = data[0] % Kinds == Kinds - 1 ? Raw(data) : Draw(data);
        BarcodePrintCheckOptions options = Options(data);
        picture.Metadata.ColorSpace = (flags & 2) != 0 ? ColorSpaceHint.Linear : picture.Metadata.ColorSpace;

        long before = GC.GetAllocatedBytesForCurrentThread();
        IReadOnlyList<BarcodePrintCheck> checks;
        if ((flags & 128) != 0)
        {
            using Raster<Rgba8> color = picture.As<Rgba8>();
            checks = color.CheckBarcodePrint(options);
        }
        else
        {
            checks = picture.CheckBarcodePrint(options);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        if (allocated > (64L << 20) + (64L * picture.Width * picture.Height))
        {
            throw new InvalidOperationException($"The check of {picture.Width}x{picture.Height} allocated {allocated} bytes.");
        }

        foreach (BarcodePrintCheck check in checks)
        {
            Verify(check);
        }
    }

    private static void Verify(BarcodePrintCheck check)
    {
        static bool InRange(double score) => score is >= 0 and <= 4;
        bool scored = check.Score is double total && InRange(total);
        if (scored != (check.Issue == BarcodePrintIssue.None) || (check.Score is not null && !scored)
            || !double.IsFinite(check.BarWidth) || !double.IsFinite(check.SpotDiameter)
            || check.ScanLines.Count is not (0 or 10))
        {
            throw new InvalidOperationException($"Bad result: {check.Score}, {check.Issue}, bar {check.BarWidth}, spot {check.SpotDiameter}.");
        }

        foreach (BarcodePrintMeasurement m in check.Measurements.Concat(check.ScanLines.SelectMany(line => line.Measurements)))
        {
            if (!InRange(m.Score) || !double.IsFinite(m.Value))
            {
                throw new InvalidOperationException($"Bad measurement: {m.Parameter} {m.Value} scores {m.Score}.");
            }
        }
    }

    private static BarcodePrintCheckOptions Options(byte[] data)
    {
        int flags = data[1];

        // 2^-16 to 2^16, and the ends of the range a double has.
        static double Size(byte b) => b == 0 ? double.Epsilon : b == 255 ? double.MaxValue : Math.Pow(2, (b - 128) / 8.0);
        BarcodePrintCalibration? calibration = null;
        if ((flags & 8) != 0 && data[10] != data[11])
        {
            double white = (1 + data[12]) / 256.0;
            calibration = new BarcodePrintCalibration(Math.Max(data[10], data[11]), white, Math.Min(data[10], data[11]), white * data[13] / 256.0);
        }

        return new BarcodePrintCheckOptions
        {
            AcceptClipped = (flags & 1) != 0,
            Edition = (flags & 4) != 0 ? BarcodePrintEdition.Edition2025 : BarcodePrintEdition.Edition2016,
            Calibration = calibration,
            BarWidthMillimeters = (flags & 16) != 0 ? Size(data[8]) : null,
            DotsPerInch = (flags & 32) != 0 ? Size(data[9]) : null,
            Reader = new BarcodeReaderOptions
            {
                Effort = (data[2] >> 3) % 11,
                Region = (flags & 64) != 0 ? new Rect(data[12], data[13], 1 + (data[10] * 4), 1 + (data[11] * 4)) : null,
                Context = new EgamiContext { MaxParallelism = 1 },
            },
        };
    }

    /// <summary>The bytes after the header as the pixels of a picture whose width the header's third and fourth say.</summary>
    private static Raster<Gray8> Raw(byte[] data)
    {
        int width = 1 + ((data[3] | (data[4] << 8)) % 512);
        int height = Math.Clamp((data.Length - Header) / width, 1, 512);
        Raster<Gray8> picture = Raster.Create<Gray8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Gray8> row = picture.Row(y);
            for (int x = 0; x < width; x++)
            {
                int at = Header + (y * width) + x;
                row[x] = new Gray8(at < data.Length ? data[at] : (byte)255);
            }
        }

        return picture;
    }

    private static Raster<Gray8> Draw(byte[] data)
    {
        Barcode barcode = (data[0] % Kinds) switch
        {
            0 => Barcode.Ean13("978020137962"),
            1 => Barcode.Code128("Egami 42"),
            2 => Barcode.Gs1Code128("(01)09501101530003(10)AB12"),
            3 => Barcode.Itf14("1540014128876"),
            4 => Barcode.Code39("EGAMI-42"),
            5 => Barcode.Code93("EGAMI 42"),
            6 => Barcode.Codabar("40156"),
            7 => Barcode.DataBar("0950110153000", new DataBarOptions { Kind = (DataBarKind)(data[3] & 3) }),
            8 => Barcode.UpcE("01234565"),
            9 => Barcode.Qr("Egami print check", new QrOptions { ErrorCorrection = (QrErrorCorrection)(data[3] & 3) }),
            10 => Barcode.Qr(new string('7', 200), new QrOptions { Version = 7 + (data[3] % 8) }),
            11 => Barcode.MicroQr("12345"),
            _ => Barcode.DataMatrix("Egami 42", new DataMatrixOptions { Shape = (DataMatrixShape)(data[3] % 3) }),
        };

        using Raster<Gray8> drawn = barcode.ToRaster(pixelsPerModule: 1 + (data[2] & 7));
        byte paper = data[3], ink = data[4];

        // Turned by quarters and up to 16 degrees more, stretched across by 0.75 to 1.25 and leaned, about the middle.
        double angle = (((data[5] & 3) * 90) + ((sbyte)(data[5] & 0xFC) / 8.0)) * Math.PI / 180;
        double stretch = data[6] == 0 ? 1 : 0.75 + (data[6] / 512.0), lean = (sbyte)data[7] / 1024.0;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        double w = drawn.Width * stretch, h = drawn.Height;
        int width = Math.Max(1, (int)Math.Round((Math.Abs(w * cos) + Math.Abs(h * sin)) * (1 + Math.Abs(lean))));
        int height = Math.Max(1, (int)Math.Round(Math.Abs(w * sin) + Math.Abs(h * cos)));
        Raster<Gray8> picture = Raster.Create<Gray8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Gray8> row = picture.Row(y);
            double dy = y + 0.5 - (height / 2.0);
            for (int x = 0; x < width; x++)
            {
                double dx = x + 0.5 - (width / 2.0) - (lean * dy);
                int u = (int)Math.Floor((((dx * cos) + (dy * sin)) / stretch) + (drawn.Width / 2.0));
                int v = (int)Math.Floor((dy * cos) - (dx * sin) + (drawn.Height / 2.0));
                bool dark = u >= 0 && v >= 0 && u < drawn.Width && v < drawn.Height && drawn.Row(v)[u].L < 128;
                row[x] = new Gray8(dark ? ink : paper);
            }
        }

        for (int at = Header; at + 5 <= data.Length && at < Header + (5 * 64); at += 5)
        {
            int left = data[at] * width / 256, top = data[at + 1] * height / 256;
            int right = Math.Min(width, left + 1 + (data[at + 2] * width / 1024)), bottom = Math.Min(height, top + 1 + (data[at + 3] * height / 1024));
            for (int y = top; y < bottom; y++)
            {
                picture.Row(y)[left..right].Fill(new Gray8(data[at + 4]));
            }
        }

        return picture;
    }
}
