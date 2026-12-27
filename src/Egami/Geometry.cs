namespace Egami;

/// <summary>A position in pixels. X grows to the right and Y downward; the top-left pixel is (0, 0).</summary>
/// <param name="X">The column.</param>
/// <param name="Y">The row.</param>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Effects.cs" region="draw-image"/>
/// </example>
public readonly record struct Point(int X, int Y);

/// <summary>A rectangle of pixels: the top-left corner and a size.</summary>
/// <param name="X">The left column.</param>
/// <param name="Y">The top row.</param>
/// <param name="Width">The width, at least 0.</param>
/// <param name="Height">The height, at least 0.</param>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Effects.cs" region="draw-image-area"/>
/// </example>
public readonly record struct Rect(int X, int Y, int Width, int Height)
{
    /// <summary>Initializes a new instance of the <see cref="Rect"/> struct from a corner and a size.</summary>
    /// <param name="position">The top-left corner.</param>
    /// <param name="size">The size.</param>
    public Rect(Point position, Size size)
        : this(position.X, position.Y, size.Width, size.Height)
    {
    }

    /// <summary>Gets the column just past the right edge.</summary>
    public int Right => X + Width;

    /// <summary>Gets the row just past the bottom edge.</summary>
    public int Bottom => Y + Height;

    /// <summary>Gets the top-left corner.</summary>
    public Point Position => new(X, Y);

    /// <summary>Gets the size.</summary>
    public Size Size => new(Width, Height);

    /// <summary>Gets a value indicating whether the rectangle covers no pixels.</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>Returns whether the pixel at <paramref name="point"/> lies inside the rectangle.</summary>
    /// <param name="point">The pixel.</param>
    /// <returns><see langword="true"/> if the rectangle contains it.</returns>
    public bool Contains(Point point)
    {
        // In long, as X + Width or Y + Height can be past int.
        return point.X >= X && point.Y >= Y && point.X < (long)X + Width && point.Y < (long)Y + Height;
    }

    /// <summary>Returns whether <paramref name="other"/> lies entirely inside this rectangle.</summary>
    /// <param name="other">The other rectangle.</param>
    /// <returns><see langword="true"/> if this rectangle contains all of it.</returns>
    public bool Contains(Rect other)
    {
        return other.X >= X && other.Y >= Y && (long)other.X + other.Width <= (long)X + Width
            && (long)other.Y + other.Height <= (long)Y + Height;
    }

    /// <summary>Returns the overlap of two rectangles, which is empty when they do not overlap.</summary>
    /// <param name="other">The other rectangle.</param>
    /// <returns>The overlap.</returns>
    public Rect Intersect(Rect other)
    {
        int left = Math.Max(X, other.X);
        int top = Math.Max(Y, other.Y);
        long right = Math.Min((long)X + Width, (long)other.X + other.Width);
        long bottom = Math.Min((long)Y + Height, (long)other.Y + other.Height);
        return right > left && bottom > top
            ? new Rect(left, top, (int)Math.Min(right - left, int.MaxValue), (int)Math.Min(bottom - top, int.MaxValue))
            : new Rect(left, top, 0, 0);
    }
}
