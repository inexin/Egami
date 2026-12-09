using System.Diagnostics;

using Egami.Video.Containers;

namespace Egami.Video.H264.Tests;

/// <summary>An <see cref="HlsLadder"/> in H.264, the codec it picks when the context has the encoder, read back and by ffprobe.</summary>
public sealed class HlsLadderTests
{
    [Fact]
    public void AnH264LadderHasAlignedKeyframesAndFfprobeReadsIt()
    {
        string input = Path.Combine(AppContext.BaseDirectory, "corpus", "hls", "fmp4", "index.m3u8");
        string folder = Path.Combine(Path.GetTempPath(), "egami-h264-ladder-" + Guid.NewGuid().ToString("N"));
        List<MediaWarning> warnings = [];
        MediaContext context = MediaContext.Default.WithH264() with { Warnings = warnings.Add };
        try
        {
            HlsLadder ladder = new([new HlsRung(120, 300_000), new HlsRung(72, 150_000)]);
            HlsLadderOptions options = new() { Packager = new HlsPackagerOptions { SegmentDuration = TimeSpan.FromSeconds(0.5) } };
            ladder.Write(input, folder, options, context, null, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(warnings, w => w.Code == "hls-variants-misaligned");

            HlsPlaylist master = HlsPlaylist.Parse(File.ReadAllText(Path.Combine(folder, "master.m3u8")));
            Assert.Equal(["120p/video1.m3u8", "72p/video1.m3u8"], master.Variants.Select(v => v.Uri.OriginalString));
            Assert.All(master.Variants, v => Assert.StartsWith("avc1.", v.Codecs, StringComparison.Ordinal));
            Assert.Equal([96, 160], master.Variants.Select(v => v.Width ?? 0).Order());

            List<List<double>> keyframes = [];
            foreach (int height in new[] { 120, 72 })
            {
                MediaContext pick = context.WithContainer(new HlsFormat { Variant = HlsVariantSelector.MaxHeight(height) });
                using VideoReader reader = VideoReader.Open(Path.Combine(folder, "master.m3u8"), null, pick);
                Assert.Equal(height, reader.Track.Height);
                int frames = 0;
                while (reader.ReadFrame() is { } frame)
                {
                    frame.Dispose();
                    frames++;
                }

                Assert.Equal(75, frames);
                using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(folder, "master.m3u8"), pick);
                int video = demuxer.Tracks.OfType<VideoTrackInfo>().Single().Number;
                List<double> keys = [];
                while (demuxer.ReadPacket() is { } packet)
                {
                    using (packet)
                    {
                        if (packet.TrackNumber == video && packet.IsKeyframe)
                        {
                            keys.Add(Math.Round(packet.Timestamp.Seconds, 3));
                        }
                    }
                }

                keyframes.Add(keys);
            }

            Assert.Equal(keyframes[0], keyframes[1]);
            Assert.Equal(6, keyframes[0].Count);
            FfprobeReads(Path.Combine(folder, "master.m3u8"));
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    /// <summary>Checks that ffprobe, when it is on the PATH, reads every packet without an error.</summary>
    private static void FfprobeReads(string file)
    {
        ProcessStartInfo start = new("ffprobe", ["-v", "error", "-count_packets", "-show_entries", "stream=nb_read_packets", "-of", "csv", file])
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
