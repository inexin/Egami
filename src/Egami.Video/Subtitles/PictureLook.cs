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

    /// <summary>
    /// Draws with the colours the subtitle has for HDR video of a transfer characteristics code point, 16 (PQ) or 18 (HLG),
    /// or returns <see langword="null"/> when it has none.
    /// </summary>
    public virtual IReadOnlyList<HdrSubtitlePicture>? DrawHdr(Size canvas, MediaContext context, int transfer) => null;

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
    /// <summary>
    /// A limited-range BT.2020 colour of 8 or 10 bits and its transparency as R'G'B' in the same transfer function, straight
    /// alpha. Y zero, no video level, is see-through as in a CLUT definition.
    /// </summary>
    internal static Rgba16 ToRgba16(int y, int cb, int cr, int transparency, int bits)
    {
        int max = (1 << bits) - 1, alpha = max - transparency;
        if (y == 0 || alpha == 0)
        {
            return default;
        }

        double unit = 1 << (bits - 8);
        double luma = (y - (16 * unit)) / (219 * unit), u = (cb - (128 * unit)) / (224 * unit), v = (cr - (128 * unit)) / (224 * unit);
        return new Rgba16(
            Word(luma + (1.4746 * v)),
            Word(luma - (0.16455312684366 * u) - (0.57135312684366 * v)),
            Word(luma + (1.8814 * u)),
            (ushort)(((alpha * 65535) + (max / 2)) / max));

        static ushort Word(double value) => (ushort)Math.Round(Math.Clamp(value, 0, 1) * 65535);
    }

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

/// <summary>A picture for HDR video: R'G'B' in the video's transfer function and BT.2020 primaries, straight alpha.</summary>
internal sealed class HdrSubtitlePicture(Point position, Raster<Rgba16> pixels) : IDisposable
{
    public Point Position { get; } = position;

    public Raster<Rgba16> Pixels { get; } = pixels;

    public void Dispose() => Pixels.Dispose();
}
