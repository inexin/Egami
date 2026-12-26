using System.Buffers;
using System.Buffers.Binary;

using Egami.Compression;

namespace Egami.Formats;

/// <summary>Fills a band's buffer with its uncompressed bytes and returns how many.</summary>
internal delegate int BandFill(Span<byte> buffer);

/// <summary>
/// Writes one zlib stream (RFC 1950) whose data is compressed in bands on several threads. Each band is compressed on its own
/// by <see cref="DeflateCompressor"/> with the 32 KiB of data before it as history, so matches reach across band edges, and is
/// ended by an empty stored block (zlib's sync flush), which pads it to a byte boundary so the bands join into one Deflate
/// stream: a stored block must start on a byte boundary of the whole stream, which a band compressed alone can only know if it
/// starts on one. An empty final block ends the stream, and the Adler-32 of the whole is combined from each band's. A band's
/// bytes depend only on its data, the 32 KiB before it and the settings, and the caller cuts the bands at fixed sizes, so the
/// file never depends on how many threads ran.
/// </summary>
/// <remarks>
/// A band needs the end of the band before it as history, which is available once that band's data is ready, so only the
/// filtering and the compression itself run in parallel, as bands queue up behind each other's data.
/// </remarks>
internal sealed class ParallelDeflateWriter : IDisposable
{
    /// <summary>The uncompressed size a band aims for: 1 MiB.</summary>
    internal const int BandSize = 1 << 20;

    private readonly Stream _output;
    private readonly int _level;
    private readonly DeflateStrategy _strategy;
    private readonly int _inFlight;
    private readonly Queue<Task<Band>> _pending = new();
    private Task<Tail> _lastTail = Task.FromResult(new Tail([], 0));
    private uint _adler = 1;
    private bool _finished;

    /// <summary>Starts the stream, writing its zlib header.</summary>
    /// <param name="output">Where the stream goes; left open.</param>
    /// <param name="level">The Deflate level, 0 to 12.</param>
    /// <param name="strategy">How blocks are filled.</param>
    /// <param name="maxParallelism">How many bands may compress at once; 1 compresses each on the calling thread as it comes.</param>
    internal ParallelDeflateWriter(Stream output, int level, DeflateStrategy strategy, int maxParallelism)
    {
        _output = output;
        _level = strategy == DeflateStrategy.Standard ? level : 1;
        _strategy = strategy;
        _inFlight = maxParallelism <= 1 ? 0 : maxParallelism;
        Span<byte> header = stackalloc byte[2];
        DeflateCompressor.WriteFrameHeader(DeflateFormat.ZLib, _level, header);
        output.Write(header);
    }

    /// <summary>
    /// Adds the next band. <paramref name="fill"/> writes the band's uncompressed bytes into the buffer it is given, at least
    /// <paramref name="capacity"/> long, and returns how many; it runs on another thread when threads are allowed, so it may only
    /// use data the caller leaves alone, and it owns any buffers it captures.
    /// </summary>
    public void Add(int capacity, BandFill fill)
    {
        ObjectDisposedException.ThrowIf(_finished, this);
        Task<Tail> previous = _lastTail;
        TaskCompletionSource<Tail> tail = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _lastTail = tail.Task;
        if (_inFlight == 0)
        {
            Write(Prepare(capacity, fill, previous.GetAwaiter().GetResult(), tail));
            return;
        }

        while (_pending.Count >= _inFlight)
        {
            Write(_pending.Dequeue().GetAwaiter().GetResult());
        }

        _pending.Enqueue(Task.Run(async () =>
        {
            byte[] window = ArrayPool<byte>.Shared.Rent(DeflateCompressor.HistorySize + capacity);
            int length;
            Tail history;
            try
            {
                length = fill(window.AsSpan(DeflateCompressor.HistorySize, capacity));
                history = await previous.ConfigureAwait(false);
            }
            catch (Exception e)
            {
                ArrayPool<byte>.Shared.Return(window);
                tail.TrySetException(e);
                throw;
            }

            return CompressBand(window, length, history, tail);
        }));
    }

    /// <summary>Writes the bands still compressing, the final block and the Adler-32 trailer.</summary>
    public void Finish()
    {
        while (_pending.Count > 0)
        {
            Write(_pending.Dequeue().GetAwaiter().GetResult());
        }

        _finished = true;

        // An empty final block with the static codes: BFINAL 1, BTYPE 01, then the 7-bit end-of-block code 0, as zlib ends a
        // stream after a sync flush; the bands left the stream on a byte boundary.
        Span<byte> end = [0x03, 0x00, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32BigEndian(end[2..], _adler);
        _output.Write(end);
        ReturnTail();
    }

    /// <summary>Waits for any band still compressing, so no worker outlives the buffers it uses, and drops the results.</summary>
    public void Dispose()
    {
        _finished = true;
        while (_pending.Count > 0)
        {
            Task<Band> task = _pending.Dequeue();
            try
            {
                task.GetAwaiter().GetResult().Dispose();
            }
            catch (Exception)
            {
                // The encode already failed; the first exception is the one that matters.
            }
        }

        ReturnTail();
    }

    private void ReturnTail()
    {
        Task<Tail> last = _lastTail;
        _lastTail = Task.FromResult(new Tail([], 0));
        if (last.IsCompletedSuccessfully && last.Result.Array.Length != 0)
        {
            ArrayPool<byte>.Shared.Return(last.Result.Array);
        }
    }

    /// <summary>Fills and compresses a band on the calling thread.</summary>
    private Band Prepare(int capacity, BandFill fill, Tail history, TaskCompletionSource<Tail> tail)
    {
        byte[] window = ArrayPool<byte>.Shared.Rent(DeflateCompressor.HistorySize + capacity);
        int length;
        try
        {
            length = fill(window.AsSpan(DeflateCompressor.HistorySize, capacity));
        }
        catch (Exception e)
        {
            ArrayPool<byte>.Shared.Return(window);
            tail.TrySetException(e);
            throw;
        }

        return CompressBand(window, length, history, tail);
    }

    /// <summary>
    /// Compresses the band in <paramref name="window"/> (its data starts at the history size) with <paramref name="history"/>
    /// placed before it, and hands the end of both on as the next band's history. Takes over the history array and, once
    /// it returns, the window.
    /// </summary>
    private Band CompressBand(byte[] window, int length, Tail history, TaskCompletionSource<Tail> next)
    {
        int start = DeflateCompressor.HistorySize;
        DeflateCompressor? compressor = null;
        byte[]? packed = null;
        try
        {
            history.Array.AsSpan(0, history.Length).CopyTo(window.AsSpan(start - history.Length));
            if (history.Array.Length != 0)
            {
                ArrayPool<byte>.Shared.Return(history.Array);
            }

            int keep = Math.Min(DeflateCompressor.HistorySize, history.Length + length);
            byte[] tail = ArrayPool<byte>.Shared.Rent(DeflateCompressor.HistorySize);
            window.AsSpan(start + length - keep, keep).CopyTo(tail);
            next.SetResult(new Tail(tail, keep));

            uint adler = Adler32.Update(1, window.AsSpan(start, length));
            if (length == 0)
            {
                return new Band([], 0, adler, 0);
            }

            compressor = DeflateCompressorPool.Rent(_level, _strategy);
            packed = ArrayPool<byte>.Shared.Rent(DeflateCompressor.GetMaxChunkLength(length));
            ulong bitbuf = 0;
            uint bitcount = 0;
            int written = compressor.CompressChunk(window.AsSpan(start - history.Length, history.Length + length), history.Length,
                isFinal: false, ref bitbuf, ref bitcount, packed, independent: true);

            // Sync flush: an empty stored block, BFINAL 0 and BTYPE 00 in the next 3 bits, then padding to a byte boundary
            // (a second byte if the header does not fit the first), then LEN 0 and NLEN 0xFFFF.
            packed[written++] = (byte)bitbuf;
            if (bitcount > 5)
            {
                packed[written++] = 0;
            }

            packed[written++] = 0;
            packed[written++] = 0;
            packed[written++] = 0xFF;
            packed[written++] = 0xFF;
            Band band = new(packed, written, adler, length);
            packed = null;
            return band;
        }
        catch (Exception e)
        {
            next.TrySetException(e);
            throw;
        }
        finally
        {
            if (compressor is not null)
            {
                DeflateCompressorPool.Return(compressor, _strategy);
            }

            if (packed is not null)
            {
                ArrayPool<byte>.Shared.Return(packed);
            }

            ArrayPool<byte>.Shared.Return(window);
        }
    }

    /// <summary>Writes a band's bytes and folds its checksum into the stream's.</summary>
    private void Write(Band band)
    {
        using (band)
        {
            _output.Write(band.Packed.AsSpan(0, band.Written));
            _adler = Adler32.Combine(_adler, band.Adler, band.Length);
        }
    }

    /// <summary>The last bytes of the data so far, up to the history size, in a pooled array.</summary>
    private readonly record struct Tail(byte[] Array, int Length);

    /// <summary>One compressed band: its bytes, ending on a byte boundary, and the Adler-32 and length of what went in.</summary>
    private sealed record Band(byte[] Packed, int Written, uint Adler, int Length) : IDisposable
    {
        public void Dispose()
        {
            if (Packed.Length != 0)
            {
                ArrayPool<byte>.Shared.Return(Packed);
            }
        }
    }
}
