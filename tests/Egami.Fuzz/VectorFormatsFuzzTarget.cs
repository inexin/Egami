using Egami.Drawing;
using Egami.Formats;
using Egami.Pixels;
using Egami.VectorFormats;

namespace Egami.Fuzz;

/// <summary>
/// OpenDocument and CorelDRAW drawings: <see cref="VectorDrawing.Load(ReadOnlyMemory{byte}, VectorLoadOptions?)"/> with a password (so the
/// decryption is reached), every page drawn on a small raster and recorded on a <see cref="PictureRecorder"/>, then Probe and Load
/// through <see cref="VectorFormat.Odg"/> and <see cref="VectorFormat.Cdr"/>. Only an <see cref="EgamiException"/> may come out.
/// </summary>
internal static class VectorFormatsFuzzTarget
{
    public static void Run(Stream stream, EgamiContext context)
    {
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        byte[] data = copy.ToArray();
        try
        {
            VectorDrawing drawing = VectorDrawing.Load(data, new VectorLoadOptions { Context = context, Password = "fuzz" });
            foreach (VectorPage page in drawing.Pages.Take(4))
            {
                using Raster<Rgba8> raster = page.Rasterize<Rgba8>(new VectorRenderOptions { Width = 64, Height = 64, Context = context });
                using PictureRecorder recorder = new(new RectF(0, 0, 64, 64));
                page.Draw(recorder, new RectF(0, 0, 64, 64));
            }
        }
        catch (EgamiException)
        {
        }

        EgamiContext odg = context.WithFormat(VectorFormat.Odg).WithFormat(VectorFormat.Cdr);
        try
        {
            ReaderOptions options = new VectorDecodeOptions { Dpi = 9 };
            _ = Raster.Probe(data, odg, options);
            using Raster raster = Raster.Load(data, odg, options);
        }
        catch (EgamiException)
        {
        }
    }
}
