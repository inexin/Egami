using System.Buffers;

using Egami.Metadata;

namespace Egami.Formats;

/// <summary>
/// A rewrite of a format made of blocks (chunks). The source is read at offsets, so what stays is copied in ranges and only the
/// blocks that change are held in memory. The source must be able to seek.
/// </summary>
internal abstract class RangeRewrite : MetadataRewrite
{
    private const int WindowSize = 4096;
    private const int CopySize = 128 * 1024;

    private readonly byte[] _window = new byte[WindowSize];
    private long _windowAt;
    private int _windowLength;

    protected RangeRewrite(EgamiInput input, RasterMetadata metadata)
        : base(metadata)
    {
        Input = input;
        SourceLength = input.Length ?? throw new InvalidOperationException("The source cannot seek.");
    }

    /// <summary>Gets the source.</summary>
    protected EgamiInput Input { get; }

    /// <summary>Gets the source's length from the start of the image.</summary>
    protected long SourceLength { get; }

    /// <summary>Fills <paramref name="destination"/> from <paramref name="offset"/>, or returns false where the source ends first.</summary>
    protected bool TryPeek(long offset, Span<byte> destination)
    {
        if (offset < 0 || destination.Length > SourceLength - offset)
        {
            return false;
        }

        if (destination.Length > WindowSize)
        {
            return Input.ReadAt(offset, destination) == destination.Length;
        }

        if (offset < _windowAt || offset + destination.Length > _windowAt + _windowLength)
        {
            _windowAt = offset;
            _windowLength = Input.ReadAt(offset, _window);
            if (_windowLength < destination.Length)
            {
                return false;
            }
        }

        _window.AsSpan((int)(offset - _windowAt), destination.Length).CopyTo(destination);
        return true;
    }

    /// <summary>Returns the byte at <paramref name="offset"/>, or -1 past the end.</summary>
    protected int ByteAt(long offset)
    {
        Span<byte> one = stackalloc byte[1];
        return TryPeek(offset, one) ? one[0] : -1;
    }

    /// <summary>Reads a range of the source into a new array, under the metadata limit.</summary>
    protected byte[] ReadRange(long offset, long length)
    {
        Input.CheckMetadataBytes(length);
        byte[] bytes = new byte[length];
        if (Input.ReadAt(offset, bytes) != bytes.Length)
        {
            throw Input.Corrupt(offset, "The file ends early.");
        }

        return bytes;
    }

    /// <summary>Writes the parts in order, copying the source's ranges; returns the bytes written.</summary>
    protected long WriteParts(Stream destination, List<Part> parts)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopySize);
        try
        {
            long written = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (!part.Bytes.IsEmpty)
                {
                    destination.Write(part.Bytes.Span);
                    written += part.Bytes.Length;
                    continue;
                }

                // Ranges that follow each other in the source are read in one go.
                long offset = part.Offset;
                long left = part.Length;
                while (i + 1 < parts.Count && parts[i + 1].Bytes.IsEmpty && parts[i + 1].Offset == offset + left)
                {
                    left += parts[++i].Length;
                }

                while (left > 0)
                {
                    int count = (int)Math.Min(left, CopySize);
                    if (Input.ReadAt(offset, buffer.AsSpan(0, count)) != count)
                    {
                        throw Input.Corrupt(offset, "The file ends early.");
                    }

                    destination.Write(buffer, 0, count);
                    offset += count;
                    left -= count;
                    written += count;
                }
            }

            return written;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>A piece of the output: a range of the source, or new bytes.</summary>
    protected readonly record struct Part(long Offset, long Length, ReadOnlyMemory<byte> Bytes)
    {
        internal static Part Source(long offset, long length) => new(offset, length, default);

        internal static Part New(ReadOnlyMemory<byte> bytes) => new(0, 0, bytes);
    }
}
