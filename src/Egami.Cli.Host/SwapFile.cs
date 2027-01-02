using System.Runtime.Versioning;

namespace Egami.Cli.Hosting;

/// <summary>
/// A temporary file that is written whole and then takes the place of another. On Unix a new file is readable by all under the
/// usual umask, so it is made no more open than the file it replaces, from the moment it exists.
/// </summary>
internal static class SwapFile
{
    /// <summary>Creates <paramref name="temporary"/>, which is to replace <paramref name="replaced"/>, if that file is there.</summary>
    internal static FileStream Create(string temporary, string replaced, FileAccess access = FileAccess.Write) =>
        new(temporary, Options(temporary, replaced, access));

    /// <summary>What <see cref="Create"/> opens <paramref name="temporary"/> with, for a stream of a caller's own.</summary>
    internal static FileStreamOptions Options(string temporary, string replaced, FileAccess access = FileAccess.Write)
    {
        FileStreamOptions how = new() { Mode = FileMode.CreateNew, Access = access, Share = FileShare.None, BufferSize = 1 << 16 };
        if (!OperatingSystem.IsWindows() && ModeOf(replaced) is UnixFileMode mode)
        {
            how.UnixCreateMode = mode;
        }

        // One left behind by a run that was killed would keep its own mode.
        File.Delete(temporary);
        return how;
    }

    /// <summary>
    /// Moves <paramref name="temporary"/> over <paramref name="replaced"/>, first giving it that file's mode, which the umask
    /// may have narrowed.
    /// </summary>
    internal static void Replace(string temporary, string replaced)
    {
        if (!OperatingSystem.IsWindows() && ModeOf(replaced) is UnixFileMode wanted)
        {
            ChangeMode(File.GetUnixFileMode(temporary), wanted, () =>
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(temporary, wanted);
                }
            });
        }

        File.Move(temporary, replaced, overwrite: true);
    }

    /// <summary>
    /// Calls <paramref name="change"/> when <paramref name="have"/> is not <paramref name="wanted"/>. A refusal is let pass when
    /// <paramref name="have"/> allows nothing that <paramref name="wanted"/> does not.
    /// </summary>
    internal static void ChangeMode(UnixFileMode have, UnixFileMode wanted, Action change)
    {
        if (have == wanted)
        {
            return;
        }

        try
        {
            change();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException && (have & ~wanted) == 0)
        {
        }
    }

    /// <summary>The mode of the file at <paramref name="path"/>, or null where there is none: no file, or a link to nothing.</summary>
    [UnsupportedOSPlatform("windows")]
    private static UnixFileMode? ModeOf(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return File.GetUnixFileMode(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }
}
