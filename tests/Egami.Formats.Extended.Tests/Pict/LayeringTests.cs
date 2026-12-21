using System.Text.RegularExpressions;

using Egami.Formats.Extended.MacGraphics;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>
/// The Mac graphics code in Egami.Formats.Extended is in layers, a folder and a namespace each: the base (<c>MacGraphics</c>), then
/// <c>MacFonts</c>, <c>QuickTime</c> and <c>QuickDraw</c>, then <c>Pict</c>. A layer may use only the ones below it. The codecs of
/// <c>QuickTime</c> in particular stand on the base alone, so other packages can reuse them without a renderer.
/// </summary>
public class LayeringTests
{
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["MacGraphics"] = [],
        ["MacFonts"] = [],
        ["QuickTime"] = [],
        ["QuickDraw"] = ["MacFonts"],
        ["Pict"] = ["QuickTime", "QuickDraw", "MacFonts"],
    };

    [Fact]
    public void Every_layer_uses_only_the_layers_below_it()
    {
        string source = Path.Combine(FindRoot(), "src", "Egami.Formats.Extended");
        List<string> violations = [];
        foreach ((string layer, string[] allowed) in Allowed.Select(p => (p.Key, p.Value)))
        {
            foreach (string file in Directory.GetFiles(Path.Combine(source, layer), "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                {
                    continue;
                }

                foreach (Match m in Regex.Matches(File.ReadAllText(file), @"\bEgami\.Formats\.Extended\.(MacGraphics|MacFonts|QuickTime|QuickDraw|Pict)\b"))
                {
                    string used = m.Groups[1].Value;
                    if (used != layer && used != "MacGraphics" && !allowed.Contains(used))
                    {
                        violations.Add($"{Path.GetRelativePath(source, file)} ({layer}) uses {used}");
                    }
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join("\n", violations.Distinct()));
    }

    private static string FindRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Egami.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("Egami.slnx not found above the test output.");
    }
}
