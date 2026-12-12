using Egami.Formats;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests;

public class ReadMetadataTests
{
    [Fact]
    public void ReadMetadataMatchesLoadInEveryFormatThePackageWrites()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(16, 12, new Rgb8(10, 20, 30));
        foreach (FormatInfo format in TestImages.Context.Formats.Where(f => f.Writer is not null && f.Reader?.GetType().Assembly == typeof(Pcx.PcxFormat).Assembly))
        {
            using MemoryStream stream = new();
            try
            {
                raster.Save(stream, format);
            }
            catch (NotSupportedException)
            {
                continue;
            }

            byte[] bytes = stream.ToArray();
            using Raster loaded = Raster.Load(bytes, TestImages.Context);

            RasterMetadata read = Raster.ReadMetadata(bytes, TestImages.Context);

            Assert.True(loaded.Metadata.FormatName == read.FormatName, format.Name);
            Assert.True(loaded.Metadata.Resolution == read.Resolution, format.Name);
            Assert.True(loaded.Metadata.Text.SequenceEqual(read.Text), format.Name);
        }
    }
}
