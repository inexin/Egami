using System.Numerics;

using BenchmarkDotNet.Attributes;

using Egami.Fonts;
using Egami.Metafiles;
using Egami.Operations;
using Egami.Pixels;
using Egami.Svg;

namespace Egami.Drawing.Benchmarks;

/// <summary>
/// Writing 10,000 shapes (rectangles, ovals, lines and stars by turns, as the EMF writer's speed gate draws them) to EMF with
/// <see cref="EmfCanvas"/> and to SVG with <see cref="SvgCanvas"/>, into memory. The fresh-star cases build each star anew, so
/// the EMF writer cannot reuse the overlap-free outline it makes of a nonzero path.
/// </summary>
[MemoryDiagnoser]
public class VectorWriterBenchmarks
{
    private const int Width = 160, Height = 120;
    private readonly (int Kind, RectF Box, Rgba8 Color)[] _shapes = Shapes(10_000);
    private readonly Path _star = Star();
    private readonly Stroke _stroke = new(1.5f);
    private readonly Path _word = Word();
    private readonly int _dense = 2000;
    private readonly RectF[] _multiplied = Multiplied(1000);
    private readonly SolidPaint _multiply = new(new Rgba8(200, 180, 90, 120)) { BlendMode = BlendMode.Multiply };

    /// <summary>One path of a word's outlines 2,001 times at one place, as a glyph run of characters on one another is drawn.</summary>
    [Benchmark]
    public long EmfSamePlaceText() => WritePath(SamePlace());

    /// <summary>One path of 2,000 squares on one another, too many overlapping parts to resolve.</summary>
    [Benchmark]
    public long EmfDenseSquares() => WritePath(DenseSquares(_dense));

    /// <summary>1,000 rectangles that multiply with what is below them, each of which is written as a picture.</summary>
    [Benchmark]
    public long EmfMultiplyRects()
    {
        using MemoryStream stream = new();
        using (EmfCanvas c = new(stream, 200, 150))
        {
            foreach (RectF box in _multiplied)
            {
                c.FillRect(box, _multiply);
            }
        }

        return stream.Length;
    }

    private static RectF[] Multiplied(int count)
    {
        Random random = new(7);
        RectF[] boxes = new RectF[count];
        for (int i = 0; i < count; i++)
        {
            boxes[i] = new RectF(random.NextSingle() * 180, random.NextSingle() * 130, 4 + (random.NextSingle() * 16), 4 + (random.NextSingle() * 16));
        }

        return boxes;
    }

    private static long WritePath(Path path)
    {
        using MemoryStream stream = new();
        using (EmfCanvas c = new(stream, Width, Height))
        {
            c.FillPath(path, new Rgba8(20, 30, 120, 255));
        }

        return stream.Length;
    }

    /// <summary>Built anew for each write, so that no outline is remembered from the one before.</summary>
    private Path SamePlace()
    {
        PathBuilder b = new();
        for (int i = 0; i < 2001; i++)
        {
            b.AddPath(_word);
        }

        return b.ToPath();
    }

    private static Path DenseSquares(int count)
    {
        Random random = new(3);
        PathBuilder b = new();
        for (int i = 0; i < count; i++)
        {
            b.AddRect(new RectF(random.NextSingle() * 40, random.NextSingle() * 40, 5, 5));
        }

        return b.ToPath();
    }

    private static Path Word()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(System.IO.Path.Combine(root, "Egami.slnx")))
        {
            root = System.IO.Path.GetDirectoryName(root.TrimEnd(System.IO.Path.DirectorySeparatorChar))!;
        }

        Typeface face = Typeface.FromFile(System.IO.Path.Combine(root, "tests", "fonts", "NotoSans-Regular.ttf"));
        return new Font(face, 40).GetTextPath("Figure", new Vector2(10, 60));
    }

    [Benchmark(Baseline = true)]
    public long Svg() => Write(s => new SvgCanvas(s, Width, Height), fresh: false);

    [Benchmark]
    public long Emf() => Write(s => new EmfCanvas(s, Width, Height), fresh: false);

    [Benchmark]
    public long SvgFreshStars() => Write(s => new SvgCanvas(s, Width, Height), fresh: true);

    [Benchmark]
    public long EmfFreshStars() => Write(s => new EmfCanvas(s, Width, Height), fresh: true);

    private long Write(Func<Stream, Canvas> open, bool fresh)
    {
        using MemoryStream stream = new();
        using (Canvas c = open(stream))
        {
            foreach ((int kind, RectF box, Rgba8 color) in _shapes)
            {
                switch (kind)
                {
                    case 0:
                        c.FillRect(box, color);
                        break;
                    case 1:
                        c.FillOval(box, color);
                        break;
                    case 2:
                        c.DrawLine(new Vector2(box.X, box.Y), new Vector2(box.Right, box.Bottom), _stroke, color);
                        break;
                    default:
                        c.Save();
                        c.Translate(box.X, box.Y);
                        c.FillPath(fresh ? Star() : _star, color);
                        c.Restore();
                        break;
                }
            }
        }

        return stream.Length;
    }

    private static (int, RectF, Rgba8)[] Shapes(int count)
    {
        Random random = new(7);
        (int, RectF, Rgba8)[] shapes = new (int, RectF, Rgba8)[count];
        for (int i = 0; i < count; i++)
        {
            float x = random.NextSingle() * (Width - 20), y = random.NextSingle() * (Height - 20);
            RectF box = new(x, y, 4 + (random.NextSingle() * 16), 4 + (random.NextSingle() * 16));
            shapes[i] = (i % 4, box, new Rgba8((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)(128 + random.Next(128))));
        }

        return shapes;
    }

    /// <summary>A five-pointed star drawn in one stroke, filled nonzero: its middle overlaps itself.</summary>
    private static Path Star()
    {
        PathBuilder b = new();
        for (int i = 0; i < 5; i++)
        {
            float a = (i * 4 * MathF.PI / 5) - (MathF.PI / 2);
            Vector2 p = new Vector2(10, 10) + (new Vector2(MathF.Cos(a), MathF.Sin(a)) * 10);
            if (i == 0)
            {
                b.MoveTo(p);
            }
            else
            {
                b.LineTo(p);
            }
        }

        return b.Close().ToPath(FillRule.NonZero);
    }
}
