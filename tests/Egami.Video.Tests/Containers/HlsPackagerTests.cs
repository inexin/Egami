using System.Globalization;

using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.Tests.Containers;

/// <summary>
/// <see cref="HlsPackager"/> and <see cref="HlsLadder"/>: several renditions in one presentation, read back through Egami.Video's
/// own HLS reader variant by variant, with the multivariant playlist's attributes and the segment alignment checked.
/// </summary>
public class HlsPackagerTests
{
    /// <summary>Ten seconds of H.264 and AAC with a keyframe each second.</summary>
    private static string TenSeconds => Path.Combine(Corpus.Directory, "hls", "live", "index.m3u8");

    private static string PathOf(string clip) => Path.Combine(Corpus.Directory, "mp4", clip);

    [Fact]
    public void EachVariantReadsBackAsTheVariantSelectorPicksIt()
    {
        using TempFolder folder = new();
        List<MediaWarning> warnings = [];
        Package(folder.Path, TenSeconds, (video, audio) => [video, video with { Number = 100, Width = 80, Height = 60 }, audio], warnings: warnings);
        Assert.DoesNotContain(warnings, w => w.Code == "hls-variants-misaligned");

        string master = File.ReadAllText(Path.Combine(folder.Path, "master.m3u8"));
        HlsWriterTests.Output.CheckPlaylist("master.m3u8", master);
        HlsPlaylist playlist = HlsPlaylist.Parse(master);
        Assert.Equal(["120p/video1.m3u8", "60p/video1.m3u8"], playlist.Variants.Select(v => v.Uri.OriginalString));
        Assert.All(playlist.Variants, v => Assert.Equal("audio", v.Audio));
        Assert.Equal("audio/audio1.m3u8", playlist.Renditions.Single().Uri!.OriginalString);
        Assert.Contains("RESOLUTION=160x120,FRAME-RATE=", master, StringComparison.Ordinal);
        Assert.Contains("CODECS=\"avc1.", master, StringComparison.Ordinal);
        Assert.Contains(",mp4a.40.2\"", master, StringComparison.Ordinal);
        foreach (HlsVariant variant in playlist.Variants)
        {
            Assert.True(variant.AverageBandwidth <= variant.Bandwidth);
        }

        foreach (string media in Directory.GetFiles(folder.Path, "*.m3u8", SearchOption.AllDirectories).Where(f => !f.EndsWith("master.m3u8", StringComparison.Ordinal)))
        {
            HlsWriterTests.Output.CheckPlaylist(Path.GetFileName(media), File.ReadAllText(media));
        }

        using IDemuxer original = MediaFile.OpenDemuxer(TenSeconds);
        List<EncodedPacket> before = HlsTests.ReadAll(original);
        int sourceVideo = original.Tracks.First(t => t.Kind == TrackKind.Video).Number;
        foreach ((int height, string index) in new[] { (120, "0"), (60, "1") })
        {
            MediaContext context = MediaContext.Default.WithContainer(new HlsFormat { Variant = HlsVariantSelector.MaxHeight(height) });
            using IDemuxer back = MediaFile.OpenDemuxer(Path.Combine(folder.Path, "master.m3u8"), context);
            Assert.Equal(index, back.Info.Tags["hls_variant"]);
            Assert.Contains(back.Tracks, t => t.Kind == TrackKind.Audio);
            List<EncodedPacket> after = HlsTests.ReadAll(back);
            int video = back.Tracks.First(t => t.Kind == TrackKind.Video).Number;
            List<EncodedPacket> x = [.. before.Where(p => p.TrackNumber == sourceVideo)], y = [.. after.Where(p => p.TrackNumber == video)];
            Assert.Equal(x.Count, y.Count);
            // The transport stream's Annex B samples are stored length-prefixed in MP4, so the flags and order are compared.
            Assert.Equal(x.Select(p => p.IsKeyframe), y.Select(p => p.IsKeyframe));
        }
    }

    [Fact]
    public void VariantsWhoseSegmentsStartAtDifferentTimesGetAWarning()
    {
        using TempFolder folder = new();
        List<MediaWarning> warnings = [];

        // The second variant loses its keyframe at 3 s, so its third segment starts a second later than the first variant's.
        Package(folder.Path, TenSeconds, (video, _) => [video, video with { Number = 100, Height = 60, Width = 80 }], warnings: warnings, change: packet =>
        {
            if (packet.TrackNumber == 100 && packet.IsKeyframe && Math.Abs(packet.Timestamp.Seconds - 3) < 0.5)
            {
                packet.IsKeyframe = false;
            }
        });
        MediaWarning warning = Assert.Single(warnings, w => w.Code == "hls-variants-misaligned");
        Assert.Equal(100, warning.TrackNumber);
        Assert.Contains("60p", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AudioRenditionsGroupByCodecAndEachVariantIsListedWithEachGroup()
    {
        using TempFolder folder = new();
        using IDemuxer opus = MediaFile.OpenDemuxer(PathOf("mp4-vp9-opus.mp4"));
        TrackInfo opusTrack = opus.Tracks.First(t => t.Kind == TrackKind.Audio) with { Number = 300, Language = "de" };
        Package(folder.Path, PathOf("mp4-h264-aac.mp4"), (video, audio) =>
            [video, audio with { Language = "en", Name = "English" }, audio with { Number = 200, Language = "fr", IsDefault = false }, opusTrack],
            segment: TimeSpan.FromSeconds(0.2), extra: (opus, opus.Tracks.First(t => t.Kind == TrackKind.Audio).Number, 300));

        string master = File.ReadAllText(Path.Combine(folder.Path, "master.m3u8"));
        HlsPlaylist playlist = HlsPlaylist.Parse(master);
        Assert.Equal(["audio-en/audio1.m3u8", "audio-fr/audio1.m3u8", "audio-de/audio1.m3u8"], playlist.Renditions.Select(r => r.Uri!.OriginalString));
        Assert.Equal(["audio-mp4a.40.2", "audio-mp4a.40.2", "audio-opus"], playlist.Renditions.Select(r => r.GroupId));
        Assert.Equal(["en", "fr", "de"], playlist.Renditions.Select(r => r.Language));
        Assert.Equal([true, false, true], playlist.Renditions.Select(r => r.IsDefault));
        Assert.Equal(["audio-mp4a.40.2", "audio-opus"], playlist.Variants.Select(v => v.Audio));
        Assert.Contains(",opus\"", master, StringComparison.Ordinal);

        using IDemuxer back = MediaFile.OpenDemuxer(Path.Combine(folder.Path, "master.m3u8"));
        Assert.Contains(HlsTests.ReadAll(back), p => back.Tracks.First(t => t.Number == p.TrackNumber).Kind == TrackKind.Audio);
    }

    [Fact]
    public void LiveEncryptedPresentationsWithIFramesAndSubtitlesReadBack()
    {
        using TempFolder folder = new();
        HlsWriteOptions hls = new() { PlaylistType = HlsPlaylistType.Event, Encryption = new HlsEncryption { KeyUri = "https://keys.test/" } };
        Package(folder.Path, PathOf("mp4-movtext.mp4"), (video, audio) => [video, video with { Number = 100, Height = 60, Width = 80 }], hls: hls, subtitles: true, segment: TimeSpan.FromSeconds(0.2));
        string master = File.ReadAllText(Path.Combine(folder.Path, "master.m3u8"));
        Assert.Contains("TYPE=SUBTITLES,GROUP-ID=\"subtitles\"", master, StringComparison.Ordinal);
        Assert.Contains("URI=\"subtitles/subtitles", master, StringComparison.Ordinal);
        Assert.True(Directory.GetFiles(Path.Combine(folder.Path, "subtitles"), "*.vtt").Length > 0);

        // Each rendition makes its own keys, served under the prefix with the rendition's folder.
        Assert.True(File.Exists(Path.Combine(folder.Path, "60p", "key1.key")));
        Assert.Contains("URI=\"https://keys.test/60p/key1.key\"", File.ReadAllText(Path.Combine(folder.Path, "60p", "video1.m3u8")), StringComparison.Ordinal);
        Assert.Contains("#EXT-X-PLAYLIST-TYPE:EVENT", File.ReadAllText(Path.Combine(folder.Path, "120p", "video1.m3u8")), StringComparison.Ordinal);

        HlsFormat format = new()
        {
            Keys = (uri, _) => Task.FromResult(File.ReadAllBytes(Path.Combine(folder.Path, uri.AbsolutePath.TrimStart('/')))),
            Variant = HlsVariantSelector.MaxHeight(60),
        };
        using IDemuxer back = MediaFile.OpenDemuxer(Path.Combine(folder.Path, "master.m3u8"), MediaContext.Default.WithContainer(format));
        Assert.NotEmpty(HlsTests.ReadAll(back));
        Assert.Contains(back.Tracks, t => t.Kind == TrackKind.Subtitle);
    }

    [Fact]
    public void IFramePlaylistsAreListedForEachVariant()
    {
        using TempFolder folder = new();
        Package(folder.Path, PathOf("mp4-h264-aac.mp4"), (video, audio) => [video, video with { Number = 100, Height = 60, Width = 80 }, audio], hls: new HlsWriteOptions { IFramePlaylists = true }, segment: TimeSpan.FromSeconds(0.2));
        HlsPlaylist playlist = HlsPlaylist.Parse(File.ReadAllText(Path.Combine(folder.Path, "master.m3u8")));
        Assert.Equal(["120p/video1-iframes.m3u8", "60p/video1-iframes.m3u8"], playlist.IFrameVariants.Select(v => v.Uri.OriginalString));
        Assert.All(playlist.IFrameVariants, v => Assert.True(File.Exists(Path.Combine(folder.Path, v.Uri.OriginalString))));
    }

    [Fact]
    public void AStreamFunctionGetsPathsUnderTheRootAndAMasterName()
    {
        Dictionary<string, MemoryStream> files = [];
        using (IDemuxer demuxer = MediaFile.OpenDemuxer(PathOf("mp4-h264-aac.mp4")))
        {
            using HlsPackager packager = new(name => files[name] = new MemoryStream(), [.. demuxer.Tracks], null, new HlsPackagerOptions { MasterName = "index.m3u8", SegmentDuration = TimeSpan.FromSeconds(0.2) });
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    packager.WritePacket(packet);
                }
            }
        }

        Assert.Contains("index.m3u8", files.Keys);
        Assert.DoesNotContain("master.m3u8", files.Keys);
        Assert.Contains("120p/video1-init.mp4", files.Keys);
        Assert.Contains("audio/audio1-00001.m4s", files.Keys);
    }

    [Fact]
    public void BadTracksAndOptionsAreRefused()
    {
        VideoTrackInfo video = new() { Number = 1, Kind = TrackKind.Video, CodecId = CodecIds.Vp9, TimeBase = new Rational(1, 1000), Width = 64, Height = 64 };
        TrackInfo bitmap = new() { Number = 2, Kind = TrackKind.Subtitle, CodecId = "S_HDMV/PGS", TimeBase = new Rational(1, 1000) };
        TrackInfo text = new() { Number = 3, Kind = TrackKind.Subtitle, CodecId = "S_TEXT/UTF8", TimeBase = new Rational(1, 1000) };
        Assert.Throws<NotSupportedException>(() => new HlsPackager(_ => new MemoryStream(), [video, bitmap]));
        Assert.Throws<NotSupportedException>(() => new HlsPackager(_ => new MemoryStream(), [text]));
        Assert.Throws<ArgumentException>(() => new HlsPackager(_ => new MemoryStream(), [video, video]));
        Assert.Throws<ArgumentException>(() => new HlsPackager(_ => new MemoryStream(), [video], null, new HlsPackagerOptions { MasterName = "a/b.m3u8" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HlsPackager(_ => new MemoryStream(), [video], null, new HlsPackagerOptions { SegmentDuration = TimeSpan.Zero }));
        Assert.Throws<ArgumentException>(() => new HlsPackager(_ => new MemoryStream(), [video], null, new HlsPackagerOptions { Hls = new HlsWriteOptions { DeleteOldSegments = true } }));
        using HlsPackager packager = new(_ => new MemoryStream(), [video]);
        using EncodedPacket stray = new(9, new byte[] { 1 }, MediaTime.Zero) { IsKeyframe = true };
        Assert.Throws<ArgumentException>(() => packager.WritePacket(stray));
    }

    [Theory]
    [InlineData(2160, null, new[] { 2160, 1440, 1080, 720, 480, 360 })]
    [InlineData(1080, null, new[] { 1080, 720, 480, 360 })]
    [InlineData(1080, 720, new[] { 720, 480, 360 })]
    [InlineData(800, null, new[] { 720, 480, 360 })]
    [InlineData(241, null, new[] { 240 })]
    public void FromSourceNeverGoesAboveTheSource(int source, int? max, int[] heights)
    {
        HlsLadder ladder = HlsLadder.FromSource(source, max);
        Assert.Equal(heights, ladder.Rungs.Select(r => r.Height));
        Assert.True(ladder.Rungs.Zip(ladder.Rungs.Skip(1)).All(p => p.First.Bitrate > p.Second.Bitrate));
    }

    [Fact]
    public void RungsAreValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HlsRung(1, 1000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HlsRung(360, 0));
        Assert.Throws<ArgumentException>(() => new HlsLadder([]));
        Assert.Throws<ArgumentException>(() => new HlsLadder([new HlsRung(360, 1000), new HlsRung(360, 2000)]));
        Assert.Equal(new Size(640, 360), HlsLadder.SizeOf(new HlsRung(360, 1), 1920, 1080));
        Assert.Equal(new Size(96, 72), HlsLadder.SizeOf(new HlsRung(73, 1), 160, 120));
        Assert.Equal(new Size(160, 120), HlsLadder.SizeOf(new HlsRung(480, 1), 160, 120));
    }

    [Fact]
    public void ALadderEncodesEveryRungInOnePassWithAlignedSegments()
    {
        using TempFolder folder = new();
        List<MediaWarning> warnings = [];
        List<MediaProgress> reports = [];
        MediaContext context = MediaContext.Default with { Warnings = warnings.Add };
        HlsLadder ladder = new([new HlsRung(240, 400_000), new HlsRung(120, 200_000), new HlsRung(60, 80_000)]);
        HlsLadderOptions options = new() { Codec = VideoCodecs.Vp9, Effort = 0, Packager = new HlsPackagerOptions { SegmentDuration = TimeSpan.FromSeconds(0.2) } };
        long packets = ladder.Write(PathOf("mp4-vp9-opus.mp4"), folder.Path, options, context, new SyncProgress(reports.Add), TestContext.Current.CancellationToken);
        Assert.True(packets > 0);
        Assert.Contains(warnings, w => w.Code == "hls-rung-skipped" && w.Message.Contains("240p", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, w => w.Code == "hls-variants-misaligned");
        Assert.True(reports[^1].IsFinal);
        Assert.Equal(25, reports[^1].Frames);

        HlsPlaylist playlist = HlsPlaylist.Parse(File.ReadAllText(Path.Combine(folder.Path, "master.m3u8")));
        Assert.Equal(["120p/video1.m3u8", "60p/video1.m3u8"], playlist.Variants.Select(v => v.Uri.OriginalString));
        Assert.StartsWith("audio", Assert.Single(playlist.Renditions).Uri!.OriginalString, StringComparison.Ordinal);
        Assert.Contains("mp4a.40.2", playlist.Variants[0].Codecs, StringComparison.Ordinal);
        Assert.Contains("vp09", playlist.Variants[0].Codecs, StringComparison.Ordinal);

        List<List<double>> keyframes = [];
        foreach ((int height, int width) in new[] { (120, 160), (60, 80) })
        {
            MediaContext pick = MediaContext.Default.WithContainer(new HlsFormat { Variant = HlsVariantSelector.MaxHeight(height) });
            using IDemuxer back = MediaFile.OpenDemuxer(Path.Combine(folder.Path, "master.m3u8"), pick);
            VideoTrackInfo track = back.Tracks.OfType<VideoTrackInfo>().Single();
            Assert.Equal((width, height), (track.Width, track.Height));
            Assert.Equal(CodecIds.Aac, back.Tracks.Single(t => t.Kind == TrackKind.Audio).CodecId);
            List<EncodedPacket> read = HlsTests.ReadAll(back);
            keyframes.Add([.. read.Where(p => p.TrackNumber == track.Number && p.IsKeyframe).Select(p => Math.Round(p.Timestamp.Seconds, 3))]);
            Assert.Equal(25, read.Count(p => p.TrackNumber == track.Number));

            // Each segment starts with a keyframe, and no other frame is one.
            int segments = HlsPlaylist.Parse(File.ReadAllText(Path.Combine(folder.Path, $"{height}p", "video1.m3u8"))).Segments.Count;
            Assert.Equal(segments, keyframes[^1].Count);
        }

        Assert.Equal(keyframes[0], keyframes[1]);
        Assert.True(keyframes[0].Count >= 4);
    }

    [Fact]
    public void ACancelledLadderStopsWithoutFinishingThePlaylists()
    {
        using TempFolder folder = new();
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        HlsLadderOptions options = new() { Codec = VideoCodecs.Vp9, Effort = 0 };
        Assert.ThrowsAny<OperationCanceledException>(() => new HlsLadder([new HlsRung(60, 80_000)]).Write(PathOf("mp4-vp9-opus.mp4"), folder.Path, options, cancellationToken: cancel.Token));
        Assert.False(File.Exists(Path.Combine(folder.Path, "master.m3u8")));
    }

    [Fact]
    public void ALadderWithoutAnEncoderForMp4IsRefused()
    {
        Assert.Throws<NotSupportedException>(() => HlsLadder.PickCodec(null, MediaContext.Default with { Codecs = [] }));
        Assert.Same(VideoCodecs.Vp9, HlsLadder.PickCodec(null, MediaContext.Default));
        Assert.Same(VideoCodecs.Av1, HlsLadder.PickCodec(VideoCodecs.Av1, MediaContext.Default));
    }

    /// <summary>Packages a file's first video and audio tracks as <paramref name="tracks"/> picks them, copying the video packets to each video track.</summary>
    private static void Package(string folder, string path, Func<VideoTrackInfo, TrackInfo, TrackInfo[]> tracks, HlsWriteOptions? hls = null, bool subtitles = false, TimeSpan? segment = null,
        List<MediaWarning>? warnings = null, Action<EncodedPacket>? change = null, (IDemuxer Demuxer, int From, int To)? extra = null)
    {
        using IDemuxer demuxer = MediaFile.OpenDemuxer(path);
        VideoTrackInfo video = demuxer.Tracks.OfType<VideoTrackInfo>().First();
        TrackInfo audio = demuxer.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Audio) ?? video;
        TrackInfo[] chosen = tracks(video, audio);
        if (subtitles)
        {
            chosen = [.. chosen, .. demuxer.Tracks.Where(t => t.Kind == TrackKind.Subtitle)];
        }

        MediaContext context = MediaContext.Default with { Warnings = warnings is null ? null : warnings.Add };
        HlsPackagerOptions options = new() { SegmentDuration = segment ?? TimeSpan.FromSeconds(1), Hls = hls };
        using HlsPackager packager = new(folder, chosen, demuxer.Info.Metadata, options, context);
        while (demuxer.ReadPacket() is { } packet)
        {
            using (packet)
            {
                foreach (TrackInfo track in chosen)
                {
                    TrackInfo from = track.Kind == TrackKind.Video ? video : track.Kind == TrackKind.Audio ? audio : track;
                    if (from.Number != packet.TrackNumber || (extra is { } e && track.Number == e.To))
                    {
                        continue;
                    }

                    using EncodedPacket copy = packet.Clone();
                    copy.TrackNumber = track.Number;
                    change?.Invoke(copy);
                    packager.WritePacket(copy);
                }
            }
        }

        if (extra is { } more)
        {
            while (more.Demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    if (packet.TrackNumber == more.From)
                    {
                        packet.TrackNumber = more.To;
                        packager.WritePacket(packet);
                    }
                }
            }
        }
    }

    /// <summary>Reports on the calling thread, so the test sees every report before the call returns.</summary>
    private sealed class SyncProgress(Action<MediaProgress> report) : IProgress<MediaProgress>
    {
        public void Report(MediaProgress value) => report(value);
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "egami-hls-package-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
