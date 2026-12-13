using System.Text.RegularExpressions;

namespace Egami.Fonts.Tests.TeX;

/// <summary>Every tftopl.web section TexCheckTable.md names is cited above a test.</summary>
public partial class TexCheckTableTests
{
    [Fact]
    public void EverySectionOfTheTableIsCited()
    {
        string folder = Path.Combine(TestFonts.Root, "tests", "Egami.Fonts.Tests", "TeX");
        var cited = Directory.EnumerateFiles(folder, "*Tests.cs")
            .SelectMany(File.ReadLines)
            .Select(line => Citation().Match(line))
            .Where(match => match.Success)
            .SelectMany(match => match.Groups[1].Value.Split(", "))
            .ToHashSet();
        var named = File.ReadLines(Path.Combine(folder, "TexCheckTable.md"))
            .Where(line => line.StartsWith("| ", StringComparison.Ordinal))
            .Select(line => line.Split('|')[2].Trim())
            .Where(cell => Sections().IsMatch(cell))
            .SelectMany(cell => cell.Split(", "))
            .ToHashSet();

        Assert.True(named.Count > 40);
        Assert.Empty(named.Except(cited));
    }

    [GeneratedRegex(@"^\s*// tftopl\.web: ([0-9, ]+)$")]
    private static partial Regex Citation();

    [GeneratedRegex(@"^[0-9]+(, [0-9]+)*$")]
    private static partial Regex Sections();
}
