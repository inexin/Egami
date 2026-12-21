using System;
using System.IO;

namespace Egami.Formats.Extended.MacGraphics;

/// <summary>
/// The most memory one allocation of a decoder may ask for, set by whoever calls it. A picture's header, a pixel map's
/// bounds and a QuickTime image description say how big a buffer is before any of its data is read, so every decoder
/// charges a buffer here first; one that would not fit is refused before it is allocated.
/// </summary>
internal sealed class DecodeBudget
{
    /// <summary>The budget of a decoder nobody configured: 256 MiB an allocation.</summary>
    public static DecodeBudget Default { get; } = new(256L * 1024 * 1024);

    private readonly Action<long>? memoryCheck;

    /// <summary>Creates a budget.</summary>
    /// <param name="maxBytes">The most bytes one allocation may be.</param>
    /// <param name="memoryCheck">
    /// Called with the size of each allocation, to throw when it would not fit a larger budget, such as a load's memory
    /// budget; null for none.
    /// </param>
    public DecodeBudget(long maxBytes, Action<long>? memoryCheck = null)
    {
        MaxBytes = Math.Min(Math.Max(maxBytes, 0), Array.MaxLength);
        this.memoryCheck = memoryCheck;
    }

    /// <summary>The most bytes one allocation may be.</summary>
    public long MaxBytes { get; }

    /// <summary>Checks that a buffer of <paramref name="bytes"/> may be allocated.</summary>
    /// <exception cref="LimitExceededException">It is over the budget.</exception>
    public void Charge(long bytes)
    {
        if (bytes > MaxBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), MaxBytes, bytes);
        }

        memoryCheck?.Invoke(bytes);
    }

    /// <summary>Charges a buffer of <paramref name="count"/> items of <paramref name="itemBytes"/> bytes each.</summary>
    public void Charge(long count, long itemBytes) => Charge(checked(Math.Max(count, 0) * itemBytes));

    /// <summary>A transparent bitmap of the size, charged first.</summary>
    /// <exception cref="InvalidDataException">A side is not positive.</exception>
    /// <exception cref="LimitExceededException">The bitmap is over the budget.</exception>
    public RgbaBitmap CreateBitmap(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException($"An image of {width} × {height} pixels.");
        }

        Charge((long)width * height * 4);
        return new RgbaBitmap(width, height) { Budget = this };
    }
}
