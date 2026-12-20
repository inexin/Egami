using System.Diagnostics;
using System.Text;

namespace Egami.Cli.Hosting;

/// <summary>What a terminal said about itself; what it did not say is <see langword="null"/>.</summary>
/// <param name="Sixel">It draws Sixel: attribute 4 in its device attributes.</param>
/// <param name="CellWidth">A character cell's width in pixels.</param>
/// <param name="CellHeight">A character cell's height in pixels.</param>
/// <param name="Columns">The window's width in cells.</param>
/// <param name="Rows">The window's height in cells.</param>
internal sealed record TerminalReport(bool Sixel, int? CellWidth, int? CellHeight, int? Columns, int? Rows)
{
    /// <summary>A terminal that says nothing.</summary>
    public static TerminalReport Silent { get; } = new(false, null, null, null, null);

    // The cell's size (16 t), the window's size in pixels (14 t) and in cells (18 t), and last the primary device attributes,
    // which every terminal answers: its reply ends the wait.
    private const string Questions = "\x1b[16t\x1b[14t\x1b[18t\x1b[c";

    /// <summary>Asks the terminal and waits for its replies, at most <paramref name="timeout"/>.</summary>
    public static TerminalReport Query(ITerminal terminal, TimeSpan timeout)
    {
        // Typed ahead, not a reply. The first read also stops a Unix terminal showing what it types back.
        while (terminal.TryReadKey(out _))
        {
        }

        terminal.Send(Questions);
        StringBuilder replies = new();
        Stopwatch waited = Stopwatch.StartNew();
        while (waited.Elapsed < timeout && replies.Length < 1024)
        {
            if (!terminal.TryReadKey(out char key))
            {
                Thread.Sleep(2);
                continue;
            }

            replies.Append(key);
            if (key == 'c' && Parse(replies.ToString(), terminal.Size, out bool complete) is var report && complete)
            {
                return report;
            }
        }

        return Parse(replies.ToString(), terminal.Size, out _);
    }

    /// <summary>
    /// Reads the replies <c>CSI ... t</c> and <c>CSI ? ... c</c>. The escape before each is not looked for: .NET's key reader on
    /// Unix may take it as a modifier.
    /// </summary>
    internal static TerminalReport Parse(string replies, (int Columns, int Rows)? size, out bool complete)
    {
        complete = false;
        bool sixel = false;
        (int Height, int Width)? cell = null, window = null;
        (int Rows, int Columns)? cells = null;
        for (int at = replies.IndexOf('['); at >= 0; at = replies.IndexOf('[', at + 1))
        {
            int i = at + 1;
            bool attributes = i < replies.Length && replies[i] == '?';
            i += attributes ? 1 : 0;
            int start = i;
            while (i < replies.Length && (char.IsAsciiDigit(replies[i]) || replies[i] == ';'))
            {
                i++;
            }

            if (i >= replies.Length)
            {
                break;
            }

            int[] values = [.. replies[start..i].Split(';').Select(v => int.TryParse(v, out int n) ? n : 0)];
            if (attributes && replies[i] == 'c')
            {
                // The first number is the terminal's class; the attributes follow it.
                sixel = values.Skip(1).Contains(4);
                complete = true;
            }
            else if (!attributes && replies[i] == 't' && values is [var kind, var first, var second] && first > 0 && second > 0)
            {
                switch (kind)
                {
                    case 4:
                        window = (first, second);
                        break;
                    case 6:
                        cell = (first, second);
                        break;
                    case 8:
                        cells = (first, second);
                        break;
                }
            }
        }

        int? columns = cells?.Columns ?? size?.Columns, rows = cells?.Rows ?? size?.Rows;
        if (cell is null && window is { } pixels && columns is > 0 && rows is > 0)
        {
            cell = (pixels.Height / rows.Value, pixels.Width / columns.Value);
        }

        // A size no font has is a terminal's mistake.
        bool sane = cell is { Width: >= 2 and <= 200, Height: >= 2 and <= 400 };
        return new TerminalReport(sixel, sane ? cell!.Value.Width : null, sane ? cell!.Value.Height : null, columns, rows);
    }
}
