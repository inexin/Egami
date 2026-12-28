using System.Buffers.Binary;
using System.Numerics;

using Egami.Colors;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Canvas;

/// <summary>CMYK images in saved pictures.</summary>
public class PictureCmykTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASavedCmykImageKeepsItsInks(bool deep)
    {
        using Raster image = deep
            ? Raster.Create(4, 4, new Cmyk16(0, 0, 0, ushort.MaxValue))
            : Raster.Create(4, 4, new Cmyk8(0, 0, 0, 255));
        PictureRecorder recorder = new(new RectF(0, 0, 4, 4));
        recorder.DrawImage(image, Vector2.Zero);
        using MemoryStream file = new();
        recorder.Finish().Save(file);
        Assert.Equal(3, Minor(file));
        file.Position = 0;
        Picture loaded = Picture.Load(file);

        using InkRaster page = new(InkSet.FromProfile(ColorProfile.Fogra39), 4, 4);
        using (InkCanvas canvas = new(page))
        {
            canvas.DrawPicture(loaded);
        }

        Assert.Equal(0, page.Plates[0].Row8(1)[1]);
        Assert.Equal(0, page.Plates[1].Row8(1)[1]);
        Assert.Equal(0, page.Plates[2].Row8(1)[1]);
        Assert.Equal(255, page.Plates[3].Row8(1)[1]);
    }

    [Fact]
    public void APictureWithoutCmykIsWrittenAsTheVersionBefore()
    {
        using Raster<Rgba8> image = Raster.Create(4, 4, Rgba8.Black);
        PictureRecorder recorder = new(new RectF(0, 0, 4, 4));
        recorder.DrawImage(image, Vector2.Zero);
        using MemoryStream file = new();
        recorder.Finish().Save(file);
        Assert.Equal(2, Minor(file));
    }

    private static int Minor(MemoryStream file) => BinaryPrimitives.ReadUInt16LittleEndian(file.ToArray().AsSpan(10));
}
