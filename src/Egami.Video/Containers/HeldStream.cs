namespace Egami.Video.Containers;

/// <summary>
/// A caller's output that holds what a muxer writes while it is made (a file header, written by its constructor, a
/// synchronous call), until <see cref="ReleaseAsync"/> writes it out asynchronously; from then on it passes every call
/// through. An asynchronous writer or job makes its muxer over one, so no synchronous write reaches the caller's stream.
/// </summary>
internal sealed class HeldStream(Stream inner) : Stream
{
    private readonly long _start = inner.CanSeek ? inner.Position : 0;
    private MemoryStream? _held = new();
    private bool _abandoned;

    public Stream Inner => inner;

    /// <summary>Gets whether the writes are still held.</summary>
    public bool Holding => _held is not null;

    public override bool CanRead => inner.CanRead;

    public override bool CanSeek => inner.CanSeek;

    public override bool CanWrite => inner.CanWrite;

    public override long Length => _held is { } held ? Math.Max(inner.Length, _start + held.Length) : inner.Length;

    public override long Position
    {
        get => _held is { } held ? _start + held.Position : inner.Position;
        set
        {
            if (_held is { } held)
            {
                held.Position = value >= _start && inner.CanSeek ? value - _start : throw new NotSupportedException("A muxer seeks before its start while it is made.");
            }
            else
            {
                inner.Position = value;
            }
        }
    }

    /// <summary>Refuses every write from now on, and drops what is held: the writer gave up, and the output stays part-written.</summary>
    public void Abandon()
    {
        _abandoned = true;
        _held = null;
    }

    /// <summary>Writes what was held, and passes every call through from now on.</summary>
    public async ValueTask ReleaseAsync(CancellationToken cancellationToken)
    {
        if (_held is not { } held)
        {
            return;
        }

        _held = null;
        if (held.Length > 0)
        {
            await inner.WriteAsync(held.GetBuffer().AsMemory(0, (int)held.Length), cancellationToken).ConfigureAwait(false);
        }

        Reposition(held);
    }

    /// <summary>Writes what was held with a synchronous write, for a writer finished synchronously after an asynchronous start.</summary>
    public void Release()
    {
        if (_held is not { } held)
        {
            return;
        }

        _held = null;
        inner.Write(held.GetBuffer().AsSpan(0, (int)held.Length));
        Reposition(held);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer) => _held is { } held ? held.Read(buffer) : inner.Read(buffer);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        _held is { } held ? ValueTask.FromResult(held.Read(buffer.Span)) : inner.ReadAsync(buffer, cancellationToken);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ThrowIfAbandoned();
        if (_held is { } held)
        {
            held.Write(buffer);
        }
        else
        {
            inner.Write(buffer);
        }
    }

    public override void WriteByte(byte value)
    {
        ThrowIfAbandoned();
        if (_held is { } held)
        {
            held.WriteByte(value);
        }
        else
        {
            inner.WriteByte(value);
        }
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ThrowIfAbandoned();
        if (_held is { } held)
        {
            held.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        return inner.WriteAsync(buffer, cancellationToken);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
        ThrowIfAbandoned();
        if (_held is null)
        {
            inner.Flush();
        }
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        ThrowIfAbandoned();
        return _held is null ? inner.FlushAsync(cancellationToken) : Task.CompletedTask;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        if (_held is null)
        {
            return inner.Seek(offset, origin);
        }

        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => Length + offset,
        };
        return Position;
    }

    public override void SetLength(long value)
    {
        ThrowIfAbandoned();
        if (_held is { } held)
        {
            held.SetLength(value >= _start ? value - _start : throw new NotSupportedException("A muxer cuts before its start while it is made."));
        }
        else
        {
            inner.SetLength(value);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Release();
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
        await inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private void ThrowIfAbandoned()
    {
        if (_abandoned)
        {
            throw new InvalidOperationException("The writer gave up after an asynchronous write failed or was cancelled; the output is part-written.");
        }
    }

    private void Reposition(MemoryStream held)
    {
        if (inner.CanSeek && held.Position != held.Length)
        {
            inner.Position = _start + held.Position;
        }
    }
}
