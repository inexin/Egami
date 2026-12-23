using Egami.Barcodes.PrintCheck;
using Egami.Barcodes.Reading;
using Egami.Pixels;

namespace Egami.Barcodes;

/// <summary>
/// Checks how well barcodes in an image are printed: EAN and UPC, Code 128 and GS1-128, ITF, Code 39, Code 93, Codabar,
/// one-row GS1 DataBar, QR Code, Micro QR Code and Data Matrix. This is Egami's own print check, built from published descriptions of how verifiers work. It is not
/// an ISO/IEC 15415 or 15416 grade and proves no compliance.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-print-check"/>
/// </example>
public static class BarcodePrintChecker
{
    private const BarcodeFormat Matrix = BarcodeFormat.Qr | BarcodeFormat.MicroQr | BarcodeFormat.DataMatrix;
    private const BarcodeFormat Checked = BarcodeFormat.Linear | Matrix;

    /// <summary>
    /// Finds the barcodes as <see cref="BarcodeReader.ReadBarcodes{TPixel}"/> does and scores each from 0.0 to 4.0 in the
    /// picture's own pixels, read through a round spot in red light: a linear barcode over ten scan lines, a 2D symbol module
    /// by module.
    /// </summary>
    /// <remarks>
    /// The values of a picture are taken as sRGB unless its <see cref="Metadata.RasterMetadata.ColorSpace"/> says linear. Camera
    /// frames whose values are proportional to light often don't say so; set it, or the contrast is measured far too low.
    /// </remarks>
    /// <typeparam name="TPixel">The pixel type. The red channel is measured.</typeparam>
    /// <param name="raster">The image.</param>
    /// <param name="options">The check options, or <see langword="null"/> for <see cref="BarcodePrintCheckOptions.Default"/>.</param>
    /// <returns>One result for each barcode the reader finds, in its order; empty when it finds none.</returns>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Barcodes.cs" region="barcode-print-check"/>
    /// </example>
    public static IReadOnlyList<BarcodePrintCheck> CheckBarcodePrint<TPixel>(this Raster<TPixel> raster, BarcodePrintCheckOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        ArgumentNullException.ThrowIfNull(raster);
        options ??= BarcodePrintCheckOptions.Default;
        BarcodeReaderOptions reader = options.Reader ?? BarcodeReaderOptions.Default;
        reader = reader with { Formats = reader.Formats & Checked };
        if (reader.Formats == BarcodeFormat.None)
        {
            return [];
        }

        IReadOnlyList<BarcodeResult> found = Search.Run(LuminanceImage.From(raster, reader.Region), reader, firstOnly: false);
        if (found.Count == 0)
        {
            return [];
        }

        ReflectanceImage image = ReflectanceImage.From(raster, options.Calibration);
        double? dotsPerInch = options.DotsPerInch;
        if (dotsPerInch is null && raster.Metadata.Resolution is { Unit: not Metadata.ResolutionUnit.None } resolution)
        {
            Metadata.Resolution perInch = resolution.ToPerInch();
            double mean = (perInch.X + perInch.Y) / 2;
            dotsPerInch = mean > 0 && double.IsFinite(mean) ? mean : null;
        }

        var checks = new BarcodePrintCheck[found.Count];
        for (int i = 0; i < checks.Length; i++)
        {
            if ((found[i].Format & Matrix) != 0)
            {
                checks[i] = MatrixCheck.Run(image, found[i], options, dotsPerInch);
            }
            else
            {
                checks[i] = SymbolCheck.Run(image, found[i], options, dotsPerInch);
                checks[i].Edition = options.Edition;
            }
        }

        return checks;
    }
}
