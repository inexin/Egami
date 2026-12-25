using System.Diagnostics;
using System.Numerics;

using Egami.Drawing.Tracing;

namespace Egami.Drawing.Tests.Tracing;

/// <summary>How near pixel art's curve spans come to pixel centres, however long they are.</summary>
public class PixelArtSpanTests
{
    [Fact]
    public void LongSpansFindTheSameDistanceAsEveryCentreAroundThem()
    {
        var random = new Random(5);
        for (int trial = 0; trial < 400; trial++)
        {
            float size = trial % 2 == 0 ? 40 : 4;
            Vector2 Point() => new(random.NextSingle() * size, random.NextSingle() * size);
            Vector2 a = Point(), b = Point(), c = Point();

            // Flat and upright spans too.
            if (trial % 5 == 0)
            {
                (b.Y, c.Y) = (a.Y, a.Y);
            }
            else if (trial % 7 == 0)
            {
                (b.X, c.X) = (a.X, a.X);
            }

            Assert.Equal(EveryCentre(a, b, c), PixelArtTracer.DistanceToCentre(a, b, c), 1e-5f);
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ALongDiagonalSpanTakesTimeProportionalToItsLength()
    {
        var clock = Stopwatch.StartNew();
        float distance = PixelArtTracer.DistanceToCentre(new Vector2(0, 0), new Vector2(4000, 4000), new Vector2(8000, 8000));
        Assert.Equal(0, distance, 1e-3f);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(0.5), $"{clock.Elapsed.TotalSeconds:F1} s.");
    }

    private static float EveryCentre(Vector2 a, Vector2 b, Vector2 c)
    {
        Span<Vector2> curve = stackalloc Vector2[9];
        for (int q = 0; q <= 8; q++)
        {
            float t = q / 8f, u = 1 - t;
            curve[q] = (u * u * a) + (2 * u * t * b) + (t * t * c);
        }

        float best = 0.65f * 0.65f;
        for (int y = -2; y <= 42; y++)
        {
            for (int x = -2; x <= 42; x++)
            {
                var center = new Vector2(x + 0.5f, y + 0.5f);
                for (int q = 1; q <= 8; q++)
                {
                    Vector2 d = curve[q] - curve[q - 1];
                    float length = d.LengthSquared();
                    float t = length > 0 ? Math.Clamp(Vector2.Dot(center - curve[q - 1], d) / length, 0, 1) : 0;
                    best = MathF.Min(best, Vector2.DistanceSquared(center, curve[q - 1] + (t * d)));
                }
            }
        }

        return MathF.Sqrt(best);
    }
}
