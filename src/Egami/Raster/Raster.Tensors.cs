using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

using Egami.Operations;
using Egami.Pixels;

namespace Egami;

/// <summary>Pixels to and from the float tensors of machine learning models.</summary>
public abstract partial class Raster
{
    /// <summary>
    /// Writes one frame's pixels to <paramref name="destination"/> as a model's input: each value is
    /// <c>(v × Scale − Mean[c]) / Std[c]</c>, where v is the stored value on the pixel type's own 0 to 1 scale.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The stored values go out as they are, with no color conversion: convert a picture in another color space first, with
    /// <see cref="Formats.ReaderOptions.ConvertColorTo"/> or <see cref="RasterOps.ConvertColor"/>. Premultiplied pixels are
    /// unpremultiplied first. A gray raster asked for color channels repeats its gray value.
    /// </para>
    /// <para>
    /// Scale, mean and standard deviation are folded into one multiply-add per value, so a result can differ from the same
    /// formula computed step by step in float by about one unit in the last place.
    /// </para>
    /// </remarks>
    /// <param name="destination">Where to write. Its length must be exactly <see cref="TensorOptions.LengthFor"/> of this raster's size.</param>
    /// <param name="options">The layout, channels and normalization, or <see langword="null"/> for <see cref="TensorOptions.Default"/>.</param>
    /// <param name="frame">The frame.</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> has the wrong length, or <paramref name="options"/> holds a value the formula cannot use.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frame"/> is outside the raster.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tensors.cs" region="classify"/>
    /// </example>
    public void CopyToTensor(Span<float> destination, TensorOptions? options = null, int frame = 0)
    {
        ExportTensor(destination, options ?? TensorOptions.Default, frame, PixelKernels.HardwareBits);
    }

    /// <summary>
    /// Writes one frame's pixels to <paramref name="destination"/> as 16-bit floats, for half-precision models. The values are
    /// those of <see cref="CopyToTensor(Span{float}, TensorOptions?, int)"/>, rounded to the nearest <see cref="Half"/>.
    /// </summary>
    /// <param name="destination">Where to write. Its length must be exactly <see cref="TensorOptions.LengthFor"/> of this raster's size.</param>
    /// <param name="options">The layout, channels and normalization, or <see langword="null"/> for <see cref="TensorOptions.Default"/>.</param>
    /// <param name="frame">The frame.</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> has the wrong length, or <paramref name="options"/> holds a value the formula cannot use.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frame"/> is outside the raster.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tensors.cs" region="half"/>
    /// </example>
    public void CopyToTensor(Span<Half> destination, TensorOptions? options = null, int frame = 0)
    {
        ExportTensor(destination, options ?? TensorOptions.Default, frame, PixelKernels.HardwareBits);
    }

    /// <summary>
    /// Writes the first frame of every image of <paramref name="batch"/> to <paramref name="destination"/>, one after another
    /// (N×C×H×W or N×H×W×C), as <see cref="CopyToTensor(Span{float}, TensorOptions?, int)"/> writes one.
    /// </summary>
    /// <param name="batch">The images, all of one size. Their pixel types may differ.</param>
    /// <param name="destination">Where to write. Its length must be exactly the number of images × <see cref="TensorOptions.LengthFor"/> of their size.</param>
    /// <param name="options">The layout, channels and normalization, or <see langword="null"/> for <see cref="TensorOptions.Default"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="batch"/> or one of its images is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The batch is empty, its images differ in size, <paramref name="destination"/> has the wrong length, or
    /// <paramref name="options"/> holds a value the formula cannot use.
    /// </exception>
    /// <exception cref="ObjectDisposedException">A raster has been disposed.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tensors.cs" region="batch"/>
    /// </example>
    public static void CopyToTensor(IReadOnlyList<Raster> batch, Span<float> destination, TensorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(batch);
        options ??= TensorOptions.Default;
        if (batch.Count == 0)
        {
            throw new ArgumentException("The batch is empty.", nameof(batch));
        }

        options.Validate(nameof(options));
        for (int i = 0; i < batch.Count; i++)
        {
            Raster raster = batch[i] ?? throw new ArgumentNullException(nameof(batch), $"Image {i} of the batch is null.");
            if (raster.Width != batch[0].Width || raster.Height != batch[0].Height)
            {
                throw new ArgumentException(
                    $"Every image of a batch must have one size: image 0 is {batch[0].Width}×{batch[0].Height}, image {i} is {raster.Width}×{raster.Height}.",
                    nameof(batch));
            }
        }

        int width = batch[0].Width, height = batch[0].Height;
        int length = options.LengthFor(width, height);
        CheckTensorLength(destination.Length, (long)length * batch.Count, options, batch.Count, width, height, nameof(destination));
        for (int i = 0; i < batch.Count; i++)
        {
            batch[i].ExportTensor(destination.Slice(i * length, length), options, 0, PixelKernels.HardwareBits);
        }
    }

    /// <summary>
    /// Creates a raster from a model's output, undoing <paramref name="options"/>: each value is
    /// <c>v = (x × Std[c] + Mean[c]) / Scale</c> on the 0 to 1 scale, then converted as the pixel type converts it (integer types
    /// clamp and round, float types keep the value). The options that made a model's input give back the same 8-bit pixels.
    /// </summary>
    /// <remarks>One channel makes a gray picture; three an opaque one; four keep the fourth as alpha.</remarks>
    /// <typeparam name="TPixel">The pixel type of the result.</typeparam>
    /// <param name="source">The tensor of one image. Its length must be exactly <see cref="TensorOptions.LengthFor"/>.</param>
    /// <param name="width">The width in pixels, at least 1.</param>
    /// <param name="height">The height in pixels, at least 1.</param>
    /// <param name="options">The layout, channels and normalization, or <see langword="null"/> for <see cref="TensorOptions.Default"/>.</param>
    /// <param name="context">The context to allocate from, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The new raster. The caller must dispose it.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A size is less than 1.</exception>
    /// <exception cref="ArgumentException"><paramref name="source"/> has the wrong length, or <paramref name="options"/> holds a value the formula cannot use.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tensors.cs" region="upscale"/>
    /// </example>
    public static unsafe Raster<TPixel> FromTensor<TPixel>(ReadOnlySpan<float> source, int width, int height, TensorOptions? options = null, EgamiContext? context = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        options ??= TensorOptions.Default;
        options.Validate(nameof(options));
        int length = options.LengthFor(width, height);
        CheckTensorLength(source.Length, length, options, 1, width, height, nameof(source));
        context ??= EgamiContext.Default;

        int channels = options.ChannelCount;
        Vector4 multiply = default, add = Vector4.Zero;
        for (int c = 0; c < channels; c++)
        {
            multiply[c] = (float)(options.StdOf(c) / (double)options.Scale);
            add[c] = (float)(options.MeanOf(c) / (double)options.Scale);
        }

        Raster<TPixel> result = Create<TPixel>(width, height, context);
        try
        {
            fixed (float* values = source)
            {
                TensorImport<TPixel> import = new((nint)values, result, channels, options.Channels, options.Layout, multiply, add);
                if (RowRunner.IsSequential(height, (long)width * Unsafe.SizeOf<TPixel>(), context.MaxParallelism))
                {
                    import.Rows(0, height);
                }
                else
                {
                    RowRunner.Run(height, (long)width * Unsafe.SizeOf<TPixel>(), context.MaxParallelism, import.Rows, default);
                }
            }
        }
        catch
        {
            result.Dispose();
            throw;
        }

        return result;
    }

    /// <summary>
    /// Creates the class map of a segmentation model's output: each pixel holds the number of the class with the highest score,
    /// the lowest number winning a tie, as NumPy's argmax does (a NaN counts as the highest).
    /// </summary>
    /// <param name="scores">The scores of one image, classes × width × height values.</param>
    /// <param name="classes">The number of classes, 1 to 65536.</param>
    /// <param name="width">The width in pixels, at least 1.</param>
    /// <param name="height">The height in pixels, at least 1.</param>
    /// <param name="layout">Whether each class is a plane (<see cref="TensorLayout.Chw"/>) or each pixel's scores are together.</param>
    /// <param name="context">The context to allocate from, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>A <see cref="Gray8"/> raster for up to 256 classes, a <see cref="Gray16"/> one for more. The caller must dispose it.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A size or <paramref name="classes"/> is out of range.</exception>
    /// <exception cref="ArgumentException"><paramref name="scores"/> has the wrong length, or <paramref name="layout"/> is not defined.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tensors.cs" region="segment"/>
    /// </example>
    public static Raster FromClassScores(ReadOnlySpan<float> scores, int classes, int width, int height, TensorLayout layout = TensorLayout.Chw, EgamiContext? context = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(classes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(classes, 65536);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (!Enum.IsDefined(layout))
        {
            throw new ArgumentException($"The layout {layout} is not defined.", nameof(layout));
        }

        long length = (long)classes * width * height;
        if (scores.Length != length)
        {
            string shape = layout == TensorLayout.Chw ? $"1×{classes}×{height}×{width}" : $"1×{height}×{width}×{classes}";
            throw new ArgumentException($"scores holds {scores.Length} values; the shape {shape} takes {length}.", nameof(scores));
        }

        return classes <= 256
            ? ClassMap<Gray8>(scores, classes, width, height, layout, context)
            : ClassMap<Gray16>(scores, classes, width, height, layout, context);
    }

    private static unsafe Raster<TPixel> ClassMap<TPixel>(ReadOnlySpan<float> scores, int classes, int width, int height, TensorLayout layout, EgamiContext? context)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        context ??= EgamiContext.Default;
        Raster<TPixel> result = Create<TPixel>(width, height, context);
        try
        {
            fixed (float* values = scores)
            {
                ClassImport<TPixel> import = new((nint)values, result, classes, layout);
                long rowBytes = (long)width * classes * sizeof(float);
                if (RowRunner.IsSequential(height, rowBytes, context.MaxParallelism))
                {
                    import.Rows(0, height);
                }
                else
                {
                    RowRunner.Run(height, rowBytes, context.MaxParallelism, import.Rows, default);
                }
            }
        }
        catch
        {
            result.Dispose();
            throw;
        }

        return result;
    }

    private static void CheckTensorLength(int actual, long expected, TensorOptions options, int count, int width, int height, string paramName)
    {
        if (actual != expected)
        {
            throw new ArgumentException(
                $"{paramName} holds {actual} values; the shape {options.Shape(count, width, height)} ({options.Layout}) takes {expected}.",
                paramName);
        }
    }

    /// <summary>
    /// <see cref="CopyToTensor(Span{float}, TensorOptions?, int)"/> and its <see cref="Half"/> form, with the vector width the
    /// kernels may use, which tests set.
    /// </summary>
    internal unsafe void ExportTensor<TValue>(Span<TValue> destination, TensorOptions options, int frame, int vectorBits)
        where TValue : unmanaged
    {
        options.Validate(nameof(options));
        if ((uint)frame >= (uint)FrameCount)
        {
            throw new ArgumentOutOfRangeException(nameof(frame), frame, $"The raster has {FrameCount} frames.");
        }

        CheckTensorLength(destination.Length, options.LengthFor(Width, Height), options, 1, Width, Height, nameof(destination));

        // The pointer lets the rows run on several threads; the span stays fixed until they are done.
        fixed (TValue* values = destination)
        {
            nint target = (nint)values;
            bool half = typeof(TValue) == typeof(Half);
            switch (this)
            {
                case Raster<Rgba8> r:
                    Export<Rgba8, TensorU8x4, TensorU8x1>(r, frame, target, half, options, StoredOrder.Rgb, 255, vectorBits);
                    break;
                case Raster<Bgra8> r:
                    Export<Bgra8, TensorU8x4, TensorU8x1>(r, frame, target, half, options, StoredOrder.Bgr, 255, vectorBits);
                    break;
                case Raster<Rgb8> r:
                    Export<Rgb8, TensorU8x3, TensorU8x1>(r, frame, target, half, options, StoredOrder.Rgb, 255, vectorBits);
                    break;
                case Raster<Bgr8> r:
                    Export<Bgr8, TensorU8x3, TensorU8x1>(r, frame, target, half, options, StoredOrder.Bgr, 255, vectorBits);
                    break;
                case Raster<Gray8> r:
                    Export<Gray8, TensorU8x1, TensorU8x1>(r, frame, target, half, options, StoredOrder.Gray, 255, vectorBits);
                    break;
                case Raster<Rgba16> r:
                    Export<Rgba16, TensorU16x4, TensorU16x1>(r, frame, target, half, options, StoredOrder.Rgb, 65535, vectorBits);
                    break;
                case Raster<Rgb16> r:
                    Export<Rgb16, TensorU16x3, TensorU16x1>(r, frame, target, half, options, StoredOrder.Rgb, 65535, vectorBits);
                    break;
                case Raster<Gray16> r:
                    Export<Gray16, TensorU16x1, TensorU16x1>(r, frame, target, half, options, StoredOrder.Gray, 65535, vectorBits);
                    break;
                case Raster<RgbaF32> r:
                    Export<RgbaF32, TensorF32x4, TensorF32x1>(r, frame, target, half, options, StoredOrder.Rgb, 1, vectorBits);
                    break;
                case Raster<RgbF32> r:
                    Export<RgbF32, TensorF32x3, TensorF32x1>(r, frame, target, half, options, StoredOrder.Rgb, 1, vectorBits);
                    break;
                case Raster<GrayF32> r:
                    Export<GrayF32, TensorF32x1, TensorF32x1>(r, frame, target, half, options, StoredOrder.Gray, 1, vectorBits);
                    break;
                default:
                    ExportConverted(frame, target, half, options, vectorBits);
                    break;
            }
        }
    }

    private void Export<TPixel, TSource, TElement>(
        Raster<TPixel> raster, int frame, nint target, bool half, TensorOptions options, StoredOrder stored, float levels, int vectorBits)
        where TPixel : unmanaged, IPixelType<TPixel>
        where TSource : struct, ITensorSource
        where TElement : struct, ITensorSource
    {
        raster.ThrowIfDisposed();
        bool alpha = TSource.BytesPerPixel == 4 * TElement.BytesPerPixel;
        TensorPlan plan = TensorPlan.Create(options, stored, alpha, levels, TSource.BytesPerPixel / TElement.BytesPerPixel, Width, Height, half, vectorBits);
        long rowBytes = (long)Width * TSource.BytesPerPixel;
        if (RowRunner.IsSequential(Height, rowBytes, Context.MaxParallelism))
        {
            ExportRows<TPixel, TSource, TElement>(raster, frame, target, in plan, 0, Height);
        }
        else
        {
            ExportParallel<TPixel, TSource, TElement>(raster, frame, target, plan, rowBytes);
        }
    }

    // Apart from Export, so that the sequential path allocates no closure.
    private void ExportParallel<TPixel, TSource, TElement>(Raster<TPixel> raster, int frame, nint target, TensorPlan plan, long rowBytes)
        where TPixel : unmanaged, IPixelType<TPixel>
        where TSource : struct, ITensorSource
        where TElement : struct, ITensorSource
    {
        RowRunner.Run(Height, rowBytes, Context.MaxParallelism, (start, end) =>
            ExportRows<TPixel, TSource, TElement>(raster, frame, target, in plan, start, end), default);
    }

    private static void ExportRows<TPixel, TSource, TElement>(Raster<TPixel> raster, int frame, nint target, in TensorPlan plan, int start, int end)
        where TPixel : unmanaged, IPixelType<TPixel>
        where TSource : struct, ITensorSource
        where TElement : struct, ITensorSource
    {
        float[]? scratch = plan.Half ? ArrayPool<float>.Shared.Rent(plan.ScratchLength) : null;
        try
        {
            Frame<TPixel> pixels = raster.Frames[frame];
            for (int y = start; y < end; y++)
            {
                plan.WriteRow<TSource, TElement>(MemoryMarshal.AsBytes(pixels.Row(y)), y, target, scratch);
            }
        }
        finally
        {
            if (scratch is not null)
            {
                ArrayPool<float>.Shared.Return(scratch);
            }
        }
    }

    // Every other pixel type is read a row at a time as RgbaF32, which unpremultiplies and gives opaque alpha where there is none.
    private void ExportConverted(int frame, nint target, bool half, TensorOptions options, int vectorBits)
    {
        bool gray = Layout.ChannelOrder is PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha;
        TensorPlan plan = TensorPlan.Create(options, gray ? StoredOrder.Gray : StoredOrder.Rgb, alpha: true, 1, 4, Width, Height, half, vectorBits);
        long rowBytes = (long)Width * Math.Max(Layout.BytesPerPixel, 1);
        if (RowRunner.IsSequential(Height, rowBytes, Context.MaxParallelism))
        {
            ConvertedRows(frame, target, in plan, 0, Height);
        }
        else
        {
            ConvertedParallel(frame, target, plan, rowBytes);
        }
    }

    private void ConvertedParallel(int frame, nint target, TensorPlan plan, long rowBytes)
    {
        RowRunner.Run(Height, rowBytes, Context.MaxParallelism, (start, end) => ConvertedRows(frame, target, in plan, start, end), default);
    }

    private void ConvertedRows(int frame, nint target, in TensorPlan plan, int start, int end)
    {
        RgbaF32[] buffer = ArrayPool<RgbaF32>.Shared.Rent(Width);
        float[]? scratch = plan.Half ? ArrayPool<float>.Shared.Rent(plan.ScratchLength) : null;
        try
        {
            Span<RgbaF32> row = buffer.AsSpan(0, Width);
            for (int y = start; y < end; y++)
            {
                ReadFrameRow(frame, y, 0, row);
                plan.WriteRow<TensorF32x4, TensorF32x1>(MemoryMarshal.AsBytes(row), y, target, scratch);
            }
        }
        finally
        {
            ArrayPool<RgbaF32>.Shared.Return(buffer);
            if (scratch is not null)
            {
                ArrayPool<float>.Shared.Return(scratch);
            }
        }
    }

    /// <summary>The order a fast-path pixel stores its channels in; alpha, when there is one, comes last.</summary>
    private enum StoredOrder
    {
        Rgb,
        Bgr,
        Gray,
    }

    /// <summary>Where each output channel comes from and what multiply-add it takes, for one export.</summary>
    private readonly struct TensorPlan
    {
        private readonly TensorLayout _layout;
        private readonly int _channels;
        private readonly int _width;
        private readonly int _height;
        private readonly int _vectorBits;
        private readonly Vector128<int> _order;
        private readonly Vector128<float> _a;
        private readonly Vector128<float> _b;
        private readonly Vector128<float> _weights;
        private readonly bool _gray;
        private readonly bool _flat;

        private TensorPlan(
            TensorLayout layout, int channels, int width, int height, bool half, int vectorBits, Vector128<int> order,
            Vector128<float> a, Vector128<float> b, Vector128<float> weights, bool gray, bool flat)
        {
            _layout = layout;
            _channels = channels;
            _width = width;
            _height = height;
            Half = half;
            _vectorBits = vectorBits;
            _order = order;
            _a = a;
            _b = b;
            _weights = weights;
            _gray = gray;
            _flat = flat;
        }

        /// <summary>Gets whether the destination holds <see cref="System.Half"/>s, written by way of a float row.</summary>
        public bool Half { get; }

        /// <summary>Gets the length of the float row a <see cref="System.Half"/> export needs.</summary>
        public int ScratchLength => _layout == TensorLayout.Hwc ? _width * _channels : _width;

        public static TensorPlan Create(
            TensorOptions options, StoredOrder stored, bool alpha, float levels, int storedChannels, int width, int height, bool half, int vectorBits)
        {
            int channels = options.ChannelCount;
            bool gray = options.Channels == TensorChannels.Gray && stored != StoredOrder.Gray;

            // A gray of color weighs the stored numbers: by 299, 587 and 114 for integers, which keeps the sum exact for 8-bit
            // pixels and is divided out in the multiply-add, and by the weights themselves for floats.
            Vector128<float> weights = default;
            double divide = levels;
            if (gray)
            {
                bool integer = levels != 1;
                float red = integer ? 299f : 0.299f, green = integer ? 587f : 0.587f, blue = integer ? 114f : 0.114f;
                weights = stored == StoredOrder.Rgb ? Vector128.Create(red, green, blue, 0f) : Vector128.Create(blue, green, red, 0f);
                divide = integer ? levels * 1000.0 : 1;
            }

            Vector128<int> order = default;
            Vector128<float> a = default, b = default;
            bool flat = channels == storedChannels;
            for (int c = 0; c < channels; c++)
            {
                // 0 red, 1 green, 2 blue, 3 alpha.
                int wanted = options.Channels switch
                {
                    TensorChannels.Bgr or TensorChannels.Bgra => c < 3 ? 2 - c : 3,
                    _ => c,
                };
                double mean = options.MeanOf(c), std = options.StdOf(c), scale = options.Scale;
                int from = stored switch
                {
                    _ when wanted == 3 => 3,
                    StoredOrder.Gray => 0,
                    StoredOrder.Bgr => 2 - wanted,
                    _ => wanted,
                };
                bool constant = wanted == 3 && !alpha;

                order = order.WithElement(c, from);
                a = a.WithElement(c, constant ? 0f : (float)(scale / (divide * std)));
                b = b.WithElement(c, constant ? (float)((scale - mean) / std) : (float)(-mean / std));
                flat &= !constant && from == c;
            }

            return new TensorPlan(options.Layout, channels, width, height, half, vectorBits, order, a, b, weights, gray, flat);
        }

        public unsafe void WriteRow<TSource, TElement>(ReadOnlySpan<byte> row, int y, nint target, float[]? scratch)
            where TSource : struct, ITensorSource
            where TElement : struct, ITensorSource
        {
            if (_layout == TensorLayout.Chw || _channels == 1)
            {
                nint plane = (nint)_width * _height;
                for (int c = 0; c < _channels; c++)
                {
                    nint offset = (c * plane) + ((nint)y * _width);
                    Span<float> values = scratch is null ? new Span<float>((float*)target + offset, _width) : scratch.AsSpan(0, _width);
                    float a = _a.GetElement(c), b = _b.GetElement(c);
                    if (_gray)
                    {
                        TensorKernels.Gray<TSource>(row, values, _weights, a, b, _vectorBits);
                    }
                    else if (a == 0)
                    {
                        values.Fill(b);
                    }
                    else
                    {
                        TensorKernels.Plane<TSource>(row, values, _order.GetElement(c), a, b, _vectorBits);
                    }

                    if (scratch is not null)
                    {
                        ToHalf(values, new Span<ushort>((ushort*)target + offset, _width));
                    }
                }

                return;
            }

            int length = _width * _channels;
            nint start = (nint)y * length;
            Span<float> pixels = scratch is null ? new Span<float>((float*)target + start, length) : scratch.AsSpan(0, length);
            if (_flat)
            {
                TensorKernels.Flat<TElement>(row, pixels, _channels, _a, _b, _vectorBits);
            }
            else
            {
                TensorKernels.Pixels<TSource>(row, pixels, _channels, _order, _a, _b, _vectorBits);
            }

            if (scratch is not null)
            {
                ToHalf(pixels, new Span<ushort>((ushort*)target + start, length));
            }
        }

        private void ToHalf(ReadOnlySpan<float> source, Span<ushort> destination)
        {
            int done = HalfKernels.ToHalf(MemoryMarshal.Cast<float, uint>(source), destination, _vectorBits);
            Span<Half> halves = MemoryMarshal.Cast<ushort, Half>(destination);
            for (int i = done; i < source.Length; i++)
            {
                halves[i] = (Half)source[i];
            }
        }
    }

    /// <summary>The rows of one <see cref="FromTensor{TPixel}"/>.</summary>
    private sealed class TensorImport<TPixel>(
        nint source, Raster<TPixel> target, int channels, TensorChannels order, TensorLayout layout, Vector4 multiply, Vector4 add)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        public unsafe void Rows(int start, int end)
        {
            float* values = (float*)source;
            int width = target.Width;
            nint plane = (nint)width * target.Height;
            nint step = layout == TensorLayout.Chw ? 1 : channels;
            nint channelStep = layout == TensorLayout.Chw ? plane : 1;
            bool bgr = order is TensorChannels.Bgr or TensorChannels.Bgra;
            for (int y = start; y < end; y++)
            {
                Span<TPixel> row = target.Row(y);
                float* first = values + ((nint)y * width * step);
                for (int x = 0; x < row.Length; x++)
                {
                    float* pixel = first + (x * step);
                    Vector4 v = Vector4.One;
                    for (int c = 0; c < channels; c++)
                    {
                        v[c] = (pixel[c * channelStep] * multiply[c]) + add[c];
                    }

                    if (channels == 1)
                    {
                        v = new Vector4(v.X, v.X, v.X, 1f);
                    }
                    else if (bgr)
                    {
                        v = new Vector4(v.Z, v.Y, v.X, v.W);
                    }

                    row[x] = TPixel.FromScaled(v);
                }
            }
        }
    }

    /// <summary>The rows of one <see cref="FromClassScores"/>.</summary>
    private sealed class ClassImport<TPixel>(nint source, Raster<TPixel> target, int classes, TensorLayout layout)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        public unsafe void Rows(int start, int end)
        {
            float* scores = (float*)source;
            int width = target.Width;
            nint plane = (nint)width * target.Height;
            nint step = layout == TensorLayout.Chw ? 1 : classes;
            nint classStep = layout == TensorLayout.Chw ? plane : 1;
            float[] best = ArrayPool<float>.Shared.Rent(width);
            int[] winner = ArrayPool<int>.Shared.Rent(width);
            try
            {
                for (int y = start; y < end; y++)
                {
                    float* first = scores + ((nint)y * width * step);
                    for (int x = 0; x < width; x++)
                    {
                        best[x] = first[x * step];
                        winner[x] = 0;
                    }

                    // Class by class, so that planes are read in order.
                    for (int c = 1; c < classes; c++)
                    {
                        float* values = first + (c * classStep);
                        for (int x = 0; x < width; x++)
                        {
                            float score = values[x * step];
                            if (score > best[x] || (float.IsNaN(score) && !float.IsNaN(best[x])))
                            {
                                best[x] = score;
                                winner[x] = c;
                            }
                        }
                    }

                    Span<TPixel> row = target.Row(y);
                    if (typeof(TPixel) == typeof(Gray8))
                    {
                        Span<byte> numbers = MemoryMarshal.AsBytes(row);
                        for (int x = 0; x < width; x++)
                        {
                            numbers[x] = (byte)winner[x];
                        }
                    }
                    else
                    {
                        Span<ushort> numbers = MemoryMarshal.Cast<TPixel, ushort>(row);
                        for (int x = 0; x < width; x++)
                        {
                            numbers[x] = (ushort)winner[x];
                        }
                    }
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(best);
                ArrayPool<int>.Shared.Return(winner);
            }
        }
    }
}
