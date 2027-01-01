using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

using Egami.Operations.Geometry;
using Egami.Operations.Resampling;
using Egami.Operations.Scopes;
using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// Telea's fast marching inpainting (Journal of Graphics Tools 9(1), 2004). The mask becomes runs of hole pixels, grouped into
/// 8-connected parts; each part is filled on its own, from the known pixels around it and its own filled pixels, never another
/// part's, so parts run in parallel and the result does not depend on the thread count. In a part, Sethian's fast marching
/// method visits the hole in order of its distance T from the edge; a pixel is filled when the march first reaches it, from the
/// known pixels within the radius, each carried halfway along its own gradient and weighted by direction, distance
/// and level (the paper's dir, dst and lev). Filled values are mixed with the originals by the mask's coverage and written
/// last. Inside a scope it runs on the whole image, the mask moving with it, and only the scope's area is kept.
/// </summary>
internal sealed class InpaintOperation : IRasterOperation, IAreaTranslatable, INeighbourhoodStep, Geometry.IHoldsBuffers, IReadsRaster
{
    /// <summary>The largest radius.</summary>
    internal const int MaxRadius = 50;

    /// <summary>The largest growth.</summary>
    internal const int MaxGrow = 100;

    /// <summary>The largest patch of the patch method.</summary>
    internal const int MaxPatchSize = 31;

    private readonly Mask _mask;
    private readonly InpaintOptions _options;
    private readonly Disc _disc;
    private SelfCopy _self = new();

    internal InpaintOperation(Mask mask, InpaintOptions options)
    {
        _mask = mask;
        _options = options;
        _disc = new Disc(options.Radius);
    }

    /// <summary>Gets <see langword="null"/>: a part of the hole reads as far as it reaches, so a scope fills on the whole image.</summary>
    public (int X, int Y)? Reach => null;

    public void ReleaseBuffers() => _self.Release();

    public Raster? Reads => _mask.Source;

    public Size OutputSize(Size input) => input;

    public IRasterOperation? InArea(Rect area)
    {
        return new InpaintOperation(_mask with { Offset = new Point(_mask.Offset.X - area.X, _mask.Offset.Y - area.Y) }, _options) { _self = _self };
    }

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        OperationRows.CopyIfSeparate(input);
        Raster read = _self.Read(_mask.Source, input);
        try
        {
            MaskCoverage coverage = new(ReferenceEquals(read, _mask.Source) ? _mask : _mask with { Source = read });
            using HoleMap holes = HoleMap.Build(coverage, input.Source.Width, input.Source.Height, _options.Grow, input.CancellationToken);
            if (holes.Components > 0)
            {
                Fill(input, holes);
            }
        }
        finally
        {
            _self.Done(input);
        }
    }

    private void Fill<TPixel>(OperationInput<TPixel> input, HoleMap holes)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        RowConverter<TPixel> converter = new(null);
        float[] fill = ArrayPool<float>.Shared.Rent(holes.HoleCount * 4);
        bool[] skipped = ArrayPool<bool>.Shared.Rent(holes.Components);
        try
        {
            if (_options.Method == InpaintMethod.Patch && PatchInpainter.Run(input, converter, holes, _options, fill))
            {
                skipped.AsSpan(0, holes.Components).Clear();
                Write(input, converter, holes, fill, skipped);
                return;
            }

            long work = (long)holes.HoleCount * _disc.Count * 16;
            Chunks.Run(holes.Components, work, input.Context.MaxParallelism, (start, end) =>
            {
                using Marcher<TPixel> marcher = new(input.Source, converter, holes, _disc, fill, skipped);
                for (int c = start; c < end; c++)
                {
                    input.CancellationToken.ThrowIfCancellationRequested();
                    marcher.Run(c);
                }
            }, input.CancellationToken);

            Write(input, converter, holes, fill, skipped);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(fill);
            ArrayPool<bool>.Shared.Return(skipped);
        }
    }

    /// <summary>Mixes each filled run with the original by its coverage and writes it; the rest of the row is left as it is.</summary>
    private static void Write<TPixel>(OperationInput<TPixel> input, RowConverter<TPixel> converter, HoleMap holes, float[] fill, bool[] skipped)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Rect box = holes.Box;
        RowRunner.Run(box.Height, (long)box.Width * 16, input.Context.MaxParallelism, (start, end) =>
        {
            float[] floats = ArrayPool<float>.Shared.Rent(box.Width * 4);
            TPixel[] pixels = ArrayPool<TPixel>.Shared.Rent(box.Width);
            try
            {
                for (int by = start; by < end; by++)
                {
                    int y = box.Y + by;
                    for (int r = holes.RowFirst[by]; r < holes.RowFirst[by + 1]; r++)
                    {
                        if (skipped[holes.RunComponent[r]])
                        {
                            continue;
                        }

                        int x0 = holes.RunX0[r], n = holes.RunX1[r] - x0;
                        Span<float> values = floats.AsSpan(0, n * 4);
                        converter.Load(input.Source.Row(y).Slice(box.X + x0, n), values);
                        ReadOnlySpan<byte> cover = holes.Coverage.AsSpan((by * box.Width) + x0, n);
                        ReadOnlySpan<float> filled = fill.AsSpan(holes.RunStart[r] * 4, n * 4);
                        Mix(values, filled, cover);
                        Span<TPixel> stored = pixels.AsSpan(0, n);
                        converter.Store(values, stored, opaque: false);
                        stored.CopyTo(input.Destination.Row(y).Slice(box.X + x0, n));
                    }
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(floats);
                ArrayPool<TPixel>.Shared.Return(pixels);
            }
        }, input.CancellationToken);
    }

    /// <summary>Sets each pixel to original + (filled − original) · coverage / 255.</summary>
    private static void Mix(Span<float> values, ReadOnlySpan<float> filled, ReadOnlySpan<byte> cover)
    {
        Span<Vector128<float>> original = MemoryMarshal.Cast<float, Vector128<float>>(values);
        ReadOnlySpan<Vector128<float>> result = MemoryMarshal.Cast<float, Vector128<float>>(filled);
        for (int i = 0; i < cover.Length; i++)
        {
            original[i] = cover[i] == 255 ? result[i] : original[i] + ((result[i] - original[i]) * (cover[i] * (1f / 255f)));
        }
    }

    /// <summary>The offsets within the radius, nearest rows first, with 1 / |d| and 1 / |d|² for the weights.</summary>
    internal sealed class Disc
    {
        internal Disc(int radius)
        {
            Radius = radius;
            List<(int X, int Y)> offsets = [];
            for (int y = -radius; y <= radius; y++)
            {
                for (int x = -radius; x <= radius; x++)
                {
                    if ((x != 0 || y != 0) && (x * x) + (y * y) <= radius * radius)
                    {
                        offsets.Add((x, y));
                    }
                }
            }

            Count = offsets.Count;
            X = new int[Count];
            Y = new int[Count];
            InverseLength = new float[Count];
            InverseSquare = new float[Count];
            for (int i = 0; i < Count; i++)
            {
                (X[i], Y[i]) = offsets[i];
                float square = (offsets[i].X * offsets[i].X) + (offsets[i].Y * offsets[i].Y);
                InverseSquare[i] = 1f / square;
                InverseLength[i] = 1f / MathF.Sqrt(square);
            }
        }

        internal int Radius { get; }

        internal int Count { get; }

        internal int[] X { get; }

        internal int[] Y { get; }

        internal float[] InverseLength { get; }

        internal float[] InverseSquare { get; }
    }

    /// <summary>One thread's buffers for marching parts of the hole, grown as larger parts come.</summary>
    private sealed class Marcher<TPixel> : IDisposable
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        // A pixel's state: known (original or filled and final), on the starting edge (original, not yet visited), in the band
        // (filled, distance not final), inside the hole (not reached yet), or in another part of the hole (never read).
        private const byte Known = 0;
        private const byte Edge = 1;
        private const byte Band = 2;
        private const byte Inside = 3;
        private const byte Other = 4;

        private readonly PixelPlane<TPixel> _source;
        private readonly RowConverter<TPixel> _converter;
        private readonly HoleMap _holes;
        private readonly Disc _disc;
        private readonly float[] _fill;
        private readonly bool[] _skipped;

        private float[] _values = [];
        private byte[] _flags = [];
        private float[] _times = [];
        private float[] _keys = [];
        private int[] _items = [];
        private int _count;
        private int _width;

        internal Marcher(PixelPlane<TPixel> source, RowConverter<TPixel> converter, HoleMap holes, Disc disc, float[] fill, bool[] skipped)
        {
            _source = source;
            _converter = converter;
            _holes = holes;
            _disc = disc;
            _fill = fill;
            _skipped = skipped;
        }

        /// <summary>Fills part <paramref name="part"/> of the hole into the fill buffer, or marks it skipped when nothing around it is known.</summary>
        internal void Run(int part)
        {
            HoleMap holes = _holes;
            Rect box = holes.Box;
            int pad = _disc.Radius + 1;
            int left = Math.Max(box.X + holes.PartX0[part] - pad, 0), top = Math.Max(box.Y + holes.PartY0[part] - pad, 0);
            int right = Math.Min(box.X + holes.PartX1[part] + pad, _source.Width), bottom = Math.Min(box.Y + holes.PartY1[part] + pad, _source.Height);
            int width = right - left, height = bottom - top, area = width * height;
            _width = width;
            Ensure(ref _values, area * 4);
            Ensure(ref _flags, area);
            Ensure(ref _times, area);
            Span<float> values = _values.AsSpan(0, area * 4);
            Span<byte> flags = _flags.AsSpan(0, area);
            Span<float> times = _times.AsSpan(0, area);
            for (int y = 0; y < height; y++)
            {
                _converter.Load(_source.Row(top + y).Slice(left, width), values.Slice(y * width * 4, width * 4));
            }

            flags.Clear();
            times.Clear();

            // Every hole pixel in the window is another part's until this part's own runs are marked.
            int firstRow = Math.Max(top - box.Y, 0), lastRow = Math.Min(bottom - box.Y, box.Height);
            for (int by = firstRow; by < lastRow; by++)
            {
                for (int r = holes.RowFirst[by]; r < holes.RowFirst[by + 1]; r++)
                {
                    int x0 = Math.Max(box.X + holes.RunX0[r], left), x1 = Math.Min(box.X + holes.RunX1[r], right);
                    if (x1 > x0)
                    {
                        flags.Slice(((box.Y + by - top) * width) + x0 - left, x1 - x0).Fill(Other);
                    }
                }
            }

            ReadOnlySpan<int> runs = holes.PartRuns.AsSpan(holes.PartFirst[part], holes.PartFirst[part + 1] - holes.PartFirst[part]);
            foreach (int r in runs)
            {
                int at = ((box.Y + holes.RunY[r] - top) * width) + box.X + holes.RunX0[r] - left, n = holes.RunX1[r] - holes.RunX0[r];
                flags.Slice(at, n).Fill(Inside);
                times.Slice(at, n).Fill(float.PositiveInfinity);
            }

            // The march starts from the known pixels beside the hole, at distance 0.
            _count = 0;
            foreach (int r in runs)
            {
                int at = ((box.Y + holes.RunY[r] - top) * width) + box.X + holes.RunX0[r] - left, n = holes.RunX1[r] - holes.RunX0[r];
                for (int i = at; i < at + n; i++)
                {
                    int x = i % width;
                    Start(flags, x > 0 ? i - 1 : -1);
                    Start(flags, x < width - 1 ? i + 1 : -1);
                    Start(flags, i - width);
                    Start(flags, i + width < area ? i + width : -1);
                }
            }

            if (_count == 0)
            {
                _skipped[part] = true;
                return;
            }

            _skipped[part] = false;
            March(values, flags, times);

            foreach (int r in runs)
            {
                int at = ((box.Y + holes.RunY[r] - top) * width) + box.X + holes.RunX0[r] - left, n = holes.RunX1[r] - holes.RunX0[r];
                values.Slice(at * 4, n * 4).CopyTo(_fill.AsSpan(holes.RunStart[r] * 4, n * 4));
            }
        }

        public void Dispose()
        {
            Return(_values);
            Return(_flags);
            Return(_times);
            Return(_keys);
            Return(_items);
        }

        private static void Ensure<T>(ref T[] array, int length)
        {
            if (array.Length < length)
            {
                Return(array);
                array = ArrayPool<T>.Shared.Rent(length);
            }
        }

        private static void Return<T>(T[] array)
        {
            if (array.Length > 0)
            {
                ArrayPool<T>.Shared.Return(array);
            }
        }

        /// <summary>Puts a known pixel beside the hole on the starting edge, once.</summary>
        private void Start(Span<byte> flags, int i)
        {
            if (i >= 0 && flags[i] == Known)
            {
                flags[i] = Edge;
                Push(0, i);
            }
        }

        /// <summary>Visits the hole nearest the edge first; each pixel the march reaches is filled and given its distance.</summary>
        private void March(Span<float> values, Span<byte> flags, Span<float> times)
        {
            int width = _width, area = flags.Length;
            while (_count > 0)
            {
                (float time, int i) = Pop();
                byte state = flags[i];
                if (state == Known || (state == Band && time != times[i]))
                {
                    // Visited already, or a stale entry left when the pixel's distance fell.
                    continue;
                }

                flags[i] = Known;
                int x = i % width;
                Reach(values, flags, times, x > 0 ? i - 1 : -1);
                Reach(values, flags, times, x < width - 1 ? i + 1 : -1);
                Reach(values, flags, times, i - width);
                Reach(values, flags, times, i + width < area ? i + width : -1);
            }
        }

        private void Reach(Span<float> values, Span<byte> flags, Span<float> times, int j)
        {
            if (j < 0)
            {
                return;
            }

            byte state = flags[j];
            if (state == Inside)
            {
                flags[j] = Band;
                times[j] = Solve(flags, times, j);
                Inpaint(values, flags, times, j);
                Push(times[j], j);
            }
            else if (state == Band)
            {
                float time = Solve(flags, times, j);
                if (time < times[j])
                {
                    times[j] = time;
                    Push(time, j);
                }
            }
        }

        /// <summary>The first-order upwind solution of |∇T| = 1 at <paramref name="i"/> from its final neighbours.</summary>
        private float Solve(ReadOnlySpan<byte> flags, ReadOnlySpan<float> times, int i)
        {
            int width = _width, x = i % width;
            float a = float.PositiveInfinity, b = float.PositiveInfinity;
            if (x > 0 && flags[i - 1] <= Edge)
            {
                a = times[i - 1];
            }

            if (x < width - 1 && flags[i + 1] <= Edge)
            {
                a = Math.Min(a, times[i + 1]);
            }

            if (i >= width && flags[i - width] <= Edge)
            {
                b = times[i - width];
            }

            if (i + width < flags.Length && flags[i + width] <= Edge)
            {
                b = Math.Min(b, times[i + width]);
            }

            if (float.IsPositiveInfinity(a) || float.IsPositiveInfinity(b) || Math.Abs(a - b) >= 1)
            {
                return Math.Min(a, b) + 1;
            }

            float d = a - b;
            return (a + b + MathF.Sqrt(2 - (d * d))) * 0.5f;
        }

        /// <summary>
        /// How much of the paper's gradient term, ∇I(q) · (p − q), is added. Carried up to the radius away, a photo's pixel
        /// differences overshoot: on Kodak's 24 photos with line holes, the whole term gives 20.9 dB inside the hole, half of it
        /// 21.9 dB, a quarter 22.0 dB and none 21.9 dB (egami-compare's inpainting gates). Half keeps ramps and straight edges
        /// carrying on through a hole nearly as well as the whole term.
        /// </summary>
        private const float GradientShare = 0.5f;

        /// <summary>
        /// Fills <paramref name="i"/> from the known pixels within the radius: each known pixel q, carried to it by half of q's
        /// gradient, I(q) + ∇I(q) · (p − q) / 2, weighted by dir · dst · lev; the mean is kept within the range of the pixels read.
        /// </summary>
        private void Inpaint(Span<float> values, ReadOnlySpan<byte> flags, ReadOnlySpan<float> times, int i)
        {
            int width = _width, height = flags.Length / width, px = i % width, py = i / width;
            Span<Vector128<float>> pixels = MemoryMarshal.Cast<float, Vector128<float>>(values);
            float time = times[i];

            // The direction the march travels: ∇T by differences with the neighbours whose distance is known.
            float nx = Gradient(flags, times, i, px > 0 ? i - 1 : -1, px < width - 1 ? i + 1 : -1);
            float ny = Gradient(flags, times, i, py > 0 ? i - width : -1, py < height - 1 ? i + width : -1);
            float length = MathF.Sqrt((nx * nx) + (ny * ny));
            if (length > 0)
            {
                nx /= length;
                ny /= length;
            }

            Disc disc = _disc;
            Vector128<float> sum = Vector128<float>.Zero;
            Vector128<float> low = Vector128.Create(float.PositiveInfinity), high = Vector128.Create(float.NegativeInfinity);
            float total = 0;
            for (int k = 0; k < disc.Count; k++)
            {
                int dx = disc.X[k], dy = disc.Y[k], qx = px + dx, qy = py + dy;
                if ((uint)qx >= (uint)width || (uint)qy >= (uint)height)
                {
                    continue;
                }

                int q = i + (dy * width) + dx;
                if (flags[q] > Edge)
                {
                    continue;
                }

                Vector128<float> value = pixels[q];
                bool west = qx > 0 && flags[q - 1] <= Edge, east = qx < width - 1 && flags[q + 1] <= Edge;
                bool north = qy > 0 && flags[q - width] <= Edge, south = qy < height - 1 && flags[q + width] <= Edge;
                Vector128<float> gx = west && east ? (pixels[q + 1] - pixels[q - 1]) * 0.5f
                    : east ? pixels[q + 1] - value
                    : west ? value - pixels[q - 1]
                    : Vector128<float>.Zero;
                Vector128<float> gy = north && south ? (pixels[q + width] - pixels[q - width]) * 0.5f
                    : south ? pixels[q + width] - value
                    : north ? value - pixels[q - width]
                    : Vector128<float>.Zero;

                // p − q is (−dx, −dy): the direction term, the inverse square distance, and the level term.
                float direction = Math.Max(Math.Abs((dx * nx) + (dy * ny)) * disc.InverseLength[k], 1e-6f);
                float weight = direction * disc.InverseSquare[k] / (1 + Math.Abs(time - times[q]));
                sum += (value - (((gx * dx) + (gy * dy)) * GradientShare)) * weight;
                total += weight;
                low = Vector128.Min(low, value);
                high = Vector128.Max(high, value);
            }

            if (total > 0)
            {
                pixels[i] = Vector128.Min(Vector128.Max(sum / total, low), high);
            }
        }

        /// <summary>One component of ∇T: a central difference where both neighbours have a distance, else a one-sided one.</summary>
        private static float Gradient(ReadOnlySpan<byte> flags, ReadOnlySpan<float> times, int i, int before, int after)
        {
            bool b = before >= 0 && flags[before] <= Band, a = after >= 0 && flags[after] <= Band;
            return a && b ? (times[after] - times[before]) * 0.5f
                : a ? times[after] - times[i]
                : b ? times[i] - times[before]
                : 0;
        }

        private void Push(float key, int item)
        {
            if (_count == _keys.Length)
            {
                int size = Math.Max(256, _count * 2);
                float[] keys = ArrayPool<float>.Shared.Rent(size);
                int[] items = ArrayPool<int>.Shared.Rent(size);
                _keys.AsSpan(0, _count).CopyTo(keys);
                _items.AsSpan(0, _count).CopyTo(items);
                Return(_keys);
                Return(_items);
                _keys = keys;
                _items = items;
            }

            // Sift up; ties go to the lower index, so the order is fixed by the values alone.
            int at = _count++;
            while (at > 0)
            {
                int parent = (at - 1) >> 1;
                if (!Before(key, item, _keys[parent], _items[parent]))
                {
                    break;
                }

                _keys[at] = _keys[parent];
                _items[at] = _items[parent];
                at = parent;
            }

            _keys[at] = key;
            _items[at] = item;
        }

        private (float Key, int Item) Pop()
        {
            float key = _keys[0];
            int item = _items[0];
            int count = --_count;
            if (count > 0)
            {
                float lastKey = _keys[count];
                int lastItem = _items[count];
                int at = 0;
                while (true)
                {
                    int child = (2 * at) + 1;
                    if (child >= count)
                    {
                        break;
                    }

                    if (child + 1 < count && Before(_keys[child + 1], _items[child + 1], _keys[child], _items[child]))
                    {
                        child++;
                    }

                    if (!Before(_keys[child], _items[child], lastKey, lastItem))
                    {
                        break;
                    }

                    _keys[at] = _keys[child];
                    _items[at] = _items[child];
                    at = child;
                }

                _keys[at] = lastKey;
                _items[at] = lastItem;
            }

            return (key, item);
        }

        private static bool Before(float key, int item, float otherKey, int otherItem)
        {
            return key < otherKey || (key == otherKey && item < otherItem);
        }
    }
}
