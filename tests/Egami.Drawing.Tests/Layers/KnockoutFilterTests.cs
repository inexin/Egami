using System.Numerics;

using Egami.Colors;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Layers;

/// <summary>
/// A layer in a knockout group against its own parts: what was there keeps what the layer's coverage leaves, filtered coverage
/// for a filter that spreads it, and the layer comes in as its blend mode makes it. Dissolve, which places its own dots, is not among the modes.
/// </summary>
public class KnockoutFilterTests
{
    private const int W = 32, H = 24;

    private static readonly RgbaF32 First = new(0.1f, 0.4f, 0.9f, 0.8f);

    // "none" and "invert" leave the coverage where it was drawn; the others spread it.
    private static readonly Dictionary<string, Action<RasterOps>?> Filters = new()
    {
        ["none"] = null,
        ["invert"] = o => o.Invert(),
        ["blur"] = o => o.Blur(1.5f),
        ["offset"] = o => o.Offset(3, 2, EdgeMode.Transparent),
        ["shadow"] = o => o.DropShadow(-3, 2, 1, new Rgba8(0, 0, 0, 255), new DropShadowOptions { Expand = false }),
    };

    public static TheoryData<string, float, bool> Cases()
    {
        TheoryData<string, float, bool> data = [];
        foreach (string filter in Filters.Keys)
        {
            foreach (float alpha in (float[])[1, 0.5f])
            {
                data.Add(filter, alpha, false);
                data.Add(filter, alpha, true);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void EightBit(string filter, float alpha, bool clipped) => Check<Rgba8>(filter, alpha, clipped, 4, false);

    [Theory]
    [MemberData(nameof(Cases))]
    public void SixteenBit(string filter, float alpha, bool clipped) => Check<Rgba16>(filter, alpha, clipped, 3, false);

    [Theory]
    [MemberData(nameof(Cases))]
    public void FloatingPoint(string filter, float alpha, bool clipped) => Check<RgbaF32>(filter, alpha, clipped, 3, false);

    [Theory]
    [MemberData(nameof(Cases))]
    public void WithoutAlpha(string filter, float alpha, bool clipped) => Check<Rgb8>(filter, alpha, clipped, 4, true);

    [Theory]
    [MemberData(nameof(Cases))]
    public void RecordedAndPlayedBack(string filter, float alpha, bool clipped)
    {
        foreach (BlendMode mode in Modes())
        {
            using Raster<Rgba8> direct = Render<Rgba8>(default, c => Scene(c, Filters[filter], mode, alpha, 0.6f, clipped));
            using PictureRecorder recorder = new(new RectF(0, 0, W, H));
            Scene(recorder, Filters[filter], mode, alpha, 0.6f, clipped);
            using Raster<Rgba8> played = recorder.Finish().ToRaster<Rgba8>();
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    Near(Premultiplied(direct, x, y), Premultiplied(played, x, y), 2, $"{mode} at {x},{y}");
                }
            }
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.5f)]
    public void AShadowOnAnInkCanvas(float alpha)
    {
        static void Under(InkCanvas c) => c.FillRect(new RectF(4, 4, 14, 14), new SolidPaint(new RgbaF32(0, 1, 1, 1)));
        static void Shadow(InkCanvas c, float a) => c.DrawShadow(
            Path.Rect(new RectF(10, 8, 12, 10)),
            new ShadowOptions { Elevation = 6, AmbientColor = new RgbaF32(0, 0, 0, a), SpotColor = default });

        InkSet inks = InkSet.FromProfile(ColorProfile.Fogra39);
        using InkRaster under = Draw(Under), layer = Draw(c => Shadow(c, alpha)), shape = Draw(c => Shadow(c, 1));
        using InkRaster group = Draw(c =>
        {
            c.SaveLayer(new LayerOptions { Knockout = true });
            Under(c);
            Shadow(c, alpha);
            c.Restore();
        });

        bool touched = false;
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                float f = shape.Alpha.Row8(y)[x] / 255f;
                touched |= f > 0 && under.Alpha.Row8(y)[x] > 0;
                for (int p = 0; p <= inks.Count; p++)
                {
                    float want = (Value(under, p, x, y) * (1 - f)) + Value(layer, p, x, y);
                    Assert.True(MathF.Abs(want - Value(group, p, x, y)) <= 3 / 255f, $"plane {p} at {x},{y}: {Value(group, p, x, y)} against {want}");
                }
            }
        }

        Assert.True(touched);

        InkRaster Draw(Action<InkCanvas> draw)
        {
            InkRaster plates = new(inks, W, H);
            using InkCanvas canvas = new(plates);
            draw(canvas);
            return plates;
        }

        float Value(InkRaster plates, int p, int x, int y) => (p < inks.Count ? plates.Plates[p] : plates.Alpha).Row8(y)[x] / 255f;
    }

    private static IEnumerable<BlendMode> Modes() => Enum.GetValues<BlendMode>().Where(m => m != BlendMode.Dissolve);

    private static void Clip(Egami.Drawing.Canvas c) => c.ClipPath(Path.Circle(new Vector2(15.5f, 11.5f), 9.7f));

    private static void DrawFirst(Egami.Drawing.Canvas c) => c.FillRect(new RectF(3, 3, 18, 15), new SolidPaint(First));

    private static void DrawElement(Egami.Drawing.Canvas c, float alpha) => c.FillOval(new RectF(9.25f, 6.5f, 17, 13), new SolidPaint(new RgbaF32(0.9f, 0.5f, 0.2f, alpha)));

    private static void Scene(Egami.Drawing.Canvas c, Action<RasterOps>? filter, BlendMode mode, float alpha, float opacity, bool clipped)
    {
        c.SaveLayer(new LayerOptions { Knockout = true });
        DrawFirst(c);
        if (clipped)
        {
            Clip(c);
        }

        c.SaveLayer(new LayerOptions { Filter = filter, BlendMode = mode, Opacity = opacity });
        DrawElement(c, alpha);
        c.Restore();
        c.Restore();
    }

    private static Raster<TPixel> Render<TPixel>(TPixel? page, Action<Egami.Drawing.Canvas> draw)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> raster = page is TPixel color ? Raster.Create<TPixel>(W, H, color) : Raster.Create<TPixel>(W, H);
        using (RasterCanvas<TPixel> canvas = raster.CreateCanvas())
        {
            draw(canvas);
        }

        return raster;
    }

    private static Vector4 Premultiplied<TPixel>(Raster<TPixel> raster, int x, int y)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        RgbaF32[] pixel = new RgbaF32[1];
        PixelConvert.Convert<TPixel, RgbaF32>(raster.Row(y).Slice(x, 1), pixel);
        RgbaF32 p = pixel[0];
        return new Vector4(p.R * p.A, p.G * p.A, p.B * p.A, p.A);
    }

    private static void Near(Vector4 want, Vector4 got, float levels, string where)
    {
        Vector4 gap = Vector4.Abs(want - got);
        Assert.True(MathF.Max(MathF.Max(gap.X, gap.Y), MathF.Max(gap.Z, gap.W)) <= levels / 255, $"{where}: {got} against {want}");
    }

    private static void Check<TPixel>(string name, float alpha, bool clipped, float levels, bool opaque)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Action<RasterOps>? filter = Filters[name];
        bool spreads = name is not ("none" or "invert");
        using Raster<RgbaF32> first = Render<RgbaF32>(default, DrawFirst);
        using Raster<RgbaF32> clip = Render<RgbaF32>(default, c =>
        {
            if (clipped)
            {
                Clip(c);
            }

            c.Clear(Rgba8.White);
        });

        // The layer alone, and the same drawn opaque for the coverage its filter makes.
        using Raster<RgbaF32> layer = Alone(alpha), coverage = Alone(1);
        TPixel? page = null;
        if (opaque)
        {
            TPixel[] white = new TPixel[1];
            PixelConvert.Convert<RgbaF32, TPixel>([new RgbaF32(1, 1, 1, 1)], white);
            page = white[0];
        }

        RgbaF32[] source = new RgbaF32[1], made = new RgbaF32[1];
        foreach (BlendMode mode in Modes())
        {
            foreach (float opacity in (float[])[1, 0.6f])
            {
                using Raster<TPixel> got = Render(page, c => Scene(c, filter, mode, alpha, opacity, clipped));
                for (int y = 0; y < H; y++)
                {
                    for (int x = 0; x < W; x++)
                    {
                        Vector4 s = Premultiplied(layer, x, y);
                        source[0] = s.W > 0 ? new RgbaF32(s.X / s.W, s.Y / s.W, s.Z / s.W, s.W) : default;
                        made[0] = default;
                        Compositor.Blend<RgbaF32>(mode, source, made, opacity);
                        RgbaF32 m = made[0];
                        float f = MathF.Max(Premultiplied(coverage, x, y).W, s.W), c = clip.GetPixel(x, y).A;
                        // A spread layer's edges are in its pixels; any other element is also mixed in by its coverage.
                        float share = spreads ? c : f * c;
                        Vector4 want = (Premultiplied(first, x, y) * (1 - (f * c))) + (new Vector4(m.R * m.A, m.G * m.A, m.B * m.A, m.A) * share);
                        if (opaque)
                        {
                            want += Vector4.One * (1 - want.W);
                        }

                        Near(want, Premultiplied(got, x, y), levels, $"{mode} at opacity {opacity}, {x},{y}");
                    }
                }
            }
        }

        Raster<RgbaF32> Alone(float a) => Render<RgbaF32>(default, c =>
        {
            c.SaveLayer(new LayerOptions { Filter = filter });
            DrawElement(c, a);
            c.Restore();
        });
    }
}
