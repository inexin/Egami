namespace Egami.Video.Containers;

/// <summary>
/// The asynchronous packet calls of Egami's demuxers. The synchronous parsers stay the only parsing code: before one runs, the
/// bytes it will read are fetched into its <see cref="MediaInput"/> with <see cref="Stream.ReadAsync(Memory{byte}, CancellationToken)"/>.
/// </summary>
/// <remarks>
/// <para>
/// A container read in file order gets a read-ahead window, topped up when less than half of it is left. One whose packets lie
/// where an index says (<see cref="MediaInput.Indexed"/>, MP4) runs gated: before reading a packet the parser checks
/// <see cref="MediaInput.Has"/>, and when the bytes are not held it records them with <see cref="MediaInput.Need"/>, keeps what it
/// chose, and returns; the bytes are fetched and the parse runs again from there. Either way a parse that still reads the stream
/// blocks, and is counted.
/// </para>
/// <para>
/// A seek runs strict: a read of bytes not held throws, the bytes are fetched into a range beside the buffer, and the seek runs
/// again from its start, finding what it read before in the ranges (<see cref="MediaInput.FetchSeekRangeAsync"/>). Seeks that
/// build an index over the whole file keep what they indexed, so they resume where they stopped rather than from the start. A seek
/// that asks for the same bytes twice made no progress, and finishes with blocking reads, counted.
/// </para>
/// </remarks>
internal static class AsyncPackets
{
    /// <summary>Reads the next packet, fetching its bytes first.</summary>
    public static async ValueTask<EncodedPacket?> ReadAsync(IDemuxer demuxer, MediaInput input, CancellationToken cancellationToken)
    {
        (long Offset, int Count)? last = null;
        while (true)
        {
            bool gate = true;
            if (input.Needed is { } need)
            {
                if (need == last)
                {
                    // What was fetched did not satisfy the parser: let it read for itself.
                    gate = false;
                }
                else
                {
                    await input.FetchAsync(need.Offset, need.Count, cancellationToken).ConfigureAwait(false);
                    last = need;
                }

                input.ClearNeed();
            }
            else if (!input.Indexed)
            {
                await input.PrepareWindowAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            EncodedPacket? packet;
            input.Gated = gate;
            try
            {
                packet = demuxer.ReadPacket();
            }
            finally
            {
                input.Gated = false;
            }

            if (packet is null && input.Needed is not null)
            {
                continue;
            }

            if (packet is not null)
            {
                input.Saw(packet.Data.Length);
            }

            return packet;
        }
    }

    /// <summary>Seeks, fetching what the seek reads first.</summary>
    public static async ValueTask SeekAsync(IDemuxer demuxer, MediaInput input, MediaTime time, int? trackNumber, CancellationToken cancellationToken)
    {
        if (!demuxer.CanSeek)
        {
            throw new NotSupportedException("The stream cannot seek.");
        }

        // The strict runs stop partway, so a cancelled or failed seek puts the read position back.
        cancellationToken.ThrowIfCancellationRequested();
        input.ClearNeed();
        SavedRead? saved = (demuxer as ISavesReadState)?.SaveReadState();
        bool done = false;
        try
        {
            await SeekStrictAsync(demuxer, input, time, trackNumber, cancellationToken).ConfigureAwait(false);
            done = true;
        }
        finally
        {
            input.ClearNeed();
            input.ClearSeekRanges();
            if (done)
            {
                saved?.Release();
            }
            else
            {
                saved?.Restore();
            }
        }
    }

    private static async ValueTask SeekStrictAsync(IDemuxer demuxer, MediaInput input, MediaTime time, int? trackNumber, CancellationToken cancellationToken)
    {
        HashSet<long> asked = [];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            input.Gated = input.Strict = true;
            try
            {
                demuxer.Seek(time, trackNumber);
                if (input.Needed is null)
                {
                    return;
                }
            }
            catch (MediaInput.MissingBytesException)
            {
            }
            finally
            {
                input.Gated = input.Strict = false;
            }

            (long offset, int count) = input.Needed!.Value;
            input.ClearNeed();
            if (!asked.Add(offset))
            {
                // No progress (or a parser swallowed the miss): finish with blocking reads, counted.
                input.Gated = true;
                try
                {
                    demuxer.Seek(time, trackNumber);
                }
                finally
                {
                    input.Gated = false;
                }

                return;
            }

            await input.FetchSeekRangeAsync(offset, count, cancellationToken).ConfigureAwait(false);
        }
    }
}
