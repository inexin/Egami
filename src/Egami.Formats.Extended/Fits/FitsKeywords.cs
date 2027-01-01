using System.Text.RegularExpressions;

namespace Egami.Formats.Extended.Fits;

/// <summary>Which of a header's own keywords a save without metadata keeps.</summary>
internal static partial class FitsKeywords
{
    /// <summary>
    /// Returns whether the keyword says what the pixel values are (their range, unit, color filter pattern and row order) or
    /// where they lie (the world coordinate system, with its SIP distortion).
    /// </summary>
    public static bool DescribesPixels(string keyword)
    {
        string key = keyword.ToUpperInvariant();
        return key is "DATAMIN" or "DATAMAX" or "BUNIT" or "BAYERPAT" or "XBAYROFF" or "YBAYROFF" or "ROWORDER" || Coordinates().IsMatch(key);
    }

    /// <summary>The keywords of the world coordinate system and of SIP distortion.</summary>
    [GeneratedRegex(@"^(?:(?:CTYPE|CRVAL|CDELT|CUNIT|CNAME|CRDER|CSYER|CRPIX)[0-9]+[A-Z]?|CROTA[0-9]+|(?:CD|PC)[0-9]+_[0-9]+[A-Z]?|PC[0-9]{6}|(?:PV|PS)[0-9]+_[0-9]+[A-Z]?|(?:WCSAXES|WCSNAME|LONPOLE|LATPOLE|RADESYS|EQUINOX|RESTFRQ|RESTWAV|SPECSYS|SSYSOBS|VELOSYS|ZSOURCE|SSYSSRC|VELANGL)[A-Z]?|RADECSYS|EPOCH|RESTFREQ|(?:A|B|AP|BP)_(?:ORDER|DMAX|[0-9]+_[0-9]+))$", RegexOptions.CultureInvariant)]
    private static partial Regex Coordinates();
}
