using System.Buffers;
using System.Runtime.InteropServices;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// Sensor data as decoded: <see cref="Samples"/> values per pixel, row by row, as 16-bit integers or as floats. The memory comes
/// from the load's scratch pool and goes back on <see cref="Dispose"/>.
/// </summary>
internal sealed class RawPixels : IDisposable
{
    private IMemoryOwner<byte>? _memory;

    public RawPixels(EgamiInput input, int width, int height, int samples, bool isFloat)
    {
        long bytes = ByteCount(width, height, samples, isFloat);
        input.CheckMemory(bytes);
        if (bytes > Array.MaxLength)
        {
            throw new NotSupportedException($"The sensor data needs {bytes} bytes, more than one buffer can hold.");
        }

        _memory = input.RentScratch((int)bytes, ClearMode.Zero);
        Width = width;
        Height = height;
        Samples = samples;
        IsFloat = isFloat;
    }

    public int Width { get; }

    public int Height { get; }

    public int Samples { get; }

    public bool IsFloat { get; }

    /// <summary>Gets the values per row.</summary>
    public int Stride => Width * Samples;

    public long Bytes => ByteCount(Width, Height, Samples, IsFloat);

    /// <summary>Returns the bytes sensor data of this size takes, or <see cref="long.MaxValue"/> when that is more.</summary>
    public static long ByteCount(int width, int height, int samples, bool isFloat)
    {
        long pixels = (long)width * height;
        long size = (long)samples * (isFloat ? 4 : 2);
        return size > 0 && pixels > long.MaxValue / size ? long.MaxValue : pixels * size;
    }

    public Span<ushort> U16 => MemoryMarshal.Cast<byte, ushort>(Memory.Span)[..(Stride * Height)];

    public Span<float> F32 => MemoryMarshal.Cast<byte, float>(Memory.Span)[..(Stride * Height)];

    public Span<ushort> U16Row(int y) => MemoryMarshal.Cast<byte, ushort>(Memory.Span).Slice(y * Stride, Stride);

    public Span<float> F32Row(int y) => MemoryMarshal.Cast<byte, float>(Memory.Span).Slice(y * Stride, Stride);

    private Memory<byte> Memory => (_memory ?? throw new ObjectDisposedException(nameof(RawPixels))).Memory;

    /// <summary>Hands the buffer to the caller, who disposes it; this object is empty from then on.</summary>
    public IMemoryOwner<byte> Detach() => Interlocked.Exchange(ref _memory, null) ?? throw new ObjectDisposedException(nameof(RawPixels));

    public void Dispose()
    {
        Interlocked.Exchange(ref _memory, null)?.Dispose();
    }
}
