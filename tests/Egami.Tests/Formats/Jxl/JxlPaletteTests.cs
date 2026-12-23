using Egami.Formats.Jxl;

namespace Egami.Tests.Formats.Jxl;

/// <summary>
/// The inverse palette transform on one channel, where its short cut (the indices become the samples where they lie) must not
/// be taken: every index below the delta count is a difference, and a palette may hold no colour at all.
/// </summary>
public class JxlPaletteTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void DeltaColoursAreAddedToTheirPrediction(int deltas)
    {
        // Predictor 1 is the sample to the left, so the two differences 5 and 7 add up along the row.
        List<JxlChannel> channels = Channels([5, 7], [0, 1, 0]);
        JxlTransforms.InversePalette(new JxlPalette(0, 1, 2, deltas, 1, new JxlWpParams()), channels, 8);
        Assert.Equal([5, 12, 17], Assert.Single(channels).Data);
    }

    [Fact]
    public void PaletteWithoutColoursTakesTheImplicitOnes()
    {
        List<JxlChannel> channels = Channels([], [0, 1]);
        JxlTransforms.InversePalette(new JxlPalette(0, 1, 0, 0, 0, new JxlWpParams()), channels, 8);
        Assert.Equal([32, 95], Assert.Single(channels).Data);
    }

    private static List<JxlChannel> Channels(int[] palette, int[] indices) =>
        [new JxlChannel(palette.Length, 1, -1, -1, palette), new JxlChannel(indices.Length, 1, 0, 0, indices)];
}
