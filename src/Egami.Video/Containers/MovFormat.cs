using Egami.Video.Containers.Mp4;

namespace Egami.Video.Containers;

/// <summary>
/// QuickTime movies (Apple's QuickTime File Format): .mov and .qt files. Reading is <see cref="Mp4Format"/>'s, so a .mov reads
/// exactly as it does there. Writing makes a QuickTime movie rather than ISO MP4: the qt brand, QuickTime's handler, sound and
/// video descriptions, and the uncompressed layouts editing applications use. Registered ahead of <see cref="Mp4Format"/> in
/// <see cref="MediaContext.Default"/>, so a .mov output is QuickTime; <see cref="Mp4Format"/> chosen by name still writes MP4.
/// A movie with a compressed header (cmov) reads as any other. A reference movie, which only points to other movies, lists them
/// in <see cref="MediaInfo.ReferenceMovies"/>, or opens one through <see cref="OpenReference"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-mov"/>
/// </example>
public sealed class MovFormat : ContainerFormat
{
    /// <summary>Gets the QuickTime format, which writes moov before the media.</summary>
    public static MovFormat Instance { get; } = new();

    /// <inheritdoc/>
    public override string Name => "QuickTime";

    /// <inheritdoc/>
    public override IReadOnlyList<string> Extensions { get; } = [".mov", ".qt"];

    /// <inheritdoc/>
    public override int SignatureLength => Mp4Format.Instance.SignatureLength;

    /// <summary>
    /// Gets whether writers put moov after the media. By default moov comes first, so the movie plays while it downloads: on a
    /// stream that can seek and read, the media is written in place and moved forward at the end, else it waits in a temporary
    /// file. With moov at the end the media goes straight to the output, which must be able to seek.
    /// </summary>
    public bool MoovAtEnd { get; init; }

    /// <summary>
    /// Gets the start timecode of the timecode (tmcd) track writers add, as SMPTE text: "HH:MM:SS:FF", such as "01:00:00:00",
    /// or with ";" (or ".") before the frames, such as "01:00:00;00", for drop-frame timecode at 29.97 or 59.94 frames a
    /// second. The track counts at the first video track's frame rate and runs as long as it; the video track refers to it, so
    /// players and editing applications show it. It takes the place of timecode tracks among the tracks given, which keep their
    /// track number and get this timecode. <see langword="null"/> (the default) adds none and writes timecode tracks read from
    /// QuickTime or MP4 back with their own timecode. <see cref="MediaInfo.Timecode"/> reads it back.
    /// </summary>
    /// <exception cref="ArgumentException">The text is not a timecode in that form, or has hours above 23, or minutes or seconds above 59.</exception>
    public string? StartTimecode
    {
        get;
        init
        {
            if (value is not null)
            {
                _ = MovTimecode.Parse(value, nameof(StartTimecode));
            }

            field = value;
        }
    }

    /// <summary>
    /// Gets the callback that opens a movie a reference movie points to, or <see langword="null"/> (the default) to list the
    /// alternatives in <see cref="MediaInfo.ReferenceMovies"/> and open none. It is asked for one alternative after another,
    /// best first, until it returns a stream that opens as media with at least one track; that movie is then what was opened,
    /// its packets and <see cref="MediaInfo"/>. Return <see langword="null"/> to pass an alternative over. The reader disposes
    /// the stream. A reference movie may point to another: at most 8 deep and 64 calls in one open. When none opens, the
    /// reference movie itself is what was opened, with no tracks and a "mov-reference-unresolved" <see cref="MediaWarning"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The URL comes from the file: check it before opening anything, so a file cannot name a path or a server of its choice.
    /// </para>
    /// <para>
    /// The synchronous calls wait for the returned task. <see cref="MediaFile.OpenDemuxerAsync(string, MediaContext?, CancellationToken)"/>
    /// and the other asynchronous calls, on a path, a stream or a URI, await it, with their token.
    /// </para>
    /// <para>
    /// Only this format follows references. An <see cref="Mp4Format"/> registered ahead of it, for
    /// <see cref="Mp4Format.IgnoreEditLists"/> say, reads .mov files in its place and only lists the alternatives.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-reference-movie"/>
    /// </example>
    public Func<ReferenceMovie, CancellationToken, Task<Stream?>>? OpenReference { get; init; }

    /// <inheritdoc/>
    public override bool CanMux => true;

    /// <inheritdoc/>
    public override bool IsMatch(ReadOnlySpan<byte> header) => Mp4Format.Instance.IsMatch(header);

    /// <inheritdoc/>
    public override IDemuxer OpenDemuxer(Stream stream, MediaContext context, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(context);
        CancellationToken cancellation = MediaSource.CancellationOf(stream);
        IDemuxer movie = Mp4Format.Instance.OpenDemuxer(stream, context, leaveOpen);
        ValueTask<IDemuxer> followed = FollowAsync(movie, context, async: false, keepToken: false, cancellation);
        return followed.IsCompleted ? followed.Result : followed.AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Returns <paramref name="movie"/>, or, when it is a reference movie and <see cref="OpenReference"/> is set, the movie it
    /// leads to, having disposed it. A failure disposes it too.
    /// </summary>
    internal ValueTask<IDemuxer> FollowAsync(IDemuxer movie, MediaContext context, bool async, bool keepToken, CancellationToken cancellationToken) =>
        OpenReference is { } resolver && movie.Info.ReferenceMovies.Count > 0
            ? new ReferenceFollower(resolver, context, async, keepToken, cancellationToken).FollowAsync(movie)
            : new(movie);

    /// <summary>
    /// Creates a muxer that writes a QuickTime movie: ftyp with the qt brand, moov, a wide atom and one mdat; QuickTime media and
    /// data handlers (mhlr and dhlr); sound descriptions of version 0, 1 or 2 (PCM as sowt, twos, raw, in24, in32, fl32, fl64 or
    /// lpcm; AAC, MP3 and ALAC with their setup in a wave atom; AC-3 and E-AC-3 with dac3 and dec3) with a chan layout; video
    /// descriptions with colr (nclc), fiel, pasp and, for uncompressed video, clap. Holds H.264 and HEVC (Annex B packets, as
    /// transport streams and raw files give them, are made length-prefixed with an avcC or hvcC record), AC-3, E-AC-3, Motion JPEG (as jpeg, or as the mjpa, dmb1 or AVDJ a QuickTime
    /// track was read with), uncompressed 4:2:2 (2vuy from 8-bit and v210 from 10-bit packets) and RGB (raw), AAC, MP3, ALAC,
    /// PCM, mov_text (tx3g on a subtitle track), and tracks read from MP4 or QuickTime with any other codec, whose sample
    /// descriptions are written back byte for byte, as are those of uncompressed tracks read from QuickTime. Chapters, cover art,
    /// tags, rotation and edit lists are written as <see cref="Mp4Format"/> writes them. There is no fragmented QuickTime: on an
    /// output that cannot seek and read back, the media waits in a temporary file.
    /// </summary>
    /// <param name="stream">Where to write.</param>
    /// <param name="tracks">The tracks.</param>
    /// <param name="metadata">The tags, chapters and cover art.</param>
    /// <param name="context">The context.</param>
    /// <param name="leaveOpen">Whether disposing the muxer leaves the stream open.</param>
    /// <returns>The muxer.</returns>
    /// <exception cref="NotSupportedException">
    /// QuickTime cannot hold one of the tracks (AV1, VP9, VP8, FFV1, Opus, FLAC, Vorbis and the rest: the message names MP4 or
    /// Matroska instead), or <see cref="MoovAtEnd"/> is set and the stream cannot seek, or <see cref="StartTimecode"/> is set
    /// and there is no video track with a known <see cref="VideoTrackInfo.FrameRate"/> to count it at.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <see cref="StartTimecode"/> does not exist at the video's frame rate: a frame past the last of a second, drop frame at a
    /// rate other than 29.97 or 59.94, or a frame number drop-frame timecode skips.
    /// </exception>
    public override IMuxer CreateMuxer(Stream stream, IReadOnlyList<TrackInfo> tracks, MediaMetadata metadata, MediaContext context, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(context);
        return new Mp4Muxer(stream, tracks, metadata, context, leaveOpen, MoovAtEnd, quickTime: true, StartTimecode);
    }
}
