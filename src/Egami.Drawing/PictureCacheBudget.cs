namespace Egami.Drawing;

/// <summary>
/// The bytes of rendered images pictures may keep, shared by all the pictures of one loaded file: half the context's
/// MaxTotalBytes, and at most 1 GiB. A rendering that does not fit is not kept.
/// </summary>
internal sealed class PictureCacheBudget(EgamiContext? context)
{
    private readonly long _limit = Math.Min((context ?? EgamiContext.Default).Limits.MaxTotalBytes / 2, 1L << 30);
    private long _held;

    internal bool TryReserve(long bytes)
    {
        if (Interlocked.Add(ref _held, bytes) <= _limit)
        {
            return true;
        }

        Interlocked.Add(ref _held, -bytes);
        return false;
    }

    internal void Release(long bytes) => Interlocked.Add(ref _held, -bytes);
}
