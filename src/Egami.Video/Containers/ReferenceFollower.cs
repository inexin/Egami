namespace Egami.Video.Containers;

/// <summary>
/// Follows a QuickTime reference movie to the movie it stands for, through the caller's <see cref="MovFormat.OpenReference"/>:
/// the alternatives are tried best first, and one that is a reference movie itself is followed in turn, within a depth and a
/// number of calls that a file naming itself cannot pass.
/// </summary>
internal sealed class ReferenceFollower(Func<ReferenceMovie, CancellationToken, Task<Stream?>> resolver, MediaContext context, bool async, bool keepToken, CancellationToken cancellationToken)
{
    /// <summary>The most reference movies followed one after another.</summary>
    internal const int MaxDepth = 8;

    /// <summary>The most calls to the resolver in one open: alternatives that name each other multiply.</summary>
    internal const int MaxCalls = 64;

    private const string Explanation = "The file is a reference movie that points to other movies and has no track of its own: open one of MediaInfo.ReferenceMovies, or set MovFormat.OpenReference.";

    private int _calls;

    /// <summary>Gets the error for a file without the track asked for, which says what a reference movie needs.</summary>
    public static UnsupportedFormatException NoTrack(MediaInfo info, string message) => new(info.ReferenceMovies.Count > 0 ? Explanation : message);

    /// <summary>Stops a job on a reference movie that was not followed, which would otherwise write a file with nothing in it.</summary>
    public static void ThrowIfUnresolved(MediaInfo info)
    {
        if (info.ReferenceMovies.Count > 0)
        {
            throw new UnsupportedFormatException(Explanation);
        }
    }

    /// <summary>
    /// Returns the movie <paramref name="movie"/> leads to, having disposed it, or <paramref name="movie"/> itself, with a
    /// warning, when no alternative opens. A failure disposes it too.
    /// </summary>
    public async ValueTask<IDemuxer> FollowAsync(IDemuxer movie)
    {
        IDemuxer? found;
        try
        {
            found = await TryFollowAsync(movie, 1).ConfigureAwait(false);
        }
        catch
        {
            movie.Dispose();
            throw;
        }

        if (found is null)
        {
            Warn("mov-reference-unresolved", $"None of the reference movie's {movie.Info.ReferenceMovies.Count} alternatives was opened; it has no tracks of its own.");
            return movie;
        }

        movie.Dispose();
        return found;
    }

    private async ValueTask<IDemuxer?> TryFollowAsync(IDemuxer movie, int depth)
    {
        foreach (ReferenceMovie reference in movie.Info.ReferenceMovies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (depth > MaxDepth || _calls >= MaxCalls)
            {
                Warn("mov-reference-limit", $"Reference movies point to each other more than {MaxDepth} deep or {MaxCalls} times; the rest were not followed.");
                return null;
            }

            _calls++;
            Task<Stream?> opening = resolver(reference, cancellationToken);
            Stream? stream = async ? await opening.ConfigureAwait(false) : opening.GetAwaiter().GetResult();
            if (stream is null)
            {
                continue;
            }

            IDemuxer opened;
            try
            {
                opened = await MediaFile.OpenReferencedAsync(stream, context, async, keepToken, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is UnsupportedFormatException or CorruptDataException)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                Warn("mov-reference-skipped", $"An alternative of the reference movie could not be opened, so the next was tried: {e.Message}");
                continue;
            }
            catch
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            if (opened.Info.ReferenceMovies.Count == 0)
            {
                if (opened.Tracks.Count > 0)
                {
                    return opened;
                }

                Warn("mov-reference-skipped", "An alternative of the reference movie has no tracks, so the next was tried.");
                opened.Dispose();
                continue;
            }

            using (opened)
            {
                if (await TryFollowAsync(opened, depth + 1).ConfigureAwait(false) is { } deeper)
                {
                    return deeper;
                }
            }
        }

        return null;
    }

    private void Warn(string code, string message) => context.Warnings?.Invoke(new MediaWarning(code, message));
}
