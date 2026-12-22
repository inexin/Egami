using System.Text;

using Egami.Video.Containers;
using Egami.Video.Subtitles.Dvb;
using Egami.Video.Subtitles.Dvd;
using Egami.Video.Subtitles.Pgs;

namespace Egami.Video.Subtitles;

/// <summary>
/// Subtitles that are pictures, not text: Blu-ray presentation graphics (PGS), DVD subpictures (VobSub) and DVB subtitles,
/// from a media file's track, a <c>.sup</c> file or an <c>.idx</c> and <c>.sub</c> pair. The times are read at once; each picture stays
/// compressed until <see cref="Decode"/> draws it.
/// </summary>
/// <remarks>
/// <para>
/// A subtitle that changes while it shows (a fade, or colours that move) gives one cue for each of its looks. One that never
/// says when it goes lasts until the next one, or, for the last one, as long as its packet or 10 seconds; a DVB subtitle also
/// goes when its page's time-out passes. DVB text objects and 3D depth are not drawn, and <see cref="Decode"/> reads its
/// colours from the BT.601 tables every DVB stream has. Egami.Video.Drawing takes the PQ or HLG tables a UHD stream may add
/// when it draws into HDR video.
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
    private readonly PictureEntry[] _entries;
    private readonly MediaContext _context;

    private PictureSubtitles(string codecId, List<PictureEntry> entries, string? language, Size canvas, MediaContext context)
    {
        CodecId = codecId;
        Language = language;
        Canvas = canvas;
        _context = context;
        _entries = [.. entries];
        PictureSubtitleCue[] cues = new PictureSubtitleCue[_entries.Length];
        for (int i = 0; i < cues.Length; i++)
        {
            cues[i] = _entries[i].Cue;
        }

        Cues = Array.AsReadOnly(cues);
    }

    /// <summary>
    /// Gets the codec the subtitles come from: <see cref="CodecIds.Pgs"/>, <see cref="CodecIds.VobSub"/> or
    /// <see cref="CodecIds.DvbSubtitle"/>.
    /// </summary>
    public string CodecId { get; }

    /// <summary>Gets the language the file gives, or <see langword="null"/>.</summary>
    public string? Language { get; }

    /// <summary>
    /// Gets the size of the video the subtitles were placed on, which their positions count from: the disc's frame, not
    /// necessarily the size of a video cropped or resized since.
    /// </summary>
    public Size Canvas { get; }

    /// <summary>Gets the times of the subtitles, in order of their start.</summary>
    public IReadOnlyList<PictureSubtitleCue> Cues { get; }

    /// <summary>
    /// Gets whether a codec is a picture subtitle codec Egami.Video draws: <see cref="CodecIds.Pgs"/>,
    /// <see cref="CodecIds.VobSub"/> or <see cref="CodecIds.DvbSubtitle"/>.
    /// </summary>
    /// <param name="codecId">The codec id.</param>
    /// <returns>Whether <see cref="FromPackets"/> reads it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="codecId"/> is <see langword="null"/>.</exception>
    public static bool IsPictureCodec(string codecId)
    {
        ArgumentNullException.ThrowIfNull(codecId);
        return codecId is CodecIds.Pgs or CodecIds.VobSub or CodecIds.DvbSubtitle;
    }

    /// <summary>Reads a Blu-ray <c>.sup</c> file, or one language of a VobSub pair.</summary>
    /// <param name="path">The <c>.sup</c> file, the <c>.idx</c> file, or the <c>.sub</c> file beside it.</param>
    /// <param name="track">Which of the languages the <c>.idx</c> file lists, from 0. A <c>.sup</c> file holds one.</param>
    /// <param name="context">The limits and where warnings go, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>The subtitles.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The file has no language <paramref name="track"/>.</exception>
    /// <exception cref="FileNotFoundException">The file, or one of the pair, is missing.</exception>
    /// <exception cref="CorruptDataException">
    /// The file holds no subtitles, a <c>.sup</c> file is not a Blu-ray one, or an <c>.idx</c> file is too long.
    /// </exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/PictureSubtitles.cs" region="picture-subtitles"/>
    /// </example>
    public static PictureSubtitles Load(string path, int track = 0, MediaContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentOutOfRangeException.ThrowIfNegative(track);
        context ??= MediaContext.Default;
        return Path.GetExtension(path).Equals(".sup", StringComparison.OrdinalIgnoreCase)
            ? LoadSup(path, track, context)
            : LoadVobSub(path, track, context);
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
        return track.CodecId switch
        {
            CodecIds.Pgs => FromPgs(track, packets, context),
            CodecIds.VobSub => FromVobSub(track, packets, context),
            _ => FromDvb(track, packets, context),
        };
    }

    /// <summary>Draws a subtitle.</summary>
    /// <param name="index">Which of <see cref="Cues"/>.</param>
    /// <returns>
    /// The pictures, which the caller disposes: one for a DVD subtitle, one for each object a Blu-ray subtitle shows or region
    /// a DVB one does, or none when nothing of it is on the canvas.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not a cue's.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/PictureSubtitles.cs" region="picture-subtitles"/>
    /// </example>
    public IReadOnlyList<SubtitlePicture> Decode(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _entries.Length);
        return _entries[index].Look.Draw(Canvas, _context);
    }

    /// <summary>
    /// Draws a subtitle with the colours the stream sends for HDR video of a transfer, 16 (PQ) or 18 (HLG), for
    /// Egami.Video.Drawing; <see langword="null"/> when it sends none.
    /// </summary>
    internal IReadOnlyList<HdrSubtitlePicture>? DecodeHdr(int index, int transfer) => _entries[index].Look.DrawHdr(Canvas, _context, transfer);

    private static PictureSubtitles LoadSup(string path, int track, MediaContext context)
    {
        if (track > 0)
        {
            throw new ArgumentOutOfRangeException(nameof(track), track, "A .sup file has 1 subtitle track.");
        }

        PgsStream stream = new(context, null);
        using (FileStream file = File.OpenRead(path))
        {
            // A DVD subpicture dump also uses the extension; its blocks start with "SP".
            if (file.ReadByte() != 'P' || file.ReadByte() != 'G')
            {
                throw new CorruptDataException("PGS", 0, "The file is not a Blu-ray .sup file.");
            }

            file.Position = 0;
            stream.ReadFile(file);
        }

        if (stream.Canvas.Width == 0)
        {
            throw new CorruptDataException("PGS", 0, "The .sup file holds no subtitles.");
        }

        return new PictureSubtitles(CodecIds.Pgs, stream.Finish(), null, stream.Canvas, context);
    }

    private static PictureSubtitles LoadVobSub(string path, int track, MediaContext context)
    {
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
        List<DvdPacket> units = new(chosen.Entries.Count);
        using (FileStream data = File.OpenRead(dataPath))
        {
            byte[] buffer = new byte[1 << 16];
            foreach (VobSubEntry entry in chosen.Entries)
            {
                if (VobSubStream.ReadUnit(data, entry.Position, chosen.Stream, buffer) is byte[] unit)
                {
                    units.Add(new DvdPacket(new MediaTime(entry.Milliseconds * 90, new Rational(1, 90_000)), null, unit));
                }
                else
                {
                    PictureLook.Warn(context, $"No subtitle at position {entry.Position} of the .sub file.");
                }
            }
        }

        return Dvd(index, units, chosen.Language, null, context);
    }

    private static PictureSubtitles FromVobSub(TrackInfo track, IEnumerable<EncodedPacket> packets, MediaContext context)
    {
        VobSubIndex settings = VobSubIndex.Parse(Encoding.UTF8.GetString(track.CodecPrivate.Span), 0);
        List<DvdPacket> units = [];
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
            units.Add(new DvdPacket(packet.Timestamp, duration, packet.Data.ToArray()));
        }

        if (!settings.HasPalette)
        {
            PictureLook.Warn(context, "The subtitle track has no palette; it is drawn in greys.", track.Number);
        }

        return Dvd(settings, units, track.Language, track.Number, context);
    }

    private static PictureSubtitles Dvd(VobSubIndex settings, List<DvdPacket> units, string? language, int? trackNumber, MediaContext context)
    {
        // Without a size line, a DVD's PAL frame, which also holds an NTSC one.
        Size canvas = new(settings.Width > 0 ? settings.Width : 720, settings.Height > 0 ? settings.Height : 576);
        return new PictureSubtitles(CodecIds.VobSub, DvdSubtitles.Read(units, settings, trackNumber, context), language, canvas, context);
    }

    private static PictureSubtitles FromPgs(TrackInfo track, IEnumerable<EncodedPacket> packets, MediaContext context)
    {
        PgsStream stream = new(context, track.Number);
        MediaTime? duration = null;
        long count = 0;
        foreach (EncodedPacket packet in packets)
        {
            if (packet.TrackNumber != track.Number)
            {
                continue;
            }

            if (count++ >= context.Limits.MaxIndexEntries)
            {
                break;
            }

            duration = packet.Duration;
            stream.Read(packet.Data.Span, packet.Timestamp);
        }

        List<PictureEntry> entries = stream.Finish(duration);
        Size canvas = stream.Canvas.Width > 0 ? stream.Canvas : new Size(1920, 1080);
        return new PictureSubtitles(CodecIds.Pgs, entries, track.Language, canvas, context);
    }

    private static PictureSubtitles FromDvb(TrackInfo track, IEnumerable<EncodedPacket> packets, MediaContext context)
    {
        DvbStream stream = new(context, track.Number, track.CodecPrivate.Span);
        long count = 0;
        foreach (EncodedPacket packet in packets)
        {
            if (packet.TrackNumber != track.Number)
            {
                continue;
            }

            if (count++ >= context.Limits.MaxIndexEntries)
            {
                break;
            }

            stream.Read(packet.Data.Span, packet.Timestamp);
        }

        List<PictureEntry> entries = stream.Finish();
        return new PictureSubtitles(CodecIds.DvbSubtitle, entries, track.Language, stream.Canvas, context);
    }

    private static void CheckCodec(TrackInfo track)
    {
        if (!IsPictureCodec(track.CodecId))
        {
            throw new NotSupportedException($"Track {track.Number} has codec '{track.CodecId}', which is not a picture subtitle codec Egami.Video draws.");
        }
    }
}
