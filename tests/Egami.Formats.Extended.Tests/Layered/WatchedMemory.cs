using System.Buffers;

namespace Egami.Formats.Extended.Tests.Layered;

/// <summary>Counts the pixel buffers that are held, and runs <see cref="Allocating"/> as each is taken.</summary>
internal sealed class WatchedMemory : IPixelMemorySource
{
    private int _held;

    public int Held => Volatile.Read(ref _held);

    public Action? Allocating { get; init; }

    public int MaxBlockBytes => EgamiContext.Default.Memory.MaxBlockBytes;

    public IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
    {
        Allocating?.Invoke();
        IMemoryOwner<byte> inner = EgamiContext.Default.Memory.Allocate(byteLength, clear);
        Interlocked.Increment(ref _held);
        return new Block(this, inner);
    }

    private sealed class Block(WatchedMemory owner, IMemoryOwner<byte> inner) : IMemoryOwner<byte>
    {
        private int _disposed;

        public Memory<byte> Memory => inner.Memory;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                inner.Dispose();
                Interlocked.Decrement(ref owner._held);
            }
        }
    }
}
