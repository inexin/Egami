namespace Egami.Formats.Jxl;

/// <summary>How a lossy JPEG XL file codes its color (see <see cref="JxlWriterOptions.LossyMode"/>).</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Jxl.cs" region="save-lossy-rgb"/>
/// </example>
public enum JxlLossyMode
{
    /// <summary>
    /// VarDCT in XYB, tuned to what the eye sees (adaptive quantization, Gaborish, the edge-preserving filter), as cjxl codes
    /// lossy files by default: the smallest files for photos at a given look. The decoder gives the colors back in the file's
    /// color space, through XYB. A CMYK raster (<c>Cmyk8</c> or <c>Cmyk16</c> with a CMYK ICC profile) is the exception: its inks
    /// are coded as they are, as <see cref="Rgb"/> does, in files that are not progressive, with the CMYK profile even when <see cref="WriterOptions.StripMetadata"/> is set.
    /// </summary>
    Perceptual,

    /// <summary>
    /// VarDCT on the raster's own samples in its own color space (no XYB, the ICC profile kept as it is), tuned for the mean
    /// squared error rather than the look: one quantization step everywhere, no Gaborish, no edge-preserving filter, and fully
    /// transparent pixels keep their color. As cjxl --disable_perceptual_optimizations writes. For science and measurement
    /// data, images in unusual color spaces and pipelines that check PSNR.
    /// </summary>
    Rgb,

    /// <summary>
    /// Lossy Modular on the raster's own integer samples (no XYB): a YCoCg color transform, the squeeze into a resolution
    /// pyramid and quantized residuals, as cjxl -m --disable_perceptual_optimizations writes. A partial file shows the whole
    /// image at a lower resolution. Floating-point rasters are refused.
    /// </summary>
    Modular,
}
