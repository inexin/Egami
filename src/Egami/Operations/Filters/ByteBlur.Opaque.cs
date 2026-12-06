using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// The byte path's sweeps for opaque four-byte pixels in encoded light, with AVX2: the case of most photos. Each vector of eight
/// lanes runs through every pass eight positions at a time (<see cref="BlockBoxes"/>), its window sums in registers, so a
/// position costs a few loads and stores of one vector a pass instead of a trip through every pass's ring per band.
/// </summary>
internal static partial class ByteBlur
{
    /// <summary>The rows in a band of the opaque horizontal sweep: one per vector lane.</summary>
    internal const int OpaqueBand = 8;

    /// <summary>The pixels in a group of columns of the opaque vertical sweep: one cache line of bytes, eight vectors of two pixels.</summary>
    internal const int OpaqueGroup = 64;

    /// <summary>Gets whether the opaque sweeps run: AVX2, four-byte pixels and a destination whose rows are stored together.</summary>
    private static bool OpaqueSweeps<TPixel>(PixelPlane<TPixel> source, PixelPlane<TPixel> destination, int channels)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        return Fast && Fma.IsSupported && channels == 4 && !new Rows<TPixel>(destination).Band(0, destination.Height).IsEmpty;
    }

    /// <summary>Runs both opaque sweeps of <see cref="Run{TPixel}"/>.</summary>
    private static void RunOpaque<TPixel>(PixelPlane<TPixel> source, PixelPlane<TPixel> destination, BoxCascade x, BoxCascade y, int alpha, int maxParallelism, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int width = source.Width, height = source.Height, rowBytes = width * 4;
        int bands = (height + OpaqueBand - 1) / OpaqueBand;
        Chunks.Run(bands, (long)rowBytes * height, maxParallelism, (start, end) =>
        {
            using BlockBoxes boxes = new(x, 4);
            byte[] rows = ArrayPool<byte>.Shared.Rent(OpaqueBand * rowBytes * 2);
            try
            {
                for (int b = start; b < end; b++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AcrossOpaque(boxes, source, destination, b * OpaqueBand, rows);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rows);
            }
        }, cancellationToken);

        uint opaque = alpha < 0 ? 0 : 0xFFu << (alpha * 8);
        int groups = (width + OpaqueGroup - 1) / OpaqueGroup;
        Chunks.Run(groups, (long)rowBytes * height, maxParallelism, (start, end) =>
        {
            Span<byte> image = new Rows<TPixel>(destination).Band(0, height);
            using BlockBoxes boxes = new(y, OpaqueGroup / 2);
            for (int g = start; g < end; g++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DownOpaque(boxes, image, width, height, g * OpaqueGroup, opaque);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// The opaque horizontal sweep over the band of rows from <paramref name="y0"/>: each channel of the band's eight rows is one
    /// vector a column. Columns load and store eight at a time, transposed.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AcrossOpaque<TPixel>(BlockBoxes boxes, PixelPlane<TPixel> source, PixelPlane<TPixel> destination, int y0, byte[] scratch)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int width = source.Width, rowBytes = width * 4, size = OpaqueBand * rowBytes, reach = boxes.Lag;
        int rows = Math.Min(OpaqueBand, source.Height - y0);
        Rows<TPixel> sourceRows = new(source), destinationRows = new(destination);
        ReadOnlySpan<byte> input = rows == OpaqueBand ? sourceRows.Band(y0, OpaqueBand) : default;
        if (input.IsEmpty)
        {
            Span<byte> copy = scratch.AsSpan(0, size);
            for (int j = 0; j < OpaqueBand; j++)
            {
                sourceRows[y0 + Math.Min(j, rows - 1)].CopyTo(copy[(j * rowBytes)..]);
            }

            input = copy;
        }

        Span<byte> output = rows == OpaqueBand ? destinationRows.Band(y0, OpaqueBand) : default;
        bool direct = !output.IsEmpty;
        output = direct ? output : scratch.AsSpan(size, size);
        if (input.Length < size || output.Length < size)
        {
            throw new ArgumentException("The band is too short.", nameof(scratch));
        }

        // values[k × 8 + i]: channel k of column i of the block, on the way in and out.
        Span<Vector256<float>> values = boxes.Scratch[..(4 * 8)];
        ref byte from = ref MemoryMarshal.GetReference(input);
        ref byte to = ref MemoryMarshal.GetReference(output);
        Vector256<float> scale = Vector256.Create(boxes.Scale);

        // Inputs start before column 0, at the edge value, so that each run's eight outputs are a whole block of columns.
        int start = -((8 - (reach % 8)) % 8);
        for (int s0 = start; s0 - reach < width; s0 += 8)
        {
            if (s0 >= 0 && s0 + 8 <= width)
            {
                LoadOpaque(ref Unsafe.Add(ref from, s0 * 4), rowBytes, values);
            }
            else
            {
                LoadOpaqueEdge(ref from, rowBytes, s0, width, values);
            }

            if (s0 == start)
            {
                for (int k = 0; k < 4; k++)
                {
                    boxes.Start(k, values[k * 8]);
                }
            }

            boxes.Run(0, s0 - start, values[..16]);
            boxes.Run(2, s0 - start, values[16..]);
            if (s0 >= reach)
            {
                StoreOpaque(ref to, rowBytes, s0 - reach, Math.Min(8, width - (s0 - reach)), values, scale);
            }
        }

        if (!direct)
        {
            for (int j = 0; j < rows; j++)
            {
                output.Slice(j * rowBytes, rowBytes).CopyTo(destinationRows[y0 + j]);
            }
        }
    }

    /// <summary>Loads eight columns of the band's eight rows as four channel vectors each, column-major within a channel.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadOpaque(ref byte rows, int rowBytes, Span<Vector256<float>> values)
    {
        if (values.Length < 32)
        {
            throw new ArgumentException("Too few values.", nameof(values));
        }

        Vector256<float> m0 = Vector256.LoadUnsafe(ref rows).AsSingle();
        Vector256<float> m1 = Vector256.LoadUnsafe(ref rows, (nuint)rowBytes).AsSingle();
        Vector256<float> m2 = Vector256.LoadUnsafe(ref rows, (nuint)(2 * rowBytes)).AsSingle();
        Vector256<float> m3 = Vector256.LoadUnsafe(ref rows, (nuint)(3 * rowBytes)).AsSingle();
        Vector256<float> m4 = Vector256.LoadUnsafe(ref rows, (nuint)(4 * rowBytes)).AsSingle();
        Vector256<float> m5 = Vector256.LoadUnsafe(ref rows, (nuint)(5 * rowBytes)).AsSingle();
        Vector256<float> m6 = Vector256.LoadUnsafe(ref rows, (nuint)(6 * rowBytes)).AsSingle();
        Vector256<float> m7 = Vector256.LoadUnsafe(ref rows, (nuint)(7 * rowBytes)).AsSingle();
        Transpose(ref m0, ref m1, ref m2, ref m3, ref m4, ref m5, ref m6, ref m7);
        ref Vector256<float> at = ref MemoryMarshal.GetReference(values);
        SplitOpaque(m0, ref at);
        SplitOpaque(m1, ref Unsafe.Add(ref at, 1));
        SplitOpaque(m2, ref Unsafe.Add(ref at, 2));
        SplitOpaque(m3, ref Unsafe.Add(ref at, 3));
        SplitOpaque(m4, ref Unsafe.Add(ref at, 4));
        SplitOpaque(m5, ref Unsafe.Add(ref at, 5));
        SplitOpaque(m6, ref Unsafe.Add(ref at, 6));
        SplitOpaque(m7, ref Unsafe.Add(ref at, 7));
    }

    /// <summary><see cref="LoadOpaque"/> for the block from column <paramref name="s0"/> that runs past either end of the row: past it, the end column repeats.</summary>
    private static void LoadOpaqueEdge(ref byte rows, int rowBytes, int s0, int width, Span<Vector256<float>> values)
    {
        Span<uint> lanes = stackalloc uint[8];
        for (int i = 0; i < 8; i++)
        {
            int x = Math.Clamp(s0 + i, 0, width - 1);
            for (int j = 0; j < 8; j++)
            {
                lanes[j] = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref rows, (j * rowBytes) + (x * 4)));
            }

            SplitOpaque(Vector256.Create<uint>(lanes).AsSingle(), ref values[i]);
        }
    }

    /// <summary>Splits eight 32-bit pixels into four channel vectors, eight vectors apart from <paramref name="to"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SplitOpaque(Vector256<float> pixels, ref Vector256<float> to)
    {
        Vector256<int> pixel = pixels.AsInt32(), low = Vector256.Create(0xFF);
        to = Vector256.ConvertToSingle(pixel & low);
        Unsafe.Add(ref to, 8) = Vector256.ConvertToSingle((pixel >>> 8) & low);
        Unsafe.Add(ref to, 16) = Vector256.ConvertToSingle((pixel >>> 16) & low);
        Unsafe.Add(ref to, 24) = Vector256.ConvertToSingle(pixel >>> 24);
    }

    /// <summary>Stores <paramref name="count"/> output columns from <paramref name="x0"/> into the band's rows as bytes, scaled by <paramref name="scale"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreOpaque(ref byte rows, int rowBytes, int x0, int count, Span<Vector256<float>> values, Vector256<float> scale)
    {
        if (values.Length < 32)
        {
            throw new ArgumentException("Too few values.", nameof(values));
        }

        ref Vector256<float> at = ref MemoryMarshal.GetReference(values);
        Vector256<float> m0 = PackOpaque(ref at, scale);
        Vector256<float> m1 = PackOpaque(ref Unsafe.Add(ref at, 1), scale);
        Vector256<float> m2 = PackOpaque(ref Unsafe.Add(ref at, 2), scale);
        Vector256<float> m3 = PackOpaque(ref Unsafe.Add(ref at, 3), scale);
        Vector256<float> m4 = PackOpaque(ref Unsafe.Add(ref at, 4), scale);
        Vector256<float> m5 = PackOpaque(ref Unsafe.Add(ref at, 5), scale);
        Vector256<float> m6 = PackOpaque(ref Unsafe.Add(ref at, 6), scale);
        Vector256<float> m7 = PackOpaque(ref Unsafe.Add(ref at, 7), scale);
        Transpose(ref m0, ref m1, ref m2, ref m3, ref m4, ref m5, ref m6, ref m7);
        ref byte to = ref Unsafe.Add(ref rows, x0 * 4);
        if (count == 8)
        {
            m0.AsByte().StoreUnsafe(ref to);
            m1.AsByte().StoreUnsafe(ref to, (nuint)rowBytes);
            m2.AsByte().StoreUnsafe(ref to, (nuint)(2 * rowBytes));
            m3.AsByte().StoreUnsafe(ref to, (nuint)(3 * rowBytes));
            m4.AsByte().StoreUnsafe(ref to, (nuint)(4 * rowBytes));
            m5.AsByte().StoreUnsafe(ref to, (nuint)(5 * rowBytes));
            m6.AsByte().StoreUnsafe(ref to, (nuint)(6 * rowBytes));
            m7.AsByte().StoreUnsafe(ref to, (nuint)(7 * rowBytes));
            return;
        }

        Span<Vector256<float>> rowsOut = [m0, m1, m2, m3, m4, m5, m6, m7];
        for (int j = 0; j < 8; j++)
        {
            for (int i = 0; i < count; i++)
            {
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref to, (j * rowBytes) + (i * 4)), rowsOut[j].AsUInt32().GetElement(i));
            }
        }
    }

    /// <summary>Scales and rounds the four channel vectors of a column, eight vectors apart, to bytes packed into one 32-bit pixel per lane.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> PackOpaque(ref Vector256<float> from, Vector256<float> scale)
    {
        Vector256<float> half = Vector256.Create(0.5f);
        Vector256<int> c0 = Vector256.ConvertToInt32Native(Vector256.FusedMultiplyAdd(from, scale, half));
        Vector256<int> c1 = Vector256.ConvertToInt32Native(Vector256.FusedMultiplyAdd(Unsafe.Add(ref from, 8), scale, half));
        Vector256<int> c2 = Vector256.ConvertToInt32Native(Vector256.FusedMultiplyAdd(Unsafe.Add(ref from, 16), scale, half));
        Vector256<int> c3 = Vector256.ConvertToInt32Native(Vector256.FusedMultiplyAdd(Unsafe.Add(ref from, 24), scale, half));
        Vector256<byte> bytes = Avx2.PackUnsignedSaturate(Avx2.PackSignedSaturate(c0, c1), Avx2.PackSignedSaturate(c2, c3));
        return Avx2.Shuffle(bytes, Vector256.Create((byte)0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15, 0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15)).AsSingle();
    }

    /// <summary>
    /// The opaque vertical sweep over the group of columns from <paramref name="x0"/>, in place on <paramref name="image"/>, whose
    /// rows are stored together: each channel of eight pixels is one vector a row, eight rows at a time. Rows load and store whole,
    /// with no transposing; alpha bytes (<paramref name="opaque"/>) are set to 255.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void DownOpaque(BlockBoxes boxes, Span<byte> image, int width, int height, int x0, uint opaque)
    {
        int lag = boxes.Lag, count = Math.Min(OpaqueGroup, width - x0);
        nint rowBytes = width * 4;
        if (image.Length < rowBytes * height)
        {
            throw new ArgumentException("The image is too short.", nameof(image));
        }

        ref byte first = ref Unsafe.Add(ref MemoryMarshal.GetReference(image), x0 * 4);
        Span<Vector256<float>> values = boxes.Scratch[..32];
        Span<uint> edge = stackalloc uint[8];
        Vector256<float> scale = Vector256.Create(boxes.Scale);
        Vector256<float> alphaBits = Vector256.Create(opaque).AsSingle();
        for (int s0 = 0; s0 < height + lag; s0 += 8)
        {
            for (int part = 0; part * 8 < count; part++)
            {
                int pixels = Math.Min(8, count - (part * 8));
                ref byte column = ref Unsafe.Add(ref first, part * 32);
                for (int i = 0; i < 8; i++)
                {
                    ref byte row = ref Unsafe.Add(ref column, Math.Min(s0 + i, height - 1) * rowBytes);
                    Vector256<float> pixel;
                    if (pixels == 8)
                    {
                        pixel = Vector256.LoadUnsafe(ref row).AsSingle();
                    }
                    else
                    {
                        edge.Clear();
                        MemoryMarshal.CreateReadOnlySpan(ref row, pixels * 4).CopyTo(MemoryMarshal.AsBytes(edge));
                        pixel = Vector256.Create<uint>(edge).AsSingle();
                    }

                    SplitOpaque(pixel, ref values[i]);
                }

                if (s0 == 0)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        boxes.Start((part * 4) + k, values[k * 8]);
                    }
                }

                boxes.Run(part * 4, s0, values[..16]);
                boxes.Run((part * 4) + 2, s0, values[16..]);
                for (int i = 0; i < 8; i++)
                {
                    int o = s0 + i - lag;
                    if ((uint)o >= (uint)height)
                    {
                        continue;
                    }

                    Vector256<float> pixel = PackOpaque(ref values[i], scale) | alphaBits;
                    ref byte row = ref Unsafe.Add(ref column, o * rowBytes);
                    if (pixels == 8)
                    {
                        pixel.AsByte().StoreUnsafe(ref row);
                    }
                    else
                    {
                        pixel.AsUInt32().CopyTo(edge);
                        MemoryMarshal.AsBytes(edge)[..(pixels * 4)].CopyTo(MemoryMarshal.CreateSpan(ref row, pixels * 4));
                    }
                }
            }
        }
    }
}

/// <summary>
/// A <see cref="BoxCascade"/>'s passes for groups of eight lanes, eight positions at a time, two groups together. A group's
/// window sums stay in registers through a run, and each pass keeps the inputs its window reaches in a ring of one vector a
/// position, so the rings stay in the cache. The passes leave out their normalising factors, which come to <see cref="Scale"/>
/// together: pass p makes Σ in[o − r .. o + r] + α (in[o − r − 1] + in[o + r + 1]). A group starts with every ring full of its
/// edge value, as if the line ran on with it before position 0, which is what repeating the edge gives; final position o comes
/// out when position o + <see cref="Reach"/> goes in.
/// </summary>
internal sealed class BlockBoxes : IDisposable
{
    private readonly int _groups;
    private readonly int _passes;
    private readonly int _slots;
    private readonly int[] _radii;
    private readonly float[] _alphas;
    private readonly bool _same;
    private readonly float[] _store;
    private readonly int _sumsAt;
    private readonly int _state;
    private readonly int _scratchAt;
    private GCHandle _pin;

    /// <summary>Sets up <paramref name="groups"/> groups (a multiple of two) of <paramref name="cascade"/>'s passes.</summary>
    internal BlockBoxes(BoxCascade cascade, int groups)
    {
        _groups = groups;
        _passes = cascade.Radii.Length;
        _radii = cascade.Radii.ToArray();
        _alphas = cascade.Alphas.ToArray();
        int widest = 0;
        float scale = 1;
        _same = _passes == 3;
        for (int p = 0; p < _passes; p++)
        {
            widest = Math.Max(widest, (2 * _radii[p]) + 3);
            scale *= cascade.Norms[p];
            _same &= _radii[p] == _radii[0] && _alphas[p] == _alphas[0];
        }

        // A power of two at least as long as the widest window and its two outer taps, so positions index the rings by a mask.
        _slots = (int)BitOperations.RoundUpToPowerOf2((uint)widest);
        Reach = cascade.Reach;
        Lag = Reach + (_same ? _passes - 1 : 0);
        Scale = scale;

        // Rings, sums and the caller's scratch in one array, pinned while the sweep runs so they can start on a 32-byte boundary:
        // a vector that crossed a cache line would cost two.
        int rings = groups * _passes * _slots;
        _state = _same ? _passes + 2 : _passes;
        _sumsAt = rings;
        _scratchAt = rings + (groups * _state);
        _store = ArrayPool<float>.Shared.Rent(((_scratchAt + ScratchVectors) * 8) + 8);
        _pin = GCHandle.Alloc(_store, GCHandleType.Pinned);
        Skip = (int)(((32 - (_pin.AddrOfPinnedObject() & 31)) & 31) / sizeof(float));
    }

    /// <summary>The vectors of <see cref="Scratch"/>.</summary>
    internal const int ScratchVectors = 32;

    /// <summary>Gets aligned scratch vectors for the caller's positions.</summary>
    internal Span<Vector256<float>> Scratch => MemoryMarshal.Cast<float, Vector256<float>>(_store.AsSpan(Skip + (_scratchAt * 8), ScratchVectors * 8));

    /// <summary>Gets the floats skipped at the start of the pinned array so its vectors are aligned.</summary>
    private int Skip { get; }

    private Span<Vector256<float>> Vectors => MemoryMarshal.Cast<float, Vector256<float>>(_store.AsSpan(Skip, _scratchAt * 8));

    private ref Vector256<float> Base => ref Unsafe.As<float, Vector256<float>>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_store), Skip));

    /// <summary>Gets how far the passes together read past a position.</summary>
    internal int Reach { get; }

    /// <summary>Gets how many positions a final position comes out after its input goes in: <see cref="Reach"/>, and a position for each pass after the first when they run a position apart.</summary>
    internal int Lag { get; }

    /// <summary>Gets the passes' normalising factors multiplied together, which turn a final position into the mean it stands for.</summary>
    internal float Scale { get; }

    /// <summary>Starts group <paramref name="group"/>'s line, its position 0 being <paramref name="edge"/>.</summary>
    internal void Start(int group, Vector256<float> edge)
    {
        Vector256<float> value = edge;
        for (int p = 0; p < _passes; p++)
        {
            int ring = ((group * _passes) + p) * _slots;
            Vectors.Slice(ring, _slots).Fill(value);
            Vector256<float> sum = Vector256<float>.Zero;
            for (int k = 0; k < (2 * _radii[p]) + 1; k++)
            {
                sum += value;
            }

            Vectors[_sumsAt + (group * _state) + p] = sum;
            value = Vector256.FusedMultiplyAdd(value + value, Vector256.Create(_alphas[p]), sum);
            if (_same && p < _passes - 1)
            {
                // The value in flight to pass p + 1.
                Vectors[_sumsAt + (group * _state) + _passes + p] = value;
            }
        }
    }

    /// <summary>
    /// Runs positions <paramref name="first"/> to <paramref name="first"/> + 7 of groups <paramref name="group"/> and the one after
    /// it through every pass: <paramref name="values"/> holds the first group's eight then the second's on the way in, and final
    /// positions <paramref name="first"/> − <see cref="Reach"/> on, unscaled, on the way out.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Run(int group, int first, Span<Vector256<float>> values)
    {
        if (values.Length < 16 || (uint)group >= (uint)(_groups - 1))
        {
            throw new ArgumentException("A run is eight positions of two groups.", nameof(values));
        }

        ref Vector256<float> v = ref MemoryMarshal.GetReference(values);
        ref Vector256<float> rings = ref Unsafe.Add(ref Base, group * _passes * _slots);
        ref Vector256<float> sums = ref Unsafe.Add(ref Base, _sumsAt + (group * _state));
        if (_same)
        {
            RunSame(ref v, ref rings, ref sums, first);
            return;
        }

        for (int g = 0; g < 2; g++)
        {
            for (int p = 0; p < _passes; p++)
            {
                RunPass(ref Unsafe.Add(ref v, g * 8), ref Unsafe.Add(ref rings, ((g * _passes) + p) * _slots), ref Unsafe.Add(ref sums, (g * _state) + p), first, p);
            }
        }
    }

    public void Dispose()
    {
        if (_pin.IsAllocated)
        {
            _pin.Free();
            ArrayPool<float>.Shared.Return(_store);
        }
    }

    /// <summary>One pass over eight positions of one group.</summary>
    private void RunPass(ref Vector256<float> v, ref Vector256<float> ring, ref Vector256<float> sums, int first, int p)
    {
        nint mask = _slots - 1, span = (2 * _radii[p]) + 2;
        Vector256<float> sum = sums, alpha = Vector256.Create(_alphas[p]);
        for (nint i = 0; i < 8; i++)
        {
            nint t = first + i;
            Vector256<float> next = Unsafe.Add(ref v, i);
            Unsafe.Add(ref ring, t & mask) = next;
            Unsafe.Add(ref v, i) = Vector256.FusedMultiplyAdd(next, alpha, Vector256.FusedMultiplyAdd(Unsafe.Add(ref ring, (t - span) & mask), alpha, sum));
            sum += next - Unsafe.Add(ref ring, (t - span + 1) & mask);
        }

        sums = sum;
    }

    /// <summary>
    /// <see cref="Run"/> for three passes of one radius and weight (the fast Gaussian). The rings take the same slots, and the
    /// passes run a position apart: at each position pass 0 takes the new input, pass 1 what pass 0 made at the one before, and
    /// pass 2 what pass 1 made there, so the three are independent and their latencies overlap. A group's state is its three
    /// window sums and the two values in flight.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RunSame(ref Vector256<float> v, ref Vector256<float> rings, ref Vector256<float> state, int first)
    {
        nint slots = _slots, mask = slots - 1, span = (2 * _radii[0]) + 2;
        nint head0 = first & mask, oldest0 = (first - span) & mask, leaving0 = (first - span + 1) & mask;
        if (head0 > slots - 8 || oldest0 > slots - 8 || leaving0 > slots - 8)
        {
            RunSameWrapping(ref v, ref rings, ref state, first);
            return;
        }

        // No ring wraps within the run: each ring's slots for it are consecutive, at the same distances from the head.
        Vector256<float> sa0 = state, sa1 = Unsafe.Add(ref state, 1), sa2 = Unsafe.Add(ref state, 2);
        Vector256<float> ca1 = Unsafe.Add(ref state, 3), ca2 = Unsafe.Add(ref state, 4);
        Vector256<float> sb0 = Unsafe.Add(ref state, 5), sb1 = Unsafe.Add(ref state, 6), sb2 = Unsafe.Add(ref state, 7);
        Vector256<float> cb1 = Unsafe.Add(ref state, 8), cb2 = Unsafe.Add(ref state, 9);
        Vector256<float> alpha = Vector256.Create(_alphas[0]);
        nint toOldest = (oldest0 - head0) * 32, toLeaving = (leaving0 - head0) * 32;
        ref byte ra0 = ref Unsafe.As<Vector256<float>, byte>(ref Unsafe.Add(ref rings, head0));
        ref byte ra1 = ref Unsafe.As<Vector256<float>, byte>(ref Unsafe.Add(ref rings, slots + head0));
        ref byte ra2 = ref Unsafe.As<Vector256<float>, byte>(ref Unsafe.Add(ref rings, (2 * slots) + head0));
        ref byte rb0 = ref Unsafe.As<Vector256<float>, byte>(ref Unsafe.Add(ref rings, (3 * slots) + head0));
        ref byte rb1 = ref Unsafe.As<Vector256<float>, byte>(ref Unsafe.Add(ref rings, (4 * slots) + head0));
        ref byte rb2 = ref Unsafe.As<Vector256<float>, byte>(ref Unsafe.Add(ref rings, (5 * slots) + head0));
        ref byte values = ref Unsafe.As<Vector256<float>, byte>(ref v);
        for (nint at = 0; at < 8 * 32; at += 32)
        {
            Vector256<float> a = Unsafe.ReadUnaligned<Vector256<float>>(ref Unsafe.AddByteOffset(ref values, at));
            Vector256<float> b = Unsafe.ReadUnaligned<Vector256<float>>(ref Unsafe.AddByteOffset(ref values, at + (8 * 32)));
            Vector256<float> outA = Pass(ref Unsafe.AddByteOffset(ref ra2, at), toOldest, toLeaving, ca2, alpha, ref sa2);
            Vector256<float> outB = Pass(ref Unsafe.AddByteOffset(ref rb2, at), toOldest, toLeaving, cb2, alpha, ref sb2);
            ca2 = Pass(ref Unsafe.AddByteOffset(ref ra1, at), toOldest, toLeaving, ca1, alpha, ref sa1);
            cb2 = Pass(ref Unsafe.AddByteOffset(ref rb1, at), toOldest, toLeaving, cb1, alpha, ref sb1);
            ca1 = Pass(ref Unsafe.AddByteOffset(ref ra0, at), toOldest, toLeaving, a, alpha, ref sa0);
            cb1 = Pass(ref Unsafe.AddByteOffset(ref rb0, at), toOldest, toLeaving, b, alpha, ref sb0);
            Unsafe.WriteUnaligned(ref Unsafe.AddByteOffset(ref values, at), outA);
            Unsafe.WriteUnaligned(ref Unsafe.AddByteOffset(ref values, at + (8 * 32)), outB);
        }

        state = sa0;
        Unsafe.Add(ref state, 1) = sa1;
        Unsafe.Add(ref state, 2) = sa2;
        Unsafe.Add(ref state, 3) = ca1;
        Unsafe.Add(ref state, 4) = ca2;
        Unsafe.Add(ref state, 5) = sb0;
        Unsafe.Add(ref state, 6) = sb1;
        Unsafe.Add(ref state, 7) = sb2;
        Unsafe.Add(ref state, 8) = cb1;
        Unsafe.Add(ref state, 9) = cb2;
    }

    /// <summary>One pass at one position: stores the input at the head, returns the output and slides the window sum.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Pass(ref byte head, nint toOldest, nint toLeaving, Vector256<float> next, Vector256<float> alpha, ref Vector256<float> sum)
    {
        Unsafe.WriteUnaligned(ref head, next);
        Vector256<float> made = Vector256.FusedMultiplyAdd(next, alpha, Vector256.FusedMultiplyAdd(Unsafe.ReadUnaligned<Vector256<float>>(ref Unsafe.AddByteOffset(ref head, toOldest)), alpha, sum));
        sum += next - Unsafe.ReadUnaligned<Vector256<float>>(ref Unsafe.AddByteOffset(ref head, toLeaving));
        return made;
    }

    /// <summary><see cref="RunSame"/> where a ring wraps within the run.</summary>
    private void RunSameWrapping(ref Vector256<float> v, ref Vector256<float> rings, ref Vector256<float> state, int first)
    {
        nint slots = _slots, mask = slots - 1, span = (2 * _radii[0]) + 2;
        Vector256<float> alpha = Vector256.Create(_alphas[0]);
        for (int g = 0; g < 2; g++)
        {
            ref Vector256<float> r0 = ref Unsafe.Add(ref rings, 3 * g * slots), r1 = ref Unsafe.Add(ref r0, slots), r2 = ref Unsafe.Add(ref r0, 2 * slots);
            ref Vector256<float> own = ref Unsafe.Add(ref state, 5 * g);
            Vector256<float> s0 = own, s1 = Unsafe.Add(ref own, 1), s2 = Unsafe.Add(ref own, 2), c1 = Unsafe.Add(ref own, 3), c2 = Unsafe.Add(ref own, 4);
            for (nint i = 0; i < 8; i++)
            {
                nint t = first + i, head = t & mask, toOldest = (((t - span) & mask) - head) * 32, toLeaving = (((t - span + 1) & mask) - head) * 32;
                ref Vector256<float> value = ref Unsafe.Add(ref v, (g * 8) + i);
                Vector256<float> made = Pass(ref Unsafe.As<Vector256<float>, byte>(ref Unsafe.Add(ref r2, head)), toOldest, toLeaving, c2, alpha, ref s2);
                c2 = Pass(ref Unsafe.As<Vector256<float>, byte>(ref Unsafe.Add(ref r1, head)), toOldest, toLeaving, c1, alpha, ref s1);
                c1 = Pass(ref Unsafe.As<Vector256<float>, byte>(ref Unsafe.Add(ref r0, head)), toOldest, toLeaving, value, alpha, ref s0);
                value = made;
            }

            own = s0;
            Unsafe.Add(ref own, 1) = s1;
            Unsafe.Add(ref own, 2) = s2;
            Unsafe.Add(ref own, 3) = c1;
            Unsafe.Add(ref own, 4) = c2;
        }
    }
}
