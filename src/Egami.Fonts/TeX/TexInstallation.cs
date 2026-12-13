using System.Globalization;
using System.Text;

namespace Egami.Fonts.TeX;

// Finds the texmf trees of installed TeX distributions (TeX Live and MiKTeX) and lists their files. Only reads folders,
// ls-R files and texmf.cnf files; no program is run.
internal static class TexInstallation
{
    private const long MaxConfigBytes = 1 << 20;
    private const long MaxListBytes = 256 << 20;
    private const int MaxFiles = 2_000_000;
    private const int MaxDepth = 24;

    // TeX Live's texmf.cnf variables for the trees, in the order it searches them.
    private static readonly string[] s_trees =
        ["TEXMFCONFIG", "TEXMFVAR", "TEXMFHOME", "TEXMFLOCAL", "TEXMFSYSCONFIG", "TEXMFSYSVAR", "TEXMFDIST"];

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Gets the texmf trees of the installed distributions, in search order, each once.</summary>
    public static List<string> FindTrees()
    {
        var trees = new List<string>();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        (string? texLive, string? miktex) = FromPath();
        texLive ??= StandardTexLive();
        miktex ??= StandardMiktex();

        if (miktex is not null)
        {
            Add(trees, Environment.GetEnvironmentVariable("TEXMFHOME"));
            foreach (Environment.SpecialFolder folder in new[]
            {
                Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.CommonApplicationData,
            })
            {
                string data = Environment.GetFolderPath(folder);
                if (data.Length > 0)
                {
                    Add(trees, Path.Combine(data, "MiKTeX"));
                }
            }

            Add(trees, miktex);
        }

        if (texLive is not null)
        {
            AddTexLive(trees, texLive, home);
        }
        else if (!OperatingSystem.IsWindows())
        {
            // A distribution's packaged TeX spreads its trees over the file system.
            foreach (string variable in s_trees)
            {
                Add(trees, Environment.GetEnvironmentVariable(variable));
            }

            Add(trees, Path.Combine(home, "texmf"));
            Add(trees, "/usr/local/share/texmf");
            Add(trees, "/var/lib/texmf");
            Add(trees, "/usr/share/texmf");
            Add(trees, "/usr/share/texlive/texmf-dist");
        }

        return trees;
    }

    private static void Add(List<string> trees, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (Directory.Exists(full) && !trees.Exists(t => t.Equals(full, PathComparison)))
            {
                trees.Add(full);
            }
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException)
        {
            // Not a usable path.
        }
    }

    // The folder of kpsewhich or tex on the PATH gives the distribution's root.
    private static (string? TexLive, string? Miktex) FromPath()
    {
        string? texLive = null, miktex = null;
        string extension = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string program = Path.Combine(folder.Trim('"'), "kpsewhich" + extension);
                if (!File.Exists(program))
                {
                    continue;
                }

                program = File.ResolveLinkTarget(program, returnFinalTarget: true)?.FullName ?? program;
                for (DirectoryInfo? at = new FileInfo(program).Directory; at is not null; at = at.Parent)
                {
                    if (Directory.Exists(Path.Combine(at.FullName, "miktex", "bin")))
                    {
                        miktex ??= at.FullName;
                        break;
                    }

                    if (Directory.Exists(Path.Combine(at.FullName, "texmf-dist")))
                    {
                        texLive ??= at.FullName;
                        break;
                    }
                }
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
            {
                // An unusable PATH entry.
            }
        }

        return (texLive, miktex);
    }

    private static string? StandardTexLive()
    {
        string[] bases = OperatingSystem.IsWindows() ? [Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "texlive")] : ["/usr/local/texlive"];
        foreach (string folder in bases)
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            // The latest year.
            string? best = null;
            foreach (string year in Directory.EnumerateDirectories(folder))
            {
                if (int.TryParse(Path.GetFileName(year), NumberStyles.None, CultureInfo.InvariantCulture, out _)
                    && Directory.Exists(Path.Combine(year, "texmf-dist"))
                    && string.CompareOrdinal(Path.GetFileName(year), Path.GetFileName(best)) > 0)
                {
                    best = year;
                }
            }

            if (best is not null)
            {
                return best;
            }
        }

        return null;
    }

    private static string? StandardMiktex()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MiKTeX"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MiKTeX"),
        ];
        return candidates.FirstOrDefault(c => Directory.Exists(Path.Combine(c, "fonts")));
    }

    private static void AddTexLive(List<string> trees, string root, string home)
    {
        string parent = Path.GetDirectoryName(root) ?? root;
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SELFAUTOPARENT"] = root,
            ["SELFAUTOGRANDPARENT"] = parent,
            ["SELFAUTODIR"] = Path.Combine(root, "bin"),
            ["HOME"] = home,
        };

        // The first definition of a variable counts, as kpathsea reads its configuration files.
        var defined = new Dictionary<string, string>(StringComparer.Ordinal);
        ReadConfiguration(Path.Combine(root, "texmf.cnf"), defined);
        ReadConfiguration(Path.Combine(root, "texmf-dist", "web2c", "texmf.cnf"), defined);

        string year = Path.GetFileName(root);
        var fallback = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TEXMFCONFIG"] = $"~/.texlive{year}/texmf-config",
            ["TEXMFVAR"] = $"~/.texlive{year}/texmf-var",
            ["TEXMFHOME"] = "~/texmf",
            ["TEXMFLOCAL"] = "$SELFAUTOGRANDPARENT/texmf-local",
            ["TEXMFSYSCONFIG"] = "$SELFAUTOPARENT/texmf-config",
            ["TEXMFSYSVAR"] = "$SELFAUTOPARENT/texmf-var",
            ["TEXMFDIST"] = "$SELFAUTOPARENT/texmf-dist",
        };
        foreach (string name in s_trees)
        {
            // The environment overrides the files.
            string value = Environment.GetEnvironmentVariable(name)
                ?? (defined.TryGetValue(name, out string? configured) ? configured : fallback[name]);
            Add(trees, Expand(value, variables, defined, home, 0));
        }
    }

    // Lines "NAME = value"; % and # start a comment; names with a program's suffix are that program's own.
    private static void ReadConfiguration(string path, Dictionary<string, string> into)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > MaxConfigBytes)
            {
                return;
            }

            foreach (string line in File.ReadLines(path, Encoding.Latin1))
            {
                string text = line.Trim();
                if (text.Length == 0 || text[0] is '%' or '#')
                {
                    continue;
                }

                int equals = text.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }

                string name = text[..equals].Trim();
                string value = text[(equals + 1)..].Trim();
                int comment = value.IndexOf(" %", StringComparison.Ordinal);
                if (comment >= 0)
                {
                    value = value[..comment].TrimEnd();
                }

                if (!name.Contains('.'))
                {
                    into.TryAdd(name, value);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The defaults are used.
        }
    }

    // $NAME, ${NAME} and a leading ~. A value that lists several trees is not expanded.
    private static string? Expand(
        string value, Dictionary<string, string> builtIn, Dictionary<string, string> defined, string home, int depth)
    {
        if (depth > 8 || value.Contains('{') && !value.Contains("${", StringComparison.Ordinal) || value.Length > 4096)
        {
            return null;
        }

        value = value.TrimStart('!');
        var result = new StringBuilder();
        int i = 0;
        if (value.StartsWith('~'))
        {
            result.Append(home);
            i = 1;
        }

        while (i < value.Length && result.Length <= 4096)
        {
            if (value[i] != '$')
            {
                result.Append(value[i++]);
                continue;
            }

            i++;
            bool braced = i < value.Length && value[i] == '{';
            i += braced ? 1 : 0;
            int start = i;
            while (i < value.Length && (char.IsAsciiLetterOrDigit(value[i]) || value[i] == '_'))
            {
                i++;
            }

            string name = value[start..i];
            i += braced && i < value.Length && value[i] == '}' ? 1 : 0;
            string? expanded = builtIn.TryGetValue(name, out string? known) ? known
                : defined.TryGetValue(name, out string? other) ? Expand(other, builtIn, defined, home, depth + 1)
                : Environment.GetEnvironmentVariable(name);
            if (expanded is null)
            {
                return null;
            }

            result.Append(expanded);
        }

        return result.ToString();
    }

    /// <summary>
    /// Gets the files under a tree's <c>fonts</c> folder, from its ls-R list when it has one, else by walking the folders;
    /// for a folder the caller named (<paramref name="whole"/>), all its files.
    /// </summary>
    public static IEnumerable<string> ListFiles(string tree, bool whole)
    {
        if (!whole)
        {
            List<string>? listed = ReadList(tree);
            if (listed is not null)
            {
                return listed;
            }
        }

        string folder = whole ? tree : Path.Combine(tree, "fonts");
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = MaxDepth };
        return Directory.EnumerateFiles(folder, "*", options).Take(MaxFiles).Order(StringComparer.Ordinal);
    }

    // ls-R: "./folder:" lines, each followed by the names in the folder.
    private static List<string>? ReadList(string tree)
    {
        try
        {
            var list = new FileInfo(Path.Combine(tree, "ls-R"));
            if (!list.Exists || list.Length > MaxListBytes)
            {
                return null;
            }

            var files = new List<string>();
            string? folder = null;
            foreach (string line in File.ReadLines(list.FullName, Encoding.UTF8))
            {
                if (line.Length == 0 || line[0] == '%')
                {
                    continue;
                }

                if (line.EndsWith(':'))
                {
                    string relative = line[..^1];
                    relative = relative.StartsWith("./", StringComparison.Ordinal) ? relative[2..] : relative;

                    // Only the font folders, and none that leads out of the tree.
                    folder = (relative == "fonts" || relative.StartsWith("fonts/", StringComparison.Ordinal))
                        && !relative.Contains("..", StringComparison.Ordinal)
                        ? Path.Combine(tree, relative.Replace('/', Path.DirectorySeparatorChar))
                        : null;
                }
                else if (folder is not null && line.Contains('.') && line is not ("." or "..")
                    && line.AsSpan().IndexOfAny('/', '\\') < 0 && files.Count < MaxFiles)
                {
                    files.Add(folder + Path.DirectorySeparatorChar + line);
                }
            }

            return files.Count > 0 ? files : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
