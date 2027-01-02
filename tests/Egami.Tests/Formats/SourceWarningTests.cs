using Egami.Formats;
using Egami.Formats.Jpeg;
using Egami.Formats.Png;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Formats;

/// <summary>What a metadata edit reports, what a probe says of an HDR read, and clipping beside a NaN.</summary>
public class SourceWarningTests
{
    [Fact]
    public void AMetadataEditReportsTheSourcesWarnings()
    {
        List<string> seen = [];
        using MemoryStream source = new(DiagnosticsTests.DamagedPng(1));
        using MemoryStream destination = new();

        Raster.EditMetadata(source, destination, m => m.SetCopyright("Ada"), context: new EgamiContext { Diagnostics = d => seen.Add(d.Id) });

        Assert.Contains("Png.ChecksumMismatch", seen);
    }

    [Fact]
    public void AnHdrReadIsProbedAsBuffered()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(16, 16);
        using MemoryStream stream = new();
        raster.Save(stream, JpegFormat.Info);

        RasterInfo info = Raster.Probe(stream.ToArray(), options: new ReaderOptions { Hdr = new HdrDecode() });

        Assert.Equal(RasterAccess.Buffered, info.Access);
    }

    [Fact]
    public void ANaNDoesNotHideClipping()
    {
        List<string> seen = [];
        using Raster<RgbaF32> raster = Raster.Create<RgbaF32>(2, 1, new EgamiContext { Diagnostics = d => seen.Add(d.Id) });
        raster.Row(0)[0] = new RgbaF32(float.NaN, 0, 0, 1);
        raster.Row(0)[1] = new RgbaF32(8, 8, 8, 1);
        using MemoryStream stream = new();

        raster.Save(stream, PngFormat.Info);

        Assert.Contains("Save.HdrClipped", seen);
    }
}
