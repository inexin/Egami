using System.Diagnostics;

using Egami.Video.Containers;

namespace Egami.Video.Tests.Containers;

/// <summary>
/// <see cref="IDemuxer.ReadPacketAsync"/> and <see cref="IDemuxer.SeekAsync"/>: the same packets as the synchronous calls, from
/// every corpus file on seekable, forward-only and short-reading streams, with no blocking read after the first packet.
/// </summary>
public class AsyncPacketTests
{
    private static readonly HashSet<string> NotContainers = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".gz", ".txt", ".md", ".srt", ".vtt", ".ass", ".ssa", ".m3u8", ".m4s", ".yuv", ".png", ".csv",
    };

    public enum Source
    {
        Seekable,
        ForwardOnly,
        ShortReads,

        /// <summary>Seekable, with a 4 KiB read-ahead: many fetches, and blocking reads allowed.</summary>
        SmallWindow,
    }

    public static TheoryData<string> Files()
    {
        TheoryData<string> data = [];
        foreach (string file in Directory.EnumerateFiles(Corpus.Directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (!NotContainers.Contains(Path.GetExtension(file)) && !file.Contains("LICENSES", StringComparison.Ordinal))
            {
                data.Add(Path.GetRelativePath(Corpus.Directory, file).Replace('\\', '/'));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task AsyncPacketsMatchSyncPacketsOnEveryCorpusFile(string clip)
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        foreach (Source source in Enum.GetValues<Source>())
        {
            await AssertSamePackets(file, source, clip);
        }
    }

    public static TheoryData<string> FuzzRegressions() =>
        [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions", "demuxasync")).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(FuzzRegressions))]
    public async Task AsyncPacketsMatchSyncPacketsOnTheFuzzRegressions(string name)
    {
        // Inputs the demuxasync target found reading differently: a sample at a negative offset, which the synchronous read
        // rejects as corrupt.
        byte[] file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fuzz-regressions", "demuxasync", name));
        foreach (Source source in Enum.GetValues<Source>())
        {
            await AssertSamePackets(file, source, name);
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task SeekAsyncMatchesSeekOnEveryCorpusFile(string clip)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        IDemuxer sync;
        try
        {
            sync = MediaFile.OpenDemuxer(new MemoryStream(file));
        }
        catch (Exception e) when (e is UnsupportedFormatException or CorruptDataException or LimitExceededException or NotSupportedException or EndOfStreamException)
        {
            return;
        }

        MediaTime target = sync.Info.Duration is { } d ? MediaTime.FromSeconds(d.Seconds * 0.6) : MediaTime.FromSeconds(1);
        (List<PacketSummary> Packets, Type? Error) expected;
        using (sync)
        {
            expected = Try(() =>
            {
                sync.Seek(target);
                return Drain(sync, 5);
            });
        }

        // A small window, so a seek that indexes the file stops and fetches many times.
        TestStream stream = new(file, seekable: true, maxRead: int.MaxValue);
        await using IDemuxer demuxer = MediaFile.OpenDemuxer(stream, MediaContext.Default with { ReadAheadBytes = 16 << 10 });
        stream.Watch = true;
        List<PacketSummary> actual = [];
        Type? error = null;
        long seekReads = 0;
        try
        {
            await demuxer.SeekAsync(target, cancellationToken: cancel);
            seekReads = stream.SyncReads;
            while (actual.Count < 5 && await demuxer.ReadPacketAsync(cancel) is { } packet)
            {
                using (packet)
                {
                    actual.Add(PacketSummary.Of(packet));
                }
            }
        }
        catch (Exception e) when (e is CorruptDataException or LimitExceededException or UnsupportedFormatException or NotSupportedException)
        {
            error = e.GetType();
            actual.Clear();
        }

        Assert.Equal(expected.Error, error);
        Assert.True(expected.Packets.SequenceEqual(actual), $"{clip}: after the seek, first difference at {FirstDifference(expected.Packets, actual)} of {expected.Packets.Count}");
        Assert.True(seekReads == 0, $"{clip}: {seekReads} blocking reads in the seek");
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task ACancelledSeekAsyncKeepsTheReadPosition(string clip)
    {
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        if (ReadSync(file, seekable: true) is { Error: null } all && all.Packets.Count >= 2)
        {
            await AssertACancelledSeekKeepsThePosition(file, clip, all.Packets, Math.Min(3, all.Packets.Count / 2));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACancelledSeekAsyncKeepsATransportStreamMidPesHeader(bool jump)
    {
        // Every audio PES header split across two transport packets after its first PTS bytes, with the start of a video PES packet between the halves,
        // which gives a video packet: reading stops with the audio header half gathered. Twice over, the second time with the
        // timestamps jumping back.
        byte[] file = SplitPesHeaders(File.ReadAllBytes(Corpus.PathOf("mpegts/h264-aac.ts")), pid: 257, other: 256, keep: 12);
        if (jump)
        {
            file = [.. file, .. file];
        }

        Expected all = ReadSync(file, seekable: true)!;
        Assert.Null(all.Error);
        for (int before = 20; before <= 60; before++)
        {
            await AssertACancelledSeekKeepsThePosition(file, $"split{(jump ? ", jumping" : "")}", all.Packets, before);
        }
    }

    [Fact]
    public void ACopiedTransportStreamOwnsWhatTheParserWritesInPlace()
    {
        // A seek's saved state is a copy of each stream: nothing the parser writes into in place may be shared with it.
        Egami.Video.Containers.MpegTs.TsClock clock = new(2);
        Egami.Video.Containers.MpegTs.TsStream stream = new(256, Egami.Video.Containers.MpegTs.TsCodec.H264, null, 1, 0)
        {
            PesClock = clock.NewState(),
            UnitClock = clock.NewState(),
        };
        stream.Append([1, 2, 3]);
        stream.Header[0] = 7;
        stream.AddAnchor(5, 6, clock.Save());

        Egami.Video.Containers.MpegTs.TsStream copy = stream.Clone();
        Assert.NotSame(stream.Data, copy.Data);
        Assert.NotSame(stream.Header, copy.Header);
        Assert.NotSame(stream.PesClock.Mapping, copy.PesClock.Mapping);
        Assert.NotSame(stream.PesClock.StreamLast, copy.PesClock.StreamLast);
        Assert.NotSame(stream.PesClock.Has, copy.PesClock.Has);
        Assert.NotSame(stream.UnitClock.Mapping, copy.UnitClock.Mapping);
        Assert.NotSame(stream.UnitClock.StreamLast, copy.UnitClock.StreamLast);
        Assert.NotSame(stream.UnitClock.Has, copy.UnitClock.Has);

        stream.Header[0] = 9;
        stream.PesClock.Mapping[0] = 3;
        stream.Drop();
        Assert.Equal(7, copy.Header[0]);
        Assert.Equal(0, copy.PesClock.Mapping[0]);
        Assert.True(copy.TakeAnchor(int.MaxValue, out long time, out _, out _));
        Assert.Equal(5, time);
    }

    /// <summary>
    /// Reads <paramref name="before"/> packets, then cancels a seek inside its n-th fetch, for growing n until the seek finishes
    /// first: the packets read on, either way, must be those that came without the seek, and a later seek must still work.
    /// </summary>
    private static async Task AssertACancelledSeekKeepsThePosition(byte[] file, string name, List<PacketSummary> all, int before)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        List<PacketSummary> rest = all[before..];
        MediaTime target;
        (List<PacketSummary> Packets, Type? Error) sought;
        using (IDemuxer sync = MediaFile.OpenDemuxer(new MemoryStream(file)))
        {
            if (!sync.CanSeek)
            {
                return;
            }

            target = sync.Info.Duration is { } d ? MediaTime.FromSeconds(d.Seconds * 0.6) : MediaTime.FromSeconds(1);
            sought = Try(() =>
            {
                sync.Seek(target);
                return Drain(sync, 5);
            });
        }

        if (sought.Error is not null)
        {
            return;
        }

        // A small window makes many fetches.
        int previous = 0;
        for (int reads = 0; ; (previous, reads) = (reads, reads + Math.Max(1, previous)))
        {
            TestStream stream = new(file, seekable: true, maxRead: int.MaxValue);
            await using IDemuxer demuxer = MediaFile.OpenDemuxer(stream, MediaContext.Default with { ReadAheadBytes = 4 << 10 });
            Assert.Equal(all[..before], Drain(demuxer, before));
            using CancellationTokenSource cancel = new();
            stream.CancelAfterReads(cancel, reads);
            bool cancelled = false;
            try
            {
                await demuxer.SeekAsync(target, cancellationToken: cancel.Token);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            finally
            {
                stream.CancelAfterReads(null, 0);
            }

            if (!cancelled)
            {
                break;
            }

            List<PacketSummary> after = reads % 2 == 0 ? await DrainAsync(demuxer, int.MaxValue, token) : Drain(demuxer, int.MaxValue);
            Assert.True(rest.SequenceEqual(after), $"{name}: {before} read, cancelled in fetch {reads}, first difference at {FirstDifference(rest, after)} of {rest.Count}");
            await demuxer.SeekAsync(target, cancellationToken: token);
            Assert.True(sought.Packets.SequenceEqual(await DrainAsync(demuxer, 5, token)), $"{name}: the seek after one cancelled in fetch {reads} differs");
        }
    }

    /// <summary>
    /// Rewrites a transport stream so each PES packet of <paramref name="pid"/> starts with a transport packet holding only its first
    /// <paramref name="keep"/> bytes; the rest, and the packets of <paramref name="pid"/> after it, follow once a PES packet of
    /// <paramref name="other"/> has started, which gives that stream's frames before the header is whole.
    /// </summary>
    private static byte[] SplitPesHeaders(byte[] ts, int pid, int other, int keep)
    {
        List<byte[]> output = [];
        List<byte[]> held = [];
        int continuity = 0;
        for (int i = 0; i + 188 <= ts.Length; i += 188)
        {
            byte[] p = ts[i..(i + 188)];
            int packetPid = ((p[1] & 0x1F) << 8) | p[2];
            if (packetPid != pid)
            {
                output.Add(p);
                if (packetPid == other && (p[1] & 0x40) != 0 && held.Count > 0)
                {
                    output.AddRange(held);
                    held.Clear();
                }

                continue;
            }

            List<byte[]> into = held.Count > 0 ? held : output;
            int payloadStart = (p[3] & 0x20) != 0 ? 5 + p[4] : 4;
            byte[] adaptation = (p[3] & 0x20) != 0 && p[4] > 0 ? p[5..(5 + p[4])] : [];
            byte[] payload = (p[3] & 0x10) != 0 ? p[payloadStart..] : [];
            bool unitStart = (p[1] & 0x40) != 0;
            if (!unitStart || payload.Length <= keep || held.Count > 0)
            {
                into.Add(payload.Length == 0 ? p : Packet(p, adaptation, payload, unitStart, ref continuity));
                continue;
            }

            output.Add(Packet(p, adaptation, payload[..keep], unitStart: true, ref continuity));
            held.Add(Packet(p, [], payload[keep..], unitStart: false, ref continuity));
        }

        output.AddRange(held);
        return [.. output.SelectMany(p => p)];

        static byte[] Packet(byte[] original, byte[] adaptation, byte[] payload, bool unitStart, ref int continuity)
        {
            byte[] p = new byte[188];
            p[0] = 0x47;
            p[1] = (byte)((original[1] & 0xBF) | (unitStart ? 0x40 : 0));
            p[2] = original[2];
            p[3] = (byte)((original[3] & 0xC0) | 0x30 | (continuity++ & 0x0F));
            int field = 184 - payload.Length;
            p[4] = (byte)(field - 1);
            if (field > 1)
            {
                p.AsSpan(5, field - 1).Fill(0xFF);
                if (adaptation.Length > 0)
                {
                    adaptation.CopyTo(p.AsSpan(5));
                }
                else
                {
                    p[5] = 0;
                }
            }

            payload.CopyTo(p.AsSpan(4 + field));
            return p;
        }
    }

    [Theory]
    [InlineData("mp4/mp4-h264-faststart.mp4", "stsz", false)]
    [InlineData("mp4/mp4-h264-faststart.mp4", "stsz", true)]
    [InlineData("mp4/mp4-frag.mp4", "trun", false)]
    [InlineData("mp4/mp4-frag.mp4", "trun", true)]
    public async Task AnOversizedSampleIsRejectedBeforeItIsFetched(string clip, string box, bool seekable)
    {
        // A sample size far past MaxPacketBytes: the limit fires before anything is allocated or read for it, as it does
        // synchronously.
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        int at = file.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(box)) + 4;
        int size = box == "stsz" ? at + 12 : TrunFirstSize(file, at);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(size), 0x7FFF0000);

        using (IDemuxer sync = MediaFile.OpenDemuxer(new TestStream(file, seekable, int.MaxValue)))
        {
            Assert.Throws<LimitExceededException>(() => Drain(sync, int.MaxValue));
        }

        TestStream stream = new(file, seekable, int.MaxValue);
        await using IDemuxer demuxer = MediaFile.OpenDemuxer(stream);
        await Assert.ThrowsAsync<LimitExceededException>(() => DrainAsync(demuxer, int.MaxValue, TestContext.Current.CancellationToken));
        Assert.True(stream.LargestRead <= 16 << 20, $"a read of {stream.LargestRead} bytes was asked for");

        static int TrunFirstSize(byte[] file, int flagsAt)
        {
            int flags = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(flagsAt)) & 0xFFFFFF;
            Assert.True((flags & 0x200) != 0, "the trun lists sample sizes");
            int sample = flagsAt + 8 + ((flags & 1) != 0 ? 4 : 0) + ((flags & 4) != 0 ? 4 : 0);
            return sample + ((flags & 0x100) != 0 ? 4 : 0);
        }
    }

    [Trait("Category", "Slow")]
    [Theory]
    [InlineData("audio/aac/fdk-lc-51-48k.aac", 0)]
    [InlineData("audio/ac3/ac3-51-48k.ac3", 0)]
    [InlineData("audio/mp3/mp3-cbr-stereo.mp3", 0)]
    [InlineData("av1/forward-keyframes.obu", 0)]
    [InlineData("av1/forward-keyframes.annexb.obu", 0)]
    [InlineData("mpegts/h264-aac.ts", 0)]
    [InlineData("vp8/v0-altref.ivf", 32)]
    [InlineData("y4m-422.y4m", -1)]
    public async Task SeekAsyncIndexesALargeFileWithoutBlocking(string clip, int header)
    {
        // The clip's data repeated past 12 MiB: more than the seek ranges hold, so an index pass must resume, not restart.
        byte[] original = File.ReadAllBytes(Corpus.PathOf(clip));
        if (header < 0)
        {
            header = original.AsSpan().IndexOf("FRAME"u8);
        }

        using MemoryStream build = new();
        build.Write(original);
        while (build.Length < 12 << 20)
        {
            build.Write(original.AsSpan(header));
        }

        byte[] file = build.ToArray();
        CancellationToken cancel = TestContext.Current.CancellationToken;
        MediaTime target;
        List<PacketSummary> expected;
        using (IDemuxer sync = MediaFile.OpenDemuxer(new MemoryStream(file)))
        {
            List<PacketSummary> all = Drain(sync, int.MaxValue);
            target = all.Where(p => p.Track == all[0].Track).ElementAt(all.Count(p => p.Track == all[0].Track) * 2 / 3).Timestamp;
            sync.Seek(target);
            expected = Drain(sync, 5);
        }

        TestStream stream = new(file, seekable: true, maxRead: int.MaxValue);
        await using IDemuxer demuxer = MediaFile.OpenDemuxer(stream, MediaContext.Default with { ReadAheadBytes = 16 << 10 });
        stream.Watch = true;
        await demuxer.SeekAsync(target, cancellationToken: cancel);
        long seekReads = stream.SyncReads;
        List<PacketSummary> actual = [];
        while (actual.Count < 5 && await demuxer.ReadPacketAsync(cancel) is { } packet)
        {
            using (packet)
            {
                actual.Add(PacketSummary.Of(packet));
            }
        }

        Assert.Equal(expected, actual);
        Assert.True(seekReads == 0, $"{clip}: {seekReads} blocking reads in the seek");
    }

    [Trait("Category", "Slow")]
    [Theory]
    [InlineData(".avi", true)]
    [InlineData(".avi", false)]
    [InlineData(".mkv", true)]
    [InlineData(".mp4", true)]
    public async Task SeekAsyncOnALargeRemuxedFileMatchesSeek(string extension, bool index)
    {
        // A corpus clip's packets written again and again past 12 MiB; an AVI without index is walked chunk by chunk to seek.
        byte[] file = Repeated(extension, 12 << 20);
        if (!index)
        {
            int idx1 = file.AsSpan().LastIndexOf("idx1"u8);
            "JUNK"u8.CopyTo(file.AsSpan(idx1));
        }

        CancellationToken cancel = TestContext.Current.CancellationToken;
        MediaTime target = MediaTime.FromSeconds(37.3);
        List<PacketSummary> expected;
        using (IDemuxer sync = MediaFile.OpenDemuxer(new MemoryStream(file)))
        {
            sync.Seek(target);
            expected = Drain(sync, 5);
        }

        TestStream stream = new(file, seekable: true, maxRead: int.MaxValue);
        await using IDemuxer demuxer = MediaFile.OpenDemuxer(stream, MediaContext.Default with { ReadAheadBytes = 16 << 10 });
        stream.Watch = true;
        await demuxer.SeekAsync(target, cancellationToken: cancel);
        long seekReads = stream.SyncReads;
        List<PacketSummary> actual = [];
        while (actual.Count < 5 && await demuxer.ReadPacketAsync(cancel) is { } packet)
        {
            using (packet)
            {
                actual.Add(PacketSummary.Of(packet));
            }
        }

        Assert.Equal(expected, actual);
        Assert.NotEmpty(actual);
        Assert.True(seekReads == 0, $"{extension}: {seekReads} blocking reads in the seek");

        // And every packet from there, as the synchronous reader gives them.
        List<PacketSummary> rest = [];
        stream.Watch = false;
        using (IDemuxer sync = MediaFile.OpenDemuxer(new MemoryStream(file)))
        {
            rest = Drain(sync, int.MaxValue);
        }

        await using IDemuxer all = MediaFile.OpenDemuxer(new TestStream(file, seekable: true, maxRead: 5000));
        List<PacketSummary> asyncAll = [];
        while (await all.ReadPacketAsync(cancel) is { } packet)
        {
            using (packet)
            {
                asyncAll.Add(PacketSummary.Of(packet));
            }
        }

        Assert.Equal(rest, asyncAll);
    }

    [Fact]
    public async Task ACancelledReadReturnsTheSamePacketWhenRepeated()
    {
        foreach (string clip in (string[])["mp4/mp4-mjpeg.mp4", "mkv-mjpeg-pcm.mkv", "avi-mjpeg-420-pcm.avi"])
        {
            byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
            List<PacketSummary> expected = ReadSync(file, seekable: true)!.Packets;
            TestStream stream = new(file, seekable: true, maxRead: 4096);
            await using IDemuxer demuxer = MediaFile.OpenDemuxer(stream);
            List<PacketSummary> actual = [];
            while (true)
            {
                // Cancel after a read or two, inside the fetch, then repeat.
                using CancellationTokenSource cancel = new();
                stream.CancelAfterReads(cancel, 2);
                try
                {
                    using EncodedPacket? cancelled = await demuxer.ReadPacketAsync(cancel.Token);
                    if (cancelled is null)
                    {
                        break;
                    }

                    actual.Add(PacketSummary.Of(cancelled));
                    continue;
                }
                catch (OperationCanceledException)
                {
                }
                finally
                {
                    stream.CancelAfterReads(null, 0);
                }

                using EncodedPacket? packet = await demuxer.ReadPacketAsync(TestContext.Current.CancellationToken);
                if (packet is null)
                {
                    break;
                }

                actual.Add(PacketSummary.Of(packet));
            }

            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public async Task SyncAndAsyncCallsAlternate()
    {
        foreach (string clip in (string[])["mp4/mp4-mjpeg.mp4", "mkv-mjpeg-pcm.mkv", "avi-mjpeg-420-pcm.avi", "ts/ts-h264-aac.ts"])
        {
            string path = Corpus.PathOf(clip);
            if (!File.Exists(path))
            {
                continue;
            }

            byte[] file = File.ReadAllBytes(path);
            List<PacketSummary> expected = ReadSync(file, seekable: true)!.Packets;
            await using IDemuxer demuxer = MediaFile.OpenDemuxer(new TestStream(file, seekable: true, maxRead: int.MaxValue));
            List<PacketSummary> actual = [];
            for (int i = 0; ; i++)
            {
                using EncodedPacket? packet = i % 3 == 1 ? demuxer.ReadPacket() : await demuxer.ReadPacketAsync(TestContext.Current.CancellationToken);
                if (packet is null)
                {
                    break;
                }

                actual.Add(PacketSummary.Of(packet));
            }

            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData("mp4/mp4-mjpeg.mp4")]
    [InlineData("mp4/mov-mjpeg-sowt.mov")]
    [InlineData("mkv-mjpeg-pcm.mkv")]
    [InlineData("vp8/v0-altref.webm")]
    [InlineData("vp8/v0-altref.ivf")]
    [InlineData("avi-mjpeg-420-pcm.avi")]
    public async Task SeekAsyncMatchesSeek(string clip)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        byte[] file = File.ReadAllBytes(Corpus.PathOf(clip));
        foreach (double seconds in (double[])[0.5, 0, 1.25, 0.1])
        {
            using IDemuxer sync = MediaFile.OpenDemuxer(new MemoryStream(file));
            sync.Seek(MediaTime.FromSeconds(seconds));
            List<PacketSummary> expected = Drain(sync, 20);

            TestStream stream = new(file, seekable: true, maxRead: int.MaxValue);
            await using IDemuxer demuxer = MediaFile.OpenDemuxer(stream);
            stream.Watch = true;
            await demuxer.SeekAsync(MediaTime.FromSeconds(seconds), cancellationToken: cancel);
            List<PacketSummary> actual = [];
            while (actual.Count < 20 && await demuxer.ReadPacketAsync(cancel) is { } packet)
            {
                using (packet)
                {
                    actual.Add(PacketSummary.Of(packet));
                }
            }

            Assert.Equal(expected, actual);
            Assert.True(stream.SyncReads == 0, $"{clip} at {seconds} s: {stream.SyncReads} blocking reads");
        }
    }

    [Fact]
    public async Task ADemuxerWithOnlySyncMembersWorksThroughTheDefaults()
    {
        await using IDemuxer demuxer = new SyncOnlyDemuxer();
        using EncodedPacket? first = await demuxer.ReadPacketAsync(TestContext.Current.CancellationToken);
        Assert.Equal(7, first!.TrackNumber);
        Assert.Null(await demuxer.ReadPacketAsync(TestContext.Current.CancellationToken));
        await demuxer.SeekAsync(MediaTime.Zero, cancellationToken: TestContext.Current.CancellationToken);
        using EncodedPacket? again = await demuxer.ReadPacketAsync(TestContext.Current.CancellationToken);
        Assert.Equal(7, again!.TrackNumber);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await demuxer.ReadPacketAsync(new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task APacketLargerThanTheWindowIsReadBlockingAndTraced()
    {
        // An IVF file whose second frame is far larger than the window the first one sets.
        CancellationToken cancel = TestContext.Current.CancellationToken;
        byte[] file = Ivf(100, 300_000, 100);
        List<PacketSummary> expected = ReadSync(file, seekable: true)!.Packets;
        using ActivitySource source = new("Egami.Video.Tests.BlockingRead");
        List<ActivityEvent> events = [];
        using ActivityListener listener = new()
        {
            ShouldListenTo = s => s == source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => events.AddRange(a.Events),
        };
        ActivitySource.AddActivityListener(listener);

        MediaContext tiny = MediaContext.Default with { ReadAheadBytes = 1000 };
        TestStream stream = new(file, seekable: true, maxRead: int.MaxValue);
        List<PacketSummary> actual = [];
        using (Activity? activity = source.StartActivity("read"))
        {
            await using IDemuxer demuxer = MediaFile.OpenDemuxer(stream, tiny);
            stream.Watch = true;
            while (await demuxer.ReadPacketAsync(cancel) is { } packet)
            {
                using (packet)
                {
                    actual.Add(PacketSummary.Of(packet));
                }
            }
        }

        Assert.Equal(expected, actual);
        Assert.True(stream.SyncReads > 0);
        Assert.Contains(events, e => e.Name == "egami.blocking_read");
        Assert.Throws<ArgumentOutOfRangeException>(() => MediaContext.Default with { ReadAheadBytes = 0 });
    }

    /// <summary>The packets of the Motion JPEG and PCM AVI clip, written again and again into a new file of at least the size given.</summary>
    private static byte[] Repeated(string extension, int size)
    {
        using IDemuxer source = MediaFile.OpenDemuxer(Corpus.PathOf("avi-mjpeg-420-pcm.avi"));
        List<EncodedPacket> packets = [];
        while (source.ReadPacket() is { } packet)
        {
            packets.Add(packet);
        }

        MediaTime length = packets.Max(p => p.Timestamp + (p.Duration ?? MediaTime.Zero));
        using MemoryStream output = new();
        using (IMuxer muxer = MediaFile.CreateMuxer(output, extension, source.Tracks, leaveOpen: true))
        {
            for (int round = 0; output.Length < size; round++)
            {
                MediaTime shift = MediaTime.FromSeconds(length.Seconds * round);
                foreach (EncodedPacket packet in packets)
                {
                    using EncodedPacket copy = EncodedPacket.Rent(packet.TrackNumber, packet.Data.Length, packet.Timestamp + shift);
                    packet.Data.Span.CopyTo(copy.GetWritableData().Span);
                    copy.Duration = packet.Duration;
                    copy.IsKeyframe = packet.IsKeyframe;
                    muxer.WritePacket(copy);
                }
            }

            muxer.Finish();
        }

        foreach (EncodedPacket packet in packets)
        {
            packet.Dispose();
        }

        return output.ToArray();
    }

    /// <summary>An IVF file of VP8 frames of the sizes given, filled with a pattern.</summary>
    private static byte[] Ivf(params int[] sizes)
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream);
        writer.Write("DKIF"u8);
        writer.Write((ushort)0);
        writer.Write((ushort)32);
        writer.Write("VP80"u8);
        writer.Write((ushort)16);
        writer.Write((ushort)16);
        writer.Write(30u);
        writer.Write(1u);
        writer.Write((uint)sizes.Length);
        writer.Write(0u);
        for (int i = 0; i < sizes.Length; i++)
        {
            writer.Write((uint)sizes[i]);
            writer.Write((long)i);
            writer.Write(Enumerable.Range(0, sizes[i]).Select(b => (byte)(b * 7)).ToArray());
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static async Task AssertSamePackets(byte[] file, Source source, string clip)
    {
        bool seekable = source != Source.ForwardOnly;
        Expected? expected = ReadSync(file, seekable);
        if (expected is null)
        {
            return;
        }

        CancellationToken cancel = TestContext.Current.CancellationToken;
        TestStream stream = new(file, seekable, source == Source.ShortReads ? 1000 : int.MaxValue);
        IDemuxer demuxer = MediaFile.OpenDemuxer(stream, source == Source.SmallWindow ? MediaContext.Default with { ReadAheadBytes = 4096 } : null);
        List<PacketSummary> actual = [];
        Exception? error = null;
        long blockingAfterFirst = 0;
        try
        {
            while (true)
            {
                EncodedPacket? packet;
                try
                {
                    packet = await demuxer.ReadPacketAsync(cancel);
                }
                catch (Exception e) when (e is CorruptDataException or LimitExceededException or UnsupportedFormatException or NotSupportedException)
                {
                    error = e;
                    break;
                }

                if (packet is null)
                {
                    break;
                }

                using (packet)
                {
                    actual.Add(PacketSummary.Of(packet));
                }

                if (actual.Count == 1)
                {
                    stream.Watch = true;
                }
            }

            blockingAfterFirst = stream.SyncReads;
        }
        finally
        {
            await demuxer.DisposeAsync();
        }

        Assert.True(expected.Packets.SequenceEqual(actual), $"{clip} ({source}): {actual.Count} packets async, {expected.Packets.Count} sync; first difference at {FirstDifference(expected.Packets, actual)}");
        Assert.Equal(expected.Error?.GetType(), error?.GetType());
        Assert.True(blockingAfterFirst == 0 || source == Source.SmallWindow, $"{clip} ({source}): {blockingAfterFirst} blocking reads after the first packet");
    }

    private static int FirstDifference(List<PacketSummary> a, List<PacketSummary> b)
    {
        int i = 0;
        while (i < a.Count && i < b.Count && a[i] == b[i])
        {
            i++;
        }

        return i;
    }

    private static Expected? ReadSync(byte[] file, bool seekable)
    {
        IDemuxer demuxer;
        try
        {
            demuxer = MediaFile.OpenDemuxer(new TestStream(file, seekable, int.MaxValue));
        }
        catch (Exception e) when (e is UnsupportedFormatException or CorruptDataException or LimitExceededException or NotSupportedException or EndOfStreamException)
        {
            return null;
        }

        using (demuxer)
        {
            List<PacketSummary> packets = [];
            try
            {
                while (demuxer.ReadPacket() is { } packet)
                {
                    using (packet)
                    {
                        packets.Add(PacketSummary.Of(packet));
                    }
                }
            }
            catch (Exception e) when (e is CorruptDataException or LimitExceededException or UnsupportedFormatException or NotSupportedException)
            {
                return new Expected(packets, e);
            }

            return new Expected(packets, null);
        }
    }

    private static (List<PacketSummary> Packets, Type? Error) Try(Func<List<PacketSummary>> read)
    {
        try
        {
            return (read(), null);
        }
        catch (Exception e) when (e is CorruptDataException or LimitExceededException or UnsupportedFormatException or NotSupportedException)
        {
            return ([], e.GetType());
        }
    }

    private static List<PacketSummary> Drain(IDemuxer demuxer, int count)
    {
        List<PacketSummary> packets = [];
        while (packets.Count < count && demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                packets.Add(PacketSummary.Of(packet));
            }
        }

        return packets;
    }

    private static async Task<List<PacketSummary>> DrainAsync(IDemuxer demuxer, int count, CancellationToken cancellationToken)
    {
        List<PacketSummary> packets = [];
        while (packets.Count < count && await demuxer.ReadPacketAsync(cancellationToken) is { } packet)
        {
            using (packet)
            {
                packets.Add(PacketSummary.Of(packet));
            }
        }

        return packets;
    }

    private sealed record Expected(List<PacketSummary> Packets, Exception? Error);

    private readonly record struct PacketSummary(int Track, MediaTime Timestamp, MediaTime? DecodeTimestamp, MediaTime? Duration, bool Key, bool Discardable, int Length, ulong Hash)
    {
        public static PacketSummary Of(EncodedPacket p) =>
            new(p.TrackNumber, p.Timestamp, p.DecodeTimestamp, p.Duration, p.IsKeyframe, p.IsDiscardable, p.Data.Length, Fnv(p.Data.Span));

        private static ulong Fnv(ReadOnlySpan<byte> bytes)
        {
            ulong hash = 14695981039346656037;
            foreach (byte b in bytes)
            {
                hash = (hash ^ b) * 1099511628211;
            }

            return hash;
        }
    }

    /// <summary>A demuxer from outside Egami: only the synchronous members.</summary>
    private sealed class SyncOnlyDemuxer : IDemuxer
    {
        private bool _read;

        public MediaInfo Info { get; } = new() { FormatName = "test", Tracks = [] };

        public IReadOnlyList<TrackInfo> Tracks => [];

        public bool CanSeek => true;

        public EncodedPacket? ReadPacket()
        {
            if (_read)
            {
                return null;
            }

            _read = true;
            return EncodedPacket.Rent(7, 3, MediaTime.Zero);
        }

        public void Seek(MediaTime time, int? trackNumber = null) => _read = false;

        public void Dispose()
        {
        }
    }

    /// <summary>A stream over bytes that counts synchronous reads once watched, caps each read, and can cancel after some reads.</summary>
    private sealed class TestStream(byte[] data, bool seekable, int maxRead) : Stream
    {
        private long _position;
        private CancellationTokenSource? _cancel;
        private int _cancelAfter;

        public bool Watch { get; set; }

        public long SyncReads { get; private set; }

        public int LargestRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => seekable;

        public override bool CanWrite => false;

        public override long Length => seekable ? data.Length : throw new NotSupportedException();

        public override long Position
        {
            get => seekable ? _position : throw new NotSupportedException();
            set => _position = seekable ? value : throw new NotSupportedException();
        }

        public void CancelAfterReads(CancellationTokenSource? cancel, int reads) => (_cancel, _cancelAfter) = (cancel, reads);

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (Watch)
            {
                SyncReads++;
            }

            return Take(buffer);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_cancel is not null && --_cancelAfter < 0)
            {
                _cancel.Cancel();
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return ValueTask.FromCanceled<int>(cancellationToken);
            }

            return ValueTask.FromResult(Take(buffer.Span));
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin)
        {
            if (!seekable)
            {
                throw new NotSupportedException();
            }

            _position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                _ => data.Length + offset,
            };
            return _position;
        }

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Take(Span<byte> buffer)
        {
            LargestRead = Math.Max(LargestRead, buffer.Length);
            int n = (int)Math.Clamp(data.Length - _position, 0, Math.Min(buffer.Length, maxRead));
            data.AsSpan((int)_position, n).CopyTo(buffer);
            _position += n;
            return n;
        }
    }
}
