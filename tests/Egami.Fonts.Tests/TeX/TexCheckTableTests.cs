using System.Text.RegularExpressions;

namespace Egami.Fonts.Tests.TeX;

/// <summary>Every section a check table names is cited above a test.</summary>
public partial class TexCheckTableTests
{
    [Theory]
    [InlineData("TexCheckTable.md", "tftopl", 40)]
    [InlineData("DviCheckTable.md", "tex", 5)]
    [InlineData("VfCheckTable.md", "vftovp", 20)]
    [InlineData("PkCheckTable.md", "pktype", 15)]
    [InlineData("GfCheckTable.md", "gftype", 15)]
    public void EverySectionOfTheTableIsCited(string table, string web, int fewest)
    {
        string folder = Path.Combine(TestFonts.Root, "tests", "Egami.Fonts.Tests", "TeX");
        var cited = Directory.EnumerateFiles(folder, "*Tests.cs")
            .SelectMany(File.ReadLines)
            .Select(line => Citation().Match(line))
            .Where(match => match.Success && match.Groups[1].Value == web)
            .SelectMany(match => match.Groups[2].Value.Split(", "))
            .ToHashSet();
        var named = File.ReadLines(Path.Combine(folder, table))
            .Where(line => line.StartsWith("| ", StringComparison.Ordinal))
            .Select(line => line.Split('|')[2].Trim())
            .Where(cell => Sections().IsMatch(cell))
            .SelectMany(cell => cell.Split(", "))
            .ToHashSet();

        Assert.True(named.Count > fewest);
        Assert.Empty(named.Except(cited));
    }

    [GeneratedRegex(@"^\s*// ([a-z]+)\.web: ([0-9, ]+)$")]
    private static partial Regex Citation();

    [GeneratedRegex(@"^[0-9]+(, [0-9]+)*$")]
    private static partial Regex Sections();
}
