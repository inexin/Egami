using Egami.Pixels;
using Egami.Video.Codecs;

namespace Egami.Video.Tests.Codecs;

/// <summary>
/// <see cref="VideoEncoderOptions.Lookahead"/>: the VP8, VP9 and AV1 encoders each holds that many frames before its first packet, the stream decodes
/// to every frame sent, and the count is checked.
/// </summary>
public sealed class EncoderLookaheadTests
{
    public static TheoryData<string, int> Cases => new() { { "vp8", 0 }, { "vp8", 1 }, { "vp8", 5 }, { "vp9", 0 }, { "vp9", 1 }, { "vp9", 5 }, { "vp9", 25 }, { "av1", 1 }, { "av1", 5 } };

    [Theory]
    [MemberData(nameof(Cases))]
    public void HoldsThatManyFramesAndDecodes(string name, int lookahead)
    {
        const int Frames = 24;
        MediaContext context = MediaContext.Default;
        VideoEncoderOptions options = new() { Width = 64, Height = 48, Lookahead = lookahead };
        using IVideoEncoder encoder = Codec(name).CreateEncoder(options, context);
        List<EncodedPacket> packets = [];
        try
        {
            for (int i = 0; i < Frames; i++)
            {
                using YuvRaster<byte> picture = Moving(64, 48, i);
                encoder.Send(new YuvVideoFrame(picture, new MediaTime(i, new Rational(1, 30))));
                while (encoder.TryReceive(out EncodedPacket? packet))
                {
                    packets.Add(packet);
                }

                // No packet until the frames held are full: with 0, the first frame's comes out at once.
                if (i < lookahead)
                {
                    Assert.Empty(packets);
                }
                else if (i == lookahead)
                {
                    Assert.NotEmpty(packets);
                }
            }

            encoder.Flush();
            while (encoder.TryReceive(out EncodedPacket? packet))
            {
                packets.Add(packet);
            }

            using IVideoDecoder decoder = VideoCodecs.CreateDecoder(encoder.Track, new VideoDecoderOptions { Errors = DecodeErrorMode.Throw }, context);
            int decoded = 0;
            foreach (EncodedPacket packet in packets)
            {
                decoder.Send(packet);
                decoded += Drain(decoder);
            }

            decoder.Flush();
            decoded += Drain(decoder);
            Assert.Equal(Frames, decoded);
        }
        finally
        {
            foreach (EncodedPacket packet in packets)
            {
                packet.Dispose();
            }
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(26)]
    public void RefusesALookaheadOutOfRange(int lookahead)
    {
        VideoEncoderOptions options = new() { Width = 64, Height = 48, Lookahead = lookahead };
        Assert.Throws<ArgumentOutOfRangeException>(() => Codec("vp9").CreateEncoder(options, MediaContext.Default));
    }

    private static int Drain(IVideoDecoder decoder)
    {
        int count = 0;
        while (decoder.TryReceive(out YuvVideoFrame? frame))
        {
            frame.Dispose();
            count++;
        }

        return count;
    }

    private static VideoCodec Codec(string name) => name switch
    {
        "vp8" => VideoCodecs.Vp8,
        "vp9" => VideoCodecs.Vp9,
        _ => VideoCodecs.Av1,
    };

    /// <summary>A diagonal ramp that moves three samples a frame, so frames predict from each other.</summary>
    private static YuvRaster<byte> Moving(int width, int height, int frame)
    {
        YuvRaster<byte> raster = YuvRaster.Create(width, height, ChromaFormat.Yuv420, YuvColor.Bt601Limited);
        for (int y = 0; y < height; y++)
        {
            Span<byte> row = raster.Y.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = (byte)(16 + ((x + y + (3 * frame)) % 200));
            }
        }

        for (int y = 0; y < raster.U!.Height; y++)
        {
            raster.U.Row(y).Fill(120);
            raster.V!.Row(y).Fill(136);
        }

        return raster;
    }
}
