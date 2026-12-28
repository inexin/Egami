using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Egami.Cli.Hosting;

/// <summary>Runs <c>&lt;tool&gt; &lt;name&gt;</c> as the program <c>&lt;tool&gt;-&lt;name&gt;</c> from the PATH, as git and dotnet do.</summary>
internal static class External
{
    // The characters that split or join words for cmd, and the quote.
    private static readonly SearchValues<char> CmdSpecial = SearchValues.Create(" \t\v\f&|<>^,;=\"");

    /// <summary>Finds <c>&lt;tool&gt;-&lt;name&gt;</c> on the PATH, or returns <see langword="null"/>.</summary>
    public static string? Find(string tool, string name, Func<string, string?> environment)
    {
        if (name.Length == 0 || name.IndexOfAny(['/', '\\', ':', '.']) >= 0 || Globber.HasWildcard(name))
        {
            return null;
        }

        string[] extensions = OperatingSystem.IsWindows()
            ? (environment("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries)
            : [string.Empty];
        foreach (string folder in (environment("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string extension in extensions)
            {
                string candidate = Path.Combine(folder.Trim('"'), $"{tool}-{name}{extension.ToLowerInvariant()}");
                if (File.Exists(candidate) && MayRun(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>Runs the program with the rest of the arguments and the same standard streams, and returns its exit code.</summary>
    public static int Run(string program, string[] args, CliConsole console)
    {
        bool script = OperatingSystem.IsWindows() && Path.GetExtension(program).ToLowerInvariant() is ".cmd" or ".bat";
        ProcessStartInfo start = new(script ? Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe" : program)
        {
            UseShellExecute = false,
            RedirectStandardOutput = !ReferenceEquals(console, CliConsole.System),
            RedirectStandardError = !ReferenceEquals(console, CliConsole.System),
        };
        if (script)
        {
            start.Arguments = ScriptArguments(program, args);
        }
        else
        {
            foreach (string arg in args)
            {
                start.ArgumentList.Add(arg);
            }
        }

        using Process process = Start(start, program);
        if (start.RedirectStandardOutput)
        {
            Task<string> error = process.StandardError.ReadToEndAsync();
            console.Text.Write(process.StandardOutput.ReadToEnd());
            console.Error.Write(error.GetAwaiter().GetResult());
        }

        process.WaitForExit();
        return process.ExitCode;
    }

    private static Process Start(ProcessStartInfo start, string program)
    {
        try
        {
            return Process.Start(start) ?? throw new IOException($"Could not start {program}.");
        }
        catch (Win32Exception error)
        {
            throw new IOException($"Could not start {program}: {error.Message}");
        }
    }

    // A file on the PATH without an execute bit is no program, as a shell sees it.
    private static bool MayRun(string path) => OperatingSystem.IsWindows()
        || (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;

    /// <summary>
    /// The arguments of <c>cmd.exe</c> that run a .cmd or .bat program with <paramref name="args"/> as they are. cmd reads the
    /// whole line itself, so each word that holds a character it acts on is quoted, with <c>/s</c> taking the outer quotes
    /// off again, and a <c>%</c> that would name a variable is kept from doing so.
    /// </summary>
    internal static string ScriptArguments(string program, string[] args)
    {
        bool expands = false;
        while (true)
        {
            StringBuilder line = new();
            Append(line, program, quote: true, expands);
            foreach (string arg in args)
            {
                line.Append(' ');
                bool quote = arg.Length == 0 || arg.AsSpan().ContainsAny(CmdSpecial);
                Append(line, arg, quote, expands);
            }

            if (expands || !NamesVariable(line.ToString()))
            {
                return $"/d /v:off /s /c \"{line}\"";
            }

            expands = true;
        }
    }

    // Quotes a word as the C runtime reads it back ("" is one quote, and backslashes before a quote are doubled), which also
    // leaves cmd inside quotes wherever the word has a character it would act on.
    private static void Append(StringBuilder line, string word, bool quote, bool escapePercent)
    {
        if (word.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
        {
            throw new UsageException("An argument with a line break cannot be passed to a .cmd or .bat program.");
        }

        quote |= escapePercent && word.Contains('%', StringComparison.Ordinal);
        if (!quote)
        {
            line.Append(word);
            return;
        }

        line.Append('"');
        int backslashes = 0;
        foreach (char c in word)
        {
            if (c == '\\')
            {
                backslashes++;
                line.Append(c);
                continue;
            }

            if (c == '"')
            {
                line.Append('\\', backslashes).Append("\"\"");
            }
            else if (c == '%' && escapePercent)
            {
                // A ^ escapes only outside quotes.
                line.Append('\\', backslashes).Append("\"^%\"");
            }
            else
            {
                line.Append(c);
            }

            backslashes = 0;
        }

        line.Append('\\', backslashes).Append('"');
    }

    // Whether cmd would take something between two % signs for a variable, one it makes up itself included.
    private static bool NamesVariable(string line)
    {
        for (int start = line.IndexOf('%', StringComparison.Ordinal); start >= 0;)
        {
            int end = line.IndexOf('%', start + 1);
            if (end < 0)
            {
                break;
            }

            string name = line[(start + 1)..end];
            int colon = name.IndexOf(':', StringComparison.Ordinal);
            name = colon < 0 ? name : name[..colon];
            if (name.Length > 0 && (Environment.GetEnvironmentVariable(name) is not null
                || name.ToUpperInvariant() is "CD" or "DATE" or "TIME" or "RANDOM" or "ERRORLEVEL" or "CMDEXTVERSION" or "CMDCMDLINE" or "HIGHESTNUMANODENUMBER"))
            {
                return true;
            }

            start = end;
        }

        return false;
    }
}
