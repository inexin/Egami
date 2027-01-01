namespace Egami.VectorFormats.Cdr;

/// <summary>
/// The memory one load may take, up to <see cref="SafetyLimits.MaxTotalBytes"/>: inflated data, decoded and coloured images, and
/// an estimate of what objects and text keep, all counted together.
/// </summary>
internal sealed class CdrBudget(long limit)
{
    /// <summary>What one object's shape counts, over its records.</summary>
    public const long ObjectBytes = 512;

    /// <summary>What one thing kept to be shared counts, over its data.</summary>
    public const long CacheEntryBytes = 128;

    private long _spent;

    /// <summary>Gets a value indicating whether the load has passed the limit, so the failure must reach the caller.</summary>
    public bool IsSpent => _spent > limit;

    /// <summary>Counts bytes before they are allocated.</summary>
    /// <exception cref="LimitExceededException">Past the limit.</exception>
    public void Charge(long bytes)
    {
        _spent += bytes;
        if (IsSpent)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limit, _spent);
        }
    }
}
