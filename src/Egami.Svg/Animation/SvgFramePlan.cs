using System.Globalization;

using Egami.AnimationFrameDrawing;

namespace Egami.Svg.Animation;

/// <summary>When the frames of an animated SVG document are drawn.</summary>
internal static class SvgFramePlan
{
    public static FramePlan Of(SvgAnimationInfo info, SvgAnimationOptions options)
    {
        double rate = options.FrameRate;
        string? warning = null;
        long length;
        bool endInclusive = false;
        bool loops = info.LoopPeriod is not null;
        if (options.Length is TimeSpan given)
        {
            length = given.Ticks;
        }
        else if (!info.HasAnimations)
        {
            length = 0;
            endInclusive = true;
        }
        else if (info.LoopPeriod is TimeSpan period)
        {
            length = period.Ticks;
            if (length > options.MaxLength.Ticks)
            {
                // Part of a loop does not loop.
                warning = string.Create(CultureInfo.InvariantCulture, $"The animation loops every {period.TotalSeconds:0.###} s; frames are drawn for the first {options.MaxLength.TotalSeconds:0.###} s (SvgAnimationOptions.MaxLength).");
                length = options.MaxLength.Ticks;
                loops = false;
            }
        }
        else if (info.Duration is TimeSpan end)
        {
            // Up to the moment the last animation ends, which is drawn too: a document that plays once ends on its final state.
            length = Math.Max(0, end.Ticks - options.Start.Ticks);
            endInclusive = true;
            if (length > options.MaxLength.Ticks)
            {
                warning = string.Create(CultureInfo.InvariantCulture, $"The animation ends after {end.TotalSeconds:0.###} s; frames are drawn for the first {options.MaxLength.TotalSeconds:0.###} s (SvgAnimationOptions.MaxLength).");
                length = options.MaxLength.Ticks;
                endInclusive = false;
            }
        }
        else
        {
            warning = string.Create(CultureInfo.InvariantCulture, $"The animation runs forever without a common loop period; frames are drawn for the first {options.MaxLength.TotalSeconds:0.###} s (SvgAnimationOptions.MaxLength).");
            length = options.MaxLength.Ticks;
        }

        return FramePlan.Of(options.Start, length, rate, endInclusive, loops, warning);
    }
}
