using System.Text;

using Egami.Formats.Extended.Dpx;
using Egami.Formats.Extended.Fits;
using Egami.Formats.Extended.Sgi;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests;

/// <summary>StripMetadata leaves out what a header says about people, projects and equipment.</summary>
public class StripHeaderTests
{
    private const string Mark = "Marked";

    [Theory]
    [InlineData("DPX")]
    [InlineData("Cineon")]
    [InlineData("FITS")]
    [InlineData("SGI")]
    public void ASaveWithoutMetadataLeavesOutTheNames(string format)
    {
        using Raster<Rgb8> raster = Raster.Create(4, 4, new Rgb8(200, 10, 10));
        raster.Metadata.FormatDetails = format switch
        {
            "DPX" => new DpxDetails
            {
                FileName = Mark,
                CreationTime = Mark,
                Creator = Mark,
                Project = Mark,
                Copyright = Mark,
                Description = Mark,
                InputDevice = Mark,
                FilmFormat = Mark,
                FrameId = Mark,
                SlateInfo = Mark,
                FilmPrefix = Mark,
            },
            "Cineon" => new CineonDetails
            {
                FileName = Mark,
                CreationDate = Mark,
                Label = Mark,
                InputDevice = Mark,
                DeviceModel = Mark,
                DeviceSerial = Mark,
                FilmFormat = Mark,
                FrameId = Mark,
                SlateInfo = Mark,
            },
            "FITS" => new FitsDetails
            {
                Header = new FitsHeader([new FitsCard("OBSERVER", Mark), new FitsCard("HISTORY", null, Mark), new FitsCard("CTYPE1", "RA---TAN"), new FitsCard("BAYERPAT", "RGGB")]),
            },
            _ => new SgiDetails { Name = Mark },
        };

        Assert.Contains(Mark, Saved(raster, format, new WriterOptions()), StringComparison.Ordinal);
        string stripped = Saved(raster, format, new WriterOptions { StripMetadata = true });

        Assert.DoesNotContain(Mark, stripped, StringComparison.Ordinal);
        if (format == "FITS")
        {
            Assert.DoesNotContain("RA---TAN", stripped, StringComparison.Ordinal);
            Assert.Contains("BAYERPAT", stripped, StringComparison.Ordinal);
        }
    }

    private static string Saved(Raster raster, string format, WriterOptions options)
    {
        using MemoryStream file = new();
        raster.Save(file, TestImages.Format(format), options);
        return Encoding.Latin1.GetString(file.ToArray());
    }
}
