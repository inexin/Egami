using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Egami.Formats.Av1;

/// <summary>
/// A frame-sized scratch buffer of <typeparamref name="T"/> from a pixel memory source, so that the source's limit on what it
/// keeps and its trimming cover it. The content starts as whatever the memory held: write all of it before reading.
/// </summary>
internal sealed class Av1Buffer<T>(IPixelMemorySource source, int length) : MemoryManager<T>
    where T : unmanaged
{
    private readonly IMemoryOwner<byte> _owner = source.Allocate(checked(length * Unsafe.SizeOf<T>()), ClearMode.None);

    public override Span<T> GetSpan() => MemoryMarshal.Cast<byte, T>(_owner.Memory.Span);

    public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

    public override void Unpin()
    {
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _owner.Dispose();
        }
    }
}
