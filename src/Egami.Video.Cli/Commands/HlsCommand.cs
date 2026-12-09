using System.CommandLine;
using System.Globalization;

using Egami.Video.Cli.Host;
using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video.Cli.Commands;

/// <summary>
/// <c>egami-video hls</c> (HLS stage D): encodes a video to a bitrate ladder in one pass and writes it as HLS, a folder a
/// rendition with one multivariant playlist, through <see cref="HlsLadder"/> and <see cref="HlsPackager"/>.
/// </summary>
internal static class HlsCommand
{
    public static Command Create(VideoSession session)
    {
        MediaOptions options = new();
        Option<string?> ladder = new("--ladder") { Description = "The variants: auto (the default: 2160, 1440, 1080, 720, 480 and 360 lines, as many as fit in the source), or heights separated by commas, each with its bitrate if wanted, such as 1080,720,480 or 1080:5M,720:2500k.", HelpName = "auto|heights" };
        Option<int?> maxHeight = new("--max-height") { Description = "With --ladder auto: the tallest variant, such as 720.", HelpName = "lines" };
        Option<string?> codec = new("--codec", "-c") { Description = "The video codec: h264 when egami-video has its encoder, else vp9 (the default), av1 or hevc.", HelpName = "codec" };
        Option<string?> every = new("--every") { Description = "How long each segment lasts: every variant gets a keyframe at each segment's start. Default 6s.", HelpName = "time" };
        Option<int?> effort = new("--effort") { Description = "How hard the encoders work, 0 (fastest) to 10 (smallest); the codec's default otherwise.", HelpName = "0-10" };
        Option<string?> audioBitrate = new("--audio-bitrate") { Description = "The AAC bitrate, such as 128k; the encoder's default otherwise. Audio already in AAC is copied.", HelpName = "bits/s" };
        HlsCliOptions hlsOptions = new();
        Command command = new("hls", "Encode a video to a bitrate ladder in one pass and write it as HLS into the folder -o names: master.m3u8 with a folder each variant (720p/), audio rendition (audio-en/) and the subtitles. Each audio track is encoded once in AAC and shared; text subtitle tracks become WebVTT. The --live, --event, --encrypt, --byte-range, --iframes, --program-date-time and --master options work as with segment --hls.");
        options.AddTo(command, tracks: false);
        command.Options.Add(ladder);
        command.Options.Add(maxHeight);
        command.Options.Add(codec);
        command.Options.Add(every);
        command.Options.Add(effort);
        command.Options.Add(audioBitrate);
        hlsOptions.AddTo(command, subs: false);
        command.SetAction(result =>
        {
            HlsCliOptions.Parsed hls = hlsOptions.Parse(session, result, SegmentPlaylists.Hls);
            if (result.GetValue(options.Format) is not null)
            {
                throw new UsageException("hls always writes fragmented MP4 (CMAF) segments; leave out --format.");
            }

            string ladderText = result.GetValue(ladder) ?? "auto";
            bool auto = string.Equals(ladderText, "auto", StringComparison.OrdinalIgnoreCase);
            int? max = result.GetValue(maxHeight);
            if (max is not null && !auto)
            {
                throw new UsageException("--max-height goes with --ladder auto; with heights, leave out the ones you do not want.");
            }

            if (max is < 2)
            {
                throw new UsageException("--max-height takes a height in lines, such as 720.");
            }

            HlsLadder? fixedLadder = auto ? null : ParseLadder(ladderText);
            VideoCodec? videoCodec = result.GetValue(codec) is { } name ? FindCodec(session, name) : null;
            double seconds = result.GetValue(every) is { } everyText ? TimeValue.ParseDuration(everyText, "--every", allowFrames: false).Seconds : 6;
            if (seconds <= 0)
            {
                throw new UsageException("--every takes a length of time, such as 6 or 4s.");
            }

            int? effortValue = result.GetValue(effort) is { } e ? (e is >= 0 and <= 10 ? e : throw new UsageException("--effort must be from 0 to 10.")) : null;
            int? audioRate = result.GetValue(audioBitrate) is { } rate ? (int)Math.Min(int.MaxValue, EncodeCommand.ParseBitrate(rate)) : null;

            BatchOptions batch = options.Batch(session, result);
            List<InputFile> inputs = options.ExpandInputs(session, result);
            string text = result.GetValue(options.Output)
                ?? throw new UsageException("No output: give -o with the folder for the playlists and segments, such as -o stream/ or -o stream/{name}.");
            if (text == "-")
            {
                throw new UsageException("hls writes a folder of files, not standard output: give -o with a folder, such as -o stream/.");
            }

            OutputTemplate output = MediaOptions.CheckTemplate(session, text, inputs, "stream/{name}", part: "part");
            return Batch.Run(session, inputs, batch, input => Run(session, input, inputs.Count, output, fixedLadder, max, videoCodec, TimeSpan.FromSeconds(seconds), effortValue, audioRate, hls));
        });
        return command;
    }

    /// <summary>Parses --ladder: heights separated by commas, each with an optional bitrate after a colon.</summary>
    internal static HlsLadder ParseLadder(string text)
    {
        List<HlsRung> rungs = [];
        foreach (string part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] pieces = part.Split(':', 2, StringSplitOptions.TrimEntries);
            string heightText = pieces[0].TrimEnd('p', 'P');
            if (!int.TryParse(heightText, NumberStyles.None, CultureInfo.InvariantCulture, out int height) || height < 2)
            {
                throw new UsageException($"--ladder '{part}' is not a height; give heights such as 1080,720,480, or auto.");
            }

            long bitrate = pieces.Length > 1 ? EncodeCommand.ParseBitrate(pieces[1]) : DefaultBitrate(height);
            if (rungs.Any(r => r.Height == height))
            {
                throw new UsageException($"--ladder has {height} twice.");
            }

            rungs.Add(new HlsRung(height, bitrate));
        }

        return rungs.Count == 0
            ? throw new UsageException("--ladder needs one or more heights, such as 1080,720,480, or auto.")
            : new HlsLadder(rungs);
    }

    /// <summary>A height's default bitrate: the default ladder's for its heights, else 720p's scaled by area.</summary>
    private static long DefaultBitrate(int height) =>
        HlsLadder.DefaultRungs.FirstOrDefault(r => r.Height == height)?.Bitrate
            ?? Math.Max(100_000, (long)Math.Round(3_000_000 * Math.Pow(height / 720.0, 2) / 1000) * 1000);

    private static VideoCodec FindCodec(VideoSession session, string name)
    {
        string key = name.ToLowerInvariant();
        VideoCodec found = session.Context.Codecs.FirstOrDefault(c => string.Equals(c.Name, key, StringComparison.OrdinalIgnoreCase) || string.Equals(CodecNames.Name(c.CodecId), key, StringComparison.OrdinalIgnoreCase))
            ?? throw new UsageException(key is "h264" or "avc" or "hevc" or "h265"
                ? $"egami-video copies {name} but does not encode it; give --codec vp9 or av1."
                : $"'{name}' is not a codec egami-video knows; hls encodes vp9 and av1.");
        if (!found.CanEncode)
        {
            throw new UsageException($"egami-video can decode {found.Name} but not encode it; hls encodes vp9 and av1.");
        }

        return found.CodecId is CodecIds.Avc or CodecIds.Hevc or CodecIds.Vp9 or CodecIds.Av1
            ? found
            : throw new UsageException($"HLS players do not play {found.Name}; hls encodes vp9 and av1.");
    }

    private static List<string> Run(VideoSession session, InputFile input, int count, OutputTemplate output, HlsLadder? fixedLadder, int? maxHeight, VideoCodec? codec, TimeSpan segment, int? effort, int? audioBitrate, HlsCliOptions.Parsed hls)
    {
        string path = MediaIO.LocalPath(input, "hls");
        string folder = session.ResolvePath(output.Resolve(input, string.Empty).TrimEnd('/', '\\'));
        if (File.Exists(folder))
        {
            throw new UsageException($"-o '{folder}' is a file; hls writes into a folder.");
        }

        MediaInfo info = MediaFile.Probe(path, session.Context);
        VideoTrackInfo video = info.VideoTrack ?? throw new UsageException($"{input.Display}: no video track to encode; it has {TrackSelection.Describe(info.Tracks)}.");
        HlsLadder ladder = fixedLadder ?? HlsLadder.FromSource(Math.Max(2, video.Height), maxHeight);

        List<string> written = [];
        string PathOf(string name)
        {
            string file = Path.GetFullPath(Path.Combine(folder, name), session.WorkingDirectory);
            session.Paths?.Check(file);
            if (!session.InPlace && Batch.SamePath(file, path))
            {
                throw new UsageException($"{input.Display}: {name} would replace the input; give another -o.");
            }

            return file;
        }

        Stream Open(string name)
        {
            string file = PathOf(name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (!written.Contains(file))
            {
                written.Add(file);
                session.Written.Enqueue(file);
            }

            // A playlist that is rewritten replaces the old one whole, so a server never sends half of it.
            return name.EndsWith(".m3u8", StringComparison.Ordinal)
                ? new CutCommands.ReplacingStream(file)
                : new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        }

        void Delete(string name)
        {
            string file = PathOf(name);
            File.Delete(file);
            written.Remove(file);
        }

        HlsWriteOptions? write = hls.Options(subtitles: false, Delete);
        if (hls.Key is { } copy)
        {
            using (Stream key = Open(copy.Name))
            {
                key.Write(copy.Bytes);
            }

            // The key sits next to master.m3u8; each variant's playlist is a folder down.
            write = write! with { Encryption = write.Encryption! with { KeyUri = "../" + copy.Name } };
        }

        HlsLadderOptions ladderOptions = new()
        {
            Codec = codec,
            Effort = effort,
            AudioBitrate = audioBitrate,
            Packager = new HlsPackagerOptions { SegmentDuration = segment, Hls = write, MasterName = hls.Master ?? "master.m3u8" },
        };
        IProgress<MediaProgress>? progress = session.ProgressSink?.For(input, input.Index, count);
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        ladder.Write(path, Open, ladderOptions, session.Context, progress, session.Cancellation);
        session.Info($"{input.Display}: wrote {written.Count} files to {folder} ({string.Join(", ", ladder.Rungs.Where(r => r.Height <= video.Height).Select(r => $"{r.Height}p"))}) in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds:0.0} s");
        return written;
    }
}
