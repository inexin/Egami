using Egami.Pixels;

namespace Egami.Video.Subtitles.Dvb;

/// <summary>A region as a page shows it.</summary>
/// <param name="Bitmap">Its pixels.</param>
/// <param name="Colors">The CLUT table they index.</param>
/// <param name="X">The left edge on the display.</param>
/// <param name="Y">The top edge on the display.</param>
/// <param name="Window">The display window it is clipped to.</param>
/// <param name="Pq">The table's colours for PQ video, when the stream sends them.</param>
/// <param name="Hlg">The table's colours for HLG video, when the stream sends them.</param>
internal readonly record struct DvbPlacement(DvbBitmap Bitmap, Rgba8[] Colors, int X, int Y, Rect Window, Rgba16[]? Pq, Rgba16[]? Hlg)
{
    public Rgba16[]? Alternative(int transfer) => transfer == 16 ? Pq : transfer == 18 ? Hlg : null;
}

/// <summary>The regions a page instance shows.</summary>
internal sealed class DvbPictureLook(DvbPlacement[] placements) : PictureLook
{
    private readonly DvbPlacement[] _placements = placements;

    public IReadOnlyList<DvbPlacement> Placements => _placements;

    public bool SameAs(DvbPictureLook other)
    {
        if (other._placements.Length != _placements.Length)
        {
            return false;
        }

        for (int i = 0; i < _placements.Length; i++)
        {
            DvbPlacement a = _placements[i], b = other._placements[i];
            if (a.X != b.X || a.Y != b.Y || a.Window != b.Window || !a.Bitmap.SameAs(b.Bitmap)
                || !Same(a.Colors, b.Colors) || !Same(a.Pq, b.Pq) || !Same(a.Hlg, b.Hlg))
            {
                return false;
            }
        }

        return true;

        static bool Same<T>(T[]? a, T[]? b)
            where T : IEquatable<T> => ReferenceEquals(a, b) || (a is not null && b is not null && a.AsSpan().SequenceEqual(b));
    }

    public override IReadOnlyList<SubtitlePicture> Draw(Size canvas, MediaContext context)
    {
        List<SubtitlePicture> pictures = new(_placements.Length);
        foreach (DvbPlacement placement in _placements)
        {
            if (Visible(placement, canvas, context) is Rect place)
            {
                pictures.Add(new SubtitlePicture(new Point(place.X, place.Y), Paint(placement, place, placement.Colors, context), forced: false));
            }
        }

        return pictures;
    }

    public override IReadOnlyList<HdrSubtitlePicture>? DrawHdr(Size canvas, MediaContext context, int transfer)
    {
        // All of a subtitle takes its colours from one place.
        foreach (DvbPlacement placement in _placements)
        {
            if (placement.Alternative(transfer) is null)
            {
                return null;
            }
        }

        List<HdrSubtitlePicture> pictures = new(_placements.Length);
        foreach (DvbPlacement placement in _placements)
        {
            if (Visible(placement, canvas, context) is Rect place)
            {
                pictures.Add(new HdrSubtitlePicture(new Point(place.X, place.Y), Paint(placement, place, placement.Alternative(transfer)!, context)));
            }
        }

        return pictures;
    }

    // Where a region shows on the canvas, or null when none of it does.
    private static Rect? Visible(in DvbPlacement placement, Size canvas, MediaContext context)
    {
        Rect place = new Rect(placement.X, placement.Y, placement.Bitmap.Width, placement.Bitmap.Height)
            .Intersect(placement.Window)
            .Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
        return place.Width <= 0 || place.Height <= 0 || !Fits(context, place.Width, place.Height) ? null : place;
    }

    private static Raster<TPixel> Paint<TPixel>(in DvbPlacement placement, Rect place, TPixel[] colors, MediaContext context)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        DvbBitmap bitmap = placement.Bitmap;
        Raster<TPixel> pixels = Raster.Create<TPixel>(place.Width, place.Height, context.Egami);
        int left = place.X - placement.X, top = place.Y - placement.Y, run = 0;
        long start = 0;
        while (bitmap.Next(ref run, out int value, out int length))
        {
            TPixel color = value < colors.Length ? colors[value] : default;

            // A run can go over several lines of the region.
            for (long at = start, end = start + length; at < end;)
            {
                int y = (int)(at / bitmap.Width) - top, x = (int)(at % bitmap.Width);
                int count = (int)Math.Min(end - at, bitmap.Width - x);
                int from = Math.Max(x - left, 0), to = Math.Min(x + count - left, place.Width);
                if (y >= 0 && y < place.Height && to > from)
                {
                    pixels.Row(y)[from..to].Fill(color);
                }

                at += count;
            }

            start += length;
        }

        return pixels;
    }
}
