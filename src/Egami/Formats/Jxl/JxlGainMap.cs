using System.Buffers.Binary;
using System.Runtime.InteropServices;

using Egami.Colors;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Jxl;

/// <summary>
/// Reads a jhgm box (design question 12): libjxl's gain map bundle of a version byte, the ISO 21496-1 metadata, an optional color
/// encoding and compressed ICC profile of the alternate image, and the gain map as a bare JPEG XL codestream; into 2.9.1's
/// <see cref="GainMap"/>, so Load gives the SDR base with <see cref="RasterMetadata.GainMap"/> and <see cref="ReaderOptions.Hdr"/>
/// renders HDR as for Ultra HDR JPEGs. A damaged box never fails the load: it is dropped with a Jxl.GainMapDropped warning.
/// </summary>
internal static class JxlGainMap
{
    internal static void Read(EgamiContext context, byte[] bundle, RasterMetadata metadata, CancellationToken cancellationToken)
    {
        string? problem = null;
        try
        {
            if (bundle.Length < 8)
            {
                problem = "the box is too short";
            }
            else if (bundle[0] != 0)
            {
                problem = $"bundle version {bundle[0]} is unknown";
            }
            else
            {
                int at = 1;
                int metadataSize = BinaryPrimitives.ReadUInt16BigEndian(bundle.AsSpan(at));
                at += 2;
                byte[] iso = Take(bundle, ref at, metadataSize);
                int colorEncodingSize = Take(bundle, ref at, 1)[0];
                byte[] colorEncoding = Take(bundle, ref at, colorEncodingSize);
                long iccSize = BinaryPrimitives.ReadUInt32BigEndian(Take(bundle, ref at, 4));
                if (iccSize > bundle.Length - at)
                {
                    throw new EndOfStreamException();
                }

                // The alternate image's ICC profile is skipped: Egami renders in the base image's space. Its enumerated color
                // encoding is kept as the alternate profile.
                at += (int)iccSize;
                byte[] codestream = bundle[at..];

                // The format has the map as a bare codestream.
                if (!codestream.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0x0A]))
                {
                    problem = "the map is not a bare JPEG XL codestream";
                }
                else if (JpegGainMapIso(iso, out problem) is GainMapInfo parsed)
                {
                    GainMapInfo info = Direction(parsed) with { AlternateProfile = Alternate(colorEncoding) };
                    metadata.GainMap = Decode(context, info, codestream, cancellationToken);
                    return;
                }
            }
        }
        catch (Exception e) when (e is EgamiException or EndOfStreamException or ArgumentOutOfRangeException)
        {
            problem = e is EgamiException ? e.Message : "the box ends early";
        }

        metadata.WarningList.Add("Jxl.GainMapDropped", $"The jhgm gain map could not be read ({problem}); the image loads as SDR only.");
    }

    private static GainMapInfo? JpegGainMapIso(byte[] iso, out string? problem) => Jpeg.JpegGainMap.ParseIso(iso, out problem);

    /// <summary>
    /// Says which rendition the base is. Without ISO 21496-1's backward-direction flag the headrooms alone say it, as libavif
    /// reads a tmap and libavif and Egami write a map from an HDR base: an alternate headroom below the base's makes the base the
    /// HDR one, and the map applies toward SDR as the display's headroom drops.
    /// </summary>
    internal static GainMapInfo Direction(GainMapInfo parsed) => !parsed.BaseRenditionIsHdr && parsed.HdrCapacityMax < parsed.HdrCapacityMin
        ? parsed with { BaseRenditionIsHdr = true, HdrCapacityMin = parsed.HdrCapacityMax, HdrCapacityMax = parsed.HdrCapacityMin }
        : parsed;

    /// <summary>The alternate image's color space from its enumerated ColorEncoding, or <see langword="null"/> when it has none or names an ICC profile.</summary>
    private static ColorProfile? Alternate(byte[] colorEncoding)
    {
        if (colorEncoding.Length == 0)
        {
            return null;
        }

        JxlColorEncoding encoding = JxlColorEncoding.Read(new JxlBitReader(colorEncoding, 0, colorEncoding.Length));
        return encoding.WantIcc || encoding.ColorSpace != JxlColorSpace.Rgb ? null : JxlColor.Profile(encoding, null);
    }

    private static byte[] Take(byte[] data, ref int at, int count)
    {
        if (count > data.Length - at)
        {
            throw new EndOfStreamException();
        }

        byte[] part = data[at..(at + count)];
        at += count;
        return part;
    }

    /// <summary>Decodes the map codestream to 8-bit gray or RGB rows, as 2.9.1 keeps maps.</summary>
    private static GainMap Decode(EgamiContext context, GainMapInfo info, byte[] codestream, CancellationToken cancellationToken)
    {
        ReaderOptions options = new() { ReadMetadata = false, Format = JxlFormat.Info };
        using MemoryStream stream = new(codestream, writable: false);
        using Raster map = FormatPipeline.Load(stream, context, options, cancellationToken);
        bool gray = map.Layout.ChannelOrder is PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha;
        int channels = gray ? 1 : 3;
        byte[] pixels = new byte[map.Width * map.Height * channels];
        if (gray)
        {
            using Raster<Gray8> g = map.As<Gray8>();
            for (int y = 0; y < g.Height; y++)
            {
                MemoryMarshal.AsBytes(g.Row(y)).CopyTo(pixels.AsSpan(y * g.Width));
            }
        }
        else
        {
            using Raster<Rgb8> rgb = map.As<Rgb8>();
            for (int y = 0; y < rgb.Height; y++)
            {
                MemoryMarshal.AsBytes(rgb.Row(y)).CopyTo(pixels.AsSpan(y * rgb.Width * 3));
            }
        }

        return new GainMap(info, map.Width, map.Height, channels, pixels);
    }
}
