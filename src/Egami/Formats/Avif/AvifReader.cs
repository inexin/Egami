using System.Buffers.Binary;
using System.Runtime.InteropServices;

using Egami.Colors;
using Egami.Formats.Heif;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Formats.Avif;

/// <summary>
/// Reads AVIF (AV1 Image File Format 1.1 over HEIF), written from the specifications. The container gives the items, the AV1
/// decoder their planes, and the HEIF image layer (<see cref="HeifImageReader"/>) the pixels: grids assembled, overlays composed,
/// converted to RGB as libavif converts them, the clean aperture cropped, and irot and imir left as the orientation (design
/// question 9). Rows are converted as they are read, after the in-loop filters; a Region decodes only the grid cells it touches
/// (design question 11). Image sequences are read here.
/// </summary>
internal sealed partial class AvifReader : IFormatReader, IYuvFormatReader, IRowSourceReader, IMetadataReader, IMetadataEditor
{
    internal static readonly AvifReader Instance = new();

    private static readonly HeifDiagnosticIds Ids = new("Avif.MatrixApproximated", "Avif.MatrixUnknown", "Avif.ExifDamaged", "Avif.GainMapDropped",
        "Avif.XmpDamaged",        "Avif.SequenceFirstFrame", "Avif.FramesDropped", "Egami decodes inter frames from 2.9.5");

    /// <summary>The HEIF image layer with the AV1 codec, film grain as the options say, and AvifDetails.</summary>
    private static readonly HeifImageReader Still = new(() => AvifFormat.Info, Ids, Codec)
    {
        Describe = (file, codec, metadata) =>
        {
            AvifDetails details = AvifDetails.From((AvifFile)file);
            if (codec is AvifCodec av1)
            {
                details.FilmGrain = av1.FilmGrain;
                details.GrainApplied = av1.AppliesGrain;
                details.Lossless = av1.Lossless;
                details.Layers = av1.Layers;
            }

            metadata.FormatDetails = details;
        },
    };

    public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
    {
        HeifFile heif = HeifFile.Read(input);
        if (AvifSequence.Find(heif) is AvifSequence sequence)
        {
            return SequenceInfo(sequence, input, options);
        }

        return Still.Info(AvifFile.Open(heif, SampleTransforms(options)), input, options);
    }

    public RasterMetadata ReadMetadata(EgamiInput input, ReaderOptions options)
    {
        HeifFile heif = HeifFile.Read(input);

        return AvifSequence.Find(heif) is AvifSequence sequence
            ? SequenceMetadata(sequence, (AvifCodec)Codec(options), input)
            : Still.ReadMetadata(input, AvifFile.Open(heif, SampleTransforms(options)));
    }

    MetadataRewrite IMetadataEditor.OpenForEdit(EgamiInput input, ReaderOptions options)
    {
        HeifFile heif = HeifFile.Read(input);
        if (AvifSequence.Find(heif) is AvifSequence sequence)
        {
            return new HeifRewrite(heif, null, SequenceMetadata(sequence, (AvifCodec)Codec(options), input));
        }

        AvifFile file = AvifFile.Open(heif, SampleTransforms(options));
        return new HeifRewrite(heif, file, Still.ReadMetadata(input, file));
    }

    public Raster Read(EgamiInput input, ReaderOptions options)
    {
        if (options.Hdr is HdrDecode hdr)
        {
            // As Ultra HDR JPEGs: the SDR base, then its gain map applied for the display's headroom (design question 12).
            return HeifImageReader.ReadHdr(hdr, () => Read(input, options with { Hdr = null, ReadMetadata = true }));
        }

        HeifFile heif = HeifFile.Read(input);
        if (AvifSequence.Find(heif) is AvifSequence sequence)
        {
            return ReadSequence(input, sequence, options);
        }

        return Still.Read(input, AvifFile.Open(heif, SampleTransforms(options)), options);
    }

    public Raster<TPixel> Read<TPixel>(EgamiInput input, ReaderOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (options.Hdr is not null)
        {
            Raster hdr = Read(input, options);
            if (hdr is Raster<TPixel> typed)
            {
                return typed;
            }

            using (hdr)
            {
                return hdr.As<TPixel>();
            }
        }

        HeifFile heif = HeifFile.Read(input);
        return AvifSequence.Find(heif) is AvifSequence sequence
            ? ReadSequence<TPixel>(input, sequence, options)
            : Still.Read<TPixel>(input, AvifFile.Open(heif, SampleTransforms(options)), options);
    }

    public RowSource Open(EgamiInput input, ReaderOptions options)
    {
        try
        {
            if (OpenProgressive(input, options) is RowSource progressive)
            {
                return progressive;
            }

            HeifFile heif = HeifFile.Read(input);
            if (AvifSequence.Find(heif) is AvifSequence sequence)
            {
                // A sequence is read whole, its frames served from the raster.
                return BufferedRowSource.From(ReadSequence(input, sequence, options));
            }

            return Still.Open(input, AvifFile.Open(heif, SampleTransforms(options)), options);
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    public YuvRaster ReadYuv(EgamiInput input, ReaderOptions options)
    {
        HeifFile heif = HeifFile.Read(input);
        return AvifSequence.Find(heif) is AvifSequence sequence
            ? SequenceYuv(sequence, input, options)
            : Still.ReadYuv(input, AvifFile.Open(heif, SampleTransforms(options)), options, "AVIF");
    }

    public (RasterInfo Info, ChromaFormat? Format, int BitDepth, YuvColor Color) ProbeYuv(EgamiInput input, ReaderOptions options)
    {
        HeifFile heif = HeifFile.Read(input);
        if (AvifSequence.Find(heif) is AvifSequence sequence)
        {
            RasterInfo first = SequenceInfo(sequence, input, options);
            return (first, sequence.Config.Chroma, sequence.Config.BitDepth, PlaneColor(sequence.CodePoints, sequence.Config, sequence.Sequence, null));
        }

        return Still.ProbeYuv(AvifFile.Open(heif, SampleTransforms(options)));
    }

    /// <summary>Gets the natural pixel layout (design question 7).</summary>
    internal static PixelLayoutInfo NaturalLayout(int bitDepth, bool monochrome, bool alpha) => HeifImageReader.NaturalLayout(bitDepth, monochrome, alpha);

    /// <summary>Gets whether a read applies the sample transform a file prefers to its primary item (AVIF extras design, question 4).</summary>
    private static bool SampleTransforms(ReaderOptions options) => options is not AvifReaderOptions { SampleTransform: false };

    /// <summary>
    /// Makes the AV1 codec for one read: film grain applied unless the options turn it off (design question 6), and the layer of a
    /// layered image the options pick (AVIF extras design, question 2).
    /// </summary>
    private static AvifCodec Codec(ReaderOptions options) =>
        new(options is not AvifReaderOptions { FilmGrain: false }, (options as AvifReaderOptions)?.Layer);

    /// <summary>
    /// Reads image item <paramref name="itemId"/> for <see cref="AvifImage.ReadItem(Stream, uint, ReaderOptions?, EgamiContext?)"/>:
    /// an av01 item or a grid, with its own color and clean aperture, and no alpha.
    /// </summary>
    internal static Raster ReadItem(EgamiInput input, ReaderOptions options, uint itemId) =>
        Still.ReadItem(input, AvifFile.Read(input), itemId, options, AvifFile.Av01, "av01");

    /// <summary>Gets an AV1 sequence's planes encoding (design question 8), with the AV1 chroma sample position.</summary>
    private static YuvColor PlaneColor(ColorCodePoints points, Av1Config config, Av1.Av1SequenceHeader sequence, RasterMetadata? metadata) =>
        Still.PlaneColor(points, AvifFile.Siting(config, sequence), metadata);
}
