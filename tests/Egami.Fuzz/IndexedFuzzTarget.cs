using Egami;
using Egami.Formats;
using Egami.Formats.Png;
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
