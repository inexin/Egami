using Egami;
using Egami.Formats;
using Egami.Formats.Bmp;
using Egami.Formats.Gif;
using Egami.Formats.Png;
using Egami.Formats.Tga;
using Egami.Formats.Tiff;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Fuzz;

/// <summary>
/// The indexed target: loads a file's palette indices (every format that has them, PCX too), still and frame by frame. When Load reads the file too, the still's
/// colors must be Load's pixels, apart from the color under alpha 0, which an APNG's blending drops.
/// </summary>
internal static class IndexedFuzzTarget
{
    internal static void Run(byte[] data, EgamiContext context)
    {
        foreach (RecoveryMode recovery in new[] { RecoveryMode.Lenient, RecoveryMode.Strict })
        {
            ReaderOptions options = new() { Recovery = recovery };
            try
            {
                using IndexedImage image = IndexedImage.Load(data, context, options);
                using Raster<Rgba8> colors = image.ToRaster();
                Compare(data, context, options with { Frames = ..1 }, colors);
                RoundTrip(image, context);
            }
            catch (Exception e) when (e is EgamiException or NotSupportedException)
            {
            }

            try
            {
                using IndexedAnimation animation = IndexedAnimation.Load(data, context, options);
                foreach (IndexedAnimationFrame frame in animation.Frames)
                {
                    if (frame.Image.Indices.Length > 0)
                    {
                        frame.Image.ToRaster().Dispose();
                    }
                }
            }
            catch (Exception e) when (e is EgamiException or NotSupportedException)
            {
            }
        }
    }

    /// <summary>
    /// Saves the image as indices to every format that stores them and reads the result back: the indices must come back as
    /// they were, and the palette's colors with them. A file can hold an index past its palette, which Save refuses.
    /// </summary>
    private static void RoundTrip(IndexedImage image, EgamiContext context)
    {
        if (image.Palette.Count == 0 || (long)image.Width * image.Height > 4_000_000)
        {
            return;
        }

        foreach (FormatInfo format in new[] { PngFormat.Info, GifFormat.Info, BmpFormat.Info, TgaFormat.Info, TiffFormat.Info })
        {
            using MemoryStream stream = new();
            try
            {
                image.Save(stream, format);
            }
            catch (Exception e) when (e is InvalidOperationException or NotSupportedException or EgamiException)
            {
                continue;
            }

            stream.Position = 0;
            using IndexedImage back = IndexedImage.Load(stream, context);
            if (back.Width != image.Width || back.Height != image.Height || !back.Indices.SequenceEqual(image.Indices))
            {
                throw new InvalidOperationException($"{format.Name}: the indices did not come back as saved.");
            }

            for (int i = 0; i < image.Palette.Count; i++)
            {
                Rgba8 a = image.Palette.Colors[i], b = back.Palette.Colors[i];
                if (a.R != b.R || a.G != b.G || a.B != b.B)
                {
                    throw new InvalidOperationException($"{format.Name}: palette entry {i} is {b} after saving {a}.");
                }
            }
        }
    }

    private static void Compare(byte[] data, EgamiContext context, ReaderOptions options, Raster<Rgba8> colors)
    {
        Raster<Rgba8> loaded;
        try
        {
            loaded = Raster.Load<Rgba8>(data, context, options);
        }
        catch (EgamiException)
        {
            // Load composes a canvas for each frame it keeps, so it can break a limit the indices do not.
            return;
        }

        using (loaded)
        {
            if (loaded.Metadata.FormatDetails is PngDetails { DefaultImageIsFrame: false })
            {
                return;
            }

            if (loaded.Width != colors.Width || loaded.Height != colors.Height)
            {
                throw new InvalidOperationException("The indexed image's size is not Load's.");
            }

            for (int y = 0; y < loaded.Height; y++)
            {
                Span<Rgba8> expected = loaded.Frames[0].Row(y), actual = colors.Frames[0].Row(y);
                for (int x = 0; x < loaded.Width; x++)
                {
                    if (expected[x] != actual[x] && (expected[x].A != 0 || actual[x].A != 0))
                    {
                        throw new InvalidOperationException($"Pixel {x}, {y} is {actual[x]} from the indices and {expected[x]} from Load.");
                    }
                }
            }
        }
    }
}
