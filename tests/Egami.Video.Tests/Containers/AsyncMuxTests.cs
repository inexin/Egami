using System.Globalization;

using Egami.Video.Containers;
using Egami.Video.Containers.Hls;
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
        // An MPEG-TS H.264 track, with no configuration: the muxer holds packets until it has the parameter sets, then writes them all at once.
        ["mkv-held-h264"] = ("hls/discontinuity/p0/seg0.ts", () => MatroskaFormat.Instance),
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

    [Theory]
    [InlineData("vp8/v0-keyframes.webm", HlsPlaylistType.Event, false, false, false)]
    [InlineData("vp8/v0-keyframes.webm", HlsPlaylistType.None, false, false, false)]
    [InlineData("vp8/v0-keyframes.webm", HlsPlaylistType.Event, false, false, true)]
    [InlineData("mp4/mp4-movtext.mp4", HlsPlaylistType.Vod, true, false, false)]
    [InlineData("mp4/mp4-movtext.mp4", HlsPlaylistType.Event, true, true, false)]
    [InlineData("mp4/mp4-movtext.mp4", HlsPlaylistType.Vod, true, true, true)]
    public async Task SegmentFilesWrittenAgainAreClosedBeforeTheyAreOpenedAgain(string source, HlsPlaylistType type, bool overrun, bool gap, bool packager)
    {
        // A playlist rewritten as Finish closes it, a WebVTT segment written again for cues that run past the last segment, and
        // a packet that cuts several segments at once: each opens a file whose earlier stream an asynchronous call has not
        // closed yet. Opened at once, the folder's FileShare.None stream refuses the second open.
        using Packets packets = Packets.Read(source);
        List<EncodedPacket> all = [.. packets.All];
        if (gap)
        {
            // A second and a half without packets in the middle: the packet after it ends several segments.
            MediaTime middle = all[all.Count / 2].Timestamp;
            for (int i = all.Count / 2; i < all.Count; i++)
            {
                EncodedPacket p = all[i];
                EncodedPacket moved = new(p.TrackNumber, p.Data.ToArray(), p.Timestamp + MediaTime.FromSeconds(1.5))
                {
                    IsKeyframe = p.IsKeyframe,
                    Duration = p.Duration,
                    DecodeTimestamp = p.DecodeTimestamp is { } dts ? dts + MediaTime.FromSeconds(1.5) : null,
                };
                all[i] = moved;
            }

            Assert.True(middle.Ticks >= 0);
        }

        if (overrun)
        {
            // A cue that starts in the last segment and runs two seconds past the end.
            TrackInfo text = packets.Tracks.First(t => t.Kind == TrackKind.Subtitle);
            MediaTime last = all.Max(p => p.Timestamp.Rescale(text.TimeBase));
            all.Add(new EncodedPacket(text.Number, (byte[])[0, 3, (byte)'e', (byte)'n', (byte)'d'], last) { IsKeyframe = true, Duration = MediaTime.FromSeconds(2).Rescale(text.TimeBase) });
        }

        HlsWriteOptions hls = new() { PlaylistType = type, IFramePlaylists = true };
        HlsPackagerOptions packaged = new() { SegmentDuration = TimeSpan.FromSeconds(0.1), Hls = hls };
        Mp4SegmentOptions segmented = new() { SegmentDuration = TimeSpan.FromSeconds(0.1), Hls = hls, Playlists = SegmentPlaylists.Hls };
        IMuxer Create(Func<string, Stream> open) => packager
            ? new HlsPackager(open, packets.Tracks, packets.Metadata, packaged)
            : new Mp4SegmentWriter(open, packets.Tracks, packets.Metadata, segmented);
        IMuxer CreateIn(string folder) => packager
            ? new HlsPackager(folder, packets.Tracks, packets.Metadata, packaged)
            : new Mp4SegmentWriter(folder, packets.Tracks, packets.Metadata, segmented);

        Files sync = new() { Exclusive = true };
        using (IMuxer muxer = Create(sync.Open))
        {
            all.ForEach(muxer.WritePacket);
        }

        Files files = new() { Watch = true, Exclusive = true };
        await using (IMuxer muxer = Create(files.Open))
        {
            foreach (EncodedPacket packet in all)
            {
                await muxer.WritePacketAsync(packet, TestContext.Current.CancellationToken);
            }

            await muxer.FinishAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, files.SyncCalls);
        Assert.True(files.Reopened > 0, "no file was written twice");
        Assert.Equal(sync.Written.Keys.Order(), files.Written.Keys.Order());
        foreach ((string name, byte[] bytes) in sync.Written)
        {
            Assert.True(bytes.AsSpan().SequenceEqual(files.Written[name]), name);
        }

        // The same through the folder writer, whose files refuse a second open.
        string root = Path.Combine(Path.GetTempPath(), "egami-async-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (IMuxer muxer = CreateIn(Path.Combine(root, "sync")))
            {
                all.ForEach(muxer.WritePacket);
            }

            await using (IMuxer muxer = CreateIn(Path.Combine(root, "async")))
            {
                foreach (EncodedPacket packet in all)
                {
                    await muxer.WritePacketAsync(packet, TestContext.Current.CancellationToken);
                }

                await muxer.FinishAsync(TestContext.Current.CancellationToken);
            }

            string[] names = [.. Directory.GetFiles(Path.Combine(root, "sync"), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Path.Combine(root, "sync"), f)).Order(StringComparer.Ordinal)];
            Assert.Equal(names, Directory.GetFiles(Path.Combine(root, "async"), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Path.Combine(root, "async"), f)).Order(StringComparer.Ordinal));
            Assert.True(names.Length > 3);
            foreach (string name in names)
            {
                Assert.True(File.ReadAllBytes(Path.Combine(root, "sync", name)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(root, "async", name))), name);
            }
        }
        finally
        {
            for (int i = gap ? all.Count / 2 : all.Count; i < all.Count; i++)
            {
                all[i].Dispose();
            }

            if (overrun)
            {
                all[^1].Dispose();
            }

            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(HlsPlaylistType.Vod, false, false)]
    [InlineData(HlsPlaylistType.Event, false, false)]
    [InlineData(HlsPlaylistType.None, false, false)]
    [InlineData(HlsPlaylistType.Event, false, true)]
    [InlineData(HlsPlaylistType.Event, true, false)]
    [InlineData(HlsPlaylistType.Event, true, true)]
    public async Task AFailedOrCancelledWriteNeverLeavesAnEmptyOrBrokenPlaylist(HlsPlaylistType type, bool packager, bool cancel)
    {
        // A failure at each asynchronous write in turn, in WritePacketAsync or FinishAsync, in a real folder whose playlists
        // replace the old ones in one move: every playlist left must be whole, and list only segments that are there.
        using Packets packets = Packets.Read("vp8/v0-keyframes.webm");
        HlsWriteOptions hls = new() { PlaylistType = type };
        IMuxer Create(Func<string, Stream> open) => packager
            ? new HlsPackager(open, packets.Tracks, packets.Metadata, new HlsPackagerOptions { SegmentDuration = TimeSpan.FromSeconds(0.1), Hls = hls })
            : new Mp4SegmentWriter(open, packets.Tracks, packets.Metadata, new Mp4SegmentOptions { SegmentDuration = TimeSpan.FromSeconds(0.1), Hls = hls, Playlists = SegmentPlaylists.Hls });

        string root = Path.Combine(Path.GetTempPath(), "egami-async-fail-" + Guid.NewGuid().ToString("N"));
        try
        {
            int writes = await Run(Path.Combine(root, "count"), int.MaxValue);
            Assert.True(writes > 3);
            int step = Math.Max(1, writes / 40);
            for (int at = 1; at <= writes; at += step)
            {
                string folder = Path.Combine(root, at.ToString(CultureInfo.InvariantCulture));
                await Run(folder, at);
                Assert.Empty(Directory.GetFiles(folder, "*.tmp", SearchOption.AllDirectories));
                foreach (string playlist in Directory.GetFiles(folder, "*.m3u8", SearchOption.AllDirectories))
                {
                    string text = File.ReadAllText(playlist);
                    Assert.True(text.StartsWith("#EXTM3U", StringComparison.Ordinal), $"{playlist} after a failure at write {at}: '{text}'");
                    HlsPlaylist parsed = HlsPlaylist.Parse(text);
                    string directory = Path.GetDirectoryName(playlist)!;
                    foreach (string listed in parsed.Segments.Select(g => g.Uri.OriginalString).Concat(parsed.Variants.Select(v => v.Uri.OriginalString)))
                    {
                        Assert.True(File.Exists(Path.Combine(directory, listed)), $"{listed} in {playlist} after a failure at write {at}");
                    }
                }
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        async Task<int> Run(string folder, int failAt)
        {
            int count = 0;
            using CancellationTokenSource source = new();
            Stream Open(string name)
            {
                string path = Path.Combine(folder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                Stream file = name.EndsWith(".m3u8", StringComparison.Ordinal) ? new ReplacingFileStream(path) : new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
                return new FailingFile(file, () =>
                {
                    if (++count == failAt)
                    {
                        if (!cancel)
                        {
                            throw new IOException("The disk failed.");
                        }

                        source.Cancel();
                    }
                });
            }

            IMuxer muxer = Create(Open);
            try
            {
                foreach (EncodedPacket packet in packets.All)
                {
                    await muxer.WritePacketAsync(packet, source.Token);
                }

                await muxer.FinishAsync(source.Token);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException)
            {
                Assert.True(failAt <= count);
            }
            finally
            {
                await muxer.DisposeAsync();
            }

            return count;
        }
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

        /// <summary>Gets or sets whether a name still open cannot be opened again, as a file opened with FileShare.None.</summary>
        public bool Exclusive { get; set; }

        /// <summary>Gets how many opens were of a name opened before.</summary>
        public int Reopened { get; private set; }

        private readonly Dictionary<string, TestOutput> _open = [];

        public TestOutput Open(string name)
        {
            if (_open.TryGetValue(name, out TestOutput? earlier))
            {
                Reopened++;
                if (Exclusive && !earlier.Disposed)
                {
                    throw new IOException($"{name} is still open.");
                }
            }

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
            _open[name] = stream;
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

    /// <summary>A file whose asynchronous writes call a hook first, which may fail or cancel; it passes a discard through.</summary>
    private sealed class FailingFile(Stream inner, Action writing) : Stream, IDiscardableStream
    {
        public override bool CanRead => false;

        public override bool CanSeek => inner.CanSeek;

        public override bool CanWrite => true;

        public override long Length => inner.Length;

        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void SetLength(long value) => inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            writing();
            await inner.WriteAsync(buffer, cancellationToken);
        }

        public void Discard()
        {
            if (inner is IDiscardableStream discardable)
            {
                discardable.Discard();
            }
            else
            {
                inner.Dispose();
            }
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            await base.DisposeAsync();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
