using System.Buffers;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// A float buffer from the shared pool, which goes back when disposed, a cancelled loop included. The pool is outside a load's
/// memory budget, so who rents checks the bytes against it first.
/// </summary>
internal readonly struct PooledFloats(int count) : IDisposable
{
    public float[] Values { get; } = ArrayPool<float>.Shared.Rent(count);

    public void Dispose() => ArrayPool<float>.Shared.Return(Values);
}
