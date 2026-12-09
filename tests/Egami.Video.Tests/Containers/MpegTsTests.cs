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
        { "mpeg2-eac3.ts", null },
        { "dts.ts", null },
        { "truehd.m2ts", null },
        { "latm.ts", null },
        { "lpcm.m2ts", null },
        { "long.ts", null },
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
        Assert.Null(demuxer.Info.Duration);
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
    public void ALostPacketCutsItsPesPacket()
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

        // Every packet is there, at its time; the one the lost packet broke is given as far as it got, as FFmpeg gives it.
        Reference reference = Reference.Read("h264-aac.ts", null);
        HashSet<string> hashes = [.. reference.Packets.Select(p => p.Sha256)];
        Assert.Equal(reference.Packets.Count(p => p.Track == 1), packets.Count(p => p.Track == 1));
        Assert.Equal(reference.Packets.Count(p => p.Track == 2), packets.Count(p => p.Track == 2));
        Packet cut = Assert.Single(packets, p => !hashes.Contains(p.Sha256));
        Assert.Equal(1, cut.Track);
        Assert.Contains(reference.Packets, p => p.Track == 1 && p.Pts == cut.Pts && p.Dts == cut.Dts);
    }

    [Fact]
    public void ASpliceIsStitched()
    {
        // Two copies back to back: the second's times start over, and its counters too. The last video PES packet before the
        // jump is whole, so it is kept, as FFmpeg keeps it.
        byte[] file = File.ReadAllBytes(Path.Combine(Folder, "h264-aac.ts"));
        List<MediaWarning> warnings = [];
        MediaContext context = MediaContext.Default with { Warnings = warnings.Add };
        using IDemuxer demuxer = MpegTsFormat.Instance.OpenDemuxer(new MemoryStream([.. file, .. file]), context, leaveOpen: false);
        List<Packet> packets = ReadAll(demuxer);
        Assert.Single(warnings, w => w.Code == "ts-discontinuity");
        Assert.Contains(warnings, w => w.Code == "ts-continuity" && w.TrackNumber == 1);
        Reference reference = Reference.Read("h264-aac.ts", null);
        foreach (int track in new[] { 1, 2 })
        {
            List<Packet> expected = [.. reference.Packets.Where(p => p.Track == track)];
            List<Packet> got = [.. packets.Where(p => p.Track == track)];
            int firstHalf = expected.Count;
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
    [InlineData("mpeg2-eac3.ts", "Matroska")]
    [InlineData("mpeg2-eac3.ts", "MP4")]
    [InlineData("hevc-ac3.ts", "MP4")]
    [InlineData("hevc-ac3.ts", "QuickTime")]
    [InlineData("h264-aac.ts", "QuickTime")]
    [InlineData("ac3-dvb.ts", "QuickTime")]
    [InlineData("dts.ts", "Matroska")]
    [InlineData("truehd.m2ts", "Matroska")]
    [InlineData("lpcm.m2ts", "Matroska")]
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

    [Theory]
    [MemberData(nameof(Clips))]
    public void DurationMatchesFfprobe(string clip, int? program)
    {
        // ffprobe's duration is the file's, over all programs; Egami's is the program's.
        Reference reference = Reference.Read(clip, program);
        using IDemuxer demuxer = new MpegTsFormat { ProgramNumber = program }.OpenDemuxer(File.OpenRead(Path.Combine(Folder, clip)), MediaContext.Default, leaveOpen: false);
        double duration = demuxer.Info.Duration!.Value.ToTimeSpan().TotalSeconds;
        double expected = program is null ? reference.Duration : (reference.Packets.Max(p => p.Pts) / 90000.0) + 0.04;

        // ffprobe ends the DTS clip at its last PES packet's start; Egami adds one frame, 512 samples.
        double tolerance = clip == "dts.ts" ? 0.011 : program is null ? 0.0011 : 0.025;
        Assert.True(Math.Abs(duration - expected) <= tolerance, $"{clip}: {duration} s, ffprobe {expected} s.");
    }

    [Theory]
    [InlineData("long.ts")]
    [InlineData("h264-aac.ts")]
    [InlineData("h264-wrap.ts")]
    [InlineData("hevc-ac3.ts")]
    [InlineData("mpeg2-eac3.ts")]
    [InlineData("h264-aac.m2ts")]
    public void RandomSeeksLandOnTheKeyframeBefore(string clip)
    {
        Reference reference = Reference.Read(clip, null);
        List<Packet> video = [.. reference.Packets.Where(p => p.Track == 1)];
        List<long> keyframes = [.. video.Where(p => p.Key).Select(p => p.Pts).Order()];
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, clip));
        Random random = new(541);
        for (int i = 0; i < 100; i++)
        {
            double seconds = (random.NextDouble() * (reference.Duration + 2)) - 1;
            MediaTime time = MediaTime.FromSeconds(seconds);
            demuxer.Seek(time);
            long target = time.Rescale(new Rational(1, 90000)).Ticks;
            long expected = keyframes.Where(k => k <= target).DefaultIfEmpty(keyframes[0]).Max();
            List<Packet> after = ReadVideo(demuxer, 1, 6);
            Assert.True(after[0].Key && after[0].Pts == expected, $"{clip} at {seconds:0.000} s: landed on {after[0].Pts} (key {after[0].Key}), not {expected}.");
            int from = video.FindIndex(p => p.Pts == expected);
            Assert.Equal(video.Skip(from).Take(after.Count).Select(p => p.Pts), after.Select(p => p.Pts));
        }
    }

    [Theory]
    [InlineData("mp2.ts")]
    [InlineData("ac3-dvb.ts")]
    [InlineData("dts.ts")]
    [InlineData("latm.ts")]
    public void AudioSeeksLandOnAFrameBefore(string clip)
    {
        Reference reference = Reference.Read(clip, null);
        List<Packet> audio = [.. reference.Packets];
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, clip));
        Random random = new(542);
        for (int i = 0; i < 30; i++)
        {
            double seconds = random.NextDouble() * reference.Duration;
            demuxer.Seek(MediaTime.FromSeconds(seconds), 1);
            long target = MediaTime.FromSeconds(seconds).Rescale(new Rational(1, 90000)).Ticks;
            List<Packet> after = ReadVideo(demuxer, 1, 3);
            Assert.True(after[0].Pts <= Math.Max(target, audio[0].Pts) && after[0].Pts > target - 45000, $"{clip} at {seconds:0.000} s: landed on {after[0].Pts}.");
            int from = audio.FindIndex(p => Math.Abs(p.Pts - after[0].Pts) <= 1);
            Assert.True(from >= 0);
            Assert.Equal(audio.Skip(from).Take(after.Count).Select(p => p.Sha256), after.Select(p => p.Sha256));
        }
    }

    [Fact]
    public void SeeksAcrossASpliceUseTheIndex()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Folder, "h264-aac.ts"));
        using IDemuxer demuxer = MpegTsFormat.Instance.OpenDemuxer(new MemoryStream([.. file, .. file]), MediaContext.Default, leaveOpen: false);
        List<Packet> all = ReadAll(demuxer);
        List<Packet> video = [.. all.Where(p => p.Track == 1)];
        List<long> keyframes = [.. video.Where(p => p.Key).Select(p => p.Pts).Order()];
        Random random = new(543);
        for (int i = 0; i < 20; i++)
        {
            MediaTime time = MediaTime.FromSeconds(random.NextDouble() * 4.5);
            demuxer.Seek(time);
            long target = time.Rescale(new Rational(1, 90000)).Ticks;
            Packet first = ReadVideo(demuxer, 1, 1)[0];
            Assert.True(first.Key);
            Assert.Equal(keyframes.Where(k => k <= target).DefaultIfEmpty(keyframes[0]).Max(), first.Pts);
        }
    }

    [Fact]
    public void AudioOnlySeeksAcrossASpliceUseTheIndex()
    {
        // LPCM is framed per PES packet, so its frames must reach the index too, or every seek goes back to the start.
        byte[] file = File.ReadAllBytes(Path.Combine(Folder, "lpcm.m2ts"));
        using IDemuxer demuxer = MpegTsFormat.Instance.OpenDemuxer(new MemoryStream([.. file, .. file]), MediaContext.Default, leaveOpen: false);
        List<long> frames = [.. ReadAll(demuxer).Where(p => p.Track == 1).Select(p => p.Pts).Order()];
        Assert.True(frames.Count >= 10);
        for (int i = 2; i < frames.Count; i += 3)
        {
            long target = frames[i] + 10;
            demuxer.Seek(new MediaTime(target, new Rational(1, 90000)));
            Assert.Equal(frames[i], ReadVideo(demuxer, 1, 1)[0].Pts);
        }
    }

    [Fact]
    public void BluRayLpcmDecodesAsFfmpegDoes()
    {
        Reference reference = Reference.Read("lpcm.m2ts", null);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, "lpcm.m2ts"));
        Dictionary<int, MemoryStream> data = [];
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                AudioTrackInfo track = (AudioTrackInfo)demuxer.Tracks[packet.TrackNumber - 1];
                MemoryStream pcm = data.TryGetValue(track.Number, out MemoryStream? m) ? m : data[track.Number] = new MemoryStream();
                ReadOnlySpan<byte> bytes = packet.Data.Span;
                int size = track.BitsPerSample / 8;
                for (int at = 0; at < bytes.Length; at += size)
                {
                    // Big-endian to FFmpeg's little-endian samples: 16-bit as they are, 24-bit in the top of 32.
                    if (size == 2)
                    {
                        pcm.Write([bytes[at + 1], bytes[at]]);
                    }
                    else
                    {
                        pcm.Write([0, bytes[at + 2], bytes[at + 1], bytes[at]]);
                    }
                }
            }
        }

        for (int i = 0; i < reference.Streams.Count; i++)
        {
            AudioTrackInfo track = (AudioTrackInfo)demuxer.Tracks[i];
            Assert.Equal(reference.Streams[i].GetProperty("pcm").GetString() == "s16le" ? 16 : 24, track.BitsPerSample);
            Assert.Equal(track.Channels, track.Layout!.Value.ChannelCount);
            Assert.Equal(reference.Streams[i].GetProperty("pcm_sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(data[i + 1].ToArray())));
        }

        Assert.Equal(ChannelLayout.Surround51Side.Speakers, ((AudioTrackInfo)demuxer.Tracks[1]).Layout!.Value.Speakers);
    }

    [Fact]
    public void LatmCannotGoIntoMatroska()
    {
        using MemoryStream output = new();
        Assert.Throws<NotSupportedException>(() => MediaFile.Remux(File.OpenRead(Path.Combine(Folder, "latm.ts")), output, "Matroska", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void SubtitleStreamsArePassedThrough()
    {
        byte[] dvb = [0x20, 0x00, 0x0F, 0x10, 0x00, 0x01, 0x00, 0x02, 0xAA, 0x01, 0xFF];
        byte[] teletext = [0x10, .. Enumerable.Range(0, 46).Select(i => (byte)i)];
        byte[] pgs = [0x16, 0x00, 0x03, 0x01, 0x02, 0x03];
        TsBuilder ts = new();
        ts.Section(0, TsBuilder.Pat(1, 0x1000));
        ts.Section(0x1000, TsBuilder.Pmt(1, 0, [
            (0x06, 0x100, [0x59, 8, (byte)'n', (byte)'o', (byte)'r', 0x10, 0x00, 0x01, 0x00, 0x02]),
            (0x06, 0x101, [0x56, 5, (byte)'e', (byte)'n', (byte)'g', 0x09, 0x88]),
            (0x90, 0x102, []),
        ]));
        ts.Pes(0x100, 0xBD, 90000, dvb);
        ts.Pes(0x102, 0xBD, 91800, pgs);
        ts.Pes(0x101, 0xBD, 93600, teletext);
        ts.Pes(0x100, 0xBD, 180000, dvb);
        byte[] file = ts.ToArray();

        using (IDemuxer demuxer = MpegTsFormat.Instance.OpenDemuxer(new MemoryStream(file), MediaContext.Default, leaveOpen: false))
        {
            Assert.Equal([CodecIds.DvbSubtitle, CodecIds.Teletext, CodecIds.Pgs], demuxer.Tracks.Select(t => t.CodecId));
            Assert.All(demuxer.Tracks, t => Assert.Equal(TrackKind.Subtitle, t.Kind));
            Assert.Equal(["nor", "eng", null], demuxer.Tracks.Select(t => t.Language));
            Assert.Equal([0x00, 0x01, 0x00, 0x02, 0x10], demuxer.Tracks[0].CodecPrivate.ToArray());
            List<(int Track, long Pts, byte[] Data)> packets = [];
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    packets.Add((packet.TrackNumber, packet.Timestamp.Ticks, packet.Data.ToArray()));
                }
            }

            Assert.Equal([(1, 0L), (3, 1800L), (2, 3600L), (1, 90000L)], packets.Select(p => (p.Track, p.Pts)));
            Assert.Equal(dvb[2..^1], packets[0].Data);
            Assert.Equal(pgs, packets[1].Data);
            Assert.Equal(teletext, packets[2].Data);
        }

        // Matroska holds DVB subtitles and PGS, not teletext.
        Assert.Throws<NotSupportedException>(() => MediaFile.Remux(new MemoryStream(file), new MemoryStream(), "Matroska", cancellationToken: TestContext.Current.CancellationToken));
        MemoryStream mkv = new();
        MediaFile.Remux(new MemoryStream(file), mkv, "Matroska", t => t.CodecId != CodecIds.Teletext, leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken);
        mkv.Position = 0;
        using IDemuxer copy = MediaFile.OpenDemuxer(mkv);
        Assert.Equal([CodecIds.DvbSubtitle, CodecIds.Pgs], copy.Tracks.Select(t => t.CodecId));
        Assert.Equal([0x00, 0x01, 0x00, 0x02, 0x10], copy.Tracks[0].CodecPrivate.ToArray());
        Assert.Equal(3, ReadAll(copy, any: true).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangedProgramMapKeepsTheTracks(bool dropAudio)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Folder, "h264-aac.ts"));
        int changed = 0;
        for (int at = file.Length / 2 / 188 * 188; at < file.Length; at += 188)
        {
            if ((((file[at + 1] & 0x1F) << 8) | file[at + 2]) == 0x1000)
            {
                TsBuilder.RewritePmt(file.AsSpan(at, 188), dropAudio);
                changed++;
            }
        }

        Assert.True(changed > 0);
        List<MediaWarning> warnings = [];
        MediaContext context = MediaContext.Default with { Warnings = warnings.Add };
        using IDemuxer demuxer = MpegTsFormat.Instance.OpenDemuxer(new MemoryStream(file), context, leaveOpen: false);
        Assert.Equal(2, demuxer.Tracks.Count);
        Reference.Read("h264-aac.ts", null).CheckPackets(ReadAll(demuxer));
        Assert.Equal(dropAudio ? 1 : 0, warnings.Count(w => w.Code == "ts-pmt-changed"));
    }

    /// <summary>Reads on to the first packet of a track and the ones after it, up to <paramref name="count"/> of that track.</summary>
    private static List<Packet> ReadVideo(IDemuxer demuxer, int track, int count)
    {
        List<Packet> packets = [];
        while (packets.Count < count && demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                if (packet.TrackNumber == track)
                {
                    packets.Add(new Packet(packet.TrackNumber, packet.Timestamp.Ticks, (packet.DecodeTimestamp ?? packet.Timestamp).Ticks, packet.IsKeyframe,
                        Convert.ToHexStringLower(SHA256.HashData(packet.Data.Span))));
                }
            }
        }

        return packets;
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
        public required List<JsonElement> Streams { get; init; }

        public double Duration { get; init; }

        public required List<Packet> Packets { get; init; }

        public long Origin { get; init; }

        public static Reference Read(string clip, int? program)
        {
            JsonElement root = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, clip + ".json"))).RootElement;
            JsonElement chosen = root.GetProperty("programs").EnumerateArray().First(p => program is null || p.GetProperty("number").GetInt32() == program);
            List<int> indexes = [.. chosen.GetProperty("streams").EnumerateArray().Select(e => e.GetInt32())];
            Dictionary<int, JsonElement> streams = root.GetProperty("streams").EnumerateArray().ToDictionary(s => s.GetProperty("index").GetInt32());
            List<JsonElement> packets = [.. root.GetProperty("packets").EnumerateArray().Where(p => indexes.Contains(p.GetProperty("s").GetInt32()))];
            long origin = indexes.Min(i => packets.First(p => p.GetProperty("s").GetInt32() == i).GetProperty("pts").GetInt64());
            return new Reference
            {
                Origin = origin,
                Duration = root.GetProperty("duration").GetDouble(),
                Streams = [.. indexes.Select(i => streams[i])],
                Packets = [.. packets.Select(p => new Packet(
                    indexes.IndexOf(p.GetProperty("s").GetInt32()) + 1,
                    p.GetProperty("pts").GetInt64() - origin,
                    p.GetProperty("dts").GetInt64() - origin,
                    p.GetProperty("k").GetBoolean(),
                    p.TryGetProperty("sha256", out JsonElement hash) ? hash.GetString()! : string.Empty))],
            };
        }

        public void CheckTracks(IDemuxer demuxer)
        {
            Assert.Equal(Streams.Count, demuxer.Tracks.Count);
            for (int i = 0; i < Streams.Count; i++)
            {
                TrackInfo track = demuxer.Tracks[i];
                Assert.Equal(i + 1, track.Number);
                JsonElement stream = Streams[i];
                Assert.Equal(stream.TryGetProperty("language", out JsonElement language) ? language.GetString() : null, track.Language);
                Assert.Equal(new Rational(1, 90000), track.TimeBase);
                Assert.Equal(CodecOf(i), track.CodecId);
                if (track is VideoTrackInfo video)
                {
                    Assert.Equal((stream.GetProperty("width").GetInt32(), stream.GetProperty("height").GetInt32()), (video.Width, video.Height));
                    Assert.Equal(new Rational(25, 1), video.FrameRate);
                    Assert.Equal(8, video.BitDepth);
                    Assert.Equal(Egami.Pixels.ChromaFormat.Yuv420, video.ChromaFormat);
                }
                else
                {
                    AudioTrackInfo audio = Assert.IsType<AudioTrackInfo>(track);
                    Assert.Equal(stream.GetProperty("rate").GetInt32(), audio.SampleRate);
                    Assert.Equal(stream.GetProperty("channels").GetInt32(), audio.Channels);
                }
            }
        }

        public string CodecOf(int index) => Streams[index].GetProperty("codec").GetString() switch
        {
            "h264" => CodecIds.Avc,
            "hevc" => CodecIds.Hevc,
            "aac" => CodecIds.Aac,
            "ac3" => CodecIds.Ac3,
            "mp2" => CodecIds.Mp2,
            "mpeg2video" => CodecIds.Mpeg2Video,
            "eac3" => CodecIds.EAc3,
            "dts" => CodecIds.Dts,
            "truehd" => CodecIds.TrueHd,
            "aac_latm" => CodecIds.AacLatm,
            "pcm_bluray" => CodecIds.PcmBigEndian,
            var other => other!,
        };

        public void CheckPackets(List<Packet> actual)
        {
            for (int track = 1; track <= Streams.Count; track++)
            {
                List<Packet> expected = [.. Packets.Where(p => p.Track == track)];
                List<Packet> got = [.. actual.Where(p => p.Track == track)];
                Assert.Equal(expected.Count, got.Count);
                bool video = Streams[track - 1].GetProperty("type").GetString() == "video";
                for (int i = 0; i < expected.Count; i++)
                {
                    Packet e = expected[i], g = got[i];
                    Assert.True(e.Sha256.Length == 0 || CodecOf(track - 1) == CodecIds.PcmBigEndian || e.Sha256 == g.Sha256, $"Track {track} packet {i}: the data differs.");
                    Assert.True(e.Key == g.Key, $"Track {track} packet {i}: keyframe {g.Key}, ffprobe {e.Key}.");

                    // FFmpeg times the audio frames after a PES packet's first from the sample count as well, perhaps rounded otherwise.
                    long tolerance = video ? 0 : 1;
                    Assert.True(Math.Abs(e.Pts - g.Pts) <= tolerance, $"Track {track} packet {i}: pts {g.Pts}, ffprobe {e.Pts}.");
                    Assert.True(Math.Abs(e.Dts - g.Dts) <= tolerance, $"Track {track} packet {i}: dts {g.Dts}, ffprobe {e.Dts}.");
                }
            }
        }
    }

    /// <summary>Writes transport stream packets from H.222.0's layouts: PSI sections with their CRC, and PES packets with a PTS.</summary>
    private sealed class TsBuilder
    {
        private readonly List<byte> _output = [];
        private readonly Dictionary<int, int> _counters = [];

        public static byte[] Pat(int program, int pmtPid) =>
            [0x00, 0xB0, 13, 0x00, 0x01, 0xC1, 0, 0, (byte)(program >> 8), (byte)program, (byte)(0xE0 | (pmtPid >> 8)), (byte)pmtPid];

        public static byte[] Pmt(int program, int version, (int Type, int Pid, byte[] Descriptors)[] streams)
        {
            List<byte> body = [(byte)(program >> 8), (byte)program, (byte)(0xC1 | (version << 1)), 0, 0, 0xFF, 0xFF, 0xF0, 0x00];
            foreach ((int type, int pid, byte[] descriptors) in streams)
            {
                body.AddRange([(byte)type, (byte)(0xE0 | (pid >> 8)), (byte)pid, (byte)(0xF0 | (descriptors.Length >> 8)), (byte)descriptors.Length, .. descriptors]);
            }

            int length = body.Count + 4;
            return [0x02, (byte)(0xB0 | (length >> 8)), (byte)length, .. body];
        }

        /// <summary>Rewrites a one-packet PMT as version 1, without its second stream when asked, with a new CRC.</summary>
        public static void RewritePmt(Span<byte> packet, bool dropSecond)
        {
            int start = 4 + 1 + packet[4];
            Span<byte> section = packet[start..];
            int length = 3 + (((section[1] & 0x0F) << 8) | section[2]);
            List<byte> rebuilt = [.. section[..12]];
            rebuilt[5] = (byte)((section[5] & 0xC1) | (1 << 1));
            int info = ((section[10] & 0x0F) << 8) | section[11];
            rebuilt.AddRange(section.Slice(12, info).ToArray());
            int n = 0;
            for (int at = 12 + info; at < length - 4; n++)
            {
                int size = 5 + (((section[at + 3] & 0x0F) << 8) | section[at + 4]);
                if (!(dropSecond && n == 1))
                {
                    rebuilt.AddRange(section.Slice(at, size).ToArray());
                }

                at += size;
            }

            int newLength = rebuilt.Count + 4 - 3;
            rebuilt[1] = (byte)((rebuilt[1] & 0xF0) | (newLength >> 8));
            rebuilt[2] = (byte)newLength;
            uint crc = Crc([.. rebuilt]);
            rebuilt.AddRange([(byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc]);
            section.Fill(0xFF);
            rebuilt.ToArray().CopyTo(section);
        }

        public void Section(int pid, byte[] section)
        {
            uint crc = Crc(section);
            Write(pid, [0, .. section, (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc], stuffWithFF: true);
        }

        public void Pes(int pid, int streamId, long pts, byte[] payload)
        {
            int length = 3 + 5 + payload.Length;
            byte[] header =
            [
                0, 0, 1, (byte)streamId, (byte)(length >> 8), (byte)length, 0x80, 0x80, 5,
                (byte)(0x21 | ((pts >> 29) & 0x0E)), (byte)(pts >> 22), (byte)(((pts >> 14) & 0xFE) | 1), (byte)(pts >> 7), (byte)(((pts << 1) & 0xFE) | 1),
            ];
            Write(pid, [.. header, .. payload], stuffWithFF: false);
        }

        public byte[] ToArray() => [.. _output];

        private void Write(int pid, byte[] data, bool stuffWithFF)
        {
            for (int at = 0; at < data.Length; at += 184)
            {
                int counter = _counters.TryGetValue(pid, out int c) ? c : 0;
                _counters[pid] = (counter + 1) & 15;
                int take = Math.Min(184, data.Length - at);
                byte[] packet = new byte[188];
                packet[0] = 0x47;
                packet[1] = (byte)((at == 0 ? 0x40 : 0) | (pid >> 8));
                packet[2] = (byte)pid;
                if (take == 184 || stuffWithFF)
                {
                    packet[3] = (byte)(0x10 | counter);
                    packet.AsSpan(4).Fill(0xFF);
                    data.AsSpan(at, take).CopyTo(packet.AsSpan(4));
                }
                else
                {
                    // An adaptation field of stuffing bytes fills the packet in front of the payload.
                    packet[3] = (byte)(0x30 | counter);
                    int field = 183 - take;
                    packet[4] = (byte)field;
                    if (field > 0)
                    {
                        packet[5] = 0x00;
                        packet.AsSpan(6, field - 1).Fill(0xFF);
                    }

                    data.AsSpan(at, take).CopyTo(packet.AsSpan(5 + field));
                }

                _output.AddRange(packet);
            }
        }

        private static uint Crc(ReadOnlySpan<byte> data)
        {
            uint crc = 0xFFFFFFFF;
            foreach (byte b in data)
            {
                crc ^= (uint)b << 24;
                for (int k = 0; k < 8; k++)
                {
                    crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
                }
            }

            return crc;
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
