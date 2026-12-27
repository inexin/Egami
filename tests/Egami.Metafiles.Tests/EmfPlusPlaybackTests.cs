using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

using static Egami.Metafiles.Tests.MetafileBytes;

namespace Egami.Metafiles.Tests;

/// <summary>How EMF+ records play: pens, regions, text, clips of GetDC sections and split objects, as GDI+ draws them.</summary>
public class EmfPlusPlaybackTests
{
    private const uint Version = 0xDBC01002, Red = 0xFFFF0000;
    private const int Inline = 0x8000, Compressed = 0x4000;

    private static Raster<Rgba8> Render(byte[] file, int size = 200)
    {
        FontCollection fonts = new();
        fonts.Add(EmfImageTextTests.Noto);
        using MemoryStream stream = new(file);
        return Metafile.Load(stream).Rasterize<Rgba8>(new MetafileRenderOptions
        {
            Width = size,
            Height = size,
            Antialias = false,
            Fonts = fonts,
            Background = new RgbaF32(1, 1, 1, 1),
        });
    }

    /// <summary>The box of the dark pixels.</summary>
    private static (int Left, int Top, int Right, int Bottom) Ink(Raster<Rgba8> raster)
    {
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (int y = 0; y < raster.Height; y++)
        {
            for (int x = 0; x < raster.Width; x++)
            {
                if (raster.Row(y)[x].G < 128)
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        return (left, top, right, bottom);
    }

    private static byte[] Points(params short[] values) => [.. values.SelectMany(BitConverter.GetBytes)];

    private static byte[] Font(int id, float size)
    {
        const string family = "Noto Sans";
        return Object(6, id, size, 2, 0, 0, family.Length, Encoding.Unicode.GetBytes(family));
    }

    private static byte[] Format(int id, int flags, int alignment = 0, int lineAlignment = 0) =>
        Object(7, id, flags, 0, alignment, lineAlignment, 0, 0, 0f, 0, 0f, 0f, 1f, 0, 0, 0);

    private static byte[] Text(string text, int formatId, float x, float y, float width, float height) =>
        Plus(0x401C, Inline | 0, 0xFF000000u, formatId, text.Length, x, y, width, height, Encoding.Unicode.GetBytes(text));

    [Fact]
    public void APenWithAPathCapDrawsItsLine()
    {
        // The cap: its flags (a line path), eight words and two hot spots, then the path's length and the path.
        byte[] path = Values(Version, 3, Compressed, Points(-2, -2, 0, 0, 2, -2), new byte[] { 0, 1, 1, 0 });
        byte[] cap = Values(Version, 0, 2, 0, 0f, 0, 0, 0, 10f, 1f, 0f, 0f, 0f, 0f, path.Length, path);
        byte[] pen = Object(2, 0, 0, 0x1000, 0, 6f, cap.Length, cap, Version, 0, 0xFF000000u);
        byte[] file = EmfPlus(pen, Plus(0x400D, Compressed | 0, 2, Points(20, 100, 160, 100)));

        using Raster<Rgba8> raster = Render(file);

        Assert.True(raster.Row(100)[90].G < 128);
    }

    [Fact]
    public void FillingAnInfiniteRegionFillsThePicture()
    {
        byte[] file = EmfPlus(Object(4, 1, 0, 0x10000003), Plus(0x4013, Inline | 1, Red));

        using Raster<Rgba8> raster = Render(file, 400);

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.Row(0)[0]);
        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.Row(399)[399]);
    }

    [Fact]
    public void TextThatDoesNotWrapKeepsItsLineBreaks()
    {
        byte[] file = EmfPlus(Font(0, 16), Format(1, 0x1000), Text("I\nI", 1, 10, 10, 100, 100));

        using Raster<Rgba8> raster = Render(file);

        Assert.True(Ink(raster).Bottom > 32);
    }

    [Theory]
    [InlineData(0x0002, 0, true)]
    [InlineData(0x0002, 2, false)]
    [InlineData(0x0003, 0, false)]
    [InlineData(0x0003, 2, true)]
    public void VerticalTextRunsDownFromItsSideOfTheBox(int flags, int lineAlignment, bool atLeft)
    {
        byte[] file = EmfPlus(Font(0, 16), Format(1, flags, lineAlignment: lineAlignment), Text("IIIIIIIIIIIIIIII", 1, 20, 10, 100, 180));

        using Raster<Rgba8> raster = Render(file);

        (int left, int top, int right, int bottom) = Ink(raster);
        Assert.True(bottom - top > 2 * (right - left), $"{left},{top},{right},{bottom}");
        Assert.Equal(atLeft, right < 70);
        Assert.True(top < 25);
    }

    [Theory]
    [InlineData(0x0002, true)]
    [InlineData(0x0003, false)]
    public void TheFirstLineOfVerticalTextIsAtTheLeftOrWithRightToLeftAtTheRight(int flags, bool firstAtLeft)
    {
        // A long first line and a short second one: the taller column is the first.
        byte[] file = EmfPlus(Font(0, 16), Format(1, flags), Text("IIIIIIIIIIII\nII", 1, 20, 10, 100, 180));

        using Raster<Rgba8> raster = Render(file);

        (int left, _, int right, _) = Ink(raster);
        int low = 0, high = 0;
        for (int x = left; x <= right; x++)
        {
            if (raster.Row(60)[x].G < 128 || raster.Row(61)[x].G < 128 || raster.Row(62)[x].G < 128)
            {
                (low, high) = (low == 0 ? x : low, x);
            }
        }

        Assert.True(high > 0 && right - left > 20);
        Assert.Equal(firstAtLeft, high < left + ((right - left) / 2) + 1);
        Assert.Equal(!firstAtLeft, low > left + ((right - left) / 2) - 1);
    }

    [Fact]
    public void AClipOfAGetDcSectionEndsWithTheSection()
    {
        static byte[] Comment(params byte[][] records)
        {
            byte[] plus = [.. records.SelectMany(r => r)];
            return Record(70, plus.Length + 4, Encoding.ASCII.GetBytes("EMF+"), plus);
        }

        byte[] file = Emf(
            Comment(Plus(0x4001, 0, Version, 1, 96, 96), Plus(0x4004, 0)),
            Record(30, 0, 0, 40, 40),
            Comment(Plus(0x400A, Inline, Red, 1, 100f, 100f, 50f, 50f), Plus(0x4002, 0)));

        using Raster<Rgba8> raster = Render(file);

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.Row(120)[120]);
    }

    [Fact]
    public void ASplitObjectWhoseLastRecordHasNoContinueFlagIsWhole()
    {
        byte[] path = Values(Version, 4, Compressed, Points(20, 20, 120, 20, 120, 120, 20, 120), new byte[] { 0, 1, 1, 0x81 });
        byte[] file = EmfPlus(
            Plus(0x4008, Inline | (3 << 8) | 1, path.Length, path[..16]),
            Plus(0x4008, (3 << 8) | 1, path[16..]),
            Plus(0x4014, Inline | 1, Red));

        using Raster<Rgba8> raster = Render(file);

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.Row(70)[70]);
    }
}
