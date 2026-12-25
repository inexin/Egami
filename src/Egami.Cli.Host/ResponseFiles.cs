using System.CommandLine.Parsing;

namespace Egami.Cli.Hosting;

/// <summary>
/// Which <c>@name</c> arguments are response files, whose lines become arguments. A tool call of an MCP server has none. On a
/// command line an argument stays as written when it names a file or folder, has a wildcard, or is the value of an option that
/// names an output.
/// </summary>
internal static class ResponseFiles
{
    private static readonly HashSet<string> OutputOptions = new(StringComparer.Ordinal) { "-o", "--output", "--preview-png", "--diff", "-d", "--save-key", "--save-workflow", "--delays" };

    /// <summary>The parser configuration to parse <paramref name="args"/> with.</summary>
    public static System.CommandLine.ParserConfiguration Configure(CliHostSession session, string[] args)
    {
        System.CommandLine.ParserConfiguration configuration = new() { EnablePosixBundling = false };
        TryReplaceToken? read = configuration.ResponseFileTokenReplacer;
        if (session.Paths is not null || read is null)
        {
            configuration.ResponseFileTokenReplacer = null;
            return configuration;
        }

        HashSet<string> outputs = new(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i++)
        {
            if (OutputOptions.Contains(args[i - 1]) && args[i].StartsWith('@'))
            {
                outputs.Add(args[i][1..]);
            }
        }

        configuration.ResponseFileTokenReplacer = (string name, out IReadOnlyList<string>? tokens, out string? error) =>
        {
            if (outputs.Contains(name) || name.AsSpan().ContainsAny('*', '?') || Path.Exists(Path.GetFullPath("@" + name, session.WorkingDirectory)))
            {
                tokens = null;
                error = null;
                return false;
            }

            return read(Path.GetFullPath(name, session.WorkingDirectory), out tokens, out error);
        };
        return configuration;
    }
}
