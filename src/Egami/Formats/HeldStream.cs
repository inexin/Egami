namespace Egami.Formats;

/// <summary>
/// A seekable stream as far as it has been read: a reader sees the whole length, and a read of bytes not held yet records where
/// (<see cref="Missing"/>) and throws, for the caller to read them asynchronously and start over.
/// </summary>
internal sealed class HeldStream(long length) : Stream
{
    // In order of their starts, never overlapping.
    private readonly List<(long Start, byte[] Bytes)> _held = [];
    private long _length = length;

    /// <summary>Gets the first read since <see cref="Restart"/> that asked for bytes not held, or <see langword="null"/>.</summary>
    public (long At, int Count)? Missing { get; private set; }

    /// <summary>Gets how many bytes are held.</summary>
    public long Held { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _length;

    public override long Position { get; set; }

    /// <summary>Forgets the missing read and goes back to the start.</summary>
    public void Restart()
    {
        Missing = null;
        Position = 0;
    }

    /// <summary>
    /// Returns the range to read for <see cref="Missing"/>: the block of <paramref name="block"/> bytes around it or more, so that
    /// reads near each other, forwards or backwards, are answered together, without what is held already.
    /// </summary>
    public (long Start, int Count) Wanted(long block)
    {
        (long at, int count) = Missing!.Value;
        long start = at / block * block;
        long end = Math.Max(at + count, start + block);
        foreach ((long from, byte[] bytes) in _held)
        {
            if (from + bytes.Length <= at)
            {
                start = Math.Max(start, from + bytes.Length);
            }
            else if (from > at)
            {
                end = Math.Min(end, from);
            }
        }

        return (start, (int)Math.Min(Math.Min(end, _length) - start, Array.MaxLength));
    }

    /// <summary>Holds what was read at <paramref name="start"/>; fewer bytes than asked for mean the stream ends there.</summary>
    public void Add(long start, byte[] bytes, int asked)
    {
        if (bytes.Length < asked)
        {
            _length = start + bytes.Length;
        }

        if (bytes.Length == 0)
        {
            return;
        }

        int index = 0;
        while (index < _held.Count && _held[index].Start < start)
        {
            index++;
        }

        _held.Insert(index, (start, bytes));
        Held += bytes.Length;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        long at = Position;
        if (buffer.IsEmpty || at >= _length)
        {
            return 0;
        }

        // The last range that starts at or before the position: a file of many pages holds many.
        int low = 0, high = _held.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) >>> 1;
            (low, high) = _held[middle].Start <= at ? (middle + 1, high) : (low, middle - 1);
        }

        if (high >= 0)
        {
            (long start, byte[] bytes) = _held[high];
            if (at >= start && at - start < bytes.Length)
            {
                int n = Math.Min(buffer.Length, bytes.Length - (int)(at - start));
                bytes.AsSpan((int)(at - start), n).CopyTo(buffer);
                Position = at + n;
                return n;
            }
        }

        Missing ??= (at, (int)Math.Min(buffer.Length, _length - at));
        throw new IOException("These bytes have not been read yet.");
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        return Position = offset + origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => Position,
            _ => _length,
        };
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
