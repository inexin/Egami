using System.Buffers;
using System.Runtime.CompilerServices;

namespace Egami.Video.Containers;

/// <summary>The asynchronous fetching of <see cref="MediaInput"/>: see <see cref="AsyncPackets"/>.</summary>
internal sealed partial class MediaInput
{
    /// <summary>A fetch of this many bytes means the read-ahead window.</summary>
    public const int Window = -1;

    private bool _rented;
    private bool _ended;
    private int _largest;
    private (long Offset, int Count)? _need;
    private bool _stale;
    private List<(long Offset, byte[] Data, int Length)>? _seekRanges;
    private long _seekRangeBytes;

    /// <summary>
    /// Gets or sets whether an asynchronous call is running a synchronous parse: reads of the stream are then counted as blocking.
    /// </summary>
    public bool Gated { get; set; }

    /// <summary>Gets or sets whether a gated read of the stream throws <see cref="MissingBytesException"/> instead of blocking.</summary>
    public bool Strict { get; set; }

    /// <summary>Gets or sets the least the read-ahead window holds: <see cref="MediaContext.ReadAheadBytes"/>.</summary>
    public int ReadAhead { get; set; } = 1 << 20;

    /// <summary>Gets or sets the most the window grows to: <see cref="MediaLimits.MaxPacketBytes"/>.</summary>
    public int MaxWindow { get; set; } = 256 << 20;

    /// <summary>Gets or sets whether the parser asks for every range it reads (<see cref="Need"/>), so no window is fetched ahead.</summary>
    public bool Indexed { get; set; }

    /// <summary>Gets the blocking reads made while gated, for the tests and tracing.</summary>
    public long BlockingReads { get; private set; }

    /// <summary>Gets the bytes the blocking reads returned.</summary>
    public long BlockingBytes { get; private set; }

    /// <summary>Gets the range a gated parse stopped for, or <see langword="null"/>.</summary>
    public (long Offset, int Count)? Needed => _need;

    /// <summary>Gets the read-ahead window: the read-ahead size, or three times the largest packet seen when that is more.</summary>
    public int WindowSize => (int)Math.Clamp(3L * _largest, ReadAhead, Math.Max(MaxWindow, ReadAhead));

    /// <summary>
    /// Gets whether the bytes from <paramref name="offset"/> on are held, or need no fetching: they lie past the end of a seekable
    /// stream, or before what a forward-only stream can still give.
    /// </summary>
    public bool Has(long offset, long count)
    {
        long end = offset + Math.Max(0, count);
        if (CanSeek)
        {
            end = Math.Min(end, Length);
        }
        else if (offset < _bufferFilePosition || _ended)
        {
            return true;
        }

        return end <= offset || (offset >= _bufferFilePosition && end <= _bufferFilePosition + _bufferEnd);
    }

    /// <summary>Records that a gated parse stopped for the bytes at <paramref name="offset"/>, or a window there.</summary>
    public void Need(long offset, int count) => _need = (offset, count);

    /// <summary>Forgets the recorded need.</summary>
    public void ClearNeed() => _need = null;

    /// <summary>Notes a packet's size, so the window grows to hold the largest.</summary>
    public void Saw(int packetBytes) => _largest = Math.Max(_largest, packetBytes);

    /// <summary>Fetches the window at the position when less than half of it is held.</summary>
    public ValueTask PrepareWindowAsync(CancellationToken cancellationToken)
    {
        int window = WindowSize;
        if (_ended || _bufferEnd - _bufferStart >= window / 2 || (CanSeek && Position >= Length))
        {
            return ValueTask.CompletedTask;
        }

        return FetchAsync(Position, window, cancellationToken);
    }

    /// <summary>
    /// Holds the bytes from <paramref name="offset"/> on in the buffer, reading what is missing with
    /// <see cref="Stream.ReadAsync(Memory{byte}, CancellationToken)"/>. Bytes from the position on are kept when the range starts in
    /// what is held; otherwise the buffer moves to <paramref name="offset"/>, and the position with it. What was read stays held
    /// when the call is cancelled.
    /// </summary>
    /// <param name="offset">Where the bytes start.</param>
    /// <param name="count">How many, or <see cref="Window"/>.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    public async ValueTask FetchAsync(long offset, int count, CancellationToken cancellationToken)
    {
        if (count == Window)
        {
            count = WindowSize;
        }

        // Never past the largest window: a parser checks its limits before it asks, and this keeps a size it did not check
        // from growing the buffer.
        count = Math.Min(count, Math.Max(MaxWindow, ReadAhead));

        if (offset < 0 || Has(offset, count))
        {
            // A position before the file is the parser's to reject, as it does reading synchronously.
            return;
        }

        SyncStream();
        long held = _bufferFilePosition + _bufferEnd;
        if (offset >= _bufferFilePosition && offset <= held)
        {
            // Keep the bytes from the position, or from the range when it starts earlier.
            long keep = Math.Min(Position, offset);
            int drop = (int)(keep - _bufferFilePosition);
            if (drop > 0)
            {
                Array.Copy(_buffer, drop, _buffer, 0, _bufferEnd - drop);
                _bufferEnd -= drop;
                _bufferStart -= drop;
                _bufferFilePosition = keep;
            }
        }
        else if (CanSeek)
        {
            _stream.Position = offset;
            _bufferFilePosition = offset;
            _bufferStart = _bufferEnd = 0;
        }
        else
        {
            // Forward only: read past what lies before the range.
            _bufferFilePosition += _bufferEnd;
            _bufferStart = _bufferEnd = 0;
            while (_bufferFilePosition < offset)
            {
                int skip = (int)Math.Min(_buffer.Length, offset - _bufferFilePosition);
                int n = await _stream.ReadAsync(_buffer.AsMemory(0, skip), cancellationToken).ConfigureAwait(false);
                if (n <= 0)
                {
                    _ended = true;
                    return;
                }

                _bufferFilePosition += n;
            }
        }

        long end = offset + count;
        if (CanSeek)
        {
            end = Math.Min(end, Length);
        }

        long size = end - _bufferFilePosition;
        if (size > _buffer.Length)
        {
            Grow((int)Math.Min(size, Array.MaxLength));
        }

        while (_bufferFilePosition + _bufferEnd < end)
        {
            int wanted = (int)Math.Min(end - (_bufferFilePosition + _bufferEnd), _buffer.Length - _bufferEnd);
            int n = await _stream.ReadAsync(_buffer.AsMemory(_bufferEnd, wanted), cancellationToken).ConfigureAwait(false);
            if (n <= 0)
            {
                _ended = !CanSeek;
                break;
            }

            _bufferEnd += n;
        }
    }

    /// <summary>
    /// Clears the ranges a strict seek fetched (<see cref="FetchSeekRangeAsync"/>).
    /// </summary>
    public void ClearSeekRanges()
    {
        _seekRanges?.Clear();
        _seekRangeBytes = 0;
    }

    /// <summary>
    /// Fetches bytes a strict seek stopped for into a range of their own, beside the buffer: a seek runs again from its start, so
    /// what it read before (bisection samples, the start of a scan) must stay at hand. A range that continues one already held
    /// grows it by a window; a new one is 64 KiB. The oldest bytes go once they pass a budget of four windows or 8 MiB.
    /// </summary>
    public async ValueTask FetchSeekRangeAsync(long offset, int count, CancellationToken cancellationToken)
    {
        _seekRanges ??= [];
        int extend = _seekRanges.FindIndex(r => r.Offset + r.Length == offset);
        int size = (int)Math.Min(extend >= 0 ? Math.Max(count, WindowSize) : Math.Max(count, 1 << 16), Math.Max(0, Length - offset));
        if (size <= 0)
        {
            return;
        }

        byte[] data;
        int at;
        if (extend >= 0)
        {
            (long start, byte[] old, int length) = _seekRanges[extend];
            data = old.Length - length >= size ? old : new byte[length + size];
            if (data != old)
            {
                Array.Copy(old, data, length);
            }

            at = length;
            _seekRanges[extend] = (start, data, length);
        }
        else
        {
            data = new byte[size];
            at = 0;
            _seekRanges.Add((offset, data, 0));
            extend = _seekRanges.Count - 1;
        }

        _stream.Position = offset;
        _stale = true;
        int read = await _stream.ReadAtLeastAsync(data.AsMemory(at, size), size, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        (long rangeStart, _, int held) = _seekRanges[extend];
        _seekRanges[extend] = (rangeStart, data, held + read);
        _seekRangeBytes += read;

        // Over budget: drop the oldest ranges, then the start of the newest.
        long budget = Math.Max(4L * WindowSize, 8 << 20);
        while (_seekRangeBytes > budget && _seekRanges.Count > 1)
        {
            int oldest = extend == 0 ? 1 : 0;
            _seekRangeBytes -= _seekRanges[oldest].Length;
            _seekRanges.RemoveAt(oldest);
            extend -= oldest < extend ? 1 : 0;
        }

        if (_seekRangeBytes > budget)
        {
            (long s, byte[] d, int l) = _seekRanges[0];
            int drop = (int)(_seekRangeBytes - budget);
            _seekRanges[0] = (s + drop, d[drop..l], l - drop);
            _seekRangeBytes = l - drop;
        }
    }

    /// <summary>
    /// A read of the stream while gated: from a seek's ranges when they hold the bytes, else a blocking read, counted (or in strict
    /// mode a <see cref="MissingBytesException"/>). Returns 0 at the end.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int GatedRead(Span<byte> destination)
    {
        long at = _bufferFilePosition + _bufferEnd;
        if (_ended || (CanSeek && at >= Length))
        {
            return 0;
        }

        if (_seekRanges is { Count: > 0 })
        {
            foreach ((long offset, byte[] data, int length) in _seekRanges)
            {
                if (at >= offset && at < offset + length)
                {
                    int n = (int)Math.Min(destination.Length, offset + length - at);
                    data.AsSpan((int)(at - offset), n).CopyTo(destination);
                    _stale = true;
                    return n;
                }
            }
        }

        if (Strict)
        {
            _need = (at, destination.Length);
            throw new MissingBytesException();
        }

        SyncStream();
        int read = _stream.Read(destination);
        CountBlocking(read);
        return read;
    }

    /// <summary>Fills the buffer from the stream, synchronously.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int StreamFill()
    {
        SyncStream();
        return _stream.Read(_buffer, 0, BufferSize);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int StreamRead(Span<byte> destination)
    {
        SyncStream();
        return _stream.Read(destination);
    }

    /// <summary>Puts the stream back where the buffer ends after reads from a seek's ranges moved it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SyncStream()
    {
        if (_stale)
        {
            _stream.Position = _bufferFilePosition + _bufferEnd;
            _stale = false;
        }
    }

    private void CountBlocking(int bytes)
    {
        BlockingReads++;
        BlockingBytes += Math.Max(bytes, 0);
        VideoTracer.BlockingRead(FormatName, bytes);
    }

    private void Grow(int size)
    {
        // Double at least, so a window that creeps up is not copied each time.
        size = (int)Math.Min(Math.Max(size, 2L * _buffer.Length), Array.MaxLength);
        byte[] bigger = ArrayPool<byte>.Shared.Rent(size);
        Array.Copy(_buffer, 0, bigger, 0, _bufferEnd);
        ReturnBuffer();
        _buffer = bigger;
        _rented = true;
    }

    private void ReturnBuffer()
    {
        if (_rented)
        {
            _rented = false;
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = [];
        }
    }

    /// <summary>Stops a strict gated parse at a read of bytes not yet fetched; <see cref="Needed"/> says which.</summary>
    internal sealed class MissingBytesException : Exception
    {
        public MissingBytesException()
            : base("The bytes are being fetched.")
        {
        }
    }
}
