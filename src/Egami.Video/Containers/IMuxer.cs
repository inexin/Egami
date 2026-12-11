namespace Egami.Video.Containers;

/// <summary>
/// Writes packets into a container. Packets should come in timestamp order across tracks, as a demuxer returns them.
/// <see cref="IDisposable.Dispose"/> finishes the file if <see cref="Finish"/> was not called.
/// </summary>
/// <example>
/// <code language="csharp">
/// using IDemuxer demuxer = MediaFile.OpenDemuxer("in.avi");
/// using IMuxer muxer = MediaFile.CreateMuxer("out.mkv", demuxer.Tracks);
/// while (demuxer.ReadPacket() is { } packet)
/// {
///     using (packet)
///         muxer.WritePacket(packet);
/// }
///
/// muxer.Finish();
/// </code>
/// The asynchronous calls write the same file without blocking a thread on the stream:
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-write-packets-async"/>
/// </example>
/// <remarks>
/// Egami's muxers write a packet into memory and then await <see cref="Stream.WriteAsync(ReadOnlyMemory{byte}, CancellationToken)"/>
/// on the output; the sizes, durations and indexes they patch in place are written by <see cref="FinishAsync"/>, so until then
/// the output is written forward only. An MP4 or QuickTime file with moov first is moved forward on the output with
/// <see cref="Stream.ReadAsync(Memory{byte}, CancellationToken)"/> and <see cref="Stream.WriteAsync(ReadOnlyMemory{byte}, CancellationToken)"/>,
/// or copied from its temporary file. A muxer written outside Egami that implements only the synchronous members gets
/// asynchronous ones that call them, and block. Calls must not overlap, synchronous or asynchronous; they may alternate.
/// </remarks>
public interface IMuxer : IDisposable, IAsyncDisposable
{
    /// <summary>Gets the tracks as the file numbers them, in the order they were given.</summary>
    IReadOnlyList<TrackInfo> Tracks { get; }

    /// <summary>
    /// Writes a packet. Its <see cref="EncodedPacket.TrackNumber"/> is the number of the track as it was given to the muxer;
    /// the bytes are copied, so the caller keeps ownership of the packet.
    /// </summary>
    /// <param name="packet">The packet.</param>
    /// <exception cref="ArgumentException">The packet's track was not given to the muxer.</exception>
    /// <exception cref="InvalidOperationException">The muxer was finished.</exception>
    void WritePacket(EncodedPacket packet);

    /// <summary>Writes the index and patches sizes and durations. Further packets are refused. Called by <see cref="IDisposable.Dispose"/> when needed.</summary>
    void Finish();

    /// <summary>
    /// Writes a packet as <see cref="WritePacket"/> does, awaiting the output instead of blocking on it. A packet the muxer
    /// refuses (a track it was not given, or a finished muxer) leaves it as it was; a call that fails or is cancelled once
    /// it has started writing leaves the output part-written, and the muxer then refuses further packets and does not finish.
    /// </summary>
    /// <param name="packet">The packet.</param>
    /// <param name="cancellationToken">Cancels the writes.</param>
    /// <returns>A task that completes when the packet is written to the output.</returns>
    /// <exception cref="ArgumentException">The packet's track was not given to the muxer.</exception>
    /// <exception cref="InvalidOperationException">The muxer was finished, or an earlier asynchronous call failed or was cancelled.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <remarks>The default implementation, for muxers outside Egami, calls <see cref="WritePacket"/>, which blocks.</remarks>
    ValueTask WritePacketAsync(EncodedPacket packet, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled(cancellationToken);
        }

        try
        {
            WritePacket(packet);
            return ValueTask.CompletedTask;
        }
        catch (Exception e)
        {
            return ValueTask.FromException(e);
        }
    }

    /// <summary>
    /// Finishes the file as <see cref="Finish"/> does, awaiting the output instead of blocking on it: the patches to sizes and
    /// durations are written here. A call that fails or is cancelled leaves the output part-written and the muxer refusing
    /// further calls.
    /// </summary>
    /// <param name="cancellationToken">Cancels the writes.</param>
    /// <returns>A task that completes when the file is finished.</returns>
    /// <exception cref="InvalidOperationException">An earlier asynchronous call failed or was cancelled.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    /// <remarks>The default implementation, for muxers outside Egami, calls <see cref="Finish"/>, which blocks.</remarks>
    ValueTask FinishAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled(cancellationToken);
        }

        try
        {
            Finish();
            return ValueTask.CompletedTask;
        }
        catch (Exception e)
        {
            return ValueTask.FromException(e);
        }
    }

    /// <summary>
    /// Finishes the file if it was not finished, as <see cref="IDisposable.Dispose"/> does, awaiting the output, then releases
    /// the muxer. After a failed or cancelled asynchronous call it only releases the muxer.
    /// </summary>
    /// <returns>A task that completes when the muxer is released.</returns>
    /// <remarks>The default implementation calls <see cref="IDisposable.Dispose"/>.</remarks>
    ValueTask IAsyncDisposable.DisposeAsync()
    {
        Dispose();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}
