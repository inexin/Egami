using System.Collections.Concurrent;
using System.Net;

using Egami.Video.Containers;
using Egami.Video.Tests.Containers;

using Server = Egami.Video.Tests.Containers.HlsHttpTests.Server;

namespace Egami.Video.Tests.Async;

/// <summary>
/// HLS and plain media over HTTP read asynchronously (<see cref="MediaFile.OpenDemuxerAsync(Uri, MediaContext?, CancellationToken)"/>,
/// <see cref="IDemuxer.ReadPacketAsync"/>, <see cref="IDemuxer.SeekAsync"/>): the packets of the synchronous reads, and no thread
/// blocked while a request, an <see cref="HlsFormat.Open"/> or <see cref="HlsFormat.Keys"/> callback, or a wait is pending.
/// </summary>
/// <remarks>
/// A <see cref="Gate"/> holds every request and callback until the test releases it, one at a time, from a thread of its own: the
/// release runs what awaited it inline, on that thread, until the code awaits again. A call that blocked a thread on a pending
/// request instead would keep its thread from returning, and the test fails on that.
/// </remarks>
public class AsyncHttpTests
{
    public static TheoryData<string> Fixtures => new() { "ts", "fmp4", "single-ts", "single-fmp4", "aes", "master", "packed-aac", "packed-mp3", "discontinuity" };

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void AsyncPacketsMatchSyncPacketsAndBlockNoThread(string fixture)
    {
        HlsTests.Reference reference = HlsTests.Reference.Read(fixture);
        Uri uri = Server.Uri(reference.Playlist);
        List<string> expected = SyncPackets(new Server(), uri, seekTo: null);
        Gate gate = new();
        Server server = new();
        IDemuxer demuxer = gate.Drive(() => MediaFile.OpenDemuxerAsync(uri, gate.Context(server), Cancel));
        try
        {
            Assert.Equal("HLS", demuxer.Info.FormatName);
            Assert.Equal(expected, ReadAll(gate, demuxer));
        }
        finally
        {
            demuxer.Dispose();
        }

        Assert.True(gate.Released > 1);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void AsyncSeeksMatchSyncSeeks(string fixture)
    {
        HlsTests.Reference reference = HlsTests.Reference.Read(fixture);
        Uri uri = Server.Uri(reference.Playlist);
        MediaTime half;
        using (IDemuxer probe = MediaFile.OpenDemuxer(uri, new Server().Context()))
        {
            half = MediaTime.FromSeconds((probe.Info.Duration ?? MediaTime.FromSeconds(2)).Seconds / 2);
        }

        List<string> expected = SyncPackets(new Server(), uri, half);
        Gate gate = new();
        using IDemuxer demuxer = gate.Drive(() => MediaFile.OpenDemuxerAsync(uri, gate.Context(new Server()), Cancel));
        gate.Drive(async () =>
        {
            await demuxer.SeekAsync(half, cancellationToken: Cancel);
            return true;
        });
        Assert.Equal(expected, ReadAll(gate, demuxer));
    }

    [Fact]
    public void TheGateCatchesAReadThatBlocksAThread()
    {
        // The check the tests above rely on: the synchronous read, run where an asynchronous one should be, is caught.
        Gate gate = new(TimeSpan.FromSeconds(2));
        using IDemuxer demuxer = gate.Drive(() => MediaFile.OpenDemuxerAsync(Server.Uri("ts/index.m3u8"), gate.Context(new Server()), Cancel));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
        {
            while (gate.Drive(() => Task.FromResult(demuxer.ReadPacket())) is { } packet)
            {
                packet.Dispose();
            }
        });
    }

    [Fact]
    public void ResolverCallbacksAreAwaited()
    {
        // HlsFormat.Open and Keys give tasks that complete only when the gate lets them: the reader awaits them.
        HlsTests.Reference reference = HlsTests.Reference.Read("aes");
        string folder = HlsTests.Folder;
        Gate gate = new();
        int keys = 0;
        HlsFormat format = new()
        {
            BaseUri = new Uri("https://cdn.test/" + reference.Playlist),
            Open = (request, cancellation) => gate.Hold<Stream>(() => File.OpenRead(Path.Combine(folder, request.Uri.AbsolutePath.TrimStart('/'))), cancellation),
            Keys = (uri, cancellation) => gate.Hold(() =>
            {
                keys++;
                return File.ReadAllBytes(Path.Combine(folder, uri.AbsolutePath.TrimStart('/')));
            }, cancellation),
        };
        MediaContext context = MediaContext.Default.WithContainer(format);

        // The sync read blocks a pool thread on each callback, which the gate releases.
        List<string> expected = gate.Drive(() => Task.Run(() =>
        {
            using IDemuxer sync = MediaFile.OpenDemuxer(File.OpenRead(Path.Combine(folder, reference.Playlist)), context, leaveOpen: false);
            return Describe(HlsTests.ReadAll(sync));
        }));

        int syncKeys = keys;
        keys = 0;
        using IDemuxer demuxer = gate.Drive(() => MediaFile.OpenDemuxerAsync(File.OpenRead(Path.Combine(folder, reference.Playlist)), context, leaveOpen: false, Cancel));
        Assert.Equal(expected, ReadAll(gate, demuxer));
        Assert.Equal(syncKeys, keys);
        Assert.Equal(1, keys);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("EVENT")]
    public void LiveAndEventPlaylistsMatchSync(string? type)
    {
        Server syncServer = new();
        syncServer.Live(published: 4, window: type is null ? 4 : 10, endList: true, type: type);
        List<string> expected = SyncPackets(syncServer, Server.Uri("live/live.m3u8"), seekTo: null);
        Gate gate = new();
        Server server = new();
        server.Live(published: 4, window: type is null ? 4 : 10, endList: true, type: type);
        using IDemuxer demuxer = gate.Drive(() => MediaFile.OpenDemuxerAsync(Server.Uri("live/live.m3u8"), gate.Context(server), Cancel));
        Assert.Equal(expected, ReadAll(gate, demuxer));
        Assert.Equal(syncServer.Clock.Waits, server.Clock.Waits);
        Assert.Equal(syncServer.Count("live/live.m3u8"), server.Count("live/live.m3u8"));
    }

    [Fact]
    public void RetriesMatchSync()
    {
        Server syncServer = Failing();
        List<string> expected = SyncPackets(syncServer, Server.Uri("ts/index.m3u8"), seekTo: null);
        Gate gate = new();
        Server server = Failing();
        using IDemuxer demuxer = gate.Drive(() => MediaFile.OpenDemuxerAsync(Server.Uri("ts/index.m3u8"), gate.Context(server), Cancel));
        Assert.Equal(expected, ReadAll(gate, demuxer));
        Assert.Equal(syncServer.Clock.Waits, server.Clock.Waits);
        Assert.Equal(3, server.Count("ts/seg1.ts"));

        static Server Failing()
        {
            Server server = new();
            server.Fail("ts/seg1.ts", 2, HttpStatusCode.ServiceUnavailable);
            server.Fail("ts/index.m3u8", 1, HttpStatusCode.GatewayTimeout);
            server.Cut("ts/seg2.ts", 1);
            return server;
        }
    }

    [Fact]
    public async Task ACancelDuringARetryWaitStopsAtOnce()
    {
        // The real clock: a retry waits 30 s, and the cancel ends that wait.
        Server server = new();
        server.Fail("ts/seg1.ts", 100, HttpStatusCode.ServiceUnavailable);
        HlsFormat format = new() { HttpClient = new HttpClient(server, disposeHandler: false), RetryDelay = TimeSpan.FromSeconds(30), MaxRetries = 3 };
        await using IDemuxer demuxer = await MediaFile.OpenDemuxerAsync(Server.Uri("ts/index.m3u8"), MediaContext.Default.WithContainer(format), Cancel);
        using CancellationTokenSource cancel = new();
        cancel.CancelAfter(TimeSpan.FromMilliseconds(200));
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            while (await demuxer.ReadPacketAsync(cancel.Token) is { } packet)
            {
                packet.Dispose();
            }
        });
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task ACancelDuringALiveReloadWaitStopsAtOnceAndReadingGoesOn()
    {
        // A live playlist with a 30 s target duration: after its segments the reader waits for the reload, and the cancel ends
        // that wait; the demuxer itself stays usable.
        Server server = new();
        server.Text("slow/live.m3u8", "#EXTM3U\n#EXT-X-TARGETDURATION:30\n#EXT-X-MEDIA-SEQUENCE:0\n#EXTINF:1.0,\n/ts/seg0.ts\n");
        HlsFormat format = new() { HttpClient = new HttpClient(server, disposeHandler: false) };
        await using IDemuxer demuxer = await MediaFile.OpenDemuxerAsync(Server.Uri("slow/live.m3u8"), MediaContext.Default.WithContainer(format), Cancel);
        using CancellationTokenSource cancel = new();
        int packets = 0;
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            while (await demuxer.ReadPacketAsync(cancel.Token) is { } packet)
            {
                packet.Dispose();
                if (++packets == 1)
                {
                    cancel.CancelAfter(TimeSpan.FromMilliseconds(300));
                }
            }
        });
        Assert.True(packets > 0);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");

        // A call with a token of its own after the cancelled one still reads (and is cancelled in turn).
        using CancellationTokenSource again = new(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await demuxer.ReadPacketAsync(again.Token));
    }

    [Fact]
    public async Task TheTokenOfAStreamOpenStopsTheDemuxersLaterReloads()
    {
        // MediaFile.OpenDemuxerAsync(Stream): the open's token also cancels the later requests and live reload waits, as the
        // Uri overload's does, though the reads pass no token of their own.
        Server server = new();
        const string Live = "#EXTM3U\n#EXT-X-TARGETDURATION:30\n#EXT-X-MEDIA-SEQUENCE:0\n#EXTINF:1.0,\n/ts/seg0.ts\n";
        server.Text("slow/live.m3u8", Live);
        HlsFormat format = new() { HttpClient = new HttpClient(server, disposeHandler: false), BaseUri = Server.Uri("slow/live.m3u8") };
        using CancellationTokenSource open = new();
        await using IDemuxer demuxer = await MediaFile.OpenDemuxerAsync(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Live)), MediaContext.Default.WithContainer(format), leaveOpen: false, open.Token);
        int packets = 0;
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            while (await demuxer.ReadPacketAsync(Cancel) is { } packet)
            {
                packet.Dispose();
                if (++packets == 1)
                {
                    open.CancelAfter(TimeSpan.FromMilliseconds(300));
                }
            }
        });
        Assert.True(packets > 0);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
    }

    [Fact]
    public async Task AStalledPlaylistStreamCanBeCancelled()
    {
        // The playlist's first bytes arrive, then the stream stalls: the token cancels the read of the rest.
        foreach (bool demuxer in (bool[])[true, false])
        {
            using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(300));
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            Stream stalled = new StalledStream(System.Text.Encoding.UTF8.GetBytes("#EXTM3U\n#EXT-X-TARGETDURATION:1\n" + new string('#', 6000) + "\n"));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                if (demuxer)
                {
                    await using IDemuxer opened = await MediaFile.OpenDemuxerAsync(stalled, leaveOpen: false, cancellationToken: cancel.Token);
                }
                else
                {
                    await MediaFile.ProbeAsync(stalled, cancellationToken: cancel.Token);
                }
            });
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
        }
    }

    public static TheoryData<string, bool> FailedStreamOpens => new()
    {
        { "cancelled", false }, { "cancelled", true },
        { "cancelled-after-detect", false }, { "cancelled-after-detect", true },
        { "not-media", false }, { "not-media", true },
        { "corrupt", false }, { "corrupt", true },
        { "corrupt-hls", false }, { "corrupt-hls", true },
    };

    [Theory]
    [MemberData(nameof(FailedStreamOpens))]
    public async Task AFailedStreamOpenClosesTheStreamUnlessLeftOpen(string kind, bool leaveOpen)
    {
        byte[] mkv = File.ReadAllBytes(Path.Combine(Corpus.Directory, "mkv-mjpeg-pcm.mkv"));
        byte[] data = kind switch
        {
            "not-media" => System.Text.Encoding.ASCII.GetBytes(new string('x', 10_000)),
            "corrupt" => [.. mkv.AsSpan(0, 64), .. Enumerable.Repeat((byte)0xFF, 4000)],
            "corrupt-hls" => System.Text.Encoding.ASCII.GetBytes("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=x\n"),
            _ => mkv,
        };
        using CancellationTokenSource cancel = new();
        if (kind == "cancelled")
        {
            await cancel.CancelAsync();
        }

        foreach (bool file in (bool[])[false, true])
        {
            string path = Path.Combine(Path.GetTempPath(), "egami-open-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(path, data);
            try
            {
                // The token is cancelled by detection's read, so it stops the open after the container is found.
                Stream stream = kind == "cancelled-after-detect"
                    ? new CancellingStream(data, cancel)
                    : file ? File.OpenRead(path) : new MemoryStream(data);
                await Assert.ThrowsAnyAsync<Exception>(async () =>
                {
                    await using IDemuxer demuxer = await MediaFile.OpenDemuxerAsync(stream, leaveOpen: leaveOpen, cancellationToken: cancel.Token);
                });
                Assert.Equal(leaveOpen, stream.CanRead);
                await stream.DisposeAsync();
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void ACancelledSegmentRequestIsMadeAgainByTheNextRead()
    {
        Uri uri = Server.Uri("ts/index.m3u8");
        List<string> expected = SyncPackets(new Server(), uri, seekTo: null);
        Gate gate = new();
        using IDemuxer demuxer = gate.Drive(() => MediaFile.OpenDemuxerAsync(uri, gate.Context(new Server()), Cancel));
        List<string> packets = [];
        int cancels = 0;
        while (true)
        {
            using CancellationTokenSource cancel = new();
            Task<EncodedPacket?> read = gate.Start(() => demuxer.ReadPacketAsync(cancel.Token).AsTask());
            if (!read.IsCompleted && gate.Waiting && cancels < 3)
            {
                // A request is pending: cancel it, and read again.
                cancels++;
                gate.Run(cancel.Cancel);
                Assert.True(read.IsCompleted);
                Assert.ThrowsAny<OperationCanceledException>(() => read.GetAwaiter().GetResult());
                gate.Drop();
                continue;
            }

            EncodedPacket? packet = gate.Finish(read);
            if (packet is null)
            {
                break;
            }

            using (packet)
            {
                packets.Add(Describe(packet));
            }
        }

        Assert.Equal(3, cancels);
        Assert.Equal(expected, packets);
    }

    [Fact]
    public async Task SyncAndAsyncReadsMayAlternate()
    {
        Uri uri = Server.Uri("master/master.m3u8");
        List<string> expected = SyncPackets(new Server(), uri, seekTo: null);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(uri, new Server().Context());
        List<string> packets = [];
        for (int i = 0; ; i++)
        {
            using EncodedPacket? packet = i % 3 == 0 ? await demuxer.ReadPacketAsync(Cancel) : demuxer.ReadPacket();
            if (packet is null)
            {
                break;
            }

            packets.Add(Describe(packet));
        }

        Assert.Equal(expected, packets);
    }

    [Fact]
    public void PlainMediaFilesReadAsyncOverHttpBlockNoThread()
    {
        string file = Path.Combine(Corpus.Directory, "mkv-mjpeg-pcm.mkv");
        Server syncServer = new();
        syncServer.File("clip.mkv", file);
        List<string> expected = SyncPackets(syncServer, Server.Uri("clip.mkv"), seekTo: null);
        Gate gate = new();
        Server server = new();
        server.File("clip.mkv", file);
        using IDemuxer demuxer = gate.Drive(() => MediaFile.OpenDemuxerAsync(Server.Uri("clip.mkv"), gate.Context(server), Cancel));
        Assert.Equal("Matroska", demuxer.Info.FormatName);
        Assert.Equal(expected, ReadAll(gate, demuxer));
    }

    [Fact]
    public async Task VideoReaderOpenAsyncOverHttpGivesTheSyncFrames()
    {
        string file = Path.Combine(Corpus.Directory, "mkv-mjpeg-pcm.mkv");
        Server server = new();
        server.File("clip.mkv", file);
        List<string> expected = [];
        using (VideoReader reader = VideoReader.Open(Server.Uri("clip.mkv"), context: server.Context()))
        {
            while (reader.ReadFrame() is { } frame)
            {
                using (frame)
                {
                    expected.Add(AsyncReaderTests.Describe(frame));
                }
            }
        }

        List<string> frames = [];
        await using (VideoReader reader = await VideoReader.OpenAsync(Server.Uri("clip.mkv"), context: server.Context(), cancellationToken: Cancel))
        {
            await foreach (YuvVideoFrame frame in reader.ReadFramesAsync(Cancel))
            {
                using (frame)
                {
                    frames.Add(AsyncReaderTests.Describe(frame));
                }
            }
        }

        Assert.NotEmpty(expected);
        Assert.Equal(expected, frames);
        MediaInfo info = await MediaFile.ProbeAsync(Server.Uri("ts/index.m3u8"), server.Context(), Cancel);
        Assert.Equal("HLS", info.FormatName);
    }

    [Theory]
    [InlineData("master/master.m3u8")]
    [InlineData("clip.mkv")]
    public async Task RemuxAsyncOfAUriMatchesRemux(string path)
    {
        Server server = new();
        server.File("clip.mkv", Path.Combine(Corpus.Directory, "mkv-mjpeg-pcm.mkv"));
        MemoryStream sync = new();
        using (Stream input = MediaFile.OpenRead(Server.Uri(path), server.Context(), Cancel))
        {
            MediaFile.Remux(input, sync, "mkv", context: server.Context(), leaveOpen: true, cancellationToken: Cancel);
        }

        MemoryStream async = new();
        Stream remote = await MediaFile.OpenReadAsync(Server.Uri(path), server.Context(), Cancel);
        await MediaFile.RemuxAsync(remote, async, "mkv", context: server.Context(), leaveOpen: true, cancellationToken: Cancel);
        Assert.True(sync.Length > 0);
        Assert.True(sync.ToArray().AsSpan().SequenceEqual(async.ToArray()));
    }

    private static List<string> SyncPackets(Server server, Uri uri, MediaTime? seekTo)
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(uri, server.Context());
        if (seekTo is { } time)
        {
            demuxer.Seek(time);
        }

        return Describe(HlsTests.ReadAll(demuxer));
    }

    private static List<string> ReadAll(Gate gate, IDemuxer demuxer)
    {
        List<string> packets = [];
        while (gate.Drive(() => demuxer.ReadPacketAsync(Cancel).AsTask()) is { } packet)
        {
            using (packet)
            {
                packets.Add(Describe(packet));
            }
        }

        return packets;
    }

    private static List<string> Describe(List<EncodedPacket> packets)
    {
        List<string> described = [.. packets.Select(Describe)];
        HlsTests.Dispose(packets);
        return described;
    }

    private static string Describe(EncodedPacket p) =>
        $"{p.TrackNumber} {p.Timestamp} {p.DecodeTimestamp} {p.Duration} {p.IsKeyframe} {p.Data.Length} {HashOf(p.Data.Span)}";

    private static int HashOf(ReadOnlySpan<byte> data)
    {
        HashCode hash = new();
        hash.AddBytes(data);
        return hash.ToHashCode();
    }

    /// <summary>
    /// Holds requests and callbacks until the test releases them, each from a thread of its own with a time limit, so a call
    /// that blocked a thread on one would be caught.
    /// </summary>
    internal sealed class Gate(TimeSpan? limit = null) : DelegatingHandler
    {
        private readonly TimeSpan _limit = limit ?? TimeSpan.FromSeconds(20);
        private readonly BlockingCollection<Action> _pending = [];
        private Action? _next;

        /// <summary>Gets how many requests and callbacks were released.</summary>
        public int Released { get; private set; }

        /// <summary>Gets whether a request or callback is waiting.</summary>
        public bool Waiting => _next is not null || _pending.TryTake(out _next);

        public MediaContext Context(Server server)
        {
            InnerHandler = server;
            HlsFormat format = new()
            {
                HttpClient = new HttpClient(this, disposeHandler: false),
                Clock = server.Clock,
            };
            return MediaContext.Default.WithContainer(format);
        }

        /// <summary>A task that completes with <paramref name="make"/>'s value when the gate lets it.</summary>
        public Task<T> Hold<T>(Func<T> make, CancellationToken cancellation)
        {
            TaskCompletionSource<T> done = new();
            CancellationTokenRegistration stop = cancellation.Register(() => done.TrySetCanceled(cancellation));
            _pending.Add(
                () =>
                {
                    stop.Dispose();
                    try
                    {
                        done.TrySetResult(make());
                    }
                    catch (Exception e)
                    {
                        done.TrySetException(e);
                    }
                },
                CancellationToken.None);
            return done.Task;
        }

        /// <summary>Starts a call on a thread of its own, which must return before the time limit.</summary>
        public Task<T> Start<T>(Func<Task<T>> call)
        {
            Task<T>? task = null;
            Run(() => task = call());
            return task!;
        }

        /// <summary>Releases what is held, one at a time, until <paramref name="task"/> completes.</summary>
        public T Finish<T>(Task<T> task)
        {
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                if (_next is not null || _pending.TryTake(out _next, 10))
                {
                    Action release = _next!;
                    _next = null;
                    Released++;
                    Run(release);
                }
                else if (clock.Elapsed > _limit)
                {
                    Assert.Fail("The call neither completed nor made a request.");
                }
            }

            return task.GetAwaiter().GetResult();
        }

        public T Drive<T>(Func<Task<T>> call) => Finish(Start(call));

        /// <summary>Forgets a held request whose caller was cancelled.</summary>
        public void Drop() => _next = null;

        /// <summary>Runs an action on a thread of its own: what it completes runs on that thread until it awaits again.</summary>
        public void Run(Action action)
        {
            Exception? failure = null;
            Thread thread = new(() =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            })
            { IsBackground = true };
            thread.Start();
            if (!thread.Join(_limit))
            {
                // Something blocked the thread on a held request: let everything through and fail.
                while (_pending.TryTake(out Action? held))
                {
                    held();
                }

                Assert.Fail("A thread was blocked while a request or callback was pending.");
            }

            if (failure is not null)
            {
                throw new AggregateException(failure);
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Hold(() => base.SendAsync(request, cancellationToken).GetAwaiter().GetResult(), cancellationToken);
    }

    /// <summary>A network-like stream that gives its bytes, then waits until the read is cancelled.</summary>
    private sealed class StalledStream(byte[] head) : Stream
    {
        private int _at;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("A synchronous read.");

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_at < head.Length)
            {
                int n = Math.Min(buffer.Length, head.Length - _at);
                head.AsMemory(_at, n).CopyTo(buffer);
                _at += n;
                return n;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A memory stream whose first asynchronous read cancels a token after it has read.</summary>
    private sealed class CancellingStream(byte[] data, CancellationTokenSource cancel) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await base.ReadAsync(buffer, cancellationToken);
            await cancel.CancelAsync();
            return read;
        }
    }
}
