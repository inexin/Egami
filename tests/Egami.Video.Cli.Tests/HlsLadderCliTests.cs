using Egami.Video.Containers;

namespace Egami.Video.Cli.Tests;

/// <summary><c>egami-video hls</c>: a bitrate ladder encoded in one pass and written as HLS, and ffmpeg's -var_stream_map.</summary>
public sealed class HlsLadderCliTests
{
    private static readonly string Clip = Path.Combine(Tool.Corpus, "mp4", "mp4-vp9-opus.mp4");

    [Fact]
    public void ALadderWritesAFolderEachVariantThatFfprobeAndTheReaderRead()
    {
        using Tool tool = new();
        ToolRun run = tool.Run("hls", Clip, "-o", "out/", "--ladder", "120,60:100k", "--every", "0.4", "--effort", "0");
        Assert.True(run.Code == 0, run.Error);
        HlsPlaylist master = HlsPlaylist.Parse(File.ReadAllText(tool.PathOf("out/master.m3u8")));
        Assert.Equal(["120p/video1.m3u8", "60p/video1.m3u8"], master.Variants.Select(v => v.Uri.OriginalString));
        Assert.Equal([160, 80], master.Variants.Select(v => v.Width ?? 0));
        Assert.Equal("audio/audio1.m3u8", Assert.Single(master.Renditions).Uri!.OriginalString);
        Assert.All(master.Variants, v => Assert.StartsWith("vp09.", v.Codecs, StringComparison.Ordinal));
        HlsWriteCliTests.FfprobeReads(tool.PathOf("out/master.m3u8"));

        foreach (int height in new[] { 120, 60 })
        {
            MediaContext pick = MediaContext.Default.WithContainer(new HlsFormat { Variant = HlsVariantSelector.MaxHeight(height) });
            using IDemuxer demuxer = MediaFile.OpenDemuxer(tool.PathOf("out/master.m3u8"), pick);
            Assert.Equal(height, demuxer.Tracks.OfType<VideoTrackInfo>().Single().Height);
            Assert.Equal(CodecIds.Aac, demuxer.Tracks.Single(t => t.Kind == TrackKind.Audio).CodecId);
        }
    }

    [Fact]
    public void AutoNeverEnlargesTheSource()
    {
        using Tool tool = new();
        ToolRun run = tool.Run("hls", Clip, "-o", "auto/", "--every", "0.5", "--effort", "0", "--master", "index.m3u8", "--event");
        Assert.True(run.Code == 0, run.Error);
        Assert.False(File.Exists(tool.PathOf("auto/master.m3u8")));
        HlsPlaylist master = HlsPlaylist.Parse(File.ReadAllText(tool.PathOf("auto/index.m3u8")));
        Assert.Equal("120p/video1.m3u8", Assert.Single(master.Variants).Uri.OriginalString);
        Assert.Contains("#EXT-X-PLAYLIST-TYPE:EVENT", File.ReadAllText(tool.PathOf("auto/120p/video1.m3u8")), StringComparison.Ordinal);
    }

    [Fact]
    public void AKeyFileIsCopiedNextToTheMasterAndEachVariantPointsUpAtIt()
    {
        using Tool tool = new();
        File.WriteAllText(tool.PathOf("secret.key"), "000102030405060708090a0b0c0d0e0f");
        ToolRun run = tool.Run("hls", Clip, "-o", "out/", "--ladder", "120,60", "--every", "0.4", "--effort", "0", "--encrypt", "secret.key");
        Assert.True(run.Code == 0, run.Error);
        Assert.True(File.Exists(tool.PathOf("out/secret.key")));
        Assert.Contains("URI=\"../secret.key\"", File.ReadAllText(tool.PathOf("out/60p/video1.m3u8")), StringComparison.Ordinal);
        using (IDemuxer demuxer = MediaFile.OpenDemuxer(tool.PathOf("out/master.m3u8")))
        {
            Assert.Equal(25, Count(demuxer, TrackKind.Video));
        }

        HlsWriteCliTests.FfprobeReads(tool.PathOf("out/master.m3u8"));
    }

    [Fact]
    public void FfmpegVarStreamMapRunsAsALadder()
    {
        using Tool tool = new();
        ToolRun run = tool.Run("ffmpeg", "-i", Clip, "-map", "0:v", "-map", "0:a", "-map", "0:v", "-map", "0:a", "-s:v:0", "160x120", "-b:v:0", "300k", "-s:v:1", "80x60", "-b:v:1", "100k",
            "-c:v", "libvpx-vp9", "-c:a", "aac", "-f", "hls", "-hls_time", "0.4", "-hls_playlist_type", "vod", "-var_stream_map", "v:0,a:0 v:1,a:1", "-master_pl_name", "master.m3u8", "out/out_%v.m3u8");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal(2, HlsPlaylist.Parse(File.ReadAllText(tool.PathOf("out/master.m3u8"))).Variants.Count);
        HlsWriteCliTests.FfprobeReads(tool.PathOf("out/master.m3u8"));
    }

    [Theory]
    [InlineData("does not encode", "--codec", "h264")]
    [InlineData("do not play", "--codec", "vp8")]
    [InlineData("--max-height goes with --ladder auto", "--ladder", "720", "--max-height", "480")]
    [InlineData("is not a height", "--ladder", "big")]
    [InlineData("twice", "--ladder", "120,120")]
    [InlineData("--every", "--every", "0")]
    [InlineData("--format", "--format", "mp4")]
    public void UsageErrorsSayWhatToDo(string message, params string[] args)
    {
        using Tool tool = new();
        ToolRun run = tool.Run(["hls", Clip, "-o", "out/", .. args]);
        Assert.Equal(2, run.Code);
        Assert.Contains(message, run.Error, StringComparison.Ordinal);
    }

    private static int Count(IDemuxer demuxer, TrackKind kind)
    {
        HashSet<int> numbers = [.. demuxer.Tracks.Where(t => t.Kind == kind).Select(t => t.Number)];
        int count = 0;
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                count += numbers.Contains(packet.TrackNumber) ? 1 : 0;
            }
        }

        return count;
    }
}
