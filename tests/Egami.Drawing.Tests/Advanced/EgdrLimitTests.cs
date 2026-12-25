using Egami.Drawing.Recording;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Advanced;

/// <summary>What loading an .egdr file charges, decodes and accepts.</summary>
public class EgdrLimitTests
{
    [Fact]
    public void AnAnimatedImageIsDecodedToItsFirstFrameOnly()
    {
        using Raster<Rgba8> animation = Raster.Create(8, 8, Rgba8.Black);
        for (int i = 0; i < 5; i++)
        {
            animation.Frames.Add(animation.Frames[0]);
        }

        Picture picture = Load(Save(Record(c => c.DrawImage(animation, new RectF(0, 0, 8, 8)))));

        Assert.Equal(1, Assert.IsType<DrawImageCall>(Assert.Single(picture.Calls.ToArray())).Image.FrameCount);
    }

    [Fact]
    public void AnEncodedImageIsChargedForItsPixels()
    {
        using Raster<Rgba8> large = Raster.Create(1024, 1024, Rgba8.Black);
        using MemoryStream png = new();
        large.Save(png, Egami.Formats.Png.PngFormat.Info);
        byte[] file = Save(Record(c => c.DrawImage(EncodedImage.Load(png.ToArray()), new RectF(0, 0, 8, 8))));

        Assert.Throws<LimitExceededException>(() => Load(file, maxTotalBytes: 1 << 20));
        Assert.Single(Load(file, maxTotalBytes: 8 << 20).Calls.ToArray());
    }

    [Fact]
    public void ARestoreWithoutItsSaveIsRefused()
    {
        byte[] file = Save(Record(c =>
        {
            c.FillRect(new RectF(0, 0, 1, 1), Rgba8.Black);
            c.Save();
            c.Restore();
        }));

        // The last Save opcode (1) becomes a second Restore (2).
        int at = file.AsSpan().LastIndexOf<byte>([1, 2]);
        file[at] = 2;

        Assert.Throws<CorruptDataException>(() => Load(file));
    }

    private static Picture Record(Action<Egami.Drawing.Canvas> draw)
    {
        PictureRecorder recorder = new(new RectF(0, 0, 8, 8));
        draw(recorder);
        return recorder.Finish();
    }

    private static byte[] Save(Picture picture)
    {
        using MemoryStream file = new();
        picture.Save(file);
        return file.ToArray();
    }

    private static Picture Load(byte[] file, long maxTotalBytes = 1L << 31)
        => Picture.Load(new MemoryStream(file), EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = maxTotalBytes } });
}
