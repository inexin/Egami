namespace Egami.Cli.Hosting;

/// <summary>
/// The folders a tool's <c>mcp</c> server may read and write: a path is allowed when it lies inside one of them after
/// every symbolic link and junction on the way has been followed, so a link inside an allowed folder cannot lead out of it.
/// </summary>
internal sealed class PathPolicy
{
    private const int MaxLinks = 40;

    internal static readonly StringComparison Comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string[] _roots;
    private readonly string _toolName;

    /// <summary>Allows the folders given, made absolute against <paramref name="workingDirectory"/>, for the tool <paramref name="toolName"/>.</summary>
    public PathPolicy(IEnumerable<string> folders, string workingDirectory, string toolName)
    {
        _toolName = toolName;
        List<string> roots = [];
        foreach (string folder in folders)
        {
            string full = Path.GetFullPath(folder, workingDirectory);
            string real = RealPath(full) ?? full;
            if (!roots.Any(r => string.Equals(r, real, Comparison)))
            {
                roots.Add(real);
            }
        }

        _roots = [.. roots];
    }

    /// <summary>Gets the allowed folders, with links followed.</summary>
    public IReadOnlyList<string> Folders => _roots;

    /// <summary>Whether a full path lies inside an allowed folder.</summary>
    public bool Allows(string fullPath)
    {
        if (RealPath(fullPath) is not { } real)
        {
            return false;
        }

        foreach (string root in _roots)
        {
            if (real.Equals(root, Comparison) || real.StartsWith(WithSeparator(root), Comparison))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Throws <see cref="UsageException"/> when a full path lies outside every allowed folder.</summary>
    public void Check(string fullPath)
    {
        if (!Allows(fullPath))
        {
            throw new UsageException($"'{fullPath}' is outside the folders {_toolName} may use here ({string.Join(", ", _roots)}). "
                + $"Open the folder in your assistant, or start {_toolName} mcp with --allow <folder>.");
        }
    }

    /// <summary>
    /// The path with every link along it followed, as the operating system opens it; the part that does not exist yet is kept
    /// as written. <see langword="null"/> when that cannot be told: links that loop or go more than 40 deep, a link that cannot
    /// be read, or one whose target steps up out of a folder that does not exist.
    /// </summary>
    internal static string? RealPath(string fullPath)
    {
        try
        {
            string full = Path.GetFullPath(fullPath);
            return OperatingSystem.IsWindows() ? FollowWindows(full) : FollowUnix(full);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Windows replaces a link with its target as text, "." and ".." included, and then reads the new path from the start.
    private static string? FollowWindows(string fullPath)
    {
        string current = fullPath;
        for (int links = 0; links < MaxLinks; links++)
        {
            string root = Path.GetPathRoot(current) ?? string.Empty;
            string[] parts = current[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            string walked = root;
            bool followed = false;
            for (int i = 0; i < parts.Length; i++)
            {
                string next = Path.Combine(walked, parts[i]);
                FileSystemInfo info = new FileInfo(next);
                FileAttributes attributes = info.Attributes;
                if ((int)attributes == -1)
                {
                    return Path.Combine([next, .. parts[(i + 1)..]]);
                }

                // Only a reparse point can be a link: the rest need no second look.
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    info = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(next) : info;
                    if (info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                    {
                        current = Path.Combine([Path.GetFullPath(target.FullName), .. parts[(i + 1)..]]);
                        followed = true;
                        break;
                    }
                }

                walked = next;
            }

            if (!followed)
            {
                return walked.Length > root.Length ? walked.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : walked;
            }
        }

        return null;
    }

    // Linux and macOS follow a link's target part by part, so ".." leaves the folder that the parts before it really led to,
    // which is not the folder their names suggest when one of them is itself a link.
    private static string? FollowUnix(string fullPath)
    {
        Stack<string> pending = new();
        Push(pending, fullPath);
        string walked = "/";
        int links = 0;
        while (pending.TryPop(out string? part))
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                walked = Path.GetDirectoryName(walked) ?? "/";
                continue;
            }

            string next = Path.Combine(walked, part);
            FileInfo info = new(next);
            FileAttributes attributes = info.Attributes;
            if ((int)attributes == -1)
            {
                return pending.Contains("..") ? null : Path.Combine([next, .. pending.Where(p => p != ".")]);
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0 && info.LinkTarget is { } target)
            {
                if (++links > MaxLinks)
                {
                    return null;
                }

                if (target.StartsWith('/'))
                {
                    walked = "/";
                }

                Push(pending, target);
                continue;
            }

            walked = next;
        }

        return walked;

        static void Push(Stack<string> pending, string path)
        {
            string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                pending.Push(parts[i]);
            }
        }
    }

    private static string WithSeparator(string folder)
    {
        return folder.EndsWith(Path.DirectorySeparatorChar) || folder.EndsWith(Path.AltDirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
    }
}
