using System.Buffers.Binary;

namespace Egami.Formats.Jpeg2000;

/// <summary>
/// The table of an NLT marker of type 4, which maps the samples of the irreversible wavelet back before the binary complement of
/// type 3. No published standard describes it: OpenJPH calls it experimental, and OpenEXR's lossy HTJ2K (LJ2K) uses it. The
/// marker's layout and the arithmetic follow OpenJPH.
/// </summary>
internal sealed class J2kNltTable
{
    private const int HeaderBytes = 15;

    private readonly float[] _points;
    private readonly float _min;
    private readonly float _max;
    private readonly int _precision;

    private J2kNltTable(float[] points, float min, float max, int precision)
    {
        _points = points;
        _min = min;
        _max = max;
        _precision = precision;
    }

    /// <summary>
    /// Reads an NLT marker's body: Cnlt, BDnlt, Tnlt, the number of points less one, the ends of the range the points span as
    /// fractions of 2^32 - 1, the bits of a point and the points.
    /// </summary>
    internal static J2kNltTable Read(ReadOnlySpan<byte> body)
    {
        if (body.Length < HeaderBytes)
        {
            throw new InvalidDataException("An NLT table is cut short.");
        }

        int precision = (body[2] & 0x7F) + 1;
        int count = BinaryPrimitives.ReadUInt16BigEndian(body[4..]) + 1;
        uint min = BinaryPrimitives.ReadUInt32BigEndian(body[6..]);
        uint max = BinaryPrimitives.ReadUInt32BigEndian(body[10..]);
        if (precision is not (16 or 32) || body[14] != precision)
        {
            throw new UnsupportedFormatException("The codestream has an NLT table of other than 16 or 32 bits, which Egami does not read.");
        }

        if (count is < 2 or > 8192 || min >= max || body.Length != HeaderBytes + (count * (precision / 8)))
        {
            throw new InvalidDataException("An NLT table does not fit its marker.");
        }

        // One more entry than the marker has, so the last point can be interpolated from.
        float[] points = new float[count + 1];
        float divider = 1f / (1L << precision);
        for (int i = 0; i < count; i++)
        {
            points[i] = precision == 16
                ? BinaryPrimitives.ReadUInt16BigEndian(body[(HeaderBytes + (2 * i))..]) * divider
                : (float)BinaryPrimitives.ReadUInt32BigEndian(body[(HeaderBytes + (4 * i))..]) * divider;
        }

        points[count] = points[count - 1];
        const double Unit = 1.0 / uint.MaxValue;
        return new J2kNltTable(points, (float)(min * Unit), (float)(max * Unit), precision);
    }

    /// <summary>Maps a row of signed samples, as the inverse wavelet and component transform leave them, to integers.</summary>
    internal void Map(ReadOnlySpan<float> source, Span<int> target)
    {
        float[] points = _points;
        int last = points.Length - 2;
        float min = _min;
        float max = _max;
        float delta = (max - min) / last;
        float inverse = last / (max - min);
        float scale = 1L << _precision;
        float divider = 1f / scale;
        float half = 1L << (_precision - 1);
        for (int i = 0; i < source.Length; i++)
        {
            float t = Math.Clamp((source[i] * divider) + 0.5f, min, max);
            int k = Math.Clamp((int)((t - min) * inverse), 0, last);
            float low = points[k];
            float z = low + ((t - (min + (k * delta))) * inverse * (points[k + 1] - low));
            float v = (z * scale) - half;
            target[i] = (int)(v + (v >= 0 ? 0.5f : -0.5f));
        }
    }
}
