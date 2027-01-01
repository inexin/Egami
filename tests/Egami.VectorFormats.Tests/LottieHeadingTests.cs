using System.Numerics;

using Egami.VectorFormats.Lottie;

namespace Egami.VectorFormats.Tests;

/// <summary>Auto orient against the way the position really goes, for positions split by axis or not, with and without loops.</summary>
public class LottieHeadingTests
{
    private static readonly string?[] Loops =
    [
        null,
        "loopOut('cycle')", "loopOut('pingpong')", "loopOut('offset')", "loopOut('continue')",
        "loopIn('cycle')", "loopIn('pingpong')", "loopIn('offset')", "loopIn('continue')",
        "loopOutDuration('cycle', 0.75)", "loopInDuration('pingpong', 0.75)",
    ];

    // Times, values and whether each key holds.
    private static readonly (float Time, float Value, bool Hold)[][] Axes =
    [
        [(0, 20, false)],
        [(0, 0, false), (10, 100, false)],
        [(0, 0, false), (100, 230, false)],
        [(0, 5, false), (10, 90, false), (20, 40, false)],
        [(0, 10, true), (10, 70, false), (20, 30, false)],
        [(0, 60, false), (7, 15, true), (13, 80, false)],
    ];

    private static Animatable Axis(int axis, int loop, bool eased)
    {
        (float Time, float Value, bool Hold)[] all = Axes[axis];
        Keyframe[] keys =
        [
            .. all.Select((k, i) => new Keyframe
            {
                Time = k.Time,
                Start = [k.Value],
                End = [i + 1 < all.Length ? all[i + 1].Value : k.Value],
                Hold = k.Hold,
                Easing = [eased ? new Easing(0.6f, 0.1f, 0.4f, 0.9f) : Egami.VectorFormats.Lottie.Easing.Linear],
            }),
        ];
        return new Animatable(keys) { Loop = Loops[loop] is string script ? Loop.Parse(script, 10, 0, 100) : null };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASplitPositionFacesTheWayItGoes(bool eased)
    {
        int compared = 0;
        for (int x = 0; x < Axes.Length; x++)
        {
            for (int y = 0; y < Axes.Length; y++)
            {
                for (int lx = 0; lx < Loops.Length; lx++)
                {
                    for (int ly = 0; ly < Loops.Length; ly++)
                    {
                        Transform transform = new() { Position = null, PositionX = Axis(x, lx, eased), PositionY = Axis(y, ly, eased) };
                        compared += Compare(transform, $"x {x} {Loops[lx]}, y {y} {Loops[ly]}");
                    }
                }
            }
        }

        Assert.True(compared > 200_000, $"{compared}");
    }

    // The heading against the move over a hundredth of a frame, at frames where that move is smooth and large enough to tell.
    private static int Compare(Transform transform, string what)
    {
        int compared = 0;
        for (double frame = -27.013; frame < 131; frame += 1.37)
        {
            Vector2 here = transform.PositionAt(frame), ahead = transform.PositionAt(frame + 0.01) - here, behind = here - transform.PositionAt(frame - 0.01);
            if (ahead.Length() < 0.01f || (ahead - behind).Length() > 0.03f * (ahead.Length() + behind.Length()))
            {
                continue;
            }

            Matrix3x2 m = transform.MatrixAt(frame, autoOrient: true);
            float off = MathF.IEEERemainder(MathF.Atan2(m.M12, m.M11) - MathF.Atan2(ahead.Y, ahead.X), 2 * MathF.PI);
            Assert.True(MathF.Abs(off) < 0.05f, $"{what}, frame {frame}: {off} off, moving {ahead}");
            compared++;
        }

        return compared;
    }
}
