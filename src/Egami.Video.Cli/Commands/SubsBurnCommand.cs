using System.CommandLine;
using System.Globalization;

using Egami.Fonts.Substitutes;
using Egami.Pixels;
using Egami.Video.Cli.Host;
using Egami.Video.Codecs;
using Egami.Video.Editing;
using Egami.Video.Subtitles;
using Egami.Video.Subtitles.Rendering;

namespace Egami.Video.Cli.Commands;

/// <summary>
/// <c>egami-video subs burn</c> (Subtitle Burn-in Plan, PR B4): draws SRT, WebVTT, ASS or picture subtitles into a video's
/// frames with Egami.Video.Drawing and encodes it again, copying the audio and subtitle tracks. Like
/// <c>ffmpeg -i in.mkv -vf subtitles=subs.srt:fontsdir=fonts out.mkv</c>, <c>-vf ass=subs.ass</c> and, for pictures,
/// <c>-filter_complex "[0:v][0:s]overlay"</c>.
/// </summary>
internal static class SubsBurnCommand
{
    public static Command Create(VideoSession session)
    {
        Argument<string[]> files = new("files")
        {
            Description = "The video; then the subtitles: an SRT, WebVTT, ASS or SSA file, a Blu-ray .sup file, a DVD .idx and .sub pair, or a media file with a text, Blu-ray, DVD or DVB subtitle track (the video's own when left out); then the output, if -o does not name it.",
            Arity = new ArgumentArity(1, 3),
        };
        Option<string?> output = new("--output", "-o") { Description = "The video to write, or - for standard output (with --format).", HelpName = "path" };
        Option<string?> format = new("--format", "-f") { Description = "The output container by name or extension (mkv, webm, mp4, mov, avi, y4m), when the output's extension does not say.", HelpName = "container" };
        Option<int> subtitleTrack = new("--subtitle-track") { Description = "Which subtitle track of a media file (or language of an .idx file) to draw, from 0 in file order, as ffmpeg's si counts them; 0 by default.", HelpName = "index" };
        Option<string[]> fontsDir = new("--fonts-dir") { Description = "A folder of font files to find the subtitles' fonts in by family name, before the system's fonts, as ffmpeg's fontsdir; repeat it for more.", HelpName = "folder" };
        Option<string?> forceStyle = new("--force-style") { Description = "Change every style as ffmpeg's force_style does: ASS style fields such as FontName=Arial,FontSize=24,PrimaryColour=&H0000FFFF,Outline=1; Style.Field changes one style.", HelpName = "field=value,..." };
        Option<string?> originalSize = new("--original-size") { Description = "The frame size the subtitles were written for, when the file does not say, as ffmpeg's original_size; letters keep their proportions on frames of another shape.", HelpName = "WxH" };
        Option<bool> noSystemFonts = new("--no-system-fonts") { Description = "Draw only with the fonts of --fonts-dir and those attached to the file, not the system's." };
        Option<bool> noSubstitutes = new("--no-substitutes") { Description = "Leave out Egami.Fonts.Substitutes, which draws files written for Arial, Times New Roman and other common fonts at the same widths where those are not installed." };
        Option<string?> codec = new("--codec", "-c") { Description = "The video codec to encode with: mjpeg, vp8, vp9, av1, ffv1, qtrle, png or raw. The input's codec when Egami.Video can encode it, else mjpeg.", HelpName = "codec" };
        Option<int?> quality = new("--quality") { Description = "The encoder's quality from 1 to 100.", HelpName = "1-100" };
        Option<string?> encoding = new("--encoding") { Description = "Read a subtitle file without a byte order mark that is not UTF-8 in this code page, such as windows-1250, as ffmpeg's charenc.", HelpName = "name" };
        Option<bool> strict = new("--strict") { Description = "Fail on a malformed subtitle file instead of repairing it with a warning." };
        Option<bool> noAudio = new("--no-audio", "-an") { Description = "Leave out the audio tracks." };
        Option<bool> noSubtitles = new("--no-subtitles", "-sn") { Description = "Leave out the subtitle tracks, which are copied as they are by default." };
        Option<bool> forcedOnly = new("--forced-only") { Description = "Of Blu-ray and DVD subtitles, draw only those the disc shows even when subtitles are off; DVB subtitles have no such mark." };
        Option<string?> pictureFit = new("--picture-fit") { Description = "Where picture subtitles go when the video was cropped or resized: inside (the default) moves those falling outside back in, keep leaves them where the disc put them, squeeze also scales to the video's height.", HelpName = "inside|keep|squeeze" };
        Command command = new("burn", "Draw subtitles into a video's picture and encode it again, as ffmpeg's subtitles and ass filters do; audio and subtitle tracks are copied.");
        command.Arguments.Add(files);
        command.Options.Add(output);
        command.Options.Add(format);
        command.Options.Add(subtitleTrack);
        command.Options.Add(fontsDir);
        command.Options.Add(forceStyle);
        command.Options.Add(originalSize);
        command.Options.Add(noSystemFonts);
        command.Options.Add(noSubstitutes);
        command.Options.Add(forcedOnly);
        command.Options.Add(pictureFit);
        command.Options.Add(codec);
        command.Options.Add(quality);
        EncoderExtras.AddTo(command);
        Deinterlacing.AddTo(command);
        command.Options.Add(encoding);
        command.Options.Add(strict);
        command.Options.Add(noAudio);
        command.Options.Add(noSubtitles);
        command.SetAction(result =>
        {
            string[] words = result.GetValue(files) ?? [];
            string? outputText = result.GetValue(output);
            if (words.Length == 3)
            {
                outputText = outputText is null ? words[2] : throw new UsageException($"Two outputs: '{words[2]}' and -o '{outputText}'; give one.");
            }

            if (outputText is null)
            {
                throw new UsageException("No output: 'egami-video subs burn in.mkv subs.srt out.mkv', or give -o.");
            }

            int track = result.GetValue(subtitleTrack);
            if (track < 0)
            {
                throw new UsageException("--subtitle-track counts from 0.");
            }

            List<InputFile> inputs = Globber.Expand(session, [words[0]], false);
            if (inputs.Count != 1)
            {
                throw new UsageException($"'{words[0]}' names {inputs.Count} videos; subs burn draws into one.");
            }

            InputFile input = inputs[0];
            string? subtitles = words.Length > 1 ? session.ResolvePath(words[1]) : input.Path;
            if (subtitles is null)
            {
                throw new UsageException("Standard input is read once: name the subtitles file.");
            }

            if (!File.Exists(subtitles))
            {
                throw new UsageException($"'{subtitles}' does not exist.");
            }

            SubtitleRenderOptions options = new()
            {
                FontFolders = [.. (result.GetValue(fontsDir) ?? []).Select(f => FontFolder(session, f))],
                UseSystemFonts = !result.GetValue(noSystemFonts),
                Fallback = result.GetValue(noSubstitutes) ? null : SubstituteFonts.Collection,
                ForceStyle = result.GetValue(forceStyle) is { } force ? ForceStyle.Parse(force) : null,
                AuthoredSize = result.GetValue(originalSize) is { } size ? Size(size) : null,
                ForcedOnly = result.GetValue(forcedOnly),
                PictureFit = result.GetValue(pictureFit) is { } fit ? Fit(fit) ?? throw new UsageException($"--picture-fit '{fit}' is not inside, keep or squeeze.") : PictureFit.Inside,
            };
            SubtitleReaderOptions reader = SubtitleFiles.ReaderOptions(result.GetValue(encoding), result.GetValue(strict));
            BurnJob job = new()
            {
                Codec = result.GetValue(codec) is { } name ? FindCodec(session, name) : null,
                Quality = result.GetValue(quality) is { } q ? (q is >= 1 and <= 100 ? q : throw new UsageException("--quality must be from 1 to 100.")) : null,
                Extras = EncoderExtras.Parse(result),
                Deinterlace = Deinterlacing.Parse(result),
                Selection = TrackSelection.Parse(null, result.GetValue(noAudio), result.GetValue(noSubtitles)),
            };
            OutputTemplate template = MediaOptions.CheckTemplate(session, outputText, inputs, "out/{name}.mkv");
            string? container = result.GetValue(format);
            return Batch.Run(session, inputs, new BatchOptions(1, true, session.InPlace), file =>
            {
                MediaTarget target = MediaIO.Resolve(session, file, template, container, "mkv");
                using SubtitleRenderer renderer = Renderer(session, subtitles, track, reader, options);
                job.Run(session, file, target, renderer);
                return [target.Path];
            });
        });
        return command;
    }

    /// <summary>Whether an edit effect's text is the subtitles effect: <c>subtitles file [options]</c>.</summary>
    internal static bool IsEffect(string text) => text.StartsWith("subtitles ", StringComparison.Ordinal);

    /// <summary>
    /// The edit effect <c>subtitles file [--subtitle-track n] [--fonts-dir folder] [--force-style fields] [--original-size WxH]
    /// [--no-system-fonts] [--no-substitutes] [--forced-only] [--picture-fit inside|keep|squeeze]</c>: draws the subtitles at each frame's time from the start of what it is on. A
    /// path with spaces goes in double quotes; relative paths are read from <paramref name="folder"/>.
    /// </summary>
    internal static EditEffect Effect(string text, string? folder, VideoSession? session)
    {
        List<string> words = Words(text);
        string Resolve(string path) => folder is null || Path.IsPathRooted(path) ? (session?.ResolvePath(path) ?? path) : Path.Combine(folder, path);
        string? file = null;
        int track = 0;
        List<string> fonts = [];
        string? force = null;
        Size? size = null;
        bool system = true, substitutes = true, forced = false;
        PictureFit placement = PictureFit.Inside;
        for (int i = 1; i < words.Count; i++)
        {
            string word = words[i];
            string Value() => i + 1 < words.Count ? words[++i] : throw new FormatException($"{word} in the effect \"{text}\" needs a value.");
            switch (word)
            {
                case "--subtitle-track":
                    string number = Value();
                    track = int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : throw new FormatException($"--subtitle-track '{number}' in the effect \"{text}\" is not a track index from 0.");
                    break;
                case "--fonts-dir":
                    string fontFolder = Resolve(Value());
                    fonts.Add(Directory.Exists(fontFolder) ? fontFolder : throw new FormatException($"--fonts-dir '{fontFolder}' in the effect \"{text}\" is not a folder."));
                    break;
                case "--force-style":
                    force = Value();
                    break;
                case "--original-size":
                    size = Size(Value());
                    break;
                case "--no-system-fonts":
                    system = false;
                    break;
                case "--no-substitutes":
                    substitutes = false;
                    break;
                case "--forced-only":
                    forced = true;
                    break;
                case "--picture-fit":
                    string mode = Value();
                    placement = Fit(mode) ?? throw new FormatException($"--picture-fit '{mode}' in the effect \"{text}\" is not inside, keep or squeeze.");
                    break;
                default:
                    file = word.StartsWith('-') || file is not null
                        ? throw new FormatException($"'{word}' in the effect \"{text}\" is not an option of subtitles: it takes a file, --subtitle-track, --fonts-dir, --force-style, --original-size, --no-system-fonts, --no-substitutes, --forced-only and --picture-fit.")
                        : Resolve(word);
                    break;
            }
        }

        if (file is null || !File.Exists(file))
        {
            throw new FormatException(file is null ? $"The effect \"{text}\" names no subtitles file: subtitles subs.srt." : $"The subtitles file '{file}' of the effect \"{text}\" does not exist.");
        }

        SubtitleRenderOptions options = new()
        {
            FontFolders = fonts,
            UseSystemFonts = system,
            Fallback = substitutes ? SubstituteFonts.Collection : null,
            ForceStyle = force is null ? null : ForceStyle.Parse(force),
            AuthoredSize = size,
            ForcedOnly = forced,
            PictureFit = placement,
        };
        VideoSession owner = session ?? throw new FormatException($"The effect \"{text}\" draws subtitles, which egami-video edit reads.");
        SubtitleRenderer renderer = Renderer(owner, file, track, new SubtitleReaderOptions(), options);
        return EditEffect.Of(renderer.AsEffect(), text);
    }

    /// <summary>The subtitles effect by its text only, for an edit file that egami-video edit reads back: it draws nothing itself.</summary>
    internal static EditEffect Named(string text) => EditEffect.Of(new Unread(), text);

    /// <summary>The words of an effect's text, split at spaces outside double quotes.</summary>
    private static List<string> Words(string text)
    {
        List<string> words = [];
        System.Text.StringBuilder current = new();
        bool quoted = false, any = false;
        foreach (char c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (c == ' ' && !quoted)
            {
                if (any)
                {
                    words.Add(current.ToString());
                    current.Clear();
                    any = false;
                }
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }

        if (any)
        {
            words.Add(current.ToString());
        }

        return words;
    }

    private static PictureFit? Fit(string text) => text.ToLowerInvariant() switch
    {
        "inside" => PictureFit.Inside,
        "keep" => PictureFit.Keep,
        "squeeze" => PictureFit.Squeeze,
        _ => null,
    };

    /// <summary>
    /// The renderer for a subtitle file, a picture subtitle file, or a media file's subtitle track with the fonts it has
    /// attached.
    /// </summary>
    internal static SubtitleRenderer Renderer(VideoSession session, string path, int track, SubtitleReaderOptions reader, SubtitleRenderOptions options)
    {
        SubtitleRenderer renderer = Open(session, path, track, reader, options);
        if (options.ForcedOnly && renderer.Pictures is null)
        {
            renderer.Dispose();
            throw new UsageException($"--forced-only is for Blu-ray and DVD subtitles; those of '{path}' are text, which has no forced mark.");
        }

        return renderer;
    }

    /// <summary>Whether a file holds picture subtitles by itself: a .sup, an .idx, or a .sub with its .idx beside it.</summary>
    internal static bool IsPictureFile(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        return extension is ".sup" or ".idx" || (extension == ".sub" && File.Exists(Path.ChangeExtension(path, ".idx")));
    }

    private static SubtitleRenderer Open(VideoSession session, string path, int track, SubtitleReaderOptions reader, SubtitleRenderOptions options)
    {
        if (SubtitleFiles.IsSubtitlePath(path))
        {
            if (track != 0)
            {
                throw new UsageException($"'{path}' is a subtitle file; --subtitle-track picks a track of a media file.");
            }

            SubtitleDocument document = SubtitleFiles.Load(session, new InputFile(path, path, string.Empty, 0), reader);
            return new SubtitleRenderer(document, options, session.Context);
        }

        try
        {
            return IsPictureFile(path)
                ? new SubtitleRenderer(PictureSubtitles.Load(path, track, session.Context), options, session.Context)
                : SubtitleRenderer.FromTrack(path, track, options, session.Context);
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new UsageException($"'{path}' has no subtitle track {track} (counted from 0): {error.Message.Split(" (Parameter", 2)[0].Split('\n')[^1]}");
        }
        catch (NotSupportedException)
        {
            throw new UsageException($"'{path}': subtitle track {track} holds subtitles egami-video cannot draw; it draws SRT, WebVTT, ASS, SSA, mov_text, PGS, VobSub and DVB.");
        }
    }

    internal static string FontFolder(VideoSession session, string folder)
    {
        string path = session.ResolvePath(folder);
        return Directory.Exists(path) ? path : throw new UsageException($"--fonts-dir '{folder}' is not a folder.");
    }

    /// <summary>Reads a size such as <c>1280x720</c>, as ffmpeg's <c>original_size</c> takes it.</summary>
    internal static Size Size(string text)
    {
        string[] parts = text.Trim().ToLowerInvariant().Split('x');
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width) && width is > 0 and <= 65_536
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height) && height is > 0 and <= 65_536
            ? new Size(width, height)
            : throw new UsageException($"--original-size '{text}' is not a size: give WxH, such as 1280x720.");
    }

    /// <summary>Finds a video codec by name; it must be one Egami.Video can encode.</summary>
    private static VideoCodec FindCodec(VideoSession session, string name)
    {
        VideoCodec? codec = name.ToLowerInvariant() switch
        {
            "mjpeg" or "motion-jpeg" or "motionjpeg" or "jpeg" => MotionJpegCodec.Instance,
            "raw" or "rawvideo" or "uncompressed" => RawVideoCodec.Instance,
            "vp8" => Vp8Codec.Instance,
            "vp9" => Vp9Codec.Instance,
            "av1" => Av1Codec.Instance,
            "ffv1" => Ffv1Codec.Instance,
            _ when CodecNames.QuickTimeEncoder(name) is { } quickTime => quickTime,
            _ => session.Context.Codecs.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)),
        };
        return codec is null ? throw new UsageException($"--codec '{name}' is not a video codec egami-video knows; give mjpeg, vp8, vp9, av1, ffv1, qtrle, png or raw.")
            : codec.CanEncode ? codec
            : throw new UsageException($"egami-video cannot encode {codec.Name} yet; give --codec mjpeg, vp8, vp9, av1, ffv1, qtrle, png or raw.");
    }

    /// <summary>The stand-in for the subtitles effect in an edit that is written to a file and read back before it renders.</summary>
    private sealed class Unread : IFrameEffect
    {
        public void Apply(Raster<Rgba8> frame, FrameEffectContext context) =>
            throw new InvalidOperationException("The subtitles effect draws once the edit file is read back by egami-video edit.");
    }

    /// <summary>Decodes a video, draws the subtitles into each frame's planes and encodes the frames, copying the other tracks.</summary>
    private sealed class BurnJob
    {
        public VideoCodec? Codec { get; init; }

        public int? Quality { get; init; }

        public EncoderExtras Extras { get; init; } = new();

        public Filters.DeinterlacerOptions? Deinterlace { get; init; }

        public TrackSelection Selection { get; init; } = TrackSelection.Parse(null, false, false);

        public void Run(VideoSession session, InputFile input, MediaTarget target, SubtitleRenderer renderer)
        {
            using FrameSource source = FrameSource.Open(session, input, Selection);
            VideoTrackInfo track = source.Track;
            if (target.IsStdout && target.Container is AviFormat)
            {
                throw new UsageException("AVI needs a file it can seek in; write mkv or y4m to standard output.");
            }

            VideoCodec encoder = Codec ?? (session.Context.FindCodec(track) is { CanEncode: true } same ? same : MotionJpegCodec.Instance);
            Extras.Check(encoder);
            using RunVideoCommand.OtherPackets others = RunVideoCommand.OtherPackets.Open(session, input, Selection, null, target.Container);
            VideoWriterOptions options = Extras.Apply(new VideoWriterOptions
            {
                Codec = encoder,
                FrameRate = Deinterlacing.OutputRate(track.FrameRate is { Numerator: > 0 } own ? own : new Rational(30, 1), Deinterlace)!.Value,
                Quality = Quality,
                OtherTracks = others.Tracks,
                Metadata = source.Info.Metadata,
            });
            session.Info($"{input.Display}: drawing {renderer.Pictures?.Cues.Count ?? renderer.Document.Cues.Count} cues into track {track.Number}, encoding {encoder.Name} into {target.Container.Name}");
            MediaIO.Write(session, target.Path, stream =>
            {
                CountingStream counted = new(stream);
                using VideoWriter writer = VideoWriter.Create(counted, target.Container.Name, options, session.Context, leaveOpen: true);
                JobProgress progress = new(session.ProgressSink?.For(input, input.Index, 1), source.Info.Duration, [track], session.Cancellation, counted);
                long frames = 0;
                foreach (YuvVideoFrame frame in source.Frames(Deinterlace, session.Context))
                {
                    using (frame)
                    {
                        progress.Frame(frame.Timestamp);
                        renderer.Draw(frame);
                        writer.WriteFrame(frame);
                        others.WriteUpTo(writer, frame.Timestamp.Seconds);
                        frames++;
                    }
                }

                if (frames == 0)
                {
                    throw new InvalidDataException($"{input.Display}: the video has no frames.");
                }

                others.WriteUpTo(writer, double.PositiveInfinity);
                others.Finish(writer);
                writer.Finish();
                progress.Finish();
            });
        }
    }
}
