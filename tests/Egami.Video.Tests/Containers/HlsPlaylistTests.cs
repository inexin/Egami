using Egami.Video.Containers;

namespace Egami.Video.Tests.Containers;

/// <summary>The HLS playlist parser against playlists written here from draft-pantos-hls-rfc8216bis-22.</summary>
public class HlsPlaylistTests
{
    private static readonly Uri Base = new("https://example.com/video/master.m3u8?token=abc");

    [Fact]
    public void ReadsAMultivariantPlaylist()
    {
        HlsPlaylist p = HlsPlaylist.Parse("""
            #EXTM3U
            #EXT-X-VERSION:6
            #EXT-X-INDEPENDENT-SEGMENTS
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aac",NAME="English",LANGUAGE="en",DEFAULT=YES,AUTOSELECT=YES,CHANNELS="2",URI="audio/en.m3u8"
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aac",NAME="Norsk",LANGUAGE="no",AUTOSELECT=YES,URI="audio/no.m3u8"
            #EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="subs",NAME="English",LANGUAGE="en",FORCED=NO,URI="subs/en.m3u8"
            #EXT-X-MEDIA:TYPE=CLOSED-CAPTIONS,GROUP-ID="cc",NAME="CC1",INSTREAM-ID="CC1"
            #EXT-X-STREAM-INF:BANDWIDTH=2000000,AVERAGE-BANDWIDTH=1800000,CODECS="avc1.64001f,mp4a.40.2",RESOLUTION=1280x720,FRAME-RATE=29.970,AUDIO="aac",SUBTITLES="subs",CLOSED-CAPTIONS="cc"
            v720/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=640x360,AUDIO="aac",CLOSED-CAPTIONS=NONE
            v360/index.m3u8
            #EXT-X-I-FRAME-STREAM-INF:BANDWIDTH=200000,RESOLUTION=1280x720,URI="v720/iframes.m3u8"
            """, Base);
        Assert.True(p.IsMultivariant);
        Assert.Equal(6, p.Version);
        Assert.True(p.IndependentSegments);
        Assert.Equal(2, p.Variants.Count);
        HlsVariant v = p.Variants[0];
        Assert.Equal(new Uri("https://example.com/video/v720/index.m3u8"), v.Uri);
        Assert.Equal((2000000L, 1800000L, 1280, 720), (v.Bandwidth, v.AverageBandwidth!.Value, v.Width!.Value, v.Height!.Value));
        Assert.Equal("avc1.64001f,mp4a.40.2", v.Codecs);
        Assert.Equal(29.97, v.FrameRate!.Value, 3);
        Assert.Equal(("aac", "subs", "cc"), (v.Audio, v.Subtitles, v.ClosedCaptions));
        Assert.Equal("NONE", p.Variants[1].ClosedCaptions);
        Assert.Single(p.IFrameVariants);
        Assert.Equal(4, p.Renditions.Count);
        HlsRendition en = p.Renditions[0];
        Assert.Equal((HlsRenditionType.Audio, "aac", "English", "en", "2"), (en.Type, en.GroupId, en.Name, en.Language, en.Channels));
        Assert.True(en.IsDefault && en.AutoSelect);
        Assert.False(p.Renditions[1].IsDefault);
        Assert.Null(p.Renditions[3].Uri);
        Assert.Equal("CC1", p.Renditions[3].InstreamId);
        Assert.Empty(p.UnknownTags);
    }

    [Fact]
    public void ReadsAMediaPlaylist()
    {
        HlsPlaylist p = HlsPlaylist.Parse("#EXTM3U\r\n#EXT-X-TARGETDURATION:6\r\n#EXT-X-MEDIA-SEQUENCE:100\r\n#EXT-X-DISCONTINUITY-SEQUENCE:4\r\n"
            + "#EXT-X-PLAYLIST-TYPE:EVENT\r\n#EXT-X-MAP:URI=\"init.mp4\",BYTERANGE=\"720@0\"\r\n"
            + "#EXT-X-KEY:METHOD=AES-128,URI=\"key\",IV=0x1A\r\n"
            + "#EXT-X-PROGRAM-DATE-TIME:2026-12-08T12:00:00.000Z\r\n#EXTINF:5.005,First\r\n#EXT-X-BYTERANGE:1000@720\r\nmedia.mp4\r\n"
            + "#EXTINF:4.9949,\r\n#EXT-X-BYTERANGE:900\r\nmedia.mp4\r\n"
            + "#EXT-X-DISCONTINUITY\r\n#EXT-X-KEY:METHOD=NONE\r\n#EXT-X-GAP\r\n#EXT-X-BITRATE:900\r\n#EXTINF:6,\r\nlast.mp4\r\n#EXT-X-ENDLIST\r\n", Base);
        Assert.False(p.IsMultivariant);
        Assert.Equal(HlsPlaylistType.Event, p.PlaylistType);
        Assert.Equal(6, p.TargetDuration!.Value.Seconds);
        Assert.Equal((100L, 4L), (p.MediaSequence, p.DiscontinuitySequence));
        Assert.True(p.HasEndList);
        Assert.Equal(3, p.Segments.Count);
        Assert.Equal(new MediaTime(15_999_900_000, Rational.Nanosecond), p.Duration);

        HlsSegment a = p.Segments[0], b = p.Segments[1], c = p.Segments[2];
        Assert.Equal("First", a.Title);
        Assert.Equal(new MediaTime(5_005_000_000, Rational.Nanosecond), a.Duration);
        Assert.Equal(new HlsByteRange(720, 1000), a.Range);
        Assert.Equal(new HlsByteRange(1720, 900), b.Range);
        Assert.Equal(new Uri("https://example.com/video/init.mp4"), a.Map!.Uri);
        Assert.Equal(new HlsByteRange(0, 720), a.Map.Range);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero), a.ProgramDateTime);
        Assert.Null(b.ProgramDateTime);
        HlsKey key = Assert.Single(a.Keys);
        Assert.Equal(("AES-128", "identity"), (key.Method, key.KeyFormat));
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x1A }, key.IV!.Value.ToArray());
        Assert.Equal((100L, 101L, 102L), (a.MediaSequence, b.MediaSequence, c.MediaSequence));
        Assert.Equal((4L, 4L, 5L), (a.DiscontinuitySequence, b.DiscontinuitySequence, c.DiscontinuitySequence));
        Assert.True(c.IsDiscontinuity && c.IsGap);
        Assert.Empty(c.Keys);
        Assert.Equal(900, c.Bitrate);
        Assert.Null(a.Bitrate);
    }

    [Fact]
    public void SubstitutesVariables()
    {
        HlsPlaylist p = HlsPlaylist.Parse("""
            #EXTM3U
            #EXT-X-DEFINE:NAME="path",VALUE="v1"
            #EXT-X-DEFINE:QUERYPARAM="token"
            #EXT-X-STREAM-INF:BANDWIDTH=1
            {$path}/index.m3u8?token={$token}
            """, Base);
        Assert.Equal(new Uri("https://example.com/video/v1/index.m3u8?token=abc"), p.Variants[0].Uri);
        Assert.Equal("v1", p.Definitions["path"]);
        Assert.Throws<CorruptDataException>(() => HlsPlaylist.Parse("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\n{$missing}.m3u8\n"));
    }

    [Fact]
    public void KeepsUnknownTagsAndRelativeUris()
    {
        HlsPlaylist p = HlsPlaylist.Parse("#EXTM3U\n#EXT-X-CUE-OUT:30\n#EXT-X-DATERANGE:ID=\"a\"\n# a comment\n#EXTINF:2,\nseg 1.ts\n");
        Assert.Equal(["#EXT-X-CUE-OUT:30"], p.UnknownTags);
        Assert.False(p.Segments[0].Uri.IsAbsoluteUri);
        Assert.Equal("seg 1.ts", p.Segments[0].Uri.OriginalString);
        Assert.False(p.HasEndList);
        Assert.Equal(HlsPlaylistType.None, p.PlaylistType);
    }

    [Theory]
    [InlineData("")]
    [InlineData("WEBVTT\n")]
    [InlineData("#EXTM3UX\n")]
    [InlineData("#EXTM3U\n#EXTINF:abc,\na.ts\n")]
    [InlineData("#EXTM3U\n#EXTINF:-1,\na.ts\n")]
    [InlineData("#EXTM3U\n#EXT-X-BYTERANGE:x@1\n#EXTINF:1,\na.ts\n")]
    [InlineData("#EXTM3U\n#EXT-X-KEY:METHOD=AES-128,URI=\"k\",IV=0xZZ\n")]
    [InlineData("#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,NAME=\"x\"\n")]
    [InlineData("#EXTM3U\n#EXT-X-MAP:BYTERANGE=\"1@0\"\n")]
    [InlineData("#EXTM3U\n#EXT-X-PLAYLIST-TYPE:LIVE\n")]
    [InlineData("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1,RESOLUTION=big\nv.m3u8\n")]
    [InlineData("#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"a,NAME=\"x\"\n")]
    public void BrokenPlaylistsThrow(string text)
    {
        Assert.Throws<CorruptDataException>(() => HlsPlaylist.Parse(text));
    }

    [Fact]
    public void ReadsAByteOrderMarkAndOldStyleLines()
    {
        HlsPlaylist p = HlsPlaylist.Parse("﻿#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10\nhttp://cdn.example.com/a.ts\n");
        Assert.Equal(new Uri("http://cdn.example.com/a.ts"), p.Segments[0].Uri);
        Assert.Equal(10, p.Segments[0].Duration.Seconds);
    }

    [Fact]
    public void VariantSelectorsChoose()
    {
        HlsVariant[] variants =
        [
            new() { Uri = new Uri("a", UriKind.Relative), Bandwidth = 500, Height = 360 },
            new() { Uri = new Uri("b", UriKind.Relative), Bandwidth = 3000, Height = 1080 },
            new() { Uri = new Uri("c", UriKind.Relative), Bandwidth = 1500, Height = 720 },
            new() { Uri = new Uri("d", UriKind.Relative), Bandwidth = 3000, Width = 3840, Height = 2160 },
        ];
        Assert.Equal(3, HlsVariantSelector.HighestBandwidth.Select(variants));
        Assert.Equal(2, HlsVariantSelector.MaxHeight(720).Select(variants));
        Assert.Equal(0, HlsVariantSelector.MaxHeight(240).Select(variants));
        Assert.Equal(2, HlsVariantSelector.MaxBandwidth(2000).Select(variants));
        Assert.Equal(0, HlsVariantSelector.MaxBandwidth(100).Select(variants));
        Assert.Equal(1, HlsVariantSelector.Index(1).Select(variants));
        Assert.Throws<ArgumentOutOfRangeException>(() => HlsVariantSelector.Index(9).Select(variants));
        Assert.Equal(2, HlsVariantSelector.Custom(v => v[2]).Select(variants));
        Assert.Throws<ArgumentException>(() => HlsVariantSelector.Custom(v => v[0] with { Bandwidth = 1 }).Select(variants));
    }
}
