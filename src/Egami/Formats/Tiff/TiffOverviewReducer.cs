using System.Runtime.InteropServices;

using Egami.Operations;
using Egami.Operations.Resampling;

namespace Egami.Formats.Tiff;

/// <summary>
/// Makes one overview of a Cloud Optimized GeoTIFF from the level above it, a row at a time: rows come in the stored form, each is
/// filtered across into a small ring of rows, and each overview row goes on to its page as soon as the last row it reaches has
/// come. It works on the stored samples, so every pixel type, signed and float samples, and WriteBands' bands reduce alike: values
/// in double precision, straight alpha weighing the other samples as a resize does, integers rounded and clamped, floats kept as
/// they are. Palette and 1-bit pages, and <see cref="ResampleFilter.Nearest"/>, pick samples instead.
/// </summary>
/// <remarks>
/// Samples load into <see cref="_line"/> and are weighed in <see cref="Horizontal"/> and <see cref="Vertical"/>; a weighing that
/// leaves out no-data samples would carry a weight sum beside each value through the same two passes.
/// </remarks>
internal sealed class TiffOverviewReducer : ITiffRowSink
{
    private readonly ITiffStoredRows _target;
    private readonly int _sourceWidth;
    private readonly int _width;
    private readonly int _height;
    private readonly int _samples;
    private readonly int _bits;
    private readonly int _format;
    private readonly int _alpha;
    private readonly double _alphaMax;
    private readonly bool _packed;
    private readonly bool _nearest;
    private readonly int _paddedWidth;
    private readonly int[] _hFirst;
    private readonly int[] _hCount;
    private readonly float[] _hWeights;
    private readonly int _hStride;
    private readonly int[] _vFirst;
    private readonly int[] _vCount;
    private readonly float[] _vWeights;
    private readonly int _vStride;
    private readonly double[] _line;
    private readonly double[] _ring;
    private readonly double[] _out;
    private readonly byte[] _row;
    private int _source;
    private int _y;

    public TiffOverviewReducer(TiffPlan plan, int sourceWidth, int sourceHeight, int width, int height, ResampleFilter filter, ITiffStoredRows target)
    {
        _target = target;
        _sourceWidth = sourceWidth;
        _width = width;
        _height = height;
        _samples = plan.Samples;
        _bits = plan.Bits;
        _format = plan.Format;
        _packed = plan.Store is TiffStore.Bilevel or TiffStore.Palette;
        _nearest = _packed || filter == ResampleFilter.Nearest;
        _alpha = plan.Extra == 2 && plan.Store != TiffStore.Bands ? _samples - 1 : -1;
        _alphaMax = _format == 3 ? 1 : (1L << _bits) - 1;
        int tile = plan.TileSize;
        _paddedWidth = (width + tile - 1) / tile * tile;
        ResampleFilter used = _nearest ? ResampleFilter.Nearest : filter;
        (_hFirst, _hCount, _hWeights, _hStride) = Weights(used, width, sourceWidth);
        (_vFirst, _vCount, _vWeights, _vStride) = Weights(used, height, sourceHeight);
        _row = new byte[_packed ? plan.RowBytes(_paddedWidth) : plan.RowBytes(width)];
        if (_nearest)
        {
            _line = _ring = _out = [];
            return;
        }

        _line = new double[sourceWidth * _samples];
        _ring = new double[_vStride * width * _samples];
        _out = new double[width * _samples];
    }

    private static (int[] First, int[] Count, float[] Weights, int Stride) Weights(ResampleFilter filter, int size, int source)
    {
        using ResizeWeights weights = ResizeWeights.Build(filter, size, 0, source, 0, source - 1);
        return (weights.First[..size], weights.Count[..size], weights.Weights[..(size * weights.Stride)], weights.Stride);
    }

    public void Take(ReadOnlySpan<byte> row)
    {
        int r = _source++;
        if (_y >= _height)
        {
            return;
        }

        if (_nearest)
        {
            // Each overview row repeats the source row it samples, once the source has reached it.
            while (_y < _height && _vFirst[_y] == r)
            {
                Pick(row);
                _target.WriteStored(_row);
                _y++;
            }

            return;
        }

        int rowLength = _width * _samples;
        if (r >= _vFirst[_y])
        {
            Load(row);
            Horizontal(_ring.AsSpan(r % _vStride * rowLength, rowLength));
        }

        while (_y < _height && _vFirst[_y] + _vCount[_y] - 1 <= r)
        {
            Vertical(_y);
            Store();
            _target.WriteStored(_row);
            _y++;
        }
    }

    /// <summary>Picks each overview pixel's source pixel: whole samples copied, or indexes of fewer than 8 bits moved bit by bit.</summary>
    private void Pick(ReadOnlySpan<byte> row)
    {
        if (!_packed || _bits == 8)
        {
            int pixel = _samples * _bits / 8;
            for (int x = 0; x < _width; x++)
            {
                row.Slice(_hFirst[x] * pixel, pixel).CopyTo(_row.AsSpan(x * pixel));
            }

            // A palette page's tiles past the right edge repeat the last index.
            for (int x = _width; _packed && x < _paddedWidth; x++)
            {
                _row[x] = _row[_width - 1];
            }

            return;
        }

        // Indexes of 1, 2 or 4 bits, the first pixel in the high bits; past the right edge the last pixel repeats.
        int bits = _bits;
        int mask = (1 << bits) - 1;
        Array.Clear(_row);
        for (int x = 0; x < _paddedWidth; x++)
        {
            int from = _hFirst[Math.Min(x, _width - 1)] * bits;
            int value = (row[from >> 3] >> (8 - bits - (from & 7))) & mask;
            int to = x * bits;
            _row[to >> 3] |= (byte)(value << (8 - bits - (to & 7)));
        }
    }

    /// <summary>Loads a stored row's samples as numbers, the colors weighed by straight alpha.</summary>
    private void Load(ReadOnlySpan<byte> row)
    {
        Span<double> line = _line;
        int count = _sourceWidth * _samples;
        switch ((_bits, _format))
        {
            case (8, 1):
                for (int i = 0; i < count; i++)
                {
                    line[i] = row[i];
                }

                break;
            case (8, _):
                for (int i = 0; i < count; i++)
                {
                    line[i] = (sbyte)row[i];
                }

                break;
            case (16, 1):
                ReadOnlySpan<ushort> u16 = MemoryMarshal.Cast<byte, ushort>(row);
                for (int i = 0; i < count; i++)
                {
                    line[i] = u16[i];
                }

                break;
            case (16, 2):
                ReadOnlySpan<short> s16 = MemoryMarshal.Cast<byte, short>(row);
                for (int i = 0; i < count; i++)
                {
                    line[i] = s16[i];
                }

                break;
            case (16, _):
                ReadOnlySpan<Half> f16 = MemoryMarshal.Cast<byte, Half>(row);
                for (int i = 0; i < count; i++)
                {
                    line[i] = (double)f16[i];
                }

                break;
            case (32, 1):
                ReadOnlySpan<uint> u32 = MemoryMarshal.Cast<byte, uint>(row);
                for (int i = 0; i < count; i++)
                {
                    line[i] = u32[i];
                }

                break;
            case (32, 2):
                ReadOnlySpan<int> s32 = MemoryMarshal.Cast<byte, int>(row);
                for (int i = 0; i < count; i++)
                {
                    line[i] = s32[i];
                }

                break;
            default:
                ReadOnlySpan<float> f32 = MemoryMarshal.Cast<byte, float>(row);
                for (int i = 0; i < count; i++)
                {
                    line[i] = f32[i];
                }

                break;
        }

        if (_alpha >= 0)
        {
            for (int i = 0; i < count; i += _samples)
            {
                double a = Math.Clamp(line[i + _alpha] / _alphaMax, 0, 1);
                for (int c = 0; c < _alpha; c++)
                {
                    line[i + c] *= a;
                }
            }
        }
    }

    /// <summary>Filters the loaded row across into <paramref name="target"/>, one overview row wide.</summary>
    private void Horizontal(Span<double> target)
    {
        int samples = _samples;
        ReadOnlySpan<double> line = _line;
        for (int x = 0; x < _width; x++)
        {
            int first = _hFirst[x] * samples;
            ReadOnlySpan<float> weights = _hWeights.AsSpan(x * _hStride, _hCount[x]);
            for (int c = 0; c < samples; c++)
            {
                double sum = 0;
                for (int k = 0; k < weights.Length; k++)
                {
                    sum += weights[k] * line[first + (k * samples) + c];
                }

                target[(x * samples) + c] = sum;
            }
        }
    }

    /// <summary>Filters the ring's rows down into overview row <paramref name="y"/>.</summary>
    private void Vertical(int y)
    {
        int rowLength = _width * _samples;
        Span<double> output = _out;
        output.Clear();
        int first = _vFirst[y];
        ReadOnlySpan<float> weights = _vWeights.AsSpan(y * _vStride, _vCount[y]);
        for (int k = 0; k < weights.Length; k++)
        {
            double w = weights[k];
            ReadOnlySpan<double> source = _ring.AsSpan((first + k) % _vStride * rowLength, rowLength);
            for (int i = 0; i < rowLength; i++)
            {
                output[i] += w * source[i];
            }
        }
    }

    /// <summary>Stores the overview row: alpha divided out, integers rounded and clamped to their range, floats as they are.</summary>
    private void Store()
    {
        Span<double> values = _out;
        int count = _width * _samples;
        if (_alpha >= 0)
        {
            for (int i = 0; i < count; i += _samples)
            {
                double a = Math.Clamp(values[i + _alpha], 0, _alphaMax);
                values[i + _alpha] = a;
                double scale = a > 0 ? _alphaMax / a : 0;
                for (int c = 0; c < _alpha; c++)
                {
                    values[i + c] *= scale;
                }
            }
        }

        Span<byte> row = _row;
        switch ((_bits, _format))
        {
            case (8, 1):
                for (int i = 0; i < count; i++)
                {
                    row[i] = (byte)Integer(values[i], 0, byte.MaxValue);
                }

                break;
            case (8, _):
                for (int i = 0; i < count; i++)
                {
                    row[i] = (byte)(sbyte)Integer(values[i], sbyte.MinValue, sbyte.MaxValue);
                }

                break;
            case (16, 1):
                Span<ushort> u16 = MemoryMarshal.Cast<byte, ushort>(row);
                for (int i = 0; i < count; i++)
                {
                    u16[i] = (ushort)Integer(values[i], 0, ushort.MaxValue);
                }

                break;
            case (16, 2):
                Span<short> s16 = MemoryMarshal.Cast<byte, short>(row);
                for (int i = 0; i < count; i++)
                {
                    s16[i] = (short)Integer(values[i], short.MinValue, short.MaxValue);
                }

                break;
            case (16, _):
                Span<Half> f16 = MemoryMarshal.Cast<byte, Half>(row);
                for (int i = 0; i < count; i++)
                {
                    f16[i] = (Half)values[i];
                }

                break;
            case (32, 1):
                Span<uint> u32 = MemoryMarshal.Cast<byte, uint>(row);
                for (int i = 0; i < count; i++)
                {
                    u32[i] = (uint)Integer(values[i], 0, uint.MaxValue);
                }

                break;
            case (32, 2):
                Span<int> s32 = MemoryMarshal.Cast<byte, int>(row);
                for (int i = 0; i < count; i++)
                {
                    s32[i] = (int)Integer(values[i], int.MinValue, int.MaxValue);
                }

                break;
            default:
                Span<float> f32 = MemoryMarshal.Cast<byte, float>(row);
                for (int i = 0; i < count; i++)
                {
                    f32[i] = (float)values[i];
                }

                break;
        }
    }

    /// <summary>Rounds to the nearest integer, halves away from zero, clamped to the range; NaN is 0.</summary>
    private static long Integer(double value, long min, long max) =>
        double.IsNaN(value) ? 0 : (long)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), min, max);
}
