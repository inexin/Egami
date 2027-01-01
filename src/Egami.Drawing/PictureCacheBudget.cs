namespace Egami.Drawing;

/// <summary>
/// The bytes of rendered images pictures may keep, shared by all the pictures of one loaded file: half the context's
/// MaxTotalBytes, and at most 1 GiB. A rendering that does not fit is not kept. The converted texels of kept images have a
/// budget of their own, a quarter and at most 512 MiB, so that they never take the room of a rendering.
/// </summary>
internal sealed class PictureCacheBudget(EgamiContext? context)
{
    private readonly long _limit = Math.Min((context ?? EgamiContext.Default).Limits.MaxTotalBytes / 2, 1L << 30);
    private long _held;
    private readonly long _texelLimit = Math.Min((context ?? EgamiContext.Default).Limits.MaxTotalBytes / 4, 1L << 29);
    private long _texels;

    internal bool TryReserveTexels(long bytes)
    {
        if (Interlocked.Add(ref _texels, bytes) <= _texelLimit)
        {
            return true;
        }

        Interlocked.Add(ref _texels, -bytes);
        return false;
    }

    internal void ReleaseTexels(long bytes) => Interlocked.Add(ref _texels, -bytes);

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
