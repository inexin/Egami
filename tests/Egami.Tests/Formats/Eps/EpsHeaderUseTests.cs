using System.Text;

using Egami.Formats;
using Egami.Formats.Eps;
using Egami.Pixels;

namespace Egami.Tests.Formats.Eps;

/// <summary>Where a warning points, and one-bit color planes.</summary>
public class EpsHeaderUseTests
{
    [Fact]
    public void AnOpenXmpPacketIsLocatedInTheFile()
    {
        byte[] postScript = EpsTests.Text(body: "<?xpacket begin='' ?>\n%%EOF\n");
        byte[] file = EpsTests.Binary(postScript);

        EpsFile eps = EpsFile.Load(file);
        using Raster? preview = null;

        EgamiDiagnostic warning = Assert.Single(eps.Warnings, w => w.Id == "Eps.XmpDamaged");
        Assert.Equal(file.AsSpan().IndexOf("<?xpacket begin="u8), warning.Offset);
    }

    [Fact]
    public void OneBitColorFillsEveryChannel()
    {
        // Two pixels, one row, three planes: red on, off; green off, on; blue on, on.
        byte[] eps = EpsPhotoshopTests.Build("2 1 1 3 0 1 1", [0b1000_0000, 0b0100_0000, 0b1100_0000]);

        using Raster<Rgb8> raster = Raster.Load<Rgb8>(eps);

        Assert.Equal([new Rgb8(255, 0, 255), new Rgb8(0, 255, 255)], raster.Row(0).ToArray());
    }
}
