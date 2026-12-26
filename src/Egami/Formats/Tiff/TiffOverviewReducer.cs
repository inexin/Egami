using System.Numerics;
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
/// With a no-data value (<see cref="Metadata.GeoReference.NoData"/>), samples equal to it, and NaN, weigh nothing. Where an
/// overview pixel's weights reach no no-data sample it is weighed as without one; where they do, the filter's negative lobes
/// are left out and the valid samples' weights renormalised, so nothing overshoots where few valid samples are left, and a pixel
/// with no valid sample under its positive weights, or none in its own footprint (the 2 × 2 source pixels it covers), is the
/// no-data value, as GDAL's COG driver makes it. Alpha is never a no-data sample and still weighs the
/// colors.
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
    private readonly double[] _ring;
    private readonly int _ringRows;
    private readonly byte[] _row;
    private readonly int _parallelism;
    private readonly int _sourceHeight;
    private readonly Lane[] _lanes = [];
    private readonly Output[] _outputs = [];
    private readonly byte[][] _pending = [];
    private int _pendingCount;
    private readonly bool _masked;
    private readonly double _noData;
    private readonly double _noDataStored;

    // The range of an integer sample; empty for floating point.
    private readonly double _low;
    private readonly double _high;
    private readonly float[] _hPositive = [];
    private readonly double[] _hSum = [];
    private readonly float[] _vPositive = [];
    private readonly double[] _ringWeight = [];
    private readonly double[] _ringCover = [];
    private readonly bool[] _ringPartial = [];
    private readonly bool[] _ringFoot = [];
    private readonly (int First, int Count)[] _hFoot = [];
    private readonly (int First, int Count)[] _vFoot = [];
    private int _source;
    private int _y;

    /// <summary>
    /// Starts an overview of <paramref name="width"/> × <paramref name="height"/> from a level of
    /// <paramref name="sourceWidth"/> × <paramref name="sourceHeight"/>; samples equal to <paramref name="noData"/>, when given,
    /// weigh nothing. With <paramref name="parallelism"/> above 1, rows gather in batches whose rows are filtered on several threads;
    /// each value is worked out as it is one row at a time, so the overview is the same.
    /// </summary>
    public TiffOverviewReducer(TiffPlan plan, int sourceWidth, int sourceHeight, int width, int height, ResampleFilter filter, ITiffStoredRows target, double? noData = null, int parallelism = 1)
    {
        _target = target;
        _sourceWidth = sourceWidth;
        _sourceHeight = sourceHeight;
        _width = width;
        _height = height;
        _samples = plan.Samples;
        _bits = plan.Bits;
        _format = plan.Format;
        _packed = plan.Store is TiffStore.Bilevel or TiffStore.Palette;
        _nearest = _packed || filter == ResampleFilter.Nearest;
        _alpha = plan.Extra == 2 && plan.Store != TiffStore.Bands ? _samples - 1 : -1;
        _alphaMax = _format == 3 ? 1 : (1L << _bits) - 1;
        (_low, _high) = _format switch
        {
            3 => (double.PositiveInfinity, double.NegativeInfinity),
            2 => (-Math.Pow(2, _bits - 1), Math.Pow(2, _bits - 1) - 1),
            _ => (0, Math.Pow(2, _bits) - 1),
        };
        int tile = plan.TileSize;
        _paddedWidth = (width + tile - 1) / tile * tile;
        ResampleFilter used = _nearest ? ResampleFilter.Nearest : filter;
        (_hFirst, _hCount, _hWeights, _hStride) = Weights(used, width, sourceWidth);
        (_vFirst, _vCount, _vWeights, _vStride) = Weights(used, height, sourceHeight);
        if (_nearest)
        {
            _hFirst = NearestFirst(width, sourceWidth);
            _vFirst = NearestFirst(height, sourceHeight);
        }
        _row = new byte[_packed ? plan.RowBytes(_paddedWidth) : plan.RowBytes(width)];
        if (_nearest)
        {
            _ring = [];
            return;
        }

        // A batch of source rows, filtered across side by side, then the overview rows they complete, filtered down side by side;
        // the ring keeps the rows the next overview row still reaches beside the batch.
        _parallelism = Math.Max(1, parallelism);
        int batch = _parallelism > 1 ? Math.Clamp(4 * _parallelism, 8, 64) : 1;
        _ringRows = _vStride + batch - 1;
        _ring = new double[_ringRows * width * _samples];
        _masked = noData is double;
        _lanes = new Lane[batch];
        _outputs = new Output[(batch / 2) + 2];
        _pending = batch > 1 ? new byte[batch][] : [];
        for (int i = 0; i < batch; i++)
        {
            _lanes[i] = new Lane(sourceWidth * _samples, _masked, _alpha >= 0);
            if (batch > 1)
            {
                _pending[i] = new byte[plan.RowBytes(sourceWidth)];
            }
        }

        for (int i = 0; i < _outputs.Length; i++)
        {
            _outputs[i] = new Output(width, _samples, _row.Length, _masked, _alpha >= 0);
        }

        if (noData is not double value)
        {
            return;
        }

        // Compared in the stored precision, so a float page's -9999.9 or 0.1 matches the samples written for it.
        _noData = value;
        _noDataStored = (_bits, _format) switch
        {
            (32, 3) => (float)value,
            (16, 3) => (double)(Half)value,
            _ => value,
        };
        _hPositive = [.. _hWeights.Select(w => Math.Max(w, 0f))];
        _hSum = new double[width];
        for (int x = 0; x < width; x++)
        {
            foreach (float w in _hWeights.AsSpan(x * _hStride, _hCount[x]))
            {
                _hSum[x] += w;
            }
        }
        _vPositive = [.. _vWeights.Select(w => Math.Max(w, 0f))];
        _ringWeight = new double[_ring.Length];
        _ringPartial = new bool[_ringRows * width];
        _ringFoot = new bool[_ring.Length];
        // A box's footprint is its own span (where a pixel with no valid sample is no data already); other filters' is the pixel's area.
        _hFoot = filter == ResampleFilter.Box ? [.. _hFirst.Zip(_hCount)] : Footprints(width, sourceWidth);
        _vFoot = filter == ResampleFilter.Box ? [.. _vFirst.Zip(_vCount)] : Footprints(height, sourceHeight);
        if (_alpha >= 0)
        {
            _ringCover = new double[_ring.Length];
        }
    }

    /// <summary>
    /// Returns box weights as the share of each source pixel the overview pixel's area covers, GDAL's average: 1/4 each at an exact
    /// halving, fractions at the edges of a pixel where the sizes were rounded down.
    /// </summary>
    private static (int[] First, int[] Count, float[] Weights, int Stride) AreaWeights(int size, int source)
    {
        double ratio = (double)source / size;
        int stride = (int)Math.Ceiling(ratio) + 1;
        int[] first = new int[size];
        int[] count = new int[size];
        float[] weights = new float[size * stride];
        for (int i = 0; i < size; i++)
        {
            double start = i * ratio, end = Math.Min(source, (i + 1) * ratio);
            int from = (int)Math.Floor(start);
            int to = Math.Min(source, (int)Math.Ceiling(end));
            first[i] = from;
            count[i] = to - from;
            for (int j = from; j < to; j++)
            {
                weights[(i * stride) + j - from] = (float)((Math.Min(end, j + 1) - Math.Max(start, j)) / (end - start));
            }
        }

        return (first, count, weights, stride);
    }

    /// <summary>
    /// Returns the source pixels each overview pixel covers, its footprint: 2 at an exact halving; where the sizes were rounded
    /// down, its area's ends rounded to the nearest pixel edge, which matches GDAL's no-data overviews best.
    /// </summary>
    private static (int First, int Count)[] Footprints(int size, int source)
    {
        (int, int)[] spans = new (int, int)[size];
        for (int i = 0; i < size; i++)
        {
            // The pixel's area, i × source / size to (i + 1) × source / size, its ends rounded to the nearest pixel edge.
            int first = (int)((((2L * i * source) + size) / (2L * size)));
            int end = (int)((((2L * (i + 1) * source) + size) / (2L * size)));
            spans[i] = (Math.Min(first, source - 1), Math.Max(1, Math.Min(end, source) - Math.Min(first, source - 1)));
        }

        return spans;
    }

    /// <summary>
    /// Returns the source pixel each overview pixel picks: the one under its centre, the lower one where the centre falls between
    /// two, as GDAL's COG driver picks (the top left pixel of each 2 × 2 at an exact halving).
    /// </summary>
    private static int[] NearestFirst(int size, int source)
    {
        int[] first = new int[size];
        for (int i = 0; i < size; i++)
        {
            // floor((i + 0.5) × source / size − 0.5), in integers.
            long scaled = (((2L * i) + 1) * source) - size;
            first[i] = (int)Math.Clamp(scaled < 0 ? 0 : scaled / (2L * size), 0, source - 1);
        }

        return first;
    }

    private static (int[] First, int[] Count, float[] Weights, int Stride) Weights(ResampleFilter filter, int size, int source)
    {
        if (filter == ResampleFilter.Box)
        {
            return AreaWeights(size, source);
        }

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

        if (_pending.Length == 0)
        {
            // One row at a time: filtered across, then down into every overview row it completes.
            if (r >= _vFirst[_y])
            {
                Across(row, r, _lanes[0]);
            }

            while (_y < _height && _vFirst[_y] + _vCount[_y] - 1 <= r)
            {
                Down(_y, _outputs[0]);
                _target.WriteStored(_outputs[0].Row);
                _y++;
            }

            return;
        }

        row.CopyTo(_pending[_pendingCount++]);
        if (_pendingCount == _pending.Length || _source == _sourceHeight)
        {
            Flush();
        }
    }

    /// <summary>
    /// Filters the batch of source rows across on several threads, then the overview rows they complete down, a few at a time on
    /// several threads, and hands those on in order.
    /// </summary>
    private void Flush()
    {
        int count = _pendingCount;
        int last = _source - 1;
        int start = last - count + 1;
        int needed = _vFirst[_y];
        _pendingCount = 0;
        ParallelOptions parallel = new() { MaxDegreeOfParallelism = _parallelism };
        Parallel.For(0, count, parallel, i =>
        {
            if (start + i >= needed)
            {
                Across(_pending[i], start + i, _lanes[i]);
            }
        });

        while (_y < _height && _vFirst[_y] + _vCount[_y] - 1 <= last)
        {
            int ready = 0;
            while (ready < _outputs.Length && _y + ready < _height && _vFirst[_y + ready] + _vCount[_y + ready] - 1 <= last)
            {
                ready++;
            }

            int y = _y;
            Parallel.For(0, ready, parallel, i => Down(y + i, _outputs[i]));
            for (int i = 0; i < ready; i++)
            {
                _target.WriteStored(_outputs[i].Row);
            }

            _y += ready;
        }
    }

    /// <summary>Loads source row <paramref name="r"/> and filters it across into its ring row.</summary>
    private void Across(ReadOnlySpan<byte> row, int r, Lane lane)
    {
        int rowLength = _width * _samples;
        int ringRow = r % _ringRows;
        Load(row, lane);
        if (_masked)
        {
            HorizontalMasked(lane, ringRow);
        }
        else
        {
            Horizontal(lane, _ring.AsSpan(ringRow * rowLength, rowLength));
        }
    }

    /// <summary>Filters the ring down into overview row <paramref name="y"/> and stores it in <paramref name="output"/>'s row.</summary>
    private void Down(int y, Output output)
    {
        if (_masked)
        {
            VerticalMasked(y, output);
        }
        else
        {
            Vertical(y, output);
        }

        Store(output);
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

            // A palette page's tiles past the right edge stay zero, as GDAL's COG driver writes them.
            return;
        }

        // Indexes of 1, 2 or 4 bits, the first pixel in the high bits; past the right edge the bits stay zero.
        int bits = _bits;
        int mask = (1 << bits) - 1;
        Array.Clear(_row);
        for (int x = 0; x < _width; x++)
        {
            int from = _hFirst[x] * bits;
            int value = (row[from >> 3] >> (8 - bits - (from & 7))) & mask;
            int to = x * bits;
            _row[to >> 3] |= (byte)(value << (8 - bits - (to & 7)));
        }
    }

    /// <summary>Loads a stored row's samples as numbers, the colors weighed by straight alpha.</summary>
    private void Load(ReadOnlySpan<byte> row, Lane lane)
    {
        Span<double> line = lane.Line;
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

        if (_masked)
        {
            Mask(count, lane);
            return;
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

    /// <summary>
    /// Marks the loaded samples for the no-data passes: a no-data sample or NaN becomes NaN, which the passes skip, and
    /// <see cref="Lane.Bad"/> counts the pixels holding one, so a pass sees at once whether a filter's span holds any. With alpha the
    /// colors are weighed by it, the weights kept in <see cref="Lane.Weight"/>; alpha is always valid and weighs 1.
    /// </summary>
    private void Mask(int count, Lane lane)
    {
        Span<double> line = lane.Line;
        Span<double> weight = lane.Weight;
        Span<int> bads = lane.Bad;
        double noData = _noDataStored;
        int bad = 0;
        for (int i = 0, x = 0; i < count; i += _samples, x++)
        {
            double a = _alpha >= 0 ? Math.Clamp(line[i + _alpha] / _alphaMax, 0, 1) : 1;
            bool any = false;
            for (int c = 0; c < _samples; c++)
            {
                int at = i + c;
                double value = line[at];
                if (c == _alpha)
                {
                    weight[at] = 1;
                }
                else if (double.IsNaN(value) || value == noData)
                {
                    line[at] = double.NaN;
                    any = true;
                }
                else if (_alpha >= 0)
                {
                    line[at] = value * a;
                    weight[at] = a;
                }
            }

            bad += any ? 1 : 0;
            bads[x + 1] = bad;
        }
    }

    /// <summary>Filters the loaded row across into <paramref name="target"/>, one overview row wide.</summary>
    private void Horizontal(Lane lane, Span<double> target)
    {
        int samples = _samples;
        ReadOnlySpan<double> line = lane.Line;
        if (samples == 3)
        {
            // RGB's three sums side by side, each added up in the same order as below, so the values are the same.
            for (int x = 0; x < _width; x++)
            {
                ReadOnlySpan<double> span = line[(_hFirst[x] * 3)..];
                ReadOnlySpan<float> weights = _hWeights.AsSpan(x * _hStride, _hCount[x]);
                double r = 0, g = 0, b = 0;
                for (int k = 0, i = 0; k < weights.Length; k++, i += 3)
                {
                    double w = weights[k];
                    r += w * span[i];
                    g += w * span[i + 1];
                    b += w * span[i + 2];
                }

                Span<double> to = target.Slice(x * 3, 3);
                to[0] = r;
                to[1] = g;
                to[2] = b;
            }

            return;
        }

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

    /// <summary>
    /// Filters the loaded row across into ring row <paramref name="ringRow"/> as <see cref="Horizontal"/> does, beside each value
    /// its weight (with alpha, the weight of the valid samples times their alpha; without, of the valid samples) and, with alpha,
    /// the valid samples' weight. A span holding a no-data sample takes only the positive weights and is marked partial.
    /// </summary>
    private void HorizontalMasked(Lane lane, int ringRow)
    {
        int samples = _samples;
        int length = _width * samples;
        int at = ringRow * length;
        bool alpha = _alpha >= 0;
        ReadOnlySpan<double> line = lane.Line;
        ReadOnlySpan<double> lineWeight = lane.Weight;
        ReadOnlySpan<int> bad = lane.Bad;
        Span<double> value = _ring.AsSpan(at, length);
        Span<double> weight = _ringWeight.AsSpan(at, length);
        Span<double> cover = alpha ? _ringCover.AsSpan(at, length) : default;
        Span<bool> partial = _ringPartial.AsSpan(ringRow * _width, _width);
        Span<bool> foot = _ringFoot.AsSpan(at, length);
        for (int x = 0; x < _width; x++)
        {
            int from = _hFirst[x];
            int count = _hCount[x];
            int first = from * samples;
            bool full = bad[from + count] == bad[from];
            partial[x] = !full;
            (int footFirst, int footCount) = _hFoot[x];
            for (int c = 0; c < samples; c++)
            {
                // Whether the pixel's own footprint in this row holds a valid sample.
                bool valid = full;
                for (int k = 0; !valid && k < footCount; k++)
                {
                    valid = !double.IsNaN(line[((footFirst + k) * samples) + c]);
                }

                foot[(x * samples) + c] = valid;
            }

            ReadOnlySpan<float> weights = (full ? _hWeights : _hPositive).AsSpan(x * _hStride, count);
            if (full && !alpha)
            {
                // No no-data sample in the span: the plain weighing, its weight the weights' sum.
                for (int c = 0; c < samples; c++)
                {
                    double sum = 0;
                    for (int k = 0; k < weights.Length; k++)
                    {
                        sum += weights[k] * line[first + (k * samples) + c];
                    }

                    value[(x * samples) + c] = sum;
                    weight[(x * samples) + c] = _hSum[x];
                }

                continue;
            }

            for (int c = 0; c < samples; c++)
            {
                double sum = 0, sumWeight = 0, sumCover = 0;
                for (int k = 0; k < weights.Length; k++)
                {
                    int i = first + (k * samples) + c;
                    double v = line[i];
                    if (double.IsNaN(v))
                    {
                        continue;
                    }

                    double w = weights[k];
                    sum += w * v;
                    sumCover += w;
                    if (alpha)
                    {
                        sumWeight += w * lineWeight[i];
                    }
                }

                int o = (x * samples) + c;
                value[o] = sum;
                weight[o] = alpha ? sumWeight : sumCover;
                if (alpha)
                {
                    cover[o] = sumCover;
                }
            }
        }
    }

    /// <summary>
    /// Filters the ring's rows down into overview row <paramref name="y"/> as <see cref="Vertical"/> does. A pixel none of whose
    /// rows is partial comes out as the plain weighing gives it; otherwise only the positive weights count, each value is divided by
    /// its weight, and one with no valid sample is NaN, the no-data value.
    /// </summary>
    private void VerticalMasked(int y, Output target)
    {
        int samples = _samples;
        int rowLength = _width * samples;
        bool alpha = _alpha >= 0;
        Span<double> output = target.Values;
        Span<double> weight = target.Weight;
        Span<double> cover = alpha ? target.Cover : target.Weight;
        Span<bool> partial = target.Partial;
        Span<bool> footAny = target.Foot;
        output.Clear();
        footAny.Clear();
        weight.Clear();
        cover.Clear();
        partial.Clear();
        int first = _vFirst[y];
        int count = _vCount[y];
        for (int k = 0; k < count; k++)
        {
            ReadOnlySpan<bool> rowPartial = _ringPartial.AsSpan((first + k) % _ringRows * _width, _width);
            for (int x = 0; x < _width; x++)
            {
                partial[x] |= rowPartial[x];
            }
        }

        // The rows of the pixel's own footprint that the filter reaches, and whether any holds a valid sample under it.
        (int footFirst, int footCount) = _vFoot[y];
        for (int r = Math.Max(footFirst, first); r < Math.Min(footFirst + footCount, first + count); r++)
        {
            ReadOnlySpan<bool> rowFoot = _ringFoot.AsSpan(r % _ringRows * rowLength, rowLength);
            for (int i = 0; i < rowLength; i++)
            {
                footAny[i] |= rowFoot[i];
            }
        }

        ReadOnlySpan<float> plain = _vWeights.AsSpan(y * _vStride, count);
        ReadOnlySpan<float> positive = _vPositive.AsSpan(y * _vStride, count);
        for (int k = 0; k < count; k++)
        {
            int at = (first + k) % _ringRows * rowLength;
            ReadOnlySpan<double> value = _ring.AsSpan(at, rowLength);
            ReadOnlySpan<double> ringWeight = _ringWeight.AsSpan(at, rowLength);
            ReadOnlySpan<double> ringCover = alpha ? _ringCover.AsSpan(at, rowLength) : default;
            double w = plain[k];
            double wp = positive[k];
            for (int x = 0, i = 0; x < _width; x++)
            {
                double wk = partial[x] ? wp : w;
                for (int c = 0; c < samples; c++, i++)
                {
                    output[i] += wk * value[i];
                    weight[i] += wk * ringWeight[i];
                    if (alpha)
                    {
                        cover[i] += wk * ringCover[i];
                    }
                }
            }
        }

        for (int x = 0, i = 0; x < _width; x++)
        {
            for (int c = 0; c < samples; c++, i++)
            {
                if (!partial[x])
                {
                    // Colors weighed by alpha are divided by it, as the plain path does; alpha and alpha-less samples are as summed.
                    if (alpha && c != _alpha)
                    {
                        output[i] = weight[i] > 0 ? output[i] / weight[i] : 0;
                    }
                }
                else if (cover[i] <= 1e-12 || (!footAny[i] && c != _alpha))
                {
                    // No valid sample under the positive weights, or none in the pixel's own footprint, where GDAL's overview
                    // is no data too even when the filter reaches valid samples further out.
                    output[i] = double.NaN;
                }
                else
                {
                    output[i] = weight[i] > 0 ? output[i] / weight[i] : 0;
                }
            }
        }
    }

    /// <summary>Filters the ring's rows down into overview row <paramref name="y"/>.</summary>
    private void Vertical(int y, Output target)
    {
        int rowLength = _width * _samples;
        Span<double> output = target.Values;
        output.Clear();
        int first = _vFirst[y];
        ReadOnlySpan<float> weights = _vWeights.AsSpan(y * _vStride, _vCount[y]);
        for (int k = 0; k < weights.Length; k++)
        {
            double w = weights[k];
            ReadOnlySpan<double> source = _ring.AsSpan((first + k) % _ringRows * rowLength, rowLength);
            int i = 0;
            if (Vector.IsHardwareAccelerated)
            {
                // A multiply and an add per sample, as the scalar loop does, so the values are the same.
                Vector<double> weight = new(w);
                Span<Vector<double>> into = MemoryMarshal.Cast<double, Vector<double>>(output);
                ReadOnlySpan<Vector<double>> from = MemoryMarshal.Cast<double, Vector<double>>(source);
                for (int v = 0; v < from.Length; v++)
                {
                    into[v] += weight * from[v];
                }

                i = from.Length * Vector<double>.Count;
            }

            for (; i < rowLength; i++)
            {
                output[i] += w * source[i];
            }
        }
    }

    /// <summary>Stores the overview row: alpha divided out, integers rounded and clamped to their range, floats as they are.</summary>
    private void Store(Output target)
    {
        Span<double> values = target.Values;
        int count = _width * _samples;
        if (_masked)
        {
            // VerticalMasked divided by the weights already; NaN marks the samples that are no data.
            for (int i = 0; i < count; i++)
            {
                if (double.IsNaN(values[i]))
                {
                    values[i] = _noData;
                }
                else if (!(values[i] > _low && values[i] < _high && Math.Abs(values[i] - _noData) > 0.5) && (_alpha < 0 || i % _samples != _alpha))
                {
                    // Only a value near the no-data value or outside the sample's range can be stored as it.
                    values[i] = Beside(values[i]);
                }
            }
        }
        else if (_alpha >= 0)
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

        Span<byte> row = target.Row;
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

    /// <summary>
    /// Returns a valid sample as it is, or, where it would be stored as the no-data value and so read as a hole, the nearest
    /// other value of the sample type.
    /// </summary>
    private double Beside(double value)
    {
        double noData = _noData;
        switch ((_bits, _format))
        {
            case (32, 3):
                float single = (float)value;
                return single != (float)noData ? value : value < noData ? MathF.BitDecrement(single) : MathF.BitIncrement(single);
            case (16, 3):
                Half half = (Half)value;
                return half != (Half)noData ? value : (double)(value < noData ? Half.BitDecrement(half) : Half.BitIncrement(half));
            case (64, 3):
                return value != noData ? value : Math.BitIncrement(value);
            default:
                double min = _low;
                double max = _high;
                if (Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), min, max) != noData)
                {
                    return value;
                }

                return (value >= noData && noData < max) || noData <= min ? noData + 1 : noData - 1;
        }
    }

    /// <summary>Rounds to the nearest integer, halves away from zero, clamped to the range; NaN is 0.</summary>
    private static long Integer(double value, long min, long max) =>
        double.IsNaN(value) ? 0 : (long)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), min, max);

    /// <summary>One source row's scratch: its samples, with no-data their weights and how many pixels so far hold one.</summary>
    private sealed class Lane(int length, bool masked, bool alpha)
    {
        public double[] Line { get; } = new double[length];

        public double[] Weight { get; } = masked && alpha ? new double[length] : [];

        public int[] Bad { get; } = masked ? new int[length + 1] : [];
    }

    /// <summary>One overview row's scratch: its values, with no-data their weights and which pixels reach one, and the stored row.</summary>
    private sealed class Output(int width, int samples, int rowBytes, bool masked, bool alpha)
    {
        public double[] Values { get; } = new double[width * samples];

        public double[] Weight { get; } = masked ? new double[width * samples] : [];

        public double[] Cover { get; } = masked && alpha ? new double[width * samples] : [];

        public bool[] Partial { get; } = masked ? new bool[width] : [];

        public bool[] Foot { get; } = masked ? new bool[width * samples] : [];

        public byte[] Row { get; } = new byte[rowBytes];
    }
}
