using Egami.Formats.Extended.MacGraphics;
using Egami.Pixels;

using static Egami.Formats.Extended.Pict.EgamiFormatReading;

namespace Egami.Formats.Extended.Pict;

/// <summary>
/// MacPaint documents: 576 × 720 pixels, black on white, with or without a MacBinary wrapper. MacPaint has no magic number;
/// detection checks the header and the first packed row. Rows a truncated document lacks stay white. Read only; registered
/// with <see cref="ExtendedContextExtensions.WithMacPaint"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="mac-formats"/>
/// </example>
public static class MacPaintFormat
{
    // A MacBinary header, the MacPaint header and room for the first packed row.
    private const int Signature = 128 + MacPaintFile.HeaderSize + 160;

    /// <summary>Gets the format's registration: name "MacPaint", extensions mac, pntg and pnt.</summary>
    public static FormatInfo Info { get; } = new()
    {
        Name = "MacPaint",
        MimeTypes = ["image/x-macpaint"],
        Extensions = ["mac", "pntg", "pnt"],
        SignatureLength = Signature,
        Matches = header => MacPaintFile.IsMacPaintFile(header.ToArray()),
        Reader = new Reader(),
    };

    private sealed class Reader : IFormatReader
    {
        public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options) => Describe(MacPaintFormat.Info, MacPaintFile.Width, MacPaintFile.Height);

        public Raster<TPixel> Read<TPixel>(EgamiInput input, ReaderOptions options)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            CheckSize(input, MacPaintFile.Width, MacPaintFile.Height);
            byte[] data = ReadAll(input);
            RgbaBitmap bitmap;
            try
            {
                bitmap = MacPaintFile.Decode(data);
            }
            catch (NotSupportedException e)
            {
                throw new CorruptDataException(input.FormatName, -1, e.Message, e);
            }

            return ToRaster<TPixel>(input, bitmap);
        }

        public Raster Read(EgamiInput input, ReaderOptions options) => Read<Rgba8>(input, options);
    }
}
