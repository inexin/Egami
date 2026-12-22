namespace Egami.QuickTime;

// What the decoders paint on. Implementations are structs, so the calls are inlined; Set ignores a point outside.
internal interface IQuickTimeCanvas
{
    int Width { get; }

    int Height { get; }

    void Set(int x, int y, RgbaColor color);
}
