using System.Numerics;

using Egami.Drawing;
using Egami.GdiPlus;
using Egami.Pixels;

namespace Egami.Metafiles.Tests;

/// <summary>The size of a path gradient's mesh, whatever the brush holds.</summary>
public class PathGradientSizeTests
{
    private static Vector2[] Circle(int points) =>
        [.. Enumerable.Range(0, points).Select(i => new Vector2(MathF.Cos(i * MathF.Tau / points), MathF.Sin(i * MathF.Tau / points)) * 100)];

    [Theory]
    [InlineData(2000, 500, false)]
    [InlineData(2000, 500, true)]
    [InlineData(100_000, 2, false)]
    [InlineData(100_000, 2, true)]
    public void ManyPointsAndStopsMakeABoundedMesh(int points, int stops, bool preset)
    {
        GradientStop[] blend = [.. Enumerable.Range(0, stops).Select(i => new GradientStop(i / (stops - 1f), new Rgba8((byte)i, 0, 0, 255)))];
        Rgba8[] surround = [.. Enumerable.Range(0, points).Select(i => new Rgba8(0, (byte)i, 0, 255))];
        Mesh mesh = GdiPlusBrushes.PathGradient(Circle(points), Vector2.Zero, new Rgba8(255, 255, 255, 255), surround, blend, Matrix3x2.Identity, preset)!;
        Assert.InRange(mesh.Positions.Length, 3, (1 << 18) + 1);
    }
}
