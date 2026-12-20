using System.Buffers;
using System.Security.Cryptography;

namespace Egami.ContentCredentials;

/// <summary>
/// The bytes of an asset, from where its stream stood: reads at offsets, and hashes of ranges. Hashing reads each byte of the
/// ranges once and no byte outside them.
/// </summary>
internal sealed class AssetReader
{
    private const int BufferSize = 65_536;

    private readonly Stream _stream;
    private readonly long _start;

    internal AssetReader(Stream stream, SafetyLimits limits, long? length = null)
    {
        _stream = stream;
        Limits = limits;
        _start = stream.Position;
        Length = length ?? Math.Max(0, stream.Length - _start);
    }

    private AssetReader(AssetReader whole, long offset, long length)
    {
        _stream = whole._stream;
        Limits = whole.Limits;
        _start = whole._start + offset;
        Length = length;
    }

    internal SafetyLimits Limits { get; }

    internal long Length { get; }

    /// <summary>A part of the asset as an asset of its own; the part must lie within it.</summary>
    internal AssetReader Part(long offset, long length) => new(this, offset, length);

    internal int Read(long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset >= Length)
        {
            return 0;
        }

        buffer = buffer[..(int)Math.Min(buffer.Length, Length - offset)];
        _stream.Position = _start + offset;
        return _stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
    }

    internal bool TryRead(long offset, Span<byte> buffer) => Read(offset, buffer) == buffer.Length;

    internal bool Fits(long offset, long count) => offset >= 0 && count >= 0 && offset <= Length && count <= Length - offset;

    /// <summary>Adds a range to a hash. Returns false when the asset ends inside it.</summary>
    internal bool Append(IncrementalHash hash, long offset, long count)
    {
        if (!Fits(offset, count))
        {
            return false;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            _stream.Position = _start + offset;
            while (count > 0)
            {
                int want = (int)Math.Min(count, BufferSize);
                if (_stream.ReadAtLeast(buffer.AsSpan(0, want), want, throwOnEndOfStream: false) != want)
                {
                    return false;
                }

                hash.AppendData(buffer, 0, want);
                count -= want;
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Returns whether every byte of a range is zero.</summary>
    internal bool IsZero(long offset, long count)
    {
        if (!Fits(offset, count))
        {
            return false;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (count > 0)
            {
                int want = (int)Math.Min(count, BufferSize);
                if (!TryRead(offset, buffer.AsSpan(0, want)) || buffer.AsSpan(0, want).ContainsAnyExcept((byte)0))
                {
                    return false;
                }

                offset += want;
                count -= want;
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
