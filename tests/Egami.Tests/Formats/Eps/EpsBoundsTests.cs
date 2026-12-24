using System.Text;

using Egami.Formats.Eps;

namespace Egami.Tests.Formats.Eps;

/// <summary>A binary section whose stated length is far past the file.</summary>
public class EpsBoundsTests
{
    [Theory]
    [InlineData(long.MaxValue - 4)]
    //HANG
    [InlineData(long.MaxValue)]
    public void ABinarySectionLongerThanTheFileEndsIt(long count)
    {
        byte[] data = Encoding.ASCII.GetBytes(
            $"%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 10 10\n%%EndComments\n%%BeginBinary: {count}\n%ImageData: 1 1 8 3 0 1 1 \"beginimage\"\n");

        EpsFile file = EpsFile.Load(new MemoryStream(data));

        Assert.Null(file.Photoshop);
    }
}
