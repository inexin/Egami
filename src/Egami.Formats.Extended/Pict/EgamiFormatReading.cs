using System;
using System.IO;
using System.Runtime.InteropServices;

using Egami;
using Egami.Formats;
using Egami.Formats.Extended.MacGraphics;
using Egami.Pixels;

namespace Egami.Formats.Extended.Pict;

// What the Mac formats' Egami readers share: the input read whole (ClassicMac's decoders take the bytes), the decoded
// bitmap copied into a raster Egami allocates (its limits checked first), and ClassicMac's exceptions turned into
// Egami's.
internal static class EgamiFormatReading
{
    // Reads the input to its end, counting the bytes against the load's memory budget as they grow.
    public static byte[] ReadAll(EgamiInput input)
    {
        var buffer = new byte[64 * 1024];
        int length = 0;
        while (true)
        {
            input.CancellationToken.ThrowIfCancellationRequested();
            if (length == buffer.Length)
            {
                input.CheckMemory(2L * buffer.Length);
                Array.Resize(ref buffer, buffer.Length * 2);
            }

            int read = input.Read(buffer.AsSpan(length));
            if (read == 0)
            {
                return buffer[..length];
            }

            length += read;
        }
    }

    // The bitmap's pixels as a raster of the asked-for type.
    public static Raster<TPixel> ToRaster<TPixel>(EgamiInput input, RgbaBitmap bitmap)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        var raster = input.CreateRaster<TPixel>(bitmap.Width, bitmap.Height);
        var pixels = MemoryMarshal.Cast<byte, Rgba8>(bitmap.Pixels.AsSpan());
        for (int y = 0; y < bitmap.Height; y++)
        {
            PixelConvert.Convert<Rgba8, TPixel>(pixels.Slice(y * bitmap.Width, bitmap.Width), raster.Row(y));
        }

        return raster;
    }

    // Runs a ClassicMac decoder: truncated or invalid data is Egami's CorruptDataException; NotSupportedException (a
    // codec or pixel format ClassicMac does not decode) and Egami's own exceptions pass through.
    public static T Decode<T>(EgamiInput input, Func<T> decode)
    {
        try
        {
            return decode();
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException)
        {
            throw new CorruptDataException(input.FormatName, -1, e.Message, e);
        }
    }

    // The size every reader checks before decoding, as Egami's own readers check a header's size.
    public static void CheckSize(EgamiInput input, int width, int height)
    {
        input.CheckFrameSize(width, height);
        input.CheckMemory(8L * width * height);
    }

    public static RasterInfo Describe(FormatInfo format, int width, int height) => new()
    {
        Format = format,
        Width = width,
        Height = height,
        Layout = Rgba8.Layout,
        FrameCount = 1,
        EstimatedBytes = 4L * width * height,
    };
}
