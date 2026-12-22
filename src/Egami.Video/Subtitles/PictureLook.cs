using Egami.Pixels;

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

    /// <summary>
    /// The colour of a limited range Y, Cr and Cb and an opacity, with BT.709's matrix for <paramref name="hd"/> and BT.601's
    /// otherwise; a see-through one is all zeros.
    /// </summary>
    internal static Rgba8 ToRgba(int y, int cr, int cb, int alpha, bool hd)
    {
        if (alpha == 0)
        {
            return default;
        }

        // Fixed point with 16 fraction bits.
        int luma = (y - 16) * 76309;
        cr -= 128;
        cb -= 128;
        int r = hd ? luma + (117489 * cr) : luma + (104597 * cr);
        int g = hd ? luma - (13975 * cb) - (34925 * cr) : luma - (25675 * cb) - (53279 * cr);
        int b = hd ? luma + (138438 * cb) : luma + (132201 * cb);
        return new Rgba8(Byte(r), Byte(g), Byte(b), (byte)alpha);

        static byte Byte(int value) => (byte)Math.Clamp((value + 32768) >> 16, 0, 255);
    }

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
