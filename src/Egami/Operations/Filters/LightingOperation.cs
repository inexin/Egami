using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Operations.Compose;
using Egami.Operations.Geometry;
using Egami.Operations.Resampling;
using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// The SVG 1.1 lighting filters (feDiffuseLighting and feSpecularLighting with a distant, point or spot light), with Skia's
/// parameters. The height channel times the surface scale is a surface; its normal comes from SVG's Sobel stencils, with SVG's
/// own stencils on the four edges and corners; then N·L (diffuse) or (N·H)^shininess (specular) scales the light's color. Light
/// positions are in pixels with pixel centers at x + 0.5, as Skia evaluates them; the spot light's cone has Skia's soft edge.
/// The light map is computed on stored values, as Skia does in its working space, and either replaces the image or is blended
/// onto it with a <see cref="BlendMode"/>, the image keeping its alpha. Lighting math runs eight pixels at a time on padded
/// rows, so every pixel is computed the same way wherever it falls in a row, and bands and scopes give the same values.
/// </summary>
internal sealed class LightingOperation : IRasterOperation, INeedsNewPlane, Scopes.INeighbourhoodStep, Scopes.IAreaTranslatable
{
    /// <summary>The width of Skia's soft cone edge, in cosine.</summary>
    internal const float ConeSoftness = 0.016f;

    private readonly LightKind _kind;
    private readonly Vector3 _direction;
    private readonly float _exponent;
    private readonly float _cosCone;
    private readonly Vector3 _color;
    private readonly bool _specular;
    private readonly float _shininess;
    private readonly float _scale;
    private readonly bool _luminance;
    private readonly BlendMode? _blend;
    private readonly Exponent _spotPower;
    private readonly Exponent _shinePower;
    private Vector3 _position;

    internal LightingOperation(Light light, LightingModel model, LightingOptions options)
    {
        switch (light)
        {
            case DistantLight distant:
                _kind = LightKind.Distant;
                _direction = distant.Direction;
                break;
            case PointLight point:
                _kind = LightKind.Point;
                _position = point.Position;
                break;
            case SpotLight spot:
                _kind = LightKind.Spot;
                _position = spot.Position;
                Vector3 axis = spot.Target - spot.Position;
                _direction = axis == Vector3.Zero ? Vector3.Zero : Vector3.Normalize(axis);
                _exponent = spot.Exponent;
                _cosCone = (float)Math.Cos(spot.ConeAngle * Math.PI / 180);
                break;
            default:
                throw new ArgumentException("Not a known light.", nameof(light));
        }

        float k = model.Constant / 255f;
        _color = new Vector3(light.Color.R * k, light.Color.G * k, light.Color.B * k);
        _specular = model.IsSpecular;
        _shininess = model.Shininess;
        _scale = options.SurfaceScale;
        _luminance = options.Height == HeightSource.Luminance;
        _blend = options.Blend;
        _spotPower = new Exponent(_kind == LightKind.Spot ? _exponent : 1);
        _shinePower = new Exponent(_specular ? _shininess : 1);
    }

    private enum LightKind
    {
        Distant,
        Point,
        Spot,
    }

    public (int X, int Y)? Reach => (1, 1);

    /// <summary>Gets whether the light map is blended with a dissolve, whose pattern starts at the image's corner.</summary>
    internal bool Dissolves => _blend == BlendMode.Dissolve;

    public bool NeedsNewPlane(Size input) => true;

    public Size OutputSize(Size input) => input;

    /// <summary>Returns the step as it runs on a view of <paramref name="area"/>: the light moves with the coordinates.</summary>
    public IRasterOperation? InArea(Rect area)
    {
        LightingOperation moved = (LightingOperation)MemberwiseClone();
        moved._position -= new Vector3(area.X, area.Y, 0);
        return moved;
    }

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int height = input.Source.Height;
        RowConverter<TPixel> converter = new(null, inksAsRgb: true);
        long bytes = (long)input.Source.Width * Unsafe.SizeOf<TPixel>() * height;
        Chunks.Run(height, bytes, input.Context.MaxParallelism, (start, end) => Band(input, converter, start, end), input.CancellationToken);
    }

    /// <summary>
    /// Writes SVG's surface normal for one row: the x and y parts of (Nx, Ny, 1) before it is normalized, with
    /// the surface scale in. <paramref name="up"/> and <paramref name="down"/> are empty on the first and last rows; the edge
    /// stencils drop the missing neighbours and scale up the rest, as SVG's table of edge and corner kernels does.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void Normals(ReadOnlySpan<float> up, ReadOnlySpan<float> center, ReadOnlySpan<float> down, float scale, Span<float> nx, Span<float> ny, Span<float> scratch)
    {
        int w = center.Length;
        bool hasUp = !up.IsEmpty, hasDown = !down.IsEmpty;
        if (hasUp && hasDown && w > 9 && Vector256.IsHardwareAccelerated)
        {
            InnerNormals(up, center, down, scale, nx, ny);
            return;
        }

        // Nx: columns smoothed (1, 2, 1) over the rows there are, then right minus left; the factor is 2 / (column distance ×
        // row weights), SVG's 1/4 inside, 1/3 on the top and bottom rows, 1/2 on the side columns and 2/3 at the corners.
        Span<float> v = scratch[..w];
        int start = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            // The same sums as the loop below, eight columns at a time.
            Vector256<float> two = Vector256.Create(2f);
            for (; start <= w - Vector256<float>.Count; start += Vector256<float>.Count)
            {
                Vector256<float> sum = two * Vector256.Create(center[start..]);
                sum = hasUp ? sum + Vector256.Create(up[start..]) : sum;
                sum = hasDown ? sum + Vector256.Create(down[start..]) : sum;
                sum.CopyTo(v[start..]);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> two = Vector128.Create(2f);
            for (; start <= w - Vector128<float>.Count; start += Vector128<float>.Count)
            {
                Vector128<float> sum = two * Vector128.Create(center[start..]);
                sum = hasUp ? sum + Vector128.Create(up[start..]) : sum;
                sum = hasDown ? sum + Vector128.Create(down[start..]) : sum;
                sum.CopyTo(v[start..]);
            }
        }

        for (int x = start; x < w; x++)
        {
            float s = 2 * center[x];
            if (hasUp)
            {
                s += up[x];
            }

            if (hasDown)
            {
                s += down[x];
            }

            v[x] = s;
        }

        float weights = 2 + (hasUp ? 1 : 0) + (hasDown ? 1 : 0);
        if (w == 1)
        {
            nx[0] = 0;
        }
        else
        {
            float inner = -scale / weights, edge = -2 * scale / weights;
            nx[0] = edge * (v[1] - v[0]);
            int x = 1;
            if (Vector256.IsHardwareAccelerated || !Vector128.IsHardwareAccelerated)
            {
                for (Vector256<float> factor = Vector256.Create(inner); x + 8 < w; x += 8)
                {
                    (factor * (Vector256.Create(v[(x + 1)..]) - Vector256.Create(v[(x - 1)..]))).CopyTo(nx[x..]);
                }
            }
            else
            {
                for (Vector128<float> factor = Vector128.Create(inner); x + 4 < w; x += 4)
                {
                    (factor * (Vector128.Create(v[(x + 1)..]) - Vector128.Create(v[(x - 1)..]))).CopyTo(nx[x..]);
                }
            }

            for (; x < w - 1; x++)
            {
                nx[x] = inner * (v[x + 1] - v[x - 1]);
            }

            nx[w - 1] = edge * (v[w - 1] - v[w - 2]);
        }

        // Ny: each column's lower row minus its upper one (the center row where one is missing), then smoothed (1, 2, 1) across.
        int rows = (hasUp ? 1 : 0) + (hasDown ? 1 : 0);
        if (rows == 0)
        {
            ny[..w].Clear();
            return;
        }

        Span<float> d = scratch[..w];
        ReadOnlySpan<float> lower = hasDown ? down : center, upper = hasUp ? up : center;
        start = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            for (; start <= w - Vector256<float>.Count; start += Vector256<float>.Count)
            {
                (Vector256.Create(lower[start..]) - Vector256.Create(upper[start..])).CopyTo(d[start..]);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            for (; start <= w - Vector128<float>.Count; start += Vector128<float>.Count)
            {
                (Vector128.Create(lower[start..]) - Vector128.Create(upper[start..])).CopyTo(d[start..]);
            }
        }

        for (int x = start; x < w; x++)
        {
            d[x] = lower[x] - upper[x];
        }

        if (w == 1)
        {
            ny[0] = -scale / rows * d[0] * 2;
            return;
        }

        float middle = -2 * scale / (rows * 4), side = -2 * scale / (rows * 3);
        ny[0] = side * ((2 * d[0]) + d[1]);
        int i = 1;
        if (Vector256.IsHardwareAccelerated || !Vector128.IsHardwareAccelerated)
        {
            for (Vector256<float> factor = Vector256.Create(middle), two = Vector256.Create(2f); i + 8 < w; i += 8)
            {
                (factor * (Vector256.Create(d[(i - 1)..]) + (two * Vector256.Create(d[i..])) + Vector256.Create(d[(i + 1)..]))).CopyTo(ny[i..]);
            }
        }
        else
        {
            for (Vector128<float> factor = Vector128.Create(middle), two = Vector128.Create(2f); i + 4 < w; i += 4)
            {
                (factor * (Vector128.Create(d[(i - 1)..]) + (two * Vector128.Create(d[i..])) + Vector128.Create(d[(i + 1)..]))).CopyTo(ny[i..]);
            }
        }

        for (int x = i; x < w - 1; x++)
        {
            ny[x] = middle * (d[x - 1] + (2 * d[x]) + d[x + 1]);
        }

        ny[w - 1] = side * (d[w - 2] + (2 * d[w - 1]));
    }

    /// <summary>
    /// <see cref="Normals"/> for a row with rows above and below, in one pass: each block of eight reads the three rows at its own
    /// columns and either side, and sums them in the same order as the two-pass form, so the normals are the same to the bit.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void InnerNormals(ReadOnlySpan<float> up, ReadOnlySpan<float> center, ReadOnlySpan<float> down, float scale, Span<float> nx, Span<float> ny)
    {
        int w = center.Length;
        ref float u = ref MemoryMarshal.GetReference(up), c = ref MemoryMarshal.GetReference(center), d = ref MemoryMarshal.GetReference(down);
        ref float outX = ref MemoryMarshal.GetReference(nx), outY = ref MemoryMarshal.GetReference(ny);
        float inner = -scale / 4, edge = -2 * scale / 4, middle = -2 * scale / 8, side = -2 * scale / 6;
        Vector256<float> two = Vector256.Create(2f), innerV = Vector256.Create(inner), middleV = Vector256.Create(middle);
        int x = 1;
        for (; x + 8 < w; x += 8)
        {
            nuint left = (nuint)(x - 1), at = (nuint)x, right = (nuint)(x + 1);
            Vector256<float> vLeft = (two * Vector256.LoadUnsafe(ref c, left)) + Vector256.LoadUnsafe(ref u, left) + Vector256.LoadUnsafe(ref d, left);
            Vector256<float> vRight = (two * Vector256.LoadUnsafe(ref c, right)) + Vector256.LoadUnsafe(ref u, right) + Vector256.LoadUnsafe(ref d, right);
            (innerV * (vRight - vLeft)).StoreUnsafe(ref outX, at);
            Vector256<float> dLeft = Vector256.LoadUnsafe(ref d, left) - Vector256.LoadUnsafe(ref u, left);
            Vector256<float> dAt = Vector256.LoadUnsafe(ref d, at) - Vector256.LoadUnsafe(ref u, at);
            Vector256<float> dRight = Vector256.LoadUnsafe(ref d, right) - Vector256.LoadUnsafe(ref u, right);
            (middleV * (dLeft + (two * dAt) + dRight)).StoreUnsafe(ref outY, at);
        }

        for (; x < w - 1; x++)
        {
            float vl = (2 * center[x - 1]) + up[x - 1] + down[x - 1], vr = (2 * center[x + 1]) + up[x + 1] + down[x + 1];
            nx[x] = inner * (vr - vl);
            ny[x] = middle * ((down[x - 1] - up[x - 1]) + (2 * (down[x] - up[x])) + (down[x + 1] - up[x + 1]));
        }

        float v0 = (2 * center[0]) + up[0] + down[0], v1 = (2 * center[1]) + up[1] + down[1];
        float v2 = (2 * center[w - 2]) + up[w - 2] + down[w - 2], v3 = (2 * center[w - 1]) + up[w - 1] + down[w - 1];
        nx[0] = edge * (v1 - v0);
        nx[w - 1] = edge * (v3 - v2);
        float d0 = down[0] - up[0], d1 = down[1] - up[1], e0 = down[w - 2] - up[w - 2], e1 = down[w - 1] - up[w - 1];
        ny[0] = side * ((2 * d0) + d1);
        ny[w - 1] = side * (e0 + (2 * e1));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Band<TPixel>(OperationInput<TPixel> input, RowConverter<TPixel> converter, int start, int end)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        PixelPlane<TPixel> source = input.Source, destination = input.Destination;
        int width = source.Width, height = source.Height;
        int padded = (width + 7) & ~7;
        float[] heightBuffer = ArrayPool<float>.Shared.Rent(3 * padded);
        float[] normalBuffer = ArrayPool<float>.Shared.Rent(3 * padded);
        float[] rowBuffer = ArrayPool<float>.Shared.Rent(2 * width * 4);
        try
        {
            Span<float> heights = heightBuffer.AsSpan(0, 3 * padded);
            heights.Clear();
            Span<float> nx = normalBuffer.AsSpan(0, padded), ny = normalBuffer.AsSpan(padded, padded), scratch = normalBuffer.AsSpan(2 * padded, padded);
            nx.Clear();
            ny.Clear();
            Span<float> straight = rowBuffer.AsSpan(0, width * 4), map = rowBuffer.AsSpan(width * 4, width * 4);
            int loaded = Math.Max(start - 1, 0) - 1;
            for (int y = start; y < end; y++)
            {
                if ((y & 15) == 0)
                {
                    input.CancellationToken.ThrowIfCancellationRequested();
                }

                for (int last = Math.Min(y + 1, height - 1); loaded < last;)
                {
                    loaded++;
                    Span<float> target = HeightRow(heights, loaded, padded)[..width];
                    if (!_luminance && StoredRows<TPixel>.Bytes && StoredRows<TPixel>.AlphaByte >= 0)
                    {
                        // Alpha straight from the bytes, as the float row would have it.
                        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(source.Row(loaded));
                        int stride = Unsafe.SizeOf<TPixel>(), at = StoredRows<TPixel>.AlphaByte, x = 0;
                        if (stride == 4 && Vector256.IsHardwareAccelerated)
                        {
                            ReadOnlySpan<uint> pixels = MemoryMarshal.Cast<byte, uint>(bytes);
                            Vector256<uint> low = Vector256.Create(0xFFu);
                            Vector256<float> unit = Vector256.Create(1f / 255);
                            ref uint from = ref MemoryMarshal.GetReference(pixels);
                            ref float to = ref MemoryMarshal.GetReference(target);
                            for (; x <= width - Vector256<uint>.Count; x += Vector256<uint>.Count)
                            {
                                (Vector256.ConvertToSingle(((Vector256.LoadUnsafe(ref from, (nuint)x) >>> (at * 8)) & low).AsInt32()) * unit).StoreUnsafe(ref to, (nuint)x);
                            }
                        }
                        else if (stride == 4 && Vector128.IsHardwareAccelerated)
                        {
                            ReadOnlySpan<uint> pixels = MemoryMarshal.Cast<byte, uint>(bytes);
                            Vector128<uint> low = Vector128.Create(0xFFu);
                            Vector128<float> unit = Vector128.Create(1f / 255);
                            for (; x <= width - Vector128<uint>.Count; x += Vector128<uint>.Count)
                            {
                                (Vector128.ConvertToSingle(((Vector128.Create(pixels[x..]) >>> (at * 8)) & low).AsInt32()) * unit).CopyTo(target[x..]);
                            }
                        }

                        for (; x < width; x++)
                        {
                            target[x] = bytes[(x * stride) + at] * (1f / 255);
                        }
                    }
                    else
                    {
                        ReliefRows.LoadStraight(source.Row(loaded), straight);
                        ReliefRows.Heights(straight, target, _luminance);
                    }
                }

                ReadOnlySpan<float> center = HeightRow(heights, y, padded);
                ReadOnlySpan<float> up = y > 0 ? HeightRow(heights, y - 1, padded)[..width] : default;
                ReadOnlySpan<float> down = y < height - 1 ? HeightRow(heights, y + 1, padded)[..width] : default;
                Normals(up, center[..width], down, _scale, nx, ny, scratch);
                Span<TPixel> row = destination.Row(y);
                if (_blend is null && RowConverter<TPixel>.FourByte)
                {
                    // Rgba8 and Bgra8 take the light straight to bytes.
                    Shade(y, center, nx, ny, map, MemoryMarshal.AsBytes(row), typeof(TPixel) == typeof(Bgra8));
                    continue;
                }

                Shade(y, center, nx, ny, map, default, false);
                if (_blend is BlendMode mode)
                {
                    ReliefRows.LoadStraight(source.Row(y), straight);
                    BlendKeepingAlpha(mode, map, straight);
                    ReliefRows.StoreStraight(straight, row);
                }
                else
                {
                    // The light map is red first; rows stored blue first need it that way round.
                    if (converter.BlueFirst)
                    {
                        for (int i = 0; i < map.Length; i += 4)
                        {
                            (map[i], map[i + 2]) = (map[i + 2], map[i]);
                        }
                    }

                    converter.Store(map, row, opaque: !_specular);
                }
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(heightBuffer);
            ArrayPool<float>.Shared.Return(normalBuffer);
            ArrayPool<float>.Shared.Return(rowBuffer);
        }
    }

    private static Span<float> HeightRow(Span<float> heights, int y, int padded) => heights.Slice(y % 3 * padded, padded);

    /// <summary>
    /// Blends the premultiplied light map onto the straight image row as source-atop: the row is blended as if opaque, and its own
    /// alpha is put back, so the light changes the color and never the shape.
    /// </summary>
    private static void BlendKeepingAlpha(BlendMode mode, ReadOnlySpan<float> map, Span<float> straight)
    {
        int n = straight.Length / 4;
        float[] alphaBuffer = ArrayPool<float>.Shared.Rent(n);
        try
        {
            for (int x = 0; x < n; x++)
            {
                alphaBuffer[x] = straight[(x * 4) + 3];
                straight[(x * 4) + 3] = 1;
            }

            BlendKernels.BlendFloat(mode, map, straight, default, 1);
            for (int x = 0; x < n; x++)
            {
                int i = x * 4;
                float a = straight[i + 3];
                float inverse = a > 0 ? 1 / a : 0;
                straight[i] = Math.Clamp(straight[i] * inverse, 0, 1);
                straight[i + 1] = Math.Clamp(straight[i + 1] * inverse, 0, 1);
                straight[i + 2] = Math.Clamp(straight[i + 2] * inverse, 0, 1);
                straight[i + 3] = alphaBuffer[x];
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(alphaBuffer);
        }
    }

    /// <summary>Lights row <paramref name="y"/> into <paramref name="map"/>: premultiplied RGBA, four floats per pixel.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Shade(int y, ReadOnlySpan<float> heights, ReadOnlySpan<float> nxRow, ReadOnlySpan<float> nyRow, Span<float> map, Span<byte> bytes, bool bgr)
    {
        Shade(y, heights, nxRow, nyRow, map, bytes, bgr, _spotPower, _shinePower);
    }

    /// <summary>
    /// Lights row <paramref name="y"/>, into <paramref name="map"/> as premultiplied RGBA floats, or with <paramref name="bytes"/>
    /// straight into them as Rgba8 (Bgra8 when <paramref name="bgr"/>), divided by alpha and rounded as the float map would be
    /// stored. Each light and model runs its own copy of the loop, so the loop holds no tests of either.
    /// </summary>
    private void Shade(int y, ReadOnlySpan<float> heights, ReadOnlySpan<float> nxRow, ReadOnlySpan<float> nyRow, Span<float> map, Span<byte> bytes, bool bgr, Exponent spotPower, Exponent shinePower)
    {
        bool narrow = !Vector256.IsHardwareAccelerated && Vector128.IsHardwareAccelerated;
        switch (_kind, _specular, narrow)
        {
            case (LightKind.Distant, false, false):
                Shade8<No, No, No>(y, heights, nxRow, nyRow, map, bytes, bgr, spotPower, shinePower);
                break;
            case (LightKind.Distant, true, false):
                Shade8<No, No, Yes>(y, heights, nxRow, nyRow, map, bytes, bgr, spotPower, shinePower);
                break;
            case (LightKind.Point, false, false):
                Shade8<Yes, No, No>(y, heights, nxRow, nyRow, map, bytes, bgr, spotPower, shinePower);
                break;
            case (LightKind.Point, true, false):
                Shade8<Yes, No, Yes>(y, heights, nxRow, nyRow, map, bytes, bgr, spotPower, shinePower);
                break;
            case (LightKind.Spot, false, false):
                Shade8<Yes, Yes, No>(y, heights, nxRow, nyRow, map, bytes, bgr, spotPower, shinePower);
                break;
            case (LightKind.Spot, true, false):
                Shade8<Yes, Yes, Yes>(y, heights, nxRow, nyRow, map, bytes, bgr, spotPower, shinePower);
                break;
            case (LightKind.Distant, false, true):
                Shade4<No, No, No>(y, heights, nxRow, nyRow, map, bytes, bgr, spotPower, shinePower);
                break;
            case (LightKind.Distant, true, true):
                Shade4<No, No, Yes>(y, heights, nxRow, nyRow, map, bytes, bgr, spotPower, shinePower);
                break;
            case (LightKind.Point, false, true):
                Shade4<Yes, No, No>(y, heights, nxRow, nyRow, map, bytes, bgr, spotPower, shinePower);
                break;
            case (LightKind.Point, true, true):
                Shade4<Yes, No, Yes>(y, heights, nxRow, nyRow, map, bytes, bgr, spotPower, shinePower);
                break;
            case (LightKind.Spot, false, true):
                Shade4<Yes, Yes, No>(y, heights, nxRow, nyRow, map, bytes, bgr, spotPower, shinePower);
                break;
            default:
                Shade4<Yes, Yes, Yes>(y, heights, nxRow, nyRow, map, bytes, bgr, spotPower, shinePower);
                break;
        }
    }

    /// <summary>A type argument that is a constant <see langword="true"/> or <see langword="false"/> in a specialised loop.</summary>
    private interface IFlag
    {
        static abstract bool On { get; }
    }

    private readonly struct Yes : IFlag
    {
        public static bool On => true;
    }

    private readonly struct No : IFlag
    {
        public static bool On => false;
    }

    /// <summary>
    /// Lights eight pixels at a time. For a light at a position, N·L is (nx lx + ny ly + lz) / (|N| |L|) with the raw vectors;
    /// since L is a unit vector, |L + (0, 0, 1)|² is 2 + 2 lz and N·H is N·L + Nz, so the half vector needs one inverse root. A
    /// distant light's half vector is the same everywhere and is normalised once. Two blocks of pixels go through each turn of
    /// the loop, so the chain of inverse roots and powers of one overlaps the other's.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Shade8<TPositional, TSpot, TSpecular>(int y, ReadOnlySpan<float> heights, ReadOnlySpan<float> nxRow, ReadOnlySpan<float> nyRow, Span<float> map, Span<byte> bytes, bool bgr, Exponent spotPower, Exponent shinePower)
        where TPositional : struct, IFlag
        where TSpot : struct, IFlag
        where TSpecular : struct, IFlag
    {
        int width = map.Length / 4;
        bool toBytes = !bytes.IsEmpty, gray = _color.X == _color.Y && _color.Y == _color.Z;
        Vector256<float> one = Vector256<float>.One, zero = Vector256<float>.Zero, two = Vector256.Create(2f);
        Vector256<float> scale = Vector256.Create(_scale);
        Vector256<float> colorR = Vector256.Create(_color.X), colorG = Vector256.Create(_color.Y), colorB = Vector256.Create(_color.Z);

        // A positional light: lx falls by one a pixel along the row, ly is the row's.
        Vector256<float> lxStart = Vector256.Create(_position.X) - Vector256.Create(0.5f, 1.5f, 2.5f, 3.5f, 4.5f, 5.5f, 6.5f, 7.5f);
        float rowLy = _position.Y - (y + 0.5f);
        Vector256<float> ly = Vector256.Create(rowLy), lySquared = Vector256.Create(rowLy * rowLy), lightZ = Vector256.Create(_position.Z);
        Vector256<float> dirX = Vector256.Create(_direction.X), dirY = Vector256.Create(_direction.Y), dirZ = Vector256.Create(_direction.Z);
        Vector256<float> cone = Vector256.Create(_cosCone), coneSoft = Vector256.Create(_cosCone + ConeSoftness), softness = Vector256.Create(1 / ConeSoftness);

        // A distant light: L, and the half vector L + (0, 0, 1) normalised.
        Vector3 half = _direction + Vector3.UnitZ;
        half = half == Vector3.Zero ? Vector3.Zero : Vector3.Normalize(half);
        Vector256<float> hx = Vector256.Create(half.X), hy = Vector256.Create(half.Y), hz = Vector256.Create(half.Z);
        Span<float> lanes = stackalloc float[4 * 8];
        int x0 = 0;
        for (; x0 + 8 < width; x0 += 2 * 8)
        {
            // The first block.
            Vector256<float> rA = colorR, gA = colorG, bA = colorB, coefficientA = zero;
            if (TPositional.On)
            {
                Vector256<float> lxA = lxStart - Vector256.Create((float)(x0));
                Vector256<float> lzA = lightZ - (scale * Vector256.Create(heights.Slice(x0, 8)));
                Vector256<float> squaredA = (lxA * lxA) + lySquared + (lzA * lzA);
                Vector256<float> positiveA = Vector256.GreaterThan(squaredA, zero);
                Vector256<float> unitA = Vector256.ConditionalSelect(positiveA, InverseRoot(squaredA), zero);
                bool litA = true;
                if (TSpot.On)
                {
                    // A block wholly outside the cone is black: the normal and the shine are not needed.
                    Vector256<float> cosAngleA = -(((lxA * dirX) + (ly * dirY) + (lzA * dirZ)) * unitA);
                    litA = !Vector256.LessThanAll(cosAngleA, cone);
                    if (litA)
                    {
                        Vector256<float> spotA = Power(cosAngleA, spotPower);
                        spotA = Vector256.ConditionalSelect(Vector256.LessThan(cosAngleA, coneSoft), spotA * ((cosAngleA - cone) * softness), spotA);
                        spotA = Vector256.ConditionalSelect(Vector256.LessThan(cosAngleA, cone), zero, spotA);
                        rA *= spotA;
                        gA *= spotA;
                        bA *= spotA;
                    }
                }

                if (litA)
                {
                    Vector256<float> nXA = Vector256.Create(nxRow.Slice(x0, 8)), nYA = Vector256.Create(nyRow.Slice(x0, 8));
                    Vector256<float> normalSquaredA = (nXA * nXA) + (nYA * nYA) + one;
                    Vector256<float> dotA = (nXA * lxA) + (nYA * ly) + lzA;
                    if (TSpecular.On)
                    {
                        // With the raw normal N·H is (N · L/|L| + 1) / (|N| |H|): one inverse root of |N|² |H|². |H|² is 1 where L is zero (H is then (0, 0, 1)).
                        Vector256<float> halfSquaredA = Vector256.ConditionalSelect(positiveA, two + (two * (lzA * unitA)), one);
                        Vector256<float> productA = normalSquaredA * halfSquaredA;
                        Vector256<float> halfUnitA = Vector256.ConditionalSelect(Vector256.GreaterThan(productA, zero), InverseRoot(productA), zero);
                        coefficientA = Power(Vector256.MaxNative(((dotA * unitA) + one) * halfUnitA, zero), shinePower);
                    }
                    else
                    {
                        coefficientA = dotA * (unitA * InverseRoot(normalSquaredA));
                    }
                }
            }
            else
            {
                Vector256<float> nXA = Vector256.Create(nxRow.Slice(x0, 8)), nYA = Vector256.Create(nyRow.Slice(x0, 8));
                Vector256<float> inverseA = InverseRoot((nXA * nXA) + (nYA * nYA) + one);
                coefficientA = TSpecular.On
                    ? Power(Vector256.MaxNative(((nXA * hx) + (nYA * hy) + hz) * inverseA, zero), shinePower)
                    : ((nXA * dirX) + (nYA * dirY) + dirZ) * inverseA;
            }

            if (gray)
            {
                // A gray light: the three channels are one value, and a shine's alpha is that value too.
                rA = Vector256.MinNative(Vector256.MaxNative(coefficientA * rA, zero), one);
                gA = rA;
                bA = rA;
            }
            else
            {
                rA = Vector256.MinNative(Vector256.MaxNative(coefficientA * rA, zero), one);
                gA = Vector256.MinNative(Vector256.MaxNative(coefficientA * gA, zero), one);
                bA = Vector256.MinNative(Vector256.MaxNative(coefficientA * bA, zero), one);
            }

            Vector256<float> aA = TSpecular.On ? (gray ? rA : Vector256.MaxNative(Vector256.MaxNative(rA, gA), bA)) : one;
            // The second block, independent of the first.
            Vector256<float> rB = colorR, gB = colorG, bB = colorB, coefficientB = zero;
            if (TPositional.On)
            {
                Vector256<float> lxB = lxStart - Vector256.Create((float)(x0 + 8));
                Vector256<float> lzB = lightZ - (scale * Vector256.Create(heights.Slice(x0 + 8, 8)));
                Vector256<float> squaredB = (lxB * lxB) + lySquared + (lzB * lzB);
                Vector256<float> positiveB = Vector256.GreaterThan(squaredB, zero);
                Vector256<float> unitB = Vector256.ConditionalSelect(positiveB, InverseRoot(squaredB), zero);
                bool litB = true;
                if (TSpot.On)
                {
                    // A block wholly outside the cone is black: the normal and the shine are not needed.
                    Vector256<float> cosAngleB = -(((lxB * dirX) + (ly * dirY) + (lzB * dirZ)) * unitB);
                    litB = !Vector256.LessThanAll(cosAngleB, cone);
                    if (litB)
                    {
                        Vector256<float> spotB = Power(cosAngleB, spotPower);
                        spotB = Vector256.ConditionalSelect(Vector256.LessThan(cosAngleB, coneSoft), spotB * ((cosAngleB - cone) * softness), spotB);
                        spotB = Vector256.ConditionalSelect(Vector256.LessThan(cosAngleB, cone), zero, spotB);
                        rB *= spotB;
                        gB *= spotB;
                        bB *= spotB;
                    }
                }

                if (litB)
                {
                    Vector256<float> nXB = Vector256.Create(nxRow.Slice(x0 + 8, 8)), nYB = Vector256.Create(nyRow.Slice(x0 + 8, 8));
                    Vector256<float> normalSquaredB = (nXB * nXB) + (nYB * nYB) + one;
                    Vector256<float> dotB = (nXB * lxB) + (nYB * ly) + lzB;
                    if (TSpecular.On)
                    {
                        // With the raw normal N·H is (N · L/|L| + 1) / (|N| |H|): one inverse root of |N|² |H|². |H|² is 1 where L is zero (H is then (0, 0, 1)).
                        Vector256<float> halfSquaredB = Vector256.ConditionalSelect(positiveB, two + (two * (lzB * unitB)), one);
                        Vector256<float> productB = normalSquaredB * halfSquaredB;
                        Vector256<float> halfUnitB = Vector256.ConditionalSelect(Vector256.GreaterThan(productB, zero), InverseRoot(productB), zero);
                        coefficientB = Power(Vector256.MaxNative(((dotB * unitB) + one) * halfUnitB, zero), shinePower);
                    }
                    else
                    {
                        coefficientB = dotB * (unitB * InverseRoot(normalSquaredB));
                    }
                }
            }
            else
            {
                Vector256<float> nXB = Vector256.Create(nxRow.Slice(x0 + 8, 8)), nYB = Vector256.Create(nyRow.Slice(x0 + 8, 8));
                Vector256<float> inverseB = InverseRoot((nXB * nXB) + (nYB * nYB) + one);
                coefficientB = TSpecular.On
                    ? Power(Vector256.MaxNative(((nXB * hx) + (nYB * hy) + hz) * inverseB, zero), shinePower)
                    : ((nXB * dirX) + (nYB * dirY) + dirZ) * inverseB;
            }

            if (gray)
            {
                // A gray light: the three channels are one value, and a shine's alpha is that value too.
                rB = Vector256.MinNative(Vector256.MaxNative(coefficientB * rB, zero), one);
                gB = rB;
                bB = rB;
            }
            else
            {
                rB = Vector256.MinNative(Vector256.MaxNative(coefficientB * rB, zero), one);
                gB = Vector256.MinNative(Vector256.MaxNative(coefficientB * gB, zero), one);
                bB = Vector256.MinNative(Vector256.MaxNative(coefficientB * bB, zero), one);
            }

            Vector256<float> aB = TSpecular.On ? (gray ? rB : Vector256.MaxNative(Vector256.MaxNative(rB, gB), bB)) : one;
            Put(x0, Math.Min(8, width - x0), rA, gA, bA, aA, lanes, map, bytes, bgr, toBytes, gray);
            Put(x0 + 8, Math.Min(8, width - x0 - 8), rB, gB, bB, aB, lanes, map, bytes, bgr, toBytes, gray);
        }

        if (x0 < width)
        {
            // The first block.
            Vector256<float> rA = colorR, gA = colorG, bA = colorB, coefficientA = zero;
            if (TPositional.On)
            {
                Vector256<float> lxA = lxStart - Vector256.Create((float)(x0));
                Vector256<float> lzA = lightZ - (scale * Vector256.Create(heights.Slice(x0, 8)));
                Vector256<float> squaredA = (lxA * lxA) + lySquared + (lzA * lzA);
                Vector256<float> positiveA = Vector256.GreaterThan(squaredA, zero);
                Vector256<float> unitA = Vector256.ConditionalSelect(positiveA, InverseRoot(squaredA), zero);
                bool litA = true;
                if (TSpot.On)
                {
                    // A block wholly outside the cone is black: the normal and the shine are not needed.
                    Vector256<float> cosAngleA = -(((lxA * dirX) + (ly * dirY) + (lzA * dirZ)) * unitA);
                    litA = !Vector256.LessThanAll(cosAngleA, cone);
                    if (litA)
                    {
                        Vector256<float> spotA = Power(cosAngleA, spotPower);
                        spotA = Vector256.ConditionalSelect(Vector256.LessThan(cosAngleA, coneSoft), spotA * ((cosAngleA - cone) * softness), spotA);
                        spotA = Vector256.ConditionalSelect(Vector256.LessThan(cosAngleA, cone), zero, spotA);
                        rA *= spotA;
                        gA *= spotA;
                        bA *= spotA;
                    }
                }

                if (litA)
                {
                    Vector256<float> nXA = Vector256.Create(nxRow.Slice(x0, 8)), nYA = Vector256.Create(nyRow.Slice(x0, 8));
                    Vector256<float> normalSquaredA = (nXA * nXA) + (nYA * nYA) + one;
                    Vector256<float> dotA = (nXA * lxA) + (nYA * ly) + lzA;
                    if (TSpecular.On)
                    {
                        // With the raw normal N·H is (N · L/|L| + 1) / (|N| |H|): one inverse root of |N|² |H|². |H|² is 1 where L is zero (H is then (0, 0, 1)).
                        Vector256<float> halfSquaredA = Vector256.ConditionalSelect(positiveA, two + (two * (lzA * unitA)), one);
                        Vector256<float> productA = normalSquaredA * halfSquaredA;
                        Vector256<float> halfUnitA = Vector256.ConditionalSelect(Vector256.GreaterThan(productA, zero), InverseRoot(productA), zero);
                        coefficientA = Power(Vector256.MaxNative(((dotA * unitA) + one) * halfUnitA, zero), shinePower);
                    }
                    else
                    {
                        coefficientA = dotA * (unitA * InverseRoot(normalSquaredA));
                    }
                }
            }
            else
            {
                Vector256<float> nXA = Vector256.Create(nxRow.Slice(x0, 8)), nYA = Vector256.Create(nyRow.Slice(x0, 8));
                Vector256<float> inverseA = InverseRoot((nXA * nXA) + (nYA * nYA) + one);
                coefficientA = TSpecular.On
                    ? Power(Vector256.MaxNative(((nXA * hx) + (nYA * hy) + hz) * inverseA, zero), shinePower)
                    : ((nXA * dirX) + (nYA * dirY) + dirZ) * inverseA;
            }

            if (gray)
            {
                // A gray light: the three channels are one value, and a shine's alpha is that value too.
                rA = Vector256.MinNative(Vector256.MaxNative(coefficientA * rA, zero), one);
                gA = rA;
                bA = rA;
            }
            else
            {
                rA = Vector256.MinNative(Vector256.MaxNative(coefficientA * rA, zero), one);
                gA = Vector256.MinNative(Vector256.MaxNative(coefficientA * gA, zero), one);
                bA = Vector256.MinNative(Vector256.MaxNative(coefficientA * bA, zero), one);
            }

            Vector256<float> aA = TSpecular.On ? (gray ? rA : Vector256.MaxNative(Vector256.MaxNative(rA, gA), bA)) : one;
            Put(x0, width - x0, rA, gA, bA, aA, lanes, map, bytes, bgr, toBytes, gray);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Put(int x0, int count, Vector256<float> r, Vector256<float> g, Vector256<float> b, Vector256<float> a, Span<float> lanes, Span<float> map, Span<byte> bytes, bool bgr, bool toBytes, bool gray)
        {
            if (toBytes)
            {
                StoreBytes(bytes, x0, count, bgr ? b : r, g, bgr ? r : b, a, !TSpecular.On, gray);
                return;
            }

            r.CopyTo(lanes);
            g.CopyTo(lanes[8..]);
            b.CopyTo(lanes[(2 * 8)..]);
            a.CopyTo(lanes[(3 * 8)..]);
            Span<float> target = map.Slice(x0 * 4, count * 4);
            for (int i = 0; i < count; i++)
            {
                target[i * 4] = lanes[i];
                target[(i * 4) + 1] = lanes[8 + i];
                target[(i * 4) + 2] = lanes[(2 * 8) + i];
                target[(i * 4) + 3] = lanes[(3 * 8) + i];
            }
        }
    }

    /// <summary><see cref="Shade8"/> four pixels at a time, for Arm64 and x86 without AVX2: the same arithmetic in each lane.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Shade4<TPositional, TSpot, TSpecular>(int y, ReadOnlySpan<float> heights, ReadOnlySpan<float> nxRow, ReadOnlySpan<float> nyRow, Span<float> map, Span<byte> bytes, bool bgr, Exponent spotPower, Exponent shinePower)
        where TPositional : struct, IFlag
        where TSpot : struct, IFlag
        where TSpecular : struct, IFlag
    {
        int width = map.Length / 4;
        bool toBytes = !bytes.IsEmpty, gray = _color.X == _color.Y && _color.Y == _color.Z;
        Vector128<float> one = Vector128<float>.One, zero = Vector128<float>.Zero, two = Vector128.Create(2f);
        Vector128<float> scale = Vector128.Create(_scale);
        Vector128<float> colorR = Vector128.Create(_color.X), colorG = Vector128.Create(_color.Y), colorB = Vector128.Create(_color.Z);

        // A positional light: lx falls by one a pixel along the row, ly is the row's.
        Vector128<float> lxStart = Vector128.Create(_position.X) - Vector128.Create(0.5f, 1.5f, 2.5f, 3.5f);
        float rowLy = _position.Y - (y + 0.5f);
        Vector128<float> ly = Vector128.Create(rowLy), lySquared = Vector128.Create(rowLy * rowLy), lightZ = Vector128.Create(_position.Z);
        Vector128<float> dirX = Vector128.Create(_direction.X), dirY = Vector128.Create(_direction.Y), dirZ = Vector128.Create(_direction.Z);
        Vector128<float> cone = Vector128.Create(_cosCone), coneSoft = Vector128.Create(_cosCone + ConeSoftness), softness = Vector128.Create(1 / ConeSoftness);

        // A distant light: L, and the half vector L + (0, 0, 1) normalised.
        Vector3 half = _direction + Vector3.UnitZ;
        half = half == Vector3.Zero ? Vector3.Zero : Vector3.Normalize(half);
        Vector128<float> hx = Vector128.Create(half.X), hy = Vector128.Create(half.Y), hz = Vector128.Create(half.Z);
        Span<float> lanes = stackalloc float[4 * 4];
        int x0 = 0;
        for (; x0 + 4 < width; x0 += 2 * 4)
        {
            // The first block.
            Vector128<float> rA = colorR, gA = colorG, bA = colorB, coefficientA = zero;
            if (TPositional.On)
            {
                Vector128<float> lxA = lxStart - Vector128.Create((float)(x0));
                Vector128<float> lzA = lightZ - (scale * Vector128.Create(heights.Slice(x0, 4)));
                Vector128<float> squaredA = (lxA * lxA) + lySquared + (lzA * lzA);
                Vector128<float> positiveA = Vector128.GreaterThan(squaredA, zero);
                Vector128<float> unitA = Vector128.ConditionalSelect(positiveA, InverseRoot(squaredA), zero);
                bool litA = true;
                if (TSpot.On)
                {
                    // A block wholly outside the cone is black: the normal and the shine are not needed.
                    Vector128<float> cosAngleA = -(((lxA * dirX) + (ly * dirY) + (lzA * dirZ)) * unitA);
                    litA = !Vector128.LessThanAll(cosAngleA, cone);
                    if (litA)
                    {
                        Vector128<float> spotA = Power(cosAngleA, spotPower);
                        spotA = Vector128.ConditionalSelect(Vector128.LessThan(cosAngleA, coneSoft), spotA * ((cosAngleA - cone) * softness), spotA);
                        spotA = Vector128.ConditionalSelect(Vector128.LessThan(cosAngleA, cone), zero, spotA);
                        rA *= spotA;
                        gA *= spotA;
                        bA *= spotA;
                    }
                }

                if (litA)
                {
                    Vector128<float> nXA = Vector128.Create(nxRow.Slice(x0, 4)), nYA = Vector128.Create(nyRow.Slice(x0, 4));
                    Vector128<float> normalSquaredA = (nXA * nXA) + (nYA * nYA) + one;
                    Vector128<float> dotA = (nXA * lxA) + (nYA * ly) + lzA;
                    if (TSpecular.On)
                    {
                        // With the raw normal N·H is (N · L/|L| + 1) / (|N| |H|): one inverse root of |N|² |H|². |H|² is 1 where L is zero (H is then (0, 0, 1)).
                        Vector128<float> halfSquaredA = Vector128.ConditionalSelect(positiveA, two + (two * (lzA * unitA)), one);
                        Vector128<float> productA = normalSquaredA * halfSquaredA;
                        Vector128<float> halfUnitA = Vector128.ConditionalSelect(Vector128.GreaterThan(productA, zero), InverseRoot(productA), zero);
                        coefficientA = Power(Vector128.MaxNative(((dotA * unitA) + one) * halfUnitA, zero), shinePower);
                    }
                    else
                    {
                        coefficientA = dotA * (unitA * InverseRoot(normalSquaredA));
                    }
                }
            }
            else
            {
                Vector128<float> nXA = Vector128.Create(nxRow.Slice(x0, 4)), nYA = Vector128.Create(nyRow.Slice(x0, 4));
                Vector128<float> inverseA = InverseRoot((nXA * nXA) + (nYA * nYA) + one);
                coefficientA = TSpecular.On
                    ? Power(Vector128.MaxNative(((nXA * hx) + (nYA * hy) + hz) * inverseA, zero), shinePower)
                    : ((nXA * dirX) + (nYA * dirY) + dirZ) * inverseA;
            }

            if (gray)
            {
                // A gray light: the three channels are one value, and a shine's alpha is that value too.
                rA = Vector128.MinNative(Vector128.MaxNative(coefficientA * rA, zero), one);
                gA = rA;
                bA = rA;
            }
            else
            {
                rA = Vector128.MinNative(Vector128.MaxNative(coefficientA * rA, zero), one);
                gA = Vector128.MinNative(Vector128.MaxNative(coefficientA * gA, zero), one);
                bA = Vector128.MinNative(Vector128.MaxNative(coefficientA * bA, zero), one);
            }

            Vector128<float> aA = TSpecular.On ? (gray ? rA : Vector128.MaxNative(Vector128.MaxNative(rA, gA), bA)) : one;
            // The second block, independent of the first.
            Vector128<float> rB = colorR, gB = colorG, bB = colorB, coefficientB = zero;
            if (TPositional.On)
            {
                Vector128<float> lxB = lxStart - Vector128.Create((float)(x0 + 4));
                Vector128<float> lzB = lightZ - (scale * Vector128.Create(heights.Slice(x0 + 4, 4)));
                Vector128<float> squaredB = (lxB * lxB) + lySquared + (lzB * lzB);
                Vector128<float> positiveB = Vector128.GreaterThan(squaredB, zero);
                Vector128<float> unitB = Vector128.ConditionalSelect(positiveB, InverseRoot(squaredB), zero);
                bool litB = true;
                if (TSpot.On)
                {
                    // A block wholly outside the cone is black: the normal and the shine are not needed.
                    Vector128<float> cosAngleB = -(((lxB * dirX) + (ly * dirY) + (lzB * dirZ)) * unitB);
                    litB = !Vector128.LessThanAll(cosAngleB, cone);
                    if (litB)
                    {
                        Vector128<float> spotB = Power(cosAngleB, spotPower);
                        spotB = Vector128.ConditionalSelect(Vector128.LessThan(cosAngleB, coneSoft), spotB * ((cosAngleB - cone) * softness), spotB);
                        spotB = Vector128.ConditionalSelect(Vector128.LessThan(cosAngleB, cone), zero, spotB);
                        rB *= spotB;
                        gB *= spotB;
                        bB *= spotB;
                    }
                }

                if (litB)
                {
                    Vector128<float> nXB = Vector128.Create(nxRow.Slice(x0 + 4, 4)), nYB = Vector128.Create(nyRow.Slice(x0 + 4, 4));
                    Vector128<float> normalSquaredB = (nXB * nXB) + (nYB * nYB) + one;
                    Vector128<float> dotB = (nXB * lxB) + (nYB * ly) + lzB;
                    if (TSpecular.On)
                    {
                        // With the raw normal N·H is (N · L/|L| + 1) / (|N| |H|): one inverse root of |N|² |H|². |H|² is 1 where L is zero (H is then (0, 0, 1)).
                        Vector128<float> halfSquaredB = Vector128.ConditionalSelect(positiveB, two + (two * (lzB * unitB)), one);
                        Vector128<float> productB = normalSquaredB * halfSquaredB;
                        Vector128<float> halfUnitB = Vector128.ConditionalSelect(Vector128.GreaterThan(productB, zero), InverseRoot(productB), zero);
                        coefficientB = Power(Vector128.MaxNative(((dotB * unitB) + one) * halfUnitB, zero), shinePower);
                    }
                    else
                    {
                        coefficientB = dotB * (unitB * InverseRoot(normalSquaredB));
                    }
                }
            }
            else
            {
                Vector128<float> nXB = Vector128.Create(nxRow.Slice(x0 + 4, 4)), nYB = Vector128.Create(nyRow.Slice(x0 + 4, 4));
                Vector128<float> inverseB = InverseRoot((nXB * nXB) + (nYB * nYB) + one);
                coefficientB = TSpecular.On
                    ? Power(Vector128.MaxNative(((nXB * hx) + (nYB * hy) + hz) * inverseB, zero), shinePower)
                    : ((nXB * dirX) + (nYB * dirY) + dirZ) * inverseB;
            }

            if (gray)
            {
                // A gray light: the three channels are one value, and a shine's alpha is that value too.
                rB = Vector128.MinNative(Vector128.MaxNative(coefficientB * rB, zero), one);
                gB = rB;
                bB = rB;
            }
            else
            {
                rB = Vector128.MinNative(Vector128.MaxNative(coefficientB * rB, zero), one);
                gB = Vector128.MinNative(Vector128.MaxNative(coefficientB * gB, zero), one);
                bB = Vector128.MinNative(Vector128.MaxNative(coefficientB * bB, zero), one);
            }

            Vector128<float> aB = TSpecular.On ? (gray ? rB : Vector128.MaxNative(Vector128.MaxNative(rB, gB), bB)) : one;
            Put(x0, Math.Min(4, width - x0), rA, gA, bA, aA, lanes, map, bytes, bgr, toBytes, gray);
            Put(x0 + 4, Math.Min(4, width - x0 - 4), rB, gB, bB, aB, lanes, map, bytes, bgr, toBytes, gray);
        }

        if (x0 < width)
        {
            // The first block.
            Vector128<float> rA = colorR, gA = colorG, bA = colorB, coefficientA = zero;
            if (TPositional.On)
            {
                Vector128<float> lxA = lxStart - Vector128.Create((float)(x0));
                Vector128<float> lzA = lightZ - (scale * Vector128.Create(heights.Slice(x0, 4)));
                Vector128<float> squaredA = (lxA * lxA) + lySquared + (lzA * lzA);
                Vector128<float> positiveA = Vector128.GreaterThan(squaredA, zero);
                Vector128<float> unitA = Vector128.ConditionalSelect(positiveA, InverseRoot(squaredA), zero);
                bool litA = true;
                if (TSpot.On)
                {
                    // A block wholly outside the cone is black: the normal and the shine are not needed.
                    Vector128<float> cosAngleA = -(((lxA * dirX) + (ly * dirY) + (lzA * dirZ)) * unitA);
                    litA = !Vector128.LessThanAll(cosAngleA, cone);
                    if (litA)
                    {
                        Vector128<float> spotA = Power(cosAngleA, spotPower);
                        spotA = Vector128.ConditionalSelect(Vector128.LessThan(cosAngleA, coneSoft), spotA * ((cosAngleA - cone) * softness), spotA);
                        spotA = Vector128.ConditionalSelect(Vector128.LessThan(cosAngleA, cone), zero, spotA);
                        rA *= spotA;
                        gA *= spotA;
                        bA *= spotA;
                    }
                }

                if (litA)
                {
                    Vector128<float> nXA = Vector128.Create(nxRow.Slice(x0, 4)), nYA = Vector128.Create(nyRow.Slice(x0, 4));
                    Vector128<float> normalSquaredA = (nXA * nXA) + (nYA * nYA) + one;
                    Vector128<float> dotA = (nXA * lxA) + (nYA * ly) + lzA;
                    if (TSpecular.On)
                    {
                        // With the raw normal N·H is (N · L/|L| + 1) / (|N| |H|): one inverse root of |N|² |H|². |H|² is 1 where L is zero (H is then (0, 0, 1)).
                        Vector128<float> halfSquaredA = Vector128.ConditionalSelect(positiveA, two + (two * (lzA * unitA)), one);
                        Vector128<float> productA = normalSquaredA * halfSquaredA;
                        Vector128<float> halfUnitA = Vector128.ConditionalSelect(Vector128.GreaterThan(productA, zero), InverseRoot(productA), zero);
                        coefficientA = Power(Vector128.MaxNative(((dotA * unitA) + one) * halfUnitA, zero), shinePower);
                    }
                    else
                    {
                        coefficientA = dotA * (unitA * InverseRoot(normalSquaredA));
                    }
                }
            }
            else
            {
                Vector128<float> nXA = Vector128.Create(nxRow.Slice(x0, 4)), nYA = Vector128.Create(nyRow.Slice(x0, 4));
                Vector128<float> inverseA = InverseRoot((nXA * nXA) + (nYA * nYA) + one);
                coefficientA = TSpecular.On
                    ? Power(Vector128.MaxNative(((nXA * hx) + (nYA * hy) + hz) * inverseA, zero), shinePower)
                    : ((nXA * dirX) + (nYA * dirY) + dirZ) * inverseA;
            }

            if (gray)
            {
                // A gray light: the three channels are one value, and a shine's alpha is that value too.
                rA = Vector128.MinNative(Vector128.MaxNative(coefficientA * rA, zero), one);
                gA = rA;
                bA = rA;
            }
            else
            {
                rA = Vector128.MinNative(Vector128.MaxNative(coefficientA * rA, zero), one);
                gA = Vector128.MinNative(Vector128.MaxNative(coefficientA * gA, zero), one);
                bA = Vector128.MinNative(Vector128.MaxNative(coefficientA * bA, zero), one);
            }

            Vector128<float> aA = TSpecular.On ? (gray ? rA : Vector128.MaxNative(Vector128.MaxNative(rA, gA), bA)) : one;
            Put(x0, width - x0, rA, gA, bA, aA, lanes, map, bytes, bgr, toBytes, gray);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Put(int x0, int count, Vector128<float> r, Vector128<float> g, Vector128<float> b, Vector128<float> a, Span<float> lanes, Span<float> map, Span<byte> bytes, bool bgr, bool toBytes, bool gray)
        {
            if (toBytes)
            {
                StoreBytes(bytes, x0, count, bgr ? b : r, g, bgr ? r : b, a, !TSpecular.On, gray);
                return;
            }

            r.CopyTo(lanes);
            g.CopyTo(lanes[4..]);
            b.CopyTo(lanes[(2 * 4)..]);
            a.CopyTo(lanes[(3 * 4)..]);
            Span<float> target = map.Slice(x0 * 4, count * 4);
            for (int i = 0; i < count; i++)
            {
                target[i * 4] = lanes[i];
                target[(i * 4) + 1] = lanes[4 + i];
                target[(i * 4) + 2] = lanes[(2 * 4) + i];
                target[(i * 4) + 3] = lanes[(3 * 4) + i];
            }
        }
    }

    /// <summary>
    /// An exponent of the spot light's cone or of the shine. A whole number up to 1,024 raises by repeated squaring, a handful of
    /// multiplications; any other goes through 2^(e log2 x) (<see cref="Power(Vector256{float}, Exponent)"/>).
    /// </summary>
    internal readonly struct Exponent
    {
        internal Exponent(float value)
        {
            Value = value;
            Whole = value is >= 0 and <= 1024 && value == MathF.Floor(value) ? (int)value : -1;
        }

        /// <summary>Gets the exponent.</summary>
        internal float Value { get; }

        /// <summary>Gets the exponent as a whole number, or −1 when it is not one.</summary>
        internal int Whole { get; }
    }

    // 2 / (k ln 2) for k = 1, 3, 5, 7: log2 m = (2 / ln 2) atanh t with t = (m − 1) / (m + 1), as a series in t.
    private const float Log2C1 = 2.8853900817779268f;
    private const float Log2C3 = 0.9617966939259756f;
    private const float Log2C5 = 0.5770780163555854f;
    private const float Log2C7 = 0.4121985831111324f;
    private const float Ln2 = 0.6931471805599453f;

    /// <summary>
    /// x^e for each lane, x clamped to 0..1; 0^e is 0 (1 when e is 0). Whole exponents multiply; others take log2 from the
    /// float's exponent bits and an atanh series on the mantissa folded into [√½, √2] (|t| ≤ 0.172, error under 1e-7), and
    /// 2^f from its Taylor series on f in [−½, ½] (error about 1e-7): far inside a hundredth of a level.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Power(Vector256<float> x, Exponent e)
    {
        Vector256<float> zero = Vector256<float>.Zero, one = Vector256<float>.One;
        x = Vector256.MinNative(Vector256.MaxNative(x, zero), one);
        int n = e.Whole;
        if (n >= 0)
        {
            Vector256<float> result = one;
            while (n != 0)
            {
                if ((n & 1) != 0)
                {
                    result *= x;
                }

                n >>= 1;
                if (n != 0)
                {
                    x *= x;
                }
            }

            return result;
        }

        Vector256<int> bits = x.AsInt32();
        Vector256<float> m = ((bits & Vector256.Create(0x007FFFFF)) | Vector256.Create(0x3F800000)).AsSingle();
        Vector256<float> big = Vector256.GreaterThan(m, Vector256.Create(1.41421356f));
        m = Vector256.ConditionalSelect(big, m * 0.5f, m);
        Vector256<float> k = Vector256.ConvertToSingle((bits >>> 23) - Vector256.Create(127)) + (big & one);
        Vector256<float> t = (m - one) / (m + one), t2 = t * t;
        Vector256<float> log2 = k + (t * (Vector256.Create(Log2C1) + (t2 * (Vector256.Create(Log2C3) + (t2 * (Vector256.Create(Log2C5) + (t2 * Vector256.Create(Log2C7))))))));
        Vector256<float> y = Vector256.MaxNative(log2 * e.Value, Vector256.Create(-126f));
        Vector256<float> whole = Vector256.Floor(y + Vector256.Create(0.5f));
        Vector256<float> g = (y - whole) * Ln2;
        Vector256<float> p = Vector256.Create(1f / 720);
        p = Vector256.Create(1f / 120) + (g * p);
        p = Vector256.Create(1f / 24) + (g * p);
        p = Vector256.Create(1f / 6) + (g * p);
        p = Vector256.Create(0.5f) + (g * p);
        p = one + (g * p);
        p = one + (g * p);
        Vector256<float> scale = ((Vector256.ConvertToInt32Native(whole) + Vector256.Create(127)) << 23).AsSingle();
        return Vector256.ConditionalSelect(Vector256.GreaterThan(x, zero), p * scale, zero);
    }

    /// <summary>1 / √x for each lane: the hardware's estimate refined by one Newton step where there is one, else exactly.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> InverseRoot(Vector256<float> x)
    {
        if (!Avx.IsSupported)
        {
            return Vector256<float>.One / Vector256.Sqrt(x);
        }

        Vector256<float> r = Avx.ReciprocalSqrt(x);
        return r * (Vector256.Create(1.5f) - (Vector256.Create(0.5f) * x * r * r));
    }

    /// <summary>
    /// Stores <paramref name="count"/> lit pixels from column <paramref name="x0"/> as four-byte pixels, the channels in the order
    /// given: premultiplied channels divided by alpha (a diffuse map's alpha is 1), clamped and rounded as the float store does.
    /// Under a <paramref name="gray"/> light a shine's channels all equal its alpha, so they store as 255 where alpha is above 0.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreBytes(Span<byte> bytes, int x0, int count, Vector256<float> c0, Vector256<float> c1, Vector256<float> c2, Vector256<float> a, bool opaque, bool gray)
    {
        Vector256<float> zero = Vector256<float>.Zero, one = Vector256<float>.One, scale = Vector256.Create(255f), half = Vector256.Create(0.5f);
        Vector256<int> pixel;
        if (opaque)
        {
            // A diffuse map is opaque: its colors are stored as they are, clamped.
            pixel = Vector256.Create(255 << 24);
            pixel |= Vector256.ConvertToInt32Native((Vector256.MinNative(Vector256.MaxNative(c0, zero), one) * scale) + half);
            pixel |= Vector256.ConvertToInt32Native((Vector256.MinNative(Vector256.MaxNative(c1, zero), one) * scale) + half) << 8;
            pixel |= Vector256.ConvertToInt32Native((Vector256.MinNative(Vector256.MaxNative(c2, zero), one) * scale) + half) << 16;
        }
        else if (gray)
        {
            // The three colors equal alpha, so each divides out to 1 wherever alpha is above 0.
            pixel = Vector256.ConvertToInt32Native((Vector256.MinNative(Vector256.MaxNative(a, zero), one) * scale) + half) << 24;
            pixel |= Vector256.GreaterThan(a, zero).AsInt32() & Vector256.Create(0x00FFFFFF);
        }
        else
        {
            // One division for the three colors.
            Vector256<float> positive = Vector256.GreaterThan(a, zero), inverse = one / a;
            pixel = Vector256.ConvertToInt32Native((Vector256.MinNative(Vector256.MaxNative(a, zero), one) * scale) + half) << 24;
            pixel |= Channel(c0, inverse, positive);
            pixel |= Channel(c1, inverse, positive) << 8;
            pixel |= Channel(c2, inverse, positive) << 16;
        }

        Span<uint> to = MemoryMarshal.Cast<byte, uint>(bytes).Slice(x0, count);
        if (count == 8)
        {
            pixel.AsUInt32().CopyTo(to);
            return;
        }

        for (int i = 0; i < count; i++)
        {
            to[i] = pixel.AsUInt32()[i];
        }

        static Vector256<int> Channel(Vector256<float> c, Vector256<float> inverse, Vector256<float> positive)
        {
            Vector256<float> v = Vector256.ConditionalSelect(positive, Vector256.MinNative(Vector256.MaxNative(c * inverse, Vector256<float>.Zero), Vector256<float>.One), Vector256<float>.Zero);
            return Vector256.ConvertToInt32Native((v * Vector256.Create(255f)) + Vector256.Create(0.5f));
        }
    }

    /// <summary><see cref="Power(Vector256{float}, Exponent)"/> on four lanes, with the same arithmetic.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Power(Vector128<float> x, Exponent e)
    {
        Vector128<float> zero = Vector128<float>.Zero, one = Vector128<float>.One;
        x = Vector128.MinNative(Vector128.MaxNative(x, zero), one);
        int n = e.Whole;
        if (n >= 0)
        {
            Vector128<float> result = one;
            while (n != 0)
            {
                if ((n & 1) != 0)
                {
                    result *= x;
                }

                n >>= 1;
                if (n != 0)
                {
                    x *= x;
                }
            }

            return result;
        }

        Vector128<int> bits = x.AsInt32();
        Vector128<float> m = ((bits & Vector128.Create(0x007FFFFF)) | Vector128.Create(0x3F800000)).AsSingle();
        Vector128<float> big = Vector128.GreaterThan(m, Vector128.Create(1.41421356f));
        m = Vector128.ConditionalSelect(big, m * 0.5f, m);
        Vector128<float> k = Vector128.ConvertToSingle((bits >>> 23) - Vector128.Create(127)) + (big & one);
        Vector128<float> t = (m - one) / (m + one), t2 = t * t;
        Vector128<float> log2 = k + (t * (Vector128.Create(Log2C1) + (t2 * (Vector128.Create(Log2C3) + (t2 * (Vector128.Create(Log2C5) + (t2 * Vector128.Create(Log2C7))))))));
        Vector128<float> y = Vector128.MaxNative(log2 * e.Value, Vector128.Create(-126f));
        Vector128<float> whole = Vector128.Floor(y + Vector128.Create(0.5f));
        Vector128<float> g = (y - whole) * Ln2;
        Vector128<float> p = Vector128.Create(1f / 720);
        p = Vector128.Create(1f / 120) + (g * p);
        p = Vector128.Create(1f / 24) + (g * p);
        p = Vector128.Create(1f / 6) + (g * p);
        p = Vector128.Create(0.5f) + (g * p);
        p = one + (g * p);
        p = one + (g * p);
        Vector128<float> scale = ((Vector128.ConvertToInt32Native(whole) + Vector128.Create(127)) << 23).AsSingle();
        return Vector128.ConditionalSelect(Vector128.GreaterThan(x, zero), p * scale, zero);
    }

    /// <summary>1 / √x for each lane: the hardware's estimate refined by one Newton step where there is one, else exactly.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> InverseRoot(Vector128<float> x)
    {
        if (!Avx.IsSupported)
        {
            return Vector128<float>.One / Vector128.Sqrt(x);
        }

        // The 128-bit form of the same estimate, so each lane matches the 256-bit kernel's.
        Vector128<float> r = Sse.ReciprocalSqrt(x);
        return r * (Vector128.Create(1.5f) - (Vector128.Create(0.5f) * x * r * r));
    }

    /// <summary>
    /// Stores <paramref name="count"/> lit pixels from column <paramref name="x0"/> as four-byte pixels, the channels in the order
    /// given: premultiplied channels divided by alpha (a diffuse map's alpha is 1), clamped and rounded as the float store does.
    /// Under a <paramref name="gray"/> light a shine's channels all equal its alpha, so they store as 255 where alpha is above 0.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreBytes(Span<byte> bytes, int x0, int count, Vector128<float> c0, Vector128<float> c1, Vector128<float> c2, Vector128<float> a, bool opaque, bool gray)
    {
        Vector128<float> zero = Vector128<float>.Zero, one = Vector128<float>.One, scale = Vector128.Create(255f), half = Vector128.Create(0.5f);
        Vector128<int> pixel;
        if (opaque)
        {
            // A diffuse map is opaque: its colors are stored as they are, clamped.
            pixel = Vector128.Create(255 << 24);
            pixel |= Vector128.ConvertToInt32Native((Vector128.MinNative(Vector128.MaxNative(c0, zero), one) * scale) + half);
            pixel |= Vector128.ConvertToInt32Native((Vector128.MinNative(Vector128.MaxNative(c1, zero), one) * scale) + half) << 8;
            pixel |= Vector128.ConvertToInt32Native((Vector128.MinNative(Vector128.MaxNative(c2, zero), one) * scale) + half) << 16;
        }
        else if (gray)
        {
            // The three colors equal alpha, so each divides out to 1 wherever alpha is above 0.
            pixel = Vector128.ConvertToInt32Native((Vector128.MinNative(Vector128.MaxNative(a, zero), one) * scale) + half) << 24;
            pixel |= Vector128.GreaterThan(a, zero).AsInt32() & Vector128.Create(0x00FFFFFF);
        }
        else
        {
            // One division for the three colors.
            Vector128<float> positive = Vector128.GreaterThan(a, zero), inverse = one / a;
            pixel = Vector128.ConvertToInt32Native((Vector128.MinNative(Vector128.MaxNative(a, zero), one) * scale) + half) << 24;
            pixel |= Channel(c0, inverse, positive);
            pixel |= Channel(c1, inverse, positive) << 8;
            pixel |= Channel(c2, inverse, positive) << 16;
        }

        Span<uint> to = MemoryMarshal.Cast<byte, uint>(bytes).Slice(x0, count);
        if (count == 4)
        {
            pixel.AsUInt32().CopyTo(to);
            return;
        }

        for (int i = 0; i < count; i++)
        {
            to[i] = pixel.AsUInt32()[i];
        }

        static Vector128<int> Channel(Vector128<float> c, Vector128<float> inverse, Vector128<float> positive)
        {
            Vector128<float> v = Vector128.ConditionalSelect(positive, Vector128.MinNative(Vector128.MaxNative(c * inverse, Vector128<float>.Zero), Vector128<float>.One), Vector128<float>.Zero);
            return Vector128.ConvertToInt32Native((v * Vector128.Create(255f)) + Vector128.Create(0.5f));
        }
    }
}
