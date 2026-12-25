using System.Numerics;

using Egami.Drawing;
using Egami.Operations;

namespace Egami.Metafiles.Tests;

/// <summary>A canvas that draws nothing and counts what it is asked to do.</summary>
internal sealed class CountingCanvas() : Canvas(200, 200)
{
    public int Clips { get; private set; }

    public int Paths { get; private set; }

    /// <summary>Gets the sizes of the images that paths were filled with.</summary>
    public List<(int Width, int Height)> Images { get; } = [];

    protected override void OnClipPath(Drawing.Path path, ClipOp op, bool antialias) => Clips++;

    protected override void OnDrawPath(Drawing.Path path, Stroke? stroke, Paint paint)
    {
        Paths++;
        if (paint is ImagePaint image)
        {
            Images.Add((image.Image.Width, image.Image.Height));
        }
    }

    protected override void OnDrawImage(Raster image, RectF source, RectF destination, SamplingOptions sampling, Paint? paint) =>
        Images.Add((image.Width, image.Height));
}
