using System.Text;

namespace Egami.Cli.Tests;

/// <summary>A terminal with scripted replies and keys, which keeps what it was sent and what was written to it.</summary>
internal sealed class FakeTerminal : ITerminal
{
    private readonly Queue<char> _input = new();
    private int _reads;

    public (int Columns, int Rows)? Size { get; set; } = (80, 24);

    public bool Ansi { get; set; } = true;

    public bool CanRead { get; set; } = true;

    /// <summary>Gets or sets what the terminal types back when queried; <see langword="null"/> for a terminal that says nothing.</summary>
    public string? Reply { get; set; }

    /// <summary>Gets or sets the number of looks at the keyboard during playback after which a key is pressed; 0 for never.</summary>
    public int KeyAfter { get; set; }

    /// <summary>Gets or sets the number of looks at the keyboard during playback after which Ctrl+C is pressed; 0 for never.</summary>
    public int InterruptAfter { get; set; }

    public StringBuilder Sent { get; } = new();

    /// <summary>Gets the runs written in the console's own colors.</summary>
    public List<(string Text, ConsoleColor? Foreground, ConsoleColor? Background)> Runs { get; } = [];

    private Action? Interrupted { get; set; }

    /// <summary>A reply from a terminal that draws Sixel, with cells of 10 × 20 pixels in a window of 80 × 24.</summary>
    public static string SixelReply(int cellWidth = 10, int cellHeight = 20) => $"\x1b[6;{cellHeight};{cellWidth}t\x1b[8;24;80t\x1b[?62;4;6c";

    public void Send(string query)
    {
        Sent.Append(query);
        foreach (char c in Reply ?? string.Empty)
        {
            _input.Enqueue(c);
        }
    }

    public bool TryReadKey(out char key)
    {
        if (_input.TryDequeue(out key))
        {
            return true;
        }

        // Keys are counted from the start of playback: how often the query before it looks depends on the system's timer.
        if (!CanRead || Interrupted is null)
        {
            return false;
        }

        _reads++;
        if (InterruptAfter > 0 && _reads == InterruptAfter)
        {
            Interrupted.Invoke();
        }

        key = 'q';
        return KeyAfter > 0 && _reads >= KeyAfter;
    }

    public void Write(string text, ConsoleColor? foreground, ConsoleColor? background) => Runs.Add((text, foreground, background));

    public IDisposable OnInterrupt(Action interrupted)
    {
        Interrupted = interrupted;
        return new MemoryStream();
    }
}
