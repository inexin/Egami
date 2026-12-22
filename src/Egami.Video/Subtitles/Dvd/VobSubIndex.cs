using System.Globalization;

using Egami.Pixels;

namespace Egami.Video.Subtitles.Dvd;

/// <summary>Where one subtitle of a .sub file is, and when it shows.</summary>
/// <param name="Milliseconds">Its time, with the file's delays applied.</param>
/// <param name="Position">The offset of its first pack in the .sub file.</param>
internal readonly record struct VobSubEntry(long Milliseconds, long Position);

/// <summary>One language of a .idx file.</summary>
internal sealed class VobSubTrack(string? language, int stream)
{
    public string? Language { get; } = language;

    /// <summary>Gets the DVD subpicture stream number, 0 to 31, or -1 when the file has no <c>id:</c> line.</summary>
    public int Stream { get; } = stream;

    public List<VobSubEntry> Entries { get; } = [];
}

/// <summary>
/// The text of a VobSub .idx file, which is also what a Matroska <c>S_VOBSUB</c> track's codec private holds: the canvas size,
/// the disc's palette and, in a file, the times and places of the subtitles of each language.
/// </summary>
internal sealed class VobSubIndex
{
    private readonly Rgba8[] _palette = DefaultPalette();

    public int Width { get; private set; }

    public int Height { get; private set; }

    public ReadOnlySpan<Rgba8> Palette => _palette;

    /// <summary>Gets whether the file gave a palette.</summary>
    public bool HasPalette { get; private set; }

    /// <summary>Gets the four colours that replace the palette's, or <see langword="null"/>.</summary>
    public Rgba8[]? Custom { get; private set; }

    public List<VobSubTrack> Tracks { get; } = [];

    public static VobSubIndex Parse(ReadOnlySpan<char> text, long maxEntries)
    {
        VobSubIndex index = new();
        VobSubTrack? track = null;
        long delay = 0, offset = 0, entries = 0;
        foreach (ReadOnlySpan<char> raw in text.EnumerateLines())
        {
            ReadOnlySpan<char> line = raw.Trim().TrimEnd('\0');
            int colon = line.IndexOf(':');
            if (line.IsEmpty || line[0] == '#' || colon < 0)
            {
                continue;
            }

            ReadOnlySpan<char> key = line[..colon].Trim(), value = line[(colon + 1)..].Trim();
            switch (key)
            {
                case "size":
                    int x = value.IndexOf('x');
                    if (x > 0 && int.TryParse(value[..x], NumberStyles.None, CultureInfo.InvariantCulture, out int width)
                        && int.TryParse(value[(x + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int height)
                        && width is > 0 and <= 4096 && height is > 0 and <= 4096)
                    {
                        (index.Width, index.Height) = (width, height);
                    }

                    break;
                case "palette":
                    index.ReadPalette(value);
                    break;
                case "custom colors":
                    index.ReadCustom(value);
                    break;
                case "id":
                    int comma = value.IndexOf(',');
                    ReadOnlySpan<char> language = (comma < 0 ? value : value[..comma]).Trim();
                    int at = value.IndexOf("index:", StringComparison.Ordinal);
                    int stream = at >= 0 && int.TryParse(value[(at + 6)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n < 32
                        ? n : -1;
                    delay = 0;
                    if (index.Tracks.Count < 256)
                    {
                        track = new VobSubTrack(language.IsEmpty || language is "--" ? null : language.ToString(), stream);
                        index.Tracks.Add(track);
                    }

                    break;
                case "delay":
                    // Delays add up within a language.
                    if (TryTime(value, out long more))
                    {
                        delay += more;
                    }

                    break;
                case "time offset":
                    offset = long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long ms) ? Math.Clamp(ms, -1L << 40, 1L << 40)
                        : TryTime(value, out long time) ? time : 0;
                    break;
                case "timestamp":
                    int split = value.IndexOf(',');
                    int file = value.IndexOf("filepos:", StringComparison.Ordinal);
                    if (split > 0 && file >= 0 && TryTime(value[..split], out long stamp)
                        && long.TryParse(value[(file + 8)..].Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long position)
                        && position >= 0 && entries++ < maxEntries)
                    {
                        if (track is null)
                        {
                            track = new VobSubTrack(null, -1);
                            index.Tracks.Add(track);
                        }

                        track.Entries.Add(new VobSubEntry(Math.Clamp(stamp + delay + offset, 0, 1L << 40), position));
                    }

                    break;
            }
        }

        return index;
    }

    /// <summary><c>[+-]hh:mm:ss:ms</c> in milliseconds.</summary>
    private static bool TryTime(ReadOnlySpan<char> text, out long milliseconds)
    {
        milliseconds = 0;
        long sign = 1;
        if (text.Length > 0 && text[0] is '+' or '-')
        {
            sign = text[0] == '-' ? -1 : 1;
            text = text[1..];
        }

        long total = 0;
        int parts = 0;
        foreach (Range range in text.Split(':'))
        {
            if (parts >= 4 || !int.TryParse(text[range].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            {
                return false;
            }

            total = total * (parts == 3 ? 1000 : 60) + value;
            parts++;
        }

        milliseconds = sign * total;
        return parts == 4;
    }

    private void ReadPalette(ReadOnlySpan<char> value)
    {
        int i = 0;
        foreach (Range range in value.Split(','))
        {
            if (i < 16 && TryColor(value[range], out Rgba8 color))
            {
                _palette[i] = color;
                HasPalette = true;
            }

            i++;
        }
    }

    /// <summary><c>ON|OFF, tridx: 0000, colors: rrggbb, rrggbb, rrggbb, rrggbb</c>: a 1 in tridx makes that colour clear.</summary>
    private void ReadCustom(ReadOnlySpan<char> value)
    {
        int clear = value.IndexOf("tridx:", StringComparison.Ordinal);
        int list = value.IndexOf("colors:", StringComparison.Ordinal);
        if (!value.StartsWith("ON", StringComparison.OrdinalIgnoreCase) || clear < 0 || list < 0)
        {
            return;
        }

        ReadOnlySpan<char> transparent = value[(clear + 6)..].TrimStart(), colors = value[(list + 7)..];
        Rgba8[] custom = new Rgba8[4];
        int i = 0;
        foreach (Range range in colors.Split(','))
        {
            if (i < 4 && TryColor(colors[range], out Rgba8 color))
            {
                color.A = i < transparent.Length && transparent[i] == '1' ? (byte)0 : (byte)255;
                custom[i] = color;
            }

            i++;
        }

        Custom = custom;
    }

    private static bool TryColor(ReadOnlySpan<char> text, out Rgba8 color)
    {
        bool ok = uint.TryParse(text.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb) && rgb <= 0xFFFFFF;
        color = new Rgba8((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        return ok;
    }

    /// <summary>For a track without a palette: black, white and greys, so the text still reads.</summary>
    private static Rgba8[] DefaultPalette()
    {
        Rgba8[] palette = new Rgba8[16];
        for (int i = 0; i < 16; i++)
        {
            byte v = (byte)(i == 0 ? 0 : 255 - ((i - 1) * 17));
            palette[i] = new Rgba8(v, v, v, 255);
        }

        return palette;
    }
}
