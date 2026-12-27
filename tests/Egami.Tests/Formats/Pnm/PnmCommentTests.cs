using Egami.Formats;
using Egami.Formats.Pnm;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Pnm;

/// <summary>Comments a written file must give back.</summary>
public class PnmCommentTests
{
    [Fact]
    public void APamCommentKeepsItsLetters() => Assert.Equal("café", RoundTrip<Rgba8>("café"));

    [Fact]
    public void ACarriageReturnSplitsAPpmComment() => Assert.Equal("made by\nEgami", RoundTrip<Rgb8>("made by\rEgami"));

    [Fact]
    public void ALongPamCommentIsRead()
    {
        string comment = new('a', 5000);

        Assert.Equal(comment, RoundTrip<Rgba8>(comment));
    }

    private static string RoundTrip<TPixel>(string comment)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using Raster<TPixel> raster = Raster.Create<TPixel>(2, 2);
        raster.Metadata.Text.Add(new TextEntry("Comment", comment));
        using MemoryStream stream = new();
        raster.Save(stream, PnmFormat.Info);
        using Raster loaded = Raster.Load(stream.ToArray());
        return string.Join('\n', loaded.Metadata.Text.Where(t => t.Key == "Comment").Select(t => t.Value));
    }
}
