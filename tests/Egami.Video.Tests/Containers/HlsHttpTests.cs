using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Egami.Video.Containers;
using Egami.Video.Containers.Hls;

namespace Egami.Video.Tests.Containers;

/// <summary>
/// The HLS reader over HTTP, against an in-process server (an <see cref="HttpMessageHandler"/>, so no port is opened) that
/// serves the fixtures of tools/video/make-hls-fixtures.py, with byte ranges, failures, redirects and a live playlist whose
/// window slides as a test clock runs.
/// </summary>
public class HlsHttpTests
{
    private static readonly string Folder = HlsTests.Folder;

    public static TheoryData<string> Fixtures => new() { "ts", "fmp4", "single-ts", "single-fmp4", "aes", "master" };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void PacketsMatchFfprobeOverHttp(string fixture)
    {
        HlsTests.Reference reference = HlsTests.Reference.Read(fixture);
        Server server = new();
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Server.Uri(reference.Playlist), server.Context());
        Assert.Equal("HLS", demuxer.Info.FormatName);
        Assert.True(demuxer.CanSeek);
        reference.Check(demuxer.Tracks, HlsTests.ReadAll(demuxer), exactTimes: true);
        if (fixture.StartsWith("single", StringComparison.Ordinal))
        {
            Assert.True(server.Ranges > 0);
        }

        if (fixture == "aes")
        {
            // The key is fetched once, over HTTP like the segments.
            Assert.Equal(1, server.Count("aes/key.bin"));
        }
    }

    [Fact]
    public void ServerThatIgnoresRangesStillWorks()
    {
        HlsTests.Reference reference = HlsTests.Reference.Read("single-ts");
        Server server = new() { IgnoreRanges = true };
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Server.Uri(reference.Playlist), server.Context());
        reference.Check(demuxer.Tracks, HlsTests.ReadAll(demuxer), exactTimes: true);
    }

    [Fact]
    public void TransientFailuresAreRetried()
    {
        Server server = new();
        server.Fail("ts/seg1.ts", 2, HttpStatusCode.ServiceUnavailable);
        server.Fail("ts/index.m3u8", 1, HttpStatusCode.GatewayTimeout);
        server.Cut("ts/seg2.ts", 1);
        List<MediaWarning> warnings = [];
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Server.Uri("ts/index.m3u8"), server.Context(warnings));
        HlsTests.Reference.Read("ts").Check(demuxer.Tracks, HlsTests.ReadAll(demuxer), exactTimes: true);
        Assert.Empty(warnings);
        Assert.Equal(3, server.Count("ts/seg1.ts"));
        Assert.Equal(2, server.Count("ts/seg2.ts"));
        Assert.Equal(2, server.Count("ts/index.m3u8"));

        // Each retry waits twice as long as the one before.
        Assert.Equal([TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(500)], server.Clock.Waits);
    }

    [Fact]
    public void FailuresThatLastSkipTheSegment()
    {
        Server server = new();
        server.Fail("ts/seg1.ts", 100, HttpStatusCode.ServiceUnavailable);
        server.Fail("ts/seg2.ts", 100, HttpStatusCode.NotFound);
        List<MediaWarning> warnings = [];
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Server.Uri("ts/index.m3u8"), server.Context(warnings, new HlsFormat { MaxRetries = 2 }));
        List<EncodedPacket> packets = HlsTests.ReadAll(demuxer);
        Assert.NotEmpty(packets);
        HlsTests.Dispose(packets);
        Assert.Equal(3, server.Count("ts/seg1.ts"));

        // A 404 is not retried.
        Assert.Equal(1, server.Count("ts/seg2.ts"));
        Assert.Equal(["hls-segment-missing", "hls-segment-missing"], warnings.Select(w => w.Code));
        Assert.Contains("503", warnings[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PlaylistErrorsThrow()
    {
        Server server = new();
        server.Fail("ts/index.m3u8", 100, HttpStatusCode.Forbidden);
        HttpRequestException e = Assert.Throws<HttpRequestException>(() => MediaFile.OpenDemuxer(Server.Uri("ts/index.m3u8"), server.Context()));
        Assert.Equal(HttpStatusCode.Forbidden, e.StatusCode);
    }

    [Fact]
    public void RelativeUrisFollowTheRedirect()
    {
        Server server = new();
        server.Redirect("old/place.m3u8", "ts/index.m3u8");
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Server.Uri("old/place.m3u8"), server.Context());
        HlsTests.Reference.Read("ts").Check(demuxer.Tracks, HlsTests.ReadAll(demuxer), exactTimes: true);
        Assert.Equal(1, server.Count("ts/seg0.ts"));
    }

    [Fact]
    public void NetworkPlaylistsNeverReachLocalFiles()
    {
        Server server = new();
        string local = new Uri(Path.GetFullPath(Path.Combine(Folder, "ts", "seg0.ts"))).ToString();
        server.Text("evil/index.m3u8", $"#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXTINF:1,\n{local}\n#EXT-X-ENDLIST\n");
        NotSupportedException e = Assert.Throws<NotSupportedException>(() => MediaFile.OpenDemuxer(Server.Uri("evil/index.m3u8"), server.Context()));
        Assert.Contains("local file", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PlainMediaFilesOpenOverHttp()
    {
        Server server = new();
        server.File("clip.mkv", Path.Combine(Corpus.Directory, "mkv-metadata.mkv"));
        MediaInfo info = MediaFile.Probe(Server.Uri("clip.mkv"), server.Context());
        MediaInfo local = MediaFile.Probe(Path.Combine(Corpus.Directory, "mkv-metadata.mkv"));
        Assert.Equal(local.FormatName, info.FormatName);
        Assert.Equal(local.Tracks.Count, info.Tracks.Count);
    }

    [Fact]
    public void OtherSchemesAreRefused()
    {
        Assert.Throws<NotSupportedException>(() => MediaFile.OpenDemuxer(new Uri("ftp://example.com/a.m3u8")));
        Assert.Throws<NotSupportedException>(() => MediaFile.OpenDemuxer(new Uri("a.m3u8", UriKind.Relative)));
    }

    [Fact]
    public void FileUrisOpenAsFiles()
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new Uri(Path.GetFullPath(Path.Combine(Folder, "ts", "index.m3u8"))));
        HlsTests.Reference.Read("ts").Check(demuxer.Tracks, HlsTests.ReadAll(demuxer), exactTimes: true);
    }

    [Fact]
    public void AudioReaderOpensAUri()
    {
        // VideoReader's Uri overloads are tested with H.264 in Egami.Video.H264.Tests.
        Server server = new();
        using AudioReader audio = AudioReader.Open(Server.Uri("ts/index.m3u8"), context: server.Context());
        Assert.Equal(48000, audio.Track.SampleRate);
        int frames = 0;
        while (audio.ReadFrame() is { } frame)
        {
            frame.Dispose();
            frames++;
        }

        Assert.True(frames > 100);
    }

    [Fact]
    public async Task CancelledOpensThrow()
    {
        Server server = new();
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MediaFile.OpenDemuxerAsync(Server.Uri("ts/index.m3u8"), server.Context(), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MediaFile.ProbeAsync(Server.Uri("ts/index.m3u8"), server.Context(), cts.Token));
    }

    [Fact]
    public void LivePlaylistIsReloadedAsItsWindowSlides()
    {
        Server server = new();
        server.Live(published: 4, window: 4, endList: true);
        List<MediaWarning> warnings = [];
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Server.Uri("live/live.m3u8"), server.Context(warnings));
        Assert.False(demuxer.CanSeek);
        Assert.Null(demuxer.Info.Duration);
        Assert.Equal("LIVE", demuxer.Info.Tags["hls_playlist_type"]);
        List<EncodedPacket> packets = HlsTests.ReadAll(demuxer);

        // Three segments before the end of the first window (seg1), then every segment published after it, once each.
        Assert.Equal(Enumerable.Range(1, 9).Select(i => $"live/seg{i}.ts"), server.Segments);
        Expect(1, 9, packets);
        Assert.Empty(warnings);

        // A reload a target duration (1 s) after the one before, until EXT-X-ENDLIST.
        Assert.Equal(7, server.Count("live/live.m3u8"));
        Assert.All(server.Clock.Waits, w => Assert.Equal(TimeSpan.FromSeconds(1), w));
    }

    [Fact]
    public void LivePlaylistThatStopsGrowingEnds()
    {
        Server server = new();
        server.Live(published: 4, window: 4, endList: false);
        List<MediaWarning> warnings = [];
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Server.Uri("live/live.m3u8"), server.Context(warnings, new HlsFormat { MaxStalledReloads = 3 }));
        List<EncodedPacket> packets = HlsTests.ReadAll(demuxer);
        Expect(1, 9, packets);
        Assert.Equal(["hls-live-stalled"], warnings.Select(w => w.Code));

        // A target duration after the reload that brought the last segment, then half of it after each that brought none.
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(0.5)], server.Clock.Waits.TakeLast(4));
    }

    [Fact]
    public void LiveReaderThatFallsBehindSkipsAhead()
    {
        Server server = new() { Speed = 3 };
        server.Live(published: 4, window: 2, endList: true);
        List<MediaWarning> warnings = [];
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Server.Uri("live/live.m3u8"), server.Context(warnings));
        List<EncodedPacket> packets = HlsTests.ReadAll(demuxer);
        HlsTests.Dispose(packets);
        Assert.Contains("hls-live-behind", warnings.Select(w => w.Code));
        Assert.Equal("live/seg9.ts", server.Segments[^1]);
    }

    [Fact]
    public void LiveStartHonoursExtXStart()
    {
        Server server = new();
        server.Live(published: 6, window: 6, endList: true, start: "#EXT-X-START:TIME-OFFSET=-4.5");
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Server.Uri("live/live.m3u8"), server.Context());
        HlsTests.Dispose(HlsTests.ReadAll(demuxer));

        // 4.5 s before the end of six one-second segments is in the second.
        Assert.Equal("live/seg1.ts", server.Segments[0]);
    }

    [Fact]
    public void GrowingEventPlaylistIsReadFromItsStart()
    {
        Server server = new();
        server.Live(published: 3, window: 10, endList: true, type: "EVENT");
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Server.Uri("live/live.m3u8"), server.Context());
        Assert.True(demuxer.CanSeek);
        Assert.Equal("EVENT", demuxer.Info.Tags["hls_playlist_type"]);
        Expect(0, 10, HlsTests.ReadAll(demuxer));
    }

    [Fact]
    public async Task CancelStopsALiveWait()
    {
        Server server = new();
        server.Live(published: 4, window: 4, endList: true);
        using CancellationTokenSource cts = new();
        server.Clock.OnWait = cts.Cancel;
        using IDemuxer demuxer = await MediaFile.OpenDemuxerAsync(Server.Uri("live/live.m3u8"), server.Context(), cts.Token);
        List<EncodedPacket> read = [];
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            while (demuxer.ReadPacket() is { } packet)
            {
                read.Add(packet);
            }
        });
        Assert.NotEmpty(read);
        HlsTests.Dispose(read);
    }

    [Fact]
    public void DisposeStopsALiveWait()
    {
        Server server = new();
        server.Live(published: 4, window: 4, endList: true);
        IDemuxer demuxer = MediaFile.OpenDemuxer(Server.Uri("live/live.m3u8"), server.Context());
        server.Clock.OnWait = demuxer.Dispose;
        Assert.ThrowsAny<OperationCanceledException>(() => HlsTests.Dispose(HlsTests.ReadAll(demuxer)));
    }

    /// <summary>Checks the packets against a local read of the live fixture's segments <paramref name="first"/> to <paramref name="last"/>.</summary>
    private static void Expect(int first, int last, List<EncodedPacket> packets)
    {
        string folder = Path.Combine(Path.GetTempPath(), "egami-hls-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            StringBuilder playlist = new("#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXT-X-PLAYLIST-TYPE:VOD\n");
            playlist.Append(System.Globalization.CultureInfo.InvariantCulture, $"#EXT-X-MEDIA-SEQUENCE:{first}\n");
            for (int i = first; i <= last; i++)
            {
                playlist.Append(System.Globalization.CultureInfo.InvariantCulture, $"#EXTINF:1.0,\n{new Uri(Path.GetFullPath(Path.Combine(Folder, "live", $"seg{i}.ts")))}\n");
            }

            playlist.Append("#EXT-X-ENDLIST\n");
            File.WriteAllText(Path.Combine(folder, "index.m3u8"), playlist.ToString());
            using IDemuxer local = MediaFile.OpenDemuxer(Path.Combine(folder, "index.m3u8"));
            List<EncodedPacket> expected = HlsTests.ReadAll(local);
            Assert.Equal(expected.Count, packets.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i].TrackNumber, packets[i].TrackNumber);
                Assert.Equal(expected[i].Timestamp, packets[i].Timestamp);
                Assert.Equal(expected[i].DecodeTimestamp, packets[i].DecodeTimestamp);
                Assert.True(expected[i].Data.Span.SequenceEqual(packets[i].Data.Span));
            }

            HlsTests.Dispose(expected);
            HlsTests.Dispose(packets);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A clock that moves only when the reader waits, recording each wait.</summary>
    internal sealed class TestClock : HlsClock
    {
        private TimeSpan _now;

        public List<TimeSpan> Waits { get; } = [];

        public Action? OnWait { get; set; }

        public override TimeSpan Now => _now;

        public override void Wait(TimeSpan time, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            Waits.Add(time);
            OnWait?.Invoke();
            if (time > TimeSpan.Zero)
            {
                _now += time;
            }

            cancellation.ThrowIfCancellationRequested();
        }

        public override ValueTask WaitAsync(TimeSpan time, CancellationToken cancellation)
        {
            Wait(time, cancellation);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Serves the HLS fixtures at https://media.test/, answering Range requests with 206 unless told not to, and the failures,
    /// redirects and live playlist a test sets up.
    /// </summary>
    internal sealed class Server : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, int> _counts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (int Left, HttpStatusCode Status)> _failures = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _cuts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _redirects = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
        private Func<string>? _live;

        public TestClock Clock { get; } = new();

        public bool IgnoreRanges { get; init; }

        /// <summary>Gets how many segments the live playlist publishes a second.</summary>
        public int Speed { get; init; } = 1;

        public int Ranges { get; private set; }

        /// <summary>Gets the segments requested, in order.</summary>
        public List<string> Segments { get; } = [];

        public static Uri Uri(string path) => new($"https://media.test/{path}");

        public int Count(string path) => _counts.GetValueOrDefault(path);

        public MediaContext Context(List<MediaWarning>? warnings = null, HlsFormat? options = null)
        {
            HlsFormat format = new()
            {
                HttpClient = new HttpClient(this, disposeHandler: false),
                Clock = Clock,
                MaxRetries = options?.MaxRetries ?? 3,
                MaxStalledReloads = options?.MaxStalledReloads ?? 15,
            };
            return MediaContext.Default.WithContainer(format) with { Warnings = warnings is null ? null : warnings.Add };
        }

        public void Fail(string path, int times, HttpStatusCode status) => _failures[path] = (times, status);

        /// <summary>Sends the first half of the body only, <paramref name="times"/> times.</summary>
        public void Cut(string path, int times) => _cuts[path] = times;

        public void Redirect(string from, string to) => _redirects[from] = to;

        public void Text(string path, string text) => _texts[path] = text;

        public void File(string path, string file) => _files[path] = file;

        /// <summary>
        /// Serves live/live.m3u8: the live fixture's segments, <paramref name="published"/> of them at first and
        /// <see cref="Speed"/> more each second of the clock, the last <paramref name="window"/> listed, and EXT-X-ENDLIST once
        /// all ten are out if <paramref name="endList"/>.
        /// </summary>
        public void Live(int published, int window, bool endList, string? type = null, string? start = null)
        {
            _live = () =>
            {
                int count = Math.Min(10, published + (int)(Clock.Now.TotalSeconds * Speed));
                int first = Math.Max(0, count - window);
                StringBuilder text = new("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:1\n");
                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"#EXT-X-MEDIA-SEQUENCE:{first}\n");
                if (type is not null)
                {
                    text.Append(System.Globalization.CultureInfo.InvariantCulture, $"#EXT-X-PLAYLIST-TYPE:{type}\n");
                }

                if (start is not null)
                {
                    text.Append(start).Append('\n');
                }

                for (int i = first; i < count; i++)
                {
                    text.Append(System.Globalization.CultureInfo.InvariantCulture, $"#EXTINF:1.000000,\nseg{i}.ts\n");
                }

                if (endList && count == 10)
                {
                    text.Append("#EXT-X-ENDLIST\n");
                }

                return text.ToString();
            };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = request.RequestUri!.AbsolutePath.TrimStart('/');
            _counts.AddOrUpdate(path, 1, (_, n) => n + 1);
            HttpResponseMessage response = new(HttpStatusCode.OK) { RequestMessage = request };
            if (_failures.TryGetValue(path, out (int Left, HttpStatusCode Status) failure) && failure.Left > 0)
            {
                _failures[path] = (failure.Left - 1, failure.Status);
                response.StatusCode = failure.Status;
                return Task.FromResult(response);
            }

            if (_redirects.TryGetValue(path, out string? to))
            {
                // As HttpClientHandler leaves it after following a redirect: the response of the new URI, naming it.
                response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, Uri(to));
                path = to;
            }

            byte[]? body = null;
            if (_live is not null && path == "live/live.m3u8")
            {
                body = Encoding.UTF8.GetBytes(_live());
            }
            else if (_texts.TryGetValue(path, out string? text))
            {
                body = Encoding.UTF8.GetBytes(text);
            }
            else if (_files.TryGetValue(path, out string? file))
            {
                body = System.IO.File.ReadAllBytes(file);
            }
            else
            {
                string local = Path.Combine(Folder, path.Replace('/', Path.DirectorySeparatorChar));
                if (System.IO.File.Exists(local))
                {
                    body = System.IO.File.ReadAllBytes(local);
                }
            }

            if (body is null)
            {
                response.StatusCode = HttpStatusCode.NotFound;
                return Task.FromResult(response);
            }

            if (path.EndsWith(".ts", StringComparison.Ordinal) || path.EndsWith(".m4s", StringComparison.Ordinal))
            {
                lock (Segments)
                {
                    Segments.Add(path);
                }
            }

            if (request.Headers.Range is { Ranges.Count: 1 } range && !IgnoreRanges)
            {
                Ranges++;
                RangeItemHeaderValue item = range.Ranges.First();
                long from = item.From ?? 0;
                long to2 = Math.Min(item.To ?? body.Length - 1, body.Length - 1);
                response.StatusCode = HttpStatusCode.PartialContent;
                response.Content = new ByteArrayContent(body, (int)from, (int)(to2 - from + 1));
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to2, body.Length);
                return Task.FromResult(response);
            }

            if (_cuts.TryGetValue(path, out int cuts) && cuts > 0)
            {
                _cuts[path] = cuts - 1;
                response.Content = new CutContent(body);
                return Task.FromResult(response);
            }

            response.Content = new ByteArrayContent(body);
            return Task.FromResult(response);
        }

        /// <summary>A body that claims its whole length and ends halfway, as a dropped connection does.</summary>
        private sealed class CutContent(byte[] body) : HttpContent
        {
            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(body, 0, body.Length / 2);

            protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new MemoryStream(body, 0, body.Length / 2));

            protected override Stream CreateContentReadStream(CancellationToken cancellationToken) => new MemoryStream(body, 0, body.Length / 2);

            protected override bool TryComputeLength(out long length)
            {
                length = body.Length;
                return true;
            }
        }
    }
}
