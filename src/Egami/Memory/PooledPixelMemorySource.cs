using System.Buffers;

namespace Egami;

/// <summary>
/// The default <see cref="IPixelMemorySource"/>. Small blocks are arrays rented from a shared pool; larger blocks are
/// unmanaged memory aligned to 64 bytes, which stays off the large object heap and suits SIMD.
/// Planes larger than <see cref="MaxBlockBytes"/> are split into several blocks of whole rows.
/// </summary>
/// <remarks>
/// Unmanaged blocks are kept after use, up to <see cref="MaxRetainedBytes"/>, and reused by later allocations of a similar size,
/// because memory fresh from the operating system is slow the first time it is written. What is kept is freed once no block has
/// been allocated or disposed for about 10 seconds; <see cref="Trim"/> frees it at once.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ApiExamples.cs" region="memory-source"/>
/// </example>
public sealed class PooledPixelMemorySource : IPixelMemorySource
{
    private readonly int _poolThresholdBytes = 1024 * 1024;
    private readonly int _maxBlockBytes = 64 * 1024 * 1024;
    private readonly long _maxRetainedBytes = 128L * 1024 * 1024;
    private UnmanagedBlockCache? _cache;

    /// <summary>Gets the shared instance with the default settings.</summary>
    public static PooledPixelMemorySource Shared { get; } = new();

    /// <summary>Gets the largest block, in bytes, served from the array pool. Larger blocks use unmanaged memory. Defaults to 1 MB.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    internal int PoolThresholdBytes
    {
        get => _poolThresholdBytes;
        init => _poolThresholdBytes = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The threshold must not be negative.");
    }

    /// <inheritdoc/>
    /// <remarks>Defaults to 64 MB.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int MaxBlockBytes
    {
        get => _maxBlockBytes;
        init => _maxBlockBytes = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The block size must be at least 1 byte.");
    }

    /// <summary>
    /// Gets the most unmanaged memory, in bytes, kept after use for reuse. 0 frees every block as soon as it is disposed.
    /// Defaults to 128 MB. Kept memory is also freed after about 10 seconds without use.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long MaxRetainedBytes
    {
        get => _maxRetainedBytes;
        init => _maxRetainedBytes = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The limit must not be negative.");
    }

    /// <summary>Gets the counts of blocks handed out and not yet disposed, and the switch for leak tracking.</summary>
    public PixelMemoryUsage Usage { get; } = new();

    /// <summary>Gets the bytes currently kept for reuse.</summary>
    public long RetainedBytes => _cache?.RetainedBytes ?? 0;

    /// <summary>Gets the clock the idle time is measured with. Tests set it.</summary>
    internal TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Gets the cache, created on first use so that init-only settings are in place.</summary>
    internal UnmanagedBlockCache Cache => _cache ?? Interlocked.CompareExchange(ref _cache, new UnmanagedBlockCache(_maxRetainedBytes, Time), null) ?? _cache!;

    /// <inheritdoc/>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="byteLength"/> is negative.</exception>
    public IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(byteLength);
        return byteLength <= _poolThresholdBytes
            ? new PooledBlock(byteLength, clear, Usage)
            : new UnmanagedBlock(byteLength, clear, Cache, Usage);
    }

    /// <summary>Frees all unmanaged memory kept for reuse. Memory in use is not affected.</summary>
    public void Trim()
    {
        _cache?.Trim();
    }
}
