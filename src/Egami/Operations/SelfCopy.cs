using Egami.Pixels;

namespace Egami.Operations;

/// <summary>
/// The copy a step reads when the raster it takes pixels from is the one being changed. It is made while the first frame runs and
/// kept for the frames after it, so every frame reads the same pixels. A mutable struct: hold it in a field that is not readonly.
/// </summary>
internal struct SelfCopy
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
