using System.Text.Json;

using Egami.Pixels;
using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.Hevc.Tests;

/// <summary>
/// Raw .h265 files and transport streams copied into MP4, QuickTime and Matroska without decoding: the copies carry an hvcC
/// record and length-prefixed samples, and decode to FFmpeg's frames of the source.
/// </summary>
public sealed class AnnexBCopyTests
{
    private static readonly MediaContext Context = MediaContext.Default.WithHevc();

    public static TheoryData<string, string> Copies()
    {
        TheoryData<string, string> data = [];
        foreach (string clip in new[] { "b", "main10", "444", "422-10" })
        {
            foreach (string format in new[] { "MP4", "QuickTime", "Matroska" })
            {
                data.Add(clip, format);
            }
        }

        return data;
    }

    private static string PathOf(string file) => Path.Combine(AppContext.BaseDirectory, "corpus", "hevc", file);

    [Theory]
    [MemberData(nameof(Copies))]
    public void RawStreamCopyDecodesAsFfmpeg(string clip, string format)
    {
        MemoryStream copy = Copy(File.ReadAllBytes(PathOf(clip + ".h265")), format);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(copy, Context);
        Assert.True(demuxer.Info.VideoTrack!.CodecPrivate.Span is [1, ..], "The copy has no hvcC record.");
        Assert.Equal(Expected(clip), Decode(demuxer));
    }

    [Theory]
    [InlineData("MP4")]
    [InlineData("QuickTime")]
    [InlineData("Matroska")]
    public void ChangedParameterSetsStayInBand(string format)
    {
        // Two streams one after the other, the second cropped, with its own sequence parameter set under the same id.
        byte[] joined = [.. File.ReadAllBytes(PathOf("b.h265")), .. File.ReadAllBytes(PathOf("crop.h265"))];
        MemoryStream copy = Copy(joined, format);
        if (format != "Matroska")
        {
            // The sample entry for parameter sets in the samples.
            Assert.True(copy.ToArray().AsSpan().IndexOf("hev1"u8) >= 0);
            Assert.True(copy.ToArray().AsSpan().IndexOf("hvc1"u8) < 0);
        }

        using IDemuxer demuxer = MediaFile.OpenDemuxer(copy, Context);
        Assert.Equal([.. Expected("b"), .. Expected("crop")], Decode(demuxer));
    }

    [Fact]
    public void TransportStreamCopyDecodesAsTheMp4Copy()
    {
        // FFmpeg's own MP4 copy of the transport stream decodes to the same frames.
        string folder = Path.Combine(AppContext.BaseDirectory, "corpus", "mpegts");
        MemoryStream copy = new();
        MediaFile.Remux(File.OpenRead(Path.Combine(folder, "hevc-ac3.ts")), copy, "MP4", context: Context, leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken);
        copy.Position = 0;
        using IDemuxer ours = MediaFile.OpenDemuxer(copy, Context);
        using IDemuxer theirs = MediaFile.OpenDemuxer(Path.Combine(folder, "hevc-ac3.mp4"), Context);
        Assert.True(ours.Info.VideoTrack!.CodecPrivate.Span is [1, ..]);
        Assert.Equal(Decode(theirs), Decode(ours));
    }

    private static MemoryStream Copy(byte[] raw, string format)
    {
        MemoryStream output = new();
        MediaFile.Remux(new MemoryStream(raw), output, format, context: Context.WithContainer(HevcFormat.Instance), leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken);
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
        using IVideoDecoder decoder = HevcCodec.Instance.CreateDecoder(track, null, Context);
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
