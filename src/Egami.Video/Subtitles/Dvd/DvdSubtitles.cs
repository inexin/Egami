using Egami.Pixels;

namespace Egami.Video.Subtitles.Dvd;

/// <summary>One subpicture unit with its time and, from a container, its duration.</summary>
internal readonly record struct DvdPacket(MediaTime Time, MediaTime? Duration, byte[] Data);

/// <summary>Turns DVD subpicture units into cues.</summary>
internal static class DvdSubtitles
{
    private const int DelayTicks = 1024;
    private const long DefaultDuration = 10 * 90_000;
    private static readonly Rational Clock = new(1, 90_000);

    /// <summary>One cue for each look of each unit, ended by the next unit where it says nothing itself.</summary>
    public static List<PictureEntry> Read(List<DvdPacket> units, VobSubIndex settings, int? trackNumber, MediaContext context)
    {
        // A stable sort: packets come in order, but an .idx file's delays can move them.
        DvdPacket[] ordered = [.. units.OrderBy(u => u.Time)];
        List<PictureEntry> entries = new(ordered.Length);
        List<DvdState> states = [];
        long following = long.MaxValue;
        for (int i = ordered.Length - 1; i >= 0; i--)
        {
            DvdPacket unit = ordered[i];
            states.Clear();
            bool valid = DvdSubtitleUnit.ReadStates(unit.Data, states);
            if (!valid || DvdSubtitleUnit.DeclaredSize(unit.Data) > unit.Data.Length)
            {
                PictureLook.Warn(context, "A damaged subtitle was read in part.", trackNumber);
            }

            long at, duration;
            try
            {
                at = unit.Time.Rescale(Clock).Ticks;
                duration = unit.Duration?.Rescale(Clock).Ticks ?? DefaultDuration;
            }
            catch (OverflowException)
            {
                continue;
            }

            if (at is > 1L << 60 or < -(1L << 60) || duration > 1L << 60)
            {
                continue;
            }

            // Backwards, so that each unit knows when the next one takes its place.
            long next = following;
            for (int s = states.Count - 1; s >= 0; s--)
            {
                DvdState state = states[s];
                long start = at + ((long)state.Start * DelayTicks);
                long end = state.End is int stop ? at + ((long)stop * DelayTicks)
                    : next != long.MaxValue ? next
                    : Math.Max(start, at) + duration;
                end = Math.Min(end, following);
                if (end > start)
                {
                    PictureSubtitleCue cue = new(new MediaTime(start, Clock), new MediaTime(end, Clock), state.Forced);
                    entries.Add(new PictureEntry(cue, new DvdPictureLook(unit.Data, state.Look, state.Forced, settings)));
                }

                next = start;
            }

            if (states.Count > 0)
            {
                following = at + ((long)states[0].Start * DelayTicks);
            }
        }

        entries.Reverse();
        return entries;
    }

    private sealed class DvdPictureLook(byte[] unit, DvdLook look, bool forced, VobSubIndex settings) : PictureLook
    {
        public override IReadOnlyList<SubtitlePicture> Draw(Size canvas, MediaContext context)
        {
            int width = Math.Min(look.Right + 1, canvas.Width) - look.Left, height = Math.Min(look.Bottom + 1, canvas.Height) - look.Top;
            if (width <= 0 || height <= 0 || !Fits(context, width, height))
            {
                return [];
            }

            Raster<Rgba8> pixels = Raster.Create<Rgba8>(width, height, context.Egami);
            if (!DvdSubtitleUnit.Draw(unit, look, settings.Palette, settings.Custom, pixels))
            {
                Warn(context, "A subtitle's picture ends early.");
            }

            return [new SubtitlePicture(new Point(look.Left, look.Top), pixels, forced)];
        }
    }
}
