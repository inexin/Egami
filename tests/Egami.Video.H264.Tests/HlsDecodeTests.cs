using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.H264.Tests;

/// <summary>The video of HLS playlists from tools/video/make-hls-fixtures.py decodes frame by frame across segment boundaries.</summary>
public sealed class HlsDecodeTests
{
    [Theory]
    [InlineData("ts")]
    [InlineData("fmp4")]
    public void PlaylistDecodesEveryFrame(string fixture)
    {
        MediaContext context = MediaContext.Default.WithH264();
        using VideoReader reader = VideoReader.Open(Path.Combine(AppContext.BaseDirectory, "corpus", "hls", fixture, "index.m3u8"), null, context);
        int frames = 0;
        MediaTime last = MediaTime.FromSeconds(-1);
        while (reader.ReadFrame() is { } frame)
        {
            using (frame)
            {
                Assert.Equal(160, frame.Width);
                Assert.True(frame.Timestamp > last);
                last = frame.Timestamp;
                frames++;
            }
        }

        Assert.Equal(75, frames);
    }
}
