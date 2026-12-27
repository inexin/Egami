using System.Buffers.Binary;
using System.Numerics;
using System.Text;

using Egami.Fonts;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Canvas;

/// <summary>Layers, thin pens and the glyph cache at the edges of their input ranges.</summary>
public class RasterCanvasEdgeCaseTests
{
    private static readonly Lazy<Typeface> ColorFace = new(() => Typeface.FromFile(TextTests.FontPath("derived/NotoColorEmoji-COLRv1-subset.ttf")));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALayerThatCannotBeMadeLeavesTheCanvasAsItWas(bool nested)
    {
        using Raster<Rgba8> image = Raster.Create(20, 20, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            if (nested)
            {
                canvas.SaveLayer(0.5f);
            }

            int count = canvas.SaveCount;
            Assert.Throws<ArgumentOutOfRangeException>(() => canvas.SaveLayer(new LayerOptions { Filter = o => o.Blur(-1) }));
            Assert.Equal(count, canvas.SaveCount);
            canvas.FillRect(new RectF(0, 0, 20, 20), new SolidPaint(Rgba8.Black));
            canvas.RestoreToCount(1);
        }

        Assert.Equal(nested ? 127 : 0, image.Row(10)[10].R, 1.0);
    }

    [Fact]
    public void APenWideOneWayIsNotAHairline()
    {
        using Raster<Rgba8> image = Raster.Create(200, 40, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.Scale(20, 0.04f);
            canvas.StrokePath(Path.Line(new Vector2(5, 0), new Vector2(5, 1000)), new Stroke(1), new SolidPaint(Rgba8.Black));
        }

        Assert.Equal(Rgba8.Black, image.Row(20)[92]);
        Assert.Equal(Rgba8.Black, image.Row(20)[108]);
        Assert.Equal(Rgba8.White, image.Row(20)[80]);
    }

    [Fact]
    public void GdiPlusShapeSamplingDoesNotReachCachedText()
    {
        var font = new Font(TextTests.Noto.Value, 23.71f) { Hinting = FontHinting.None };
        Same(
            font,
            "wave",
            new CanvasOptions { Antialiasing = Antialiasing.GdiPlus },
            new CanvasOptions());
    }

    [Theory]
    [InlineData("linear")]
    [InlineData("offset")]
    public void AColorGlyphCachedForOneCanvasIsRightForAnother(string difference)
    {
        var options = difference == "linear" ? new CanvasOptions { ColorSpace = ColorSpace.Linear } : new CanvasOptions { PixelOffset = PixelOffset.None };
        var font = new Font(ColorFace.Value, difference == "linear" ? 31.37f : 33.19f) { Hinting = FontHinting.None };
        Same(font, "\U0001F600", options, new CanvasOptions());
    }

    [Fact]
    public void AColorGlyphMovesOnceWithoutAPixelOffset()
    {
        var font = new Font(ColorFace.Value, 32) { Hinting = FontHinting.None };
        // Each from an empty cache, so that neither draws the other's mask.
        GlyphCache.Clear();
        using Raster<Rgba8> none = Draw(font, "\U0001F600", new CanvasOptions { PixelOffset = PixelOffset.None }, new Vector2(20, 60));
        GlyphCache.Clear();
        using Raster<Rgba8> half = Draw(font, "\U0001F600", new CanvasOptions(), new Vector2(20.5f, 60.5f));
        Equal(half, none);
    }

    [Fact]
    public void AColorGlyphTooBigToCacheIsStillDrawn()
    {
        Typeface face = SyntheticFont.Build(1000, [SyntheticFont.Box(-1000, -1000, 3000, 3000)], "A", transforms: 0);
        using Raster<Rgba8> image = Raster.Create(200, 200, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.DrawText("C", new Vector2(50, 150), new Font(face, 200), new SolidPaint(Rgba8.Black));
        }

        Assert.Equal(new Rgba8(255, 0, 0, 255), image.Row(100)[100]);
    }

    [Fact]
    public void ARunThatFailsLeavesTheNextOneWhole()
    {
        var bad = new Font(WithABrokenGlyph('B'), 20);
        var good = new Font(TextTests.Noto.Value, 20);
        using Raster<PremulBgra8> expected = Raster.Create<PremulBgra8>(100, 40), actual = Raster.Create<PremulBgra8>(100, 40);
        using (RasterCanvas<PremulBgra8> canvas = expected.CreateCanvas())
        {
            canvas.DrawText("next", new Vector2(10, 30), good, new SolidPaint(Rgba8.Black));
        }

        using (RasterCanvas<PremulBgra8> canvas = actual.CreateCanvas())
        {
            Assert.Throws<CorruptDataException>(() => canvas.DrawText("AB", new Vector2(40, 30), bad, new SolidPaint(Rgba8.Black)));
            canvas.DrawText("next", new Vector2(10, 30), good, new SolidPaint(Rgba8.Black));
        }

        for (int y = 0; y < 40; y++)
        {
            Assert.True(expected.Row(y).SequenceEqual(actual.Row(y)), $"row {y}");
        }
    }

    [Fact]
    public void AGdiPlusThinPenTakesALineThatLeavesTheFloatRange()
    {
        // Scaled, the far end is past the largest float.
        using Raster<Rgba8> image = Raster.Create(20, 20, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas(new CanvasOptions { Antialiasing = Antialiasing.GdiPlus }))
        {
            canvas.Scale(1, 10);
            canvas.StrokePath(Path.Line(new Vector2(5, 0), new Vector2(5, 1e38f)), new Stroke(0.3f), new SolidPaint(Rgba8.Black));
        }

        Assert.Equal(20, image.Height);
    }

    // Noto Sans with one glyph's first contour said to end past the glyph's data, loaded so that drawing it throws.
    private static Typeface WithABrokenGlyph(char c)
    {
        byte[] font = File.ReadAllBytes(TextTests.FontPath("NotoSans-Regular.ttf"));
        ushort glyph = Typeface.FromMemory(font.ToArray()).GetGlyph(c);
        int glyf = Table(font, "glyf"), loca = Table(font, "loca"), head = Table(font, "head");
        bool wide = BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(head + 50)) != 0;
        int at = glyf + (wide
            ? (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(loca + (4 * glyph)))
            : 2 * BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(loca + (2 * glyph))));
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(at + 10), 0x7FFF);
        return Typeface.FromMemory(font, options: new FontLoadOptions { Strict = true });

        static int Table(byte[] font, string tag)
        {
            int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> record = font.AsSpan(12 + (16 * i), 16);
                if (record[..4].SequenceEqual(Encoding.ASCII.GetBytes(tag)))
                {
                    return (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
                }
            }

            throw new InvalidOperationException(tag);
        }
    }

    // Drawing on a canvas with other options first must not change what the second canvas draws.
    private static void Same(Font font, string text, CanvasOptions first, CanvasOptions second)
    {
        GlyphCache.Clear();
        using Raster<Rgba8> alone = Draw(font, text, second, new Vector2(10, 50));
        GlyphCache.Clear();
        using Raster<Rgba8> other = Draw(font, text, first, new Vector2(10, 50));
        using Raster<Rgba8> after = Draw(font, text, second, new Vector2(10, 50));
        Equal(alone, after);
    }

    private static Raster<Rgba8> Draw(Font font, string text, CanvasOptions options, Vector2 origin)
    {
        Raster<Rgba8> image = Raster.Create(100, 80, Rgba8.White);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas(options);
        canvas.DrawText(text, origin, font, new SolidPaint(Rgba8.Black));
        return image;
    }

    private static void Equal(Raster<Rgba8> expected, Raster<Rgba8> actual)
    {
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(expected.Row(y).SequenceEqual(actual.Row(y)), $"row {y}");
        }
    }
}
