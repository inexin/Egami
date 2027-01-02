using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Colors;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Jxl;

/// <summary>
/// Writes lossless JPEG XL (Phase 2.9.3): the raster's samples as they are (8 or 16 bit, half or single float; gray or RGB;
/// alpha when it is not opaque everywhere), coded by <see cref="JxlLosslessEncoder"/> at the effort the options ask for;
/// narrow-range gray is written as RGB. The
/// color space is an enumerated encoding when it is sRGB, linear sRGB, PQ or HLG, else the ICC profile; EXIF and XMP go in
/// boxes of the container, which a file without them does without, and the EXIF orientation also into the codestream header.
/// Every pixel is needed before the first byte, so rows are gathered and encoded at <see cref="RowEncoder{TPixel}.Complete"/>.
/// </summary>
internal sealed partial class JxlWriter : IFormatWriter, IRowFormatWriter
{
    internal static readonly JxlWriter Instance = new();

    public void Write<TPixel>(Raster<TPixel> raster, Stream output, WriterOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Streaming.RowEncoding.Save(this, raster, output, options);
    }

    public RowEncoder<TPixel> Start<TPixel>(Stream output, EncodeStart<TPixel> start)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        JxlWriterOptions jxl = start.Options as JxlWriterOptions ?? JxlWriterOptions.Default;
        if (jxl.GainMap is GainMapOptions gainMapOptions)
        {
            start = WithGainMap(start, jxl, gainMapOptions);
        }

        if (!jxl.FirstFrameOnly && start.Whole is { FrameCount: > 1 })
        {
            if (jxl.ExtraChannels is { Count: > 0 })
            {
                throw new NotSupportedException("JPEG XL: JxlWriterOptions.ExtraChannels are written with a still image, not an animation. Set FirstFrameOnly to write the first frame with them.");
            }

            // An animation: each frame is coded whole, so only Save writes one.
            bool lossless = jxl.WritesLossless(start.Metadata);
            if (!lossless && jxl.LossyMode != JxlLossyMode.Perceptual)
            {
                throw new NotSupportedException($"JPEG XL: JxlLossyMode.{jxl.LossyMode} writes still images only. Write the animation with JxlLossyMode.Perceptual, or set FirstFrameOnly.");
            }

            SaveKeeps animationKeeps = SaveKeeps.Alpha | SaveKeeps.Wide | SaveKeeps.FloatingPoint | SaveKeeps.Exif | SaveKeeps.Xmp | SaveKeeps.Icc | SaveKeeps.GainMap | SaveKeeps.Frames;
            SaveLosses.Report(start, "JPEG XL", animationKeeps | (!lossless && HasInks<TPixel>(start.Metadata.GetColorProfile()) ? SaveKeeps.Cmyk : SaveKeeps.None));
            return new AnimationEncoder<TPixel>(output, start, jxl, lossless);
        }

        SaveKeeps frames = jxl.FirstFrameOnly ? SaveKeeps.Frames : SaveKeeps.None;
        List<JxlExtraPlane> extras = ExtraPlanes(jxl, start.Width, start.Height);
        if (!jxl.WritesLossless(start.Metadata) && jxl.LossyMode != JxlLossyMode.Perceptual)
        {
            // Without XYB the image is coded whole, from rows gathered first.
            if (jxl.LossyMode == JxlLossyMode.Rgb && jxl.Progressive)
            {
                throw new NotSupportedException("JPEG XL: JxlLossyMode.Rgb files are not written progressive. Use JxlLossyMode.Modular, whose files always are, or JxlLossyMode.Perceptual.");
            }

            bool modular = jxl.LossyMode == JxlLossyMode.Modular;
            if (modular && TPixel.Layout.ChannelType is PixelChannelType.Float16 or PixelChannelType.Float32)
            {
                throw new NotSupportedException("JPEG XL: JxlLossyMode.Modular codes integer samples; write a floating-point raster with JxlLossyMode.Rgb or Perceptual, or convert it to 16 bits first.");
            }

            start.Refuse("JPEG XL", $"Lossy encoding with JxlLossyMode.{jxl.LossyMode}", "Save from a whole raster.");
            bool cmykInk = WritesInks<TPixel>(start.Metadata, jxl);
            bool coded = modular ? cmykInk : HasInks<TPixel>(start.Metadata.GetColorProfile());
            SaveKeeps kept = SaveKeeps.Alpha | SaveKeeps.Wide | SaveKeeps.FloatingPoint | SaveKeeps.Exif | SaveKeeps.Xmp | SaveKeeps.Icc | SaveKeeps.GainMap | frames;
            SaveLosses.Report(start, "JPEG XL", kept | (coded ? SaveKeeps.Cmyk : SaveKeeps.None));
            SaveReporter.Current?.Claim();
            return modular ? new Encoder<TPixel>(output, start, jxl, extras, cmykInk, jxl.EffectiveDistance) : new LossyEncoder<TPixel>(output, start, jxl, extras);
        }

        if (!jxl.WritesLossless(start.Metadata))
        {
            // Large images go in chunks as libjxl's streaming mode codes them, so they can also come as rows.
            // XYB cannot hold inks: a CMYK raster is coded from its own samples, and so whole.
            bool inks = HasInks<TPixel>(start.Metadata.GetColorProfile());
            JxlLossySettings settings = LossySettings(jxl, start.Context.MaxParallelism, inks);
            // Large images only: a smaller one drops opaque alpha once its rows are gathered.
            bool alpha = TPixel.Layout.HasAlpha;
            bool chunked = extras.Count == 0 && JxlChunkedFrame.Applies(start.Width, start.Height, settings, alpha && jxl.AlphaDistance > 0);
            if (chunked && alpha && !jxl.KeepOpaqueAlpha && start.Whole is Raster<TPixel> whole && IsOpaque(whole))
            {
                alpha = false;
                chunked = JxlChunkedFrame.Applies(start.Width, start.Height, settings, false);
            }
            if (!chunked)
            {
                start.Refuse("JPEG XL", extras.Count > 0 ? "Writing extra channels" : "Lossy encoding of an image this small, at this distance, or with these options", "Save from a whole raster.");
            }

            SaveLosses.Report(start, "JPEG XL", SaveKeeps.Alpha | SaveKeeps.Wide | SaveKeeps.FloatingPoint | (inks ? SaveKeeps.Cmyk : SaveKeeps.None) | SaveKeeps.Exif | SaveKeeps.Xmp | SaveKeeps.Icc | SaveKeeps.GainMap | frames);
            if (!chunked || inks)
            {
                // The rows are only gathered; the encode at the end counts its own stages.
                SaveReporter.Current?.Claim();
            }

            return chunked && !inks ? new ChunkedLossyEncoder<TPixel>(output, start, jxl, settings, alpha) : new LossyEncoder<TPixel>(output, start, jxl, extras);
        }

        start.Refuse("JPEG XL", "Lossless encoding", "Save from a whole raster.");
        bool cmyk = WritesInks<TPixel>(start.Metadata, jxl);
        SaveKeeps keeps = SaveKeeps.Alpha | SaveKeeps.Wide | SaveKeeps.FloatingPoint | SaveKeeps.Exif | SaveKeeps.Xmp | SaveKeeps.Icc | SaveKeeps.GainMap | frames;
        SaveLosses.Report(start, "JPEG XL", keeps | (cmyk ? SaveKeeps.Cmyk : SaveKeeps.None));
        SaveReporter.Current?.Claim();
        return new Encoder<TPixel>(output, start, jxl, extras, cmyk);
    }

    /// <summary>
    /// Gives the encode the gain map <see cref="JxlWriterOptions.GainMap"/> asks for: the raster stays the base image, and
    /// <see cref="GainMap.CreateForHdrBase"/> makes the map that turns it into its BT.2390 SDR rendition, in place of any map the
    /// metadata carries (as the JPEG writer replaces it). <see cref="WriterOptions.StripMetadata"/> leaves the map out.
    /// </summary>
    private static EncodeStart<TPixel> WithGainMap<TPixel>(EncodeStart<TPixel> start, JxlWriterOptions jxl, GainMapOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> hdr = start.Whole ?? throw new NotSupportedException("JxlWriterOptions.GainMap needs the whole raster to make the gain map; save the raster rather than streaming its rows.");
        if (!jxl.FirstFrameOnly && hdr.FrameCount > 1)
        {
            throw new NotSupportedException("JxlWriterOptions.GainMap makes the gain map of a still image; set FirstFrameOnly to write the first frame with one.");
        }

        RasterMetadata metadata = start.Metadata.Copy();
        metadata.GainMap = jxl.StripMetadata ? null : GainMap.CreateForHdrBase(hdr, options);
        return new EncodeStart<TPixel>(start.Width, start.Height, metadata, start.Options, start.Context, hdr, start.Seekable);
    }

    /// <summary>
    /// Gets the extra channels of <see cref="JxlWriterOptions.ExtraChannels"/> as the encoders take them: integers of their bits
    /// (float samples as their bit patterns), each checked against the image size its subsampling gives.
    /// </summary>
    internal static List<JxlExtraPlane> ExtraPlanes(JxlWriterOptions options, int width, int height)
    {
        List<JxlExtraPlane> planes = [];
        IReadOnlyList<JxlExtraChannelImage> given = options.ExtraChannels ?? [];
        for (int i = 0; i < given.Count; i++)
        {
            JxlExtraChannelImage image = given[i] ?? throw new ArgumentException($"Extra channel {i} is null.", nameof(options));
            JxlExtraChannel c = image.Channel;
            int s = c.Subsampling;
            int w = (int)((width + (1L << s) - 1) >> s), h = (int)((height + (1L << s) - 1) >> s);
            Raster<GrayF32> samples = image.Samples;
            if (samples.Width != w || samples.Height != h)
            {
                throw new ArgumentException($"Extra channel {i} is {samples.Width} × {samples.Height}; with a subsampling of {s} on a {width} × {height} image it must be {w} × {h}.", nameof(options));
            }

            int[] data = new int[w * h];
            int bits = c.BitsPerSample;
            float max = (float)((1L << bits) - 1);
            for (int y = 0; y < h; y++)
            {
                ReadOnlySpan<GrayF32> row = samples.Row(y);
                for (int x = 0; x < w; x++)
                {
                    float v = row[x].L;
                    data[(y * w) + x] = c.ExponentBits == 0 ? (int)MathF.Round(Math.Clamp(v, 0, 1) * max)
                        : bits == 32 ? BitConverter.SingleToInt32Bits(v) : BitConverter.HalfToUInt16Bits((Half)v);
                }
            }

            JxlExtraChannelInfo info = new()
            {
                Type = (JxlExtraChannelType)c.Kind,
                BitDepth = new JxlBitDepth(bits, c.ExponentBits),
                DimShift = s,
                Name = c.Name,
                AlphaAssociated = c.AlphaPremultiplied,
                SpotColor = c.SpotColor is null ? null : [.. c.SpotColor],
                CfaChannel = 1,
            };
            planes.Add(new JxlExtraPlane(info, data, w, h));
        }

        return planes;
    }

    /// <summary>Gets the raster's samples as the encoder takes them, in the raster's own precision.</summary>
    internal static JxlEncodeInput ToInput(Raster raster, int effort)
    {
        Planes planes = new(raster.Layout, raster.Width, raster.Height);
        switch (planes.Kind)
        {
            case PixelChannelType.Unorm8:
                {
                    using Raster<Rgba8> r = raster.As<Rgba8>();
                    for (int y = 0; y < raster.Height; y++)
                    {
                        planes.Add8(r.Row(y), y);
                    }

                    break;
                }

            case PixelChannelType.Float32:
                {
                    using Raster<RgbaF32> r = raster.As<RgbaF32>();
                    for (int y = 0; y < raster.Height; y++)
                    {
                        planes.AddF32(r.Row(y), y);
                    }

                    break;
                }

            case PixelChannelType.Float16:
                {
                    using Raster<RgbaF16> r = raster.As<RgbaF16>();
                    for (int y = 0; y < raster.Height; y++)
                    {
                        planes.AddF16(r.Row(y), y);
                    }

                    break;
                }

            default:
                {
                    using Raster<Rgba16> r = raster.As<Rgba16>();
                    for (int y = 0; y < raster.Height; y++)
                    {
                        planes.Add16(r.Row(y), y);
                    }

                    break;
                }
        }

        return planes.ToInput(effort);
    }

    /// <summary>
    /// Gets the color encoding to write: enumerated when the space is one JPEG XL names, else the ICC profile; a lossy file
    /// (<paramref name="lossy"/>) also names Display P3 and Rec. 2020 by enum, as libjxl does from their ICC.
    /// </summary>
    internal static (JxlColorEncoding Encoding, byte[]? Icc) ColorOf(RasterMetadata metadata, WriterOptions options, bool gray, bool lossy = false, bool black = false)
    {
        // A CMYK profile describes inks: pixels written as RGB, without a black channel, are sRGB.
        if (!black && metadata.GetColorProfile().Model == ColorModel.Cmyk)
        {
            return (new JxlColorEncoding(), null);
        }

        // Narrow-range gray is coded full range (ExpandsGray), so the space named is full range, whichever tag said narrow.
        ColorProfile own = metadata.GetColorProfile();
        if (ExpandsGray(gray, own) && (metadata.CodePoints is not null || !options.StripMetadata) && own.Transfer is TransferFunction shape)
        {
            return EncodingOf(ColorProfile.CreateGray(shape, own.White), gray: true);
        }

        // A curve is saved in an ICC profile, so a picture with one names its colors by that profile.
        if (!gray && !options.StripMetadata && metadata.Hdr?.AdaptiveToneMap is not null && options.ProfileToWrite(metadata) is var curved && IccToneMap.CanHold(curved.Span))
        {
            return (new JxlColorEncoding(), curved.ToArray());
        }

        // Code points come before every other color tag, as in RasterMetadata.GetColorProfile.
        if (metadata.CodePoints is ColorCodePoints codes && ColorProfile.FromCodePoints(codes) is ColorProfile coded)
        {
            // The enumerated encodings are full range, so narrow-range color samples are named by a profile with a cicp tag.
            return coded.IsNarrowRange && !gray ? (new JxlColorEncoding(), coded.ToIcc()) : EncodingOf(coded, gray);
        }

        if (metadata.ColorSpace == ColorSpaceHint.Linear)
        {
            return metadata.IccProfile.IsEmpty ? EncodingOf(metadata.GetColorProfile(), gray) : (new JxlColorEncoding { TransferFunction = 8 }, null);
        }

        ReadOnlyMemory<byte> icc = options.ProfileToWrite(metadata, gray);
        // A black channel says nothing without its CMYK profile, so that stays when metadata is stripped.
        if (!icc.IsEmpty && (!options.StripMetadata || black))
        {
            ColorProfile? profile = null;
            try
            {
                profile = ColorProfile.FromIcc(icc.Span);
            }
            catch (CorruptDataException)
            {
            }

            if (profile is not null && !gray && profile.IsEquivalentTo(ColorProfile.Srgb))
            {
                return (new JxlColorEncoding(), null);
            }

            if (profile is not null && !gray && profile.IsEquivalentTo(ColorProfile.LinearSrgb))
            {
                return (new JxlColorEncoding { TransferFunction = 8 }, null);
            }

            if (lossy && profile is not null && !gray && profile.IsEquivalentTo(ColorProfile.DisplayP3))
            {
                return (new JxlColorEncoding { Primaries = 11 }, null);
            }

            if (lossy && profile is not null && !gray && profile.IsEquivalentTo(ColorProfile.Rec2020))
            {
                return (new JxlColorEncoding { Primaries = 9, TransferFunction = 1 }, null);
            }

            return (new JxlColorEncoding(), icc.ToArray());
        }

        // Without an ICC profile the primaries and gamma say what the colors are; a stripped profile leaves sRGB, except for PQ and
        // HLG, whose samples would mean something else by far under it.
        return metadata.IccProfile.IsEmpty || own.IsHdr ? EncodingOf(own, gray) : (new JxlColorEncoding(), null);
    }

    /// <summary>
    /// Gets whether lossy coding expands pixels under <paramref name="profile"/> to full range: gray in a narrow-range space,
    /// as the gray spaces a JPEG XL file names are full range.
    /// </summary>
    internal static bool ExpandsGray(bool gray, ColorProfile profile) => gray && profile.IsNarrowRange;

    /// <summary>
    /// Gets <paramref name="profile"/> as an enumerated color encoding (a gray file takes its white point and curve), or as an
    /// ICC profile when its curve or colorants have no JPEG XL form.
    /// </summary>
    private static (JxlColorEncoding Encoding, byte[]? Icc) EncodingOf(ColorProfile profile, bool gray)
    {
        if (profile.Transfer is not TransferFunction transfer || (!gray && profile.Primaries is null))
        {
            return (new JxlColorEncoding(), IccOf(profile, gray));
        }

        uint curve = 0, gamma = 0;
        switch (transfer.Shape)
        {
            case TransferFunction.Kind.Srgb:
                curve = 13;
                break;
            case TransferFunction.Kind.Linear:
                curve = 8;
                break;
            case TransferFunction.Kind.Rec709:
                curve = 1;
                break;
            case TransferFunction.Kind.Pq:
                curve = 16;
                break;
            case TransferFunction.Kind.Hlg:
                curve = 18;
                break;
            case TransferFunction.Kind.Gamma when transfer.ParametricValues!.Value.G is >= 1 and <= 8192:
                // Stored as 1/γ in ten millionths.
                gamma = (uint)Math.Round(1e7 / transfer.ParametricValues!.Value.G);
                break;
            default:
                return (new JxlColorEncoding(), IccOf(profile, gray));
        }

        Chromaticity white = profile.White;
        uint whitePoint = Near(white, Chromaticity.D65) ? 1u : Near(white, new Chromaticity(1.0 / 3, 1.0 / 3)) ? 10u : Near(white, new Chromaticity(0.314, 0.351)) ? 11u : 2u;
        JxlColorEncoding encoding = new() { WhitePoint = whitePoint, WhiteXy = whitePoint == 2 ? (white.X, white.Y) : null, TransferFunction = curve, Gamma = gamma };
        if (!gray)
        {
            ColorPrimaries p = profile.Primaries!;
            uint primaries = p.IsCloseTo(ColorPrimaries.Rec709 with { White = p.White }) ? 1u
                : p.IsCloseTo(ColorPrimaries.DisplayP3 with { White = p.White }) ? 11u
                : p.IsCloseTo(ColorPrimaries.Rec2020 with { White = p.White }) ? 9u
                : 2u;
            Chromaticity[] corners = [p.Red, p.Green, p.Blue];
            if (primaries == 2 && corners.Any(c => Math.Abs(c.X) > 2 || Math.Abs(c.Y) > 2))
            {
                return (new JxlColorEncoding(), profile.ToIcc());
            }

            encoding = encoding with { Primaries = primaries, PrimariesXy = primaries == 2 ? [.. corners.Select(c => (c.X, c.Y))] : null };
        }

        return (encoding, null);

        static bool Near(Chromaticity a, Chromaticity b) => Math.Abs(a.X - b.X) < 1e-4 && Math.Abs(a.Y - b.Y) < 1e-4;

        // A gray file's ICC profile is a gray one.
        static byte[] IccOf(ColorProfile profile, bool gray)
            => (gray && profile.Model != ColorModel.Gray ? ColorProfile.CreateGray(profile.Transfer!, profile.White) : profile).ToIcc();
    }

    /// <summary>
    /// Wraps the codestream in the container (ISO/IEC 18181-2) with jbrd, Exif and xml boxes, or returns it bare when there are
    /// none. Exif and XMP go in brob boxes, Brotli compressed, as cjxl writes them.
    /// </summary>
    internal static void WriteFile(Stream output, byte[] codestream, byte[]? exif, byte[]? xmp, byte[]? jbrd = null, byte[]? gainMap = null, byte[]? packedMetadata = null)
    {
        if (exif is null && xmp is null && jbrd is null && gainMap is null)
        {
            output.Write(codestream);
            return;
        }

        Box(output, "JXL ", [0x0D, 0x0A, 0x87, 0x0A]);
        Box(output, "ftyp", [.. "jxl "u8, 0, 0, 0, 0, .. "jxl "u8]);
        if (jbrd is not null)
        {
            Box(output, "jbrd", jbrd);
        }

        if (gainMap is not null)
        {
            Box(output, "jhgm", gainMap);
        }

        if (packedMetadata is not null)
        {
            output.Write(packedMetadata);
        }
        else
        {
            WriteMetadata(output, exif, xmp);
        }

        Box(output, "jxlc", codestream);
    }

    /// <summary>Gets the Exif and xml boxes <see cref="WriteFile"/> writes, so their Brotli compression can run beside the encode.</summary>
    internal static byte[] PackMetadata(byte[]? exif, byte[]? xmp)
    {
        using MemoryStream boxes = new();
        WriteMetadata(boxes, exif, xmp);
        return boxes.ToArray();
    }

    private static void WriteMetadata(Stream output, byte[]? exif, byte[]? xmp)
    {
        if (exif is not null)
        {
            // The box starts with the offset of the TIFF header within it: none here.
            MetadataBox(output, "Exif", [0, 0, 0, 0, .. exif]);
        }

        if (xmp is not null)
        {
            MetadataBox(output, "xml ", xmp);
        }
    }

    /// <summary>
    /// Makes the jhgm box's bundle (libjxl's JxlGainMapBundle): version 0, the ISO 21496-1 metadata, the alternate image's color
    /// encoding when JPEG XL names its space (no ICC profile), and the map as a lossless codestream, so it loads back as it was.
    /// A map from an HDR base is written as libavif writes one, by its headrooms alone: the base's above the alternate's.
    /// </summary>
    internal static byte[] GainMapBundle(GainMap map, int effort, int parallelism)
    {
        GainMapInfo info = map.Info;
        byte[] iso = Jpeg.JpegGainMapWriter.Iso(info.BaseRenditionIsHdr
            ? info with { BaseRenditionIsHdr = false, HdrCapacityMin = info.HdrCapacityMax, HdrCapacityMax = info.HdrCapacityMin }
            : info);
        byte[] alternate = AlternateColorEncoding(info.AlternateProfile);
        byte[] pixels = map.Pixels;
        int n = map.Width * map.Height;
        int[][] planes = [.. Enumerable.Range(0, map.Channels).Select(c =>
        {
            int[] plane = new int[n];
            for (int i = 0; i < n; i++)
            {
                plane[i] = pixels[(i * map.Channels) + c];
            }

            return plane;
        })];
        byte[] codestream = JxlLosslessEncoder.Encode(new JxlEncodeInput { Width = map.Width, Height = map.Height, Color = planes, Effort = effort, Parallelism = parallelism, OwnsPlanes = true });
        using MemoryStream bundle = new();
        bundle.WriteByte(0);
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(size, (ushort)iso.Length);
        bundle.Write(size[..2]);
        bundle.Write(iso);
        bundle.WriteByte((byte)alternate.Length);
        bundle.Write(alternate);
        BinaryPrimitives.WriteUInt32BigEndian(size, 0);
        bundle.Write(size);
        bundle.Write(codestream);
        return bundle.ToArray();
    }

    /// <summary>
    /// The alternate image's ColorEncoding bundle, zero padded to a byte, as libjxl writes it into the jhgm box; empty when there
    /// is no alternate profile or JPEG XL has no enum for it.
    /// </summary>
    private static byte[] AlternateColorEncoding(ColorProfile? profile)
    {
        JxlColorEncoding? encoding = profile switch
        {
            null => null,
            _ when profile.IsEquivalentTo(ColorProfile.Srgb) => new JxlColorEncoding(),
            _ when profile.IsEquivalentTo(ColorProfile.DisplayP3) => new JxlColorEncoding { Primaries = 11 },
            _ when profile.IsEquivalentTo(ColorProfile.LinearSrgb) => new JxlColorEncoding { TransferFunction = 8 },
            _ when profile.IsEquivalentTo(ColorProfile.Rec2100Pq) => new JxlColorEncoding { Primaries = 9, TransferFunction = 16 },
            _ when profile.IsEquivalentTo(ColorProfile.Rec2100Hlg) => new JxlColorEncoding { Primaries = 9, TransferFunction = 18 },
            _ => null,
        };
        if (encoding is null)
        {
            return [];
        }

        JxlBitWriter w = new();
        JxlLosslessEncoder.WriteColorEncoding(w, encoding, gray: false, icc: false);
        w.ZeroPadToByte();
        return w.ToArray();
    }

    /// <summary>Writes a metadata box as a brob box holding it Brotli compressed at quality 9 with a 4 MiB window, as cjxl does.</summary>
    private static void MetadataBox(Stream output, string type, byte[] payload)
    {
        byte[] packed = new byte[4 + BrotliEncoder.GetMaxCompressedLength(payload.Length)];
        System.Text.Encoding.Latin1.GetBytes(type, packed);
        if (!BrotliEncoder.TryCompress(payload, packed.AsSpan(4), out int written, 9, 22))
        {
            throw new InvalidOperationException("Brotli compression failed.");
        }

        Box(output, "brob", packed.AsSpan(0, 4 + written));
    }

    private static void Box(Stream output, string type, ReadOnlySpan<byte> payload)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)(payload.Length + 8));
        System.Text.Encoding.Latin1.GetBytes(type, header[4..]);
        output.Write(header);
        output.Write(payload);
    }

    /// <summary>Gathers rows into planes and encodes them at the end.</summary>
    private sealed class Encoder<TPixel>(Stream output, EncodeStart<TPixel> start, JxlWriterOptions options, List<JxlExtraPlane> extras, bool cmyk, float lossyDistance = 0) : RowEncoder<TPixel>
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private readonly Planes _planes = new(TPixel.Layout, start.Width, start.Height, lossyDistance == 0 && WritesGrayAsColor<TPixel>(start.Metadata, options));
        private readonly IntermediateRow _row = new(start.Width);
        private readonly int[]? _black = cmyk ? new int[start.Width * start.Height] : null;
        private Cmyk16[]? _inks;
        private int _rows;

        // Lossy coding without XYB expands narrow-range gray, which the file names full range; lossless keeps the samples.
        private readonly ColorTransform? _fullSignal = lossyDistance > 0 && start.Metadata.GetColorProfile() is var narrow
            && ExpandsGray(TPixel.Layout.ChannelOrder is PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha, narrow) ? ColorTransform.Create(narrow, narrow.FullRange) : null;

        private TPixel[]? _expanded;

        public override void WriteRow(ReadOnlySpan<TPixel> row)
        {
            if (_rows == start.Height)
            {
                throw new InvalidOperationException($"The image has {start.Height} rows; no more can be written.");
            }

            if (_black is not null)
            {
                // CMYK: the color channels hold 1 − C, 1 − M and 1 − Y and black 1 − K, as JPEG XL stores ink.
                _inks ??= new Cmyk16[start.Width];
                PixelConvert.Convert(row, _inks.AsSpan());
                bool eight = _planes.Kind == PixelChannelType.Unorm8;
                int at = _rows * start.Width;
                for (int x = 0; x < start.Width; x++)
                {
                    Cmyk16 p = _inks[x];
                    _planes.Color[0][at + x] = Ink(p.C, eight);
                    _planes.Color[1][at + x] = Ink(p.M, eight);
                    _planes.Color[2][at + x] = Ink(p.Y, eight);
                    _black[at + x] = Ink(p.K, eight);
                }

                _rows++;
                return;
            }

            if (_fullSignal is not null)
            {
                _expanded ??= new TPixel[start.Width];
                _fullSignal.Apply<TPixel, TPixel>(row, _expanded);
                row = _expanded;
            }

            switch (_planes.Kind)
            {
                case PixelChannelType.Unorm8:
                    PixelConvert.Convert(row, _row.Rgba8);
                    _planes.Add8(_row.Rgba8, _rows);
                    break;
                case PixelChannelType.Float32:
                    PixelConvert.Convert(row, _row.RgbaF32);
                    _planes.AddF32(_row.RgbaF32, _rows);
                    break;
                case PixelChannelType.Float16:
                    PixelConvert.Convert(row, _row.RgbaF16);
                    _planes.AddF16(_row.RgbaF16, _rows);
                    break;
                default:
                    PixelConvert.Convert(row, _row.Rgba16);
                    _planes.Add16(_row.Rgba16, _rows);
                    break;
            }

            _rows++;
        }

        /// <summary>
        /// Writes a large 8-bit image's rows in bands of 64, on all threads as many bands at a time as threads, with a step after
        /// each such run (one band a step on one thread); other images row by row. The bands also touch the planes' memory first,
        /// as <see cref="Planes"/> leaves it uninitialized.
        /// </summary>
        public override IEnumerable<int> WriteWhole(Raster<TPixel> raster)
        {
            ArgumentNullException.ThrowIfNull(raster);
            int threads = start.Context.MaxParallelism;
            // The bands take the raster's own rows, so samples to expand go row by row.
            if (_black is not null || _fullSignal is not null || _planes.Kind != PixelChannelType.Unorm8 || _rows != 0 || (long)start.Width * start.Height < 1 << 18)
            {
                foreach (int y in base.WriteWhole(raster))
                {
                    yield return y;
                }

                yield break;
            }

            ParallelOptions parallel = new() { MaxDegreeOfParallelism = threads };
            int height = start.Height;
            int step = BandRows * Math.Max(1, threads);
            for (int y0 = 0; y0 < height; y0 += step)
            {
                int y1 = Math.Min(height, y0 + step);
                if (threads <= 1)
                {
                    WriteBand(raster, y0, y1);
                }
                else
                {
                    Parallel.For(0, (y1 - y0 + BandRows - 1) / BandRows, parallel, b => WriteBand(raster, y0 + (b * BandRows), Math.Min(y1, y0 + ((b + 1) * BandRows))));
                }

                _rows = y1;
                SaveReporter.Current?.Rows(y1, height);
                yield return y1 - 1;
            }
        }

        private const int BandRows = 64;

        // Rows y0 to y1 into the planes, each row's own part of them.
        private void WriteBand(Raster<TPixel> raster, int y0, int y1)
        {
            int width = start.Width;
            if (typeof(TPixel) == typeof(Rgba8))
            {
                for (int y = y0; y < y1; y++)
                {
                    _planes.Add8(MemoryMarshal.Cast<TPixel, Rgba8>(raster.Row(y)), y);
                }

                return;
            }

            if (typeof(TPixel) == typeof(Rgb8))
            {
                for (int y = y0; y < y1; y++)
                {
                    _planes.AddRgb8(MemoryMarshal.AsBytes(raster.Row(y)), y);
                }

                return;
            }

            Rgba8[] row = ArrayPool<Rgba8>.Shared.Rent(width);
            for (int y = y0; y < y1; y++)
            {
                PixelConvert.Convert<TPixel, Rgba8>(raster.Row(y), row.AsSpan(0, width));
                _planes.Add8(row.AsSpan(0, width), y);
            }

            ArrayPool<Rgba8>.Shared.Return(row);
        }

        public override void Complete()
        {
            if (_rows != start.Height)
            {
                throw new InvalidOperationException($"The image has {start.Height} rows, but {_rows} were written.");
            }

            RasterMetadata metadata = start.Metadata;
            bool strip = options.StripMetadata;
            // The planes are this encoder's own and not used after: the encode may transform them in place.
            JxlEncodeInput input = _planes.ToInput(options.Effort, options.KeepOpaqueAlpha ? true : null) with { Parallelism = start.Context.MaxParallelism, Extras = extras, OwnsPlanes = true, LossyDistance = lossyDistance, AlphaDistance = lossyDistance > 0 ? options.AlphaDistance : 0 };
            (JxlColorEncoding color, byte[]? icc) = ColorOf(metadata, options, input.Color.Count == 1, black: _black is not null);
            int orientation = metadata.Exif?.Orientation is ImageOrientation o && (int)o is >= 1 and <= 8 ? (int)o : 1;
            input = input with { ColorEncoding = color, Icc = icc, Orientation = orientation };
            if (_black is not null)
            {
                input = input with { HasBlack = true, Black = _black, BlackBitDepth = input.BitDepth };
            }
            // The Modular frames keep the samples as they are, lossy or not, so both name the peak the same way.
            input = input with { IntensityTarget = LosslessPeak(metadata, options) };
            byte[]? exif = strip || metadata.Exif is null ? null : metadata.Exif.ToBytes().ToArray();
            byte[]? xmp = strip || metadata.Xmp.IsEmpty ? null : metadata.Xmp.ToArray();

            // The metadata's Brotli compression (milliseconds for a large XMP packet) runs beside the encode when there are threads.
            Task<byte[]>? packing = (exif is not null || xmp is not null) && start.Context.MaxParallelism > 1 ? Task.Run(() => PackMetadata(exif, xmp)) : null;
            byte[] codestream = JxlLosslessEncoder.Encode(input);
            byte[]? gainMap = strip || metadata.GainMap is null ? null : GainMapBundle(metadata.GainMap, options.Effort, start.Context.MaxParallelism);
            WriteFile(output, codestream, exif, xmp, gainMap: gainMap, packedMetadata: packing?.GetAwaiter().GetResult());
        }

        /// <summary>Gets the stored value of an ink: its absence, at 8 or 16 bits.</summary>
        private static int Ink(ushort ink, bool eight) => eight ? (65535 - ink + 128) / 257 : 65535 - ink;
    }

    /// <summary>Converts rows to linear light as they come and encodes them lossy at the end (Phase 2.9.7).</summary>
    private sealed class LossyEncoder<TPixel>(Stream output, EncodeStart<TPixel> start, JxlWriterOptions options, List<JxlExtraPlane> extras) : RowEncoder<TPixel>
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        // In XYB through linear light, or with JxlLossyMode.Rgb and for CMYK the samples as they are.
        private readonly JxlLinearRows? _rows = CodesSamples<TPixel>(options, start.Metadata) ? null : new(start.Width, start.Height, XybProfile(start.Metadata), TPixel.Layout);
        private readonly JxlOriginalRows? _original = CodesSamples<TPixel>(options, start.Metadata) ? new(start.Width, start.Height, SamplesProfile<TPixel>(start.Metadata), TPixel.Layout) : null;
        private readonly int _alphaBits = TPixel.Layout.ChannelType == PixelChannelType.Unorm8 ? 8 : 16;
        private readonly int[]? _alpha = TPixel.Layout.Alpha != AlphaKind.None ? new int[start.Width * start.Height] : null;
        private Rgba8[]? _rgba8;
        private Rgba16[]? _rgba16;
        private int _written;

        public override void WriteRow(ReadOnlySpan<TPixel> row)
        {
            if (_written == start.Height)
            {
                throw new InvalidOperationException($"The image has {start.Height} rows; no more can be written.");
            }

            if (_original is not null)
            {
                _original.Add(row, _written);
            }
            else
            {
                _rows!.Add(row, _written);
            }

            if (_alpha is not null)
            {
                // Straight alpha: premultiplied color was made straight by the color conversion.
                int at = _written * start.Width;
                if (_alphaBits == 8)
                {
                    _rgba8 ??= new Rgba8[start.Width];
                    PixelConvert.Convert(row, _rgba8.AsSpan());
                    for (int x = 0; x < start.Width; x++)
                    {
                        _alpha[at + x] = _rgba8[x].A;
                    }
                }
                else
                {
                    _rgba16 ??= new Rgba16[start.Width];
                    PixelConvert.Convert(row, _rgba16.AsSpan());
                    for (int x = 0; x < start.Width; x++)
                    {
                        _alpha[at + x] = _rgba16[x].A;
                    }
                }
            }

            _written++;
        }

        public override void Complete()
        {
            if (_written != start.Height)
            {
                throw new InvalidOperationException($"The image has {start.Height} rows, but {_written} were written.");
            }

            RasterMetadata metadata = start.Metadata;
            bool strip = options.StripMetadata;
            JxlLinearImage image = _original?.Image ?? _rows!.Image;
            float intensityTarget = _original?.IntensityTarget ?? _rows!.IntensityTarget;
            // Without XYB the decoder gives the samples in the color space the header names: the profile as it is.
            (JxlColorEncoding color, byte[]? icc) = ColorOf(metadata, options, image.IsGray, lossy: _original is null, black: image.Black is not null);
            int orientation = metadata.Exif?.Orientation is ImageOrientation o && (int)o is >= 1 and <= 8 ? (int)o : 1;
            int opaque = (1 << _alphaBits) - 1;
            int[]? alpha = _alpha is not null && (options.KeepOpaqueAlpha || !Array.TrueForAll(_alpha, v => v == opaque)) ? _alpha : null;
            JxlEncodeInput header = new()
            {
                Width = start.Width,
                Height = start.Height,
                Color = image.IsGray ? [[]] : [[], [], []],
                ColorEncoding = color,
                Icc = icc,
                Orientation = orientation,
                BitDepth = TPixel.Layout.ChannelType switch
                {
                    PixelChannelType.Unorm8 => new JxlBitDepth(8, 0),
                    PixelChannelType.Float16 => new JxlBitDepth(16, 5),
                    PixelChannelType.Float32 => new JxlBitDepth(32, 8),
                    _ => new JxlBitDepth(16, 0),
                },
                Alpha = alpha,
                AlphaBitDepth = new JxlBitDepth(_alphaBits, 0),
                HasBlack = image.Black is not null,
                IntensityTarget = intensityTarget,
                Extras = extras,
            };
            JxlLossySettings settings = LossySettings(options, start.Context.MaxParallelism, _original is not null) with { Report = SaveReporter.Current };
            byte[] codestream = JxlVarDctEncoder.Encode(image, header, settings, intensityTarget);
            _rows?.Release();
            byte[]? exif = strip || metadata.Exif is null ? null : metadata.Exif.ToBytes().ToArray();
            byte[]? xmp = strip || metadata.Xmp.IsEmpty ? null : metadata.Xmp.ToArray();
            byte[]? gainMap = strip || metadata.GainMap is null ? null : GainMapBundle(metadata.GainMap, options.Effort, start.Context.MaxParallelism);
            WriteFile(output, codestream, exif, xmp, gainMap: gainMap);
        }
    }

    /// <summary>
    /// Gets the cd/m² a Modular file's header names: for PQ and HLG what the HDR metadata says, else 10,000 and 1,000 as lossy
    /// files name; 255 otherwise.
    /// </summary>
    private static float LosslessPeak(RasterMetadata metadata, WriterOptions options)
    {
        ColorProfile profile = metadata.GetColorProfile();
        if (!profile.IsHdr || profile.Transfer is not TransferFunction transfer)
        {
            return 255;
        }

        // The field is a half float, and readers refuse 0: a level too small for one takes the default.
        return !options.StripMetadata && metadata.Hdr?.MaxContentLightLevel is double light && light > 0 && JxlBitWriter.F16Bits((float)Math.Min(light, 65504)) != 0
            ? (float)Math.Min(light, 65504)
            : transfer.Equals(TransferFunction.Pq) ? 10000 : 1000;
    }

    /// <summary>Gets the lossy encoder's settings from the options.</summary>
    private static JxlLossySettings LossySettings(JxlWriterOptions options, int parallelism, bool samples) => new()
    {
        Distance = options.EffectiveDistance,
        Effort = options.Effort,
        Parallelism = parallelism,
        PhotonNoiseIso = options.PhotonNoiseIso ?? 0,
        SimplifyInvisible = !options.KeepTransparentColors && !samples,
        AlphaDistance = options.AlphaDistance,
        Progressive = options.Progressive && !samples,
        Original = samples,
    };

    /// <summary>Gets whether the pixels are inks: CMYK pixels with a CMYK profile.</summary>
    private static bool HasInks<TPixel>(ColorProfile profile)
        where TPixel : unmanaged, IPixelType<TPixel>
        => profile.Model == ColorModel.Cmyk && (TPixel.Layout == Cmyk8.Layout || TPixel.Layout == Cmyk16.Layout);

    /// <summary>
    /// Gets whether a lossless or Modular file holds inks: with <see cref="WriterOptions.StripMetadata"/> it holds RGB.
    /// </summary>
    private static bool WritesInks<TPixel>(RasterMetadata metadata, JxlWriterOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
        => HasInks<TPixel>(metadata.GetColorProfile()) && !options.StripMetadata && !options.ProfileToWrite(metadata).IsEmpty;

    /// <summary>Gets whether lossy VarDCT codes the samples as they are rather than in XYB.</summary>
    private static bool CodesSamples<TPixel>(JxlWriterOptions options, RasterMetadata metadata)
        where TPixel : unmanaged, IPixelType<TPixel>
        => options.LossyMode != JxlLossyMode.Perceptual || HasInks<TPixel>(metadata.GetColorProfile());

    /// <summary>
    /// Gets whether a lossless file holds gray pixels as RGB: JPEG XL names a gray space full range, so narrow-range gray
    /// keeps both its samples and its range only under the narrow-range RGB profile.
    /// </summary>
    private static bool WritesGrayAsColor<TPixel>(RasterMetadata metadata, WriterOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
        => TPixel.Layout.ChannelOrder is PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha
            && metadata.GetColorProfile() is { IsNarrowRange: true, Model: ColorModel.Rgb }
            && (metadata.CodePoints is not null || !options.StripMetadata);

    /// <summary>Gets the profile samples coded as they are are read by: a CMYK one only for pixels that are its inks.</summary>
    private static ColorProfile SamplesProfile<TPixel>(RasterMetadata metadata)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        ColorProfile profile = metadata.GetColorProfile();
        return HasInks<TPixel>(profile) ? profile : XybProfile(metadata);
    }

    /// <summary>Gets the profile XYB coding reads pixels by: RGB or gray pixels under a CMYK profile are sRGB.</summary>
    private static ColorProfile XybProfile(RasterMetadata metadata)
        => metadata.GetColorProfile() is { Model: not ColorModel.Cmyk } profile ? profile : ColorProfile.Srgb;

    /// <summary>
    /// Encodes a large image lossy in chunks (Phase 2.9.7 task 14): rows are kept only until the LF groups they touch, with a
    /// block of border, are coded, so memory stays within a band of 2,064 rows however tall the image is.
    /// </summary>
    private sealed class ChunkedLossyEncoder<TPixel> : RowEncoder<TPixel>
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        private const int Chunk = 2048;
        private const int Border = 8;
        private readonly Stream _output;
        private readonly EncodeStart<TPixel> _start;
        private readonly JxlWriterOptions _options;
        private readonly ColorProfile _profile;
        private readonly JxlChunkedFrame _frame;
        private readonly int _alphaBits = TPixel.Layout.ChannelType == PixelChannelType.Unorm8 ? 8 : 16;
        private readonly List<TPixel[]> _rows = [];
        private readonly ParallelOptions _parallel;
        private int _first;
        private int _written;
        private int _chunkRow;

        private readonly bool _hasAlpha;

        internal ChunkedLossyEncoder(Stream output, EncodeStart<TPixel> start, JxlWriterOptions options, JxlLossySettings settings, bool alpha)
        {
            (_output, _start, _options, _hasAlpha) = (output, start, options, alpha);
            _parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, start.Context.MaxParallelism) };
            _profile = XybProfile(start.Metadata);
            JxlLinearRows probe = new(1, 1, _profile, TPixel.Layout);
            RasterMetadata metadata = start.Metadata;
            (JxlColorEncoding color, byte[]? icc) = ColorOf(metadata, options, probe.Image.IsGray, lossy: true);
            int orientation = metadata.Exif?.Orientation is ImageOrientation o && (int)o is >= 1 and <= 8 ? (int)o : 1;
            JxlEncodeInput header = new()
            {
                Width = start.Width,
                Height = start.Height,
                Color = probe.Image.IsGray ? [[]] : [[], [], []],
                ColorEncoding = color,
                Icc = icc,
                Orientation = orientation,
                BitDepth = TPixel.Layout.ChannelType switch
                {
                    PixelChannelType.Unorm8 => new JxlBitDepth(8, 0),
                    PixelChannelType.Float16 => new JxlBitDepth(16, 5),
                    PixelChannelType.Float32 => new JxlBitDepth(32, 8),
                    _ => new JxlBitDepth(16, 0),
                },
                Alpha = alpha ? [] : null,
                AlphaBitDepth = new JxlBitDepth(_alphaBits, 0),
                IntensityTarget = probe.IntensityTarget,
            };
            int extras = alpha ? 1 : 0;
            _frame = new JxlChunkedFrame(start.Width, start.Height, header, settings, probe.IntensityTarget, extras);
        }

        public override void WriteRow(ReadOnlySpan<TPixel> row)
        {
            if (_written == _start.Height)
            {
                throw new InvalidOperationException($"The image has {_start.Height} rows; no more can be written.");
            }

            _rows.Add(row.ToArray());
            _written++;
            while (_chunkRow * Chunk < _start.Height && _written >= Math.Min(_start.Height, ((_chunkRow + 1) * Chunk) + Border))
            {
                EncodeChunkRow(_chunkRow++);
            }
        }

        public override void Complete()
        {
            if (_written != _start.Height)
            {
                throw new InvalidOperationException($"The image has {_start.Height} rows, but {_written} were written.");
            }

            byte[] codestream = _frame.Finish();
            RasterMetadata metadata = _start.Metadata;
            bool strip = _options.StripMetadata;
            byte[]? exif = strip || metadata.Exif is null ? null : metadata.Exif.ToBytes().ToArray();
            byte[]? xmp = strip || metadata.Xmp.IsEmpty ? null : metadata.Xmp.ToArray();
            byte[]? gainMap = strip || metadata.GainMap is null ? null : GainMapBundle(metadata.GainMap, _options.Effort, _start.Context.MaxParallelism);
            WriteFile(_output, codestream, exif, xmp, gainMap: gainMap);
        }

        /// <summary>Codes the LF groups of chunk row <paramref name="cy"/>, then lets go of the rows no later chunk needs.</summary>
        private void EncodeChunkRow(int cy)
        {
            int width = _start.Width, height = _start.Height;
            int y0 = cy * Chunk, y1 = Math.Min(height, y0 + Chunk);
            int top = Math.Max(0, y0 - Border), bottom = Math.Min(height, y1 + Border);
            for (int cx = 0; cx * Chunk < width; cx++)
            {
                int x0 = cx * Chunk, x1 = Math.Min(width, x0 + Chunk);
                int left = Math.Max(0, x0 - Border), right = Math.Min(width, x1 + Border);
                int pw = right - left, ph = bottom - top;
                JxlLinearRows rows = new(pw, ph, _profile, TPixel.Layout);
                int[]? alpha = _hasAlpha ? new int[pw * ph] : null;
                int first = _first;
                Parallel.For(top, bottom, _parallel, y =>
                {
                    ReadOnlySpan<TPixel> row = _rows[y - first].AsSpan(left, pw);
                    rows.Add(row, y - top);

                    if (alpha is not null)
                    {
                        Rgba16[] rgba = new Rgba16[pw];
                        PixelConvert.Convert(row, rgba.AsSpan());
                        int at = (y - top) * pw;
                        for (int x = 0; x < pw; x++)
                        {
                            alpha[at + x] = _alphaBits == 8 ? (rgba[x].A + 128) / 257 : rgba[x].A;
                        }
                    }
                });

                int index = (cy * _frame.LfGroupsX) + cx;
                JxlVarDctEncoder.EncodeChunk(_frame, index, rows.Image, (x0 - left, y0 - top, right - x1, bottom - y1), alpha, _alphaBits, null);
                rows.Release();
            }

            int keep = Math.Max(0, y1 - Border);
            int drop = Math.Min(_rows.Count, keep - _first);
            _rows.RemoveRange(0, drop);
            _first += drop;
        }
    }

    /// <summary>Gets whether every alpha sample of the first frame is opaque at the depth it would be written at.</summary>
    private static bool IsOpaque<TPixel>(Raster<TPixel> raster)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        bool eight = TPixel.Layout.ChannelType == PixelChannelType.Unorm8;
        Rgba16[] row = new Rgba16[raster.Width];
        for (int y = 0; y < raster.Height; y++)
        {
            PixelConvert.Convert(raster.Row(y), row.AsSpan());
            foreach (Rgba16 p in row)
            {
                if (eight ? (p.A + 128) / 257 != 255 : p.A != ushort.MaxValue)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>One row converted to the intermediate type the planes are filled from.</summary>
    private sealed class IntermediateRow(int width)
    {
        private Rgba8[]? _rgba8;
        private Rgba16[]? _rgba16;
        private RgbaF32[]? _rgbaF32;
        private RgbaF16[]? _rgbaF16;

        internal Span<Rgba8> Rgba8 => _rgba8 ??= new Rgba8[width];

        internal Span<Rgba16> Rgba16 => _rgba16 ??= new Rgba16[width];

        internal Span<RgbaF32> RgbaF32 => _rgbaF32 ??= new RgbaF32[width];

        internal Span<RgbaF16> RgbaF16 => _rgbaF16 ??= new RgbaF16[width];
    }

    /// <summary>The planes the encoder takes, filled row by row: one or three color planes and alpha when the layout has it.</summary>
    private sealed class Planes
    {
        private readonly int _width;
        private readonly int _height;
        private readonly int[][] _color;
        private readonly int[]? _alpha;

        /// <summary>Makes the planes of <paramref name="layout"/>'s samples, three of them for gray when <paramref name="asColor"/>.</summary>
        internal Planes(PixelLayoutInfo layout, int width, int height, bool asColor = false)
        {
            _width = width;
            _height = height;
            bool gray = !asColor && layout.ChannelOrder is PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha;
            // Uninitialized: every row writes all its samples, and the encode refuses to start before every row came. Zeroing
            // a large image's planes on one thread took as long as filling them on all.
            _color = [.. Enumerable.Range(0, gray ? 1 : 3).Select(_ => GC.AllocateUninitializedArray<int>(width * height))];
            _alpha = layout.Alpha != AlphaKind.None ? GC.AllocateUninitializedArray<int>(width * height) : null;
            Kind = layout.ChannelType switch
            {
                PixelChannelType.Unorm8 or PixelChannelType.Float32 or PixelChannelType.Float16 => layout.ChannelType,
                _ => PixelChannelType.Unorm16,
            };
        }

        internal PixelChannelType Kind { get; }

        /// <summary>Gets the alpha sample of an opaque pixel: the integer maximum, or 1.0's bits for floats.</summary>
        internal int Opaque => Kind switch
        {
            PixelChannelType.Unorm8 => 255,
            PixelChannelType.Float32 => BitConverter.SingleToInt32Bits(1f),
            PixelChannelType.Float16 => BitConverter.HalfToUInt16Bits((Half)1),
            _ => 65535,
        };

        // Fully optimized from the first call: its vector code is slow before tiering.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal void Add8(ReadOnlySpan<Rgba8> row, int y)
        {
            // Eight pixels at a time: each channel is a byte of the pixel's 32 bits.
            int x = 0;
            if (Vector256.IsHardwareAccelerated)
            {
                int at = y * _width;
                ReadOnlySpan<uint> pixels = MemoryMarshal.Cast<Rgba8, uint>(row);
                Vector256<uint> mask = Vector256.Create(0xFFu);
                for (; x + 8 <= _width; x += 8)
                {
                    Vector256<uint> v = Vector256.Create(pixels.Slice(x, 8));
                    (v & mask).AsInt32().CopyTo(_color[0].AsSpan(at + x));
                    if (_color.Length == 3)
                    {
                        ((v >> 8) & mask).AsInt32().CopyTo(_color[1].AsSpan(at + x));
                        ((v >> 16) & mask).AsInt32().CopyTo(_color[2].AsSpan(at + x));
                    }

                    if (_alpha is not null)
                    {
                        (v >> 24).AsInt32().CopyTo(_alpha.AsSpan(at + x));
                    }
                }
            }

            Add(MemoryMarshal.AsBytes(row), y, x);
        }

        /// <summary>Splits a row of <see cref="Rgb8"/> pixels (three bytes each) into the three color planes.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal void AddRgb8(ReadOnlySpan<byte> row, int y)
        {
            int at = y * _width;
            int x = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                // Four pixels a step, from 16 bytes read at the first one: each channel's byte moved to the low byte of a lane
                // (indices past 15 give zero), which is then the lane's integer.
                Vector128<byte> r = Vector128.Create((byte)0, 255, 255, 255, 3, 255, 255, 255, 6, 255, 255, 255, 9, 255, 255, 255);
                Vector128<byte> g = Vector128.Create((byte)1, 255, 255, 255, 4, 255, 255, 255, 7, 255, 255, 255, 10, 255, 255, 255);
                Vector128<byte> b = Vector128.Create((byte)2, 255, 255, 255, 5, 255, 255, 255, 8, 255, 255, 255, 11, 255, 255, 255);
                Span<int> c0 = _color[0].AsSpan(at, _width);
                Span<int> c1 = _color[1].AsSpan(at, _width);
                Span<int> c2 = _color[2].AsSpan(at, _width);
                if (Avx2.IsSupported)
                {
                    // Eight pixels a step: the same shuffle in each 128-bit half, the high half read 12 bytes (four pixels) on.
                    Vector256<byte> r2 = Vector256.Create(r, r);
                    Vector256<byte> g2 = Vector256.Create(g, g);
                    Vector256<byte> b2 = Vector256.Create(b, b);
                    for (; (3 * x) + 28 <= row.Length && x + 8 <= _width; x += 8)
                    {
                        Vector256<byte> v = Vector256.Create(Vector128.Create(row.Slice(3 * x, 16)), Vector128.Create(row.Slice((3 * x) + 12, 16)));
                        Avx2.Shuffle(v, r2).AsInt32().CopyTo(c0[x..]);
                        Avx2.Shuffle(v, g2).AsInt32().CopyTo(c1[x..]);
                        Avx2.Shuffle(v, b2).AsInt32().CopyTo(c2[x..]);
                    }
                }

                for (; (3 * x) + 16 <= row.Length && x + 4 <= _width; x += 4)
                {
                    Vector128<byte> v = Vector128.Create(row.Slice(3 * x, 16));
                    Vector128.Shuffle(v, r).AsInt32().CopyTo(c0[x..]);
                    Vector128.Shuffle(v, g).AsInt32().CopyTo(c1[x..]);
                    Vector128.Shuffle(v, b).AsInt32().CopyTo(c2[x..]);
                }
            }

            for (; x < _width; x++)
            {
                _color[0][at + x] = row[3 * x];
                _color[1][at + x] = row[(3 * x) + 1];
                _color[2][at + x] = row[(3 * x) + 2];
            }
        }

        internal void Add16(ReadOnlySpan<Rgba16> row, int y) => Add(MemoryMarshal.Cast<Rgba16, ushort>(row), y, 0);

        internal void AddF32(ReadOnlySpan<RgbaF32> row, int y) => Add(MemoryMarshal.Cast<RgbaF32, int>(row), y, 0);

        internal void AddF16(ReadOnlySpan<RgbaF16> row, int y) => Add(MemoryMarshal.Cast<RgbaF16, ushort>(row), y, 0);

        /// <summary>Gets the alpha plane, or <see langword="null"/>.</summary>
        internal int[]? Alpha => _alpha;

        /// <summary>Gets the color planes.</summary>
        internal int[][] Color => _color;

        /// <summary>Gets the encoder's input; alpha that is opaque everywhere is left out unless <paramref name="keepAlpha"/> says otherwise.</summary>
        internal JxlEncodeInput ToInput(int effort, bool? keepAlpha = null)
        {
            JxlBitDepth depth = Kind switch
            {
                PixelChannelType.Unorm8 => new JxlBitDepth(8, 0),
                PixelChannelType.Float32 => new JxlBitDepth(32, 8),
                PixelChannelType.Float16 => new JxlBitDepth(16, 5),
                _ => new JxlBitDepth(16, 0),
            };
            int[]? alpha = keepAlpha == false ? null : _alpha;
            if (alpha is not null && keepAlpha is null)
            {
                int opaque = depth.IsFloat ? (depth.BitsPerSample == 32 ? BitConverter.SingleToInt32Bits(1f) : BitConverter.HalfToUInt16Bits((Half)1)) : (1 << depth.BitsPerSample) - 1;
                if (Array.TrueForAll(alpha, v => v == opaque))
                {
                    alpha = null;
                }
            }

            return new JxlEncodeInput
            {
                Width = _width,
                Height = _height,
                Color = _color,
                Alpha = alpha,
                BitDepth = depth,
                AlphaBitDepth = depth,
                Effort = effort,
            };
        }

        /// <summary>Splits a row's samples (four a pixel) into the planes, from pixel <paramref name="from"/> on.</summary>
        private void Add<T>(ReadOnlySpan<T> samples, int y, int from)
            where T : IBinaryInteger<T>
        {
            int at = y * _width;
            for (int x = from; x < _width; x++)
            {
                int s = x * 4;
                _color[0][at + x] = int.CreateTruncating(samples[s]);
                if (_color.Length == 3)
                {
                    _color[1][at + x] = int.CreateTruncating(samples[s + 1]);
                    _color[2][at + x] = int.CreateTruncating(samples[s + 2]);
                }

                if (_alpha is not null)
                {
                    _alpha[at + x] = int.CreateTruncating(samples[s + 3]);
                }
            }
        }
    }
}

/// <summary>Options for writing JPEG XL.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Jxl.cs" region="save"/>
/// </example>
public sealed class JxlWriterOptions : WriterOptions
{
    private readonly int _effort = 5;
    private readonly int _quality = 90;
    private readonly float? _distance;
    private readonly float? _photonNoiseIso;
    private readonly float _alphaDistance;

    /// <summary>Gets the default options.</summary>
    public static new JxlWriterOptions Default { get; } = new();

    /// <summary>
    /// Gets how hard the encoder works, 1 (fastest) to 10 (smallest files), on libjxl's effort scale for both kinds, so the same
    /// number gives about the same file as cjxl -e. Lossless: 1 is libjxl's fast lossless path, 2 and 3 use fixed trees, 4 and
    /// up learn the tree, 5 and up also try local palettes and color transforms, 8 and 9 learn from more properties and find
    /// LZ77 copies, and 10 tries every predictor under one tree for the whole image (and needs every pixel at once). Lossy: 1 to
    /// 3 use 8×8 DCTs and one quantization value, 4 adds finer LF and context modeling, 5 adaptive quantization, chroma from
    /// luma, Gaborish and simple block sizes, 6 the full block-size search, and 7 patches for repeated shapes such as text; 8
    /// to 10 code lossy files as 7 does. Defaults to 5.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 10.</exception>
    public int Effort
    {
        get => _effort;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 10);
            _effort = value;
        }
    }

    /// <summary>
    /// Gets whether to write lossless (Modular, every sample exact) or lossy (VarDCT in XYB) data, or <see langword="null"/>
    /// (the default) to keep the kind of the JPEG XL file the raster was read from (lossless for a Modular file without XYB),
    /// and write lossy otherwise, as cjxl does for PNG input. <see cref="Quality"/> 100 with no <see cref="Distance"/> also
    /// writes lossless unless this is <see langword="false"/>. A lossless file of narrow-range gray (code points with
    /// <see cref="ColorCodePoints.FullRange"/> off) holds it as RGB, the samples unchanged, since JPEG XL cannot say that a
    /// gray space is narrow range: it loads as color.
    /// </summary>
    public bool? Lossless { get; init; }

    /// <summary>
    /// Gets the lossy quality, 0 (smallest) to 100 (best), on cjxl's -q scale, so the same number gives about the same file:
    /// 90 is distance 1.0 (visually lossless), each step below 100 adds 0.09 down to 30, and the distance grows faster below.
    /// 100 is lossless. <see cref="Distance"/>, when set, takes its place. Defaults to 90.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 100.</exception>
    public int Quality
    {
        get => _quality;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100);
            _quality = value;
        }
    }

    /// <summary>
    /// Gets the Butteraugli-style distance lossy files are written at, as cjxl -d takes it: 1.0 is visually lossless, larger
    /// values give smaller files with more visible loss, 0.1 to 25. Defaults to <see langword="null"/>, which takes the distance
    /// from <see cref="Quality"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0.1 to 25.</exception>
    public float? Distance
    {
        get => _distance;
        init
        {
            if (value is float d && !(d >= 0.1f && d <= 25f))
            {
                throw new ArgumentOutOfRangeException(nameof(value), d, "The distance must be from 0.1 to 25.");
            }

            _distance = value;
        }
    }

    /// <summary>
    /// Gets the ISO speed of film-like photon noise the decoder adds to lossy images, as cjxl --photon_noise_iso takes it (for
    /// example 3200 for a grainy look); the noise depends on the image size like a 35 mm sensor's. Defaults to
    /// <see langword="null"/>, no noise. Lossless files ignore it.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a positive number up to 10⁷.</exception>
    public float? PhotonNoiseIso
    {
        get => _photonNoiseIso;
        init
        {
            if (value is float iso && !(iso > 0 && iso <= 1e7f))
            {
                throw new ArgumentOutOfRangeException(nameof(value), iso, "The photon noise ISO must be above 0 and at most 10⁷.");
            }

            _photonNoiseIso = value;
        }
    }

    /// <summary>
    /// Gets whether lossy files keep the color of fully transparent pixels. <see langword="false"/> lets the encoder replace it
    /// by that of the visible neighbours, which makes files smaller (libjxl does that by default); <see langword="true"/>, the
    /// default as for WebP, keeps it as well as lossy coding does. Lossless files always keep it.
    /// </summary>
    public bool KeepTransparentColors { get; init; } = true;

    /// <summary>
    /// Gets whether lossy files are progressive as cjxl -p makes them: the LF image in a frame of its own (squeezed, so a 1:8
    /// and smaller preview comes first) and the HF coefficients in three passes by frequency, so a partial file shows a
    /// coarse image that sharpens. Files grow slightly. Defaults to <see langword="false"/>. Lossless files ignore it, and so
    /// does a <see cref="JxlLossyMode.Perceptual"/> save of a CMYK raster.
    /// </summary>
    public bool Progressive { get; init; }

    /// <summary>
    /// Gets how lossy files code their color: <see cref="JxlLossyMode.Perceptual"/> (the default) in XYB, tuned to the eye
    /// (CMYK rasters, which XYB cannot hold, as <see cref="JxlLossyMode.Rgb"/> does);
    /// <see cref="JxlLossyMode.Rgb"/> VarDCT on the raster's own samples in its own color space, tuned for the squared error;
    /// <see cref="JxlLossyMode.Modular"/> lossy Modular on them. Both of the latter keep the ICC profile as it is and take
    /// gray and CMYK rasters (black as an extra channel), and are coded whole (no rows) and not as animations; with them
    /// <see cref="Progressive"/> is refused for Rgb (Modular files are always progressive) and <see cref="KeepTransparentColors"/>
    /// is always on. Lossless files ignore it.
    /// </summary>
    public JxlLossyMode LossyMode { get; init; }

    /// <summary>
    /// Gets the distance alpha is written at in lossy files, on <see cref="Distance"/>'s scale: 0 (the default) keeps alpha
    /// exact, larger values (up to 25) code it lossy through Modular's squeeze, smaller but with softer edges. From a distance
    /// of 10 the whole image, alpha included, is coded at half size as cjxl codes it, so alpha is exact only below that.
    /// Lossless files keep alpha exact.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 25.</exception>
    public float AlphaDistance
    {
        get => _alphaDistance;
        init
        {
            if (!(value >= 0 && value <= 25))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The alpha distance must be from 0 to 25.");
            }

            _alphaDistance = value;
        }
    }

    /// <summary>
    /// Gets whether only the first frame of a multi-frame raster is written, as a still image. Defaults to
    /// <see langword="false"/>: Save writes every frame as an animation, each with its <see cref="FrameMetadata.Delay"/> and the
    /// raster's <see cref="RasterMetadata.LoopCount"/>.
    /// </summary>
    public bool FirstFrameOnly { get; init; }

    /// <summary>
    /// Gets extra channels to write after the raster's own alpha (and black, for CMYK), such as depth, a selection mask, thermal
    /// data or a spot color: each coded lossless, in lossless and lossy files alike. Still images only; an animation refuses
    /// them. A file holds at most 256 extra channels, the raster's alpha and black among them; past that the save throws
    /// <see cref="ArgumentException"/>. Defaults to <see langword="null"/>, none. Channels of a loaded file are not on its raster: read them with
    /// <see cref="JxlImage.ReadExtraChannel(string, int, ReaderOptions?, EgamiContext?)"/> and pass them here to keep them.
    /// </summary>
    public IReadOnlyList<JxlExtraChannelImage>? ExtraChannels { get; init; }

    /// <summary>
    /// Gets how to write an HDR raster with a gain map to its SDR rendition (a jhgm box, as libjxl's JxlGainMapBundle), or
    /// <see langword="null"/> (the default) to write none. Set, the raster stays the base image, written as without the option;
    /// it is tone mapped with <see cref="Colors.ToneMapping.Bt2390"/> to the SDR rendition, and <see cref="Colors.GainMap.Create"/>'s
    /// math makes the map that turns the base into it, with <see cref="Colors.GainMapInfo.BaseRenditionIsHdr"/> set and the SDR
    /// rendition's color encoding in the box. HDR displays show the base; SDR displays and <see cref="HdrDecode"/> with a headroom
    /// of 1 show the SDR rendition. It replaces a gain map the metadata carries; <see cref="WriterOptions.StripMetadata"/> leaves
    /// the map out. The map is stored lossless, so <see cref="Colors.GainMapOptions.Quality"/> is ignored. Needs the whole raster
    /// of a still image, so a streamed encode or an animation without <see cref="FirstFrameOnly"/> throws
    /// <see cref="NotSupportedException"/>.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Hdr.cs" region="gain-map-write-jxl"/>
    /// </example>
    public GainMapOptions? GainMap { get; init; }

    /// <summary>
    /// Gets whether alpha that is opaque everywhere is still written, as TIFF's JPEG XL strips and tiles need: their channel count
    /// is the page's, which readers check against each codestream.
    /// </summary>
    internal bool KeepOpaqueAlpha { get; init; }

    /// <summary>Gets the distance lossy data is written at: <see cref="Distance"/>, or <see cref="Quality"/> on cjxl's mapping, at least 0.1.</summary>
    internal float EffectiveDistance => _distance ?? MathF.Max(0.1f, DistanceFromQuality(_quality));

    /// <summary>libjxl's JxlEncoderDistanceFromQuality: 0.1 + (100 − q) × 0.09 from 30 up, a parabola below, 0 at 100.</summary>
    internal static float DistanceFromQuality(float quality)
    {
        return quality >= 100 ? 0
            : quality >= 30 ? 0.1f + ((100 - quality) * 0.09f)
            : (53.0f / 3000.0f * quality * quality) - (23.0f / 20.0f * quality) + 25.0f;
    }

    /// <summary>Gets whether a raster with this metadata is written lossless (see <see cref="Lossless"/>).</summary>
    internal bool WritesLossless(RasterMetadata metadata)
    {
        if (Lossless is bool lossless)
        {
            return lossless;
        }

        if (_distance is null && _quality == 100)
        {
            return true;
        }

        return metadata.FormatDetails is JxlDetails jxl && !jxl.IsXybEncoded && !jxl.HasJpegReconstruction && !jxl.IsVarDct;
    }
}
