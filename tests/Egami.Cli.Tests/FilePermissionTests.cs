namespace Egami.Cli.Tests;

/// <summary>Where files have modes, a file that is written over keeps its own.</summary>
public sealed class FilePermissionTests : IDisposable
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void AFileWrittenOverStaysPrivate()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string name = _tool.Copy("pngsuite/basn2c08.png", "private.png");
        File.SetUnixFileMode(_tool.PathOf(name), Private);

        Assert.Equal(0, _tool.Run("convert", name, "-o", name, "--in-place").Code);

        Assert.Equal(Private, File.GetUnixFileMode(_tool.PathOf(name)));
    }

    [Fact]
    public void TheCopyBesideIsAsPrivateFromTheStart()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string target = _tool.PathOf("target");
        string temporary = _tool.PathOf("temporary");
        File.WriteAllText(target, "old");
        File.SetUnixFileMode(target, Private);

        using (FileStream stream = SwapFile.Create(temporary, target))
        {
            Assert.Equal(Private, File.GetUnixFileMode(temporary));
        }

        SwapFile.Replace(temporary, target);
        Assert.Equal(Private, File.GetUnixFileMode(target));
    }

    [Fact]
    public void ALinkToNothingHasNoModeToKeep()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string target = _tool.PathOf("link");
        File.CreateSymbolicLink(target, _tool.PathOf("missing"));

        using (FileStream stream = SwapFile.Create(_tool.PathOf("temporary"), target))
        {
        }

        SwapFile.Replace(_tool.PathOf("temporary"), target);
        Assert.True(File.Exists(target));
    }

    [Fact]
    public void ARefusedChangeOfModeMattersOnlyWhereItWouldLeaveTheFileMoreOpen()
    {
        const UnixFileMode Shared = Private | UnixFileMode.GroupRead;
        static void Refuse() => throw new UnauthorizedAccessException();
        int changes = 0;

        SwapFile.ChangeMode(Private, Private, Refuse);
        SwapFile.ChangeMode(Private, Shared, Refuse);
        Assert.Throws<UnauthorizedAccessException>(() => SwapFile.ChangeMode(Shared, Private, Refuse));
        SwapFile.ChangeMode(Shared, Private, () => changes++);

        Assert.Equal(1, changes);
    }
}
