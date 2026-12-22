namespace Egami.QuickTime;

// What the decoders paint on. Implementations are structs, so the calls are inlined; Set ignores a point outside.
internal interface IQuickTimeCanvas
{
    int Width { get; }

    int Height { get; }

    void Set(int x, int y, RgbaColor color);

    // count pixels of one color from (x, y), clipped to the canvas.
    void Fill(int x, int y, int count, RgbaColor color);

    // The pixels of RGB 555, 24-bit RGB or 32-bit ARGB data (depth says which) from (x, y), clipped to the canvas.
    void Row(int x, int y, ReadOnlySpan<byte> data, int depth, bool keepAlpha);

    // A 4x4 block of palette indices with its top left corner at (x, y), clipped to the canvas.
    void Block(int x, int y, ReadOnlySpan<byte> indices, ReadOnlySpan<RgbaColor> palette);
}
