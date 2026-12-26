using System.Net;
using System.Net.Http.Headers;

using Egami.Formats;

namespace Egami.Streaming;

/// <summary>
/// A stream that reads only the bytes asked for: an image read at offsets, where the wanted bytes lie far apart. The TIFF
/// reader reads such a stream at offsets, so a Cloud Optimized GeoTIFF's header and one window or one overview come without the
/// rest of the file. Used by <see cref="HttpRangeStream"/>, whose reads are HTTP range requests.
/// </summary>
internal interface IRangeSource
{
    /// <summary>Reads up to <paramref name="destination"/>.Length bytes at <paramref name="offset"/>; returns how many there were.</summary>
    int ReadAt(long offset, Span<byte> destination, CancellationToken cancellationToken);

    /// <summary>Fetches the ranges ahead of the reads that will want them, joining ranges that lie close together.</summary>
    void Prefetch(ReadOnlySpan<(long Offset, long Length)> ranges, CancellationToken cancellationToken);
}

/// <summary>
/// A read-only, seekable stream over a file on a web server, read with HTTP range requests (RFC 9110), so that
/// <see cref="Raster.Load(Stream, EgamiContext?, ReaderOptions?)"/>, <see cref="Raster.Probe(Stream, EgamiContext?, ReaderOptions?)"/>
/// and <see cref="RasterDecoder"/> read only the parts of a Cloud Optimized GeoTIFF they need: its header, IFDs and the tiles of
/// a <see cref="ReaderOptions.Region"/> or of the overview <see cref="ReaderOptions.MinimumSize"/> picks.
/// </summary>
/// <remarks>
/// <para>
/// The first request asks for the first 64 KB of the file (more when the first read wants more), what Egami reads first to tell
/// a file's format: it holds the header and the IFDs of a COG of up to a few thousand tiles, often the smallest overviews too,
/// and gives the file's length from its Content-Range.
/// Each later read that misses the stream's cache asks for the bytes it wants, at least 16 KB, and a load asks for all the
/// tiles of a row of tiles at once, so a 512 × 512 window takes one request for the header and one or two for its tiles (one
/// per row of tiles it touches); a probe takes one. A format read from start to end, such as PNG, asks for twice as much with
/// each request that follows the last, up to 4 MB. Fetched bytes stay in a cache of up to 64 MB, the least recently used
/// dropped first.
/// </para>
/// <para>
/// A server that answers a range request with the whole file (status 200) is read whole when the file is at most 16 MB, else
/// the stream throws <see cref="NotSupportedException"/>. When the first response carries a strong ETag, later requests send
/// it in If-Match, so a file replaced on the server while it is read gives an <see cref="IOException"/> instead of mixed bytes.
/// Every other failed request is an <see cref="IOException"/> naming the status. The client's
/// <see cref="HttpClient.Timeout"/> covers each request with its body: one that takes longer is an <see cref="IOException"/>.
/// </para>
/// <para>
/// <see cref="ReadAsync(Memory{byte}, CancellationToken)"/> sends its requests asynchronously; <see cref="Read(Span{byte})"/>
/// waits for them on a thread-pool thread. Raster's asynchronous loads and probes of this stream run the synchronous reader on
/// the thread pool rather than read the whole stream first, as they do with other streams. The stream is not safe for use
/// from several threads at once, as no stream is; reads are serialized.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/MapImages.cs" region="map-remote-window"/>
/// </example>
public sealed class HttpRangeStream : Stream, IRangeSource
{
    /// <summary>The least a request asks for, so neighbouring small reads come from the cache.</summary>
    internal const int MinimumRequest = 16 * 1024;

    /// <summary>
    /// What the first request asks for: the 64 KB Egami reads first to tell the format, which holds a COG's header and IFDs and
    /// often its smallest overviews, so that a probe takes one request.
    /// </summary>
    internal const int FirstRequest = 64 * 1024;

    /// <summary>The largest file read whole from a server that does not answer range requests.</summary>
    internal const long WholeFileLimit = 16L * 1024 * 1024;

    /// <summary>The most bytes the cache holds.</summary>
    internal const long CacheLimit = 64L * 1024 * 1024;

    /// <summary>The largest gap between two prefetched ranges that one request covers, rather than two.</summary>
    internal const int JoinGap = 64 * 1024;

    /// <summary>The largest single request a prefetch makes; longer spans are split.</summary>
    internal const int LargestRequest = 16 * 1024 * 1024;

    /// <summary>The most a read from start to end asks for at once; each request that follows the last doubles, up to it.</summary>
    internal const int LargestReadAhead = 4 * 1024 * 1024;

    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SortedList<long, Block> _blocks = [];
    private long _cached;
    private long _uses;
    private long _length = -1;
    private long _position;
    private long _lastEnd = -1;
    private long _lastSize;
    private EntityTagHeaderValue? _etag;
    private int _requests;
    private long _fetched;
    private bool _disposed;

    /// <summary>
    /// Opens a file on a web server for reading. Nothing is requested until the first read, or until <see cref="Length"/> is
    /// asked for; <see cref="OpenAsync"/> makes the first request at once.
    /// </summary>
    /// <param name="uri">The file's absolute http or https address.</param>
    /// <param name="client">
    /// The client to send the requests with, for its handler, headers, proxy and timeout; <see langword="null"/> for one the
    /// stream makes and disposes. A client given is not disposed.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="uri"/> is not an absolute http or https address.</exception>
    public HttpRangeStream(Uri uri, HttpClient? client = null)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"'{uri}' is not an absolute http or https address.", nameof(uri));
        }

        Uri = uri;
        _client = client ?? new HttpClient();
        _ownsClient = client is null;
    }

    /// <summary>Gets the file's address.</summary>
    public Uri Uri { get; }

    /// <summary>Gets how many HTTP requests the stream has sent.</summary>
    public int RequestCount => Volatile.Read(ref _requests);

    /// <summary>Gets how many bytes of the file the stream has received.</summary>
    public long BytesReceived => Interlocked.Read(ref _fetched);

    /// <inheritdoc/>
    public override bool CanRead => !_disposed;

    /// <inheritdoc/>
    public override bool CanSeek => !_disposed;

    /// <inheritdoc/>
    public override bool CanWrite => false;

    /// <summary>Gets the file's length, from the first response; asking for it before any read makes the first request.</summary>
    /// <exception cref="IOException">The request failed, or the server gave no length.</exception>
    /// <exception cref="NotSupportedException">The server does not answer range requests and the file is larger than 16 MB.</exception>
    public override long Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_length < 0)
            {
                Wait(ct => StartAsync(FirstRequest, ct), CancellationToken.None);
            }

            return _length;
        }
    }

    /// <inheritdoc/>
    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    /// <summary>Opens a file on a web server and makes the first request, which reads its first bytes and gives its length.</summary>
    /// <param name="uri">The file's absolute http or https address.</param>
    /// <param name="client">The client to send the requests with, or <see langword="null"/> for one the stream makes and disposes.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The stream, its first 64 KB read.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="uri"/> is not an absolute http or https address.</exception>
    /// <exception cref="IOException">The request failed, or the server gave no length.</exception>
    /// <exception cref="NotSupportedException">The server does not answer range requests and the file is larger than 16 MB.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public static async Task<HttpRangeStream> OpenAsync(Uri uri, HttpClient? client = null, CancellationToken cancellationToken = default)
    {
        HttpRangeStream stream = new(uri, client);
        try
        {
            await stream._gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (stream._length < 0)
                {
                    await stream.StartAsync(FirstRequest, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                stream._gate.Release();
            }

            return stream;
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc/>
    public override int Read(Span<byte> buffer)
    {
        int n = ReadAt(_position, buffer, CancellationToken.None);
        _position += n;
        return n;
    }

    /// <inheritdoc/>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc/>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            long at = _position;
            if (_length < 0)
            {
                await StartAsync(Math.Max(FirstRequest, buffer.Length), cancellationToken).ConfigureAwait(false);
            }

            int n = 0;
            while (n < buffer.Length && at + n < _length)
            {
                int got = Copy(at + n, buffer.Span[n..]);
                if (got > 0)
                {
                    n += got;
                    continue;
                }

                (long start, long end) = Miss(at + n, buffer.Length - n);
                await FetchAsync(start, end, cancellationToken).ConfigureAwait(false);
            }

            _position = at + n;
            return n;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0)
        {
            throw new IOException("A seek before the start of the stream.");
        }

        _position = target;
        return target;
    }

    /// <inheritdoc/>
    public override void Flush()
    {
    }

    /// <summary>Not supported: the stream is read-only.</summary>
    /// <param name="value">Not used.</param>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override void SetLength(long value) => throw new NotSupportedException("The stream is read-only.");

    /// <summary>Not supported: the stream is read-only.</summary>
    /// <param name="buffer">Not used.</param>
    /// <param name="offset">Not used.</param>
    /// <param name="count">Not used.</param>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("The stream is read-only.");

    /// <inheritdoc/>
    int IRangeSource.ReadAt(long offset, Span<byte> destination, CancellationToken cancellationToken) => ReadAt(offset, destination, cancellationToken);

    /// <inheritdoc/>
    void IRangeSource.Prefetch(ReadOnlySpan<(long Offset, long Length)> ranges, CancellationToken cancellationToken)
    {
        if (ranges.IsEmpty || _disposed)
        {
            return;
        }

        (long Offset, long Length)[] sorted = ranges.ToArray();
        Wait(ct => PrefetchAsync(sorted, ct), cancellationToken);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            if (_ownsClient)
            {
                _client.Dispose();
            }

            _blocks.Clear();
            _gate.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>Reads at an offset without moving the position, from the cache or with as few requests as the misses need.</summary>
    internal int ReadAt(long offset, Span<byte> destination, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (destination.IsEmpty)
        {
            return 0;
        }

        _gate.Wait(cancellationToken);
        try
        {
            if (_length < 0)
            {
                int first = destination.Length;
                Run(ct => StartAsync(Math.Max(FirstRequest, first), ct), cancellationToken);
            }

            int n = 0;
            while (n < destination.Length && offset + n < _length)
            {
                int got = Copy(offset + n, destination[n..]);
                if (got > 0)
                {
                    n += got;
                    continue;
                }

                (long start, long end) = Miss(offset + n, destination.Length - n);
                Run(ct => FetchAsync(start, end, ct), cancellationToken);
            }

            return n;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Waits for an asynchronous request on the thread pool, so no synchronization context is captured.</summary>
    private static void Run(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        Task.Run(() => work(cancellationToken), cancellationToken).GetAwaiter().GetResult();
    }

    /// <summary>Takes the gate and runs a request, for a caller that does not hold it.</summary>
    private void Wait(Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        _gate.Wait(cancellationToken);
        try
        {
            Run(work, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The span a read missing at <paramref name="at"/> fetches: what it wants, at least 16 KB, up to the next cached block.</summary>
    private (long Start, long End) Miss(long at, int wanted)
    {
        // A read that goes on from the last request (a format read from start to end) asks for twice as much each time.
        long least = at == _lastEnd ? Math.Min(LargestReadAhead, _lastSize * 2) : MinimumRequest;
        long end = Math.Min(_length, at + Math.Max(wanted, least));
        long next = NextBlockStart(at);
        if (next > at && next < end && next >= at + wanted)
        {
            end = next;
        }

        return (at, end);
    }

    private async Task PrefetchAsync((long Offset, long Length)[] ranges, CancellationToken cancellationToken)
    {
        if (_length < 0)
        {
            await StartAsync(FirstRequest, cancellationToken).ConfigureAwait(false);
        }

        Array.Sort(ranges, (a, b) => a.Offset.CompareTo(b.Offset));
        List<(long Start, long End)> joined = [];
        foreach ((long offset, long length) in ranges)
        {
            if (length <= 0 || offset < 0 || offset >= _length)
            {
                continue;
            }

            long end = Math.Min(_length, offset + length);
            if (joined.Count > 0 && offset - joined[^1].End <= JoinGap && end - joined[^1].Start <= LargestRequest)
            {
                joined[^1] = (joined[^1].Start, Math.Max(joined[^1].End, end));
            }
            else
            {
                joined.Add((offset, end));
            }
        }

        // One request asks for at most LargestRequest bytes, and no more is asked for ahead than the cache holds.
        long room = CacheLimit;
        List<(long Start, long End)> parts = [];
        foreach ((long start, long end) in joined)
        {
            for (long at = start; at < end && room > 0; at += LargestRequest)
            {
                long length = Math.Min(Math.Min(end - at, LargestRequest), room);
                parts.Add((at, at + length));
                room -= length;
            }
        }

        foreach ((long start, long end) in parts)
        {
            // Only the part not yet cached: trim cached bytes off both ends.
            long from = start;
            while (from < end && Cached(from) is long until)
            {
                from = until;
            }

            long to = end;
            while (to > from && CachedBefore(to) is long since)
            {
                to = since;
            }

            if (from < to)
            {
                await FetchAsync(from, to, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The first request: bytes from 0, which give the length, or the whole file from a server that ignores Range.</summary>
    private Task StartAsync(int wanted, CancellationToken cancellationToken) =>
        TimedAsync(timed => RequestStartAsync(wanted, timed), cancellationToken);

    private async Task RequestStartAsync(int wanted, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, Uri);
        request.Headers.Range = new RangeHeaderValue(0, wanted - 1);
        using HttpResponseMessage response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // An empty file has no byte 0.
            _length = response.Content.Headers.ContentRange?.Length is long total && total == 0 ? 0 : throw Failed(response);
            return;
        }

        if (response.StatusCode == HttpStatusCode.OK)
        {
            long? declared = response.Content.Headers.ContentLength;
            if (declared > WholeFileLimit)
            {
                throw Ignored(declared.Value);
            }

            byte[] whole = await ReadBodyAsync(response, WholeFileLimit, exact: declared, cancellationToken).ConfigureAwait(false);
            _length = whole.Length;
            _etag = Strong(response.Headers.ETag);
            Add(0, whole);
            return;
        }

        if (response.StatusCode != HttpStatusCode.PartialContent)
        {
            throw Failed(response);
        }

        ContentRangeHeaderValue range = response.Content.Headers.ContentRange ?? throw new IOException($"{Uri} answered a range request without a Content-Range.");
        if (range.Length is not long length || length < 0)
        {
            throw new IOException($"{Uri} did not give the file's length in its Content-Range ('{range}'), which a seekable stream needs.");
        }

        if (range.From != 0 || range.To is not long last || last < 0 || last >= length || last >= wanted)
        {
            throw new IOException($"{Uri} answered bytes 0 to {wanted - 1} with bytes {range}.");
        }

        _length = length;
        _etag = Strong(response.Headers.ETag);
        byte[] data = await ReadBodyAsync(response, last + 1, exact: last + 1, cancellationToken).ConfigureAwait(false);
        Add(0, data);
        _lastEnd = data.Length;
        _lastSize = Math.Max(data.Length, MinimumRequest);
    }

    /// <summary>Fetches bytes <paramref name="start"/> to <paramref name="end"/> (exclusive) into the cache.</summary>
    private Task FetchAsync(long start, long end, CancellationToken cancellationToken) =>
        TimedAsync(timed => RequestAsync(start, end, timed), cancellationToken);

    private async Task RequestAsync(long start, long end, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, Uri);
        request.Headers.Range = new RangeHeaderValue(start, end - 1);
        if (_etag is not null)
        {
            request.Headers.IfMatch.Add(_etag);
        }

        using HttpResponseMessage response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            throw new IOException($"{Uri} changed on the server while it was read (its ETag no longer matches).");
        }

        if (response.StatusCode == HttpStatusCode.OK)
        {
            // The whole file came back. That is fine for a small file, which is then cached whole.
            long? declared = response.Content.Headers.ContentLength;
            if (_length > WholeFileLimit || declared > WholeFileLimit)
            {
                throw Ignored(Math.Max(_length, declared ?? 0));
            }

            byte[] whole = await ReadBodyAsync(response, WholeFileLimit, exact: declared, cancellationToken).ConfigureAwait(false);
            if (whole.Length != _length)
            {
                throw new IOException($"{Uri} is now {whole.Length} bytes long, not {_length}.");
            }

            Add(0, whole);
            return;
        }

        if (response.StatusCode != HttpStatusCode.PartialContent)
        {
            throw Failed(response);
        }

        ContentRangeHeaderValue? range = response.Content.Headers.ContentRange;
        if (range is null || range.From != start || range.To is not long last || last < start || last >= end
            || (range.Length is long total && total != _length))
        {
            throw new IOException($"{Uri} answered bytes {start} to {end - 1} with bytes {range?.ToString() ?? "(no Content-Range)"}.");
        }

        byte[] data = await ReadBodyAsync(response, last - start + 1, exact: last - start + 1, cancellationToken).ConfigureAwait(false);
        Add(start, data);
        _lastEnd = start + data.Length;
        _lastSize = Math.Max(data.Length, MinimumRequest);
    }

    // HttpClient.Timeout covers a request only up to its headers here, so it is applied to the body too.
    private async Task TimedAsync(Func<CancellationToken, Task> exchange, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timed = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timed.CancelAfter(_client.Timeout);
        try
        {
            await exchange(timed.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException($"{Uri} did not answer within the client's time-out of {_client.Timeout.TotalSeconds:0.#} seconds.", e);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        try
        {
            return await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new IOException($"The request for {Uri} failed: {e.Message}", e);
        }
    }

    /// <summary>Reads a response's body: exactly <paramref name="exact"/> bytes when it is known, else up to <paramref name="limit"/>.</summary>
    private async Task<byte[]> ReadBodyAsync(HttpResponseMessage response, long limit, long? exact, CancellationToken cancellationToken)
    {
        if (exact is long want && (want < 0 || want > limit))
        {
            throw new IOException($"{Uri} sent {want} bytes where at most {limit} were asked for.");
        }

        Stream body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (body.ConfigureAwait(false))
        {
            if (exact is long count)
            {
                byte[] data = new byte[count];
                int got = await body.ReadAtLeastAsync(data, data.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                if (got < data.Length)
                {
                    throw new IOException($"{Uri} sent {got} bytes of {data.Length}: the response was cut short.");
                }

                Interlocked.Add(ref _fetched, got);
                return data;
            }

            using MemoryStream copy = new();
            byte[] chunk = new byte[81920];
            while (true)
            {
                int n = await body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
                if (n == 0)
                {
                    break;
                }

                if (copy.Length + n > limit)
                {
                    throw Ignored(copy.Length + n);
                }

                copy.Write(chunk, 0, n);
            }

            Interlocked.Add(ref _fetched, copy.Length);
            return copy.ToArray();
        }
    }

    private static EntityTagHeaderValue? Strong(EntityTagHeaderValue? tag) => tag is { IsWeak: false } ? tag : null;

    private NotSupportedException Ignored(long size) =>
        new($"{Uri} does not answer range requests: it sent the whole file, {size} bytes or more, which is more than the {WholeFileLimit / (1024 * 1024)} MB read whole.");

    private IOException Failed(HttpResponseMessage response) =>
        new($"{Uri} answered {(int)response.StatusCode} {response.ReasonPhrase}.");

    /// <summary>Copies cached bytes at <paramref name="at"/> into <paramref name="destination"/>; returns 0 when byte <paramref name="at"/> is not cached.</summary>
    private int Copy(long at, Span<byte> destination)
    {
        if (Find(at) is not Block block)
        {
            return 0;
        }

        block.Used = ++_uses;
        int from = (int)(at - block.Start);
        int n = Math.Min(destination.Length, block.Data.Length - from);
        block.Data.AsSpan(from, n).CopyTo(destination);
        return n;
    }

    /// <summary>Where the cached run of bytes holding <paramref name="at"/> ends, or <see langword="null"/> when it is not cached.</summary>
    private long? Cached(long at) => Find(at) is Block block ? block.Start + block.Data.Length : null;

    /// <summary>Where the cached run of bytes ending at <paramref name="end"/> starts, or <see langword="null"/> when byte end − 1 is not cached.</summary>
    private long? CachedBefore(long end) => Find(end - 1) is Block block ? block.Start : null;

    private Block? Find(long at)
    {
        IList<long> keys = _blocks.Keys;
        int lo = 0, hi = keys.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (keys[mid] <= at)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        if (found < 0)
        {
            return null;
        }

        Block block = _blocks.Values[found];
        return at < block.Start + block.Data.Length ? block : null;
    }

    private long NextBlockStart(long at)
    {
        foreach (long start in _blocks.Keys)
        {
            if (start > at)
            {
                return start;
            }
        }

        return long.MaxValue;
    }

    /// <summary>Caches fetched bytes, replacing blocks they cover, and drops the least recently used past the cache's size.</summary>
    private void Add(long start, byte[] data)
    {
        if (data.Length == 0)
        {
            return;
        }

        long end = start + data.Length;
        for (int i = _blocks.Count - 1; i >= 0; i--)
        {
            Block other = _blocks.Values[i];
            if (other.Start >= start && other.Start + other.Data.Length <= end)
            {
                _cached -= other.Data.Length;
                _blocks.RemoveAt(i);
            }
        }

        if (_blocks.TryGetValue(start, out Block? same))
        {
            // A shorter block at the same start that the new one does not cover cannot exist: the new one replaced it above.
            _cached -= same.Data.Length;
            _blocks.Remove(start);
        }

        _blocks.Add(start, new Block(start, data) { Used = ++_uses });
        _cached += data.Length;
        while (_cached > CacheLimit && _blocks.Count > 1)
        {
            int oldest = 0;
            for (int i = 1; i < _blocks.Count; i++)
            {
                if (_blocks.Values[i].Used < _blocks.Values[oldest].Used)
                {
                    oldest = i;
                }
            }

            _cached -= _blocks.Values[oldest].Data.Length;
            _blocks.RemoveAt(oldest);
        }
    }

    /// <summary>A run of the file's bytes from one response.</summary>
    private sealed class Block(long start, byte[] data)
    {
        public long Start { get; } = start;

        public byte[] Data { get; } = data;

        public long Used { get; set; }
    }
}
