using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Egami.Fonts.TeX;

/// <summary>The kinds of file a TeX installation keeps for its fonts.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-library"/>
/// </example>
public enum TexFileKind
{
    /// <summary>TeX font metrics (<c>.tfm</c>).</summary>
    Metrics,

    /// <summary>A virtual font (<c>.vf</c>).</summary>
    VirtualFont,

    /// <summary>A packed bitmap font (<c>cmr10.600pk</c>).</summary>
    PackedFont,

    /// <summary>A generic bitmap font (<c>cmr10.600gf</c>).</summary>
    GenericFont,

    /// <summary>A Type 1 font (<c>.pfb</c>, <c>.pfa</c>).</summary>
    Type1,

    /// <summary>A TrueType font (<c>.ttf</c>, <c>.ttc</c>).</summary>
    TrueType,

    /// <summary>An OpenType font (<c>.otf</c>).</summary>
    OpenType,

    /// <summary>An encoding vector (<c>.enc</c>).</summary>
    Encoding,

    /// <summary>A font map (<c>.map</c>).</summary>
    Map,
}

/// <summary>How a <see cref="TexFontLibrary"/> finds its files.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-library"/>
/// </example>
public sealed record TexFontLibraryOptions
{
    /// <summary>Gets the default options: the installed distributions, 600 dots per inch.</summary>
    public static TexFontLibraryOptions Default { get; } = new();

    /// <summary>
    /// Gets folders to search before the installed trees. All their files count, by name, whatever folders they are in.
    /// </summary>
    public IReadOnlyList<string> Folders { get; init; } = [];

    /// <summary>Gets whether installed TeX Live and MiKTeX trees are searched.</summary>
    public bool SearchInstalledTrees { get; init; } = true;

    /// <summary>
    /// Gets a callback asked first for each file, by its name and kind: it returns the file's path, or
    /// <see langword="null"/> to let the folders be searched.
    /// </summary>
    public Func<string, TexFileKind, string?>? Resolver { get; init; }

    /// <summary>Gets the names of the map files to read, the first that has a name counting.</summary>
    public IReadOnlyList<string> MapFiles { get; init; } = ["pdftex.map", "psfonts.map", "kanjix.map"];

    /// <summary>Gets the resolution of bitmap fonts, in dots per inch of the output, when a request gives none.</summary>
    public int Resolution { get; init; } = 600;

    /// <summary>Gets how the font files are loaded.</summary>
    public FontLoadOptions LoadOptions { get; init; } = FontLoadOptions.Default;
}

/// <summary>
/// The fonts of a TeX installation: finds files in the texmf trees of TeX Live and MiKTeX and resolves a TFM name to its
/// metrics with an outline, virtual or bitmap font. Nothing is bundled and no program is run. Safe to share across threads.
/// </summary>
/// <remarks>
/// <para>
/// The trees and their file lists are read once, at the first request, from ls-R files where there are any; files installed
/// later are found by a new library. What has been loaded is kept until the library is collected.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-library"/>
/// </example>
public sealed class TexFontLibrary
{
    private const int MaxName = 255;

    private readonly TexFontLibraryOptions _options;
    private readonly Lazy<ReadOnlyCollection<string>> _trees;
    private readonly Lazy<Dictionary<string, List<(string Path, bool Named)>>> _files;
    private readonly Lazy<TexFontMap> _map;
    private readonly ConcurrentDictionary<(string Name, long Size, int Dpi), Lazy<TexFont?>> _fonts = new();
    private readonly ConcurrentDictionary<string, Lazy<object>> _loaded = new(StringComparer.Ordinal);

    /// <summary>Makes a library; nothing is read until the first request.</summary>
    /// <param name="options">How to find files, or <see langword="null"/> for <see cref="TexFontLibraryOptions.Default"/>.</param>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-library"/>
    /// </example>
    public TexFontLibrary(TexFontLibraryOptions? options = null)
    {
        _options = options ?? TexFontLibraryOptions.Default;
        ArgumentNullException.ThrowIfNull(_options.Folders, nameof(options));
        ArgumentNullException.ThrowIfNull(_options.MapFiles, nameof(options));
        ArgumentNullException.ThrowIfNull(_options.LoadOptions, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.Resolution, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(_options.Resolution, 100_000, nameof(options));
        _trees = new(FindTrees);
        _files = new(Index);
        _map = new(LoadMaps);
    }

    /// <summary>Gets the folders searched, in order.</summary>
    public IReadOnlyList<string> Trees => _trees.Value;

    /// <summary>Gets the joined map files (see <see cref="TexFontLibraryOptions.MapFiles"/>).</summary>
    public TexFontMap Map => _map.Value;

    /// <summary>Finds a file.</summary>
    /// <param name="name">The file's name, such as "cmr10.tfm", "8r.enc" or "cmr10.600pk"; without an extension, the
    /// kind's usual one is added.</param>
    /// <param name="kind">What kind of file it is.</param>
    /// <returns>The path, or <see langword="null"/>. A name with a folder in it is not found.</returns>
    public string? FindFile(string name, TexFileKind kind)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length is 0 or > MaxName || name.AsSpan().IndexOfAny('/', '\\', '\0') >= 0 || name is "." or "..")
        {
            return null;
        }

        if (!Path.HasExtension(name))
        {
            name += kind switch
            {
                TexFileKind.Metrics => ".tfm",
                TexFileKind.VirtualFont => ".vf",
                TexFileKind.Type1 => ".pfb",
                TexFileKind.TrueType => ".ttf",
                TexFileKind.OpenType => ".otf",
                TexFileKind.Encoding => ".enc",
                TexFileKind.Map => ".map",
                _ => string.Empty,
            };
        }

        if (_options.Resolver?.Invoke(name, kind) is string resolved)
        {
            return resolved;
        }

        if (!_files.Value.TryGetValue(name, out List<(string Path, bool Named)>? candidates))
        {
            return null;
        }

        // The first tree that has the file in the kind's folder; a folder the caller named counts whatever its layout.
        string folder = FolderOf(kind);
        string? best = null;
        int bestRank = int.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            (string path, bool named) = candidates[i];
            int rank = !named ? Rank(path, kind, folder) : kind == TexFileKind.Map ? MapRank(path) : 0;
            if (rank < 0 || !File.Exists(path))
            {
                continue;
            }

            if (kind != TexFileKind.Map)
            {
                return path;
            }

            // pdftex.map is in the folders of several programs: pdfTeX's counts, then dvips'.
            if (rank < bestRank)
            {
                (best, bestRank) = (path, rank);
            }
        }

        return best;
    }

    /// <summary>Gets a font by its TFM name.</summary>
    /// <param name="name">The name TeX uses, without ".tfm", such as "cmr10".</param>
    /// <param name="size">The size the font is used at, in TeX points, or <see langword="null"/> for its design size; bitmap
    /// fonts are taken at the resolution for this size.</param>
    /// <param name="resolution">The output's dots per inch, or <see langword="null"/> for
    /// <see cref="TexFontLibraryOptions.Resolution"/>.</param>
    /// <param name="font">The font, or <see langword="null"/>.</param>
    /// <returns>Whether there are metrics for the name.</returns>
    /// <exception cref="CorruptDataException">A file of the font is damaged beyond repair.</exception>
    /// <exception cref="UnsupportedFormatException">A font file has a format Egami does not read.</exception>
    /// <exception cref="LimitExceededException">A file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-library"/>
    /// </example>
    public bool TryGetFont(string name, [NotNullWhen(true)] out TexFont? font, double? size = null, int? resolution = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (size is double s && !(s > 0 && s < 1 << 20))
        {
            throw new ArgumentOutOfRangeException(nameof(size), "A size is over 0 and below 1,048,576 points.");
        }

        int dpi = resolution ?? _options.Resolution;
        ArgumentOutOfRangeException.ThrowIfLessThan(dpi, 1, nameof(resolution));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dpi, 100_000, nameof(resolution));

        // Sizes are kept to 1/65536 point, as TeX keeps them.
        long key = size is double given ? (long)Math.Round(given * 65536) : 0;
        font = _fonts.GetOrAdd((name, key, dpi), k => new Lazy<TexFont?>(() => Resolve(k.Name, k.Size / 65536.0, k.Dpi))).Value;
        return font is not null;
    }

    /// <summary>
    /// Gets the resolution of the bitmap font for a font used at another size than its design size: the output's resolution
    /// scaled, or a TeX magnification step (1.2 to the power of a half-integer) within one dot of that.
    /// </summary>
    internal static int BitmapResolution(int resolution, double size, double designSize)
    {
        double wanted = resolution * size / designSize;
        for (int half = -2; half <= 10; half++)
        {
            double step = resolution * Math.Pow(1.2, half / 2.0);
            if (Math.Abs(wanted - step) <= 1)
            {
                wanted = step;
                break;
            }
        }

        return (int)Math.Clamp(Math.Round(wanted), 1, 1_000_000);
    }

    private static string FolderOf(TexFileKind kind) => kind switch
    {
        TexFileKind.Metrics => "tfm",
        TexFileKind.VirtualFont => "vf",
        TexFileKind.PackedFont => "pk",
        TexFileKind.GenericFont => "gf",
        TexFileKind.Type1 => "type1",
        TexFileKind.TrueType => "truetype",
        TexFileKind.OpenType => "opentype",
        TexFileKind.Encoding => "enc",
        _ => "map",
    };

    // -1 when the file is not in the kind's folder, fonts/<folder>/; for maps, lower is preferred.
    private static int Rank(string path, TexFileKind kind, string folder) =>
        !path.Replace('\\', '/').Contains($"/fonts/{folder}/", StringComparison.OrdinalIgnoreCase) ? -1
        : kind == TexFileKind.Map ? MapRank(path)
        : 0;

    private static int MapRank(string path)
    {
        string normal = path.Replace('\\', '/');
        return normal.Contains("/map/pdftex/", StringComparison.OrdinalIgnoreCase) ? 0
            : normal.Contains("/map/dvips/", StringComparison.OrdinalIgnoreCase) ? 1
            : 2;
    }

    private ReadOnlyCollection<string> FindTrees()
    {
        var trees = new List<string>(_options.Folders.Count + 8);
        foreach (string folder in _options.Folders)
        {
            ArgumentNullException.ThrowIfNull(folder, nameof(TexFontLibraryOptions.Folders));
            trees.Add(Path.GetFullPath(folder));
        }

        if (_options.SearchInstalledTrees)
        {
            trees.AddRange(TexInstallation.FindTrees());
        }

        return trees.AsReadOnly();
    }

    // File name to paths, in the order of the trees and, within one, of its list.
    private Dictionary<string, List<(string Path, bool Named)>> Index()
    {
        var files = new Dictionary<string, List<(string, bool)>>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        ReadOnlyCollection<string> trees = _trees.Value;
        for (int t = 0; t < trees.Count; t++)
        {
            bool named = t < _options.Folders.Count;
            foreach (string path in TexInstallation.ListFiles(trees[t], named))
            {
                string name = Path.GetFileName(path);

                // MiKTeX keeps the resolution in the folder: .../dpi600/cmr10.pk.
                if (name.EndsWith(".pk", StringComparison.OrdinalIgnoreCase))
                {
                    string parent = Path.GetFileName(Path.GetDirectoryName(path)) ?? string.Empty;
                    if (parent.StartsWith("dpi", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(parent.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out int dpi))
                    {
                        name = string.Create(CultureInfo.InvariantCulture, $"{name[..^3]}.{dpi}pk");
                    }
                }

                if (!files.TryGetValue(name, out List<(string, bool)>? list))
                {
                    files.Add(name, list = new List<(string, bool)>(1));
                }

                list.Add((path, named));
            }
        }

        return files;
    }

    private TexFontMap LoadMaps()
    {
        var maps = new List<TexFontMap>();
        foreach (string name in _options.MapFiles)
        {
            if (FindFile(name, TexFileKind.Map) is string path)
            {
                using FileStream stream = File.OpenRead(path);
                maps.Add(TexFontMap.Load(stream, _options.LoadOptions));
            }
        }

        return TexFontMap.Combine(maps);
    }

    // One load of each file, shared by the sizes that use it.
    private T Cached<T>(string key, Func<T> load)
        where T : class => (T)_loaded.GetOrAdd(key, _ => new Lazy<object>(load)).Value;

    private T LoadFile<T>(string path, Func<Stream, FontLoadOptions, T> load)
        where T : class => Cached($"{typeof(T).Name}:{path}", () =>
        {
            using FileStream stream = File.OpenRead(path);
            return load(stream, _options.LoadOptions);
        });

    private TexFont? Resolve(string name, double size, int resolution)
    {
        if (FindFile(name + ".tfm", TexFileKind.Metrics) is not string tfm)
        {
            return null;
        }

        TexFontMetrics metrics = LoadFile(tfm, TexFontMetrics.Load);
        double designSize = metrics.DesignSize.Value;
        double used = size > 0 ? size : designSize;
        var font = new TexFont(this, name, metrics, used, resolution);
        Map.TryGetEntry(name, out TexFontMapEntry? entry);
        font.MapEntry = entry;

        if (FindFile(name + ".vf", TexFileKind.VirtualFont) is string vf)
        {
            font.VirtualFont = Cached($"vf:{vf}", () => TeX.VirtualFont.Load(File.ReadAllBytes(vf), metrics, _options.LoadOptions));
            font.Path = vf;
            font.Kind = TexFontKind.Virtual;
        }
        else if (entry?.FontFile is string file && FindFontFile(file) is string outline && LoadEncoding(entry, out TexEncoding? encoding))
        {
            font.Typeface = Cached($"face:{outline}", () => Typeface.FromFile(outline, 0, _options.LoadOptions));
            font.Encoding = encoding;
            font.Path = outline;
            font.Kind = TexFontKind.Outline;
        }
        else if (designSize > 0 && FindBitmap(name, BitmapResolution(resolution, used, designSize)) is (string bitmap, int dpi))
        {
            font.BitmapFont = LoadFile(bitmap, TexBitmapFont.Load);
            font.BitmapResolution = dpi;
            font.Path = bitmap;
            font.Kind = TexFontKind.Bitmap;
        }

        return font;
    }

    private string? FindFontFile(string file)
    {
        TexFileKind kind = System.IO.Path.GetExtension(file).ToUpperInvariant() switch
        {
            ".TTF" or ".TTC" => TexFileKind.TrueType,
            ".OTF" => TexFileKind.OpenType,
            _ => TexFileKind.Type1,
        };

        // Some .ttf and .otf files are kept in each other's folder; dvipdfm lines often leave the extension out.
        return FindFile(file, kind)
            ?? (kind == TexFileKind.TrueType ? FindFile(file, TexFileKind.OpenType) : null)
            ?? (kind == TexFileKind.OpenType ? FindFile(file, TexFileKind.TrueType) : null)
            ?? (System.IO.Path.HasExtension(file) ? null : FindFile(file + ".otf", TexFileKind.OpenType) ?? FindFile(file + ".ttf", TexFileKind.TrueType));
    }

    // False when the line asks for an encoding file that is not there: the outline would show the wrong characters.
    private bool LoadEncoding(TexFontMapEntry entry, out TexEncoding? encoding)
    {
        encoding = null;
        if (entry.EncodingFile is not string file)
        {
            return true;
        }

        if (FindFile(file, TexFileKind.Encoding) is not string path)
        {
            return false;
        }

        encoding = LoadFile(path, TexEncoding.Load);
        return true;
    }

    internal FontLoadOptions LoadOptions => _options.LoadOptions;

    // An installed encoding file by name, or null.
    internal TexEncoding? FindEncoding(string file) => FindFile(file, TexFileKind.Encoding) is string path ? LoadFile(path, TexEncoding.Load) : null;

    // The glyph names of a TFM file's coding scheme, from the installed encoding file for it, for characters nothing else names.
    internal TexEncoding? CodingSchemeEncoding(string? scheme) => scheme?.ToUpperInvariant() switch
    {
        "TEX TEXT" => FindEncoding("7t.enc"),
        "TEX MATH ITALIC" => FindEncoding("texmital.enc"),
        "TEX MATH SYMBOLS" => FindEncoding("texmsym.enc"),
        "TEX MATH EXTENSION" => FindEncoding("texmext.enc"),
        "EXTENDED TEX FONT ENCODING - LATIN" => FindEncoding("ec.enc"),
        _ => null,
    };

    // The resolution itself, else the nearest within 0.2% and one dot, as kpathsea accepts.
    private (string Path, int Dpi)? FindBitmap(string name, int dpi)
    {
        int tolerance = (dpi / 500) + 1;
        foreach ((TexFileKind kind, string extension) in new[] { (TexFileKind.PackedFont, "pk"), (TexFileKind.GenericFont, "gf") })
        {
            for (int away = 0; away <= tolerance; away++)
            {
                for (int sign = -1; sign <= (away == 0 ? -1 : 1); sign += 2)
                {
                    int at = dpi + (sign * away);
                    if (FindFile(string.Create(CultureInfo.InvariantCulture, $"{name}.{at}{extension}"), kind) is string path)
                    {
                        return (path, at);
                    }
                }
            }
        }

        return null;
    }
}
