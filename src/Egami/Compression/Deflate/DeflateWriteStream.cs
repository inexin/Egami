using System.Buffers;
using System.Buffers.Binary;

using Egami.Formats;

namespace Egami.Compression;

/// <summary>
/// A write-only stream that compresses what is written to it with Deflate (RFC 1951), raw or framed as zlib (RFC 1950) or gzip
/// (RFC 1952), and writes the result to another stream, in managed code.
/// </summary>
/// <remarks>
/// <para>
/// The stream collects the data into chunks and compresses each chunk with <see cref="DeflateCompressor"/>, giving it the 32 KiB
/// before it as history, so matches reach across chunk edges and the output is hardly larger than that of one call over the
/// whole data. The blocks of one chunk continue the bits of the one before, so there is no padding between chunks. A stream of
/// at most one chunk is byte for byte what <see cref="DeflateCompressor.Compress"/> writes for the same data and level; that is
/// libdeflate's output.
/// </para>
/// <para>
/// A chunk of 1 MiB (<see cref="DefaultChunkSize"/>) holds memory to about 1 MiB of input and the same of output, and costs
/// well under 1% in size against <see cref="WholeStream"/>. Larger chunks compress a little better and use more memory;
/// <see cref="WholeStream"/> keeps all the data until the stream ends and compresses it in one go. The output depends only on the data,
/// the level and the chunk size, not on how the data was cut into writes.
/// </para>
/// <para>
/// Disposing the stream compresses the last chunk and writes the end of the stream (and the checksum for zlib and gzip), so
/// dispose it before using the output. <see cref="Flush"/> flushes the output stream only: it does not end a block, since that
/// would cost compression.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/CompressionSamples.cs" region="deflate-write-stream"/>
/// </example>
public sealed class DeflateWriteStream : Stream
{
    /// <summary>The smallest chunk size, 64 KiB.</summary>
    public const int MinChunkSize = 64 * 1024;

    /// <summary>The default chunk size, 1 MiB.</summary>
    public const int DefaultChunkSize = 1 << 20;

    /// <summary>
    /// A chunk size that puts the whole stream in one chunk: the data is kept until the stream ends and compressed in one call,
    /// as <see cref="DeflateCompressor.Compress"/> would, at any size (up to about 2 GiB; past that the stream goes on in chunks of
    /// that size).
    /// </summary>
    public const int WholeStream = int.MaxValue;

    // The most a buffer holds: the history and a chunk. A chunk's compressed bound, about 0.1% over its length, must fit an
    // array too.
    private const int MaxBuffer = 0x7FFFFFC7 - (4 << 20);

    private readonly Stream _output;
    private readonly bool _leaveOpen;
    private readonly DeflateCompressor _compressor;
    private readonly DeflateStrategy _strategy;
    private readonly DeflateFormat _format;
    private readonly int _chunkSize;

    // The history (the first _historyLength bytes) and then the chunk being filled, up to _filled.
    private byte[] _buffer;
    private int _historyLength;
    private int _filled;
    private byte[]? _packed;
    private ulong _bitbuf;
    private uint _bitcount;
    private bool _headerWritten;
    private bool _finished;
    private long _totalIn;
    private uint _checksum;

    /// <summary>Creates a stream that compresses into <paramref name="output"/>.</summary>
    /// <param name="output">Where the compressed data goes.</param>
    /// <param name="level">The compression level, 0 (stored) to 12 (smallest); 6 is the default. See <see cref="DeflateCompressor"/>.</param>
    /// <param name="format">The framing: zlib (the default, as PNG and TIFF use), raw Deflate or gzip.</param>
    /// <param name="chunkSize">
    /// How much data is compressed at once: <see cref="MinChunkSize"/> or more, up to <see cref="WholeStream"/>. Defaults to 1 MiB.
    /// </param>
    /// <param name="leaveOpen">Whether <paramref name="output"/> stays open when this stream is disposed.</param>
    /// <exception cref="ArgumentNullException"><paramref name="output"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="output"/> cannot be written to.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="level"/> is outside 0 to 12, <paramref name="chunkSize"/> is below <see cref="MinChunkSize"/>, or
    /// <paramref name="format"/> is not a <see cref="DeflateFormat"/>.
    /// </exception>
    public DeflateWriteStream(Stream output, int level = DeflateCompressor.DefaultLevel, DeflateFormat format = DeflateFormat.ZLib,
        int chunkSize = DefaultChunkSize, bool leaveOpen = false)
        : this(output, level, DeflateStrategy.Standard, format, chunkSize, leaveOpen)
    {
    }

    internal DeflateWriteStream(Stream output, int level, DeflateStrategy strategy, DeflateFormat format, int chunkSize, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
        {
            throw new ArgumentException("The output stream cannot be written to.", nameof(output));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(level, DeflateCompressor.MinLevel);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(level, DeflateCompressor.MaxLevel);
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkSize, MinChunkSize);
        if (format is not (DeflateFormat.Raw or DeflateFormat.ZLib or DeflateFormat.Gzip))
        {
            throw new ArgumentOutOfRangeException(nameof(format));
        }

        _output = output;
        _leaveOpen = leaveOpen;
        _strategy = strategy;
        _format = format;
        _chunkSize = Math.Min(chunkSize, MaxBuffer - DeflateCompressor.HistorySize);
        _compressor = DeflateCompressorPool.Rent(level, strategy);
        _buffer = ArrayPool<byte>.Shared.Rent(Math.Min(_chunkSize, 1 << 16) + DeflateCompressor.HistorySize);
        _checksum = format == DeflateFormat.ZLib ? 1u : 0u;
    }

    /// <summary>Gets the chunk size in use.</summary>
    internal int ChunkSize => _chunkSize;

    /// <inheritdoc/>
    public override bool CanRead => false;

    /// <inheritdoc/>
    public override bool CanSeek => false;

    /// <inheritdoc/>
    public override bool CanWrite => !_finished && _output.CanWrite;

    /// <inheritdoc/>
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc/>
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <inheritdoc/>
    public override void Flush()
    {
        _output.Flush();
    }

    /// <inheritdoc/>
    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        return _output.FlushAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }

    /// <inheritdoc/>
    public override long Seek(long offset, SeekOrigin origin)
    {
        throw new NotSupportedException();
    }

    /// <inheritdoc/>
    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    /// <inheritdoc/>
    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        Write(new ReadOnlySpan<byte>(buffer, offset, count));
    }

    /// <inheritdoc/>
    public override void WriteByte(byte value)
    {
        Write([value]);
    }

    /// <inheritdoc/>
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_finished, this);
        while (!buffer.IsEmpty)
        {
            if (_filled - _historyLength == _chunkSize)
            {
                WritePacked(CompressChunk(isFinal: false));
            }

            buffer = buffer[Append(buffer)..];
        }
    }

    /// <inheritdoc/>
    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        await WriteAsync(new ReadOnlyMemory<byte>(buffer, offset, count), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_finished, this);
        while (!buffer.IsEmpty)
        {
            if (_filled - _historyLength == _chunkSize)
            {
                ReadOnlyMemory<byte> packed = CompressChunk(isFinal: false);
                if (!_headerWritten)
                {
                    await _output.WriteAsync(Header(), cancellationToken).ConfigureAwait(false);
                }

                await _output.WriteAsync(packed, cancellationToken).ConfigureAwait(false);
            }

            buffer = buffer[Append(buffer.Span)..];
        }
    }

    /// <summary>Compresses the data still held, writes the end of the stream and, unless left open, disposes the output.</summary>
    /// <param name="disposing">Whether this is a call to <see cref="Stream.Dispose()"/>.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_finished)
        {
            try
            {
                Finish();
            }
            finally
            {
                _finished = true;
                Release();
                if (!_leaveOpen)
                {
                    _output.Dispose();
                }
            }
        }

        base.Dispose(disposing);
    }

    /// <summary>Compresses the data still held, writes the end of the stream and, unless left open, disposes the output.</summary>
    /// <returns>A task that ends when the output has been written.</returns>
    public override async ValueTask DisposeAsync()
    {
        if (!_finished)
        {
            try
            {
                if (!_headerWritten)
                {
                    await _output.WriteAsync(Header()).ConfigureAwait(false);
                }

                await _output.WriteAsync(FinalChunk()).ConfigureAwait(false);
                await _output.WriteAsync(Trailer()).ConfigureAwait(false);
            }
            finally
            {
                _finished = true;
                Release();
                if (!_leaveOpen)
                {
                    await _output.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        await base.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    private void Finish()
    {
        if (!_headerWritten)
        {
            _output.Write(Header().Span);
        }

        _output.Write(FinalChunk().Span);
        _output.Write(Trailer().Span);
    }

    private void WritePacked(ReadOnlyMemory<byte> packed)
    {
        if (!_headerWritten)
        {
            _output.Write(Header().Span);
        }

        _output.Write(packed.Span);
    }

    /// <summary>The frame's header, written before the first bytes.</summary>
    private ReadOnlyMemory<byte> Header()
    {
        _headerWritten = true;
        byte[] header = new byte[10];
        int n = DeflateCompressor.WriteFrameHeader(_format, _compressor.Level, header);
        return header.AsMemory(0, n);
    }

    /// <summary>Copies what fits of <paramref name="data"/> into the chunk, folding it into the checksum; returns how much.</summary>
    private int Append(ReadOnlySpan<byte> data)
    {
        int room = _chunkSize - (_filled - _historyLength);
        int n = Math.Min(room, data.Length);
        if (_filled + n > _buffer.Length)
        {
            byte[] bigger = ArrayPool<byte>.Shared.Rent((int)Math.Min((long)MaxBuffer, Math.Max((long)_filled + n, (long)_buffer.Length * 2)));
            Buffer.BlockCopy(_buffer, 0, bigger, 0, _filled);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = bigger;
        }

        data[..n].CopyTo(_buffer.AsSpan(_filled));
        _filled += n;
        _totalIn += n;
        ReadOnlySpan<byte> added = data[..n];
        if (_format == DeflateFormat.ZLib)
        {
            _checksum = Adler32.Update(_checksum, added);
        }
        else if (_format == DeflateFormat.Gzip)
        {
            _checksum = Crc32.Update(_checksum, added);
        }

        return n;
    }

    /// <summary>Compresses the chunk in the buffer and moves its last 32 KiB to the front as the next chunk's history.</summary>
    private ReadOnlyMemory<byte> CompressChunk(bool isFinal)
    {
        int chunkLength = _filled - _historyLength;
        int needed = DeflateCompressor.GetMaxChunkLength(chunkLength);
        if (_packed is null || _packed.Length < needed)
        {
            if (_packed is not null)
            {
                ArrayPool<byte>.Shared.Return(_packed);
            }

            _packed = ArrayPool<byte>.Shared.Rent(needed);
        }

        int written = _compressor.CompressChunk(_buffer.AsSpan(0, _filled), _historyLength, isFinal, ref _bitbuf, ref _bitcount, _packed);

        // The next chunk's history is the end of what has been compressed so far.
        int keep = Math.Min(_filled, DeflateCompressor.HistorySize);
        Buffer.BlockCopy(_buffer, _filled - keep, _buffer, 0, keep);
        _historyLength = keep;
        _filled = keep;
        return _packed.AsMemory(0, written);
    }

    /// <summary>The last chunk, with its last block final.</summary>
    private ReadOnlyMemory<byte> FinalChunk()
    {
        if (_totalIn == 0)
        {
            // An empty stream is a single empty stored block, as libdeflate writes it.
            return new byte[] { 1, 0, 0, 0xFF, 0xFF };
        }

        return CompressChunk(isFinal: true);
    }

    /// <summary>The frame's trailer: the Adler-32 for zlib, the CRC-32 and length for gzip, nothing for raw.</summary>
    private ReadOnlyMemory<byte> Trailer()
    {
        switch (_format)
        {
            case DeflateFormat.ZLib:
                byte[] adler = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(adler, _checksum);
                return adler;
            case DeflateFormat.Gzip:
                byte[] crc = new byte[8];
                BinaryPrimitives.WriteUInt32LittleEndian(crc, _checksum);
                BinaryPrimitives.WriteUInt32LittleEndian(crc.AsSpan(4), (uint)_totalIn);
                return crc;
            default:
                return default;
        }
    }

    private void Release()
    {
        DeflateCompressorPool.Return(_compressor, _strategy);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = [];
        if (_packed is not null)
        {
            ArrayPool<byte>.Shared.Return(_packed);
            _packed = null;
        }
    }
}
