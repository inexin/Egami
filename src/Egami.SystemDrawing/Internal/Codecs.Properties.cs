using System.Buffers.Binary;

using Egami.Metadata;
using Egami.SystemDrawing.Imaging;

namespace Egami.SystemDrawing.Internal;

/// <summary>The property items GDI+ reads straight from a file: every tag of a TIFF's first IFD, and a JPEG's quantization tables.</summary>
internal static partial class Codecs
{
    /// <summary>
    /// The EXIF block to save from an image's property items, as GDI+ writes them into JPEG and TIFF; null when there is none.
    /// The tags that describe how the pixels are stored are the writer's own, and GDI+'s 0x03xx and 0x5xxx ids are not EXIF.
    /// </summary>
    private static ExifData? ExifOf(Image image, bool tiff = false)
    {
        ExifData? exif = null;
        foreach (PropertyItem item in image.Properties)
        {
            int id = item.Id;
            if (id is < 0 or > ushort.MaxValue || IsStorageTag(id) || item.Value is not { Length: > 0 } value)
            {
                continue;
            }

            ExifType type = (ExifType)item.Type;
            int size = item.Type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 => 4, 5 or 10 or 12 => 8, _ => 0 };
            if (size == 0 || value.Length % size != 0)
            {
                continue;
            }

            // GDI+ writes a TIFF's items into its first IFD, the only one it lists when reading the file back.
            ExifIfd ifd = id < 0x20 ? ExifIfd.Gps : !tiff && IsExifTag(id) ? ExifIfd.Exif : ExifIfd.Primary;
            (exif ??= new ExifData()).Set(new ExifKey((ushort)id, ifd), type, value);
        }

        return exif;
    }

    private static bool IsStorageTag(int id) => id is (>= 0x00FE and <= 0x0103) or 0x0106 or 0x010A or 0x0111 or (>= 0x0115 and <= 0x0117)
        or 0x011A or 0x011B or 0x011C or 0x0128 or 0x013D or 0x0140 or (>= 0x0142 and <= 0x0145) or 0x014A or 0x0152 or 0x0153 or 0x015B
        or (>= 0x0200 and <= 0x0209) or 0x02BC or (>= 0x0301 and <= 0x0320) or (>= 0x5000 and <= 0x5FFF) or 0x83BB or 0x8649 or 0x8769
        or 0x8773 or 0x8825 or 0xA005;

    private static bool IsExifTag(int id) => id is 0x829A or 0x829D or 0x8822 or 0x8824 or (>= 0x8827 and <= 0x8835)
        or (>= 0x9000 and <= 0x929F) or (>= 0xA000 and <= 0xA4FF);

    /// <summary>The order T.81 stores the 64 coefficients of a table in (zigzag), as natural row-major positions.</summary>
    private static ReadOnlySpan<byte> ZigZag =>
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];

    /// <summary>
    /// The tags of a TIFF's first IFD in file order, as GDI+ lists them: the tag, its type, and its values (read from the offset
    /// when they do not fit in the entry) made little-endian. Entries can share bytes of the file, so the values held together are
    /// limited to the file's size plus <see cref="SafetyLimits.MaxMetadataBytes"/>; a tag past that is left out.
    /// </summary>
    private static List<PropertyItem> TiffTags(byte[] data)
    {
        List<PropertyItem> items = [];
        if (data.Length < 8 || !(data[0] == data[1] && data[0] is (byte)'I' or (byte)'M'))
        {
            return items;
        }

        bool big = data[0] == (byte)'M';
        uint U32(int at) => big ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
        ushort U16(int at) => big ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
        if (U16(2) != 42)
        {
            return items;
        }

        long ifd = U32(4);
        if (ifd <= 0 || ifd + 2 > data.Length)
        {
            return items;
        }

        int count = U16((int)ifd);
        long room = data.Length + SafetyLimits.Default.MaxMetadataBytes;
        for (int i = 0; i < count && ifd + 2 + ((i + 1) * 12) <= data.Length; i++)
        {
            int entry = (int)ifd + 2 + (i * 12);
            ushort tag = U16(entry), type = U16(entry + 2);
            uint n = U32(entry + 4);
            int size = type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 or 13 => 4, 5 or 10 or 12 => 8, _ => 0 };
            long length = (long)size * n;
            if (size == 0 || length > int.MaxValue)
            {
                continue;
            }

            long at = length <= 4 ? entry + 8 : U32(entry + 8);
            if (at + length > data.Length || length > room)
            {
                continue;
            }

            room -= length;

            byte[] value = data.AsSpan((int)at, (int)length).ToArray();
            if (big)
            {
                int unit = type is 5 or 10 ? 4 : size;
                for (int v = 0; unit > 1 && v + unit <= value.Length; v += unit)
                {
                    Array.Reverse(value, v, unit);
                }
            }

            items.Add(new PropertyItem { Id = tag, Type = (short)type, Len = value.Length, Value = value });
        }

        return items;
    }

    /// <summary>
    /// A baseline JPEG's quantization tables in natural order as 16-bit values: table 1 (chrominance, 0x5091) then table 0
    /// (luminance, 0x5090), the order GDI+ lists them in.
    /// </summary>
    internal static List<PropertyItem> QuantizationTables(byte[] data)
    {
        byte[]?[] tables = new byte[4][];
        int at = 2;
        while (at + 4 <= data.Length && data[at] == 0xFF)
        {
            byte marker = data[at + 1];
            if (marker == 0xFF)
            {
                // A fill byte before a marker.
                at++;
                continue;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at + 2));
            if (marker == 0xDA || at + 2 + length > data.Length)
            {
                break;
            }

            if (marker == 0xDB)
            {
                int p = at + 4, end = at + 2 + length;
                while (p < end)
                {
                    int precision = data[p] >> 4, id = data[p] & 3;
                    p++;
                    if (end - p < (precision == 0 ? 64 : 128))
                    {
                        break;
                    }

                    byte[] table = new byte[128];
                    for (int k = 0; k < 64; k++)
                    {
                        int value = precision == 0 ? data[p] : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p));
                        p += precision == 0 ? 1 : 2;
                        BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(ZigZag[k] * 2), (ushort)value);
                    }

                    tables[id] = table;
                }
            }

            at += 2 + length;
        }

        List<PropertyItem> items = [];
        if (tables[1] is byte[] chroma)
        {
            items.Add(new PropertyItem { Id = 0x5091, Type = 3, Len = 128, Value = chroma });
        }

        if (tables[0] is byte[] luma)
        {
            items.Add(new PropertyItem { Id = 0x5090, Type = 3, Len = 128, Value = luma });
        }

        return items;
    }
}
