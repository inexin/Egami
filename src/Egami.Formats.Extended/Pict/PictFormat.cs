using Egami.Formats.Extended.MacGraphics;
using Egami.Metadata;
using Egami.Pixels;

using static Egami.Formats.Extended.Pict.EgamiFormatReading;

namespace Egami.Formats.Extended.Pict;

/// <summary>
/// QuickDraw pictures, the Macintosh's PICT format: a <c>.pict</c> file (the 512-byte application header, then the picture) or
/// a bare picture as a <c>PICT</c> resource holds it, version 1, version 2 and extended version 2. Load draws the picture the
/// way QuickDraw's <c>DrawPicture</c> does, into a <see cref="Rgba8"/> raster the size of the picture's frame at 72 dpi
/// (<see cref="PictReaderOptions.Resolution"/> asks for the picture's own resolution instead). Shapes are scan-converted as
/// QuickDraw's regions, patterns and transfer modes are applied, pixel maps of every depth are decoded, and QuickTime-compressed
/// images are decoded: Animation, Cinepak, Apple Video, Graphics, Planar RGB, YUV, TGA and MacPaint codecs with the package's own
/// code, JPEG, PNG, GIF, TIFF, WebP and Windows BMP with Egami's. Save writes a raster as a version 2 picture with a pixel map (<see cref="PictWriterOptions"/>). Registered with
/// <see cref="ExtendedContextExtensions.WithPict"/>.
/// </summary>
/// <remarks>
/// PICT has no magic number. Detection finds a <c>.pict</c> file whose picture follows the 512-byte header (zero or not) and a
/// bare version 2 picture, whose version and header opcodes are a signature; a bare version 1 picture, with only a two-byte
/// version opcode, is read when its format is named or its extension is <c>.pict</c>, <c>.pct</c> or <c>.pic</c>.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="pict-load"/>
/// </example>
public static class PictFormat
{
    /// <summary>Gets the format's registration: name, MIME type, extensions, signature, reader and writer.</summary>
    public static FormatInfo Info { get; } = new()
    {
        Name = "PICT",
        MimeTypes = ["image/x-pict"],
        Extensions = ["pict", "pct", "pic"],
        SignatureLength = PictHeader.FileHeaderSize + PictHeader.SignatureLength,
        Matches = Matches,
        Reader = new Reader(),
        Writer = new Writer(),
    };

    private static bool Matches(ReadOnlySpan<byte> header)
    {
        byte[] data = header.ToArray();
        return PictHeader.IsPictFile(data) || (PictHeader.IsPicture(data) && !(data[10] == 0x11 && data[11] == 0x01));
    }

    private sealed class Writer : IFormatWriter
    {
        public void Write<TPixel>(Raster<TPixel> raster, Stream output, WriterOptions options)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            // Options of the general kind keep what they say about metadata.
            PictWriter.Write(raster, output, options as PictWriterOptions ?? new PictWriterOptions
            {
                ContentCredentials = options.ContentCredentials,
                StripMetadata = options.StripMetadata,
                OmitSrgbProfile = options.OmitSrgbProfile,
                WriteWorldFile = options.WriteWorldFile,
            });
        }
    }

    // A picture's resolution and profile are known only after its opcodes are read (the profile is a comment in them), so
    // its metadata comes from a load of it.
    private sealed class Reader : IFormatReader, IMetadataReader
    {
        public RasterMetadata ReadMetadata(EgamiInput input, ReaderOptions options)
        {
            using Raster<Rgba8> raster = Read<Rgba8>(input, options);
            return raster.Metadata;
        }

        public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
        {
            byte[] data = ReadAll(input);
            PictInfo info = Header(input, data);
            (int width, int height) = Size(info, options);
            return Describe(PictFormat.Info, width, height);
        }

        public Raster<TPixel> Read<TPixel>(EgamiInput input, ReaderOptions options)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            byte[] data = ReadAll(input);
            PictInfo info = Header(input, data);
            (int width, int height) = Size(info, options);
            CheckSize(input, width, height);
            PictDecodeOptions picture = ToDecodeOptions(options as PictReaderOptions, input);
            PictPicture drawn = Decode(input, () => PictReader.Read(data, picture, input.CancellationToken));
            Raster<TPixel> raster = ToRaster<TPixel>(input, drawn.Bitmap);
            if (drawn.Info.IccProfile is { Length: > 0 } icc)
            {
                raster.Metadata.IccProfile = icc;
            }

            raster.Metadata.Resolution = picture.Resolution == PictResolution.PictureFrame
                ? new Resolution(72, 72, ResolutionUnit.PerInch)
                : new Resolution(info.HorizontalResolution, info.VerticalResolution, ResolutionUnit.PerInch);
            return raster;
        }

        public Raster Read(EgamiInput input, ReaderOptions options) => Read<Rgba8>(input, options);

        /// <summary>Reads the picture's header; a header that is no picture's is corrupt data here.</summary>
        private static PictInfo Header(EgamiInput input, byte[] data)
        {
            try
            {
                return Decode(input, () => PictHeader.ReadInfo(new MemoryStream(data, writable: false)));
            }
            catch (NotSupportedException e)
            {
                throw new CorruptDataException(input.FormatName, -1, e.Message, e);
            }
        }

        /// <summary>The canvas the reader draws: the picture's bounds, or its frame at 72 dpi when the options ask for that.</summary>
        private static (int Width, int Height) Size(PictInfo info, ReaderOptions options)
        {
            PictDecodeOptions picture = ToDecodeOptions(options as PictReaderOptions);
            MacRect rect = picture.Resolution == PictResolution.PictureFrame ? info.PictureFrame : info.Bounds;
            return (Math.Max(1, rect.Width), Math.Max(1, rect.Height));
        }

        // The input, when there is one to draw from, gives the picture the load's limits: the canvas may be MaxPixels, and no buffer
        // its data sizes may be more than a frame of MaxPixels or the memory budget allows, each counted as it is made.
        private static PictDecodeOptions ToDecodeOptions(PictReaderOptions? options, EgamiInput? input = null)
        {
            options ??= PictReaderOptions.Default;
            return new PictDecodeOptions
            {
                QuickDraw = options.QuickDraw,
                ScreenDepth = options.ScreenDepth,
                Resolution = options.Resolution,
                PreserveAlpha = options.PreserveAlpha,
                Fonts = options.Fonts,
                TextFallback = options.TextFallback,
                MaxPixels = input?.Limits.MaxPixels ?? PictDecodeOptions.Default.MaxPixels,
                Budget = input is null
                    ? null
                    : new DecodeBudget(Math.Min(input.Limits.MaxTotalBytes, input.Limits.MaxPixels > long.MaxValue / 4 ? long.MaxValue : input.Limits.MaxPixels * 4), input.CheckMemory),
            };
        }
    }
}
