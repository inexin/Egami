using Egami.Operations.Scopes;
using Egami.Pixels;

namespace Egami.Operations.Filters;

/// <summary>
/// Moves the image by whole pixels and blurs it, as if everything past the image's edges were one color. The blur repeats its
/// input's edge pixels, so a border of <paramref name="block"/> pixels, one whole block of a blur at a reduced size, stands for
/// the color all the way out. A side the image moves toward gets a wider border, up to what the blur reaches, which keeps what
/// moved past the edge there for the blur.
/// </summary>
internal sealed class OutsideColorOperation(IRasterOperation blur, (int X, int Y) reach, Rgba8 color, int block, int dx = 0, int dy = 0) : IRasterOperation
{
    /// <summary>Gets how far the blur reads past a pixel.</summary>
    internal (int X, int Y) ReadReach => reach;

    /// <summary>Gets how far the image moves, across and down.</summary>
    internal (int X, int Y) Shift => (dx, dy);

    public Size OutputSize(Size input) => input;

    public void Run<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        // The image starts on a block boundary and the borders are whole blocks, so reduced blocks fall where they did.
        int width = input.Source.Width, height = input.Source.Height;
        (int reachX, int reachY) = reach;
        int left = Border(-dx, reachX), top = Border(-dy, reachY);
        int wide = left + ((width + block - 1) / block * block) + Border(dx, reachX);
        int tall = top + ((height + block - 1) / block * block) + Border(dy, reachY);
        PixelPlane<TPixel> padded = ScopeRunner.Scratch(input, wide, tall);
        PixelPlane<TPixel>? scratch = null;
        try
        {
            PixelPlane<TPixel> blurred = scratch = ScopeRunner.Scratch(input, wide, tall);
            TPixel fill = TPixel.FromRgba8(color);
            for (int y = 0; y < tall; y++)
            {
                padded.Row(y).Fill(fill);
            }

            Rect moved = new Rect(left + dx, top + dy, width, height).Intersect(new Rect(0, 0, wide, tall));
            if (!moved.IsEmpty)
            {
                ScopeRunner.Copy(input.Source, new Rect(moved.X - left - dx, moved.Y - top - dy, moved.Width, moved.Height), padded, new Point(moved.X, moved.Y));
            }

            blur.Run(new OperationInput<TPixel>(padded, blurred, input.Context, input.FrameIndex, input.CancellationToken) { Memory = input.Memory });
            ScopeRunner.Copy(blurred, new Rect(left, top, width, height), input.Destination, new Point(0, 0));
        }
        finally
        {
            padded.Dispose();
            scratch?.Dispose();
        }
    }

    // One block, and on a side the image moves toward, the blocks for what moved past it and can still be read.
    private int Border(int toward, int reach) => block + ((Math.Clamp(toward, 0, reach) + block - 1) / block * block);
}
