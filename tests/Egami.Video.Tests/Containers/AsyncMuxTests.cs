using Egami.Video.Containers;
using Egami.Video.Containers.Mp4;

namespace Egami.Video.Tests.Containers;

/// <summary>
/// <see cref="IMuxer.WritePacketAsync"/> and <see cref="IMuxer.FinishAsync"/>: the same bytes as the synchronous calls, from
/// every container Egami writes, on seekable and forward-only outputs and on an output that takes its writes slowly, with no
/// synchronous call on the output once the muxer is made.
/// </summary>
public class AsyncMuxTests
{
    private static readonly Dictionary<string, (string Source, Func<ContainerFormat> Format)> Containers = new()
    {
        ["mkv"] = ("mkv-mjpeg-pcm.mkv", () => MatroskaFormat.Instance),
        ["mkv-metadata"] = ("mkv-metadata.mkv", () => MatroskaFormat.Instance),
        ["webm"] = ("webm-vp8-opus.webm", () => MatroskaFormat.WebM),
        ["mp4"] = ("mp4/mp4-h264-aac.mp4", () => Mp4Format.Instance),
        ["mp4-chapters"] = ("mp4/mp4box-chapqt.mp4", () => Mp4Format.Instance),
        ["mp4-moov-end"] = ("mp4/mp4-h264-aac.mp4", () => new Mp4Format { MoovAtEnd = true }),
        ["mp4-temporary-file"] = ("mp4/mp4-metadata.mp4", () => new Mp4Format { NonSeekable = Mp4NonSeekableLayout.TempFile }),
        ["mp4-fragments"] = ("mp4/mp4-h264-aac.mp4", () => new Mp4Format { Fragments = new Mp4FragmentOptions { Duration = TimeSpan.FromSeconds(0.5) } }),
        ["mp4-fragments-vp8"] = ("vp8/v0-keyframes.webm", () => new Mp4Format { Fragments = new Mp4FragmentOptions { Duration = TimeSpan.FromSeconds(0.1) } }),
        ["mov"] = ("mp4/mov-mjpeg-sowt.mov", () => MovFormat.Instance),
        ["mov-timecode"] = ("mp4/mov-tmcd.mov", () => new MovFormat { StartTimecode = "01:00:00:00" }),
        ["avi"] = ("avi-mjpeg-420-pcm.avi", () => AviFormat.Instance),
        ["avi-tags"] = ("avi-tags.avi", () => AviFormat.Instance),
        ["ivf"] = ("vp8/v0-keyframes.ivf", () => IvfFormat.Instance),
        ["y4m"] = ("y4m-420jpeg.y4m", () => Y4mFormat.Instance),
        ["obu"] = ("av1/forward-keyframes.obu", () => Av1ObuFormat.Instance),
        ["annexb"] = ("av1/forward-keyframes.obu", () => Av1AnnexBFormat.Instance),
        ["adts"] = ("audio/aac/ff-lc-stereo-44k.aac", () => AdtsFormat.Instance),
        ["ac3"] = ("audio/ac3/ac3-stereo-48k.ac3", () => Ac3Format.Instance),
        ["mp3"] = ("audio/mp3/mp3-vbr-joint.mp3", () => Mp3Format.Instance),
        ["mp3-tags"] = ("audio/mp3/mp3-id3v23-cover-chapters.mp3", () => Mp3Format.Instance),
        ["flac"] = ("audio/flac-tags-picture.flac", () => FlacFormat.Instance),
        ["ogg-vorbis"] = ("audio/opus/ogg-vorbis.ogg", () => OggFormat.Instance),
        ["ogg-opus"] = ("audio/opus/opus-fec.opus", () => OggFormat.Instance),
        ["wav"] = ("audio/wav-tags.wav", () => WavFormat.Instance),
        ["wav-float"] = ("audio/wav-f32-stereo.wav", () => WavFormat.Instance),
        ["w64"] = ("audio/wav-s16-stereo.wav", () => WavFormat.Wave64),
        ["aiff"] = ("audio/wav-s16-stereo.wav", () => AiffFormat.Instance),
        ["caf"] = ("audio/caf/caf-s16le-stereo.caf", () => CafFormat.Instance),
        ["caf-variable"] = ("audio/caf/caf-alac-stereo.caf", () => CafFormat.Instance),
    };

    public enum Output
    {
        Seekable,
        ForwardOnly,
        Slow,
    }

    public static TheoryData<string, Output> Cases()
    {
        TheoryData<string, Output> data = [];
        foreach (string name in Containers.Keys)
        {
            foreach (Output output in Enum.GetValues<Output>())
            {
                data.Add(name, output);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task AsyncOutputMatchesSyncOutput(string container, Output output)
    {
        (string source, Func<ContainerFormat> format) = Containers[container];
        using Packets packets = Packets.Read(source);
        bool seekable = output != Output.ForwardOnly;
        byte[]? expected = WriteSync(format(), packets, seekable);
        if (expected is null)
        {
            return; // the container needs a seekable output
        }

        TestOutput stream = new(seekable) { Slow = output == Output.Slow };
        await using (IMuxer muxer = format().CreateMuxer(stream, packets.Tracks, packets.Metadata, MediaContext.Default, leaveOpen: true))
        {
            stream.Watch = true;
            foreach (EncodedPacket packet in packets.All)
            {
                await muxer.WritePacketAsync(packet, TestContext.Current.CancellationToken);
            }

            await muxer.FinishAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, stream.SyncCalls);
        Assert.True(expected.AsSpan().SequenceEqual(stream.ToArray()), $"{container} on {output}: {stream.Length} bytes against {expected.Length}");
    }

    [Fact]
    public async Task RawVideoAsyncOutputMatchesSyncOutput()
    {
        using Packets packets = Packets.Read("y4m-420jpeg.y4m");
        VideoTrackInfo track = (VideoTrackInfo)packets.Tracks[0];
        TestOutput sync = new(seekable: false);
        using (IMuxer muxer = RawVideo.CreateMuxer(sync, track, leaveOpen: true))
        {
            packets.All.ForEach(muxer.WritePacket);
        }

        TestOutput stream = new(seekable: false) { Watch = true };
        await using (IMuxer muxer = RawVideo.CreateMuxer(stream, track, leaveOpen: true))
        {
            foreach (EncodedPacket packet in packets.All)
            {
                await muxer.WritePacketAsync(packet, TestContext.Current.CancellationToken);
            }
        }

        Assert.Equal(0, stream.SyncCalls);
        Assert.Equal(sync.ToArray(), stream.ToArray());
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task MixedSyncAndAsyncCallsMatchSyncOutput(string container, Output output)
    {
        (string source, Func<ContainerFormat> format) = Containers[container];
        using Packets packets = Packets.Read(source);
        bool seekable = output != Output.ForwardOnly;
        byte[]? expected = WriteSync(format(), packets, seekable);
        if (expected is null)
        {
            return;
        }

        TestOutput stream = new(seekable) { Slow = output == Output.Slow };
        IMuxer muxer = format().CreateMuxer(stream, packets.Tracks, packets.Metadata, MediaContext.Default, leaveOpen: true);
        for (int i = 0; i < packets.All.Count; i++)
        {
            if (i % 3 == 1)
            {
                muxer.WritePacket(packets.All[i]);
            }
            else
            {
                await muxer.WritePacketAsync(packets.All[i], TestContext.Current.CancellationToken);
            }
        }

        // Finishing synchronously after asynchronous writes, and asynchronously after synchronous ones.
        if (output == Output.Seekable)
        {
            muxer.Finish();
            muxer.Dispose();
        }
        else
        {
            await muxer.DisposeAsync();
        }

        Assert.True(expected.AsSpan().SequenceEqual(stream.ToArray()), $"{container} on {output}: {stream.Length} bytes against {expected.Length}");
    }

    [Theory]
    [InlineData("mkv")]
    [InlineData("mp4")]
    [InlineData("mp4-moov-end")]
    [InlineData("mp4-fragments-vp8")]
    [InlineData("wav")]
    [InlineData("flac")]
    [InlineData("caf")]
    public async Task ACancelledWriteLeavesTheOutputPartWrittenAndTheMuxerRefusing(string container)
    {
        (string source, Func<ContainerFormat> format) = Containers[container];
        using Packets packets = Packets.Read(source);
        TestOutput stream = new(seekable: container != "caf");
        using CancellationTokenSource cancel = new();
        IMuxer muxer = format().CreateMuxer(stream, packets.Tracks, packets.Metadata, MediaContext.Default, leaveOpen: true);
        stream.Watch = true;
        stream.CancelOnAsyncWrite(cancel, 2);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            foreach (EncodedPacket packet in packets.All)
            {
                await muxer.WritePacketAsync(packet, cancel.Token);
            }
        });

        long length = stream.Length;
        await Assert.ThrowsAsync<InvalidOperationException>(() => muxer.WritePacketAsync(packets.All[^1], TestContext.Current.CancellationToken).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => muxer.FinishAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Throws<InvalidOperationException>(() => muxer.WritePacket(packets.All[^1]));
        Assert.Throws<InvalidOperationException>(muxer.Finish);
        await muxer.DisposeAsync();
        muxer.Dispose();
        Assert.Equal(length, stream.Length);
        Assert.Equal(0, stream.SyncCalls);
    }

    [Theory]
    [InlineData("mkv")]
    [InlineData("mp4")]
    [InlineData("mp4-moov-end")]
    [InlineData("mp4-temporary-file")]
    [InlineData("avi")]
    [InlineData("wav")]
    [InlineData("caf-variable")]
    public async Task ACancelledFinishLeavesTheOutputPartWrittenAndTheMuxerRefusing(string container)
    {
        (string source, Func<ContainerFormat> format) = Containers[container];
        using Packets packets = Packets.Read(source);
        bool seekable = container is not ("mp4-temporary-file" or "caf-variable");
        TestOutput stream = new(seekable);
        using CancellationTokenSource cancel = new();
        IMuxer muxer = format().CreateMuxer(stream, packets.Tracks, packets.Metadata, MediaContext.Default, leaveOpen: true);
        stream.Watch = true;
        foreach (EncodedPacket packet in packets.All)
        {
            await muxer.WritePacketAsync(packet, TestContext.Current.CancellationToken);
        }

        stream.CancelOnAsyncWrite(cancel, 1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => muxer.FinishAsync(cancel.Token).AsTask());
        long length = stream.Length;
        await Assert.ThrowsAsync<InvalidOperationException>(() => muxer.FinishAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Throws<InvalidOperationException>(() => muxer.WritePacket(packets.All[0]));
        await muxer.DisposeAsync();
        Assert.Equal(length, stream.Length);
        Assert.Equal(0, stream.SyncCalls);
    }

    [Fact]
    public async Task ARefusedPacketOrAnEarlyCancelLeavesTheMuxerAsItWas()
    {
        (string source, Func<ContainerFormat> format) = Containers["mkv"];
        using Packets packets = Packets.Read(source);
        byte[] expected = WriteSync(format(), packets, seekable: true)!;
        TestOutput stream = new(seekable: true);
        await using (IMuxer muxer = format().CreateMuxer(stream, packets.Tracks, packets.Metadata, MediaContext.Default, leaveOpen: true))
        {
            stream.Watch = true;
            using EncodedPacket stray = new(99, new byte[] { 1 }, MediaTime.Zero);
            using CancellationTokenSource cancelled = new();
            await cancelled.CancelAsync();
            for (int i = 0; i < packets.All.Count; i++)
            {
                if (i == 2)
                {
                    await Assert.ThrowsAsync<ArgumentException>(() => muxer.WritePacketAsync(stray, TestContext.Current.CancellationToken).AsTask());
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => muxer.WritePacketAsync(packets.All[i], cancelled.Token).AsTask());
                }

                await muxer.WritePacketAsync(packets.All[i], TestContext.Current.CancellationToken);
            }

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => muxer.FinishAsync(cancelled.Token).AsTask());
        }

        Assert.Equal(expected, stream.ToArray());
    }

    [Fact]
    public async Task AMuxerWithOnlySyncMembersGetsAsyncOnesThatCallThem()
    {
        SyncOnlyMuxer sync = new();
        IMuxer muxer = sync;
        using EncodedPacket packet = new(1, new byte[] { 1 }, MediaTime.Zero);
        await muxer.WritePacketAsync(packet, TestContext.Current.CancellationToken);
        await muxer.FinishAsync(TestContext.Current.CancellationToken);
        await muxer.DisposeAsync();
        Assert.Equal(["write 1", "finish", "dispose"], sync.Calls);

        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => muxer.WritePacketAsync(packet, cancelled.Token).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => muxer.FinishAsync(cancelled.Token).AsTask());
        sync.Fail = true;
        await Assert.ThrowsAsync<IOException>(() => muxer.WritePacketAsync(packet, TestContext.Current.CancellationToken).AsTask());
        await Assert.ThrowsAsync<IOException>(() => muxer.FinishAsync(TestContext.Current.CancellationToken).AsTask());
        Assert.Equal(["write 1", "finish", "dispose"], sync.Calls);
    }

    [Theory]
    [InlineData("mp4/mp4-h264-aac.mp4", false, false)]
    [InlineData("vp8/v0-keyframes.webm", false, false)]
    [InlineData("vp8/v0-keyframes.webm", true, false)]
    [InlineData("vp8/v0-keyframes.webm", false, true)]
    public async Task SegmentWriterAsyncFilesMatchSyncFiles(string source, bool byteRanges, bool packager)
    {
        using Packets packets = Packets.Read(source);
        HlsWriteOptions hls = new() { ByteRanges = byteRanges, IFramePlaylists = true };
        IMuxer Create(Func<string, Stream> open) => packager
            ? new HlsPackager(open, packets.Tracks, packets.Metadata, new HlsPackagerOptions { SegmentDuration = TimeSpan.FromSeconds(0.1), Hls = hls })
            : new Mp4SegmentWriter(open, packets.Tracks, packets.Metadata, new Mp4SegmentOptions { SegmentDuration = TimeSpan.FromSeconds(0.1), Hls = hls, Playlists = byteRanges ? SegmentPlaylists.Hls : SegmentPlaylists.Hls | SegmentPlaylists.Dash });

        Files sync = new();
        using (IMuxer muxer = Create(sync.Open))
        {
            packets.All.ForEach(muxer.WritePacket);
        }

        Files files = new() { Watch = true };
        await using (IMuxer muxer = Create(files.Open))
        {
            foreach (EncodedPacket packet in packets.All)
            {
                await muxer.WritePacketAsync(packet, TestContext.Current.CancellationToken);
            }
        }

        Assert.Equal(0, files.SyncCalls);
        Assert.True(sync.Written.Count > 3);
        Assert.Equal(sync.Written.Keys.Order(), files.Written.Keys.Order());
        foreach ((string name, byte[] bytes) in sync.Written)
        {
            Assert.True(bytes.AsSpan().SequenceEqual(files.Written[name]), name);
        }

        Assert.All(files.Opened, s => Assert.True(s.Disposed));
    }

    [Fact]
    public async Task ACancelledSegmentWriteLeavesTheWriterRefusingAndClosesItsFiles()
    {
        using Packets packets = Packets.Read("vp8/v0-keyframes.webm");
        Files files = new() { Watch = true };
        using CancellationTokenSource cancel = new();
        files.CancelOnAsyncWrite(cancel, 2);
        Mp4SegmentWriter writer = new(files.Open, packets.Tracks, packets.Metadata, new Mp4SegmentOptions { SegmentDuration = TimeSpan.FromSeconds(0.1), Hls = new HlsWriteOptions { ByteRanges = true }, Playlists = SegmentPlaylists.Hls });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            foreach (EncodedPacket packet in packets.All)
            {
                await writer.WritePacketAsync(packet, cancel.Token);
            }
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.WritePacketAsync(packets.All[^1], TestContext.Current.CancellationToken).AsTask());
        Assert.Throws<InvalidOperationException>(writer.Finish);
        await writer.DisposeAsync();
        Assert.Equal(0, files.SyncCalls);
        Assert.All(files.Opened, s => Assert.True(s.Disposed));
    }

    private static byte[]? WriteSync(ContainerFormat format, Packets packets, bool seekable)
    {
        TestOutput stream = new(seekable);
        IMuxer muxer;
        try
        {
            muxer = format.CreateMuxer(stream, packets.Tracks, packets.Metadata, MediaContext.Default, leaveOpen: true);
        }
        catch (NotSupportedException)
        {
            return null;
        }

        using (muxer)
        {
            packets.All.ForEach(muxer.WritePacket);
            muxer.Finish();
        }

        return stream.ToArray();
    }

    private sealed class Packets : IDisposable
    {
        public required List<TrackInfo> Tracks { get; init; }

        public required MediaMetadata Metadata { get; init; }

        public required List<EncodedPacket> All { get; init; }

        public static Packets Read(string source)
        {
            using IDemuxer demuxer = MediaFile.OpenDemuxer(Corpus.PathOf(source));
            List<EncodedPacket> all = [];
            while (demuxer.ReadPacket() is { } packet)
            {
                all.Add(packet);
            }

            return new Packets { Tracks = [.. demuxer.Tracks], Metadata = demuxer.Info.Metadata, All = all };
        }

        public void Dispose() => All.ForEach(p => p.Dispose());
    }

    private sealed class SyncOnlyMuxer : IMuxer
    {
        public List<string> Calls { get; } = [];

        public bool Fail { get; set; }

        public IReadOnlyList<TrackInfo> Tracks { get; } = [];

        public void WritePacket(EncodedPacket packet)
        {
            ThrowIfFailing();
            Calls.Add($"write {packet.TrackNumber}");
        }

        public void Finish()
        {
            ThrowIfFailing();
            Calls.Add("finish");
        }

        public void Dispose() => Calls.Add("dispose");

        private void ThrowIfFailing()
        {
            if (Fail)
            {
                throw new IOException("failing");
            }
        }
    }

    /// <summary>Files kept in memory, opened as <see cref="TestOutput"/>s that share one watch and one cancel.</summary>
    private sealed class Files
    {
        public Dictionary<string, byte[]> Written { get; } = [];

        public List<TestOutput> Opened { get; } = [];

        public bool Watch { get; set; }

        public long SyncCalls => Opened.Sum(s => s.SyncCalls);

        private (CancellationTokenSource Cancel, int After)? _cancel;
        private int _writes;

        public void CancelOnAsyncWrite(CancellationTokenSource cancel, int after) => _cancel = (cancel, after);

        public TestOutput Open(string name)
        {
            TestOutput stream = new(seekable: false)
            {
                Watch = Watch,
                Disposing = s => Written[name] = s.ToArray(),
                AsyncWritten = () =>
                {
                    if (_cancel is { } c && ++_writes >= c.After)
                    {
                        c.Cancel.Cancel();
                    }
                },
            };
            Opened.Add(stream);
            return stream;
        }
    }

    /// <summary>
    /// A muxer's output in memory: seekable and readable, or forward-only. While watched, a synchronous write, read or flush
    /// is counted and fails; slow, each asynchronous write takes its bytes a few at a time, yielding between them.
    /// </summary>
    private sealed class TestOutput(bool seekable) : Stream
    {
        private readonly MemoryStream _bytes = new();
        private CancellationTokenSource? _cancel;
        private int _cancelAfter;

        public bool Watch { get; set; }

        public bool Slow { get; init; }

        public int SyncCalls { get; private set; }

        public bool Disposed { get; private set; }

        public Action<TestOutput>? Disposing { get; init; }

        public Action? AsyncWritten { get; init; }

        public override bool CanRead => seekable;

        public override bool CanSeek => seekable;

        public override bool CanWrite => true;

        public override long Length => _bytes.Length;

        public override long Position
        {
            get => seekable ? _bytes.Position : throw new NotSupportedException();
            set => _bytes.Position = seekable ? value : throw new NotSupportedException();
        }

        public byte[] ToArray() => _bytes.ToArray();

        /// <summary>Cancels <paramref name="cancel"/> in the <paramref name="after"/>th asynchronous write from now, before it writes.</summary>
        public void CancelOnAsyncWrite(CancellationTokenSource cancel, int after) => (_cancel, _cancelAfter) = (cancel, after);

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Sync();
            _bytes.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            Sync();
            _bytes.WriteByte(value);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            AsyncWritten?.Invoke();
            if (_cancel is not null && --_cancelAfter <= 0)
            {
                await _cancel.CancelAsync();
                _cancel = null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!Slow)
            {
                _bytes.Write(buffer.Span);
                return;
            }

            for (int at = 0; at < buffer.Length; at += 7)
            {
                await Task.Yield();
                _bytes.Write(buffer.Span[at..Math.Min(buffer.Length, at + 7)]);
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            Sync();
            return _bytes.Read(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Slow)
            {
                await Task.Yield();
            }

            cancellationToken.ThrowIfCancellationRequested();
            return _bytes.Read(buffer.Span);
        }

        public override void Flush() => Sync();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override long Seek(long offset, SeekOrigin origin) => seekable ? _bytes.Seek(offset, origin) : throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !Disposed)
            {
                Disposed = true;
                Disposing?.Invoke(this);
            }

            base.Dispose(disposing);
        }

        private void Sync()
        {
            if (Watch)
            {
                SyncCalls++;
                throw new InvalidOperationException("A synchronous call on an output written asynchronously.");
            }
        }
    }
}
