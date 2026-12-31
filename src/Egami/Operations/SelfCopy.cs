using Egami.Pixels;

namespace Egami.Operations;

/// <summary>
/// A step that takes pixels from another raster, which may be the one being changed: the chain then keeps that raster's planes
/// until it ends, though its own frames have moved to new ones.
/// </summary>
internal interface IReadsRaster
{
    /// <summary>Gets the raster the step reads, or <see langword="null"/> when it reads none.</summary>
    Raster? Reads { get; }

    /// <summary>Says, as the step is added to a chain, that the raster it reads is the one the chain changes.</summary>
    void ReadsChanging()
    {
    }
}

/// <summary>
/// The copy a step reads when the raster it takes pixels from is the one being changed. It is made while the first frame runs and
/// kept for the frames after it, so every frame reads the same pixels. A step and the steps a scope makes from it share one.
/// </summary>
internal sealed class SelfCopy
{
    private Raster? _copy;

    /// <summary>Returns the raster to read for this frame: <paramref name="source"/> itself, or the copy of it.</summary>
    internal Raster Read<TPixel>(Raster source, OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (_copy is not null && input.FrameIndex > 0)
        {
            return _copy;
        }

        Release();
        if (!source.HasPlane(input.Source) && !source.HasPlane(input.Destination))
        {
            return source;
        }

        return _copy = source.Derive(_ => { });
    }

    /// <summary>Returns the copy's memory once the last frame has read it.</summary>
    internal void Done<TPixel>(OperationInput<TPixel> input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        if (_copy is not null && input.FrameIndex >= _copy.FrameCount - 1)
        {
            Release();
        }
    }

    internal void Release()
    {
        _copy?.Dispose();
        _copy = null;
    }
}
