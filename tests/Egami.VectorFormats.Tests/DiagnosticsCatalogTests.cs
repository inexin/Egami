using System.Text.RegularExpressions;

namespace Egami.VectorFormats.Tests;

/// <summary>Every Odg.*, Cdr.* and Lottie.* diagnostic id in Egami.VectorFormats is in docs/articles/diagnostics.md, and every such id there is in the source.</summary>
public partial class DiagnosticsCatalogTests
{
    [Fact]
    public void TheCatalogListsEveryId()
    {
        string root = Root();
        SortedSet<string> inSource = new(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(System.IO.Path.Combine(root, "src", "Egami.VectorFormats"), "*.cs", SearchOption.AllDirectories))
        {
            foreach (string line in File.ReadLines(file).Where(l => !l.TrimStart().StartsWith("///", StringComparison.Ordinal)))
            {
                foreach (Match match in SourceId().Matches(line))
                {
                    inSource.Add(match.Groups[1].Value);
                }
            }
        }

        SortedSet<string> inDocs = new(StringComparer.Ordinal);
        foreach (string line in File.ReadLines(System.IO.Path.Combine(root, "docs", "articles", "diagnostics.md")))
        {
            Match match = DocsId().Match(line);
            if (match.Success)
            {
                inDocs.Add(match.Groups[1].Value);
            }
        }

        Assert.NotEmpty(inSource);
        Assert.Equal(inSource, inDocs);
    }

    private static string Root()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(System.IO.Path.Combine(dir.FullName, "Egami.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    [GeneratedRegex(@"""((?:Odg|Cdr|Lottie)\.[A-Z][A-Za-z0-9]+)""")]
    private static partial Regex SourceId();

    [GeneratedRegex(@"^\| `((?:Odg|Cdr|Lottie)\.[A-Za-z0-9]+)` \|")]
    private static partial Regex DocsId();
}
