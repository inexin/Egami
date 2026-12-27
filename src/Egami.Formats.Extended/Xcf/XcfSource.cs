using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

using Egami.Compression.Lzma;

namespace Egami.Formats.Extended.Xcf;

/// <summary>
/// The bytes of an XCF file, decompressed, addressed by offset. An uncompressed file is read from the input only as far as
/// the offsets asked for, so reading the headers does not read the pixels; so is a compressed one opened to probe it. What a
/// compressed file inflates to is memory of the load, counted against <see cref="SafetyLimits.MaxTotalBytes"/>.
/// </summary>
internal sealed class XcfSource : IDisposable
{
    private const int FirstBlock = 64 * 1024;

    private readonly EgamiInput _input;
    private readonly byte[]? _xz;
    private readonly int _xzLength;
    private readonly long _xzDecoded;
    private readonly Stream? _gzip;
    private readonly List<IMemoryOwner<byte>> _blocks = [];
    private bool _probe;
    private byte[]? _pooled;
    private Memory<byte> _data;
    private int _length;
    private bool _complete;

    private XcfSource(EgamiInput input, byte[] data, int length, bool complete, byte[]? pooled)
    {
        (_input, _data, _length, _complete, _pooled) = (input, data, length, complete, pooled);
    }

    private XcfSource(EgamiInput input, Stream gzip)
    {
        (_input, _gzip) = (input, gzip);
    }

    private XcfSource(EgamiInput input, byte[] xz, int length, long decoded)
    {
        (_input, _xz, _xzLength, _xzDecoded) = (input, xz, length, decoded);
    }

    /// <summary>Gets the bytes of the load's memory the inflated file takes; 0 for a file that is not compressed.</summary>
    public long Held => _blocks.Sum(b => (long)b.Memory.Length);

    /// <summary>Gets how many bytes are held that are the file's.</summary>
    public int Length => _length;

    /// <summary>Opens the input's data; a gzip or xz file is inflated whole, or with <paramref name="probe"/> as far as is asked for.</summary>
    public static XcfSource Open(EgamiInput input, bool probe = false)
    {
        byte[] data = ArrayPool<byte>.Shared.Rent(4096);
        int length = 0;
        int read;
        while (length < 6 && (read = input.Read(data.AsSpan(length))) > 0)
        {
            length += read;
        }

        if (!IsCompressed(data.AsSpan(0, length)))
        {
            return new XcfSource(input, data, length, complete: false, pooled: data);
        }

        byte[] rest = InputData.ReadToEnd(input, Array.MaxLength, out int more);
        input.CheckMemory((long)length + more);
        byte[] whole = new byte[length + more];
        data.AsSpan(0, length).CopyTo(whole);
        rest.AsSpan(0, more).CopyTo(whole.AsSpan(length));
        ArrayPool<byte>.Shared.Return(data);
        return Open(input, whole, whole.Length, probe);
    }

    /// <summary>Opens a file held in memory; see <see cref="Open(EgamiInput, bool)"/>.</summary>
    public static XcfSource Open(EgamiInput input, byte[] data, int length, bool probe = false)
    {
        ReadOnlySpan<byte> bytes = data.AsSpan(0, length);
        if (!IsCompressed(bytes))
        {
            return new XcfSource(input, data, length, complete: true, pooled: null);
        }

        SafetyLimits limits = input.Context.Limits;
        long budget = Math.Min(limits.MaxTotalBytes, Array.MaxLength);
        XcfSource? source = null;
        try
        {
            if (data[0] == 0xFD)
            {
                long size = XzDecoder.DecodedLength(bytes);
                source = new XcfSource(input, data, length, size) { _probe = probe };
                if (!probe)
                {
                    if (size > budget)
                    {
                        throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limits.MaxTotalBytes, size);
                    }

                    source.Block((int)size);
                    source._length = XzDecoder.Decode(bytes, source._data.Span);
                    source._complete = true;
                }
            }
            else
            {
                source = new XcfSource(input, new GZipStream(new MemoryStream(data, 0, length, writable: false), CompressionMode.Decompress)) { _probe = probe };
                if (!probe)
                {
                    // The trailer says how long the data is (modulo 2^32), which spares growing to it. Deflate gives at most
                    // 1032 bytes for one, so a trailer cannot ask for much more than the file could hold.
                    long said = length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[(length - 4)..]) : 0;
                    source.Block((int)Math.Min(Math.Max(Math.Min(said, 1032L * length), 1), budget));
                    source.Has(Array.MaxLength);
                }
            }

            return source;
        }
        catch
        {
            source?.Dispose();
            throw;
        }
    }

    /// <summary>Returns the buffers; spans and streams from the source are not to be used after.</summary>
    public void Dispose()
    {
        if (_pooled is not null)
        {
            ArrayPool<byte>.Shared.Return(_pooled);
            _pooled = null;
        }

        foreach (IMemoryOwner<byte> block in _blocks)
        {
            block.Dispose();
        }

        _blocks.Clear();
        _gzip?.Dispose();
        (_data, _length, _complete) = (default, 0, true);
    }

    /// <summary>Returns <paramref name="count"/> bytes at <paramref name="offset"/>.</summary>
    /// <exception cref="CorruptDataException">The file ends before them.</exception>
    public ReadOnlySpan<byte> Bytes(long offset, int count)
    {
        if (offset < 0 || count < 0 || offset > Array.MaxLength - count || !Has((int)offset + count))
        {
            throw new CorruptDataException("XCF", offset, $"the file ends before the {count} bytes at {offset}.");
        }

        return _data.Span.Slice((int)offset, count);
    }

    /// <summary>Returns up to <paramref name="max"/> bytes at <paramref name="offset"/>, as many as the file has.</summary>
    public ReadOnlySpan<byte> UpTo(long offset, int max)
    {
        if (offset < 0 || offset > int.MaxValue - max)
        {
            throw new CorruptDataException("XCF", offset, $"an offset of {offset} is outside the file.");
        }

        Has((int)offset + max);
        return offset >= _length ? default : _data.Span.Slice((int)offset, (int)Math.Min(max, _length - offset));
    }

    /// <summary>Returns a stream of up to <paramref name="max"/> bytes at <paramref name="offset"/>, as many as the file has.</summary>
    public Stream StreamAt(long offset, int max)
    {
        int count = UpTo(offset, max).Length;
        ReadOnlyMemory<byte> bytes = count == 0 ? default : _data.Slice((int)offset, count);

        // A large block of a load's memory is not an array, which a MemoryStream needs.
        return MemoryMarshal.TryGetArray(bytes, out ArraySegment<byte> array)
            ? new MemoryStream(array.Array!, array.Offset, count, writable: false)
            : new MemoryView(bytes);
    }

    private static bool IsCompressed(ReadOnlySpan<byte> data)
    {
        if (data is [(byte)'B', (byte)'Z', (byte)'h', ..])
        {
            throw new UnsupportedFormatException("XCF: bzip2 compression is not read. Decompress the file first, or save it as .xcf, .xcf.gz or .xcf.xz.");
        }

        return data is [0x1F, 0x8B, ..] or [0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', ..];
    }

    /// <summary>Reads on until <paramref name="end"/> bytes are held, or the data ends.</summary>
    private bool Has(int end)
    {
        while (_length < end && !_complete)
        {
            if (_xz is not null)
            {
                Unpack(end);
            }
            else if (_gzip is not null)
            {
                Inflate(end);
            }
            else
            {
                Read(end);
            }
        }

        return _length >= end;
    }

    /// <summary>Reads more of an uncompressed file from the input.</summary>
    private void Read(int end)
    {
        if (_length == _data.Length || end > _data.Length)
        {
            int grown = (int)Math.Min(Math.Max((long)_data.Length * 2, Math.Min(end, _data.Length * 4L)), Array.MaxLength);
            if (grown > _data.Length)
            {
                _input.CheckMemory(grown);
                byte[] larger = ArrayPool<byte>.Shared.Rent(grown);
                _data.Span[.._length].CopyTo(larger);
                ArrayPool<byte>.Shared.Return(_pooled!);
                _data = _pooled = larger;
            }
        }

        int read = _input.Read(_data.Span[_length..]);
        _length += read;
        _complete = read == 0;
    }

    /// <summary>Takes a block of the load's memory, which holds what was held so far.</summary>
    private void Block(int size)
    {
        IMemoryOwner<byte> block = _input.RentScratch(size);
        _data.Span[.._length].CopyTo(block.Memory.Span);
        _data = block.Memory[..size];

        // A probe's caller may still hold a span of an earlier block; a load inflates before anything reads.
        if (!_probe)
        {
            foreach (IMemoryOwner<byte> old in _blocks)
            {
                old.Dispose();
            }

            _blocks.Clear();
        }

        _blocks.Add(block);
    }

    /// <summary>Decodes an xz file from its start into a block that holds at least <paramref name="end"/> bytes, or all of it.</summary>
    private void Unpack(int end)
    {
        long budget = Math.Min(_input.Context.Limits.MaxTotalBytes, Array.MaxLength);
        int size = (int)Math.Min(Math.Max(Math.Max(end, _data.Length * 2L), FirstBlock), Math.Min(_xzDecoded, budget));
        if (size <= _data.Length)
        {
            if (_xzDecoded > budget)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), _input.Context.Limits.MaxTotalBytes, _xzDecoded);
            }

            _complete = true;
            return;
        }

        // Earlier blocks are kept: a span of one may still be in use.
        Block(size);
        if (XzDecoder.DecodePartial(_xz.AsSpan(0, _xzLength), _data.Span) < size)
        {
            throw new CorruptDataException("XCF", _length, "the xz data is damaged or ends early.");
        }

        _length = size;
        _complete = size == _xzDecoded;
    }

    /// <summary>Inflates more of a gzip file.</summary>
    private void Inflate(int end)
    {
        try
        {
            int next = -1;
            if (_length == _data.Length)
            {
                // Full: is there more at all?
                if (_length > 0 && (next = _gzip!.ReadByte()) < 0)
                {
                    _complete = true;
                    return;
                }

                long budget = Math.Min(_input.Context.Limits.MaxTotalBytes, Array.MaxLength);
                if (_length >= budget)
                {
                    throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), _input.Context.Limits.MaxTotalBytes, _length + 1L);
                }

                Block((int)Math.Min(Math.Max(_length * 2L, FirstBlock), budget));
                if (next >= 0)
                {
                    _data.Span[_length++] = (byte)next;
                }

                if (_length >= end)
                {
                    return;
                }
            }

            int read = _gzip!.Read(_data.Span[_length..]);
            _length += read;
            _complete = read == 0 && _length < _data.Length;
        }
        catch (InvalidDataException e)
        {
            throw new CorruptDataException("XCF", _length, $"the gzip data is damaged. {e.Message}");
        }
    }

    /// <summary>A read-only stream over memory that is not an array.</summary>
    private sealed class MemoryView(ReadOnlyMemory<byte> data) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(Span<byte> buffer)
        {
            int count = Math.Min(buffer.Length, data.Length - _position);
            data.Span.Slice(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
