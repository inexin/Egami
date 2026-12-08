using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.Tests.Containers;

/// <summary>
/// H.264 and HEVC from a transport stream come as Annex B (start codes, parameter sets and access unit delimiters in band);
/// copied into MP4, QuickTime or Matroska they must become length-prefixed samples with an avcC or hvcC record.
/// </summary>
public sealed class AnnexBCopyTests
{
    private static readonly string Folder = Path.Combine(Corpus.Directory, "mpegts");

    public static TheoryData<string, string> Copies => new()
    {
        { "h264-aac.ts", "MP4" },
        { "h264-aac.ts", "QuickTime" },
        { "h264-aac.ts", "Matroska" },
        { "hevc-ac3.ts", "MP4" },
        { "hevc-ac3.ts", "QuickTime" },
        { "hevc-ac3.ts", "Matroska" },
        { "h264-aac.ts", "fragmented MP4" },
        { "hevc-ac3.ts", "fragmented MP4" },
    };

    [Theory]
    [MemberData(nameof(Copies))]
    public void CopiedVideoIsLengthPrefixedWithARecord(string clip, string format)
    {
        string path = Path.Combine(Folder, clip);
        bool hevc = clip.StartsWith("hevc", StringComparison.Ordinal);
        List<(long Pts, bool Key, List<byte[]> Units)> source = ReadVideo(MediaFile.OpenDemuxer(path), annexB: true, hevc);
        MemoryStream output = new();
        MediaContext context = format == "fragmented MP4" ? MediaContext.Default.WithContainer(new Mp4Format { Fragments = new Mp4FragmentOptions() }) : MediaContext.Default;
        MediaFile.Remux(File.OpenRead(path), output, format == "fragmented MP4" ? "MP4" : format, t => t.Kind == TrackKind.Video, context, leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken);
        output.Position = 0;
        using IDemuxer copy = MediaFile.OpenDemuxer(output);
        VideoTrackInfo track = copy.Info.VideoTrack!;
        ReadOnlySpan<byte> record = track.CodecPrivate.Span;
        Assert.True(record.Length > (hevc ? 23 : 7) && record[0] == 1, $"{format}: the track has no {(hevc ? "hvcC" : "avcC")} record.");
        Assert.Equal(4, (record[hevc ? 21 : 4] & 3) + 1); // the length prefixes' size

        output.Position = 0;
        List<(long Pts, bool Key, List<byte[]> Units)> copied = ReadVideo(MediaFile.OpenDemuxer(output), annexB: false, hevc);
        Assert.Equal(source.Count, copied.Count);
        for (int i = 0; i < source.Count; i++)
        {
            Assert.Equal(source[i].Key, copied[i].Key);
            // Times as offsets from the first packet's, to a millisecond (Matroska's tick).
            Assert.InRange(copied[i].Pts - copied[0].Pts - (source[i].Pts - source[0].Pts), -90, 90);
            Assert.Equal(source[i].Units, copied[i].Units);
        }
    }

    [Theory]
    [InlineData("MP4")]
    [InlineData("Matroska")]
    public void TrimmedCopiesConvertToo(string format)
    {
        // A cut at keyframes copies packets through the same writers.
        MemoryStream output = new();
        MediaFile.Trim(File.OpenRead(Path.Combine(Folder, "long.ts")), output, format, MediaTime.FromSeconds(5), MediaTime.FromSeconds(9), TrimMode.Keyframe,
            t => t.Kind == TrackKind.Video, leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken);
        output.Position = 0;
        using (IDemuxer copy = MediaFile.OpenDemuxer(new MemoryStream(output.ToArray())))
        {
            Assert.True(copy.Info.VideoTrack!.CodecPrivate.Span is [1, ..]);
        }

        List<(long Pts, bool Key, List<byte[]> Units)> copied = ReadVideo(MediaFile.OpenDemuxer(output), annexB: false, hevc: false);
        Assert.True(copied.Count > 50);
        Assert.True(copied[0].Key);
    }

    [Fact]
    public void RepeatedParameterSetsGoAndChangedOnesStay()
    {
        // H.264: an access unit delimiter, SPS, PPS and an IDR slice; then the same SPS and PPS again; then a new PPS.
        byte[] aud = [0x09, 0xF0], sps = [0x67, 66, 0xC0, 30, 0xDA, 0x05, 0x07, 0xE8], pps = [0x68, 0xCE, 0x3C, 0x80], other = [0x68, 0xCE, 0x3D, 0x80];
        byte[] idr = [0x65, 0x88, 0x84, 0x00, 0x33], slice = [0x41, 0x9A, 0x02];
        AnnexBSamples samples = new(hevc: false);
        Assert.Equal([.. Prefixed(idr)], samples.Convert([.. Start(aud, 4), .. Start(sps, 4), .. Start(pps, 3), .. Start(idr, 3), 0, 0]).ToArray());
        Assert.True(samples.HasRecord);
        Assert.Equal([1, 66, 0xC0, 30, 0xFF, 0xE1, 0, 8, .. sps, 1, 0, 4, .. pps], samples.Record(complete: true));
        Assert.Equal([.. Prefixed(idr)], samples.Convert([.. Start(sps, 4), .. Start(pps, 4), .. Start(idr, 4)]).ToArray());
        Assert.False(samples.InBand);
        Assert.Equal([.. Prefixed(other), .. Prefixed(slice)], samples.Convert([.. Start(other, 3), .. Start(slice, 3)]).ToArray());
        Assert.True(samples.InBand);

        // From then on every parameter set stays.
        Assert.Equal([.. Prefixed(sps), .. Prefixed(slice)], samples.Convert([.. Start(sps, 3), .. Start(slice, 3)]).ToArray());

        // Data without a start code is left as it is.
        Assert.Equal([0, 0, 0, 3, 0x41, 1, 2], samples.Convert([0, 0, 0, 3, 0x41, 1, 2]).ToArray());
    }

    [Fact]
    public void OnlyTracksWithoutARecordConvert()
    {
        VideoTrackInfo track = new() { Number = 1, Kind = TrackKind.Video, CodecId = CodecIds.Avc, TimeBase = new Rational(1, 90000), Width = 64, Height = 48 };
        Assert.True(AnnexBSamples.Applies(track));
        Assert.True(AnnexBSamples.Applies(track with { CodecPrivate = new byte[] { 0, 0, 0, 1, 0x67, 66, 0, 30 } }));
        Assert.False(AnnexBSamples.Applies(track with { CodecPrivate = new byte[] { 1, 66, 0, 30, 0xFF, 0xE0, 0 } }));
        Assert.False(AnnexBSamples.Applies(track with { CodecId = CodecIds.Vp9 }));
    }

    private static byte[] Start(byte[] unit, int size) => [.. new byte[size - 1], 1, .. unit];

    private static byte[] Prefixed(byte[] unit) => [0, 0, (byte)(unit.Length >> 8), (byte)unit.Length, .. unit];

    /// <summary>
    /// Reads a file's video packets in 90 kHz ticks, each split into its NAL units without access unit delimiters, parameter
    /// sets or trailing zero bytes; a length-prefixed packet must split exactly.
    /// </summary>
    private static List<(long Pts, bool Key, List<byte[]> Units)> ReadVideo(IDemuxer demuxer, bool annexB, bool hevc)
    {
        using (demuxer)
        {
            int number = demuxer.Info.VideoTrack!.Number;
            List<(long, bool, List<byte[]>)> packets = [];
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    if (packet.TrackNumber == number)
                    {
                        List<byte[]> units = annexB ? SplitAnnexB(packet.Data.Span) : SplitLengthPrefixed(packet.Data.Span);
                        units.RemoveAll(u => Skipped(u, hevc));
                        packets.Add((packet.Timestamp.Rescale(new Rational(1, 90000)).Ticks, packet.IsKeyframe, units));
                    }
                }
            }

            return packets;
        }
    }

    // Access unit delimiters and parameter sets: H.264 9, 7 and 8; HEVC 35, 32, 33 and 34.
    private static bool Skipped(byte[] unit, bool hevc) => hevc ? ((unit[0] >> 1) & 63) is 32 or 33 or 34 or 35 : (unit[0] & 31) is 7 or 8 or 9;

    private static List<byte[]> SplitAnnexB(ReadOnlySpan<byte> data)
    {
        List<byte[]> units = [];
        int start = -1;
        for (int i = 0; i + 2 < data.Length; i++)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                if (start >= 0)
                {
                    units.Add(data[start..i].TrimEnd((byte)0).ToArray());
                }

                start = i + 3;
                i += 2;
            }
        }

        if (start >= 0)
        {
            units.Add(data[start..].TrimEnd((byte)0).ToArray());
        }

        return units;
    }

    private static List<byte[]> SplitLengthPrefixed(ReadOnlySpan<byte> data)
    {
        List<byte[]> units = [];
        int at = 0;
        while (at < data.Length)
        {
            Assert.True(at + 4 <= data.Length, "A length prefix runs past the sample.");
            int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data[at..]);
            Assert.True(length > 0 && at + 4 + length <= data.Length, $"A NAL unit length of {length} at {at} does not fit the sample of {data.Length} bytes.");
            units.Add(data.Slice(at + 4, length).ToArray());
            at += 4 + length;
        }

        return units;
    }
}
