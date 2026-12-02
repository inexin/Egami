using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

using Egami.Operations.Resampling;
using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// Criminisi, Pérez and Toyama's exemplar-based inpainting (IEEE Transactions on Image Processing 13(9), 2004), searched coarse
/// to fine. The picture is halved into a pyramid until its longer side is at most <see cref="CoarsestSide"/> pixels; a coarse
/// pixel is part of the hole when any of its four is. Each level fills its whole hole in the paper's order: the edge pixel of
/// highest priority, confidence times data term, takes the unknown pixels of its patch from the wholly known patch whose
/// pixels differ least from its known ones, and they take its confidence. On the smallest level the search covers every wholly
/// known patch (or those within the search radius); on each larger level it covers a small window around the match its pixel's
/// parent found one level up, twice as far away, so the search grows with the hole rather than the picture. Ties go to the
/// lower position, and a parallel search keeps each part's best, so the result is the same on any number of threads.
/// </summary>
internal sealed class PatchInpainter : IDisposable
{
    /// <summary>The longest side of the smallest level of the pyramid.</summary>
    internal const int CoarsestSide = 256;

    // A pixel's state: known from the start (a source pixel), in the hole and not yet filled, or filled.
    private const byte Known = 0;
    private const byte Unfilled = 1;
    private const byte Filled = 2;

    /// <summary>The window, in pixels each way, a guided search covers on a finer level before it widens.</summary>
    private const int GuidedWindow = 3;

    /// <summary>Below this much work (candidates times compared pixels) a search runs on one thread.</summary>
    private const long ParallelWork = 1 << 17;

    private readonly int _patch;
    private readonly int _half;
    private readonly int _searchRadius;
    private readonly int _threads;
    private readonly CancellationToken _cancellationToken;
    private readonly Front _front = new();

    private PatchInpainter(int patch, int searchRadius, int threads, CancellationToken cancellationToken)
    {
        _patch = patch;
        _half = patch / 2;
        _searchRadius = searchRadius;
        _threads = Math.Max(1, threads);
        _cancellationToken = cancellationToken;
    }

    /// <summary>
    /// Fills the hole of <paramref name="holes"/> into <paramref name="fill"/>, by hole pixel index. Returns
    /// <see langword="false"/>, having written nothing, when no patch of the picture is wholly known.
    /// </summary>
    internal static bool Run<TPixel>(OperationInput<TPixel> input, RowConverter<TPixel> converter, HoleMap holes, InpaintOptions options, float[] fill)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using PatchInpainter inpainter = new(options.PatchSize, options.SearchRadius, input.Context.MaxParallelism, input.CancellationToken);
        int width = input.Source.Width, height = input.Source.Height;
        if (width < options.PatchSize || height < options.PatchSize || (long)holes.HoleCount >= (long)width * height)
        {
            return false;
        }

        List<Level> levels = [];
        try
        {
            Level finest = Level.Load(input, converter, holes);
            levels.Add(finest);
            while (Math.Max(levels[^1].Width, levels[^1].Height) > CoarsestSide && Math.Min(levels[^1].Width, levels[^1].Height) >= 4 * options.PatchSize)
            {
                levels.Add(levels[^1].Halve());
            }

            for (int l = levels.Count - 1; l >= 0; l--)
            {
                levels[l].FindSources(inpainter._half);
                if (l == levels.Count - 1 && levels[l].SourceCount == 0)
                {
                    return false;
                }

                levels[l].Offsets = l > 0;
                inpainter.FillLevel(levels[l], l == levels.Count - 1 ? null : levels[l + 1], l);
                if (l + 1 < levels.Count)
                {
                    levels[l + 1].Dispose();
                    levels.RemoveAt(l + 1);
                }
            }

            // The finest level holds the result: copy out each hole pixel, run by run.
            Rect box = holes.Box;
            ReadOnlySpan<float> values = finest.Values.AsSpan(0, width * height * 4);
            for (int r = 0; r < holes.RunCount; r++)
            {
                int at = ((box.Y + holes.RunY[r]) * width) + box.X + holes.RunX0[r], n = holes.RunX1[r] - holes.RunX0[r];
                values.Slice(at * 4, n * 4).CopyTo(fill.AsSpan(holes.RunStart[r] * 4, n * 4));
            }

            return true;
        }
        finally
        {
            foreach (Level level in levels)
            {
                level.Dispose();
            }
        }
    }

    public void Dispose()
    {
        _front.Dispose();
    }

    /// <summary>Fills every hole pixel of <paramref name="level"/>, guided by <paramref name="coarser"/> when there is one.</summary>
    private void FillLevel(Level level, Level? coarser, int depth)
    {
        int width = level.Width, height = level.Height, half = _half;
        Span<byte> state = level.State.AsSpan(0, width * height);
        Front front = _front;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width) + x;
                if (state[i] == Unfilled && OnFront(state, width, height, x, y))
                {
                    front.Push(Priority(level, x, y), i);
                }
            }
        }

        int[] relative = ArrayPool<int>.Shared.Rent(_patch * _patch);
        Vector128<float>[] target = ArrayPool<Vector128<float>>.Shared.Rent(_patch * _patch);
        try
        {
            while (front.Count > 0)
            {
                (float priority, int p) = front.Pop();
                if (state[p] != Unfilled || level.Confidence[p] != priority)
                {
                    continue;
                }

                _cancellationToken.ThrowIfCancellationRequested();
                int px = p % width, py = p / width;

                // The known and filled pixels of the target patch, as offsets from its center and their values.
                ReadOnlySpan<Vector128<float>> pixels = MemoryMarshal.Cast<float, Vector128<float>>(level.Values.AsSpan(0, width * height * 4));
                int count = 0;
                for (int dy = -half; dy <= half; dy++)
                {
                    int ty = py + dy;
                    if ((uint)ty >= (uint)height)
                    {
                        continue;
                    }

                    for (int dx = -half; dx <= half; dx++)
                    {
                        int tx = px + dx;
                        if ((uint)tx < (uint)width && state[(ty * width) + tx] != Unfilled)
                        {
                            relative[count] = (dy * width) + dx;
                            target[count++] = pixels[(ty * width) + tx];
                        }
                    }
                }

                int source = Search(level, coarser, px, py, depth, relative.AsSpan(0, count), target.AsSpan(0, count));
                Copy(level, p, source);

                // Every unfilled pixel whose patch overlaps the one just filled may have a new priority, or be newly on the edge.
                int reach = (2 * half) + 1;
                for (int y = Math.Max(py - reach, 0); y <= Math.Min(py + reach, height - 1); y++)
                {
                    for (int x = Math.Max(px - reach, 0); x <= Math.Min(px + reach, width - 1); x++)
                    {
                        int i = (y * width) + x;
                        if (state[i] == Unfilled && OnFront(state, width, height, x, y))
                        {
                            front.Push(Priority(level, x, y), i);
                        }
                    }
                }
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(relative);
            ArrayPool<Vector128<float>>.Shared.Return(target);
        }
    }

    private static bool OnFront(ReadOnlySpan<byte> state, int width, int height, int x, int y)
    {
        int i = (y * width) + x;
        return (x > 0 && state[i - 1] != Unfilled) || (x < width - 1 && state[i + 1] != Unfilled)
            || (y > 0 && state[i - width] != Unfilled) || (y < height - 1 && state[i + width] != Unfilled);
    }

    /// <summary>
    /// The paper's priority, C(p) · D(p): the mean confidence over the patch, times how strongly the strongest isophote among
    /// its known pixels runs along the edge's normal, plus a little so flat areas still fill edge-inward. Stores it too.
    /// </summary>
    private float Priority(Level level, int px, int py)
    {
        int width = level.Width, height = level.Height, half = _half;
        ReadOnlySpan<byte> state = level.State.AsSpan(0, width * height);
        ReadOnlySpan<float> confidence = level.Confidence.AsSpan(0, width * height);
        ReadOnlySpan<float> values = level.Values.AsSpan(0, width * height * 4);
        float sum = 0, best = -1, ix = 0, iy = 0;
        for (int y = Math.Max(py - half, 0); y <= Math.Min(py + half, height - 1); y++)
        {
            for (int x = Math.Max(px - half, 0); x <= Math.Min(px + half, width - 1); x++)
            {
                int i = (y * width) + x;
                if (state[i] == Unfilled)
                {
                    continue;
                }

                sum += confidence[i];
                if (x > 0 && x < width - 1 && y > 0 && y < height - 1
                    && state[i - 1] != Unfilled && state[i + 1] != Unfilled && state[i - width] != Unfilled && state[i + width] != Unfilled)
                {
                    float gx = (Luminance(values, i + 1) - Luminance(values, i - 1)) * 0.5f;
                    float gy = (Luminance(values, i + width) - Luminance(values, i - width)) * 0.5f;
                    float magnitude = (gx * gx) + (gy * gy);
                    if (magnitude > best)
                    {
                        best = magnitude;
                        ix = -gy;
                        iy = gx;
                    }
                }
            }
        }

        // The edge's normal: the gradient of the known region's indicator (Sobel), pixels past the border counting as known.
        float nx = 0, ny = 0;
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int x = px + dx, y = py + dy;
                bool known = (uint)x >= (uint)width || (uint)y >= (uint)height || state[(y * width) + x] != Unfilled;
                if (known)
                {
                    float weight = dx == 0 || dy == 0 ? 2 : 1;
                    nx += dx * weight;
                    ny += dy * weight;
                }
            }
        }

        float length = MathF.Sqrt((nx * nx) + (ny * ny));
        float data = length > 0 ? Math.Abs((ix * nx) + (iy * ny)) / length : 0;
        float priority = sum / (_patch * _patch) * (data + 1e-3f);
        level.Confidence[(py * width) + px] = priority;
        return priority;
    }

    private static float Luminance(ReadOnlySpan<float> values, int i)
    {
        return (values[i * 4] + values[(i * 4) + 1] + values[(i * 4) + 2]) * (1f / 3);
    }

    /// <summary>Copies the source patch's pixels into the target patch's unfilled ones, which take the target's confidence.</summary>
    private void Copy(Level level, int p, int q)
    {
        int width = level.Width, height = level.Height, half = _half, px = p % width, py = p / width;
        Span<byte> state = level.State.AsSpan(0, width * height);
        Span<Vector128<float>> pixels = MemoryMarshal.Cast<float, Vector128<float>>(level.Values.AsSpan(0, width * height * 4));
        Span<float> confidence = level.Confidence.AsSpan(0, width * height);
        float c = 0;
        for (int y = Math.Max(py - half, 0); y <= Math.Min(py + half, height - 1); y++)
        {
            for (int x = Math.Max(px - half, 0); x <= Math.Min(px + half, width - 1); x++)
            {
                int i = (y * width) + x;
                if (state[i] != Unfilled)
                {
                    c += confidence[i];
                }
            }
        }

        c /= _patch * _patch;
        int shift = q - p, sx = (q % width) - px, sy = (q / width) - py;
        for (int y = Math.Max(py - half, 0); y <= Math.Min(py + half, height - 1); y++)
        {
            for (int x = Math.Max(px - half, 0); x <= Math.Min(px + half, width - 1); x++)
            {
                int i = (y * width) + x;
                if (state[i] == Unfilled)
                {
                    pixels[i] = pixels[i + shift];
                    confidence[i] = c;
                    state[i] = Filled;
                    if (level.Offsets)
                    {
                        level.OffsetX[i] = (short)sx;
                        level.OffsetY[i] = (short)sy;
                    }
                }
            }
        }
    }

    /// <summary>Finds the center of the wholly known patch nearest the target: guided by the coarser level, or searched whole.</summary>
    private int Search(Level level, Level? coarser, int px, int py, int depth, ReadOnlySpan<int> relative, ReadOnlySpan<Vector128<float>> target)
    {
        int width = level.Width, height = level.Height;
        int cx = px, cy = py, window;
        if (coarser is not null)
        {
            int parent = ((py >> 1) * coarser.Width) + (px >> 1);
            cx = px + (2 * coarser.OffsetX[parent]);
            cy = py + (2 * coarser.OffsetY[parent]);
            window = GuidedWindow;
        }
        else
        {
            if (_searchRadius == 0)
            {
                return SearchAll(level, relative, target);
            }

            window = Math.Max(1, (_searchRadius + (1 << depth) - 1) >> depth);
        }

        // Widen the window until it holds a wholly known patch; once it covers the picture, search the whole of it.
        while (window < Math.Max(width, height))
        {
            int found = SearchWindow(level, cx, cy, window, relative, target);
            if (found >= 0)
            {
                return found;
            }

            window *= 2;
        }

        return SearchAll(level, relative, target);
    }

    private int SearchWindow(Level level, int cx, int cy, int window, ReadOnlySpan<int> relative, ReadOnlySpan<Vector128<float>> target)
    {
        int width = level.Width, height = level.Height, half = _half;
        ReadOnlySpan<byte> valid = level.Valid.AsSpan(0, width * height);
        ReadOnlySpan<Vector128<float>> pixels = MemoryMarshal.Cast<float, Vector128<float>>(level.Values.AsSpan(0, width * height * 4));
        float best = float.PositiveInfinity;
        int found = -1;
        for (int y = Math.Max(cy - window, half); y <= Math.Min(cy + window, height - 1 - half); y++)
        {
            for (int x = Math.Max(cx - window, half); x <= Math.Min(cx + window, width - 1 - half); x++)
            {
                int q = (y * width) + x;
                if (valid[q] == 0)
                {
                    continue;
                }

                float ssd = Ssd(pixels, q, relative, target, best);
                if (ssd < best || found < 0)
                {
                    best = ssd;
                    found = q;
                }
            }
        }

        return found;
    }

    /// <summary>Searches every wholly known patch, in parallel parts when that is worth it; the lowest difference, then position, wins.</summary>
    private int SearchAll(Level level, ReadOnlySpan<int> relative, ReadOnlySpan<Vector128<float>> target)
    {
        level.ListSources();
        int count = level.SourceCount;
        int parts = (long)count * relative.Length < ParallelWork ? 1 : Math.Min(_threads, count);
        if (parts <= 1)
        {
            return SearchSources(level, 0, count, relative, target).Index;
        }

        int[] rel = relative.ToArray();
        Vector128<float>[] values = target.ToArray();
        (float Ssd, int Index)[] results = new (float, int)[parts];
        ParallelOptions options = new() { MaxDegreeOfParallelism = parts, CancellationToken = _cancellationToken };
        Parallel.For(0, parts, options, part =>
        {
            int start = (int)((long)count * part / parts), end = (int)((long)count * (part + 1) / parts);
            results[part] = SearchSources(level, start, end, rel, values);
        });
        (float Ssd, int Index) best = results[0];
        for (int part = 1; part < parts; part++)
        {
            if (results[part].Index >= 0 && (best.Index < 0 || results[part].Ssd < best.Ssd || (results[part].Ssd == best.Ssd && results[part].Index < best.Index)))
            {
                best = results[part];
            }
        }

        return best.Index;
    }

    private static (float Ssd, int Index) SearchSources(Level level, int start, int end, ReadOnlySpan<int> relative, ReadOnlySpan<Vector128<float>> target)
    {
        ReadOnlySpan<int> sources = level.Sources.AsSpan(start, end - start);
        ReadOnlySpan<Vector128<float>> pixels = MemoryMarshal.Cast<float, Vector128<float>>(level.Values.AsSpan(0, level.Width * level.Height * 4));
        float best = float.PositiveInfinity;
        int found = -1;
        foreach (int q in sources)
        {
            float ssd = Ssd(pixels, q, relative, target, best);
            if (ssd < best || found < 0)
            {
                best = ssd;
                found = q;
            }
        }

        return (best, found);
    }

    /// <summary>The sum of squared differences of the target's known pixels and the patch at <paramref name="q"/>; stops early past <paramref name="bound"/>.</summary>
    private static float Ssd(ReadOnlySpan<Vector128<float>> pixels, int q, ReadOnlySpan<int> relative, ReadOnlySpan<Vector128<float>> target, float bound)
    {
        ref Vector128<float> origin = ref Unsafe.Add(ref MemoryMarshal.GetReference(pixels), q);
        ref int offsets = ref MemoryMarshal.GetReference(relative);
        ref Vector128<float> values = ref MemoryMarshal.GetReference(target);
        Vector128<float> sum = Vector128<float>.Zero;
        int i = 0, n = relative.Length;
        while (i < n)
        {
            int stop = Math.Min(i + 8, n);
            for (; i < stop; i++)
            {
                Vector128<float> d = Unsafe.Add(ref origin, Unsafe.Add(ref offsets, i)) - Unsafe.Add(ref values, i);
                sum += d * d;
            }

            if (Vector128.Sum(sum) > bound)
            {
                return float.PositiveInfinity;
            }
        }

        return Vector128.Sum(sum);
    }

    /// <summary>One level of the pyramid: premultiplied values, states, confidences, and the offsets its fill copied from.</summary>
    private sealed class Level : IDisposable
    {
        /// <summary>The longest array taken from the shared pool, a power of two so that no array rented is longer.</summary>
        private const int PooledLength = 1 << 24;

        private Level(int width, int height)
        {
            Width = width;
            Height = height;
            int area = width * height;
            Values = Rent<float>(area * 4);
            State = Rent<byte>(area);
            Confidence = Rent<float>(area);
        }

        internal int Width { get; }

        internal int Height { get; }

        internal float[] Values { get; }

        internal byte[] State { get; }

        /// <summary>Gets each pixel's confidence; an unfilled pixel holds its latest priority instead.</summary>
        internal float[] Confidence { get; }

        /// <summary>Gets each position's flag: 1 where the patch centered there lies wholly inside the picture and wholly known.</summary>
        internal byte[] Valid { get; private set; } = [];

        /// <summary>Gets the centers of the wholly known patches, in raster order.</summary>
        internal int[] Sources { get; private set; } = [];

        internal int SourceCount { get; private set; }

        /// <summary>Gets or sets a value indicating whether the fill records where each pixel came from, for the next finer level.</summary>
        internal bool Offsets
        {
            get => OffsetX.Length > 0;
            set
            {
                if (value && OffsetX.Length == 0)
                {
                    OffsetX = Rent<short>(Width * Height);
                    OffsetY = Rent<short>(Width * Height);
                }
            }
        }

        internal short[] OffsetX { get; private set; } = [];

        internal short[] OffsetY { get; private set; } = [];

        /// <summary>Loads the picture as premultiplied values and marks the hole.</summary>
        internal static Level Load<TPixel>(OperationInput<TPixel> input, RowConverter<TPixel> converter, HoleMap holes)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            int width = input.Source.Width, height = input.Source.Height;
            Level level = new(width, height);
            float[] values = level.Values;
            RowRunner.Run(height, (long)width * 16, input.Context.MaxParallelism, (start, end) =>
            {
                for (int y = start; y < end; y++)
                {
                    converter.Load(input.Source.Row(y), values.AsSpan(y * width * 4, width * 4));
                }
            }, input.CancellationToken);
            Span<byte> state = level.State.AsSpan(0, width * height);
            state.Clear();
            Rect box = holes.Box;
            for (int r = 0; r < holes.RunCount; r++)
            {
                state.Slice(((box.Y + holes.RunY[r]) * width) + box.X + holes.RunX0[r], holes.RunX1[r] - holes.RunX0[r]).Fill(Unfilled);
            }

            level.SetConfidence();
            return level;
        }

        /// <summary>The next level up: half the size, each pixel the mean of its known children, and in the hole if any child is.</summary>
        internal Level Halve()
        {
            int width = (Width + 1) / 2, height = (Height + 1) / 2;
            Level coarse = new(width, height);
            Span<Vector128<float>> to = MemoryMarshal.Cast<float, Vector128<float>>(coarse.Values.AsSpan(0, width * height * 4));
            ReadOnlySpan<Vector128<float>> from = MemoryMarshal.Cast<float, Vector128<float>>(Values.AsSpan(0, Width * Height * 4));
            ReadOnlySpan<byte> fine = State.AsSpan(0, Width * Height);
            Span<byte> state = coarse.State.AsSpan(0, width * height);
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    Vector128<float> sum = Vector128<float>.Zero;
                    int n = 0;
                    bool hole = false;
                    for (int dy = 0; dy < 2; dy++)
                    {
                        int fy = (2 * y) + dy;
                        for (int dx = 0; dx < 2; dx++)
                        {
                            int fx = (2 * x) + dx;
                            if (fx < Width && fy < Height)
                            {
                                int i = (fy * Width) + fx;
                                hole |= fine[i] != Known;
                                sum += from[i];
                                n++;
                            }
                        }
                    }

                    int c = (y * width) + x;
                    state[c] = hole ? Unfilled : Known;
                    to[c] = hole ? Vector128<float>.Zero : sum / n;
                }
            }

            coarse.SetConfidence();
            return coarse;
        }

        /// <summary>
        /// Finds the wholly known patches: per row, the hole pixels within the half-width, kept for the patch's rows only; then per
        /// column, the sum of those over the rows.
        /// </summary>
        internal void FindSources(int half)
        {
            int width = Width, height = Height, area = width * height, size = (2 * half) + 1;
            Valid = Rent<byte>(area);
            Span<byte> valid = Valid.AsSpan(0, area);
            valid.Clear();
            if (width < size || height < size)
            {
                return;
            }

            ReadOnlySpan<byte> state = State.AsSpan(0, area);
            int[] across = ArrayPool<int>.Shared.Rent(size * width);
            int[] column = ArrayPool<int>.Shared.Rent(width);
            try
            {
                Span<int> sums = column.AsSpan(0, width);
                sums.Clear();
                int sources = 0;
                for (int y = 0; y < height; y++)
                {
                    // Row y's counts replace row y − size's in the ring.
                    Span<int> counts = across.AsSpan((y % size) * width, width);
                    ReadOnlySpan<byte> row = state.Slice(y * width, width);
                    int count = 0;
                    for (int x = 0; x < size; x++)
                    {
                        count += row[x] != Known ? 1 : 0;
                    }

                    for (int x = half; x < width - half; x++)
                    {
                        sums[x] += count - (y >= size ? counts[x] : 0);
                        counts[x] = count;
                        if (x + half + 1 < width)
                        {
                            count += (row[x + half + 1] != Known ? 1 : 0) - (row[x - half] != Known ? 1 : 0);
                        }
                    }

                    if (y >= size - 1)
                    {
                        int center = y - half;
                        for (int x = half; x < width - half; x++)
                        {
                            if (sums[x] == 0)
                            {
                                valid[(center * width) + x] = 1;
                                sources++;
                            }
                        }
                    }
                }

                SourceCount = sources;
            }
            finally
            {
                ArrayPool<int>.Shared.Return(across);
                ArrayPool<int>.Shared.Return(column);
            }
        }

        /// <summary>Lists the centers of the wholly known patches, in raster order, the first time a whole search needs them.</summary>
        internal void ListSources()
        {
            if (Sources.Length > 0 || SourceCount == 0)
            {
                return;
            }

            int[] sources = Rent<int>(SourceCount);
            ReadOnlySpan<byte> valid = Valid.AsSpan(0, Width * Height);
            int k = 0;
            for (int i = valid.IndexOf((byte)1); i >= 0 && k < SourceCount; i++)
            {
                if (valid[i] != 0)
                {
                    sources[k++] = i;
                }
            }

            Sources = sources;
        }

        public void Dispose()
        {
            Return(Values);
            Return(State);
            Return(Confidence);
            Return(Valid);
            Return(Sources);
            Return(OffsetX);
            Return(OffsetY);
        }

        /// <summary>
        /// Rents a picture-sized array from the shared pool, or allocates one of the exact size past
        /// <see cref="PooledLength"/>: the pool would round it up to a power of two and seldom keeps it.
        /// </summary>
        private static T[] Rent<T>(int length)
        {
            return length > PooledLength ? GC.AllocateUninitializedArray<T>(length) : ArrayPool<T>.Shared.Rent(length);
        }

        private static void Return<T>(T[] array)
        {
            if (array.Length is > 0 and <= PooledLength)
            {
                ArrayPool<T>.Shared.Return(array);
            }
        }

        private void SetConfidence()
        {
            ReadOnlySpan<byte> state = State.AsSpan(0, Width * Height);
            Span<float> confidence = Confidence.AsSpan(0, Width * Height);
            for (int i = 0; i < state.Length; i++)
            {
                confidence[i] = state[i] == Known ? 1 : 0;
            }
        }
    }

    /// <summary>The fill front: a max-heap of priorities, the lower position first on a tie; stale entries are skipped on the way out.</summary>
    private sealed class Front : IDisposable
    {
        private float[] _keys = [];
        private int[] _items = [];

        internal int Count { get; private set; }

        internal void Push(float key, int item)
        {
            if (Count == _keys.Length)
            {
                int size = Math.Max(256, Count * 2);
                float[] keys = ArrayPool<float>.Shared.Rent(size);
                int[] items = ArrayPool<int>.Shared.Rent(size);
                _keys.AsSpan(0, Count).CopyTo(keys);
                _items.AsSpan(0, Count).CopyTo(items);
                Dispose();
                _keys = keys;
                _items = items;
            }

            int at = Count++;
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

        internal (float Key, int Item) Pop()
        {
            float key = _keys[0];
            int item = _items[0];
            int count = --Count;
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

        public void Dispose()
        {
            if (_keys.Length > 0)
            {
                ArrayPool<float>.Shared.Return(_keys);
                ArrayPool<int>.Shared.Return(_items);
                _keys = [];
                _items = [];
            }
        }

        private static bool Before(float key, int item, float otherKey, int otherItem)
        {
            return key > otherKey || (key == otherKey && item < otherItem);
        }
    }
}
