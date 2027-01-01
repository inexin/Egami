using System.Diagnostics;
using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Operations;
using Egami.Pixels;

using Path = Egami.Drawing.Path;

namespace Egami.Metafiles.Tests;

/// <summary>Calls that blend with what is beneath them: drawn over a kept raster of the picture, as over a replay of its history.</summary>
public class EmfBackdropTests(ITestOutputHelper output)
{
    private const int W = EmfCanvasTests.W, H = EmfCanvasTests.H;

    [Theory]
    [InlineData("mixed", MetafileKind.EmfPlusDual, 2f)]
    [InlineData("mixed", MetafileKind.Emf, 1f)]
    [InlineData("clips", MetafileKind.EmfPlusDual, 2f)]
    [InlineData("clips", MetafileKind.EmfPlusOnly, 1.5f)]
    [InlineData("layers", MetafileKind.EmfPlusDual, 2f)]
    [InlineData("layers", MetafileKind.Emf, 2f)]
    [InlineData("others", MetafileKind.EmfPlusDual, 2f)]
    [InlineData("blur", MetafileKind.EmfPlusDual, 2f)]
    [InlineData("blur", MetafileKind.EmfPlusDual, 1f)]
    public void TheKeptBackdropDrawsWhatAReplayDraws(string scene, MetafileKind kind, float scale)
    {
        EmfWriteOptions options = new() { Kind = kind, FallbackScale = scale };
        byte[] replayed = Write(Scene(scene), options, limit: 0);
        byte[] kept = Write(Scene(scene), options, before: 0, inspect: c => Assert.Equal(scene != "blur" || scale == 1, c.KeepsBackdrop));
        foreach (int zoom in (int[])[1, 2])
        {
            using Raster<Rgba8> a = EmfCanvasTests.Play(replayed, w: W * zoom, h: H * zoom), b = EmfCanvasTests.Play(kept, w: W * zoom, h: H * zoom);
            (double mean, int max, _) = EmfCanvasTests.Difference(a, b);
            output.WriteLine($"{scene} {kind} x{scale} at {zoom}: mean {mean:F4}, max {max}");
            // The replay draws shifted by whole pixels, which can round an antialiased edge pixel another way.
            Assert.InRange(max, 0, 2);
            Assert.InRange(PixelsApart(a, b), 0, 2);
        }

        Assert.Equal(Images(replayed), Images(kept));
    }

    [Theory]
    [InlineData(MetafileKind.EmfPlusDual)]
    [InlineData(MetafileKind.Emf)]
    public void SnapshotsPastTheBudgetAreCompressedAndDrawTheSame(MetafileKind kind)
    {
        static void Draw(Canvas c)
        {
            using Raster<Rgba8> image = Raster.Create<Rgba8>(16, 16);
            for (int i = 0; i < 12; i++)
            {
                image.Row(i).Fill(new Rgba8((byte)(20 * i), 120, 40, 200));
                c.DrawImage(image, new RectF(4 * i, 3 * i, 24, 24));
                c.DrawImageMask(image, new RectF(4 * i, 40, 12, 12), new SolidPaint(new Rgba8(0, 0, 255, 255)));
            }

            ((EmfCanvas)c).DrawImage(image, new RectF(0, 0, 16, 16), new RectF(90, 10, 16, 16), image, new RectF(0, 0, 16, 16));
            c.DrawImage(image, new RectF(60, 30, 24, 24));
            c.FillRect(new RectF(0, 0, 110, 60), Blend(200, 180, 90));
        }

        EmfWriteOptions options = new() { Kind = kind };
        long unbounded = 0;
        int encoded = 0;
        byte[] whole = Write(Draw, options, limit: 0, inspect: c => (unbounded, encoded) = (c.SnapshotBytes, c.EncodedTextures));
        const long Budget = 3000;
        using MemoryStream stream = new();
        using (EmfCanvas c = new(stream, W, H, options))
        {
            c.MaxBackdropPixels = 0;
            c.MaxSnapshotBytes = Budget;
            Draw(c);
            Assert.InRange(c.SnapshotBytes, 0, Budget);

            // The same pictures again: nothing is encoded that was encoded before.
            Draw(c);
            Assert.InRange(c.SnapshotBytes, 0, Budget);
            Assert.Equal(encoded, c.EncodedTextures);
        }

        Assert.True(unbounded > 3 * Budget, $"{unbounded:N0} bytes");
        Assert.Equal(Write(
            c =>
            {
                Draw(c);
                Draw(c);
            },
            options,
            limit: 0,
            inspect: _ => { }), stream.ToArray());
        Assert.NotEmpty(whole);
    }

    [Fact]
    public void ACompressedSnapshotComesBackWhateverTheLimitsOnFilesRead()
    {
        // An image made in code may be larger than the context lets a file be.
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxWidth = 8, MaxPixels = 64 } };
        using Raster<Rgba8> image = Raster.Create<Rgba8>(16, 16, context);
        image.Row(3).Fill(new Rgba8(10, 200, 40, 255));
        using MemoryStream stream = new();
        using EmfCanvas c = new(stream, W, H);
        c.MaxSnapshotBytes = 0;
        c.DrawImage(image, new RectF(4, 4, 32, 32));
        c.FillRect(new RectF(0, 0, 60, 60), Blend(200, 180, 90));
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(20, false)]
    [InlineData(200, true)]
    public void TheBackdropIsKeptOnlyWhenReplayingCostsMore(int calls, bool keeps)
        => Write(Multiplied(calls), new(), inspect: c => Assert.Equal(keeps, c.KeepsBackdrop));

    [Fact]
    public void TwoBlendedCallsOnALargePictureKeepNoBackdrop()
    {
        // 1,900 by 1,900 at the default scale of 2 is 14 million pixels, within the limit.
        using MemoryStream stream = new();
        using EmfCanvas c = new(stream, 1900, 1900);
        for (int i = 0; i < 3000; i++)
        {
            c.FillRect(new RectF(i % 100, i / 100, 2, 2), new Rgba8(10, 20, 30, 255));
        }

        c.FillRect(new RectF(500, 300, 40, 30), Blend(200, 180, 90));
        c.FillRect(new RectF(520, 310, 40, 30), Blend(90, 180, 200));
        Assert.False(c.KeepsBackdrop);
    }

    [Fact]
    public void ManyBlendedCallsDoNotReplayTheHistory()
    {
        long replayed = Allocated(limit: 0), kept = Allocated(limit: null);
        output.WriteLine($"replayed {replayed:N0} bytes, kept {kept:N0} bytes");
        Assert.True(kept < replayed / 2, $"{kept:N0} of {replayed:N0} bytes");

        static long Allocated(long? limit)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Write(Multiplied(300), new(), limit);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void AThousandBlendedRectanglesAreQuick()
    {
        Stopwatch watch = Stopwatch.StartNew();
        Write(Multiplied(1000), new());
        output.WriteLine($"{watch.ElapsedMilliseconds} ms");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void APicturePastTheLimitReplays()
    {
        // 4,000 by 3,000 at the default scale of 2 is 48 million pixels.
        using MemoryStream stream = new();
        using (EmfCanvas c = new(stream, 4000, 3000))
        {
            c.ReplaysBeforeBackdrop = 0;
            c.FillRect(new RectF(500, 300, 400, 300), Blend(200, 180, 90));
            c.FillRect(new RectF(700, 400, 400, 300), Blend(90, 180, 200));
            Assert.False(c.KeepsBackdrop);
        }

        using Raster<Rgba8> played = EmfCanvasTests.Play(stream.ToArray(), w: 400, h: 300);
        Assert.NotEqual(default, played.Row(50)[80]);
    }

    /// <summary>The pixels with a channel more than 1 apart.</summary>
    private static int PixelsApart(Raster<Rgba8> a, Raster<Rgba8> b)
    {
        int count = 0;
        for (int y = 0; y < a.Height; y++)
        {
            for (int x = 0; x < a.Width; x++)
            {
                Rgba8 p = a.Row(y)[x], q = b.Row(y)[x];
                if (Math.Abs(p.R - q.R) > 1 || Math.Abs(p.G - q.G) > 1 || Math.Abs(p.B - q.B) > 1 || Math.Abs(p.A - q.A) > 1)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static byte[] Write(Action<Canvas> draw, EmfWriteOptions options, long? limit = null, long? before = null, Action<EmfCanvas>? inspect = null)
    {
        using MemoryStream stream = new();
        using (EmfCanvas c = new(stream, W, H, options))
        {
            c.MaxBackdropPixels = limit ?? c.MaxBackdropPixels;
            c.ReplaysBeforeBackdrop = before;
            draw(c);
            inspect?.Invoke(c);
        }

        return stream.ToArray();
    }

    private static int Images(byte[] file) => Metafile.Load(file).Content.PlusRecords.Count(r => r.Type == 0x401A);

    private static SolidPaint Blend(byte r, byte g, byte b, byte a = 255, BlendMode mode = BlendMode.Multiply)
        => new(new Rgba8(r, g, b, a)) { BlendMode = mode };

    private static Action<Canvas> Multiplied(int count) => c =>
    {
        for (int i = 0; i < count; i++)
        {
            c.FillRect(new RectF(50 + (i % 17), i % 41, 4, 3), Blend(200, 180, 90, 120));
        }
    };

    private static Action<Canvas> Scene(string name) => name switch
    {
        "mixed" => Mixed,
        "clips" => Clips,
        "layers" => Layers,
        "others" => Others,
        _ => Blur,
    };

    private static void Mixed(Canvas c)
    {
        c.FillRect(new RectF(5, 5, 60, 50), new Rgba8(40, 160, 200, 255));
        c.FillOval(new RectF(20, 20, 50, 40), Blend(250, 120, 30, 200));
        c.FillRect(new RectF(30, 10, 50, 30), new Rgba8(20, 200, 80, 180));
        c.FillOval(new RectF(10, 30, 60, 40), Blend(90, 90, 220, 160, BlendMode.Screen));
        c.DrawLine(new Vector2(0, 0), new Vector2(90, 60), new Stroke(5), new Rgba8(0, 0, 0, 128));
        c.FillRect(new RectF(25.3f, 15.7f, 40.4f, 30.2f), Blend(255, 40, 40, 140, BlendMode.Difference));
        c.FillRect(new RectF(0, 0, 45, 45), Blend(40, 255, 40, 90, BlendMode.Source));
        c.FillOval(new RectF(15, 15, 40, 40), Blend(200, 200, 40, 220, BlendMode.Overlay));
    }

    private static void Clips(Canvas c)
    {
        c.FillRect(new RectF(0, 0, 100, 80), new Rgba8(230, 230, 210, 255));
        c.FillRect(new RectF(10, 10, 30, 30), Blend(250, 120, 30));
        c.Save();
        c.Translate(40, 30);
        c.Rotate(20);
        c.ClipPath(Path.Circle(new Vector2(10, 10), 22));
        c.FillRect(new RectF(-20, -20, 60, 60), Blend(40, 90, 220, 200));
        c.Save();
        c.ClipRect(new RectF(0, 0, 20, 20), ClipOp.Difference);
        c.FillRect(new RectF(-20, -20, 60, 60), new Rgba8(200, 30, 90, 150));
        c.FillOval(new RectF(-10, -10, 40, 40), Blend(90, 200, 90, 180, BlendMode.Screen));
        c.Clear(new RgbaF32(0.5f, 0.5f, 0.1f, 0.4f));
        c.Restore();
        c.FillRect(new RectF(5, 5, 30, 8), Blend(255, 0, 255, 120));
        c.Restore();
        c.FillRect(new RectF(5, 40, 80, 20), Blend(120, 220, 250, 210, BlendMode.Darken));
    }

    private static void Layers(Canvas c)
    {
        c.FillRect(new RectF(0, 0, 70, 60), new Rgba8(60, 130, 190, 255));
        c.SaveLayer(new LayerOptions { BlendMode = BlendMode.Multiply });
        c.FillOval(new RectF(10, 10, 40, 40), new Rgba8(250, 200, 40, 220));
        c.FillRect(new RectF(30, 20, 30, 20), new Rgba8(30, 200, 140, 180));
        c.Restore();
        c.SaveLayer(new LayerOptions { Opacity = 0.5f });
        c.FillRect(new RectF(20, 5, 40, 40), new Rgba8(200, 30, 30, 255));
        c.FillRect(new RectF(35, 25, 40, 30), new Rgba8(30, 30, 200, 255));
        c.Restore();
        c.FillRect(new RectF(0, 30, 90, 20), Blend(180, 180, 180, 255, BlendMode.Difference));
        c.SaveLayer(new LayerOptions { Bounds = new RectF(15, 15, 50, 40) });
        c.FillRect(new RectF(0, 0, 100, 80), Blend(120, 250, 120, 130));
        c.Restore();
        c.SaveLayer(new LayerOptions { BlendMode = BlendMode.Screen });
        c.FillOval(new RectF(30, 20, 45, 35), new Rgba8(90, 20, 120, 200));
        c.Restore();
    }

    private static void Others(Canvas c)
    {
        using Raster<Rgba8> image = Raster.Create<Rgba8>(4, 4);
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                image.Row(y)[x] = new Rgba8((byte)(x * 80), (byte)(y * 80), 120, 230);
            }
        }

        Font font = new(EmfImageTextTests.Noto, 24);
        c.FillRect(new RectF(0, 0, 80, 60), new Rgba8(200, 220, 240, 255));
        c.DrawImage(image, new RectF(5, 5, 40, 40), new SamplingOptions(), Blend(0, 0, 0));
        c.DrawText("Figure", new Vector2(10, 40), font, Blend(250, 40, 40, 200));
        c.DrawText("Text", new Vector2(20, 55), font, new SolidPaint(new Rgba8(0, 0, 0, 255)));
        c.DrawImage(image, new RectF(30, 10, 40, 40), new SamplingOptions(), Blend(0, 0, 0, 255, BlendMode.Screen));
        c.FillRect(new RectF(0, 20, 90, 25), Blend(250, 250, 90, 255, BlendMode.Difference));
    }

    private static void Blur(Canvas c)
    {
        c.FillRect(new RectF(5, 5, 70, 50), new Rgba8(40, 160, 200, 255));
        c.FillRect(new RectF(20, 20, 30, 30), Blend(250, 120, 30));
        c.FillOval(new RectF(30, 10, 40, 40), new SolidPaint(new Rgba8(200, 20, 60, 255)) { Blur = new MaskBlur(3) });
        c.FillRect(new RectF(10, 15, 60, 20), Blend(90, 220, 90, 200));
        c.FillRect(new RectF(35, 25, 40, 30), Blend(90, 90, 220, 200, BlendMode.Screen));
    }
}
