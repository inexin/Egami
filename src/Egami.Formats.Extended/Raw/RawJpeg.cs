namespace Egami.Formats.Extended.Raw;

/// <summary>Repairs a damaged embedded JPEG preview before it is read.</summary>
internal static class RawJpeg
{
    /// <summary>
    /// Restores the first byte of a JPEG whose start of image marker reads <c>EE D8 FF</c> instead of <c>FF D8 FF</c>, as Epson's
    /// ERF preview stores it (found by a structural scan: the marker bytes after it are intact).
    /// </summary>
    public static void Repair(Span<byte> jpeg)
    {
        if (jpeg.Length >= 3 && jpeg[0] != 0xFF && jpeg[1] == 0xD8 && jpeg[2] == 0xFF)
        {
            jpeg[0] = 0xFF;
        }
    }

    /// <summary>Returns <paramref name="bytes"/> as they are, or a repaired copy when <see cref="Repair"/> would change them.</summary>
    public static ReadOnlyMemory<byte> Repaired(ReadOnlyMemory<byte> bytes)
    {
        ReadOnlySpan<byte> s = bytes.Span;
        if (s.Length < 3 || s[0] == 0xFF || s[1] != 0xD8 || s[2] != 0xFF)
        {
            return bytes;
        }

        byte[] copy = bytes.ToArray();
        copy[0] = 0xFF;
        return copy;
    }
}
