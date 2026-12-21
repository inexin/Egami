using Egami.Formats.Extended.MacGraphics;

namespace Egami.Formats.Extended.QuickDraw;

/// <summary>
/// A QuickDraw region: an arbitrary set of pixels, built from shapes and combined with set operations. Regions are
/// immutable; every operation returns a new one. Coordinates are 16-bit like QuickDraw's.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="quickdraw-port"/>
/// </example>
public sealed class QuickDrawRegion
{
    internal QuickDrawRegion(Region region) => Inner = region;

    internal Region Inner { get; }

    /// <summary>Gets the empty region.</summary>
    public static QuickDrawRegion Empty { get; } = new(Region.Empty);

    /// <summary>Gets a value indicating whether the region holds no pixels.</summary>
    public bool IsEmpty => Inner.IsEmpty;

    /// <summary>Gets the smallest rectangle that holds the region.</summary>
    public Rect Bounds => QuickDrawPort.ToRect(Inner.BoundingBox);

    /// <summary>Creates the region a rectangle covers.</summary>
    /// <param name="rect">The rectangle.</param>
    /// <returns>The region.</returns>
    /// <exception cref="System.ArgumentOutOfRangeException">A coordinate is outside the 16-bit range QuickDraw has.</exception>
    public static QuickDrawRegion FromRect(Rect rect) => new(Region.FromRect(QuickDrawPort.ToMac(rect)));

    /// <summary>Creates the region an oval inscribed in a rectangle covers, as <c>PaintOval</c> paints it.</summary>
    /// <param name="rect">The rectangle.</param>
    /// <returns>The region.</returns>
    /// <exception cref="System.ArgumentOutOfRangeException">A coordinate is outside the 16-bit range QuickDraw has.</exception>
    public static QuickDrawRegion FromOval(Rect rect) => new(Region.Oval(QuickDrawPort.ToMac(rect)));

    /// <summary>Creates the region a polygon's interior covers (the even-odd rule, as <c>PaintPoly</c> fills it).</summary>
    /// <param name="points">The corners; at least three make an interior.</param>
    /// <returns>The region.</returns>
    /// <exception cref="System.ArgumentNullException"><paramref name="points"/> is null.</exception>
    /// <exception cref="System.ArgumentOutOfRangeException">A coordinate is outside the 16-bit range QuickDraw has, or there are more than 32,000 points.</exception>
    public static QuickDrawRegion FromPolygon(System.Collections.Generic.IReadOnlyList<Point> points) => new(Region.Polygon(QuickDrawPort.ToMac(points)));

    /// <summary>Returns the pixels in either region.</summary>
    /// <param name="other">The other region.</param>
    /// <returns>The union.</returns>
    public QuickDrawRegion Union(QuickDrawRegion other) => new(Inner.Union(Check(other)));

    /// <summary>Returns the pixels in both regions.</summary>
    /// <param name="other">The other region.</param>
    /// <returns>The intersection.</returns>
    public QuickDrawRegion Intersect(QuickDrawRegion other) => new(Inner.Intersect(Check(other)));

    /// <summary>Returns the pixels in this region and not in the other.</summary>
    /// <param name="other">The other region.</param>
    /// <returns>The difference.</returns>
    public QuickDrawRegion Difference(QuickDrawRegion other) => new(Inner.Difference(Check(other)));

    /// <summary>Returns the pixels in exactly one of the regions.</summary>
    /// <param name="other">The other region.</param>
    /// <returns>The exclusive or.</returns>
    public QuickDrawRegion Xor(QuickDrawRegion other) => new(Inner.Xor(Check(other)));

    /// <summary>Returns the region moved by an offset.</summary>
    /// <param name="dx">Columns to the right.</param>
    /// <param name="dy">Rows down.</param>
    /// <returns>The moved region.</returns>
    /// <exception cref="System.ArgumentOutOfRangeException">The offset is outside the 16-bit range QuickDraw has.</exception>
    public QuickDrawRegion Offset(int dx, int dy)
    {
        QuickDrawPort.CheckShort(dx, nameof(dx));
        QuickDrawPort.CheckShort(dy, nameof(dy));
        return new(Inner.Offset(dx, dy));
    }

    /// <summary>Returns the region shrunk by an amount on every side (grown for a negative amount).</summary>
    /// <param name="dx">Columns off the left and right edges.</param>
    /// <param name="dy">Rows off the top and bottom edges.</param>
    /// <returns>The inset region.</returns>
    /// <exception cref="System.ArgumentOutOfRangeException">The amount is outside the 16-bit range QuickDraw has.</exception>
    public QuickDrawRegion Inset(int dx, int dy)
    {
        QuickDrawPort.CheckShort(dx, nameof(dx));
        QuickDrawPort.CheckShort(dy, nameof(dy));
        return new(Inner.Inset(dx, dy));
    }

    /// <summary>Returns whether a pixel is in the region.</summary>
    /// <param name="point">The pixel.</param>
    /// <returns><see langword="true"/> if the region holds it.</returns>
    public bool Contains(Point point) => Inner.Contains(point.X, point.Y);

    private static Region Check(QuickDrawRegion other)
    {
        System.ArgumentNullException.ThrowIfNull(other);
        return other.Inner;
    }
}
