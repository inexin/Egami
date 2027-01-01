namespace Egami.Formats;

/// <summary>
/// A temporary file that is written whole and then takes the place of another. On Unix a new file is readable by all under the
/// usual umask, so it is made no more open than the file it replaces, from the moment it exists.
/// </summary>
internal static class ReplacementFile
{
    /// <summary>Creates <paramref name="temporary"/>, which is to replace <paramref name="replaced"/>, if that file is there.</summary>
    internal static FileStream Create(string temporary, string replaced, int bufferSize = 4096, FileOptions options = FileOptions.None)
    {
        FileStreamOptions how = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = bufferSize,
            Options = options,
        };
        if (!OperatingSystem.IsWindows() && File.Exists(replaced))
        {
            how.UnixCreateMode = File.GetUnixFileMode(replaced);
        }

        return new FileStream(temporary, how);
    }

    /// <summary>
    /// Gives <paramref name="temporary"/> the mode of <paramref name="replaced"/>, which the umask may have narrowed. A mount
    /// that refuses to change modes does not stop the file from being replaced, unless it would be left more open.
    /// </summary>
    internal static void KeepMode(string temporary, string replaced)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(replaced))
        {
            UnixFileMode wanted = File.GetUnixFileMode(replaced);
            ChangeMode(File.GetUnixFileMode(temporary), wanted, () =>
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(temporary, wanted);
                }
            });
        }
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
}
