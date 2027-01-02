using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;

namespace Egami.Cli.Hosting;

/// <summary>
/// Expands inputs the same way in every shell: <c>*</c> and <c>?</c> within a name, <c>[abc]</c> sets and <c>**</c> for any
/// depth of folders; a folder with <c>--recursive</c> means every input below it the tool reads. Results come sorted, so
/// <c>{index}</c> and the batch order never depend on the file system. <c>-</c> is standard input. A file or folder that
/// exists under the name given is taken as it is, brackets and all. Links to folders are followed, and <c>**</c> and
/// <c>--recursive</c> list each folder once, however many links lead to it.
/// </summary>
internal static class Globber
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Expands the inputs; throws <see cref="UsageException"/> for a pattern that matches nothing or a missing file.</summary>
    public static List<InputFile> Expand(CliHostSession session, IReadOnlyList<string> patterns, bool recursive)
    {
        List<InputFile> files = [];
        HashSet<string> seen = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string pattern in patterns)
        {
            if (pattern == "-")
            {
                files.Add(new InputFile(null, "-", string.Empty, files.Count));
                continue;
            }

            if (session.AcceptsUrls && InputFile.IsUrlText(pattern))
            {
                // Read as it is: no glob, no folder, and no path policy, which is about local files.
                files.Add(new InputFile(pattern, pattern, string.Empty, files.Count));
                continue;
            }

            List<(string Path, string Directory)> found = [];
            if (!HasWildcard(pattern) || Exists(session, pattern))
            {
                string full = session.ResolvePath(pattern);
                if (Directory.Exists(full))
                {
                    if (!recursive)
                    {
                        throw new UsageException($"'{pattern}' is a folder; add --recursive to take every {session.InputNoun} in it, or give a pattern such as '{pattern.TrimEnd('/', '\\')}/{session.PatternExample}'.");
                    }

                    new Walker(session, full, ["**", "*"], found, everyFile: true).Run();
                }
                else if (File.Exists(full))
                {
                    found.Add((full, string.Empty));
                }
                else
                {
                    throw new FileNotFoundException($"'{pattern}' does not exist.", full);
                }
            }
            else
            {
                (string root, string[] segments) = Split(session, pattern);

                // A pattern that ends in ** means every file below, as **/* does.
                if (segments is [.., "**"])
                {
                    segments = [.. segments, "*"];
                }

                if (Directory.Exists(root))
                {
                    new Walker(session, root, segments, found, everyFile: false).Run();
                }

                if (found.Count == 0)
                {
                    throw new UsageException($"No files match '{pattern}'.");
                }
            }

            found.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.Ordinal));
            foreach ((string path, string directory) in found)
            {
                if (seen.Add(path))
                {
                    // A link inside an allowed folder may point out of it (mcp).
                    session.Paths?.Check(path);
                    files.Add(new InputFile(path, Display(session, path), directory, files.Count));
                }
            }

            if (session.MaxInputs is { } max && files.Count > max)
            {
                throw TooMany(session, max);
            }
        }

        foreach (InputFile file in files)
        {
            if (file.Path is { } path && !file.IsUrl)
            {
                session.AddSource(path);
            }
        }

        return files;
    }

    /// <summary>Whether text holds a glob wildcard.</summary>
    public static bool HasWildcard(string text) => text.AsSpan().IndexOfAny("*?[") >= 0;

    // A name that is there is that name, not a pattern: a download called photo[1].jpg, a folder called Album [2020].
    private static bool Exists(CliHostSession session, string path)
    {
        string full = Path.GetFullPath(path, session.WorkingDirectory);
        return File.Exists(full) || Directory.Exists(full);
    }

    private static UsageException TooMany(CliHostSession session, int max) =>
        new($"The inputs come to more than {max} files, the most one call takes; narrow the pattern, or start {session.ToolName} mcp with a larger --max-inputs.");

    private static (string Root, string[] Segments) Split(CliHostSession session, string pattern)
    {
        string[] parts = pattern.Replace('\\', '/').Split('/');
        int first = 0;
        while (first < parts.Length - 1 && (!HasWildcard(parts[first]) || IsFolderAsWritten(session, parts, first)))
        {
            first++;
        }

        string fixedPart = string.Join('/', parts[..first]);
        if (fixedPart.Length == 0 && pattern.StartsWith('/'))
        {
            fixedPart = "/";
        }

        string root = session.ResolvePath(fixedPart.Length == 0 ? "." : fixedPart + (fixedPart.EndsWith(':') ? "/" : string.Empty));
        return (root, parts[first..].Where(p => p.Length > 0).ToArray());
    }

    // A part with brackets only, which is a folder's own name.
    private static bool IsFolderAsWritten(CliHostSession session, string[] parts, int index) =>
        parts[index].AsSpan().IndexOfAny("*?") < 0 && Directory.Exists(Path.GetFullPath(string.Join('/', parts[..(index + 1)]), session.WorkingDirectory));

    // One walk below a folder for one pattern.
    private sealed class Walker(CliHostSession session, string root, string[] segments, List<(string Path, string Directory)> found, bool everyFile)
    {
        // Only ** can come back to a folder it has been in. Its folders are then noted by where they really are, one set per
        // segment of the pattern, and links wait until the folders themselves are done, so a file keeps its own path.
        private readonly HashSet<string>?[]? _visited = segments.Contains("**") ? new HashSet<string>?[segments.Length] : null;

        private List<(string Path, int Index)> _links = [];

        public void Run()
        {
            Walk(root, _visited is null ? root : PathPolicy.RealPath(root) ?? root, 0);
            while (_links.Count > 0)
            {
                List<(string Path, int Index)> links = _links;
                _links = [];
                links.Sort(static (a, b) => string.CompareOrdinal(a.Path, b.Path));
                foreach ((string path, int index) in links)
                {
                    if (PathPolicy.RealPath(path) is { } real)
                    {
                        Walk(path, real, index);
                    }
                }
            }
        }

        private void Walk(string folder, string real, int index)
        {
            if (index == segments.Length || (_visited is not null && !(_visited[index] ??= new HashSet<string>(StringComparer.FromComparison(PathPolicy.Comparison))).Add(real)))
            {
                return;
            }

            string segment = segments[index];
            bool last = index == segments.Length - 1;
            if (segment == "**")
            {
                // ** matches no folder, one, or many.
                Walk(folder, real, index + 1);
                foreach ((string child, bool isLink) in Folders(folder))
                {
                    Enter(folder, real, child, isLink, index);
                }

                return;
            }

            Regex? match = everyFile ? null : ToRegex(segment);
            if (last)
            {
                foreach (string file in Files(folder))
                {
                    if (match is null ? session.IsInput(file) : match.IsMatch(Path.GetFileName(file)))
                    {
                        found.Add((file, Relative(root, folder)));
                        if (session.MaxInputs is { } max && found.Count > max)
                        {
                            throw TooMany(session, max);
                        }
                    }
                }
            }
            else
            {
                foreach ((string child, bool isLink) in Folders(folder))
                {
                    if (match!.IsMatch(Path.GetFileName(child)))
                    {
                        Enter(folder, real, child, isLink, index + 1);
                    }
                }
            }
        }

        private void Enter(string folder, string real, string child, bool isLink, int index)
        {
            if (_visited is null)
            {
                Walk(child, child, index);
            }
            else if (isLink)
            {
                _links.Add((child, index));
            }
            else
            {
                Walk(child, ReferenceEquals(folder, real) ? child : Path.Join(real, Path.GetFileName(child)), index);
            }
        }

        private string[] Files(string folder)
        {
            try
            {
                return Directory.GetFiles(folder);
            }
            catch (UnauthorizedAccessException) when (!everyFile || folder != root)
            {
                // A folder below that may not be read is skipped; one given by name says so.
                return [];
            }
        }

        private List<(string Path, bool IsLink)> Folders(string folder)
        {
            try
            {
                return [.. new FileSystemEnumerable<(string, bool)>(
                    folder,
                    static (ref FileSystemEntry entry) => (entry.ToFullPath(), (entry.Attributes & FileAttributes.ReparsePoint) != 0),
                    new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false })
                {
                    ShouldIncludePredicate = static (ref FileSystemEntry entry) => entry.IsDirectory,
                }];
            }
            catch (UnauthorizedAccessException) when (!everyFile || folder != root)
            {
                return [];
            }
        }
    }

    private static Regex ToRegex(string segment)
    {
        StringBuilder text = new("^");
        for (int i = 0; i < segment.Length; i++)
        {
            char c = segment[i];
            switch (c)
            {
                case '*': text.Append(".*"); break;
                case '?': text.Append('.'); break;
                case '[':
                    int end = segment.IndexOf(']', i + 1);
                    if (end < 0)
                    {
                        text.Append(@"\[");
                        break;
                    }

                    string set = segment[(i + 1)..end];
                    text.Append('[').Append(set.StartsWith('!') ? "^" + Regex.Escape(set[1..]) : Regex.Escape(set)).Append(']');
                    i = end;
                    break;
                default: text.Append(Regex.Escape(c.ToString())); break;
            }
        }

        RegexOptions options = RegexOptions.CultureInvariant | (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None);
        try
        {
            return new Regex(text.Append('$').ToString(), options);
        }
        catch (ArgumentException)
        {
            throw new UsageException($"'{segment}' is not a pattern egami can read: a [ ] set is empty, or its range runs backwards.");
        }
    }

    private static string Relative(string root, string folder)
    {
        string relative = Path.GetRelativePath(root, folder).Replace('\\', '/');
        return relative == "." ? string.Empty : relative;
    }

    private static string Display(CliHostSession session, string path)
    {
        string relative = Path.GetRelativePath(session.WorkingDirectory, path);
        return relative.StartsWith("..", PathComparison) ? path : relative.Replace('\\', '/');
    }
}
