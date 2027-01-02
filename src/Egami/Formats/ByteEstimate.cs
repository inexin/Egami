namespace Egami.Formats;

/// <summary>The byte counts a probe reports from a header's size, which a raised size limit can let pass what a long holds.</summary>
internal static class ByteEstimate
{
    /// <summary>Returns width × height × bytes a pixel, or <see cref="long.MaxValue"/> when that is more than a long holds.</summary>
    internal static long Of(long width, long height, int bytesPerPixel) =>
        (long)Int128.Min((Int128)width * height * bytesPerPixel, long.MaxValue);
}
