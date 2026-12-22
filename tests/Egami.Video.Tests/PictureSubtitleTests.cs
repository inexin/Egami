using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Egami.Pixels;
using Egami.Video.Containers;
using Egami.Video.Subtitles;

namespace Egami.Video.Tests;

public class PictureSubtitleTests
{
    private const string Palette = "palette: 000000, ffffff, 808080, ff0000, 00ff00, 0000ff, ffff00, 00ffff, ff00ff, 401020, 104020, 102040, c0c0c0, eb8010, 2060e0, 101010\n";
    private static string Folder => Path.Combine(Corpus.Directory, "subtitles", "pictures");

    private static JsonElement Expected(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, name + ".json"))).RootElement;

    /// <summary>Checks every cue against the fixture script's picture: times, forced, place and pixels.</summary>
    private static void Check(PictureSubtitles subtitles, JsonElement expected, int track, long tolerance = 0)
    {
        JsonElement[] wanted = [.. expected.GetProperty("tracks")[track].GetProperty("subtitles").EnumerateArray()];
        Assert.Equal(wanted.Length, subtitles.Cues.Count);
        Assert.Equal(expected.GetProperty("width").GetInt32(), subtitles.Canvas.Width);
        Assert.Equal(expected.GetProperty("height").GetInt32(), subtitles.Canvas.Height);
        Rational clock = new(1, 90_000);
        for (int i = 0; i < wanted.Length; i++)
        {
            PictureSubtitleCue cue = subtitles.Cues[i];
            JsonElement want = wanted[i];
            Assert.InRange(cue.Start.Rescale(clock).Ticks - want.GetProperty("start").GetInt64(), -tolerance, tolerance);
            long end = want.GetProperty("end").ValueKind == JsonValueKind.Null
                ? wanted[i + 1].GetProperty("start").GetInt64()
                : want.GetProperty("end").GetInt64();
            Assert.InRange(cue.End.Rescale(clock).Ticks - end, -tolerance, tolerance);
            Assert.Equal(want.GetProperty("forced").GetBoolean(), cue.Forced);

            SubtitlePicture picture = Assert.Single(subtitles.Decode(i));
            using (picture)
            {
                Assert.Equal((want.GetProperty("x").GetInt32(), want.GetProperty("y").GetInt32()), (picture.Position.X, picture.Position.Y));
                Assert.Equal((want.GetProperty("width").GetInt32(), want.GetProperty("height").GetInt32()), (picture.Pixels.Width, picture.Pixels.Height));
                Assert.Equal(want.GetProperty("sha256").GetString(), Hash(picture.Pixels));
            }
        }
    }

    private static string Hash(Raster<Rgba8> raster)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int y = 0; y < raster.Height; y++)
        {
            hash.AppendData(MemoryMarshal.AsBytes(raster.Row(y)));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    [Theory]
    [InlineData("dvd-pal", 0)]
    [InlineData("dvd-pal", 1)]
    [InlineData("dvd-colcon", 0)]
    [InlineData("dvd-ntsc", 0)]
    public void VobSubPairMatchesTheFixture(string name, int track)
    {
        List<MediaWarning> warnings = [];
        PictureSubtitles subtitles = PictureSubtitles.Load(
            Path.Combine(Folder, name + ".idx"), track, MediaContext.Default with { Warnings = warnings.Add });

        Check(subtitles, Expected(name), track);
        Assert.Equal(track == 0 ? "en" : "de", subtitles.Language);
        Assert.Equal(CodecIds.VobSub, subtitles.CodecId);
        Assert.Empty(warnings);
    }

    [Fact]
    public void SubPathAlsoLoads() =>
        Assert.Equal(8, PictureSubtitles.Load(Path.Combine(Folder, "dvd-pal.sub")).Cues.Count);

    [Theory]
    [InlineData("dvd-pal", 0)]
    [InlineData("dvd-pal", 1)]
    [InlineData("dvd-colcon", 0)]
    public void MatroskaTrackMatchesTheFixture(string name, int track)
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, name + ".mkv"));
        TrackInfo info = demuxer.Tracks.Where(t => PictureSubtitles.IsPictureCodec(t.CodecId)).ElementAt(track);
        List<MediaWarning> warnings = [];

        PictureSubtitles subtitles = PictureSubtitles.ReadTrack(demuxer, info, MediaContext.Default with { Warnings = warnings.Add });

        Check(subtitles, Expected(name), track);
        Assert.Empty(warnings);
    }

    /// <summary>Checks every cue of a presentation graphics file against the fixture script's pictures.</summary>
    private static void CheckPgs(PictureSubtitles subtitles, JsonElement expected, string codec = CodecIds.Pgs, long shift = 0)
    {
        JsonElement[] wanted = [.. expected.GetProperty("cues").EnumerateArray()];
        Assert.Equal(codec, subtitles.CodecId);
        Assert.Equal(expected.GetProperty("width").GetInt32(), subtitles.Canvas.Width);
        Assert.Equal(expected.GetProperty("height").GetInt32(), subtitles.Canvas.Height);
        Assert.Equal(wanted.Length, subtitles.Cues.Count);
        Rational clock = new(1, 90_000);
        for (int i = 0; i < wanted.Length; i++)
        {
            PictureSubtitleCue cue = subtitles.Cues[i];
            JsonElement want = wanted[i];
            Assert.Equal(want.GetProperty("start").GetInt64(), cue.Start.Rescale(clock).Ticks + shift);
            Assert.Equal(want.GetProperty("end").GetInt64(), cue.End.Rescale(clock).Ticks + shift);
            Assert.Equal(want.GetProperty("forced").GetBoolean(), cue.Forced);

            IReadOnlyList<SubtitlePicture> pictures = subtitles.Decode(i);
            JsonElement[] objects = [.. want.GetProperty("pictures").EnumerateArray()];
            Assert.Equal(objects.Length, pictures.Count);
            for (int p = 0; p < objects.Length; p++)
            {
                using SubtitlePicture picture = pictures[p];
                JsonElement o = objects[p];
                Assert.Equal((o.GetProperty("x").GetInt32(), o.GetProperty("y").GetInt32()), (picture.Position.X, picture.Position.Y));
                Assert.Equal((o.GetProperty("width").GetInt32(), o.GetProperty("height").GetInt32()), (picture.Pixels.Width, picture.Pixels.Height));
                Assert.Equal(o.GetProperty("forced").GetBoolean(), picture.Forced);
                Assert.Equal(o.GetProperty("sha256").GetString(), Hash(picture.Pixels));
            }
        }
    }

    [Theory]
    [InlineData("pgs-1080p")]
    [InlineData("pgs-sd")]
    public void SupFileMatchesTheFixture(string name)
    {
        List<MediaWarning> warnings = [];

        PictureSubtitles subtitles = PictureSubtitles.Load(
            Path.Combine(Folder, name + ".sup"), context: MediaContext.Default with { Warnings = warnings.Add });

        CheckPgs(subtitles, Expected(name));
        Assert.Empty(warnings);
    }

    [Fact]
    public void PgsMatroskaTrackMatchesTheFixture()
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, "pgs-1080p.mkv"));
        TrackInfo info = demuxer.Tracks.Single(t => PictureSubtitles.IsPictureCodec(t.CodecId));
        List<MediaWarning> warnings = [];

        PictureSubtitles subtitles = PictureSubtitles.ReadTrack(demuxer, info, MediaContext.Default with { Warnings = warnings.Add });

        CheckPgs(subtitles, Expected("pgs-1080p"));
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("dvb-sd", ".ts")]
    [InlineData("dvb-sd", ".mkv")]
    [InlineData("dvb-hd", ".ts")]
    [InlineData("dvb-hd", ".mkv")]
    [InlineData("dvb-uhd", ".ts")]
    [InlineData("dvb-uhd", ".mkv")]
    public void DvbTrackMatchesTheFixture(string name, string extension)
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, name + extension));
        TrackInfo info = demuxer.Tracks.Single(t => PictureSubtitles.IsPictureCodec(t.CodecId));
        List<MediaWarning> warnings = [];

        PictureSubtitles subtitles = PictureSubtitles.ReadTrack(demuxer, info, MediaContext.Default with { Warnings = warnings.Add });

        // A transport stream's times count from its first one, which in these files is at 1 s.
        CheckPgs(subtitles, Expected(name), CodecIds.DvbSubtitle, extension == ".ts" ? 90_000 : 0);
        Assert.Empty(warnings);
    }

    private static byte[] DvbSegment(byte kind, params byte[] body) =>
        [0x0F, kind, 0, 1, (byte)(body.Length >> 8), (byte)body.Length, .. body];

    [Theory]
    [InlineData(new byte[] { 0, 1, 1 << 2 }, "text objects")] // An object coded as characters.
    [InlineData(new byte[] { 0, 1, 3 << 2 }, "not known")] // A coding method that is not defined.
    public void DvbObjectsThatAreNotDrawnWarn(byte[] body, string message)
    {
        // One 16x16 region of 4-bit pixels with object 1 at its corner, shown at the page's.
        byte[] packet =
        [
            .. DvbSegment(0x10, 10, 2 << 2, 0, 0, 0, 0, 0, 0),
            .. DvbSegment(0x11, 0, 0, 0, 16, 0, 16, 2 << 2, 0, 0, 0, 0, 1, 0, 0, 0, 0),
            .. DvbSegment(0x13, [.. body, 0, 0, 0, 0]),
            .. DvbSegment(0x80),
        ];
        TrackInfo track = new() { Number = 1, Kind = TrackKind.Subtitle, CodecId = CodecIds.DvbSubtitle, TimeBase = new Rational(1, 1000) };
        List<MediaWarning> warnings = [];
        using EncodedPacket encoded = Packet(packet, 0);

        PictureSubtitles subtitles = PictureSubtitles.FromPackets(track, [encoded], MediaContext.Default with { Warnings = warnings.Add });

        Assert.Empty(subtitles.Cues);
        Assert.Contains(message, Assert.Single(warnings).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2, 16, true)] // PQ.
    [InlineData(3, 18, true)] // HLG.
    [InlineData(3, 16, false)] // HLG colours are not for PQ video.
    [InlineData(1, 16, false)] // SDR BT.2020 colours are not for HDR video.
    [InlineData(4, 18, false)] // A reserved range.
    public void DvbAlternativeColoursAreOfOneTransfer(byte range, int transfer, bool used)
    {
        // One 2x2 region of 8-bit entry 0, which the alternative CLUT makes a full-range white.
        byte[] packet =
        [
            .. DvbSegment(0x10, 10, 2 << 2, 0, 0, 0, 0, 0, 0),
            .. DvbSegment(0x11, 0, 0, 0, 2, 0, 2, 3 << 2, 0, 0, 0),
            .. DvbSegment(0x12, 0, 0, 0, 0x21, 235, 128, 128, 0),
            .. DvbSegment(0x16, 0, 0, 0, range, 235, 128, 128, 0),
            .. DvbSegment(0x80),
        ];
        TrackInfo track = new() { Number = 1, Kind = TrackKind.Subtitle, CodecId = CodecIds.DvbSubtitle, TimeBase = new Rational(1, 1000) };
        using EncodedPacket encoded = Packet(packet, 0);

        PictureSubtitles subtitles = PictureSubtitles.FromPackets(track, [encoded]);

        IReadOnlyList<HdrSubtitlePicture>? pictures = subtitles.DecodeHdr(0, transfer);
        Assert.Equal(used, pictures is not null);
        if (pictures is not null)
        {
            using HdrSubtitlePicture picture = Assert.Single(pictures);
            Assert.Equal(new Rgba16(65535, 65535, 65535, 65535), picture.Pixels.Row(1)[1]);
        }
    }

    [Fact]
    public void DamagedDvbPacketsDoNotThrow()
    {
        foreach (string name in (string[])["dvb-sd", "dvb-hd", "dvb-uhd"])
        {
            using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, name + ".mkv"));
            TrackInfo info = demuxer.Tracks[0];
            List<byte[]> packets = [];
            while (demuxer.ReadPacket() is { } read)
            {
                using (read)
                {
                    packets.Add(read.Data.ToArray());
                }
            }

            Random random = new(7);
            for (int run = 0; run < 300; run++)
            {
                List<EncodedPacket> damaged = [];
                foreach ((byte[] data, int i) in packets.Select((p, i) => (p, i)))
                {
                    byte[] copy = data[..(random.Next(4) == 0 ? random.Next(data.Length) : data.Length)];
                    for (int flips = random.Next(4); flips > 0 && copy.Length > 0; flips--)
                    {
                        copy[random.Next(copy.Length)] ^= (byte)(1 << random.Next(8));
                    }

                    damaged.Add(Packet(copy, i * 1000));
                }

                PictureSubtitles subtitles = PictureSubtitles.FromPackets(info, damaged, MediaContext.Default);
                for (int i = 0; i < subtitles.Cues.Count; i++)
                {
                    foreach (SubtitlePicture picture in subtitles.Decode(i))
                    {
                        picture.Dispose();
                    }
                }

                damaged.ForEach(p => p.Dispose());
            }
        }
    }

    [Fact]
    public void ASupFileOfAnotherKindIsRefused()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".sup");
        File.WriteAllBytes(path, [(byte)'S', (byte)'P', 0, 0, 0, 0, 0, 0, 0, 0, 0, 4, 0, 4]);
        try
        {
            CorruptDataException error = Assert.Throws<CorruptDataException>(() => PictureSubtitles.Load(path));
            Assert.Contains("not a Blu-ray", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DamagedSupFilesOnlyThrowCorruptData()
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Folder, "pgs-sd.sup"));
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".sup");
        Random random = new(11);
        try
        {
            for (int round = 0; round < 600; round++)
            {
                byte[] file = round < 200 ? original[..(original.Length * round / 200)] : [.. original];
                for (int change = round < 200 ? 0 : random.Next(1, 8); change > 0; change--)
                {
                    file[random.Next(file.Length)] = (byte)random.Next(256);
                }

                File.WriteAllBytes(path, file);
                try
                {
                    PictureSubtitles subtitles = PictureSubtitles.Load(path);
                    for (int i = 0; i < Math.Min(subtitles.Cues.Count, 4); i++)
                    {
                        foreach (SubtitlePicture picture in subtitles.Decode(i))
                        {
                            picture.Dispose();
                        }
                    }
                }
                catch (CorruptDataException)
                {
                    // Nothing left to read.
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TextTracksAreRefused()
    {
        TrackInfo track = Track(CodecIds.SubRip, "");
        Assert.False(PictureSubtitles.IsPictureCodec(track.CodecId));
        Assert.Throws<NotSupportedException>(() => PictureSubtitles.FromPackets(track, []));
    }

    [Fact]
    public void MissingTrackAndEmptyIndexThrow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PictureSubtitles.Load(Path.Combine(Folder, "dvd-pal.idx"), 2));
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".idx");
        File.WriteAllText(path, "# VobSub index file, v7\n");
        try
        {
            Assert.Throws<CorruptDataException>(() => PictureSubtitles.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DelaysAddUpAndCustomColorsReplaceThePalette()
    {
        string folder = Directory.CreateTempSubdirectory("egami-vobsub-").FullName;
        try
        {
            string index = File.ReadAllText(Path.Combine(Folder, "dvd-ntsc.idx"))
                .Replace("custom colors: OFF, tridx: 0000, colors: 000000, 000000, 000000, 000000",
                    "custom colors: ON, tridx: 1000, colors: 000000, 112233, 445566, 778899")
                .Replace("timestamp:", "delay: +00:00:01:000\ndelay: -00:00:00:250\ntimestamp:");
            File.WriteAllText(Path.Combine(folder, "a.idx"), index);
            File.Copy(Path.Combine(Folder, "dvd-ntsc.sub"), Path.Combine(folder, "a.sub"));

            PictureSubtitles subtitles = PictureSubtitles.Load(Path.Combine(folder, "a.idx"));

            Assert.Equal(TimeSpan.FromMilliseconds(1150), subtitles.Cues[0].Start.ToTimeSpan());
            using SubtitlePicture picture = subtitles.Decode(0)[0];
            Assert.Equal(default, picture.Pixels.Row(0)[0]); // Background: clear by tridx.
            Assert.Equal(new Rgba8(0x44, 0x55, 0x66, 255), picture.Pixels.Row(2)[2]); // Emphasis 1.
            Assert.Equal(new Rgba8(0x11, 0x22, 0x33, 255), picture.Pixels.Row(10)[10]); // Pattern.
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void LaterSequencesGiveOneCueForEachLook()
    {
        // A 4x2 picture of pattern pixels that fades from opaque to half, hides and comes back.
        byte[] unit = Unit(
            (0, [0x03, 0x32, 0x10, 0x04, 0x00, 0xF0, 0x05, 0x00, 0x00, 0x03, 0x00, 0x00, 0x01, 0x06, 0x00, 0x04, 0x00, 0x06, 0x01]),
            (10, [0x04, 0x00, 0x80]),
            (20, [0x02]),
            (30, [0x01]),
            (40, [0x02]));

        PictureSubtitles subtitles = PictureSubtitles.FromPackets(Track(CodecIds.VobSub, "size: 720x480\n" + Palette), [Packet(unit, 1000)]);

        long[] starts = [.. subtitles.Cues.Select(c => c.Start.Rescale(new Rational(1, 90_000)).Ticks - 90_000)];
        long[] ends = [.. subtitles.Cues.Select(c => c.End.Rescale(new Rational(1, 90_000)).Ticks - 90_000)];
        Assert.Equal([0L, 10 * 1024, 30 * 1024], starts);
        Assert.Equal([10L * 1024, 20 * 1024, 40 * 1024], ends);
        using SubtitlePicture first = subtitles.Decode(0)[0];
        using SubtitlePicture second = subtitles.Decode(1)[0];
        Assert.Equal(new Rgba8(255, 255, 255, 255), first.Pixels.Row(1)[3]);
        Assert.Equal(new Rgba8(255, 255, 255, 136), second.Pixels.Row(1)[3]);
    }

    [Fact]
    public void ASequencePointingBackwardsStopsWithAWarning()
    {
        byte[] unit = Unit((0, [0x01]), (5, [0x02]));
        int second = (unit[2] << 8 | unit[3]) + 6;
        (unit[second + 2], unit[second + 3]) = (0, 6); // The last sequence points before itself.
        List<MediaWarning> warnings = [];

        PictureSubtitles subtitles = PictureSubtitles.FromPackets(
            Track(CodecIds.VobSub, Palette), [Packet(unit, 0)], MediaContext.Default with { Warnings = warnings.Add });

        Assert.Single(subtitles.Cues);
        Assert.Equal("subtitle-corrupt", Assert.Single(warnings).Code);
        Assert.Empty(subtitles.Decode(0)); // No display area was set.
    }

    [Fact]
    public void DamagedUnitsDoNotThrow()
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(Folder, "dvd-colcon.mkv"));
        TrackInfo track = demuxer.Tracks[0];
        List<byte[]> units = [];
        while (demuxer.ReadPacket() is { } packet)
        {
            units.Add(packet.Data.ToArray());
            packet.Dispose();
        }

        Random random = new(7);
        foreach (byte[] original in units)
        {
            for (int length = 0; length <= original.Length; length += 3)
            {
                DecodeAll(track, original[..length]);
            }

            for (int round = 0; round < 400; round++)
            {
                byte[] unit = [.. original];
                for (int change = random.Next(1, 8); change > 0; change--)
                {
                    // Most changes go to the header and the control sequences at the end.
                    int at = random.Next(2) == 0 ? random.Next(unit.Length) : unit.Length - 1 - random.Next(Math.Min(120, unit.Length));
                    unit[at] = (byte)random.Next(256);
                }

                DecodeAll(track, unit);
            }
        }
    }

    private static void DecodeAll(TrackInfo track, byte[] unit)
    {
        PictureSubtitles subtitles = PictureSubtitles.FromPackets(track, [Packet(unit, 0)]);
        for (int i = 0; i < Math.Min(subtitles.Cues.Count, 4); i++)
        {
            foreach (SubtitlePicture picture in subtitles.Decode(i))
            {
                Assert.InRange(picture.Position.X + picture.Pixels.Width, 1, subtitles.Canvas.Width);
                Assert.InRange(picture.Position.Y + picture.Pixels.Height, 1, subtitles.Canvas.Height);
                picture.Dispose();
            }
        }
    }

    /// <summary>A unit whose two fields are one byte pair each (a fill of pattern to the line's end), with the given sequences.</summary>
    private static byte[] Unit(params (int Date, byte[] Commands)[] sequences)
    {
        List<byte> unit = [0, 0, 0, 8, 0x00, 0x01, 0x00, 0x01];
        for (int i = 0; i < sequences.Length; i++)
        {
            int offset = unit.Count;
            int next = i + 1 < sequences.Length ? offset + 4 + sequences[i].Commands.Length + 1 : offset;
            unit.AddRange([(byte)(sequences[i].Date >> 8), (byte)sequences[i].Date, (byte)(next >> 8), (byte)next]);
            unit.AddRange(sequences[i].Commands);
            unit.Add(0xFF);
        }

        unit[0] = (byte)(unit.Count >> 8);
        unit[1] = (byte)unit.Count;
        return [.. unit];
    }

    private static TrackInfo Track(string codec, string settings) => new()
    {
        Number = 1,
        Kind = TrackKind.Subtitle,
        CodecId = codec,
        CodecPrivate = Encoding.UTF8.GetBytes(settings),
        TimeBase = new Rational(1, 1000),
    };

    private static EncodedPacket Packet(byte[] data, long milliseconds) =>
        new(1, data, new MediaTime(milliseconds, new Rational(1, 1000)));
}
