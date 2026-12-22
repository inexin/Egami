using Egami.Pixels;

namespace Egami.Video.Subtitles.Pgs;

/// <summary>One object as a composition shows it.</summary>
/// <param name="Image">The object.</param>
/// <param name="Colors">The palette's 256 colours.</param>
/// <param name="Left">The first column of the object shown.</param>
/// <param name="Top">The first line of the object shown.</param>
/// <param name="Place">Where on the canvas it shows, and how much of it.</param>
/// <param name="Forced">Whether it shows when subtitles are off.</param>
internal readonly record struct PgsPlacement(PgsImage Image, Rgba8[] Colors, int Left, int Top, Rect Place, bool Forced);

/// <summary>The objects a display set shows.</summary>
internal sealed class PgsPictureLook(PgsPlacement[] placements) : PictureLook
{
    private readonly PgsPlacement[] _placements = placements;

    public bool Forced => _placements.Any(p => p.Forced);

    public bool SameAs(PgsPictureLook other)
    {
        if (other._placements.Length != _placements.Length)
        {
            return false;
        }

        for (int i = 0; i < _placements.Length; i++)
        {
            PgsPlacement a = _placements[i], b = other._placements[i];
            if (a.Place != b.Place || a.Left != b.Left || a.Top != b.Top || a.Forced != b.Forced || !a.Image.SameAs(b.Image)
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
        foreach (PgsPlacement placement in _placements)
        {
            Rect place = placement.Place;
            if (!Fits(context, place.Width, place.Height))
            {
                continue;
            }

            Raster<Rgba8> pixels = Raster.Create<Rgba8>(place.Width, place.Height, context.Egami);
            if (!placement.Image.Draw(placement.Left, placement.Top, placement.Colors, pixels))
            {
                Warn(context, "A subtitle's picture ends early.");
            }

            pictures.Add(new SubtitlePicture(new Point(place.X, place.Y), pixels, placement.Forced));
        }

        return pictures;
    }
}
