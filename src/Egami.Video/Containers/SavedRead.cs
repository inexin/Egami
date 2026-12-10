namespace Egami.Video.Containers;

/// <summary>
/// A demuxer whose <see cref="IDemuxer.Seek"/> reads the file. An asynchronous seek runs it until it needs bytes it does not
/// hold, fetches them and runs it again, so a cancelled or failed one stops partway: what this saves puts the read position
/// back as it was.
/// </summary>
internal interface ISavesReadState
{
    /// <summary>Saves what the next packet depends on.</summary>
    SavedRead SaveReadState();
}

/// <summary>A demuxer's saved read state: <see cref="Restore"/> puts it back, <see cref="Release"/> drops it after the seek.</summary>
internal sealed class SavedRead(Action restore, Action? release = null)
{
    /// <summary>Puts the read state back.</summary>
    public void Restore() => restore();

    /// <summary>Drops the saved state, once the seek completed.</summary>
    public void Release() => release?.Invoke();

    /// <summary>
    /// Saves a demuxer's state and takes the packets it has queued, which the seek would drop: restoring disposes what the seek
    /// queued and puts them back; releasing disposes them.
    /// </summary>
    public static SavedRead WithQueue(Queue<EncodedPacket> queue, Action restore)
    {
        EncodedPacket[] queued = [.. queue];
        queue.Clear();
        return new SavedRead(
            () =>
            {
                while (queue.TryDequeue(out EncodedPacket? packet))
                {
                    packet.Dispose();
                }

                restore();
                foreach (EncodedPacket packet in queued)
                {
                    queue.Enqueue(packet);
                }
            },
            () =>
            {
                foreach (EncodedPacket packet in queued)
                {
                    packet.Dispose();
                }
            });
    }
}
