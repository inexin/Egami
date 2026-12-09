using System.Diagnostics;

using Egami.Video.Containers;

namespace Egami.Video.Cli.Tests;

/// <summary><c>segment --hls</c> with live, event, encrypted, byte-range, I-frame and subtitle output, and ffmpeg's -f hls.</summary>
public sealed class HlsWriteCliTests
{
    private static readonly string TenSeconds = Path.Combine(Tool.Corpus, "hls", "live", "index.m3u8");

    [Fact]
    public void LiveWindowDeletesOldSegments()
    {
        using Tool tool = new();
        ToolRun run = tool.Run("segment", TenSeconds, "--hls", "-o", "out/", "--every", "1", "--live", "3", "--delete-old");
        Assert.True(run.Code == 0, run.Error);
        HlsPlaylist playlist = HlsPlaylist.Parse(File.ReadAllText(tool.PathOf("out/video1.m3u8")));
        Assert.Equal(3, playlist.Segments.Count);
        Assert.Equal(7, playlist.MediaSequence);
        Assert.True(playlist.HasEndList);
        Assert.False(File.Exists(tool.PathOf("out/video1-00001.m4s")));
        Assert.True(File.Exists(tool.PathOf("out/video1-00008.m4s")));
        Assert.Empty(Directory.GetFiles(tool.PathOf("out"), "*.tmp"));
        FfprobeReads(tool.PathOf("out/master.m3u8"));
    }

    [Fact]
    public void EncryptAutoWritesKeysAndReadsBack()
    {
        using Tool tool = new();
        ToolRun run = tool.Run("segment", TenSeconds, "--hls", "-o", "out/", "--every", "1", "--encrypt", "auto", "--key-rotation", "4");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal(16, new FileInfo(tool.PathOf("out/key1.key")).Length);
        Assert.True(File.Exists(tool.PathOf("out/key3.key")));
        string media = File.ReadAllText(tool.PathOf("out/video1.m3u8"));
        Assert.Contains("#EXT-X-KEY:METHOD=AES-128,URI=\"key3.key\",IV=0x", media, StringComparison.Ordinal);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(tool.PathOf("out/master.m3u8"));
        Assert.Equal(250, Count(demuxer, TrackKind.Video));
        FfprobeReads(tool.PathOf("out/master.m3u8"));
    }

    [Fact]
    public void EncryptWithAKeyFileCopiesItOrPointsAtTheUri()
    {
        using Tool tool = new();
        File.WriteAllText(tool.PathOf("secret.key"), "000102030405060708090a0b0c0d0e0f");
        ToolRun run = tool.Run("segment", TenSeconds, "--hls", "-o", "out/", "--every", "1", "--encrypt", "secret.key");
        Assert.True(run.Code == 0, run.Error);
        Assert.Equal(Convert.FromHexString("000102030405060708090a0b0c0d0e0f"), File.ReadAllBytes(tool.PathOf("out/secret.key")));
        using (IDemuxer demuxer = MediaFile.OpenDemuxer(tool.PathOf("out/master.m3u8")))
        {
            Assert.Equal(250, Count(demuxer, TrackKind.Video));
        }

        run = tool.Run("segment", TenSeconds, "--hls", "-o", "served/", "--every", "1", "--encrypt", "secret.key", "--key-uri", "https://keys.test/k1");
        Assert.True(run.Code == 0, run.Error);
        Assert.False(File.Exists(tool.PathOf("served/secret.key")));
        Assert.Contains("URI=\"https://keys.test/k1\"", File.ReadAllText(tool.PathOf("served/video1.m3u8")), StringComparison.Ordinal);
    }

    [Fact]
    public void ByteRangeIFramesSubtitlesAndMasterName()
    {
        using Tool tool = new();
        string subtitles = Path.Combine(Tool.Corpus, "subtitles", "clean.srt");
        ToolRun run = tool.Run("segment", TenSeconds, "--hls", "-o", "out/", "--every", "1", "--byte-range", "--iframes", "--subs", subtitles, "--master", "index.m3u8", "--program-date-time", "2026-12-08T12:00:00Z", "--event");
        Assert.True(run.Code == 0, run.Error);
        Assert.False(File.Exists(tool.PathOf("out/master.m3u8")));
        string master = File.ReadAllText(tool.PathOf("out/index.m3u8"));
        Assert.Contains("#EXT-X-I-FRAME-STREAM-INF:", master, StringComparison.Ordinal);
        Assert.Contains("TYPE=SUBTITLES", master, StringComparison.Ordinal);
        Assert.True(File.Exists(tool.PathOf("out/video1.mp4")));
        Assert.Empty(Directory.GetFiles(tool.PathOf("out"), "*.m4s"));
        string media = File.ReadAllText(tool.PathOf("out/video1.m3u8"));
        Assert.Contains("#EXT-X-PLAYLIST-TYPE:EVENT\n", media, StringComparison.Ordinal);
        Assert.Contains("#EXT-X-PROGRAM-DATE-TIME:2026-12-08T12:00:00.000Z\n", media, StringComparison.Ordinal);
        Assert.Contains("#EXT-X-BYTERANGE:", media, StringComparison.Ordinal);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(tool.PathOf("out/index.m3u8"));
        Assert.Contains(demuxer.Tracks, t => t.Kind == TrackKind.Subtitle);
        Assert.Equal(250, Count(demuxer, TrackKind.Video));
        FfprobeReads(tool.PathOf("out/index.m3u8"), tool.PathOf("out/subtitles3.m3u8"));
    }

    [Fact]
    public void TextSubtitleTracksOfTheInputComeAlong()
    {
        using Tool tool = new();
        ToolRun run = tool.Run("segment", Path.Combine(Tool.Corpus, "mp4", "mp4-movtext.mp4"), "--hls", "-o", "out/", "--every", "0.2");
        Assert.True(run.Code == 0, run.Error);
        Assert.True(File.Exists(tool.PathOf("out/subtitles2.m3u8")));
        Assert.Contains("SUBTITLES=\"subtitles\"", File.ReadAllText(tool.PathOf("out/master.m3u8")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--live", "3")]
    [InlineData("--encrypt", "auto")]
    [InlineData("--iframes")]
    public void HlsOptionsNeedHls(params string[] option)
    {
        using Tool tool = new();
        ToolRun run = tool.Run(["segment", TenSeconds, "-o", "out/", "--every", "1", .. option]);
        Assert.Equal(2, run.Code);
    }

    [Theory]
    [InlineData("--dash", "--byte-range")]
    [InlineData("--dash", "--encrypt", "auto")]
    [InlineData("--live", "3", "--event")]
    [InlineData("--delete-old")]
    [InlineData("--iframes", "--encrypt", "auto")]
    [InlineData("--encrypt", "auto", "--key-rotation", "0")]
    [InlineData("--key-uri", "https://k")]
    [InlineData("--program-date-time", "yesterday")]
    public void ConflictingHlsOptionsAreUsageErrors(params string[] option)
    {
        using Tool tool = new();
        ToolRun run = tool.Run(["segment", TenSeconds, "--hls", "-o", "out/", "--every", "1", .. option]);
        Assert.True(run.Code == 2, run.Error);
    }

    [Fact]
    public void FfmpegHlsMapsToSegment()
    {
        using Tool tool = new();
        ToolRun run = tool.Run("ffmpeg", "-i", TenSeconds, "-c", "copy", "-f", "hls", "-hls_time", "1", "-hls_list_size", "4", "-hls_flags", "delete_segments+program_date_time+independent_segments", "-hls_segment_type", "fmp4", "out/live.m3u8", "--explain");
        Assert.True(run.Code == 0, run.Error);
        Assert.Contains("segment", run.Text, StringComparison.Ordinal);
        Assert.Contains("--hls -o out/ --master live.m3u8", run.Text, StringComparison.Ordinal);
        Assert.Contains("--every 1 --live 4 --delete-old --program-date-time", run.Text, StringComparison.Ordinal);

        run = tool.Run("ffmpeg", "-i", TenSeconds, "-c", "copy", "-hls_time", "1", "-hls_playlist_type", "vod", "-hls_flags", "single_file", "out/index.m3u8");
        Assert.True(run.Code == 0, run.Error);
        Assert.True(File.Exists(tool.PathOf("out/index.m3u8")));
        Assert.True(File.Exists(tool.PathOf("out/video1.mp4")));
        FfprobeReads(tool.PathOf("out/index.m3u8"));
    }

    [Theory]
    [InlineData("-hls_segment_type", "mpegts")]
    [InlineData("-hls_flags", "append_list")]
    [InlineData("-hls_playlist_type", "live")]
    public void FfmpegHlsOptionsOutsideTheSubsetAreRefused(string option, string value)
    {
        using Tool tool = new();
        ToolRun run = tool.Run("ffmpeg", "-i", TenSeconds, "-c", "copy", "-f", "hls", option, value, "out/index.m3u8");
        Assert.Equal(2, run.Code);
        Assert.Contains(option == "-hls_segment_type" ? "fmp4" : value, run.Error, StringComparison.Ordinal);
    }

    /// <summary>
    /// Checks that ffprobe, when it is on the PATH, reads every packet of the playlists without an error. Local key files need
    /// -allowed_extensions ALL: ffmpeg opens only media extensions by default.
    /// </summary>
    internal static void FfprobeReads(params string[] files)
    {
        foreach (string file in files)
        {
            ProcessStartInfo start = new("ffprobe", ["-v", "error", "-allowed_extensions", "ALL", "-count_packets", "-show_entries", "stream=nb_read_packets", "-of", "csv", file])
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            Process process;
            try
            {
                process = Process.Start(start)!;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return;
            }

            using (process)
            {
                Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
                _ = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                Assert.True(process.ExitCode == 0 && error.Result.Length == 0, $"ffprobe {file}: {error.Result}");
            }
        }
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
