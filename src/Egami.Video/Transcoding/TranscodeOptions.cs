using Egami.Metadata;
using Egami.Operations;
using Egami.Video.Audio;

namespace Egami.Video;

/// <summary>
/// How <see cref="MediaFile.Transcode(Stream, IReadOnlyList{TranscodeOutput}, TranscodeOptions?, MediaContext?, bool, CancellationToken)"/>
/// treats the whole job: the audio, the orientation, HDR, the tracks used and progress.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-transcode-outputs"/>
/// </example>
public sealed record TranscodeOptions
{
    /// <summary>Gets what happens to the audio in each video output. Default <see cref="TranscodeAudio.BrowserSafe"/>.</summary>
    public TranscodeAudio Audio { get; init; } = TranscodeAudio.BrowserSafe;

    /// <summary>
    /// Gets the codec <see cref="TranscodeAudio.Encode"/> encodes with, or <see langword="null"/> for the output container's
    /// usual one: AAC in MP4 and QuickTime, Opus in WebM, FLAC elsewhere.
    /// </summary>
    public AudioCodec? AudioCodec { get; init; }

    /// <summary>Gets the audio codec's compression level, or <see langword="null"/> for its default.</summary>
    public int? AudioLevel { get; init; }

    /// <summary>Gets how turned video, such as a phone's sideways video, is written. Default <see cref="TranscodeOrientation.Flag"/>.</summary>
    public TranscodeOrientation Orientation { get; init; } = TranscodeOrientation.Flag;

    /// <summary>
    /// Gets whether PQ and HLG frames are tone mapped to 8-bit SDR BT.709 with <see cref="YuvRaster.ToneMap"/> before every output.
    /// Default <see langword="true"/>; with <see langword="false"/> they are encoded as they are, which suits a codec that takes
    /// 10 bits, such as HEVC Main 10.
    /// </summary>
    public bool ToneMapHdr { get; init; } = true;

    /// <summary>
    /// Gets which input tracks may be used, or <see langword="null"/> for all: the first video track passed is decoded and the
    /// first audio track passed is copied or encoded.
    /// </summary>
    public Func<TrackInfo, bool>? Tracks { get; init; }

    /// <summary>
    /// Gets where the job reports, or <see langword="null"/>: one stream of <see cref="MediaProgress"/> for the whole job, on its
    /// thread, about every 250 ms. <see cref="MediaProgress.Frames"/> counts decoded frames, and
    /// <see cref="MediaProgress.Packets"/> and <see cref="MediaProgress.BytesWritten"/> sum the outputs.
    /// </summary>
    public IProgress<MediaProgress>? Progress { get; init; }
}

/// <summary>What <see cref="MediaFile.Transcode(Stream, IReadOnlyList{TranscodeOutput}, TranscodeOptions?, MediaContext?, bool, CancellationToken)"/> does with the audio.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-transcode-outputs"/>
/// </example>
public enum TranscodeAudio
{
    /// <summary>
    /// Copies the audio packets as they are where the output container's browsers play the codec (AAC and MP3 in MP4 and
    /// QuickTime, Opus and Vorbis in WebM), and encodes the rest: AAC in MP4 and QuickTime, Opus in WebM. Other containers copy.
    /// </summary>
    BrowserSafe,

    /// <summary>Copies the audio packets as they are; an output container that cannot hold the codec throws <see cref="NotSupportedException"/>.</summary>
    Copy,

    /// <summary>Decodes the audio once and encodes it with <see cref="TranscodeOptions.AudioCodec"/> for every video output.</summary>
    Encode,

    /// <summary>Writes no audio.</summary>
    Drop,
}

/// <summary>How <see cref="MediaFile.Transcode(Stream, IReadOnlyList{TranscodeOutput}, TranscodeOptions?, MediaContext?, bool, CancellationToken)"/> writes turned video.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-transcode-outputs"/>
/// </example>
public enum TranscodeOrientation
{
    /// <summary>
    /// Codes the frames as stored and writes the source's orientation as the track's display matrix, in MP4 and QuickTime
    /// outputs. Other containers have no display matrix, so their frames are turned upright instead. Stills are always upright.
    /// </summary>
    Flag,

    /// <summary>Turns the frames upright on the planes (<see cref="YuvRaster.AutoOrient(ImageOrientation)"/>) for every output.</summary>
    Upright,
}

/// <summary>What a <see cref="TranscodeOutput"/> writes.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-transcode-outputs"/>
/// </example>
public enum TranscodeOutputKind
{
    /// <summary>A video file, with the audio <see cref="TranscodeOptions.Audio"/> asks for.</summary>
    Video,

    /// <summary>One frame saved as an image, such as a poster.</summary>
    Still,
}

/// <summary>
/// One thing <see cref="MediaFile.Transcode(Stream, IReadOnlyList{TranscodeOutput}, TranscodeOptions?, MediaContext?, bool, CancellationToken)"/>
/// writes from the decoded frames: a video at a size, or a still image. Make one with <see cref="Video"/> or <see cref="Still"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-transcode-outputs"/>
/// </example>
public sealed record TranscodeOutput
{
    private TranscodeOutput(TranscodeOutputKind kind, Stream output, string format, int divisibleBy)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(format);
        (Kind, Output, Format, DivisibleBy) = (kind, output, format, divisibleBy);
    }

    /// <summary>Gets what the output writes.</summary>
    public TranscodeOutputKind Kind { get; }

    /// <summary>Gets where the output is written; it may be a stream that cannot seek, such as an upload.</summary>
    public Stream Output { get; }

    /// <summary>Gets the container ("mp4", "webm", "mkv" and so on) for a video, or the image format ("png", "jpg" and so on) for a still.</summary>
    public string Format { get; }

    /// <summary>
    /// Gets the video codec and its settings: quality, effort, lookahead and so on. The job sets the frame rate, audio, other
    /// tracks, orientation, progress, duration and cancellation itself; <see cref="VideoWriterOptions.FrameRate"/> must be left at
    /// its default, as the source's timestamps are kept. Unused by a still.
    /// </summary>
    public VideoWriterOptions VideoOptions { get; init; } = new();

    /// <summary>
    /// Gets the widest the picture may be, as shown (after turning), or <see langword="null"/> for no limit. The picture is fitted
    /// inside <see cref="MaxWidth"/> and <see cref="MaxHeight"/> with its aspect ratio kept, and never enlarged.
    /// </summary>
    public int? MaxWidth { get; init; }

    /// <summary>Gets the tallest the picture may be, as shown, or <see langword="null"/> for no limit.</summary>
    public int? MaxHeight { get; init; }

    /// <summary>Gets what both sides are a multiple of: 2 for a video, which 4:2:0 H.264 and HEVC need, and 1 for a still.</summary>
    public int DivisibleBy { get; init; }

    /// <summary>Gets the filter that scales the planes. Default <see cref="ResampleFilter.Bicubic"/>.</summary>
    public ResampleFilter Filter { get; init; } = ResampleFilter.Bicubic;

    /// <summary>Gets, for a still, the time of the frame saved: the first frame at or after it, or the last frame when the video ends before it.</summary>
    public MediaTime StillAt { get; init; }

    /// <summary>Gets whether the job leaves <see cref="Output"/> open when it ends.</summary>
    public bool LeaveOpen { get; init; }

    /// <summary>Makes a video output.</summary>
    /// <param name="output">Where to write; it may be a stream that cannot seek.</param>
    /// <param name="format">The container: "mp4", "webm", "mkv" and so on.</param>
    /// <param name="options">The codec and its settings, or <see langword="null"/> for <see cref="VideoWriterOptions"/>' defaults (Motion JPEG).</param>
    /// <param name="maxWidth">The widest the picture may be, as shown, or <see langword="null"/>.</param>
    /// <param name="maxHeight">The tallest the picture may be, as shown, or <see langword="null"/>.</param>
    /// <param name="leaveOpen">Whether the job leaves <paramref name="output"/> open.</param>
    /// <returns>The output.</returns>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-transcode-outputs"/>
    /// </example>
    public static TranscodeOutput Video(Stream output, string format, VideoWriterOptions? options = null, int? maxWidth = null, int? maxHeight = null, bool leaveOpen = false) =>
        new(TranscodeOutputKind.Video, output, format, 2) { VideoOptions = options ?? new(), MaxWidth = maxWidth, MaxHeight = maxHeight, LeaveOpen = leaveOpen };

    /// <summary>Makes a still output, such as a poster: one frame, turned upright, saved with <see cref="Raster.Save(Stream, string, Formats.WriterOptions?)"/>.</summary>
    /// <param name="output">Where to write.</param>
    /// <param name="imageFormat">The image format: "png", "jpg", "webp" and so on.</param>
    /// <param name="at">The time of the frame: the first frame at or after it, or the last frame.</param>
    /// <param name="maxWidth">The widest the picture may be, or <see langword="null"/>.</param>
    /// <param name="maxHeight">The tallest the picture may be, or <see langword="null"/>.</param>
    /// <param name="leaveOpen">Whether the job leaves <paramref name="output"/> open.</param>
    /// <returns>The output.</returns>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-transcode-outputs"/>
    /// </example>
    public static TranscodeOutput Still(Stream output, string imageFormat, MediaTime at, int? maxWidth = null, int? maxHeight = null, bool leaveOpen = false) =>
        new(TranscodeOutputKind.Still, output, imageFormat, 1) { StillAt = at, MaxWidth = maxWidth, MaxHeight = maxHeight, LeaveOpen = leaveOpen };
}

/// <summary>What <see cref="MediaFile.Transcode(Stream, IReadOnlyList{TranscodeOutput}, TranscodeOptions?, MediaContext?, bool, CancellationToken)"/> did.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-transcode-outputs"/>
/// </example>
public sealed record TranscodeResult
{
    /// <summary>Gets the input, as its demuxer described it.</summary>
    public required MediaInfo Input { get; init; }

    /// <summary>Gets each output's result, in the order given.</summary>
    public required IReadOnlyList<TranscodeOutputResult> Outputs { get; init; }

    /// <summary>Gets how many frames were decoded, once for all outputs.</summary>
    public long FramesDecoded { get; init; }
}

/// <summary>What one <see cref="TranscodeOutput"/> wrote.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-transcode-outputs"/>
/// </example>
public sealed record TranscodeOutputResult
{
    /// <summary>Gets what the output wrote.</summary>
    public TranscodeOutputKind Kind { get; init; }

    /// <summary>Gets the coded width: for a video with a display matrix, before turning.</summary>
    public int Width { get; init; }

    /// <summary>Gets the coded height.</summary>
    public int Height { get; init; }

    /// <summary>Gets how many frames were written: 1 for a still.</summary>
    public long Frames { get; init; }

    /// <summary>Gets how many packets were written, video and audio; 0 for a still.</summary>
    public long Packets { get; init; }

    /// <summary>Gets how many bytes were written.</summary>
    public long BytesWritten { get; init; }

    /// <summary>Gets the orientation the output's display matrix gives, <see cref="ImageOrientation.Normal"/> when the frames were turned upright.</summary>
    public ImageOrientation Orientation { get; init; } = ImageOrientation.Normal;

    /// <summary>Gets the tracks written, as the muxer was given them: the audio track, if any, numbered 1, then the video; empty for a still.</summary>
    public IReadOnlyList<TrackInfo> Tracks { get; init; } = [];
}
