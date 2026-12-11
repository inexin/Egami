namespace Egami.Video.Tests.Async;

/// <summary>
/// A stream over memory for the asynchronous API's tests: seekable or forward-only, quick or slow (every asynchronous call
/// yields, and reads come a few bytes at a time), counting the synchronous reads, writes, flushes and seeks once watched, and
/// able to cancel a token in its nth asynchronous call.
/// </summary>
internal sealed class WatchedStream : Stream
{
    private readonly MemoryStream _bytes;
    private readonly bool _seekable;
    private CancellationTokenSource? _cancel;
    private int _cancelAfter;

    /// <summary>A stream to read <paramref name="data"/> from.</summary>
    public WatchedStream(byte[] data, bool seekable, bool slow = false)
    {
        _bytes = new MemoryStream(data, writable: false);
        (_seekable, Slow) = (seekable, slow);
    }

    /// <summary>An empty stream to write to.</summary>
    public WatchedStream(bool seekable, bool slow = false)
    {
        _bytes = new MemoryStream();
        (_seekable, Slow) = (seekable, slow);
    }

    /// <summary>Gets or sets whether synchronous calls are counted.</summary>
    public bool Watch { get; set; }

    public bool Slow { get; }

    /// <summary>Gets the synchronous reads, writes, flushes and seeks made while watched, by name, in order.</summary>
    public List<string> SyncCalls { get; } = [];

    public bool Disposed { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => _seekable && !Disposed;

    public override bool CanWrite => _bytes.CanWrite;

    public override long Length => _seekable ? _bytes.Length : throw new NotSupportedException();

    public override long Position
    {
        get => _seekable ? _bytes.Position : throw new NotSupportedException();
        set
        {
            if (!_seekable)
            {
                throw new NotSupportedException();
            }

            // Moving the position is no I/O; Seek, which a stream may do I/O for, is counted.
            _bytes.Position = value;
        }
    }

    public byte[] ToArray() => _bytes.ToArray();

    /// <summary>Cancels <paramref name="cancel"/> in the <paramref name="after"/>th asynchronous call from now, before it does anything.</summary>
    public void CancelOnAsyncCall(CancellationTokenSource cancel, int after) => (_cancel, _cancelAfter) = (cancel, after);

    /// <summary>Forgets a cancel <see cref="CancelOnAsyncCall"/> set that has not happened.</summary>
    public void Disarm() => _cancel = null;

    /// <summary>Gets how many asynchronous calls the stream has had.</summary>
    public int AsyncCalls { get; private set; }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        Sync("Read");
        return _bytes.Read(buffer);
    }

    public override int ReadByte()
    {
        Sync("ReadByte");
        return _bytes.ReadByte();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Async(cancellationToken);
        return _bytes.Read(Slow ? buffer.Span[..Math.Min(buffer.Length, 1000)] : buffer.Span);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        Sync("Write");
        _bytes.Write(buffer);
    }

    public override void WriteByte(byte value)
    {
        Sync("WriteByte");
        _bytes.WriteByte(value);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Async(cancellationToken);
        _bytes.Write(buffer.Span);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() => Sync("Flush");

    public override async Task FlushAsync(CancellationToken cancellationToken) => await Async(cancellationToken);

    public override long Seek(long offset, SeekOrigin origin)
    {
        if (!_seekable)
        {
            throw new NotSupportedException();
        }

        return _bytes.Seek(offset, origin);
    }

    public override void SetLength(long value)
    {
        Sync("SetLength");
        _bytes.SetLength(value);
    }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        Disposed = true;
        await base.DisposeAsync();
    }

    private async ValueTask Async(CancellationToken cancellationToken)
    {
        AsyncCalls++;
        if (_cancel is not null && --_cancelAfter <= 0)
        {
            await _cancel.CancelAsync();
            _cancel = null;
        }

        if (Slow)
        {
            await Task.Yield();
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private void Sync(string call)
    {
        if (Watch)
        {
            SyncCalls.Add(call);
        }
    }
}
