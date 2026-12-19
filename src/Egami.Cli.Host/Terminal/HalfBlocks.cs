using System.Globalization;
using System.Text;

namespace Egami.Cli.Hosting;

/// <summary>
/// A picture in Unicode half blocks: each character cell is two pixels, one above the other, drawn with the cell's foreground
/// and background colors. A transparent pixel leaves the terminal's own background.
/// </summary>
internal static class HalfBlocks
{
    private const char Upper = '▀', Lower = '▄';

    /// <summary>
    /// The lines of a picture of 24-bit colors, as UTF-8 text with escape sequences. <paramref name="rgba"/> holds
    /// <paramref name="width"/> × <paramref name="height"/> pixels of red, green, blue and alpha; a pixel below half alpha is
    /// transparent, and the others are put over black.
    /// </summary>
    public static byte[] Encode(ReadOnlySpan<byte> rgba, int width, int height)
    {
        StringBuilder text = new(((height + 1) / 2) * ((width * 40) + 8));
        for (int y = 0; y < height; y += 2)
        {
            int front = -1, back = -1;
            for (int x = 0; x < width; x++)
            {
                int top = Color(rgba, width, x, y), bottom = y + 1 < height ? Color(rgba, width, x, y + 1) : -1;
                (char glyph, int foreground, int background) = top >= 0 ? (Upper, top, bottom)
                    : bottom >= 0 ? (Lower, bottom, -1)
                    : (' ', front, -1);
                if (background != back)
                {
                    if (background < 0)
                    {
                        text.Append("\x1b[49m");
                    }
                    else
                    {
                        Set(text, "48", background);
                    }

                    back = background;
                }

                if (foreground != front && foreground >= 0)
                {
                    Set(text, "38", foreground);
                    front = foreground;
                }

                text.Append(glyph);
            }

            text.Append("\x1b[0m\n");
        }

        return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <summary>
    /// The same picture in the console's sixteen colors, for a console that does not take escape sequences.
    /// <paramref name="colors"/> holds a <see cref="ConsoleColor"/> a pixel; a value above 15 is transparent.
    /// </summary>
    public static void Write(ITerminal terminal, ReadOnlySpan<byte> colors, int width, int height)
    {
        StringBuilder run = new();
        for (int y = 0; y < height; y += 2)
        {
            (ConsoleColor? Front, ConsoleColor? Back) current = (null, null);
            for (int x = 0; x < width; x++)
            {
                ConsoleColor? top = Console16(colors[(y * width) + x]), bottom = y + 1 < height ? Console16(colors[((y + 1) * width) + x]) : null;
                (char glyph, ConsoleColor? foreground, ConsoleColor? background) = top is not null ? (Upper, top, bottom)
                    : bottom is not null ? (Lower, bottom, null)
                    : (' ', null, null);
                if (run.Length > 0 && current != (foreground, background))
                {
                    terminal.Write(run.ToString(), current.Front, current.Back);
                    run.Clear();
                }

                current = (foreground, background);
                run.Append(glyph);
            }

            terminal.Write(run.ToString(), current.Front, current.Back);
            terminal.Write("\n", null, null);
            run.Clear();
        }
    }

    private static ConsoleColor? Console16(byte value) => value <= 15 ? (ConsoleColor)value : null;

    private static int Color(ReadOnlySpan<byte> rgba, int width, int x, int y)
    {
        int at = ((y * width) + x) * 4;
        int alpha = rgba[at + 3];
        return alpha < 128 ? -1 : (Over(rgba[at], alpha) << 16) | (Over(rgba[at + 1], alpha) << 8) | Over(rgba[at + 2], alpha);
    }

    private static int Over(int value, int alpha) => ((value * alpha) + 127) / 255;

    private static void Set(StringBuilder text, string layer, int color)
    {
        text.Append(CultureInfo.InvariantCulture, $"\x1b[{layer};2;{color >> 16};{(color >> 8) & 255};{color & 255}m");
    }
}
