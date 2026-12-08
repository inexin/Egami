using Egami.Pixels;
using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.Hevc.Tests;

/// <summary>The video of an MPEG-TS clip decodes to the same frames as the MP4 copy FFmpeg made of it (tools/video/make-mpegts-fixtures.py).</summary>
public sealed class MpegTsDecodeTests
{
    [Fact]
    public void TransportStreamDecodesAsTheMp4Copy()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "corpus", "mpegts");
        List<(string Md5, MediaTime Time)> ts = Decode(Path.Combine(folder, "hevc-ac3.ts"));
        List<(string Md5, MediaTime Time)> mp4 = Decode(Path.Combine(folder, "hevc-ac3.mp4"));
        Assert.Equal(50, ts.Count);
        Assert.Equal(mp4.Select(f => f.Md5), ts.Select(f => f.Md5));

        // The MP4 copy starts its times at the first frame too, so the frames line up in time as well.
        Assert.Equal(mp4.Select(f => Math.Round(f.Time.Seconds, 1)), ts.Select(f => Math.Round(f.Time.Seconds, 1)));
    }

    private static List<(string Md5, MediaTime Time)> Decode(string path)
    {
        MediaContext context = MediaContext.Default.WithHevc();
        using IDemuxer demuxer = MediaFile.OpenDemuxer(path, context);
        VideoTrackInfo track = demuxer.Info.VideoTrack!;
        using IVideoDecoder decoder = HevcCodec.Instance.CreateDecoder(track, null, context);
        List<(string, MediaTime)> frames = [];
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

    private static void Receive(IVideoDecoder decoder, List<(string, MediaTime)> frames)
    {
        while (decoder.TryReceive(out YuvVideoFrame? frame))
        {
            using (frame)
            {
                frames.Add((DecodeTests.Md5(frame.Raster), frame.Timestamp));
            }
        }
    }
}
