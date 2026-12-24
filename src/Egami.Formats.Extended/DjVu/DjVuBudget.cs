namespace Egami.Formats.Extended.DjVu;

/// <summary>
/// The bytes one page's decode holds at once (its chunks, the JB2 shape library with any shared dictionary, number contexts and
/// the mask), checked as a running total against <see cref="SafetyLimits.MaxTotalBytes"/>: the plain arrays it allocates are
/// not counted by the input's memory source, so each check is of everything taken so far and the new bytes together.
/// </summary>
internal sealed class DjVuBudget(EgamiInput input, CancellationToken cancellationToken)
{
    public DjVuBudget(EgamiInput input)
        : this(input, input.CancellationToken)
    {
    }

    public EgamiInput Input { get; } = input;

    /// <summary>Gets the token that cancels the decode.</summary>
    public CancellationToken CancellationToken { get; } = cancellationToken;

    /// <summary>Gets the bytes taken so far.</summary>
    public long Held { get; private set; }

    /// <summary>Gets or sets the bytes of annotation text read so far, checked against <see cref="SafetyLimits.MaxMetadataBytes"/>.</summary>
    public long AnnotationText { get; set; }

    /// <summary>Checks that <paramref name="bytes"/> more fit with what is held, then counts them.</summary>
    /// <exception cref="LimitExceededException">The total would pass the memory limit.</exception>
    public void Take(long bytes)
    {
        Input.CheckMemory(Held + bytes);
        Held += bytes;
    }

    /// <summary>Stops counting <paramref name="bytes"/> the decode no longer holds.</summary>
    public void Release(long bytes) => Held = Math.Max(0, Held - bytes);
}
