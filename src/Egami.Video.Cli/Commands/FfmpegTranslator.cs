using System.Globalization;
using System.Text;

using Egami.Video.Cli.Host;

namespace Egami.Video.Cli.Commands;

/// <summary>Maps a parsed ffmpeg line onto egami-video command lines: the job each documented ffmpeg form does.</summary>
internal static class FfmpegTranslator
{
    internal static bool IsImage(string extension) => ImageExtensions.Contains(extension);

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tif", ".tiff", ".avif", ".jxl", ".qoi", ".tga", ".ppm", ".pgm", ".pam"];

    private static readonly string[] AudioExtensions = [".wav", ".flac", ".w64", ".oga", ".opus"];

    /// <summary>Audio files that also hold compressed audio: an audio job unless the line copies the audio (-c:a copy).</summary>
    private static readonly string[] CopyableAudioExtensions = [".aiff", ".aif", ".aifc", ".caf", ".m4a", ".aac"];

    /// <summary>
    /// Video files whose default audio codec egami-video encodes, as FFmpeg picks it: AAC for MP4 and MOV, Opus for WebM. With no
    /// codec options, a line to one of them encodes the input's audio in it (and copies the video), as FFmpeg encodes the audio.
    /// </summary>
    private static readonly string[] EncodedAudioVideoExtensions = [".mp4", ".mov", ".webm"];

    /// <summary>The native command lines for an ffmpeg line, in the order they run; <paramref name="explain"/> skips the check that the output is new.</summary>
    public static IReadOnlyList<string[]> Translate(FfmpegLine line, VideoSession session, bool explain = false)
    {
        string? fragment = Fragment(line);
        IReadOnlyList<string[]> commands = TranslateJob(line, session, explain);
        if (line.Timecode is { } timecode)
        {
            // -timecode adds a QuickTime timecode track: an option of the commands that write a .mov of their own.
            if (commands is not [[("remux" or "encode" or "metadata"), ..] written])
            {
                throw FfmpegMode.Unsupported("-timecode", why: "egami-video writes a timecode track with a stream copy (-c copy), -metadata or an encode of images to .mov");
            }

            commands = [[.. written, "--timecode", timecode]];
        }

        if (fragment is null)
        {
            return commands;
        }

        // Fragmented MP4 is an option of the commands that write an MP4 of their own: remux (stream copy) and encode.
        if (commands is not [[("remux" or "encode"), ..] job] || System.IO.Path.GetExtension(Path(line.Output!)).ToLowerInvariant() is not (".mp4" or ".m4v" or ".mov" or ".m4a") && OutputFormat(line.Format, line.Output!) is not ("mp4" or "mov"))
        {
            throw FfmpegMode.Unsupported(line.FragmentDuration is not null ? "-frag_duration" : "-movflags frag_keyframe", why: "egami-video fragments the MP4 that a stream copy (-c copy) or an encode of images writes");
        }

        return [[.. job, fragment]];
    }

    /// <summary>
    /// The <c>--fragment</c> word for <c>-movflags</c>, or <see langword="null"/> for a flat file. ffmpeg starts a fragment at
    /// every video keyframe for frag_keyframe, and for empty_moov alone too; default_base_moof is how egami-video always writes
    /// them, and faststart (moov first) is its default for flat MP4. -frag_duration goes only with frag_keyframe, whose cuts
    /// come first when keyframes are closer than it: on its own ffmpeg cuts between keyframes, which egami-video does not.
    /// </summary>
    private static string? Fragment(FfmpegLine line)
    {
        bool fragmented = false, keyframes = false;
        foreach (string flag in line.MovFlags)
        {
            switch (flag)
            {
                case "faststart" or "default_base_moof": break;
                case "frag_keyframe": fragmented = keyframes = true; break;
                case "empty_moov": fragmented = true; break;
                default: throw FfmpegMode.Unsupported($"-movflags {flag}", why: "faststart, frag_keyframe, empty_moov and default_base_moof are");
            }
        }

        if (line.FragmentDuration is { } micros)
        {
            if (!long.TryParse(micros, NumberStyles.None, CultureInfo.InvariantCulture, out long value) || value <= 0)
            {
                throw new UsageException($"-frag_duration '{micros}' must be a whole number of microseconds above 0, such as 2000000.");
            }

            if (!keyframes)
            {
                throw FfmpegMode.Unsupported("-frag_duration", why: "without -movflags frag_keyframe ffmpeg cuts fragments between keyframes; egami-video starts them at video keyframes (egami-video remux --fragment=2s)");
            }
        }

        return fragmented ? "--fragment=keyframe" : null;
    }

    private static IReadOnlyList<string[]> TranslateJob(FfmpegLine line, VideoSession session, bool explain)
    {
        string output = Path(line.Output!);
        string extension = System.IO.Path.GetExtension(output).ToLowerInvariant();
        FfmpegInput first = line.Inputs[0];
        string input = Path(first.Path);
        List<string> common = [];
        if (line.Progress is { } progress)
        {
            common.AddRange(["--progress", progress is "pipe:1" or "pipe:" or "-" ? "-" : progress]);
        }

        if (!explain && line.Format != "null")
        {
            CheckOverwrite(line, session, output);
        }
        string? format = OutputFormat(line.Format, output);
        List<string> outputWords = ["-o", output];
        if (format is not null && format is not ("image2" or "framemd5" or "framehash" or "null" or "segment" or "gif" or "apng" or "hls"))
        {
            outputWords.AddRange(["--format", format]);
        }

        // Test sources: -f lavfi -i testsrc2, smptebars, color, sine, anullsrc or anoisesrc.
        if (line.Inputs.Any(i => i.Format == "lavfi"))
        {
            return [Generate(line, outputWords, common)];
        }

        // Subtitle burn-in: -vf subtitles=subs.srt or ass=subs.ass, with a deinterlace filter at most.
        if (FfmpegBurnIn.Wants(line))
        {
            return [FfmpegBurnIn.Translate(line, session, input, outputWords, common)];
        }

        // Picture subtitles burnt in: -filter_complex "[0:v][0:s]overlay".
        if (FfmpegBurnIn.WantsOverlay(line))
        {
            return [FfmpegBurnIn.TranslateOverlay(line, session, [.. line.Inputs.Select(i => Path(i.Path))], outputWords, common)];
        }

        // Pictures of the sound: -lavfi showwavespic or showspectrumpic to one picture.
        if (line.ComplexFilter is { } picture && SplitChain(picture) is [var only] && only.Split('=')[0].Trim() is "showwavespic" or "showspectrumpic")
        {
            return [AudioPicture(line, only, input, output, common)];
        }

        // Detection filters to the null muxer: analyze, printing what the filters log.
        if (line.Format == "null" && line.ComplexFilter is null && (line.VideoFilter ?? line.AudioFilter) is not null)
        {
            return [Detect(line, first, input, common)];
        }

        // V9.1's audio filters: egami-video audio with --af, which parses the same chain.
        string? filtered = null;
        if (line.AudioFilter is { } audioFilter)
        {
            string firstName = SplitChain(audioFilter)[0].Split('=')[0].Trim();
            if (!SplitChain(audioFilter).All(f => AudioFilterPlan.Names.Contains(f.Split('=')[0].Trim())))
            {
                string unknown = SplitChain(audioFilter).Select(f => f.Split('=')[0].Trim()).First(n => !AudioFilterPlan.Names.Contains(n));
                throw FfmpegMode.Unsupported($"-af {unknown}", why: $"-af takes {string.Join(", ", AudioFilterPlan.Names)}, and to -f null the detection filters {string.Join(", ", AudioDetections)}");
            }

            if (line.VideoFilter is not null || line.ComplexFilter is not null)
            {
                throw FfmpegMode.Unsupported($"-af {firstName} with -vf or -filter_complex", why: "egami-video filters the sound alone, copying the picture");
            }

            if ((line.Codecs.TryGetValue("a", out string? copy) ? copy : line.Codecs.GetValueOrDefault(string.Empty)) == "copy")
            {
                throw new UsageException("-af filters the sound, which -c:a copy keeps as it is; drop one of them.");
            }

            new AudioFilterPlan().AddChain(audioFilter, "-af");
            filtered = audioFilter;
        }

        // Quality checks: -lavfi psnr or ssim between two inputs, to the null muxer.
        if (line.ComplexFilter is { } complex)
        {
            string[] names = [.. complex.Split(',', ';').Select(f => f.Split('=')[0].Trim())];
            if (line.Inputs.Count != 2 || names.Any(n => n is not ("psnr" or "ssim")))
            {
                throw FfmpegMode.Unsupported($"-lavfi {complex}", why: "only psnr and ssim between two inputs are");
            }

            // ffmpeg's psnr and ssim filters take the distorted clip first and the reference second.
            return [["compare", Path(line.Inputs[1].Path), Path(line.Inputs[0].Path), "--metric", string.Join(',', names), .. common]];
        }

        if (line.Format is "framemd5" or "framehash")
        {
            List<string> hash = ["hash", input, "--algorithm", line.Format == "framemd5" ? "md5" : "sha256", .. Streams(line), .. common];
            if (line.Codecs.TryGetValue(string.Empty, out string? codec) && codec == "copy")
            {
                hash.Add("--packets");
            }

            return [[.. hash, .. output == "-" ? [] : (string[])["-o", output]]];
        }

        if (first.Format == "concat")
        {
            RequireCopy(line, "concat");
            return [["concat", .. ConcatList(session, first.Path), .. outputWords, .. common]];
        }

        if (line.Format == "hls" || (line.Format is null && output.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)))
        {
            return [Hls(line, session, input, output, common)];
        }

        if (line.Hls.Count > 0)
        {
            throw new UsageException($"ffmpeg option {line.Hls.Keys.First()} goes with -f hls.");
        }

        if (line.Format == "segment")
        {
            RequireCopy(line, "the segment muxer");
            List<string> segment = ["segment", input, "-o", Pattern(output, "part"), .. Streams(line), .. common];
            if (line.SegmentTime is { } every)
            {
                segment.AddRange(["--every", every]);
            }
            else if (line.SegmentTimes is { } times)
            {
                segment.AddRange(["--at", times]);
            }
            else
            {
                throw new UsageException("ffmpeg -f segment needs -segment_time or -segment_times.");
            }

            return [[.. segment]];
        }

        List<string> deinterlace = TakeDeinterlace(line, session);
        bool imagesIn = first.Format is "image2" || first.Path.Contains('%', StringComparison.Ordinal) || ImageExtensions.Contains(System.IO.Path.GetExtension(first.Path).ToLowerInvariant());
        if (imagesIn || first.Format == "yuv4mpegpipe")
        {
            List<string> encode = ["encode", .. line.Inputs.Select(i => Pattern(Path(i.Path), "frame")), .. outputWords, .. common];
            if ((first.FrameRate ?? line.Rate) is { } rate)
            {
                encode.AddRange(["--rate", rate]);
            }

            if (line.Codecs.TryGetValue("v", out string? codec) || line.Codecs.TryGetValue(string.Empty, out codec))
            {
                encode.AddRange(["--codec", VideoCodec(codec)]);
            }

            if (line.Quality is { } quality)
            {
                encode.AddRange(["--quality", QualityFromQscale(quality)]);
            }

            if (line.Size is { } size)
            {
                encode.AddRange(["--size", size]);
            }

            if (line.VideoFilter is not null)
            {
                throw FfmpegMode.Unsupported($"-vf {line.VideoFilter}", why: "egami-video encode takes no filters but yadif and bwdif; resize with -s");
            }

            if (deinterlace.Count > 0 && imagesIn)
            {
                throw FfmpegMode.Unsupported("-vf yadif with images", why: "egami-video deinterlaces a video's frames");
            }

            return [[.. encode, .. deinterlace]];
        }

        if (line.Inputs.Count > 1)
        {
            return deinterlace.Count > 0
                ? throw FfmpegMode.Unsupported("-vf yadif with several inputs", why: "egami-video's editing commands take --deinterlace themselves")
                : [Embed(line, outputWords, common)];
        }

        List<string> steps = Filters(line.VideoFilter, out string? fps, out string? special);
        if (deinterlace.Count > 0 && special is not null)
        {
            throw FfmpegMode.Unsupported($"-vf yadif with {special.Split('|')[0]}", why: "thumbnail, select and tile run on their own");
        }

        if (special is not null)
        {
            string[] parts = special.Split('|');
            return parts[0] switch
            {
                "thumbnail" => [["thumbnail", input, "-o", output, .. common]],
                "scenes" => [["scenes", input, "--method", "content", "--threshold", parts[1], "-o", Pattern(output, "scene"), .. common]],
                _ => [["sheet", input, "-o", output, "--grid", parts[1], .. common]],
            };
        }

        if (extension is ".gif" or ".apng" || (extension == ".webp" && !line.Codecs.ContainsKey("v")))
        {
            if (deinterlace.Count > 0)
            {
                throw FfmpegMode.Unsupported("-vf yadif to an animation", why: "egami-video deinterlaces into video and images");
            }

            List<string> animate = ["animate", input, "-o", output, .. Range(line, first, durations: false), .. common];
            if ((fps ?? line.Rate) is { } rate)
            {
                animate.AddRange(["--rate", rate]);
            }

            if (steps is ["resize", var size])
            {
                animate.AddRange(["--size", size]);
            }
            else if (steps.Count > 0)
            {
                throw FfmpegMode.Unsupported($"-vf {line.VideoFilter}", why: "with an animation only scale and fps are");
            }

            return [[.. animate]];
        }

        if (ImageExtensions.Contains(extension) || line.Format == "image2" || output.Contains('%', StringComparison.Ordinal))
        {
            return [[.. Frames(line, first, input, output, steps, fps, common), .. deinterlace]];
        }

        bool copiesAudio = (line.Codecs.TryGetValue("a", out string? audioCopy) ? audioCopy : line.Codecs.GetValueOrDefault(string.Empty)) == "copy";
        bool audioJob = filtered is not null || AudioExtensions.Contains(extension) || (CopyableAudioExtensions.Contains(extension) && !copiesAudio) || line.NoVideo || line.SampleRate is not null || line.Channels is not null || line.SampleFormat is not null
            || line.AudioBitrate is not null || line.AudioQuality is not null
            || (line.Codecs.TryGetValue("a", out string? audioCodec) && audioCodec != "copy");
        if (copiesAudio && line.NoVideo && filtered is null && deinterlace.Count == 0 && steps.Count == 0 && line.SampleRate is null && line.Channels is null
            && line.SampleFormat is null && line.AudioBitrate is null && line.AudioQuality is null)
        {
            // -vn -c:a copy: the audio packets go into the new file unchanged, as ffmpeg copies them.
            string[] audioTracks = line.Maps.Count == 0 ? ["--track", "a"] : [];
            bool cutAudio = (line.Start ?? first.Start ?? line.To ?? first.To ?? line.Duration ?? first.Duration) is not null;
            return cutAudio
                ? [["trim", input, .. outputWords, .. Range(line, first), .. Streams(line), .. audioTracks, .. common]]
                : [["remux", input, .. outputWords, .. Streams(line), .. audioTracks, .. common]];
        }

        bool keepsVideo = steps.Count == 0 && deinterlace.Count == 0 && line.Size is null && line.Quality is null
            && (!line.Codecs.TryGetValue("v", out string? videoChoice) || videoChoice == "copy");
        if (!audioJob && !copiesAudio && !line.NoAudio && line.Maps.Count == 0 && keepsVideo && EncodedAudioVideoExtensions.Contains(extension) && HasAudio(first.Path, session))
        {
            // FFmpeg encodes the audio in the container's default codec; egami-video does too, and copies the video.
            audioJob = true;
            if (!CopiesVideo(line))
            {
                session.Warn("the video is copied as -c:v copy would; ffmpeg would encode it again.");
            }
        }

        if (audioJob && deinterlace.Count == 0)
        {
            List<string> audio = ["audio", input, .. outputWords, .. Streams(line), .. common];
            if (line.Codecs.TryGetValue("a", out string? codec) && codec != "copy")
            {
                audio.AddRange(["--codec", AudioCodec(codec)]);
            }

            if (line.SampleRate is { } sampleRate)
            {
                audio.AddRange(["--rate", sampleRate]);
            }

            if (line.AudioBitrate is { } bitrate)
            {
                audio.AddRange(["--bitrate", bitrate]);
            }

            if (line.AudioQuality is { } audioQuality)
            {
                audio.AddRange(["--quality", AacQuality(audioQuality, line.Codecs.GetValueOrDefault("a") == "libfdk_aac")]);
            }

            if (line.Channels is { } channels)
            {
                audio.AddRange(["--channels", channels]);
            }

            if (line.SampleFormat is { } sampleFormat)
            {
                audio.AddRange(["--sample-format", SampleFormat(sampleFormat)]);
            }

            if (line.NoVideo)
            {
                audio.Add("--no-video");
            }

            if (filtered is not null)
            {
                audio.AddRange(["--af", filtered]);
            }

            return [[.. audio]];
        }

        if (steps.Count > 0 || deinterlace.Count > 0 || (line.Codecs.TryGetValue("v", out string? videoCodec) && videoCodec != "copy") || line.Size is not null || line.Quality is not null)
        {
            List<string> run = ["run", input, .. deinterlace, .. steps];
            if (line.Size is { } size)
            {
                run.AddRange([.. steps.Count > 0 ? (string[])["+"] : [], "resize", size + "!"]);
            }

            run.AddRange(outputWords);
            if (line.Codecs.TryGetValue("v", out string? codec) && codec != "copy")
            {
                run.AddRange(["--codec", VideoCodec(codec)]);
            }

            if (line.Quality is { } quality)
            {
                run.AddRange(["--quality", QualityFromQscale(quality)]);
            }

            return [[.. run, .. common]];
        }

        if (line.Rate is not null)
        {
            RequireCopy(line, "-r without filters");
            return [["timestamps", input, .. outputWords, "--rate", line.Rate, .. Streams(line), .. common]];
        }

        if (first.Offset is { } offset)
        {
            RequireCopy(line, "-itsoffset");
            return [["timestamps", input, .. outputWords, "--shift", offset, .. Streams(line), .. common]];
        }

        bool cut = (line.Start ?? first.Start ?? line.To ?? first.To ?? line.Duration ?? first.Duration) is not null;
        if (line.Metadata.Count > 0 || line.MapMetadata is not null || line.MapChapters is not null)
        {
            if (cut || line.Maps.Count > 0)
            {
                throw FfmpegMode.Unsupported("-metadata with a cut or -map", why: "egami-video changes tags in a copy of its own; cut first, then run 'egami-video metadata'");
            }

            RequireCopy(line, "-metadata");
            List<string> metadata = ["metadata", input, .. outputWords, .. common];
            foreach (string pair in line.Metadata)
            {
                metadata.AddRange(pair.EndsWith('=') ? ["--remove", pair[..^1]] : ["--set", pair]);
            }

            if (line.MapMetadata == "-1")
            {
                metadata.Add("--clear");
            }
            else if (line.MapMetadata is { } source && source != "0")
            {
                throw FfmpegMode.Unsupported($"-map_metadata {source}", why: "only 0 (keep) and -1 (drop) are");
            }

            if (line.MapChapters is { } chapters && chapters != "0")
            {
                throw FfmpegMode.Unsupported($"-map_chapters {chapters}", why: "chapters are kept; only 0 is");
            }

            return [[.. metadata]];
        }

        if (cut && !CopiesVideo(line))
        {
            // ffmpeg encodes the cut again, starting on the exact frame: smart cut does too, encoding only up to the next keyframe.
            RequireCopy(line, "a cut without filters");
            return [["trim", input, .. outputWords, .. Range(line, first), .. Streams(line), "--smart", .. common]];
        }

        CopyOnly(line, session);
        return cut
            ? [["trim", input, .. outputWords, .. Range(line, first), .. Streams(line), .. common]]
            : [["remux", input, .. outputWords, .. Streams(line), .. common]];
    }

    /// <summary>
    /// Takes yadif and bwdif out of the <c>-vf</c> chain and returns the deinterlace options they ask for (empty for none): both
    /// run as the adaptive deinterlacer. mode gives the rate (send_frame or send_field; the nospatial modes keep the spatial
    /// check), parity the field order (auto takes the frames' and the track's) and deint the frames (all or interlaced). bwdif's
    /// own refinements, a cubic spatial guess and blending where fields differ, are not implemented.
    /// </summary>
    internal static List<string> TakeDeinterlace(FfmpegLine line, VideoSession session)
    {
        List<string> words = [];
        if (line.VideoFilter is not { } chain)
        {
            return words;
        }

        List<string> rest = [];
        foreach (string filter in SplitChain(chain))
        {
            int equals = filter.IndexOf('=', StringComparison.Ordinal);
            string name = (equals < 0 ? filter : filter[..equals]).Trim();
            if (name is not ("yadif" or "bwdif"))
            {
                rest.Add(filter);
                continue;
            }

            if (words.Count > 0)
            {
                throw FfmpegMode.Unsupported($"-vf {chain}", why: "one deinterlace filter is");
            }

            string[] options = equals < 0 ? [] : Positional(filter[(equals + 1)..].Trim(), ["mode", "parity", "deint"]);
            string mode = options.Length > 0 && options[0].Length > 0 ? options[0] : name == "bwdif" ? "send_field" : "send_frame";
            string rate = mode switch
            {
                "0" or "send_frame" or "2" or "send_frame_nospatial" => "frame",
                "1" or "send_field" or "3" or "send_field_nospatial" => "field",
                _ => throw FfmpegMode.Unsupported($"{name} mode={mode}", why: "send_frame and send_field are"),
            };
            words.AddRange([Deinterlacing.Mode, "adaptive", Deinterlacing.Rate, rate]);
            string parity = options.Length > 1 ? options[1] : string.Empty;
            if (parity is not ("" or "-1" or "auto"))
            {
                words.AddRange([Deinterlacing.Order, parity switch
                {
                    "0" or "tff" => "tff",
                    "1" or "bff" => "bff",
                    _ => throw FfmpegMode.Unsupported($"{name} parity={parity}", why: "auto, tff and bff are"),
                }]);
            }

            string deint = options.Length > 2 ? options[2] : string.Empty;
            words.AddRange([Deinterlacing.Frames, deint switch
            {
                "" or "0" or "all" => "all",
                "1" or "interlaced" => "flagged",
                _ => throw FfmpegMode.Unsupported($"{name} deint={deint}", why: "all and interlaced are"),
            }]);
            if (name == "bwdif")
            {
                session.Warn("bwdif runs as egami-video's adaptive deinterlacer; its cubic interpolation and blending are not implemented.");
            }
        }

        line.VideoFilter = rest.Count > 0 ? string.Join(',', rest) : null;
        return words;
    }

    /// <summary>
    /// The steps of a <c>-vf</c> chain as egami run's words, the frame rate an <c>fps</c> filter asks for, and a filter that is a
    /// command of its own: thumbnail, select for scenes (<c>scenes|0.4</c>), tile for a contact sheet (<c>tile|4x4</c>).
    /// </summary>
    internal static List<string> Filters(string? chain, out string? fps, out string? special)
    {
        fps = null;
        special = null;
        List<string> steps = [];
        if (chain is null)
        {
            return steps;
        }

        foreach (string filter in SplitChain(chain))
        {
            int equals = filter.IndexOf('=', StringComparison.Ordinal);
            string name = (equals < 0 ? filter : filter[..equals]).Trim();
            string value = equals < 0 ? string.Empty : filter[(equals + 1)..].Trim();
            List<string> step = [];
            switch (name)
            {
                case "scale":
                    step.AddRange(["resize", ScaleSize(value)]);
                    break;
                case "crop":
                    string[] crop = Positional(value, ["w", "h", "x", "y"]);
                    if (crop.Length < 4 || crop[2].Length == 0 || crop[3].Length == 0)
                    {
                        throw FfmpegMode.Unsupported($"crop={value}", why: "give w:h:x:y as numbers");
                    }

                    step.AddRange(["crop", Whole(crop[2], "crop"), Whole(crop[3], "crop"), Whole(crop[0], "crop"), Whole(crop[1], "crop")]);
                    break;
                case "pad":
                    string[] pad = Positional(value, ["w", "h", "x", "y", "color"]);
                    if (pad.Length > 2 && pad[2] is not ("(ow-iw)/2" or "-1" or ""))
                    {
                        throw FfmpegMode.Unsupported($"pad={value}", why: "only a centred pad ((ow-iw)/2) is");
                    }

                    step.AddRange(["pad", Whole(pad[0], "pad"), Whole(pad[1], "pad")]);
                    if (pad.Length > 4 && pad[4].Length > 0)
                    {
                        step.AddRange(["--background", pad[4]]);
                    }

                    break;
                case "transpose":
                    step.AddRange(value.Replace("dir=", string.Empty, StringComparison.Ordinal) switch
                    {
                        "1" or "clock" => ["rotate", "90"],
                        "2" or "cclock" => ["rotate", "270"],
                        "0" or "cclock_flip" => ["rotate", "270", "+", "flip", "vertical"],
                        "3" or "clock_flip" => ["rotate", "90", "+", "flip", "vertical"],
                        _ => throw FfmpegMode.Unsupported($"transpose={value}"),
                    });
                    break;
                case "hflip":
                    step.AddRange(["flip", "horizontal"]);
                    break;
                case "vflip":
                    step.AddRange(["flip", "vertical"]);
                    break;
                case "fps":
                    fps = value.Replace("fps=", string.Empty, StringComparison.Ordinal);
                    break;
                case "thumbnail":
                    special = "thumbnail";
                    break;
                case "select" when value.Replace(" ", string.Empty, StringComparison.Ordinal) is var expression && expression.Contains("scene", StringComparison.Ordinal):
                    string threshold = new([.. expression.SkipWhile(c => c != ',').Skip(1).TakeWhile(c => char.IsDigit(c) || c == '.')]);
                    special = "scenes|" + (threshold.Length > 0 ? threshold : "0.4");
                    break;
                case "tile":
                    special = "tile|" + value.Split(':')[0].Replace("layout=", string.Empty, StringComparison.Ordinal);
                    break;
                default:
                    throw FfmpegMode.Unsupported($"-vf {name}", why: "the filters taken are scale, crop, pad, transpose, hflip, vflip, fps, thumbnail, select (scene) and tile");
            }

            if (step.Count > 0)
            {
                if (steps.Count > 0)
                {
                    steps.Add("+");
                }

                steps.AddRange(step);
            }
        }

        return special is not null && steps.Count > 0
            ? throw FfmpegMode.Unsupported($"-vf {chain}", why: "thumbnail, select and tile run on their own, without other filters")
            : steps;
    }

    private static readonly string[] VideoDetections = ["blackdetect", "freezedetect", "cropdetect", "idet", "signalstats", "blurdetect", "blockdetect"];

    private static readonly string[] AudioDetections = ["silencedetect", "volumedetect", "astats", "ebur128"];

    /// <summary>
    /// <c>-vf</c> and <c>-af</c> detection filters with <c>-f null</c>: <c>analyze</c> with the matching detectors and settings, and
    /// <c>--ffmpeg-log</c> so that it prints what the filters log.
    /// </summary>
    private static string[] Detect(FfmpegLine line, FfmpegInput first, string input, List<string> common)
    {
        List<string> detectors = [], shapes = [], settings = [];
        foreach ((string? chain, string flag, string[] taken) in new[] { (line.VideoFilter, "-vf", VideoDetections), (line.AudioFilter, "-af", AudioDetections) })
        {
            foreach (string filter in chain is null ? [] : SplitChain(chain))
            {
                int equals = filter.IndexOf('=', StringComparison.Ordinal);
                string name = (equals < 0 ? filter : filter[..equals]).Trim();
                string value = equals < 0 ? string.Empty : filter[(equals + 1)..].Trim();
                if (!taken.Contains(name))
                {
                    throw FfmpegMode.Unsupported($"{flag} {name}", why: $"with -f null, {flag} takes the detection filters {string.Join(", ", taken)}");
                }

                Dictionary<string, string> options = Named(name, value, name switch
                {
                    "blackdetect" => ["d", "black_min_duration", "pic_th", "picture_black_ratio_th", "pix_th", "pixel_black_th"],
                    "freezedetect" => ["n", "noise", "d", "duration"],
                    "cropdetect" => ["limit", "round", "skip"],
                    "silencedetect" => ["n", "noise", "d", "duration", "m", "mono"],
                    "ebur128" => ["peak"],
                    _ => [],
                });
                string? Get(string shortName, string longName) => options.GetValueOrDefault(shortName) ?? options.GetValueOrDefault(longName);
                void Set(string option, string? text)
                {
                    if (text is not null)
                    {
                        settings.AddRange([option, text]);
                    }
                }

                switch (name)
                {
                    case "blackdetect":
                        detectors.Add("black");
                        Set("--black-min", Get("d", "black_min_duration"));
                        Set("--black-ratio", Get("pic_th", "picture_black_ratio_th"));
                        Set("--black-pixel", Get("pix_th", "pixel_black_th"));
                        break;
                    case "freezedetect":
                        detectors.Add("freeze");
                        Set("--freeze-noise", Get("n", "noise"));
                        Set("--freeze-min", Get("d", "duration"));
                        break;
                    case "cropdetect":
                        detectors.Add("crop");
                        Set("--crop-limit", Get("limit", "limit"));
                        // ffmpeg rounds the size to 16 by default (its documentation), analyze to 2.
                        Set("--crop-round", Get("round", "round") ?? "16");
                        Set("--crop-skip", Get("skip", "skip"));
                        break;
                    case "idet":
                        detectors.Add("interlace");
                        break;
                    case "signalstats":
                        detectors.Add("signal");
                        break;
                    case "blurdetect":
                        detectors.Add("blur");
                        break;
                    case "blockdetect":
                        detectors.Add("blockiness");
                        break;
                    case "silencedetect":
                        detectors.Add("silence");
                        Set("--silence-noise", Get("n", "noise"));
                        Set("--silence-min", Get("d", "duration"));
                        if (Get("m", "mono") is { } mono)
                        {
                            if (mono is "1" or "true")
                            {
                                settings.Add("--silence-per-channel");
                            }
                            else if (mono is not ("0" or "false"))
                            {
                                throw FfmpegMode.Unsupported($"silencedetect mono={mono}", why: "give 0 or 1");
                            }
                        }

                        break;
                    case "volumedetect" or "astats":
                        detectors.Add("levels");
                        break;
                    default:
                        // ebur128 always reports the sample and true peaks, so peak= changes nothing.
                        detectors.Add("loudness");
                        break;
                }

                shapes.Add(name);
            }
        }

        List<string> words = ["analyze", input, "--detect", string.Join(',', detectors.Distinct()), .. settings];
        if ((first.Start ?? line.Start) is { } start)
        {
            words.AddRange(["--start", start]);
        }

        if ((first.To ?? line.To) is not null)
        {
            throw FfmpegMode.Unsupported("-to with detection filters", why: "give -t, the length to look at");
        }

        if ((first.Duration ?? line.Duration) is { } duration)
        {
            words.AddRange(["--duration", duration]);
        }

        return [.. words, .. Tracks(line), "--ffmpeg-log", string.Join(',', shapes), .. common];
    }

    /// <summary>A filter's options, given as name=value pairs from <paramref name="names"/>; positional values are refused.</summary>
    private static Dictionary<string, string> Named(string filter, string value, string[] names)
    {
        Dictionary<string, string> options = new(StringComparer.Ordinal);
        foreach (string part in value.Length == 0 ? [] : value.Split(':'))
        {
            int equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw FfmpegMode.Unsupported($"{filter}={value}", why: "give each option as name=value");
            }

            string name = part[..equals].Trim();
            if (!names.Contains(name))
            {
                throw FfmpegMode.Unsupported($"{filter} option {name}", why: names.Length == 0 ? $"{filter} takes no options here" : $"{filter} takes {string.Join(", ", names)}");
            }

            options[name] = part[(equals + 1)..].Trim();
        }

        return options;
    }

    /// <summary><c>-f lavfi</c> test sources: <c>generate</c>, with a picture source and up to one sound source.</summary>
    private static string[] Generate(FfmpegLine line, List<string> outputWords, List<string> common)
    {
        if (line.Inputs.Any(i => i.Format != "lavfi") || line.Inputs.Count > 2)
        {
            throw FfmpegMode.Unsupported("-f lavfi with other inputs", why: "egami-video generate makes one picture source and one sound source");
        }

        if (line.VideoFilter is not null || line.AudioFilter is not null || line.ComplexFilter is not null)
        {
            throw FfmpegMode.Unsupported("filters on -f lavfi sources", why: "egami-video generate writes the source as it is");
        }

        string? picture = null, sound = null;
        List<string> words = [];
        string? duration = null;
        foreach (FfmpegInput source in line.Inputs)
        {
            int equals = source.Path.IndexOf('=', StringComparison.Ordinal);
            string name = (equals < 0 ? source.Path : source.Path[..equals]).Trim();
            string value = equals < 0 ? string.Empty : source.Path[(equals + 1)..].Trim();
            bool isPicture = name is "testsrc" or "testsrc2" or "smptebars" or "smptehdbars" or "color";
            bool isSound = name is "sine" or "anullsrc" or "anoisesrc";
            if (!isPicture && !isSound)
            {
                throw FfmpegMode.Unsupported($"-f lavfi -i {name}", why: "the sources taken are testsrc, testsrc2, smptebars, smptehdbars, color, sine, anullsrc and anoisesrc");
            }

            if ((isPicture ? picture : sound) is not null)
            {
                throw FfmpegMode.Unsupported($"-f lavfi -i {name}", why: "egami-video generate makes one picture source and one sound source");
            }

            Dictionary<string, string> options = Named(name, value, name switch
            {
                "testsrc" or "testsrc2" or "smptebars" or "smptehdbars" => ["s", "size", "r", "rate", "d", "duration"],
                "color" => ["c", "color", "s", "size", "r", "rate", "d", "duration"],
                "sine" => ["f", "frequency", "r", "sample_rate", "d", "duration"],
                "anullsrc" => ["r", "sample_rate", "cl", "channel_layout"],
                _ => ["c", "color", "colour", "r", "sample_rate", "d", "duration"],
            });
            string? Get(params string[] keys) => keys.Select(options.GetValueOrDefault).FirstOrDefault(v => v is not null);
            duration ??= Get("d", "duration") ?? source.Duration;
            if (source.Start is not null || source.To is not null)
            {
                throw FfmpegMode.Unsupported("-ss or -to on a -f lavfi source", why: "give its length with -t or d=");
            }

            if (isPicture)
            {
                picture = name switch
                {
                    "testsrc" or "testsrc2" => "pattern",
                    "color" => "solid",
                    _ => "bars",
                };
                if (name is "smptebars" or "smptehdbars")
                {
                    words.AddRange(["--bars", name == "smptebars" ? "sd" : "hd"]);
                }

                if (Get("c", "color") is { } color)
                {
                    words.AddRange(["--color", Color(color)]);
                }

                if ((Get("s", "size") ?? line.Size) is { } size)
                {
                    words.AddRange(["--size", size]);
                }

                if ((Get("r", "rate") ?? source.FrameRate ?? line.Rate) is { } rate)
                {
                    words.AddRange(["--rate", rate]);
                }
            }
            else
            {
                sound = name switch
                {
                    "sine" => "sine",
                    "anullsrc" => "silence",
                    _ => "noise",
                };
                if (Get("f", "frequency") is { } frequency)
                {
                    words.AddRange(["--frequency", frequency]);
                }

                if (Get("c", "color", "colour") is { } noise)
                {
                    words.AddRange(["--noise", noise is "white" or "pink" ? noise : throw FfmpegMode.Unsupported($"anoisesrc color={noise}", why: "only white and pink noise are")]);
                }

                if ((Get("r", "sample_rate") ?? line.SampleRate) is { } sampleRate)
                {
                    words.AddRange(["--sample-rate", sampleRate]);
                }

                if ((Get("cl", "channel_layout") ?? line.Channels) is { } layout)
                {
                    words.AddRange(["--channels", layout]);
                }
            }
        }

        duration ??= line.Duration ?? throw new UsageException("ffmpeg's -f lavfi sources run until stopped: give the length with -t or d=.");
        if (picture is not null && sound is not null)
        {
            words.AddRange(["--audio", sound]);
        }

        if (line.Codecs.TryGetValue("v", out string? videoCodec) && videoCodec != "copy")
        {
            words.AddRange(["--codec", VideoCodec(videoCodec)]);
        }

        if (line.Codecs.TryGetValue("a", out string? audioCodec) && audioCodec != "copy")
        {
            words.AddRange(["--audio-codec", AudioCodec(audioCodec)]);
        }

        if (line.Quality is { } quality)
        {
            words.AddRange(["--quality", QualityFromQscale(quality)]);
        }

        if (picture is null && (line.Rate is not null || line.Size is not null))
        {
            throw FfmpegMode.Unsupported(line.Rate is not null ? "-r" : "-s", why: "a sound source has no pictures");
        }

        return ["generate", picture ?? sound!, .. outputWords, "--duration", duration, .. words, .. common];
    }

    /// <summary><c>showwavespic</c> and <c>showspectrumpic</c> to one picture: <c>waveform</c> and <c>spectrum</c>.</summary>
    private static string[] AudioPicture(FfmpegLine line, string filter, string input, string output, List<string> common)
    {
        if (line.Frames is { } frames && frames != "1")
        {
            throw FfmpegMode.Unsupported($"-frames:v {frames}", why: "showwavespic and showspectrumpic draw one picture");
        }

        int equals = filter.IndexOf('=', StringComparison.Ordinal);
        string name = (equals < 0 ? filter : filter[..equals]).Trim();
        string value = equals < 0 ? string.Empty : filter[(equals + 1)..].Trim();
        List<string> words = [name == "showwavespic" ? "waveform" : "spectrum", input, "-o", output];
        if (name == "showwavespic")
        {
            Dictionary<string, string> options = Named(name, value, ["s", "size", "split_channels", "colors", "scale"]);
            if ((options.GetValueOrDefault("s") ?? options.GetValueOrDefault("size")) is { } size)
            {
                words.AddRange(["--size", size]);
            }

            if (options.GetValueOrDefault("split_channels") is { } split)
            {
                words.AddRange(["--channels", split is "1" or "true" ? "stacked" : split is "0" or "false" ? "mixed" : throw FfmpegMode.Unsupported($"split_channels={split}", why: "give 0 or 1")]);
            }

            if (options.GetValueOrDefault("colors") is { } colors)
            {
                words.AddRange(["--color", Color(colors.Split('|')[0])]);
            }

            if (options.GetValueOrDefault("scale") is { } scale)
            {
                words.AddRange(["--scale", scale switch
                {
                    "lin" => "linear",
                    "log" => "db",
                    _ => throw FfmpegMode.Unsupported($"showwavespic scale={scale}", why: "only lin and log are"),
                }]);
            }
        }
        else
        {
            Dictionary<string, string> options = Named(name, value, ["s", "size", "mode", "color", "scale", "fscale", "legend"]);
            if ((options.GetValueOrDefault("s") ?? options.GetValueOrDefault("size")) is { } size)
            {
                words.AddRange(["--size", size]);
            }

            if (options.GetValueOrDefault("mode") is { } mode)
            {
                words.AddRange(["--channels", mode switch
                {
                    "combined" => "mixed",
                    "separate" => "stacked",
                    _ => throw FfmpegMode.Unsupported($"showspectrumpic mode={mode}", why: "give combined or separate"),
                }]);
            }

            if (options.GetValueOrDefault("color") is { } color)
            {
                words.AddRange(["--colors", color is "magma" ? "magma" : throw FfmpegMode.Unsupported($"showspectrumpic color={color}", why: "egami-video draws magma, or gray with spectrum --colors gray")]);
            }

            if (options.GetValueOrDefault("scale") is { } scale && scale != "log")
            {
                throw FfmpegMode.Unsupported($"showspectrumpic scale={scale}", why: "egami-video draws levels in decibels, as scale=log");
            }

            if (options.GetValueOrDefault("fscale") is { } frequencyScale)
            {
                words.AddRange(["--scale", frequencyScale switch
                {
                    "lin" => "linear",
                    "log" => "log",
                    _ => throw FfmpegMode.Unsupported($"showspectrumpic fscale={frequencyScale}", why: "give lin or log"),
                }]);
            }

            // showspectrumpic draws its legend unless legend=0.
            if (options.GetValueOrDefault("legend") is not ("0" or "false"))
            {
                words.Add("--legend");
            }
        }

        return [.. words, .. Tracks(line), .. common];
    }

    /// <summary>The <c>-map</c> choices as <c>--track</c> words, for commands that read the tracks they need and take no -an or -sn.</summary>
    private static IEnumerable<string> Tracks(FfmpegLine line) => Streams(line).Where(w => w is not ("--no-audio" or "--no-subtitles"));

    /// <summary>A color as ffmpeg writes it (a name, #rrggbb or 0xrrggbb) as #rrggbb.</summary>
    private static string Color(string color)
    {
        string text = color.Split('@')[0].Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            text = "#" + text[2..];
        }

        return text.StartsWith('#') ? text : text.ToLowerInvariant() switch
        {
            "black" => "#000000",
            "white" => "#ffffff",
            "red" => "#ff0000",
            "green" => "#008000",
            "lime" => "#00ff00",
            "blue" => "#0000ff",
            "yellow" => "#ffff00",
            "cyan" or "aqua" => "#00ffff",
            "magenta" or "fuchsia" => "#ff00ff",
            "gray" or "grey" => "#808080",
            "orange" => "#ffa500",
            _ => throw FfmpegMode.Unsupported($"color {color}", why: "give it as #rrggbb, or one of black, white, red, green, lime, blue, yellow, cyan, magenta, gray and orange"),
        };
    }

    /// <summary>
    /// A filter chain split at its commas, as the filtergraph syntax reads it: commas inside quotes or parentheses, or escaped
    /// with a backslash, stay in their filter; the quotes and escapes are taken out.
    /// </summary>
    internal static List<string> SplitChain(string chain)
    {
        List<string> filters = [];
        StringBuilder current = new();
        char quote = '\0';
        int depth = 0;
        for (int i = 0; i < chain.Length; i++)
        {
            char c = chain[i];
            if (c == '\\' && i + 1 < chain.Length)
            {
                current.Append(chain[++i]);
            }
            else if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c is '\'' or '"')
            {
                quote = c;
            }
            else if (c == ',' && depth == 0)
            {
                filters.Add(current.ToString());
                current.Clear();
            }
            else
            {
                depth += c == '(' ? 1 : c == ')' ? -1 : 0;
                current.Append(c);
            }
        }

        filters.Add(current.ToString());
        return filters;
    }

    /// <summary><c>out-%04d.png</c> as an output template with the command's part placeholder: <c>out-{frame:0000}.png</c>.</summary>
    internal static string Pattern(string path, string part)
    {
        StringBuilder text = new();
        for (int i = 0; i < path.Length; i++)
        {
            if (path[i] == '%' && i + 1 < path.Length && path[i + 1] == '%')
            {
                text.Append('%');
                i++;
            }
            else if (path[i] == '%')
            {
                int end = i + 1;
                while (end < path.Length && char.IsDigit(path[end]))
                {
                    end++;
                }

                if (end >= path.Length || path[end] != 'd')
                {
                    throw FfmpegMode.Unsupported($"the pattern '{path}'", why: "only %d and %0Nd are");
                }

                string width = path[(i + 1)..end].TrimStart('0');
                int digits = width.Length > 0 ? int.Parse(width, CultureInfo.InvariantCulture) : 1;
                text.Append(digits > 1 ? $"{{{part}:{new string('0', digits)}}}" : $"{{{part}}}");
                i = end;
            }
            else
            {
                text.Append(path[i] is '{' or '}' ? new string(path[i], 2) : path[i]);
            }
        }

        return text.ToString();
    }

    private static string[] Frames(FfmpegLine line, FfmpegInput first, string input, string output, List<string> steps, string? fps, List<string> common)
    {
        if (steps.Count > 0)
        {
            throw FfmpegMode.Unsupported($"-vf {line.VideoFilter}", why: "with image outputs only fps is; resize the images with egami afterwards");
        }

        string template = Pattern(output, "frame");
        List<string> frames = ["frames", input, "-o", template, .. Streams(line), .. common];
        bool single = line.Frames == "1" || !template.Contains('{', StringComparison.Ordinal);
        if (single)
        {
            frames.AddRange(["--at", first.Start ?? line.Start ?? "0"]);
        }
        else
        {
            frames.AddRange(Range(line, first, durations: false));
            if (line.Frames is { } count)
            {
                // The first N frames are the frames before frame #N; after a start time they would be counted from elsewhere.
                frames.AddRange((first.Start ?? line.Start) is null
                    ? ["--to", "#" + count]
                    : throw FfmpegMode.Unsupported("-frames:v with -ss", why: "give the range as times, -ss and -to"));
            }
        }

        if ((fps ?? line.Rate) is { } rate && !single)
        {
            frames.AddRange(["--every", Every(rate)]);
        }

        if (line.Quality is { } quality)
        {
            frames.AddRange(["--quality", QualityFromQscale(quality)]);
        }

        return [.. frames];
    }

    private static string[] Embed(FfmpegLine line, List<string> outputWords, List<string> common)
    {
        if (line.Inputs.Skip(1).Any(i => (i.Start ?? i.To ?? i.Duration ?? i.Offset) is not null))
        {
            throw FfmpegMode.Unsupported("-ss, -t or -itsoffset on a second input", why: "embed copies whole tracks");
        }

        RequireCopy(line, "several inputs");
        Dictionary<int, List<string>> maps = [];
        foreach (string map in line.Maps)
        {
            string[] parts = map.Split(':', 2);
            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int file) || file >= line.Inputs.Count)
            {
                throw FfmpegMode.Unsupported($"-map {map}", why: "a map names an input by number and an optional stream (1:a:0)");
            }

            (maps.TryGetValue(file, out List<string>? list) ? list : maps[file] = []).Add(parts.Length > 1 ? parts[1].TrimEnd('?') : string.Empty);
        }

        if (maps.Count > 0 && (!maps.TryGetValue(0, out List<string>? own) || own.Any(s => s.Length > 0)))
        {
            throw FfmpegMode.Unsupported("-map without 0", why: "embed keeps every track of the first input and adds tracks of the others");
        }

        List<string> embed = ["embed", Path(line.Inputs[0].Path)];
        for (int i = 1; i < line.Inputs.Count; i++)
        {
            foreach (string spec in maps.TryGetValue(i, out List<string>? picked) ? picked : maps.Count == 0 ? [string.Empty] : [])
            {
                embed.AddRange(["--add", Path(line.Inputs[i].Path) + (spec.Length > 0 ? ":" + spec : string.Empty)]);
            }
        }

        return [.. embed, .. outputWords, .. common];
    }

    /// <summary>
    /// <c>-ss</c>, <c>-to</c> and <c>-t</c> as <c>--from</c>, <c>--to</c> and <c>--duration</c>; for commands without
    /// <c>--duration</c> (<paramref name="durations"/> false), <c>-t</c> becomes <c>--to</c> at the start plus the length.
    /// </summary>
    private static IEnumerable<string> Range(FfmpegLine line, FfmpegInput first, bool durations = true)
    {
        string? start = first.Start ?? line.Start;
        if (start is not null)
        {
            yield return "--from";
            yield return start;
        }

        if ((first.To ?? line.To) is { } to)
        {
            yield return "--to";
            yield return to;
        }

        if ((first.Duration ?? line.Duration) is { } duration)
        {
            if (durations)
            {
                yield return "--duration";
                yield return duration;
            }
            else
            {
                double end = (start is null ? 0 : TimeValue.Parse(start, "-ss").Seconds) + TimeValue.Parse(duration, "-t").Seconds;
                yield return "--to";
                yield return end.ToString("0.###", CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>The track options for <c>-map</c>, <c>-an</c>, <c>-vn</c> and <c>-sn</c> with one input.</summary>
    private static IEnumerable<string> Streams(FfmpegLine line)
    {
        foreach (string map in line.Maps)
        {
            string[] parts = map.Split(':', 2);
            if (parts[0] != "0")
            {
                throw FfmpegMode.Unsupported($"-map {map}", why: "with one input, maps start with 0");
            }

            if (parts.Length > 1)
            {
                string spec = parts[1].TrimEnd('?');
                yield return "--track";
                yield return spec.StartsWith("m:language:", StringComparison.Ordinal)
                    ? throw FfmpegMode.Unsupported($"-map {map}", why: "give the kind with the language, as in 0:a:eng... egami-video writes it --track a:eng")
                    : spec;
            }
        }

        if (line.NoAudio)
        {
            yield return "--no-audio";
        }

        if (line.NoSubtitles)
        {
            yield return "--no-subtitles";
        }
    }

    /// <summary><c>scale=640:-1</c> in egami's size syntax.</summary>
    private static string ScaleSize(string value)
    {
        string[] parts = Positional(value, ["w", "h"]);
        string w = parts[0], h = parts.Length > 1 ? parts[1] : "-1";
        if (w.Contains("iw", StringComparison.Ordinal) || h.Contains("ih", StringComparison.Ordinal))
        {
            // iw/2 and iw*0.5 as a percentage.
            string expression = (w.Contains("iw", StringComparison.Ordinal) ? w : h).Replace("iw", string.Empty, StringComparison.Ordinal).Replace("ih", string.Empty, StringComparison.Ordinal);
            double factor = expression.Length > 1 && double.TryParse(expression[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && number > 0
                ? expression[0] switch
                {
                    '/' => 1 / number,
                    '*' => number,
                    _ => throw FfmpegMode.Unsupported($"scale={value}", why: "of the expressions only iw/n and iw*f are"),
                }
                : throw FfmpegMode.Unsupported($"scale={value}", why: "of the expressions only iw/n and iw*f are");
            return (factor * 100).ToString("0.###", CultureInfo.InvariantCulture) + "%";
        }

        bool wAuto = w is "-1" or "-2", hAuto = h is "-1" or "-2";
        return wAuto && hAuto ? throw FfmpegMode.Unsupported($"scale={value}")
            : wAuto ? "x" + Whole(h, "scale")
            : hAuto ? Whole(w, "scale")
            : $"{Whole(w, "scale")}x{Whole(h, "scale")}!";
    }

    private static string[] Positional(string value, string[] names)
    {
        string[] parts = value.Split(':');
        List<string> result = [];
        int next = 0;
        foreach (string part in parts)
        {
            int equals = part.IndexOf('=', StringComparison.Ordinal);
            int index = equals > 0 ? Array.IndexOf(names, part[..equals]) : next++;
            if (index < 0)
            {
                throw FfmpegMode.Unsupported($"{part[..equals]}= in a filter");
            }

            while (result.Count <= index)
            {
                result.Add(string.Empty);
            }

            result[index] = equals > 0 ? part[(equals + 1)..] : part;
        }

        return [.. result];
    }

    private static string Whole(string text, string filter) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ? text : throw FfmpegMode.Unsupported($"{filter} value '{text}'", why: "only numbers are");

    private static void RequireCopy(FfmpegLine line, string what)
    {
        foreach ((string kind, string codec) in line.Codecs)
        {
            if (codec != "copy")
            {
                throw FfmpegMode.Unsupported($"-c{(kind.Length > 0 ? ":" + kind : string.Empty)} {codec}", why: $"{what} copies streams (-c copy)");
            }
        }
    }

    /// <summary>Whether an input is a file on disk with an audio track; standard input, URLs and files that do not open count as not.</summary>
    private static bool HasAudio(string path, VideoSession session)
    {
        if (path == "-" || path.Contains("://", StringComparison.Ordinal))
        {
            return false;
        }

        string full = session.ResolvePath(path);
        if (!File.Exists(full))
        {
            return false;
        }

        try
        {
            return MediaFile.Probe(full).Tracks.Any(t => t.Kind == TrackKind.Audio);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnsupportedFormatException)
        {
            return false;
        }
    }

    /// <summary>Whether a line copies the video: <c>-c copy</c> or <c>-c:v copy</c>.</summary>
    private static bool CopiesVideo(FfmpegLine line) =>
        (line.Codecs.TryGetValue(string.Empty, out string? all) && all == "copy") || (line.Codecs.TryGetValue("v", out string? video) && video == "copy");

    private static void CopyOnly(FfmpegLine line, VideoSession session)
    {
        RequireCopy(line, "a line without filters");
        if (!line.Codecs.TryGetValue(string.Empty, out string? all) || all != "copy")
        {
            bool every = line.Codecs.TryGetValue("v", out string? v) && v == "copy" && line.Codecs.TryGetValue("a", out string? a) && a == "copy";
            if (!every)
            {
                session.Warn("the streams are copied as -c copy would; ffmpeg would encode them again.");
            }
        }
    }

    /// <summary>
    /// <c>-f hls</c>: <c>segment --hls</c> into the output's folder, with the multivariant playlist under the output's name (or
    /// -master_pl_name). ffmpeg's default is a live playlist of 5 segments of 2 seconds; the segments are always fMP4 (CMAF).
    /// </summary>
    private static string[] Hls(FfmpegLine line, VideoSession session, string input, string output, List<string> common)
    {
        if (output == "-")
        {
            throw new UsageException("ffmpeg -f hls writes a folder of files, not pipe:.");
        }

        Dictionary<string, string> hls = line.Hls;
        string folder = System.IO.Path.GetDirectoryName(output) is { Length: > 0 } d ? d : ".";
        string master = hls.TryGetValue("-master_pl_name", out string? named) ? named : System.IO.Path.GetFileName(output);
        List<string> words;
        if (hls.TryGetValue("-var_stream_map", out string? map))
        {
            words = ["hls", input, "-o", folder + "/", "--master", master, .. Ladder(line, session, map), .. common];
        }
        else
        {
            RequireCopy(line, "the hls muxer");
            if (line.Variants.Count > 0)
            {
                throw FfmpegMode.Unsupported($"-{line.Variants.Keys.First().Replace(":", ":v:", StringComparison.Ordinal)} without -var_stream_map", why: "it sets one variant of a ladder; give -var_stream_map too");
            }

            words = ["segment", input, "--hls", "-o", folder + "/", "--master", master, .. Streams(line), .. common];
        }

        words.AddRange(["--every", hls.TryGetValue("-hls_time", out string? time) ? time : "2"]);
        if (hls.TryGetValue("-hls_segment_type", out string? type) && type != "fmp4")
        {
            throw FfmpegMode.Unsupported($"-hls_segment_type {type}", why: "egami-video writes HLS segments as fMP4 (CMAF) only; give -hls_segment_type fmp4");
        }

        if (!hls.ContainsKey("-hls_segment_type"))
        {
            session.Info("ffmpeg -f hls: the segments are fMP4 (CMAF), as -hls_segment_type fmp4 writes them; egami-video does not write MPEG-TS segments.");
        }

        string? playlistType = hls.GetValueOrDefault("-hls_playlist_type");
        int size = hls.TryGetValue("-hls_list_size", out string? listSize) ? int.TryParse(listSize, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : throw new UsageException($"-hls_list_size takes a whole number, not '{listSize}'.") : 5;
        switch (playlistType)
        {
            case "event": words.Add("--event"); break;
            case "vod": break;
            case null when size > 0: words.AddRange(["--live", size.ToString(CultureInfo.InvariantCulture)]); break;
            case null: break;
            default: throw new UsageException($"-hls_playlist_type takes event or vod, not '{playlistType}'.");
        }

        if (hls.TryGetValue("-hls_flags", out string? flags))
        {
            foreach (string flag in flags.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                switch (flag)
                {
                    case "delete_segments": words.Add("--delete-old"); break;
                    case "single_file": words.Add("--byte-range"); break;
                    case "iframes_only": words.Add("--iframes"); break;
                    case "program_date_time": words.Add("--program-date-time"); break;
                    case "independent_segments": break; // every segment starts with a keyframe already
                    default: throw FfmpegMode.Unsupported($"-hls_flags {flag}", why: "egami-video takes delete_segments, single_file, iframes_only, program_date_time and independent_segments");
                }
            }
        }

        if (hls.TryGetValue("-hls_key_info_file", out string? info))
        {
            // The key info file: the key's URI, the key file's path and, optionally, an IV.
            string[] lines = File.ReadAllLines(session.ResolvePath(info)).Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            if (lines.Length < 2)
            {
                throw new UsageException($"-hls_key_info_file {info} needs the key URI on its first line and the key file on its second.");
            }

            if (lines.Length > 2)
            {
                throw FfmpegMode.Unsupported("-hls_key_info_file with an IV line", why: "egami-video picks a random IV for each segment");
            }

            words.AddRange(["--encrypt", lines[1], "--key-uri", lines[0]]);
        }
        else if (hls.TryGetValue("-hls_enc", out string? enc) && enc is "1" or "true")
        {
            words.AddRange(["--encrypt", "auto"]);
        }

        return [.. words];
    }

    /// <summary>
    /// The variants of <c>-f hls -var_stream_map</c>, as <c>hls --ladder</c>: each video stream's size from -s:v:N and bitrate
    /// from -b:v:N, encoded in one pass. The audio is encoded once in AAC and shared, where ffmpeg encodes it for each variant.
    /// </summary>
    private static List<string> Ladder(FfmpegLine line, VideoSession session, string map)
    {
        if (line.VideoFilter is not null || line.ComplexFilter is not null)
        {
            throw FfmpegMode.Unsupported("-var_stream_map with -vf or -filter_complex", why: "egami-video scales each variant itself: give its size with -s:v:N");
        }

        HashSet<int> videos = [];
        foreach (string variant in map.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string stream in variant.Split(','))
            {
                string[] parts = stream.Split(':', 2);
                switch (parts[0])
                {
                    case "v" when parts.Length == 2 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int index):
                        videos.Add(index);
                        break;
                    case "a" or "s" or "name" or "agroup" or "sgroup" or "default" or "language": break;
                    default: throw FfmpegMode.Unsupported($"-var_stream_map entry {stream}", why: "egami-video takes v:N, a:N, s:N, name, agroup, sgroup, default and language");
                }
            }
        }

        if (videos.Count == 0)
        {
            throw new UsageException("-var_stream_map names no video stream (v:N); egami-video's ladders are of video variants.");
        }

        string codec = (line.Codecs.TryGetValue("v", out string? v) ? v : line.Codecs.GetValueOrDefault(string.Empty)) ?? "";
        List<string> words = [];
        switch (codec)
        {
            case "": break;
            case "libvpx-vp9" or "vp9": words.AddRange(["--codec", "vp9"]); break;
            case "libaom-av1" or "libsvtav1" or "librav1e" or "av1": words.AddRange(["--codec", "av1"]); break;
            case "copy": throw new UsageException("-var_stream_map with -c:v copy has one picture to offer: drop -var_stream_map to copy it into HLS, or give each variant a size with -s:v:N to encode a ladder.");
            default: throw FfmpegMode.Unsupported($"-c:v {codec} for a ladder", why: "egami-video encodes HLS ladders in VP9 or AV1 (give -c:v libvpx-vp9 or libaom-av1); it does not encode H.264 or HEVC");
        }

        string audio = (line.Codecs.TryGetValue("a", out string? a) ? a : line.Codecs.GetValueOrDefault(string.Empty)) ?? "aac";
        if (audio is not ("aac" or "copy" or "libfdk_aac"))
        {
            throw FfmpegMode.Unsupported($"-c:a {audio} for a ladder", why: "egami-video encodes a ladder's audio in AAC (copying audio that is AAC already)");
        }

        List<string> rungs = [];
        foreach (int index in videos.Order())
        {
            string size = line.Variants.GetValueOrDefault($"s:{index}")
                ?? throw FfmpegMode.Unsupported($"-var_stream_map v:{index} without -s:v:{index}", why: $"egami-video scales each variant to the size -s:v:N gives, such as -s:v:{index} 1280x720");
            string[] sides = size.Split('x');
            if (sides.Length != 2 || !int.TryParse(sides[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height) || height < 2)
            {
                throw new UsageException($"-s:v:{index} takes WxH, such as 1280x720, not '{size}'.");
            }

            rungs.Add(line.Variants.TryGetValue($"b:{index}", out string? rate) ? $"{height}:{rate}" : $"{height}");
        }

        foreach (string key in line.Variants.Keys.Where(k => k.StartsWith("maxrate:", StringComparison.Ordinal)))
        {
            session.Info($"-{key.Replace(":", ":v:", StringComparison.Ordinal)}: egami-video lets each variant's bitrate reach twice its -b:v over a second.");
        }

        words.AddRange(["--ladder", string.Join(',', rungs)]);
        if (line.AudioBitrate is { } audioRate)
        {
            words.AddRange(["--audio-bitrate", audioRate]);
        }

        session.Info("ffmpeg -var_stream_map: each variant goes in a folder of its own (720p/), and the audio is encoded once and shared by every variant; the %v in the output name is not used.");
        return words;
    }

    private static void CheckOverwrite(FfmpegLine line, VideoSession session, string output)
    {
        if (output != "-" && !output.Contains('%', StringComparison.Ordinal) && !line.Overwrite && File.Exists(System.IO.Path.GetFullPath(output, session.WorkingDirectory)))
        {
            throw new IOException($"'{output}' already exists; give -y to replace it.");
        }
    }

    private static string? OutputFormat(string? format, string output)
    {
        if (format is null)
        {
            return output == "-" ? throw new UsageException("ffmpeg writes to pipe: only with -f (matroska, webm, ivf, yuv4mpegpipe, wav, flac, ogg).") : null;
        }

        return format switch
        {
            "matroska" => "mkv",
            "yuv4mpegpipe" => "y4m",
            "mov" => "mov",
            "mp4" => "mp4",
            "webm" or "ivf" or "avi" or "wav" or "flac" or "ogg" or "w64" => format,
            "image2" or "framemd5" or "framehash" or "null" or "segment" or "gif" or "apng" or "hls" => format,
            _ => throw FfmpegMode.Unsupported($"-f {format}"),
        };
    }

    private static string Path(string path) => path is "pipe:" or "pipe:0" or "pipe:1" ? "-" : path.StartsWith("file:", StringComparison.Ordinal) ? path[5..] : path;

    private static string Every(string rate)
    {
        // fps=1 is a frame a second, fps=1/60 a frame a minute, fps=0.5 a frame every two seconds.
        double fps = rate.Split('/') is [var n, var d] && double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out double num) && double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out double den) && den > 0
            ? num / den
            : double.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out double f) ? f : 0;
        return fps > 0 ? (1 / fps).ToString("0.######", CultureInfo.InvariantCulture) : throw FfmpegMode.Unsupported($"fps={rate}");
    }

    /// <summary>ffmpeg's MJPEG <c>-q:v</c> (2 best, 31 worst) as a JPEG quality from 100 down to 30.</summary>
    internal static string QualityFromQscale(string q)
    {
        return double.TryParse(q, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale) && scale >= 1 && scale <= 31
            ? ((int)Math.Round(100 - ((scale - 1) * 70 / 30))).ToString(CultureInfo.InvariantCulture)
            : throw FfmpegMode.Unsupported($"-q:v {q}", why: "give 1 to 31");
    }

    internal static string VideoCodec(string codec) => codec switch
    {
        "mjpeg" => "mjpeg",
        "libvpx" or "vp8" => "vp8",
        "libvpx-vp9" or "vp9" => "vp9",
        "libaom-av1" or "libsvtav1" or "librav1e" or "av1" => "av1",
        "rawvideo" => "raw",
        "ffv1" => "ffv1",
        "qtrle" => "qtrle",
        "png" => "png",
        _ => throw FfmpegMode.Unsupported($"-c:v {codec}", why: "egami-video encodes mjpeg, libvpx (VP8), libvpx-vp9, libaom-av1, ffv1, qtrle, png and rawvideo, and copies"),
    };

    private static string AudioCodec(string codec) => codec switch
    {
        "flac" => "flac",
        "alac" => "alac",
        "pcm_s16le" or "pcm_s24le" or "pcm_s32le" or "pcm_f32le" or "pcm_u8" or "pcm_s16be" or "pcm_s24be" or "pcm_s32be" => "pcm",
        "libopus" or "opus" => "opus",
        "aac" or "libfdk_aac" => "aac",
        _ => throw FfmpegMode.Unsupported($"-c:a {codec}", why: "egami-video encodes flac, alac, PCM, libopus and aac, and copies"),
    };

    /// <summary>
    /// An AAC <c>-q:a</c> as egami-video's --quality, 1 to 5: libfdk_aac's VBR mode is the same scale, and FFmpeg's own aac
    /// scale, 0.1 to 2, is spread over it.
    /// </summary>
    internal static string AacQuality(string q, bool fdk)
    {
        double high = fdk ? 5 : 2;
        if (!double.TryParse(q, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || value < (fdk ? 1 : 0.1) || value > high)
        {
            throw FfmpegMode.Unsupported($"-q:a {q}", why: fdk ? "libfdk_aac's VBR mode is 1 to 5" : "FFmpeg's aac quality is 0.1 to 2");
        }

        double level = fdk ? value : 1 + ((value - 0.1) / 1.9 * 4);
        return ((int)Math.Clamp(Math.Round(level), 1, 5)).ToString(CultureInfo.InvariantCulture);
    }

    private static string SampleFormat(string format) => format switch
    {
        "u8" or "u8p" => "u8",
        "s16" or "s16p" => "s16",
        "s32" or "s32p" => "s32",
        "flt" or "fltp" => "f32",
        "dbl" or "dblp" => "f64",
        _ => throw FfmpegMode.Unsupported($"-sample_fmt {format}"),
    };

    private static List<string> ConcatList(VideoSession session, string listFile)
    {
        string path = session.ResolvePath(listFile);
        string folder = System.IO.Path.GetDirectoryName(path)!;
        List<string> clips = [];
        foreach (string raw in File.ReadAllLines(path))
        {
            string text = raw.Trim();
            if (text.Length == 0 || text.StartsWith('#') || text.StartsWith("ffconcat", StringComparison.Ordinal))
            {
                continue;
            }

            if (!text.StartsWith("file ", StringComparison.Ordinal))
            {
                throw FfmpegMode.Unsupported($"the concat list line '{text}'", why: "only file lines are");
            }

            // Names in the list are relative to the list's folder; concat gets them relative to the working folder.
            string name = text[5..].Trim().Trim('\'', '"');
            string full = System.IO.Path.IsPathRooted(name) ? name : System.IO.Path.Combine(folder, name);
            clips.Add(System.IO.Path.GetRelativePath(session.WorkingDirectory, full).Replace('\\', '/'));
        }

        return clips;
    }
}
