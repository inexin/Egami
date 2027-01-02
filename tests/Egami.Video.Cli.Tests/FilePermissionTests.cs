namespace Egami.Video.Cli.Tests;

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

        string output = _tool.PathOf("private.mkv");
        File.WriteAllText(output, "old");
        File.SetUnixFileMode(output, Private);

        Assert.Equal(0, _tool.Run("remux", _tool.Copy("mkv-metadata.mkv", "in.mkv"), "-o", "private.mkv").Code);

        Assert.Equal(Private, File.GetUnixFileMode(output));
    }
}
