using Egami.Video.Containers;
using Egami.Video.Transcoding;

namespace Egami.Video;

/// <content>One decode feeding several outputs.</content>
public static partial class MediaFile
{
    /// <summary>
    /// Reads a video once and writes several things from its frames: the video at several sizes and codecs, each with the
    /// audio copied or encoded, and stills such as a poster. The input is demuxed once and its video decoded once; each frame
    /// is tone mapped and turned at most once, scaled once per distinct size on the planes, and handed to every output. Inputs
    /// and outputs may be streams that cannot seek, such as cloud blobs and uploads.
    /// </summary>
    /// <param name="input">The source, read from its current position.</param>
    /// <param name="outputs">What to write, in order; at least one.</param>
    /// <param name="options">The audio, orientation, HDR, tracks and progress, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">
    /// The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>: it must hold the decoders the input needs
    /// (<c>WithH264()</c>, <c>WithHevc()</c>) and any encoders the outputs name. A forward-only MP4 or QuickTime output is written
    /// flat with a temporary file when the context's MP4 format says <see cref="Containers.Mp4NonSeekableLayout.TempFile"/>.
    /// </param>
    /// <param name="leaveOpen">Whether the job leaves <paramref name="input"/> open; each output's <see cref="TranscodeOutput.LeaveOpen"/> says the same for it.</param>
    /// <param name="cancellationToken">Stops the job between packets and inside the encoders; the outputs are then left unfinished.</param>
    /// <returns>What each output wrote.</returns>
    /// <exception cref="ArgumentException">No outputs are given, or an output's <see cref="VideoWriterOptions.FrameRate"/> is set.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An output's size limits are less than its <see cref="TranscodeOutput.DivisibleBy"/>.</exception>
    /// <exception cref="UnsupportedFormatException">The input is not a registered container, is a reference movie that was not followed, or no container writes an output's format.</exception>
    /// <exception cref="InvalidDataException">The input has no video track that <see cref="TranscodeOptions.Tracks"/> passes.</exception>
    /// <exception cref="NotSupportedException">An output container cannot hold a copied audio track, or a codec cannot decode or encode.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-transcode-outputs"/>
    /// </example>
    public static TranscodeResult Transcode(Stream input, IReadOnlyList<TranscodeOutput> outputs, TranscodeOptions? options = null, MediaContext? context = null, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        context ??= MediaContext.Default;
        options ??= new TranscodeOptions();
        TranscodeJob job = TranscodeJob.Prepare(input, leaveOpen, outputs, options, context);
        IDemuxer demuxer;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            demuxer = OpenDemuxer(job.Source, context, leaveOpen: true);
        }
        catch
        {
            job.Close();
            throw;
        }

        return job.Run(demuxer, cancellationToken);
    }

    /// <summary>
    /// Runs <see cref="Transcode(Stream, IReadOnlyList{TranscodeOutput}, TranscodeOptions?, MediaContext?, bool, CancellationToken)"/>
    /// awaiting its I/O, opening the input first as <see cref="VideoReader.OpenAsync(Stream, VideoReaderOptions?, MediaContext?, bool, CancellationToken)"/>
    /// does: only its headers are read, asynchronously, so a network stream is not read whole into memory. Then each packet
    /// read and each output's writes are awaited; decoding, scaling and encoding run on the thread that resumes the job, so no
    /// thread waits on the network.
    /// </summary>
    /// <param name="input">The source, read from its current position.</param>
    /// <param name="outputs">What to write, in order; at least one.</param>
    /// <param name="options">The audio, orientation, HDR, tracks and progress, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="leaveOpen">Whether the job leaves <paramref name="input"/> open.</param>
    /// <param name="cancellationToken">Stops the header reads, and then the job.</param>
    /// <returns>What each output wrote.</returns>
    /// <exception cref="ArgumentException">No outputs are given, or an output's <see cref="VideoWriterOptions.FrameRate"/> is set.</exception>
    /// <exception cref="UnsupportedFormatException">The input is not a registered container, is a reference movie that was not followed, or no container writes an output's format.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-transcode-outputs-async"/>
    /// </example>
    public static async Task<TranscodeResult> TranscodeAsync(Stream input, IReadOnlyList<TranscodeOutput> outputs, TranscodeOptions? options = null, MediaContext? context = null, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        context ??= MediaContext.Default;
        options ??= new TranscodeOptions();
        TranscodeJob job = TranscodeJob.Prepare(input, leaveOpen, outputs, options, context);
        IDemuxer demuxer;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            demuxer = input is FileStream or MemoryStream
                ? await OpenThenFollowAsync(job.Source, context, leaveOpen: true, keepToken: false, cancellationToken).ConfigureAwait(false)
                : await OpenStreamAsync(job.Source, leaveOpen: true, context, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            job.Close();
            throw;
        }

        return await job.RunAsync(demuxer, cancellationToken).ConfigureAwait(false);
    }
}
