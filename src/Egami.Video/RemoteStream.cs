using System.Net;
using System.Net.Http.Headers;

using Egami.Video.Containers;
using Egami.Video.Containers.Hls;

namespace Egami.Video;

/// <summary>
/// A stream that knows where it came from: its URI (after redirects) and the token that cancels what is read through it.
/// Wrapping streams pass both on, so a demuxer can resolve relative URIs and stop when the caller cancels.
/// </summary>
internal interface IMediaSource
{
    /// <summary>Gets the stream's location, or <see langword="null"/> when it has none.</summary>
    Uri? SourceUri { get; }

    /// <summary>Gets the token that cancels reads made for this stream.</summary>
    CancellationToken Cancellation { get; }
}

/// <summary>Finds the <see cref="IMediaSource"/> facts of a stream.</summary>
internal static class MediaSource
{
    /// <summary>Gets the stream's location: an <see cref="IMediaSource"/>'s URI or a <see cref="FileStream"/>'s path.</summary>
    public static Uri? UriOf(Stream stream) => stream switch
    {
        IMediaSource source => source.SourceUri,
        FileStream file => new Uri(Path.GetFullPath(file.Name)),
        _ => null,
    };

    /// <summary>Gets the token that cancels reads made for the stream, or none.</summary>
    public static CancellationToken CancellationOf(Stream stream) => stream is IMediaSource source ? source.Cancellation : CancellationToken.None;
}

/// <summary>The body of an HTTP(S) response, read forward; disposing it disposes the response.</summary>
internal sealed class RemoteStream(HttpResponseMessage response, Stream body, Uri uri, CancellationToken cancellation) : Stream, IMediaSource
{
    private long _position;

    public Uri? SourceUri => uri;

    public CancellationToken Cancellation => cancellation;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    /// <summary>Sends a GET for <paramref name="uri"/>, retrying as <paramref name="format"/> says, and returns its body.</summary>
    public static Stream Open(Uri uri, HlsFormat format, CancellationToken cancellation)
    {
        HttpResponseMessage response = HlsHttp.Send(format, uri, null, cancellation, out Uri final);
        try
        {
            Stream body = response.Content.ReadAsStream(cancellation);
            return new RemoteStream(response, body, final, cancellation);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        cancellation.ThrowIfCancellationRequested();
        int read = body.Read(buffer);
        _position += read;
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource both = CancellationTokenSource.CreateLinkedTokenSource(cancellation, cancellationToken);
        int read = await body.ReadAsync(buffer, both.Token).ConfigureAwait(false);
        _position += read;
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            body.Dispose();
            response.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>
/// HTTP(S) for HLS: GET requests through <see cref="HlsFormat.HttpClient"/> or a shared client, with Range for byte ranges and
/// bounded retries with back-off for failures that may pass (5xx, 408, 429, timeouts and dropped connections).
/// </summary>
internal static class HlsHttp
{
    /// <summary>The longest wait between attempts, whatever Retry-After asks.</summary>
    private static readonly TimeSpan MostDelay = TimeSpan.FromSeconds(10);

    private static readonly Lazy<HttpClient> SharedClient = new(() =>
    {
        HttpClient client = new(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxAutomaticRedirections = 10,
        })
        {
            Timeout = TimeSpan.FromSeconds(100),
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Egami.Video", typeof(HlsHttp).Assembly.GetName().Version?.ToString(3)));
        return client;
    });

    /// <summary>Gets the client used when <see cref="HlsFormat.HttpClient"/> is not set: one for the process, as HttpClient wants.</summary>
    public static HttpClient Shared => SharedClient.Value;

    /// <summary>Whether a URI is fetched over HTTP.</summary>
    public static bool IsHttp(Uri uri) => uri.IsAbsoluteUri && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// Sends a GET, retrying failures that may pass, and returns a successful response whose body is not read yet. A byte range
    /// asks for those bytes; a server may still answer 200 with the whole resource.
    /// </summary>
    public static HttpResponseMessage Send(HlsFormat format, Uri uri, HlsByteRange? range, CancellationToken cancellation, out Uri final)
    {
        HttpClient client = format.HttpClient ?? Shared;
        for (int attempt = 0; ; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            TimeSpan? after = null;
            HttpResponseMessage? response = null;
            try
            {
                using HttpRequestMessage request = new(HttpMethod.Get, uri);
                if (range is { } r)
                {
                    request.Headers.Range = new RangeHeaderValue(r.Offset, r.End - 1);
                }

                response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).GetAwaiter().GetResult();
                final = response.RequestMessage?.RequestUri ?? uri;
                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

                int status = (int)response.StatusCode;
                HttpRequestException failure = new($"{uri} answered {status} {response.ReasonPhrase}.", null, response.StatusCode);
                if (!TransientStatus(status) || attempt >= format.MaxRetries)
                {
                    throw failure;
                }

                after = response.Headers.RetryAfter?.Delta
                    ?? (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
                response.Dispose();
            }
            catch (Exception e) when (attempt < format.MaxRetries && Transient(e, cancellation))
            {
                response?.Dispose();
            }
            catch (OperationCanceledException e) when (!cancellation.IsCancellationRequested)
            {
                response?.Dispose();
                throw new IOException($"{uri} did not answer in time.", e);
            }
            catch
            {
                response?.Dispose();
                throw;
            }

            Pause(format, attempt, after, cancellation);
        }
    }

    /// <summary>
    /// Reads a resource whole (or its byte range), at most <paramref name="limit"/> bytes, retrying as <see cref="Send"/> does,
    /// a body cut short or stalled past the client's timeout included.
    /// </summary>
    public static RentedBytes Fetch(HlsFormat format, Uri uri, HlsByteRange? range, long limit, string limitName, string what, CancellationToken cancellation, out Uri final)
    {
        TimeSpan timeout = (format.HttpClient ?? Shared).Timeout;
        for (int attempt = 0; ; attempt++)
        {
            // Send retries what fails before the body; the loop here retries the body.
            using HttpResponseMessage response = Send(format, uri, range, cancellation, out final);
            try
            {
                long? length = response.Content.Headers.ContentLength;
                long skip = 0;
                if (range is { } r)
                {
                    if (response.StatusCode == HttpStatusCode.PartialContent)
                    {
                        if (response.Content.Headers.ContentRange is { From: { } from } && from != r.Offset)
                        {
                            throw new CorruptDataException("HLS", -1, $"{uri} answered a request for bytes from {r.Offset} with bytes from {from}.");
                        }

                        length = Math.Min(length ?? r.Length, r.Length);
                    }
                    else
                    {
                        // The server sent the whole resource: skip to the range.
                        skip = r.Offset;
                        length = length is { } all ? Math.Clamp(all - r.Offset, 0, r.Length) : r.Length;
                    }
                }
                else if (length > limit)
                {
                    throw new LimitExceededException(limitName, limit, length.Value);
                }

                // The body is read synchronously: a cancel or the client's timeout aborts it by disposing it.
                using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                if (timeout != Timeout.InfiniteTimeSpan)
                {
                    stop.CancelAfter(timeout);
                }

                using Stream body = response.Content.ReadAsStream(stop.Token);
                using CancellationTokenRegistration abort = stop.Token.Register(static state => ((IDisposable)state!).Dispose(), body);
                if (skip > 0)
                {
                    HlsLoader.Skip(body, skip, uri, what);
                }

                RentedBytes data = HlsLoader.ReadAll(body, length ?? -1, false, limit, limitName, uri, what);
                if (length is { } expected && data.Length < expected)
                {
                    data.Dispose();
                    throw new IOException($"The {what} {uri} ended after {data.Length} of its {expected} bytes.");
                }

                if (range is { } wanted && data.Length < wanted.Length)
                {
                    data.Dispose();
                    throw new CorruptDataException("HLS", -1, $"The {what} {uri} ends before the {wanted.Length} bytes its byte range needs.");
                }

                return data;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException && !cancellation.IsCancellationRequested && attempt < format.MaxRetries)
            {
                // The body was cut short or stalled: ask again.
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException && cancellation.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellation);
            }
            catch (Exception e) when (e is ObjectDisposedException or OperationCanceledException && !cancellation.IsCancellationRequested)
            {
                throw new IOException($"The {what} {uri} did not arrive within {timeout.TotalSeconds:0} s.", e);
            }

            Pause(format, attempt, null, cancellation);
        }
    }

    private static bool TransientStatus(int status) => status is 408 or 429 or >= 500 and < 600;

    private static bool Transient(Exception e, CancellationToken cancellation) => e switch
    {
        // A timeout of the client, not the caller's cancel.
        OperationCanceledException => !cancellation.IsCancellationRequested,
        HttpRequestException { StatusCode: null } => true,
        IOException => true,
        _ => false,
    };

    private static void Pause(HlsFormat format, int attempt, TimeSpan? after, CancellationToken cancellation)
    {
        TimeSpan delay = format.RetryDelay * Math.Pow(2, Math.Min(attempt, 16));
        if (after is { } asked && asked > delay)
        {
            delay = asked;
        }

        format.Clock.Wait(delay > MostDelay ? MostDelay : delay, cancellation);
    }
}
