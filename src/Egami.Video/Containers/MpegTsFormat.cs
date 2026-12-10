using Egami.Video.Containers.MpegTs;

namespace Egami.Video.Containers;

/// <summary>
/// MPEG transport streams (.ts, .m2ts, .mts; ITU-T H.222.0 | ISO/IEC 13818-1): what broadcast TV, recorders, camcorders and
/// Blu-ray discs store. Reading only. 188-byte packets, 192-byte M2TS packets (a 4-byte arrival stamp before each) and 204-byte
/// packets (with 16 bytes of Reed-Solomon parity) are read, and the reader finds its place again after damaged bytes.
/// </summary>
/// <remarks>
/// <para>
/// One program is read: <see cref="ProgramNumber"/>, or else the first program in the file's program association table that
/// has video, or else its first program. Other programs' streams are not listed. H.264, HEVC, AAC (ADTS), MPEG audio, AC-3 and
/// Blu-ray LPCM streams become tracks, in the order the program map table lists them, with their language from its ISO 639
/// descriptor. MPEG-1 and MPEG-2 video, E-AC-3, DTS, TrueHD, AAC in LATM, DVB subtitles, teletext and PGS are listed too and
/// passed through without a decoder; other streams are left out with a "ts-stream-unsupported" <see cref="MediaWarning"/>.
/// </para>
/// <para>
/// Video packets are one access unit each, in Annex B form as raw .h264 and .h265 files give them; keyframes are H.264 IDR and
/// recovery-point pictures and HEVC IRAP pictures. Audio packets are one frame each, AAC without its ADTS header, as MP4 and
/// Matroska store it. Timestamps are in 90 kHz ticks and start at zero: the program's first presentation time is subtracted,
/// 33-bit wraps are unwrapped and jumps are stitched ("ts-discontinuity"), and the original start goes in the "start_time"
/// tag, in seconds. Where a continuity counter skips ("ts-continuity"), video keeps the access unit gathered so far, as
/// FFmpeg does, and audio its whole frames.
/// </para>
/// <para>
/// Seeking bisects the file by the track's timestamps, then reads on to the last keyframe at or before the time; where the
/// timestamps fall (a splice), it reads forward from the start instead. The duration, for a stream that can seek, comes from the
/// last timestamps near the end of the file.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-mpegts"/>
/// </example>
public sealed class MpegTsFormat : ContainerFormat
{
    /// <summary>Gets the MPEG-TS format, which reads the first program with video.</summary>
    public static MpegTsFormat Instance { get; } = new();

    /// <inheritdoc/>
    public override string Name => "MPEG-TS";

    /// <inheritdoc/>
    public override IReadOnlyList<string> Extensions { get; } = [".ts", ".m2ts", ".mts", ".m2t", ".tp"];

    /// <inheritdoc/>
    public override int SignatureLength => 8 * 204;

    /// <summary>
    /// Gets the program_number of the program to read, or <see langword="null"/> (the default) for the first program in the
    /// program association table that has video, or else its first program. Opening a file without this program throws
    /// <see cref="UnsupportedFormatException"/>.
    /// </summary>
    public int? ProgramNumber { get; init; }

    /// <summary>
    /// Returns whether the data holds transport stream packets: at least three sync bytes (0x47) 188, 192 or 204 bytes apart,
    /// within the first packet's length, and every further one the header holds.
    /// </summary>
    /// <param name="header">The leading bytes.</param>
    /// <returns>Whether the format matches.</returns>
    public override bool IsMatch(ReadOnlySpan<byte> header) => TsSync.Find(header, 3, out _, out _);

    /// <inheritdoc/>
    public override IDemuxer OpenDemuxer(Stream stream, MediaContext context, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(context);
        return new MpegTsDemuxer(stream, context, leaveOpen, ProgramNumber);
    }
}
