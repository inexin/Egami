namespace Egami.Svg;

/// <summary>Ready resolvers for <see cref="SvgLoadOptions.Resolver"/>.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Svg.cs" region="resolver"/>
/// </example>
public static class SvgResolvers
{
    /// <summary>
    /// A resolver that opens files at or below one folder and nothing else: no other folders, no network, no file whose link
    /// points outside the folder.
    /// </summary>
    /// <param name="folder">The folder, usually the SVG file's own.</param>
    /// <returns>The resolver.</returns>
    public static Func<Uri, Stream?> SameDirectory(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        string root = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder)) + System.IO.Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string fullRoot = System.IO.Path.GetFullPath(folder);
        return uri =>
        {
            if (!uri.IsAbsoluteUri || !uri.IsFile || uri.LocalPath.Contains('\0'))
            {
                return null;
            }

            string path = System.IO.Path.GetFullPath(uri.LocalPath);
            if (!path.StartsWith(root, comparison) || !File.Exists(path))
            {
                return null;
            }

            // Where the file and the folder really are, the links of every part of their paths followed.
            string realRoot = System.IO.Path.TrimEndingDirectorySeparator(RealPath(fullRoot, 0) ?? fullRoot) + System.IO.Path.DirectorySeparatorChar;
            return RealPath(path, 0) is string real && real.StartsWith(realRoot, comparison) ? File.OpenRead(real) : null;
        };
    }

    /// <summary>A full path with no link in it, or <see langword="null"/> when its links go in a circle.</summary>
    private static string? RealPath(string path, int depth)
    {
        if (depth > 32 || System.IO.Path.GetPathRoot(path) is not { Length: > 0 } start)
        {
            return null;
        }

        string real = start;
        foreach (string part in path[start.Length..].Split([System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            string next = System.IO.Path.Combine(real, part);
            FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            if (info.LinkTarget is null)
            {
                real = next;
                continue;
            }

            // The target's own path may go through links too.
            if (info.ResolveLinkTarget(returnFinalTarget: true) is not FileSystemInfo target
                || RealPath(System.IO.Path.GetFullPath(target.FullName), depth + 1) is not string resolved)
            {
                return null;
            }

            real = resolved;
        }

        return real;
    }
}
