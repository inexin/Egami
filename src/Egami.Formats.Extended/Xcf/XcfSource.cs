using System.Buffers;
using System.IO.Compression;

using Egami.Compression.Lzma;

namespace Egami.Formats.Extended.Xcf;

/// <summary>
/// The bytes of an XCF file, decompressed, addressed by offset. An uncompressed file is read from the input only as far as
/// the offsets asked for, so reading the headers does not read the pixels.
/// </summary>
internal sealed class XcfSource : IDisposable
{
    private readonly EgamiInput? _input;
    private byte[] _data;
    private int _length;
    private bool _complete;
    private bool _rented;

    private XcfSource(byte[] data, int length, EgamiInput? input, bool rented = false)
    {
        (_data, _length, _input, _complete, _rented) = (data, length, input, input is null, rented);
    }

    /// <summary>Gets the bytes read so far; a stream over them lets a tile inflate in place.</summary>
    public byte[] Data => _data;

    /// <summary>Gets how many bytes of <see cref="Data"/> are the file's.</summary>
    public int Length => _length;

    /// <summary>Opens the input's data, decompressing a gzip or xz file whole.</summary>
    public static XcfSource Open(EgamiInput input)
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
            return new XcfSource(data, length, input, rented: true);
        }

        byte[] rest = InputData.ReadToEnd(input, Array.MaxLength, out int more);
        input.CheckMemory((long)length + more);
        byte[] whole = new byte[length + more];
        data.AsSpan(0, length).CopyTo(whole);
        rest.AsSpan(0, more).CopyTo(whole.AsSpan(length));
        ArrayPool<byte>.Shared.Return(data);
        return Open(whole, whole.Length, input.Context);
    }

    /// <summary>Opens a file held in memory, decompressing a gzip or xz one.</summary>
    public static XcfSource Open(byte[] data, int length, EgamiContext context)
    {
        ReadOnlySpan<byte> bytes = data.AsSpan(0, length);
        if (!IsCompressed(bytes))
        {
            return new XcfSource(data, length, null);
        }

        long budget = Math.Min(context.Limits.MaxTotalBytes, Array.MaxLength);
        if (data[0] == 0xFD)
        {
            long size = XzDecoder.DecodedLength(bytes);
            if (size > budget)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), context.Limits.MaxTotalBytes, size);
            }

            byte[] decoded = new byte[size];
            int written = XzDecoder.Decode(bytes, decoded);
            return new XcfSource(decoded, written, null);
        }

        using GZipStream inflate = new(new MemoryStream(data, 0, length, writable: false), CompressionMode.Decompress);
        byte[] output = new byte[Math.Min(64 * 1024, budget)];
        int total = 0;
        try
        {
            while (true)
            {
                if (total == output.Length)
                {
                    if (total >= budget)
                    {
                        if (inflate.ReadByte() < 0)
                        {
                            break;
                        }

                        throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), context.Limits.MaxTotalBytes, total + 1L);
                    }

                    Array.Resize(ref output, (int)Math.Min(total * 2L, budget));
                }

                int got = inflate.Read(output, total, output.Length - total);
                if (got == 0)
                {
                    break;
                }

                total += got;
            }
        }
        catch (InvalidDataException e)
        {
            throw new CorruptDataException("XCF", total, $"the gzip data is damaged. {e.Message}");
        }

        return new XcfSource(output, total, null);
    }

    /// <summary>Returns the buffer to the pool; spans from the source are not to be used after.</summary>
    public void Dispose()
    {
        if (_rented)
        {
            _rented = false;
            ArrayPool<byte>.Shared.Return(_data);
            (_data, _length, _complete) = ([], 0, true);
        }
    }

    /// <summary>Returns <paramref name="count"/> bytes at <paramref name="offset"/>.</summary>
    /// <exception cref="CorruptDataException">The file ends before them.</exception>
    public ReadOnlySpan<byte> Bytes(long offset, int count)
    {
        if (offset < 0 || count < 0 || offset > Array.MaxLength - count || !Has((int)offset + count))
        {
            throw new CorruptDataException("XCF", offset, $"the file ends before the {count} bytes at {offset}.");
        }

        return _data.AsSpan((int)offset, count);
    }

    /// <summary>Returns up to <paramref name="max"/> bytes at <paramref name="offset"/>, as many as the file has.</summary>
    public ReadOnlySpan<byte> UpTo(long offset, int max)
    {
        if (offset < 0 || offset > int.MaxValue - max)
        {
            throw new CorruptDataException("XCF", offset, $"an offset of {offset} is outside the file.");
        }

        Has((int)offset + max);
        return offset >= _length ? default : _data.AsSpan((int)offset, (int)Math.Min(max, _length - offset));
    }

    private static bool IsCompressed(ReadOnlySpan<byte> data)
    {
        if (data is [(byte)'B', (byte)'Z', (byte)'h', ..])
        {
            throw new UnsupportedFormatException("XCF: bzip2 compression is not read. Decompress the file first, or save it as .xcf, .xcf.gz or .xcf.xz.");
        }

        return data is [0x1F, 0x8B, ..] or [0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', ..];
    }

    /// <summary>Reads on until <paramref name="end"/> bytes are held, or the input ends.</summary>
    private bool Has(int end)
    {
        while (_length < end && !_complete)
        {
            if (_length == _data.Length || end > _data.Length)
            {
                int grown = (int)Math.Min(Math.Max((long)_data.Length * 2, Math.Min(end, _data.Length * 4L)), Array.MaxLength);
                if (grown > _data.Length)
                {
                    _input!.CheckMemory(grown);
                    byte[] larger = ArrayPool<byte>.Shared.Rent(grown);
                    _data.AsSpan(0, _length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(_data);
                    _data = larger;
                }
            }

            int read = _input!.Read(_data.AsSpan(_length));
            _length += read;
            _complete = read == 0;
        }

        return _length >= end;
    }
}
