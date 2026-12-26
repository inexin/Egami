extern alias heic;

using System.Text.Json;

using Egami.Nal;

using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.Hevc.Tests;

/// <summary>Damaged streams and a start away from the first IRAP picture, in each <see cref="DecodeErrorMode"/>.</summary>
public sealed class ErrorTests
{
    private static string[] Expected(string clip)
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(DecodeTests.PathOf(clip + ".frames.json")));
        return [.. json.RootElement.GetProperty("md5").EnumerateArray().Select(e => e.GetString()!)];
    }

    private static List<EncodedPacket> Packets(string clip, out VideoTrackInfo track)
    {
        using FileStream stream = File.OpenRead(DecodeTests.PathOf(clip + ".h265"));
        using IDemuxer demuxer = HevcFormat.Instance.OpenDemuxer(stream, MediaContext.Default, leaveOpen: true);
        track = demuxer.Info.VideoTrack!;
        List<EncodedPacket> packets = [];
        while (demuxer.ReadPacket() is { } packet)
        {
            packets.Add(packet);
        }

        return packets;
    }

    private static List<string> Decode(VideoTrackInfo track, IEnumerable<EncodedPacket> packets, DecodeErrorMode errors, List<string>? diagnostics = null)
    {
        MediaContext context = MediaContext.Default.WithHevc() with
        {
            Egami = EgamiContext.Default with { MaxParallelism = 1, Diagnostics = d => diagnostics?.Add(d.Id) },
        };
        using IVideoDecoder decoder = HevcCodec.Instance.CreateDecoder(track, new VideoDecoderOptions { Errors = errors }, context);
        List<string> hashes = [];
        foreach (EncodedPacket packet in packets)
        {
            decoder.Send(packet);
            Receive();
        }

        decoder.Flush();
        Receive();
        return hashes;

        void Receive()
        {
            while (decoder.TryReceive(out YuvVideoFrame? frame))
            {
                using (frame)
                {
                    hashes.Add(DecodeTests.Md5(frame.Raster));
                }
            }
        }
    }

    /// <summary>The packet with its slice segment NAL units cut after their headers' first bytes, or after half their data.</summary>
    private static EncodedPacket CutSlices(EncodedPacket packet, bool half = false)
    {
        byte[] data = packet.Data.ToArray();
        List<byte> cut = [];
        for (int at = 0; at + 4 < data.Length;)
        {
            int next = data.AsSpan(at + 4).IndexOf((ReadOnlySpan<byte>)[0, 0, 0, 1]);
            int end = next < 0 ? data.Length : at + 4 + next;
            bool slice = ((data[at + 4] >> 1) & 63) < 32;
            cut.AddRange(data.AsSpan(at, !slice ? end - at : half ? (end - at) / 2 : Math.Min(8, end - at)).ToArray());
            at = end;
        }

        return new EncodedPacket(packet.TrackNumber, cut.ToArray(), packet.Timestamp) { IsKeyframe = packet.IsKeyframe };
    }

    [Fact]
    public void BrokenPictureThrowsInThrowMode()
    {
        List<EncodedPacket> packets = Packets("open-gop", out VideoTrackInfo track);
        packets[3] = CutSlices(packets[3]);
        Assert.ThrowsAny<CorruptDataException>(() => Decode(track, packets, DecodeErrorMode.Throw));
    }

    [Fact]
    public void SkipModeStartsAgainAtTheNextIrapPicture()
    {
        // open-gop has an IRAP picture every 8 frames; a broken picture in the first GOP drops frames up to the next one, whose
        // own frames and all after are FFmpeg's.
        string[] expected = Expected("open-gop");
        List<EncodedPacket> packets = Packets("open-gop", out VideoTrackInfo track);
        int next = packets.FindIndex(4, p => p.IsKeyframe);
        Assert.True(next > 4);
        packets[3] = CutSlices(packets[3]);
        List<string> diagnostics = [];
        List<string> frames = Decode(track, packets, DecodeErrorMode.Skip, diagnostics);
        Assert.Contains("Hevc.CorruptFrame", diagnostics);
        Assert.True(frames.Count < expected.Length);
        Assert.Equal(expected[^8..], frames[^8..]);
    }

    [Fact]
    public void ConcealModeKeepsEveryFrame()
    {
        // Slice data cut in half: the picture keeps what decoded and comes out. A broken slice header cannot be concealed.
        string[] expected = Expected("open-gop");
        List<EncodedPacket> packets = Packets("open-gop", out VideoTrackInfo track);
        packets[3] = CutSlices(packets[3], half: true);
        List<string> diagnostics = [];
        List<string> frames = Decode(track, packets, DecodeErrorMode.Conceal, diagnostics);
        Assert.Equal(expected.Length, frames.Count);
        Assert.NotEqual(expected, frames);
        Assert.Equal(expected[^8..], frames[^8..]);
    }

    [Fact]
    public void DecodingStartsAtTheFirstIrapPicture()
    {
        // Without the first IRAP picture (and so without the parameter sets x265 sends with each IRAP picture before it), the
        // pictures before the next IRAP picture give no frames.
        string[] expected = Expected("open-gop");
        List<EncodedPacket> packets = Packets("open-gop", out VideoTrackInfo track);
        int next = packets.FindIndex(1, p => p.IsKeyframe);
        List<string> frames = Decode(track, packets.Skip(1), DecodeErrorMode.Skip);
        int at = Array.IndexOf(expected, frames[0]);
        Assert.True(at >= next);
        Assert.Equal(expected[at..], frames);
    }

    [Fact]
    public void PicturesLeftOutBeforeTheFirstIrapPictureTakeNoTimestamp()
    {
        // With the parameter sets ahead of them, as an hvcC record gives them, the pictures before the next IRAP picture have
        // all they need but the pictures they refer to.
        List<EncodedPacket> packets = Packets("open-gop", out VideoTrackInfo track);
        int next = packets.FindIndex(1, p => p.IsKeyframe);
        byte[] sets = [.. Units(packets[0]).Where(u => Type(u) is >= 32 and <= 34).SelectMany(u => (byte[])[0, 0, 0, 1, .. u.Span])];
        EncodedPacket WithSets(EncodedPacket p) => new(p.TrackNumber, (byte[])[.. sets, .. p.Data.Span], p.Timestamp) { IsKeyframe = p.IsKeyframe };

        List<MediaTime> from1 = Times(track, [WithSets(packets[1]), .. packets.Skip(2)]);
        List<MediaTime> fromNext = Times(track, [WithSets(packets[next]), .. packets.Skip(next + 1)]);

        Assert.Equal(fromNext, from1);
    }

    [Fact]
    public void APictureThatIsNotOutputTakesNoTimestamp()
    {
        List<EncodedPacket> packets = Packets("b", out VideoTrackInfo track);
        const int Hidden = 2;
        List<EncodedPacket> rewritten = WithOutputFlags(packets, i => i != Hidden);

        List<MediaTime> times = Times(track, rewritten);

        Assert.Equal(packets.Where((_, i) => i != Hidden).Select(p => p.Timestamp).Order(), times);
    }

    // open-gop's later IRAP pictures are CRA pictures, which after an end of sequence NAL unit drop what waits for output; b's
    // IDR picture does with no_output_of_prior_pics_flag.
    [Theory]
    [InlineData("open-gop", false)]
    [InlineData("b", true)]
    public void PicturesDroppedAtAnIrapPictureTakeNoTimestamp(string clip, bool noOutputOfPriorPics)
    {
        List<EncodedPacket> packets = Packets(clip, out VideoTrackInfo track);
        int restart = noOutputOfPriorPics ? 0 : packets.FindIndex(1, p => p.IsKeyframe);
        byte[] sets = [.. Units(packets[0]).Where(u => Type(u) is >= 32 and <= 34).SelectMany(u => (byte[])[0, 0, 0, 1, .. u.Span])];
        static MediaTime After(MediaTime time) => new(time.Ticks + 1000, time.TimeBase);

        // The first packets, then a new coded video sequence from the IRAP picture, later in time.
        List<EncodedPacket> first = packets[..6];
        List<EncodedPacket> second = [.. packets.Skip(restart).Select(p => new EncodedPacket(p.TrackNumber, p.Data.ToArray(), After(p.Timestamp)) { IsKeyframe = p.IsKeyframe })];
        byte[] data = [.. sets, .. second[0].Data.Span];
        if (noOutputOfPriorPics)
        {
            foreach (ReadOnlyMemory<byte> unit in NalFraming.SplitAnnexB(data).Where(u => Type(u) is 19 or 20))
            {
                // The slice header's second bit, after first_slice_segment_in_pic_flag.
                System.Runtime.InteropServices.MemoryMarshal.AsMemory(unit).Span[2] |= 0x40;
            }
        }
        else
        {
            data = [0, 0, 0, 1, 36 << 1, 1, .. data];
        }

        second[0] = new EncodedPacket(second[0].TrackNumber, data, second[0].Timestamp) { IsKeyframe = true };

        List<MediaTime> times = Times(track, [.. first, .. second]);
        List<MediaTime> alone = Times(track, second);

        int before = times.Count - alone.Count;
        Assert.InRange(before, 1, first.Count - 1); // Some of the first packets' pictures were dropped.
        Assert.Equal(first.Select(p => p.Timestamp).Order().Take(before).Concat(alone), times);
    }

    private static List<ReadOnlyMemory<byte>> Units(EncodedPacket packet) => NalFraming.SplitAnnexB(packet.Data);

    private static int Type(ReadOnlyMemory<byte> unit) => (unit.Span[0] >> 1) & 63;

    private static List<MediaTime> Times(VideoTrackInfo track, IEnumerable<EncodedPacket> packets)
    {
        using IVideoDecoder decoder = HevcCodec.Instance.CreateDecoder(track, new VideoDecoderOptions(), MediaContext.Default.WithHevc());
        List<MediaTime> times = [];
        foreach (EncodedPacket packet in packets)
        {
            decoder.Send(packet);
            Receive();
        }

        decoder.Flush();
        Receive();
        return times;

        void Receive()
        {
            while (decoder.TryReceive(out YuvVideoFrame? frame))
            {
                using (frame)
                {
                    times.Add(frame.Timestamp);
                }
            }
        }
    }

    /// <summary>The packets with output_flag_present_flag set in their PPSs and a pic_output_flag in every slice header.</summary>
    private static List<EncodedPacket> WithOutputFlags(List<EncodedPacket> packets, Func<int, bool> output)
    {
        heic::Egami.Heic.Hevc.HevcParameterSetStore store = new();
        List<EncodedPacket> rewritten = [];
        for (int i = 0; i < packets.Count; i++)
        {
            List<byte> data = [];
            foreach (ReadOnlyMemory<byte> unit in Units(packets[i]))
            {
                heic::Egami.Heic.Hevc.HevcNal nal = heic::Egami.Heic.Hevc.HevcNal.Parse(unit.Span);
                heic::Egami.Heic.Hevc.HevcSliceHeader? header = store.Parse(nal, out _);
                byte[] bytes = unit.ToArray();
                if (Type(unit) == 34)
                {
                    // pps_pic_parameter_set_id, pps_seq_parameter_set_id, dependent_slice_segments_enabled_flag, then the flag.
                    List<bool> bits = Bits(nal.Rbsp);
                    int at = SkipExpGolomb(bits, SkipExpGolomb(bits, 16)) + 1;
                    bits[at] = true;
                    bytes = NalFraming.Escape(Bytes(bits));
                }
                else if (header is not null)
                {
                    List<bool> bits = Bits(nal.Rbsp);
                    int type = Type(unit);
                    // first_slice_segment_in_pic_flag, no_output_of_prior_pics_flag of IRAP pictures, the PPS id and slice_type.
                    int at = SkipExpGolomb(bits, SkipExpGolomb(bits, type is >= 16 and <= 23 ? 18 : 17));
                    int end = bits.LastIndexOf(true, (header.DataStart * 8) - 1);
                    List<bool> head = [.. bits[..at], output(i), .. bits[at..end], true];
                    while (head.Count % 8 != 0)
                    {
                        head.Add(false);
                    }

                    bytes = NalFraming.Escape([.. Bytes(head), .. nal.Rbsp[header.DataStart..]]);
                }

                data.AddRange([0, 0, 0, 1, .. bytes]);
            }

            rewritten.Add(new EncodedPacket(packets[i].TrackNumber, data.ToArray(), packets[i].Timestamp) { IsKeyframe = packets[i].IsKeyframe });
        }

        return rewritten;

        static List<bool> Bits(byte[] bytes) => [.. bytes.SelectMany(b => Enumerable.Range(0, 8).Select(i => (b & (0x80 >> i)) != 0))];

        static byte[] Bytes(List<bool> bits) => [.. bits.Chunk(8).Select(c => (byte)c.Select((bit, i) => bit ? 0x80 >> i : 0).Sum())];

        static int SkipExpGolomb(List<bool> bits, int at)
        {
            int zeros = 0;
            while (!bits[at + zeros])
            {
                zeros++;
            }

            return at + (2 * zeros) + 1;
        }
    }
}
