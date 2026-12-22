namespace Egami.Video.Subtitles;

/// <summary>What one cue of <see cref="PictureSubtitles"/> shows, still compressed: each format draws its own.</summary>
internal abstract class PictureLook
{
    /// <summary>
    /// Draws the pictures, clipped to the canvas. Damaged data and pictures over the pixel limit are reported through
    /// <paramref name="context"/>'s warnings.
    /// </summary>
    public abstract IReadOnlyList<SubtitlePicture> Draw(Size canvas, MediaContext context);

    /// <summary>Reports a damaged or refused subtitle.</summary>
    public static void Warn(MediaContext context, string message, int? trackNumber = null) =>
        context.Warnings?.Invoke(new MediaWarning("subtitle-corrupt", message, trackNumber));

    /// <summary>Whether a picture may be allocated, warning when it may not.</summary>
    protected static bool Fits(MediaContext context, int width, int height)
    {
        if ((long)width * height <= context.Egami.Limits.MaxPixels)
        {
            return true;
        }

        Warn(context, $"A {width}x{height} subtitle is over the pixel limit and is not drawn.");
        return false;
    }
}

/// <summary>A cue and what it shows.</summary>
internal readonly record struct PictureEntry(PictureSubtitleCue Cue, PictureLook Look);
