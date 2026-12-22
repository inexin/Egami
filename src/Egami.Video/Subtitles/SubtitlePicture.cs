using Egami.Pixels;

namespace Egami.Video.Subtitles;

/// <summary>One decoded picture of a picture subtitle, with its place on the subtitles' canvas.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/PictureSubtitles.cs" region="picture-subtitles"/>
/// </example>
public sealed class SubtitlePicture : IDisposable
{
    internal SubtitlePicture(Point position, Raster<Rgba8> pixels, bool forced)
    {
        Position = position;
        Pixels = pixels;
        Forced = forced;
    }

    /// <summary>Gets the canvas position of the picture's top left pixel.</summary>
    public Point Position { get; }

    /// <summary>Gets the pixels, with straight alpha. Fully transparent pixels are zero in every channel.</summary>
    public Raster<Rgba8> Pixels { get; }

    /// <summary>Gets whether the disc shows this picture even when subtitles are off.</summary>
    public bool Forced { get; }

    /// <summary>Frees the pixels.</summary>
    public void Dispose() => Pixels.Dispose();
}
