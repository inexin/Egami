using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Png;

namespace Egami.Fuzz;

/// <summary>
/// The st2094-file target: ST 2094-50 metadata in files. A PNG loads (with its haTM, hRWL, cHRM and iCCP chunks) or fails with an
/// <see cref="EgamiException"/>, and a curve it has survives a save. Any other input is an ICC profile: reading its HAGC tag and
/// replacing or removing it must not throw, and a curve put in must read back.
/// </summary>
internal static class AdaptiveToneMapFileFuzzTarget
{
    private static readonly AdaptiveToneMap Added = new(HeadroomCurve.Standard(2));

    public static void Run(byte[] data, EgamiContext context)
    {
        if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]))
        {
            Png(data, context);
            return;
        }

        AdaptiveToneMap? read = IccToneMap.Read(data);
        foreach (AdaptiveToneMap toneMap in (AdaptiveToneMap[])[read ?? Added, Added])
        {
            ReadOnlyMemory<byte> with = IccToneMap.With(data, toneMap);
            if (with.Span.SequenceEqual(data))
            {
                continue;
            }

            ReadOnlyMemory<byte> without = IccToneMap.With(with, null);
            if (!toneMap.Equals(IccToneMap.Read(with.Span)) || IccToneMap.Read(without.Span) is not null)
            {
                throw new InvalidOperationException("The curve put in a profile does not read back, or stays when removed.");
            }
        }

        IccToneMap.With(data, null);
    }

    private static void Png(byte[] data, EgamiContext context)
    {
        try
        {
            using Raster raster = Raster.Load(data, context);
            if (raster.Metadata.FormatName != "PNG" || raster.Metadata.Hdr?.AdaptiveToneMap is not AdaptiveToneMap curve)
            {
                return;
            }

            MemoryStream saved = new();
            raster.Save(saved, PngFormat.Info);
            using Raster again = Raster.Load(saved.ToArray(), context);

            // Only an RGB profile holds the curve.
            if (IccToneMap.CanHold(again.Metadata.IccProfile.Span) && !curve.Equals(again.Metadata.Hdr?.AdaptiveToneMap)
                && IccToneMap.Read(raster.Metadata.IccProfile.Span) is not null)
            {
                throw new InvalidOperationException("The curve of the file's profile did not survive a save.");
            }
        }
        catch (Exception e) when (e is EgamiException or NotSupportedException)
        {
        }
    }
}
