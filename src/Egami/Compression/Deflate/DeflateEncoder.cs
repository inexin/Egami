using System.Buffers;

namespace Egami.Compression;

/// <summary>Whole-buffer compression for the format writers: a pooled <see cref="DeflateCompressor"/> per call.</summary>
internal static class DeflateEncoder
{
    /// <summary>Compresses <paramref name="data"/> into a new array.</summary>
    internal static byte[] CompressToArray(ReadOnlySpan<byte> data, int level, DeflateFormat format = DeflateFormat.ZLib)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(DeflateCompressor.GetMaxCompressedLength(data.Length, format));
        try
        {
            return buffer.AsSpan(0, Compress(data, buffer, level, format)).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Compresses <paramref name="data"/> into <paramref name="destination"/>, which needs <see cref="DeflateCompressor.GetMaxCompressedLength"/> bytes.</summary>
    internal static int Compress(ReadOnlySpan<byte> data, Span<byte> destination, int level, DeflateFormat format = DeflateFormat.ZLib)
    {
        DeflateCompressor compressor = DeflateCompressorPool.Rent(level);
        try
        {
            return compressor.Compress(data, destination, format);
        }
        finally
        {
            DeflateCompressorPool.Return(compressor);
        }
    }

    /// <summary>Compresses <paramref name="data"/> and writes it to <paramref name="output"/>.</summary>
    internal static void CompressTo(ReadOnlySpan<byte> data, Stream output, int level, DeflateFormat format = DeflateFormat.ZLib)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(DeflateCompressor.GetMaxCompressedLength(data.Length, format));
        try
        {
            output.Write(buffer.AsSpan(0, Compress(data, buffer, level, format)));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
