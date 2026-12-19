using System.Buffers;
using System.Runtime.InteropServices;

using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Extended.Sixel;

/// <summary>
/// Reads Sixel: every sixel string in the file is a frame, on a canvas as large as the largest of them. The data is read once;
/// the size is known only when it ends, so a probe reads it all too, without keeping pixels.
/// </summary>
internal sealed class SixelReader : IFormatReader, IIndexedFormatReader, IMetadataReader
{
    public RasterInfo ReadInfo(EgamiInput input, ReaderOptions options)
    {
        using SixelParser parser = new(input, SixelPixels.Measure);
        int width = 0;
        int height = 0;
        int frames = 0;
        while (parser.Read() is { } image)
        {
            using (image)
            {
                input.CheckFrameCount(++frames);
                width = Math.Max(width, image.Width);
                height = Math.Max(height, OutputHeight(input, image, options));
            }
        }

        if (frames == 0)
        {
            throw NoImage(input);
        }

        (_, int kept) = AnimationCanvasRange.Clamp(options.Frames, frames);
        return new RasterInfo
        {
            Format = SixelFormat.Info,
            Width = width,
            Height = height,
            Layout = Rgba8.Layout,
            FrameCount = frames,
            EstimatedBytes = (long)width * height * Rgba8.Layout.BytesPerPixel * kept,
        };
    }

    public RasterMetadata ReadMetadata(EgamiInput input, ReaderOptions options)
    {
        using SixelParser parser = new(input, SixelPixels.Measure);
        using SixelImage image = parser.Read() ?? throw NoImage(input);
        RasterMetadata metadata = new() { FormatName = SixelFormat.Info.Name, FormatDetails = Details(input, image, options) };
        if (image.CutOffAt >= 0)
        {
            CheckStrict(input, options, image.CutOffAt);
            input.Warn(metadata, "Sixel.CutOff", CutOffWarning, image.CutOffAt);
        }

        return metadata;
    }

    public Raster Read(EgamiInput input, ReaderOptions options) => Read<Rgba8>(input, options);

    public Raster<TPixel> Read<TPixel>(EgamiInput input, ReaderOptions options)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        List<SixelImage> images = [];
        Raster<TPixel>? raster = null;
        try
        {
            long bandBytes;
            using (SixelParser parser = new(input, SixelPixels.Colors))
            {
                while (parser.Read() is { } image)
                {
                    images.Add(image);
                    input.CheckFrameCount(images.Count);
                }

                bandBytes = parser.BandBytes;
            }

            if (images.Count == 0)
            {
                throw NoImage(input);
            }

            int width = 0;
            int height = 0;
            foreach (SixelImage image in images)
            {
                width = Math.Max(width, image.Width);
                height = Math.Max(height, OutputHeight(input, image, options));
            }

            (int first, int count) = AnimationCanvasRange.Clamp(options.Frames, images.Count);
            input.CheckFrameSize(width, height);
            input.CheckMemory(bandBytes + ((long)width * height * TPixel.Layout.BytesPerPixel * count));
            raster = input.CreateRaster<TPixel>(width, height);
            Rgba8[] row = ArrayPool<Rgba8>.Shared.Rent(width);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    Frame<TPixel> frame = i == 0 ? raster.Frames[0] : input.AddFrame(raster);
                    Draw(input, images[first + i], options, frame, row.AsSpan(0, width));
                }
            }
            finally
            {
                ArrayPool<Rgba8>.Shared.Return(row);
            }

            raster.Metadata.FormatDetails = Details(input, images[first], options);
            foreach (SixelImage image in images)
            {
                if (image.CutOffAt >= 0)
                {
                    CheckStrict(input, options, image.CutOffAt);
                    input.Warn(raster, "Sixel.CutOff", CutOffWarning, image.CutOffAt);
                }
            }

            Raster<TPixel> result = raster;
            raster = null;
            return result;
        }
        finally
        {
            raster?.Dispose();
            foreach (SixelImage image in images)
            {
                image.Dispose();
            }
        }
    }

    public IndexedImage ReadIndexed(EgamiInput input, ReaderOptions options)
    {
        using SixelParser parser = new(input, SixelPixels.Indexes);
        using SixelImage image = parser.Read() ?? throw NoImage(input);
        if (parser.Repainted)
        {
            throw new NotSupportedException("Sixel: a color register is redefined after drawing with it, so the image has no one palette; use Raster.Load.");
        }

        if (image.CutOffAt >= 0)
        {
            CheckStrict(input, options, image.CutOffAt);
        }

        int width = image.Width;
        int height = OutputHeight(input, image, options);
        byte[] indices = IndexedImage.RentIndices(input, width, height);
        try
        {
            // Registers below 256 keep their numbers as indices; the background and higher registers take free ones.
            Span<bool> taken = stackalloc bool[256];
            taken.Clear();
            foreach ((int register, _) in parser.Painted)
            {
                if (register < 256)
                {
                    taken[register] = true;
                }
            }

            bool unset = HasUnset(image, width);
            bool transparent = image.BackgroundMode == 1;
            uint background = 0;
            int clear = -1;
            if (unset)
            {
                Rgba8? chosen = ((options as SixelReaderOptions) ?? SixelReaderOptions.Default).Background;
                background = transparent ? 0 : chosen is { } given ? System.Runtime.CompilerServices.Unsafe.BitCast<Rgba8, uint>(given) : image.Background;
                bool registerZero = !transparent && chosen is null
                    && parser.Painted.All(p => p.Register != 0 || p.Color == image.Background);
                clear = registerZero ? 0 : Free(taken, parser.Defined);
                taken[clear] = true;
            }

            Span<byte> map = stackalloc byte[257];
            map[0] = (byte)Math.Max(clear, 0);
            for (int i = 0; i < parser.Painted.Count; i++)
            {
                int register = parser.Painted[i].Register;
                int index = register < 256 ? register : Free(taken, parser.Defined);
                taken[index] = true;
                map[i + 1] = (byte)index;
            }

            int entries = 1;
            for (int i = 0; i < 256; i++)
            {
                if (taken[i] || parser.Defined.Contains(i))
                {
                    entries = i + 1;
                }
            }

            Rgba8[] colors = new Rgba8[entries];
            for (int i = 0; i < entries; i++)
            {
                colors[i] = SixelColors.Unpack(parser.ColorOf(i));
            }

            for (int i = 0; i < parser.Painted.Count; i++)
            {
                colors[map[i + 1]] = SixelColors.Unpack(parser.Painted[i].Color);
            }

            if (unset)
            {
                colors[clear] = SixelColors.Unpack(background);
            }

            Indices(image, map, indices, width, height);
            SixelDetails details = Details(input, image, options);
            details.ColorRegistersUsed = parser.Painted.Count;
            RasterMetadata metadata = new() { FormatName = SixelFormat.Info.Name, FormatDetails = details };
            if (image.CutOffAt >= 0)
            {
                input.Warn(metadata, "Sixel.CutOff", CutOffWarning, image.CutOffAt);
            }

            Palette palette = Palette.FromColors(colors, unset && colors[clear].A == 0 ? clear : null);
            return new IndexedImage(indices, width, height, palette, 8, metadata, input.Context, new IndexedDisplay(Rgba8.Black, -1, null, null));
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(indices);
            throw;
        }
    }

    private const string CutOffWarning = "The sixel data ends without a string terminator; what was drawn is kept.";

    private static CorruptDataException NoImage(EgamiInput input) => input.Corrupt(0, "The data holds no sixel image with a size.");

    private static void CheckStrict(EgamiInput input, ReaderOptions options, long offset)
    {
        if (options.Recovery == RecoveryMode.Strict)
        {
            throw input.Corrupt(offset, "The sixel data ends without a string terminator.");
        }
    }

    /// <summary>Returns the lowest index no pixel takes, passing over registers the file defines while it can.</summary>
    private static int Free(ReadOnlySpan<bool> taken, HashSet<int> defined)
    {
        for (int i = 0; i < 256; i++)
        {
            if (!taken[i] && !defined.Contains(i))
            {
                return i;
            }
        }

        int free = taken.IndexOf(false);
        return free >= 0 ? free : throw new NotSupportedException("Sixel: the image needs more than 256 palette entries; use Raster.Load.");
    }

    private static bool Stretches(SixelImage image, ReaderOptions options) =>
        options is SixelReaderOptions { ApplyAspectRatio: true } && image.Pan > image.Pad;

    /// <summary>Returns the height of the image as read: stretched when the options ask and the pixels are tall.</summary>
    private static int OutputHeight(EgamiInput input, SixelImage image, ReaderOptions options)
    {
        if (!Stretches(image, options))
        {
            return image.Height;
        }

        long height = (((long)image.Height * image.Pan) + (image.Pad / 2)) / image.Pad;
        input.CheckFrameSize(image.Width, height);
        return (int)height;
    }

    private static SixelDetails Details(EgamiInput input, SixelImage image, ReaderOptions options)
    {
        SixelDetails details = image.Details();
        if (Stretches(image, options))
        {
            details.PixelAspectRatio = 1;
        }

        return details;
    }

    /// <summary>Returns image row <paramref name="y"/>'s drawn pixels, which may stop before the image's width.</summary>
    private static ReadOnlySpan<uint> Drawn(SixelImage image, int y)
    {
        int band = y / 6;
        return band < image.Bands.Count && image.Bands[band].Pixels is not null ? image.Bands[band].Row(y % 6, image.Width) : default;
    }

    /// <summary>Draws an image at the frame's top left; what it does not cover stays transparent.</summary>
    private static void Draw<TPixel>(EgamiInput input, SixelImage image, ReaderOptions options, Frame<TPixel> frame, Span<Rgba8> row)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Rgba8? chosen = (options as SixelReaderOptions)?.Background;
        uint background = image.BackgroundMode == 1 ? 0
            : chosen is { } given ? System.Runtime.CompilerServices.Unsafe.BitCast<Rgba8, uint>(given) : image.Background;
        int height = OutputHeight(input, image, options);
        Span<uint> pixels = MemoryMarshal.Cast<Rgba8, uint>(row);
        for (int y = 0; y < frame.Plane.Height; y++)
        {
            input.CancellationToken.ThrowIfCancellationRequested();
            pixels.Clear();
            if (y < height)
            {
                Span<uint> inside = pixels[..image.Width];
                Drawn(image, (int)((long)y * image.Height / height)).CopyTo(inside);
                if (background != 0)
                {
                    inside.Replace(0u, background);
                }
            }

            PixelConvert.Convert<Rgba8, TPixel>(row, frame.Row(y));
        }
    }

    private static bool HasUnset(SixelImage image, int width)
    {
        for (int y = 0; y < image.Height; y++)
        {
            ReadOnlySpan<uint> drawn = Drawn(image, y);
            if (drawn.Length < width || drawn.Contains(0u))
            {
                return true;
            }
        }

        return false;
    }

    private static void Indices(SixelImage image, ReadOnlySpan<byte> map, byte[] indices, int width, int height)
    {
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<uint> drawn = Drawn(image, (int)((long)y * image.Height / height));
            Span<byte> target = indices.AsSpan(y * width, width);
            target.Fill(map[0]);
            for (int x = 0; x < drawn.Length; x++)
            {
                target[x] = map[(int)drawn[x]];
            }
        }
    }
}
