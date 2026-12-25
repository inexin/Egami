using System.Diagnostics;

namespace Egami.Cli.Tests;

/// <summary>The folders <c>mcp</c> may use: a path is judged by where opening it really leads, through every link.</summary>
public sealed class PathPolicyTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void ALinkTargetIsFollowedPartByPart()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows reads a link's \"..\" as text, before following anything.");
        string repo = Folder("repo");
        Directory.CreateSymbolicLink(Path.Combine(repo, "a"), Folder("elsewhere/sub"));
        Folder("other");
        File.WriteAllText(_tool.PathOf("elsewhere/picture.png"), "x");
        File.CreateSymbolicLink(Path.Combine(repo, "b.png"), "a/../picture.png");
        Directory.CreateSymbolicLink(Path.Combine(repo, "d"), "a/../other");
        File.CreateSymbolicLink(Path.Combine(repo, "c.png"), "missing/../../elsewhere/picture.png");
        PathPolicy policy = new([repo], _tool.Folder, "egami");

        Assert.False(policy.Allows(Path.Combine(repo, "b.png")));
        Assert.False(policy.Allows(Path.Combine(repo, "d", "out.png")));
        Assert.False(policy.Allows(Path.Combine(repo, "c.png")));
    }

    [Fact]
    public void RelativeLinksInsideTheFolderStayAllowed()
    {
        Assert.SkipUnless(CanLink(), "This account cannot create symbolic links.");
        string repo = Folder("repo");
        Folder("repo/one/two");
        File.WriteAllText(_tool.PathOf("repo/picture.png"), "x");
        File.CreateSymbolicLink(Path.Combine(repo, "one", "two", "up.png"), Path.Combine("..", "..", "picture.png"));
        Directory.CreateSymbolicLink(Path.Combine(repo, "alias"), Path.Combine("one", "two"));
        File.CreateSymbolicLink(Path.Combine(repo, "out.png"), Path.Combine("..", "elsewhere.png"));
        PathPolicy policy = new([repo], _tool.Folder, "egami");

        Assert.True(policy.Allows(Path.Combine(repo, "alias", "up.png")));
        Assert.True(policy.Allows(Path.Combine(repo, "alias", "new.png")));
        Assert.False(policy.Allows(Path.Combine(repo, "out.png")));
    }

    [Fact]
    public void LinksThatLoopAreRefused()
    {
        Assert.SkipUnless(CanLink(), "This account cannot create symbolic links.");
        string repo = Folder("repo");
        File.CreateSymbolicLink(Path.Combine(repo, "one.png"), "two.png");
        File.CreateSymbolicLink(Path.Combine(repo, "two.png"), "one.png");
        PathPolicy policy = new([repo], _tool.Folder, "egami");

        Assert.False(policy.Allows(Path.Combine(repo, "one.png")));
    }

    [Fact]
    public void AJunctionIsFollowed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Junctions are Windows'.");
        string repo = Folder("repo");
        Folder("repo/inside");
        Junction(Path.Combine(repo, "away"), Folder("outside"));
        Junction(Path.Combine(repo, "near"), _tool.PathOf("repo/inside"));
        PathPolicy policy = new([repo], _tool.Folder, "egami");

        Assert.False(policy.Allows(Path.Combine(repo, "away", "x.png")));
        Assert.True(policy.Allows(Path.Combine(repo, "near", "x.png")));

        // Removed as links, so that clearing the scratch folder does not go through them.
        Directory.Delete(Path.Combine(repo, "away"));
        Directory.Delete(Path.Combine(repo, "near"));
    }

    internal static void Junction(string link, string target)
    {
        using Process process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", Path.GetFullPath(link), Path.GetFullPath(target)]) { RedirectStandardOutput = true })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private string Folder(string name) => Directory.CreateDirectory(_tool.PathOf(name)).FullName;

    private bool CanLink()
    {
        try
        {
            File.CreateSymbolicLink(_tool.PathOf("probe-link"), "probe");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
