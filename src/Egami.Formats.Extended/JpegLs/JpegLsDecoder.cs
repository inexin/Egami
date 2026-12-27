namespace Egami.Formats.Extended.JpegLs;

/// <summary>
/// Decodes a whole JPEG-LS stream held in memory: the header, then its scans one after another. When one scan holds every
/// component at full size, one line a group, the lines can be taken group by group as they decode (<see cref="Streams"/>); otherwise every scan
/// is decoded into planes first.
/// </summary>
internal sealed class JpegLsDecoder
{
    private readonly byte[] _data;
    private readonly int _length;
    private readonly Action<string, string> _warn;
    private JpegLsScanDecoder? _scan;
    private int _at;

    /// <summary>Reads the header and the first scan header of the stream.</summary>
    public JpegLsDecoder(byte[] data, int length, Action<string, string> warn)
    {
        _data = data;
        _length = length;
        _warn = warn;
        if (length < 2 || data[0] != 0xFF || data[1] != JpegLsMarker.Soi)
        {
            throw new JpegLsDataException("The data does not start with SOI.");
        }

        _at = 2;
        int sos = JpegLsSegments.NextScan(data, length, ref _at, Header, false, warn);
        if (sos < 0)
        {
            throw new JpegLsDataException("The stream has no scan.");
        }

        if (Header.HeightLater && Header.Oversize is not { Height: > 0 })
        {
            Header.Height = FindHeight(sos);
        }

        JpegLsSegments.Finish(Header);

        // The height is fixed from here on: what is allocated follows it, so a later DNL segment does not change it.
        Header.HeightLater = false;
        if (Header.Width <= 0 || Header.Height <= 0)
        {
            throw new JpegLsDataException($"The image size {Header.Width}×{Header.Height} is invalid.");
        }

        Validate();
        _scan = new JpegLsScanDecoder(data, length, sos, Header, warn);
        FirstScan = _scan;

        // The colour transforms apply to interleaved scans only, as CharLS writes and reads them.
        if (_scan.Interleave == 0)
        {
            Header.Transform = JpegLsColorTransform.None;
        }

        // A line group of a line-interleaved scan holds V lines of each component, so only groups of one line are rows.
        Streams = !Header.Subsampled && Header.VMax == 1 && _scan.Components.Count() == Header.Components.Length;
    }

    /// <summary>
    /// Returns the header up to the first scan when its frame gives no height (0 lines and no LSE size), so the height comes
    /// from a DNL segment after the scan data; otherwise <see langword="null"/>.
    /// </summary>
    public static JpegLsHeader? HeightAfterScan(byte[] data, int length)
    {
        JpegLsHeader header = new();
        int at = 2;
        int sos = JpegLsSegments.NextScan(data, length, ref at, header, false, static (_, _) => { });
        return sos >= 0 && header.HeightLater && header.Oversize is not { Height: > 0 } ? header : null;
    }

    /// <summary>Gets what the header says.</summary>
    public JpegLsHeader Header { get; } = new();

    /// <summary>Gets the first scan, which gives NEAR and the interleave mode the details report.</summary>
    public JpegLsScanDecoder FirstScan { get; }

    /// <summary>Gets whether the first scan holds every component at full size, one line a group, so its line groups are whole rows.</summary>
    public bool Streams { get; }

    /// <summary>Decodes the next row of every component into <paramref name="sink"/>; only when <see cref="Streams"/>.</summary>
    public void NextRow(JpegLsLineSink sink, bool strict)
    {
        if (_scan is null || _scan.Done)
        {
            throw new JpegLsDataException("The scan has no more lines.");
        }

        _scan.DecodeGroup(sink, strict);
    }

    /// <summary>
    /// Decodes every scan into <paramref name="sink"/>; components no scan holds are left as they are. A frame codes each
    /// component in one scan (T.87), so scans decode components again only as many times as the frame has components: the work
    /// stays in proportion to the image, however many scans the data holds.
    /// </summary>
    public void DecodeAll(JpegLsLineSink sink, bool strict, CancellationToken cancellationToken = default)
    {
        HashSet<int> seen = [];
        HashSet<int> repeated = [];
        int repeats = 0;
        bool skipped = false;
        while (_scan is not null)
        {
            foreach (JpegLsComponent component in _scan.Components)
            {
                if (!seen.Add(component.Id))
                {
                    repeats++;
                    if (repeated.Add(component.Id))
                    {
                        _warn("ScanRepeated", $"Component {component.Id} is in more than one scan; the later one wins.");
                    }
                }
            }

            while (!_scan.Done)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _scan.DecodeGroup(sink, strict);
            }

            _at = _scan.End;
            _scan = null;
            int sos;
            while ((sos = JpegLsSegments.NextScan(_data, _length, ref _at, Header, true, _warn)) >= 0
                && repeats + Repeated(sos, seen) > Header.Components.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (strict)
                {
                    throw new JpegLsDataException("The scans code components again more times than the frame has components.");
                }

                if (!skipped)
                {
                    skipped = true;
                    _warn("ScanRepeated", "The scans code components again more times than the frame has components; the rest of them were not decoded.");
                }

                _at = EndOfScan(sos);
            }

            if (sos >= 0)
            {
                _scan = new JpegLsScanDecoder(_data, _length, sos, Header, _warn);
            }
        }

        foreach (JpegLsComponent component in Header.Components)
        {
            if (!seen.Contains(component.Id))
            {
                if (strict)
                {
                    throw new JpegLsDataException($"No scan holds component {component.Id}.");
                }

                _warn("ComponentMissing", $"No scan holds component {component.Id}; it is left black.");
            }
        }
    }

    /// <summary>
    /// Returns how many of the components the SOS segment at <paramref name="sos"/> names were decoded before, or are named
    /// twice; 0 for a malformed one, which the scan decoder refuses.
    /// </summary>
    private int Repeated(int sos, HashSet<int> seen)
    {
        int size = (_data[sos] << 8) | _data[sos + 1];
        int count = size > 2 ? _data[sos + 2] : 0;
        if (size < 6 + (2 * count))
        {
            return 0;
        }

        Span<bool> named = stackalloc bool[256];
        named.Clear();
        int repeated = 0;
        for (int i = 0; i < count; i++)
        {
            int id = _data[sos + 3 + (2 * i)];
            if (named[id] || seen.Contains(id))
            {
                repeated++;
            }

            named[id] = true;
        }

        return repeated;
    }

    /// <summary>Returns where the coded data of the scan whose SOS segment is at <paramref name="sos"/> ends, without decoding it.</summary>
    private int EndOfScan(int sos)
    {
        int at = sos + ((_data[sos] << 8) | _data[sos + 1]);
        while (at < _length)
        {
            int ff = _data.AsSpan(at, _length - at).IndexOf((byte)0xFF);
            if (ff < 0 || at + ff + 1 >= _length)
            {
                break;
            }

            // Coded data stuffs a 0 bit after 0xFF, so a marker is 0xFF and a byte of 0x80 or more; restarts are within the scan.
            at += ff;
            byte next = _data[at + 1];
            if (next >= 0x80 && next != 0xFF && next is not (>= JpegLsMarker.Rst0 and <= JpegLsMarker.Rst0 + 7))
            {
                return at;
            }

            at++;
        }

        return _length;
    }

    private void Validate()
    {
        if (Header.Transform != JpegLsColorTransform.None && Header.Components.Length < 3)
        {
            _warn("TransformIgnored", $"The colour transform needs 3 components; this image has {Header.Components.Length}, so it was left off.");
            Header.Transform = JpegLsColorTransform.None;
        }
    }

    /// <summary>Finds the DNL segment that gives the height when the frame header said 0 lines (T.87 C.2.5).</summary>
    private int FindHeight(int sos)
    {
        for (int at = sos; at + 5 < _length; at++)
        {
            if (_data[at] == 0xFF && _data[at + 1] == JpegLsMarker.Dnl && _data[at + 2] == 0 && _data[at + 3] == 4)
            {
                return (_data[at + 4] << 8) | _data[at + 5];
            }
        }

        throw new JpegLsDataException("The frame header gives no height and no DNL segment follows the first scan.");
    }
}
