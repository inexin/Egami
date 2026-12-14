using System.Collections.Concurrent;

using Egami.Cli.Host;
using Egami.Cli.Pipeline;
using Egami.Fonts;
using Egami.Fonts.TeX;

namespace Egami.Cli.Commands;

/// <summary>
/// The TeX fonts a command reads: by the name of an installed TeX Live or MiKTeX (<c>--tex</c>), or by a TFM file, whose
/// folder's files come before the installation's.
/// </summary>
internal sealed class TexFonts(CliSession session)
{
    private readonly ConcurrentDictionary<string, Lazy<TexFontLibrary>> _libraries = new(StringComparer.Ordinal);

    private FontLoadOptions Options => new() { Context = session.Context };

    /// <summary>The inputs of TeX font names: each name's TFM file.</summary>
    public List<InputFile> Find(string[]? names)
    {
        session.FontInputs = true;
        List<InputFile> files = [];
        foreach (string name in names ?? [])
        {
            string path = Library(string.Empty).FindFile(name, TexFileKind.Metrics)
                ?? throw new UsageException($"--tex: no TeX font is named '{name}'. It needs an installed TeX Live or MiKTeX; give font names such as cmr10, without folders.");
            files.Add(new InputFile(path, name, Path.GetDirectoryName(path)!, files.Count));
        }

        return files;
    }

    /// <summary>The font of an input's TFM file.</summary>
    public TexFont Load(InputSource input, bool installed)
    {
        string path = input.File.Path ?? throw new UsageException("A TeX font's metrics file cannot come from standard input: its name is the font's.");
        string name = Path.GetFileNameWithoutExtension(path);
        TexFontLibrary library = Library(installed ? string.Empty : Path.GetDirectoryName(Path.GetFullPath(path))!);
        return library.TryGetFont(name, out TexFont? font) ? font : throw new UnsupportedFormatException("the metrics file could not be read.");
    }

    // One library for the installation, and one for each folder a metrics file is in.
    private TexFontLibrary Library(string folder) => _libraries.GetOrAdd(folder, f => new Lazy<TexFontLibrary>(() => new TexFontLibrary(new TexFontLibraryOptions
    {
        LoadOptions = Options,
        Resolver = f.Length == 0 ? null : (file, _) => Path.Combine(f, file) is var sibling && File.Exists(sibling) && session.Paths?.Allows(sibling) != false ? sibling : null,
    }))).Value;
}
