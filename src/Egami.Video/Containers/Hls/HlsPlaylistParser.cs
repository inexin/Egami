using System.Globalization;
using System.Text;

namespace Egami.Video.Containers.Hls;

/// <summary>
/// Reads HLS playlists (draft-pantos-hls-rfc8216bis-22, section 4): lines, tags with attribute lists (4.2), variable
/// substitution (4.3), the media playlist tags (4.4.3 to 4.4.5) and the multivariant playlist tags (4.4.6).
/// </summary>
internal static class HlsPlaylistParser
{
    private const string FormatName = "HLS";

    // Tags read elsewhere or deliberately left out (Low-Latency HLS, date ranges, session data, content steering).
    private static readonly HashSet<string> Ignored = new(StringComparer.Ordinal)
    {
        "EXT-X-PART-INF", "EXT-X-SERVER-CONTROL", "EXT-X-PART", "EXT-X-PRELOAD-HINT", "EXT-X-RENDITION-REPORT", "EXT-X-SKIP",
        "EXT-X-DATERANGE", "EXT-X-SESSION-DATA", "EXT-X-SESSION-KEY", "EXT-X-CONTENT-STEERING", "EXT-X-ALLOW-CACHE",
    };

    public static HlsPlaylist Parse(string text, Uri? baseUri, MediaLimits limits, IReadOnlyDictionary<string, string>? imports)
    {
        if (baseUri is { IsAbsoluteUri: false })
        {
            throw new ArgumentException("The base URI must be absolute.", nameof(baseUri));
        }

        int pos = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;
        State s = new(baseUri, limits, imports);
        int lineNumber = 0;
        bool first = true;
        while (pos < text.Length)
        {
            int end = text.IndexOfAny(['\r', '\n'], pos);
            end = end < 0 ? text.Length : end;
            ReadOnlySpan<char> line = text.AsSpan(pos, end - pos);
            pos = end + 1;
            if (end < text.Length && text[end] == '\r' && pos < text.Length && text[pos] == '\n')
            {
                pos++;
            }

            lineNumber++;
            line = line.TrimEnd(" \t");
            if (first)
            {
                if (!line.StartsWith("#EXTM3U", StringComparison.Ordinal) || (line.Length > 7 && !char.IsWhiteSpace(line[7])))
                {
                    throw new CorruptDataException(FormatName, 0, "The playlist does not start with #EXTM3U.");
                }

                first = false;
                continue;
            }

            if (line.IsEmpty)
            {
                continue;
            }

            try
            {
                if (line[0] == '#')
                {
                    if (line.StartsWith("#EXT", StringComparison.Ordinal))
                    {
                        s.Tag(line[1..].ToString());
                    }

                    continue;
                }

                s.UriLine(s.Substitute(line.ToString()));
            }
            catch (FormatException e)
            {
                throw new CorruptDataException(FormatName, -1, $"Line {lineNumber}: {e.Message}");
            }
        }

        if (first)
        {
            throw new CorruptDataException(FormatName, 0, "The playlist does not start with #EXTM3U.");
        }

        return s.Build();
    }

    /// <summary>Splits an attribute list (4.2) into names and values, quotes removed from quoted strings.</summary>
    public static Dictionary<string, string> Attributes(string list, Func<string, string>? substitute = null)
    {
        Dictionary<string, string> attributes = new(StringComparer.Ordinal);
        int i = 0;
        while (i < list.Length)
        {
            while (i < list.Length && list[i] is ' ' or '\t')
            {
                i++;
            }

            int eq = list.IndexOf('=', i);
            if (eq < 0)
            {
                if (list.AsSpan(i).Trim().Length == 0)
                {
                    break;
                }

                throw new FormatException($"The attribute '{list[i..]}' has no value.");
            }

            string name = list[i..eq].Trim();
            i = eq + 1;
            string value;
            if (i < list.Length && list[i] == '"')
            {
                int close = list.IndexOf('"', i + 1);
                if (close < 0)
                {
                    throw new FormatException($"The value of {name} has no closing quote.");
                }

                value = list[(i + 1)..close];
                value = substitute is null ? value : substitute(value);
                i = close + 1;
                int comma = list.IndexOf(',', i);
                i = comma < 0 ? list.Length : comma + 1;
            }
            else
            {
                int comma = list.IndexOf(',', i);
                value = (comma < 0 ? list[i..] : list[i..comma]).Trim();
                i = comma < 0 ? list.Length : comma + 1;
            }

            if (name.Length > 0)
            {
                attributes.TryAdd(name, value);
            }
        }

        return attributes;
    }

    /// <summary>Reads a decimal number of seconds exactly, as nanoseconds.</summary>
    public static MediaTime Seconds(string value, string what)
    {
        if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out decimal seconds)
            || Math.Abs(seconds) > 1e9m)
        {
            throw new FormatException($"The {what} '{value}' is not a number of seconds.");
        }

        return new MediaTime((long)Math.Round(seconds * 1_000_000_000m), Rational.Nanosecond);
    }

    private static long Integer(string value, string what) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : throw new FormatException($"The {what} '{value}' is not a decimal integer.");

    /// <summary>Reads "n[@o]".</summary>
    private static (long Length, long? Offset) Range(string value)
    {
        int at = value.IndexOf('@');
        long length = Integer(at < 0 ? value : value[..at], "byte range length");
        long? offset = at < 0 ? null : Integer(value[(at + 1)..], "byte range offset");
        if (offset is { } o && length > long.MaxValue - o)
        {
            throw new FormatException($"The byte range '{value}' runs past the largest offset.");
        }

        return (length, offset);
    }

    private sealed class State(Uri? baseUri, MediaLimits limits, IReadOnlyDictionary<string, string>? imports)
    {
        private readonly Dictionary<string, string> _definitions = new(StringComparer.Ordinal);
        private readonly List<HlsVariant> _variants = [];
        private readonly List<HlsVariant> _iFrameVariants = [];
        private readonly List<HlsRendition> _renditions = [];
        private readonly List<HlsSegment> _segments = [];
        private readonly List<string> _unknown = [];
        private readonly List<HlsKey> _keys = [];

        private int _version = 1;
        private bool _multivariant;
        private HlsPlaylistType _type;
        private MediaTime? _targetDuration;
        private long _mediaSequence;
        private long _discontinuitySequence;
        private bool _endList;
        private bool _iFramesOnly;
        private bool _independent;
        private MediaTime? _start;

        // Tags that apply to the next segment.
        private MediaTime? _duration;
        private string? _title;
        private (long Length, long? Offset)? _range;
        private bool _discontinuity;
        private DateTimeOffset? _programDateTime;
        private bool _gap;
        private long? _bitrate;
        private HlsMap? _map;
        private Dictionary<string, string>? _streamInf;
        private Uri? _lastRangeUri;
        private long _lastRangeEnd;
        private long _nextSequence = -1;
        private long _nextDiscontinuity = -1;

        public void Tag(string tag)
        {
            int colon = tag.IndexOf(':');
            string name = colon < 0 ? tag : tag[..colon];
            string value = colon < 0 ? "" : tag[(colon + 1)..];
            switch (name)
            {
                case "EXT-X-VERSION":
                    _version = (int)Math.Min(int.MaxValue, Integer(value, "version"));
                    break;
                case "EXT-X-DEFINE":
                    Define(Attributes(value));
                    break;
                case "EXT-X-INDEPENDENT-SEGMENTS":
                    _independent = true;
                    break;
                case "EXT-X-START":
                    Dictionary<string, string> start = Attributes(value);
                    _start = start.TryGetValue("TIME-OFFSET", out string? offset) ? Seconds(offset, "start offset") : null;
                    break;
                case "EXT-X-TARGETDURATION":
                    _targetDuration = new MediaTime(Integer(value, "target duration"), new Rational(1, 1));
                    break;
                case "EXT-X-MEDIA-SEQUENCE":
                    _mediaSequence = Integer(value, "media sequence number");
                    break;
                case "EXT-X-DISCONTINUITY-SEQUENCE":
                    _discontinuitySequence = Integer(value, "discontinuity sequence number");
                    break;
                case "EXT-X-ENDLIST":
                    _endList = true;
                    break;
                case "EXT-X-PLAYLIST-TYPE":
                    _type = value switch
                    {
                        "VOD" => HlsPlaylistType.Vod,
                        "EVENT" => HlsPlaylistType.Event,
                        _ => throw new FormatException($"The playlist type '{value}' is neither VOD nor EVENT."),
                    };
                    break;
                case "EXT-X-I-FRAMES-ONLY":
                    _iFramesOnly = true;
                    break;
                case "EXTINF":
                    int comma = value.IndexOf(',');
                    _duration = Seconds((comma < 0 ? value : value[..comma]).Trim(), "segment duration");
                    if (_duration.Value.Ticks < 0)
                    {
                        throw new FormatException($"The segment duration '{value}' is negative.");
                    }

                    _title = comma < 0 || comma == value.Length - 1 ? null : value[(comma + 1)..];
                    break;
                case "EXT-X-BYTERANGE":
                    _range = Range(value);
                    break;
                case "EXT-X-DISCONTINUITY":
                    _discontinuity = true;
                    break;
                case "EXT-X-KEY":
                    Key(Attributes(value, Substitute));
                    break;
                case "EXT-X-MAP":
                    Dictionary<string, string> map = Attributes(value, Substitute);
                    if (!map.TryGetValue("URI", out string? mapUri))
                    {
                        throw new FormatException("EXT-X-MAP has no URI.");
                    }

                    HlsByteRange? mapRange = null;
                    if (map.TryGetValue("BYTERANGE", out string? r))
                    {
                        (long length, long? at) = Range(r);
                        mapRange = new HlsByteRange(at ?? 0, length);
                    }

                    _map = new HlsMap { Uri = Resolve(mapUri), Range = mapRange, Keys = [.. _keys] };
                    break;
                case "EXT-X-PROGRAM-DATE-TIME":
                    _programDateTime = DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset pdt)
                        ? pdt
                        : throw new FormatException($"The program date time '{value}' is not an ISO 8601 date.");
                    break;
                case "EXT-X-GAP":
                    _gap = true;
                    break;
                case "EXT-X-BITRATE":
                    _bitrate = Integer(value, "bitrate");
                    break;
                case "EXT-X-MEDIA":
                    _multivariant = true;
                    Media(Attributes(value, Substitute));
                    break;
                case "EXT-X-STREAM-INF":
                    _multivariant = true;
                    _streamInf = Attributes(value, Substitute);
                    break;
                case "EXT-X-I-FRAME-STREAM-INF":
                    _multivariant = true;
                    Dictionary<string, string> iframe = Attributes(value, Substitute);
                    if (!iframe.TryGetValue("URI", out string? iframeUri))
                    {
                        throw new FormatException("EXT-X-I-FRAME-STREAM-INF has no URI.");
                    }

                    Add(_iFrameVariants, Variant(iframe, Resolve(iframeUri)));
                    break;
                default:
                    if (!Ignored.Contains(name))
                    {
                        Add(_unknown, "#" + tag);
                    }

                    break;
            }
        }

        public void UriLine(string line)
        {
            if (_streamInf is { } inf)
            {
                Add(_variants, Variant(inf, Resolve(line)));
                _streamInf = null;
                return;
            }

            if (_duration is not { } duration)
            {
                // A URI with no EXTINF before it: leniently a segment of no known length, as some writers leave it out.
                duration = new MediaTime(0, Rational.Nanosecond);
            }

            Uri uri = Resolve(line);
            HlsByteRange? range = null;
            if (_range is var (length, offset))
            {
                long at = offset ?? (_lastRangeUri is not null && _lastRangeUri == uri ? _lastRangeEnd : 0);
                range = new HlsByteRange(at, length);
                _lastRangeUri = uri;
                _lastRangeEnd = range.Value.End;
            }
            else
            {
                _lastRangeUri = null;
            }

            if (_nextSequence < 0)
            {
                _nextSequence = _mediaSequence;
                _nextDiscontinuity = _discontinuitySequence;
            }

            if (_discontinuity)
            {
                _nextDiscontinuity++;
            }

            Add(_segments, new HlsSegment
            {
                Uri = uri,
                Duration = duration,
                Title = _title,
                Range = range,
                Keys = _keys.Count == 0 ? [] : [.. _keys],
                Map = _map,
                IsDiscontinuity = _discontinuity,
                MediaSequence = _nextSequence++,
                DiscontinuitySequence = _nextDiscontinuity,
                ProgramDateTime = _programDateTime,
                IsGap = _gap,
                Bitrate = _bitrate,
            });
            _duration = null;
            _title = null;
            _range = null;
            _discontinuity = false;
            _programDateTime = null;
            _gap = false;
        }

        public string Substitute(string value)
        {
            int at = value.IndexOf("{$", StringComparison.Ordinal);
            if (at < 0)
            {
                return value;
            }

            StringBuilder result = new();
            int from = 0;
            while (at >= 0)
            {
                int close = value.IndexOf('}', at + 2);
                if (close < 0)
                {
                    break;
                }

                string name = value[(at + 2)..close];
                if (!_definitions.TryGetValue(name, out string? replacement))
                {
                    throw new FormatException($"The variable '{name}' is used but not defined.");
                }

                result.Append(value, from, at - from).Append(replacement);
                if (result.Length > limits.MaxHeaderBytes)
                {
                    throw new LimitExceededException(nameof(MediaLimits.MaxHeaderBytes), limits.MaxHeaderBytes, result.Length);
                }

                from = close + 1;
                at = value.IndexOf("{$", from, StringComparison.Ordinal);
            }

            return result.Append(value, from, value.Length - from).ToString();
        }

        public HlsPlaylist Build() => new()
        {
            BaseUri = baseUri,
            IsMultivariant = _multivariant,
            Version = _version,
            Variants = _variants,
            IFrameVariants = _iFrameVariants,
            Renditions = _renditions,
            Segments = _segments,
            PlaylistType = _type,
            TargetDuration = _targetDuration,
            MediaSequence = _mediaSequence,
            DiscontinuitySequence = _discontinuitySequence,
            HasEndList = _endList,
            IsIFramesOnly = _iFramesOnly,
            IndependentSegments = _independent,
            StartOffset = _start,
            Definitions = _definitions,
            UnknownTags = _unknown,
        };

        private void Add<T>(List<T> list, T item)
        {
            if (list.Count >= limits.MaxIndexEntries)
            {
                throw new LimitExceededException(nameof(MediaLimits.MaxIndexEntries), limits.MaxIndexEntries, list.Count + 1L);
            }

            list.Add(item);
        }

        private Uri Resolve(string text)
        {
            text = text.Trim();
            if (text.Length == 0)
            {
                throw new FormatException("A URI is empty.");
            }

            try
            {
                return baseUri is null ? new Uri(text, UriKind.RelativeOrAbsolute) : new Uri(baseUri, text);
            }
            catch (UriFormatException e)
            {
                throw new FormatException($"'{(text.Length > 200 ? text[..200] : text)}' is not a URI: {e.Message}");
            }
        }

        private void Define(Dictionary<string, string> a)
        {
            if (a.TryGetValue("NAME", out string? name) && a.TryGetValue("VALUE", out string? value))
            {
                _definitions[name] = value;
            }
            else if (a.TryGetValue("QUERYPARAM", out string? query))
            {
                string? found = null;
                if (baseUri is not null)
                {
                    foreach (string pair in baseUri.Query.TrimStart('?').Split('&'))
                    {
                        int eq = pair.IndexOf('=');
                        if (Uri.UnescapeDataString(eq < 0 ? pair : pair[..eq]) == query)
                        {
                            found = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..]);
                            break;
                        }
                    }
                }

                _definitions[query] = found ?? throw new FormatException($"EXT-X-DEFINE imports the query parameter '{query}', which the playlist's URI does not have.");
            }
            else if (a.TryGetValue("IMPORT", out string? import))
            {
                _definitions[import] = imports is not null && imports.TryGetValue(import, out string? imported)
                    ? imported
                    : throw new FormatException($"EXT-X-DEFINE imports '{import}', which the multivariant playlist does not define.");
            }
            else
            {
                throw new FormatException("EXT-X-DEFINE has neither NAME and VALUE, QUERYPARAM nor IMPORT.");
            }
        }

        private void Key(Dictionary<string, string> a)
        {
            if (!a.TryGetValue("METHOD", out string? method))
            {
                throw new FormatException("EXT-X-KEY has no METHOD.");
            }

            if (method == "NONE")
            {
                _keys.Clear();
                return;
            }

            ReadOnlyMemory<byte>? iv = null;
            if (a.TryGetValue("IV", out string? hex))
            {
                iv = Hex(hex);
            }

            HlsKey key = new()
            {
                Method = method,
                Uri = a.TryGetValue("URI", out string? uri) ? Resolve(uri) : null,
                IV = iv,
                KeyFormat = a.GetValueOrDefault("KEYFORMAT", "identity"),
                KeyFormatVersions = a.GetValueOrDefault("KEYFORMATVERSIONS"),
            };
            _keys.RemoveAll(k => k.KeyFormat == key.KeyFormat);
            _keys.Add(key);
        }

        private static byte[] Hex(string value)
        {
            if (!value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || value.Length < 3)
            {
                throw new FormatException($"The IV '{value}' is not a hexadecimal sequence.");
            }

            ReadOnlySpan<char> digits = value.AsSpan(2);
            if (digits.Length > 32)
            {
                throw new FormatException($"The IV '{value}' is longer than 128 bits.");
            }

            // Right-align into 16 bytes, as a 128-bit number.
            byte[] iv = new byte[16];
            for (int i = 0; i < digits.Length; i++)
            {
                int d = HexDigit(digits[digits.Length - 1 - i]);
                iv[15 - (i / 2)] |= (byte)(i % 2 == 0 ? d : d << 4);
            }

            return iv;

            int HexDigit(char c) => c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'f' => c - 'a' + 10,
                >= 'A' and <= 'F' => c - 'A' + 10,
                _ => throw new FormatException($"The IV '{value}' is not a hexadecimal sequence."),
            };
        }

        private void Media(Dictionary<string, string> a)
        {
            HlsRenditionType type = a.GetValueOrDefault("TYPE") switch
            {
                "AUDIO" => HlsRenditionType.Audio,
                "VIDEO" => HlsRenditionType.Video,
                "SUBTITLES" => HlsRenditionType.Subtitles,
                "CLOSED-CAPTIONS" => HlsRenditionType.ClosedCaptions,
                string t => throw new FormatException($"The EXT-X-MEDIA type '{t}' is not AUDIO, VIDEO, SUBTITLES or CLOSED-CAPTIONS."),
                null => throw new FormatException("EXT-X-MEDIA has no TYPE."),
            };
            bool isDefault = a.GetValueOrDefault("DEFAULT") == "YES";
            Add(_renditions, new HlsRendition
            {
                Type = type,
                GroupId = a.TryGetValue("GROUP-ID", out string? group) ? group : throw new FormatException("EXT-X-MEDIA has no GROUP-ID."),
                Name = a.TryGetValue("NAME", out string? name) ? name : throw new FormatException("EXT-X-MEDIA has no NAME."),
                Language = a.GetValueOrDefault("LANGUAGE"),
                AssociatedLanguage = a.GetValueOrDefault("ASSOC-LANGUAGE"),
                Uri = a.TryGetValue("URI", out string? uri) ? Resolve(uri) : null,
                IsDefault = isDefault,
                AutoSelect = isDefault || a.GetValueOrDefault("AUTOSELECT") == "YES",
                IsForced = a.GetValueOrDefault("FORCED") == "YES",
                InstreamId = a.GetValueOrDefault("INSTREAM-ID"),
                Characteristics = a.GetValueOrDefault("CHARACTERISTICS"),
                Channels = a.GetValueOrDefault("CHANNELS"),
            });
        }

        private static HlsVariant Variant(Dictionary<string, string> a, Uri uri)
        {
            int? width = null, height = null;
            if (a.TryGetValue("RESOLUTION", out string? resolution))
            {
                int x = resolution.IndexOf('x', StringComparison.OrdinalIgnoreCase);
                if (x > 0 && int.TryParse(resolution.AsSpan(0, x), NumberStyles.None, CultureInfo.InvariantCulture, out int w)
                    && int.TryParse(resolution.AsSpan(x + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int h))
                {
                    (width, height) = (w, h);
                }
                else
                {
                    throw new FormatException($"The resolution '{resolution}' is not WIDTHxHEIGHT.");
                }
            }

            return new HlsVariant
            {
                Uri = uri,
                Bandwidth = a.TryGetValue("BANDWIDTH", out string? bandwidth) ? Integer(bandwidth, "bandwidth") : 0,
                AverageBandwidth = a.TryGetValue("AVERAGE-BANDWIDTH", out string? average) ? Integer(average, "average bandwidth") : null,
                Codecs = a.GetValueOrDefault("CODECS"),
                Width = width,
                Height = height,
                FrameRate = a.TryGetValue("FRAME-RATE", out string? rate) && double.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out double fps) ? fps : null,
                Audio = a.GetValueOrDefault("AUDIO"),
                Video = a.GetValueOrDefault("VIDEO"),
                Subtitles = a.GetValueOrDefault("SUBTITLES"),
                ClosedCaptions = a.GetValueOrDefault("CLOSED-CAPTIONS"),
                Name = a.GetValueOrDefault("NAME"),
                Attributes = a,
            };
        }
    }
}
