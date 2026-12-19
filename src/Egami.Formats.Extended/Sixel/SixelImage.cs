using System.Buffers;

namespace Egami.Formats.Extended.Sixel;

/// <summary>One band of six rows as it is drawn: <see cref="Capacity"/> columns a row, 0 where no sixel set a pixel.</summary>
internal struct SixelBand
{
    public uint[]? Pixels;
    public int Capacity;

    public readonly ReadOnlySpan<uint> Row(int row, int width) => Pixels!.AsSpan(row * Capacity, Math.Min(width, Capacity));
}

/// <summary>One sixel string as parsed: its size, its attributes and, unless it was only measured, its pixels.</summary>
internal sealed class SixelImage : IDisposable
{
    public int Width { get; set; }

    public int Height { get; set; }

    /// <summary>Gets or sets the pixel aspect ratio's numerator: a pixel's height.</summary>
    public int Pan { get; set; }

    /// <summary>Gets or sets the pixel aspect ratio's denominator: a pixel's width.</summary>
    public int Pad { get; set; }

    public int BackgroundMode { get; set; }

    public int GridSize { get; set; }

    public int DeclaredWidth { get; set; }

    public int DeclaredHeight { get; set; }

    /// <summary>Gets or sets color register 0's color as it was at the first sixel.</summary>
    public uint Background { get; set; }

    /// <summary>Gets or sets the registers drawn with, and their colors when the image ended.</summary>
    public (int Register, uint Color)[] Registers { get; set; } = [];

    /// <summary>Gets or sets where the data ended without a string terminator, or -1.</summary>
    public long CutOffAt { get; set; } = -1;

    /// <summary>Gets the bands, the top one first; a band no pixel was set in has no pixels.</summary>
    public List<SixelBand> Bands { get; } = [];

    /// <summary>Gets the aspect ratio as width over height, as <see cref="SixelDetails.PixelAspectRatio"/> gives it.</summary>
    public double AspectRatio => (double)Pad / Pan;

    public SixelDetails Details()
    {
        Pixels.Rgb8[] palette = [];
        if (Registers.Length <= 256)
        {
            palette = new Pixels.Rgb8[Registers.Length];
            for (int i = 0; i < palette.Length; i++)
            {
                Pixels.Rgba8 color = SixelColors.Unpack(Registers[i].Color);
                palette[i] = new Pixels.Rgb8(color.R, color.G, color.B);
            }
        }

        return new SixelDetails
        {
            PixelAspectRatio = AspectRatio,
            BackgroundMode = BackgroundMode,
            GridSize = GridSize,
            DeclaredWidth = DeclaredWidth > 0 ? DeclaredWidth : null,
            DeclaredHeight = DeclaredHeight > 0 ? DeclaredHeight : null,
            ColorRegistersUsed = Registers.Length,
            Palette = palette,
        };
    }

    public void Dispose()
    {
        foreach (SixelBand band in Bands)
        {
            if (band.Pixels is not null)
            {
                ArrayPool<uint>.Shared.Return(band.Pixels);
            }
        }

        Bands.Clear();
    }
}
