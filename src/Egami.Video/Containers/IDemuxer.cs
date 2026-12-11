namespace Egami.Video.Containers;

/// <summary>Reads a container's tracks and packets. Packets come in file order, interleaved across tracks.</summary>
/// <example>
/// <code language="csharp">
/// using IDemuxer demuxer = MediaFile.OpenDemuxer("in.avi");
/// demuxer.Seek(MediaTime.FromSeconds(30));
/// while (demuxer.ReadPacket() is { } packet)
/// {
///     using (packet)
///         Console.WriteLine($"{packet.TrackNumber} {packet.Timestamp} {(packet.IsKeyframe ? "key" : "")}");
/// }
/// </code>
/// The asynchronous calls read the same packets without blocking a thread on the stream:
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-read-packets-async"/>
/// </example>
/// <remarks>
/// Egami's demuxers fetch the bytes a packet needs with <see cref="Stream.ReadAsync(Memory{byte}, CancellationToken)"/> before
/// parsing it: MP4 and QuickTime the packet's exact range from their sample tables, the other containers a read-ahead window of
/// <see cref="MediaContext.ReadAheadBytes"/>. A demuxer written outside Egami that implements only the synchronous members gets
/// asynchronous ones that call them, and block. Calls must not overlap, synchronous or asynchronous; they may alternate.
/// </remarks>
public interface IDemuxer : IDisposable, IAsyncDisposable
{
    /// <summary>Gets what the headers say: format name, duration, tracks and tags.</summary>
    MediaInfo Info { get; }

    /// <summary>Gets the tracks, in container order.</summary>
    IReadOnlyList<TrackInfo> Tracks { get; }

    /// <summary>Gets whether <see cref="Seek"/> works: the stream must be seekable.</summary>
    bool CanSeek { get; }

    /// <summary>Reads the next packet, or returns <see langword="null"/> at the end of the file.</summary>
    /// <returns>The packet, which the caller must dispose, or <see langword="null"/>.</returns>
    /// <exception cref="CorruptDataException">The data breaks the format's rules beyond what the reader can skip.</exception>
    /// <exception cref="LimitExceededException">A packet is larger than <see cref="MediaLimits.MaxPacketBytes"/>.</exception>
    EncodedPacket? ReadPacket();

    /// <summary>
    /// Moves so that the next packet of the seek track is its last keyframe at or before <paramref name="time"/> (or its first
    /// keyframe when <paramref name="time"/> is earlier). Packets of other tracks follow from the same file position. Uses
    /// the container's index, building one with a single pass over the file when there is none.
    /// </summary>
    /// <param name="time">The target time.</param>
    /// <param name="trackNumber">The track to seek on, or <see langword="null"/> for the first video track (the first track when there is no video).</param>
    /// <exception cref="NotSupportedException">The stream is not seekable.</exception>
    void Seek(MediaTime time, int? trackNumber = null);

    /// <summary>
    /// Reads the next packet as <see cref="ReadPacket"/> does, awaiting the stream's bytes instead of blocking on them. A cancelled
    /// call keeps what it fetched and leaves the demuxer where it was, so the next call returns the same packet.
    /// </summary>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The packet, which the caller must dispose, or <see langword="null"/> at the end of the file.</returns>
    /// <exception cref="CorruptDataException">The data breaks the format's rules beyond what the reader can skip.</exception>
    /// <exception cref="LimitExceededException">A packet is larger than <see cref="MediaLimits.MaxPacketBytes"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <remarks>The default implementation, for demuxers outside Egami, calls <see cref="ReadPacket"/>, which blocks.</remarks>
    ValueTask<EncodedPacket?> ReadPacketAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<EncodedPacket?>(cancellationToken);
        }

        try
        {
            return ValueTask.FromResult(ReadPacket());
        }
        catch (Exception e)
        {
            return ValueTask.FromException<EncodedPacket?>(e);
        }
    }

    /// <summary>
    /// Seeks as <see cref="Seek"/> does, awaiting what the seek reads (an index, or a pass over the file to build one) instead of
    /// blocking on it. A cancelled call leaves the read position where it was; what it learned of the index is kept.
    /// </summary>
    /// <param name="time">The target time.</param>
    /// <param name="trackNumber">The track to seek on, or <see langword="null"/> for the first video track (the first track when there is no video).</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>A task that completes when the next packet read is the seek's.</returns>
    /// <exception cref="NotSupportedException">The stream is not seekable.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <remarks>The default implementation, for demuxers outside Egami, calls <see cref="Seek"/>, which blocks.</remarks>
    ValueTask SeekAsync(MediaTime time, int? trackNumber = null, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled(cancellationToken);
        }

        try
        {
            Seek(time, trackNumber);
            return ValueTask.CompletedTask;
        }
        catch (Exception e)
        {
            return ValueTask.FromException(e);
        }
    }

    /// <summary>Releases the demuxer as <see cref="IDisposable.Dispose"/> does.</summary>
    /// <returns>A task that completes when the demuxer is released.</returns>
    /// <remarks>The default implementation calls <see cref="IDisposable.Dispose"/>.</remarks>
    ValueTask IAsyncDisposable.DisposeAsync()
    {
        Dispose();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}
