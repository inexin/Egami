using System;
using System.Buffers.Binary;
using System.IO;

using Egami;
using Egami.Formats;
using Egami.Formats.Bmp;
using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Gif;
using Egami.Formats.Jpeg;
using Egami.Formats.Png;
using Egami.Formats.Tga;
using Egami.Formats.Tiff;
using Egami.Formats.Webp;
using Egami.Pixels;

namespace Egami.Formats.Extended.QuickTime;

/// <summary>
/// Decodes QuickTime images stored as whole files of a modern format with Egami's readers: <c>jpeg</c>, <c>png </c>,
/// <c>gif </c>, <c>tiff</c>, <c>webp</c> and <c>WRLE</c> (Windows BMP, stored without its file header). Pictures and
/// QuickTime image files use it when no other codec is given (ClassicMac ClassicMac docs/formats/graphics/quicktime.md §5).
/// </summary>
internal sealed class EgamiImageCodec : IPictImageCodec
{
    /// <summary>The codec.</summary>
    public static EgamiImageCodec Instance { get; } = new();

    private EgamiImageCodec()
    {
    }

    /// <inheritdoc/>
    public RgbaBitmap? Decode(PictImageDescription description, byte[] data, DecodeBudget budget)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(budget);
        return description.CodecType switch
        {
            "jpeg" => Load(data, JpegFormat.Info, budget),
            "png " => Load(data, PngFormat.Info, budget),
            "gif " => Load(data, GifFormat.Info, budget),
            "tiff" => Load(data, TiffFormat.Info, budget),
            "webp" => Load(data, WebpFormat.Info, budget),
            "WRLE" => Load(WithBmpHeaders(description, data), BmpFormat.Info, budget),
            _ => null,
        };
    }

    /// <summary>A whole file of <paramref name="format"/> as an RGBA bitmap, or null when it does not decode.</summary>
    internal static RgbaBitmap? Load(byte[] data, FormatInfo format, DecodeBudget budget)
    {
        // The image's own header sizes the raster: Egami's readers refuse one over what the budget lets a bitmap be.
        long pixels = budget.MaxBytes / 4;
        EgamiContext context = EgamiContext.Default with
        {
            Limits = SafetyLimits.Default with
            {
                MaxPixels = Math.Min(SafetyLimits.Default.MaxPixels, pixels),
                MaxTotalBytes = Math.Min(SafetyLimits.Default.MaxTotalBytes, budget.MaxBytes),
            },
        };
        try
        {
            using var raster = Raster.Load<Rgba8>(data, format, context);
            budget.Charge((long)raster.Width * raster.Height * 4);
            return RgbaBitmap.FromRaster(raster, budget);
        }
        catch (LimitExceededException)
        {
            throw;
        }
        catch (Exception e) when (e is EgamiException or NotSupportedException or InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    // QuickTime stores BMP pixel data without the file header and with only an OS/2 core header's worth of
    // information in the image description: rebuild a BITMAPFILEHEADER + BITMAPCOREHEADER and, for indexed pixels,
    // the color table the description gives, as the core header's BGR palette.
    private static byte[] WithBmpHeaders(PictImageDescription d, byte[] data)
    {
        // Depths 33 to 40 are 1 to 8 bit gray.
        int bits = d.Depth > 32 ? d.Depth - 32 : d.Depth;
        const int fileHeader = 14, coreHeader = 12;
        var colors = bits is 1 or 4 or 8 ? d.ColorTable ?? Egami.QuickTime.StandardColorTables.ForDepth(d.Depth) : null;
        int palette = bits is 1 or 4 or 8 ? 3 << bits : 0;
        int offset = fileHeader + coreHeader + palette;
        var result = new byte[offset + data.Length];
        result[0] = (byte)'B';
        result[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(2), result.Length);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(10), offset);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(14), coreHeader);
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(18), (short)d.Width);
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(20), (short)d.Height);
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(22), 1);
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(24), (short)bits);
        for (int i = 0; colors is not null && i < colors.Length && i < palette / 3; i++)
        {
            int at = fileHeader + coreHeader + (3 * i);
            (result[at], result[at + 1], result[at + 2]) = (colors[i].B, colors[i].G, colors[i].R);
        }

        data.CopyTo(result, offset);
        return result;
    }
}
