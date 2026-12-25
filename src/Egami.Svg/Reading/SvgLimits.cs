using System.Numerics;

using Egami.Drawing;

namespace Egami.Svg.Reading;

/// <summary>
/// The limits an SVG load works within, taken from the context's <see cref="SafetyLimits"/> so one set of limits governs every
/// untrusted input: the file (after gzip) is bounded by MaxTotalBytes, entity expansion by MaxMetadataBytes, and the element
/// count scales with MaxTotalBytes. Nesting and reference depths are fixed: deeper files are not drawn by browsers either.
/// </summary>
internal sealed class SvgLimits
{
    /// <summary>The deepest element nesting read, 256 levels.</summary>
    public const int MaxDepth = 256;

    /// <summary>How many use, pattern, marker, mask, clip path, filter and nested image levels a reference chain may take.</summary>
    public const int MaxReferenceDepth = 32;

    /// <summary>
    /// How deep the resolved tree may get, counting what use references add. Also bounded by the stack of the calling thread.
    /// </summary>
    public const int MaxTreeDepth = 512;

    /// <summary>
    /// The largest coordinate or size drawing works with: products of two such values are still finite floats. Far beyond
    /// any real document.
    /// </summary>
    public const float MaxCoordinate = 1e18f;

    /// <summary>The largest magnitude <see cref="Clamp(float)"/> leaves.</summary>
    private const float MaxClamped = 1e15f;

    /// <summary>Whether a number is finite and no larger than <see cref="MaxCoordinate"/>.</summary>
    public static bool IsSane(float value) => MathF.Abs(value) <= MaxCoordinate;

    /// <summary>Whether every edge of a rectangle is sane.</summary>
    public static bool IsSane(RectF r) => IsSane(r.X) && IsSane(r.Y) && IsSane(r.Width) && IsSane(r.Height);

    /// <summary>A number brought into range: 0 for one that is not a number.</summary>
    public static float Clamp(float value) => float.IsNaN(value) ? 0 : Math.Clamp(value, -MaxClamped, MaxClamped);

    /// <summary>A rectangle with each of its numbers brought into range.</summary>
    public static RectF Clamp(RectF r) => new(Clamp(r.X), Clamp(r.Y), Clamp(r.Width), Clamp(r.Height));

    /// <summary>Whether a matrix's elements are finite, as paints and canvases require.</summary>
    public static bool HasFiniteElements(Matrix3x2 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M31) && float.IsFinite(m.M32);

    public SvgLimits(SafetyLimits limits)
    {
        MaxBytes = limits.MaxTotalBytes;
        MaxEntityCharacters = limits.MaxMetadataBytes;
        MaxElements = Math.Max(10_000, limits.MaxTotalBytes / 256);
        MaxPathCommands = Math.Max(100_000, limits.MaxTotalBytes / 64);
    }

    /// <summary>Gets the largest file read, in bytes after gzip.</summary>
    public long MaxBytes { get; }

    /// <summary>Gets the most characters entities may expand to, in total.</summary>
    public long MaxEntityCharacters { get; }

    /// <summary>Gets the most elements a document may hold, counting copies made by use.</summary>
    public long MaxElements { get; }

    /// <summary>Gets the most path commands one path may have.</summary>
    public long MaxPathCommands { get; }
}
