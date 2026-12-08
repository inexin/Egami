using System.Security.Cryptography;
using System.Text.Json;

using Egami.Video.Audio;
using Egami.Video.Containers;

namespace Egami.Video.Tests.Containers;

/// <summary>
/// The MPEG-TS reader against ffprobe's packets for the clips of tools/video/make-mpegts-fixtures.py (FFmpeg as a black box),
/// and against damaged copies of them made here.
/// </summary>
public class MpegTsTests
{
    private static readonly string Folder = Path.Combine(Corpus.Directory, "mpegts");

    public static TheoryData<string, int?> Clips => new()
    {
        { "h264-aac.ts", null },
        { "h264-aac.m2ts", null },
        { "hevc-ac3.ts", null },
        { "ac3-dvb.ts", null },
        { "mp2.ts", null },
        { "h264-wrap.ts", null },
        { "two-programs.ts", null },
        { "two-programs.ts", 2 },
    };

    [Theory]
    [MemberData(nameof(Clips))]
    public void PacketsMatchFfprobe(string clip, int? program)
    {
        Reference reference = Reference.Read(clip, program);
        MpegTsFormat format = new() { ProgramNumber = program };
        using IDemuxer demuxer = format.OpenDemuxer(File.OpenRead(Path.Combine(Folder, clip)), MediaContext.Default, leaveOpen: false);
        Assert.Equal("MPEG-TS", demuxer.Info.FormatName);
        reference.CheckTracks(demuxer);
        reference.CheckPackets(ReadAll(demuxer));
        Assert.Equal((((reference.Origin % (1L << 33)) + (1L << 33)) % (1L << 33) / 90000.0).ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture), demuxer.Info.Tags["start_time"]);
    }

    [Theory]
    [InlineData("h264-aac.ts")]
    [InlineData("h264-aac.m2ts")]
    [InlineData("mp2.ts")]
    public void DetectedByContentAndExtension(string clip)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Folder, clip));
        Assert.True(MpegTsFormat.Instance.IsMatch(file.AsSpan(0, MpegTsFormat.Instance.SignatureLength)));
        Assert.Same(MpegTsFormat.Instance, MediaContext.Default.FindContainer(Path.GetExtension(clip)));
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(file));
        Assert.Equal("MPEG-TS", demuxer.Info.FormatName);
    }

    [Fact]
    public void OtherFormatsDoNotMatch()
    {
        foreach (string other in new[] { "h264-aac.mp4", "hevc-ac3.mp4" })
        {
            Assert.False(MpegTsFormat.Instance.IsMatch(File.ReadAllBytes(Path.Combine(Folder, other)).AsSpan(0, MpegTsFormat.Instance.SignatureLength)));
        }

        Assert.False(MpegTsFormat.Instance.IsMatch(new byte[4096]));
        Assert.Throws<CorruptDataException>(() => MpegTsFormat.Instance.OpenDemuxer(new MemoryStream(new byte[70000]), MediaContext.Default, leaveOpen: false));
    }

    [Fact]
    public void Reads204BytePackets()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Folder, "h264-aac.ts"));
        MemoryStream padded = new();
        for (int at = 0; at < file.Length; at += 188)
        {
            padded.Write(file, at, 188);
            padded.Write(new byte[16]); // Reed-Solomon parity, not checked
        }

        padded.Position = 0;
        using IDemuxer demuxer = MediaFile.OpenDemuxer(padded);
        Reference.Read("h264-aac.ts", null).CheckPackets(ReadAll(demuxer));
    }

    [Fact]
    public void NonSeekableStreamsReadTheSame()
    {
        using IDemuxer demuxer = MpegTsFormat.Instance.OpenDemuxer(new ForwardOnlyStream(File.OpenRead(Path.Combine(Folder, "hevc-ac3.ts"))), MediaContext.Default, leaveOpen: false);
        Assert.False(demuxer.CanSeek);
        Reference.Read("hevc-ac3.ts", null).CheckPackets(ReadAll(demuxer));
        Assert.Throws<NotSupportedException>(() => demuxer.Seek(MediaTime.Zero));
    }

    [Fact]
    public void FindsItsPlaceAgainAfterJunk()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Folder, "h264-aac.ts"));
        int cut = 100 * 188;
        byte[] damaged = [.. file.AsSpan(0, cut), .. Enumerable.Repeat((byte)0x47, 37), .. file.AsSpan(cut)];
        List<MediaWarning> warnings = [];
        MediaContext context = MediaContext.Default with { Warnings = warnings.Add };
        using IDemuxer demuxer = MpegTsFormat.Instance.OpenDemuxer(new MemoryStream(damaged), context, leaveOpen: false);
        Reference.Read("h264-aac.ts", null).CheckPackets(ReadAll(demuxer));
        Assert.Contains(warnings, w => w.Code == "ts-sync");
    }

    [Fact]
    public void ALostPacketDropsItsPesPacket()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Folder, "h264-aac.ts"));

        // Take out a video packet in the middle of a PES packet: neither its start nor the packet before one.
        int victim = -1;
        for (int at = 60 * 188; at + 376 < file.Length; at += 188)
        {
            int pid = ((file[at + 1] & 0x1F) << 8) | file[at + 2];
            if (pid == 256 && (file[at + 1] & 0x40) == 0 && (file[at + 188 + 1] & 0x40) == 0 && (((file[at + 189] & 0x1F) << 8) | file[at + 190]) == 256)
            {
                victim = at;
                break;
            }
        }

        Assert.True(victim > 0);
        byte[] damaged = [.. file.AsSpan(0, victim), .. file.AsSpan(victim + 188)];
        List<MediaWarning> warnings = [];
        MediaContext context = MediaContext.Default with { Warnings = warnings.Add };
        using IDemuxer demuxer = MpegTsFormat.Instance.OpenDemuxer(new MemoryStream(damaged), context, leaveOpen: false);
        List<Packet> packets = ReadAll(demuxer);
        MediaWarning warning = Assert.Single(warnings, w => w.Code == "ts-continuity");
        Assert.Equal(1, warning.TrackNumber);

        // Every packet left is one of the original ones; one video packet is gone.
        Reference reference = Reference.Read("h264-aac.ts", null);
        HashSet<string> hashes = [.. reference.Packets.Select(p => p.Sha256)];
        Assert.All(packets, p => Assert.Contains(p.Sha256, hashes));
        Assert.Equal(reference.Packets.Count(p => p.Track == 1) - 1, packets.Count(p => p.Track == 1));
        Assert.Equal(reference.Packets.Count(p => p.Track == 2), packets.Count(p => p.Track == 2));
    }

    [Fact]
    public void ASpliceIsStitched()
    {
        // Two copies back to back: the second's times start over, and its counters too, which drops the last video PES packet.
        byte[] file = File.ReadAllBytes(Path.Combine(Folder, "h264-aac.ts"));
        List<MediaWarning> warnings = [];
        MediaContext context = MediaContext.Default with { Warnings = warnings.Add };
        using IDemuxer demuxer = MpegTsFormat.Instance.OpenDemuxer(new MemoryStream([.. file, .. file]), context, leaveOpen: false);
        List<Packet> packets = ReadAll(demuxer);
        Assert.Single(warnings, w => w.Code == "ts-discontinuity");
        Reference reference = Reference.Read("h264-aac.ts", null);
        foreach (int track in new[] { 1, 2 })
        {
            List<Packet> expected = [.. reference.Packets.Where(p => p.Track == track)];
            List<Packet> got = [.. packets.Where(p => p.Track == track)];
            int firstHalf = track == 1 ? expected.Count - 1 : expected.Count;
            Assert.Equal(firstHalf + expected.Count, got.Count);
            for (int i = 1; i < got.Count; i++)
            {
                Assert.True(got[i].Dts > got[i - 1].Dts, $"Track {track}: packet {i} decodes at {got[i].Dts}, after {got[i - 1].Dts}.");
            }

            // The second copy keeps its own spacing, moved as one.
            long shift = got[firstHalf].Dts - expected[0].Dts;
            Assert.Equal(expected.Select(p => p.Dts + shift), got.Skip(firstHalf).Select(p => p.Dts));
            Assert.Equal(expected.Select(p => p.Sha256), got.Skip(firstHalf).Select(p => p.Sha256));
        }
    }

    [Fact]
    public void SeekGoesToTheKeyframeBefore()
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, "h264-aac.ts"));
        List<Packet> all = ReadAll(demuxer);
        long keyframe = all.Where(p => p.Track == 1 && p.Key && p.Pts <= 90000 * 3 / 2).Max(p => p.Pts);
        Assert.True(keyframe > 0);
        demuxer.Seek(MediaTime.FromSeconds(1.5));
        List<Packet> after = ReadAll(demuxer);
        Packet first = after.First(p => p.Track == 1);
        Assert.True(first.Key);
        Assert.Equal(keyframe, first.Pts);
        Assert.Equal(all.SkipWhile(p => p.Sha256 != first.Sha256).Where(p => p.Track == 1), after.Where(p => p.Track == 1));

        demuxer.Seek(MediaTime.Zero);
        Assert.Equal(all.Where(p => p.Track == 1), ReadAll(demuxer).Where(p => p.Track == 1));
    }

    [Theory]
    [InlineData("h264-aac.ts", "MP4")]
    [InlineData("hevc-ac3.ts", "Matroska")]
    [InlineData("two-programs.ts", "Matroska")]
    public void RemuxKeepsEveryPacket(string clip, string format)
    {
        string path = Path.Combine(Folder, clip);
        using IDemuxer source = MediaFile.OpenDemuxer(path);
        List<Packet> original = ReadAll(source);
        MemoryStream output = new();
        MediaFile.Remux(File.OpenRead(path), output, format, leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken);
        output.Position = 0;
        using IDemuxer copy = MediaFile.OpenDemuxer(output);
        Assert.Equal(source.Tracks.Select(t => t.CodecId), copy.Tracks.Select(t => t.CodecId));
        List<Packet> copied = ReadAll(copy, any: true);
        foreach (TrackInfo track in source.Tracks)
        {
            Assert.Equal(original.Count(p => p.Track == track.Number), copied.Count(p => p.Track == copy.Tracks[track.Number - 1].Number));
            Assert.Equal(original.Where(p => p.Track == track.Number).Select(p => p.Key), copied.Where(p => p.Track == copy.Tracks[track.Number - 1].Number).Select(p => p.Key));
        }
    }

    [Fact]
    public void AMissingProgramThrows()
    {
        MpegTsFormat format = new() { ProgramNumber = 7 };
        Assert.Throws<UnsupportedFormatException>(() => format.OpenDemuxer(File.OpenRead(Path.Combine(Folder, "two-programs.ts")), MediaContext.Default, leaveOpen: false));
    }

    [Theory]
    [InlineData("h264-aac")]
    [InlineData("hevc-ac3")]
    public void AudioDecodesAsFromTheMp4Copy(string clip)
    {
        Assert.Equal(Decode(Path.Combine(Folder, clip + ".mp4")), Decode(Path.Combine(Folder, clip + ".ts")));
    }

    private static List<string> Decode(string path)
    {
        List<string> frames = [];
        using AudioReader reader = AudioReader.Open(path);
        while (reader.ReadFrame() is { } frame)
        {
            using (frame)
            {
                using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                for (int c = 0; c < frame.PlaneCount; c++)
                {
                    hash.AppendData(frame.GetBytes(c));
                }

                frames.Add(Convert.ToHexStringLower(hash.GetHashAndReset()));
            }
        }

        return frames;
    }

    private static List<Packet> ReadAll(IDemuxer demuxer, bool any = false)
    {
        List<Packet> packets = [];
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                Assert.True(any || packet.Timestamp.TimeBase == new Rational(1, 90000));
                packets.Add(new Packet(packet.TrackNumber, packet.Timestamp.Ticks, (packet.DecodeTimestamp ?? packet.Timestamp).Ticks, packet.IsKeyframe,
                    Convert.ToHexStringLower(SHA256.HashData(packet.Data.Span))));
            }
        }

        return packets;
    }

    private sealed record Packet(int Track, long Pts, long Dts, bool Key, string Sha256);

    /// <summary>A clip's ffprobe dump, for one program, with its streams numbered as the reader numbers its tracks.</summary>
    private sealed class Reference
    {
        public required List<(string Codec, string? Language)> Streams { get; init; }

        public required List<Packet> Packets { get; init; }

        public long Origin { get; init; }

        public static Reference Read(string clip, int? program)
        {
            using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, clip + ".json")));
            JsonElement root = json.RootElement;
            JsonElement chosen = root.GetProperty("programs").EnumerateArray().First(p => program is null || p.GetProperty("number").GetInt32() == program);
            List<int> indexes = [.. chosen.GetProperty("streams").EnumerateArray().Select(e => e.GetInt32())];
            Dictionary<int, JsonElement> streams = root.GetProperty("streams").EnumerateArray().ToDictionary(s => s.GetProperty("index").GetInt32());
            List<JsonElement> packets = [.. root.GetProperty("packets").EnumerateArray().Where(p => indexes.Contains(p.GetProperty("s").GetInt32()))];
            long origin = indexes.Min(i => packets.First(p => p.GetProperty("s").GetInt32() == i).GetProperty("pts").GetInt64());
            return new Reference
            {
                Origin = origin,
                Streams = [.. indexes.Select(i => (streams[i].GetProperty("codec").GetString()!, streams[i].TryGetProperty("language", out JsonElement l) ? l.GetString() : null))],
                Packets = [.. packets.Select(p => new Packet(
                    indexes.IndexOf(p.GetProperty("s").GetInt32()) + 1,
                    p.GetProperty("pts").GetInt64() - origin,
                    p.GetProperty("dts").GetInt64() - origin,
                    p.GetProperty("k").GetBoolean(),
                    p.GetProperty("sha256").GetString()!))],
            };
        }

        public void CheckTracks(IDemuxer demuxer)
        {
            Assert.Equal(Streams.Count, demuxer.Tracks.Count);
            for (int i = 0; i < Streams.Count; i++)
            {
                TrackInfo track = demuxer.Tracks[i];
                Assert.Equal(i + 1, track.Number);
                Assert.Equal(Streams[i].Language, track.Language);
                Assert.Equal(new Rational(1, 90000), track.TimeBase);
                string codec = Streams[i].Codec switch
                {
                    "h264" => CodecIds.Avc,
                    "hevc" => CodecIds.Hevc,
                    "aac" => CodecIds.Aac,
                    "ac3" => CodecIds.Ac3,
                    "mp2" => CodecIds.Mp2,
                    _ => Streams[i].Codec,
                };
                Assert.Equal(codec, track.CodecId);
                if (track is VideoTrackInfo video)
                {
                    Assert.Equal((160, 120), (video.Width, video.Height));
                    Assert.Equal(new Rational(25, 1), video.FrameRate);
                    Assert.Equal(8, video.BitDepth);
                    Assert.Equal(Egami.Pixels.ChromaFormat.Yuv420, video.ChromaFormat);
                }
                else
                {
                    AudioTrackInfo audio = Assert.IsType<AudioTrackInfo>(track);
                    Assert.Equal(48000, audio.SampleRate);
                    Assert.True(audio.Channels is 1 or 2);
                }
            }
        }

        public void CheckPackets(List<Packet> actual)
        {
            for (int track = 1; track <= Streams.Count; track++)
            {
                List<Packet> expected = [.. Packets.Where(p => p.Track == track)];
                List<Packet> got = [.. actual.Where(p => p.Track == track)];
                Assert.Equal(expected.Count, got.Count);
                bool video = Streams[track - 1].Codec is "h264" or "hevc";
                for (int i = 0; i < expected.Count; i++)
                {
                    Packet e = expected[i], g = got[i];
                    Assert.True(e.Sha256 == g.Sha256, $"Track {track} packet {i}: the data differs.");
                    Assert.True(e.Key == g.Key, $"Track {track} packet {i}: keyframe {g.Key}, ffprobe {e.Key}.");

                    // FFmpeg times the audio frames after a PES packet's first from the sample count as well, perhaps rounded otherwise.
                    long tolerance = video ? 0 : 1;
                    Assert.True(Math.Abs(e.Pts - g.Pts) <= tolerance, $"Track {track} packet {i}: pts {g.Pts}, ffprobe {e.Pts}.");
                    Assert.True(Math.Abs(e.Dts - g.Dts) <= tolerance, $"Track {track} packet {i}: dts {g.Dts}, ffprobe {e.Dts}.");
                }
            }
        }
    }

    private sealed class ForwardOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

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
