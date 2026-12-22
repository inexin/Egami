using System.Diagnostics;
using System.Runtime.CompilerServices;

using Egami.Tracing;
using Egami.Video.Audio;
using Egami.Video.Audio.Codecs;
using Egami.Video.Audio.Filters;
using Egami.Video.Containers;
using Egami.Video.Containers.Flac;

namespace Egami.Video;

/// <summary>
/// Entry points for media files: probe what a file holds, open a demuxer to read its packets, or create a muxer to write
/// one. The container is detected from the file's first bytes when reading, and chosen by extension when writing.
/// </summary>
/// <example>
/// <code language="csharp">
/// MediaInfo info = MediaFile.Probe("in.avi");
/// using IDemuxer demuxer = MediaFile.OpenDemuxer("in.avi");
/// using IMuxer muxer = MediaFile.CreateMuxer("out.mkv", demuxer.Tracks);
/// while (demuxer.ReadPacket() is { } packet)
/// {
///     using (packet)
///         muxer.WritePacket(packet);
/// }
/// </code>
/// </example>
public static partial class MediaFile
{
    /// <summary>Reads a file's headers: format, duration, tracks and tags. No frame is decoded.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>What the file holds.</returns>
    /// <exception cref="UnsupportedFormatException">No registered container matches the file.</exception>
    /// <exception cref="CorruptDataException">The headers break the format's rules.</exception>
    /// <exception cref="LimitExceededException">The file breaks a limit.</exception>
    public static MediaInfo Probe(string path, MediaContext? context = null)
    {
        using IDemuxer demuxer = OpenDemuxer(path, context);
        return demuxer.Info;
    }

    /// <summary>Reads a stream's headers. See <see cref="Probe(string, MediaContext?)"/>.</summary>
    /// <param name="stream">The file, read from its current position and left open.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>What the file holds.</returns>
    /// <exception cref="UnsupportedFormatException">No registered container matches the file.</exception>
    /// <exception cref="CorruptDataException">The headers break the format's rules.</exception>
    /// <exception cref="LimitExceededException">The file breaks a limit.</exception>
    public static MediaInfo Probe(Stream stream, MediaContext? context = null)
    {
        using IDemuxer demuxer = OpenDemuxer(stream, context, leaveOpen: true);
        return demuxer.Info;
    }

    /// <summary>
    /// Reads a file's headers on the thread pool. See <see cref="Probe(string, MediaContext?)"/>. A reference movie's
    /// <see cref="MovFormat.OpenReference"/> is awaited, holding no thread while it runs.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels before the read starts, and goes to <see cref="MovFormat.OpenReference"/>.</param>
    /// <returns>What the file holds.</returns>
    public static Task<MediaInfo> ProbeAsync(string path, MediaContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Task.Run(
            async () =>
            {
                using IDemuxer demuxer = await OpenFileAsync(path, context ?? MediaContext.Default, FileOptions.SequentialScan, keepToken: false, cancellationToken).ConfigureAwait(false);
                return demuxer.Info;
            },
            cancellationToken);
    }

    /// <summary>
    /// Reads a stream's headers. A <see cref="FileStream"/> or <see cref="MemoryStream"/> is probed on the thread pool. Any other
    /// stream, such as an upload or a network response, is read asynchronously and only as far as detection and the headers
    /// need, so no thread blocks on network or pipe reads and a large file is not held in memory: on a seekable stream only the
    /// header ranges are read (an MP4's moov is found after its media), and a non-seekable one is read up to the end of its
    /// headers, plus up to a few MB ahead. A non-seekable MP4 whose moov follows its media is read through to the moov.
    /// </summary>
    /// <param name="stream">The file, read from its current position and left open.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>What the file holds.</returns>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Video.cs" region="video-open-async-stream"/>
    /// </example>
    public static async Task<MediaInfo> ProbeAsync(Stream stream, MediaContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        IDemuxer demuxer = stream is FileStream or MemoryStream
            ? await OpenDemuxerAsync(stream, context, leaveOpen: true, cancellationToken).ConfigureAwait(false)
            : await OpenStreamAsync(stream, leaveOpen: true, context ?? MediaContext.Default, cancellationToken).ConfigureAwait(false);
        await using ConfiguredAsyncDisposable closing = demuxer.ConfigureAwait(false);
        return demuxer.Info;
    }

    /// <summary>
    /// Opens a stream that is not a file or in memory, awaiting what the open reads: the header for detection; then an HLS
    /// playlist with the media playlists and first segments it needs, or another container's headers through a
    /// <see cref="HeaderPrefetchStream"/>, the parser running on what was fetched.
    /// </summary>
    /// <remarks>With <paramref name="keepToken"/>, the token also cancels an HLS demuxer's later requests and live reloads.</remarks>
    internal static async Task<IDemuxer> OpenStreamAsync(Stream stream, bool leaveOpen, MediaContext context, CancellationToken cancellationToken, bool keepToken = false)
    {
        (ContainerFormat format, IDemuxer demuxer) = await OpenStreamUnfollowedAsync(stream, leaveOpen, context, keepToken, cancellationToken).ConfigureAwait(false);
        return await FollowAsync(format, demuxer, context, async: true, keepToken, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Opens the movie a reference movie's resolver gave, as the entry points do, but leaves any reference movie in it to the
    /// caller to follow. Synchronous when not <paramref name="async"/>: the task is then complete. The demuxer owns the stream.
    /// </summary>
    internal static async ValueTask<IDemuxer> OpenReferencedAsync(Stream stream, MediaContext context, bool async, bool keepToken, CancellationToken cancellationToken)
    {
        if (!async)
        {
            (ContainerFormat format, Stream input) = Detect(stream, context);
            return OpenUnfollowed(format, input, context, leaveOpen: false);
        }

        if (stream is not (FileStream or MemoryStream))
        {
            return (await OpenStreamUnfollowedAsync(stream, leaveOpen: false, context, keepToken, cancellationToken).ConfigureAwait(false)).Demuxer;
        }

        (ContainerFormat found, Stream from) = await DetectAsync(stream, context, cancellationToken).ConfigureAwait(false);
        return found is HlsFormat hls
            ? await hls.OpenDemuxerAsync(from, context, leaveOpen: false, cancellationToken, keepToken).ConfigureAwait(false)
            : await Task.Run(() => OpenUnfollowed(found, from, context, leaveOpen: false), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Opens with <paramref name="format"/>, without following a reference movie: the asynchronous opens follow it afterwards, awaiting the resolver.</summary>
    private static IDemuxer OpenUnfollowed(ContainerFormat format, Stream input, MediaContext context, bool leaveOpen) =>
        format is MovFormat ? Mp4Format.Instance.OpenDemuxer(input, context, leaveOpen) : format.OpenDemuxer(input, context, leaveOpen);

    private static ValueTask<IDemuxer> FollowAsync(ContainerFormat format, IDemuxer demuxer, MediaContext context, bool async, bool keepToken, CancellationToken cancellationToken) =>
        format is MovFormat mov ? mov.FollowAsync(demuxer, context, async, keepToken, cancellationToken) : new(demuxer);

    /// <summary>
    /// Opens a file or in-memory stream as <see cref="OpenDemuxer(Stream, MediaContext?, bool)"/> does, on the calling thread,
    /// but awaits a reference movie's resolver: for the asynchronous opens and jobs.
    /// </summary>
    internal static async Task<IDemuxer> OpenThenFollowAsync(Stream stream, MediaContext context, bool leaveOpen, bool keepToken, CancellationToken cancellationToken)
    {
        (ContainerFormat format, Stream input) = Detect(stream, context);
        IDemuxer demuxer = OpenUnfollowed(format, input, context, leaveOpen);
        return await FollowAsync(format, demuxer, context, async: true, keepToken, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><see cref="OpenThenFollowAsync"/> for a file, which the demuxer owns and a failed open closes.</summary>
    internal static async Task<IDemuxer> OpenFileAsync(string path, MediaContext context, FileOptions options, bool keepToken, CancellationToken cancellationToken)
    {
        FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, options);
        try
        {
            return await OpenThenFollowAsync(stream, context, leaveOpen: false, keepToken, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<(ContainerFormat Format, IDemuxer Demuxer)> OpenStreamUnfollowedAsync(Stream stream, bool leaveOpen, MediaContext context, bool keepToken, CancellationToken cancellationToken)
    {
        ContainerFormat format;
        Stream input;
        try
        {
            (format, input) = await DetectAsync(stream, context, cancellationToken).ConfigureAwait(false);
        }
        catch when (!leaveOpen)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        if (format is HlsFormat hls)
        {
            return (format, await hls.OpenDemuxerAsync(input, context, leaveOpen, cancellationToken, keepToken).ConfigureAwait(false));
        }

        return (format, await HeaderPrefetchStream.OpenAsync(input, leaveOpen, context, s => OpenUnfollowed(format, s, context, leaveOpen: false), cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Opens a file for reading packets.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>The demuxer, which owns the file. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered container matches the file.</exception>
    /// <exception cref="CorruptDataException">The headers break the format's rules.</exception>
    /// <exception cref="LimitExceededException">The file breaks a limit.</exception>
    public static IDemuxer OpenDemuxer(string path, MediaContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        try
        {
            return OpenDemuxer(stream, context, leaveOpen: false);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens a stream for reading packets, from its current position. A non-seekable stream works too: its first bytes are
    /// buffered for detection and replayed, and the demuxer cannot seek.
    /// </summary>
    /// <param name="stream">The file.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="leaveOpen">Whether disposing the demuxer leaves the stream open.</param>
    /// <returns>The demuxer. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered container matches the file.</exception>
    /// <exception cref="CorruptDataException">The headers break the format's rules.</exception>
    /// <exception cref="LimitExceededException">The file breaks a limit.</exception>
    public static IDemuxer OpenDemuxer(Stream stream, MediaContext? context = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        context ??= MediaContext.Default;
        (ContainerFormat format, Stream input) = Detect(stream, context);
        return format.OpenDemuxer(input, context, leaveOpen);
    }

    /// <summary>
    /// Opens a file for reading packets on the thread pool. See <see cref="OpenDemuxer(string, MediaContext?)"/>. A reference
    /// movie's <see cref="MovFormat.OpenReference"/> is awaited, holding no thread while it runs.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels before the open starts, and goes to <see cref="MovFormat.OpenReference"/>.</param>
    /// <returns>The demuxer. The caller must dispose it.</returns>
    public static Task<IDemuxer> OpenDemuxerAsync(string path, MediaContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Task.Run(() => OpenFileAsync(path, context ?? MediaContext.Default, FileOptions.SequentialScan, keepToken: true, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Opens a media file or HLS playlist at a URI for reading, forward only: a file URI as a file, an http or https URI with a GET
    /// through <see cref="HlsFormat.HttpClient"/> of the context's <see cref="HlsFormat"/> (or a shared client), retried as its
    /// <see cref="HlsFormat.MaxRetries"/> says. The stream remembers where it came from, after redirects, so an HLS playlist read
    /// from it resolves its segments against that, and <paramref name="cancellationToken"/> cancels them and the reloads of a
    /// live playlist too.
    /// </summary>
    /// <param name="uri">The absolute URI: file, http or https.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the request, and every read made for what is opened from the stream.</param>
    /// <returns>The stream, which the caller must dispose. Only a file's can seek.</returns>
    /// <exception cref="NotSupportedException">The URI is relative or of another scheme.</exception>
    /// <exception cref="HttpRequestException">The server answered with an error, or could not be reached, after the retries.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Video.cs" region="video-hls-http"/>
    /// </example>
    public static Stream OpenRead(Uri uri, MediaContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (uri.IsAbsoluteUri && uri.IsFile)
        {
            return new FileStream(uri.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        }

        if (!HlsHttp.IsHttp(uri))
        {
            throw new NotSupportedException($"Egami.Video reads file, http and https URIs, not '{uri}'.");
        }

        HlsFormat format = (context ?? MediaContext.Default).Containers.OfType<HlsFormat>().FirstOrDefault() ?? HlsFormat.Instance;
        return RemoteStream.Open(uri, format, cancellationToken);
    }

    /// <summary>
    /// Opens a URI for reading as <see cref="OpenRead(Uri, MediaContext?, CancellationToken)"/> does, awaiting the request and
    /// its retries; the stream's <see cref="Stream.ReadAsync(Memory{byte}, CancellationToken)"/> awaits the body. Give it to
    /// <see cref="RemuxAsync(Stream, Stream, string, Func{TrackInfo, bool}?, MediaContext?, bool, IProgress{MediaProgress}?, CancellationToken)"/>
    /// or <see cref="TranscodeAsync"/> for a job on a URI that no thread waits on.
    /// </summary>
    /// <param name="uri">The absolute URI: file, http or https.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the request, and every read made for what is opened from the stream.</param>
    /// <returns>The stream, which the caller must dispose. Only a file's can seek.</returns>
    /// <exception cref="NotSupportedException">The URI is relative or of another scheme.</exception>
    /// <exception cref="HttpRequestException">The server answered with an error, or could not be reached, after the retries.</exception>
    public static async Task<Stream> OpenReadAsync(Uri uri, MediaContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        cancellationToken.ThrowIfCancellationRequested();
        if (uri.IsAbsoluteUri && uri.IsFile)
        {
            return new FileStream(uri.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan | FileOptions.Asynchronous);
        }

        if (!HlsHttp.IsHttp(uri))
        {
            throw new NotSupportedException($"Egami.Video reads file, http and https URIs, not '{uri}'.");
        }

        HlsFormat format = (context ?? MediaContext.Default).Containers.OfType<HlsFormat>().FirstOrDefault() ?? HlsFormat.Instance;
        return await RemoteStream.OpenAsync(uri, format, async: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the headers at a URI: a file, or over http or https a media file or an HLS playlist with its segments. See
    /// <see cref="OpenRead(Uri, MediaContext?, CancellationToken)"/>.
    /// </summary>
    /// <param name="uri">The absolute URI: file, http or https.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>What the file holds.</returns>
    /// <exception cref="UnsupportedFormatException">No registered container matches the data.</exception>
    /// <exception cref="HttpRequestException">The server answered with an error, or could not be reached.</exception>
    public static MediaInfo Probe(Uri uri, MediaContext? context = null)
    {
        using IDemuxer demuxer = OpenDemuxer(uri, context);
        return demuxer.Info;
    }

    /// <summary>
    /// Reads the headers at a URI as <see cref="Probe(Uri, MediaContext?)"/> does, awaiting the requests: over http and https
    /// no thread waits on the network (see <see cref="OpenDemuxerAsync(Uri, MediaContext?, CancellationToken)"/>).
    /// </summary>
    /// <param name="uri">The absolute URI: file, http or https.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>What the file holds.</returns>
    public static async Task<MediaInfo> ProbeAsync(Uri uri, MediaContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        IDemuxer demuxer = await OpenUriAsync(uri, context, cancellationToken).ConfigureAwait(false);
        await using ConfiguredAsyncDisposable closing = demuxer.ConfigureAwait(false);
        return demuxer.Info;
    }

    /// <summary>
    /// Opens a URI for reading packets: a file, or over http or https a media file (read forward; it cannot seek) or an HLS
    /// playlist, a live one reloaded as it grows. See <see cref="OpenRead(Uri, MediaContext?, CancellationToken)"/>.
    /// </summary>
    /// <param name="uri">The absolute URI: file, http or https.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>The demuxer. The caller must dispose it; disposing it stops any request or wait in progress.</returns>
    /// <exception cref="UnsupportedFormatException">No registered container matches the data.</exception>
    /// <exception cref="HttpRequestException">The server answered with an error, or could not be reached.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Video.cs" region="video-hls-http"/>
    /// </example>
    public static IDemuxer OpenDemuxer(Uri uri, MediaContext? context = null) => OpenUri(uri, context, CancellationToken.None);

    /// <summary>
    /// Opens a stream for reading packets as <see cref="OpenDemuxer(Stream, MediaContext?, bool)"/> does, awaiting what the open
    /// reads. An HLS playlist's media playlists, keys and first segments are fetched asynchronously, through
    /// <see cref="HlsFormat.Open"/> and <see cref="HlsFormat.Keys"/> when set, and the demuxer's
    /// <see cref="IDemuxer.ReadPacketAsync"/> and <see cref="IDemuxer.SeekAsync"/> await its later requests. Another container in
    /// a <see cref="FileStream"/> or <see cref="MemoryStream"/> is opened on the thread pool; in any other stream, such as a
    /// network response, its headers are read asynchronously, as <see cref="ProbeAsync(Stream, MediaContext?, CancellationToken)"/>
    /// reads them.
    /// </summary>
    /// <param name="stream">The file, read from its current position.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="leaveOpen">Whether disposing the demuxer, or a failed open, leaves the stream open.</param>
    /// <param name="cancellationToken">Cancels the open, and an HLS demuxer's later requests and live reloads.</param>
    /// <returns>The demuxer. The caller must dispose it.</returns>
    public static async Task<IDemuxer> OpenDemuxerAsync(Stream stream, MediaContext? context = null, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        context ??= MediaContext.Default;
        if (stream is not (FileStream or MemoryStream))
        {
            return await OpenStreamAsync(stream, leaveOpen, context, cancellationToken, keepToken: true).ConfigureAwait(false);
        }

        ContainerFormat format;
        Stream input;
        try
        {
            (format, input) = await DetectAsync(stream, context, cancellationToken).ConfigureAwait(false);
        }
        catch when (!leaveOpen)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        if (format is HlsFormat hls)
        {
            // Closes a stream it owns, whether the open succeeds or fails.
            return await hls.OpenDemuxerAsync(stream, context, leaveOpen, cancellationToken, keepToken: true).ConfigureAwait(false);
        }

        try
        {
            IDemuxer demuxer = await Task.Run(() => OpenUnfollowed(format, input, context, leaveOpen), cancellationToken).ConfigureAwait(false);
            return await FollowAsync(format, demuxer, context, async: true, keepToken: true, cancellationToken).ConfigureAwait(false);
        }
        catch when (!leaveOpen)
        {
            // Also when the token stopped the work item before it ran.
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Opens a URI for reading packets as <see cref="OpenDemuxer(Uri, MediaContext?)"/> does, awaiting the requests. Over http
    /// and https the response, the headers of a media file, and an HLS playlist with the media playlists and first segments it
    /// needs are fetched asynchronously, so no thread waits on the network; the demuxer's
    /// <see cref="IDemuxer.ReadPacketAsync"/> and <see cref="IDemuxer.SeekAsync"/> then await its requests, retries and live
    /// reloads too. A file is opened on the thread pool, except an HLS playlist, whose segments are read asynchronously.
    /// </summary>
    /// <param name="uri">The absolute URI: file, http or https.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the open, and the demuxer's later requests and live reloads.</param>
    /// <returns>The demuxer. The caller must dispose it.</returns>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Video.cs" region="video-hls-http"/>
    /// </example>
    public static Task<IDemuxer> OpenDemuxerAsync(Uri uri, MediaContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return OpenUriAsync(uri, context, cancellationToken);
    }

    /// <summary>Opens a URI as <see cref="OpenUri"/> does, awaiting the requests; the token cancels what the demuxer reads later too.</summary>
    internal static async Task<IDemuxer> OpenUriAsync(Uri uri, MediaContext? context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uri);
        cancellationToken.ThrowIfCancellationRequested();
        context ??= MediaContext.Default;
        Stream stream = await OpenReadAsync(uri, context, cancellationToken).ConfigureAwait(false);

        try
        {
            if (stream is not FileStream)
            {
                return await OpenStreamAsync(stream, leaveOpen: false, context, cancellationToken, keepToken: true).ConfigureAwait(false);
            }

            (ContainerFormat format, Stream input) = await DetectAsync(stream, context, cancellationToken).ConfigureAwait(false);
            if (format is HlsFormat hls)
            {
                return await hls.OpenDemuxerAsync(input, context, leaveOpen: false, cancellationToken, keepToken: true).ConfigureAwait(false);
            }

            IDemuxer demuxer = await Task.Run(() => OpenUnfollowed(format, input, context, leaveOpen: false), cancellationToken).ConfigureAwait(false);
            return await FollowAsync(format, demuxer, context, async: true, keepToken: true, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Opens a URI, the token cancelling what the demuxer reads later too.</summary>
    internal static IDemuxer OpenUri(Uri uri, MediaContext? context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uri);
        Stream stream = OpenRead(uri, context, cancellationToken);
        try
        {
            return OpenDemuxer(stream, context, leaveOpen: false);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Creates a file and a muxer for it, choosing the container by the file's extension. An existing file is replaced.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="tracks">The tracks to write, numbered as the packets will be.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="metadata">Tags, chapters and attachments to write, or <see langword="null"/> for none.</param>
    /// <returns>The muxer, which owns the file. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered container writes the extension.</exception>
    /// <exception cref="NotSupportedException">The container cannot hold one of the tracks.</exception>
    public static IMuxer CreateMuxer(string path, IReadOnlyList<TrackInfo> tracks, MediaContext? context = null, MediaMetadata? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        context ??= MediaContext.Default;
        ContainerFormat format = FormatForPath(path, context);
        FileStream stream = new(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16);
        try
        {
            return format.CreateMuxer(stream, tracks, metadata ?? MediaMetadata.Empty, context, leaveOpen: false);
        }
        catch
        {
            stream.Dispose();
            File.Delete(path);
            throw;
        }
    }

    /// <summary>Creates a muxer that writes to a stream in the named container.</summary>
    /// <param name="stream">Where to write. A non-seekable stream gets the container's streaming layout, when it has one.</param>
    /// <param name="formatNameOrExtension">"AVI", "Matroska", ".mkv", "webm" and so on.</param>
    /// <param name="tracks">The tracks to write, numbered as the packets will be.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="leaveOpen">Whether disposing the muxer leaves the stream open.</param>
    /// <param name="metadata">Tags, chapters and attachments to write, or <see langword="null"/> for none.</param>
    /// <returns>The muxer. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered container has that name or extension, or it cannot write.</exception>
    /// <exception cref="NotSupportedException">The container cannot hold one of the tracks.</exception>
    public static IMuxer CreateMuxer(Stream stream, string formatNameOrExtension, IReadOnlyList<TrackInfo> tracks, MediaContext? context = null, bool leaveOpen = false, MediaMetadata? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(formatNameOrExtension);
        context ??= MediaContext.Default;
        ContainerFormat format = context.FindContainer(formatNameOrExtension) is { CanMux: true } found
            ? found
            : throw new UnsupportedFormatException($"No registered container writes '{formatNameOrExtension}'.");
        return format.CreateMuxer(stream, tracks, metadata ?? MediaMetadata.Empty, context, leaveOpen);
    }

    /// <summary>
    /// Copies the packets of one file into another container without decoding, for example AVI to Matroska keeping the
    /// sound, with its tags, chapters and attachments where the output container can hold them. The output container comes
    /// from the extension.
    /// </summary>
    /// <param name="inputPath">The source file.</param>
    /// <param name="outputPath">The file to write; an existing file is replaced.</param>
    /// <param name="tracks">Which tracks to keep, or <see langword="null"/> for all.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="progress">Receives <see cref="MediaProgress"/> reports on the job's thread, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the job between packets; the output file is then deleted.</param>
    /// <returns>How many packets were copied.</returns>
    /// <exception cref="UnsupportedFormatException">The input is not a registered container, or no container writes the output's extension.</exception>
    /// <exception cref="NotSupportedException">The output container cannot hold one of the tracks.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Video.cs" region="video-progress"/>
    /// </example>
    public static long Remux(string inputPath, string outputPath, Func<TrackInfo, bool>? tracks = null, MediaContext? context = null, IProgress<MediaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputPath);
        ArgumentNullException.ThrowIfNull(outputPath);
        return RunJob(OpenRead(inputPath), false, new JobOutput(outputPath, null, null, false), null, null, tracks, context ?? MediaContext.Default, progress, cancellationToken);
    }

    /// <summary>
    /// Copies the packets of one stream into another container without decoding, as
    /// <see cref="Remux(string, string, Func{TrackInfo, bool}?, MediaContext?, IProgress{MediaProgress}?, CancellationToken)"/>
    /// does for files: for example from one cloud blob to another without a local copy. The input may be non-seekable, except
    /// for MP4 files with moov after the media. Matroska, WebM, IVF and YUV4MPEG2 write to a non-seekable stream as they go;
    /// so does MP4, written fragmented there with an mp4-fragmented warning (see <see cref="Mp4Format.NonSeekable"/>); AVI
    /// needs a seekable stream.
    /// </summary>
    /// <param name="input">The source, read from its current position.</param>
    /// <param name="output">Where to write.</param>
    /// <param name="outputFormat">The output container: "Matroska", ".mkv", "webm" and so on.</param>
    /// <param name="tracks">Which tracks to keep, or <see langword="null"/> for all.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="leaveOpen">Whether the job leaves both streams open when it ends.</param>
    /// <param name="progress">Receives <see cref="MediaProgress"/> reports on the job's thread, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the job between packets; what was written to <paramref name="output"/> stays.</param>
    /// <returns>How many packets were copied.</returns>
    /// <exception cref="UnsupportedFormatException">The input is not a registered container, or no container writes <paramref name="outputFormat"/>.</exception>
    /// <exception cref="NotSupportedException">The output container cannot hold one of the tracks, or needs a seekable output.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Video.cs" region="video-streams"/>
    /// </example>
    public static long Remux(Stream input, Stream output, string outputFormat, Func<TrackInfo, bool>? tracks = null, MediaContext? context = null, bool leaveOpen = false, IProgress<MediaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(outputFormat);
        return RunJob(input, leaveOpen, new JobOutput(null, output, outputFormat, leaveOpen), null, null, tracks, context ?? MediaContext.Default, progress, cancellationToken);
    }

    /// <summary>
    /// Copies the packets of one file into another container as
    /// <see cref="Remux(string, string, Func{TrackInfo, bool}?, MediaContext?, IProgress{MediaProgress}?, CancellationToken)"/>
    /// does, awaiting each packet read and write instead of blocking a thread on them; the files are opened for asynchronous
    /// I/O.
    /// </summary>
    /// <param name="inputPath">The source file.</param>
    /// <param name="outputPath">The file to write; an existing file is replaced.</param>
    /// <param name="tracks">Which tracks to keep, or <see langword="null"/> for all.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="progress">Receives <see cref="MediaProgress"/> reports between packets, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the job, also during a read or write; the output file is then deleted.</param>
    /// <returns>How many packets were copied.</returns>
    /// <exception cref="UnsupportedFormatException">The input is not a registered container, or no container writes the output's extension.</exception>
    /// <exception cref="NotSupportedException">The output container cannot hold one of the tracks.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-remux-async"/>
    /// </example>
    public static Task<long> RemuxAsync(string inputPath, string outputPath, Func<TrackInfo, bool>? tracks = null, MediaContext? context = null, IProgress<MediaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputPath);
        ArgumentNullException.ThrowIfNull(outputPath);
        return RemuxFileAsync(inputPath, outputPath, tracks, context ?? MediaContext.Default, progress, cancellationToken);
    }

    private static async Task<long> RemuxFileAsync(string inputPath, string outputPath, Func<TrackInfo, bool>? tracks, MediaContext context, IProgress<MediaProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await RunJobAsync(OpenReadAsync(inputPath), false, new JobOutput(outputPath, null, null, false), null, null, tracks, context, progress, false, null, async: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies the packets of one stream into another container as
    /// <see cref="Remux(Stream, Stream, string, Func{TrackInfo, bool}?, MediaContext?, bool, IProgress{MediaProgress}?, CancellationToken)"/>
    /// does, awaiting each packet read and write: for example from one cloud blob to another on a server, without a thread
    /// blocked on the network. After the opening header reads, the job calls only the streams' asynchronous members, apart
    /// from the containers' own small seeks and position reads on a seekable output.
    /// </summary>
    /// <param name="input">The source, read from its current position.</param>
    /// <param name="output">Where to write.</param>
    /// <param name="outputFormat">The output container: "Matroska", ".mkv", "webm" and so on.</param>
    /// <param name="tracks">Which tracks to keep, or <see langword="null"/> for all.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="leaveOpen">Whether the job leaves both streams open when it ends.</param>
    /// <param name="progress">Receives <see cref="MediaProgress"/> reports between packets, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the job, also during a read or write; what was written to <paramref name="output"/> stays.</param>
    /// <returns>How many packets were copied.</returns>
    /// <exception cref="UnsupportedFormatException">The input is not a registered container, or no container writes <paramref name="outputFormat"/>.</exception>
    /// <exception cref="NotSupportedException">The output container cannot hold one of the tracks, or needs a seekable output.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-remux-async"/>
    /// </example>
    public static Task<long> RemuxAsync(Stream input, Stream output, string outputFormat, Func<TrackInfo, bool>? tracks = null, MediaContext? context = null, bool leaveOpen = false, IProgress<MediaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(outputFormat);
        return RunJobAsync(input, leaveOpen, new JobOutput(null, output, outputFormat, leaveOpen), null, null, tracks, context ?? MediaContext.Default, progress, false, null, async: true, cancellationToken).AsTask();
    }

    /// <summary>
    /// Copies a file into another container like <see cref="Remux(string, string, Func{TrackInfo, bool}?, MediaContext?, IProgress{MediaProgress}?, CancellationToken)"/>,
    /// but decodes its audio tracks and encodes them again with <paramref name="audio"/>, at the same rate, layout and bit depth:
    /// for example keeping a WebM's video and turning its audio into FLAC in Matroska. Audio no registered codec decodes is
    /// copied as it is. The output container comes from the extension. Without a codec, a WebM output gets its audio in Opus:
    /// Opus and Vorbis tracks are copied and the others encoded, so a Matroska or MP4 source turns into a valid WebM.
    /// </summary>
    /// <param name="inputPath">The source file.</param>
    /// <param name="outputPath">The file to write; an existing file is replaced.</param>
    /// <param name="audio">The audio codec to encode with, or <see langword="null"/> to copy audio too (to WebM: to encode it in Opus unless it is Opus or Vorbis).</param>
    /// <param name="audioLevel">The audio codec's compression level, or <see langword="null"/> for its default.</param>
    /// <param name="tracks">Which tracks to keep, or <see langword="null"/> for all.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="progress">Receives <see cref="MediaProgress"/> reports on the job's thread, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the job between packets; the output file is then deleted.</param>
    /// <returns>How many packets were written.</returns>
    /// <exception cref="UnsupportedFormatException">The input is not a registered container, or no container writes the output's extension.</exception>
    /// <exception cref="NotSupportedException">The output container cannot hold one of the tracks, or the codec cannot encode.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Audio.cs" region="audio-transcode"/>
    /// </example>
    public static long Transcode(string inputPath, string outputPath, AudioCodec? audio = null, int? audioLevel = null, Func<TrackInfo, bool>? tracks = null, MediaContext? context = null, IProgress<MediaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputPath);
        ArgumentNullException.ThrowIfNull(outputPath);
        ThrowIfCannotEncode(audio);
        context ??= MediaContext.Default;
        bool webM = audio is null && FormatForPath(outputPath, context) == MatroskaFormat.WebM;
        return RunJob(OpenRead(inputPath), false, new JobOutput(outputPath, null, null, false), webM ? OpusCodec.Instance : audio, audioLevel, tracks, context, progress, cancellationToken, webM);
    }

    /// <summary>
    /// Copies a stream into another container, encoding its audio again, as
    /// <see cref="Transcode(string, string, AudioCodec?, int?, Func{TrackInfo, bool}?, MediaContext?, IProgress{MediaProgress}?, CancellationToken)"/>
    /// does for files. The streams work as for <see cref="Remux(Stream, Stream, string, Func{TrackInfo, bool}?, MediaContext?, bool, IProgress{MediaProgress}?, CancellationToken)"/>.
    /// </summary>
    /// <param name="input">The source, read from its current position.</param>
    /// <param name="output">Where to write.</param>
    /// <param name="outputFormat">The output container: "Matroska", ".mkv", "webm" and so on.</param>
    /// <param name="audio">The audio codec to encode with, or <see langword="null"/> to copy audio too (to WebM: to encode it in Opus unless it is Opus or Vorbis).</param>
    /// <param name="audioLevel">The audio codec's compression level, or <see langword="null"/> for its default.</param>
    /// <param name="tracks">Which tracks to keep, or <see langword="null"/> for all.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="leaveOpen">Whether the job leaves both streams open when it ends.</param>
    /// <param name="progress">Receives <see cref="MediaProgress"/> reports on the job's thread, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the job between packets; what was written to <paramref name="output"/> stays.</param>
    /// <returns>How many packets were written.</returns>
    /// <exception cref="UnsupportedFormatException">The input is not a registered container, or no container writes <paramref name="outputFormat"/>.</exception>
    /// <exception cref="NotSupportedException">The output container cannot hold one of the tracks or needs a seekable output, or the codec cannot encode.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    public static long Transcode(Stream input, Stream output, string outputFormat, AudioCodec? audio = null, int? audioLevel = null, Func<TrackInfo, bool>? tracks = null, MediaContext? context = null, bool leaveOpen = false, IProgress<MediaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(outputFormat);
        ThrowIfCannotEncode(audio);
        context ??= MediaContext.Default;
        bool webM = audio is null && context.FindContainer(outputFormat) == MatroskaFormat.WebM;
        return RunJob(input, leaveOpen, new JobOutput(null, output, outputFormat, leaveOpen), webM ? OpusCodec.Instance : audio, audioLevel, tracks, context, progress, cancellationToken, webM);
    }

    /// <summary>Copies a file, running the audio tracks <paramref name="filters"/> gives a filter for through it, encoded again.</summary>
    internal static long Filter(string inputPath, string outputPath, Func<AudioTrackInfo, IAudioFilter?> filters, AudioCodec? audio, int? audioLevel, Func<TrackInfo, bool>? tracks, MediaContext context, IProgress<MediaProgress>? progress, CancellationToken cancellationToken)
    {
        ThrowIfCannotEncode(audio);
        bool webM = FormatForPath(outputPath, context) == MatroskaFormat.WebM;
        return RunJob(OpenRead(inputPath), false, new JobOutput(outputPath, null, null, false), audio, audioLevel, tracks, context, progress, cancellationToken, webM, filters);
    }

    /// <summary>Copies a file as <see cref="Filter"/> does, awaiting each packet read and write.</summary>
    internal static async Task<long> FilterAsync(string inputPath, string outputPath, Func<AudioTrackInfo, IAudioFilter?> filters, AudioCodec? audio, int? audioLevel, MediaContext context, IProgress<MediaProgress>? progress, CancellationToken cancellationToken)
    {
        ThrowIfCannotEncode(audio);
        bool webM = FormatForPath(outputPath, context) == MatroskaFormat.WebM;
        return await RunJobAsync(OpenReadAsync(inputPath), false, new JobOutput(outputPath, null, null, false), audio, audioLevel, null, context, progress, webM, filters, async: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Picks the codec a filtered track is encoded with: in Matroska and MP4 its own when it encodes, else FLAC; in QuickTime its
    /// own when it encodes and QuickTime holds it, else ALAC; in the other containers their usual codec, or the track's own when
    /// that is the same kind (any PCM in WAV, say).
    /// </summary>
    internal static AudioCodec FilterCodec(AudioCodec own, ContainerFormat format)
    {
        if (format == MatroskaFormat.Instance || format == Mp4Format.Instance)
        {
            return own.CanEncode ? own : FlacCodec.Instance;
        }

        if (format is MovFormat)
        {
            return own.CanEncode && own.CodecId is CodecIds.Aac or CodecIds.Alac or CodecIds.PcmLittleEndian or CodecIds.PcmBigEndian or CodecIds.PcmFloat ? own : AlacCodec.Instance;
        }

        AudioCodec usual = AudioWriter.DefaultCodec(format);
        return own.CanEncode && (own.CodecId == usual.CodecId || (own is PcmCodec && usual is PcmCodec)) ? own : usual;
    }

    private static void ThrowIfCannotEncode(AudioCodec? audio)
    {
        if (audio is { CanEncode: false })
        {
            throw new NotSupportedException($"{audio.Name} cannot encode.");
        }
    }

    private static readonly Dictionary<int, (IAudioDecoder Decoder, IAudioEncoder Encoder, IAudioFilter? Filter)> Empty = [];

    /// <summary>The rate Opus always decodes at, whatever rate its header says the source had.</summary>
    private const int OpusDecodeRate = 48000;

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);

    internal static FileStream OpenReadAsync(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan | FileOptions.Asynchronous);

    /// <summary>
    /// The remux and transcode loop. Owns <paramref name="input"/> unless <paramref name="leaveInputOpen"/>. Without a handler
    /// and with a token that cannot be cancelled it runs exactly as a plain demux-mux loop: no wrapper, no clock. With
    /// <paramref name="keepWebMAudio"/> Vorbis tracks are copied too, as WebM holds them.
    /// </summary>
    private static long RunJob(Stream input, bool leaveInputOpen, JobOutput target, AudioCodec? audio, int? audioLevel, Func<TrackInfo, bool>? tracks, MediaContext context, IProgress<MediaProgress>? progress, CancellationToken cancellationToken, bool keepWebMAudio = false, Func<AudioTrackInfo, IAudioFilter?>? filters = null)
    {
        // Synchronous: every await in the job completes at once, so the task is complete when it returns.
        ValueTask<long> job = RunJobAsync(input, leaveInputOpen, target, audio, audioLevel, tracks, context, progress, keepWebMAudio, filters, async: false, cancellationToken);
        return job.IsCompleted ? job.Result : job.AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// The remux and transcode job, synchronous or awaiting the packet reads and writes (<paramref name="async"/>): one code
    /// path, whose awaits complete at once when synchronous. Decoding and encoding stay on the job's thread either way.
    /// </summary>
    private static async ValueTask<long> RunJobAsync(Stream input, bool leaveInputOpen, JobOutput target, AudioCodec? audio, int? audioLevel, Func<TrackInfo, bool>? tracks, MediaContext context, IProgress<MediaProgress>? progress, bool keepWebMAudio, Func<AudioTrackInfo, IAudioFilter?>? filters, bool async, CancellationToken cancellationToken)
    {
        System.Diagnostics.Activity? activity = VideoTracer.Start(audio is null && filters is null ? VideoTracer.Remux : VideoTracer.Transcode);
        if (activity is null)
        {
            return await RunJobAsync(input, leaveInputOpen, target, audio, audioLevel, tracks, context, progress, keepWebMAudio, filters, null, async, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await RunJobAsync(input, leaveInputOpen, target, audio, audioLevel, tracks, context, progress, keepWebMAudio, filters, activity, async, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (PackageTracing.Fail(activity, e))
        {
            throw;
        }
        finally
        {
            activity.Dispose();
        }
    }

    private static async ValueTask<long> RunJobAsync(Stream input, bool leaveInputOpen, JobOutput target, AudioCodec? audio, int? audioLevel, Func<TrackInfo, bool>? tracks, MediaContext context, IProgress<MediaProgress>? progress, bool keepWebMAudio, Func<AudioTrackInfo, IAudioFilter?>? filters, System.Diagnostics.Activity? activity, bool async, CancellationToken cancellationToken)
    {
        IDemuxer? demuxer = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            long inputLength = progress is not null && input.CanSeek ? Math.Max(0, input.Length - input.Position) : 0;
            JobStream? counted = progress is null ? null : new JobStream(input);
            Stream source = counted ?? input;
            demuxer = !async ? OpenDemuxer(source, context, leaveOpen: true)
                : input is FileStream or MemoryStream ? await OpenThenFollowAsync(source, context, leaveOpen: true, keepToken: false, cancellationToken).ConfigureAwait(false)
                : await OpenStreamAsync(source, leaveOpen: true, context, cancellationToken).ConfigureAwait(false);
            ReferenceFollower.ThrowIfUnresolved(demuxer.Info);
            TrackInfo[] kept = [.. demuxer.Tracks.Where(t => tracks?.Invoke(t) ?? true)];
            Dictionary<int, (IAudioDecoder Decoder, IAudioEncoder Encoder, IAudioFilter? Filter)>? recoded = audio is null && filters is null ? null : [];
            try
            {
                for (int i = 0; i < kept.Length && recoded is not null; i++)
                {
                    if (kept[i] is not AudioTrackInfo track || context.FindAudioCodec(track) is not { } codec)
                    {
                        continue;
                    }

                    // A filter job encodes every track it filters, with the codec given or else FilterCodec's choice; a plain
                    // transcode copies the tracks already in its codec.
                    IAudioFilter? filter = null;
                    AudioCodec output;
                    if (filters is not null)
                    {
                        if (filters(track) is not { } made)
                        {
                            continue;
                        }

                        filter = made;
                        output = audio ?? FilterCodec(codec, target.Path is { } file ? FormatForPath(file, context) : context.FindContainer(target.Format!)!);
                    }
                    else if (track.CodecId == audio!.CodecId || (keepWebMAudio && track.CodecId == CodecIds.Vorbis))
                    {
                        continue;
                    }
                    else
                    {
                        output = audio;
                    }

                    IAudioDecoder decoder;
                    try
                    {
                        decoder = codec.CreateDecoder(track, new AudioDecoderOptions { Errors = DecodeErrorMode.Conceal }, context);
                    }
                    catch
                    {
                        filter?.Dispose();
                        throw;
                    }

                    IAudioEncoder encoder;
                    try
                    {
                        encoder = output.CreateEncoder(
                            new AudioEncoderOptions
                            {
                                SampleRate = track.CodecId == CodecIds.Opus ? OpusDecodeRate : track.SampleRate,
                                Layout = track.EffectiveLayout,
                                BitsPerSample = output.CodecId == CodecIds.PcmFloat ? 32 : track.BitsPerSample is > 0 and <= 32 && track.CodecId != CodecIds.PcmFloat ? track.BitsPerSample : output.CodecId == CodecIds.Flac ? 24 : 16,
                                Level = audioLevel,
                            },
                            context);
                    }
                    catch
                    {
                        decoder.Dispose();
                        filter?.Dispose();
                        throw;
                    }

                    recoded[track.Number] = (decoder, encoder, filter);
                    kept[i] = encoder.Track with { Number = track.Number, Language = track.Language, Name = track.Name, IsDefault = track.IsDefault, Tags = track.Tags };
                }

                Dictionary<int, long>? packets = PackageTracing.Recorded(activity) is null ? null : [];
                long written = await MuxAsync(demuxer, kept, recoded, target, context, progress, counted, inputLength, async, cancellationToken, packets).ConfigureAwait(false);
                if (PackageTracing.Recorded(activity) is { } recorded)
                {
                    recorded.SetTag("egami.format", demuxer.Info.FormatName);
                    recorded.SetTag("egami.packets", written);
                    VideoTracer.Tracks(recorded, kept, packets);
                }

                return written;
            }
            finally
            {
                if (recoded is not null)
                {
                    foreach ((IAudioDecoder decoder, IAudioEncoder encoder, IAudioFilter? filter) in recoded.Values)
                    {
                        decoder.Dispose();
                        encoder.Dispose();
                        filter?.Dispose();
                    }
                }
            }
        }
        finally
        {
            if (demuxer is not null)
            {
                await Close(demuxer, async).ConfigureAwait(false);
            }

            if (!leaveInputOpen)
            {
                await Close(input, async).ConfigureAwait(false);
            }

            if (target.Stream is not null && !target.LeaveOpen)
            {
                await Close(target.Stream, async).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Disposes, awaiting the release when the job is asynchronous.</summary>
    private static ValueTask Close<T>(T disposable, bool async)
        where T : IDisposable, IAsyncDisposable
    {
        if (async)
        {
            return disposable.DisposeAsync();
        }

        disposable.Dispose();
        return ValueTask.CompletedTask;
    }

    private static async ValueTask<long> MuxAsync(IDemuxer demuxer, TrackInfo[] kept, Dictionary<int, (IAudioDecoder Decoder, IAudioEncoder Encoder, IAudioFilter? Filter)>? recoded, JobOutput target, MediaContext context, IProgress<MediaProgress>? progress, JobStream? input, long inputLength, bool async, CancellationToken cancellationToken, Dictionary<int, long>? packets = null)
    {
        HashSet<int> numbers = [.. kept.Select(t => t.Number)];
        ContainerFormat format = target.Path is { } path
            ? FormatForPath(path, context)
            : context.FindContainer(target.Format!) is { CanMux: true } found ? found : throw new UnsupportedFormatException($"No registered container writes '{target.Format}'.");
        FileStream? file = target.Path is null ? null : new FileStream(target.Path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, async ? FileOptions.Asynchronous : FileOptions.None);
        Stream stream = file ?? target.Stream!;
        JobStream? sink = progress is not null || cancellationToken.CanBeCanceled ? new JobStream(stream) : null;
        IMuxer? muxer = null;

        // Asynchronous: the header the muxer writes as it is made is held, and awaited out with the first packets.
        HeldStream? held = async ? new HeldStream(sink ?? stream) : null;
        try
        {
            muxer = format.CreateMuxer(held ?? sink ?? stream, kept, demuxer.Info.Metadata, context, leaveOpen: true);
        }
        catch
        {
            await CloseOutput(target, file, deleteFile: true, async).ConfigureAwait(false);
            throw;
        }

        ProgressReporter? reporter = progress is null ? null : new ProgressReporter(progress, demuxer.Info.Duration, kept, input, inputLength, sink);
        long count = 0;
        // Synchronous calls go through no async method, so a synchronous job makes no state machine a packet (a class in a
        // debug build).
        ValueTask Write(IMuxer muxer, EncodedPacket packet)
        {
            if (async)
            {
                return WriteAsync(muxer, packet);
            }

            muxer.WritePacket(packet);
            Written(packet);
            return ValueTask.CompletedTask;
        }

        async ValueTask WriteAsync(IMuxer muxer, EncodedPacket packet)
        {
            await muxer.WritePacketAsync(packet, cancellationToken).ConfigureAwait(false);
            Written(packet);
        }

        void Written(EncodedPacket packet)
        {
            count++;
            if (packets is not null)
            {
                packets[packet.TrackNumber] = packets.GetValueOrDefault(packet.TrackNumber) + 1;
            }

            reporter?.Written(packet);
        }

        ValueTask Drain(IMuxer muxer, int number, IAudioDecoder decoder, IAudioEncoder encoder, IAudioFilter? filter)
        {
            while (decoder.TryReceive(out AudioFrame? frame))
            {
                using (frame)
                {
                    if (!TrimBeforeZero(frame))
                    {
                        continue;
                    }

                    if (filter is null)
                    {
                        encoder.Send(frame);
                        continue;
                    }

                    filter.Send(frame);
                }

                Filtered(filter, encoder);
            }

            return Encoded(muxer, number, encoder);
        }

        // The codec's priming delay (samples before time zero, such as AAC's in an MP4 edit list) is dropped, as AudioReader drops
        // it: the new encoder adds its own. False when the whole frame is priming.
        static bool TrimBeforeZero(AudioFrame frame)
        {
            if (frame.Timestamp >= MediaTime.Zero)
            {
                return true;
            }

            long skip = -frame.Timestamp.Rescale(new Rational(1, frame.SampleRate)).Ticks;
            if (skip >= frame.SampleCount)
            {
                return false;
            }

            frame.Trim((int)skip, frame.SampleCount - (int)skip);
            return true;
        }

        static void Filtered(IAudioFilter filter, IAudioEncoder encoder)
        {
            while (filter.TryReceive(out AudioFrame? filtered))
            {
                using (filtered)
                {
                    encoder.Send(filtered);
                }
            }
        }

        ValueTask Encoded(IMuxer muxer, int number, IAudioEncoder encoder)
        {
            if (async)
            {
                return EncodedAsync(muxer, number, encoder);
            }

            while (encoder.TryReceive(out EncodedPacket? packet))
            {
                using (packet)
                {
                    packet.TrackNumber = number;
                    muxer.WritePacket(packet);
                    Written(packet);
                }
            }

            return ValueTask.CompletedTask;
        }

        async ValueTask EncodedAsync(IMuxer muxer, int number, IAudioEncoder encoder)
        {
            while (encoder.TryReceive(out EncodedPacket? packet))
            {
                using (packet)
                {
                    packet.TrackNumber = number;
                    await WriteAsync(muxer, packet).ConfigureAwait(false);
                }
            }
        }

        try
        {
            reporter?.Start();
            if (held is not null)
            {
                await held.ReleaseAsync(cancellationToken).ConfigureAwait(false);
            }

            while ((async ? await demuxer.ReadPacketAsync(cancellationToken).ConfigureAwait(false) : demuxer.ReadPacket()) is { } packet)
            {
                using (packet)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!numbers.Contains(packet.TrackNumber))
                    {
                        continue;
                    }

                    if (recoded is not null && recoded.TryGetValue(packet.TrackNumber, out var pair))
                    {
                        pair.Decoder.Send(packet);
                        await Drain(muxer, packet.TrackNumber, pair.Decoder, pair.Encoder, pair.Filter).ConfigureAwait(false);
                    }
                    else
                    {
                        await Write(muxer, packet).ConfigureAwait(false);
                    }
                }
            }

            foreach ((int number, (IAudioDecoder decoder, IAudioEncoder encoder, IAudioFilter? filter)) in recoded ?? Empty)
            {
                cancellationToken.ThrowIfCancellationRequested();
                decoder.Flush();
                await Drain(muxer, number, decoder, encoder, filter).ConfigureAwait(false);
                if (filter is not null)
                {
                    filter.Flush();
                    Filtered(filter, encoder);
                }

                encoder.Flush();
                await Encoded(muxer, number, encoder).ConfigureAwait(false);
                if (muxer is ITrackUpdatable updatable)
                {
                    updatable.UpdateTrack(encoder.Track);
                }
            }

            if (async)
            {
                await muxer.FinishAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                muxer.Finish();
            }
        }
        catch (OperationCanceledException)
        {
            // Stop without finishing the file: the muxer's last writes fail at once, and a file the job created goes.
            sink?.Abandon();
            held?.Abandon();
            try
            {
                await Close(muxer, async).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (InvalidOperationException) when (async)
            {
                // A muxer whose asynchronous write was cancelled refuses to finish.
            }

            muxer = null;
            await CloseOutput(target, file, deleteFile: true, async).ConfigureAwait(false);
            throw;
        }
        finally
        {
            if (muxer is not null)
            {
                try
                {
                    await Close(muxer, async).ConfigureAwait(false);
                }
                finally
                {
                    await CloseOutput(target, file, deleteFile: false, async).ConfigureAwait(false);
                }
            }
        }

        reporter?.Finish();
        return count;
    }

    private static void CloseOutput(JobOutput target, FileStream? file, bool deleteFile)
    {
        ValueTask closed = CloseOutput(target, file, deleteFile, async: false);
        Debug.Assert(closed.IsCompleted, "A synchronous close completes at once.");
        closed.GetAwaiter().GetResult();
    }

    private static async ValueTask CloseOutput(JobOutput target, FileStream? file, bool deleteFile, bool async)
    {
        if (file is not null)
        {
            await Close(file, async).ConfigureAwait(false);
            if (deleteFile)
            {
                File.Delete(target.Path!);
            }
        }
    }

    /// <summary>Where a job writes: a file it creates, or a caller's stream in a named container.</summary>
    private readonly record struct JobOutput(string? Path, Stream? Stream, string? Format, bool LeaveOpen);

    internal static ContainerFormat FormatForPath(string path, MediaContext context)
    {
        string extension = Path.GetExtension(path);
        return extension.Length > 1 && context.FindContainer(extension) is { CanMux: true } format
            ? format
            : throw new UnsupportedFormatException($"No registered container writes '{extension}' files.");
    }

    /// <summary>Finds the container as <see cref="Detect"/> does, awaiting the header's bytes.</summary>
    private static async ValueTask<(ContainerFormat Format, Stream Input)> DetectAsync(Stream stream, MediaContext context, CancellationToken cancellationToken)
    {
        int needed = context.Containers.Count == 0 ? 0 : context.Containers.Max(f => f.SignatureLength);
        byte[] header = new byte[needed];
        Stream input = stream;
        int read;
        if (stream.CanSeek)
        {
            long start = stream.Position;
            read = await stream.ReadAtLeastAsync(header, needed, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            stream.Position = start;
        }
        else
        {
            read = await stream.ReadAtLeastAsync(header, needed, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            input = new ReplayStream(header.AsMemory(0, read), stream);
        }

        foreach (ContainerFormat format in context.Containers)
        {
            if (format.IsMatch(header.AsSpan(0, Math.Min(read, format.SignatureLength))))
            {
                return (format, input);
            }
        }

        throw new UnsupportedFormatException("No registered container matches the data.");
    }

    private static (ContainerFormat Format, Stream Input) Detect(Stream stream, MediaContext context)
    {
        int needed = context.Containers.Count == 0 ? 0 : context.Containers.Max(f => f.SignatureLength);
        byte[] header = new byte[needed];
        Stream input = stream;
        int read;
        if (stream.CanSeek)
        {
            long start = stream.Position;
            read = stream.ReadAtLeast(header, needed, throwOnEndOfStream: false);
            stream.Position = start;
        }
        else
        {
            read = stream.ReadAtLeast(header, needed, throwOnEndOfStream: false);
            input = new ReplayStream(header.AsMemory(0, read), stream);
        }

        foreach (ContainerFormat format in context.Containers)
        {
            if (format.IsMatch(header.AsSpan(0, Math.Min(read, format.SignatureLength))))
            {
                return (format, input);
            }
        }

        throw new UnsupportedFormatException("No registered container matches the data.");
    }
}
