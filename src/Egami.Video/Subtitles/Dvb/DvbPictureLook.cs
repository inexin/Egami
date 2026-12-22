using Egami.Pixels;

namespace Egami.Video.Subtitles.Dvb;

/// <summary>A region as a page shows it.</summary>
/// <param name="Bitmap">Its pixels.</param>
/// <param name="Colors">The CLUT table they index.</param>
/// <param name="X">The left edge on the display.</param>
/// <param name="Y">The top edge on the display.</param>
/// <param name="Window">The display window it is clipped to.</param>
internal readonly record struct DvbPlacement(DvbBitmap Bitmap, Rgba8[] Colors, int X, int Y, Rect Window);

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
                || (!ReferenceEquals(a.Colors, b.Colors) && !a.Colors.AsSpan().SequenceEqual(b.Colors)))
            {
                return false;
            }
        }

        return true;
    }

    public override IReadOnlyList<SubtitlePicture> Draw(Size canvas, MediaContext context)
    {
        List<SubtitlePicture> pictures = new(_placements.Length);
        foreach (DvbPlacement placement in _placements)
        {
            DvbBitmap bitmap = placement.Bitmap;
            Rect place = new Rect(placement.X, placement.Y, bitmap.Width, bitmap.Height)
                .Intersect(placement.Window)
                .Intersect(new Rect(0, 0, canvas.Width, canvas.Height));
            if (place.Width <= 0 || place.Height <= 0 || !Fits(context, place.Width, place.Height))
            {
                continue;
            }

            Raster<Rgba8> pixels = Raster.Create<Rgba8>(place.Width, place.Height, context.Egami);
            int left = place.X - placement.X, top = place.Y - placement.Y, run = 0;
            long start = 0;
            while (bitmap.Next(ref run, out int value, out int length))
            {
                Rgba8 color = value < placement.Colors.Length ? placement.Colors[value] : default;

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

            pictures.Add(new SubtitlePicture(new Point(place.X, place.Y), pixels, forced: false));
        }

        return pictures;
    }
}
