namespace Egami.Video;

/// <summary>
/// Lets a synchronous open parse a stream's headers from bytes fetched asynchronously. While probing, a read of bytes not yet
/// fetched throws <see cref="MissingDataException"/> and records what was wanted; <see cref="OpenAsync{T}"/> then fetches them
/// with <see cref="Stream.ReadAsync(Memory{byte}, CancellationToken)"/> and runs the open again. Only the bytes the open read are
/// held: a contiguous prefix for a non-seekable stream, the ranges read for a seekable one (an MP4 whose moov follows its media
/// costs the ftyp, the mdat header and the moov). Once open, reads go to the stream itself, on the caller's thread, after the
/// prefix of a non-seekable stream is replayed.
/// </summary>
internal sealed class HeaderPrefetchStream : Stream, IMediaSource
{
    /// <summary>The least fetched at a time, so field-by-field parsing does not fetch per field.</summary>
    private const int MinimumFetch = 1 << 16;

    /// <summary>The most fetched ahead of what a non-seekable open asked for.</summary>
    private const int MostAhead = 4 << 20;

    private readonly Stream _inner;
    private readonly bool _leaveOpen;
    private readonly long _start;
    private readonly long _length;
    private readonly List<(long Offset, byte[] Data)> _ranges = [];
    private byte[] _prefix = [];
    private int _prefixLength;
    private bool _innerEnded;
    private bool _probing = true;
    private long _position;
    private long _innerPosition;
    private (long Offset, int Count)? _missing;

    private HeaderPrefetchStream(Stream inner, bool leaveOpen)
    {
        _inner = inner;
        _leaveOpen = leaveOpen;
        if (inner.CanSeek)
        {
            _start = inner.Position;
            _length = inner.Length;
            _position = _innerPosition = _start;
        }
    }

    public Uri? SourceUri => MediaSource.UriOf(_inner);

    public CancellationToken Cancellation => MediaSource.CancellationOf(_inner);

    public override bool CanRead => true;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => false;

    public override long Length => _inner.CanSeek ? _length : throw new NotSupportedException();

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    /// <summary>
    /// Runs <paramref name="open"/> on a prefetching wrapper of <paramref name="stream"/> until it no longer asks for bytes not
    /// yet fetched, fetching them asynchronously between runs.
    /// </summary>
    /// <param name="stream">The stream, read from its current position.</param>
    /// <param name="leaveOpen">Whether disposing the wrapper leaves <paramref name="stream"/> open.</param>
    /// <param name="context">The context whose containers the open detects.</param>
    /// <param name="open">The synchronous open; it must not keep the wrapper when it throws.</param>
    /// <param name="cancellationToken">Cancels between fetches.</param>
    /// <remarks>
    /// A non-seekable stream that a container matches but cannot read without seeking, such as an MP4 whose moov follows its
    /// media, is read to its end into memory and opened from there, as every stream was before.
    /// </remarks>
    internal static async Task<T> OpenAsync<T>(Stream stream, bool leaveOpen, MediaContext context, Func<Stream, T> open, CancellationToken cancellationToken)
    {
        HeaderPrefetchStream wrapper = new(stream, leaveOpen);
        while (true)
        {
            wrapper.Rewind();
            try
            {
                T result = open(wrapper);
                if (wrapper._missing is null)
                {
                    wrapper.GoLive();
                    return result;
                }

                // A parser swallowed the miss and carried on; its result came from too little data.
                (result as IDisposable)?.Dispose();
            }
            catch (Exception) when (wrapper._missing is not null)
            {
            }
            catch (UnsupportedFormatException) when (!stream.CanSeek && wrapper.Detected(context))
            {
                return await wrapper.OpenFromMemoryAsync(open, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                wrapper.GoLive();
                await wrapper.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            try
            {
                await wrapper.FetchAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                wrapper.GoLive();
                await wrapper.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }

        return _inner.CanSeek ? ReadSeekable(buffer) : ReadForward(buffer);
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_probing || buffer.IsEmpty)
        {
            // While probing every read is synchronous and throws for what is missing.
            return ValueTask.FromResult(Read(buffer.Span));
        }

        return _inner.CanSeek ? ReadSeekableAsync(buffer, cancellationToken) : ReadForwardAsync(buffer, cancellationToken);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin)
    {
        if (!_inner.CanSeek)
        {
            throw new NotSupportedException();
        }

        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => _length + offset,
        };
        ArgumentOutOfRangeException.ThrowIfNegative(target, nameof(offset));
        _position = target;
        return target;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        // An open that fails while probing disposes what it was given; the wrapper lives on for the next run.
        if (disposing && !_probing)
        {
            _ranges.Clear();
            _prefix = [];
            if (!_leaveOpen)
            {
                _inner.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    /// <summary>Gets whether a registered container matches the fetched prefix.</summary>
    private bool Detected(MediaContext context)
    {
        foreach (Containers.ContainerFormat format in context.Containers)
        {
            if (format.IsMatch(_prefix.AsSpan(0, Math.Min(_prefixLength, format.SignatureLength))))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Reads the rest of a non-seekable stream into memory after the prefix and opens that.</summary>
    private async Task<T> OpenFromMemoryAsync<T>(Func<Stream, T> open, CancellationToken cancellationToken)
    {
        MemoryStream all = new();
        try
        {
            all.Write(_prefix, 0, _prefixLength);
            _prefix = [];
            await _inner.CopyToAsync(all, cancellationToken).ConfigureAwait(false);
            all.Position = 0;
        }
        catch
        {
            await all.DisposeAsync().ConfigureAwait(false);
            GoLive();
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }

        GoLive();
        await DisposeAsync().ConfigureAwait(false);
        return open(all);
    }

    private void Rewind()
    {
        _missing = null;
        _position = _start;
    }

    private void GoLive()
    {
        _probing = false;

        // A seekable stream reads the rest from the stream itself; the header ranges are not needed again.
        _ranges.Clear();
    }

    private int ReadForward(Span<byte> buffer)
    {
        if (_position < _prefixLength)
        {
            int n = (int)Math.Min(buffer.Length, _prefixLength - _position);
            if (_probing && n < buffer.Length && !_innerEnded)
            {
                throw Missing(_position, buffer.Length);
            }

            _prefix.AsSpan((int)_position, n).CopyTo(buffer);
            _position += n;
            return n;
        }

        if (_probing)
        {
            if (_innerEnded)
            {
                return 0;
            }

            throw Missing(_position, buffer.Length);
        }

        // Live and past the prefix: the prefix is spent.
        _prefix = [];
        int read = _inner.Read(buffer);
        _position += read;
        return read;
    }

    private int ReadSeekable(Span<byte> buffer)
    {
        long available = Math.Max(0, _length - _position);
        int wanted = (int)Math.Min(buffer.Length, available);
        if (wanted == 0)
        {
            return 0;
        }

        foreach ((long offset, byte[] data) in _ranges)
        {
            if (_position >= offset && _position + wanted <= offset + data.Length)
            {
                data.AsSpan((int)(_position - offset), wanted).CopyTo(buffer);
                _position += wanted;
                return wanted;
            }
        }

        if (_probing)
        {
            throw Missing(_position, wanted);
        }

        if (_innerPosition != _position)
        {
            _inner.Position = _position;
        }

        int read = _inner.Read(buffer);
        _position += read;
        _innerPosition = _position;
        return read;
    }

    private async ValueTask<int> ReadForwardAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (_position < _prefixLength)
        {
            return ReadForward(buffer.Span);
        }

        _prefix = [];
        int read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        _position += read;
        return read;
    }

    private async ValueTask<int> ReadSeekableAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        int wanted = (int)Math.Min(buffer.Length, Math.Max(0, _length - _position));
        if (wanted == 0)
        {
            return 0;
        }

        if (_innerPosition != _position)
        {
            _inner.Position = _position;
        }

        int read = await _inner.ReadAsync(buffer[..wanted], cancellationToken).ConfigureAwait(false);
        _position += read;
        _innerPosition = _position;
        return read;
    }

    private MissingDataException Missing(long offset, int count)
    {
        _missing ??= (offset, count);
        return new MissingDataException();
    }

    private async Task FetchAsync(CancellationToken cancellationToken)
    {
        (long offset, int count) = _missing!.Value;
        if (_inner.CanSeek)
        {
            int size = (int)Math.Min(Math.Max(count, MinimumFetch), _length - offset);
            byte[] data = new byte[size];
            _inner.Position = offset;
            int read = await _inner.ReadAtLeastAsync(data, size, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            _innerPosition = offset + read;
            _ranges.Add((offset, read == size ? data : data[..read]));
            return;
        }

        // Forward only: fetch through the end of what was asked, and ahead of it by as much as is held, up to a limit.
        long end = offset + count;
        long target = Math.Max(end + MinimumFetch, Math.Min(end + MostAhead, 2L * _prefixLength));
        if (target > Array.MaxLength)
        {
            target = Array.MaxLength;
        }

        if (target > _prefix.Length)
        {
            Array.Resize(ref _prefix, (int)target);
        }

        while (_prefixLength < target)
        {
            int read = await _inner.ReadAsync(_prefix.AsMemory(_prefixLength, (int)target - _prefixLength), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                _innerEnded = true;
                break;
            }

            _prefixLength += read;
        }
    }

    /// <summary>Thrown by a read of bytes not yet fetched, while probing.</summary>
    private sealed class MissingDataException : IOException
    {
        public MissingDataException()
            : base("The bytes are being fetched.")
        {
        }
    }
}
