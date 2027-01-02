using System.Buffers;

using Egami.Operations;
using Egami.Pixels;

namespace Egami.Quantization;

/// <summary>
/// Quantize and Remap: each frame gets a palette (its own, or the fixed one) and every pixel becomes its palette color, in the
/// frame's own pixel type. Alpha takes part in matching when the palette has translucent colors; with an opaque palette each
/// pixel keeps its own alpha.
/// </summary>
internal sealed class QuantizeOperation(PaletteOptions options) : IRasterOperation
{
    public Size OutputSize(Size input) => input;

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int width = input.Source.Width, height = input.Source.Height;
        using IndexedFrame frame = IndexedFrame.Map(width, height, (y, row) => PixelConvert.Convert<TPixel, Rgba8>(input.Source.Row(y), row), options, input.CancellationToken);
        Rgba8[] colors = frame.Colors;
        Rgba8[] row = ArrayPool<Rgba8>.Shared.Rent(width);
        try
        {
            for (int y = 0; y < height; y++)
            {
                Span<Rgba8> pixels = row.AsSpan(0, width);
                if (!frame.WithAlpha)
                {
                    PixelConvert.Convert<TPixel, Rgba8>(input.Source.Row(y), pixels);
                }

                ReadOnlySpan<byte> indices = frame.Row(y);
                for (int x = 0; x < width; x++)
                {
                    Rgba8 c = colors[indices[x]];
                    pixels[x] = frame.WithAlpha ? c : new Rgba8(c.R, c.G, c.B, pixels[x].A);
                }

                PixelConvert.Convert<Rgba8, TPixel>(pixels, input.Destination.Row(y));
            }
        }
        finally
        {
            ArrayPool<Rgba8>.Shared.Return(row);
        }
    }
}

/// <summary>A frame mapped to palette indices: the palette, whether alpha took part, and pooled indices.</summary>
internal sealed class IndexedFrame : IDisposable
{
    private byte[]? _indices;

    internal IndexedFrame(Rgba8[] colors, int transparentIndex, bool withAlpha, byte[] indices, int width)
    {
        Colors = colors;
        TransparentIndex = transparentIndex;
        WithAlpha = withAlpha;
        _indices = indices;
        Width = width;
    }

    internal Rgba8[] Colors { get; }

    internal int TransparentIndex { get; }

    internal bool WithAlpha { get; }

    internal int Width { get; }

    internal byte[] Indices => _indices ?? throw new ObjectDisposedException(nameof(IndexedFrame));

    internal ReadOnlySpan<byte> Row(int y) => Indices.AsSpan(y * Width, Width);

    /// <summary>Builds the palette the options ask for and maps the frame <paramref name="source"/> gives to it.</summary>
    internal static IndexedFrame Map(int width, int height, RowSource source, PaletteOptions options, CancellationToken cancellationToken)
    {
        Rgba8[] buffer = ArrayPool<Rgba8>.Shared.Rent(width);
        byte[] indices = ArrayPool<byte>.Shared.Rent(checked(width * height));
        BuiltPalette? palette = null;
        try
        {
            palette = PaletteBuilder.Build(height, y =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                source(y, buffer.AsSpan(0, width));
                return buffer.AsMemory(0, width);
            }, options, binaryAlpha: false);
            bool withAlpha = options.FixedPalette?.WithAlpha ?? palette.Colors.Any(c => c.A != 255);
            using PaletteMapper mapper = new(palette.Colors, palette.TransparentIndex, withAlpha, 1);
            RowSource watched = (y, row) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                source(y, row);
            };
            FrameMapper.Map(width, height, watched, palette, mapper, options, indices.AsSpan(0, width * height));
            return new IndexedFrame(palette.Colors, palette.TransparentIndex, withAlpha, indices, width);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(indices);
            throw;
        }
        finally
        {
            palette?.Release();
            ArrayPool<Rgba8>.Shared.Return(buffer);
        }
    }

    public void Dispose()
    {
        if (_indices is byte[] indices)
        {
            _indices = null;
            ArrayPool<byte>.Shared.Return(indices);
        }
    }
}
