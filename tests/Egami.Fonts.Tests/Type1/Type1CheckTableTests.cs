using System.Text.RegularExpressions;

namespace Egami.Fonts.Tests.Type1;

/// <summary>Every section the check table names is cited above a test.</summary>
public partial class Type1CheckTableTests
{
    [Fact]
    public void EverySectionOfTheTableIsCited()
    {
        string folder = Path.Combine(TestFonts.Root, "tests", "Egami.Fonts.Tests", "Type1");
        var cited = File.ReadLines(Path.Combine(folder, "Type1FontTests.cs"))
            .Select(line => Citation().Match(line))
            .Where(match => match.Success)
            .SelectMany(match => match.Groups[1].Value.Split(", "))
            .ToHashSet();
        var named = File.ReadLines(Path.Combine(folder, "Type1CheckTable.md"))
            .Where(line => line.StartsWith("| ", StringComparison.Ordinal))
            .Select(line => line.Split('|')[2].Trim())
            .Where(cell => Sections().IsMatch(cell))
            .SelectMany(cell => cell.Split(", "))
            .ToHashSet();

        Assert.True(named.Count > 10);
        Assert.Empty(named.Except(cited));
    }

    [GeneratedRegex(@"^\s*// type1: ([0-9., ]+)$")]
    private static partial Regex Citation();

    [GeneratedRegex(@"^[0-9]+(\.[0-9]+)?(, [0-9]+(\.[0-9]+)?)*$")]
    private static partial Regex Sections();
}
