using System.Runtime.InteropServices;

using Egami.Formats;
using Egami.Formats.JpegXr;
using Egami.Pixels;

namespace Egami.Fuzz;

/// <summary>
/// The jpegxr target: JXR, HD Photo and JPX files loaded strictly and leniently, probed and their metadata read, then one
/// more way picked from the input's hash: several threads, which must give the pixels of one; a region, which must be that
/// part of the whole; a reduced size; bands left out; the stored channels; or SampleImage.Load. Only EgamiExceptions may
/// escape, and NotSupportedException where the pixel format has no pixel type or no integer samples.
/// </summary>
internal static class JpegXrFuzzTarget
{
    public static void Load(byte[] data, EgamiContext context)
    {
        context = context with { Formats = [JpegXrFormat.Info], Limits = context.Limits with { MaxPixels = 1_000_000 } };
        try
        {
            Raster.ReadMetadata(data, context);
        }
        catch (EgamiException)
        {
        }

        using Raster<Rgba16>? strict = Try(data, context, new ReaderOptions { Recovery = RecoveryMode.Strict });
        using Raster<Rgba16>? lenient = Try(data, context, new ReaderOptions { Recovery = RecoveryMode.Lenient });
        RasterInfo info;
        try
        {
            info = Raster.Probe(data, context);
        }
        catch (EgamiException)
        {
            if (strict is not null)
            {
                throw new InvalidOperationException("A file loads but cannot be probed.");
            }

            return;
        }

        uint hash = 2166136261;
        foreach (byte b in data)
        {
            hash = (hash ^ b) * 16777619;
        }

        // The file's own pixels, which packs other than the conversion above.
        try
        {
            using Raster natural = Raster.Load(data, context, new ReaderOptions { Recovery = RecoveryMode.Lenient });
            if (natural.Width != info.Width || natural.Height != info.Height)
            {
                throw new InvalidOperationException("A file loads at another size than it probes.");
            }
        }
        catch (Exception e) when (e is EgamiException or NotSupportedException)
        {
        }

        int pick = (int)(hash % 6);
        int x = (int)((hash >> 8) % (uint)info.Width);
        int y = (int)((hash >> 16) % (uint)info.Height);
        Rect region = new(x, y, 1 + (int)((hash >> 4) % (uint)(info.Width - x)), 1 + (int)((hash >> 12) % (uint)(info.Height - y)));
        int scale = (hash & 0x100) == 0 ? 4 : 16;
        Size reduced = new((info.Width + scale - 1) / scale, (info.Height + scale - 1) / scale);
        JpegXrBands bands = (JpegXrBands)((hash >> 20) % 4);
        switch (pick)
        {
            case 0:
                {
                    // Several threads decode, or fail, as one does.
                    EgamiContext several = context with { MaxParallelism = 4 };
                    foreach ((RecoveryMode recovery, Raster<Rgba16>? one) in new[] { (RecoveryMode.Strict, strict), (RecoveryMode.Lenient, lenient) })
                    {
                        using Raster<Rgba16>? four = Try(data, several, new JpegXrReaderOptions { Recovery = recovery, ForcePipeline = true });
                        if ((four is null) != (one is null))
                        {
                            throw new InvalidOperationException($"A {recovery} load succeeds on one thread count only.");
                        }

                        if (one is not null)
                        {
                            Same(one, four!, new Rect(0, 0, one.Width, one.Height), "threads");
                        }
                    }

                    break;
                }

            case 1:
                {
                    using Raster<Rgba16>? part = Try(data, context, new ReaderOptions { Region = region });
                    if (strict is not null)
                    {
                        if (part is null)
                        {
                            throw new InvalidOperationException($"A region of a whole file does not load: {region}.");
                        }

                        Same(strict, part, region, "region");
                    }

                    break;
                }

            case 2:
                {
                    using Raster<Rgba16>? small = Try(data, context, new JpegXrReaderOptions { MinimumSize = reduced, Bands = bands, Recovery = RecoveryMode.Lenient });
                    using Raster<Rgba16>? piece = Try(data, context, new ReaderOptions { Region = region, MinimumSize = new Size(1, 1) });
                    break;
                }

            case 3:
                {
                    using Raster<Rgba16>? coarse = Try(data, context, new JpegXrReaderOptions { Bands = bands, Recovery = RecoveryMode.Lenient });
                    using Raster<Rgba16>? threaded = Try(data, context with { MaxParallelism = 4 }, new JpegXrReaderOptions { Bands = bands, Region = region, ForcePipeline = true });
                    break;
                }

            case 4:
                {
                    try
                    {
                        using Raster stored = Raster.Load(data, context, new JpegXrReaderOptions { Components = JpegXrComponents.Raw, Region = region, Recovery = RecoveryMode.Lenient });
                    }
                    catch (Exception e) when (e is EgamiException or NotSupportedException)
                    {
                    }

                    break;
                }

            default:
                try
                {
                    SampleImage.Load(data, context, new JpegXrReaderOptions { Bands = bands, Recovery = RecoveryMode.Lenient });
                }
                catch (Exception e) when (e is EgamiException or NotSupportedException)
                {
                }

                break;
        }
    }

    private static Raster<Rgba16>? Try(byte[] data, EgamiContext context, ReaderOptions options)
    {
        try
        {
            return Raster.Load<Rgba16>(data, context, options);
        }
        catch (Exception e) when (e is EgamiException or NotSupportedException)
        {
            return null;
        }
    }

    private static void Same(Raster<Rgba16> whole, Raster<Rgba16> part, Rect at, string what)
    {
        if (part.Width != at.Width || part.Height != at.Height)
        {
            throw new InvalidOperationException($"{what}: {part.Width}x{part.Height} for {at.Width}x{at.Height}.");
        }

        for (int y = 0; y < at.Height; y++)
        {
            if (!MemoryMarshal.AsBytes(part.Row(y)).SequenceEqual(MemoryMarshal.AsBytes(whole.Row(at.Y + y).Slice(at.X, at.Width))))
            {
                throw new InvalidOperationException($"{what}: row {y} of {at} differs.");
            }
        }
    }
}
