using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

using Egami.Operations.Geometry;
using Egami.Pixels;

namespace Egami.Operations.Resampling;

/// <summary>How a resize turns the requested box into an output size and a source area.</summary>
internal enum ResizeKind
{
    /// <summary>Exactly the requested size; a 0 dimension keeps the aspect ratio.</summary>
    Stretch,

    /// <summary>Fits inside the box with the aspect ratio kept.</summary>
    Fit,

    /// <summary>Covers the box with the aspect ratio kept, keeping the part at the anchor.</summary>
    Cover,
}

/// <summary>
/// Resizes with a separable filter: a horizontal pass into a small ring of float rows, then a vertical pass out of the ring, so no
/// full-size intermediate exists. The source can be a sub-rectangle, which is how Fill and a Crop followed by a resize run.
/// </summary>
internal sealed class ResizeOperation(
    ResizeKind mode, int width, int height, ResampleFilter filter, ColorSpace colorSpace, Anchor anchor = Anchor.Center, bool enlarge = true, Rect? crop = null,
    Colors.LinearCurve? curve = null, (double X, double Y, double Width, double Height)? window = null)
    : IRasterOperation, INeedsNewPlane, IHoldsBuffers, Geometry.IUpdatesMetadata, ILinearLight
{
    public bool UsesLinearLight => colorSpace == ColorSpace.Linear;

    public IRasterOperation WithCurve(Colors.LinearCurve linear) => new ResizeOperation(mode, width, height, filter, colorSpace, anchor, enlarge, crop, linear, window) { LastShare = LastShare, RingLimit = RingLimit };

    // How much of a full pixel the last source column and row stand for: below 1 for a mip level of an odd size.
    private (double X, double Y) LastShare { get; init; } = (1, 1);

    /// <summary>The floats of the ring of rows one band may hold (64 MB); a taller reduction sums rows as it goes instead.</summary>
    private const long DefaultRingLimit = 1L << 24;

    internal long RingLimit { get; init; } = DefaultRingLimit;

    private Colors.LinearCurve? Curve => colorSpace == ColorSpace.Linear ? curve ?? Colors.LinearCurve.Srgb : null;

    private Plan? _plan;

    public void UpdateMetadata(Metadata.RasterMetadata metadata, Size input, Size output)
    {
        Geometry.ExifUpkeep.Dimensions(metadata, output);
        Geometry.ExifUpkeep.DropThumbnail(metadata);
        Plan plan = PlanFor(input);
        Geometry.ExifUpkeep.Subject(metadata, Geometry.SubjectMap.Resize(input, plan.SourceX, plan.SourceY, plan.SourceWidth, plan.SourceHeight, plan.Output), input);
    }

    /// <summary>
    /// Returns the resize to run on an image stored with <paramref name="orientation"/> before it is turned upright, so that
    /// turning the result equals resizing the upright image: the target swaps for the orientations that swap the size, and
    /// <see cref="Anchor"/> moves to where it lands in the stored image.
    /// </summary>
    internal ResizeOperation BeforeOrienting(Metadata.ImageOrientation orientation)
    {
        bool swaps = orientation >= Metadata.ImageOrientation.Transpose;
        return new ResizeOperation(mode, swaps ? height : width, swaps ? width : height, filter, colorSpace, StoredAnchor(anchor, orientation), enlarge, crop, curve, window) { RingLimit = RingLimit };
    }

    /// <summary>Returns this resize reading only <paramref name="rect"/> of its input, as a Crop before it would.</summary>
    internal ResizeOperation WithCrop(Rect rect)
    {
        return new ResizeOperation(mode, width, height, filter, colorSpace, anchor, enlarge, rect, curve, window) { RingLimit = RingLimit };
    }

    /// <summary>Maps an anchor in the upright image to the same point of the stored image.</summary>
    private static Anchor StoredAnchor(Anchor anchor, Metadata.ImageOrientation orientation)
    {
        // Anchor as a point in [0, 1]², then through the inverse of the turn the orientation asks for.
        int u = anchor switch { Anchor.TopLeft or Anchor.Left or Anchor.BottomLeft => 0, Anchor.TopRight or Anchor.Right or Anchor.BottomRight => 2, _ => 1 };
        int v = anchor switch { Anchor.TopLeft or Anchor.Top or Anchor.TopRight => 0, Anchor.BottomLeft or Anchor.Bottom or Anchor.BottomRight => 2, _ => 1 };
        (int su, int sv) = orientation switch
        {
            Metadata.ImageOrientation.FlipHorizontal => (2 - u, v),
            Metadata.ImageOrientation.Rotate180 => (2 - u, 2 - v),
            Metadata.ImageOrientation.FlipVertical => (u, 2 - v),
            Metadata.ImageOrientation.Transpose => (v, u),
            Metadata.ImageOrientation.Rotate90 => (v, 2 - u),
            Metadata.ImageOrientation.Transverse => (2 - v, 2 - u),
            Metadata.ImageOrientation.Rotate270 => (2 - v, u),
            _ => (u, v),
        };
        return (su, sv) switch
        {
            (0, 0) => Anchor.TopLeft,
            (1, 0) => Anchor.Top,
            (2, 0) => Anchor.TopRight,
            (0, 1) => Anchor.Left,
            (2, 1) => Anchor.Right,
            (0, 2) => Anchor.BottomLeft,
            (1, 2) => Anchor.Bottom,
            (2, 2) => Anchor.BottomRight,
            _ => Anchor.Center,
        };
    }

    /// <summary>Gets whether this resize already reads a sub-rectangle chosen by a merged Crop.</summary>
    internal bool HasCrop => crop is not null;

    /// <summary>
    /// Returns a resize of the source window (<paramref name="x"/>, <paramref name="y"/>, <paramref name="sourceWidth"/>,
    /// <paramref name="sourceHeight"/>), which may sit at fractional positions inside the image, to <paramref name="output"/>:
    /// how a transform that only scales and moves runs.
    /// </summary>
    internal static ResizeOperation Window(
        double x, double y, double sourceWidth, double sourceHeight, Size output, ResampleFilter filter, ColorSpace colorSpace, Colors.LinearCurve? curve,
        double lastColumnShare = 1, double lastRowShare = 1)
    {
        return new ResizeOperation(ResizeKind.Stretch, output.Width, output.Height, filter, colorSpace, curve: curve, window: (x, y, sourceWidth, sourceHeight))
        {
            LastShare = (lastColumnShare, lastRowShare),
        };
    }

    /// <summary>Gets the sub-rectangle a merged Crop chose, if any.</summary>
    internal Rect? CropRect => crop;

    /// <summary>Gets the filter.</summary>
    internal ResampleFilter Filter => filter;

    /// <summary>Returns this resize reading its whole input, for when the crop is done before it (by a decoder's Region).</summary>
    internal ResizeOperation WithoutCrop()
    {
        return new ResizeOperation(mode, width, height, filter, colorSpace, anchor, enlarge, null, curve, window) { RingLimit = RingLimit };
    }

    /// <summary>
    /// Returns a step that resizes rows as they arrive, with the same arithmetic as <see cref="Run"/>: each source row takes the
    /// horizontal pass into the ring once, and each output row goes on as soon as the last source row it reaches has come.
    /// </summary>
    internal Streaming.RowStep<TPixel> Rows<TPixel>(Size input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Plan plan = PlanFor(input);
        if (plan.IsCopy)
        {
            return new Streaming.CropRows<TPixel>(plan.Area);
        }

        (ResizeWeights horizontal, ResizeWeights vertical) = plan.Weights(filter);
        return new ResizeRows<TPixel>(plan.Output, horizontal, vertical, filter == ResampleFilter.Nearest, colorSpace, Curve, RingLimit);
    }

    public bool NeedsNewPlane(Size input)
    {
        return !PlanFor(input).IsIdentity;
    }

    public Size OutputSize(Size input)
    {
        return PlanFor(input).Output;
    }

    public void ReleaseBuffers()
    {
        _plan?.ReleaseWeights();
    }

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Plan plan = PlanFor(new Size(input.Source.Width, input.Source.Height));
        if (plan.IsIdentity)
        {
            OperationRows.CopyIfSeparate(input);
            return;
        }

        if (plan.IsCopy)
        {
            // The size of the area read is kept, so its pixels are copied as a crop copies them.
            Rect area = plan.Area;
            input.ForEachBand((start, end) =>
            {
                for (int y = start; y < end; y++)
                {
                    input.Source.Row(area.Y + y).Slice(area.X, area.Width).CopyTo(input.Destination.Row(y));
                }
            });
            return;
        }

        (ResizeWeights horizontal, ResizeWeights vertical) = plan.Weights(filter);
        if (filter == ResampleFilter.Nearest)
        {
            RunNearest(input, horizontal, vertical);
            return;
        }

        RowConverter<TPixel> converter = new(Curve);
        HorizontalPass<TPixel> pass = new(horizontal, plan.Output.Width, converter, colorSpace);
        int outWidth = plan.Output.Width;
        int ringRows = vertical.Stride;
        if ((long)ringRows * outWidth * 4 > RingLimit)
        {
            RunSummed(input, pass, converter, vertical, outWidth);
            return;
        }

        input.ForEachBand((start, end) =>
        {
            float[] ringBuffer = ArrayPool<float>.Shared.Rent(ringRows * outWidth * 4);
            float[] lineBuffer = ArrayPool<float>.Shared.Rent(pass.LineLength);
            float[] outBuffer = ArrayPool<float>.Shared.Rent(outWidth * 4);
            RowRange[] rowRanges = ArrayPool<RowRange>.Shared.Rent(ringRows);
            byte[] byteBuffer = ArrayPool<byte>.Shared.Rent(pass.ByteLength);
            try
            {
                Span<float> ring = ringBuffer.AsSpan(0, ringRows * outWidth * 4);
                Span<float> output = outBuffer.AsSpan(0, outWidth * 4);
                int next = vertical.First[start];
                for (int y = start; y < end; y++)
                {
                    int first = vertical.First[y];
                    int count = vertical.Count[y];
                    for (; next < first + count; next++)
                    {
                        int slot = next % ringRows;
                        rowRanges[slot] = pass.Run(input.Source.Row(next), lineBuffer, byteBuffer, ring.Slice(slot * outWidth * 4, outWidth * 4));
                    }

                    RowRange range = rowRanges[first % ringRows];
                    for (int k = 1; k < count; k++)
                    {
                        range = range.With(rowRanges[(first + k) % ringRows]);
                    }

                    ResizeKernels.Vertical(ring, outWidth * 4, ringRows, first, vertical.Row(y), output);
                    converter.StoreResized(output, input.Destination.Row(y), range);
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(ringBuffer);
                ArrayPool<float>.Shared.Return(lineBuffer);
                ArrayPool<float>.Shared.Return(outBuffer);
                ArrayPool<RowRange>.Shared.Return(rowRanges);
                ArrayPool<byte>.Shared.Return(byteBuffer);
            }
        });
    }

    // For a reduction so tall that the ring would not fit: each output row sums its source rows one at a time, so only two
    // rows are held. A source row that several output rows read is resampled once for each.
    private static void RunSummed<TPixel>(OperationInput<TPixel> input, HorizontalPass<TPixel> pass, RowConverter<TPixel> converter, ResizeWeights vertical, int outWidth)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        input.ForEachBand((start, end) =>
        {
            float[] rowBuffer = ArrayPool<float>.Shared.Rent(outWidth * 4);
            float[] lineBuffer = ArrayPool<float>.Shared.Rent(pass.LineLength);
            float[] sumBuffer = ArrayPool<float>.Shared.Rent(outWidth * 4);
            byte[] byteBuffer = ArrayPool<byte>.Shared.Rent(pass.ByteLength);
            try
            {
                Span<float> row = rowBuffer.AsSpan(0, outWidth * 4);
                Span<float> sum = sumBuffer.AsSpan(0, outWidth * 4);
                for (int y = start; y < end; y++)
                {
                    ReadOnlySpan<float> weights = vertical.Row(y);
                    RowRange range = default;
                    for (int k = 0; k < weights.Length; k++)
                    {
                        input.CancellationToken.ThrowIfCancellationRequested();
                        RowRange read = pass.Run(input.Source.Row(vertical.First[y] + k), lineBuffer, byteBuffer, row);
                        range = k == 0 ? read : range.With(read);
                        ResizeKernels.Accumulate(row, sum, weights[k], k == 0);
                    }

                    converter.StoreResized(sum, input.Destination.Row(y), range);
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(rowBuffer);
                ArrayPool<float>.Shared.Return(lineBuffer);
                ArrayPool<float>.Shared.Return(sumBuffer);
                ArrayPool<byte>.Shared.Return(byteBuffer);
            }
        });
    }

    private static void RunNearest<TPixel>(OperationInput<TPixel> input, ResizeWeights horizontal, ResizeWeights vertical)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int[] columns = horizontal.First;
        input.ForEachBand((start, end) =>
        {
            for (int y = start; y < end; y++)
            {
                ReadOnlySpan<TPixel> source = input.Source.Row(vertical.First[y]);
                Span<TPixel> destination = input.Destination.Row(y);
                for (int x = 0; x < destination.Length; x++)
                {
                    destination[x] = source[columns[x]];
                }
            }
        });
    }

    private Plan PlanFor(Size input)
    {
        if (_plan is Plan cached && cached.Input == input)
        {
            return cached;
        }

        Rect area = crop ?? new Rect(0, 0, input.Width, input.Height);
        if (!new Rect(0, 0, input.Width, input.Height).Contains(area))
        {
            throw new ArgumentOutOfRangeException($"The crop rectangle {area} leaves the {input.Width}×{input.Height} image.", innerException: null);
        }

        if (window is (double wx, double wy, double ww, double wh))
        {
            // A transform's pure scale: this window of the image, at any fractional position, stretched onto the output.
            _plan = new Plan(input, new Size(width, height), wx, wy, ww, wh, area, false) { LastShare = LastShare };
            return _plan;
        }

        double aw = area.Width;
        double ah = area.Height;
        Size output;
        double sx = area.X;
        double sy = area.Y;
        double sw = aw;
        double sh = ah;
        switch (mode)
        {
            case ResizeKind.Stretch:
                output = new Size(
                    width > 0 ? width : Math.Max(1, (int)Math.Round(aw * height / ah)),
                    height > 0 ? height : Math.Max(1, (int)Math.Round(ah * width / aw)));
                break;
            case ResizeKind.Fit:
                double fit = Math.Min(width / aw, height / ah);
                output = !enlarge && fit >= 1
                    ? area.Size
                    : new Size(Math.Clamp((int)Math.Round(aw * fit), 1, width), Math.Clamp((int)Math.Round(ah * fit), 1, height));
                break;
            default:
                double fill = Math.Max(width / aw, height / ah);
                output = new Size(width, height);
                sw = Math.Min(aw, width / fill);
                sh = Math.Min(ah, height / fill);
                (double ox, double oy) = AnchoredOffset(anchor, aw - sw, ah - sh);
                sx += ox;
                sy += oy;
                break;
        }

        bool identity = output == new Size(input.Width, input.Height) && area.Size == output;
        _plan = new Plan(input, output, sx, sy, sw, sh, area, identity) { IsCopy = identity || output == area.Size };
        return _plan;
    }

    private static (double X, double Y) AnchoredOffset(Anchor anchor, double spareX, double spareY)
    {
        double x = anchor switch
        {
            Anchor.TopLeft or Anchor.Left or Anchor.BottomLeft => 0,
            Anchor.TopRight or Anchor.Right or Anchor.BottomRight => spareX,
            _ => spareX / 2,
        };
        double y = anchor switch
        {
            Anchor.TopLeft or Anchor.Top or Anchor.TopRight => 0,
            Anchor.BottomLeft or Anchor.Bottom or Anchor.BottomRight => spareY,
            _ => spareY / 2,
        };
        return (x, y);
    }

    /// <summary>The output size and source area for one input size, with the weights built on first use.</summary>
    private sealed record Plan(Size Input, Size Output, double SourceX, double SourceY, double SourceWidth, double SourceHeight, Rect Area, bool IsIdentity)
    {
        private (ResizeWeights, ResizeWeights)? _weights;

        internal (double X, double Y) LastShare { get; init; } = (1, 1);

        /// <summary>Gets whether the area read comes out as it is: the output has its size.</summary>
        internal bool IsCopy { get; init; }

        internal void ReleaseWeights()
        {
            if (_weights is (ResizeWeights horizontal, ResizeWeights vertical))
            {
                horizontal.Dispose();
                vertical.Dispose();
                _weights = null;
            }
        }

        internal (ResizeWeights Horizontal, ResizeWeights Vertical) Weights(ResampleFilter filter)
        {
            return _weights ??= (
                ResizeWeights.Build(filter, Output.Width, SourceX, SourceWidth, Area.X, Area.Right - 1, LastShare.X),
                ResizeWeights.Build(filter, Output.Height, SourceY, SourceHeight, Area.Y, Area.Bottom - 1, LastShare.Y));
        }
    }
}

/// <summary>
/// Moves rows between a pixel type and the float working form: four floats per pixel, RGBA in 0..1, encoded or linear,
/// premultiplied unless the row is opaque. Rgba8, Bgra8 and RgbaF32 have vector paths; other types go through RgbaF32. CMYK
/// rows load as their four inks unless <paramref name="inksAsRgb"/> asks for RGB, as blending does.
/// </summary>
internal sealed class RowConverter<TPixel>(Colors.LinearCurve? curve, bool inksAsRgb = false)
    where TPixel : unmanaged, IPixelType<TPixel>
{
    private readonly bool _linear = curve is not null;

    // The linear value of the curve's brightest: 1 for SDR curves, far above it for PQ and HLG, whose linear 1 is reference white.
    private readonly float _top = curve is null ? 1 : (float)curve.ToLinear(1);
    private readonly bool _ink = Ink && !inksAsRgb;

    private static readonly bool HasAlpha = TPixel.Layout.Alpha != AlphaKind.None;
    private static readonly bool EightBit = TPixel.Layout.ChannelType == PixelChannelType.Unorm8;
    internal static readonly bool FourByte = typeof(TPixel) == typeof(Rgba8) || typeof(TPixel) == typeof(Bgra8);

    /// <summary>CMYK types filter their four inks as numbers, so black stays black instead of being rebuilt from RGB.</summary>
    internal static readonly bool Ink = CmykInk.Is<TPixel>();

    /// <summary>Egami's 8-bit premultiplied types: their stored values are already the working form.</summary>
    internal static readonly bool Premul8 = typeof(TPixel) == typeof(PremulRgba8) || typeof(TPixel) == typeof(PremulBgra8);

    /// <summary>Types whose color samples are floats, which hold values outside 0..1.</summary>
    internal static readonly bool Floating = TPixel.Layout.ChannelType is PixelChannelType.Float32 or PixelChannelType.Float16;

    /// <summary>Egami's float premultiplied type.</summary>
    internal static readonly bool PremulFloat = typeof(TPixel) == typeof(PremulRgbaF32);

    // Premultiplied rows load and store as they are, except in linear light, which needs straight values to decode.
    private readonly bool _raw = (Premul8 || PremulFloat) && curve is null;

    /// <summary>
    /// Gets whether working pixels of this type hold blue first: Bgra8 rows load in their stored order, and so do PremulBgra8
    /// ones except in linear light. A color given as red, green, blue has to be swapped to meet them.
    /// </summary>
    /// <summary>Gets a value indicating whether rows are taken as stored, premultiplied, and never count as opaque.</summary>
    internal bool Raw => _raw;

    internal bool BlueFirst => typeof(TPixel) == typeof(Bgra8) || (typeof(TPixel) == typeof(PremulBgra8) && !_linear);

    /// <summary>Converts <paramref name="source"/> to working pixels at the start of <paramref name="destination"/>.</summary>
    /// <returns><see langword="true"/> if every pixel is opaque, so nothing was premultiplied.</returns>
    internal bool Load(ReadOnlySpan<TPixel> source, Span<float> destination) => Load(source, destination, ranged: false).Opaque;

    /// <summary><see cref="Load(ReadOnlySpan{TPixel}, Span{float})"/> with the range of the color values of a float type's row.</summary>
    internal RowRange LoadRanged(ReadOnlySpan<TPixel> source, Span<float> destination) => Load(source, destination, ranged: Floating && !_ink);

    private RowRange Load(ReadOnlySpan<TPixel> source, Span<float> destination, bool ranged)
    {
        Span<float> pixels = destination[..(source.Length * 4)];
        if (_ink)
        {
            CmykInk.Load(source, pixels);
            return new(true);
        }

        if (_raw)
        {
            if (Premul8)
            {
                ResizeKernels.LoadRaw8(MemoryMarshal.AsBytes(source), pixels);
            }
            else
            {
                MemoryMarshal.Cast<TPixel, float>(source).CopyTo(pixels);
            }

            return ranged ? RowRange.Of(pixels, opaque: false) : new(false);
        }

        if (FourByte && !_linear)
        {
            return new(ResizeKernels.Load8(MemoryMarshal.AsBytes(source), pixels));
        }

        if (FourByte)
        {
            ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(source);
            float[] table = curve!.LinearFrom8;
            for (int i = 0; i < bytes.Length; i += 4)
            {
                pixels[i] = table[bytes[i]];
                pixels[i + 1] = table[bytes[i + 1]];
                pixels[i + 2] = table[bytes[i + 2]];
                pixels[i + 3] = bytes[i + 3] * (1f / 255f);
            }
        }
        else
        {
            PixelConvert.Convert(source, MemoryMarshal.Cast<float, RgbaF32>(pixels));
            if (_linear)
            {
                ToLinear(pixels);
            }
        }

        // The range is that of the straight values, before alpha is multiplied in.
        RowRange range = ranged ? RowRange.Of(pixels, opaque: true) : new(true);
        return range with { Opaque = !HasAlpha || ResizeKernels.PremultiplyRow(pixels) };
    }

    /// <summary>
    /// Returns the range a whole picture's values span, for <see cref="StoreResized"/> in operations whose output rows can read
    /// any source row. Only float and half types need it; the others get an empty range without reading the picture.
    /// </summary>
    internal RowRange RangeOf(PixelPlane<TPixel> source)
    {
        RowRange range = default;
        if (!Floating || _ink)
        {
            return range;
        }

        float[] buffer = ArrayPool<float>.Shared.Rent(source.Width * 4);
        try
        {
            for (int y = 0; y < source.Height; y++)
            {
                range = range.With(LoadRanged(source.Row(y), buffer));
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(buffer);
        }

        // Taps outside the picture can leave any output pixel translucent.
        return range with { Opaque = false };
    }

    /// <summary>
    /// Converts working pixels back to <typeparamref name="TPixel"/>, dividing out alpha and clamping the filter's overshoot.
    /// <paramref name="opaque"/> says every source row that contributed was opaque. The source is used as scratch.
    /// </summary>
    internal void Store(Span<float> source, Span<TPixel> destination, bool opaque)
    {
        Span<float> pixels = source[..(destination.Length * 4)];
        if (_ink)
        {
            CmykInk.Store<TPixel>(pixels, destination);
            return;
        }

        if (_raw)
        {
            if (Premul8)
            {
                ResizeKernels.StoreRaw8(pixels, MemoryMarshal.AsBytes(destination));
            }
            else
            {
                ResizeKernels.ClampPremultiplied(pixels);
                pixels.CopyTo(MemoryMarshal.Cast<TPixel, float>(destination));
            }

            return;
        }

        opaque |= !HasAlpha;
        if (FourByte && !_linear)
        {
            ResizeKernels.Store8(pixels, MemoryMarshal.AsBytes(destination), opaque);
            return;
        }

        Unpremultiply(pixels, opaque);
        if (FourByte)
        {
            Span<byte> bytes = MemoryMarshal.AsBytes(destination);
            for (int i = 0; i < bytes.Length; i += 4)
            {
                bytes[i] = curve!.FromLinearTo8(pixels[i]);
                bytes[i + 1] = curve.FromLinearTo8(pixels[i + 1]);
                bytes[i + 2] = curve.FromLinearTo8(pixels[i + 2]);
                bytes[i + 3] = (byte)(int)((pixels[i + 3] * 255f) + 0.5f);
            }

            return;
        }

        if (_linear)
        {
            FromLinear(pixels);
        }

        PixelConvert.Convert<RgbaF32, TPixel>(MemoryMarshal.Cast<float, RgbaF32>(pixels), destination);
    }

    /// <summary>
    /// <see cref="Store"/> for resampled rows: a float type keeps values outside 0..1, limited to the range the source rows read
    /// held (<paramref name="range"/>), so the filter's overshoot is still clamped. In linear light none goes below 0.
    /// </summary>
    internal void StoreResized(Span<float> source, Span<TPixel> destination, in RowRange range)
    {
        // Within 0..1, as integer types always are, the clamp is Store's.
        if (!Floating || _ink || (range.Low >= 0 && range.High <= 1))
        {
            Store(source, destination, range.Opaque);
            return;
        }

        Span<float> pixels = source[..(destination.Length * 4)];
        float low = _linear ? 0 : Math.Min(range.Low, 0);
        float high = Math.Max(range.High, _top);
        bool raw = _raw && PremulFloat;
        bool opaque = !raw && (range.Opaque || !HasAlpha);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            float alpha = pixels[i + 3];
            float scale = raw ? 1 / Math.Max(alpha, 1) : opaque ? 1 : alpha > 0 ? 1 / alpha : 0;
            for (int c = 0; c < 3; c++)
            {
                pixels[i + c] = Math.Min(Math.Max(pixels[i + c] * scale, low), high);
            }

            pixels[i + 3] = opaque ? 1 : alpha > 0 ? Math.Min(alpha, 1) : 0;
        }

        if (raw)
        {
            pixels.CopyTo(MemoryMarshal.Cast<TPixel, float>(destination));
            return;
        }

        if (_linear)
        {
            FromLinear(pixels);
        }

        PixelConvert.Convert<RgbaF32, TPixel>(MemoryMarshal.Cast<float, RgbaF32>(pixels), destination);
    }

    /// <summary>
    /// <see cref="Store"/> for results that only the type's own range may limit: a float type keeps values outside 0..1, and a
    /// premultiplied float row is written as it is. Alpha is still kept in 0..1 for every other type.
    /// </summary>
    internal void StoreUnclamped(Span<float> source, Span<TPixel> destination)
    {
        Span<float> pixels = source[..(destination.Length * 4)];
        if (_raw && PremulFloat)
        {
            pixels.CopyTo(MemoryMarshal.Cast<TPixel, float>(destination));
            return;
        }

        for (int i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = pixels[i] > 0 ? Math.Min(pixels[i], 1) : 0;
        }

        if (Floating)
        {
            StoreFloat(pixels, destination, float.NegativeInfinity);
            return;
        }

        Store(pixels, destination, opaque: false);
    }

    /// <summary>
    /// Stores working pixels into a float type without the upper limit of <see cref="Store"/>: colors are divided by alpha and kept
    /// no lower than <paramref name="least"/>. The source is used as scratch.
    /// </summary>
    internal void StoreFloat(Span<float> source, Span<TPixel> destination, float least)
    {
        Span<float> pixels = source[..(destination.Length * 4)];
        bool raw = _raw && PremulFloat;
        Vector128<float> bottom = Vector128.Create(least);
        Vector128<float> below = float.IsNegativeInfinity(least) ? Vector128<float>.Zero : bottom;
        foreach (ref Vector128<float> pixel in MemoryMarshal.Cast<float, Vector128<float>>(pixels))
        {
            // A type without alpha is opaque whatever the working alpha says, as in Store.
            float w = pixel.GetElement(3);
            float alpha = !HasAlpha ? 1 : w > 0 ? Math.Min(w, 1) : 0;
            Vector128<float> color = pixel * (raw ? 1 : alpha > 0 ? 1 / alpha : 0);
            pixel = Vector128.ConditionalSelect(Vector128.GreaterThan(color, bottom), color, below).WithElement(3, alpha);
        }

        if (raw)
        {
            pixels.CopyTo(MemoryMarshal.Cast<TPixel, float>(destination));
            return;
        }

        if (_linear)
        {
            FromLinear(pixels);
        }

        PixelConvert.Convert<RgbaF32, TPixel>(MemoryMarshal.Cast<float, RgbaF32>(pixels), destination);
    }

    /// <summary>
    /// Divides working pixels by their alpha (not for opaque rows) and clamps them to what the type and the curve can hold,
    /// as <see cref="ResizeKernels.Unpremultiply"/> does to 0..1.
    /// </summary>
    internal void Unpremultiply(Span<float> pixels, bool opaque)
    {
        if (!(_top > 1.001f))
        {
            ResizeKernels.Unpremultiply(pixels, opaque);
            return;
        }

        for (int i = 0; i < pixels.Length; i += 4)
        {
            float alpha = pixels[i + 3];
            float scale = opaque ? 1 : alpha > 0 ? 1 / alpha : 0;
            for (int c = 0; c < 3; c++)
            {
                float value = pixels[i + c] * scale;
                pixels[i + c] = value > 0 ? Math.Min(value, _top) : 0;
            }

            pixels[i + 3] = opaque ? 1 : alpha > 0 ? Math.Min(alpha, 1) : 0;
        }
    }

    private void ToLinear(Span<float> pixels)
    {
        float[] table = curve!.LinearFrom8;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            for (int c = 0; c < 3; c++)
            {
                // 8-bit values arrive as exact multiples of 1/255, so the table gives the same result as the formula.
                pixels[i + c] = EightBit ? table[(int)((pixels[i + c] * 255f) + 0.5f)] : (float)curve.ToLinear(pixels[i + c]);
            }
        }
    }

    private void FromLinear(Span<float> pixels)
    {
        for (int i = 0; i < pixels.Length; i += 4)
        {
            for (int c = 0; c < 3; c++)
            {
                pixels[i + c] = EightBit ? curve!.FromLinearTo8(pixels[i + c]) * (1f / 255f) : (float)curve!.FromLinear(pixels[i + c]);
            }
        }
    }
}

/// <summary>
/// What source rows held: whether every pixel was opaque, and for float types the least and greatest color value, taken with
/// 0 and 1.
/// </summary>
internal readonly record struct RowRange(bool Opaque, float Low = 0, float High = 0)
{
    /// <summary>Reads the colors of working pixels.</summary>
    internal static RowRange Of(ReadOnlySpan<float> pixels, bool opaque)
    {
        // Four pixels a turn. A value that is not a number is passed over.
        ReadOnlySpan<Vector256<float>> pairs = MemoryMarshal.Cast<float, Vector256<float>>(pixels);
        Vector256<float> lows = Vector256<float>.Zero, highs = Vector256<float>.Zero;
        int i = 0;
        for (; i + 1 < pairs.Length; i += 2)
        {
            Vector256<float> first = pairs[i], second = pairs[i + 1];
            lows = Least(second, Least(first, lows));
            highs = Greatest(second, Greatest(first, highs));
        }

        // Neither holds anything but numbers here, so the native operations will do.
        Vector128<float> low = Vector128.MinNative(lows.GetLower(), lows.GetUpper()), high = Vector128.MaxNative(highs.GetLower(), highs.GetUpper());
        foreach (Vector128<float> pixel in MemoryMarshal.Cast<float, Vector128<float>>(pixels[(i * 8)..]))
        {
            low = Least(pixel, low);
            high = Greatest(pixel, high);
        }

        return new(opaque, MathF.Min(low[0], MathF.Min(low[1], low[2])), MathF.Max(high[0], MathF.Max(high[1], high[2])));
    }

    // x86's minimum and maximum give the second operand where the first is not a number, in one instruction. Elsewhere they give
    // not a number, and the IEEE 754 minimumNumber and maximumNumber give the number.
    private static Vector256<float> Least(Vector256<float> value, Vector256<float> kept) =>
        Sse.IsSupported ? Vector256.MinNative(value, kept) : Vector256.MinNumber(value, kept);

    private static Vector256<float> Greatest(Vector256<float> value, Vector256<float> kept) =>
        Sse.IsSupported ? Vector256.MaxNative(value, kept) : Vector256.MaxNumber(value, kept);

    private static Vector128<float> Least(Vector128<float> value, Vector128<float> kept) =>
        Sse.IsSupported ? Vector128.MinNative(value, kept) : Vector128.MinNumber(value, kept);

    private static Vector128<float> Greatest(Vector128<float> value, Vector128<float> kept) =>
        Sse.IsSupported ? Vector128.MaxNative(value, kept) : Vector128.MaxNumber(value, kept);

    internal RowRange With(in RowRange other) => new(Opaque && other.Opaque, MathF.Min(Low, other.Low), MathF.Max(High, other.High));
}

/// <summary>The horizontal pass of one source row, shared by the ways a resize walks its rows.</summary>
internal sealed class HorizontalPass<TPixel>
    where TPixel : unmanaged, IPixelType<TPixel>
{
    private readonly ResizeWeights _horizontal;
    private readonly RowConverter<TPixel> _converter;
    private readonly bool _fixedPoint;
    private readonly int _xLow;
    private readonly int _xCount;
    private readonly float[] _pairs;
    private readonly int[] _pairCount;
    private readonly short[] _fixed;
    private readonly int[] _groupCount;

    internal HorizontalPass(ResizeWeights horizontal, int outWidth, RowConverter<TPixel> converter, ColorSpace colorSpace)
    {
        _horizontal = horizontal;
        _converter = converter;
        _xLow = horizontal.First[0];
        _xCount = horizontal.First[outWidth - 1] + horizontal.Count[outWidth - 1] - _xLow;

        // Opaque 8-bit rows take a fixed-point horizontal pass, which measured 1.5 times faster than float for a 5× reduction.
        // Premultiplied 8-bit rows take it whether opaque or not, as nothing needs multiplying.
        _fixedPoint = (RowConverter<TPixel>.FourByte || RowConverter<TPixel>.Premul8) && colorSpace == ColorSpace.Encoded
            && horizontal.Stride <= ResizeKernels.MaxFixedTaps;

        // The tables are built here, on one thread.
        _fixed = _fixedPoint ? horizontal.Fixed : [];
        _groupCount = _fixedPoint ? horizontal.GroupCount : [];
        _pairs = horizontal.Pairs;
        _pairCount = horizontal.PairCount;
    }

    /// <summary>Gets the floats of the line buffer: the row and one zeroed pixel, which the last odd tap pair reads with a zero weight.</summary>
    internal int LineLength => (_xCount + 1) * 4;

    /// <summary>Gets the bytes of the byte buffer: the fixed-point pass reads up to three zeroed pixels past the last tap.</summary>
    internal int ByteLength => _fixedPoint ? (_xCount + 3) * 4 : 0;

    /// <summary>Resamples <paramref name="row"/> into <paramref name="target"/>.</summary>
    /// <returns>Whether every pixel read was opaque, and for float types the range of their values.</returns>
    internal RowRange Run(ReadOnlySpan<TPixel> row, float[] lineBuffer, byte[] byteBuffer, Span<float> target)
    {
        ReadOnlySpan<TPixel> sourceRow = row.Slice(_xLow, _xCount);
        if (_fixedPoint && (RowConverter<TPixel>.Premul8 || ResizeKernels.IsOpaque8(MemoryMarshal.AsBytes(sourceRow))))
        {
            Span<byte> bytes = byteBuffer.AsSpan(0, ByteLength);
            MemoryMarshal.AsBytes(sourceRow).CopyTo(bytes);
            bytes[(_xCount * 4)..].Clear();
            ResizeKernels.HorizontalFixed8(bytes, _horizontal.First, _groupCount, _fixed, _horizontal.GroupStride, _xLow, target);
            return new(true);
        }

        Span<float> line = lineBuffer.AsSpan(0, LineLength);
        line[(_xCount * 4)..].Clear();
        RowRange range = _converter.LoadRanged(sourceRow, line);
        ResizeKernels.Horizontal(line, _horizontal.First, _pairCount, _pairs, _horizontal.PairStride, _xLow, target);
        return range;
    }
}

/// <summary>A resize that takes its source rows one at a time, top-down; see <see cref="ResizeOperation.Rows{TPixel}"/>.</summary>
internal sealed class ResizeRows<TPixel> : Streaming.RowStep<TPixel>
    where TPixel : unmanaged, IPixelType<TPixel>
{
    private readonly Size _output;
    private readonly ResizeWeights _horizontal;
    private readonly ResizeWeights _vertical;
    private readonly bool _nearest;
    private readonly RowConverter<TPixel> _converter;
    private readonly HorizontalPass<TPixel>? _pass;

    // Whether the rows are summed as they come: the ring holds one sum for each output row in progress, not the source rows.
    private readonly bool _summed;
    private readonly int _ringRows;
    private readonly float[] _ring;
    private readonly float[] _line;
    private readonly float[] _out;
    private readonly RowRange[] _rowRanges;
    private readonly byte[] _bytes;
    private readonly TPixel[] _row;
    private int _source;
    private int _y;

    internal ResizeRows(Size output, ResizeWeights horizontal, ResizeWeights vertical, bool nearest, ColorSpace colorSpace, Colors.LinearCurve? curve, long ringLimit)
    {
        _output = output;
        _horizontal = horizontal;
        _vertical = vertical;
        _nearest = nearest;
        _converter = new(curve);
        int outWidth = output.Width;
        _pass = nearest ? null : new HorizontalPass<TPixel>(horizontal, outWidth, _converter, colorSpace);
        _summed = !nearest && (long)vertical.Stride * outWidth * 4 > ringLimit;
        _ringRows = nearest ? 0 : _summed ? MostRowsInProgress(vertical, output.Height) : vertical.Stride;
        _ring = ArrayPool<float>.Shared.Rent(checked(_ringRows * outWidth * 4));
        _line = ArrayPool<float>.Shared.Rent(_pass?.LineLength ?? 0);
        _out = ArrayPool<float>.Shared.Rent(outWidth * 4);
        _rowRanges = ArrayPool<RowRange>.Shared.Rent(_ringRows);
        _bytes = ArrayPool<byte>.Shared.Rent(_pass?.ByteLength ?? 0);
        _row = ArrayPool<TPixel>.Shared.Rent(outWidth);
    }

    public override void Take(ReadOnlySpan<TPixel> row)
    {
        int r = _source++;
        if (_y >= _output.Height)
        {
            return;
        }

        if (_nearest)
        {
            // Each output row repeats the source row it samples, once the source has reached it.
            int[] columns = _horizontal.First;
            while (_y < _output.Height && _vertical.First[_y] == r)
            {
                Span<TPixel> destination = _row.AsSpan(0, _output.Width);
                for (int x = 0; x < destination.Length; x++)
                {
                    destination[x] = row[columns[x]];
                }

                Next.Take(destination);
                _y++;
            }

            return;
        }

        if (_summed)
        {
            Add(row, r);
            return;
        }

        int outWidth = _output.Width;
        if (r >= _vertical.First[_y])
        {
            int slot = r % _ringRows;
            _rowRanges[slot] = _pass!.Run(row, _line, _bytes, _ring.AsSpan(slot * outWidth * 4, outWidth * 4));
        }

        // Every output row whose last source row has come goes on now.
        Span<float> ring = _ring.AsSpan(0, _ringRows * outWidth * 4);
        Span<float> output = _out.AsSpan(0, outWidth * 4);
        while (_y < _output.Height && _vertical.First[_y] + _vertical.Count[_y] - 1 <= r)
        {
            int first = _vertical.First[_y];
            int count = _vertical.Count[_y];
            RowRange range = _rowRanges[first % _ringRows];
            for (int k = 1; k < count; k++)
            {
                range = range.With(_rowRanges[(first + k) % _ringRows]);
            }

            ResizeKernels.Vertical(ring, outWidth * 4, _ringRows, first, _vertical.Row(_y), output);
            Emit(output, range);
        }
    }

    // Adds source row r into the sum of every output row that reads it, and sends on those it completes.
    private void Add(ReadOnlySpan<TPixel> row, int r)
    {
        int length = _output.Width * 4;
        Span<float> resampled = _out.AsSpan(0, length);
        bool done = false;
        RowRange read = default;
        for (int y = _y; y < _output.Height && _vertical.First[y] <= r; y++)
        {
            int k = r - _vertical.First[y];
            if (k >= _vertical.Count[y])
            {
                continue;
            }

            if (!done)
            {
                read = _pass!.Run(row, _line, _bytes, resampled);
                done = true;
            }

            int slot = y % _ringRows;
            ResizeKernels.Accumulate(resampled, _ring.AsSpan(slot * length, length), _vertical.Row(y)[k], k == 0);
            _rowRanges[slot] = k == 0 ? read : _rowRanges[slot].With(read);
        }

        while (_y < _output.Height && _vertical.First[_y] + _vertical.Count[_y] - 1 <= r)
        {
            int slot = _y % _ringRows;
            Emit(_ring.AsSpan(slot * length, length), _rowRanges[slot]);
        }
    }

    private void Emit(Span<float> values, RowRange range)
    {
        Span<TPixel> destination = _row.AsSpan(0, _output.Width);
        _converter.StoreResized(values, destination, range);
        Next.Take(destination);
        _y++;
    }

    private static int MostRowsInProgress(ResizeWeights vertical, int height)
    {
        int most = 1;
        for (int y = 0, oldest = 0; y < height; y++)
        {
            while (vertical.First[oldest] + vertical.Count[oldest] <= vertical.First[y])
            {
                oldest++;
            }

            most = Math.Max(most, y - oldest + 1);
        }

        return most;
    }

    protected override void Dispose(bool disposing)
    {
        ArrayPool<float>.Shared.Return(_ring);
        ArrayPool<float>.Shared.Return(_line);
        ArrayPool<float>.Shared.Return(_out);
        ArrayPool<RowRange>.Shared.Return(_rowRanges);
        ArrayPool<byte>.Shared.Return(_bytes);
        ArrayPool<TPixel>.Shared.Return(_row);
        base.Dispose(disposing);
    }
}
