using System.Buffers.Binary;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// Reads Canon's CRW files: a CIFF heap (Canon's published CIFF specification, with ExifTool's tag-name pages for what the
/// records hold). The heap's records give the sensor's size and borders, the decoder table selector, the camera's name, the
/// rotation and, on the D60, 10D and 300D, the white balance; the raw data record holds the coded samples (<see cref="CanonCrwDecoder"/>).
/// The layout and the rules for the low-bits plane follow craft-raw's <c>crates/crw</c> (commit f3256fd, MIT OR Apache-2.0).
/// </summary>
internal static class CrwParser
{
    private const int MaxDepth = 16;

    private const int MaxRecords = 4096;

    private const int RawData = 0x2005, JpgFromRaw = 0x2007, Thumbnail = 0x2008, SensorInfo = 0x1031, DecoderTable = 0x1835, MakeModel = 0x080A,
        ImageInfo = 0x1810, ColorBalance = 0x10A9, ShotInfo = 0x102A;

    /// <summary>Gets whether a header starts a CIFF raw file: <c>II</c> or <c>MM</c>, then <c>HEAPCCDR</c> at offset 6.</summary>
    public static bool IsCrw(ReadOnlySpan<byte> header) =>
        header.Length >= 14 && (header.StartsWith("II"u8) || header.StartsWith("MM"u8)) && header.Slice(6, 8).SequenceEqual("HEAPCCDR"u8);

    /// <summary>Reads a CRW; returns its frame and a view of the whole file, which the data's offsets count from.</summary>
    public static (RawFrame Frame, RawTiff Tiff) Parse(RawSource source)
    {
        while (source.Ensure(source.Length + 1))
        {
        }

        ReadOnlySpan<byte> bytes = source.Data.AsSpan(0, source.Length);
        if (!IsCrw(bytes))
        {
            throw new InvalidDataException("The file is no CRW.");
        }

        bool big = bytes[0] == 'M';
        int headerLength = (int)Math.Min(U32(bytes, 2, big) ?? int.MaxValue, int.MaxValue);
        if (headerLength < 14 || bytes.Length - headerLength < 6)
        {
            throw new InvalidDataException("The CRW's header length lies past the file.");
        }

        Dictionary<int, (int At, int Length)> records = [];
        int budget = MaxRecords;
        Walk(bytes, headerLength, bytes.Length - headerLength, big, 0, ref budget, records);

        if (!records.TryGetValue(SensorInfo, out (int At, int Length) info) || info.Length < 6)
        {
            throw new InvalidDataException("The CRW has no SensorInfo record.");
        }

        int[] sensor = new int[info.Length / 2];
        for (int i = 0; i < sensor.Length; i++)
        {
            sensor[i] = U16(bytes, info.At + (i * 2), big) ?? 0;
        }

        int width = sensor[1], height = sensor[2];
        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException("The CRW's sensor has no size.");
        }

        if (!records.TryGetValue(DecoderTable, out (int At, int Length) table) || table.Length < 16)
        {
            throw new InvalidDataException("The CRW has no DecoderTable record.");
        }

        int selector = (int)Math.Min(U32(bytes, table.At, big) ?? int.MaxValue, int.MaxValue);
        long entropyOffset = U32(bytes, table.At + 8, big) ?? long.MaxValue;
        // A coding Egami does not read fails when the raw data is decoded, so the previews stay readable.
        string? unsupported = CanonCrwDecoder.Knows(selector) ? null : $"Egami does not read this CRW's decoder table ({selector}).";
        if (unsupported is null && entropyOffset > bytes.Length)
        {
            throw new InvalidDataException("The CRW's entropy offset lies past the file.");
        }

        string make = "", model = "";
        if (records.TryGetValue(MakeModel, out (int At, int Length) names) && names.At + names.Length <= bytes.Length)
        {
            string[] parts = System.Text.Encoding.Latin1.GetString(bytes.Slice(names.At, names.Length)).Split('\0');
            make = parts[0].Trim();
            model = parts.Length > 1 ? parts[1].Trim() : "";
        }

        if (model.Contains("PowerShot G5", StringComparison.Ordinal))
        {
            unsupported = "Egami does not read the PowerShot G5's raw coding; the embedded JPEG loads as the preview.";
        }

        if (!records.TryGetValue(RawData, out (int At, int Length) data) || (long)data.At + data.Length > bytes.Length)
        {
            throw new InvalidDataException("The CRW has no raw data record inside the file.");
        }

        // The area the picture fills: SensorInfo's inclusive left, top, right and bottom.
        Rect active = new(0, 0, width, height);
        if (sensor.Length >= 9 && sensor[5] < sensor[7] && sensor[7] < width && sensor[6] < sensor[8] && sensor[8] < height)
        {
            active = new Rect(sensor[5], sensor[6], sensor[7] - sensor[5] + 1, sensor[8] - sensor[6] + 1);
        }

        // A low-bits plane (a quarter of a byte per sample) comes first in a 12-bit file. Two signs of one: a 0xFF in it that is
        // not followed by 0x00, which the stuffed entropy stream never has, and the zero header of the entropy offset right
        // behind it, where a file without a plane is deep in coded data. Both need a payload that holds a plane and the header.
        ReadOnlySpan<byte> payload = bytes.Slice(data.At, data.Length);
        long quarter = ((long)width * height) + 3 >> 2;
        long span = quarter + Math.Min(entropyOffset, int.MaxValue);
        bool fits = unsupported is null && payload.Length > span;
        bool headerAfterPlane = fits && entropyOffset >= 64 && !payload.Slice((int)quarter, (int)entropyOffset).ContainsAnyExcept((byte)0);
        bool low = headerAfterPlane;
        if (!low && fits)
        {
            ReadOnlySpan<byte> head = payload[..(int)span];
            for (int i = 0; i + 1 < head.Length; i++)
            {
                if (head[i] == 0xFF && head[i + 1] != 0)
                {
                    low = true;
                    break;
                }
            }
        }

        RawTiff tiff = new(source, big);
        RawIfd empty = new(tiff, 0, [], 0);
        int bits = low ? 12 : 10;
        RawSensor raw = MakerParser.Sensor(empty, RawCodec.CanonCrw, width, height, bits, new CrwLayout(selector, (int)Math.Min(entropyOffset, int.MaxValue), low, unsupported), data.At, data.Length);
        RawFrame frame = new() { Sensor = raw };
        frame.Make = make;
        frame.Model = model;
        if (model.Contains("PowerShot G1", StringComparison.Ordinal))
        {
            // The G1's sensor is a complementary one: green, magenta over yellow, cyan (Adobe's DNG of it says so). Its mosaic reads;
            // developing four colours is not something Egami does.
            frame.Planes = 4;
            frame.Cfa = new RawCfa(2, 2, [0, 1, 3, 2]);
        }
        else
        {
            frame.Cfa = MakerParser.Bayer("RGGB");
        }

        frame.White = [(1 << bits) - 1];
        frame.Active = active;
        frame.Crop = (0, 0, active.Width, active.Height);

        // The rotation, in degrees: 270 on portrait files whose scene is upright after a quarter turn counter-clockwise.
        if (records.TryGetValue(ImageInfo, out (int At, int Length) imageInfo) && imageInfo.Length >= 16 && U32(bytes, imageInfo.At + 12, big) is long rotation)
        {
            frame.Orientation = ((((int)rotation % 360) + 360) % 360) switch { 90 => 6, 180 => 3, 270 => 8, _ => 1 };
        }

        double[]? gains = WhiteBalance(bytes, records, big);
        if (gains is not null)
        {
            frame.AsShotNeutral = [1 / gains[0], 1, 1 / gains[2]];
        }

        foreach (int tag in new[] { JpgFromRaw, Thumbnail })
        {
            if (records.TryGetValue(tag, out (int At, int Length) jpeg) && jpeg.Length > 4 && (long)jpeg.At + jpeg.Length <= bytes.Length)
            {
                (_, int pw, int ph) = RafParser.Jpeg(source, jpeg.At, jpeg.Length);
                if (pw > 0 && ph > 0)
                {
                    frame.Previews.Add(new RawPreviewSource(pw, ph, true, jpeg.At, jpeg.Length, null));
                }
            }
        }

        // The border the picture does not fill measures the black level of a body the table does not list.
        frame.MaskedArea = active.X >= 12 ? new Rect(4, active.Y, active.X - 8, active.Height) : active.Y >= 12 ? new Rect(active.X, 4, active.Width, active.Y - 8) : null;
        MakerParser.CameraTable(frame);
        return (frame, tiff);
    }

    /// <summary>
    /// The as-shot gains from the ColorBalance record (the D60, 10D and 300D): a length word, then four levels (red, two greens,
    /// blue) for each white balance setting, the last four being black levels. ShotInfo's setting picks the slot: the 10D's and
    /// 300D's order is Auto, Daylight, Shade, Cloudy, Tungsten, Fluorescent, Flash, Custom, Kelvin, and the D60's seven slots lack
    /// Shade and Kelvin.
    /// </summary>
    private static double[]? WhiteBalance(ReadOnlySpan<byte> bytes, Dictionary<int, (int At, int Length)> records, bool big)
    {
        if (!records.TryGetValue(ColorBalance, out (int At, int Length) balance))
        {
            return null;
        }

        int count = balance.Length / 2;
        int slots = (count - 1) / 4, usable = slots - 1;
        if (usable <= 0)
        {
            return null;
        }

        int setting = records.TryGetValue(ShotInfo, out (int At, int Length) shot) && shot.Length / 2 > 7 ? U16(bytes, shot.At + 14, big) ?? 0 : 0;
        int slot = usable >= 9
            ? setting switch { 1 => 1, 8 => 2, 2 => 3, 3 => 4, 4 => 5, 5 => 6, 6 => 7, 9 => 8, _ => 0 }
            : setting is >= 1 and <= 6 && setting < usable ? setting : 0;
        slot = Math.Min(slot, usable - 1);
        int at = balance.At + ((1 + (slot * 4)) * 2);
        if (at + 8 > bytes.Length)
        {
            return null;
        }

        double r = U16(bytes, at, big) ?? 0, g1 = U16(bytes, at + 2, big) ?? 0, g2 = U16(bytes, at + 4, big) ?? 0, b = U16(bytes, at + 6, big) ?? 0;
        double g = (g1 + g2) / 2;
        if (g <= 0 || r <= 0 || b <= 0)
        {
            return null;
        }

        double mr = r / g, mb = b / g;
        return mr is >= 0.2 and <= 8 && mb is >= 0.2 and <= 8 ? [mr, 1, mb] : null;
    }

    /// <summary>
    /// Walks a heap block depth first in record-table order, keeping each record's tag (the type code's low 14 bits), offset and
    /// length, the first of a tag winning. Records that hold their value, and reserved storage, are skipped; types 5 and 6
    /// are sub-heaps. The budget is the records the whole file may still visit.
    /// </summary>
    private static void Walk(ReadOnlySpan<byte> bytes, int start, int length, bool big, int depth, ref int budget, Dictionary<int, (int At, int Length)> records)
    {
        if (depth > MaxDepth || length < 6 || U32(bytes, start + length - 4, big) is not long table || table + 6 > length)
        {
            return;
        }

        int tableAt = start + (int)table;
        if (U16(bytes, tableAt, big) is not ushort count || table + 2 + ((long)count * 10) > length)
        {
            return;
        }

        for (int k = 0; k < count; k++)
        {
            if (--budget < 0)
            {
                return;
            }

            int at = tableAt + 2 + (k * 10);
            if (U16(bytes, at, big) is not ushort code || U32(bytes, at + 2, big) is not long size || U32(bytes, at + 6, big) is not long offset)
            {
                return;
            }

            if ((code & 0xC000) != 0 || offset + size > length)
            {
                continue;
            }

            int absolute = start + (int)offset;
            if (((code >> 11) & 7) is 5 or 6)
            {
                Walk(bytes, absolute, (int)size, big, depth + 1, ref budget, records);
            }
            else
            {
                records.TryAdd(code & 0x3FFF, (absolute, (int)size));
            }
        }
    }

    private static ushort? U16(ReadOnlySpan<byte> b, int at, bool big) =>
        at >= 0 && at + 2 <= b.Length ? (big ? BinaryPrimitives.ReadUInt16BigEndian(b[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(b[at..])) : null;

    private static long? U32(ReadOnlySpan<byte> b, int at, bool big) =>
        at >= 0 && at + 4 <= b.Length ? (big ? BinaryPrimitives.ReadUInt32BigEndian(b[at..]) : BinaryPrimitives.ReadUInt32LittleEndian(b[at..])) : null;
}
