using System.Text.Json;

using Egami.Pixels;
using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.H264.Tests;

/// <summary>
/// Raw .h264 files and transport streams copied into MP4, QuickTime and Matroska without decoding: the copies carry an avcC
/// record and length-prefixed samples, and decode to FFmpeg's frames of the source.
/// </summary>
public sealed class AnnexBCopyTests
{
    private static readonly MediaContext Context = MediaContext.Default.WithH264();

    public static TheoryData<string, string> Copies()
    {
        TheoryData<string, string> data = [];
        foreach (string clip in new[] { "cabac-p", "high10", "high422", "gray", "mbaff-p" })
        {
            foreach (string format in new[] { "MP4", "QuickTime", "Matroska" })
            {
                data.Add(clip, format);
            }
        }

        return data;
    }

    private static string PathOf(string file) => Path.Combine(AppContext.BaseDirectory, "corpus", "h264", file);

    [Theory]
    [MemberData(nameof(Copies))]
    public void RawStreamCopyDecodesAsFfmpeg(string clip, string format)
    {
        MemoryStream copy = Copy(File.ReadAllBytes(PathOf(clip + ".h264")), format);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(copy, Context);
        Assert.True(demuxer.Info.VideoTrack!.CodecPrivate.Span is [1, ..], "The copy has no avcC record.");
        Assert.Equal(Expected(clip), Decode(demuxer));
    }

    [Theory]
    [InlineData("MP4")]
    [InlineData("QuickTime")]
    [InlineData("Matroska")]
    public void ChangedParameterSetsStayInBand(string format)
    {
        // Two streams one after the other: QCIF, then CIF with its own sequence parameter set under the same id.
        byte[] joined = [.. File.ReadAllBytes(PathOf("cabac-p.h264")), .. File.ReadAllBytes(PathOf("cif-intra.h264"))];
        MemoryStream copy = Copy(joined, format);
        if (format != "Matroska")
        {
            // The sample entry for parameter sets in the samples.
            Assert.True(copy.ToArray().AsSpan().IndexOf("avc3"u8) >= 0);
            Assert.True(copy.ToArray().AsSpan().IndexOf("avc1"u8) < 0);
        }

        using IDemuxer demuxer = MediaFile.OpenDemuxer(copy, Context);
        Assert.Equal([.. Expected("cabac-p"), .. Expected("cif-intra")], Decode(demuxer));
    }

    [Fact]
    public void TransportStreamCopyDecodesAsTheMp4Copy()
    {
        // FFmpeg's own MP4 copy of the transport stream decodes to the same frames.
        string folder = Path.Combine(AppContext.BaseDirectory, "corpus", "mpegts");
        MemoryStream copy = new();
        MediaFile.Remux(File.OpenRead(Path.Combine(folder, "h264-aac.ts")), copy, "MP4", context: Context, leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken);
        copy.Position = 0;
        using IDemuxer ours = MediaFile.OpenDemuxer(copy, Context);
        using IDemuxer theirs = MediaFile.OpenDemuxer(Path.Combine(folder, "h264-aac.mp4"), Context);
        Assert.Equal(ours.Info.VideoTrack!.CodecPrivate.ToArray(), theirs.Info.VideoTrack!.CodecPrivate.ToArray());
        Assert.Equal(Decode(theirs), Decode(ours));
    }

    private static MemoryStream Copy(byte[] raw, string format)
    {
        MemoryStream output = new();
        MediaFile.Remux(new MemoryStream(raw), output, format, context: Context.WithContainer(H264Format.Instance), leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken);
        output.Position = 0;
        return output;
    }

    private static string[] Expected(string clip)
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(PathOf(clip + ".frames.json")));
        return [.. json.RootElement.GetProperty("md5").EnumerateArray().Select(e => e.GetString()!)];
    }

    private static List<string> Decode(IDemuxer demuxer)
    {
        VideoTrackInfo track = demuxer.Info.VideoTrack!;
        using IVideoDecoder decoder = H264Codec.Instance.CreateDecoder(track, null, Context);
        List<string> frames = [];
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                if (packet.TrackNumber == track.Number)
                {
                    decoder.Send(packet);
                }
            }

            Receive(decoder, frames);
        }

        decoder.Flush();
        Receive(decoder, frames);
        return frames;
    }

    private static void Receive(IVideoDecoder decoder, List<string> frames)
    {
        while (decoder.TryReceive(out YuvVideoFrame? frame))
        {
            using (frame)
            {
                frames.Add(DecodeTests.Md5(frame.Raster));
            }
        }
    }
}
