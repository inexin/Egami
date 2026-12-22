using System.Buffers;
using System.Buffers.Binary;

using Egami.Pixels;

namespace Egami.Video.Subtitles.Dvb;

/// <summary>
/// Reads a DVB subtitle stream (ETSI EN 300 743) segment by segment. Regions and CLUTs build up over an epoch and objects
/// draw into the regions; the page composition says which regions show, where. A cue is made each time what shows changes, and
/// a page goes away when its time-out passes.
/// </summary>
internal sealed class DvbStream
{
    private const int PageSegment = 0x10;
    private const int RegionSegment = 0x11;
    private const int ClutSegment = 0x12;
    private const int ObjectSegment = 0x13;
    private const int DisplaySegment = 0x14;
    private const int DisparitySegment = 0x15;
    private const int AlternativeClutSegment = 0x16;
    private const int EndSegment = 0x80;
    private const int ModeChange = 2;
    private const int MaxSide = 4096;
    private const int MaxRegions = 64;
    private const int MaxObjects = 256;
    private const long MaxRegionPixels = 64 << 20;
    private const long DefaultTimeOut = 10 * 90_000;
    private static readonly Rational Clock = new(1, 90_000);

    private readonly MediaContext _context;
    private readonly int? _trackNumber;
    private readonly int _ancillaryPage = -1;
    private readonly Dictionary<int, DvbRegion> _regions = [];
    private readonly Dictionary<int, DvbClut> _cluts = [];
    private readonly List<PictureEntry> _entries = [];
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private readonly ArrayBufferWriter<byte> _buffer = new();
    private (int Region, int X, int Y)[] _page = [];
    private int _compositionPage = -1;
    private DvbPictureLook? _shown;
    private long _shownSince, _expires, _setTime, _timeOut = DefaultTimeOut;
    private bool _pending, _acquired;
    private long _regionPixels, _kept;

    // Pixels that may still be filled, drawn and kept: it grows with what is read, so that a small damaged stream cannot keep
    // a decoder busy for long.
    private long _work = 1L << 28;
    private Rect? _window;

    /// <summary>Creates a reader of the pages a track names in its codec private data: two ids of two bytes each.</summary>
    public DvbStream(MediaContext context, int? trackNumber, ReadOnlySpan<byte> codecPrivate)
    {
        _context = context;
        _trackNumber = trackNumber;
        if (codecPrivate.Length >= 4)
        {
            _compositionPage = BinaryPrimitives.ReadUInt16BigEndian(codecPrivate);
            _ancillaryPage = BinaryPrimitives.ReadUInt16BigEndian(codecPrivate[2..]);
        }
    }

    /// <summary>Gets the display the subtitles were made for: what a display definition segment says, else 720x576.</summary>
    public Size Canvas { get; private set; } = new(720, 576);

    /// <summary>Reads the segments of a packet, which all belong to the display set of its time.</summary>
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

        if (at is <= -(1L << 60) or >= 1L << 60)
        {
            return;
        }

        // A display set without an end still counts.
        if (_pending && at != _setTime)
        {
            Show();
        }

        _setTime = at;
        _work += 8192L * data.Length;

        // The data identifier and stream id of a PES packet, when a container kept them.
        if (data.Length >= 3 && data[0] == 0x20 && data[1] == 0 && data[2] == 0x0F)
        {
            data = data[2..];
        }

        while (data.Length >= 6 && data[0] == 0x0F)
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
            if (6 + length > data.Length)
            {
                Warn("A subtitle segment is cut off.");
                return;
            }

            Segment(data[1], BinaryPrimitives.ReadUInt16BigEndian(data[2..]), data.Slice(6, length).ToArray());
            data = data[(6 + length)..];
        }
    }

    /// <summary>Ends the stream and gives its cues. What still shows lasts until its page times out.</summary>
    public List<PictureEntry> Finish()
    {
        if (_pending)
        {
            Show();
        }

        Close(_expires);
        return _entries;
    }

    private void Segment(int type, int page, byte[] data)
    {
        // Without page ids from the container, the first composition names the service.
        if (_compositionPage < 0 && type == PageSegment)
        {
            _compositionPage = page;
        }

        if (_compositionPage >= 0 && page != _compositionPage && page != _ancillaryPage)
        {
            return;
        }

        switch (type)
        {
            case PageSegment when page == _compositionPage:
                ReadPage(data);
                break;
            case RegionSegment:
                ReadRegion(data);
                break;
            case ClutSegment:
                ReadClut(data);
                break;
            case AlternativeClutSegment:
                ReadAlternativeClut(data);
                break;
            case ObjectSegment:
                ReadObject(data);
                break;
            case DisplaySegment:
                ReadDisplay(data);
                break;
            case DisparitySegment:
                Warn("The subtitles have 3D depth, which is not drawn.");
                break;
            case EndSegment:
                if (_pending)
                {
                    Show();
                }

                break;
        }
    }

    private void ReadDisplay(ReadOnlySpan<byte> data)
    {
        if (data.Length < 5)
        {
            return;
        }

        int width = BinaryPrimitives.ReadUInt16BigEndian(data[1..]) + 1, height = BinaryPrimitives.ReadUInt16BigEndian(data[3..]) + 1;
        if (width > MaxSide || height > MaxSide)
        {
            Warn("The subtitles' display has an impossible size.");
            return;
        }

        // Cues count from one display: the first one named.
        if (_entries.Count == 0 && _shown is null)
        {
            Canvas = new Size(width, height);
        }

        _window = null;
        if ((data[0] & 0x08) != 0 && data.Length >= 13)
        {
            int left = BinaryPrimitives.ReadUInt16BigEndian(data[5..]), right = BinaryPrimitives.ReadUInt16BigEndian(data[7..]);
            int top = BinaryPrimitives.ReadUInt16BigEndian(data[9..]), bottom = BinaryPrimitives.ReadUInt16BigEndian(data[11..]);
            if (right >= left && bottom >= top)
            {
                _window = new Rect(left, top, right - left + 1, bottom - top + 1);
            }
        }
    }

    private void ReadPage(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            return;
        }

        _timeOut = data[0] == 0 ? DefaultTimeOut : data[0] * 90_000L;
        int state = data[1] >> 2 & 3;
        if (state == ModeChange)
        {
            _regions.Clear();
            _cluts.Clear();
            _regionPixels = 0;
        }

        _acquired |= state != 0;
        List<(int, int, int)> regions = [];
        for (data = data[2..]; data.Length >= 6 && regions.Count < MaxRegions; data = data[6..])
        {
            // A region shows in one place: naming it again would only draw it, and keep it, many times over.
            int id = data[0];
            if (!regions.Exists(r => r.Item1 == id))
            {
                regions.Add((id, BinaryPrimitives.ReadUInt16BigEndian(data[2..]), BinaryPrimitives.ReadUInt16BigEndian(data[4..])));
            }
        }

        _page = [.. regions];
        _pending = true;
    }

    private void ReadRegion(ReadOnlySpan<byte> data)
    {
        if (data.Length < 10)
        {
            return;
        }

        int id = data[0], width = BinaryPrimitives.ReadUInt16BigEndian(data[2..]), height = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        int depth = data[6] >> 2 & 7;
        if (width is 0 or > MaxSide || height is 0 or > MaxSide || depth is < 1 or > 3)
        {
            Warn("A subtitle region has an impossible size or depth.");
            return;
        }

        _pending = true;
        bool added = false;
        if (!_regions.TryGetValue(id, out DvbRegion? region) || region.Width != width || region.Height != height || region.Depth != depth)
        {
            long pixels = _regionPixels + ((long)width * height) - (region is null ? 0 : (long)region.Width * region.Height);
            if ((region is null && _regions.Count >= MaxRegions) || pixels > Math.Min(MaxRegionPixels, _context.Egami.Limits.MaxPixels))
            {
                Warn("The subtitle regions are over the pixel limit; some are not drawn.");
                return;
            }

            _regionPixels = pixels;
            _regions[id] = region = new DvbRegion(width, height, depth);
            added = true;
        }

        region.Clut = data[7];

        // A decoder starting here fills the region with its colour whether or not the flag asks (annex A.0).
        if (((data[1] & 0x08) != 0 || added) && Spend(region.Pixels.Length))
        {
            int color = depth switch { 3 => data[8], 2 => data[9] >> 4, _ => data[9] >> 2 & 3 };
            region.Pixels.AsSpan().Fill((byte)color);
            region.Bitmap = null;
        }

        region.Objects.Clear();
        for (data = data[10..]; data.Length >= 6 && region.Objects.Count < MaxObjects;)
        {
            int objectId = BinaryPrimitives.ReadUInt16BigEndian(data), type = data[2] >> 6, source = data[2] >> 4 & 3;
            DvbObjectPlace place = new(objectId, BinaryPrimitives.ReadUInt16BigEndian(data[2..]) & 0xFFF, BinaryPrimitives.ReadUInt16BigEndian(data[4..]) & 0xFFF);
            if (type is 1 or 2)
            {
                Warn("The subtitles have text objects, which are not drawn.");
                data = data[Math.Min(8, data.Length)..];
                continue;
            }

            if (source == 0)
            {
                region.Objects.Add(place);
            }
            else
            {
                Warn("The subtitles name objects built into a receiver, which are not drawn.");
            }

            data = data[6..];
        }
    }

    /// <summary>A CLUT id and version, then entries: a number, flags for the tables it goes in, and Y, Cr, Cb and T.</summary>
    private void ReadClut(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            return;
        }

        if (!_cluts.TryGetValue(data[0], out DvbClut? clut))
        {
            _cluts[data[0]] = clut = new DvbClut();
        }

        _pending = true;
        for (data = data[2..]; data.Length >= 4;)
        {
            int entry = data[0], flags = data[1];
            int y, cr, cb, t;
            if ((flags & 1) != 0)
            {
                if (data.Length < 6)
                {
                    break;
                }

                (y, cr, cb, t) = (data[2], data[3], data[4], data[5]);
                data = data[6..];
            }
            else
            {
                // The top 6, 4, 4 and 2 bits.
                int packed = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
                (y, cr, cb, t) = (packed >> 10 << 2, (packed >> 6 & 15) << 4, (packed >> 2 & 15) << 4, (packed & 3) << 6);
                data = data[4..];
            }

            // Y zero is see-through; else T is how much of the video shows. The colours are BT.601 at any size (4.2.3).
            Rgba8 color = y == 0 ? default : PictureLook.ToRgba(y, cr, cb, 255 - t, hd: false);
            if ((flags & 0x80) != 0)
            {
                clut.Set(1, entry, color);
            }

            if ((flags & 0x40) != 0)
            {
                clut.Set(2, entry, color);
            }

            if ((flags & 0x20) != 0)
            {
                clut.Set(3, entry, color);
            }
        }
    }

    /// <summary>
    /// A CLUT id and version, the coding of the entries, then Y, Cb, Cr and T of entries 0 and up (7.2.8). It gives a CLUT
    /// family its colours in another colour system; only the HDR ones are kept, as SDR video takes the CLUT definition's.
    /// </summary>
    private void ReadAlternativeClut(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            return;
        }

        // Entries of up to 256 colours, coded as YCbCr, of 8 or 10 bits; anything else and the segment is ignored.
        int parameters = BinaryPrimitives.ReadUInt16BigEndian(data[2..]), depth = parameters >> 9 & 7, range = parameters & 0xFF;
        if (parameters >> 12 != 0 || depth > 1 || range is not (2 or 3))
        {
            return;
        }

        if (!_cluts.TryGetValue(data[0], out DvbClut? clut))
        {
            _cluts[data[0]] = clut = new DvbClut();
        }

        _pending = true;
        Rgba16[] table = new Rgba16[256];
        data = data[4..];
        int size = depth == 0 ? 4 : 5;
        for (int entry = 0; entry < table.Length && data.Length >= size; entry++, data = data[size..])
        {
            if (depth == 0)
            {
                table[entry] = PictureLook.ToRgba16(data[0], data[1], data[2], data[3], 8);
                continue;
            }

            ulong packed = ((ulong)BinaryPrimitives.ReadUInt32BigEndian(data) << 8) | data[4];
            table[entry] = PictureLook.ToRgba16((int)(packed >> 30), (int)(packed >> 20) & 1023, (int)(packed >> 10) & 1023, (int)packed & 1023, 10);
        }

        clut.SetAlternative(range == 2 ? 16 : 18, table);
    }

    /// <summary>An object's id, then how it is coded: run-length coded fields, or one zlib stream.</summary>
    private void ReadObject(byte[] data)
    {
        if (data.Length < 3)
        {
            return;
        }

        int id = BinaryPrimitives.ReadUInt16BigEndian(data), method = data[2] >> 2 & 3;
        bool nonModifying = (data[2] & 0x02) != 0;
        int top = 0, bottom = 0, width = 0, height = 0, count = 0;
        switch (method)
        {
            case 0 when data.Length >= 7:
                top = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(3));
                bottom = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(5));
                if (7 + top + bottom > data.Length)
                {
                    Warn("A subtitle object is cut off.");
                    return;
                }

                break;
            case 2 when data.Length >= 9:
                width = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(3));
                height = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(5));
                count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(7));
                if (width is 0 or > MaxSide || height is 0 or > MaxSide || 9 + count > data.Length)
                {
                    Warn("A subtitle object is cut off.");
                    return;
                }

                break;
            case 1:
                Warn("The subtitles have text objects, which are not drawn.");
                return;
            case 0 or 2:
                Warn("A subtitle object is cut off.");
                return;
            default:
                Warn("A subtitle object is coded in a way that is not known.");
                return;
        }

        _pending = true;
        foreach (DvbRegion region in _regions.Values)
        {
            foreach (DvbObjectPlace place in region.Objects)
            {
                if (place.Id != id)
                {
                    continue;
                }

                // What drawing can cost: the lines of the object that are in the region, or its data when that is more.
                long cost = method == 2
                    ? (long)width * Math.Min(height, region.Height)
                    : Math.Min((long)region.Width * region.Height, 512L * (top + bottom));
                if (!Spend(cost + data.Length))
                {
                    return;
                }

                bool whole;
                if (method == 2)
                {
                    whole = DvbObject.DrawProgressive(data, 9, count, width, height, region, place.X, place.Y, nonModifying);
                }
                else
                {
                    // Without data of its own, the bottom field repeats the top one.
                    ReadOnlySpan<byte> first = data.AsSpan(7, top), second = bottom == 0 ? first : data.AsSpan(7 + top, bottom);
                    whole = DvbObject.DrawField(first, region, place.X, place.Y, nonModifying)
                        & DvbObject.DrawField(second, region, place.X, place.Y + 1, nonModifying);
                }

                if (!whole)
                {
                    Warn("A subtitle object is damaged.");
                }

                region.Bitmap = null;
            }
        }
    }

    private bool Spend(long pixels)
    {
        if (_work < pixels)
        {
            Warn("The subtitles ask for more drawing than their size allows; some are not drawn.");
            return false;
        }

        _work -= pixels;
        return true;
    }

    /// <summary>Ends a display set: makes what the page now composes the picture that shows, from its time.</summary>
    private void Show()
    {
        _pending = false;
        if (_shown is not null && _setTime >= _expires)
        {
            Close(_expires);
        }

        List<DvbPlacement> placements = [];
        Rect window = _window ?? new Rect(0, 0, Canvas.Width, Canvas.Height);
        foreach ((int id, int x, int y) in _page)
        {
            if (!_regions.TryGetValue(id, out DvbRegion? region))
            {
                // A stream joined part way names regions it has not sent yet.
                if (_acquired)
                {
                    Warn("A subtitle page names a region that was not sent.");
                }

                continue;
            }

            if (!_cluts.TryGetValue(region.Clut, out DvbClut? clut))
            {
                _cluts[region.Clut] = clut = new DvbClut();
            }

            if (region.Bitmap is null)
            {
                if (!Spend(region.Pixels.Length))
                {
                    continue;
                }

                region.Bitmap = DvbBitmap.Encode(region.Width, region.Height, region.Pixels, _buffer);
            }

            Rgba8[] colors = clut.Share(region.Depth);
            if (region.Bitmap.Shows(colors))
            {
                // Alternative CLUTs go with 8-bit entries (7.2.4).
                bool deep = region.Depth == 3;
                placements.Add(new DvbPlacement(region.Bitmap, colors, window.X + x, window.Y + y, window, deep ? clut.Alternative(16) : null, deep ? clut.Alternative(18) : null));
            }
        }

        DvbPictureLook? look = placements.Count > 0 ? new DvbPictureLook([.. placements]) : null;
        _expires = _setTime + _timeOut;

        // Acquisition points repeat what already shows.
        if (look is not null && _shown is not null && look.SameAs(_shown))
        {
            return;
        }

        Close(_setTime);
        if (look is null)
        {
            return;
        }

        foreach (DvbPlacement placement in look.Placements)
        {
            _kept += placement.Bitmap.Length;
        }

        _shown = look;
        _shownSince = _setTime;
    }

    private void Close(long end)
    {
        if (_shown is null)
        {
            return;
        }

        if (end > _shownSince)
        {
            if (_entries.Count >= _context.Limits.MaxIndexEntries || _kept > _context.Egami.Limits.MaxPixels)
            {
                Warn("The stream has more subtitles than the limit; the rest are left out.");
            }
            else
            {
                PictureSubtitleCue cue = new(new MediaTime(_shownSince, Clock), new MediaTime(end, Clock), Forced: false);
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
            PictureLook.Warn(_context, message, _trackNumber);
        }
    }
}
