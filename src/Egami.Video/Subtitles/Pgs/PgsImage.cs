using Egami.Pixels;

namespace Egami.Video.Subtitles.Pgs;

/// <summary>A graphics object: its size and its run-length coded palette indices.</summary>
internal sealed class PgsImage(int width, int height, byte[] data)
{
    // Worked out once, so that telling two different objects apart does not take reading both each time.
    private readonly int _hash = Hash(data);
    private byte[] _data = data;

    public int Width { get; } = width;

    public int Height { get; } = height;

    public bool SameAs(PgsImage other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (Width != other.Width || Height != other.Height || _hash != other._hash || !_data.AsSpan().SequenceEqual(other._data))
        {
            return false;
        }

        // Share the bytes, so that the next comparison sees at once that they are the same.
        other._data = _data;
        return true;
    }

    /// <summary>
    /// Draws the part of the object that starts at (<paramref name="left"/>, <paramref name="top"/>) into
    /// <paramref name="target"/>. Pixels no run reaches stay as they are. Returns <see langword="false"/> when the data ends
    /// before the part's last line does.
    /// </summary>
    public bool Draw(int left, int top, ReadOnlySpan<Rgba8> palette, Raster<Rgba8> target)
    {
        ReadOnlySpan<byte> data = _data;
        int at = 0, x = 0, y = 0, bottom = top + target.Height, right = left + target.Width;
        while (y < bottom)
        {
            if (at >= data.Length)
            {
                return false;
            }

            // A byte that is not zero is one pixel of that colour. Zero starts a run: two flag bits say whether the length
            // takes a second byte and whether a colour follows (colour 0 otherwise); a zero length ends the line.
            int color = data[at++], length = 1;
            if (color == 0)
            {
                if (at >= data.Length)
                {
                    return false;
                }

                int flags = data[at++];
                length = flags & 0x3F;
                if ((flags & 0x40) != 0)
                {
                    if (at >= data.Length)
                    {
                        return false;
                    }

                    length = length << 8 | data[at++];
                }

                if ((flags & 0x80) != 0)
                {
                    if (at >= data.Length)
                    {
                        return false;
                    }

                    color = data[at++];
                }

                if (length == 0)
                {
                    x = 0;
                    y++;
                    continue;
                }
            }

            if (y >= top)
            {
                int from = Math.Max(x, left), to = Math.Min(x + length, right);
                if (to > from)
                {
                    target.Row(y - top)[(from - left)..(to - left)].Fill(palette[color]);
                }
            }

            x = Math.Min(x + length, Width);
        }

        return true;
    }

    private static int Hash(byte[] data)
    {
        HashCode hash = default;
        hash.AddBytes(data);
        return hash.ToHashCode();
    }
}
