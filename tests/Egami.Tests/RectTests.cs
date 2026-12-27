namespace Egami.Tests;

/// <summary>Rectangles whose far edge is past what an int holds.</summary>
public class RectTests
{
    [Fact]
    public void ARectangleReachingPastIntIsNotContained()
    {
        Rect image = new(0, 0, 100, 100);
        Assert.False(image.Contains(new Rect(0, 5, 10, int.MaxValue)));
        Assert.False(image.Contains(new Rect(1, 0, int.MaxValue, 1)));
        Assert.True(new Rect(10, 10, int.MaxValue, int.MaxValue).Contains(new Point(20, 20)));
    }

    [Fact]
    public void EverythingFromAPointIntersectsTheImage()
    {
        Rect from = new(10, 10, int.MaxValue, int.MaxValue);
        Assert.Equal(new Rect(10, 10, 90, 90), new Rect(0, 0, 100, 100).Intersect(from));
        Assert.Equal(new Rect(10, 10, 90, 90), from.Intersect(new Rect(0, 0, 100, 100)));
    }
}
