using System.Buffers;
using System.Collections.Specialized;

namespace Egami.Video.Subtitles.Dvb;

/// <summary>A region's pixels as a cue shows them: runs of one CLUT entry, line after line.</summary>
internal sealed class DvbBitmap
{
    // The entries the region uses, to tell a see-through region from one that shows.
    private readonly ulong[] _used;
    private readonly byte[] _runs;
    private readonly int _hash;

    private DvbBitmap(int width, int height, byte[] runs, ulong[] used)
    {
        Width = width;
        Height = height;
        _runs = runs;
        _used = used;
        HashCode hash = default;
        hash.AddBytes(runs);
        _hash = hash.ToHashCode();
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Gets the bytes the runs take.</summary>
    public int Length => _runs.Length;

    public static DvbBitmap Encode(int width, int height, ReadOnlySpan<byte> pixels, ArrayBufferWriter<byte> buffer)
    {
        buffer.ResetWrittenCount();
        ulong[] used = new ulong[4];
        while (!pixels.IsEmpty)
        {
            byte value = pixels[0];
            int length = pixels.IndexOfAnyExcept(value);
            if (length < 0)
            {
                length = pixels.Length;
            }

            used[value >> 6] |= 1UL << (value & 63);
            pixels = pixels[length..];

            // The entry, then the length in groups of 7 bits, lowest first.
            Span<byte> run = buffer.GetSpan(6);
            run[0] = value;
            int at = 1;
            for (uint rest = (uint)length; ; rest >>= 7)
            {
                if (rest < 0x80)
                {
                    run[at++] = (byte)rest;
                    break;
                }

                run[at++] = (byte)(rest | 0x80);
            }

            buffer.Advance(at);
        }

        return new DvbBitmap(width, height, buffer.WrittenSpan.ToArray(), used);
    }

    public bool SameAs(DvbBitmap other) =>
        ReferenceEquals(this, other) || (Width == other.Width && Height == other.Height && _hash == other._hash && _runs.AsSpan().SequenceEqual(other._runs));

    /// <summary>Whether any pixel has a colour of <paramref name="table"/> that shows.</summary>
    public bool Shows(ReadOnlySpan<Egami.Pixels.Rgba8> table)
    {
        for (int i = 0; i < table.Length; i++)
        {
            if (table[i].A != 0 && (_used[i >> 6] & 1UL << (i & 63)) != 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Reads the runs: each call gives the next entry and how many pixels have it.</summary>
    public bool Next(ref int at, out int value, out int length)
    {
        value = length = 0;
        if (at >= _runs.Length)
        {
            return false;
        }

        value = _runs[at++];
        for (int shift = 0; ; shift += 7)
        {
            int part = _runs[at++];
            length |= (part & 0x7F) << shift;
            if (part < 0x80)
            {
                return true;
            }
        }
    }
}

/// <summary>A region of an epoch (EN 300 743 7.2.3): its pixel buffer, which objects draw into, and where its objects go.</summary>
internal sealed class DvbRegion(int width, int height, int depth)
{
    public int Width { get; } = width;

    public int Height { get; } = height;

    /// <summary>Gets the depth: 1 for 2 bit, 2 for 4 bit, 3 for 8 bit.</summary>
    public int Depth { get; } = depth;

    public byte[] Pixels { get; } = new byte[width * height];

    public int Clut { get; set; }

    public List<DvbObjectPlace> Objects { get; } = [];

    /// <summary>Gets or sets the pixels as last kept, or <see langword="null"/> when they have changed since.</summary>
    public DvbBitmap? Bitmap { get; set; }
}

/// <summary>Where a region shows an object.</summary>
internal readonly record struct DvbObjectPlace(int Id, int X, int Y);
