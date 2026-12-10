using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using Egami.Video.Containers;
using Egami.Video.Subtitles;

namespace Egami.Video.Tests.Containers;

/// <summary>
/// The HLS options of <see cref="Mp4SegmentWriter"/>: every mode is read back through Egami.Video's own HLS reader and compared
/// with the input, and every playlist is checked against the spec's rules the writer follows (draft-pantos-hls-rfc8216bis-22).
/// </summary>
public class HlsWriterTests
{
    private static readonly byte[] KnownKey = [.. Enumerable.Range(0, 16).Select(i => (byte)i)];

    private static string PathOf(string clip) => Path.Combine(Corpus.Directory, "mp4", clip);

    /// <summary>Ten seconds of H.264 and AAC with a keyframe each second: long enough for a live window to slide.</summary>
    private static string TenSeconds => Path.Combine(Corpus.Directory, "hls", "live", "index.m3u8");

    [Fact]
    public void NoHlsOptionsWritesTheSameBytesAsBefore()
    {
        Output plain = Write(PathOf("mp4-h264-aac.mp4"), null);
        Output vod = Write(PathOf("mp4-h264-aac.mp4"), new HlsWriteOptions());
        Assert.Equal(plain.Files["video1-00001.m4s"], vod.Files["video1-00001.m4s"]);
        Assert.Equal(plain.Files["video1-init.mp4"], vod.Files["video1-init.mp4"]);
        Assert.DoesNotContain("MEDIA-SEQUENCE", plain.Text("video1.m3u8"), StringComparison.Ordinal);
        Assert.Contains("#EXT-X-MEDIA-SEQUENCE:0\n", vod.Text("video1.m3u8"), StringComparison.Ordinal);
    }

    public static TheoryData<string> Modes => ["vod", "event", "live-endlist", "byterange", "aes-random", "aes-sequence", "aes-rotation", "aes-byterange", "pdt"];

    [Theory]
    [MemberData(nameof(Modes))]
    public void EveryModeReadsBackWithTheInputsPackets(string mode)
    {
        HlsWriteOptions options = mode switch
        {
            "vod" => new(),
            "event" => new() { PlaylistType = HlsPlaylistType.Event },
            "live-endlist" => new() { PlaylistType = HlsPlaylistType.None, WindowSegments = 1000 },
            "byterange" => new() { ByteRanges = true },
            "aes-random" => new() { Encryption = new HlsEncryption() },
            "aes-sequence" => new() { Encryption = new HlsEncryption { Key = KnownKey, KeyUri = "https://keys.test/k", Iv = HlsIvMode.MediaSequence } },
            "aes-rotation" => new() { Encryption = new HlsEncryption { KeyRotation = 2 } },
            "aes-byterange" => new() { ByteRanges = true, Encryption = new HlsEncryption { Iv = HlsIvMode.MediaSequence } },
            "pdt" => new() { PlaylistType = HlsPlaylistType.Event, ProgramDateTime = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero) },
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
        string path = PathOf("mp4-h264-aac.mp4");
        Output output = Write(path, options);
        output.CheckPlaylists();
        if (mode == "aes-sequence")
        {
            output.Files["https://keys.test/k"] = KnownKey;
        }

        CheckPackets(path, output);
        if (mode == "aes-rotation")
        {
            Assert.Contains("key1.key", output.Files.Keys);
            Assert.Contains("key2.key", output.Files.Keys);
            Assert.Contains("URI=\"key2.key\"", output.Text("video1.m3u8"), StringComparison.Ordinal);
        }

        if (mode == "pdt")
        {
            Assert.Contains("#EXT-X-PROGRAM-DATE-TIME:2026-12-08T12:00:00.000Z\n", output.Text("video1.m3u8"), StringComparison.Ordinal);
        }

        if (mode.Contains("byterange", StringComparison.Ordinal))
        {
            Assert.DoesNotContain(output.Files.Keys, k => k.EndsWith(".m4s", StringComparison.Ordinal));
            Assert.Contains("#EXT-X-MAP:URI=\"video1.mp4\",BYTERANGE=\"", output.Text("video1.m3u8"), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void EncryptionMatchesAesCbcWithTheKeyAndSequenceIv()
    {
        string path = PathOf("mp4-h264-aac.mp4");
        Output plain = Write(path, new HlsWriteOptions());
        Output secret = Write(path, new HlsWriteOptions { Encryption = new HlsEncryption { Key = KnownKey, KeyUri = "key.bin", Iv = HlsIvMode.MediaSequence } });
        Assert.Equal(plain.Files["video1-init.mp4"], secret.Files["video1-init.mp4"]);
        string media = secret.Text("video1.m3u8");
        Assert.True(media.IndexOf("#EXT-X-MAP", StringComparison.Ordinal) < media.IndexOf("#EXT-X-KEY", StringComparison.Ordinal), "the init segment comes before the key, so it stays clear");
        Assert.Single(media.Split('\n'), l => l.StartsWith("#EXT-X-KEY:METHOD=AES-128,URI=\"key.bin\"", StringComparison.Ordinal));
        int checkedSegments = 0;
        foreach ((string name, byte[] clear) in plain.Files.Where(f => f.Key.EndsWith(".m4s", StringComparison.Ordinal)))
        {
            long sequence = int.Parse(name[^9..^4], CultureInfo.InvariantCulture) - 1;
            byte[] iv = new byte[16];
            System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(iv.AsSpan(8), sequence);
            byte[] cipher = secret.Files[name];
            Assert.Equal((clear.Length / 16 + 1) * 16, cipher.Length);

            // The first block by hand: AES of the first 16 clear bytes XOR the IV (CBC), with the raw block cipher.
            using Aes aes = Aes.Create();
            aes.Key = KnownKey;
            byte[] block = [.. clear.Take(16).Select((b, i) => (byte)(b ^ iv[i]))];
            Assert.Equal(aes.EncryptEcb(block, PaddingMode.None), cipher[..16]);
            Assert.Equal(clear, aes.DecryptCbc(cipher, iv, PaddingMode.PKCS7));
            checkedSegments++;
        }

        Assert.True(checkedSegments >= 4);
    }

    [Fact]
    public void RandomIvsAreWrittenBeforeEachSegment()
    {
        Output output = Write(PathOf("mp4-h264-aac.mp4"), new HlsWriteOptions { Encryption = new HlsEncryption() });
        string[] lines = output.Text("video1.m3u8").Split('\n');
        int segments = lines.Count(l => l.EndsWith(".m4s", StringComparison.Ordinal));
        List<string> ivs = [.. lines.Where(l => l.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal)).Select(l => l[(l.IndexOf("IV=0x", StringComparison.Ordinal) + 5)..])];
        Assert.Equal(segments, ivs.Count);
        Assert.All(ivs, iv => Assert.Equal(32, iv.Length));
        Assert.Equal(ivs.Count, ivs.Distinct().Count());
        Assert.Equal(16, output.Files["key1.key"].Length);
    }

    [Fact]
    public void LivePlaylistSlidesItsWindowAndDeletesOldSegments()
    {
        List<string> deleted = [];
        Output output = new();
        void Delete(string name)
        {
            // Only a segment that the current playlist no longer lists.
            string playlist = name[..name.IndexOf('-', StringComparison.Ordinal)] + ".m3u8";
            Assert.DoesNotContain(name, output.Text(playlist), StringComparison.Ordinal);
            deleted.Add(name);
        }

        HlsWriteOptions options = new() { PlaylistType = HlsPlaylistType.None, WindowSegments = 3, DeleteOldSegments = true, Delete = Delete, EndListOnFinish = false };
        Write(TenSeconds, options, TimeSpan.FromSeconds(1), into: output);
        List<string> versions = output.History["video1.m3u8"];
        Assert.True(versions.Count >= 10, $"{versions.Count} versions");
        long previous = -1;
        foreach (string text in versions)
        {
            Output.CheckPlaylist("video1.m3u8", text);
            HlsPlaylist playlist = HlsPlaylist.Parse(text);
            Assert.DoesNotContain("#EXT-X-ENDLIST", text, StringComparison.Ordinal);
            Assert.DoesNotContain("#EXT-X-PLAYLIST-TYPE", text, StringComparison.Ordinal);

            // At least three target durations, and no more than the window unless that needs it.
            double total = playlist.Segments.Sum(s => s.Duration.Seconds);
            if (playlist.MediaSequence > 0)
            {
                Assert.True(total >= 3 * playlist.TargetDuration!.Value.Seconds || playlist.Segments.Count <= 3, $"window {total} s");
            }

            Assert.True(playlist.MediaSequence >= previous);
            previous = playlist.MediaSequence;
        }

        foreach (HlsSegment segment in HlsPlaylist.Parse(versions[^1]).Segments)
        {
            Assert.DoesNotContain(segment.Uri.OriginalString, deleted);
        }

        Assert.True(previous > 0);
        Assert.NotEmpty(deleted);
        Assert.Equal("video1-00001.m4s", deleted[0]);

        // A segment is deleted only once a window has passed since it left the playlist.
        HlsPlaylist last = HlsPlaylist.Parse(versions[^1]);
        long newestDeleted = deleted.Max(d => long.Parse(d[^9..^4], CultureInfo.InvariantCulture)) - 1;
        Assert.True(last.MediaSequence - newestDeleted > 3, $"deleted {newestDeleted}, window starts {last.MediaSequence}");

        string master = output.Text("master.m3u8");
        Assert.Contains("video1.m3u8", master, StringComparison.Ordinal);
    }

    [Fact]
    public void LiveFinishesWithEndListByDefault()
    {
        Output output = Write(TenSeconds, new HlsWriteOptions { PlaylistType = HlsPlaylistType.None, WindowSegments = 2 }, TimeSpan.FromSeconds(1));
        Assert.All(output.History["video1.m3u8"].SkipLast(1), t => Assert.DoesNotContain("ENDLIST", t, StringComparison.Ordinal));
        Assert.EndsWith("#EXT-X-ENDLIST\n", output.Text("video1.m3u8"), StringComparison.Ordinal);
        output.CheckPlaylists();
    }

    [Fact]
    public void EventPlaylistGrowsAndKeepsEverySegment()
    {
        Output output = Write(TenSeconds, new HlsWriteOptions { PlaylistType = HlsPlaylistType.Event }, TimeSpan.FromSeconds(1));
        List<string> versions = output.History["video1.m3u8"];
        for (int i = 1; i < versions.Count; i++)
        {
            Assert.StartsWith(versions[i - 1].Replace("#EXT-X-ENDLIST\n", "", StringComparison.Ordinal), versions[i], StringComparison.Ordinal);
            Assert.Contains("#EXT-X-PLAYLIST-TYPE:EVENT\n", versions[i], StringComparison.Ordinal);
        }

        // The multivariant playlist once players can start, and again at the end with the measured bandwidths.
        Assert.Equal(2, output.History["master.m3u8"].Count);
    }

    [Fact]
    public void AFolderGetsPlaylistsReplacedWholeAndOldSegmentsDeleted()
    {
        string folder = Path.Combine(Path.GetTempPath(), "egami-hls-live-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (IDemuxer demuxer = MediaFile.OpenDemuxer(TenSeconds))
            {
                TrackInfo[] tracks = [.. demuxer.Tracks.Where(t => t.Kind == TrackKind.Video)];
                HlsWriteOptions hls = new() { PlaylistType = HlsPlaylistType.None, WindowSegments = 2, DeleteOldSegments = true };
                using Mp4SegmentWriter writer = new(folder, tracks, null, new Mp4SegmentOptions { SegmentDuration = TimeSpan.FromSeconds(1), Playlists = SegmentPlaylists.Hls, Hls = hls });
                while (demuxer.ReadPacket() is { } packet)
                {
                    using (packet)
                    {
                        if (packet.TrackNumber == tracks[0].Number)
                        {
                            writer.WritePacket(packet);
                        }
                    }
                }
            }

            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
            Assert.False(File.Exists(Path.Combine(folder, "video1-00001.m4s")));
            HlsPlaylist playlist = HlsPlaylist.Parse(File.ReadAllText(Path.Combine(folder, "video1.m3u8")));
            Assert.All(playlist.Segments, s => Assert.True(File.Exists(Path.Combine(folder, s.Uri.OriginalString)), s.Uri.OriginalString));
            using IDemuxer back = MediaFile.OpenDemuxer(Path.Combine(folder, "master.m3u8"));
            Assert.NotEmpty(HlsTests.ReadAll(back));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IFramePlaylistsAddressEachSegmentsKeyframe(bool byteRanges)
    {
        string path = PathOf("mp4-h264-aac.mp4");
        Output output = Write(path, new HlsWriteOptions { IFramePlaylists = true, ByteRanges = byteRanges });
        output.CheckPlaylists();
        string master = output.Text("master.m3u8");
        Assert.Contains("#EXT-X-I-FRAME-STREAM-INF:BANDWIDTH=", master, StringComparison.Ordinal);
        Assert.Contains("URI=\"video1-iframes.m3u8\"", master, StringComparison.Ordinal);
        Assert.DoesNotContain("audio2-iframes", master, StringComparison.Ordinal);
        HlsPlaylist iframes = HlsPlaylist.Parse(output.Text("video1-iframes.m3u8"));
        Assert.True(iframes.IsIFramesOnly);
        Assert.NotNull(iframes.Segments[0].Map);

        using IDemuxer original = MediaFile.OpenDemuxer(path);
        int video = original.Tracks.First(t => t.Kind == TrackKind.Video).Number;
        List<byte[]> keyframes = [.. HlsTests.ReadAll(original).Where(p => p.TrackNumber == video && p.IsKeyframe).Select(p => p.Data.ToArray())];
        Assert.Equal(HlsPlaylist.Parse(output.Text("video1.m3u8")).Segments.Count, iframes.Segments.Count);
        byte[] init = Range(output.Files, iframes.Segments[0].Map!.Uri.OriginalString, iframes.Segments[0].Map!.Range);
        foreach (HlsSegment segment in iframes.Segments)
        {
            HlsByteRange range = segment.Range!.Value;
            byte[] part = Range(output.Files, segment.Uri.OriginalString, range);
            Assert.False(part.AsSpan().IndexOf("moov"u8) >= 0, "an I-frame range leaves out the init segment");

            // The range ends where the keyframe's data does: its last bytes are the sample's.
            byte[] sample = keyframes.First(k => part.AsSpan().EndsWith(k));
            Assert.NotNull(sample);
            _ = init;
        }
    }

    [Fact]
    public void SubtitleTracksBecomeWebVttSegmentsReadBackAsTheInputsCues()
    {
        string path = PathOf("mp4-movtext.mp4");
        Output output = Write(path, new HlsWriteOptions(), TimeSpan.FromSeconds(0.2));
        output.CheckPlaylists();
        string master = output.Text("master.m3u8");
        Assert.Contains("#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID=\"subtitles\",NAME=\"eng\",LANGUAGE=\"eng\"", master, StringComparison.Ordinal);
        Assert.Contains("SUBTITLES=\"subtitles\"", master, StringComparison.Ordinal);
        string subtitles = output.Text("subtitles2.m3u8");
        int vtt = subtitles.Split('\n').Count(l => l.EndsWith(".vtt", StringComparison.Ordinal));
        Assert.Equal(HlsPlaylist.Parse(output.Text("video1.m3u8")).Segments.Count, vtt);
        // Each cue has an identifier of its own, the same in every segment it is written in: hls.js drops a cue whose
        // identifier it already has.
        Dictionary<string, string> ids = [];
        foreach ((string name, byte[] bytes) in output.Files.Where(f => f.Key.EndsWith(".vtt", StringComparison.Ordinal)))
        {
            string text = Encoding.UTF8.GetString(bytes);
            Assert.StartsWith("WEBVTT\nX-TIMESTAMP-MAP=MPEGTS:0,LOCAL:00:00:00.000\n", text, StringComparison.Ordinal);
            string[] lines = text.Split('\n');
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Contains("-->", StringComparison.Ordinal))
                {
                    Assert.NotEqual("", lines[i - 1]);
                    Assert.Equal(lines[i], ids.TryAdd(lines[i - 1], lines[i]) ? lines[i] : ids[lines[i - 1]]);
                }
            }

            _ = name;
        }

        Assert.True(ids.Count > 1, $"{ids.Count} cue identifiers");

        SubtitleDocument expected;
        using (IDemuxer original = MediaFile.OpenDemuxer(path))
        {
            expected = SubtitleDocument.ReadTrack(original, original.Tracks.First(t => t.Kind == TrackKind.Subtitle));
        }

        using IDemuxer back = output.Open();
        TrackInfo track = back.Tracks.First(t => t.Kind == TrackKind.Subtitle);
        SubtitleDocument actual = SubtitleDocument.ReadTrack(back, track);
        Assert.Equal(expected.Cues.Select(c => c.PlainText), actual.Cues.Select(c => c.PlainText));
        for (int i = 0; i < expected.Cues.Count; i++)
        {
            Assert.InRange(Math.Abs((expected.Cues[i].Start - actual.Cues[i].Start).Seconds), 0, 0.002);
            Assert.InRange(Math.Abs((expected.Cues[i].End - actual.Cues[i].End).Seconds), 0, 0.002);
        }
    }

    [Fact]
    public void RefusedCombinationsSayWhy()
    {
        TrackInfo video = new VideoTrackInfo { Number = 1, Kind = TrackKind.Video, CodecId = CodecIds.Avc, TimeBase = new Rational(1, 25), Width = 16, Height = 16 };
        Mp4SegmentWriter Make(HlsWriteOptions hls, SegmentPlaylists playlists = SegmentPlaylists.Hls) =>
            new(_ => new MemoryStream(), [video], null, new Mp4SegmentOptions { Playlists = playlists, Hls = hls });
        Assert.Contains("DASH", Assert.Throws<NotSupportedException>(() => Make(new() { ByteRanges = true }, SegmentPlaylists.Hls | SegmentPlaylists.Dash)).Message, StringComparison.Ordinal);
        Assert.Contains("DASH", Assert.Throws<NotSupportedException>(() => Make(new() { Encryption = new HlsEncryption() }, SegmentPlaylists.Hls | SegmentPlaylists.Dash)).Message, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() => Make(new() { ByteRanges = true, PlaylistType = HlsPlaylistType.None, DeleteOldSegments = true }));
        Assert.Throws<NotSupportedException>(() => Make(new() { IFramePlaylists = true, Encryption = new HlsEncryption() }));
        Assert.Throws<ArgumentException>(() => Make(new() { Encryption = new HlsEncryption { Key = new byte[15], KeyUri = "k" } }));
        Assert.Throws<ArgumentException>(() => Make(new() { Encryption = new HlsEncryption { Key = KnownKey } }));
        Assert.Throws<ArgumentException>(() => Make(new() { Encryption = new HlsEncryption { Key = KnownKey, KeyUri = "k", KeyRotation = 2 } }));
        Assert.Throws<ArgumentException>(() => Make(new() { DeleteOldSegments = true }));
        Assert.Throws<ArgumentException>(() => Make(new(), SegmentPlaylists.Dash));
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(new() { WindowSegments = 0 }));
        TrackInfo bitmap = new() { Number = 2, Kind = TrackKind.Subtitle, CodecId = "S_HDMV/PGS", TimeBase = new Rational(1, 1000) };
        Assert.Throws<NotSupportedException>(() => new Mp4SegmentWriter(_ => new MemoryStream(), [video, bitmap], null, new Mp4SegmentOptions { Playlists = SegmentPlaylists.Hls, Hls = new() }));
    }

    private static byte[] Range(Dictionary<string, byte[]> files, string name, HlsByteRange? range)
    {
        byte[] file = files[name];
        return range is { } r ? file[(int)r.Offset..(int)r.End] : file;
    }

    /// <summary>Checks that the HLS output holds every audio and video packet of the input, with the same bytes, flags and times.</summary>
    private static void CheckPackets(string path, Output output)
    {
        using IDemuxer original = MediaFile.OpenDemuxer(path);
        List<EncodedPacket> before = HlsTests.ReadAll(original);
        using IDemuxer back = output.Open();
        List<EncodedPacket> after = HlsTests.ReadAll(back);
        // The reader may start the time line elsewhere; the tracks keep their times against each other.
        double? shift = null;
        foreach (TrackKind kind in new[] { TrackKind.Video, TrackKind.Audio })
        {
            int a = original.Tracks.First(t => t.Kind == kind).Number, b = back.Tracks.First(t => t.Kind == kind).Number;
            List<EncodedPacket> x = [.. before.Where(p => p.TrackNumber == a)], y = [.. after.Where(p => p.TrackNumber == b)];
            Assert.Equal(x.Count, y.Count);
            shift ??= y[0].Timestamp.Seconds - x[0].Timestamp.Seconds;
            for (int i = 0; i < x.Count; i++)
            {
                Assert.True(x[i].Data.Span.SequenceEqual(y[i].Data.Span), $"{kind} packet {i}: bytes differ");
                Assert.Equal(x[i].IsKeyframe, y[i].IsKeyframe);
                Assert.InRange(y[i].Timestamp.Seconds - x[i].Timestamp.Seconds - shift.Value, -0.0005, 0.0005);
            }
        }

        foreach (EncodedPacket p in before.Concat(after))
        {
            p.Dispose();
        }
    }

    /// <summary>Writes a clip as HLS into memory, keeping each version of each playlist.</summary>
    private static Output Write(string path, HlsWriteOptions? hls, TimeSpan? segment = null, bool skipSubtitles = false, Output? into = null)
    {
        Output output = into ?? new();
        using IDemuxer demuxer = MediaFile.OpenDemuxer(path);
        TrackInfo[] tracks = [.. demuxer.Tracks.Where(t => t.Kind is TrackKind.Audio or TrackKind.Video || (t.Kind == TrackKind.Subtitle && hls is not null && !skipSubtitles))];
        Mp4SegmentOptions options = new() { SegmentDuration = segment ?? TimeSpan.FromSeconds(0.2), Playlists = SegmentPlaylists.Hls, Hls = hls };
        using (Mp4SegmentWriter writer = new(output.Open, tracks, demuxer.Info.Metadata, options))
        {
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    if (tracks.Any(t => t.Number == packet.TrackNumber))
                    {
                        writer.WritePacket(packet);
                    }
                }
            }
        }

        return output;
    }

    /// <summary>The files written, by name; for playlists, each version.</summary>
    internal sealed class Output
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        public Dictionary<string, List<string>> History { get; } = [];

        public string Text(string name) => Encoding.UTF8.GetString(Files[name]);

        public Stream Open(string name) => new Capture(this, name);

        /// <summary>Opens master.m3u8 with the HLS reader, serving every file from memory.</summary>
        public IDemuxer Open()
        {
            HlsFormat format = new()
            {
                Open = (request, _) =>
                {
                    string name = request.Uri.OriginalString;
                    Assert.True(Files.ContainsKey(name), $"the playlists name {name}, which was not written");
                    MemoryStream stream = new(Files[name]);
                    if (request.Range is { } range)
                    {
                        stream.Position = range.Offset;
                    }

                    return Task.FromResult<Stream>(stream);
                },
            };
            return format.OpenDemuxer(new MemoryStream(Files["master.m3u8"]), MediaContext.Default, leaveOpen: false);
        }

        public void CheckPlaylists()
        {
            foreach ((string name, List<string> versions) in History)
            {
                foreach (string text in versions)
                {
                    CheckPlaylist(name, text);
                }
            }
        }

        /// <summary>The spec's rules the writer follows (rfc8216bis 4.4.3.1, 4.4.4.4, 4.4.4.5, 4.4.6.2 and section 8).</summary>
        public static void CheckPlaylist(string name, string text)
        {
            string[] lines = text.Split('\n');
            Assert.Equal("#EXTM3U", lines[0]);
            Assert.Equal("#EXT-X-VERSION:7", lines[1]);
            Assert.Equal("", lines[^1]);
            if (name == "master.m3u8")
            {
                Assert.All(lines.Where(l => l.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal)), l => Assert.Contains("BANDWIDTH=", l, StringComparison.Ordinal));
                return;
            }

            int target = int.Parse(lines.Single(l => l.StartsWith("#EXT-X-TARGETDURATION:", StringComparison.Ordinal))[22..], CultureInfo.InvariantCulture);
            Assert.True(target >= 1);
            int firstSegment = Array.FindIndex(lines, l => l.StartsWith("#EXTINF:", StringComparison.Ordinal));
            Assert.True(Array.FindIndex(lines, l => l.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.Ordinal)) is var at && at >= 0 && (firstSegment < 0 || at < firstSegment));
            foreach (string line in lines.Where(l => l.StartsWith("#EXTINF:", StringComparison.Ordinal)))
            {
                double duration = double.Parse(line[8..^1], CultureInfo.InvariantCulture);
                Assert.True(Math.Round(duration, MidpointRounding.AwayFromZero) <= target, $"{name}: {line} past target {target}");
            }

            int map = Array.FindIndex(lines, l => l.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal));
            int key = Array.FindIndex(lines, l => l.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal));
            if (map >= 0 && key >= 0)
            {
                Assert.True(map < key, $"{name}: EXT-X-MAP after EXT-X-KEY would encrypt the init segment");
            }

            if (text.Contains("#EXT-X-ENDLIST", StringComparison.Ordinal))
            {
                Assert.Equal("#EXT-X-ENDLIST", lines[^2]);
            }

            foreach (string line in lines.Where(l => l.StartsWith("#EXT-X-PROGRAM-DATE-TIME:", StringComparison.Ordinal)))
            {
                Assert.True(DateTimeOffset.TryParseExact(line[25..], "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _), line);
            }

            HlsPlaylist playlist = HlsPlaylist.Parse(text);
            Assert.False(playlist.IsMultivariant);
        }

        private sealed class Capture(Output owner, string name) : MemoryStream
        {
            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    byte[] bytes = ToArray();
                    if (name.EndsWith(".mp4", StringComparison.Ordinal) && owner.Files.TryGetValue(name, out _) && Length == 0)
                    {
                        return;
                    }

                    owner.Files[name] = bytes;
                    if (name.EndsWith(".m3u8", StringComparison.Ordinal))
                    {
                        if (!owner.History.TryGetValue(name, out List<string>? versions))
                        {
                            owner.History[name] = versions = [];
                        }

                        versions.Add(Encoding.UTF8.GetString(bytes));
                    }
                }

                base.Dispose(disposing);
            }
        }
    }
}
