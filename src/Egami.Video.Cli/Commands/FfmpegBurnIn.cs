using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using Egami.Video.Cli.Host;

namespace Egami.Video.Cli.Commands;

/// <summary>
/// ffmpeg mode's <c>-vf subtitles=...</c> and <c>-vf ass=...</c> (Subtitle Burn-in Plan, PR B4): <c>egami-video subs burn</c>
/// with the filter's options. subtitles takes filename (f), original_size, fontsdir, alpha, charenc, stream_index (si),
/// force_style and wrap_unicode; ass takes filename, original_size, fontsdir, alpha and shaping. A deinterlace filter (yadif,
/// bwdif) may come with it; with other filters the line is an edit with the subtitles effect (<see cref="FfmpegEdit"/>). Built from FFmpeg's published filter documentation only.
/// </summary>
internal static partial class FfmpegBurnIn
{
    private static readonly string[] SubtitlesOptions = ["filename", "original_size", "fontsdir", "alpha", "charenc", "stream_index", "force_style", "wrap_unicode"];

    private static readonly string[] AssOptions = ["filename", "original_size", "fontsdir", "alpha", "shaping"];

    /// <summary>Whether the line's <c>-vf</c> chain has a subtitles or ass filter.</summary>
    public static bool Wants(FfmpegLine line) => line.VideoFilter is { } chain && RawChain(chain).Any(f => Name(f) is "subtitles" or "ass");

    /// <summary>The <c>subs burn</c> command for the line, which <see cref="Wants"/> said has a subtitles or ass filter.</summary>
    public static string[] Translate(FfmpegLine line, VideoSession session, string input, List<string> outputWords, List<string> common)
    {
        List<string> raw = RawChain(line.VideoFilter!);
        string[] burns = [.. raw.Where(f => Name(f) is "subtitles" or "ass")];
        if (burns.Length > 1)
        {
            throw FfmpegMode.Unsupported($"-vf {line.VideoFilter}", why: "one subtitles or ass filter is");
        }

        string filter = burns[0];
        string name = Name(filter);
        raw.Remove(filter);
        line.VideoFilter = raw.Count > 0 ? string.Join(',', raw) : null;
        List<string> deinterlace = FfmpegTranslator.TakeDeinterlace(line, session);
        if (line.VideoFilter is { } rest)
        {
            throw FfmpegMode.Unsupported($"-vf {name} with {rest}", why: "egami-video subs burn draws into the decoded frames, deinterlaced first by yadif or bwdif");
        }

        if (line.Inputs.Count != 1 || line.AudioFilter is not null || line.ComplexFilter is not null)
        {
            throw FfmpegMode.Unsupported($"-vf {name} with {(line.Inputs.Count != 1 ? "several inputs" : line.AudioFilter is not null ? "-af" : "-filter_complex")}", why: "egami-video subs burn draws into one input's video and copies its sound");
        }

        if (line.Maps.Count > 0)
        {
            throw FfmpegMode.Unsupported($"-vf {name} with -map", why: "egami-video subs burn encodes every frame of the first video track and copies the other tracks");
        }

        CheckWholeVideo(line, $"-vf {name}");
        Dictionary<string, string> options = Options(name, filter);
        List<string> words = ["subs", "burn", input, File(name, options), .. outputWords, .. OptionWords(name, options, session)];
        if (options.TryGetValue("charenc", out string? charenc))
        {
            words.AddRange(["--encoding", charenc]);
        }

        AddEncoding(words, line, $"-vf {name}", line.NoAudio, line.NoSubtitles);
        return [.. words, .. deinterlace, .. common];
    }

    /// <summary>
    /// Whether the line's filter graph overlays a subtitle stream, as <c>-filter_complex "[0:v][0:s]overlay"</c> burns picture
    /// subtitles in.
    /// </summary>
    public static bool WantsOverlay(FfmpegLine line) =>
        line.ComplexFilter is { } graph && graph.Contains("overlay", StringComparison.Ordinal) && SubtitlePad().IsMatch(graph);

    /// <summary>The <c>subs burn</c> command for a line <see cref="WantsOverlay"/> said overlays a subtitle stream.</summary>
    public static string[] TranslateOverlay(FfmpegLine line, VideoSession session, List<string> inputs, List<string> outputWords, List<string> common)
    {
        string what = $"-filter_complex {line.ComplexFilter}";
        Match graph = SubtitleOverlay().Match(line.ComplexFilter!.Trim());
        if (!graph.Success || graph.Groups["args"].Value.Trim() is not ("" or "0:0" or "x=0:y=0"))
        {
            throw FfmpegMode.Unsupported(what, why: "a subtitle stream is overlaid as [0:v][0:s]overlay, with no scaling or position: egami-video places picture subtitles itself (subs burn --picture-fit)");
        }

        int source = int.Parse(graph.Groups["input"].Value, CultureInfo.InvariantCulture);
        if (source > 1 || inputs.Count != source + 1)
        {
            throw FfmpegMode.Unsupported(what, why: "the subtitles are a track of the video ([0:s]) or of the second input ([1:s])");
        }

        if (line.VideoFilter is not null || line.AudioFilter is not null)
        {
            throw FfmpegMode.Unsupported($"{what} with {(line.VideoFilter is not null ? "-vf" : "-af")}", why: "egami-video subs burn draws into the decoded frames and copies the sound");
        }

        CheckWholeVideo(line, what);
        string? label = graph.Groups["label"].Success ? $"[{graph.Groups["label"].Value}]" : null;
        bool noAudio = line.NoAudio, noSubtitles = line.NoSubtitles;
        if (label is not null || line.Maps.Count > 0)
        {
            // As ffmpeg does, -map writes the streams it names and no others.
            if (label is not null && !line.Maps.Contains(label))
            {
                throw new UsageException($"The filter graph's output {label} needs -map \"{label}\".");
            }

            if (line.Maps.FirstOrDefault(m => m != label && m is not ("0:a" or "0:a?" or "0:s" or "0:s?")) is { } other)
            {
                throw FfmpegMode.Unsupported($"-map {other} with {what}", why: "egami-video subs burn copies all of the video's audio (-map 0:a) and subtitle tracks (-map 0:s), or none");
            }

            noAudio |= !line.Maps.Any(m => m.StartsWith("0:a", StringComparison.Ordinal));
            noSubtitles |= !line.Maps.Any(m => m.StartsWith("0:s", StringComparison.Ordinal));
        }

        List<string> words = ["subs", "burn", inputs[0], inputs[source], .. outputWords];
        if (graph.Groups["track"].Success)
        {
            words.AddRange(["--subtitle-track", graph.Groups["track"].Value]);
        }

        AddEncoding(words, line, what, noAudio, noSubtitles);
        return [.. words, .. common];
    }

    [GeneratedRegex(@"\[\d+:s(:\d+)?\]")]
    private static partial Regex SubtitlePad();

    [GeneratedRegex(@"^\[0(:v(:0)?)?\]\s*\[(?<input>\d):s(:(?<track>\d{1,4}))?\]\s*overlay(=(?<args>[^\[\],;]*))?(\[(?<label>[^\[\],;]+)\])?$")]
    private static partial Regex SubtitleOverlay();

    /// <summary>Refuses cuts and the options subs burn has no way to follow.</summary>
    private static void CheckWholeVideo(FfmpegLine line, string filter)
    {
        if (line.Inputs.Any(i => (i.Start ?? i.To ?? i.Duration ?? i.Offset) is not null) || (line.Start ?? line.To ?? line.Duration) is not null)
        {
            throw FfmpegMode.Unsupported($"{filter} with a cut", why: "egami-video subs burn draws the whole video; cut it first (egami-video trim), and shift the subtitles with egami-video subs shift");
        }

        if (line.Rate is not null || line.Size is not null || line.Frames is not null || line.Format is "null" or "image2"
            || line.Metadata.Count > 0 || line.MapMetadata is not null || line.MapChapters is not null || line.NoVideo)
        {
            string what = line.Rate is not null ? "-r" : line.Size is not null ? "-s" : line.Frames is not null ? "-frames:v"
                : line.Format is "null" or "image2" ? $"-f {line.Format}" : line.NoVideo ? "-vn" : "-metadata";
            throw FfmpegMode.Unsupported($"{filter} with {what}", why: "egami-video subs burn encodes every frame of the first video track and copies the other tracks");
        }
    }

    /// <summary>The words for the line's codecs, quality and left-out tracks.</summary>
    private static void AddEncoding(List<string> words, FfmpegLine line, string filter, bool noAudio, bool noSubtitles)
    {
        if (line.Codecs.TryGetValue("v", out string? codec) || line.Codecs.TryGetValue(string.Empty, out codec))
        {
            words.AddRange(codec == "copy"
                ? throw new UsageException($"{filter} draws into the picture, which -c copy or -c:v copy keeps as it is; drop one of them.")
                : ["--codec", FfmpegTranslator.VideoCodec(codec)]);
        }

        if (line.Codecs.TryGetValue("a", out string? audio) && audio != "copy")
        {
            throw FfmpegMode.Unsupported($"-c:a {audio} with {filter}", why: "egami-video subs burn copies the audio (-c:a copy)");
        }

        if (line.Codecs.TryGetValue("s", out string? subtitle) && subtitle != "copy")
        {
            throw FfmpegMode.Unsupported($"-c:s {subtitle} with {filter}", why: "egami-video subs burn copies the subtitle tracks (-c:s copy), or leaves them out with -sn");
        }

        if (line.Quality is { } quality)
        {
            words.AddRange(["--quality", FfmpegTranslator.QualityFromQscale(quality)]);
        }

        if (noAudio)
        {
            words.Add("--no-audio");
        }

        if (noSubtitles)
        {
            words.Add("--no-subtitles");
        }
    }

    /// <summary>
    /// The text of the edit effect that does what a subtitles or ass filter in an editing graph does, from its arguments as the
    /// graph hands them over: <c>subtitles file [options]</c>, with paths that hold spaces in double quotes.
    /// </summary>
    internal static string EffectText(string name, string? arguments, VideoSession session)
    {
        Dictionary<string, string> options = ParseArguments(name, arguments);
        if (options.ContainsKey("charenc"))
        {
            throw FfmpegMode.Unsupported($"{name} charenc in an edit", why: "an edit reads subtitle files as UTF-8 or by their byte order mark; convert it first with egami-video subs convert --encoding");
        }

        string[] words = ["subtitles", File(name, options), .. OptionWords(name, options, session)];
        return string.Join(' ', words.Select(w => w.Contains(' ', StringComparison.Ordinal) ? $"\"{w}\"" : w));
    }

    private static string File(string name, Dictionary<string, string> options) =>
        options.TryGetValue("filename", out string? path) && path.Length > 0
            ? path
            : throw FfmpegMode.Unsupported($"-vf {name}", why: "it needs the subtitles file: subtitles=subs.srt");

    /// <summary>The options of subs burn and the subtitles effect for a filter's options, the file and charenc left out.</summary>
    private static List<string> OptionWords(string name, Dictionary<string, string> options, VideoSession session)
    {
        List<string> words = [];
        foreach ((string key, string value) in options)
        {
            switch (key)
            {
                case "original_size":
                    words.AddRange(["--original-size", value]);
                    break;
                case "fontsdir":
                    words.AddRange(["--fonts-dir", value]);
                    break;
                case "stream_index":
                    words.AddRange(["--subtitle-track", value]);
                    break;
                case "force_style":
                    words.AddRange(["--force-style", value]);
                    break;
                case "alpha" when value is not ("0" or "false"):
                    throw FfmpegMode.Unsupported($"{name} alpha={value}", why: "egami-video draws into video frames, which carry no alpha");
                case "shaping" when value is "simple":
                    session.Warn("ass shaping=simple: egami-video always shapes text fully, as shaping=complex does.");
                    break;
                case "wrap_unicode" when value is "0" or "false":
                    session.Warn("subtitles wrap_unicode=0: egami-video always breaks lines by the Unicode rules, as wrap_unicode=1 does.");
                    break;
            }
        }

        return words;
    }

    /// <summary>A filter's name: the text before its first <c>=</c>.</summary>
    private static string Name(string filter)
    {
        int equals = filter.IndexOf('=', StringComparison.Ordinal);
        return (equals < 0 ? filter : filter[..equals]).Trim();
    }

    /// <summary>The options of a subtitles or ass filter by their full names, read by FFmpeg's documented positional order.</summary>
    private static Dictionary<string, string> Options(string name, string filter)
    {
        // FFmpeg reads a filter's text twice: the graph takes one level of quotes and escapes off, then the option parser
        // splits at the colons left and takes the next level off each part.
        int equals = filter.IndexOf('=', StringComparison.Ordinal);
        return ParseArguments(name, equals < 0 ? null : Unquote(filter[(equals + 1)..]));
    }

    /// <summary>The options of a subtitles or ass filter from its arguments as the filter graph hands them over.</summary>
    internal static Dictionary<string, string> ParseArguments(string name, string? arguments)
    {
        string[] names = name == "ass" ? AssOptions : SubtitlesOptions;
        Dictionary<string, string> options = new(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(arguments))
        {
            return options;
        }

        int next = 0;
        foreach (string part in SplitArguments(arguments))
        {
            int at = KeyEnd(part);
            string key;
            string value;
            if (at > 0)
            {
                key = Unquote(part[..at]).Trim() switch
                {
                    "f" => "filename",
                    "si" when name == "subtitles" => "stream_index",
                    var k => k,
                };
                value = Unquote(part[(at + 1)..]);
                if (!names.Contains(key))
                {
                    throw FfmpegMode.Unsupported($"{name} option {key}", why: $"{name} takes {string.Join(", ", names)}");
                }
            }
            else
            {
                if (next >= names.Length)
                {
                    throw FfmpegMode.Unsupported($"{name}={arguments}", why: $"{name} takes {names.Length} options");
                }

                key = names[next];
                value = Unquote(part);
            }

            next = Array.IndexOf(names, key) + 1;
            options[key] = value;
        }

        return options;
    }

    /// <summary>
    /// Where the key of a <c>key=value</c> option ends, or -1 for a value given by position: a file name such as <c>a=b.srt</c>
    /// is taken by position only when what comes before the <c>=</c> is no option name, as FFmpeg does.
    /// </summary>
    private static int KeyEnd(string part)
    {
        int equals = -1;
        char quote = '\0';
        for (int i = 0; i < part.Length; i++)
        {
            char c = part[i];
            if (c == '\\')
            {
                i++;
            }
            else if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c == '\'')
            {
                quote = c;
            }
            else if (c == '=')
            {
                equals = i;
                break;
            }
        }

        return equals > 0 && part[..equals].All(c => char.IsAsciiLetterLower(c) || c == '_') ? equals : -1;
    }

    /// <summary>The filters of a chain as written, split at the commas outside quotes and not escaped, quotes and escapes kept.</summary>
    internal static List<string> RawChain(string chain)
    {
        List<string> filters = [];
        StringBuilder current = new();
        char quote = '\0';
        for (int i = 0; i < chain.Length; i++)
        {
            char c = chain[i];
            if (c == '\\' && i + 1 < chain.Length)
            {
                current.Append(c).Append(chain[++i]);
                continue;
            }

            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c == '\'')
            {
                quote = c;
            }
            else if (c == ',')
            {
                filters.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        filters.Add(current.ToString().Trim());
        return filters;
    }

    /// <summary>A filter's arguments split at the colons outside quotes and not escaped, so <c>'C:/subs/a.srt'</c> stays whole.</summary>
    private static List<string> SplitArguments(string arguments)
    {
        List<string> parts = [];
        StringBuilder current = new();
        char quote = '\0';
        for (int i = 0; i < arguments.Length; i++)
        {
            char c = arguments[i];
            if (c == '\\' && i + 1 < arguments.Length)
            {
                current.Append(c).Append(arguments[++i]);
                continue;
            }

            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c == '\'')
            {
                quote = c;
            }
            else if (c == ':')
            {
                parts.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        parts.Add(current.ToString());
        return parts;
    }

    /// <summary>A value with one level of single quotes taken off and its backslash escapes undone, as FFmpeg reads filter text.</summary>
    private static string Unquote(string value)
    {
        StringBuilder text = new();
        char quote = '\0';
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                else
                {
                    text.Append(c);
                }
            }
            else if (c == '\'')
            {
                quote = c;
            }
            else if (c == '\\' && i + 1 < value.Length)
            {
                text.Append(value[++i]);
            }
            else
            {
                text.Append(c);
            }
        }

        return text.ToString().Trim();
    }
}
