namespace Egami.Video.Containers;

/// <summary>
/// Stands in for a muxer's output once it is written asynchronously (V11 Design Q3). The muxer's synchronous code writes into
/// the spool, which keeps the bytes in memory, and the asynchronous call then drains them to the output with
/// <see cref="Stream.WriteAsync(ReadOnlyMemory{byte}, CancellationToken)"/>. Writes to bytes already drained (sizes, durations
/// and indexes patched in place) are kept as patches until <see cref="FinishAsync"/>, so the output is written forward only
/// until then. Between asynchronous calls a synchronous call may come: <see cref="EnterDirect"/> applies the patches and lets
/// the muxer reach the output itself until <see cref="ExitDirect"/>.
/// </summary>
internal sealed class MuxSpool : Stream
{
    private Stream? _opened;
    private readonly Func<Stream>? _open;
    private readonly bool _canSeek;
    private readonly bool _ownsInner;
    private readonly MuxSpools _group;
    private byte[] _buffer = [];
    private int _length;
    private long _bufferStart;
    private long _position;
    private List<(long At, byte[] Bytes)>? _patches;
    private bool _flushWanted;
    private bool _closeWanted;
    private bool _direct;

    public MuxSpool(Stream inner, long position, bool ownsInner, MuxSpools group, bool direct = false, string? name = null)
    {
        _opened = inner;
        _canSeek = inner.CanSeek;
        Name = name;
        _ownsInner = ownsInner;
        _group = group;
        _bufferStart = position;
        _position = position;
        _direct = direct;
    }

    /// <summary>
    /// Starts a spool for a file a muxer opens during an asynchronous call: the file is opened only when the spool is first
    /// drained, or a synchronous call reaches it. The spools drain in order, so an earlier stream of the same name is closed
    /// by then, and a call that fails before the spool is drained leaves the file as it was. The muxers that open files write
    /// them forward only, so the spool does not seek.
    /// </summary>
    public MuxSpool(Func<Stream> open, MuxSpools group, string name)
    {
        _open = open;
        _canSeek = false;
        Name = name;
        _ownsInner = true;
        _group = group;
    }

    /// <summary>Gets the name the stream was opened by, for a stream the spools opened.</summary>
    public string? Name { get; }

    /// <summary>Gets whether the spool was disposed and has nothing left to drain: its output is closed.</summary>
    public bool Closed { get; private set; }

    public override bool CanRead => _opened?.CanRead ?? false;

    public override bool CanSeek => _canSeek;

    public override bool CanWrite => true;

    public override long Length => _direct ? Output.Length : Math.Max(_canSeek && _opened is not null ? _opened.Length : 0, _bufferStart + _length);

    private Stream Output => _opened ??= _open!();

    public override long Position
    {
        get => _direct && Output.CanSeek ? Output.Position : _position;
        set
        {
            if (!_canSeek)
            {
                throw new NotSupportedException("The output cannot seek.");
            }

            if (_direct)
            {
                Output.Position = value;
            }
            else
            {
                ArgumentOutOfRangeException.ThrowIfNegative(value);
                _position = value;
            }
        }
    }

    /// <summary>Lets the muxer reach the output itself, for a synchronous call: drains the bytes and applies the patches first.</summary>
    public void EnterDirect()
    {
        if (_direct || Closed)
        {
            return;
        }

        if (_length > 0)
        {
            Output.Write(_buffer, 0, _length);
            _bufferStart += _length;
            _length = 0;
        }

        if (_patches is { Count: > 0 })
        {
            foreach ((long at, byte[] bytes) in _patches)
            {
                Output.Position = at;
                Output.Write(bytes);
            }

            _patches.Clear();
        }

        if (Output.CanSeek && Output.Position != _position)
        {
            Output.Position = _position;
        }

        if (_flushWanted)
        {
            _flushWanted = false;
            Output.Flush();
        }

        if (_closeWanted)
        {
            CloseInner();
            return;
        }

        _direct = true;
    }

    /// <summary>Takes the output back after a synchronous call.</summary>
    public void ExitDirect()
    {
        if (!_direct)
        {
            return;
        }

        _direct = false;
        if (Output.CanSeek && !Closed)
        {
            _position = Output.Position;
        }

        _bufferStart = _position;
    }

    /// <summary>Writes the bytes spooled so far to the output; patches wait. A disposed spool is closed once it is written.</summary>
    public async ValueTask DrainAsync(CancellationToken cancellationToken)
    {
        if (_length > 0)
        {
            await Output.WriteAsync(_buffer.AsMemory(0, _length), cancellationToken).ConfigureAwait(false);
            _bufferStart += _length;
            _length = 0;
        }

        if (_closeWanted && !Closed)
        {
            await FinishAsync(cancellationToken).ConfigureAwait(false);
        }
        else if (_flushWanted)
        {
            _flushWanted = false;
            await Output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Writes the bytes spooled so far, then the patches, puts the output where the muxer left it and flushes it if the muxer asked.</summary>
    public async ValueTask FinishAsync(CancellationToken cancellationToken)
    {
        if (Closed)
        {
            return;
        }

        Stream output = Output;
        if (_length > 0)
        {
            await output.WriteAsync(_buffer.AsMemory(0, _length), cancellationToken).ConfigureAwait(false);
            _bufferStart += _length;
            _length = 0;
        }

        if (_patches is { Count: > 0 })
        {
            foreach ((long at, byte[] bytes) in _patches)
            {
                Output.Position = at;
                await Output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            }

            _patches.Clear();
        }

        if (Output.CanSeek && Output.Position != _position)
        {
            Output.Position = _position;
        }

        if (_flushWanted)
        {
            _flushWanted = false;
            await Output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        if (_closeWanted)
        {
            Closed = true;
            await Output.DisposeAsync().ConfigureAwait(false);
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void WriteByte(byte value) => Write([value]);

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (_direct)
        {
            Output.Write(buffer);
            if (!Output.CanSeek)
            {
                _position += buffer.Length;
            }

            return;
        }

        ObjectDisposedException.ThrowIf(_closeWanted, this);
        if (buffer.IsEmpty)
        {
            return;
        }

        _group.Written++;
        if (_position < _bufferStart)
        {
            // Bytes already drained: kept until the end.
            int before = (int)Math.Min(buffer.Length, _bufferStart - _position);
            (_patches ??= []).Add((_position, buffer[..before].ToArray()));
            _position += before;
            buffer = buffer[before..];
            if (buffer.IsEmpty)
            {
                return;
            }
        }

        long offset = _position - _bufferStart;
        long end = offset + buffer.Length;
        if (end > Array.MaxLength)
        {
            throw new NotSupportedException("A muxer wrote more than 2 GB between two asynchronous calls.");
        }

        if (end > _buffer.Length)
        {
            Array.Resize(ref _buffer, (int)Math.Min(Array.MaxLength, Math.Max(end, Math.Max(4096, (long)_buffer.Length * 2))));
        }

        if (offset > _length)
        {
            _buffer.AsSpan(_length, (int)(offset - _length)).Clear();
        }

        buffer.CopyTo(_buffer.AsSpan((int)offset));
        _length = Math.Max(_length, (int)end);
        _position += buffer.Length;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (_direct)
        {
            return Output.Read(buffer);
        }

        // Only what is still in the spool; reading the output back needs its own asynchronous path.
        long offset = _position - _bufferStart;
        if (offset < 0 || (offset >= _length && buffer.Length > 0))
        {
            throw new NotSupportedException("The output is written asynchronously; what it holds cannot be read back synchronously.");
        }

        int n = (int)Math.Min(buffer.Length, _length - offset);
        _buffer.AsSpan((int)offset, n).CopyTo(buffer);
        _position += n;
        return n;
    }

    public override void Flush()
    {
        if (_direct)
        {
            Output.Flush();
        }
        else
        {
            _flushWanted = true;
        }
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        Flush();
        return Task.CompletedTask;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        if (_direct)
        {
            return Output.Seek(offset, origin);
        }

        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => Length + offset,
        };
        return _position;
    }

    public override void SetLength(long value)
    {
        if (!_direct)
        {
            throw new NotSupportedException("The output is written asynchronously; its length cannot be set.");
        }

        Output.SetLength(value);
    }

    protected override void Dispose(bool disposing)
    {
        // The muxer's own output stays open: the muxer disposes it as it always did. A stream the spool opened for the muxer
        // closes once its bytes are written.
        if (disposing && _ownsInner && !_closeWanted)
        {
            _closeWanted = true;
            if (_direct)
            {
                CloseInner();
            }
        }

        base.Dispose(disposing);
    }

    /// <summary>Drops what the spool holds and closes the stream it opened, if it did.</summary>
    public void Abandon()
    {
        _length = 0;
        _patches?.Clear();
        _flushWanted = false;
        if (_ownsInner && !Closed)
        {
            _closeWanted = true;
            if (_opened is null)
            {
                // Never opened: the file is as it was before the call.
                Closed = true;
                return;
            }

            _direct = false;
            Closed = true;
            if (_opened is IDiscardableStream discardable)
            {
                // A stream that commits its file when closed (a playlist replaced in one move) drops it instead.
                discardable.Discard();
            }
            else
            {
                _opened.Dispose();
            }
        }
    }

    private void CloseInner()
    {
        _direct = false;
        Closed = true;
        Output.Dispose();
    }
}

/// <summary>
/// The spools of one muxer: usually one, for its output; a muxer that opens a stream for each file it writes gets a spool for
/// each through <see cref="Open"/>.
/// </summary>
internal sealed class MuxSpools
{
    private readonly List<MuxSpool> _spools = [];
    private bool _direct;

    /// <summary>Starts the spools, with the muxer's synchronous calls reaching the outputs themselves when <paramref name="direct"/>.</summary>
    public MuxSpools(bool direct = false) => _direct = direct;

    /// <summary>Gets or sets a count of the writes into the spools, to tell whether a failed call had written anything.</summary>
    public long Written { get; set; }

    /// <summary>
    /// Puts a spool in place of a muxer's output, after awaiting what the output buffers (an <see cref="OutputStream"/> or a
    /// <see cref="BufferedStream"/> around the caller's stream).
    /// </summary>
    public async ValueTask<MuxSpool> AddAsync(Stream output, CancellationToken cancellationToken)
    {
        if (output is MuxSpool spool)
        {
            return spool;
        }

        if (output is HeldStream held)
        {
            // The header the muxer wrote as it was made goes out first; then the spool writes to the stream itself.
            await held.ReleaseAsync(cancellationToken).ConfigureAwait(false);
            output = held.Inner;
        }

        Stream inner = output;
        long position;
        if (output is OutputStream buffered)
        {
            await buffered.FlushAsync(cancellationToken).ConfigureAwait(false);
            position = buffered.Position;
            inner = await Unhold(buffered.Inner, cancellationToken).ConfigureAwait(false);
        }
        else if (output is BufferedStream bufferedStream)
        {
            await bufferedStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            position = bufferedStream.CanSeek ? bufferedStream.Position : 0;
            inner = await Unhold(bufferedStream.UnderlyingStream, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            position = output.CanSeek ? output.Position : 0;
        }

        MuxSpool added = new(inner, position, ownsInner: false, this);
        _spools.Add(added);
        return added;
    }

    private static async ValueTask<Stream> Unhold(Stream stream, CancellationToken cancellationToken)
    {
        if (stream is not HeldStream held)
        {
            return stream;
        }

        await held.ReleaseAsync(cancellationToken).ConfigureAwait(false);
        return held.Inner;
    }

    /// <summary>
    /// Wraps a muxer's way of opening its files: each stream opened is a spool, which an asynchronous call drains, and closes
    /// once disposed; during a synchronous call it passes the writes through.
    /// </summary>
    public Func<string, Stream> Open(Func<string, Stream> open) => name =>
    {
        _spools.RemoveAll(s => s.Closed);
        MuxSpool spool;
        if (!_direct)
        {
            // Opened when drained: the same file opened again (a playlist rewritten, a subtitle segment written once more at
            // the end) waits for the earlier stream to close, and a call that fails first leaves the file untouched.
            spool = new MuxSpool(() => open(name), this, name);
        }
        else
        {
            Stream stream = open(name);
            spool = new MuxSpool(stream, stream.CanSeek ? stream.Position : 0, ownsInner: true, this, _direct, name);
        }

        _spools.Add(spool);
        return spool;
    };

    public void EnterDirect()
    {
        _direct = true;
        foreach (MuxSpool spool in _spools)
        {
            spool.EnterDirect();
        }

        _spools.RemoveAll(s => s.Closed);
    }

    public void ExitDirect()
    {
        _direct = false;
        foreach (MuxSpool spool in _spools)
        {
            spool.ExitDirect();
        }
    }

    /// <summary>Closes the streams the spools opened without writing what they hold: the muxer gave up.</summary>
    public void Abandon()
    {
        foreach (MuxSpool spool in _spools)
        {
            spool.Abandon();
        }

        _spools.Clear();
    }

    public async ValueTask DrainAsync(CancellationToken cancellationToken)
    {
        foreach (MuxSpool spool in _spools)
        {
            await spool.DrainAsync(cancellationToken).ConfigureAwait(false);
        }

        _spools.RemoveAll(s => s.Closed);
    }

    public async ValueTask FinishAsync(CancellationToken cancellationToken)
    {
        foreach (MuxSpool spool in _spools)
        {
            await spool.FinishAsync(cancellationToken).ConfigureAwait(false);
        }

        _spools.RemoveAll(s => s.Closed);
    }
}

/// <summary>A stream that commits its file when closed, and can instead be closed dropping what was written.</summary>
internal interface IDiscardableStream
{
    /// <summary>Closes the stream, leaving the file it would replace as it was.</summary>
    void Discard();
}
