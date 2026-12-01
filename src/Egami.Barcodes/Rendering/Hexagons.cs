namespace Egami.Barcodes.Rendering;

/// <summary>The proportions of a hexagonal grid (ISO/IEC 16023 Figure 8), in modules: a module is a hexagon one module across its flats.</summary>
internal static class Hexagons
{
    /// <summary>The height of a hexagon, point to point: 2/√3.</summary>
    public const float Tall = 1.1547005f;

    /// <summary>The distance between the centres of neighbouring rows: √3/2.</summary>
    public const float Pitch = 0.8660254f;

    /// <summary>Returns the height of a grid of the given number of rows.</summary>
    public static float Height(int rows) => ((rows - 1) * Pitch) + Tall;
}
