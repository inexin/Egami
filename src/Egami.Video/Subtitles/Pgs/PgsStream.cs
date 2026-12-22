using System.Buffers;
using System.Buffers.Binary;

using Egami.Pixels;

namespace Egami.Video.Subtitles.Pgs;

/// <summary>
/// Reads a presentation graphics stream segment by segment. Palettes and objects build up over an epoch; each display set's
/// composition says which of them show, where, until the next display set. A cue is made each time what shows changes.
/// </summary>
internal sealed class PgsStream(MediaContext context, int? trackNumber)
{
    private const int PaletteSegment = 0x14;
    private const int ObjectSegment = 0x15;
    private const int CompositionSegment = 0x16;
    private const int WindowSegment = 0x17;
    private const int EndSegment = 0x80;
    private const int EpochStart = 0x80;
    private const int MaxSide = 4096;
    private const int MaxObjects = 64;
    private const int MaxObjectBytes = 16 << 20;
    private const long DefaultDuration = 10 * 90_000;
    private static readonly Rational Clock = new(1, 90_000);

    private readonly Dictionary<int, Palette> _palettes = [];
    private readonly Dictionary<int, PgsImage> _images = [];
    private readonly Dictionary<int, Rect> _windows = [];
    private readonly List<PictureEntry> _entries = [];
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private Fragments? _fragments;
    private Composition? _composition;
    private PgsPictureLook? _shown;
    private long _shownSince, _last;

    /// <summary>Gets the video size the compositions name, or an empty size before the first.</summary>
    public Size Canvas { get; private set; }

    /// <summary>Reads segments as a Matroska block or an MPEG-TS packet holds them: a type, a length and the segment, repeated.</summary>
    public void Read(ReadOnlySpan<byte> data, MediaTime time)
    {
        long at;
        try
        {
            at = time.Rescale(Clock).Ticks;
        }
        catch (OverflowException)
        {
            return;
        }

        while (data.Length >= 3)
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[1..]);
            if (3 + length > data.Length)
            {
                Warn("A subtitle segment is cut off.");
                return;
            }

            Segment(data[0], data.Slice(3, length), at);
            data = data[(3 + length)..];
        }
    }

    /// <summary>
    /// Reads a .sup file: each segment after "PG", its presentation and decoding times on the 90 kHz clock, its type and its
    /// length.
    /// </summary>
    public void ReadFile(Stream file)
    {
        byte[] header = new byte[13], body = new byte[1 << 16];
        while (true)
        {
            int read = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (read == 0)
            {
                return;
            }

            if (read < header.Length || header[0] != 'P' || header[1] != 'G')
            {
                Warn("The .sup file has bytes that are no segment; reading stopped there.");
                return;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(11));
            if (file.ReadAtLeast(body.AsSpan(0, length), length, throwOnEndOfStream: false) < length)
            {
                Warn("The .sup file ends inside a segment.");
                return;
            }

            Segment(header[10], body.AsSpan(0, length), BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(2)));
        }
    }

    /// <summary>Ends the stream and gives its cues. What still shows lasts as long as <paramref name="duration"/>, or 10 seconds.</summary>
    public List<PictureEntry> Finish(MediaTime? duration = null)
    {
        Show();
        if (_shown is not null)
        {
            long length = DefaultDuration;
            if (duration is MediaTime d && d > MediaTime.Zero && d.Seconds < 24 * 3600)
            {
                length = d.Rescale(Clock).Ticks;
            }

            Close(Math.Max(_shownSince, _last) + length);
        }

        return _entries;
    }

    private void Segment(int type, ReadOnlySpan<byte> data, long time)
    {
        switch (type)
        {
            case CompositionSegment:
                // A display set without an end still counts.
                Show();
                _composition = ReadComposition(data, time);
                _last = time;
                break;
            case WindowSegment:
                ReadWindows(data);
                break;
            case PaletteSegment:
                ReadPalette(data);
                break;
            case ObjectSegment:
                ReadObject(data);
                break;
            case EndSegment:
                Show();
                break;
        }
    }

    private Composition? ReadComposition(ReadOnlySpan<byte> data, long time)
    {
        if (data.Length < 11)
        {
            Warn("A subtitle composition is too short.");
            return null;
        }

        int width = BinaryPrimitives.ReadUInt16BigEndian(data), height = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
        if (Canvas.Width == 0 && width is > 0 and <= MaxSide && height is > 0 and <= MaxSide)
        {
            Canvas = new Size(width, height);
        }

        if ((data[7] & 0xC0) == EpochStart)
        {
            _palettes.Clear();
            _images.Clear();
            _windows.Clear();
            _fragments = null;
        }

        int count = data[10];
        List<PgsObject> objects = [];
        ReadOnlySpan<byte> rest = data[11..];
        for (int i = 0; i < count && i < MaxObjects; i++)
        {
            bool cropped = rest.Length >= 8 && (rest[3] & 0x80) != 0;
            int size = cropped ? 16 : 8;
            if (rest.Length < size)
            {
                Warn("A subtitle composition is cut off.");
                break;
            }

            Rect? crop = cropped
                ? new Rect(
                    BinaryPrimitives.ReadUInt16BigEndian(rest[8..]), BinaryPrimitives.ReadUInt16BigEndian(rest[10..]),
                    BinaryPrimitives.ReadUInt16BigEndian(rest[12..]), BinaryPrimitives.ReadUInt16BigEndian(rest[14..]))
                : null;
            objects.Add(new PgsObject(
                BinaryPrimitives.ReadUInt16BigEndian(rest), rest[2], (rest[3] & 0x40) != 0,
                BinaryPrimitives.ReadUInt16BigEndian(rest[4..]), BinaryPrimitives.ReadUInt16BigEndian(rest[6..]), crop));
            rest = rest[size..];
        }

        return new Composition(time, data[9], objects);
    }

    private void ReadWindows(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        int count = data[0];
        data = data[1..];
        for (int i = 0; i < count && data.Length >= 9; i++, data = data[9..])
        {
            _windows[data[0]] = new Rect(
                BinaryPrimitives.ReadUInt16BigEndian(data[1..]), BinaryPrimitives.ReadUInt16BigEndian(data[3..]),
                BinaryPrimitives.ReadUInt16BigEndian(data[5..]), BinaryPrimitives.ReadUInt16BigEndian(data[7..]));
        }
    }

    /// <summary>A palette's id and version, then entries of a number, Y, Cr, Cb and alpha.</summary>
    private void ReadPalette(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            return;
        }

        if (!_palettes.TryGetValue(data[0], out Palette? palette))
        {
            _palettes[data[0]] = palette = new Palette();
        }

        // Cues already made keep the colours they had.
        if (palette.Shared)
        {
            _palettes[data[0]] = palette = new Palette(palette.Colors);
        }

        // Video above standard definition is BT.709, the rest BT.601, both with limited range.
        bool hd = Canvas.Height > 576;
        for (data = data[2..]; data.Length >= 5; data = data[5..])
        {
            palette.Colors[data[0]] = ToRgba(data[1], data[2], data[3], data[4], hd);
        }
    }

    private static Rgba8 ToRgba(int y, int cr, int cb, int alpha, bool hd)
    {
        if (alpha == 0)
        {
            return default;
        }

        // Fixed point with 16 fraction bits.
        int luma = (y - 16) * 76309;
        cr -= 128;
        cb -= 128;
        int r = hd ? luma + (117489 * cr) : luma + (104597 * cr);
        int g = hd ? luma - (13975 * cb) - (34925 * cr) : luma - (25675 * cb) - (53279 * cr);
        int b = hd ? luma + (138438 * cb) : luma + (132201 * cb);
        return new Rgba8(Byte(r), Byte(g), Byte(b), (byte)alpha);

        static byte Byte(int value) => (byte)Math.Clamp((value + 32768) >> 16, 0, 255);
    }

    /// <summary>
    /// An object's id, version and first and last flags; the first piece then has the length of what follows, the width and
    /// the height. The run-length data goes on through the following pieces.
    /// </summary>
    private void ReadObject(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            return;
        }

        int id = BinaryPrimitives.ReadUInt16BigEndian(data), flags = data[3];
        data = data[4..];
        if ((flags & 0x80) != 0)
        {
            _fragments = null;
            if (data.Length < 7)
            {
                return;
            }

            int length = ((data[0] << 16) | (data[1] << 8) | data[2]) - 4;
            int width = BinaryPrimitives.ReadUInt16BigEndian(data[3..]), height = BinaryPrimitives.ReadUInt16BigEndian(data[5..]);
            if (length is < 0 or > MaxObjectBytes || width is 0 or > MaxSide || height is 0 or > MaxSide)
            {
                Warn("A subtitle picture has an impossible size.");
                return;
            }

            _fragments = new Fragments(id, width, height, length);
            data = data[7..];
        }

        if (_fragments is not Fragments fragments || fragments.Id != id)
        {
            Warn("A piece of a subtitle picture has no start.");
            return;
        }

        fragments.Add(data);
        if ((flags & 0x40) != 0)
        {
            if (!fragments.Complete)
            {
                Warn("A subtitle picture is missing data.");
            }

            _images[id] = new PgsImage(fragments.Width, fragments.Height, fragments.ToArray());
            _fragments = null;
        }
    }

    /// <summary>Ends a display set: makes what it composes the picture that shows, from its time.</summary>
    private void Show()
    {
        if (_composition is not Composition composition)
        {
            return;
        }

        _composition = null;
        List<PgsPlacement> placements = [];
        _palettes.TryGetValue(composition.PaletteId, out Palette? palette);
        foreach (PgsObject shown in composition.Objects)
        {
            if (palette is null || !_images.TryGetValue(shown.Id, out PgsImage? image))
            {
                Warn("A subtitle composition names a picture or a palette that was not sent.");
                continue;
            }

            // The part of the object shown, from where the composition puts it, within its window and the canvas.
            Rect source = shown.Crop ?? new Rect(0, 0, image.Width, image.Height);
            source = source.Intersect(new Rect(0, 0, image.Width, image.Height));
            Rect place = new Rect(shown.X, shown.Y, source.Width, source.Height).Intersect(new Rect(0, 0, Canvas.Width, Canvas.Height));
            if (_windows.TryGetValue(shown.WindowId, out Rect window))
            {
                place = place.Intersect(window);
            }

            if (place.Width <= 0 || place.Height <= 0)
            {
                continue;
            }

            palette.Shared = true;
            placements.Add(new PgsPlacement(image, palette.Colors, source.X + place.X - shown.X, source.Y + place.Y - shown.Y, place, shown.Forced));
        }

        PgsPictureLook? look = placements.Count > 0 ? new PgsPictureLook([.. placements]) : null;

        // Acquisition points repeat what already shows.
        if (look is not null && _shown is not null && look.SameAs(_shown))
        {
            return;
        }

        Close(composition.Time);
        _shown = look;
        _shownSince = composition.Time;
    }

    private void Close(long end)
    {
        if (_shown is null)
        {
            return;
        }

        if (end > _shownSince && _shownSince is > -(1L << 60) and < 1L << 60)
        {
            if (_entries.Count >= context.Limits.MaxIndexEntries)
            {
                Warn("The stream has more subtitles than the limit; the rest are left out.");
            }
            else
            {
                PictureSubtitleCue cue = new(new MediaTime(_shownSince, Clock), new MediaTime(end, Clock), _shown.Forced);
                _entries.Add(new PictureEntry(cue, _shown));
            }
        }

        _shown = null;
    }

    private void Warn(string message)
    {
        // Once per kind: a damaged stream repeats itself.
        if (_warned.Add(message))
        {
            PictureLook.Warn(context, message, trackNumber);
        }
    }

    private sealed class Palette
    {
        public Palette() => Colors = new Rgba8[256];

        public Palette(Rgba8[] colors) => Colors = [.. colors];

        public Rgba8[] Colors { get; }

        /// <summary>Gets or sets whether a cue draws with these colours, so that they must not change.</summary>
        public bool Shared { get; set; }
    }

    /// <summary>An object coming in pieces. The buffer grows with what arrives, not with what the first piece claims.</summary>
    private sealed class Fragments(int id, int width, int height, int length)
    {
        private readonly ArrayBufferWriter<byte> _data = new();

        public int Id { get; } = id;

        public int Width { get; } = width;

        public int Height { get; } = height;

        public bool Complete => _data.WrittenCount == length;

        public void Add(ReadOnlySpan<byte> data) => _data.Write(data[..Math.Min(data.Length, length - _data.WrittenCount)]);

        public byte[] ToArray() => _data.WrittenSpan.ToArray();
    }

    private sealed record Composition(long Time, int PaletteId, List<PgsObject> Objects);

    private readonly record struct PgsObject(int Id, int WindowId, bool Forced, int X, int Y, Rect? Crop);
}
