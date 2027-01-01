namespace Egami.Formats.Extended.Fits;

/// <summary>Which of a header's own keywords a save without metadata keeps.</summary>
internal static class FitsKeywords
{
    /// <summary>
    /// Returns whether the keyword says what the pixel values are: their range, unit, color filter pattern and row order. What
    /// says where an observation was made or pointed, its world coordinates among it, does not.
    /// </summary>
    public static bool DescribesPixels(string keyword)
        => keyword.ToUpperInvariant() is "DATAMIN" or "DATAMAX" or "BUNIT" or "BAYERPAT" or "XBAYROFF" or "YBAYROFF" or "ROWORDER";
}
