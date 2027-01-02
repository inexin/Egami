using System.Buffers;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// A float buffer from the shared pool, which goes back when disposed, a cancelled loop included.
/// </summary>
internal readonly struct PooledFloats(int count) : IDisposable
{
    public float[] Values { get; } = ArrayPool<float>.Shared.Rent(count);

    public void Dispose() => ArrayPool<float>.Shared.Return(Values);
}
