using Egami.Operations.Scopes;
using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// Runs a blur as if everything past the image's edges were one color. The blur repeats its input's edge pixels, so a border of
/// <paramref name="block"/> pixels, one whole block of a blur at a reduced size, stands for the color all the way out.
/// </summary>
internal sealed class OutsideColorOperation(FastBlurOperation blur, Rgba8 color, int block) : IRasterOperation
{
    /// <summary>Gets the blur.</summary>
    internal FastBlurOperation Blur => blur;

    public Size OutputSize(Size input) => input;

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        // The image starts on a block boundary and the far border is a whole block, so reduced blocks fall where they did.
        int width = input.Source.Width, height = input.Source.Height;
        int wide = (((width + block - 1) / block) + 2) * block, tall = (((height + block - 1) / block) + 2) * block;
        PixelPlane<TPixel> padded = ScopeRunner.Scratch(input, wide, tall);
        PixelPlane<TPixel> blurred = ScopeRunner.Scratch(input, wide, tall);
        try
        {
            TPixel fill = TPixel.FromRgba8(color);
            for (int y = 0; y < tall; y++)
            {
                padded.Row(y).Fill(fill);
            }

            ScopeRunner.Copy(input.Source, new Rect(0, 0, width, height), padded, new Point(block, block));
            blur.Run(new OperationInput<TPixel>(padded, blurred, input.Context, input.FrameIndex, input.CancellationToken) { Memory = input.Memory });
            ScopeRunner.Copy(blurred, new Rect(block, block, width, height), input.Destination, new Point(0, 0));
        }
        finally
        {
            padded.Dispose();
            blurred.Dispose();
        }
    }
}
