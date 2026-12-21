using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.QuickTime;
using Egami.Pixels;

using static Egami.Formats.Extended.Pict.EgamiFormatReading;

namespace Egami.Formats.Extended.Pict;

/// <summary>
/// QuickTime image files (QTIF): the codecs built into the package (Animation, Cinepak, Apple Video, Graphics, Planar RGB, YUV,
/// TGA and MacPaint) and, for images in other formats, Egami's own decoders (JPEG, PNG, GIF, TIFF, WebP, Windows BMP). Read
/// only; registered with <see cref="ExtendedContextExtensions.WithQuickTimeImage"/>. The ICC profile of the file, when it has
/// one, is in the raster's metadata.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="mac-formats"/>
/// </example>
public static class QuickTimeImageFormat
{
    /// <summary>Gets the format's registration: name "QTIF", extensions qtif and qti.</summary>
    public static FormatInfo Info { get; } = new()
    {
        Name = "QTIF",
        MimeTypes = ["image/x-quicktime"],
        Extensions = ["qtif", "qti"],
        SignatureLength = QuickTimeImageFile.SignatureLength,
        Matches = header => QuickTimeImageFile.IsQuickTimeImageFile(header.ToArray()),
        Reader = new Reader(),
    };

    private sealed class Reader : IFormatReader
    {
        public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
        {
            PictImageDescription description = Description(input, ReadAll(input));
            return Describe(QuickTimeImageFormat.Info, description.Width, description.Height);
        }

        public Raster<TPixel> Read<TPixel>(EgamiInput input, ReaderOptions options)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            byte[] data = ReadAll(input);
            PictImageDescription description = Description(input, data);
            CheckSize(input, description.Width, description.Height);
            var budget = new DecodeBudget(Math.Min(input.Limits.MaxTotalBytes, input.Limits.MaxPixels > long.MaxValue / 4 ? long.MaxValue : input.Limits.MaxPixels * 4), input.CheckMemory);
            RgbaBitmap bitmap = Decode(input, () => QuickTimeImageFile.Decode(data, null, budget));
            Raster<TPixel> raster = ToRaster<TPixel>(input, bitmap);
            if (QuickTimeImageFile.ReadIccProfile(data) is { Length: > 0 } icc)
            {
                raster.Metadata.IccProfile = icc;
            }

            return raster;
        }

        public Raster Read(EgamiInput input, ReaderOptions options) => Read<Rgba8>(input, options);

        // A file without a readable image description is corrupt data here.
        private static PictImageDescription Description(EgamiInput input, byte[] data)
        {
            try
            {
                return Decode(input, () => QuickTimeImageFile.ReadDescription(data));
            }
            catch (NotSupportedException e)
            {
                throw new CorruptDataException(input.FormatName, -1, e.Message, e);
            }
        }
    }
}
