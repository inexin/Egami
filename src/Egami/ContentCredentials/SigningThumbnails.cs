using Egami.Formats.Jpeg;
using Egami.Pixels;

namespace Egami.ContentCredentials;

/// <summary>The thumbnails a manifest may carry (C2PA 16.6.1): JPEG pictures of at most 1024 pixels on their long side.</summary>
internal static class SigningThumbnails
{
    internal const int LongEdge = 1024;
    internal const int Quality = 80;

    /// <summary>Returns a thumbnail of the picture in a stream, or <see langword="null"/> with a warning when it cannot be decoded. The stream is left where it was.</summary>
    internal static byte[]? FromStream(Stream stream, EgamiContext context, WarningList warnings, string what)
    {
        long start = stream.Position;
        try
        {
            using Raster<Rgb8> image = Raster.Load<Rgb8>(stream, context);
            return FromRaster(image);
        }
        catch (Exception exception) when (exception is EgamiException or ArgumentException or InvalidOperationException or NotSupportedException or IOException)
        {
            warnings.Add("Signing.ThumbnailFailed", $"No thumbnail was made of {what}: {exception.Message}");
            return null;
        }
        finally
        {
            stream.Position = start;
        }
    }

    /// <summary>Returns a thumbnail of a raster's first frame.</summary>
    internal static byte[] FromRaster(Raster raster)
    {
        using Raster<Rgb8> rgb = raster as Raster<Rgb8> is { } same ? same.Derive(o => { }) : raster.As<Rgb8>();
        using Raster small = rgb.Derive(o => o.Fit(LongEdge, LongEdge, enlarge: false));
        using MemoryStream output = new();
        small.Save(output, JpegFormat.Info, new JpegWriterOptions { Quality = Quality, StripMetadata = true });
        return output.ToArray();
    }
}
