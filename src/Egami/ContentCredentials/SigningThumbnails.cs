using Egami.Colors;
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
            using Raster image = Raster.Load(stream, context);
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
        // The thumbnail carries no metadata, so what the picture's says about colors and orientation is applied to the pixels.
        using Raster<Rgb8> rgb = raster.ConvertColor<Rgb8>(ColorProfile.Srgb);
        using Raster small = rgb.Derive(o => o.AutoOrient().Fit(LongEdge, LongEdge, enlarge: false));
        using MemoryStream output = new();
        small.Save(output, JpegFormat.Info, new JpegWriterOptions { Quality = Quality, StripMetadata = true });
        return output.ToArray();
    }
}
