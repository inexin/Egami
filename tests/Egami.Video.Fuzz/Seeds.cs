using System.Buffers.Binary;

using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;
using Egami.Video;
using Egami.Video.Containers;

/// <summary>Writes small seed files: AFL++ works best from inputs of a few kilobytes.</summary>
internal static class Seeds
{
    /// <summary>VP8 seeds cut from the corpus (tests/video/corpus/vp8, read from the repo root): the first packets of a few clips.</summary>
    public static void WriteVp8(string directory)
    {
        string ivf = Directory.CreateDirectory(Path.Combine(directory, "ivf")).FullName;
        string webm = Directory.CreateDirectory(Path.Combine(directory, "webm")).FullName;
        string vp8 = Directory.CreateDirectory(Path.Combine(directory, "vp8")).FullName;
        foreach ((string clip, string format, int packets, string target) in (ReadOnlySpan<(string, string, int, string)>)[
            ("v0-odd-97x61.ivf", "ivf", 4, ivf), ("v3-pan.ivf", "ivf", 3, ivf), ("alpha-odd-75x45.webm", "webm", 3, webm),
            ("v0-odd-97x61.webm", "webm", 3, webm), ("v0-odd-97x61.ivf", "ivf", 6, vp8), ("alpha-odd-75x45.webm", "webm", 4, vp8)])
        {
            using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine("tests", "video", "corpus", "vp8", clip));
            MemoryStream output = new();
            using (IMuxer muxer = MediaFile.CreateMuxer(output, format, demuxer.Tracks, leaveOpen: true))
            {
                for (int i = 0; i < packets && demuxer.ReadPacket() is { } packet; i++)
                {
                    using (packet)
                    {
                        muxer.WritePacket(packet);
                    }
                }
            }

            File.WriteAllBytes(Path.Combine(target, $"{Path.GetFileNameWithoutExtension(clip)}-{packets}.{format}"), output.ToArray());
        }
    }

    /// <summary>
    /// Trim seeds: four bytes (mode, start and length in 1/64 s, output container) and the first packets of corpus clips with a
    /// keyframe after their first (tests/video/corpus), so smart cut encodes a head and copies the rest.
    /// </summary>
    public static void WriteTrim(string directory)
    {
        string trim = Directory.CreateDirectory(Path.Combine(directory, "trim")).FullName;
        foreach ((string clip, int packets, byte[] header) in (ReadOnlySpan<(string, int, byte[])>)[
            ("vp8/v0-keyframes.webm", 9, [0, 12, 20, 0]), ("vp9/p0-keyframes.ivf", 8, [0, 6, 0, 3]), ("av1/forward-keyframes.webm", 14, [2, 8, 16, 2]),
            ("vp8/v0-altref.ivf", 6, [1, 4, 8, 1])])
        {
            using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine("tests", "video", "corpus", clip));
            string format = Path.GetExtension(clip)[1..];
            MemoryStream output = new();
            output.Write(header);
            using (IMuxer muxer = MediaFile.CreateMuxer(output, format, demuxer.Tracks, leaveOpen: true))
            {
                for (int i = 0; i < packets && demuxer.ReadPacket() is { } packet; i++)
                {
                    using (packet)
                    {
                        muxer.WritePacket(packet);
                    }
                }
            }

            File.WriteAllBytes(Path.Combine(trim, $"{Path.GetFileNameWithoutExtension(clip)}-{packets}.trim"), output.ToArray());
        }
    }

    /// <summary>Subtitle seeds: the subtitle files of the corpus, and its files with subtitle tracks (tests/video/corpus/subtitles).</summary>
    public static void WriteSubtitles(string directory)
    {
        string corpus = Path.Combine("tests", "video", "corpus", "subtitles");
        string subs = Directory.CreateDirectory(Path.Combine(directory, "subs")).FullName;
        string tracks = Directory.CreateDirectory(Path.Combine(directory, "subtrack")).FullName;
        foreach (string file in Directory.GetFiles(corpus).Concat(Directory.GetFiles(Path.Combine(corpus, "tracks"), "*.vtt")))
        {
            File.Copy(file, Path.Combine(subs, Path.GetFileName(file)), overwrite: true);
        }

        foreach (string file in Directory.GetFiles(Path.Combine(corpus, "tracks")).Where(f => !f.EndsWith(".vtt", StringComparison.Ordinal)))
        {
            File.Copy(file, Path.Combine(tracks, Path.GetFileName(file)), overwrite: true);
        }
    }

    /// <summary>
    /// DVD subtitle seeds: an .idx file's settings and the first packs of its .sub file (tests/video/corpus/subtitles/pictures),
    /// as the vobsub target takes them.
    /// </summary>
    public static void WriteVobSub(string directory)
    {
        string corpus = Path.Combine("tests", "video", "corpus", "subtitles", "pictures");
        string seeds = Directory.CreateDirectory(Path.Combine(directory, "vobsub")).FullName;
        foreach (string name in (string[])["dvd-colcon", "dvd-ntsc"])
        {
            byte[] settings = File.ReadAllBytes(Path.Combine(corpus, name + ".idx"));
            byte[] data = File.ReadAllBytes(Path.Combine(corpus, name + ".sub"));
            File.WriteAllBytes(Path.Combine(seeds, name), [(byte)(settings.Length >> 8), (byte)settings.Length, .. settings, .. data]);
        }
    }

    /// <summary>
    /// Blu-ray subtitle seeds: a small .sup file, and its segments without the .sup headers, as a Matroska block holds them.
    /// </summary>
    public static void WritePgs(string directory)
    {
        string seeds = Directory.CreateDirectory(Path.Combine(directory, "pgs")).FullName;
        byte[] file = File.ReadAllBytes(Path.Combine("tests", "video", "corpus", "subtitles", "pictures", "pgs-sd.sup"));
        File.WriteAllBytes(Path.Combine(seeds, "sup"), file);
        List<byte> block = [];
        for (int at = 0; at + 13 <= file.Length;)
        {
            int length = file[at + 11] << 8 | file[at + 12];
            block.AddRange(file.AsSpan(at + 10, 3 + length));
            at += 13 + length;
        }

        File.WriteAllBytes(Path.Combine(seeds, "block"), [.. block]);
    }

    /// <summary>
    /// DVB subtitle seeds: each fixture track's codec private data, then its packets, each after two bytes of length.
    /// </summary>
    public static void WriteDvbSub(string directory)
    {
        string seeds = Directory.CreateDirectory(Path.Combine(directory, "dvbsub")).FullName;
        foreach (string name in (string[])["dvb-sd", "dvb-hd", "dvb-uhd"])
        {
            using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine("tests", "video", "corpus", "subtitles", "pictures", name + ".mkv"));
            List<byte> output = [.. demuxer.Tracks[0].CodecPrivate.Span];
            while (demuxer.ReadPacket() is { } packet)
            {
                using (packet)
                {
                    output.Add((byte)(packet.Data.Length >> 8));
                    output.Add((byte)packet.Data.Length);
                    output.AddRange(packet.Data.Span);
                }
            }

            File.WriteAllBytes(Path.Combine(seeds, name), [.. output]);
        }
    }

    /// <summary>
    /// Burn-in seeds: an ASS script with \pos, \move, \fad, \fade, layers and cues that collide; a WebVTT file with cue
    /// settings, a scrolling region, cues that overlap and ::cue style sheets; an SRT file with cues shown together; a full-ASS script
    /// with \t, karaoke, clips, 3D turns, shears, blurs, drawings, wrap styles and resets.
    /// </summary>
    public static void WriteBurnIn(string directory)
    {
        string burnin = Directory.CreateDirectory(Path.Combine(directory, "burnin")).FullName;
        File.WriteAllText(Path.Combine(burnin, "placement.ass"), """
            [Script Info]
            ScriptType: v4.00+
            PlayResX: 384
            PlayResY: 288
            WrapStyle: 0

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Default,Noto Sans,20,&H00FFFFFF,&H000000FF,&H00000000,&H80000000,0,0,0,0,100,100,0,0,1,2,1,2,10,10,10,1
            Style: Top,DejaVu Sans,18,&H0000FFFF,&H000000FF,&H00000000,&H80000000,1,0,0,0,100,100,0,0,3,1,0,8,10,10,10,1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:00.00,0:00:03.00,Default,,0,0,0,,First line at the bottom
            Dialogue: 0,0:00:00.50,0:00:03.00,Default,,0,0,0,,Second line{\i1} stacks above{\i0}
            Dialogue: 0,0:00:00.00,0:00:02.00,Top,,0,0,0,,A sign at the top
            Dialogue: 0,0:00:00.20,0:00:02.00,Top,,0,0,0,,Another under it
            Dialogue: 1,0:00:00.00,0:00:03.00,Default,,0,0,0,,{\pos(192,144)\an5}Positioned
            Dialogue: 1,0:00:00.00,0:00:03.00,Default,,0,0,0,,{\move(10,20,300,250,200,2500)\an7}Moving
            Dialogue: 2,0:00:00.00,0:00:03.00,Default,,0,0,0,,{\move(300,40,40,40)\fad(400,600)}Fading across
            Dialogue: 2,0:00:01.00,0:00:02.50,Top,,0,0,0,,{\fade(255,0,128,0,300,900,1500)\t(\bord4)\blur1}Full fade
            """.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(burnin, "settings.vtt"), """
            WEBVTT

            REGION
            id:chat width:60% lines:2 regionanchor:0%,100% viewportanchor:10%,90% scroll:up

            STYLE
            ::cue { color: lime; background-color: rgba(0, 0, 64, 0.5); font-size: 120% }
            ::cue(.loud) { font-weight: bold; text-decoration: underline }
            ::cue(v[voice="Ann"]) { color: #ff8800; font-style: italic }
            ::cue(#intro) { opacity: 0.5 }

            intro
            00:00:00.000 --> 00:00:03.000 line:0 align:start
            Top left, <c.loud>loud</c>

            00:00:00.000 --> 00:00:03.000
            <v Ann>Bottom, centered</v>

            00:00:00.200 --> 00:00:03.000
            Overlaps the last, so it moves up

            00:00:00.000 --> 00:00:03.000 line:50% line-align:center position:20% size:30% align:right
            <c.yellow.bg_blue>Half way</c> down, wrapped in a narrow box

            00:00:00.000 --> 00:00:03.000 region:chat
            One

            00:00:01.000 --> 00:00:03.000 region:chat
            Two scrolls in

            00:00:01.100 --> 00:00:03.000 region:chat
            Three pushes One out
            """.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(burnin, "together.srt"), """
            1
            00:00:00,000 --> 00:00:03,000
            Shown first

            2
            00:00:00,500 --> 00:00:02,000
            <font color="#00ff00">Shown with it</font>

            3
            00:00:01,000 --> 00:00:02,500
            {\an8}At the top
            """.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(burnin, "full.ass"), """
            [Script Info]
            ScriptType: v4.00+
            PlayResX: 384
            PlayResY: 288
            WrapStyle: 1

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Default,Noto Sans,20,&H00FFFFFF,&H000000FF,&H00000000,&H80000000,0,0,0,0,100,100,0,0,1,2,1,2,10,10,10,1
            Style: Sign,DejaVu Sans,16,&H0000FFFF,&H00FF0000,&H00000000,&H80000000,1,0,0,0,100,100,0,0,1,1,2,7,20,20,20,1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:00.00,0:00:03.00,Default,,0,0,0,,{\t(0,1500,\fs30\1c&H00FF00&\frz30)\t(\bord5)}Animated {\t(500,2000,0.5,\fscx150\alpha&H80&)}grows
            Dialogue: 0,0:00:00.00,0:00:03.00,Sign,,0,0,0,,{\k40}Ka{\kf60}ra{\ko50}o{\K30}ke {\k-5}done
            Dialogue: 1,0:00:00.00,0:00:03.00,Default,,0,0,0,,{\pos(192,100)\clip(50,60,300,140)}Clipped {\iclip(2,m 0 0 l 100 0 100 50 0 50)}twice
            Dialogue: 1,0:00:00.00,0:00:03.00,Default,,0,0,0,,{\an5\pos(192,200)\org(100,200)\frx40\fry-30\frz15\fax0.3\fay-0.1}Turned and sheared
            Dialogue: 2,0:00:00.00,0:00:03.00,Default,,0,0,0,,{\blur3\be2\bord3\shad2\3c&H0000FF&\4a&H40&}Soft {\r}reset {\rSign}to sign
            Dialogue: 2,0:00:00.00,0:00:03.00,Sign,,0,0,0,,{\pos(20,20)\p1\pbo4}m 0 0 l 40 0 40 20 s 60 30 50 50 30 40 p 20 50 c n 5 5 b 10 0 20 10 15 15{\p0} drawn
            Dialogue: 3,0:00:00.00,0:00:03.00,Default,,0,0,0,,{\q2\fade(255,0,128,0,300,900,1500)\fsp4\fscy140\c&H00FFFF&\1a&H60&}Wrap style two keeps\Nthis long line on one row no matter what
            Dialogue: 3,0:00:00.50,0:00:02.50,Default,,0,0,0,,{\move(10,250,300,250)\t(\clip(m 0 0 l 384 0 384 288 0 288))\frz-20\p2}m 0 0 l 80 0 80 80{\p0}
            Dialogue: 4,0:00:00.00,0:00:03.00,Default,,0,0,0,,{\pos(100,150)\clip(0,0,200,288)\org(50,50)\q2\kf50\t(\clip(0,0,384,288))\frz9\rSign}Kept{\k30\kf40\r}by reset
            Dialogue: 4,0:00:00.00,0:00:03.00,Default,,0,0,0,,{\t(\t(\t(\t(\t(\t(\fs40))))))\t(0,500,\t(\bord2))}Nested
            """.ReplaceLineEndings("\n"));
    }

    /// <summary>VP9 seeds cut from the corpus (tests/video/corpus/vp9): the first packets of a few clips, in files and as raw packets.</summary>
    public static void WriteVp9(string directory)
    {
        string vp9 = Directory.CreateDirectory(Path.Combine(directory, "vp9")).FullName;
        string raw = Directory.CreateDirectory(Path.Combine(directory, "vp9raw")).FullName;
        foreach ((string clip, string format, int packets) in (ReadOnlySpan<(string, string, int)>)[
            ("p0-odd-97x61.ivf", "ivf", 4), ("p0-altref.webm", "webm", 3), ("alpha-odd-75x45.webm", "webm", 3), ("p2-10bit.ivf", "ivf", 3),
            ("p1-444.ivf", "ivf", 2), ("p0-tiles.ivf", "ivf", 2)])
        {
            using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine("tests", "video", "corpus", "vp9", clip));
            MemoryStream output = new();
            MemoryStream rawOutput = new();
            byte[] codecPrivate = demuxer.Tracks[0].CodecPrivate.ToArray();
            rawOutput.WriteByte((byte)codecPrivate.Length);
            rawOutput.Write(codecPrivate);
            using (IMuxer muxer = MediaFile.CreateMuxer(output, format, demuxer.Tracks, leaveOpen: true))
            {
                for (int i = 0; i < packets && demuxer.ReadPacket() is { } packet; i++)
                {
                    using (packet)
                    {
                        muxer.WritePacket(packet);
                        rawOutput.WriteByte((byte)packet.Data.Length);
                        rawOutput.WriteByte((byte)(packet.Data.Length >> 8));
                        rawOutput.Write(packet.Data.Span);
                    }
                }
            }

            string name = $"{Path.GetFileNameWithoutExtension(clip)}-{packets}";
            File.WriteAllBytes(Path.Combine(vp9, $"{name}.{format}"), output.ToArray());
            File.WriteAllBytes(Path.Combine(raw, $"{name}.bin"), rawOutput.ToArray());
        }
    }

    /// <summary>
    /// Classic QuickTime seeds from the corpus (tests/video/corpus/quicktime): the sample description and first samples of
    /// each codec and depth, those that fit in a few kilobytes.
    /// </summary>
    public static void WriteQuickTime(string directory)
    {
        string raw = Directory.CreateDirectory(Path.Combine(directory, "qtraw")).FullName;
        foreach (string clip in (string[])["rle-16", "rle-24-odd", "rle-32", "rle-gray", "rpza", "rpza-odd", "smc", "smc-odd", "raw-1", "raw-8", "raw-16", "cvid", "cvid-gray", "png-8", "png-24", "yuv2"])
        {
            using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine("tests", "video", "corpus", "quicktime", clip + ".mov"));
            VideoTrackInfo track = demuxer.Info.VideoTrack!;
            ReadOnlySpan<byte> entry = track.CodecPrivate.Span;
            MemoryStream output = new();
            output.Write([(byte)(track.Width - 1), (byte)(track.Height - 1), (byte)entry.Length, (byte)(entry.Length >> 8)]);
            output.Write(entry);
            for (int i = 0; i < 6 && output.Length < 8 << 10 && demuxer.ReadPacket() is { } packet; i++)
            {
                using (packet)
                {
                    int length = packet.Data.Length;
                    output.Write([(byte)length, (byte)(length >> 8)]);
                    output.Write(packet.Data.Span);
                }
            }

            File.WriteAllBytes(Path.Combine(raw, clip + ".bin"), output.ToArray());
        }

        // FFmpeg writes no Planar RGB, Intel Raw or 1-bit Animation: a frame of each made here.
        Handmade("8bps", "8BPS", 2, 1, [0, 3, 0, 3, 0, 3, 1, 10, 11, 1, 20, 21, 1, 30, 31]);
        Handmade("yvu9", "YVU9", 4, 4, [.. Enumerable.Range(0, 18).Select(i => (byte)(i * 14))]);
        Handmade("rle-1", "rle ", 48, 4, Convert.FromHexString("0000002c00008001ffff0001f00f0001800180fd80018001f00f000180010001f00f8003f00ff00fffff0000"), depth: 1);

        void Handmade(string name, string type, byte width, byte height, byte[] sample, byte depth = 24)
        {
            byte[] entry = new byte[86];
            entry[3] = 86;
            System.Text.Encoding.Latin1.GetBytes(type, entry.AsSpan(4));
            entry[83] = depth;
            entry[84] = entry[85] = 0xFF;
            File.WriteAllBytes(Path.Combine(raw, name + ".bin"),
                [(byte)(width - 1), (byte)(height - 1), 86, 0, .. entry, (byte)sample.Length, 0, .. sample]);
        }
    }

    /// <summary>
    /// FFV1 seeds from the corpus (tests/video/corpus/ffv1): small clips whole for the file target, their first frames as raw
    /// packets for the decoder target, and settings bytes over a little picture data for the encoder target.
    /// </summary>
    public static void WriteFfv1(string directory)
    {
        string files = Directory.CreateDirectory(Path.Combine(directory, "ffv1")).FullName;
        string raw = Directory.CreateDirectory(Path.Combine(directory, "ffv1raw")).FullName;
        string encode = Directory.CreateDirectory(Path.Combine(directory, "ffv1enc")).FullName;
        foreach (string clip in (string[])["v0-420-rice.mkv", "v1-gop.mkv", "v1-bgra-range.avi", "v3-420.mkv", "v3-420-rice.mkv", "v3-gop.mkv", "v3-ya8.mkv",
            "v3-gbrp10.mkv", "v3-411.mkv", "v3-2pass.mkv", "v3-qtable.mkv", "v3-nocrc.mkv", "v3-420-avi.avi"])
        {
            string path = Path.Combine("tests", "video", "corpus", "ffv1", clip);
            File.WriteAllBytes(Path.Combine(files, clip), File.ReadAllBytes(path));
            using IDemuxer demuxer = MediaFile.OpenDemuxer(path);
            VideoTrackInfo track = demuxer.Info.VideoTrack!;
            if (track.Width > 256 || track.Height > 256)
            {
                continue;
            }

            byte[] record = Egami.Video.Codecs.Ffv1Codec.ConfigurationRecord(track).ToArray();
            MemoryStream output = new();
            output.Write([(byte)(track.Width - 1), (byte)(track.Height - 1), (byte)record.Length, (byte)(record.Length >> 8)]);
            output.Write(record);
            for (int i = 0; i < 2 && demuxer.ReadPacket() is { } packet; i++)
            {
                using (packet)
                {
                    int length = packet.Data.Length;
                    output.Write([(byte)length, (byte)(length >> 8), (byte)(length >> 16)]);
                    output.Write(packet.Data.Span);
                }
            }

            File.WriteAllBytes(Path.Combine(raw, Path.ChangeExtension(clip, ".bin")), output.ToArray());
        }

        byte[] picture = new byte[600];
        for (int i = 0; i < picture.Length; i++)
        {
            picture[i] = (byte)((i * 7) ^ (i >> 3));
        }

        File.WriteAllBytes(Path.Combine(encode, "420-8.bin"), [15, 11, 1, 0, 0, 0, 3, .. picture]);
        File.WriteAllBytes(Path.Combine(encode, "rice-alpha.bin"), [20, 9, 2, 129, 2, 16, 1, .. picture]);
        File.WriteAllBytes(Path.Combine(encode, "rgb-10.bin"), [12, 12, 1, 66, 4, 8, 5, .. picture]);
        File.WriteAllBytes(Path.Combine(encode, "411-16.bin"), [33, 7, 3, 4, 12, 1, 2, .. picture]);
    }

    /// <summary>
    /// AV1 seeds from the corpus (tests/video/corpus/av1): the first units of a few clips in IVF and WebM and as raw units, and the
    /// small OBU and Annex B files whole.
    /// </summary>
    public static void WriteAv1(string directory)
    {
        string av1 = Directory.CreateDirectory(Path.Combine(directory, "av1")).FullName;
        string raw = Directory.CreateDirectory(Path.Combine(directory, "av1raw")).FullName;
        string obu = Directory.CreateDirectory(Path.Combine(directory, "obu")).FullName;
        string corpus = Path.Combine("tests", "video", "corpus", "av1");
        foreach ((string clip, string format, int packets) in (ReadOnlySpan<(string, string, int)>)[
            ("tools-8bit.ivf", "ivf", 4), ("tools-10bit.ivf", "webm", 3), ("compound-masks.ivf", "ivf", 3), ("switch-frames.ivf", "ivf", 3),
            ("resize.ivf", "webm", 3), ("hdr10plus.ivf", "ivf", 2), ("yuv444.ivf", "ivf", 2), ("tiles.ivf", "ivf", 2)])
        {
            using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(corpus, clip));
            MemoryStream output = new();
            MemoryStream rawOutput = new();
            byte[] codecPrivate = demuxer.Tracks[0].CodecPrivate.ToArray();
            rawOutput.WriteByte((byte)codecPrivate.Length);
            rawOutput.Write(codecPrivate);
            using (IMuxer muxer = MediaFile.CreateMuxer(output, format, demuxer.Tracks, leaveOpen: true))
            {
                for (int i = 0; i < packets && demuxer.ReadPacket() is { } packet; i++)
                {
                    using (packet)
                    {
                        muxer.WritePacket(packet);
                        rawOutput.WriteByte((byte)packet.Data.Length);
                        rawOutput.WriteByte((byte)(packet.Data.Length >> 8));
                        rawOutput.Write(packet.Data.Span);
                    }
                }
            }

            string name = $"{Path.GetFileNameWithoutExtension(clip)}-{packets}";
            File.WriteAllBytes(Path.Combine(av1, $"{name}.{format}"), output.ToArray());
            File.WriteAllBytes(Path.Combine(raw, $"{name}.bin"), rawOutput.ToArray());
        }

        foreach (string file in (ReadOnlySpan<string>)["tools-8bit.obu", "tools-8bit.annexb.obu", "monochrome.obu", "monochrome.annexb.obu"])
        {
            File.Copy(Path.Combine(corpus, file), Path.Combine(obu, file), overwrite: true);
            File.Copy(Path.Combine(corpus, file), Path.Combine(av1, file), overwrite: true);
        }
    }

    /// <summary>H.264 seeds: the smallest clips of tests/video/corpus/h264 whole, CAVLC and CABAC, 10-bit, 4:2:2, and one MP4.</summary>
    public static void WriteH264(string directory)
    {
        string h264 = Directory.CreateDirectory(Path.Combine(directory, "h264")).FullName;
        string corpus = Path.Combine("tests", "video", "corpus", "h264");
        foreach (string file in (ReadOnlySpan<string>)["tiny-motion.h264", "qp-high.h264", "gray.h264", "high-crop.h264", "high10.mp4", "high422-cavlc.h264", "cavlc-slices.h264"])
        {
            File.Copy(Path.Combine(corpus, file), Path.Combine(h264, file), overwrite: true);
        }
    }

    /// <summary>HEVC seeds: small clips of tests/video/corpus/hevc whole: Main, Main 10, 4:4:4, monochrome, slices, and one MP4.</summary>
    public static void WriteHevc(string directory)
    {
        string hevc = Directory.CreateDirectory(Path.Combine(directory, "hevc")).FullName;
        string corpus = Path.Combine("tests", "video", "corpus", "hevc");
        foreach (string file in (ReadOnlySpan<string>)["qp-high.h265", "gray.h265", "crop.h265", "444.h265", "main10.mp4", "slices.h265", "open-gop.h265"])
        {
            File.Copy(Path.Combine(corpus, file), Path.Combine(hevc, file), overwrite: true);
        }
    }

    public static void WriteQuickTimeAudio(string directory)
    {
        // The classic QuickTime sound files of the corpus: as movies for the mp4 targets, and their sound descriptions and first
        // packets for qtaudio.
        string mp4 = Directory.CreateDirectory(Path.Combine(directory, "mp4")).FullName;
        string qtaudio = Directory.CreateDirectory(Path.Combine(directory, "qtaudio")).FullName;
        foreach (string name in (ReadOnlySpan<string>)["ima4-mono", "ima4-classic-stereo-v1", "mace3-mono-v0", "mace3-stereo-v1", "mace6-mono-v1", "mace6-stereo-v0"])
        {
            string path = Path.Combine("tests", "video", "corpus", "quicktime", name + ".mov");
            if (name != "ima4-mono")
            {
                File.Copy(path, Path.Combine(mp4, $"mov-{name}.mov"), overwrite: true);
            }

            using IDemuxer demuxer = MediaFile.OpenDemuxer(path);
            MemoryStream output = new();
            output.Write(demuxer.Tracks[0].CodecPrivate.Span[..36]);
            byte[] length = new byte[4];
            for (int i = 0; i < 4 && demuxer.ReadPacket() is { } packet; i++)
            {
                using (packet)
                {
                    int size = Math.Min(packet.Data.Length, 204);
                    BinaryPrimitives.WriteInt32LittleEndian(length, size);
                    output.Write(length);
                    output.Write(packet.Data.Span[..size]);
                }
            }

            File.WriteAllBytes(Path.Combine(qtaudio, name + ".qta"), output.ToArray());
        }
    }

    public static void Write(string directory)
    {
        string avi = Directory.CreateDirectory(Path.Combine(directory, "avi")).FullName;
        string mkv = Directory.CreateDirectory(Path.Combine(directory, "mkv")).FullName;
        string mjpeg = Directory.CreateDirectory(Path.Combine(directory, "mjpeg")).FullName;
        string y4m = Directory.CreateDirectory(Path.Combine(directory, "y4m")).FullName;
        WriteVp8(directory);
        WriteVp9(directory);
        WriteAv1(directory);
        WriteH264(directory);
        WriteHevc(directory);
        WriteMp4(directory);
        WriteMp3(directory);
        WriteAc3(directory);
        WriteSubtitles(directory);
        WriteBurnIn(directory);
        WriteVobSub(directory);
        WritePgs(directory);
        WriteDvbSub(directory);
        WriteTrim(directory);
        WriteFfv1(directory);
        WriteQuickTime(directory);
        WriteAudioFilters(directory);
        WriteDeinterlace(directory);
        WriteQuickTimeAudio(directory);
        File.WriteAllBytes(Path.Combine(y4m, "420.y4m"), [.. "YUV4MPEG2 W4 H2 F25:1 Ip A1:1 C420jpeg XCOLORRANGE=FULL\n"u8, .. "FRAME\n"u8, .. new byte[12], .. "FRAME\n"u8, .. new byte[12]]);
        File.WriteAllBytes(Path.Combine(y4m, "444p10.y4m"), [.. "YUV4MPEG2 W2 H2 F30000:1001 It A4:3 C444p10\n"u8, .. "FRAME\n"u8, .. new byte[24]]);

        byte[] frame = Jpeg(16, 16, ChromaSubsampling.Subsample420, 50);
        File.WriteAllBytes(Path.Combine(mjpeg, "420.jpg"), frame);
        File.WriteAllBytes(Path.Combine(mjpeg, "422.jpg"), Jpeg(16, 8, ChromaSubsampling.Subsample422, 50));
        File.WriteAllBytes(Path.Combine(mjpeg, "nodht.jpg"), StripDht(frame));
        byte[] avi1 = [0xFF, 0xE0, 0x00, 0x10, (byte)'A', (byte)'V', (byte)'I', (byte)'1', 1, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        byte[] field = Jpeg(16, 8, ChromaSubsampling.Subsample422, 30);
        File.WriteAllBytes(Path.Combine(mjpeg, "fields.jpg"), [.. field[..2], .. avi1, .. field[2..], .. field]);

        VideoTrackInfo video = new() { Number = 1, Kind = TrackKind.Video, CodecId = CodecIds.MotionJpeg, TimeBase = new Rational(1, 25), Width = 16, Height = 16, FrameRate = new Rational(25, 1) };
        AudioTrackInfo audio = new() { Number = 2, Kind = TrackKind.Audio, CodecId = CodecIds.PcmLittleEndian, TimeBase = new Rational(1, 8000), SampleRate = 8000, Channels = 1, BitsPerSample = 16 };
        File.WriteAllBytes(Path.Combine(avi, "mjpeg-pcm.avi"), Mux("avi", [video, audio], frame, 3));
        File.WriteAllBytes(Path.Combine(avi, "mjpeg.avi"), Mux("avi", [video], frame, 2));
        File.WriteAllBytes(Path.Combine(mkv, "mjpeg-pcm.mkv"), Mux("mkv", [video, audio], frame, 3));
        File.WriteAllBytes(Path.Combine(mkv, "mjpeg.mkv"), Mux("mkv", [video], frame, 2));
        File.WriteAllBytes(Path.Combine(mkv, "live.mkv"), Mux("mkv", [video, audio], frame, 2, seekable: false));
        File.WriteAllBytes(Path.Combine(mkv, "metadata.mkv"), Mux("mkv", [video with { Tags = new Dictionary<string, string> { ["ENCODER"] = "x" } }], frame, 1, metadata: new MediaMetadata
        {
            Tags = new Dictionary<string, string> { ["TITLE"] = "t", ["ARTIST"] = "a" },
            Chapters = [new ChapterInfo(MediaTime.Zero, new MediaTime(1, new Rational(1, 25)), "c")],
            Attachments = [new AttachmentInfo("cover.jpg", "image/jpeg", frame)],
        }));
    }

    /// <summary>Video 1.2.0 deinterlace seeds: settings bytes for each mode, rate and layout, then a ramp and noise to fill the planes.</summary>
    public static void WriteDeinterlace(string directory)
    {
        string folder = Directory.CreateDirectory(Path.Combine(directory, "deinterlace")).FullName;
        Random random = new(120);
        for (int seed = 0; seed < 8; seed++)
        {
            byte[] settings = [64, 36, (byte)(seed % 6), (byte)(seed % 4), (byte)(seed & 1), (byte)(seed >> 1), (byte)(seed >> 2), (byte)seed, (byte)(seed % 3), 5, 0xF6, 7, 9, 0, 0, 0];
            byte[] pixels = new byte[4096];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = seed % 2 == 0 ? (byte)(i * 7) : (byte)random.Next(256);
            }

            File.WriteAllBytes(Path.Combine(folder, $"frames{seed}.bin"), [.. settings, .. pixels]);
        }
    }

    /// <summary>V9.1 audio filter seeds: settings bytes over a second of noise, a tone and silence, 16-bit stereo at 8 kHz.</summary>
    public static void WriteAudioFilters(string directory)
    {
        string filters = Directory.CreateDirectory(Path.Combine(directory, "afilters")).FullName;
        Random random = new(91);
        for (int seed = 0; seed < 8; seed++)
        {
            byte[] settings = new byte[24];
            random.NextBytes(settings);
            settings[0] = 0;
            settings[1] = 1;
            byte[] audio = new byte[8000 * 4];
            for (int i = 0; i < audio.Length / 4; i++)
            {
                short value = (seed % 3) switch
                {
                    0 => (short)random.Next(-20000, 20000),
                    1 => (short)(12000 * Math.Sin(2 * Math.PI * 440 * i / 8000.0)),
                    _ => (short)(i is > 3000 and < 5000 ? 8000 * Math.Sin(i * 0.3) : 0),
                };
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(audio.AsSpan(i * 4), value);
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(audio.AsSpan((i * 4) + 2), value);
            }

            File.WriteAllBytes(Path.Combine(filters, $"chain{seed}.bin"), [.. settings, .. audio]);
        }
    }

    /// <summary>
    /// MPEG audio seeds (V5.8): the small corpus files whole (tests/video/corpus/audio/mp3), and frames of two of them cut into
    /// chunks of uneven length for the raw decoder target.
    /// </summary>
    public static void WriteMp3(string directory)
    {
        string mp3 = Directory.CreateDirectory(Path.Combine(directory, "mp3")).FullName;
        string raw = Directory.CreateDirectory(Path.Combine(directory, "mp3raw")).FullName;
        string corpus = Path.Combine("tests", "video", "corpus", "audio", "mp3");
        foreach (string clip in (ReadOnlySpan<string>)["mp3-vbr-joint.mp3", "mp3-mpeg2-mono.mp3", "mp3-mpeg25-8k.mp3", "mp3-id3v1-noxing.mp3",
            "mp3-id3v23-cover-chapters.mp3", "mp2-crc-mono.mp2"])
        {
            File.Copy(Path.Combine(corpus, clip), Path.Combine(mp3, clip), overwrite: true);
        }

        foreach ((string clip, byte flags) in (ReadOnlySpan<(string, byte)>)[("mp3-mpeg2-mono.mp3", 0), ("mp3-vbr-joint.mp3", 3), ("mp2-crc-mono.mp2", 4)])
        {
            using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(corpus, clip));
            List<byte> bytes = [];
            for (int i = 0; i < 6 && demuxer.ReadPacket() is { } packet; i++)
            {
                using (packet)
                {
                    bytes.AddRange(packet.Data.Span);
                }
            }

            MemoryStream output = new();
            output.WriteByte(flags);
            int p = 0;
            for (int k = 0; p < bytes.Count; k++)
            {
                int length = Math.Min(bytes.Count - p, 100 + (k * 337 % 500));
                output.WriteByte((byte)(length >> 8));
                output.WriteByte((byte)length);
                output.Write(bytes.GetRange(p, length).ToArray());
                p += length;
            }

            File.WriteAllBytes(Path.Combine(raw, Path.GetFileNameWithoutExtension(clip) + ".bin"), output.ToArray());
        }
    }

    /// <summary>
    /// AC-3 decoder seeds (V5.9): the first frames of three corpus clips (tests/video/corpus/audio/ac3-decode: stereo with coupling,
    /// 5.1, dual mono), cut into chunks of uneven length, with flag bytes that turn the CRC check off so mutations reach the parser.
    /// </summary>
    public static void WriteAc3(string directory)
    {
        string raw = Directory.CreateDirectory(Path.Combine(directory, "ac3raw")).FullName;
        string corpus = Path.Combine("tests", "video", "corpus", "audio", "ac3-decode");
        foreach ((string clip, byte flags) in (ReadOnlySpan<(string, byte)>)[("stereo-96k-cpl.ac3", 0), ("3-2-lfe-192k-cpl.ac3", 6), ("dual-mono-192k.ac3", 9)])
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(corpus, clip));
            int frame = Egami.Video.Audio.Codecs.Ac3.Ac3Header.FrameSize(bytes[4] >> 6, bytes[4] & 0x3F);
            bytes = bytes[..Math.Min(bytes.Length, 3 * frame)];
            MemoryStream output = new();
            output.WriteByte(flags);
            int p = 0;
            for (int k = 0; p < bytes.Length; k++)
            {
                int length = Math.Min(bytes.Length - p, 150 + (k * 337 % 700));
                output.WriteByte((byte)(length >> 8));
                output.WriteByte((byte)length);
                output.Write(bytes, p, length);
                p += length;
            }

            File.WriteAllBytes(Path.Combine(raw, Path.GetFileNameWithoutExtension(clip) + ".bin"), output.ToArray());
        }
    }

    /// <summary>
    /// MP4 seeds (V4.1): the first packets of corpus clips written by Egami's MP4 writer, two small corpus files whole, and the
    /// moov and first fragment of FFmpeg's and MP4Box's fragmented files.
    /// </summary>
    public static void WriteMp4(string directory)
    {
        string mp4 = Directory.CreateDirectory(Path.Combine(directory, "mp4")).FullName;
        string corpus = Path.Combine("tests", "video", "corpus", "mp4");
        foreach ((string clip, int packets) in (ReadOnlySpan<(string, int)>)[("mp4-vp9-opus.mp4", 4), ("mp4-metadata.mp4", 3), ("mp4-movtext.mp4", 4), ("mov-tmcd.mov", 2),
            ("mp4-editlist-trim.mp4", 6), ("mp4-av1.mp4", 3), ("mp4-hevc.mp4", 2)])
        {
            using IDemuxer demuxer = MediaFile.OpenDemuxer(Path.Combine(corpus, clip));
            MemoryStream output = new();
            using (IMuxer muxer = Mp4Format.Instance.CreateMuxer(output, demuxer.Tracks, demuxer.Info.Metadata, MediaContext.Default, leaveOpen: true))
            {
                for (int i = 0; i < packets * demuxer.Tracks.Count && demuxer.ReadPacket() is { } packet; i++)
                {
                    using (packet)
                    {
                        muxer.WritePacket(packet);
                    }
                }
            }

            File.WriteAllBytes(Path.Combine(mp4, $"{Path.GetFileNameWithoutExtension(clip)}-{packets}.mp4"), output.ToArray());
        }

        foreach (string whole in (ReadOnlySpan<string>)["m4a-aac.m4a", "mp4box-stz2.mp4"])
        {
            File.Copy(Path.Combine(corpus, whole), Path.Combine(mp4, whole), overwrite: true);
        }

        // A compressed movie header and reference movies.
        foreach (string whole in (ReadOnlySpan<string>)["cmov.mov", "rmra.mov", "rmra-fallback.mov"])
        {
            File.Copy(Path.Combine("tests", "video", "corpus", "quicktime", whole), Path.Combine(mp4, whole), overwrite: true);
        }

        foreach (string fragmented in (ReadOnlySpan<string>)["mp4-frag.mp4", "mp4box-frag-mfra.mp4", "mp4-cmaf.mp4"])
        {
            // ftyp, moov and the first moof with its mdat.
            byte[] file = File.ReadAllBytes(Path.Combine(corpus, fragmented));
            int moof = file.AsSpan().IndexOf("moof"u8) - 4;
            int mdat = file.AsSpan(moof).IndexOf("mdat"u8) + moof - 4;
            int end = mdat + System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(mdat));
            File.WriteAllBytes(Path.Combine(mp4, $"{Path.GetFileNameWithoutExtension(fragmented)}-1.mp4"), file[..end]);
        }
    }

    private static byte[] Mux(string format, IReadOnlyList<TrackInfo> tracks, byte[] frame, int count, bool seekable = true, MediaMetadata? metadata = null)
    {
        MemoryStream output = new();
        Stream target = seekable ? output : new UnseekableWriter(output);
        using (IMuxer muxer = MediaFile.CreateMuxer(target, format, tracks, leaveOpen: true, metadata: metadata))
        {
            for (int i = 0; i < count; i++)
            {
                using EncodedPacket video = new(1, frame, new MediaTime(i, new Rational(1, 25))) { IsKeyframe = true };
                muxer.WritePacket(video);
                if (tracks.Count > 1)
                {
                    using EncodedPacket sound = new(2, new byte[640], new MediaTime(i * 320, new Rational(1, 8000))) { IsKeyframe = true };
                    muxer.WritePacket(sound);
                }
            }
        }

        return output.ToArray();
    }

    private static byte[] Jpeg(int width, int height, ChromaSubsampling subsampling, int quality)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Rgb8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = new Rgb8((byte)(x * 16), (byte)(y * 16), (byte)((x ^ y) * 16));
            }
        }

        using MemoryStream output = new();
        raster.Save(output, JpegFormat.Info, new JpegWriterOptions { Quality = quality, Subsampling = subsampling, StripMetadata = true });
        return output.ToArray();
    }

    private static byte[] StripDht(byte[] jpeg)
    {
        List<byte> output = [jpeg[0], jpeg[1]];
        int position = 2;
        while (position + 4 <= jpeg.Length && jpeg[position] == 0xFF && jpeg[position + 1] != 0xDA)
        {
            int length = (jpeg[position + 2] << 8) | jpeg[position + 3];
            if (jpeg[position + 1] != 0xC4)
            {
                output.AddRange(jpeg.AsSpan(position, 2 + length));
            }

            position += 2 + length;
        }

        output.AddRange(jpeg.AsSpan(position));
        return [.. output];
    }

    internal sealed class UnseekableWriter(Stream inner) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}
