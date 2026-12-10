using System.Buffers;
using System.Security.Cryptography;

namespace Egami.Video.Containers.Hls;

/// <summary>Bytes rented from the shared pool, returned when disposed.</summary>
internal struct RentedBytes : IDisposable
{
    public RentedBytes(byte[] array, int length)
    {
        Array = array;
        Length = length;
    }

    public byte[]? Array { get; private set; }

    public int Length { get; }

    public readonly ReadOnlySpan<byte> Span => Array.AsSpan(0, Length);

    public readonly ReadOnlyMemory<byte> Memory => Array.AsMemory(0, Length);

    public void Dispose()
    {
        if (Array is { } array)
        {
            ArrayPool<byte>.Shared.Return(array);
            Array = null;
        }
    }
}

/// <summary>
/// Fetches what a playlist names: through <see cref="HlsFormat.Open"/> when it is set, else file URIs from disk and http and
/// https URIs over the network. A playlist that came from the network never reaches a local file. AES-128 segments are
/// decrypted here (draft-pantos-hls-rfc8216bis 5.2).
/// </summary>
internal sealed class HlsLoader(HlsFormat format, MediaContext context, Uri? root, CancellationToken cancellation)
{
    private readonly Dictionary<Uri, byte[]> _keys = [];
    private readonly bool _remote = root is { IsAbsoluteUri: true } && !root.IsFile;

    /// <summary>Reads a playlist's text, at most <see cref="MediaLimits.MaxHeaderBytes"/> bytes, and where it was found after redirects.</summary>
    public (string Text, Uri Uri) Playlist(Uri uri)
    {
        using RentedBytes bytes = Fetch(uri, HlsResourceKind.Playlist, null, context.Limits.MaxHeaderBytes, nameof(MediaLimits.MaxHeaderBytes), out Uri final);
        return (Text(bytes.Span), final);
    }

    /// <summary>Decodes playlist bytes as UTF-8.</summary>
    public static string Text(ReadOnlySpan<byte> bytes) => System.Text.Encoding.UTF8.GetString(bytes);

    /// <summary>Reads a segment or initialization section, decrypting it when <paramref name="keys"/> say so.</summary>
    public RentedBytes Media(Uri uri, HlsResourceKind kind, HlsByteRange? range, IReadOnlyList<HlsKey> keys, long sequence)
    {
        RentedBytes data = Fetch(uri, kind, range, context.Limits.MaxPacketBytes, nameof(MediaLimits.MaxPacketBytes), out _);
        HlsKey? key = Key(keys);
        if (key is null)
        {
            return data;
        }

        using (data)
        {
            byte[] secret = KeyBytes(key);
            byte[] iv = key.IV is { } given ? given.ToArray() : SequenceIV(sequence);
            if (data.Length % 16 != 0)
            {
                throw new CorruptDataException("HLS", -1, $"The encrypted {Describe(kind)} {uri} is {data.Length} bytes, not a whole number of AES blocks.");
            }

            byte[] plain = ArrayPool<byte>.Shared.Rent(Math.Max(16, data.Length));
            try
            {
                using Aes aes = Aes.Create();
                aes.Key = secret;
                int length = aes.DecryptCbc(data.Span, iv, plain, PaddingMode.PKCS7);
                return new RentedBytes(plain, length);
            }
            catch (CryptographicException e)
            {
                ArrayPool<byte>.Shared.Return(plain);
                throw new CorruptDataException("HLS", -1, $"The {Describe(kind)} {uri} does not decrypt with its AES-128 key: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Picks the key that applies: the identity one, or none when there are no keys. SAMPLE-AES and DRM key formats are refused.
    /// </summary>
    public static HlsKey? Key(IReadOnlyList<HlsKey> keys)
    {
        if (keys.Count == 0)
        {
            return null;
        }

        HlsKey? identity = null;
        foreach (HlsKey k in keys)
        {
            if (k.KeyFormat == "identity")
            {
                identity = k;
            }
        }

        if (identity is null)
        {
            throw new NotSupportedException($"The segments are encrypted for a DRM system (KEYFORMAT \"{keys[0].KeyFormat}\"), which Egami.Video does not read.");
        }

        return identity.Method switch
        {
            "AES-128" when identity.Uri is not null => identity,
            "AES-128" => throw new CorruptDataException("HLS", -1, "An EXT-X-KEY with METHOD=AES-128 has no URI."),
            "SAMPLE-AES" or "SAMPLE-AES-CTR" => throw new NotSupportedException($"The segments are encrypted with {identity.Method}, which encrypts the samples inside them; Egami.Video reads only METHOD=AES-128, which encrypts whole segments."),
            _ => throw new NotSupportedException($"The segments are encrypted with METHOD={identity.Method}, which Egami.Video does not read."),
        };
    }

    private byte[] KeyBytes(HlsKey key)
    {
        Uri uri = key.Uri!;
        if (_keys.TryGetValue(uri, out byte[]? cached))
        {
            return cached;
        }

        byte[] bytes;
        if (format.Keys is { } keys)
        {
            bytes = keys(uri, cancellation).GetAwaiter().GetResult() ?? throw new InvalidOperationException($"HlsFormat.Keys returned null for {uri}.");
        }
        else
        {
            using RentedBytes fetched = Fetch(uri, HlsResourceKind.Key, null, 1024, "key size", out _);
            bytes = fetched.Span.ToArray();
        }

        if (bytes.Length != 16)
        {
            throw new CorruptDataException("HLS", -1, $"The AES-128 key {uri} is {bytes.Length} bytes, not 16.");
        }

        _keys[uri] = bytes;
        return bytes;
    }

    /// <summary>The IV when EXT-X-KEY has none: the media sequence number as a 128-bit big-endian number.</summary>
    private static byte[] SequenceIV(long sequence)
    {
        byte[] iv = new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(iv.AsSpan(8), sequence);
        return iv;
    }

    private static string Describe(HlsResourceKind kind) => kind switch
    {
        HlsResourceKind.Playlist => "playlist",
        HlsResourceKind.InitializationSection => "initialization section",
        HlsResourceKind.Key => "key",
        _ => "segment",
    };

    /// <summary>Reads and drops <paramref name="count"/> bytes, as when a server answers a range request with the whole resource.</summary>
    public static void Skip(Stream stream, long count, Uri uri, string what)
    {
        byte[] scratch = ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            while (count > 0)
            {
                int n = stream.Read(scratch, 0, (int)Math.Min(scratch.Length, count));
                if (n == 0)
                {
                    throw new CorruptDataException("HLS", -1, $"The {what} {uri} ends before its byte range starts.");
                }

                count -= n;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
        }
    }

    /// <summary>
    /// Reads a stream to its end, or <paramref name="want"/> bytes when that is known (not negative), at most
    /// <paramref name="limit"/>; <paramref name="exact"/> makes fewer than <paramref name="want"/> bytes corrupt.
    /// </summary>
    public static RentedBytes ReadAll(Stream stream, long want, bool exact, long limit, string limitName, Uri uri, string what)
    {
        if (want > limit)
        {
            throw new LimitExceededException(limitName, limit, want);
        }

        if (want >= 0)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent((int)Math.Max(1, want));
            try
            {
                int read = stream.ReadAtLeast(buffer.AsSpan(0, (int)want), (int)want, throwOnEndOfStream: false);
                if (exact && read < want)
                {
                    throw new CorruptDataException("HLS", -1, $"The {what} {uri} ends after {read} of the {want} bytes its byte range needs.");
                }

                return new RentedBytes(buffer, read);
            }
            catch
            {
                ArrayPool<byte>.Shared.Return(buffer);
                throw;
            }
        }

        // Length unknown: grow the buffer as the stream goes.
        byte[] grow = ArrayPool<byte>.Shared.Rent(1 << 16);
        int length = 0;
        try
        {
            while (true)
            {
                if (length == grow.Length)
                {
                    if (length >= limit)
                    {
                        throw new LimitExceededException(limitName, limit, length + 1L);
                    }

                    byte[] larger = ArrayPool<byte>.Shared.Rent((int)Math.Min(limit, (long)grow.Length * 2));
                    grow.AsSpan(0, length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(grow);
                    grow = larger;
                }

                int n = stream.Read(grow, length, (int)Math.Min(grow.Length - length, limit - length + 1));
                if (n == 0)
                {
                    break;
                }

                length += n;
                if (length > limit)
                {
                    throw new LimitExceededException(limitName, limit, length);
                }
            }

            return new RentedBytes(grow, length);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(grow);
            throw;
        }
    }

    private RentedBytes Fetch(Uri uri, HlsResourceKind kind, HlsByteRange? range, long limit, string limitName, out Uri final)
    {
        cancellation.ThrowIfCancellationRequested();
        final = uri;
        if (_remote && uri.IsAbsoluteUri && uri.IsFile)
        {
            throw new NotSupportedException($"The playlist {root} came from the network and names the local file {uri}, which is not read.");
        }

        if (range is { } r && r.Length > limit)
        {
            throw new LimitExceededException(limitName, limit, r.Length);
        }

        Stream stream;
        if (format.Open is { } open)
        {
            stream = open(new HlsRequest(uri, kind, range), cancellation).GetAwaiter().GetResult()
                ?? throw new InvalidOperationException($"HlsFormat.Open returned null for {uri}.");
        }
        else if (!uri.IsAbsoluteUri)
        {
            throw new NotSupportedException($"The {Describe(kind)} URI '{uri}' is relative, and the playlist was read from a stream with no known location: set HlsFormat.BaseUri or HlsFormat.Open.");
        }
        else if (uri.IsFile)
        {
            stream = new FileStream(uri.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            if (range is { } fileRange)
            {
                stream.Position = fileRange.Offset;
            }
        }
        else if (HlsHttp.IsHttp(uri))
        {
            return HlsHttp.Fetch(format, uri, range, limit, limitName, Describe(kind), cancellation, out final);
        }
        else
        {
            throw new NotSupportedException($"Reading {uri.Scheme} URIs such as {uri} needs HlsFormat.Open.");
        }

        using (stream)
        {
            long want = range?.Length ?? (stream.CanSeek ? Math.Max(0, stream.Length - stream.Position) : -1);
            return ReadAll(stream, want, range is not null, limit, limitName, uri, Describe(kind));
        }
    }
}
