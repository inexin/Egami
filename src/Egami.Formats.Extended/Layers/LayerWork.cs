using Egami.Formats.Layers;

namespace Egami.Formats.Extended.Layers;

/// <summary>Counts the pixels one load works through, or their like in cost,, stops past a limit, and stops when cancelled.</summary>
internal sealed class LayerWork(long limit, CancellationToken cancellationToken)
{
    private long _pixels;

    /// <summary>For the pixels a load decodes or covers: as many as <see cref="LayerFlattener"/> lets its layers cover.</summary>
    public static LayerWork Decoding(SafetyLimits limits, CancellationToken cancellationToken = default) =>
        new(LayerFlattener.WorkLimit(limits), cancellationToken);

    /// <summary>For the pixels a load filters, which cost more each: a quarter of <see cref="Decoding"/>.</summary>
    public static LayerWork Filtering(SafetyLimits limits, CancellationToken cancellationToken = default) =>
        new(LayerFlattener.WorkLimit(limits) / 4, cancellationToken);

    /// <summary>Counts <paramref name="pixels"/> more.</summary>
    /// <exception cref="LimitExceededException">The pixels counted so far are over the limit.</exception>
    public void Add(long pixels)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _pixels += pixels;
        if (_pixels > limit)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), limit, _pixels);
        }
    }
}
