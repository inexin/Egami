using System.Buffers;


namespace Egami.Tests.Formats;

/// <summary>Cancels at the first pixel memory asked for, so the token is set while the reader decodes what it has buffered.</summary>
internal sealed class CancelOnAllocation(CancellationTokenSource source) : IPixelMemorySource
{
    public int MaxBlockBytes => PooledPixelMemorySource.Shared.MaxBlockBytes;

    public IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
    {
        source.Cancel();
        return PooledPixelMemorySource.Shared.Allocate(byteLength, clear);
    }
}
