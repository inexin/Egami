using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Egami.Cli.Hosting;

/// <summary>Plays ready-made frames in place, until a key, Ctrl+C or the last loop.</summary>
internal static class TerminalAnimation
{
    /// <summary>
    /// Draws the frames over each other in <paramref name="rows"/> lines below the cursor and leaves the cursor under them,
    /// shown again. <paramref name="loops"/> of 0 plays until a key or a cancellation; where no key can be read, it plays once.
    /// </summary>
    public static void Play(ITerminal terminal, Stream output, int rows, IReadOnlyList<byte[]> frames, IReadOnlyList<TimeSpan> delays, int loops, CancellationToken cancellation)
    {
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        using IDisposable interrupt = terminal.OnInterrupt(stop.Cancel);
        if (loops <= 0 && !terminal.CanRead)
        {
            loops = 1;
        }

        // Scroll the lines into view first, so the saved cursor position stays at the picture's top.
        Write(output, string.Create(CultureInfo.InvariantCulture, $"\x1b[?25l{new string('\n', rows)}\x1b[{rows}A\r\u001b7"));
        try
        {
            for (int loop = 0; loops <= 0 || loop < loops; loop++)
            {
                for (int i = 0; i < frames.Count; i++)
                {
                    Write(output, "\u001b8");
                    output.Write(frames[i]);
                    output.Flush();
                    if (Wait(terminal, delays[i], stop.Token))
                    {
                        return;
                    }
                }
            }
        }
        finally
        {
            Write(output, string.Create(CultureInfo.InvariantCulture, $"\u001b8\x1b[{rows}B\r\x1b[0m\x1b[?25h"));
            output.Flush();
        }
    }

    /// <summary>Waits a frame's time; returns whether to stop.</summary>
    private static bool Wait(ITerminal terminal, TimeSpan delay, CancellationToken stop)
    {
        Stopwatch waited = Stopwatch.StartNew();
        while (true)
        {
            if (stop.IsCancellationRequested || terminal.TryReadKey(out _))
            {
                return true;
            }

            TimeSpan left = delay - waited.Elapsed;
            if (left <= TimeSpan.Zero)
            {
                return false;
            }

            stop.WaitHandle.WaitOne(left < TimeSpan.FromMilliseconds(20) ? left : TimeSpan.FromMilliseconds(20));
        }
    }

    private static void Write(Stream output, string text) => output.Write(Encoding.UTF8.GetBytes(text));
}
