using System.Net;

namespace Egami.Video.Cli.Tests;

/// <summary>HLS playlists and other media at http and https URLs, served by an in-process handler from the corpus's HLS fixtures.</summary>
public sealed class HlsCliTests
{
    private static readonly string Hls = Path.Combine(Tool.Corpus, "hls");

    [Fact]
    public void InfoListsTheVariantsOfAUrl()
    {
        using Tool tool = new() { Http = Client() };
        ToolRun run = tool.Run("info", "https://media.test/master/master.m3u8");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("https://media.test/master/master.m3u8: HLS, ", run.Text, StringComparison.Ordinal);
        Assert.Contains("hls_variant_1: bandwidth=135359 resolution=160x120", run.Text, StringComparison.Ordinal);

        // The bit rate is the variant's BANDWIDTH, not the playlist's size over the duration; the size is not shown.
        Assert.Contains(", 356 kb/s", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(" bytes", run.Text.Split('\n')[0], StringComparison.Ordinal);
    }

    [Fact]
    public void LocalPlaylistShowsTheVariantBandwidth()
    {
        using Tool tool = new();
        ToolRun run = tool.Run("info", Path.Combine(Hls, "master", "master.m3u8"), "--variant", "1");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains(", 135 kb/s", run.Text, StringComparison.Ordinal);
        Assert.Contains("hls_variant: 1", run.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1", 160)]
    [InlineData("120p", 160)]
    [InlineData("max-bandwidth", 320)]
    public void RemuxPicksTheVariant(string variant, int width)
    {
        using Tool tool = new() { Http = Client() };
        ToolRun run = tool.Run("remux", "https://media.test/master/master.m3u8", "-o", "out.mkv", "--variant", variant);
        Assert.True(run.Code == 0, run.Error);
        MediaInfo info = MediaFile.Probe(tool.PathOf("out.mkv"));
        Assert.Equal(width, info.Tracks.OfType<VideoTrackInfo>().Single().Width);

        // The output is named after the URL's file.
        Assert.Equal(3, info.Tracks.Count);
    }

    [Fact]
    public void RemuxToAFolderNamesTheOutputAfterTheUrl()
    {
        using Tool tool = new() { Http = Client() };
        Directory.CreateDirectory(tool.PathOf("out"));
        ToolRun run = tool.Run("remux", "https://media.test/ts/index.m3u8?token=abc", "-o", "out/", "--format", "mkv");
        Assert.True(run.Code == 0, run.Error);
        Assert.True(File.Exists(tool.PathOf("out/index.mkv")));
    }

    [Fact]
    public void BadVariantIsAUsageError()
    {
        using Tool tool = new();
        ToolRun run = tool.Run("info", Path.Combine(Hls, "master", "master.m3u8"), "--variant", "tallest");
        Assert.Equal(2, run.Code);
        Assert.Contains("--variant takes", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void FfmpegModeReadsAUrl()
    {
        using Tool tool = new() { Http = Client() };
        ToolRun run = tool.Run("ffmpeg", "-i", "https://media.test/fmp4/index.m3u8", "-c", "copy", "out.mp4");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal(2, MediaFile.Probe(tool.PathOf("out.mp4")).Tracks.Count);
    }

    [Fact]
    public void FfprobeModeReadsAUrl()
    {
        using Tool tool = new() { Http = Client() };
        ToolRun run = tool.Run("ffprobe", "-show_format", "https://media.test/ts/index.m3u8");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("format_name=hls", run.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CommandsThatReadTwiceRefuseUrls()
    {
        using Tool tool = new() { Http = Client() };
        ToolRun run = tool.Run("analyze", "https://media.test/ts/index.m3u8", "-d", "black");
        Assert.Equal(2, run.Code);
        Assert.Contains("not a URL", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingUrlFails()
    {
        using Tool tool = new() { Http = Client() };
        ToolRun run = tool.Run("info", "https://media.test/nothing/here.m3u8");
        Assert.Equal(1, run.Code);
        Assert.Contains("404", run.Error, StringComparison.Ordinal);
    }

    private static HttpClient Client() => new(new Files(Hls));

    /// <summary>Serves a folder at https://media.test/.</summary>
    private sealed class Files(string folder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = Path.Combine(folder, Uri.UnescapeDataString(request.RequestUri!.AbsolutePath.TrimStart('/')));
            return Task.FromResult(File.Exists(path)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File.ReadAllBytes(path)), RequestMessage = request }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
        }
    }
}
