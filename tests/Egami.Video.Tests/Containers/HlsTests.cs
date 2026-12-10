using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Egami.Video.Containers;

namespace Egami.Video.Tests.Containers;

/// <summary>
/// The HLS reader against ffprobe's packets for the playlists of tools/video/make-hls-fixtures.py (FFmpeg as a black box), and
/// against copies of them changed here.
/// </summary>
public class HlsTests
{
    internal static readonly string Folder = Path.Combine(Corpus.Directory, "hls");

    public static TheoryData<string> Fixtures => new() { "ts", "fmp4", "single-ts", "single-fmp4", "aes", "master" };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void PacketsMatchFfprobe(string fixture)
    {
        Reference reference = Reference.Read(fixture);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, reference.Playlist));
        Assert.Equal("HLS", demuxer.Info.FormatName);
        Assert.True(demuxer.CanSeek);
        reference.Check(demuxer.Tracks, ReadAll(demuxer), exactTimes: true);
    }

    [Fact]
    public void PackedAacIsPlacedByItsId3Timestamp()
    {
        Reference reference = Reference.Read("packed-aac");
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, reference.Playlist));
        List<EncodedPacket> packets = ReadAll(demuxer);
        reference.Check(demuxer.Tracks, packets, exactTimes: false);

        // The script stamps 1.4 s on the first segment and 1024 samples a frame after it: every frame lands on its sample.
        Assert.Equal("1.400000", demuxer.Info.Tags["start_time"]);
        for (int i = 0; i < packets.Count; i++)
        {
            Assert.Equal(i * 1024 / 48000.0, packets[i].Timestamp.Seconds, 9);
        }

        Dispose(packets);
    }

    [Fact]
    public void PackedMp3WithoutTimestampsFollowsTheDurations()
    {
        // FFmpeg's segment muxer writes each segment as an MP3 file with its own Xing frame: Egami reads them as its MP3
        // reader reads each file, so the reference is that, not ffprobe's hls demuxer.
        string folder = Path.Combine(Folder, "packed-mp3");
        HlsPlaylist playlist = HlsPlaylist.Parse(File.ReadAllText(Path.Combine(folder, "index.m3u8")));
        List<byte[]> expected = [];
        foreach (HlsSegment segment in playlist.Segments)
        {
            using IDemuxer one = MediaFile.OpenDemuxer(Path.Combine(folder, segment.Uri.OriginalString));
            expected.AddRange(ReadAll(one).Select(p => p.Data.ToArray()));
        }

        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(folder, "index.m3u8"));
        Assert.Equal(CodecIds.Mp3, demuxer.Tracks[0].CodecId);
        List<EncodedPacket> packets = ReadAll(demuxer);
        Assert.Equal(expected.Count, packets.Count);
        Assert.All(expected.Zip(packets), p => Assert.True(p.First.AsSpan().SequenceEqual(p.Second.Data.Span)));
        Assert.True(Math.Abs(packets[0].Timestamp.Seconds) < 0.03);
        Assert.All(packets.Zip(packets.Skip(1)), p => Assert.True(p.Second.Timestamp >= p.First.Timestamp));

        // The second segment starts where the first's EXTINF ends.
        double second = playlist.Segments[0].Duration.Seconds;
        Assert.Contains(packets, p => Math.Abs(p.Timestamp.Seconds - second) < 0.002);
        Dispose(packets);
    }

    [Fact]
    public void DiscontinuityKeepsTimestampsRising()
    {
        Reference reference = Reference.Read("discontinuity");
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, reference.Playlist));
        List<EncodedPacket> packets = ReadAll(demuxer);
        reference.Check(demuxer.Tracks, packets, exactTimes: false);
        foreach (TrackInfo track in demuxer.Tracks)
        {
            List<EncodedPacket> mine = [.. packets.Where(p => p.TrackNumber == track.Number)];
            Assert.All(mine.Zip(mine.Skip(1)), p => Assert.True((p.Second.DecodeTimestamp ?? p.Second.Timestamp) > (p.First.DecodeTimestamp ?? p.First.Timestamp)));
        }

        // The second clip's encoder times are 30 s on; it starts where the first clip's three seconds of EXTINF end, moved on as
        // far as the first clip's audio runs past them, so no track goes back.
        Reference.Lane lane = reference.Lanes[0];
        double origin = lane.Packets.Where(p => p.Seconds(lane) < 20).Min(p => p.Seconds(lane));
        double regionStart = lane.Packets.Where(p => p.Seconds(lane) > 20).Min(p => p.Seconds(lane));
        List<double> moves = [];
        foreach ((Reference.Packet expected, EncodedPacket mine) in reference.Pairs(demuxer.Tracks, packets))
        {
            double raw = expected.Seconds(lane);
            if (raw < 20)
            {
                Assert.Equal(raw - origin, mine.Timestamp.Seconds, 6);
            }
            else
            {
                moves.Add(mine.Timestamp.Seconds - (raw - regionStart));
            }
        }

        Assert.True(moves.Max() - moves.Min() < 1e-6);
        Assert.InRange(moves[0], 3.0, 3.05);
        Dispose(packets);
    }

    [Fact]
    public void MasterPlaylistReadsTheBestVariantAndItsRenditions()
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, "master", "master.m3u8"));
        Assert.Equal(3, demuxer.Tracks.Count);
        VideoTrackInfo video = Assert.IsType<VideoTrackInfo>(demuxer.Tracks[0]);
        Assert.Equal((320, 240), (video.Width, video.Height));
        AudioTrackInfo audio = Assert.IsType<AudioTrackInfo>(demuxer.Tracks[1]);
        Assert.Equal("nor", audio.Language);
        Assert.Equal("audio_2", audio.Name);
        Assert.True(audio.IsDefault);
        TrackInfo subtitles = demuxer.Tracks[2];
        Assert.Equal(TrackKind.Subtitle, subtitles.Kind);
        Assert.Equal(CodecIds.WebVtt, subtitles.CodecId);
        Assert.False(subtitles.IsDefault);
        Assert.Equal("0", demuxer.Info.Tags["hls_variant"]);
        Assert.StartsWith("bandwidth=356447 resolution=320x240 codecs=avc1.64000d,mp4a.40.2 uri=file:///", demuxer.Info.Tags["hls_variant_0"]);
        Assert.StartsWith("bandwidth=135359 resolution=160x120", demuxer.Info.Tags["hls_variant_1"]);
        Assert.Equal(3.0, demuxer.Info.Duration!.Value.Seconds, 6);

        List<EncodedPacket> packets = ReadAll(demuxer);
        List<string> cues = [.. packets.Where(p => p.TrackNumber == 3).Select(p => Encoding.UTF8.GetString(p.Data.Span))];
        Assert.Equal(["Hello", "World"], cues);

        // Interleaved by decode time across the three playlists.
        Assert.All(packets.Zip(packets.Skip(1)), p => Assert.True((p.Second.DecodeTimestamp ?? p.Second.Timestamp) >= (p.First.DecodeTimestamp ?? p.First.Timestamp) - MediaTime.FromSeconds(1.1)));
        Dispose(packets);
    }

    [Theory]
    [InlineData("max-height", 160)]
    [InlineData("index", 160)]
    [InlineData("max-bandwidth", 160)]
    [InlineData("custom", 320)]
    [InlineData("highest", 320)]
    public void VariantSelectorPicksAnother(string selector, int width)
    {
        HlsFormat format = new()
        {
            Variant = selector switch
            {
                "max-height" => HlsVariantSelector.MaxHeight(200),
                "index" => HlsVariantSelector.Index(1),
                "max-bandwidth" => HlsVariantSelector.MaxBandwidth(200_000),
                "custom" => HlsVariantSelector.Custom(v => v.First(x => x.Codecs!.Contains("avc1.64000d", StringComparison.Ordinal))),
                _ => HlsVariantSelector.HighestBandwidth,
            },
        };
        using IDemuxer demuxer = format.OpenDemuxer(File.OpenRead(Path.Combine(Folder, "master", "master.m3u8")), MediaContext.Default, leaveOpen: false);
        Assert.Equal(width, Assert.IsType<VideoTrackInfo>(demuxer.Tracks[0]).Width);
    }

    [Fact]
    public void SeeksToTheKeyframeBefore()
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, "ts", "index.m3u8"));
        List<EncodedPacket> all = ReadAll(demuxer);
        int video = demuxer.Tracks.First(t => t.Kind == TrackKind.Video).Number;
        List<MediaTime> keyframes = [.. all.Where(p => p.TrackNumber == video && p.IsKeyframe).Select(p => p.Timestamp)];
        Assert.Equal(3, keyframes.Count);
        Dispose(all);

        foreach (double target in new[] { 0.0, 0.5, 1.5, 2.2, 2.99, 10 })
        {
            demuxer.Seek(MediaTime.FromSeconds(target));
            EncodedPacket first = NextOf(demuxer, video);
            MediaTime expected = keyframes.Last(k => k <= MediaTime.FromSeconds(target) || k == keyframes[0]);
            Assert.True(first.IsKeyframe);
            Assert.Equal(expected, first.Timestamp);
            first.Dispose();
        }

        // Audio packets after a seek are not long before the keyframe.
        demuxer.Seek(MediaTime.FromSeconds(1.5));
        List<EncodedPacket> rest = ReadAll(demuxer);
        Assert.All(rest, p => Assert.True(p.Timestamp > keyframes[1] - MediaTime.FromSeconds(0.5)));
        Dispose(rest);
    }

    [Fact]
    public void SeeksInTheMasterPlaylistAcrossRenditions()
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, "master", "master.m3u8"));
        demuxer.Seek(MediaTime.FromSeconds(2.5));
        List<EncodedPacket> rest = ReadAll(demuxer);
        Assert.True(rest[0].IsKeyframe);
        Assert.Contains(rest, p => p.TrackNumber == 2);
        Assert.Contains(rest, p => p.TrackNumber == 3);
        Dispose(rest);
    }

    [Fact]
    public void StreamsNeedABaseUriOrResolver()
    {
        string path = Path.Combine(Folder, "ts", "index.m3u8");
        Assert.Throws<NotSupportedException>(() => MediaFile.OpenDemuxer(new MemoryStream(File.ReadAllBytes(path))));

        HlsFormat withBase = new() { BaseUri = new Uri(Path.GetFullPath(path)) };
        using IDemuxer demuxer = withBase.OpenDemuxer(new MemoryStream(File.ReadAllBytes(path)), MediaContext.Default, leaveOpen: false);
        Reference.Read("ts").Check(demuxer.Tracks, ReadAll(demuxer), exactTimes: true);
    }

    [Theory]
    [InlineData("ts")]
    [InlineData("single-fmp4")]
    public void ResolverServesEveryRequest(string fixture)
    {
        Reference reference = Reference.Read(fixture);
        string folder = Path.Combine(Folder, fixture);
        List<HlsRequest> requests = [];
        HlsFormat format = new()
        {
            Open = (request, _) =>
            {
                requests.Add(request);
                Assert.False(request.Uri.IsAbsoluteUri);
                byte[] file = File.ReadAllBytes(Path.Combine(folder, request.Uri.OriginalString));
                Stream stream = new MemoryStream(file);
                if (request.Range is { } range)
                {
                    stream.Position = range.Offset;
                }

                return Task.FromResult(stream);
            },
        };
        using IDemuxer demuxer = format.OpenDemuxer(File.OpenRead(Path.Combine(folder, "index.m3u8")) is var s ? new MemoryStream(ReadToEnd(s)) : null!, MediaContext.Default, leaveOpen: false);
        reference.Check(demuxer.Tracks, ReadAll(demuxer), exactTimes: true);
        Assert.Contains(requests, r => r.Kind == HlsResourceKind.Segment);
        if (fixture == "single-fmp4")
        {
            Assert.Contains(requests, r => r.Kind == HlsResourceKind.InitializationSection && r.Range == new HlsByteRange(0, 1353));
            Assert.All(requests, r => Assert.NotNull(r.Range));
        }
    }

    [Fact]
    public void KeysCallbackGivesTheKey()
    {
        string folder = Copy("aes");
        File.Delete(Path.Combine(folder, "key.bin"));
        List<Uri> asked = [];
        HlsFormat format = new()
        {
            Keys = (uri, _) =>
            {
                asked.Add(uri);
                return Task.FromResult(Enumerable.Range(0, 16).Select(i => (byte)i).ToArray());
            },
        };
        using IDemuxer demuxer = format.OpenDemuxer(File.OpenRead(Path.Combine(folder, "index.m3u8")), MediaContext.Default, leaveOpen: false);
        Reference.Read("aes").Check(demuxer.Tracks, ReadAll(demuxer), exactTimes: true);
        Assert.Single(asked);
    }

    [Fact]
    public void WrongKeySkipsTheSegments()
    {
        string folder = Copy("aes");
        File.WriteAllBytes(Path.Combine(folder, "key.bin"), new byte[16]);
        List<MediaWarning> warnings = [];
        Assert.ThrowsAny<EgamiException>(() => MediaFile.OpenDemuxer(Path.Combine(folder, "index.m3u8"), MediaContext.Default with { Warnings = warnings.Add }));
        Assert.Contains(warnings, w => w.Code == "hls-segment-corrupt");
    }

    [Fact]
    public void AesWithTheSequenceNumberAsIV()
    {
        // The TS fixture's segments encrypted here, the IV left out of EXT-X-KEY: each is the media sequence number.
        string folder = Copy("ts");
        byte[] key = RandomNumberGenerator.GetBytes(16);
        File.WriteAllBytes(Path.Combine(folder, "k"), key);
        string playlist = File.ReadAllText(Path.Combine(folder, "index.m3u8"))
            .Replace("#EXT-X-MEDIA-SEQUENCE:0", "#EXT-X-MEDIA-SEQUENCE:7\n#EXT-X-KEY:METHOD=AES-128,URI=\"k\"", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(folder, "index.m3u8"), playlist);
        for (int i = 0; i < 3; i++)
        {
            string segment = Path.Combine(folder, $"seg{i}.ts");
            byte[] iv = new byte[16];
            iv[15] = (byte)(7 + i);
            using Aes aes = Aes.Create();
            aes.Key = key;
            File.WriteAllBytes(segment, aes.EncryptCbc(File.ReadAllBytes(segment), iv, PaddingMode.PKCS7));
        }

        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(folder, "index.m3u8"));
        Reference.Read("ts").Check(demuxer.Tracks, ReadAll(demuxer), exactTimes: true);
    }

    [Theory]
    [InlineData("METHOD=SAMPLE-AES,URI=\"k\"")]
    [InlineData("METHOD=SAMPLE-AES-CTR,URI=\"k\",KEYFORMAT=\"urn:uuid:edef8ba9-79d6-4ace-a3c8-27dcd51d21ed\"")]
    [InlineData("METHOD=AES-128,URI=\"skd://k\",KEYFORMAT=\"com.apple.streamingkeydelivery\"")]
    public void SampleAesAndDrmAreRefused(string key)
    {
        string folder = Copy("ts");
        string path = Path.Combine(folder, "index.m3u8");
        File.WriteAllText(path, File.ReadAllText(path).Replace("#EXT-X-MEDIA-SEQUENCE:0", "#EXT-X-MEDIA-SEQUENCE:0\n#EXT-X-KEY:" + key, StringComparison.Ordinal));
        NotSupportedException e = Assert.Throws<NotSupportedException>(() => MediaFile.OpenDemuxer(path));
        Assert.Contains(key.Contains("KEYFORMAT", StringComparison.Ordinal) ? "DRM" : "SAMPLE-AES", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingSegmentsAreSkippedOrThrow()
    {
        string folder = Copy("ts");
        File.Delete(Path.Combine(folder, "seg1.ts"));
        List<MediaWarning> warnings = [];
        using (IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(folder, "index.m3u8"), MediaContext.Default with { Warnings = warnings.Add }))
        {
            List<EncodedPacket> packets = ReadAll(demuxer);
            Assert.Contains(warnings, w => w.Code == "hls-segment-missing");
            Assert.True(packets.Count is > 100 and < 200);
            Assert.Contains(packets, p => p.Timestamp.Seconds > 2.0);
            Dispose(packets);
        }

        HlsFormat strict = new() { MissingSegments = DecodeErrorMode.Throw };
        using IDemuxer throwing = strict.OpenDemuxer(File.OpenRead(Path.Combine(folder, "index.m3u8")), MediaContext.Default, leaveOpen: false);
        Assert.ThrowsAny<IOException>(() => ReadAll(throwing));
    }

    [Fact]
    public void GapsAreSkipped()
    {
        string folder = Copy("ts");
        string path = Path.Combine(folder, "index.m3u8");
        File.WriteAllText(path, File.ReadAllText(path).Replace("#EXTINF:1.000000,\nseg1.ts", "#EXT-X-GAP\n#EXTINF:1.000000,\nseg1.ts", StringComparison.Ordinal));
        List<MediaWarning> warnings = [];
        using IDemuxer demuxer = MediaFile.OpenDemuxer(path, MediaContext.Default with { Warnings = warnings.Add });
        List<EncodedPacket> packets = ReadAll(demuxer);
        Assert.Contains(warnings, w => w.Code == "hls-gap");
        Assert.DoesNotContain(packets, p => p.Timestamp.Seconds is > 1.2 and < 1.9);
        Dispose(packets);
    }

    [Fact]
    public void SegmentsAreRecognizedByTheirBytes()
    {
        // TS segments named .aac, as FFmpeg's HLS writer names audio-only TS segments.
        string folder = Copy("ts");
        string path = Path.Combine(folder, "index.m3u8");
        for (int i = 0; i < 3; i++)
        {
            File.Move(Path.Combine(folder, $"seg{i}.ts"), Path.Combine(folder, $"seg{i}.aac"));
        }

        File.WriteAllText(path, File.ReadAllText(path).Replace(".ts", ".aac", StringComparison.Ordinal));
        using IDemuxer demuxer = MediaFile.OpenDemuxer(path);
        Reference.Read("ts").Check(demuxer.Tracks, ReadAll(demuxer), exactTimes: true);
    }

    [Fact]
    public void LivePlaylistStartsThreeSegmentsFromTheEnd()
    {
        string folder = Copy("ts");
        string path = Path.Combine(folder, "index.m3u8");
        string live = File.ReadAllText(path).Replace("#EXT-X-PLAYLIST-TYPE:VOD\n", "", StringComparison.Ordinal).Replace("#EXT-X-ENDLIST\n", "", StringComparison.Ordinal);
        File.WriteAllText(path, live);

        // A live playlist on disk is reloaded too, as an encoder writing it would grow it: this one stops growing.
        List<MediaWarning> warnings = [];
        MediaContext context = MediaContext.Default.WithContainer(new HlsFormat { Clock = new HlsHttpTests.TestClock(), MaxStalledReloads = 0 }) with { Warnings = warnings.Add };
        using (IDemuxer demuxer = MediaFile.OpenDemuxer(path, context))
        {
            Assert.False(demuxer.CanSeek);
            Assert.Null(demuxer.Info.Duration);
            Assert.Equal("LIVE", demuxer.Info.Tags["hls_playlist_type"]);
            Assert.Throws<NotSupportedException>(() => demuxer.Seek(MediaTime.Zero));
            List<EncodedPacket> packets = ReadAll(demuxer);
            Assert.Equal(Reference.Read("ts").Lanes[0].Packets.Count, packets.Count);
            Dispose(packets);
            Assert.Equal(["hls-live-stalled"], warnings.Select(w => w.Code));
        }

        HlsFormat one = new() { LiveStartSegments = 1, Clock = new HlsHttpTests.TestClock(), MaxStalledReloads = 0 };
        using IDemuxer last = one.OpenDemuxer(File.OpenRead(path), MediaContext.Default, leaveOpen: false);
        List<EncodedPacket> tail = ReadAll(last);
        Assert.True(tail.Count < 80);
        Assert.True(tail[0].Timestamp.Seconds < 0.1);
        Dispose(tail);
    }

    [Fact]
    public void NetworkPlaylistsNeverReachLocalFiles()
    {
        string local = Path.GetFullPath(Path.Combine(Folder, "ts", "seg0.ts"));
        string playlist = $"#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXTINF:1,\n{new Uri(local)}\n#EXT-X-ENDLIST\n";
        HlsFormat format = new()
        {
            BaseUri = new Uri("https://example.com/live/index.m3u8"),
            Open = (_, _) => Task.FromResult<Stream>(File.OpenRead(local)),
        };
        NotSupportedException e = Assert.Throws<NotSupportedException>(() => format.OpenDemuxer(new MemoryStream(Encoding.UTF8.GetBytes(playlist)), MediaContext.Default, leaveOpen: false));
        Assert.Contains("local file", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DetectedByContentAndExtension()
    {
        foreach (string playlist in new[] { "ts/index.m3u8", "master/master.m3u8" })
        {
            byte[] file = File.ReadAllBytes(Path.Combine(Folder, playlist));
            Assert.True(HlsFormat.Instance.IsMatch(file.AsSpan(0, Math.Min(file.Length, HlsFormat.Instance.SignatureLength))));
            Assert.True(HlsFormat.Instance.IsMatch([0xEF, 0xBB, 0xBF, .. file]));
        }

        Assert.Same(HlsFormat.Instance, MediaContext.Default.FindContainer(".m3u8"));
        Assert.False(HlsFormat.Instance.IsMatch("#EXTM3U\n#EXTINF:123,Artist - Song\nsong.mp3\n"u8));
        Assert.False(HlsFormat.Instance.IsMatch("#EXTM3UX\n#EXT-X-VERSION:3\n"u8));
        MediaInfo info = MediaFile.Probe(Path.Combine(Folder, "fmp4", "index.m3u8"));
        Assert.Equal("HLS", info.FormatName);
        Assert.Equal(2, info.Tracks.Count);
    }

    [Fact]
    public void UnknownTagsAreReportedOnce()
    {
        string folder = Copy("ts");
        string path = Path.Combine(folder, "index.m3u8");
        File.WriteAllText(path, File.ReadAllText(path).Replace("#EXTINF", "#EXT-X-CUE-OUT:2\n#EXTINF", StringComparison.Ordinal));
        List<MediaWarning> warnings = [];
        using IDemuxer demuxer = MediaFile.OpenDemuxer(path, MediaContext.Default with { Warnings = warnings.Add });
        Assert.Single(warnings, w => w.Code == "hls-unknown-tag" && w.Message.Contains("#EXT-X-CUE-OUT", StringComparison.Ordinal));
    }

    internal static List<EncodedPacket> ReadAll(IDemuxer demuxer)
    {
        List<EncodedPacket> packets = [];
        while (demuxer.ReadPacket() is { } packet)
        {
            packets.Add(packet);
        }

        return packets;
    }

    private static EncodedPacket NextOf(IDemuxer demuxer, int track)
    {
        while (demuxer.ReadPacket() is { } packet)
        {
            if (packet.TrackNumber == track)
            {
                return packet;
            }

            packet.Dispose();
        }

        throw new InvalidOperationException("No packet of the track.");
    }

    internal static void Dispose(List<EncodedPacket> packets)
    {
        foreach (EncodedPacket p in packets)
        {
            p.Dispose();
        }
    }

    private static byte[] ReadToEnd(Stream stream)
    {
        using (stream)
        {
            MemoryStream copy = new();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
    }

    /// <summary>Copies a fixture's folder to a temporary one, to change.</summary>
    private static string Copy(string fixture)
    {
        string target = Path.Combine(Path.GetTempPath(), "egami-hls-" + Guid.NewGuid().ToString("N"));
        foreach (string file in Directory.GetFiles(Path.Combine(Folder, fixture), "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(target, Path.GetRelativePath(Path.Combine(Folder, fixture), file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        return target;
    }

    /// <summary>ffprobe's view of a fixture: per media playlist, its streams and packets.</summary>
    internal sealed class Reference
    {
        public required string Playlist { get; init; }

        public required List<Lane> Lanes { get; init; }

        public static Reference Read(string fixture)
        {
            using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, fixture + ".json")));
            JsonElement root = json.RootElement;
            List<Lane> lanes = [];
            foreach (JsonElement lane in root.GetProperty("lanes").EnumerateArray())
            {
                lanes.Add(new Lane
                {
                    Streams = [.. lane.GetProperty("streams").EnumerateArray().Select(s => (s.GetProperty("type").GetString()!, s.GetProperty("codec").GetString()!, Rate(s.GetProperty("time_base").GetString()!)))],
                    Packets = [.. lane.GetProperty("packets").EnumerateArray().Select(p => new Packet(
                        p.GetProperty("s").GetInt32(),
                        p.GetProperty("pts").ValueKind == JsonValueKind.Number ? p.GetProperty("pts").GetInt64() : null,
                        p.GetProperty("dts").ValueKind == JsonValueKind.Number ? p.GetProperty("dts").GetInt64() : null,
                        p.GetProperty("k").GetBoolean(),
                        p.GetProperty("sha256").GetString()!))],
                });
            }

            return new Reference { Playlist = root.GetProperty("playlist").GetString()!, Lanes = lanes };
        }

        /// <summary>Pairs each of ffprobe's packets with Egami's, track by track: lane by lane, stream by stream.</summary>
        public List<(Packet Packet, EncodedPacket Mine)> Pairs(IReadOnlyList<TrackInfo> tracks, List<EncodedPacket> packets)
        {
            List<(Packet, EncodedPacket)> pairs = [];
            int track = 0;
            foreach (Lane lane in Lanes)
            {
                for (int s = 0; s < lane.Streams.Count; s++, track++)
                {
                    Assert.True(track < tracks.Count, $"No track for stream {s} of {lane.Streams[s].Codec}.");
                    List<Packet> expected = [.. lane.Packets.Where(p => p.Stream == s)];
                    List<EncodedPacket> mine = [.. packets.Where(p => p.TrackNumber == tracks[track].Number)];
                    Assert.Equal(expected.Count, mine.Count);
                    pairs.AddRange(expected.Zip(mine));
                }
            }

            Assert.Equal(track, tracks.Count);
            return pairs;
        }

        public void Check(IReadOnlyList<TrackInfo> tracks, List<EncodedPacket> packets, bool exactTimes)
        {
            // The origin is the earliest first time of the audio and video streams; WebVTT without X-TIMESTAMP-MAP keeps its times.
            double origin = Lanes.SelectMany(l => l.Streams.Select((stream, s) => stream.Type == "subtitle"
                ? double.MaxValue
                : l.Packets.Where(p => p.Stream == s && p.Pts is not null).Select(p => p.Seconds(l)).DefaultIfEmpty(double.MaxValue).First())).Min();
            foreach ((Packet expected, EncodedPacket mine) in Pairs(tracks, packets))
            {
                Assert.Equal(expected.Sha256, Convert.ToHexStringLower(SHA256.HashData(mine.Data.Span)));
                Assert.Equal(expected.Key, mine.IsKeyframe);
                if (exactTimes)
                {
                    Lane lane = Lanes.First(l => l.Packets.Contains(expected));
                    (string type, _, double timeBase) = lane.Streams[expected.Stream];
                    double want = type == "subtitle" ? expected.Seconds(lane) : expected.Seconds(lane) - origin;

                    // The origin is rounded to the track's time base once.
                    Assert.True(Math.Abs(want - mine.Timestamp.Seconds) <= timeBase + 1e-9, $"Track {mine.TrackNumber} packet at {mine.Timestamp.Seconds} s, ffprobe {want} s ({expected}).");
                }
            }

            Dispose(packets);
        }

        private static double Rate(string timeBase)
        {
            string[] parts = timeBase.Split('/');
            return double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture) / double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
        }

        public sealed class Lane
        {
            public required List<(string Type, string Codec, double TimeBase)> Streams { get; init; }

            public required List<Packet> Packets { get; init; }
        }

        public sealed record Packet(int Stream, long? Pts, long? Dts, bool Key, string Sha256)
        {
            public double Seconds(Lane lane) => (Pts ?? Dts ?? 0) * lane.Streams[Stream].TimeBase;
        }
    }
}
