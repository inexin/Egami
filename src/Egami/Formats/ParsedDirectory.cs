namespace Egami.Formats;

/// <summary>
/// An icon directory that LoadAll parsed once, with the file it came from. A load of one image uses it only for the same bytes
/// and recovery mode, so the options that carry it give the same result as parsing again.
/// </summary>
/// <typeparam name="T">The parsed directory, which refers to the file only by offsets.</typeparam>
internal sealed class ParsedDirectory<T>
    where T : class
{
    /// <summary>Files of fewer entries are parsed for each load: it costs less than keeping a copy of them.</summary>
    private const int Least = 64;

    private readonly T _directory;
    private readonly byte[] _file;
    private readonly RecoveryMode _recovery;

    private ParsedDirectory(T directory, byte[] file, RecoveryMode recovery)
    {
        _directory = directory;
        _file = file;
        _recovery = recovery;
    }

    internal static ParsedDirectory<T>? Keep(T directory, int entries, ReadOnlySpan<byte> file, ReaderOptions options) =>
        entries < Least ? null : new ParsedDirectory<T>(directory, file.ToArray(), options.Recovery);

    internal T? Match(ReadOnlySpan<byte> file, ReaderOptions options) =>
        options.Recovery == _recovery && file.SequenceEqual(_file) ? _directory : null;
}
