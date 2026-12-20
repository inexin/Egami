namespace Egami.Cli.Hosting;

/// <summary>
/// The terminal a command draws in: its size, whether it takes escape sequences, what it types back and its keys. Pictures go
/// to <see cref="CliConsole.Out"/>; this is the rest of the conversation with the terminal. Tests fake it.
/// </summary>
internal interface ITerminal
{
    /// <summary>Gets the window's size in character cells, or <see langword="null"/> when the system does not say.</summary>
    (int Columns, int Rows)? Size { get; }

    /// <summary>Gets whether escape sequences written to the terminal are obeyed rather than printed.</summary>
    bool Ansi { get; }

    /// <summary>Gets whether keys, and the terminal's replies to queries, can be read.</summary>
    bool CanRead { get; }

    /// <summary>Sends a query to the terminal.</summary>
    void Send(string query);

    /// <summary>Takes the next typed or replied character, without waiting and without showing it.</summary>
    bool TryReadKey(out char key);

    /// <summary>Writes text in the console's own colors, for a console that does not take escape sequences.</summary>
    void Write(string text, ConsoleColor? foreground, ConsoleColor? background);

    /// <summary>Calls <paramref name="interrupted"/> instead of ending the process on Ctrl+C, until the result is disposed.</summary>
    IDisposable OnInterrupt(Action interrupted);
}

/// <summary>
/// The process's own terminal, through <see cref="Console"/> alone: no native calls. Windows Terminal and Unix terminals take
/// escape sequences as they are; a plain Windows console does not unless its mode says so, which .NET cannot set, so
/// <see cref="Ansi"/> asks by writing one and seeing whether the cursor moved.
/// </summary>
internal sealed class SystemTerminal : ITerminal
{
    private bool? _ansi;

    private SystemTerminal()
    {
    }

    /// <summary>Returns the terminal standard output goes to, or <see langword="null"/> when it goes to a file or a pipe.</summary>
    public static ITerminal? Create() => Console.IsOutputRedirected ? null : new SystemTerminal();

    public (int Columns, int Rows)? Size
    {
        get
        {
            try
            {
                return Console.WindowWidth > 0 && Console.WindowHeight > 0 ? (Console.WindowWidth, Console.WindowHeight) : null;
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    public bool Ansi => _ansi ??= TakesEscapes();

    public bool CanRead => !Console.IsInputRedirected;

    public void Send(string query)
    {
        Console.Out.Write(query);
        Console.Out.Flush();
    }

    public bool TryReadKey(out char key)
    {
        key = default;
        if (!CanRead || !Console.KeyAvailable)
        {
            return false;
        }

        key = Console.ReadKey(intercept: true).KeyChar;
        return true;
    }

    public void Write(string text, ConsoleColor? foreground, ConsoleColor? background)
    {
        Console.ResetColor();
        if (foreground is { } front)
        {
            Console.ForegroundColor = front;
        }

        if (background is { } back)
        {
            Console.BackgroundColor = back;
        }

        Console.Out.Write(text);
        Console.ResetColor();
    }

    public IDisposable OnInterrupt(Action interrupted)
    {
        ConsoleCancelEventHandler handler = (_, e) =>
        {
            e.Cancel = true;
            interrupted();
        };
        Console.CancelKeyPress += handler;
        return new Subscription(() => Console.CancelKeyPress -= handler);
    }

    private static bool TakesEscapes()
    {
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            // A reset of the text attributes: it shows nothing where it is obeyed, and moves the cursor where it is printed.
            Console.Out.Flush();
            (int left, int top) = Console.GetCursorPosition();
            Console.Out.Write("\x1b[m");
            Console.Out.Flush();
            (int after, int row) = Console.GetCursorPosition();
            if (after == left && row == top)
            {
                return true;
            }

            Console.SetCursorPosition(left, top);
            Console.Out.Write("   ");
            Console.Out.Flush();
            Console.SetCursorPosition(left, top);
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private sealed class Subscription(Action end) : IDisposable
    {
        public void Dispose() => end();
    }
}
