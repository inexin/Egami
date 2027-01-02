using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;

using Egami.Metadata;
using Egami.Operations.Compose;
using Egami.Pixels;
using Egami.Simd;
using Egami.Streaming;

namespace Egami.Formats.Jpeg;

/// <summary>
/// Writes JPEG files with Huffman or arithmetic coding (T.81 annexes F and G), one MCU row at a time: rows are converted to YCbCr,
/// gray, CMYK or YCCK the way <c>cjpeg</c> does, chroma is averaged down, and each block goes through the forward DCT, quantization
/// and the entropy coder. Baseline 8-bit and sequential arithmetic files are coded as the rows come; with optimized tables, 12-bit
/// Huffman samples or progressive scans the quantized blocks are kept for later passes. Only the first frame is written.
/// </summary>
internal sealed class JpegWriter : IFormatWriter, IRowFormatWriter
{
    internal static readonly JpegWriter Instance = new();

    private static ReadOnlySpan<byte> JfifId => "JFIF\0"u8;

    private static ReadOnlySpan<byte> ExifId => "Exif\0\0"u8;

    private static ReadOnlySpan<byte> XmpId => "http://ns.adobe.com/xap/1.0/\0"u8;

    private static ReadOnlySpan<byte> PhotoshopId => "Photoshop 3.0\0"u8;

    private static ReadOnlySpan<byte> ExtendedXmpId => "http://ns.adobe.com/xmp/extension/\0"u8;

    private static ReadOnlySpan<byte> IccId => "ICC_PROFILE\0"u8;

    public void Write<TPixel>(Raster<TPixel> raster, Stream output, WriterOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        RowEncoding.Save(this, raster, output, options);
    }

    public RowEncoder<TPixel> Start<TPixel>(Stream output, EncodeStart<TPixel> start)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        JpegWriterOptions jpeg = start.Options as JpegWriterOptions ?? new JpegWriterOptions { StripMetadata = start.Options.StripMetadata };
        if (start.Width > ushort.MaxValue || start.Height > ushort.MaxValue)
        {
            throw new InvalidOperationException($"JPEG holds at most 65,535 × 65,535 pixels; the image is {start.Width} × {start.Height}.");
        }

        if (jpeg.GainMap is Colors.GainMapOptions gainMap)
        {
            if (jpeg.Arithmetic || jpeg.Lossless is not null)
            {
                throw new NotSupportedException("JpegWriterOptions.GainMap writes Ultra HDR, which HDR viewers decode only from a Huffman-coded DCT base image; leave Arithmetic and Lossless off.");
            }

            Raster<TPixel> hdr = start.Whole ?? throw new NotSupportedException("JpegWriterOptions.GainMap needs the whole raster to make the gain map; save the raster rather than streaming its rows.");
            return new UltraHdrWriter<TPixel>(output, hdr, gainMap, jpeg, start.Context);
        }

        if (jpeg.Lossless is not null)
        {
            return new JpegLosslessWriter<TPixel>(output, start, jpeg);
        }

        return new RowWriter<TPixel>(output, start, jpeg);
    }

    /// <summary>
    /// Encodes 8-bit planes straight, with no color conversion or chroma downsampling: the planes' chroma format sets the
    /// sampling (4:0:0 or <see cref="JpegColorType.Gray"/> writes luma alone), and the planes are taken as JPEG's YCbCr.
    /// </summary>
    internal static void WritePlanes(YuvRaster<byte> planes, Stream output, JpegWriterOptions options)
    {
        if (planes.Width > ushort.MaxValue || planes.Height > ushort.MaxValue)
        {
            throw new InvalidOperationException($"JPEG holds at most 65,535 × 65,535 pixels; the image is {planes.Width} × {planes.Height}.");
        }

        if (options.Lossless is not null)
        {
            throw new ArgumentException("JPEG: YUV planes are written as DCT YCbCr; a lossless file holds gray, RGB or CMYK. Save a raster instead.", nameof(options));
        }

        EncodeStart<Rgb8> start = new(planes.Width, planes.Height, planes.Metadata, options, planes.Context, whole: null, seekable: false);
        using Encoder<Rgb8> encoder = new(start, options, planes);
        byte[]? map = GainMapImage(planes.Metadata, options, planes.Width, planes.Height, planes.Context, out ReadOnlyMemory<byte>? xmp);
        using MemoryStream? image = map is null ? null : new MemoryStream();
        using JpegBitWriter writer = new(image ?? output);
        writer.Marker(JpegMarker.Soi);
        encoder.WriteIdentification(writer, options.StripMetadata ? null : planes.Metadata.Resolution);
        if (!options.StripMetadata)
        {
            WriteMetadata(writer, planes.Metadata, options.ProfileToWrite(planes.Metadata, !encoder.IsColor), planes.Context, xmp);
        }

        if (map is not null)
        {
            WriteGainMapIndex(writer);
        }

        encoder.WriteHeaders(writer);
        foreach (int _ in encoder.WriteScan(writer))
        {
        }

        encoder.EndScan(writer);
        writer.Marker(JpegMarker.Eoi);
        writer.Flush();
        if (image is not null && map is not null)
        {
            AppendGainMap(output, image, map);
        }
    }

    /// <summary>
    /// Returns the gain map image to append after the base image, with the XMP the base image then takes, or null when the
    /// save carries none: no map, one the options leave out, or one that no longer fits the picture.
    /// </summary>
    private static byte[]? GainMapImage(RasterMetadata metadata, JpegWriterOptions jpeg, int width, int height, EgamiContext context, out ReadOnlyMemory<byte>? xmp)
    {
        xmp = null;
        if (jpeg.StripMetadata || !jpeg.KeepGainMap || metadata.GainMap is not Colors.GainMap gainMap)
        {
            return null;
        }

        if (jpeg.Arithmetic)
        {
            SaveLosses.Report(context, "Save.GainMapDropped", "An arithmetic-coded JPEG carries no gain map, since no HDR viewer decodes its base image; the image was written as its SDR base.");
            return null;
        }

        if (!JpegGainMapWriter.Fits(gainMap, width, height))
        {
            SaveLosses.Report(context, "Save.GainMapDropped", $"The gain map is {gainMap.Width} × {gainMap.Height}, which no longer fits the {width} × {height} image; the image was written as its SDR base.");
            return null;
        }

        byte[] map = JpegGainMapWriter.MapImage(gainMap, context);
        xmp = JpegGainMapWriter.BaseXmp(metadata.XmpData, map.Length);
        return map;
    }

    /// <summary>Writes the base image's gain map markers, the MPF index with zero sizes until the base image's length is known.</summary>
    private static void WriteGainMapIndex(JpegBitWriter writer)
    {
        Segment(writer, JpegMarker.App2, [.. JpegGainMap.IsoId, .. JpegGainMapWriter.IsoVersion]);
        writer.Raw(JpegGainMapWriter.Mpf(0, 0, 0));
    }

    /// <summary>Fills in the base image's MPF index and writes it, then the gain map image.</summary>
    private static void AppendGainMap(Stream output, MemoryStream image, byte[] map)
    {
        byte[] bytes = image.GetBuffer();
        int length = (int)image.Length;
        int at = bytes.AsSpan(0, length).IndexOf(JpegGainMapWriter.Mpf(0, 0, 0));
        JpegGainMapWriter.Mpf(length, at + 8, map.Length).CopyTo(bytes, at);
        output.Write(bytes, 0, length);
        output.Write(map);
    }

    /// <summary>
    /// Writes the markers before the scan at once; Save then codes the whole image, and a streamed encode codes each MCU row
    /// once its rows have come (keeping them all for the second pass when tables are optimized).
    /// </summary>
    private sealed class RowWriter<TPixel> : RowEncoder<TPixel>
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private readonly Encoder<TPixel> _encoder;
        private readonly JpegBitWriter _writer;
        private readonly Stream _output;

        /// <summary>The gain map image to append, or null; with one, the base image is kept in <see cref="_base"/> until complete.</summary>
        private readonly byte[]? _map;
        private readonly MemoryStream? _base;

        internal RowWriter(Stream output, EncodeStart<TPixel> start, JpegWriterOptions jpeg)
        {
            _encoder = new(start, jpeg);
            _output = output;
            SaveKeeps alpha = jpeg.Background is null ? SaveKeeps.None : SaveKeeps.Alpha;
            SaveKeeps wide = jpeg.Precision == 12 ? SaveKeeps.Wide : SaveKeeps.None;
            SaveLosses.Report(start, "JPEG", alpha | wide | SaveKeeps.Cmyk | SaveKeeps.Exif | SaveKeeps.Xmp | SaveKeeps.Iptc | SaveKeeps.Icc | SaveKeeps.Comment | SaveKeeps.Resolution | SaveKeeps.GainMap);
            _map = GainMapImage(start.Metadata, jpeg, start.Width, start.Height, start.Context, out ReadOnlyMemory<byte>? xmp);
            _base = _map is null ? null : new MemoryStream();

            if (jpeg.ColorType == JpegColorType.Auto)
            {
                DiagnosticReporter? diagnostics = null;
                start.Context.Emit(ref diagnostics, DiagnosticLevel.Info, "Jpeg.EncodingChosen", $"JPEG is written as {_encoder.Describe} at quality {jpeg.Quality}, chosen from the pixel type and the options left at their defaults.");
            }

            _writer = new(_base ?? output);
            _writer.Marker(JpegMarker.Soi);
            _encoder.WriteIdentification(_writer, jpeg.StripMetadata ? null : start.Metadata.Resolution);
            if (!jpeg.StripMetadata)
            {
                WriteMetadata(_writer, start.Metadata, start.Options.ProfileToWrite(start.Metadata, !_encoder.IsColor), start.Context, xmp);
            }

            if (_map is not null)
            {
                WriteGainMapIndex(_writer);
            }

            _encoder.WriteHeaders(_writer);
            if (start.Streaming)
            {
                _encoder.StartStream(_writer);
            }
        }

        public override void WriteRow(ReadOnlySpan<TPixel> row)
        {
            _encoder.StreamRow(_writer, row);
        }

        public override IEnumerable<int> WriteWhole(Raster<TPixel> raster)
        {
            return _encoder.WriteScan(_writer);
        }

        public override void Complete()
        {
            _encoder.EndScan(_writer);
            _writer.Marker(JpegMarker.Eoi);
            _writer.Flush();
            if (_base is not null && _map is not null)
            {
                AppendGainMap(_output, _base, _map);
            }
        }

        protected override void Dispose(bool disposing)
        {
            _encoder.Dispose();
            _writer.Dispose();
            _base?.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Writes an HDR raster as Ultra HDR: the tone mapped SDR base image with the gain map <see cref="Colors.GainMap.Create"/>
    /// makes, through the ordinary writer, which appends the map. The rows the caller passes are ignored; the base is written whole.
    /// </summary>
    private sealed class UltraHdrWriter<TPixel> : RowEncoder<TPixel>
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private readonly Raster<Rgb8> _base;
        private readonly RowWriter<Rgb8> _writer;

        /// <summary>The raster over the sRGB <paramref name="background"/>, first brought into the raster's own color space.</summary>
        private static Raster<TPixel> Flattened(Raster<TPixel> hdr, Rgba8 background)
        {
            using Raster<Rgba8> swatch = Raster.Create(1, 1, new Rgba8(background.R, background.G, background.B, 255), hdr.Context);
            using Raster<TPixel> converted = swatch.ConvertColor<TPixel>(hdr.Metadata.GetColorProfile());
            using Raster<RgbaF32> stored = converted.As<RgbaF32>();
            RgbaF32 value = stored.Row(0)[0];
            FlattenOperation flatten = new(Rounded(value), linear: false) { Stored = value };
            return hdr.Derive(o => o.Add(flatten));

            static Rgba8 Rounded(RgbaF32 c) => new(Byte(c.R), Byte(c.G), Byte(c.B), 255);

            static byte Byte(float v) => (byte)Math.Clamp((v * 255f) + 0.5f, 0f, 255f);
        }

        internal UltraHdrWriter(Stream output, Raster<TPixel> hdr, Colors.GainMapOptions options, JpegWriterOptions jpeg, EgamiContext context)
        {
            if (jpeg.ColorType != JpegColorType.Auto || jpeg.Precision != 8)
            {
                SaveLosses.Report(context, "Save.OptionIgnored", "An Ultra HDR JPEG has an 8-bit color base image; ColorType and Precision were not applied.");
            }

            // The background goes under the HDR pixels before they are split into the SDR base and the map.
            using Raster<TPixel>? flat = jpeg.Background is Rgba8 background && TPixel.Layout.Alpha != AlphaKind.None
                ? Flattened(hdr, background)
                : null;
            (_base, _) = Colors.GainMap.Encode(flat ?? hdr, null, options);
            try
            {
                JpegWriterOptions plain = new()
                {
                    Quality = jpeg.Quality,
                    Subsampling = jpeg.Subsampling,
                    OptimizeHuffman = jpeg.OptimizeHuffman,
                    RestartInterval = jpeg.RestartInterval,
                    Progressive = jpeg.Progressive,
                    StripMetadata = jpeg.StripMetadata,
                    OmitSrgbProfile = jpeg.OmitSrgbProfile,
                    KeepGainMap = jpeg.KeepGainMap,
                };
                _writer = new RowWriter<Rgb8>(output, RowEncoding.Whole(_base, plain), plain);
            }
            catch
            {
                _base.Dispose();
                throw;
            }
        }

        public override void WriteRow(ReadOnlySpan<TPixel> row)
        {
            throw new NotSupportedException("An Ultra HDR JPEG is written from the whole raster.");
        }

        public override IEnumerable<int> WriteWhole(Raster<TPixel> raster)
        {
            return _writer.WriteWhole(_base);
        }

        public override void Complete()
        {
            _writer.Complete();
        }

        protected override void Dispose(bool disposing)
        {
            _writer.Dispose();
            _base.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Writes a segment: the marker, then the payload behind its length.</summary>
    internal static void Segment(JpegBitWriter writer, byte marker, ReadOnlySpan<byte> payload)
    {
        writer.Marker(marker);
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)(payload.Length + 2));
        writer.Raw(length);
        writer.Raw(payload);
    }

    private static void Segment(JpegBitWriter writer, byte marker, ReadOnlySpan<byte> id, ReadOnlySpan<byte> payload)
    {
        byte[] data = new byte[id.Length + payload.Length];
        id.CopyTo(data);
        payload.CopyTo(data.AsSpan(id.Length));
        Segment(writer, marker, data);
    }

    /// <summary>JFIF APP0, version 1.01, with the density from <paramref name="resolution"/> or 1:1 without a unit.</summary>
    internal static void WriteJfif(JpegBitWriter writer, Resolution? resolution)
    {
        Span<byte> data = stackalloc byte[14];
        JfifId.CopyTo(data);
        data[5] = 1;
        data[6] = 1;
        (byte unit, ushort x, ushort y) = resolution is Resolution r && r.X > 0 && r.Y > 0
            ? (r.Unit switch { ResolutionUnit.PerInch => (byte)1, ResolutionUnit.PerCentimeter => (byte)2, _ => (byte)0 }, Density(r.X), Density(r.Y))
            : ((byte)0, (ushort)1, (ushort)1);
        data[7] = unit;
        BinaryPrimitives.WriteUInt16BigEndian(data[8..], x);
        BinaryPrimitives.WriteUInt16BigEndian(data[10..], y);
        Segment(writer, JpegMarker.App0, data);
    }

    private static ushort Density(double value) => (ushort)Math.Clamp(Math.Round(value), 1, ushort.MaxValue);

    /// <summary>
    /// Adobe APP14, version 100, with the color transform: 0 for CMYK (or RGB), 2 for YCCK. libjpeg writes it in place of JFIF for
    /// four components, and readers take it to mean the values are inverted, as Photoshop writes them.
    /// </summary>
    internal static void WriteAdobe(JpegBitWriter writer, byte transform)
    {
        ReadOnlySpan<byte> data = [(byte)'A', (byte)'d', (byte)'o', (byte)'b', (byte)'e', 0, 100, 0, 0, 0, 0, transform];
        Segment(writer, JpegMarker.App14, data);
    }

    /// <summary>
    /// EXIF (APP1), ICC (APP2 chunks), XMP (APP1, with extended XMP when large), Photoshop resources with the IPTC (APP13) and
    /// comments, in that order.
    /// </summary>
    internal static void WriteMetadata(JpegBitWriter writer, RasterMetadata metadata, ReadOnlyMemory<byte> profile, EgamiContext? context = null, ReadOnlyMemory<byte>? xmp = null)
    {
        // An EXIF block too large for one segment loses its thumbnail first; if it is still too large it is left out.
        if (metadata.Exif is ExifData exifData)
        {
            int max = ushort.MaxValue - 2 - ExifId.Length;
            ReadOnlyMemory<byte> exif = exifData.ToBytes();
            if (exif.Length > max)
            {
                ExifData smaller = exifData.Copy();
                smaller.RemoveThumbnail();
                exif = smaller.ToBytes();
                if (context is not null && exif.Length <= max)
                {
                    SaveLosses.Report(context, "Save.MetadataDropped", "The EXIF block is over the 64 KB a JPEG segment holds; its thumbnail was left out.");
                }
            }

            if (exif.Length <= max)
            {
                Segment(writer, JpegMarker.App1, ExifId, exif.Span);
            }
            else if (context is not null)
            {
                SaveLosses.Report(context, "Save.MetadataDropped", "The EXIF block is over the 64 KB a JPEG segment holds, even without its thumbnail; it was not written.");
            }
        }

        ReadOnlySpan<byte> icc = profile.Span;
        const int IccChunk = ushort.MaxValue - 2 - 14;
        int chunks = (icc.Length + IccChunk - 1) / IccChunk;
        if (chunks > 255 && context is not null)
        {
            SaveLosses.Report(context, "Save.MetadataDropped", "The ICC profile needs more than the 255 segments JPEG allows; it was not written.");
        }

        if (chunks is > 0 and <= 255)
        {
            for (int i = 0; i < chunks; i++)
            {
                ReadOnlySpan<byte> part = icc.Slice(i * IccChunk, Math.Min(IccChunk, icc.Length - (i * IccChunk)));
                byte[] data = new byte[IccId.Length + 2 + part.Length];
                IccId.CopyTo(data);
                data[IccId.Length] = (byte)(i + 1);
                data[IccId.Length + 1] = (byte)chunks;
                part.CopyTo(data.AsSpan(IccId.Length + 2));
                Segment(writer, JpegMarker.App2, data);
            }
        }

        JpegDetails? details = metadata.FormatDetails as JpegDetails;
        WriteXmp(writer, xmp ?? metadata.Xmp, xmp is not null || metadata.XmpIsEdited, details is null ? default : details.ExtendedXmp.Span, details?.ExtendedXmpGuid);
        WritePhotoshop(writer, metadata, details?.PhotoshopResources ?? default);

        foreach (TextEntry entry in metadata.Text)
        {
            if (entry.Key != "Comment")
            {
                continue;
            }

            byte[] text = Encoding.UTF8.GetBytes(entry.Value);
            const int MaxComment = ushort.MaxValue - 2;
            for (int at = 0, length; at < text.Length; at += length)
            {
                length = CommentPart(text.AsSpan(at), MaxComment);
                Segment(writer, JpegMarker.Com, text.AsSpan(at, length));
            }
        }
    }

    /// <summary>Returns how much of UTF-8 text goes in the next comment segment: up to <paramref name="max"/> bytes of whole characters.</summary>
    internal static int CommentPart(ReadOnlySpan<byte> text, int max)
    {
        int length = Math.Min(max, text.Length);
        while (length < text.Length && (text[length] & 0xC0) == 0x80)
        {
            length--;
        }

        return length;
    }

    /// <summary>
    /// The Photoshop resource block in APP13 segments of up to 64 KB: as read when the IPTC is unchanged, else with the IPTC
    /// resource and its digest replaced; a new block when there was none and there is IPTC.
    /// </summary>
    private static void WritePhotoshop(JpegBitWriter writer, RasterMetadata metadata, ReadOnlyMemory<byte> resources)
    {
        ReadOnlySpan<byte> iim = metadata.IptcBytes.Span;
        ReadOnlySpan<byte> block = resources.IsEmpty
            ? (iim.IsEmpty ? default : PhotoshopResources.Create(iim))
            : PhotoshopResources.FindIptc(resources, null).Span.SequenceEqual(iim) ? resources.Span : PhotoshopResources.WithIptc(resources.Span, iim);
        const int MaxPart = ushort.MaxValue - 2 - 14;
        for (int at = 0; at < block.Length; at += MaxPart)
        {
            ReadOnlySpan<byte> part = block.Slice(at, Math.Min(MaxPart, block.Length - at));
            byte[] data = new byte[PhotoshopId.Length + part.Length];
            PhotoshopId.CopyTo(data);
            part.CopyTo(data.AsSpan(PhotoshopId.Length));
            Segment(writer, JpegMarker.App13, data);
        }
    }

    /// <summary>
    /// The XMP packet in one APP1 segment. A packet too large for one segment continues in extended XMP, as the XMP
    /// specification part 3 describes: one Egami wrote from parsed properties (<paramref name="rebuilt"/>) keeps what fits,
    /// the gain map properties among it, in the standard packet; any other moves whole, behind a small standard packet that
    /// names it by the MD5 of its bytes. An extended part read from a JPEG is written back after the packet it came with.
    /// </summary>
    private static void WriteXmp(JpegBitWriter writer, ReadOnlyMemory<byte> packet, bool rebuilt, ReadOnlySpan<byte> extended, string? readGuid)
    {
        ReadOnlySpan<byte> xmp = packet.Span;
        if (xmp.IsEmpty)
        {
            return;
        }

        // The kept part goes behind a packet that still names it, by its MD5 or by the identifier it was read with.
        string name = extended.IsEmpty ? string.Empty : Guid(extended);
        if (!extended.IsEmpty && !ExtendedXmp.Contains(xmp, name))
        {
            if (readGuid is not null && ExtendedXmp.Contains(xmp, readGuid))
            {
                name = readGuid;
            }
            else
            {
                extended = default;
            }
        }

        int maxStandard = ushort.MaxValue - 2 - XmpId.Length;
        if (xmp.Length > maxStandard && rebuilt && ExtendedXmp.TrySplit(packet, out ReadOnlyMemory<byte> standard, out ReadOnlyMemory<byte> rest, out string restGuid))
        {
            xmp = standard.Span;
            extended = rest.Span;
            name = restGuid;
        }
        else if (xmp.Length > maxStandard)
        {
            extended = xmp;
            name = Guid(extended);
            xmp = Encoding.UTF8.GetBytes(
                "<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">"
                + $"<rdf:Description rdf:about=\"\" xmlns:xmpNote=\"http://ns.adobe.com/xmp/note/\" xmpNote:HasExtendedXMP=\"{name}\"/>"
                + "</rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>");
        }

        Segment(writer, JpegMarker.App1, XmpId, xmp);
        if (extended.IsEmpty)
        {
            return;
        }

        byte[] guid = Encoding.ASCII.GetBytes(name);
        const int Chunk = 65400;
        for (int at = 0; at < extended.Length; at += Chunk)
        {
            ReadOnlySpan<byte> part = extended.Slice(at, Math.Min(Chunk, extended.Length - at));
            byte[] data = new byte[ExtendedXmpId.Length + 40 + part.Length];
            ExtendedXmpId.CopyTo(data);
            guid.CopyTo(data.AsSpan(ExtendedXmpId.Length));
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(ExtendedXmpId.Length + 32), (uint)extended.Length);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(ExtendedXmpId.Length + 36), (uint)at);
            part.CopyTo(data.AsSpan(ExtendedXmpId.Length + 40));
            Segment(writer, JpegMarker.App1, data);
        }
    }

    /// <summary>The GUID that links extended XMP to its standard packet: the MD5 of the extended bytes, as 32 uppercase hex digits.</summary>
#pragma warning disable CA5351 // The XMP specification names MD5 for this identifier; it is not used for security.
    private static string Guid(ReadOnlySpan<byte> extended) => Convert.ToHexString(System.Security.Cryptography.MD5.HashData(extended));
#pragma warning restore CA5351

    /// <summary>
    /// Returns the quantization table for a quality, scaled from <paramref name="example"/> with the IJG formula. Values above 255
    /// would need 16-bit tables, which baseline does not allow; 12-bit files take them, up to 32,767, as libjpeg's do.
    /// </summary>
    private static ushort[] Scale(ReadOnlySpan<byte> example, int quality, bool wide)
    {
        int factor = quality < 50 ? 5000 / quality : 200 - (2 * quality);
        ushort[] table = new ushort[64];
        for (int i = 0; i < 64; i++)
        {
            table[i] = (ushort)Math.Clamp(((example[i] * factor) + 50) / 100, 1, wide ? short.MaxValue : 255);
        }

        return table;
    }

    /// <summary>
    /// The luma and chroma quantization tables for one quality, with the forms the transform uses. The last ones built are kept,
    /// since a program usually saves many images at one quality.
    /// </summary>
    private sealed class QuantTables
    {
        private static QuantTables? s_last;

        private QuantTables(int quality, bool wide)
        {
            Quality = quality;
            Wide = wide;
            Quant = [Scale(JpegTables.LumaQuant, quality, wide), Scale(JpegTables.ChromaQuant, quality, wide)];
            Divisors = new int[2][];
            Reciprocals = new ushort[2][];
            for (int t = 0; t < 2 && !wide; t++)
            {
                Divisors[t] = new int[64];
                for (int k = 0; k < 64; k++)
                {
                    Divisors[t][k] = Quant[t][k] * 8;
                }

                Reciprocals[t] = JpegFdct.Reciprocals(Divisors[t]);
            }
        }

        internal int Quality { get; }

        internal bool Wide { get; }

        internal ushort[][] Quant { get; }

        internal int[][] Divisors { get; }

        internal ushort[][] Reciprocals { get; }

        internal static QuantTables For(int quality, bool wide)
        {
            QuantTables? last = Volatile.Read(ref s_last);
            if (last is null || last.Quality != quality || last.Wide != wide)
            {
                last = new QuantTables(quality, wide);
                Volatile.Write(ref s_last, last);
            }

            return last;
        }
    }

    /// <summary>The components a file is written with.</summary>
    private enum Space
    {
        Gray,
        YCbCr,
        Cmyk,
        Ycck,
    }

    /// <summary>The entropy coding of a sequential scan's blocks, implemented by structs so each coding gets its own compiled loop.</summary>
    private interface IBlockCoder
    {
        /// <summary>Codes one block in natural order, of scan component <paramref name="index"/> with table slot <paramref name="table"/>.</summary>
        void Encode(ReadOnlySpan<short> block, int index, ref int predictor, int table);

        /// <summary>Ends the entropy-coded segment before a restart marker.</summary>
        void Finish();

        /// <summary>Starts the segment after a restart marker.</summary>
        void Restart();
    }

    /// <summary>
    /// Huffman coding of a 12-bit frame with the tables in the DHT segments, a block at a time; 8-bit frames are coded a stretch of
    /// MCUs at a time instead (<see cref="Encoder{TPixel}"/>'s CodeHuffmanRow).
    /// </summary>
    private readonly struct WideHuffmanBlocks(JpegBitWriter writer, JpegHuffmanCodes[] dc, JpegHuffmanCodes[] ac) : IBlockCoder
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Encode(ReadOnlySpan<short> block, int index, ref int predictor, int table)
        {
            JpegBlockCoder.EncodeWide(writer, block, ref predictor, dc[table], ac[table]);
        }

        public void Finish()
        {
        }

        public void Restart()
        {
        }
    }

    /// <summary>Arithmetic coding at the default conditioning, with the same slot for the statistics as the quantization table.</summary>
    private readonly struct ArithmeticBlocks(JpegArithmeticEncoder coder) : IBlockCoder
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Encode(ReadOnlySpan<short> block, int index, ref int predictor, int table)
        {
            coder.EncodeBlock(block, index, ref predictor, table, table);
        }

        public void Finish()
        {
            coder.Finish();
        }

        public void Restart()
        {
            coder.Restart();
        }
    }

    /// <summary>The encoding state for one image: its components, tables and the samples of the MCU row being coded.</summary>
    private sealed class Encoder<TPixel> : IDisposable
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private readonly RowAt _rowAt;
        private readonly JpegWriterOptions _options;
        private readonly Rgba8? _background;
        private readonly Space _space;
        private readonly bool _gray;
        private readonly bool _wide;
        private readonly bool _optimize;
        private readonly bool _keepAll;
        private readonly int _width;
        private readonly int _height;
        private readonly int _maxH;
        private readonly int _maxV;
        private readonly int _mcusX;
        private readonly int _mcusY;
        private readonly int _paddedWidth;
        private readonly Plane[] _planes;
        private readonly Workspace _main;
        private readonly int _workers;
        private readonly int[][] _divisors;
        private readonly ushort[][] _reciprocals;
        private readonly ushort[][] _quant;
        private readonly JpegHuffmanCodes[] _dc;
        private readonly JpegHuffmanCodes[] _ac;
        private readonly bool _arithmetic;
        private readonly int[] _predictors;
        private readonly TPixel[]? _window;
        private readonly List<short[]>? _kept;
        private readonly YuvRaster<byte>? _yuv;
        private short[]? _blocks;

        // When workers count the symbols (CountsAsTransformed): each block's DC as it leaves the quantizer, in coding order.
        private readonly short[]? _dcs;
        private JpegArithmeticEncoder? _coder;
        private int _mcu;
        private int _restart;
        private int _rowsIn;

        internal Encoder(EncodeStart<TPixel> start, JpegWriterOptions options, YuvRaster<byte>? planes = null)
        {
            Raster<TPixel>? raster = start.Whole;
            _options = options;

            // CMYK pixels have no alpha, so a background has nothing to fill and must not send their inks through RGB.
            _background = TPixel.Layout.ChannelOrder == PixelChannelOrder.Cmyk ? null : options.Background;
            _width = start.Width;
            _height = start.Height;
            _yuv = planes;
            _space = ChooseSpace(options, planes);
            _gray = _space == Space.Gray;
            _wide = options.Precision == 12;
            if (planes is not null && _wide)
            {
                throw new ArgumentException("JPEG: 8-bit planes are written at 8 bits; leave Precision at 8.", nameof(options));
            }

            // The standard Huffman tables code 8-bit magnitudes only, so 12-bit files always get their own, as in libjpeg-turbo.
            // Arithmetic coding has no tables, so it codes every row as it comes.
            _arithmetic = options.Arithmetic;
            _optimize = !_arithmetic && (options.OptimizeHuffman || _wide);
            _keepAll = _optimize || options.Progressive;
            (_maxH, _maxV) = _space is Space.Gray or Space.Cmyk ? (1, 1) : planes is not null ? planes.ChromaFormat switch
            {
                ChromaFormat.Yuv444 => (1, 1),
                ChromaFormat.Yuv422 => (2, 1),
                _ => (2, 2),
            }
            : options.Subsampling switch
            {
                ChromaSubsampling.Subsample444 => (1, 1),
                ChromaSubsampling.Subsample422 => (2, 1),
                _ => (2, 2),
            };

            _mcusX = (_width + (8 * _maxH) - 1) / (8 * _maxH);
            _mcusY = (_height + (8 * _maxV) - 1) / (8 * _maxV);
            _paddedWidth = _mcusX * 8 * _maxH;
            QuantTables tables = QuantTables.For(options.Quality, _wide);

            // CMYK, like gray, uses the luma tables for every component; YCCK uses the chroma ones for Cb and Cr (libjpeg's choice).
            bool single = _space is Space.Gray or Space.Cmyk;
            int count = single ? 1 : 2;
            (_quant, _divisors, _reciprocals) = (tables.Quant[..count], tables.Divisors[..count], tables.Reciprocals[..count]);
            _dc = single ? [JpegHuffmanCodes.DcLuma] : [JpegHuffmanCodes.DcLuma, JpegHuffmanCodes.DcChroma];
            _ac = single ? [JpegHuffmanCodes.AcLuma] : [JpegHuffmanCodes.AcLuma, JpegHuffmanCodes.AcChroma];

            // Large images transform MCU rows on other threads while this one Huffman-codes the rows before them. Streamed rows
            // come one MCU row at a time, so there is nothing to transform ahead.
            _workers = (raster is not null || planes is not null) && start.Context.MaxParallelism > 1 && (long)_width * _height >= ParallelPixels && _mcusY > 1
                ? Math.Min(start.Context.MaxParallelism - 1, MaxWorkers)
                : 0;
            _main = CreateWorkspace();
            _planes = _main.Planes;
            _predictors = new int[_planes.Length];
            if (CountsAsTransformed)
            {
                _dcs = ArrayPool<short>.Shared.Rent(BlocksPerRow() * _mcusY);
            }

            // The new modes that hold every quantized block count them against the memory limit (optimized baseline tables have
            // always held them unchecked, and still do).
            if ((_wide && !_arithmetic) || options.Progressive)
            {
                long held = (long)BlocksPerRow() * 64 * sizeof(short) * _mcusY;
                if (held > start.Context.Limits.MaxTotalBytes)
                {
                    throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), start.Context.Limits.MaxTotalBytes, held);
                }
            }

            if (raster is not null)
            {
                _rowAt = y => raster.Row(y);
            }
            else if (planes is not null)
            {
                _rowAt = _ => throw new InvalidOperationException("Planes are encoded without rows.");
            }
            else
            {
                int rows = 8 * _maxV;
                TPixel[] window = _window = ArrayPool<TPixel>.Shared.Rent(_width * rows);
                _rowAt = y => window.AsSpan((y % rows) * _width, _width);
                _kept = _keepAll ? [] : null;
            }
        }

        /// <summary>Picks the components to write from the options and the pixel type (or the planes' chroma format).</summary>
        private static Space ChooseSpace(JpegWriterOptions options, YuvRaster<byte>? planes)
        {
            if (planes is not null)
            {
                return options.ColorType switch
                {
                    JpegColorType.Cmyk or JpegColorType.Ycck => throw new ArgumentException("JPEG: YUV planes are written as YCbCr or gray, not CMYK.", nameof(options)),
                    JpegColorType.Gray => Space.Gray,
                    _ => planes.ChromaFormat == ChromaFormat.Yuv400 ? Space.Gray : Space.YCbCr,
                };
            }

            return options.ColorType switch
            {
                JpegColorType.Gray => Space.Gray,
                JpegColorType.Cmyk => Space.Cmyk,
                JpegColorType.Ycck => Space.Ycck,
                _ => TPixel.Layout.ChannelOrder switch
                {
                    PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha => Space.Gray,
                    PixelChannelOrder.Cmyk => Space.Cmyk,
                    _ => Space.YCbCr,
                },
            };
        }

        /// <summary>Gets whether the file's components are color (YCbCr), not gray or CMYK.</summary>
        internal bool IsColor => _space == Space.YCbCr;

        /// <summary>Gets the color space and chroma sampling written, for a diagnostic.</summary>
        internal string Describe => _space switch
        {
            Space.Gray => "gray",
            Space.Cmyk => "CMYK",
            Space.Ycck => "YCCK",
            _ => (_maxH, _maxV) switch
            {
                (1, 1) => "YCbCr 4:4:4",
                (2, 1) => "YCbCr 4:2:2",
                _ => "YCbCr 4:2:0",
            },
        };

        /// <summary>The component id in the frame and scans: 1, 2, 3 (and 4) as libjpeg numbers them, but C, M, Y, K for CMYK.</summary>
        private int ComponentId(int i) => _space == Space.Cmyk ? "CMYK"[i] : i + 1;

        /// <summary>JFIF APP0 for gray and YCbCr; Adobe APP14 for CMYK and YCCK, which JFIF does not cover, as libjpeg writes.</summary>
        internal void WriteIdentification(JpegBitWriter writer, Resolution? resolution)
        {
            if (_space is Space.Cmyk or Space.Ycck)
            {
                WriteAdobe(writer, _space == Space.Cmyk ? (byte)0 : (byte)2);
            }
            else
            {
                WriteJfif(writer, resolution);
            }
        }

        /// <summary>Returns image row <paramref name="y"/>.</summary>
        private delegate ReadOnlySpan<TPixel> RowAt(int y);

        /// <summary>Images with fewer pixels than this are encoded on one thread.</summary>
        private const long ParallelPixels = 1 << 20;

        /// <summary>
        /// The most threads transforming rows for the one coding them; past this the Huffman coder is the limit, and each more
        /// thread only costs memory.
        /// </summary>
        private const int MaxWorkers = 4;

        /// <summary>
        /// DQT and the frame header (SOF0 for baseline, SOF1 for 12-bit sequential, SOF2 for progressive; SOF9 and SOF10 for the
        /// arithmetic-coded ones), laid out as libjpeg does: one table per segment, 16-bit entries only for a table that needs them.
        /// </summary>
        internal void WriteHeaders(JpegBitWriter writer)
        {
            for (int t = 0; t < _quant.Length; t++)
            {
                bool sixteen = _quant[t].Any(q => q > byte.MaxValue);
                byte[] dqt = new byte[sixteen ? 129 : 65];
                dqt[0] = (byte)((sixteen ? 0x10 : 0) | t);
                for (int k = 0; k < 64; k++)
                {
                    ushort q = _quant[t][JpegTables.ZigZag[k]];
                    if (sixteen)
                    {
                        BinaryPrimitives.WriteUInt16BigEndian(dqt.AsSpan(1 + (2 * k)), q);
                    }
                    else
                    {
                        dqt[1 + k] = (byte)q;
                    }
                }

                Segment(writer, JpegMarker.Dqt, dqt);
            }

            byte[] sof = new byte[6 + (3 * _planes.Length)];
            sof[0] = (byte)(_wide ? 12 : 8);
            BinaryPrimitives.WriteUInt16BigEndian(sof.AsSpan(1), (ushort)_height);
            BinaryPrimitives.WriteUInt16BigEndian(sof.AsSpan(3), (ushort)_width);
            sof[5] = (byte)_planes.Length;
            for (int i = 0; i < _planes.Length; i++)
            {
                sof[6 + (3 * i)] = (byte)ComponentId(i);
                sof[7 + (3 * i)] = (byte)((_planes[i].H << 4) | _planes[i].V);
                sof[8 + (3 * i)] = (byte)_planes[i].Table;
            }

            byte marker = _arithmetic
                ? _options.Progressive ? JpegMarker.Sof10 : JpegMarker.Sof9
                : _options.Progressive ? JpegMarker.Sof2 : _wide ? JpegMarker.Sof1 : JpegMarker.Sof0;
            Segment(writer, marker, sof);
        }

        /// <summary>
        /// Writes DHT, DRI, SOS and the entropy-coded data, after a counting pass when tables are optimized, yielding after each MCU
        /// row; a progressive file transforms every row first (yielding after each) and then writes its scans.
        /// </summary>
        internal IEnumerable<int> WriteScan(JpegBitWriter writer)
        {
            using RowProducer rows = new(this, keepAll: _keepAll);
            SaveReporter? reporter = SaveReporter.Current;
            if (_options.Progressive)
            {
                // The rows are gathered, then the scans coded from them: count the gathering as the first half.
                for (int my = 0; my < _mcusY; my++)
                {
                    rows.Get(my);
                    reporter?.Rows(my + 1, 2L * _mcusY);
                    yield return my;
                }

                WriteProgressive(writer, rows.Get);
                yield break;
            }

            if (_optimize)
            {
                Optimize(rows.Get, rows.Workspaces(_main));
            }

            BeginScan(writer);
            for (int my = 0; my < _mcusY; my++)
            {
                CodeRow(writer, rows.Get(my));
                rows.Release(my);
                reporter?.Rows(my + 1, _mcusY);
                yield return my;
            }
        }

        /// <summary>Starts a streamed scan: with the standard tables its markers go out now, before any row.</summary>
        internal void StartStream(JpegBitWriter writer)
        {
            if (!_keepAll)
            {
                BeginScan(writer);
            }
        }

        /// <summary>
        /// Takes the next image row of a streamed encode. Each full MCU row (and the last, padded) is transformed, then coded, or
        /// kept for the counting pass when tables are optimized.
        /// </summary>
        internal void StreamRow(JpegBitWriter writer, ReadOnlySpan<TPixel> row)
        {
            int rows = 8 * _maxV;
            row.CopyTo(_window.AsSpan((_rowsIn % rows) * _width, _width));
            _rowsIn++;
            if (_rowsIn % rows != 0 && _rowsIn != _height)
            {
                return;
            }

            int length = BlocksPerRow() * 64;
            short[] blocks = _kept is not null ? ArrayPool<short>.Shared.Rent(length) : _blocks ??= ArrayPool<short>.Shared.Rent(length);
            TransformRow((_rowsIn - 1) / rows, blocks, _main);
            if (_kept is not null)
            {
                _kept.Add(blocks);
            }
            else
            {
                CodeRow(writer, blocks);
            }
        }

        /// <summary>
        /// Ends the scan: a streamed encode with optimized tables counts and codes its kept rows now, and a progressive one writes
        /// its scans.
        /// </summary>
        internal void EndScan(JpegBitWriter writer)
        {
            if (_kept is not null && _options.Progressive)
            {
                WriteProgressive(writer, my => _kept[my]);
            }
            else if (_kept is not null)
            {
                Optimize(my => _kept[my], [_main]);
                BeginScan(writer);
                foreach (short[] row in _kept)
                {
                    CodeRow(writer, row);
                }
            }

            _coder?.Finish();
            writer.Align();
        }

        /// <summary>
        /// Gets whether the symbols are counted as the rows are transformed, when workers transform them: the AC symbols of each
        /// row by the thread that transforms it, into its workspace's counts (their order does not matter), and the DC of each
        /// block kept in coding order for the DC symbols, which depend on the block before. On one thread the counting pass that
        /// follows each row's transform is as fast and needs no kept DC values.
        /// </summary>
        private bool CountsAsTransformed => _optimize && !_options.Progressive && _workers > 0;

        /// <summary>
        /// Counts every symbol of every MCU row and replaces the standard tables with optimal ones. Each row is counted as
        /// <paramref name="rows"/> hands it over, just transformed on this thread; or, when the workers counted the AC symbols as
        /// they transformed, those counts are summed from <paramref name="workspaces"/> and only the DC symbols are counted here,
        /// from the kept DC values.
        /// </summary>
        private void Optimize(Func<int, short[]> rows, Workspace[] workspaces)
        {
            Span<long> counts = stackalloc long[4 * 256];
            counts.Clear();
            Span<int> predictors = stackalloc int[_planes.Length];
            predictors.Clear();
            short[]? dcs = _dcs;
            int mcu = 0;
            for (int my = 0; my < _mcusY; my++)
            {
                short[] row = rows(my);
                int b = 0;
                for (int mx = 0; mx < _mcusX; mx++, mcu++)
                {
                    if (RestartDue(mcu))
                    {
                        predictors.Clear();
                    }

                    for (int i = 0; i < _planes.Length; i++)
                    {
                        int t = _planes[i].Table;
                        for (int n = 0; n < _planes[i].BlocksPerMcu; n++, b++)
                        {
                            if (dcs is null)
                            {
                                JpegBlockCoder.Count(row.AsSpan(b * 64, 64), ref predictors[i], counts.Slice(t * 512, 256), counts.Slice((t * 512) + 256, 256));
                            }
                            else
                            {
                                JpegBlockCoder.CountDc(dcs[(my * BlocksPerRow()) + b], ref predictors[i], counts.Slice(t * 512, 256));
                            }
                        }
                    }
                }
            }

            foreach (Workspace workspace in workspaces)
            {
                for (int t = 0; t < _dc.Length && workspace.AcCounts.Length > 0; t++)
                {
                    ReadOnlySpan<long> ac = workspace.AcCounts.AsSpan(t * 256, 256);
                    Span<long> total = counts.Slice((t * 512) + 256, 256);
                    for (int i = 0; i < 256; i++)
                    {
                        total[i] += ac[i];
                    }
                }
            }

            for (int t = 0; t < _dc.Length; t++)
            {
                _dc[t] = JpegHuffmanCodes.Optimal(counts.Slice(t * 512, 256));
                _ac[t] = JpegHuffmanCodes.Optimal(counts.Slice((t * 512) + 256, 256));
            }
        }

        /// <summary>Writes DRI and every progressive scan from the transformed MCU rows.</summary>
        private void WriteProgressive(JpegBitWriter writer, Func<int, short[]> rows)
        {
            if (_options.RestartInterval > 0)
            {
                Span<byte> dri = stackalloc byte[2];
                BinaryPrimitives.WriteUInt16BigEndian(dri, (ushort)_options.RestartInterval);
                Segment(writer, JpegMarker.Dri, dri);
            }

            JpegProgressiveEncoder.Component[] components = new JpegProgressiveEncoder.Component[_planes.Length];
            int offset = 0;
            for (int i = 0; i < _planes.Length; i++)
            {
                Plane p = _planes[i];
                components[i] = new(ComponentId(i), p.H, p.V, p.Table, p.BlocksWide, p.BlocksHigh, offset);
                offset += p.BlocksPerMcu;
            }

            JpegProgressiveEncoder encoder = new(components, _mcusX, _mcusY, _options.RestartInterval, rows);
            encoder.Write(writer, JpegProgressiveEncoder.Script(components.Length, _space == Space.YCbCr), Segment, _arithmetic);
        }

        /// <summary>Writes DHT (for Huffman coding), DRI and SOS, and starts coding from the first MCU.</summary>
        private void BeginScan(JpegBitWriter writer)
        {
            for (int t = 0; t < _dc.Length && !_arithmetic; t++)
            {
                WriteHuffman(writer, 0, t, _dc[t]);
                WriteHuffman(writer, 1, t, _ac[t]);
            }

            if (_options.RestartInterval > 0)
            {
                Span<byte> dri = stackalloc byte[2];
                BinaryPrimitives.WriteUInt16BigEndian(dri, (ushort)_options.RestartInterval);
                Segment(writer, JpegMarker.Dri, dri);
            }

            byte[] sos = new byte[1 + (2 * _planes.Length) + 3];
            sos[0] = (byte)_planes.Length;
            for (int i = 0; i < _planes.Length; i++)
            {
                sos[1 + (2 * i)] = (byte)ComponentId(i);
                sos[2 + (2 * i)] = (byte)((_planes[i].Table << 4) | _planes[i].Table);
            }

            sos[^2] = 63;
            Segment(writer, JpegMarker.Sos, sos);
            Array.Clear(_predictors);
            _mcu = 0;
            _restart = 0;
            _coder = _arithmetic ? new JpegArithmeticEncoder(writer) : null;
        }

        /// <summary>Entropy-codes one transformed MCU row, with a restart marker where one is due.</summary>
        private void CodeRow(JpegBitWriter writer, short[] row)
        {
            if (_coder is null && !_wide)
            {
                CodeHuffmanRow(writer, row);
            }
            else if (_coder is null)
            {
                CodeRow(writer, row, new WideHuffmanBlocks(writer, _dc, _ac));
            }
            else
            {
                CodeRow(writer, row, new ArithmeticBlocks(_coder));
            }
        }

        /// <summary>
        /// Huffman-codes one MCU row of an 8-bit frame: each stretch of MCUs up to the next restart in one call, which keeps the
        /// bit buffer in registers across blocks.
        /// </summary>
        private void CodeHuffmanRow(JpegBitWriter writer, short[] row)
        {
            Plane[] planes = _planes;
            Span<int> blocksPerMcu = stackalloc int[planes.Length];
            Span<int> tables = stackalloc int[planes.Length];
            int perMcu = 0;
            for (int i = 0; i < planes.Length; i++)
            {
                blocksPerMcu[i] = planes[i].BlocksPerMcu;
                tables[i] = planes[i].Table;
                perMcu += planes[i].BlocksPerMcu;
            }

            int interval = _options.RestartInterval;
            int mcu = _mcu;
            for (int mx = 0; mx < _mcusX;)
            {
                if (RestartDue(mcu))
                {
                    writer.Align();
                    writer.Marker((byte)(JpegMarker.Rst0 + _restart));
                    _restart = (_restart + 1) & 7;
                    Array.Clear(_predictors);
                }

                int stretch = interval > 0 ? Math.Min(_mcusX - mx, interval - (mcu % interval)) : _mcusX - mx;
                JpegBlockCoder.EncodeMcus(writer, row.AsSpan(mx * perMcu * 64, stretch * perMcu * 64), stretch, blocksPerMcu, tables, _predictors, _dc, _ac);
                mx += stretch;
                mcu += stretch;
            }

            _mcu = mcu;
        }

        /// <summary>Codes one MCU row with <paramref name="coder"/>, a struct so the JIT compiles the loop for each coding.</summary>
        private void CodeRow<TCoder>(JpegBitWriter writer, short[] row, TCoder coder)
            where TCoder : struct, IBlockCoder
        {
            // Locals, not fields, in the loop: the coder is the slowest stage of a parallel encode.
            int[] predictors = _predictors;
            Plane[] planes = _planes;
            int mcu = _mcu;
            int b = 0;
            for (int mx = 0; mx < _mcusX; mx++, mcu++)
            {
                if (RestartDue(mcu))
                {
                    coder.Finish();
                    writer.Align();
                    writer.Marker((byte)(JpegMarker.Rst0 + _restart));
                    _restart = (_restart + 1) & 7;
                    Array.Clear(predictors);
                    coder.Restart();
                }

                for (int i = 0; i < planes.Length; i++)
                {
                    int t = planes[i].Table;
                    for (int n = 0; n < planes[i].BlocksPerMcu; n++, b++)
                    {
                        coder.Encode(row.AsSpan(b * 64, 64), i, ref predictors[i], t);
                    }
                }
            }

            _mcu = mcu;
        }

        public void Dispose()
        {
            _main.Dispose();
            if (_window is not null)
            {
                ArrayPool<TPixel>.Shared.Return(_window);
            }

            if (_blocks is not null)
            {
                ArrayPool<short>.Shared.Return(_blocks);
            }

            if (_dcs is not null)
            {
                ArrayPool<short>.Shared.Return(_dcs);
            }

            foreach (short[] row in _kept ?? [])
            {
                ArrayPool<short>.Shared.Return(row);
            }
        }

        private static void WriteHuffman(JpegBitWriter writer, int tableClass, int slot, JpegHuffmanCodes codes)
        {
            byte[] dht = new byte[17 + codes.Symbols.Length];
            dht[0] = (byte)((tableClass << 4) | slot);
            codes.Counts.CopyTo(dht, 1);
            codes.Symbols.CopyTo(dht, 17);
            Segment(writer, JpegMarker.Dht, dht);
        }

        private bool RestartDue(int mcu) => _options.RestartInterval > 0 && mcu > 0 && mcu % _options.RestartInterval == 0;

        private int BlocksPerRow() => _mcusX * _planes.Sum(p => p.BlocksPerMcu);

        /// <summary>
        /// Planes and conversion buffers for one thread: luma (and YCCK's black) at the padded width, chroma averaged down, CMYK's
        /// four inks at full size.
        /// </summary>
        private Workspace CreateWorkspace()
        {
            Plane Full(int table) => new(_maxH, _maxV, table, _paddedWidth, 8 * _maxV, _width, _height, _maxH, _maxV, _wide);
            Plane Chroma() => new(1, 1, 1, _paddedWidth / _maxH, 8, _width, _height, _maxH, _maxV, _wide);
            Plane[] planes = _space switch
            {
                Space.Gray => [Full(0)],
                Space.Cmyk => [Full(0), Full(0), Full(0), Full(0)],
                Space.Ycck => [Full(0), Chroma(), Chroma(), Full(0)],
                _ => [Full(0), Chroma(), Chroma()],
            };
            return new Workspace(planes, _width, _paddedWidth * 8 * _maxV, _wide, CountsAsTransformed);
        }

        /// <summary>
        /// Hands transformed MCU rows to the coder in order. On one thread each row is transformed when asked for. With workers,
        /// they take rows in turn into a ring of buffers a few rows ahead of the coder, which waits for each row in order and frees
        /// its buffer once coded; for optimized tables every row is kept for the second pass instead of a ring.
        /// </summary>
        private sealed class RowProducer : IDisposable
        {
            private readonly Encoder<TPixel> _encoder;
            private readonly bool _keepAll;
            private readonly short[][] _buffers;
            private readonly byte[] _ready;
            private readonly Task[] _tasks;
            private readonly Workspace[] _workspaces;
            private int _next = -1;
            private int _nextWorkspace = -1;
            private int _transformed;
            private int _released;
            private bool _stop;
            private Exception? _failure;

            internal RowProducer(Encoder<TPixel> encoder, bool keepAll)
            {
                _encoder = encoder;
                _keepAll = keepAll;
                int rows = encoder._mcusY;
                int count = keepAll ? rows : encoder._workers == 0 ? 1 : Math.Min(rows, 4 * encoder._workers);
                int length = encoder.BlocksPerRow() * 64;
                _buffers = new short[count][];
                for (int i = 0; i < count; i++)
                {
                    _buffers[i] = ArrayPool<short>.Shared.Rent(length);
                }

                _ready = encoder._workers == 0 ? [] : new byte[rows];

                // Workspaces are rented and returned on this thread: a worker thread ends with the encode, and arrays returned
                // on it would stay in its thread-local pool cache and be lost.
                _workspaces = new Workspace[encoder._workers];
                for (int i = 0; i < _workspaces.Length; i++)
                {
                    _workspaces[i] = encoder.CreateWorkspace();
                }

                _tasks = new Task[encoder._workers];
                for (int i = 0; i < _tasks.Length; i++)
                {
                    _tasks[i] = Task.Factory.StartNew(Work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                }
            }

            /// <summary>Gets every workspace rows are transformed with: <paramref name="main"/> and the workers'.</summary>
            internal Workspace[] Workspaces(Workspace main) => [main, .. _workspaces];

            /// <summary>Returns MCU row <paramref name="my"/>, transformed; rows are asked for in order.</summary>
            internal short[] Get(int my)
            {
                short[] buffer = _buffers[my % _buffers.Length];
                if (_tasks.Length == 0)
                {
                    // Kept rows are transformed on the first pass, while the counting that follows still finds them in cache.
                    if (!_keepAll || my >= _transformed)
                    {
                        _encoder.TransformRow(my, buffer, _encoder._main);
                        _transformed = my + 1;
                    }

                    return buffer;
                }

                SpinWait wait = default;
                while (Volatile.Read(ref _ready[my]) == 0)
                {
                    if (Volatile.Read(ref _failure) is Exception failure)
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
                    }

                    wait.SpinOnce(sleep1Threshold: -1);
                }

                return buffer;
            }

            /// <summary>Says row <paramref name="my"/> is coded, so its buffer can take a later row.</summary>
            internal void Release(int my)
            {
                Volatile.Write(ref _released, my + 1);
            }

            public void Dispose()
            {
                Volatile.Write(ref _stop, true);
                foreach (Task task in _tasks)
                {
                    try
                    {
                        task.Wait();
                    }
                    catch (AggregateException)
                    {
                        // Reported through Get.
                    }
                }

                foreach (short[] buffer in _buffers)
                {
                    ArrayPool<short>.Shared.Return(buffer);
                }

                foreach (Workspace workspace in _workspaces)
                {
                    workspace.Dispose();
                }
            }

            private void Work()
            {
                Workspace workspace = _workspaces[Interlocked.Increment(ref _nextWorkspace)];
                try
                {
                    while (!Volatile.Read(ref _stop))
                    {
                        int my = Interlocked.Increment(ref _next);
                        if (my >= _encoder._mcusY)
                        {
                            return;
                        }

                        // A ring buffer is free once the row that used it before is coded.
                        SpinWait wait = default;
                        while (!_keepAll && my - Volatile.Read(ref _released) >= _buffers.Length)
                        {
                            if (Volatile.Read(ref _stop))
                            {
                                return;
                            }

                            wait.SpinOnce(sleep1Threshold: -1);
                        }

                        _encoder.TransformRow(my, _buffers[my % _buffers.Length], workspace);
                        Volatile.Write(ref _ready[my], 1);
                    }
                }
                catch (Exception e)
                {
                    Interlocked.CompareExchange(ref _failure, e, null);
                }
            }
        }

        /// <summary>
        /// Fills the blocks of MCU row <paramref name="my"/> that lie outside the image (libjpeg's dummy blocks): flat, with the DC
        /// of the block before in MCU order, which the transform has written by now.
        /// </summary>
        private void PadRow(int my, short[] blocks, Plane[] planes)
        {
            int b = 0;
            for (int mx = 0; mx < _mcusX; mx++)
            {
                foreach (Plane p in planes)
                {
                    for (int v = 0; v < p.V; v++)
                    {
                        for (int h = 0; h < p.H; h++, b++)
                        {
                            if ((mx * p.H) + h >= p.BlocksWide || (my * p.V) + v >= p.BlocksHigh)
                            {
                                Span<short> block = blocks.AsSpan(b * 64, 64);
                                block.Clear();
                                block[0] = blocks[(b - 1) * 64];
                            }
                        }
                    }
                }
            }
        }

        /// <summary>Converts MCU row <paramref name="my"/> and codes its blocks into <paramref name="blocks"/>, in MCU order, each in natural order.</summary>
        private void TransformRow(int my, short[] blocks, Workspace workspace)
        {
            int rows = 8 * _maxV;
            ConvertRows(my * rows, rows, workspace);
            Plane[] planes = workspace.Planes;
            bool vector = Avx2.IsSupported && !_wide;
            bool vector128 = !vector && !_wide && Simd128.IsSupported;
            int perMcu = 0;
            foreach (Plane p in planes)
            {
                perMcu += p.BlocksPerMcu;
            }

            // Each plane's block rows left to right, two blocks at a time with AVX2, into their places in MCU order.
            bool padded = false;
            int offset = 0;
            foreach (Plane p in planes)
            {
                int[] divisors = _divisors[p.Table];
                ushort[] reciprocals = _reciprocals[p.Table];
                padded |= p.BlocksWide < _mcusX * p.H;
                for (int v = 0; v < p.V; v++, offset += p.H)
                {
                    if ((my * p.V) + v >= p.BlocksHigh)
                    {
                        padded = true;
                        continue;
                    }

                    int row = v * 8 * p.Stride;
                    int bx = 0, mx = 0, h = 0;
                    if (vector)
                    {
                        for (; bx + 1 < p.BlocksWide; bx += 2)
                        {
                            Span<short> first = blocks.AsSpan(((mx * perMcu) + offset + h) * 64, 64);
                            if (++h == p.H)
                            {
                                h = 0;
                                mx++;
                            }

                            Span<short> second = blocks.AsSpan(((mx * perMcu) + offset + h) * 64, 64);
                            if (++h == p.H)
                            {
                                h = 0;
                                mx++;
                            }

                            JpegFdct.ForwardAvx2(p.Samples.AsSpan(row + (bx * 8)), p.Stride, reciprocals, first, second);
                        }
                    }

                    for (; bx < p.BlocksWide; bx++)
                    {
                        Span<short> block = blocks.AsSpan(((mx * perMcu) + offset + h) * 64, 64);
                        if (++h == p.H)
                        {
                            h = 0;
                            mx++;
                        }

                        if (_wide)
                        {
                            JpegFdct12.Forward(p.Wide.AsSpan(row + (bx * 8)), p.Stride, _quant[p.Table], block);
                        }
                        else if (vector)
                        {
                            JpegFdct.ForwardAvx2(p.Samples.AsSpan(row + (bx * 8)), p.Stride, reciprocals, block);
                        }
                        else if (vector128)
                        {
                            JpegFdct.Forward128(p.Samples.AsSpan(row + (bx * 8)), p.Stride, reciprocals, block);
                        }
                        else
                        {
                            JpegFdct.Forward(p.Samples.AsSpan(row + (bx * 8)), p.Stride, divisors, block);
                        }
                    }
                }
            }

            if (padded)
            {
                PadRow(my, blocks, planes);
            }

            if (workspace.AcCounts.Length > 0)
            {
                CountRow(my, blocks, workspace.AcCounts);
            }
        }

        /// <summary>
        /// Counts the AC symbols of MCU row <paramref name="my"/>, just transformed into <paramref name="blocks"/> and still in
        /// cache, into <paramref name="counts"/>, and keeps the DC of each block for <see cref="Optimize"/>.
        /// </summary>
        private void CountRow(int my, short[] blocks, long[] counts)
        {
            Plane[] planes = _planes;
            Span<short> dcs = _dcs.AsSpan(my * BlocksPerRow(), BlocksPerRow());
            int b = 0;
            for (int mx = 0; mx < _mcusX; mx++)
            {
                for (int i = 0; i < planes.Length; i++)
                {
                    Span<long> ac = counts.AsSpan(planes[i].Table * 256, 256);
                    for (int n = 0; n < planes[i].BlocksPerMcu; n++, b++)
                    {
                        ReadOnlySpan<short> block = blocks.AsSpan(b * 64, 64);
                        JpegBlockCoder.CountAc(block, ac);
                        dcs[b] = block[0];
                    }
                }
            }
        }

        /// <summary>
        /// Converts image rows <paramref name="first"/> to <paramref name="first"/> + <paramref name="count"/> into the component
        /// planes, repeating the last row and column of the image to fill whole MCUs, and averages chroma down.
        /// </summary>
        private void ConvertRows(int first, int count, Workspace workspace)
        {
            if (_yuv is not null)
            {
                CopyPlanes(_yuv, first, count, workspace);
                return;
            }

            if (_wide)
            {
                ConvertRows12(first, count, workspace);
                return;
            }

            Plane[] planes = workspace.Planes;
            Plane luma = planes[0];
            bool subsampled = !_gray && (_maxH > 1 || _maxV > 1);
            for (int r = 0; r < count; r++)
            {
                int y = Math.Min(first + r, _height - 1);
                Span<byte> lumaRow = luma.Samples.AsSpan(r * luma.Stride, _paddedWidth);
                if (_gray && _background is null && TPixel.Layout.ChannelOrder is PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha)
                {
                    PixelConvert.Convert<TPixel, Gray8>(_rowAt(y), MemoryMarshal.Cast<byte, Gray8>(lumaRow[.._width]));
                    lumaRow[_width..].Fill(lumaRow[_width - 1]);
                    continue;
                }

                if (_space is Space.Cmyk or Space.Ycck)
                {
                    InkRow(y, r, workspace, subsampled);
                    continue;
                }

                // Rgba8 rows convert as they are, the alpha ignored as the copy to Rgb8 would drop it; other pixels go through Rgb8.
                bool rgba = typeof(TPixel) == typeof(Rgba8) && _background is null;
                ReadOnlySpan<byte> pixels = rgba ? MemoryMarshal.AsBytes(_rowAt(y)) : RgbRow(y, workspace);
                if (_gray)
                {
                    if (rgba)
                    {
                        JpegEncodeKernels.LumaFromRgba(pixels, lumaRow[.._width]);
                    }
                    else
                    {
                        JpegEncodeKernels.Luma(pixels, lumaRow[.._width]);
                    }

                    lumaRow[_width..].Fill(lumaRow[_width - 1]);
                    continue;
                }

                // Chroma goes straight to its plane at full sampling, or to full-size rows to be averaged down.
                Span<byte> cb = subsampled ? workspace.FullCb.AsSpan(r * _paddedWidth, _paddedWidth) : planes[1].Samples.AsSpan(r * planes[1].Stride, _paddedWidth);
                Span<byte> cr = subsampled ? workspace.FullCr.AsSpan(r * _paddedWidth, _paddedWidth) : planes[2].Samples.AsSpan(r * planes[2].Stride, _paddedWidth);
                if (rgba)
                {
                    JpegEncodeKernels.YCbCrFromRgba(pixels, lumaRow[.._width], cb[.._width], cr[.._width]);
                }
                else
                {
                    JpegEncodeKernels.YCbCr(pixels, lumaRow[.._width], cb[.._width], cr[.._width]);
                }
                lumaRow[_width..].Fill(lumaRow[_width - 1]);
                cb[_width..].Fill(cb[_width - 1]);
                cr[_width..].Fill(cr[_width - 1]);
            }

            if (subsampled)
            {
                Downsample(workspace.FullCb, first, count, planes[1]);
                Downsample(workspace.FullCr, first, count, planes[2]);
            }
        }

        /// <summary>
        /// Converts image row <paramref name="y"/> to ink and writes it as row <paramref name="r"/> of the planes: CMYK as the four
        /// inks inverted, as Adobe stores them; YCCK as libjpeg converts those stored values, their cyan, magenta and yellow inverted
        /// again (which gives back the inks) taken for RGB and converted to YCbCr, with the black as stored.
        /// </summary>
        private void InkRow(int y, int r, Workspace workspace, bool subsampled)
        {
            Plane[] planes = workspace.Planes;
            ReadOnlySpan<byte> ink;
            if (_background is null && typeof(TPixel) == typeof(Cmyk8))
            {
                ink = MemoryMarshal.AsBytes(_rowAt(y));
            }
            else if (_background is null && TPixel.Layout.ChannelOrder == PixelChannelOrder.Cmyk)
            {
                PixelConvert.Convert(_rowAt(y), MemoryMarshal.Cast<byte, Cmyk8>(workspace.Rgba.AsSpan(0, _width * 4)));
                ink = workspace.Rgba.AsSpan(0, _width * 4);
            }
            else
            {
                // Other pixels go through 8-bit RGB (composited first when there is a background) and the plain formula.
                JpegEncodeKernels.InksFromRgb(RgbRow(y, workspace), workspace.Rgba.AsSpan(0, _width * 4));
                ink = workspace.Rgba.AsSpan(0, _width * 4);
            }

            if (_space == Space.Cmyk)
            {
                Span<byte> c = planes[0].Samples.AsSpan(r * planes[0].Stride, _paddedWidth);
                Span<byte> m = planes[1].Samples.AsSpan(r * planes[1].Stride, _paddedWidth);
                Span<byte> yellow = planes[2].Samples.AsSpan(r * planes[2].Stride, _paddedWidth);
                Span<byte> k = planes[3].Samples.AsSpan(r * planes[3].Stride, _paddedWidth);
                JpegEncodeKernels.SplitInverted(ink, c[.._width], m[.._width], yellow[.._width], k[.._width]);
                Pad(c, _width);
                Pad(m, _width);
                Pad(yellow, _width);
                Pad(k, _width);
                return;
            }

            Span<byte> rgb = workspace.Rgb.AsSpan(0, _width * 3);
            Span<byte> black = planes[3].Samples.AsSpan(r * planes[3].Stride, _paddedWidth);
            for (int x = 0; x < _width; x++)
            {
                rgb[3 * x] = ink[4 * x];
                rgb[(3 * x) + 1] = ink[(4 * x) + 1];
                rgb[(3 * x) + 2] = ink[(4 * x) + 2];
                black[x] = (byte)~ink[(4 * x) + 3];
            }

            Span<byte> luma = planes[0].Samples.AsSpan(r * planes[0].Stride, _paddedWidth);
            Span<byte> cb = subsampled ? workspace.FullCb.AsSpan(r * _paddedWidth, _paddedWidth) : planes[1].Samples.AsSpan(r * planes[1].Stride, _paddedWidth);
            Span<byte> cr = subsampled ? workspace.FullCr.AsSpan(r * _paddedWidth, _paddedWidth) : planes[2].Samples.AsSpan(r * planes[2].Stride, _paddedWidth);
            JpegEncodeKernels.YCbCr(rgb, luma[.._width], cb[.._width], cr[.._width]);
            Pad(luma, _width);
            Pad(cb, _width);
            Pad(cr, _width);
            Pad(black, _width);
        }

        /// <summary>
        /// <see cref="ConvertRows"/> for 12-bit output: rows go through 16-bit pixels (gray, RGB or CMYK), are narrowed to 12 bits and
        /// converted as the 8-bit path converts them, in 12-bit arithmetic.
        /// </summary>
        private void ConvertRows12(int first, int count, Workspace workspace)
        {
            Plane[] planes = workspace.Planes;
            bool subsampled = _space is Space.YCbCr or Space.Ycck && (_maxH > 1 || _maxV > 1);
            for (int r = 0; r < count; r++)
            {
                int y = Math.Min(first + r, _height - 1);
                Span<ushort> luma = planes[0].Wide.AsSpan(r * planes[0].Stride, _paddedWidth);
                Span<ushort> cb = default, cr = default;
                if (_space is Space.YCbCr or Space.Ycck)
                {
                    cb = subsampled ? workspace.WideCb.AsSpan(r * _paddedWidth, _paddedWidth) : planes[1].Wide.AsSpan(r * planes[1].Stride, _paddedWidth);
                    cr = subsampled ? workspace.WideCr.AsSpan(r * _paddedWidth, _paddedWidth) : planes[2].Wide.AsSpan(r * planes[2].Stride, _paddedWidth);
                }

                switch (_space)
                {
                    case Space.Gray when _background is null && TPixel.Layout.ChannelOrder is PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha:
                        PixelConvert.Convert(_rowAt(y), MemoryMarshal.Cast<ushort, Gray16>(luma[.._width]));
                        JpegEncodeKernels.To12(luma[.._width]);
                        break;
                    case Space.Gray or Space.YCbCr:
                        Span<ushort> rgb = MemoryMarshal.Cast<Rgb16, ushort>(Rgb16Row(y, workspace));
                        JpegEncodeKernels.To12(rgb);
                        JpegEncodeKernels.YCbCr12(rgb, luma[.._width], _gray ? default : cb[.._width], _gray ? default : cr[.._width]);
                        break;
                    default:
                        Span<ushort> ink = workspace.Wide4.AsSpan(0, _width * 4);
                        if (_background is null)
                        {
                            PixelConvert.Convert(_rowAt(y), MemoryMarshal.Cast<ushort, Cmyk16>(ink));
                        }
                        else
                        {
                            PixelConvert.Convert<Rgb16, Cmyk16>(Rgb16Row(y, workspace), MemoryMarshal.Cast<ushort, Cmyk16>(ink));
                        }

                        JpegEncodeKernels.To12(ink);
                        InkRow12(ink, r, planes, luma, cb, cr, workspace);
                        break;
                }

                Pad(luma, _width);
                if (!cb.IsEmpty)
                {
                    Pad(cb, _width);
                    Pad(cr, _width);
                }
            }

            if (subsampled)
            {
                Downsample12(workspace.WideCb, first, count, planes[1]);
                Downsample12(workspace.WideCr, first, count, planes[2]);
            }
        }

        /// <summary>Writes 12-bit inks to the planes, as <see cref="InkRow"/> does at 8 bits; luma, Cb and Cr are YCCK's.</summary>
        private void InkRow12(ReadOnlySpan<ushort> ink, int r, Plane[] planes, Span<ushort> luma, Span<ushort> cb, Span<ushort> cr, Workspace workspace)
        {
            const int Max = 4095;
            if (_space == Space.Cmyk)
            {
                for (int i = 0; i < 4; i++)
                {
                    Span<ushort> row = i == 0 ? luma : planes[i].Wide.AsSpan(r * planes[i].Stride, _paddedWidth);
                    for (int x = 0; x < _width; x++)
                    {
                        row[x] = (ushort)(Max - ink[(4 * x) + i]);
                    }

                    if (i > 0)
                    {
                        Pad(row, _width);
                    }
                }

                return;
            }

            Span<ushort> rgb = workspace.Wide3.AsSpan(0, _width * 3);
            Span<ushort> black = planes[3].Wide.AsSpan(r * planes[3].Stride, _paddedWidth);
            for (int x = 0; x < _width; x++)
            {
                rgb[3 * x] = ink[4 * x];
                rgb[(3 * x) + 1] = ink[(4 * x) + 1];
                rgb[(3 * x) + 2] = ink[(4 * x) + 2];
                black[x] = (ushort)(Max - ink[(4 * x) + 3]);
            }

            JpegEncodeKernels.YCbCr12(rgb, luma[.._width], cb[.._width], cr[.._width]);
            Pad(black, _width);
        }

        /// <summary>
        /// Returns row <paramref name="y"/> as 16-bit RGB in the workspace, composited onto <see cref="JpegWriterOptions.Background"/>
        /// when there is one.
        /// </summary>
        private Span<Rgb16> Rgb16Row(int y, Workspace workspace)
        {
            Span<Rgb16> rgb = MemoryMarshal.Cast<ushort, Rgb16>(workspace.Wide3.AsSpan(0, _width * 3));
            if (_background is not Rgba8 background)
            {
                PixelConvert.Convert(_rowAt(y), rgb);
                return rgb;
            }

            Span<Rgba16> rgba = MemoryMarshal.Cast<ushort, Rgba16>(workspace.Wide4.AsSpan(0, _width * 4));
            PixelConvert.Convert(_rowAt(y), rgba);
            int br = background.R * 257, bg = background.G * 257, bb = background.B * 257;
            for (int x = 0; x < _width; x++)
            {
                Rgba16 p = rgba[x];
                long a = p.A, rest = 65535 - p.A;
                rgb[x] = new Rgb16(
                    (ushort)(((p.R * a) + (br * rest) + 32767) / 65535),
                    (ushort)(((p.G * a) + (bg * rest) + 32767) / 65535),
                    (ushort)(((p.B * a) + (bb * rest) + 32767) / 65535));
            }

            return rgb;
        }

        /// <summary><see cref="Downsample"/> for 12-bit samples.</summary>
        private void Downsample12(ushort[] full, int first, int rows, Plane plane)
        {
            int factorY = _maxV;
            int width = _paddedWidth / _maxH;
            int last = ((_height + factorY - 1) / factorY) - 1 - (first / factorY);
            for (int r = 0; r < rows / factorY; r++)
            {
                Span<ushort> output = plane.Wide.AsSpan(r * plane.Stride, width);
                if (r > last)
                {
                    plane.Wide.AsSpan(last * plane.Stride, width).CopyTo(output);
                    continue;
                }

                ReadOnlySpan<ushort> row0 = full.AsSpan(r * factorY * _paddedWidth, _paddedWidth);
                ReadOnlySpan<ushort> row1 = factorY == 2 ? full.AsSpan(((r * 2) + 1) * _paddedWidth, _paddedWidth) : row0;
                JpegEncodeKernels.Downsample12(row0, row1, factorY == 2, output);
            }
        }

        /// <summary>Repeats the last sample of the image across the padding to the MCU edge.</summary>
        private static void Pad<T>(Span<T> row, int width)
        {
            row[width..].Fill(row[width - 1]);
        }

        /// <summary>
        /// Copies the image rows <paramref name="first"/> to <paramref name="first"/> + <paramref name="count"/> of each plane, and
        /// the chroma rows they cover, into the component planes, repeating the last sample of each row and the last row of each
        /// plane to fill whole MCUs, as libjpeg pads raw data.
        /// </summary>
        private void CopyPlanes(YuvRaster<byte> source, int first, int count, Workspace workspace)
        {
            Plane[] planes = workspace.Planes;
            for (int i = 0; i < planes.Length; i++)
            {
                YuvPlane<byte> plane = i == 0 ? source.Y : i == 1 ? source.U! : source.V!;
                int factorY = i == 0 ? 1 : _maxV, width = i == 0 ? _paddedWidth : _paddedWidth / _maxH;
                for (int r = 0; r < count / factorY; r++)
                {
                    Span<byte> output = planes[i].Samples.AsSpan(r * planes[i].Stride, width);
                    ReadOnlySpan<byte> row = plane.Row(Math.Min((first / factorY) + r, plane.Height - 1));
                    row.CopyTo(output);
                    output[row.Length..].Fill(row[^1]);
                }
            }
        }

        /// <summary>Returns row <paramref name="y"/> as packed RGB bytes: the raster's own row when it is Rgb8, else a converted copy.</summary>
        private ReadOnlySpan<byte> RgbRow(int y, Workspace workspace)
        {
            byte[] converted = workspace.Rgb;
            ReadOnlySpan<TPixel> source = _rowAt(y);
            if (_background is Rgba8 background)
            {
                Span<Rgba8> rgba = MemoryMarshal.Cast<byte, Rgba8>(workspace.Rgba.AsSpan(0, _width * 4));
                PixelConvert.Convert(source, rgba);
                Operations.Compose.FlattenKernels.Flatten8(rgba, background);
                Span<Rgb8> composited = MemoryMarshal.Cast<byte, Rgb8>(converted.AsSpan(0, _width * 3));
                PixelConvert.Convert<Rgba8, Rgb8>(rgba, composited);
                return converted.AsSpan(0, _width * 3);
            }

            if (typeof(TPixel) == typeof(Rgb8))
            {
                return MemoryMarshal.AsBytes(source);
            }

            PixelConvert.Convert(source, MemoryMarshal.Cast<byte, Rgb8>(converted.AsSpan(0, _width * 3)));
            return converted.AsSpan(0, _width * 3);
        }

        /// <summary>
        /// Averages full-size chroma rows down with libjpeg's alternating rounding bias. Below the image, as libjpeg does, the last
        /// averaged row repeats, rather than an average of repeated image rows.
        /// </summary>
        private void Downsample(byte[] full, int first, int rows, Plane plane)
        {
            int factorY = _maxV;
            int width = _paddedWidth / _maxH;
            int last = ((_height + factorY - 1) / factorY) - 1 - (first / factorY);
            for (int r = 0; r < rows / factorY; r++)
            {
                Span<byte> output = plane.Samples.AsSpan(r * plane.Stride, width);
                if (r > last)
                {
                    plane.Samples.AsSpan(last * plane.Stride, width).CopyTo(output);
                    continue;
                }

                ReadOnlySpan<byte> row0 = full.AsSpan(r * factorY * _paddedWidth, _paddedWidth);
                ReadOnlySpan<byte> row1 = factorY == 2 ? full.AsSpan(((r * 2) + 1) * _paddedWidth, _paddedWidth) : row0;
                JpegEncodeKernels.Downsample(row0, row1, factorY == 2, output);
            }
        }
    }

    /// <summary>One thread's planes and row buffers for converting MCU rows; the 16-bit ones only for 12-bit output.</summary>
    private sealed class Workspace : IDisposable
    {
        internal Workspace(Plane[] planes, int width, int fullChroma, bool wide, bool counts)
        {
            Planes = planes;
            if (counts)
            {
                AcCounts = ArrayPool<long>.Shared.Rent(2 * 256);
                Array.Clear(AcCounts);
            }

            Rgb = ArrayPool<byte>.Shared.Rent(width * 3);
            Rgba = ArrayPool<byte>.Shared.Rent(width * 4);
            FullCb = ArrayPool<byte>.Shared.Rent(fullChroma);
            FullCr = ArrayPool<byte>.Shared.Rent(fullChroma);
            if (wide)
            {
                Wide3 = ArrayPool<ushort>.Shared.Rent(width * 3);
                Wide4 = ArrayPool<ushort>.Shared.Rent(width * 4);
                WideCb = ArrayPool<ushort>.Shared.Rent(fullChroma);
                WideCr = ArrayPool<ushort>.Shared.Rent(fullChroma);
            }
        }

        internal Plane[] Planes { get; }

        internal byte[] Rgb { get; private set; }

        internal byte[] Rgba { get; private set; }

        internal byte[] FullCb { get; private set; }

        internal byte[] FullCr { get; private set; }

        internal ushort[] Wide3 { get; private set; } = [];

        internal ushort[] Wide4 { get; private set; } = [];

        internal ushort[] WideCb { get; private set; } = [];

        internal ushort[] WideCr { get; private set; } = [];

        /// <summary>Gets the AC symbol counts of the blocks transformed with this workspace, 256 per table; empty when not counted.</summary>
        internal long[] AcCounts { get; private set; } = [];

        public void Dispose()
        {
            foreach (Plane plane in Planes)
            {
                plane.Dispose();
            }

            ArrayPool<byte>.Shared.Return(Rgb);
            ArrayPool<byte>.Shared.Return(Rgba);
            ArrayPool<byte>.Shared.Return(FullCb);
            ArrayPool<byte>.Shared.Return(FullCr);
            (Rgb, Rgba, FullCb, FullCr) = ([], [], [], []);
            if (AcCounts.Length > 0)
            {
                ArrayPool<long>.Shared.Return(AcCounts);
                AcCounts = [];
            }

            foreach (ushort[] buffer in (ushort[][])[Wide3, Wide4, WideCb, WideCr])
            {
                if (buffer.Length > 0)
                {
                    ArrayPool<ushort>.Shared.Return(buffer);
                }
            }

            (Wide3, Wide4, WideCb, WideCr) = ([], [], [], []);
        }
    }

    /// <summary>
    /// One component: its sampling, table, samples for one MCU row (bytes, or 16-bit for 12-bit output), and how many of its
    /// blocks are inside the image.
    /// </summary>
    private sealed class Plane : IDisposable
    {
        internal Plane(int h, int v, int table, int stride, int rows, int width, int height, int maxH, int maxV, bool wide)
        {
            H = h;
            V = v;
            Table = table;
            Stride = stride;
            if (wide)
            {
                Wide = ArrayPool<ushort>.Shared.Rent(stride * rows);
            }
            else
            {
                Samples = ArrayPool<byte>.Shared.Rent(stride * rows);
            }

            // libjpeg's component size: the image scaled by the sampling ratio, rounded up, in whole blocks.
            BlocksWide = (int)(((((long)width * h) + maxH - 1) / maxH) + 7) / 8;
            BlocksHigh = (int)(((((long)height * v) + maxV - 1) / maxV) + 7) / 8;
        }

        internal int H { get; }

        internal int V { get; }

        internal int Table { get; }

        internal int Stride { get; }

        internal byte[] Samples { get; private set; } = [];

        internal ushort[] Wide { get; private set; } = [];

        internal int BlocksWide { get; }

        internal int BlocksHigh { get; }

        internal int BlocksPerMcu => H * V;

        public void Dispose()
        {
            if (Samples.Length > 0)
            {
                ArrayPool<byte>.Shared.Return(Samples);
            }

            if (Wide.Length > 0)
            {
                ArrayPool<ushort>.Shared.Return(Wide);
            }

            (Samples, Wide) = ([], []);
        }
    }
}
