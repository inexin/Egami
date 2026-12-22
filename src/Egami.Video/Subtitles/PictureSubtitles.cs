using System.Text;

using Egami.Pixels;
using Egami.Video.Containers;
using Egami.Video.Subtitles.Dvd;

namespace Egami.Video.Subtitles;

/// <summary>
/// Subtitles that are pictures, not text: DVD subpictures (VobSub), from a media file's track or an <c>.idx</c> and
/// <c>.sub</c> pair. The times are read at once; each picture stays compressed until <see cref="Decode"/> draws it.
/// </summary>
/// <remarks>
/// <para>
/// A DVD subtitle that changes while it shows (a fade, or colours that move) gives one cue for each of its looks. A subtitle
/// that never says when it goes lasts until the next one, or, for the last one, as long as its packet or 10 seconds.
/// </para>
/// <para>
/// Damaged subtitles are reported through <see cref="MediaContext.Warnings"/> and what can be read of them is kept. Instances
/// do not change and can be shared between threads.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/PictureSubtitles.cs" region="picture-subtitles"/>
/// </example>
public sealed class PictureSubtitles
{
    private const int DelayTicks = 1024;
    private static readonly Rational Clock = new(1, 90_000);

    private readonly VobSubIndex _settings;
    private readonly Entry[] _entries;
    private readonly MediaContext _context;

    private PictureSubtitles(VobSubIndex settings, List<Unit> units, string? language, int width, int height, int? trackNumber, MediaContext context)
    {
        _settings = settings;
        _context = context;
        Language = language;
        Canvas = new Size(width, height);
        _entries = Entries(units, trackNumber, context);
        PictureSubtitleCue[] cues = new PictureSubtitleCue[_entries.Length];
        for (int i = 0; i < cues.Length; i++)
        {
            cues[i] = _entries[i].Cue;
        }

        Cues = Array.AsReadOnly(cues);
    }

    /// <summary>Gets the codec the subtitles come from, such as <see cref="CodecIds.VobSub"/>.</summary>
    public string CodecId { get; } = CodecIds.VobSub;

    /// <summary>Gets the language the file gives, or <see langword="null"/>.</summary>
    public string? Language { get; }

    /// <summary>
    /// Gets the size of the video the subtitles were placed on, which their positions count from: the disc's frame, not
    /// necessarily the size of a video cropped or resized since.
    /// </summary>
    public Size Canvas { get; }

    /// <summary>Gets the times of the subtitles, in order of their start.</summary>
    public IReadOnlyList<PictureSubtitleCue> Cues { get; }

    /// <summary>Gets whether a codec is a picture subtitle codec Egami.Video draws: <see cref="CodecIds.VobSub"/>.</summary>
    /// <param name="codecId">The codec id.</param>
    /// <returns>Whether <see cref="FromPackets"/> reads it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="codecId"/> is <see langword="null"/>.</exception>
    public static bool IsPictureCodec(string codecId)
    {
        ArgumentNullException.ThrowIfNull(codecId);
        return codecId == CodecIds.VobSub;
    }

    /// <summary>Reads one language of a VobSub pair.</summary>
    /// <param name="path">The <c>.idx</c> file, or the <c>.sub</c> file beside it.</param>
    /// <param name="track">Which of the languages the <c>.idx</c> file lists, from 0.</param>
    /// <param name="context">The limits and where warnings go, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>The subtitles.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The file has no language <paramref name="track"/>.</exception>
    /// <exception cref="FileNotFoundException">One of the two files is missing.</exception>
    /// <exception cref="CorruptDataException">The <c>.idx</c> file lists no subtitles or is too long.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/PictureSubtitles.cs" region="picture-subtitles"/>
    /// </example>
    public static PictureSubtitles Load(string path, int track = 0, MediaContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentOutOfRangeException.ThrowIfNegative(track);
        context ??= MediaContext.Default;

        string indexPath = Path.ChangeExtension(path, ".idx"), dataPath = Path.ChangeExtension(path, ".sub");
        VobSubIndex index;
        using (FileStream file = File.OpenRead(indexPath))
        {
            if (file.Length > context.Limits.MaxHeaderBytes)
            {
                throw new CorruptDataException("VobSub", 0, $"The .idx file is over {context.Limits.MaxHeaderBytes} bytes.");
            }

            using StreamReader reader = new(file, Encoding.UTF8);
            index = VobSubIndex.Parse(reader.ReadToEnd(), context.Limits.MaxIndexEntries);
        }

        if (index.Tracks.Count == 0)
        {
            throw new CorruptDataException("VobSub", 0, "The .idx file lists no subtitles.");
        }

        if (track >= index.Tracks.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(track), track, $"The file has {index.Tracks.Count} subtitle track{(index.Tracks.Count == 1 ? "" : "s")}.");
        }

        VobSubTrack chosen = index.Tracks[track];
        List<Unit> units = new(chosen.Entries.Count);
        using (FileStream data = File.OpenRead(dataPath))
        {
            byte[] buffer = new byte[1 << 16];
            foreach (VobSubEntry entry in chosen.Entries)
            {
                if (VobSubStream.ReadUnit(data, entry.Position, chosen.Stream, buffer) is byte[] unit)
                {
                    units.Add(new Unit(new MediaTime(entry.Milliseconds * 90, Clock), null, unit));
                }
                else
                {
                    Warn(context, $"No subtitle at position {entry.Position} of the .sub file.", null);
                }
            }
        }

        return Create(index, units, chosen.Language, 0, 0, null, context);
    }

    /// <summary>
    /// Reads a picture subtitle track from a demuxer: the packets from where the demuxer is to the end of the file. Packets of
    /// other tracks are read past and disposed.
    /// </summary>
    /// <param name="demuxer">The demuxer.</param>
    /// <param name="track">The subtitle track, one of <see cref="IDemuxer.Tracks"/>.</param>
    /// <param name="context">The limits and where warnings go, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>The subtitles.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="demuxer"/> or <paramref name="track"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">The track's codec is not a picture subtitle codec: see <see cref="IsPictureCodec"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/PictureSubtitles.cs" region="picture-subtitles-track"/>
    /// </example>
    public static PictureSubtitles ReadTrack(IDemuxer demuxer, TrackInfo track, MediaContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(demuxer);
        ArgumentNullException.ThrowIfNull(track);
        CheckCodec(track);

        IEnumerable<EncodedPacket> Packets()
        {
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    yield return packet;
                }
            }
        }

        return FromPackets(track, Packets(), context);
    }

    /// <summary>Reads a picture subtitle track from its packets; packets of other tracks are skipped.</summary>
    /// <param name="track">The subtitle track.</param>
    /// <param name="packets">The packets, in file order. Their data is copied.</param>
    /// <param name="context">The limits and where warnings go, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>The subtitles.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="track"/> or <paramref name="packets"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">The track's codec is not a picture subtitle codec.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/PictureSubtitles.cs" region="picture-subtitles-track"/>
    /// </example>
    public static PictureSubtitles FromPackets(TrackInfo track, IEnumerable<EncodedPacket> packets, MediaContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(packets);
        CheckCodec(track);
        context ??= MediaContext.Default;

        VobSubIndex settings = VobSubIndex.Parse(Encoding.UTF8.GetString(track.CodecPrivate.Span), 0);
        List<Unit> units = [];
        foreach (EncodedPacket packet in packets)
        {
            if (packet.TrackNumber != track.Number)
            {
                continue;
            }

            if (units.Count >= context.Limits.MaxIndexEntries)
            {
                break;
            }

            MediaTime? duration = packet.Duration is { } d && d > MediaTime.Zero ? d : null;
            units.Add(new Unit(packet.Timestamp, duration, packet.Data.ToArray()));
        }

        if (!settings.HasPalette)
        {
            Warn(context, "The subtitle track has no palette; it is drawn in greys.", track.Number);
        }

        return Create(settings, units, track.Language, 0, 0, track.Number, context);
    }

    /// <summary>Draws a subtitle.</summary>
    /// <param name="index">Which of <see cref="Cues"/>.</param>
    /// <returns>The pictures, which the caller disposes: one for a DVD subtitle, or none when it has no visible area.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not a cue's.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/PictureSubtitles.cs" region="picture-subtitles"/>
    /// </example>
    public IReadOnlyList<SubtitlePicture> Decode(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _entries.Length);
        Entry entry = _entries[index];
        DvdLook look = entry.Look;
        int width = Math.Min(look.Right + 1, Canvas.Width) - look.Left, height = Math.Min(look.Bottom + 1, Canvas.Height) - look.Top;
        if (width <= 0 || height <= 0)
        {
            return [];
        }

        if ((long)width * height > _context.Egami.Limits.MaxPixels)
        {
            Warn(_context, $"A {width}x{height} subtitle is over the pixel limit and is not drawn.", null);
            return [];
        }

        Raster<Rgba8> pixels = Raster.Create<Rgba8>(width, height, _context.Egami);
        if (!DvdSubtitleUnit.Draw(entry.Data, look, _settings.Palette, _settings.Custom, pixels))
        {
            Warn(_context, "A subtitle's picture ends early.", null);
        }

        return [new SubtitlePicture(new Point(look.Left, look.Top), pixels)];
    }

    private static void CheckCodec(TrackInfo track)
    {
        if (!IsPictureCodec(track.CodecId))
        {
            throw new NotSupportedException($"Track {track.Number} has codec '{track.CodecId}', which is not a picture subtitle codec Egami.Video draws.");
        }
    }

    private static PictureSubtitles Create(
        VobSubIndex settings, List<Unit> units, string? language, int width, int height, int? trackNumber, MediaContext context)
    {
        // Without a size line, a DVD's PAL frame, which also holds an NTSC one.
        width = settings.Width > 0 ? settings.Width : width > 0 ? width : 720;
        height = settings.Height > 0 ? settings.Height : height > 0 ? height : 576;
        return new PictureSubtitles(settings, units, language, width, height, trackNumber, context);
    }

    /// <summary>Turns the units into cues: each look of each unit, ended by the next unit where it says nothing itself.</summary>
    private static Entry[] Entries(List<Unit> units, int? trackNumber, MediaContext context)
    {
        // A stable sort: packets come in order, but an .idx file's delays can move them.
        Unit[] ordered = [.. units.OrderBy(u => u.Time)];
        List<Entry> entries = new(ordered.Length);
        List<DvdState> states = [];
        long following = long.MaxValue;
        for (int i = ordered.Length - 1; i >= 0; i--)
        {
            Unit unit = ordered[i];
            states.Clear();
            bool valid = DvdSubtitleUnit.ReadStates(unit.Data, states);
            if (!valid || DvdSubtitleUnit.DeclaredSize(unit.Data) > unit.Data.Length)
            {
                Warn(context, "A damaged subtitle was read in part.", trackNumber);
            }

            long at, duration;
            try
            {
                at = unit.Time.Rescale(Clock).Ticks;
                duration = unit.Duration?.Rescale(Clock).Ticks ?? 10 * 90_000;
            }
            catch (OverflowException)
            {
                continue;
            }

            if (Math.Abs(at) > 1L << 60 || duration > 1L << 60)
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
                    entries.Add(new Entry(cue, state.Look, unit.Data));
                }

                next = start;
            }

            if (states.Count > 0)
            {
                following = at + ((long)states[0].Start * DelayTicks);
            }
        }

        entries.Reverse();
        return [.. entries];
    }

    private static void Warn(MediaContext context, string message, int? trackNumber) =>
        context.Warnings?.Invoke(new MediaWarning("subtitle-corrupt", message, trackNumber));

    private readonly record struct Unit(MediaTime Time, MediaTime? Duration, byte[] Data);

    private readonly record struct Entry(PictureSubtitleCue Cue, DvdLook Look, byte[] Data);
}
