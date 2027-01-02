using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Egami.Metadata;

/// <summary>
/// A parsed EXIF block (a TIFF structure, CIPA DC-008): the tags of IFD0, the EXIF, GPS and interoperability sub-IFDs and IFD1
/// with its thumbnail, with typed getters for the common ones. An unedited block writes back byte for byte; after an edit it is
/// laid out again, keeping the maker note at its old offset, since maker notes often hold offsets of their own.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ApiExamples.cs" region="exif-values"/>
/// </example>
public sealed class ExifData
{
    private const ushort ExifPointer = 0x8769;
    private const ushort GpsPointer = 0x8825;
    private const ushort InteropPointer = 0xA005;
    private const ushort ThumbnailOffset = 0x0201;
    private const ushort ThumbnailLength = 0x0202;
    private const ushort StripOffsets = 0x0111;
    private const ushort StripByteCounts = 0x0117;

    private readonly List<ExifEntry>[] _ifds = [[], [], [], [], []];
    private readonly List<string> _warnings = [];
    private byte[] _original = [];
    private bool _edited;

    /// <summary>Creates an empty block, little-endian, to fill with <see cref="Set(ExifKey, string)"/> and the other setters.</summary>
    public ExifData()
    {
        _edited = true;
    }

    private ExifData(bool bigEndian)
    {
        IsBigEndian = bigEndian;
    }

    /// <summary>Gets whether values are stored big-endian (Motorola order) rather than little-endian (Intel order).</summary>
    public bool IsBigEndian { get; }

    /// <summary>
    /// Gets whether the block was damaged when read: an offset outside it, a loop between IFDs, or more data than allowed. What
    /// could be read is available; the original bytes are kept and written back unless the block is edited.
    /// </summary>
    public bool IsDamaged { get; private set; }

    /// <summary>Gets what was wrong with a damaged block, and what changed when an edited block was written, as sentences.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Gets every entry, IFD by IFD (IFD0, EXIF, GPS, interoperability, IFD1), in the order stored.</summary>
    public IReadOnlyList<ExifEntry> Entries => [.. _ifds.SelectMany(ifd => ifd)];

    // The lengths of an uncompressed thumbnail's strips, which Thumbnail holds one after another; null for a JPEG thumbnail.
    private int[]? _strips;

    // What to say once the block is laid out again, without the values that were not read.
    private string? _leftOut;

    /// <summary>Gets the embedded thumbnail (usually a small JPEG; an uncompressed one is its strips' bytes), or empty.</summary>
    public ReadOnlyMemory<byte> Thumbnail { get; private set; }

    /// <summary>Gets or sets the orientation (IFD0 0x0112). Missing or out-of-range values read as <see cref="ImageOrientation.Normal"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value set is not one of the EXIF values 1 to 8.</exception>
    public ImageOrientation Orientation
    {
        get => TryGet(ExifKey.Orientation, out ExifEntry? entry) && entry.Type is ExifType.Short or ExifType.Long && entry.Count > 0
            && entry.AsInteger() is >= 1 and <= 8 and long value ? (ImageOrientation)value : ImageOrientation.Normal;
        set => Set(ExifKey.Orientation, value is >= ImageOrientation.Normal and <= ImageOrientation.Rotate270
            ? (ushort)value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "The orientation must be one of the EXIF values 1 to 8."));
    }

    /// <summary>Gets when the photo was taken: <see cref="ExifKey.DateTimeOriginal"/>, else <see cref="ExifKey.DateTime"/>, or <see langword="null"/>.</summary>
    public DateTime? DateTaken => Date(ExifKey.DateTimeOriginal) ?? Date(ExifKey.DateTime);

    /// <summary>Gets the camera maker, or <see langword="null"/>.</summary>
    public string? CameraMake => Text(ExifKey.Make);

    /// <summary>Gets the camera model, or <see langword="null"/>.</summary>
    public string? CameraModel => Text(ExifKey.Model);

    /// <summary>Gets the GPS position, or <see langword="null"/> when the block has no complete latitude and longitude.</summary>
    public GeoPosition? Location
    {
        get
        {
            if (Degrees(ExifKey.GpsLatitude) is not double latitude || Degrees(ExifKey.GpsLongitude) is not double longitude)
            {
                return null;
            }

            latitude = Text(ExifKey.GpsLatitudeRef) == "S" ? -latitude : latitude;
            longitude = Text(ExifKey.GpsLongitudeRef) == "W" ? -longitude : longitude;
            double? altitude = null;
            if (TryGet(ExifKey.GpsAltitude, out ExifEntry? entry) && entry.Count > 0 && !ExifEntry.IsText(entry.Type)
                && entry.AsDouble() is double meters && !double.IsNaN(meters))
            {
                // 0 and 1 are above and below the ellipsoid, and EXIF 3.0's 2 and 3 above and below sea level.
                bool below = TryGet(ExifKey.GpsAltitudeRef, out ExifEntry? reference) && reference.Count > 0
                    && reference.Type is ExifType.Byte or ExifType.Short or ExifType.Long or ExifType.Undefined && reference.AsInteger() is 1 or 3;
                altitude = below ? -meters : meters;
            }

            return new GeoPosition(latitude, longitude, altitude);
        }
    }

    /// <summary>
    /// Reads an EXIF block: a TIFF header and its IFDs, without the "Exif\0\0" prefix JPEG puts before it. Never throws: values past
    /// <see cref="SafetyLimits.MaxMetadataBytes"/> in all are dropped and the block is marked damaged.
    /// </summary>
    /// <param name="tiff">The block.</param>
    /// <param name="limits">The limits whose <see cref="SafetyLimits.MaxMetadataBytes"/> caps the values copied. Defaults to <see cref="SafetyLimits.Default"/>.</param>
    /// <returns>The parsed block; <see cref="IsDamaged"/> says whether it was all readable.</returns>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ApiExamples.cs" region="exif-parse"/>
    /// </example>
    public static ExifData Parse(ReadOnlySpan<byte> tiff, SafetyLimits? limits = null) => Parse(tiff, (limits ?? SafetyLimits.Default).MaxMetadataBytes);

    /// <summary>Returns the entry for <paramref name="key"/>, if the block has it.</summary>
    /// <param name="key">The tag and IFD.</param>
    /// <param name="entry">The entry, or <see langword="null"/>.</param>
    /// <returns>Whether the block has the tag.</returns>
    public bool TryGet(ExifKey key, [NotNullWhen(true)] out ExifEntry? entry)
    {
        entry = _ifds[(int)key.Ifd].Find(e => e.Key == key);
        return entry is not null;
    }

    /// <summary>
    /// Sets a text value: ASCII type, with other characters stored as UTF-8, as many programs do. The Windows XP tags are stored
    /// as UTF-16 in BYTE values, as Explorer writes them, and the encoded strings (<see cref="ExifKey.UserComment"/>,
    /// <see cref="ExifKey.GpsProcessingMethod"/>, <see cref="ExifKey.GpsAreaInformation"/>) as UNDEFINED with an ASCII prefix when
    /// the text is ASCII and a UNICODE one otherwise.
    /// </summary>
    /// <param name="key">The tag and IFD.</param>
    /// <param name="value">The text.</param>
    public void Set(ExifKey key, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (ExifStrings.IsXp(key))
        {
            byte[] utf16 = ExifStrings.EncodeXp(value);
            Put(key, ExifType.Byte, utf16.Length, utf16);
            return;
        }

        if (ExifStrings.IsEncoded(key))
        {
            byte[] encoded = ExifStrings.EncodeEncoded(value, IsBigEndian);
            Put(key, ExifType.Undefined, encoded.Length, encoded);
            return;
        }

        byte[] bytes = [.. Encoding.UTF8.GetBytes(value), 0];
        Put(key, ExifType.Ascii, bytes.Length, bytes);
    }

    /// <summary>Sets a 16-bit unsigned value (SHORT type).</summary>
    /// <param name="key">The tag and IFD.</param>
    /// <param name="value">The value.</param>
    public void Set(ExifKey key, ushort value)
    {
        byte[] bytes = new byte[2];
        if (IsBigEndian)
        {
            BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        }

        Put(key, ExifType.Short, 1, bytes);
    }

    /// <summary>Sets a 32-bit unsigned value (LONG type).</summary>
    /// <param name="key">The tag and IFD.</param>
    /// <param name="value">The value.</param>
    public void Set(ExifKey key, uint value)
    {
        byte[] bytes = new byte[4];
        WriteUInt32(bytes, value);
        Put(key, ExifType.Long, 1, bytes);
    }

    /// <summary>Sets one or more fractions: RATIONAL type, or SRATIONAL when any part is negative.</summary>
    /// <param name="key">The tag and IFD.</param>
    /// <param name="values">The fractions; each part must fit 32 bits.</param>
    /// <exception cref="ArgumentException"><paramref name="values"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A numerator or denominator does not fit 32 bits.</exception>
    public void Set(ExifKey key, params ReadOnlySpan<ExifFraction> values)
    {
        if (values.IsEmpty)
        {
            throw new ArgumentException("At least one value is needed.", nameof(values));
        }

        bool signed = false;
        foreach (ExifFraction f in values)
        {
            signed |= f.Numerator < 0 || f.Denominator < 0;
        }

        byte[] bytes = new byte[values.Length * 8];
        for (int i = 0; i < values.Length; i++)
        {
            WriteUInt32(bytes.AsSpan(i * 8), Part(values[i].Numerator, signed));
            WriteUInt32(bytes.AsSpan((i * 8) + 4), Part(values[i].Denominator, signed));
        }

        Put(key, signed ? ExifType.SRational : ExifType.Rational, values.Length, bytes);
    }

    /// <summary>Sets a value of any type from its raw bytes, in this block's byte order.</summary>
    /// <param name="key">The tag and IFD.</param>
    /// <param name="type">The TIFF type.</param>
    /// <param name="value">The bytes: a whole number of values of <paramref name="type"/>.</param>
    /// <exception cref="ArgumentException">The type is unknown or the bytes are not a whole number of values.</exception>
    public void Set(ExifKey key, ExifType type, ReadOnlySpan<byte> value)
    {
        int size = ExifEntry.Size(type);
        if (size == 0 || value.Length % size != 0)
        {
            throw new ArgumentException($"{value.Length} bytes are not a whole number of {type} values.", nameof(value));
        }

        Put(key, type, value.Length / size, value.ToArray());
    }

    /// <summary>
    /// Removes a tag. Removing <see cref="ExifKey.GpsInfo"/> or <see cref="ExifKey.ExifInfo"/> removes that whole sub-IFD.
    /// </summary>
    /// <param name="key">The tag and IFD.</param>
    /// <returns>Whether anything was removed.</returns>
    public bool Remove(ExifKey key)
    {
        bool removed;
        if (key == ExifKey.GpsInfo)
        {
            removed = _ifds[(int)ExifIfd.Gps].Count > 0;
            _ifds[(int)ExifIfd.Gps].Clear();
        }
        else if (key == ExifKey.ExifInfo)
        {
            removed = _ifds[(int)ExifIfd.Exif].Count + _ifds[(int)ExifIfd.Interoperability].Count > 0;
            _ifds[(int)ExifIfd.Exif].Clear();
            _ifds[(int)ExifIfd.Interoperability].Clear();
        }
        else
        {
            removed = _ifds[(int)key.Ifd].RemoveAll(e => e.Key == key) > 0;
        }

        _edited |= removed;
        return removed;
    }

    /// <summary>Sets the IFD1 thumbnail, a JPEG file, for tools that build test and benchmark files.</summary>
    internal void SetThumbnail(ReadOnlyMemory<byte> jpeg)
    {
        if (_strips is not null)
        {
            RemoveThumbnail();
        }

        Thumbnail = jpeg.ToArray();

        // The size, layout and strip tags of an earlier thumbnail do not describe this one.
        _ifds[(int)ExifIfd.Thumbnail].RemoveAll(e => e.Key.Tag is 0x0100 or 0x0101 or 0x0102 or 0x0106 or 0x0111 or 0x0115 or 0x0116 or 0x0117 or 0x011C);
        Set(new ExifKey(0x0103, ExifIfd.Thumbnail), (ushort)6);
        _edited = true;
    }

    /// <summary>
    /// Decodes the IFD1 thumbnail with Egami's JPEG reader under the context's safety limits. The pixels are as stored: apply the
    /// main image's orientation (<see cref="Orientation"/>) to show it upright.
    /// </summary>
    /// <param name="context">The context whose limits apply. Defaults to <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The thumbnail, or <see langword="null"/> when there is no JPEG thumbnail (uncompressed ones are kept as bytes). The caller must dispose it.</returns>
    /// <exception cref="CorruptDataException">The thumbnail is damaged.</exception>
    /// <exception cref="LimitExceededException">The thumbnail is larger than the context's limits allow.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ApiExamples.cs" region="exif-thumbnail"/>
    /// </example>
    public Raster<Pixels.Rgb8>? ReadThumbnail(EgamiContext? context = null)
    {
        ReadOnlySpan<byte> jpeg = Thumbnail.Span;
        if (_strips is not null || jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return null;
        }

        return Raster.Load<Pixels.Rgb8>(Thumbnail, context);
    }

    /// <summary>
    /// Makes a thumbnail from <paramref name="raster"/>: converted to sRGB, resized to fit <paramref name="maxSide"/> (never
    /// enlarged), encoded as a baseline 4:2:0 JPEG and stored in IFD1 with compression 6. 160 pixels is the DCF thumbnail size.
    /// Operations drop a thumbnail that no longer matches the image; this rebuilds it in one line.
    /// </summary>
    /// <param name="raster">The image, usually the one this block belongs to after its operations. Its first frame is used.</param>
    /// <param name="maxSide">The longest side, in pixels. Defaults to 160.</param>
    /// <param name="quality">The JPEG quality, 1 to 100. Defaults to 75.</param>
    /// <exception cref="ArgumentNullException"><paramref name="raster"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxSide"/> is below 1, or <paramref name="quality"/> is outside 1 to 100.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ApiExamples.cs" region="exif-thumbnail"/>
    /// </example>
    public void SetThumbnail(Raster raster, int maxSide = 160, int quality = 75)
    {
        ArgumentNullException.ThrowIfNull(raster);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSide, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);
        double scale = Math.Min(1.0, (double)maxSide / Math.Max(raster.Width, raster.Height));
        int width = Math.Max(1, (int)Math.Round(raster.Width * scale)), height = Math.Max(1, (int)Math.Round(raster.Height * scale));
        using Raster<Pixels.Rgb8> small = raster.ConvertColor<Pixels.Rgb8>(Colors.ColorProfile.Srgb);
        if (width != small.Width || height != small.Height)
        {
            small.Apply(ops => ops.Resize(width, height));
        }

        using MemoryStream jpeg = new();
        small.Save(jpeg, Formats.Jpeg.JpegFormat.Info, new Formats.Jpeg.JpegWriterOptions { Quality = quality, StripMetadata = true });
        SetThumbnail(jpeg.ToArray());
    }

    /// <summary>Removes the thumbnail and the rest of IFD1, as operations do once the image no longer matches it.</summary>
    /// <returns>Whether there was one.</returns>
    public bool RemoveThumbnail()
    {
        bool removed = !Thumbnail.IsEmpty || _ifds[(int)ExifIfd.Thumbnail].Count > 0;
        Thumbnail = default;
        _strips = null;
        _ifds[(int)ExifIfd.Thumbnail].Clear();
        _edited |= removed;
        return removed;
    }

    /// <summary>
    /// Returns the block as bytes: the bytes it was read from if nothing was edited, else the block laid out again, with the
    /// maker note at its old offset.
    /// </summary>
    /// <returns>The TIFF bytes.</returns>
    public ReadOnlyMemory<byte> ToBytes() => _edited ? Build() : _original;

    /// <summary>Returns an independent copy.</summary>
    /// <returns>The copy.</returns>
    public ExifData Copy()
    {
        ExifData copy = new(IsBigEndian)
        {
            _original = _original,
            _edited = _edited,
            IsDamaged = IsDamaged,
            Thumbnail = Thumbnail,
            _strips = _strips,
            _leftOut = _leftOut,
        };
        for (int i = 0; i < _ifds.Length; i++)
        {
            copy._ifds[i].AddRange(_ifds[i]);
        }

        copy._warnings.AddRange(_warnings);
        return copy;
    }

    /// <summary>Parses with a cap on the bytes of values read, from <see cref="SafetyLimits.MaxMetadataBytes"/>.</summary>
    internal static ExifData Parse(ReadOnlySpan<byte> tiff, long maxBytes)
    {
        bool bigEndian = tiff.Length >= 2 && tiff[0] == (byte)'M' && tiff[1] == (byte)'M';
        ExifData data = new(bigEndian) { _original = tiff.ToArray() };
        if (tiff.Length < 8 || !(bigEndian || (tiff[0] == (byte)'I' && tiff[1] == (byte)'I')) || data.ReadUInt16(tiff, 2) != 42)
        {
            data.Damaged("The EXIF block does not start with a TIFF header.");
            return data;
        }

        Reader reader = new(data, tiff, maxBytes);
        uint next = reader.ReadIfd(data.ReadUInt32(tiff, 4), ExifIfd.Primary);
        if (next != 0)
        {
            reader.ReadIfd(next, ExifIfd.Thumbnail);
        }

        return data;
    }

    private static uint Part(long value, bool signed)
    {
        if (signed ? value is < int.MinValue or > int.MaxValue : value is < 0 or > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Rational parts must fit 32 bits.");
        }

        return (uint)value;
    }

    private void Put(ExifKey key, ExifType type, int count, byte[] bytes)
    {
        if (key == ExifKey.GpsInfo || key == ExifKey.ExifInfo || (key.Ifd == ExifIfd.Exif && key.Tag == InteropPointer)
            || (key.Ifd == ExifIfd.Thumbnail && key.Tag is ThumbnailOffset or ThumbnailLength))
        {
            throw new ArgumentException($"{key} is laid out by Egami and cannot be set.", nameof(key));
        }

        List<ExifEntry> ifd = _ifds[(int)key.Ifd];
        ExifEntry entry = new(key, type, count, bytes, IsBigEndian);
        int at = ifd.FindIndex(e => e.Key == key);
        if (at >= 0)
        {
            ifd[at] = entry;
        }
        else
        {
            ifd.Add(entry);
        }

        _edited = true;
    }

    private void Damaged(string problem)
    {
        if (!IsDamaged)
        {
            IsDamaged = true;
            _warnings.Add(problem);
        }
    }

    private string? Text(ExifKey key) => TryGet(key, out ExifEntry? entry) && ExifEntry.IsText(entry.Type) ? entry.AsString().Trim() : null;

    private DateTime? Date(ExifKey key)
    {
        return Text(key) is string text && DateTime.TryParseExact(text, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date)
            ? date
            : null;
    }

    private double? Degrees(ExifKey key)
    {
        if (!TryGet(key, out ExifEntry? entry) || entry.Type is not (ExifType.Rational or ExifType.SRational) || entry.Count < 1)
        {
            return null;
        }

        double degrees = 0;
        double scale = 1;
        for (int i = 0; i < Math.Min(3, entry.Count); i++, scale *= 60)
        {
            double part = entry.AsFraction(i).ToDouble();
            if (double.IsNaN(part))
            {
                return null;
            }

            degrees += part / scale;
        }

        return degrees;
    }

    private ushort ReadUInt16(ReadOnlySpan<byte> data, int at)
    {
        return IsBigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
    }

    private uint ReadUInt32(ReadOnlySpan<byte> data, int at)
    {
        return IsBigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data[at..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
    }

    private void WriteUInt16(Span<byte> data, ushort value)
    {
        if (IsBigEndian)
        {
            BinaryPrimitives.WriteUInt16BigEndian(data, value);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data, value);
        }
    }

    private void WriteUInt32(Span<byte> data, uint value)
    {
        if (IsBigEndian)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data, value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data, value);
        }
    }

    /// <summary>
    /// Lays the block out again: the header, then each IFD followed by its values that do not fit in an entry, in the order IFD0,
    /// EXIF, interoperability, GPS, IFD1, then the thumbnail. The maker note keeps its old offset, since its own internal
    /// offsets may count from the start of the block.
    /// </summary>
    private byte[] Build()
    {
        ExifIfd[] order = [ExifIfd.Primary, ExifIfd.Exif, ExifIfd.Interoperability, ExifIfd.Gps, ExifIfd.Thumbnail];
        bool hasInterop = _ifds[(int)ExifIfd.Interoperability].Count > 0;
        bool hasExif = _ifds[(int)ExifIfd.Exif].Count > 0 || hasInterop;
        bool hasGps = _ifds[(int)ExifIfd.Gps].Count > 0;
        bool hasThumbnail = _ifds[(int)ExifIfd.Thumbnail].Count > 0 || !Thumbnail.IsEmpty;

        // Each IFD's entries, structural pointers included, sorted by tag as TIFF requires.
        byte[]? stripOffsets = null;
        Dictionary<ExifIfd, List<(ushort Tag, ExifEntry? Entry)>> tables = [];
        foreach (ExifIfd kind in order)
        {
            List<(ushort, ExifEntry?)> table = [.. _ifds[(int)kind].Where(e => e.Key.Tag != ExifKey.MakerNote.Tag || kind != ExifIfd.Exif).Select(e => (e.Key.Tag, (ExifEntry?)e))];
            if (kind == ExifIfd.Exif && TryGet(ExifKey.MakerNote, out ExifEntry? makerNote))
            {
                table.Add((makerNote.Key.Tag, makerNote));
            }

            if (kind == ExifIfd.Primary && hasExif)
            {
                table.Add((ExifPointer, null));
            }

            if (kind == ExifIfd.Primary && hasGps)
            {
                table.Add((GpsPointer, null));
            }

            if (kind == ExifIfd.Exif && hasInterop)
            {
                table.Add((InteropPointer, null));
            }

            if (kind == ExifIfd.Thumbnail && _strips is not null)
            {
                // The strips' offsets are written anew, once the thumbnail has a place.
                table.RemoveAll(e => e.Item1 == StripOffsets);
                stripOffsets = new byte[_strips.Length * 4];
                table.Add((StripOffsets, new ExifEntry(new ExifKey(StripOffsets, kind), ExifType.Long, _strips.Length, stripOffsets, IsBigEndian)));
            }
            else if (kind == ExifIfd.Thumbnail && !Thumbnail.IsEmpty)
            {
                table.Add((ThumbnailOffset, null));
                table.Add((ThumbnailLength, null));
            }

            table.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            tables[kind] = table;
        }

        bool Present(ExifIfd kind) => kind switch
        {
            ExifIfd.Primary => true,
            ExifIfd.Exif => hasExif,
            ExifIfd.Interoperability => hasInterop,
            ExifIfd.Gps => hasGps,
            _ => hasThumbnail,
        };

        // Pass 1: offsets of each IFD, each out-of-line value and the thumbnail. A maker note that was read keeps its offset and
        // everything else goes around it: below it while it fits, else after it.
        ExifEntry? note = TryGet(ExifKey.MakerNote, out ExifEntry? found) && found.RawValue.Length > 4 ? found : null;
        int pinned = note is { Offset: >= 8 } ? note.Offset : int.MaxValue;
        int noteEnd = pinned == int.MaxValue ? 0 : pinned + note!.RawValue.Length + ((pinned + note.RawValue.Length) & 1);
        int low = 8;
        int high = noteEnd;
        int Place(int length)
        {
            length += length & 1;
            ref int next = ref (low + (long)length <= pinned ? ref low : ref high);
            int at = next;
            next += length;
            return at;
        }

        Dictionary<ExifIfd, int> ifdOffset = [];
        Dictionary<ExifEntry, int> valueOffset = [];
        foreach (ExifIfd kind in order.Where(Present))
        {
            ifdOffset[kind] = Place(2 + (12 * tables[kind].Count) + 4);
            foreach ((_, ExifEntry? entry) in tables[kind])
            {
                if (entry is not null && entry != note && entry.RawValue.Length > 4)
                {
                    valueOffset[entry] = Place(entry.RawValue.Length);
                }
            }
        }

        int thumbnailAt = Place(Thumbnail.Length);
        int size = low;
        if (note is not null)
        {
            valueOffset[note] = pinned == int.MaxValue ? low : pinned;
            size = high > noteEnd ? high : valueOffset[note] + note.RawValue.Length;
        }

        if (stripOffsets is not null)
        {
            for (int i = 0, at = thumbnailAt; i < _strips!.Length; at += _strips[i], i++)
            {
                WriteUInt32(stripOffsets.AsSpan(i * 4), (uint)at);
            }
        }

        // Pass 2: write.
        byte[] block = new byte[size];
        block[0] = block[1] = IsBigEndian ? (byte)'M' : (byte)'I';
        WriteUInt16(block.AsSpan(2), 42);
        WriteUInt32(block.AsSpan(4), (uint)ifdOffset[ExifIfd.Primary]);
        ExifIfd[] present = [.. order.Where(Present)];
        foreach (ExifIfd kind in present)
        {
            int at = ifdOffset[kind];
            List<(ushort Tag, ExifEntry? Entry)> table = tables[kind];
            WriteUInt16(block.AsSpan(at), (ushort)table.Count);
            at += 2;
            foreach ((ushort tag, ExifEntry? entry) in table)
            {
                Span<byte> slot = block.AsSpan(at, 12);
                WriteUInt16(slot, tag);
                if (entry is null)
                {
                    // A pointer or the thumbnail's offset and length, all LONG.
                    WriteUInt16(slot[2..], (ushort)ExifType.Long);
                    WriteUInt32(slot[4..], 1);
                    uint value = tag switch
                    {
                        ExifPointer => (uint)ifdOffset[ExifIfd.Exif],
                        GpsPointer => (uint)ifdOffset[ExifIfd.Gps],
                        InteropPointer => (uint)ifdOffset[ExifIfd.Interoperability],
                        ThumbnailOffset => (uint)thumbnailAt,
                        _ => (uint)Thumbnail.Length,
                    };
                    WriteUInt32(slot[8..], value);
                }
                else
                {
                    WriteUInt16(slot[2..], (ushort)entry.Type);
                    WriteUInt32(slot[4..], (uint)entry.Count);
                    ReadOnlySpan<byte> value = entry.RawValue.Span;
                    if (value.Length <= 4)
                    {
                        value.CopyTo(slot[8..]);
                    }
                    else
                    {
                        WriteUInt32(slot[8..], (uint)valueOffset[entry]);
                        value.CopyTo(block.AsSpan(valueOffset[entry]));
                    }
                }

                at += 12;
            }

            // IFD0 links to IFD1; the others end the chain.
            WriteUInt32(block.AsSpan(at), kind == ExifIfd.Primary && hasThumbnail ? (uint)ifdOffset[ExifIfd.Thumbnail] : 0);
        }

        Thumbnail.Span.CopyTo(block.AsSpan(thumbnailAt));
        if (_leftOut is not null)
        {
            _warnings.Add(_leftOut);
            _leftOut = null;
        }

        _original = block;
        _edited = false;
        return block;
    }

    /// <summary>Walks IFDs with bounds checks, a limit on value bytes and protection against IFDs that point back at each other.</summary>
    private ref struct Reader(ExifData data, ReadOnlySpan<byte> tiff, long maxBytes)
    {
        private readonly ExifData _data = data;
        private readonly ReadOnlySpan<byte> _tiff = tiff;
        private readonly HashSet<uint> _visited = [];
        private long _bytes;

        // One IFD of each kind is read, which bounds the entries walked whatever the pointers say.
        private int _kinds;

        /// <summary>Reads the IFD at <paramref name="offset"/> into <paramref name="kind"/> and its sub-IFDs; returns the next IFD's offset.</summary>
        internal uint ReadIfd(uint offset, ExifIfd kind)
        {
            if (offset < 8 || offset > _tiff.Length - 2)
            {
                _data.Damaged($"An EXIF IFD offset ({offset}) is outside the block.");
                return 0;
            }

            if (!_visited.Add(offset))
            {
                _data.Damaged("EXIF IFDs point back at each other; the loop was cut.");
                return 0;
            }

            if ((_kinds & (1 << (int)kind)) != 0)
            {
                _data.Damaged($"An EXIF block points at its {kind} IFD twice; the first is kept.");
                return 0;
            }

            _kinds |= 1 << (int)kind;
            int count = _data.ReadUInt16(_tiff, (int)offset);
            int at = (int)offset + 2;
            if (at + (12L * count) > _tiff.Length)
            {
                _data.Damaged("An EXIF IFD runs past the end of the block.");
                count = (_tiff.Length - at) / 12;
            }

            uint thumbnailOffset = 0;
            uint thumbnailLength = 0;
            ExifEntry? stripOffsets = null;
            HashSet<ushort> tags = [];
            for (int i = 0; i < count; i++, at += 12)
            {
                ReadOnlySpan<byte> slot = _tiff.Slice(at, 12);
                ushort tag = _data.ReadUInt16(slot, 0);
                ExifType type = (ExifType)_data.ReadUInt16(slot, 2);
                uint n = _data.ReadUInt32(slot, 4);
                uint value = _data.ReadUInt32(slot, 8);

                // Sub-IFDs and the thumbnail are structure, laid out again when the block is written.
                if (kind == ExifIfd.Primary && tag is ExifPointer or GpsPointer)
                {
                    ReadIfd(value, tag == ExifPointer ? ExifIfd.Exif : ExifIfd.Gps);
                    continue;
                }

                if (kind == ExifIfd.Exif && tag == InteropPointer)
                {
                    ReadIfd(value, ExifIfd.Interoperability);
                    continue;
                }

                if (kind == ExifIfd.Thumbnail && tag is ThumbnailOffset or ThumbnailLength)
                {
                    (thumbnailOffset, thumbnailLength) = tag == ThumbnailOffset ? (value, thumbnailLength) : (thumbnailOffset, value);
                    continue;
                }

                int size = ExifEntry.Size(type);
                long length = (long)size * n;
                if (size == 0)
                {
                    // An unknown type has no known size; such entries are left out.
                    _data._leftOut ??= $"EXIF tag 0x{tag:X4} has the unknown type {(int)type}; values of unknown types were left out of the edited block.";
                    continue;
                }

                _bytes += length;
                if (_bytes > maxBytes || length > _tiff.Length)
                {
                    _data.Damaged("The EXIF block holds more data than it can or than the metadata limit allows.");
                    return 0;
                }

                int start = length <= 4 ? at + 8 : (int)Math.Min(value, int.MaxValue);
                if (length > 4 && (value < 8 || value + length > _tiff.Length))
                {
                    _data.Damaged($"The value of EXIF tag 0x{tag:X4} is outside the block.");
                    continue;
                }

                if (!tags.Add(tag))
                {
                    _data.Damaged($"An EXIF IFD has tag 0x{tag:X4} twice; the first is kept.");
                    continue;
                }

                ExifEntry entry = new(new ExifKey(tag, kind), type, (int)n, _data._original.AsMemory(start, (int)length), _data.IsBigEndian, length > 4 ? start : -1);
                if (kind == ExifIfd.Thumbnail && tag == StripOffsets)
                {
                    stripOffsets = entry;
                    continue;
                }

                _data._ifds[(int)kind].Add(entry);
            }

            if (stripOffsets is not null && thumbnailLength == 0)
            {
                ReadStrips(stripOffsets, maxBytes);
            }

            if (kind == ExifIfd.Thumbnail && thumbnailLength > 0)
            {
                if (thumbnailOffset >= 8 && thumbnailOffset + (long)thumbnailLength <= _tiff.Length)
                {
                    _data.Thumbnail = _data._original.AsMemory((int)thumbnailOffset, (int)thumbnailLength);
                }
                else
                {
                    _data.Damaged("The EXIF thumbnail is outside the block.");
                }
            }

            return at + 4 <= _tiff.Length ? _data.ReadUInt32(_tiff, at) : 0;
        }

        // IFD1's uncompressed thumbnail: its strips are kept one after another, to be laid out again when the block is written.
        private void ReadStrips(ExifEntry offsets, long maxBytes)
        {
            List<ExifEntry> ifd = _data._ifds[(int)ExifIfd.Thumbnail];
            ExifEntry? counts = ifd.Find(e => e.Key.Tag == StripByteCounts);
            if (counts is not null && counts.Count == offsets.Count && offsets.Count > 0
                && offsets.Type is ExifType.Short or ExifType.Long && counts.Type is ExifType.Short or ExifType.Long)
            {
                int[] lengths = new int[offsets.Count];
                long total = 0;
                int i = 0;
                for (; i < lengths.Length; i++)
                {
                    long at = offsets.AsInteger(i), length = counts.AsInteger(i);
                    total += length;
                    if (at < 8 || at + length > _tiff.Length || total > maxBytes - _bytes)
                    {
                        break;
                    }

                    lengths[i] = (int)length;
                }

                if (i == lengths.Length && total > 0)
                {
                    byte[] strips = new byte[total];
                    for (int j = 0, to = 0; j < lengths.Length; to += lengths[j], j++)
                    {
                        _tiff.Slice((int)offsets.AsInteger(j), lengths[j]).CopyTo(strips.AsSpan(to));
                    }

                    _bytes += total;
                    _data.Thumbnail = strips;
                    _data._strips = lengths;
                    return;
                }
            }

            ifd.RemoveAll(e => e.Key.Tag == StripByteCounts);
            _data.Damaged("The EXIF thumbnail's strips cannot be read.");
        }
    }
}
