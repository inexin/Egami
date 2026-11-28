using System.CommandLine;

using Egami.Video.Containers;

namespace Egami.Video.Cli.Host;

/// <summary>
/// <c>--timecode</c> on <c>remux</c>, <c>encode</c> and <c>metadata</c> (V4.4): a QuickTime timecode track from a start
/// timecode, through <see cref="MovFormat.StartTimecode"/>. Like <c>ffmpeg -timecode 01:00:00:00</c> to a .mov.
/// </summary>
internal static class Timecodes
{
    /// <summary>Creates the option.</summary>
    public static Option<string?> CreateOption() => new("--timecode")
    {
        Description = "QuickTime (.mov) only: write a timecode track starting at this SMPTE timecode, such as 01:00:00:00, or 01:00:00;00 (';' before the frames) for drop-frame timecode at 29.97 or 59.94 frames a second. It counts at the first video track's frame rate and replaces the input's timecode; without it, a .mov input's timecode is kept.",
        HelpName = "HH:MM:SS:FF",
    };

    /// <summary>The target with a QuickTime container that writes the timecode; other containers fail, as do strings that are no timecode.</summary>
    public static MediaTarget Apply(MediaTarget target, string? timecode)
    {
        if (timecode is null)
        {
            return target;
        }

        if (target.Container is not MovFormat mov)
        {
            throw new UsageException($"--timecode writes a QuickTime timecode track; the output is {target.Container.Name}. Write .mov, or give --format mov.");
        }

        try
        {
            return target with { Container = new MovFormat { MoovAtEnd = mov.MoovAtEnd, StartTimecode = timecode } };
        }
        catch (ArgumentException e)
        {
            throw new UsageException($"--timecode: {e.Message.Split(" (Parameter", 2)[0]}");
        }
    }

    /// <summary>The context a job writes with: the session's, with the target's container in front when it carries options (fragments, a timecode).</summary>
    public static MediaContext ContextFor(VideoSession session, MediaTarget target) =>
        target.Container is Mp4Format { Fragments: not null } or MovFormat { StartTimecode: not null }
            ? session.Context.WithContainer(target.Container)
            : session.Context;
}
