using System.Globalization;

namespace Egami.Video.Containers.Mp4;

/// <summary>
/// A start timecode for a QuickTime timecode (tmcd) track (Apple's QuickTime File Format, Timecode Media): SMPTE text such as
/// "01:00:00:00", or "01:00:00;00" (";" or "." before the frames) for drop-frame timecode at 29.97 or 59.94 frames a second,
/// which skips frame numbers 00 and 01 (00 to 03 at 59.94) at the start of every minute but every tenth.
/// </summary>
internal readonly record struct MovTimecode(int Hours, int Minutes, int Seconds, int Frames, bool DropFrame)
{
    /// <summary>The tmcd flags: drop frame, and a 24-hour maximum.</summary>
    private const uint DropFrameFlag = 1, TwentyFourHourFlag = 2;

    /// <summary>Parses "HH:MM:SS:FF" or, for drop frame, "HH:MM:SS;FF" (or "HH:MM:SS.FF"); throws when the text is neither.</summary>
    public static MovTimecode Parse(string text, string parameter)
    {
        ArgumentNullException.ThrowIfNull(text, parameter);
        if (text.Length != 11 || text[2] != ':' || text[5] != ':' || text[8] is not (':' or ';' or '.')
            || !Field(text, 0, 24, out int h) || !Field(text, 3, 60, out int m) || !Field(text, 6, 60, out int s) || !Field(text, 9, 100, out int f))
        {
            throw new ArgumentException($"'{text}' is not a timecode: write HH:MM:SS:FF, such as 01:00:00:00, with hours below 24 and minutes and seconds below 60, or HH:MM:SS;FF for drop-frame timecode.", parameter);
        }

        return new MovTimecode(h, m, s, f, text[8] != ':');
    }

    private static bool Field(string text, int at, int below, out int value)
    {
        value = 0;
        return char.IsAsciiDigit(text[at]) && char.IsAsciiDigit(text[at + 1])
            && (value = ((text[at] - '0') * 10) + (text[at + 1] - '0')) < below;
    }

    /// <summary>Gets the whole frames a second the timecode counts at a frame rate: 30 at 29.97, 25 at 25.</summary>
    public static int FramesPerSecond(Rational rate) => (int)Math.Max(1, Math.Round((double)rate.Numerator / rate.Denominator));

    /// <summary>
    /// Gets the frame number the timecode stands for at <paramref name="rate"/>, as the tmcd sample holds it; throws when the
    /// timecode does not exist at that rate (a frame past the last of a second, drop frame at a rate other than 29.97 or 59.94,
    /// or one of the frame numbers drop-frame timecode skips).
    /// </summary>
    public uint FrameNumber(Rational rate, string parameter)
    {
        int fps = FramesPerSecond(rate);
        string text = ToString();
        if (Frames >= fps)
        {
            throw new ArgumentException($"The timecode {text} has frame {Frames:00}, but the video runs at {fps} frames a second (frames 00 to {fps - 1:00}).", parameter);
        }

        long frame = ((((Hours * 60L) + Minutes) * 60) + Seconds) * fps + Frames;
        if (!DropFrame)
        {
            return (uint)frame;
        }

        if (rate.Denominator != 1001 || fps is not (30 or 60))
        {
            throw new ArgumentException($"The timecode {text} is drop-frame (';' before the frames), which counts 29.97 or 59.94 frames a second; the video runs at {(double)rate.Numerator / rate.Denominator:0.###}. Write {text[..8]}:{text[9..]}.", parameter);
        }

        int drop = fps / 15;
        if (Seconds == 0 && Frames < drop && Minutes % 10 != 0)
        {
            throw new ArgumentException($"The timecode {text} does not exist in drop-frame timecode: frames 00 to {drop - 1:00} are skipped at the start of every minute but every tenth.", parameter);
        }

        long minutes = (Hours * 60L) + Minutes;
        return (uint)(frame - (drop * (minutes - (minutes / 10))));
    }

    /// <summary>
    /// Gets the tmcd sample description (the whole box): the flags, the time scale and frame duration, and the frames a second.
    /// The time scale is the video's own when a frame lasts a whole number of its ticks, as the frame times then match.
    /// </summary>
    public byte[] SampleEntry(Rational rate, uint videoTimescale)
    {
        (uint timescale, uint frameDuration) = videoTimescale > 0 && (long)videoTimescale * rate.Denominator % rate.Numerator == 0 && (long)videoTimescale * rate.Denominator / rate.Numerator is > 0 and <= uint.MaxValue
            ? (videoTimescale, (uint)((long)videoTimescale * rate.Denominator / rate.Numerator))
            : ((uint)Math.Min(rate.Numerator, uint.MaxValue), (uint)Math.Min(rate.Denominator, uint.MaxValue));
        BoxWriter w = new();
        w.Start("tmcd");
        w.Zeros(6);
        w.U16(1); // data reference index
        w.U32(0); // reserved
        w.U32((DropFrame ? DropFrameFlag : 0) | TwentyFourHourFlag);
        w.U32(timescale);
        w.U32(frameDuration);
        w.U8(FramesPerSecond(rate));
        w.Zeros(3);
        w.End();
        return w.ToArray();
    }

    /// <summary>
    /// Writes the timecode media information (tmcd with tcmi) inside gmhd: how a player draws the timecode, here 12-point text
    /// in the default font, black on white.
    /// </summary>
    public static void WriteMediaInformation(BoxWriter w)
    {
        w.Start("tmcd");
        w.StartFull("tcmi", 0, 0);
        w.U16(0); // text font: the system font
        w.U16(0); // text face: plain
        w.U16(12); // text size
        w.U16(0);
        w.Zeros(6); // text color: black
        w.U16(0xFFFF); // background color: white
        w.U16(0xFFFF);
        w.U16(0xFFFF);
        byte[] font = "Helvetica"u8.ToArray();
        w.U8(font.Length);
        w.Bytes(font);
        w.End();
        w.End();
    }

    /// <inheritdoc/>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Hours:00}:{Minutes:00}:{Seconds:00}{(DropFrame ? ';' : ':')}{Frames:00}");
}
