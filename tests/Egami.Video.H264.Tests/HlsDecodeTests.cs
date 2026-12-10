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

    [Fact]
    public async Task UriOverloadsOpenFilesAndHttp()
    {
        MediaContext context = MediaContext.Default.WithH264();
        string folder = Path.Combine(AppContext.BaseDirectory, "corpus", "hls");
        using (VideoReader local = VideoReader.Open(new Uri(Path.Combine(folder, "ts", "index.m3u8")), null, context))
        {
            Assert.Equal(75, Count(local));
        }

        // Over HTTP from an in-process handler that serves the fixture folder.
        HttpClient client = new(new Files(folder));
        MediaContext http = context.WithContainer(new HlsFormat { HttpClient = client });
        using VideoReader remote = await VideoReader.OpenAsync(new Uri("https://media.test/fmp4/index.m3u8"), null, http, TestContext.Current.CancellationToken);
        Assert.Equal(75, Count(remote));
    }

    private static int Count(VideoReader reader)
    {
        int frames = 0;
        while (reader.ReadFrame() is { } frame)
        {
            frame.Dispose();
            frames++;
        }

        return frames;
    }

    private sealed class Files(string folder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = Path.Combine(folder, request.RequestUri!.AbsolutePath.TrimStart('/'));
            return Task.FromResult(File.Exists(path)
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(path)), RequestMessage = request }
                : new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) { RequestMessage = request });
        }
    }
}
