using System.Runtime.CompilerServices;

using Egami.Colors;
using Egami.Metadata;
using Egami.Operations.Geometry;
using Egami.Pixels;

namespace Egami.Operations.Color;

/// <summary>
/// Converts pixels in place from the raster's encoding to another of the same model. Recorded unbound; the pipeline binds it to
/// the encoding the raster has at that point in the chain (<see cref="Bind"/>), and records the new encoding in the metadata.
/// </summary>
internal sealed class ConvertColorOperation(ColorProfile target, ColorTransformOptions options, ColorProfile? source = null, HdrMetadata? hdr = null) : IRasterOperation, IUpdatesColor
{
    public ColorProfile Target => target;

    public ColorProfile? Source => source;

    public ColorTransformOptions Options => options;

    public ConvertColorOperation Bind(ColorProfile from, HdrMetadata? hdrMetadata) => new(target, options, from, hdrMetadata);

    public Size OutputSize(Size input) => input;

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (ColorTransform.ModelOf<TPixel>() is not ColorModel model)
        {
            OperationRows.CopyIfSeparate(input);   // an alpha mask has no color
            return;
        }

        ColorProfile from = ForPixels(source ?? ColorProfile.Srgb, model);
        ColorProfile to = ForPixels(target, model);
        if (to.Model != model)
        {
            throw new InvalidOperationException(
                $"ConvertColor converts in place, so it keeps the pixel model ({model}); '{target.Name}' is {target.Model}. Use Raster.ConvertColor<TTo> to change the pixel type.");
        }

        ColorTransform transform = ColorTransform.CreateFor(from, to, options, hdr, input.Context);
        if (transform.IsIdentity && input.IsInPlace)
        {
            return;
        }

        PixelPlane<TPixel> src = input.Source, dst = input.Destination;
        input.ForEachBand((start, end) =>
        {
            for (int y = start; y < end; y++)
            {
                transform.Apply<TPixel, TPixel>(src.Row(y), dst.Row(y));
            }
        });
    }

    public void UpdateMetadata(RasterMetadata metadata, ColorModel? pixels) => Record(metadata, target, options, pixels);

    /// <summary>
    /// Records that pixels of <paramref name="pixels"/> are now in <paramref name="target"/>: gray pixels keep what the target says of
    /// curve and white, but a profile written into the file is a gray one.
    /// </summary>
    internal static void Record(RasterMetadata metadata, ColorProfile target, ColorTransformOptions options, ColorModel? pixels)
    {
        metadata.SetColorProfile(target, options);
        FitProfile(metadata, target, pixels);
    }

    /// <summary>Replaces a recorded profile for <paramref name="target"/> with its gray form when the pixels are gray.</summary>
    internal static void FitProfile(RasterMetadata metadata, ColorProfile target, ColorModel? pixels)
    {
        if (pixels != ColorModel.Gray || metadata.IccProfile.IsEmpty)
        {
            return;
        }

        // A gray profile cannot say its samples are narrow range, so the code points do.
        if (target.IsNarrowRange)
        {
            metadata.CodePoints ??= target.ToCodePoints();
        }

        // Written once per target: building and writing the profile costs more than a small conversion may allocate.
        if (!GrayProfiles.TryGetValue(target, out byte[]? bytes))
        {
            if (ForPixels(target, ColorModel.Gray) is not { Model: ColorModel.Gray } gray)
            {
                return;
            }

            bytes = gray.ToIcc();
            GrayProfiles.AddOrUpdate(target, bytes);
        }

        metadata.SetGrayProfile(bytes);
    }

    private static readonly ConditionalWeakTable<ColorProfile, byte[]> GrayProfiles = [];

    /// <summary>
    /// Returns the encoding as pixels of <paramref name="model"/> read it: gray pixels take an RGB encoding's curve and white.
    /// Other mismatches keep the encoding, and the pixels are read in its model numerically.
    /// </summary>
    internal static ColorProfile ForPixels(ColorProfile profile, ColorModel model)
    {
        if (model == ColorModel.Gray && profile.Model == ColorModel.Rgb && profile.Transfer is TransferFunction curve)
        {
            if (profile.IsEquivalentTo(ColorProfile.Srgb))
            {
                return ColorProfile.GraySrgb;
            }

            if (profile.IsEquivalentTo(ColorProfile.LinearSrgb))
            {
                return ColorProfile.GrayLinear;
            }

            ColorProfile gray = ColorProfile.CreateGray(curve, profile.White, profile.Name);
            return profile.IsNarrowRange ? gray.ToNarrowRange(gray.Name) : gray;
        }

        return profile;
    }
}

/// <summary>A step that changes what the pixels' color values mean, and so the metadata that says it.</summary>
internal interface IUpdatesColor
{
    /// <summary>Records in <paramref name="metadata"/> what the values mean after this step.</summary>
    /// <param name="metadata">The raster's metadata.</param>
    /// <param name="pixels">The color model of the raster's pixels, when the caller knows it.</param>
    void UpdateMetadata(RasterMetadata metadata, ColorModel? pixels);
}
