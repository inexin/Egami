using Egami.Colors;
using Egami.Formats.Heic;
using Egami.Formats.Heif;

namespace Egami.Heic.Tests;

/// <summary>The planes to RGB rules of <see cref="HeicRgbConverter"/> the corpus does not hold.</summary>
public class HeicConverterTests
{
    private static HeifPlanes Planes(int depth, params ushort[] samples) =>
        new(1, 1, depth, 0, 0, samples.Length == 1, [.. samples.Select(s => new[] { s })], [.. samples.Select(_ => 1)]);

    private static int[] Convert(HeifPlanes color, HeifPlanes? alpha, int matrix, bool fullRange, bool premultiplied = false)
    {
        HeicRgbConverter converter = new(color, alpha, new ColorCodePoints(1, 13, (byte)matrix, fullRange), false, premultiplied);
        int[] row = new int[converter.Channels];
        converter.Row(0, 0, 1, row);
        return row;
    }

    // H.273 codes a limited-range identity's G, B and R, and YCgCo's luma, as luma from 16 to 235, and YCgCo's chroma as chroma.
    [Theory]
    [InlineData(0, 8, 16, 16, 16, 0)]
    [InlineData(0, 8, 235, 235, 235, 255)]
    [InlineData(0, 10, 64, 64, 64, 0)]
    [InlineData(0, 10, 940, 940, 940, 65535)]
    [InlineData(8, 8, 16, 128, 128, 0)]
    [InlineData(8, 8, 235, 128, 128, 255)]
    public void LimitedRangeIdentityAndYCgCoExpandToFullRange(int matrix, int depth, int y, int u, int v, int expected) =>
        Assert.Equal([expected, expected, expected], Convert(Planes(depth, (ushort)y, (ushort)u, (ushort)v), null, matrix, fullRange: false));

    // Full-range red premultiplied by an alpha of 128.
    [Theory]
    [InlineData(128, 128, 255)]
    [InlineData(64, 128, 128)]
    [InlineData(200, 128, 255)]
    [InlineData(0, 0, 0)]
    [InlineData(128, 255, 128)]
    public void PremultipliedColorLoadsAsStraightAlpha(int stored, int alpha, int expected) =>
        Assert.Equal([expected, 0, 0, alpha], Convert(Planes(8, 0, 0, (ushort)stored), Planes(8, (ushort)alpha), 0, fullRange: true, premultiplied: true));
}
