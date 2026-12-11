using System.Buffers.Binary;
using System.Text;

using Egami.Colors;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Video.Codecs;
using Egami.Video.Containers;
using Egami.Video.Containers.Mp4;

namespace Egami.Video.Tests.Containers;

/// <summary>The QuickTime writer (<see cref="MovFormat"/>): its registration, the boxes it writes, and what it refuses.</summary>
public class MovWriterTests
{
    private static string PathOf(string clip) => Path.Combine(Corpus.Directory, "mp4", clip);

    /// <summary>The corpus clips whose every track QuickTime holds.</summary>
    public static TheoryData<string> Clips => [.. Directory.GetFiles(Path.Combine(Corpus.Directory, "mp4"))
        .Where(f => !f.EndsWith(".json", StringComparison.Ordinal) && File.Exists(f + ".json")).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)
        .Where(c =>
        {
            using IDemuxer demuxer = MediaFile.OpenDemuxer(PathOf(c));
            return demuxer.Tracks.All(t => MovSampleEntries.Unsupported(t) is null);
        })];

    private static byte[] Remux(string path, MovFormat? format = null, Func<Stream, Stream>? wrap = null)
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(path);
        return Write(demuxer.Tracks, demuxer.Info.Metadata, Mp4WriterTests.ReadAll(demuxer).Select((p, i) => (demuxer.Tracks[p.Track].Number, p)).ToList(), format, wrap);
    }

    private static byte[] Write(IReadOnlyList<TrackInfo> tracks, MediaMetadata metadata, List<(int Track, Mp4WriterTests.Packet Packet)> packets, MovFormat? format = null, Func<Stream, Stream>? wrap = null)
    {
        MemoryStream output = new();
        using (IMuxer muxer = (format ?? MovFormat.Instance).CreateMuxer(wrap?.Invoke(output) ?? output, tracks, metadata, MediaContext.Default, leaveOpen: true))
        {
            foreach ((int track, Mp4WriterTests.Packet p) in packets)
            {
                Rational timeBase = tracks.First(t => t.Number == track).TimeBase;
                using EncodedPacket packet = new(track, p.Data, new MediaTime(p.Pts, timeBase))
                {
                    DecodeTimestamp = new MediaTime(p.Dts, timeBase),
                    Duration = p.Duration is { } d ? new MediaTime(d, timeBase) : null,
                    IsKeyframe = p.Key,
                    IsDiscardable = p.Discard,
                };
                muxer.WritePacket(packet);
            }
        }

        return output.ToArray();
    }

    /// <summary>A box found in a file: its path of types from the top, where its content starts and how long it is.</summary>
    internal sealed record Box(string Path, int Content, int Length);

    private static readonly HashSet<string> Containers = ["moov", "trak", "mdia", "minf", "stbl", "dinf", "edts", "udta", "tref", "gmhd", "wave"];

    /// <summary>Lists every box of a QuickTime or MP4 file, descending into containers and into each sample description's atoms.</summary>
    internal static List<Box> Boxes(byte[] file)
    {
        List<Box> boxes = [];
        Walk(file, 0, file.Length, "", null, false, boxes);
        return boxes;
    }

    private static void Walk(byte[] file, int start, int end, string parent, string? handler, bool stsd, List<Box> boxes)
    {
        for (int at = start; at + 8 <= end;)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            string type = Encoding.Latin1.GetString(file, at + 4, 4);
            int header = 8;
            if (size == 1)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan(at + 8));
                header = 16;
            }
            else if (size == 0)
            {
                size = end - at;
            }

            if (size < 8 || at + size > end)
            {
                return;
            }

            string path = parent.Length == 0 ? type : parent + "/" + type;
            boxes.Add(new Box(path, at + header, (int)size - header));
            int contentStart = at + header, contentEnd = (int)(at + size);
            if (type == "hdlr" && file.AsSpan(contentStart + 4, 4).SequenceEqual("mhlr"u8))
            {
                handler = Encoding.Latin1.GetString(file, contentStart + 8, 4);
            }

            if (type == "stsd")
            {
                Walk(file, contentStart + 8, contentEnd, path, handler, true, boxes);
            }
            else if (stsd)
            {
                int fields = handler switch
                {
                    "vide" => 78,
                    "soun" => BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(contentStart + 8)) switch { 1 => 44, 2 => 64, _ => 28 },
                    _ => -1,
                };
                if (fields > 0)
                {
                    Walk(file, contentStart + fields, contentEnd, path, handler, false, boxes);
                }
            }
            else if (Containers.Contains(type))
            {
                Walk(file, contentStart, contentEnd, path, handler, false, boxes);
            }

            at += (int)size;
        }
    }

    private static ReadOnlySpan<byte> Content(byte[] file, Box box) => file.AsSpan(box.Content, box.Length);

    private static Box Single(List<Box> boxes, string suffix) => Assert.Single(boxes, b => b.Path.EndsWith(suffix, StringComparison.Ordinal));

    [Fact]
    public void MovOutputIsQuickTimeAndMp4ByNameIsStillMp4()
    {
        MediaContext context = MediaContext.Default;
        Assert.IsType<MovFormat>(context.FindContainer(".mov"));
        Assert.IsType<MovFormat>(context.FindContainer("qt"));
        Assert.IsType<MovFormat>(context.FindContainer("QuickTime"));
        Assert.IsType<Mp4Format>(context.FindContainer("MP4"));
        Assert.IsType<Mp4Format>(context.FindContainer(".mp4"));
        Assert.IsType<Mp4Format>(context.FindContainer(".m4a"));
        int mov = context.Containers.ToList().IndexOf(MovFormat.Instance), mp4 = context.Containers.ToList().IndexOf(Mp4Format.Instance);
        Assert.True(mov >= 0 && mov < mp4, $"QuickTime is at {mov}, MP4 at {mp4}");

        string path = Path.Combine(Path.GetTempPath(), $"egami-mov-{Guid.NewGuid():N}.mov");
        try
        {
            MediaFile.Remux(PathOf("mp4-h264-aac.mp4"), path, cancellationToken: TestContext.Current.CancellationToken);
            byte[] file = File.ReadAllBytes(path);
            Assert.Equal("ftypqt  ", Encoding.Latin1.GetString(file, 4, 8));
        }
        finally
        {
            File.Delete(path);
        }

        MemoryStream mp4File = new();
        MediaFile.Remux(File.OpenRead(PathOf("mov-mjpeg-sowt.mov")), mp4File, "MP4", leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("ftypisom", Encoding.Latin1.GetString(mp4File.ToArray(), 4, 8));
    }

    [Theory]
    [MemberData(nameof(Mp4ReaderTests.Clips), MemberType = typeof(Mp4ReaderTests))]
    public void ReadingIsMp4Formats(string clip)
    {
        // The QuickTime format reads with the MP4 reader, so detection finding it first changes nothing.
        using IDemuxer viaMov = MovFormat.Instance.OpenDemuxer(File.OpenRead(PathOf(clip)), MediaContext.Default, leaveOpen: false);
        using IDemuxer viaMp4 = Mp4Format.Instance.OpenDemuxer(File.OpenRead(PathOf(clip)), MediaContext.Default, leaveOpen: false);
        Assert.Equal(viaMp4.Info.FormatName, viaMov.Info.FormatName);
        Assert.Equal(viaMp4.Tracks.Select(t => (t.CodecId, t.CodecPrivate.ToArray())), viaMov.Tracks.Select(t => (t.CodecId, t.CodecPrivate.ToArray())));
        Assert.Equal(Mp4WriterTests.ReadAll(viaMp4).Select(p => (p.Track, p.Pts, p.Data.Length)), Mp4WriterTests.ReadAll(viaMov).Select(p => (p.Track, p.Pts, p.Data.Length)));
    }

    [Theory]
    [MemberData(nameof(Clips))]
    public void ReadWriteReadKeepsEveryPacket(string clip)
    {
        using IDemuxer original = MediaFile.OpenDemuxer(PathOf(clip));
        List<Mp4WriterTests.Packet> before = Mp4WriterTests.ReadAll(original);
        bool fragmented = File.ReadAllBytes(PathOf(clip)).AsSpan().IndexOf("moof"u8) >= 0;
        foreach ((string layout, byte[] file) in new[]
        {
            ("moov first, in place", Remux(PathOf(clip))),
            ("moov first, from a temporary file", Remux(PathOf(clip), wrap: s => new Mp4WriterTests.NonSeekableWriteStream(s))),
            ("moov at the end", Remux(PathOf(clip), new MovFormat { MoovAtEnd = true })),
        })
        {
            Assert.Equal("ftypqt  ", Encoding.Latin1.GetString(file, 4, 8));
            List<Box> boxes = Boxes(file);
            int wide = boxes.FindIndex(b => b.Path == "wide"), mdat = boxes.FindIndex(b => b.Path == "mdat");
            Assert.True(wide >= 0 && wide + 1 == mdat, $"{layout}: wide is not right before mdat");
            Assert.All(boxes.Where(b => b.Path.EndsWith("/mdia/hdlr", StringComparison.Ordinal)), b => Assert.Equal("mhlr", Encoding.Latin1.GetString(file, b.Content + 4, 4)));
            Assert.All(boxes.Where(b => b.Path.EndsWith("/minf/hdlr", StringComparison.Ordinal)), b => Assert.Equal("dhlralis", Encoding.Latin1.GetString(file, b.Content + 4, 8)));

            using IDemuxer again = MediaFile.OpenDemuxer(new MemoryStream(file));
            Assert.Equal("QuickTime", again.Info.FormatName);
            Assert.Equal(original.Tracks.Count, again.Tracks.Count);
            for (int i = 0; i < original.Tracks.Count; i++)
            {
                TrackInfo a = original.Tracks[i], b = again.Tracks[i];
                Assert.Equal((a.CodecId, a.Kind, a.Language), (b.CodecId, b.Kind, b.Language));
                Assert.Equal(a.CodecPrivate.ToArray(), b.CodecPrivate.ToArray());
                if (a is VideoTrackInfo va && b is VideoTrackInfo vb)
                {
                    Assert.Equal((va.Width, va.Height, va.Orientation, va.Color, va.PixelAspectRatio), (vb.Width, vb.Height, vb.Orientation, vb.Color, vb.PixelAspectRatio));
                }
                else if (a is AudioTrackInfo aa && b is AudioTrackInfo ab)
                {
                    Assert.Equal((aa.SampleRate, aa.Channels, aa.BitsPerSample), (ab.SampleRate, ab.Channels, ab.BitsPerSample));
                }
            }

            List<Mp4WriterTests.Packet> after = Mp4WriterTests.ReadAll(again);
            HashSet<int> pcm = [.. Enumerable.Range(0, original.Tracks.Count).Where(i => IsPcm(original.Tracks[i]))];
            foreach (int track in pcm)
            {
                // QuickTime PCM is a sample a frame, read back a chunk at a time: the same frames at the same times.
                AssertSamePcm(layout, (AudioTrackInfo)original.Tracks[track], [.. before.Where(p => p.Track == track)], [.. after.Where(p => p.Track == track)]);
            }

            List<Mp4WriterTests.Packet> others = [.. before.Where(p => !pcm.Contains(p.Track))];
            after = [.. after.Where(p => !pcm.Contains(p.Track))];
            Assert.True(others.Count == after.Count, $"{layout}: {after.Count} packets, {others.Count} before");
            for (int i = 0; i < others.Count; i++)
            {
                Mp4WriterTests.Packet x = others[i], y = after.Where(p => p.Track == x.Track).ElementAt(others.Take(i).Count(p => p.Track == x.Track));
                Assert.True(x.Data.AsSpan().SequenceEqual(y.Data), $"{layout} packet {i}: bytes differ");
                Assert.True((x.Pts, x.Dts, x.Key) == (y.Pts, y.Dts, y.Key), $"{layout} packet {i}: {(y.Pts, y.Dts, y.Key)}, before {(x.Pts, x.Dts, x.Key)}");
                Assert.True(fragmented || x.Discard == y.Discard, $"{layout} packet {i}: discardable {y.Discard}, before {x.Discard}");
            }
        }
    }

    [Fact]
    public void QuickTimeOnlyTracksAreWrittenBackByteForByte()
    {
        // mov-tmcd.mov's timecode track is passed through: its sample description and samples come back unchanged.
        byte[] source = File.ReadAllBytes(PathOf("mov-tmcd.mov"));
        byte[] file = Remux(PathOf("mov-tmcd.mov"));
        static Box Entry(byte[] f) => Boxes(f).Single(b => b.Path.EndsWith("stsd/tmcd", StringComparison.Ordinal));
        Assert.Equal(Content(source, Entry(source)).ToArray(), Content(file, Entry(file)).ToArray());
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(file));
        Assert.Single(demuxer.Tracks, t => t.CodecId == CodecIds.QuickTimeOther);
        Assert.Contains(Boxes(file), b => b.Path.EndsWith("mdia/hdlr", StringComparison.Ordinal) && Encoding.Latin1.GetString(file, b.Content + 4, 8) == "mhlrtmcd");
        Assert.Equal(MediaFile.Probe(PathOf("mov-tmcd.mov")).Timecode, MediaFile.Probe(new MemoryStream(file)).Timecode);
    }

    [Fact]
    public void AacGoesInAWaveAtomAndReadsBackAsAac()
    {
        byte[] file = Remux(PathOf("mp4-h264-aac.mp4"));
        List<Box> boxes = Boxes(file);
        Box entry = Single(boxes, "stsd/mp4a");
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(Content(file, entry)[8..]));
        Assert.Equal(-2, BinaryPrimitives.ReadInt16BigEndian(Content(file, entry)[20..]));
        Assert.Equal(1024u, BinaryPrimitives.ReadUInt32BigEndian(Content(file, entry)[28..]));
        Assert.Equal("mp4a", Encoding.Latin1.GetString(Content(file, Single(boxes, "mp4a/wave/frma"))));
        Single(boxes, "mp4a/wave/esds");
        Single(boxes, "mp4a/chan");
        Single(boxes, "stsd/avc1/avcC");
        Single(boxes, "stsd/avc1/pasp");
        using IDemuxer original = MediaFile.OpenDemuxer(PathOf("mp4-h264-aac.mp4"));
        using IDemuxer again = MediaFile.OpenDemuxer(new MemoryStream(file));
        Assert.Equal(CodecIds.Aac, again.Tracks[1].CodecId);
        Assert.Equal(original.Tracks[1].CodecPrivate.ToArray(), again.Tracks[1].CodecPrivate.ToArray());
    }

    [Fact]
    public void AlacGoesInAWaveAtom()
    {
        byte[] file = Remux(Path.Combine(Corpus.Directory, "audio", "alac-files", "mov-alac-mono.mov"));
        List<Box> boxes = Boxes(file);
        Assert.Equal("alac", Encoding.Latin1.GetString(Content(file, Single(boxes, "alac/wave/frma"))));
        Assert.Equal(4 + 24, Single(boxes, "alac/wave/alac").Length);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(file));
        AudioTrackInfo track = Assert.IsType<AudioTrackInfo>(demuxer.Tracks[0]);
        Assert.Equal((CodecIds.Alac, 22050, 1, 16), (track.CodecId, track.SampleRate, track.Channels, track.BitsPerSample));
    }

    public static TheoryData<string, int, int, int, string, int> Pcm => new()
    {
        { CodecIds.PcmLittleEndian, 16, 2, 48000, "sowt", 0 },
        { CodecIds.PcmBigEndian, 16, 1, 44100, "twos", 0 },
        { CodecIds.PcmLittleEndian, 8, 1, 8000, "raw ", 0 },
        { CodecIds.PcmLittleEndian, 24, 2, 48000, "in24", 1 },
        { CodecIds.PcmBigEndian, 24, 6, 48000, "in24", 1 },
        { CodecIds.PcmLittleEndian, 32, 1, 48000, "in32", 1 },
        { CodecIds.PcmBigEndian, 32, 2, 32000, "in32", 1 },
        { CodecIds.PcmFloat, 32, 2, 48000, "fl32", 1 },
        { CodecIds.PcmFloat, 64, 1, 44100, "fl64", 1 },
        { CodecIds.PcmLittleEndian, 24, 2, 96000, "lpcm", 2 },
        { CodecIds.PcmBigEndian, 16, 2, 192000, "lpcm", 2 },
        { CodecIds.PcmFloat, 32, 8, 96000, "lpcm", 2 },
    };

    [Theory]
    [MemberData(nameof(Pcm))]
    public void PcmTakesQuickTimesSoundDescriptions(string codec, int bits, int channels, int rate, string type, int version)
    {
        AudioTrackInfo track = new() { Number = 1, Kind = TrackKind.Audio, CodecId = codec, TimeBase = new Rational(1, rate), SampleRate = rate, Channels = channels, BitsPerSample = bits };
        int frame = bits / 8 * channels, perPacket = rate / 50;
        byte[] data = new byte[frame * perPacket * 60];
        new Random(bits * channels).NextBytes(data);
        List<(int, Mp4WriterTests.Packet)> packets = [.. Enumerable.Range(0, 60).Select(i => (1, new Mp4WriterTests.Packet(0, (long)i * perPacket, (long)i * perPacket, perPacket, true, false, data.AsSpan(i * perPacket * frame, perPacket * frame).ToArray())))];
        byte[] file = Write([track], MediaMetadata.Empty, packets);
        List<Box> boxes = Boxes(file);

        // QuickTime's layout, as QuickTime and FFmpeg write it: a sample a frame, each one tick of the sample rate, in chunks
        // of about half a second (or 1 MB).
        uint total = (uint)(perPacket * 60);
        int packetBytes = perPacket * frame;
        Assert.Equal((uint[])[0, 1, total, 1], U32s(Content(file, Single(boxes, "stts"))));
        Assert.Equal((uint[])[0, (uint)frame, total], U32s(Content(file, Single(boxes, "stsz"))));
        uint[] stsc = U32s(Content(file, Single(boxes, "stsc")));
        Assert.Equal((uint)(perPacket * Math.Min(26, ((1 << 20) + packetBytes - 1) / packetBytes)), stsc[3]);
        Assert.DoesNotContain(boxes, b => b.Path.EndsWith("/stss", StringComparison.Ordinal));
        Box entry = Single(boxes, "stsd/" + type);
        Assert.Equal(version, BinaryPrimitives.ReadUInt16BigEndian(Content(file, entry)[8..]));
        if (type is "in24" or "in32" or "fl32" or "fl64")
        {
            Assert.Equal(type, Encoding.Latin1.GetString(Content(file, Single(boxes, type + "/wave/frma"))));
            Assert.Equal(codec == CodecIds.PcmBigEndian ? 0 : 1, BinaryPrimitives.ReadUInt16BigEndian(Content(file, Single(boxes, type + "/wave/enda"))));
        }

        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(file));
        AudioTrackInfo back = Assert.IsType<AudioTrackInfo>(demuxer.Tracks[0]);
        Assert.Equal((codec, bits, channels, rate), (back.CodecId, back.BitsPerSample, back.Channels, back.SampleRate));
        List<Mp4WriterTests.Packet> read = Mp4WriterTests.ReadAll(demuxer);
        Assert.Equal(data, read.SelectMany(p => p.Data).ToArray());
        AssertSamePcm("written", track, [.. packets.Select(p => p.Item2)], read);
    }

    [Fact]
    public void PcmWithGapsKeepsASampleAPacket()
    {
        // A gap between packets cannot be told a sample a frame (every frame lasts one tick), so such a track keeps a sample a
        // packet, the layout older Egami.Video wrote, which reads back packet for packet.
        AudioTrackInfo track = new() { Number = 1, Kind = TrackKind.Audio, CodecId = CodecIds.PcmLittleEndian, TimeBase = new Rational(1, 48000), SampleRate = 48000, Channels = 2, BitsPerSample = 16 };
        List<(int, Mp4WriterTests.Packet)> packets = [.. Enumerable.Range(0, 10).Select(i => (1, new Mp4WriterTests.Packet(0, i * 2000L + (i >= 5 ? 500 : 0), i * 2000L + (i >= 5 ? 500 : 0), 1920, true, false, Enumerable.Repeat((byte)i, 1920 * 4).ToArray())))];
        byte[] file = Write([track], MediaMetadata.Empty, packets);
        Assert.Equal((uint[])[0, 1920 * 4, 10], U32s(Content(file, Single(Boxes(file), "stsz"))));
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(file));
        List<Mp4WriterTests.Packet> read = Mp4WriterTests.ReadAll(demuxer);
        Assert.Equal(packets.Select(p => (p.Item2.Pts, p.Item2.Data.Length)), read.Select(p => (p.Pts, p.Data.Length)));
        Assert.Equal(packets.SelectMany(p => p.Item2.Data), read.SelectMany(p => p.Data));
    }

    private static uint[] U32s(ReadOnlySpan<byte> content)
    {
        uint[] values = new uint[content.Length / 4];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = BinaryPrimitives.ReadUInt32BigEndian(content[(i * 4)..]);
        }

        return values;
    }

    private static bool IsPcm(TrackInfo track) => track.CodecId is CodecIds.PcmLittleEndian or CodecIds.PcmBigEndian or CodecIds.PcmFloat;

    /// <summary>Asserts that two runs of PCM packets hold the same frames at the same times, however they are cut into packets.</summary>
    private static void AssertSamePcm(string layout, AudioTrackInfo track, List<Mp4WriterTests.Packet> before, List<Mp4WriterTests.Packet> after)
    {
        int bits = track.BitsPerSample > 0 ? track.BitsPerSample : track.CodecId == CodecIds.PcmFloat ? 32 : 16;
        int frame = bits / 8 * Math.Max(1, track.Channels);
        Assert.True(before.SelectMany(p => p.Data).SequenceEqual(after.SelectMany(p => p.Data)), $"{layout}: PCM bytes differ");
        Assert.All(after, p => Assert.True(p.Key && p.Pts == p.Dts, $"{layout}: PCM packet at {p.Pts} is not a sync packet"));

        // Each frame's time, from the packet that holds it: equal frame for frame.
        static IEnumerable<long> Times(List<Mp4WriterTests.Packet> packets, int frame) => packets.SelectMany(p => Enumerable.Range(0, p.Data.Length / frame).Select(i => p.Pts + i));
        Assert.True(Times(before, frame).SequenceEqual(Times(after, frame)), $"{layout}: PCM frame times differ");
    }

    [Fact]
    public void VideoDescriptionsCarryColorFieldsAndAspect()
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(PathOf("mp4-hevc.mp4"));
        VideoTrackInfo track = (VideoTrackInfo)demuxer.Tracks[0] with
        {
            Color = new ColorCodePoints(9, 16, 9, false),
            FieldOrder = FieldOrder.BottomFieldFirst,
            PixelAspectRatio = new Rational(4, 3),
        };
        List<(int, Mp4WriterTests.Packet)> packets = [.. Mp4WriterTests.ReadAll(demuxer).Select(p => (track.Number, p))];
        byte[] file = Write([track], MediaMetadata.Empty, packets);
        List<Box> boxes = Boxes(file);
        Box entry = Single(boxes, "stsd/hvc1");
        Assert.Equal("HEVC", Encoding.ASCII.GetString(Content(file, entry).Slice(43, Content(file, entry)[42])));
        Assert.Equal((byte[])[.. "nclc"u8, 0, 9, 0, 16, 0, 9], Content(file, Single(boxes, "hvc1/colr")).ToArray());
        Assert.Equal((byte[])[2, 6], Content(file, Single(boxes, "hvc1/fiel")).ToArray());
        Assert.Equal((byte[])[0, 0, 0, 4, 0, 0, 0, 3], Content(file, Single(boxes, "hvc1/pasp")).ToArray());
        VideoTrackInfo back = Assert.IsType<VideoTrackInfo>(MediaFile.OpenDemuxer(new MemoryStream(file)).Tracks[0]);
        Assert.Equal((CodecIds.Hevc, track.Color, FieldOrder.BottomFieldFirst, new Rational(4, 3)), (back.CodecId, back.Color, back.FieldOrder, back.PixelAspectRatio));

        // Full range has no nclc field: ISO's nclx carries it.
        byte[] full = Write([track with { Color = new ColorCodePoints(1, 1, 1, true) }], MediaMetadata.Empty, packets);
        Assert.Equal((byte[])[.. "nclx"u8, 0, 1, 0, 1, 0, 1, 0x80], Content(full, Single(Boxes(full), "hvc1/colr")).ToArray());
    }

    [Fact]
    public void MotionJpegAKeepsItsTypeOnARemux()
    {
        // mjpa reads as Motion JPEG; a QuickTime remux keeps the mjpa entry type (and compressor name) and the samples.
        byte[] source = File.ReadAllBytes(PathOf("mov-mjpa.mov"));
        byte[] file = Remux(PathOf("mov-mjpa.mov"));
        List<Box> boxes = Boxes(file);
        Box entry = Single(boxes, "stsd/mjpa");
        Assert.DoesNotContain(boxes, b => b.Path.EndsWith("stsd/jpeg", StringComparison.Ordinal));
        Box was = Single(Boxes(source), "stsd/mjpa");
        Assert.Equal(source.AsSpan(was.Content + 42, 32).ToArray(), file.AsSpan(entry.Content + 42, 32).ToArray());
        using IDemuxer a = MediaFile.OpenDemuxer(PathOf("mov-mjpa.mov")), b = MediaFile.OpenDemuxer(new MemoryStream(file));
        Assert.Equal(CodecIds.MotionJpeg, b.Tracks[0].CodecId);
        Assert.Equal(Mp4WriterTests.ReadAll(a).Select(p => p.Data), Mp4WriterTests.ReadAll(b).Select(p => p.Data));

        // A Motion JPEG track that did not come from QuickTime (a fresh encode) is Photo JPEG.
        VideoTrackInfo fresh = (VideoTrackInfo)a.Tracks[0] with { QuickTimeEntry = ReadOnlyMemory<byte>.Empty };
        byte[] encoded = Write([fresh], MediaMetadata.Empty, [(fresh.Number, new Mp4WriterTests.Packet(fresh.Number, 0, 0, 1, true, false, [0xFF, 0xD8, 0xFF, 0xD9]))]);
        Single(Boxes(encoded), "stsd/jpeg");
    }

    [Fact]
    public void MotionJpegIsPhotoJpeg()
    {
        byte[] file = Remux(PathOf("mp4-mjpeg.mp4"));
        List<Box> boxes = Boxes(file);
        Single(boxes, "stsd/jpeg");
        Assert.Equal((byte[])[1, 0], Content(file, Single(boxes, "jpeg/fiel")).ToArray());
        Assert.Equal(CodecIds.MotionJpeg, MediaFile.Probe(new MemoryStream(file)).VideoTrack!.CodecId);
    }

    private static VideoTrackInfo Raw(string? fourCC, ChromaFormat chroma, int depth, int width = 50, int height = 4) => new()
    {
        Number = 1,
        Kind = TrackKind.Video,
        CodecId = CodecIds.Uncompressed,
        TimeBase = new Rational(1, 25),
        FrameRate = new Rational(25, 1),
        Width = width,
        Height = height,
        FourCC = fourCC,
        ChromaFormat = chroma,
        BitDepth = depth,
    };

    /// <summary>Writes one frame of a track and returns the file, its sample description and the frame as stored.</summary>
    private static (byte[] File, List<Box> Boxes, byte[] Stored) WriteFrame(VideoTrackInfo track, byte[] frame)
    {
        byte[] file = Write([track], MediaMetadata.Empty, [(1, new Mp4WriterTests.Packet(0, 0, 0, 1, true, false, frame))]);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(file));
        return (file, Boxes(file), demuxer.ReadPacket()!.Data.ToArray());
    }

    [Fact]
    public void UyvyAndV210AreStoredAsTheyCome()
    {
        foreach ((string fourCC, string type, int depth, int size) in new[] { ("UYVY", "2vuy", 8, 25 * 4 * 4), ("v210", "v210", 10, 128 * 2 * 4) })
        {
            byte[] frame = new byte[size];
            new Random(size).NextBytes(frame);
            (byte[] file, List<Box> boxes, byte[] stored) = WriteFrame(Raw(fourCC, ChromaFormat.Yuv422, depth), frame);
            Single(boxes, $"stsd/{type}");
            Assert.Equal((byte[])[1, 0], Content(file, Single(boxes, $"{type}/fiel")).ToArray());
            Single(boxes, $"{type}/pasp");
            Box clap = Single(boxes, $"{type}/clap");
            Assert.Equal(50u, BinaryPrimitives.ReadUInt32BigEndian(Content(file, clap)));
            Assert.Equal(frame, stored);
            VideoTrackInfo read = MediaFile.Probe(new MemoryStream(file)).VideoTrack!;
            Assert.Equal((CodecIds.Uncompressed, fourCC, ChromaFormat.Yuv422, depth), (read.CodecId, read.FourCC, read.ChromaFormat, read.BitDepth));
        }
    }

    /// <summary>Reads a file's one video track and decodes its first frame with the uncompressed codec.</summary>
    private static YuvVideoFrame DecodeFirst(byte[] file)
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(file));
        VideoTrackInfo track = Assert.IsType<VideoTrackInfo>(Assert.Single(demuxer.Tracks));
        Assert.Equal(CodecIds.Uncompressed, track.CodecId);
        Assert.True(RawVideoCodec.Instance.CanDecode(track));
        using IVideoDecoder decoder = RawVideoCodec.Instance.CreateDecoder(track, null, MediaContext.Default);
        using (EncodedPacket packet = demuxer.ReadPacket()!)
        {
            decoder.Send(packet);
        }

        Assert.True(decoder.TryReceive(out YuvVideoFrame? frame));
        return frame;
    }

    [Fact]
    public void TwoVuyV210AndRawDecodeToTheSourceFrames()
    {
        // 2vuy from planar 8-bit 4:2:2 (odd width, so the last pair repeats its Y and decodes back to the source).
        int w = 5, h = 3, half = 3;
        byte[] planar = [.. Enumerable.Range(0, (w * h) + (2 * half * h)).Select(i => (byte)((i * 11) + 3))];
        using (YuvVideoFrame frame = DecodeFirst(WriteFrame(Raw("Y42B", ChromaFormat.Yuv422, 8, w, h), planar).File))
        {
            YuvRaster<byte> planes = Assert.IsType<YuvRaster<byte>>(frame.Raster);
            Assert.Equal((ChromaFormat.Yuv422, 8), (planes.ChromaFormat, planes.BitDepth));
            for (int y = 0; y < h; y++)
            {
                Assert.Equal(planar.AsSpan(y * w, w).ToArray(), planes.Y.Row(y).ToArray());
                Assert.Equal(planar.AsSpan((w * h) + (y * half), half).ToArray(), planes.U!.Row(y).ToArray());
                Assert.Equal(planar.AsSpan((w * h) + (half * h) + (y * half), half).ToArray(), planes.V!.Row(y).ToArray());
            }
        }

        // v210 from planar 10-bit 4:2:2.
        w = 7;
        half = 4;
        ushort[] samples = [.. Enumerable.Range(0, (w * h) + (2 * half * h)).Select(i => (ushort)((i * 53) & 0x3FF))];
        byte[] ten = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(ten.AsSpan(i * 2), samples[i]);
        }

        using (YuvVideoFrame frame = DecodeFirst(WriteFrame(Raw(null, ChromaFormat.Yuv422, 10, w, h), ten).File))
        {
            YuvRaster<ushort> planes = Assert.IsType<YuvRaster<ushort>>(frame.Raster);
            for (int y = 0; y < h; y++)
            {
                Assert.Equal(samples.AsSpan(y * w, w).ToArray(), planes.Y.Row(y).ToArray());
                Assert.Equal(samples.AsSpan((w * h) + (y * half), half).ToArray(), planes.U!.Row(y).ToArray());
                Assert.Equal(samples.AsSpan((w * h) + (half * h) + (y * half), half).ToArray(), planes.V!.Row(y).ToArray());
            }
        }

        // raw (24-bit R, G, B) from planar G, B, R: the frame comes back as the same G, B, R planes.
        w = 3;
        h = 2;
        byte[] gbr = [.. Enumerable.Range(0, 3 * w * h).Select(i => (byte)((i * 29) + 1))];
        VideoTrackInfo source = Raw("444P", ChromaFormat.Yuv444, 8, w, h) with { Color = new ColorCodePoints(1, 13, 0, true) };
        using (YuvVideoFrame frame = DecodeFirst(WriteFrame(source, gbr).File))
        {
            YuvRaster<byte> planes = Assert.IsType<YuvRaster<byte>>(frame.Raster);
            Assert.Equal((ChromaFormat.Yuv444, YuvMatrix.Identity), (planes.ChromaFormat, planes.Color.Matrix));
            for (int y = 0; y < h; y++)
            {
                Assert.Equal(gbr.AsSpan(y * w, w).ToArray(), planes.Y.Row(y).ToArray());
                Assert.Equal(gbr.AsSpan((w * h) + (y * w), w).ToArray(), planes.U!.Row(y).ToArray());
                Assert.Equal(gbr.AsSpan((2 * w * h) + (y * w), w).ToArray(), planes.V!.Row(y).ToArray());
            }
        }
    }

    private static byte[] Entry(byte[] file, string type)
    {
        Box box = Single(Boxes(file), $"stsd/{type}");
        return file.AsSpan(box.Content - 8, box.Length + 8).ToArray();
    }

    [Fact]
    public void UncompressedTracksKeepTheirEntryOnARemux()
    {
        foreach ((VideoTrackInfo track, string type, int size) in new[]
        {
            (Raw("UYVY", ChromaFormat.Yuv422, 8), "2vuy", 25 * 4 * 4),
            (Raw("v210", ChromaFormat.Yuv422, 10), "v210", 128 * 2 * 4),
            (Raw("444P", ChromaFormat.Yuv444, 8) with { Color = new ColorCodePoints(1, 13, 0, true) }, "raw ", 50 * 4 * 3),
        })
        {
            byte[] frame = new byte[size];
            new Random(size).NextBytes(frame);
            byte[] source = WriteFrame(track, frame).File;

            // Another compressor name in the source entry shows that a remux copies the entry rather than writing its own.
            Box entry = Single(Boxes(source), $"stsd/{type}");
            source.AsSpan(entry.Content + 42, 32).Clear();
            source[entry.Content + 42] = 4;
            "Test"u8.CopyTo(source.AsSpan(entry.Content + 43));

            string path = Path.Combine(Path.GetTempPath(), $"egami-mov-entry-{Guid.NewGuid():N}.mov");
            try
            {
                File.WriteAllBytes(path, source);
                byte[] mov = Remux(path);
                Assert.Equal(Entry(source, type), Entry(mov, type));
                using (IDemuxer a = MediaFile.OpenDemuxer(new MemoryStream(source)), b = MediaFile.OpenDemuxer(new MemoryStream(mov)))
                {
                    VideoTrackInfo x = (VideoTrackInfo)a.Tracks[0], y = (VideoTrackInfo)b.Tracks[0];
                    Assert.Equal((x.CodecId, x.FourCC, x.Width, x.Height), (y.CodecId, y.FourCC, y.Width, y.Height));
                    Assert.Equal(a.ReadPacket()!.Data.ToArray(), b.ReadPacket()!.Data.ToArray());
                }

                // MP4 keeps the entry too, as it did when these tracks read as pass-through.
                using IDemuxer demuxer = MediaFile.OpenDemuxer(path);
                MemoryStream mp4 = new();
                using (IMuxer muxer = Mp4Format.Instance.CreateMuxer(mp4, demuxer.Tracks, MediaMetadata.Empty, MediaContext.Default, leaveOpen: true))
                {
                    using EncodedPacket packet = demuxer.ReadPacket()!;
                    muxer.WritePacket(packet);
                }

                Assert.Equal(Entry(source, type), Entry(mp4.ToArray(), type));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void RawRgbGoesToMatroskaAsAQuickTimeTrack()
    {
        // Matroska has no layout name for QuickTime's raw RGB, so it keeps the entry as V_QUICKTIME, as before raw decoded.
        VideoTrackInfo gbr = Raw("444P", ChromaFormat.Yuv444, 8, 2, 1) with { Color = new ColorCodePoints(1, 13, 0, true) };
        byte[] mov = WriteFrame(gbr, [1, 2, 3, 4, 5, 6]).File;
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(mov));
        Assert.Equal("raw ", ((VideoTrackInfo)demuxer.Tracks[0]).FourCC);
        MemoryStream mkv = new();
        using (IMuxer muxer = MatroskaFormat.Instance.CreateMuxer(mkv, demuxer.Tracks, MediaMetadata.Empty, MediaContext.Default, leaveOpen: true))
        {
            using EncodedPacket packet = demuxer.ReadPacket()!;
            muxer.WritePacket(packet);
        }

        mkv.Position = 0;
        using IDemuxer back = MediaFile.OpenDemuxer(mkv);
        Assert.Equal(CodecIds.QuickTimeVideo, back.Tracks[0].CodecId);
        Assert.Equal(Entry(mov, "raw "), back.Tracks[0].CodecPrivate.ToArray());
    }

    [Fact]
    public void PlanarAndYuyvFramesArePackedAs2vuy()
    {
        int w = 5, h = 2, half = 3;
        byte[] planar = new byte[(w * h) + (2 * half * h)];
        for (int i = 0; i < planar.Length; i++)
        {
            planar[i] = (byte)(i + 1);
        }

        (_, List<Box> boxes, byte[] stored) = WriteFrame(Raw("Y42B", ChromaFormat.Yuv422, 8, w, h), planar);
        Single(boxes, "stsd/2vuy");
        // Row 0: Cb Y0 Cr Y1 for pixels 0-1, 2-3, and 4 with its Y repeated.
        Assert.Equal((byte[])[11, 1, 17, 2, 12, 3, 18, 4, 13, 5, 19, 5], stored[..12]);
        Assert.Equal((byte[])[14, 6, 20, 7, 15, 8, 21, 9, 16, 10, 22, 10], stored[12..]);

        byte[] yuyv = [1, 2, 3, 4, 5, 6, 7, 8];
        (_, _, byte[] swapped) = WriteFrame(Raw("YUY2", ChromaFormat.Yuv422, 8, 2, 2), yuyv);
        Assert.Equal((byte[])[2, 1, 4, 3, 6, 5, 8, 7], swapped);
    }

    [Fact]
    public void Planar10BitFramesArePackedAsV210()
    {
        int w = 7, h = 2, half = 4;
        ushort[] samples = [.. Enumerable.Range(0, (w * h) + (2 * half * h)).Select(i => (ushort)((i * 37) & 0x3FF))];
        byte[] planar = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(planar.AsSpan(i * 2), samples[i]);
        }

        (_, List<Box> boxes, byte[] stored) = WriteFrame(Raw(null, ChromaFormat.Yuv422, 10, w, h), planar);
        Single(boxes, "stsd/v210");
        Assert.Equal(128 * h, stored.Length);

        // The same frame read back through the uncompressed codec's v210 layout gives the planar samples.
        VideoTrackInfo v210 = Raw("v210", ChromaFormat.Yuv422, 10, w, h);
        using IVideoDecoder decoder = RawVideoCodec.Instance.CreateDecoder(v210, null, MediaContext.Default);
        decoder.Send(new EncodedPacket(1, stored, MediaTime.Zero) { IsKeyframe = true });
        Assert.True(decoder.TryReceive(out YuvVideoFrame? frame));
        using (frame)
        {
            YuvRaster<ushort> planes = Assert.IsType<YuvRaster<ushort>>(frame.Raster);
            for (int y = 0; y < h; y++)
            {
                Assert.Equal(samples.AsSpan(y * w, w).ToArray(), planes.Y.Row(y).ToArray());
                Assert.Equal(samples.AsSpan((w * h) + (y * half), half).ToArray(), planes.U!.Row(y).ToArray());
                Assert.Equal(samples.AsSpan((w * h) + (half * h) + (y * half), half).ToArray(), planes.V!.Row(y).ToArray());
            }
        }
    }

    [Fact]
    public void BgrAndGbrFramesAreStoredAsRawRgb()
    {
        // AVI's BI_RGB: bottom-up rows of B, G, R padded to four bytes.
        byte[] header = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0), 40);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), 24);
        VideoTrackInfo bgr = new() { Number = 1, Kind = TrackKind.Video, CodecId = CodecIds.VfwFourCC, CodecPrivate = header, TimeBase = new Rational(1, 25), Width = 2, Height = 2 };
        byte[] frame = [1, 2, 3, 4, 5, 6, 0, 0, 7, 8, 9, 10, 11, 12, 0, 0];
        (byte[] file, List<Box> boxes, byte[] stored) = WriteFrame(bgr, frame);
        Single(boxes, "stsd/raw ");
        Assert.DoesNotContain(boxes, b => b.Path.EndsWith("/clap", StringComparison.Ordinal));
        Assert.Equal((byte[])[9, 8, 7, 12, 11, 10, 3, 2, 1, 6, 5, 4], stored);
        Assert.Equal("ftypqt  ", Encoding.Latin1.GetString(file, 4, 8));

        // Planar G, B, R (the identity matrix).
        VideoTrackInfo gbr = Raw("444P", ChromaFormat.Yuv444, 8, 2, 1) with { Color = new ColorCodePoints(1, 13, 0, true) };
        (_, _, byte[] rgb) = WriteFrame(gbr, [1, 2, 3, 4, 5, 6]);
        Assert.Equal((byte[])[5, 1, 3, 6, 2, 4], rgb);
    }

    [Fact]
    public void VideoWriterWrites2vuyFromRgbFrames()
    {
        string path = Path.Combine(Path.GetTempPath(), $"egami-mov-2vuy-{Guid.NewGuid():N}.mov");
        try
        {
            using (Raster<Rgb8> picture = Raster.Create<Rgb8>(32, 16))
            using (VideoWriter writer = VideoWriter.Create(path, new VideoWriterOptions { Codec = RawVideoCodec.Instance, ChromaFormat = ChromaFormat.Yuv422, FrameRate = new Rational(25, 1) }))
            {
                writer.WriteFrame(picture);
                writer.WriteFrame(picture);
            }

            byte[] file = File.ReadAllBytes(path);
            Single(Boxes(file), "stsd/2vuy");
            using IDemuxer demuxer = MediaFile.OpenDemuxer(path);
            Assert.Equal(16 * 4 * 16, demuxer.ReadPacket()!.Data.Length);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MovTextGoesOnASubtitleTrack()
    {
        byte[] file = Remux(PathOf("mp4-movtext.mp4"));
        List<Box> boxes = Boxes(file);
        Box hdlr = Assert.Single(boxes, b => b.Path.EndsWith("mdia/hdlr", StringComparison.Ordinal) && Encoding.Latin1.GetString(file, b.Content + 8, 4) == "sbtl");
        Assert.NotNull(hdlr);
        Single(boxes, "minf/gmhd/gmin");
        Single(boxes, "stsd/tx3g");
        Assert.Equal(CodecIds.MovText, MediaFile.Probe(new MemoryStream(file)).Tracks[1].CodecId);
    }

    [Theory]
    [InlineData("mov-metadata.mov")]
    [InlineData("mp4-metadata.mp4")]
    [InlineData("mp4box-chapqt.mp4")]
    public void TagsChaptersAndCoverArtSurviveARemux(string clip)
    {
        MediaInfo before = MediaFile.Probe(PathOf(clip));
        byte[] file = Remux(PathOf(clip));
        MediaInfo after = MediaFile.Probe(new MemoryStream(file));
        Assert.Equal(before.Tags.Where(t => t.Key is not ("MAJOR_BRAND" or "iTunSMPB")).OrderBy(t => t.Key), after.Tags.Where(t => t.Key is not ("MAJOR_BRAND" or "iTunSMPB")).OrderBy(t => t.Key));
        Assert.Equal(before.Chapters.Select(c => (c.Start.ToTimeSpan(), c.Title)), after.Chapters.Select(c => (c.Start.ToTimeSpan(), c.Title)));
        Assert.Equal(before.Attachments.Select(a => (a.MediaType, a.Data.ToArray())), after.Attachments.Select(a => (a.MediaType, a.Data.ToArray())));
        if (before.Tags.TryGetValue("TITLE", out string? title))
        {
            // The title is also QuickTime user data text: length, the packed language "und", then UTF-8.
            Box nam = Boxes(file).Single(b => b.Path == "moov/udta/©nam");
            Assert.Equal(Encoding.UTF8.GetByteCount(title), BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(nam.Content)));
            Assert.Equal(0x55C4, BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(nam.Content + 2)));
            Assert.Equal(title, Encoding.UTF8.GetString(file, nam.Content + 4, Encoding.UTF8.GetByteCount(title)));
        }

        if (before.Chapters.Count > 0)
        {
            // The chapter track is a QuickTime text track, with the text media header.
            List<Box> boxes = Boxes(file);
            Assert.Contains(boxes, b => b.Path.EndsWith("mdia/hdlr", StringComparison.Ordinal) && Encoding.Latin1.GetString(file, b.Content + 4, 8) == "mhlrtext");
            Single(boxes, "gmhd/text");
        }
    }

    [Theory]
    [InlineData(ImageOrientation.Rotate90)]
    [InlineData(ImageOrientation.FlipHorizontal)]
    public void OrientationIsWrittenAsTheDisplayMatrix(ImageOrientation orientation)
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(PathOf("mp4-mjpeg.mp4"));
        VideoTrackInfo track = (VideoTrackInfo)demuxer.Tracks[0] with { Orientation = orientation };
        byte[] file = Write([track], MediaMetadata.Empty, [(track.Number, Mp4WriterTests.ReadAll(demuxer)[0])]);
        Assert.Equal(orientation, MediaFile.Probe(new MemoryStream(file)).VideoTrack!.Orientation);
    }

    public static TheoryData<string, string> Refused => new()
    {
        { CodecIds.Vp9, "MP4" },
        { CodecIds.Av1, "MP4" },
        { CodecIds.Vp8, "MP4" },
        { CodecIds.Ffv1, "Matroska" },
        { CodecIds.Opus, "MP4" },
        { CodecIds.Flac, "MP4" },
        { CodecIds.Vorbis, "MP4" },
        { CodecIds.Mpeg2Video, "MP4" },
        { CodecIds.Mp4WebVtt, "MP4" },
        { CodecIds.SubRip, "Matroska" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void CodecsQuickTimeCannotHoldAreRefusedNamingAnotherFormat(string codec, string instead)
    {
        TrackInfo track = codec switch
        {
            CodecIds.Vp9 or CodecIds.Av1 or CodecIds.Vp8 or CodecIds.Ffv1 or CodecIds.Mpeg2Video => new VideoTrackInfo { Number = 1, Kind = TrackKind.Video, CodecId = codec, CodecPrivate = new byte[4], TimeBase = new Rational(1, 25), Width = 16, Height = 16 },
            CodecIds.Mp4WebVtt or CodecIds.SubRip => new TrackInfo { Number = 1, Kind = TrackKind.Subtitle, CodecId = codec, TimeBase = new Rational(1, 1000) },
            _ => new AudioTrackInfo { Number = 1, Kind = TrackKind.Audio, CodecId = codec, TimeBase = new Rational(1, 48000), SampleRate = 48000, Channels = 2 },
        };
        NotSupportedException e = Assert.Throws<NotSupportedException>(() => MovFormat.Instance.CreateMuxer(new MemoryStream(), [track], MediaContext.Default, leaveOpen: false));
        Assert.Contains(instead, e.Message, StringComparison.Ordinal);
        Assert.Contains(codec, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CodecIds.Aac)]
    [InlineData(CodecIds.Avc)]
    public void ATrackWithoutItsKindsInfoIsRefusedWhenTheMuxerIsMade(string codec)
    {
        // A demuxer that cannot tell a track's kind gives a plain TrackInfo; writing its sample entry needs the sample rate or
        // the size, so both writers refuse it up front instead of failing at Finish.
        TrackInfo track = new() { Number = 1, Kind = TrackKind.Other, CodecId = codec, TimeBase = new Rational(1, 1000) };
        foreach (ContainerFormat format in (ContainerFormat[])[MovFormat.Instance, Mp4Format.Instance])
        {
            NotSupportedException e = Assert.Throws<NotSupportedException>(() => format.CreateMuxer(new MemoryStream(), [track], MediaContext.Default, leaveOpen: false));
            Assert.Contains("TrackInfo", e.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void UncompressedLayoutsWithoutAQuickTimeTypeAreRefused()
    {
        NotSupportedException e = Assert.Throws<NotSupportedException>(() => MovFormat.Instance.CreateMuxer(new MemoryStream(), [Raw("I420", ChromaFormat.Yuv420, 8)], MediaContext.Default, leaveOpen: false));
        Assert.Contains("Matroska", e.Message, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() => new MovFormat { MoovAtEnd = true }.CreateMuxer(new Mp4WriterTests.NonSeekableWriteStream(new MemoryStream()), [Raw("UYVY", ChromaFormat.Yuv422, 8)], MediaContext.Default, leaveOpen: false));
    }

    /// <summary>A second of 2vuy frames at a frame rate, in a time base of the rate's numerator.</summary>
    private static (VideoTrackInfo Track, List<(int, Mp4WriterTests.Packet)> Packets) Frames(Rational rate, int count)
    {
        VideoTrackInfo track = Raw("UYVY", ChromaFormat.Yuv422, 8) with { TimeBase = new Rational(1, rate.Numerator), FrameRate = rate };
        List<(int, Mp4WriterTests.Packet)> packets = [.. Enumerable.Range(0, count).Select(i => (1, new Mp4WriterTests.Packet(0, i * rate.Denominator, i * rate.Denominator, rate.Denominator, true, false, new byte[50 * 4 * 2])))];
        return (track, packets);
    }

    private static uint FirstTimecodeSample(byte[] file)
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(new MemoryStream(file));
        int number = demuxer.Tracks.Single(t => t.CodecPrivate.Length >= 8 && t.CodecPrivate.Span[4..8].SequenceEqual("tmcd"u8)).Number;
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                if (packet.TrackNumber == number)
                {
                    return BinaryPrimitives.ReadUInt32BigEndian(packet.Data.Span);
                }
            }
        }

        throw new InvalidOperationException("No timecode sample.");
    }

    [Theory]
    [InlineData(25, 1, "01:00:00:00", 90_000u, 2u)]
    [InlineData(25, 1, "10:59:59:24", 989_999u, 2u)]
    [InlineData(30000, 1001, "01:00:00:00", 108_000u, 2u)]
    [InlineData(30000, 1001, "01:00:00;00", 107_892u, 3u)]
    [InlineData(30000, 1001, "00:10:00;00", 17_982u, 3u)]
    [InlineData(30000, 1001, "00:01:00;02", 1_800u, 3u)]
    [InlineData(30000, 1001, "23:59:59;29", 2_589_407u, 3u)]
    [InlineData(60000, 1001, "01:00:00;00", 215_784u, 3u)]
    [InlineData(60000, 1001, "00:01:00.04", 3_600u, 3u)]
    [InlineData(24000, 1001, "00:00:01:23", 47u, 2u)]
    public void StartTimecodeWritesATimecodeTrackTheVideoRefersTo(int numerator, int denominator, string timecode, uint frame, uint flags)
    {
        Rational rate = new(numerator, denominator);
        (VideoTrackInfo track, List<(int, Mp4WriterTests.Packet)> packets) = Frames(rate, 30);
        MovFormat format = new() { StartTimecode = timecode };
        Assert.Equal(timecode, format.StartTimecode);
        byte[] file = Write([track], MediaMetadata.Empty, packets, format);
        List<Box> boxes = Boxes(file);

        // The sample description: drop frame (1) and 24-hour (2) flags, the video's time scale and frame duration, and the
        // whole frames a second; one sample, the frame number, lasting as long as the video.
        Box entry = Single(boxes, "stsd/tmcd");
        ReadOnlySpan<byte> e = Content(file, entry);
        Assert.Equal(flags, BinaryPrimitives.ReadUInt32BigEndian(e[12..]));
        Assert.Equal((uint)numerator, BinaryPrimitives.ReadUInt32BigEndian(e[16..]));
        Assert.Equal((uint)denominator, BinaryPrimitives.ReadUInt32BigEndian(e[20..]));
        Assert.Equal((int)Math.Round((double)numerator / denominator), e[24]);
        Assert.Equal(frame, FirstTimecodeSample(file));
        Box stts = boxes.Where(b => b.Path.EndsWith("stbl/stts", StringComparison.Ordinal)).Last();
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(stts.Content + 8)));
        Assert.Equal((uint)(30 * denominator), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(stts.Content + 12)));

        // The video track refers to it (tref tmcd with its track id, 2), and its gmhd has the timecode media information.
        Box tref = Single(boxes, "tref/tmcd");
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(tref.Content)));
        Assert.Contains(boxes, b => b.Path.EndsWith("mdia/hdlr", StringComparison.Ordinal) && Encoding.Latin1.GetString(file, b.Content + 4, 8) == "mhlrtmcd");
        Single(boxes, "minf/gmhd/gmin");
        Single(boxes, "minf/gmhd/tmcd");

        // It reads back as the same timecode, with ';' for drop frame.
        MediaInfo info = MediaFile.Probe(new MemoryStream(file));
        Assert.Equal(timecode.Replace('.', ';'), info.Timecode);
        Assert.Equal(2, info.Tracks.Count);
        Assert.False(info.Tracks[1].IsDefault);
    }

    [Theory]
    [InlineData("1:00:00:00")]
    [InlineData("01:00:00")]
    [InlineData("01-00-00-00")]
    [InlineData("01:00:00:0a")]
    [InlineData("24:00:00:00")]
    [InlineData("00:60:00:00")]
    [InlineData("00:00:60:00")]
    [InlineData("01;00;00;00")]
    [InlineData("")]
    public void StartTimecodeThatIsNoTimecodeIsRefused(string timecode)
    {
        ArgumentException e = Assert.Throws<ArgumentException>(() => new MovFormat { StartTimecode = timecode });
        Assert.Contains("HH:MM:SS:FF", e.Message, StringComparison.Ordinal);
        Assert.Equal(nameof(MovFormat.StartTimecode), e.ParamName);
    }

    [Theory]
    [InlineData(25, 1, "00:00:00:25", "frame 25")]
    [InlineData(25, 1, "01:00:00;00", "drop-frame")]
    [InlineData(30, 1, "01:00:00;00", "drop-frame")]
    [InlineData(30000, 1001, "00:01:00;00", "skipped")]
    [InlineData(30000, 1001, "00:01:00;01", "skipped")]
    [InlineData(60000, 1001, "00:02:00;03", "skipped")]
    public void StartTimecodeThatTheFrameRateDoesNotHaveIsRefused(int numerator, int denominator, string timecode, string message)
    {
        (VideoTrackInfo track, _) = Frames(new Rational(numerator, denominator), 1);
        ArgumentException e = Assert.Throws<ArgumentException>(() => new MovFormat { StartTimecode = timecode }.CreateMuxer(new MemoryStream(), [track], MediaContext.Default, leaveOpen: false));
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StartTimecodeNeedsAVideoTrackWithAFrameRate()
    {
        AudioTrackInfo audio = new() { Number = 1, Kind = TrackKind.Audio, CodecId = CodecIds.PcmLittleEndian, TimeBase = new Rational(1, 48000), SampleRate = 48000, Channels = 1, BitsPerSample = 16 };
        Assert.Contains("video track", Assert.Throws<NotSupportedException>(() => new MovFormat { StartTimecode = "01:00:00:00" }.CreateMuxer(new MemoryStream(), [audio], MediaContext.Default, leaveOpen: false)).Message, StringComparison.Ordinal);
        VideoTrackInfo video = Raw("UYVY", ChromaFormat.Yuv422, 8) with { FrameRate = null };
        Assert.Contains("frame rate", Assert.Throws<NotSupportedException>(() => new MovFormat { StartTimecode = "01:00:00:00" }.CreateMuxer(new MemoryStream(), [video], MediaContext.Default, leaveOpen: false)).Message, StringComparison.Ordinal);

        // Without a start timecode no timecode track is added.
        (VideoTrackInfo track, List<(int, Mp4WriterTests.Packet)> packets) = Frames(new Rational(25, 1), 5);
        Assert.Null(MediaFile.Probe(new MemoryStream(Write([track], MediaMetadata.Empty, packets))).Timecode);
    }

    [Fact]
    public void StartTimecodeTakesThePlaceOfTheSourcesTimecode()
    {
        MediaInfo source = MediaFile.Probe(PathOf("mov-tmcd.mov"));
        Assert.Equal("01:00:00:00", source.Timecode);
        byte[] file = Remux(PathOf("mov-tmcd.mov"), new MovFormat { StartTimecode = "02:30:00:12" });
        MediaInfo info = MediaFile.Probe(new MemoryStream(file));
        Assert.Equal("02:30:00:12", info.Timecode);

        // The timecode track keeps its place among the tracks, and there is only the one.
        Assert.Equal(source.Tracks.Select(t => (t.Number, t.Kind)), info.Tracks.Select(t => (t.Number, t.Kind)));
        Assert.Single(Boxes(file), b => b.Path.EndsWith("stsd/tmcd", StringComparison.Ordinal));
        Assert.Equal((uint)(((2 * 60) + 30) * 60 * 25) + 12, FirstTimecodeSample(file));

        // Without one, the source's comes back, now with the video track's reference and the timecode media information.
        byte[] kept = Remux(PathOf("mov-tmcd.mov"));
        List<Box> boxes = Boxes(kept);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(kept.AsSpan(Single(boxes, "tref/tmcd").Content)));
        Single(boxes, "minf/gmhd/tmcd");
        Assert.Equal("01:00:00:00", MediaFile.Probe(new MemoryStream(kept)).Timecode);
    }

    [Fact]
    public void StartTimecodeGoesThroughTheContext()
    {
        string path = Path.Combine(Path.GetTempPath(), $"egami-mov-{Guid.NewGuid():N}.mov");
        try
        {
            MediaContext context = MediaContext.Default.WithContainer(new MovFormat { StartTimecode = "00:59:58:10" });
            MediaFile.Remux(PathOf("mp4-h264-aac.mp4"), path, context: context, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("00:59:58:10", MediaFile.Probe(path).Timecode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TagsAreAlsoQuickTimeMetaKeys()
    {
        (VideoTrackInfo track, List<(int, Mp4WriterTests.Packet)> packets) = Frames(new Rational(25, 1), 5);
        Dictionary<string, string> tags = new()
        {
            ["TITLE"] = "Fjord",
            ["DATE"] = "2026-11-28T10:00:00+0100",
            ["LOCATION"] = "+59.9139+010.7522/",
            ["MAKE"] = "Egami",
            ["MODEL"] = "Test camera",
            ["ENCODER"] = "Egami.Video",
            ["com.apple.quicktime.rating.user"] = "4",
            ["COMMENT"] = "Ünïcode ✓",
            ["CUSTOM"] = "freeform",
        };
        byte[] file = Write([track], new MediaMetadata { Tags = tags }, packets);
        List<Box> boxes = Boxes(file);

        // moov's meta, before udta (FFmpeg reads keys only there), with an mdta handler, the keys, and one item each.
        Box meta = Single(boxes, "moov/meta");
        Assert.True(meta.Content < Single(boxes, "moov/udta").Content);
        string text = Encoding.UTF8.GetString(file, meta.Content, meta.Length);
        Assert.Equal("hdlr", Encoding.Latin1.GetString(file, meta.Content + 4, 4));
        Assert.Equal("mdta", Encoding.Latin1.GetString(file, meta.Content + 8 + 8, 4));
        string[] keys = ["title", "creationdate", "location.ISO6709", "make", "model", "software", "rating.user", "comment"];
        foreach (string key in keys)
        {
            Assert.Contains("mdta" + Mp4Metadata.AppleKeyPrefix + key, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("CUSTOM", text, StringComparison.Ordinal);

        // MAKE and MODEL have no iTunes item: they are not freeform items as well. TITLE keeps its user data text and item.
        string udta = Encoding.UTF8.GetString(file, Single(boxes, "moov/udta").Content, Single(boxes, "moov/udta").Length);
        Assert.DoesNotContain("MAKE", udta, StringComparison.Ordinal);
        Assert.DoesNotContain("rating", udta, StringComparison.Ordinal);
        Assert.Contains("CUSTOM", udta, StringComparison.Ordinal);
        Single(boxes, "moov/udta/©nam");

        // Every tag reads back with its name and value.
        MediaInfo info = MediaFile.Probe(new MemoryStream(file));
        Assert.Equal(tags.OrderBy(t => t.Key, StringComparer.Ordinal), info.Tags.Where(t => t.Key != "MAJOR_BRAND").OrderBy(t => t.Key, StringComparer.Ordinal));
    }

    [Fact]
    public void LowercaseTagNamesTakeTheirQuickTimeNames()
    {
        // FFmpeg's names (title, comment) are QuickTime's ©nam and ©cmt, and read back as TITLE and COMMENT.
        (VideoTrackInfo track, List<(int, Mp4WriterTests.Packet)> packets) = Frames(new Rational(25, 1), 5);
        byte[] file = Write([track], new MediaMetadata { Tags = new Dictionary<string, string> { ["title"] = "T", ["comment"] = "C", ["make"] = "M" } }, packets);
        List<Box> boxes = Boxes(file);
        Single(boxes, "moov/udta/©nam");
        Single(boxes, "moov/udta/©cmt");
        MediaInfo info = MediaFile.Probe(new MemoryStream(file));
        Assert.Equal("T", info.Tags["TITLE"]);
        Assert.Equal("C", info.Tags["COMMENT"]);
        Assert.Equal("M", info.Tags["MAKE"]);
    }
}
