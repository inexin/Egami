using System.CommandLine;
using System.Globalization;

using Egami.Video.Cli.Host;
using Egami.Video.Containers;
using Egami.Video.Subtitles;

namespace Egami.Video.Cli.Commands;

/// <summary>
/// The HLS options of <c>segment --hls</c>: live and event playlists, AES-128 encryption, byte ranges, I-frame playlists,
/// subtitle files and the program date and time, which become <see cref="HlsWriteOptions"/>.
/// </summary>
internal sealed class HlsCliOptions
{
    private readonly Option<int?> _live = new("--live") { Description = "With --hls: write a live playlist, a window of the last N segments rewritten after each one (it ends with EXT-X-ENDLIST when the input does).", HelpName = "segments" };
    private readonly Option<bool> _event = new("--event") { Description = "With --hls: write an event playlist, rewritten after each segment and keeping every one." };
    private readonly Option<bool> _deleteOld = new("--delete-old") { Description = "With --live: delete the segments that left the window, once another window has passed." };
    private readonly Option<string?> _encrypt = new("--encrypt") { Description = "With --hls: encrypt the segments with AES-128: auto makes a random key, written as key1.key next to the playlists; a file gives the 16-byte key (raw, or 32 hex digits).", HelpName = "keyfile|auto" };
    private readonly Option<string?> _keyUri = new("--key-uri") { Description = "With --encrypt: the key's URI in the playlists. With a key file it is the key's own (default: its file name, and the key is copied next to the playlists); with auto, what goes before key1.key." };
    private readonly Option<int?> _keyRotation = new("--key-rotation") { Description = "With --encrypt auto: start a new random key every N segments (key2.key, key3.key and so on).", HelpName = "N" };
    private readonly Option<bool> _byteRange = new("--byte-range") { Description = "With --hls: put each track in one file (video1.mp4) that the playlists address with byte ranges, instead of a file a segment." };
    private readonly Option<bool> _iframes = new("--iframes") { Description = "With --hls: add an I-frame playlist for each video track, for scrubbing and trick play." };
    private readonly Option<string[]> _subs = new("--subs") { Description = "With --hls: add a subtitle file (.srt, .vtt, .ass) as a WebVTT subtitle rendition; give it once a file. Text subtitle tracks of the input are added anyway.", HelpName = "file", Arity = ArgumentArity.OneOrMore, AllowMultipleArgumentsPerToken = false };
    private readonly Option<string?> _programDateTime = new("--program-date-time") { Description = "With --hls: write EXT-X-PROGRAM-DATE-TIME, from this time (ISO 8601) or, without one, from now.", HelpName = "time", Arity = ArgumentArity.ZeroOrOne };
    private readonly Option<string?> _master = new("--master") { Description = "With --hls: the multivariant playlist's file name. Default master.m3u8.", HelpName = "name" };

    private bool _withSubs = true;

    /// <summary>Adds the options to a command; without <paramref name="subs"/>, all but --subs.</summary>
    public void AddTo(Command command, bool subs = true)
    {
        _withSubs = subs;
        foreach (Option option in new Option[] { _live, _event, _deleteOld, _encrypt, _keyUri, _keyRotation, _byteRange, _iframes, _subs, _programDateTime, _master })
        {
            if (option != _subs || subs)
            {
                command.Options.Add(option);
            }
        }
    }

    /// <summary>Reads the options and checks they fit together; usage errors name the option.</summary>
    public Parsed Parse(VideoSession session, ParseResult result, SegmentPlaylists playlists)
    {
        int? live = result.GetValue(_live);
        bool isEvent = result.GetValue(_event), deleteOld = result.GetValue(_deleteOld), byteRange = result.GetValue(_byteRange), iframes = result.GetValue(_iframes);
        string? encrypt = result.GetValue(_encrypt), keyUri = result.GetValue(_keyUri), master = result.GetValue(_master);
        int? rotation = result.GetValue(_keyRotation);
        string[] subs = _withSubs ? result.GetValue(_subs) ?? [] : [];
        bool dateTime = result.GetResult(_programDateTime) is not null;
        bool any = live is not null || isEvent || deleteOld || byteRange || iframes || encrypt is not null || keyUri is not null || rotation is not null || subs.Length > 0 || dateTime || master is not null;
        if (!any)
        {
            return new Parsed(null, [], null, null);
        }

        if ((playlists & SegmentPlaylists.Hls) == 0)
        {
            throw new UsageException("--live, --event, --delete-old, --encrypt, --key-uri, --key-rotation, --byte-range, --iframes, --subs, --program-date-time and --master go with --hls.");
        }

        bool dash = (playlists & SegmentPlaylists.Dash) != 0;
        if (dash && (byteRange || encrypt is not null || deleteOld))
        {
            throw new UsageException("--dash does not go with --byte-range, --encrypt or --delete-old: DASH cannot describe them; write HLS alone.");
        }

        if (live is not null && isEvent)
        {
            throw new UsageException("--live and --event are two kinds of playlist: give one.");
        }

        if (live is < 1)
        {
            throw new UsageException("--live takes the number of segments the playlist lists, 1 or more, such as --live 6.");
        }

        if (deleteOld && live is null)
        {
            throw new UsageException("--delete-old goes with --live.");
        }

        if (deleteOld && byteRange)
        {
            throw new UsageException("--delete-old does not go with --byte-range: a track's segments share one file.");
        }

        if (iframes && encrypt is not null)
        {
            throw new UsageException("--iframes does not go with --encrypt: egami-video writes I-frame playlists for clear segments only.");
        }

        if ((keyUri is not null || rotation is not null) && encrypt is null)
        {
            throw new UsageException("--key-uri and --key-rotation go with --encrypt.");
        }

        HlsEncryption? encryption = null;
        KeyCopy? copy = null;
        if (encrypt == "auto")
        {
            if (rotation is < 1)
            {
                throw new UsageException("--key-rotation takes a number of segments, 1 or more.");
            }

            encryption = new HlsEncryption { KeyUri = keyUri, KeyRotation = rotation ?? 0 };
        }
        else if (encrypt is not null)
        {
            if (rotation is not null)
            {
                throw new UsageException("--key-rotation needs --encrypt auto: egami-video makes the new keys.");
            }

            string path = session.ResolvePath(encrypt);
            session.Paths?.Check(Path.GetFullPath(path));
            byte[] key = ReadKey(path, encrypt);
            if (keyUri is null)
            {
                copy = new KeyCopy(Path.GetFileName(path), key);
            }

            encryption = new HlsEncryption { Key = key, KeyUri = keyUri ?? Path.GetFileName(path) };
        }

        DateTimeOffset? start = null;
        if (dateTime)
        {
            string? text = result.GetValue(_programDateTime);
            start = text is null ? DateTimeOffset.UtcNow
                : DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed) ? parsed
                : throw new UsageException($"--program-date-time takes an ISO 8601 time such as 2026-12-08T12:00:00Z, not '{text}'.");
        }

        List<SubtitleDocument> documents = [];
        foreach (string file in subs)
        {
            string path = session.ResolvePath(file);
            session.Paths?.Check(Path.GetFullPath(path));
            documents.Add(SubtitleDocument.Load(path, null, session.Context));
        }

        HlsWriteOptions options = new()
        {
            PlaylistType = live is not null ? HlsPlaylistType.None : isEvent ? HlsPlaylistType.Event : HlsPlaylistType.Vod,
            WindowSegments = live ?? 6,
            DeleteOldSegments = deleteOld,
            ByteRanges = byteRange,
            IFramePlaylists = iframes,
            Encryption = encryption,
            ProgramDateTime = start,
        };
        return new Parsed(options, documents, copy, master);
    }

    private static byte[] ReadKey(string path, string shown)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UsageException($"--encrypt {shown}: {e.Message}");
        }

        if (bytes.Length == 16)
        {
            return bytes;
        }

        string text = System.Text.Encoding.ASCII.GetString(bytes).Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            text = text[2..];
        }

        if (text.Length == 32 && text.All(Uri.IsHexDigit))
        {
            return Convert.FromHexString(text);
        }

        throw new UsageException($"--encrypt {shown}: a key file holds the 16 bytes of the key, or 32 hex digits; it has {bytes.Length} bytes.");
    }

    /// <summary>A key file to copy next to the playlists, so the output plays as it is.</summary>
    internal sealed record KeyCopy(string Name, byte[] Bytes);

    /// <summary>What the options ask for: the writer's options (null when none was given), subtitle files, a key to copy and the master playlist's name.</summary>
    internal sealed record Parsed(HlsWriteOptions? Hls, IReadOnlyList<SubtitleDocument> Subtitles, KeyCopy? Key, string? Master)
    {
        /// <summary>
        /// Gets the writer's options: none when nothing asked for HLS options and there are no subtitles, so the output stays as
        /// before; with subtitles, at least the defaults, since the writer takes subtitle tracks only with HLS options.
        /// </summary>
        public HlsWriteOptions? Options(bool subtitles, Action<string> delete) =>
            Hls is { } hls ? hls with { Delete = delete } : subtitles ? new HlsWriteOptions() : null;
    }
}
