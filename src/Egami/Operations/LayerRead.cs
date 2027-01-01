namespace Egami.Operations;

/// <summary>What <see cref="RasterOps.ReadsOf"/> found a layer's filter to read.</summary>
internal readonly record struct LayerRead
{
    /// <summary>Gets the chain's reach when it has no drop shadow that keeps the size and every step's reach is known.</summary>
    public OperationReach? Reach { get; init; }

    /// <summary>Gets a value indicating whether the chain has such a shadow and every step's reach is known.</summary>
    public bool Shadow { get; init; }

    /// <summary>Gets, with <see cref="Shadow"/>, the rectangle of pixels the chain reads.</summary>
    public (long Left, long Top, long Right, long Bottom) Area { get; init; }

    /// <summary>Gets how far the largest shadow's alpha planes reach past the image across.</summary>
    public int PlaneX { get; init; }

    /// <summary>Gets how far they reach past it down.</summary>
    public int PlaneY { get; init; }

    /// <summary>Gets how many alpha planes a shadow holds at once.</summary>
    public int Planes { get; init; }
}
